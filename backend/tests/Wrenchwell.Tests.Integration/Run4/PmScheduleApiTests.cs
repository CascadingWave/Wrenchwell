using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;
using static Wrenchwell.Tests.Integration.Run4.R2Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R2, PM schedule API (PMS-01 AC1/AC2/AC3/AC6, PMS-02 AC1/AC4/AC5/AC7, PMS-03 AC1/AC5/AC6/AC7, PMS-07 AC4/AC5/AC6, PMS-09 AC1/AC2/AC3/AC6,
/// PMS-15 AC4/AC5/AC6; asset PM tab; state table 6.1 negatives). Routes: Developer's R2 brief "Route contract"; helpers and assumptions B1-B5 in
/// <see cref="R2Pm"/>. Every write test checks "nothing stored" and the audit count on refusals.
/// R3-deferred (the generation worker, fork K31), recorded as TODO notes at the tests and never as skipped tests: PMS-01 AC4/AC5, PMS-02 AC6,
/// PMS-07 AC1-AC3 as real cycles and orders and AC4's open order, PMS-09 AC1 at scale 200 and its orders/cycles, AC4, AC5, PMS-15 AC1-AC3 as
/// non-generation. PMS-01 AC7 (320 px list) is R2b frontend. Red until the round exists.
/// </summary>
public sealed class PmScheduleApiTests(TestDatabase fx)
{
    private const string Key = "r4pm-api";
    private const string KeyB = "r4pm-orgb";

    private Task<Ctx> CtxAsync() => SetupAsync(fx, Key);

    private async Task<ApiClient> OrgBAsync() => (await SetupAsync(fx, KeyB)).Admin;

    private static async Task<Guid> CreatedIdAsync(ApiClient c, Dictionary<string, object?> input) => Id(await CreateOkAsync(c, input));

    // ============================================================================ PMS-01 AC1 create and its guards

    [Fact] // PM1 / PMS-01-AC1 positive: a valid definition answers 201 Draft, version 1, number PM- + 6 digits, lead time from rule data (14), job plan pinned, one created audit by the human actor
    public async Task PMS01_AC1_GivenValidDefinition_WhenCreated_Then201DraftVersion1NumberedAndAudited()
    {
        var c = await CtxAsync();
        var input = Input(c);

        var view = await CreateOkAsync(c.Admin, input);
        var id = Id(view);

        Assert.Equal(PmStates.Draft, (string?)view["state"]);
        Assert.Equal(1, (int)view["version"]!);
        Assert.Matches(@"^PM-\d{6}$", (string?)view["number"] ?? string.Empty);
        Assert.Equal((string?)input["name"], (string?)view["name"]);
        Assert.Equal(14, (int)view["leadTimeDays"]!); // rule data scheduling.pm lead_time_default_days
        Assert.Equal(c.JobPlan.ToString(), (string?)view["checklistTemplateId"]);
        Assert.False((bool)view["regulated"]!);
        Assert.Single(R1b.Items(view, "targets"));
        Assert.Single(TriggersOf(view));
        Assert.Equal("calendar", (string?)TriggersOf(view)[0]["kind"]);
        Assert.Empty(Instances(view)); // instances are created at activation (PM3)
        Assert.Contains("activate", Allowed(view));
        Assert.Equal(1L, await PmRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmCreated, id, AdminId(c)));
        Assert.Equal(AdminId(c).ToString(), (string?)view["createdBy"]);
    }

    [Fact] // PMS-01-AC1: two PMs get two different numbers (numbering sequence, never reused)
    public async Task PMS01_AC1_GivenTwoPms_WhenCreated_ThenNumbersDiffer()
    {
        var c = await CtxAsync();

        var a = await CreateOkAsync(c.Admin, Input(c));
        var b = await CreateOkAsync(c.Admin, Input(c));

        Assert.NotEqual((string?)a["number"], (string?)b["number"]);
    }

    public static TheoryData<string, string> MissingParts => new()
    {
        { "no trigger", "triggers" },
        { "no target", "targets" },
        { "no job plan pin", "checklistTemplateId" },
        { "no work order type", "workOrderTypeId" },
        { "no priority", "priorityId" },
    };

    [Theory] // PMS-01-AC1 / PM1 guards: a save with no trigger, no target (no asset and no class), no job plan pin, no type or no priority is refused 422 on the field, nothing stored, no audit
    [MemberData(nameof(MissingParts))]
    public async Task PMS01_AC1_GivenMissingRequiredPart_WhenSaved_Then422NothingStoredNoAudit(string label, string field)
    {
        var c = await CtxAsync();
        var input = Input(c);
        switch (field)
        {
            case "triggers": input["triggers"] = new List<Dictionary<string, object?>>(); break;
            case "targets": input["targets"] = new List<Dictionary<string, object?>>(); break;
            case "checklistTemplateId": input["checklistTemplateId"] = null; input["workOrderTemplateId"] = null; break;
            default: input[field] = null; break;
        }

        var id = R3.NewId();

        await FieldErrorAsync(await CreateAsync(c.Admin, input, id), label, field == "checklistTemplateId" ? new[] { "checklistTemplateId", "workOrderTemplateId", "jobPlan" } : new[] { field });
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmCreated, id));
    }

    [Fact] // PMS-01-AC1: a name already used by a live PM (case-insensitive) is refused (409 pm_name_taken or 422 name), nothing stored; the same name is free again once the first PM is Retired
    public async Task PMS01_AC1_GivenNameOfLivePm_WhenSaved_ThenRefusedUntilFirstRetired()
    {
        var c = await CtxAsync();
        var name = Unique("Chiller quarterly");
        var first = await ActiveAsync(c, Input(c, name));
        var id = R3.NewId();

        await NameTakenAsync(await CreateAsync(c.Admin, Input(c, name.ToUpperInvariant()), id), "duplicate name");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await PmRowsByNameAsync(fx, c.Org, name));

        await R1b.OkAsync(await RetireAsync(c.Admin, Id(first)), "retire the first");
        await CreateOkAsync(c.Admin, Input(c, name)); // unique among non-retired only
    }

    [Theory] // checklist floor (name): too short (2), too long (201), whitespace only, missing -> 422 on name; nothing stored
    [InlineData("ab")]
    [InlineData("LONG")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task PMS01_AC1_GivenInvalidName_WhenSaved_Then422Name(string? name)
    {
        var c = await CtxAsync();
        var input = Input(c);
        input["name"] = name == "LONG" ? new string('n', 201) : name;
        var id = R3.NewId();

        await FieldErrorAsync(await CreateAsync(c.Admin, input, id), $"name '{name}'", "name");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Fact] // checklist floor: name of exactly 3 and exactly 200 characters is accepted (boundary control)
    public async Task PMS01_AC1_GivenNameAtBoundaries_WhenSaved_ThenCreated()
    {
        var c = await CtxAsync();
        var tag = Guid.NewGuid().ToString("N");

        await CreateOkAsync(c.Admin, Input(c, tag[..3]));
        await CreateOkAsync(c.Admin, Input(c, (tag + new string('x', 200))[..200]));
    }

    [Fact] // checklist floor (malformed): a body without "schedule" or with a non-object schedule is refused 400/422 and stores nothing
    public async Task PMS01_AC1_GivenMalformedBody_WhenPosted_Then400Or422()
    {
        var c = await CtxAsync();
        var id = R3.NewId();

        foreach (var body in new object[] { new { id }, new Dictionary<string, object?> { ["id"] = id, ["schedule"] = "not an object" } })
        {
            var res = await c.Admin.PostAsync(Pm, body);
            Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"malformed: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Fact] // checklist floor (unauthorized): every PM route refuses an unauthenticated call with 401
    public async Task PMS01_GivenNoSession_WhenCallingPmRoutes_Then401()
    {
        var c = await CtxAsync();
        var anon = new ApiClient(fx.Api);
        var any = R3.NewId();

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Pm}?state=&q="));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await CreateAsync(anon, Input(c)));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Pm}/{any}"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await PutAsync(anon, any, Input(c), 1));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Pm}/{any}/activate", new { rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Pm}/{any}/suspend", new { reason = "x", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Pm}/{any}/resume", new { reason = "x", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Pm}/{any}/retire-check"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Pm}/{any}/retire", new { reason = "x", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Pm}/{any}/proposals", new { reason = "x", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Proposals}?state=proposed"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Proposals}/{any}"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await DecideAsync(anon, any, true));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await WithdrawAsync(anon, any));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await PreviewAsync(anon, c.Site, [Trigger(Monthly(Today))], Today));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await AssetPmAsync(anon, c.X.PlainAsset));
    }

    [Fact] // spec 2.6: a PUT with a stale row version answers 412 (or 409) and changes nothing
    public async Task PMS01_GivenStaleRowVersion_WhenEdited_Then412AndUnchanged()
    {
        var c = await CtxAsync();
        var view = await CreateOkAsync(c.Admin, Input(c));
        var id = Id(view);
        var input = InputOf(view);
        await R1b.OkAsync(await EditAsync(c.Admin, id, i => i["estimatedHours"] = 2.0m), "first edit");
        input["estimatedHours"] = 9.0m;

        await StaleAsync(await PutAsync(c.Admin, id, input, Rv(view)), "stale edit");

        Assert.Equal(2.0m, (decimal)(await ViewAsync(c.Admin, id))["estimatedHours"]!);
    }

    // ============================================================================ PMS-01 AC2 regulated attributes

    [Fact] // PMS-01-AC2: regulated without hard maximum, citation and effective date is refused naming all three; nothing stored, no audit
    public async Task PMS01_AC2_GivenRegulatedWithoutItsAttributes_WhenSaved_Then422NamingEach()
    {
        var c = await CtxAsync();
        var input = Input(c);
        input["regulated"] = true;
        var id = R3.NewId();

        var text = await FieldErrorAsync(await CreateAsync(c.Admin, input, id), "regulated without attributes", "hardMaxValue", "hardMax");
        foreach (var f in new[] { "sourceCitation", "intervalEffectiveDate" })
            Assert.Contains(f, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmCreated, id));
    }

    [Fact] // PMS-01-AC2: with the three attributes on a fixed calendar trigger the regulated PM saves as version 1; created audited with actor kind user (human) and the attributes are stored
    public async Task PMS01_AC2_GivenRegulatedWithAttributes_WhenSaved_ThenVersion1AuditedHuman()
    {
        var c = await CtxAsync();

        var view = await CreateOkAsync(c.Admin, Regulated(Input(c)));
        var id = Id(view);

        Assert.True((bool)view["regulated"]!);
        Assert.Equal(1, (int)view["version"]!);
        Assert.Equal(12, (int)view["hardMaxValue"]!);
        Assert.Equal("months", (string?)view["hardMaxUnit"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)view["sourceCitation"]));
        Assert.Equal(Today, ParseDay(view["intervalEffectiveDate"]));
        Assert.False((bool)view["modeFloating"]!);
        Assert.Equal(PmEarlyCompletionRules.FromPreviousDue, (string?)view["earlyCompletionRule"]); // default for regulated (spec 4.1, D11)
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmCreated, id, AdminId(c), "user"));
        var row = await PmRowAsync(fx, c.Org, id);
        Assert.True((bool)row["regulated"]!);
        Assert.Equal(12, (int)row["hard_max_value"]!);
    }

    // ============================================================================ PMS-01 AC6 permission, site and tenant isolation

    [Fact] // PMS-01-AC6: a Technician posting a PM gets 403 and nothing is stored; a Planner of Site A opening a PM that targets only Site B gets 404; a user of organization B gets 404; controls: the admin reads both
    public async Task PMS01_AC6_GivenTechnicianSitePlannerAndOrgB_WhenCreatingOrOpening_Then403Or404()
    {
        var c = await CtxAsync();
        var tec = await UserAsync(fx, c, "TEC", "pmtec", c.Site);
        var planner = await UserAsync(fx, c, "PLN", "pmplna", c.Site);
        var siteB = await CreatedIdAsync(c.Admin, Input(c, targets: [AssetTarget(c.X.Site2Asset, c.Site2)]));
        var siteA = await CreatedIdAsync(c.Admin, Input(c));
        var id = R3.NewId();

        await ForbiddenAsync(await CreateAsync(tec.Client, Input(c), id), "technician create");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));

        var hidden = await NotFoundAsync(await GetAsync(planner.Client, siteB), "planner opens a Site B PM");
        Assert.DoesNotContain("Second Depot", hidden, StringComparison.Ordinal);
        await NotFoundAsync(await GetAsync(await OrgBAsync(), siteA), "org B opens A's PM");
        await NotFoundAsync(await PutAsync(await OrgBAsync(), siteA, Input(c), 1), "org B edits A's PM");

        await ViewAsync(planner.Client, siteA); // control: in-site PM visible to the planner
        await ViewAsync(c.Admin, siteB);        // control: the admin (all sites) sees the Site B PM
        Assert.DoesNotContain(await ListAsync(planner.Client), s => (string?)s["id"] == siteB.ToString());
    }

    // ============================================================================ PMS-02 AC1 preview, AC4 regulated floating, AC5 invalid trigger, AC7 permission

    [Fact] // PMS-02-AC1 through the API: monthly fixed anchored 31 Jan 2027 previewed from 1 Feb 2027 at a Chicago site: 28 Feb, 31 Mar, 30 Apr, 31 May, 30 Jun, 31 Jul, with the site zone label
    public async Task PMS02_AC1_GivenMonthEndAnchor_WhenPreviewed_ThenSixClampedDatesWithSiteZone()
    {
        var c = await CtxAsync();

        var result = await R1b.OkAsync(await PreviewAsync(c.Admin, c.Site, [Trigger(Monthly(new DateOnly(2027, 1, 31)))], new DateOnly(2027, 2, 1), 6), "preview");

        Assert.Equal(Chicago, (string?)result["siteTimeZone"]);
        var dues = R1b.Items(result, "dues").Select(d => ParseDay(d["effectiveDue"])).ToArray();
        Assert.Equal(new[] { new DateOnly(2027, 2, 28), new DateOnly(2027, 3, 31), new DateOnly(2027, 4, 30), new DateOnly(2027, 5, 31), new DateOnly(2027, 6, 30), new DateOnly(2027, 7, 31) }, dues);
    }

    [Fact] // PMS-02-AC1: without a count the preview is the "Next 6 due dates"; the annual trigger anchored 29 Feb 2028 shows 28 Feb 2029 and 28 Feb 2030
    public async Task PMS02_AC1_GivenAnnualLeapAnchorAndNoCount_WhenPreviewed_ThenSixDatesAndFeb28()
    {
        var c = await CtxAsync();

        var result = await R1b.OkAsync(await PreviewAsync(c.Admin, c.Site, [Trigger(Cal(1, "years", "fixed", new DateOnly(2028, 2, 29)))], new DateOnly(2028, 3, 1)), "preview");

        var dues = R1b.Items(result, "dues").Select(d => ParseDay(d["effectiveDue"])).ToArray();
        Assert.Equal(6, dues.Length);
        Assert.Equal(new DateOnly(2029, 2, 28), dues[0]);
        Assert.Equal(new DateOnly(2030, 2, 28), dues[1]);
        Assert.Equal(new DateOnly(2032, 2, 29), dues[3]);
    }

    [Fact] // PMS-02-AC5: the preview of an invalid trigger (interval 0) answers 422 and shows nothing; a preview at a site outside the caller's sites answers 404
    public async Task PMS02_AC5_GivenInvalidTriggerOrOutOfSite_WhenPreviewed_Then422Or404()
    {
        var c = await CtxAsync();
        var plannerB = await UserAsync(fx, c, "PLN", "pmplnb", c.Site2);

        var text = await FieldErrorAsync(await PreviewAsync(c.Admin, c.Site, [Trigger(Cal(0, "months", "fixed", Today))], Today), "preview interval 0", "interval", "triggers");
        Assert.DoesNotContain("\"dues\":[{", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        await NotFoundAsync(await PreviewAsync(plannerB.Client, c.Site, [Trigger(Monthly(Today))], Today), "preview at a site outside the caller's sites");
    }

    [Fact] // PMS-02-AC4: a regulated PM with a floating trigger is refused 422 on triggers (rule regulated_floating_allowed false), nothing stored, no audit
    public async Task PMS02_AC4_GivenRegulatedFloating_WhenSaved_Then422Triggers()
    {
        var c = await CtxAsync();
        var input = Regulated(Input(c, triggers: [Trigger(Cal(30, "days", "floating", null))]));
        var id = R3.NewId();

        await FieldErrorAsync(await CreateAsync(c.Admin, input, id), "regulated floating", "triggers", "mode");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmCreated, id));
    }

    [Fact] // PMS-02-AC4: switching an Active regulated PM to non-regulated (and so floating) directly is refused 409 pm_proposal_required (PMS-13 only); the flag stays on
    public async Task PMS02_AC4_GivenActiveRegulated_WhenSwitchedToNonRegulatedDirectly_Then409ProposalRequired()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));

        await CodeAsync(await EditAsync(c.Admin, id, i =>
        {
            i["regulated"] = false;
            CalendarOf(Triggers(i)[0])["mode"] = "floating";
            CalendarOf(Triggers(i)[0])["anchorDate"] = null;
        }), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "direct un-regulate");

        Assert.True((bool)(await PmRowAsync(fx, c.Org, id))["regulated"]!);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    public static TheoryData<string, int, string, string, bool, int[]?> InvalidCalendars => new()
    {
        // label, n, unit, mode, has anchor, weekdays
        { "interval zero", 0, "months", "fixed", true, null },
        { "interval negative", -2, "weeks", "fixed", true, null },
        { "interval above max_interval_count", 3651, "days", "floating", false, null },
        { "unknown unit", 1, "fortnights", "fixed", true, null },
        { "fixed without anchor", 1, "months", "fixed", false, null },
        { "weekday pattern with no weekday", 1, "weeks", "fixed", true, [] },
    };

    [Theory] // PMS-02-AC5: interval zero, negative, above the rule maximum, an unknown unit, fixed without anchor, a weekday pattern with no weekday: 422 on the trigger, nothing stored
    [MemberData(nameof(InvalidCalendars))]
    public async Task PMS02_AC5_GivenInvalidCalendarTrigger_WhenSaved_Then422(string label, int n, string unit, string mode, bool anchor, int[]? weekdays)
    {
        var c = await CtxAsync();
        var id = R3.NewId();

        await FieldErrorAsync(await CreateAsync(c.Admin, Input(c, triggers: [Trigger(Cal(n, unit, mode, anchor ? Today : null, weekdays: weekdays))]), id), label,
            "triggers", "interval", "unit", "anchor", "weekdays");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Fact] // PMS-02-AC7: a user without scheduling.edit (Auditor) editing a trigger gets 403, a user of organization B gets 404; no scheduling.pmtrigger.edited and the interval is unchanged
    public async Task PMS02_AC7_GivenNoEditOrOtherOrg_WhenTriggerEdited_Then403Or404AndNoAudit()
    {
        var c = await CtxAsync();
        var aud = await UserAsync(fx, c, "AUD", "pmaud", c.Site);
        var id = Id(await ActiveAsync(c));

        await ForbiddenAsync(await EditAsync(aud.Client, id, i => CalendarOf(Triggers(i)[0])["intervalN"] = 2), "auditor edits trigger");
        await NotFoundAsync(await EditAsync(await OrgBAsync(), id, i => CalendarOf(Triggers(i)[0])["intervalN"] = 2, reader: c.Admin), "org B edits trigger");

        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerEdited, id));
        Assert.Equal(1, (int)TriggersOf(await ViewAsync(c.Admin, id))[0]["calendar"]!["intervalN"]!);
    }

    // ============================================================================ PMS-03 AC1 instance dues, AC5 direct change refused, AC6 invalid maximum, AC7 isolation

    [Fact] // PMS-03-AC1 at activation: a regulated annual PM anchored today+20 with a 12-month maximum: next due today+20, latest allowed activation + 12 months (distinct), effective = the earlier, site zone label; list shows both
    public async Task PMS03_AC1_GivenRegulatedAnnual_WhenActivated_ThenLatestAllowedDistinctAndEffectiveEarlier()
    {
        var c = await CtxAsync();
        var anchor = Today.AddDays(20);
        var name = Unique("Hoist annual");

        var view = await ActiveRegulatedAsync(fx, c, Regulated(Input(c, name, triggers: [Trigger(Cal(1, "years", "fixed", anchor))])));
        var inst = Instances(view).Single();

        Assert.Equal(PmStates.Active, (string?)view["state"]);
        Assert.Equal(anchor, DayOf(inst["nextDueLocalDate"]));
        Assert.Equal(Today.AddMonths(12), DayOf(inst["hardMaxDueLocalDate"]));
        Assert.Equal(anchor, DayOf(inst["effectiveDueLocalDate"]));
        Assert.Equal(Chicago, (string?)inst["siteTzId"]);
        var row = Assert.Single(await ListAsync(c.Admin, PmStates.Active, name));
        Assert.Equal(anchor, DayOf(row["nextDue"]));
        Assert.Equal(Today.AddMonths(12), DayOf(row["latestAllowed"]));
        Assert.Equal(Chicago, (string?)row["nextDueTimeZone"]);
        Assert.True((bool)row["regulated"]!);
    }

    [Fact] // PMS-03-AC1 / E14: the target may never be later than the maximum: anchored beyond the 12-month maximum, the effective due is the latest allowed date
    public async Task PMS03_AC1_GivenAnchorBeyondMaximum_WhenActivated_ThenEffectiveIsLatestAllowed()
    {
        var c = await CtxAsync();
        var anchor = Today.AddMonths(13);

        var inst = Instances(await ActiveRegulatedAsync(fx, c, Regulated(Input(c, triggers: [Trigger(Cal(1, "years", "fixed", anchor))])))).Single();

        Assert.Equal(anchor, DayOf(inst["nextDueLocalDate"]));
        Assert.Equal(Today.AddMonths(12), DayOf(inst["hardMaxDueLocalDate"]));
        Assert.Equal(Today.AddMonths(12), DayOf(inst["effectiveDueLocalDate"]));
    }

    [Fact] // PMS-03-AC5: an editor extending the hard maximum of an Active regulated PM directly gets 409 pm_proposal_required; nothing applies, the maximum in force is unchanged, no edited audit
    public async Task PMS03_AC5_GivenActiveRegulated_WhenMaximumExtendedDirectly_Then409AndUnchanged()
    {
        var c = await CtxAsync();
        var view = await ActiveRegulatedAsync(fx, c);
        var id = Id(view);

        await CodeAsync(await EditAsync(c.Admin, id, i => i["hardMaxValue"] = 18), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "direct maximum change");

        var after = await ViewAsync(c.Admin, id);
        Assert.Equal(12, (int)after["hardMaxValue"]!);
        Assert.Equal(1, (int)after["version"]!);
        Assert.Equal(Rv(view), Rv(after));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        // CSV import case (PMS-18) is R4; the AI case is PmChangeControlTests.PMS01_AC3_GivenAiActor...
    }

    public static TheoryData<string, int, string, int, string, int[]?, string[]> InvalidMaximums => new()
    {
        // label, max value, max unit, trigger n, trigger unit, season, fields
        { "maximum zero", 0, "months", 1, "months", null, ["hardMaxValue", "hardMax"] },
        { "maximum negative", -6, "months", 1, "months", null, ["hardMaxValue", "hardMax"] },
        { "maximum shorter than the trigger interval (6 months vs annual)", 6, "months", 1, "years", null, ["hardMaxValue", "hardMax", "triggers"] },
        { "season June-August cannot satisfy 6 months (PMS-15)", 6, "months", 1, "months", [6, 7, 8], ["seasonMonths"] },
    };

    [Theory] // PMS-03-AC6: a maximum of zero or negative, shorter than the trigger interval, or a season that cannot satisfy it is refused with a message naming the conflict; nothing stored
    [MemberData(nameof(InvalidMaximums))]
    public async Task PMS03_AC6_GivenInvalidMaximum_WhenSaved_Then422NamingConflict(string label, int max, string maxUnit, int n, string unit, int[]? season, string[] fields)
    {
        var c = await CtxAsync();
        var input = Regulated(Input(c, triggers: [Trigger(Cal(n, unit, "fixed", Today.AddDays(10)))]), max, maxUnit);
        input["seasonMonths"] = season;
        var id = R3.NewId();

        var text = await FieldErrorAsync(await CreateAsync(c.Admin, input, id), label, fields);
        var errors = (JsonNode.Parse(text) as JsonObject)!["errors"]!.AsObject();
        Assert.All(errors, e => Assert.False(string.IsNullOrWhiteSpace(e.Value?.ToJsonString().Trim('"', '[', ']'))));
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Fact] // PMS-03-AC7: a Planner without scheduling.approve approving a hard-maximum proposal gets 403 and the proposal stays Proposed; a user of organization B gets 404 on the PM and the proposal
    public async Task PMS03_AC7_GivenPlannerOrOrgB_WhenApprovingOrReading_Then403Or404AndUnchanged()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "pmplnap", c.Site);
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var proposal = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));
        var orgB = await OrgBAsync();

        await ForbiddenAsync(await DecideAsync(planner.Client, proposal, true), "planner approves");
        await NotFoundAsync(await GetAsync(orgB, id), "org B reads the PM");
        await NotFoundAsync(await orgB.GetAsync($"{Proposals}/{proposal}"), "org B reads the proposal");
        await NotFoundAsync(await DecideAsync(orgB, proposal, true), "org B approves");

        Assert.Equal(PmProposalStates.Proposed, await ProposalStateAsync(fx, c.Org, proposal));
        Assert.Equal(12, (int)(await ViewAsync(c.Admin, id))["hardMaxValue"]!);
    }

    // ============================================================================ PMS-07 triggers: add, edit, remove, last one, permission

    [Fact] // spec 4.2 pm_trigger: adding a trigger audits scheduling.pmtrigger.added, changing its interval audits scheduling.pmtrigger.edited (non-regulated, direct)
    public async Task PMS07_GivenNonRegulatedPm_WhenTriggerAddedThenEdited_ThenAddedAndEditedAudited()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveAsync(c));

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => Triggers(i).Add(Trigger(Cal(30, "days", "fixed", Today.AddDays(3))))), "add trigger");
        Assert.Equal(2, TriggersOf(await ViewAsync(c.Admin, id)).Count(t => (bool)t["active"]!));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerAdded, id));

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => CalendarOf(Triggers(i)[1])["intervalN"] = 45), "edit trigger");
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerEdited, id));
        Assert.Contains(TriggersOf(await ViewAsync(c.Admin, id)), t => (int?)t["calendar"]?["intervalN"] == 45);
    }

    [Fact] // PMS-07-AC4: removing the second of two triggers is audited scheduling.pmtrigger.removed, the trigger row is kept inactive (never deleted), and the next due uses only the remaining trigger
    public async Task PMS07_AC4_GivenTwoTriggers_WhenSecondRemoved_ThenAuditedKeptInactiveAndNextDueFromRemaining()
    {
        var c = await CtxAsync();
        var first = Today.AddDays(20);
        var second = Today.AddDays(5);
        var view = await ActiveAsync(c, Input(c, triggers: [Trigger(Monthly(first)), Trigger(Cal(30, "days", "fixed", second))]));
        var id = Id(view);
        Assert.Equal(second, DayOf(Instances(view).Single()["effectiveDueLocalDate"])); // earliest wins (PMS-07 OR)

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => Triggers(i)[1]["active"] = false), "remove second trigger");

        var after = await ViewAsync(c.Admin, id);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerRemoved, id));
        Assert.Equal(2L, await TriggerRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await TriggerRowsAsync(fx, c.Org, id, active: false));
        Assert.Equal(first, DayOf(Instances(after).Single()["effectiveDueLocalDate"]));
        // R3 TODO (PMS-07-AC4): an open order fired by the removed trigger and its cycle row stay unchanged.
    }

    [Fact] // PMS-07-AC5: removing the only trigger (inactive, or an empty list) is refused 422 on triggers ("a PM needs at least one trigger"); nothing changes, no removed audit
    public async Task PMS07_AC5_GivenOneTrigger_WhenRemoved_Then422AndUnchanged()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveAsync(c));

        await FieldErrorAsync(await EditAsync(c.Admin, id, i => Triggers(i)[0]["active"] = false), "deactivate last trigger", "triggers");
        await FieldErrorAsync(await EditAsync(c.Admin, id, i => i["triggers"] = new List<Dictionary<string, object?>>()), "empty trigger list", "triggers");

        Assert.Equal(1L, await TriggerRowsAsync(fx, c.Org, id, active: true));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerRemoved, id));
    }

    [Fact] // PMS-07-AC6 (permission part): a user without scheduling.edit adding or removing a trigger gets 403, a user of organization B gets 404; the trigger set is unchanged
    public async Task PMS07_AC6_GivenNoEditOrOtherOrg_WhenTriggersChanged_Then403Or404()
    {
        var c = await CtxAsync();
        var aud = await UserAsync(fx, c, "AUD", "pmaud7", c.Site);
        var id = Id(await ActiveAsync(c, Input(c, triggers: [Trigger(Monthly(Today.AddDays(9))), Trigger(Cal(30, "days", "fixed", Today.AddDays(4)))])));

        await ForbiddenAsync(await EditAsync(aud.Client, id, i => Triggers(i).Add(Trigger(Monthly(Today.AddDays(2))))), "auditor adds");
        await ForbiddenAsync(await EditAsync(aud.Client, id, i => Triggers(i)[1]["active"] = false), "auditor removes");
        await NotFoundAsync(await EditAsync(await OrgBAsync(), id, i => Triggers(i)[1]["active"] = false, reader: c.Admin), "org B removes");

        Assert.Equal(2L, await TriggerRowsAsync(fx, c.Org, id, active: true));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerAdded, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerRemoved, id));
        // the hard maximum as an implicit trigger (PMS-07-AC6 first half) is PmCalendarTests F26; the cycle's fired_by hard_max is R3.
    }

    // ============================================================================ PMS-09 class and location targets

    [Fact] // PMS-09-AC1: a PM targeting a class of 5 live assets gets 5 independent instances at activation (one per asset, own next due), each audited scheduling.pminstance.created, and one activated event
    public async Task PMS09_AC1_GivenClassOfFive_WhenActivated_ThenFiveIndependentInstances()
    {
        var c = await CtxAsync();
        var (cls, assets) = await ClassWithAssetsAsync(fx, c, 5, c.X.S.Room1);
        var anchor = Today.AddDays(12);

        var view = await ActiveAsync(c, Input(c, targets: [ClassTarget(cls, c.Site)], triggers: [Trigger(Monthly(anchor))]));
        var id = Id(view);

        var instances = Instances(view);
        Assert.Equal(5, instances.Length);
        Assert.Equal(assets.Select(a => a.ToString()).Order().ToArray(), instances.Select(i => (string)i["assetId"]!).Order().ToArray());
        Assert.Equal(5, instances.Select(i => (string?)i["id"]).Distinct().Count());
        Assert.All(instances, i => Assert.Equal(anchor, DayOf(i["nextDueLocalDate"])));
        Assert.All(instances, i => Assert.Equal(c.Site.ToString(), (string?)i["siteId"]));
        Assert.Equal(5L, await InstanceRowsAsync(fx, c.Org, id));
        Assert.Equal(5L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCreated, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmActivated, id));
        // R3 TODO (PMS-09-AC1): 200 assets -> 200 instances and orders, one pm_cycle row per instance per cycle, no duplicate on a second sweep.
    }

    [Fact] // PMS-09 / spec 4.2 (brief): a class target covers the class and its subclasses, live assets only: 2 members + 1 subclass member = 3 instances; a retired member gets none
    public async Task PMS09_AC1_GivenClassWithSubclassAndRetiredMember_WhenActivated_ThenLiveMembersOfClassTree()
    {
        var c = await CtxAsync();
        var (cls, members) = await ClassWithAssetsAsync(fx, c, 3, c.X.S.Room1);
        var (sub, subMembers) = await ClassWithAssetsAsync(fx, c, 1, c.X.S.Room2);
        await SubclassAsync(fx, sub, cls);
        await AssetStatusAsync(fx, members[2], "retired");

        var view = await ActiveAsync(c, Input(c, targets: [ClassTarget(cls, c.Site)]));

        var assets = Instances(view).Select(i => Guid.Parse((string)i["assetId"]!)).Order().ToArray();
        Assert.Equal(new[] { members[0], members[1], subMembers[0] }.Order().ToArray(), assets);
    }

    [Fact] // brief / spec 4.2: a location target covers live assets at that node and below: 2 at the node + 1 in a child node = 3 instances
    public async Task PMS09_GivenLocationTarget_WhenActivated_ThenAssetsAtNodeAndBelow()
    {
        var c = await CtxAsync();
        var node = await fx.LocationAsync(c.Org, c.Site, Unique("Boiler house"));
        var child = await fx.LocationAsync(c.Org, node, Unique("Boiler room"));
        var a1 = await AssetAsync(c, c.X.S.PumpClass, node);
        var a2 = await AssetAsync(c, c.X.S.MotorClass, node);
        var a3 = await AssetAsync(c, c.X.S.PumpClass, child);

        var view = await ActiveAsync(c, Input(c, targets: [LocationTarget(node, c.Site)]));

        Assert.Equal(new[] { a1, a2, a3 }.Order().ToArray(), Instances(view).Select(i => Guid.Parse((string)i["assetId"]!)).Order().ToArray());
    }

    [Fact] // PMS-09-AC2: a non-regulated class PM's priority changed by a scheduling.edit holder applies directly, audited scheduling.pmschedule.edited ONCE for the PM with before and after; instances untouched
    public async Task PMS09_AC2_GivenNonRegulatedClassPm_WhenPriorityChanged_ThenEditedOnceWithBeforeAfter()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "pmpln9", c.Site);
        var (cls, _) = await ClassWithAssetsAsync(fx, c, 3, c.X.S.Room1);
        var id = Id(await ActiveAsync(c, Input(c, targets: [ClassTarget(cls, c.Site)])));

        await R1b.OkAsync(await EditAsync(planner.Client, id, i => i["priorityId"] = c.X.PrioUrgent), "planner edits priority");

        Assert.Equal(c.X.PrioUrgent.ToString(), (string?)(await ViewAsync(c.Admin, id))["priorityId"]);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.PmEdited, id);
        Assert.Contains(c.X.PrioRoutine.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(c.X.PrioUrgent.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3L, await InstanceRowsAsync(fx, c.Org, id));
        // R3 TODO (PMS-09-AC2 / PMS-13-AC1): open orders keep their priority with a change notice; only future orders use the new one.
    }

    [Fact] // PMS-09-AC3: changing the hard maximum of a regulated class PM directly is 409 pm_proposal_required; through PMS-13 it is ONE proposal for the PM (not one per instance)
    public async Task PMS09_AC3_GivenRegulatedClassPm_WhenMaximumChanged_ThenOneProposalNothingApplied()
    {
        var c = await CtxAsync();
        var (cls, _) = await ClassWithAssetsAsync(fx, c, 4, c.X.S.Room1);
        var id = Id(await ActiveRegulatedAsync(fx, c, Regulated(Input(c, targets: [ClassTarget(cls, c.Site)]))));

        await CodeAsync(await EditAsync(c.Admin, id, i => i["hardMaxValue"] = 18), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "class-wide maximum edit");
        await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18);

        Assert.Equal(1L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(12, (int)(await ViewAsync(c.Admin, id))["hardMaxValue"]!);
        Assert.Equal(4L, await InstanceRowsAsync(fx, c.Org, id));
    }

    [Fact] // PMS-09-AC6: a Planner with scheduling.create at Site A only saving a class target at Site B is refused 403, nothing stored; a user of organization B gets 404
    public async Task PMS09_AC6_GivenPlannerOfSiteA_WhenClassTargetAtSiteB_Then403NothingStored()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "pmplnc", c.Site);
        var (cls, _) = await ClassWithAssetsAsync(fx, c, 2, c.X.S.Site2Room);
        var id = R3.NewId();

        await ForbiddenAsync(await CreateAsync(planner.Client, Input(c, targets: [ClassTarget(cls, c.Site2)]), id), "planner A targets class at site B");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));

        var adminPm = Id(await ActiveAsync(c, Input(c, targets: [ClassTarget(cls, c.Site2)])));
        await NotFoundAsync(await GetAsync(await OrgBAsync(), adminPm), "org B reads");
    }

    [Fact] // PMS-09-AC6 / spec 2.1: a PM targeting Site A and Site B assets is visible to a Site A planner with ONLY the Site A target and instance; counts exclude Site B; the admin sees both
    public async Task PMS09_AC6_GivenTwoSitePm_WhenSiteAPlannerReads_ThenOutOfSiteTargetsAndInstancesOmitted()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "pmplnd", c.Site);
        var assetA = await AssetAsync(c, c.X.S.PumpClass, c.X.S.Room1);
        var assetB = await AssetAsync(c, c.X.S.PumpClass, c.X.S.Site2Room);
        var name = Unique("Two-site PM");
        var id = Id(await ActiveAsync(c, Input(c, name, targets: [AssetTarget(assetA, c.Site), AssetTarget(assetB, c.Site2)])));

        var mine = await ViewAsync(planner.Client, id);
        var all = await ViewAsync(c.Admin, id);

        Assert.Equal(new[] { assetA.ToString() }, Instances(mine).Select(i => (string)i["assetId"]!).ToArray());
        Assert.All(R1b.Items(mine, "targets"), t => Assert.Equal(c.Site.ToString(), (string?)t["siteId"]));
        Assert.Equal(2, Instances(all).Length);
        Assert.Equal(1, (int)Assert.Single(await ListAsync(planner.Client, null, name))["targetCount"]!);
        Assert.Equal(2, (int)Assert.Single(await ListAsync(c.Admin, null, name))["targetCount"]!);
        await NotFoundAsync(await AssetPmAsync(planner.Client, assetB), "asset tab of an out-of-site asset");
    }

    // ============================================================================ PMS-15 season window

    [Fact] // PMS-15-AC4: a regulated PM whose window (June-August) can never satisfy its 6-month maximum is refused 422 on seasonMonths with a message naming the conflict; nothing stored
    public async Task PMS15_AC4_GivenRegulatedImpossibleWindow_WhenSaved_Then422SeasonMonths()
    {
        var c = await CtxAsync();
        var input = Regulated(Input(c, triggers: [Trigger(Monthly(Today.AddDays(3)))]), 6, "months");
        input["seasonMonths"] = new[] { 6, 7, 8 };
        var id = R3.NewId();

        var text = await FieldErrorAsync(await CreateAsync(c.Admin, input, id), "impossible window", "seasonMonths");
        Assert.False(string.IsNullOrWhiteSpace((JsonNode.Parse(text) as JsonObject)!["errors"]!["seasonMonths"]!.ToJsonString().Trim('"', '[', ']')));
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Theory] // PMS-15-AC5: no month selected, a month outside 1..12 or a duplicate is refused 422 on seasonMonths, nothing stored
    [InlineData(new int[0])]
    [InlineData(new[] { 4, 13 })]
    [InlineData(new[] { 0, 5 })]
    [InlineData(new[] { 5, 5, 6 })]
    public async Task PMS15_AC5_GivenInvalidWindow_WhenSaved_Then422SeasonMonths(int[] months)
    {
        var c = await CtxAsync();
        var input = Input(c);
        input["seasonMonths"] = months;
        var id = R3.NewId();

        await FieldErrorAsync(await CreateAsync(c.Admin, input, id), $"season [{string.Join(",", months)}]", "seasonMonths");
        Assert.Equal(0L, await PmRowsAsync(fx, c.Org, id));
    }

    [Fact] // PMS-15-AC5: a window with all twelve months is accepted and treated as no window (the first due is not deferred); a November-February wrap is accepted as given
    public async Task PMS15_AC5_GivenAllTwelveMonthsOrWrap_WhenSaved_ThenAcceptedAllTwelveIsNoWindow()
    {
        var c = await CtxAsync();
        var anchor = Today.AddDays(7);
        var all = Input(c, triggers: [Trigger(Monthly(anchor))]);
        all["seasonMonths"] = Enumerable.Range(1, 12).ToArray();
        var wrap = Input(c);
        wrap["seasonMonths"] = new[] { 11, 12, 1, 2 };

        var view = await ActiveAsync(c, all);
        var wrapped = await CreateOkAsync(c.Admin, wrap);

        Assert.True(view["seasonMonths"] is null || view["seasonMonths"]!.AsArray().Count is 0 or 12, $"all twelve months: {view["seasonMonths"]?.ToJsonString()}");
        Assert.Equal(anchor, DayOf(Instances(view).Single()["effectiveDueLocalDate"]));
        Assert.Equal(new[] { 11, 12, 1, 2 }, wrapped["seasonMonths"]!.AsArray().Select(n => (int)n!).ToArray());
    }

    [Fact] // PMS-15 at activation: a monthly PM whose first due falls outside its window gets the first day of the next allowed month as effective due (deferred, site zone)
    public async Task PMS15_AC1_GivenFirstDueOutsideWindow_WhenActivated_ThenEffectiveDueIsFirstOfNextAllowedMonth()
    {
        var c = await CtxAsync();
        var anchor = Today.AddDays(3);
        var allowed = Enumerable.Range(1, 12).Where(m => m != anchor.Month).ToArray(); // every month but the anchor's
        var input = Input(c, triggers: [Trigger(Monthly(anchor))]);
        input["seasonMonths"] = allowed;
        var expected = new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(1);

        var inst = Instances(await ActiveAsync(c, input)).Single();

        Assert.Equal(expected, DayOf(inst["effectiveDueLocalDate"]));
        // R3 TODO (PMS-15-AC1): no cycle is generated for the out-of-window date and the deferral is recorded on the cycle.
    }

    [Fact] // PMS-15-AC6: a user without scheduling.edit changing the window gets 403, a user of organization B gets 404; scheduling.pmschedule.edited is not written and the window is unchanged
    public async Task PMS15_AC6_GivenNoEditOrOtherOrg_WhenWindowChanged_Then403Or404NoAudit()
    {
        var c = await CtxAsync();
        var tec = await UserAsync(fx, c, "TEC", "pmtec15", c.Site);
        var id = Id(await ActiveAsync(c));

        await ForbiddenAsync(await EditAsync(tec.Client, id, i => i["seasonMonths"] = new[] { 4, 5, 6 }, reader: c.Admin), "technician changes window");
        await NotFoundAsync(await EditAsync(await OrgBAsync(), id, i => i["seasonMonths"] = new[] { 4, 5, 6 }, reader: c.Admin), "org B changes window");

        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        Assert.Null((await ViewAsync(c.Admin, id))["seasonMonths"]);
    }

    // ============================================================================ asset PM tab

    [Fact] // asset detail PM tab: GET /scheduling/assets/{asset}/pm lists one item per PM instance of the asset (PM number, name, state, instance, next due, latest allowed, site zone)
    public async Task PMS01_AssetTab_GivenAssetWithTwoPms_WhenRead_ThenOneItemPerInstance()
    {
        var c = await CtxAsync();
        var asset = await AssetAsync(c, c.X.S.PumpClass, c.X.S.Room1);
        var plain = await ActiveAsync(c, Input(c, targets: [AssetTarget(asset, c.Site)], triggers: [Trigger(Monthly(Today.AddDays(8)))]));
        var regulated = await ActiveRegulatedAsync(fx, c, Regulated(Input(c, targets: [AssetTarget(asset, c.Site)], triggers: [Trigger(Monthly(Today.AddDays(6)))])));
        await CreateOkAsync(c.Admin, Input(c, targets: [AssetTarget(asset, c.Site)])); // a Draft PM has no instance yet

        var items = R1b.Items(await R1b.OkAsync(await AssetPmAsync(c.Admin, asset), "asset PM tab"));

        Assert.Equal(2, items.Length);
        var p = items.Single(i => (string?)i["pmScheduleId"] == Id(plain).ToString());
        Assert.Equal((string?)plain["number"], (string?)p["number"]);
        Assert.Equal(PmStates.Active, (string?)p["state"]);
        Assert.False((bool)p["regulated"]!);
        Assert.Equal((string?)Instances(plain).Single()["id"], (string?)p["instanceId"]);
        Assert.Equal(Today.AddDays(8), DayOf(p["nextDue"]));
        Assert.Equal(Chicago, (string?)p["siteTzId"]);
        var r = items.Single(i => (string?)i["pmScheduleId"] == Id(regulated).ToString());
        Assert.True((bool)r["regulated"]!);
        Assert.Equal(Today.AddMonths(12), DayOf(r["latestAllowed"]));
    }

    [Fact] // asset PM tab isolation: an asset of organization B, an unknown asset, and (for a Site B planner) a Site A asset answer 404
    public async Task PMS01_AssetTab_GivenOutOfScopeAsset_WhenRead_Then404()
    {
        var c = await CtxAsync();
        var plannerB = await UserAsync(fx, c, "PLN", "pmplntab", c.Site2);

        await NotFoundAsync(await AssetPmAsync(await OrgBAsync(), c.X.PlainAsset), "org B reads A's asset tab");
        await NotFoundAsync(await AssetPmAsync(c.Admin, R3.NewId()), "unknown asset");
        await NotFoundAsync(await AssetPmAsync(plannerB.Client, c.X.PlainAsset), "site B planner reads a site A asset");
        await R1b.OkAsync(await AssetPmAsync(plannerB.Client, c.X.Site2Asset), "control: own-site asset");
    }

    // ============================================================================ state table 6.1 negatives, list filters

    [Fact] // 6.1 not permitted: Draft -> Suspended answers 409 pm_invalid_transition; Draft -> resume too; the PM stays Draft
    public async Task PMS14_StateTable_GivenDraft_WhenSuspendedOrResumed_Then409InvalidTransition()
    {
        var c = await CtxAsync();
        var id = Id(await CreateOkAsync(c.Admin, Input(c)));

        await CodeAsync(await SuspendAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "draft -> suspend");
        await CodeAsync(await ResumeAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "draft -> resume");

        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(PmStates.Draft, (string?)view["state"]);
        Assert.DoesNotContain("suspend", Allowed(view));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmSuspended, id));
    }

    [Fact] // 6.1: Active -> activate again and Active -> resume answer 409 pm_invalid_transition
    public async Task PMS14_StateTable_GivenActive_WhenActivatedOrResumed_Then409InvalidTransition()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveAsync(c));

        await CodeAsync(await ActivateAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "active -> activate");
        await CodeAsync(await ResumeAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "active -> resume");
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmActivated, id));
    }

    [Fact] // 6.1 PM9 + terminal: a Draft PM with nothing open retires; then every change (edit, activate, suspend, resume, propose, retire) answers 409 pm_invalid_transition and allowedTransitions is empty
    public async Task PMS14_StateTable_GivenRetired_WhenAnyChange_Then409AndNoAllowedTransitions()
    {
        var c = await CtxAsync();
        var id = Id(await CreateOkAsync(c.Admin, Input(c)));
        await R1b.OkAsync(await RetireAsync(c.Admin, id), "retire draft");

        await CodeAsync(await EditAsync(c.Admin, id, i => i["estimatedHours"] = 3.0m), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> edit");
        await CodeAsync(await ActivateAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> activate");
        await CodeAsync(await SuspendAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> suspend");
        await CodeAsync(await ResumeAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> resume");
        await CodeAsync(await ProposeAsync(c.Admin, id, i => i["estimatedHours"] = 3.0m, "QA"), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> propose");
        await CodeAsync(await RetireAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition, "retired -> retire");

        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(PmStates.Retired, (string?)view["state"]);
        Assert.Empty(Allowed(view));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmRetired, id));
    }

    [Fact] // scr-pm-list: GET ?state= and ?q= filter (a Draft and an Active PM with one name stem); the summary carries number, state, regulated, trigger summary and target count
    public async Task PMS01_List_GivenStateAndQuery_WhenListed_ThenFiltered()
    {
        var c = await CtxAsync();
        var stem = Unique("Filter stem");
        var draft = await CreateOkAsync(c.Admin, Input(c, stem + " draft"));
        var active = await ActiveAsync(c, Input(c, stem + " active"));

        var both = await ListAsync(c.Admin, null, stem);
        var onlyActive = await ListAsync(c.Admin, PmStates.Active, stem);
        var onlyDraft = await ListAsync(c.Admin, PmStates.Draft, stem);

        Assert.Equal(2, both.Length);
        Assert.Equal(Id(active).ToString(), (string?)Assert.Single(onlyActive)["id"]);
        var d = Assert.Single(onlyDraft);
        Assert.Equal(Id(draft).ToString(), (string?)d["id"]);
        Assert.Equal((string?)draft["number"], (string?)d["number"]);
        Assert.Equal(1, (int)d["targetCount"]!);
        Assert.False(string.IsNullOrWhiteSpace((string?)d["triggerSummary"]));
        Assert.False((bool)d["regulated"]!);
        Assert.Empty(await ListAsync(c.Admin, PmStates.Suspended, stem));
    }

    [Fact] // performance floor (qa-engineer role): with 25 PMs in the org the list answers within 3 seconds
    public async Task PMS01_List_GivenTwentyFivePms_WhenListed_ThenWithinThreeSeconds()
    {
        var c = await CtxAsync();
        var stem = Unique("Volume");
        for (var i = 0; i < 25; i++) await CreateOkAsync(c.Admin, Input(c, $"{stem} {i:00}"));

        var watch = Stopwatch.StartNew();
        var rows = await ListAsync(c.Admin, null, null);
        watch.Stop();

        Assert.True(rows.Count(r => ((string?)r["name"] ?? string.Empty).StartsWith(stem, StringComparison.Ordinal)) == 25);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"list took {watch.Elapsed}");
    }
}
