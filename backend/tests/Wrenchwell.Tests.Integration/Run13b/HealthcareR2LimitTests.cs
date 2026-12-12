using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, the limit as pack data (HCF-20) and the elapsed arithmetic (HCF-25), red first: the strict "more than" judged on exact seconds
/// (RC5: 10h00m00s is not over, 10h00m01s is), minutes truncated for display, the breach_strict flag of the healthcare clock and the
/// unchanged >= of every other hour clock (regression control), the protected internal limit (draft by one administrator, approval by another,
/// never by the drafter; snapshotted on the record; never moves the regulated flag), the impairment_elapsed calculation run written once at
/// restoration and never on a read, and the DST pins of the scenario year (fall-back night 36000 s, spring-forward night 32400 s).
/// </summary>
public sealed class HealthcareR2LimitTests(TestDatabase fx)
{
    // ============================================================================ HCF-20

    [Fact] // HCF-20-AC1: start 08:00, restored 18:00:00: 36000 s, not over, no breach, no escalation; a second record restored 18:01:00: 36060 s, over, breached at the next sweep, board "over limit"
    public async Task HCF20_AC1_GivenTenHoursAndTenHoursOneMinute_WhenRestored_ThenOnlySecondOver()
    {
        var i = await ImpWorldAsync(fx, "20a1");
        var second = await SystemAsync(fx, i.W, i.Level3, "SP-E3B");
        Now = At(6, 15, 8, 2);
        var a = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var b = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8), asset: second));
        Now = At(6, 15, 18);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, a, RestoreBody(At(6, 15, 18))), "restore A at exactly the limit");
        await HourJobAsync(i.Org, At(6, 15, 18).AddSeconds(30));
        Now = At(6, 15, 18, 1).AddSeconds(30);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, b, RestoreBody(At(6, 15, 18, 1))), "restore B one minute over");
        // Developer ruling 4 (QA self-correction): a restoration over the limit leaves the clock to breach at the NEXT sweep; one within it is satisfied
        await HourJobAsync(i.Org, At(6, 15, 18, 5));

        var va = await ViewAsync(i.Dana.Client, a);
        Assert.Equal(LimitSeconds(), L(va, "elapsed_seconds"));
        Assert.False(B(va, "over_limit"), "exactly the limit is not over");
        var ka = await ClockAsync(fx, i.Org, a);
        Assert.NotEqual("breached", ka.Status);
        Assert.False(string.IsNullOrEmpty(ka.SatisfiedAt), "the clock of A (within the limit) is satisfied");
        Assert.Equal(0L, await ClaimsAsync(fx, i.Org, ka.Id, EscalationItem));

        var vb = await ViewAsync(i.Dana.Client, b);
        Assert.Equal(LimitSeconds() + 60, L(vb, "elapsed_seconds"));
        Assert.True(B(vb, "over_limit"), "one minute over is over");
        Assert.Equal("breached", (await ClockAsync(fx, i.Org, b)).Status);
        var board = await RowsAsync(i.Ravi.Client, Query(Board, i.Site));
        Assert.Equal("true", R9Calc.S(RowOf(board, b), "overLimit"));
        Assert.Equal("false", R9Calc.S(RowOf(board, a), "overLimit"));
    }

    [Fact] // HCF-20-AC2: an open record read at 18:00:00 and 18:00:01: over_limit false then true (from instants at read), display 600 minutes both times, seconds 36000 then 36001
    public async Task HCF20_AC2_GivenOpenRecord_WhenReadAtLimitAndOneSecondAfter_ThenOnlyFlagDiffers()
    {
        var i = await ImpWorldAsync(fx, "20a2");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 18);
        var at = await ElapsedOkAsync(i.Ravi.Client, id);
        var rowAt = RowOf(await RowsAsync(i.Ravi.Client, Query(Board, i.Site)), id);
        Now = At(6, 15, 18).AddSeconds(1);
        var after = await ElapsedOkAsync(i.Ravi.Client, id);
        var rowAfter = RowOf(await RowsAsync(i.Ravi.Client, Query(Board, i.Site)), id);

        Assert.Equal(LimitSeconds(), L(at, "elapsed_seconds"));
        Assert.Equal(LimitSeconds() + 1, L(after, "elapsed_seconds"));
        Assert.False(B(at, "over_limit"));
        Assert.True(B(after, "over_limit"));
        Assert.Equal(LimitHours() * 60L, L(at, "elapsed_minutes"));
        Assert.Equal(LimitHours() * 60L, L(after, "elapsed_minutes"));
        Assert.Equal("false", R9Calc.S(rowAt, "overLimit"));
        Assert.Equal("true", R9Calc.S(rowAfter, "overLimit"));
        Assert.Equal(R9Calc.S(rowAt, "elapsedMinutes"), R9Calc.S(rowAfter, "elapsedMinutes"));
    }

    [Fact] // HCF-20-AC3: internal limit 12 drafted with a reason by one administrator, refused 409 approver_must_differ to the drafter, approved by the second; a record opened after shows 10 and 12 with the reason; at 10h30 over, internal not passed; at 12h01 internal passed
    public async Task HCF20_AC3_GivenLongerInternalLimit_WhenRecordRuns_ThenRegulatedFlagUnmoved()
    {
        var i = await ImpWorldAsync(fx, "20a3");
        var longer = LimitHours() + 2;
        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(i.Admin, InternalLimitKey, i.Site, longer, "Our written procedure sets 12"), "draft the internal limit"));
        // QA alignment (disclosed): the drafter approving their own setting is the generic 409 approver_must_differ (Run 12 PackSiteSettingService)
        await R9Calc.RefusedAsync(await ApproveSettingAsync(i.Admin, draft), 409, "approver_must_differ", null, "the drafter approves his own setting");
        await R9Calc.OkAsync(await ApproveSettingAsync(i.W.Ines, draft), "the second administrator approves");

        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var view = await ViewAsync(i.Dana.Client, id);
        Assert.Equal(LimitHours().ToString(System.Globalization.CultureInfo.InvariantCulture), V(view, "limit_hours_applied"));
        Assert.Equal(longer.ToString(System.Globalization.CultureInfo.InvariantCulture), V(view, "internal_limit_hours"));
        Assert.Equal("Our written procedure sets 12", V(view, "internal_limit_reason"));

        Now = At(6, 15, 8).AddHours(LimitHours()).AddMinutes(30);
        await InternalLimitJobAsync(i.Org, Now);
        var mid = await ViewAsync(i.Dana.Client, id);
        Assert.True(B(await ElapsedOkAsync(i.Dana.Client, id), "over_limit"), "10h30 is over the regulated limit");
        Assert.NotEqual(true, B(mid, "internal_limit_passed"));
        await InternalLimitJobAsync(i.Org, At(6, 15, 8).AddHours(longer).AddMinutes(1));
        Assert.True(B(await ViewAsync(i.Dana.Client, id), "internal_limit_passed"), "the internal limit passed at 12h01");
    }

    [Fact] // HCF-20-AC4: a non-strict hour clock (as every Fleet and Run 14 clock) still breaches at now == due; the healthcare template version is breach_strict, no other version of the organization is
    public async Task HCF20_AC4_GivenNonStrictHourClock_WhenSweptAtExactlyDue_ThenBreachedAsBefore()
    {
        var x = await CtxAsync(fx, "r13b-20a4", At(6, 15, 7, 55));
        var t = R1Id(await TemplateAsync(x.AdminA, Version(2, unit: "hours")));
        var wo = await OrderAsync(fx, x);
        var clock = R1Id(await StartOkAsync(x.AdminA, wo, t, At(6, 15, 8)));
        await HourJobAsync(x.Org, At(6, 15, 10));
        Assert.Equal("breached", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);

        var i = await ImpWorldAsync(fx, "20a4");
        var flags = await fx.AsAppAsync(i.Org, c => Sql.RowsAsync(c, """
            SELECT t.code, coalesce(to_jsonb(v)->>'breach_strict', 'missing') FROM app.clock_template_version v JOIN app.clock_template t ON t.org_id = v.org_id AND t.id = v.template_id
            """));
        Assert.Contains(flags, f => f == LimitClock + "|true");
        Assert.All(flags.Where(f => !f.StartsWith(LimitClock + "|", StringComparison.Ordinal)), f => Assert.EndsWith("|false", f));
    }

    private static Guid R1Id(System.Text.Json.Nodes.JsonObject o) => R9Calc.Id(o);

    [Fact] // HCF-20-AC4 (strict pin): the impairment clock swept at exactly due stays running; one second later it is breached
    public async Task HCF20_AC4_GivenStrictClock_WhenSweptAtDueAndOneSecondAfter_ThenBreachedOnlyAfter()
    {
        var i = await ImpWorldAsync(fx, "20a4s");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var due = At(6, 15, 8).AddHours(LimitHours());
        await HourJobAsync(i.Org, due);
        Assert.NotEqual("breached", (await ClockAsync(fx, i.Org, id)).Status);
        await HourJobAsync(i.Org, due.AddSeconds(1));
        Assert.Equal("breached", (await ClockAsync(fx, i.Org, id)).Status);
    }

    [Theory] // HCF-20-AC5: a rule and an AI caller drafting healthcare.internal_limit_hours are refused 403 and nothing is drafted
    [InlineData(ActorKind.Rule, "rule")]
    [InlineData(ActorKind.Ai, "ai")]
    public async Task HCF20_AC5_GivenRuleOrAi_WhenDraftingInternalLimit_ThenRefused(ActorKind kind, string source)
    {
        var i = await ImpWorldAsync(fx, "20a5" + source);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeServiceAsync(i.Org, kind, Guid.CreateVersion7(), source, "PackSiteSettingService", ["Draft"],
            new { siteId = i.Site, value = 12, reason = "Set by an automated caller", effectiveFrom = Dy(6, 15) }, strings: ["healthcare", InternalLimitKey]);
        Assert.True(ex is CodedException { Status: 403 }, $"{source} drafting the protected setting is refused 403: {R12Rec.Show(ex)}");
        Assert.Equal(0L, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.pack_site_setting WHERE setting_key = @k", ("k", InternalLimitKey)));
        Assert.True((await R12Rec.AuditSinceAsync(fx, i.Org, seq)).Any(r => r.Contains("|" + (kind == ActorKind.Ai ? "ai" : "rule") + "|", StringComparison.Ordinal)),
            "the refused actor is audited with its kind");
    }

    [Fact] // HCF-20-AC5 control: Tom (administrator) drafting for Alpha gets 200
    public async Task HCF20_AC5_Control_GivenAdministrator_WhenDrafting_Then200()
    {
        var i = await ImpWorldAsync(fx, "20a5c");
        await R9Calc.OkAsync(await DraftSettingAsync(i.Admin, InternalLimitKey, i.Site, LimitHours() + 2, "Our written procedure sets 12"), "the administrator drafts");
    }

    [Fact] // HCF-20 (negative, HR7): a longer internal limit with no reason is refused 422; a draft of 0 or a negative number is refused
    public async Task HCF20_GivenLongerLimitWithoutReasonOrNonPositive_WhenDrafted_Then422()
    {
        var i = await ImpWorldAsync(fx, "20neg");
        var noReason = await DraftSettingAsync(i.Admin, InternalLimitKey, i.Site, LimitHours() + 2, null);
        Assert.Equal(422, (int)noReason.StatusCode);
        Assert.Equal(422, (int)(await DraftSettingAsync(i.Admin, InternalLimitKey, i.Site, 0)).StatusCode);
        Assert.Equal(422, (int)(await DraftSettingAsync(i.Admin, InternalLimitKey, i.Site, -1)).StatusCode);
    }

    // ============================================================================ HCF-25

    [Fact] // HCF-25-AC1: fall-back night 00:30 CDT to 09:30 CST: 36000 s, 600 minutes, not over, stored from the instants (F1537: no calc_run)
    public async Task HCF25_AC1_GivenFallBackNight_WhenRestored_ThenTenHoursStoredFromInstants()
    {
        var (m, d) = FallBack();
        var i = await ImpWorldAsync(fx, "25a1", At(m, d, 0, 20));
        var start = At(m, d, 0, 30);
        var end = At(m, d, 9, 30);
        Assert.Equal(LimitSeconds(), (long)(end - start).TotalSeconds); // the scenario's own pin: 10 real hours across the change
        Now = start.AddMinutes(2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, start));
        Assert.Equal(0L, await CalcRunsAsync(fx, i.Org, id));
        Now = end.AddMinutes(2);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, id, RestoreBody(end)), "the restoration");
        var view = await ViewAsync(i.Dana.Client, id);
        Assert.Equal(LimitSeconds(), L(view, "elapsed_seconds"));
        Assert.Equal(LimitHours() * 60L, L(view, "elapsed_minutes") ?? L(await ElapsedOkAsync(i.Dana.Client, id), "elapsed_minutes"));
        Assert.False(B(view, "over_limit"));
        // F1537 (Developer ruling 3, RS, disclosed): no calc_run row at restoration (impairment_elapsed has no parameter set by design, one owner of
        // the limit); the stored elapsed_seconds and over_limit equal the arithmetic of the stored instants and the snapshotted limit
        Assert.Equal(LimitSeconds(), await StoredElapsedMatchesAsync(fx, i.Org, id));
        Assert.Equal(LimitHours().ToString(System.Globalization.CultureInfo.InvariantCulture), F((await RowAsync(fx, i.Org, id)).Fields, "limit_hours_applied"));
    }

    [Fact] // HCF-25-AC2: restored 18:00:01 is 36001 s over; the spring-forward record 00:30 CST to 10:30 CDT is 32400 s (9 hours) not over
    public async Task HCF25_AC2_GivenOneSecondOverAndSpringNight_WhenRestored_ThenOverAndNineHours()
    {
        var i = await ImpWorldAsync(fx, "25a2");
        Now = At(6, 15, 8, 2);
        var a = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 18, 2);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, a, RestoreBody(At(6, 15, 18).AddSeconds(1))), "restore one second over");
        var va = await ViewAsync(i.Dana.Client, a);
        Assert.Equal(LimitSeconds() + 1, L(va, "elapsed_seconds"));
        Assert.True(B(va, "over_limit"));

        var (m, d) = SpringForward();
        var start = At(m, d, 0, 30);
        var end = At(m, d, 10, 30);
        Assert.Equal(32400L, (long)(end - start).TotalSeconds);
        var j = await ImpWorldAsync(fx, "25a2s", start.AddMinutes(-10));
        Now = start.AddMinutes(2);
        var b = await OpenOkAsync(j.Dana.Client, OpenBody(j, start));
        Now = end.AddMinutes(2);
        await R9Calc.OkAsync(await RestoreAsync(j.Dana.Client, b, RestoreBody(end)), "restore the spring record");
        var vb = await ViewAsync(j.Dana.Client, b);
        Assert.Equal(32400L, L(vb, "elapsed_seconds"));
        Assert.False(B(vb, "over_limit"));
    }

    [Fact] // HCF-25-AC3: an open record read ten times at 12:30 and 12:31: 270 then 271 minutes on the board and the elapsed route; no calc_run until the restoration
    public async Task HCF25_AC3_GivenOpenRecord_WhenReadRepeatedly_ThenComputedAtReadNoCalcRun()
    {
        var i = await ImpWorldAsync(fx, "25a3");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        foreach (var (minute, expected) in new[] { (30, 270L), (31, 271L) })
        {
            Now = At(6, 15, 12, minute);
            for (var n = 0; n < 5; n++)
            {
                Assert.Equal(expected, L(await ElapsedOkAsync(i.Ravi.Client, id), "elapsed_minutes"));
                Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(RowOf(await RowsAsync(i.Ravi.Client, Query(Board, i.Site)), id), "elapsedMinutes"));
            }
        }

        Assert.Equal(0L, await CalcRunsAsync(fx, i.Org, id));
    }

    [Theory] // HCF-25-AC4: an AI or rule actor requesting an impairment_elapsed run through the calculation runner is refused 403 and no run is stored
    [InlineData(ActorKind.Ai)]
    [InlineData(ActorKind.Rule)]
    public async Task HCF25_AC4_GivenAiOrRule_WhenRequestingElapsedRun_ThenRefused(ActorKind kind)
    {
        var i = await ImpWorldAsync(fx, "25a4" + kind.ToString()[..2].ToLowerInvariant());
        var inputs = new Dictionary<string, JsonElement>
        {
            ["start_at"] = JsonSerializer.SerializeToElement(Iso(At(6, 15, 8))), ["end_at"] = JsonSerializer.SerializeToElement(Iso(At(6, 15, 18))),
        };
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(i.Org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = Guid.CreateVersion7();
            actor.ActorName = "QA " + kind;
            return await sp.GetRequiredService<ICalculationRunner>().RunAsync(new CalcRunRequest("impairment_elapsed", 1, inputs, At(6, 15, 18), i.Site, null, null, null, null));
        }));
        Assert.True(ex is CodedException { Status: 403 }, $"{kind}: refused 403, got {ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal(0L, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.calc_run WHERE calculation_name = 'impairment_elapsed'"));
    }

    [Fact] // HCF-25-AC5 (replay): two restoration calls with the same operation id: one restoration entry, the stored elapsed once (F1537); the second answers the first
    public async Task HCF25_AC5_GivenSameOperationTwice_WhenRestoring_ThenOneRestoration()
    {
        var i = await ImpWorldAsync(fx, "25a5");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 14, 2);
        var op = Guid.NewGuid().ToString();
        var both = await Task.WhenAll(RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 14)), op), RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 14)), op));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode || (int)r.StatusCode == 409, $"a replay answers the first or 409 in flight: {(int)r.StatusCode}"));
        Assert.True(both.Any(r => r.IsSuccessStatusCode), "one restoration succeeds");
        var again = await RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 14)), op);
        Assert.True(again.IsSuccessStatusCode, $"a later replay answers the first: {(int)again.StatusCode}");
        Assert.Single(await EntryRowsAsync(fx, i.Org, id, "restoration"));
        // F1537 (Developer ruling 3, disclosed): no calc_run at restoration; the stored values are the arithmetic of the stored instants, once
        Assert.Equal(6L * 3600, await StoredElapsedMatchesAsync(fx, i.Org, id));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, RestorationRecorded, id));
    }
}
