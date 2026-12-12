using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): clock template data after R1: Try it (PEN-01-AC16, PEN-02 instant), template version audit and isolation
/// (PEN-01-AC18), invalid hour templates (PEN-02-AC4), minimum-wait all-or-none (PEN-03-AC7) and the start-event allow-list (PEN-07-AC6).
/// Routes are the Run 4 ones (POST /clocks/templates, POST /clocks/templates/{id}/versions, POST /clocks/templates/try = clocks.administer,
/// K506). Mutable-clock host (R9Clk K1). Synthetic data. Validation answers 422 with errors by field (Run 4 A1); the message texts are the
/// entries' and are matched as substrings of the body.
/// </summary>
public sealed class ClockTemplateR9Tests(TestDatabase fx)
{
    private Task<long> TemplatesWithCodeAsync(Guid org, string code) => fx.CountAsync(org, "SELECT count(*) FROM app.clock_template WHERE code = @c", ("c", code));

    private static Task<HttpResponseMessage> TryAsync(ApiClient c, Dictionary<string, object?> version, Guid site, DateOnly startLocal, DateTimeOffset? startAt = null, DateOnly? second = null) =>
        c.PostAsync(Templates + "/try", new Dictionary<string, object?>
        {
            ["version"] = version, ["siteId"] = site, ["startLocalDate"] = Day(startLocal), ["startAt"] = startAt, ["secondInputLocalDate"] = second is { } s ? Day(s) : null,
        });

    private static string Lines(System.Text.Json.Nodes.JsonObject o) => string.Join(" | ", o["explanation"]!.AsArray().Select(n => (string?)n));

    // ============================================================================ PEN-01-AC16: Try it states the strictly-after and cap-anchor facts

    [Fact] // PEN-01-AC16 (SAF-K1-02): a fixed date 1 March, offset 0, start 2027-03-01: the explanation says "the next 1 March strictly after the start date: 2028-03-01"; nothing saved
    public async Task PEN01_AC16_GivenFixedDateOnItsOwnDay_WhenTried_ThenStrictlyAfterStated()
    {
        var x = await CtxAsync(fx, "t-ac16a", Utc(2027, 3, 1));
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.clock_template");
        var res = await R1b.OkAsync(await TryAsync(x.AdminA, Version(1, kind: "fixed_date", fixedMonth: 3, fixedDay: 1), x.South, D(2027, 3, 1)), "try fixed date");
        Assert.Equal(D(2028, 3, 1), LocalDate(res["due"]));
        Assert.Contains("the next 1 March strictly after the start date: 2028-03-01", Lines(res), StringComparison.Ordinal);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.clock_template"));
    }

    [Fact] // PEN-01-AC16 (SAF-K1-03): capped, cap_anchor second_input, second input 2027-02-01, cap 180 days, start 2027-01-04: "the cap is counted from the start (2027-01-04), the length from the second input (2027-02-01)", due 2027-03-03
    public async Task PEN01_AC16_GivenCappedSecondInput_WhenTried_ThenCapAnchorStated()
    {
        var x = await CtxAsync(fx, "t-ac16b", Utc(2027, 1, 4));
        var res = await R1b.OkAsync(await TryAsync(x.AdminA, Version(30, kind: "capped", capDays: 180, capAnchor: "second_input"), x.South, D(2027, 1, 4), second: D(2027, 2, 1)), "try capped");
        Assert.Equal(D(2027, 3, 3), LocalDate(res["due"]));
        Assert.Contains("the cap is counted from the start (2027-01-04), the length from the second input (2027-02-01)", Lines(res), StringComparison.Ordinal);
    }

    [Fact] // PEN-02 Design / spec 6: Try it on an hours rule answers the due instant in the site zone (dueAt 2027-11-07T14:00Z, dueLocal "2027-11-07 08:00 CST") and saves nothing
    public async Task PEN02_GivenHoursRule_WhenTried_ThenInstantInSiteZone()
    {
        var x = await CtxAsync(fx, "t-try-h", Utc(2027, 11, 6, 12));
        var res = await R1b.OkAsync(await TryAsync(x.AdminA, Version(10, unit: "hours"), x.South, D(2027, 11, 6), startAt: Utc(2027, 11, 7, 4)), "try hours");
        Assert.Equal(Utc(2027, 11, 7, 14), Instant(res["dueAt"]));
        Assert.Equal("2027-11-07 08:00 CST", (string?)res["dueLocal"]);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.clock_template"));
    }

    // ============================================================================ PEN-01-AC18: version audit, isolation, field refusal

    [Fact] // PEN-01-AC18: publishing version 2 adding min_wait_length 1 hour writes clocks.template.versioned with old and new values of the added columns; organization B opening the template id gets 404; a minimum wait without an early-close mode is refused 422 naming the field
    public async Task PEN01_AC18_GivenVersionWithMinimumWait_WhenPublished_ThenAuditedIsolatedAndValidated()
    {
        var a = await CtxAsync(fx, "t-ac18a", Utc(2027, 3, 1));
        var t = R1b.Id(await TemplateAsync(a.AdminA, Version(30)));
        await R9Calc.OkAsync(await PublishAsync(a.AdminA, t, Version(30, minWaitLength: 1, minWaitUnit: "hours", earlyClose: "block", effectiveFrom: ServerToday().AddDays(1))), "publish v2 with a minimum wait");
        var audit = await fx.AsAppAsync(a.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(old_value::text, '') || ' >> ' || coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @t ORDER BY seq", ("a", Versioned), ("t", t)));
        Assert.Single(audit);
        Assert.Contains("min_wait_length", audit[0], StringComparison.Ordinal);
        Assert.Contains("early_close", audit[0], StringComparison.Ordinal);
        Assert.Contains("min_wait_unit", audit[0].Split(" >> ")[0], StringComparison.Ordinal); // the old value names the added columns too (null before)

        var b = await CtxAsync(fx, "t-ac18b", Utc(2027, 3, 1));
        var unknown = await Run5.Inv.NotFoundBodyAsync(await b.AdminA.GetAsync($"{Templates}/{Guid.CreateVersion7()}"), "unknown template");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await b.AdminA.GetAsync($"{Templates}/{t}"), "B opens A's template"));
        Assert.DoesNotContain(R1b.Items(await R1b.OkAsync(await b.AdminA.GetAsync(Templates), "B lists templates")), i => R1b.Id(i) == t);

        var refused = await R1b.FieldErrorAsync(await PublishAsync(a.AdminA, t, Version(30, minWaitLength: 1, minWaitUnit: "hours", earlyClose: null, effectiveFrom: ServerToday().AddDays(2))), "minimum wait without early close", "earlyClose");
        Assert.Contains("early", refused, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, R1b.Items(await GetTemplateAsync(a.AdminA, t), "versions").Length);
    }

    // ============================================================================ PEN-02-AC4: invalid hour templates

    public static TheoryData<string, string, string> BadHourTemplates() => new()
    {
        { "fixed_date", "unit", "Hours are allowed only for duration templates" },
        { "capped", "unit", "Hours are allowed only for duration templates" },
        { "length0", "length", "Length must be 1 to 8760 hours" },
        { "length8761", "length", "Length must be 1 to 8760 hours" },
        { "lead12", "warnLeadHours", "A warning lead must be shorter than the clock length" },
    };

    [Theory] // PEN-02-AC4: unit hours with kind fixed_date or capped, length 0, length 8761 (max_length_hours 8760) or warn_lead_hours {12} on a 10-hour template is refused 422 with the field named and the message; nothing stored, no audit
    [MemberData(nameof(BadHourTemplates))]
    public async Task PEN02_AC4_GivenInvalidHourTemplate_WhenSaved_Then422FieldAndNothingStored(string kase, string field, string message)
    {
        var x = await CtxAsync(fx, "t-ac4-" + kase, Utc(2027, 6, 1));
        var version = kase switch
        {
            "fixed_date" => Version(1, unit: "hours", kind: "fixed_date", fixedMonth: 3, fixedDay: 1),
            "capped" => Version(10, unit: "hours", kind: "capped", capDays: 2),
            "length0" => Version(0, unit: "hours"),
            "length8761" => Version(8761, unit: "hours"),
            _ => Version(10, unit: "hours", warnLeadHours: [12]),
        };
        var body = TemplateBody(version);
        var text = await R1b.FieldErrorAsync(await CreateTemplateAsync(x.AdminA, body), kase, field);
        Assert.Contains(message, text, StringComparison.Ordinal);
        Assert.Equal(0L, await TemplatesWithCodeAsync(x.Org, (string)body["code"]!));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'clocks.template.created'"));
    }

    [Fact] // PEN-02-AC4 boundary control: length 1 and length 8760 hours are accepted (max_length_hours is inclusive)
    public async Task PEN02_AC4_GivenBoundaryLengths_WhenSaved_ThenAccepted()
    {
        var x = await CtxAsync(fx, "t-ac4-ok", Utc(2027, 6, 1));
        await TemplateAsync(x.AdminA, Version(1, unit: "hours"));
        await TemplateAsync(x.AdminA, Version(8760, unit: "hours", warnLeadHours: [8759]));
    }

    // ============================================================================ PEN-03-AC7: minimum-wait data all-or-none

    public static TheoryData<string, string> BadWaits() => new()
    {
        { "no-unit", "minWaitUnit" },
        { "no-mode", "earlyClose" },
        { "length0", "minWaitLength" },
        { "weeks", "minWaitUnit" },
        { "mode-only", "minWaitLength" },
    };

    [Theory] // PEN-03-AC7: min_wait_length 1 with no unit or no early-close mode, length 0, unit "weeks", or an early-close mode alone is refused 422 naming the field; nothing stored
    [MemberData(nameof(BadWaits))]
    public async Task PEN03_AC7_GivenPartialMinimumWait_WhenSaved_Then422Field(string kase, string field)
    {
        var x = await CtxAsync(fx, "t-mw-" + kase, Utc(2027, 6, 1));
        var version = kase switch
        {
            "no-unit" => Version(24, unit: "hours", minWaitLength: 1, minWaitUnit: null, earlyClose: "block"),
            "no-mode" => Version(24, unit: "hours", minWaitLength: 1, minWaitUnit: "hours", earlyClose: null),
            "length0" => Version(24, unit: "hours", minWaitLength: 0, minWaitUnit: "hours", earlyClose: "block"),
            "weeks" => Version(24, unit: "hours", minWaitLength: 1, minWaitUnit: "weeks", earlyClose: "block"),
            _ => Version(24, unit: "hours", minWaitLength: null, minWaitUnit: null, earlyClose: "reason"),
        };
        var body = TemplateBody(version);
        await R1b.FieldErrorAsync(await CreateTemplateAsync(x.AdminA, body), kase, field);
        Assert.Equal(0L, await TemplatesWithCodeAsync(x.Org, (string)body["code"]!));
    }

    // ============================================================================ PEN-07-AC6: registered start events only

    [Theory] // PEN-07-AC6: start_event_code asset_borrowed (not on the allow-list) or calc.no_such_event (no calculation declares it) is refused 422 "Choose a registered event" at startEventCode; nothing stored
    [InlineData("asset_borrowed")]
    [InlineData("calc.no_such_event")]
    public async Task PEN07_AC6_GivenUnregisteredStartEvent_WhenSaved_Then422ChooseRegisteredEvent(string code)
    {
        var x = await CtxAsync(fx, "t-ev-" + code.Replace('.', '-'), Utc(2027, 4, 10));
        var body = TemplateBody(Version(30), startEventCode: code);
        var text = await R1b.FieldErrorAsync(await CreateTemplateAsync(x.AdminA, body), code, "startEventCode");
        Assert.Contains("Choose a registered event", text, StringComparison.Ordinal);
        Assert.Equal(0L, await TemplatesWithCodeAsync(x.Org, (string)body["code"]!));
    }

    [Theory] // PEN-07-AC6 control: registered codes save (a PM code, asset_checked_out, and calc.limit_exceeded declared by ratio_annualized and running_total)
    [InlineData("work_order_completed")]
    [InlineData("asset_checked_out")]
    [InlineData("calc.limit_exceeded")]
    public async Task PEN07_AC6_GivenRegisteredStartEvent_WhenSaved_ThenCreated(string code)
    {
        var x = await CtxAsync(fx, "t-evok-" + code.Replace('.', '-'), Utc(2027, 4, 10));
        var t = await TemplateAsync(x.AdminA, Version(30), startEventCode: code, repeatEventPolicy: "earliest_wins");
        Assert.Equal(code, (string?)t["startEventCode"]);
        Assert.Equal("earliest_wins", (string?)t["repeatEventPolicy"]);
    }

    [Fact] // PEN-07 Design: repeat_event_policy outside earliest_wins | each_event is refused 422 at repeatEventPolicy
    public async Task PEN07_GivenUnknownRepeatPolicy_WhenSaved_Then422()
    {
        var x = await CtxAsync(fx, "t-policy", Utc(2027, 4, 10));
        await R1b.FieldErrorAsync(await CreateTemplateAsync(x.AdminA, TemplateBody(Version(30), startEventCode: "work_order_completed", repeatEventPolicy: "latest_wins")), "policy", "repeatEventPolicy");
    }
}
