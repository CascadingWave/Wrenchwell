using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1, HCF-14 (each asset of a life-safety class gets the licensee's PM; the pack ships no frequency), HCF-15 (the regulated PM gate
/// as built: citation, effective date and hard maximum required, a later change of an Active regulated PM needs a second person) and HCF-16
/// (a failed inspection step with on_fail follow_up opens a linked work order and records a failed inspection; nothing found is explicit),
/// written as Healthcare-named pins of the existing Run 4 (PMS) and Run 3 (checklists, inspection records) behaviour on the PM context of
/// R2Pm (WoQa organization, its main site in America/Chicago) with the shipped healthcare pack switched on at the main site. These pins are
/// red until the healthcare content exists, then green on the built behaviour. Dates are relative to the site-local today of the R2Pm
/// helpers (the PM generator reads the real clock), never a literal year or weekday. Not re-pinned here (covered by the named built tests):
/// HCF-14-AC3 (qualification warns, never blocks: Run 12 R4OperatorTests SAF-09-AC5), HCF-16-AC2 (out of service by a failed check, person
/// only: Run 12 R12Equip E7 tests), HCF-16-AC4 (correction by a superseding record: Run 3 InspectionRecordTests), HCF-16-AC6 (completion
/// replay: Run 3 R6a closeout replay tests).
/// </summary>
public sealed class HealthcareR1PmTests(TestDatabase fx)
{
    private const string CitationRequiredText = "A regulated PM needs the source citation of its interval.";

    private async Task<(R2Pm.Ctx C, Guid PackId)> PmWorldAsync(string key)
    {
        var c = await R2Pm.SetupAsync(fx, "r13b-pm-" + key + "-" + R9Clk.Hex(4));
        var packId = await LoadShippedAsync(fx);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(c.Admin, packId, "on", c.Site, "Hospital wing live", Confirmations(Root())), "the healthcare pack on at the main site");
        return (c, packId);
    }

    private Task<Guid> PackClassAsync(R2Pm.Ctx c, string code) =>
        fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<Guid>(x, "SELECT id FROM app.asset_class WHERE pack_item_code = @c", ("c", code)));

    private Task<Guid> PackTemplateAsync(R2Pm.Ctx c, string code) =>
        fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<Guid>(x, "SELECT id FROM app.checklist_template WHERE pack_item_code = @c", ("c", code)));

    /// <summary>
    /// QA self-correction (item 2): as built a PM cannot run an empty template (422 template_empty); the licensee first builds its own template
    /// with at least one step (the shipped starter stays empty, HR2), and the PM targets the class with it.
    /// </summary>
    private static async Task<Guid> LicenseeTemplateAsync(R2Pm.Ctx c, string name = "Emergency lighting test (licensee)") =>
        (await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique(name), [R4aQa.Step("check", "Lamp lit for the full test")], kind: "inspection")).Template;

    /// <summary>The 4xx body of a refusal with the traceId removed (the same answer for a foreign and an unknown id).</summary>
    private static async Task<(int Status, string Body)> RefusalAsync(HttpResponseMessage res) =>
        ((int)res.StatusCode, System.Text.RegularExpressions.Regex.Replace(await res.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\",?", string.Empty));

    private static Dictionary<string, object?> RegulatedOn(R2Pm.Ctx c, Guid cls, Guid? template, string? citation = "Customer program section 4", string? effective = "today",
        int? hardMax = 2, int interval = 1)
    {
        var input = R2Pm.Input(c, R2Pm.Unique("Emergency lighting test"), [R2Pm.ClassTarget(cls, c.Site)], [R2Pm.Trigger(R2Pm.Cal(interval, "months", "fixed", R2Pm.Today.AddDays(10)))]);
        input["checklistTemplateId"] = template ?? c.JobPlan;
        input["leadTimeDays"] = 7;
        input["regulated"] = true;
        input["hardMaxValue"] = hardMax;
        input["hardMaxUnit"] = hardMax is null ? null : "months";
        input["sourceCitation"] = citation;
        input["intervalEffectiveDate"] = effective == "today" ? R1b.Day(R2Pm.Today) : effective;
        return input;
    }

    // ============================================================================ HCF-14

    [Fact] // HCF-14-AC1 (source acceptance): a licensee PM targeting class "Emergency lighting" (two assets, the empty pack template, interval and citation typed by the planner, lead time 7) gives one instance per asset; the pack supplied no interval
    public async Task HCF14_AC1_GivenClassTarget_WhenPmSaved_ThenOneInstancePerAsset()
    {
        var (c, _) = await PmWorldAsync("14a1");
        var lighting = await PackClassAsync(c, LightingClass);
        var el1 = await R2Pm.AssetAsync(c, lighting, c.X.S.Room1, "EL-001");
        var el2 = await R2Pm.AssetAsync(c, lighting, c.X.S.Room1, "EL-002");
        Assert.NotEqual(Guid.Empty, await PackTemplateAsync(c, TemplateOf(LightingClass))); // the starter exists, empty (HCF-13); the licensee adds its own steps
        var template = await LicenseeTemplateAsync(c);
        var id = R9Calc.Id(await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, lighting, template)));
        var view = await R2Pm.ActivateOkAsync(await R2Pm.Admin2Async(fx, c), id);
        Assert.Equal(7, (int?)view["leadTimeDays"]);
        var assets = R2Pm.Instances(await R2Pm.ViewAsync(c.Admin, id)).Select(i => (string?)i["assetId"]).ToList();
        Assert.Contains(el1.ToString(), assets);
        Assert.Contains(el2.ToString(), assets);
        Assert.Equal(2, assets.Count);
    }

    [Fact] // HCF-14-AC2 / HCF-15-AC4: switch-on creates no PM schedule and the shipped file has no pm_definitions key (the product supplies no interval)
    public async Task HCF14_AC2_GivenPackOn_WhenSchedulesRead_ThenNoneShipped()
    {
        var (c, _) = await PmWorldAsync("14a2");
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_schedule"));
        Assert.Null(Content(Root())["pm_definitions"]);
    }

    [Fact] // HCF-14-AC4 (cross-org negative): a PM whose class target is a Bravo class id answers exactly what an unknown class id answers (status and body; as built 422 "Choose an asset class of this organization", disclosed deviation from the entry's 404, Developer ruling F1533); control: the Alpha class is accepted
    public async Task HCF14_AC4_GivenForeignClassTarget_WhenPmSaved_ThenSameAsUnknown()
    {
        var (c, _) = await PmWorldAsync("14a4");
        var (b, _) = await PmWorldAsync("14a4b");
        var bravoClass = await PackClassAsync(b, LightingClass);
        var template = await LicenseeTemplateAsync(c);
        var unknown = RegulatedOn(c, Guid.CreateVersion7(), template);
        var foreign = RegulatedOn(c, bravoClass, template);
        foreign["name"] = unknown["name"];
        var u = await RefusalAsync(await R2Pm.CreateAsync(c.Admin, unknown));
        var f = await RefusalAsync(await R2Pm.CreateAsync(c.Admin, foreign));
        Assert.True(u.Status is >= 400 and < 500, $"an unknown class id is refused: {u.Status} {u.Body}");
        Assert.Equal(u, f);
        Assert.DoesNotContain(bravoClass.ToString(), f.Body, StringComparison.OrdinalIgnoreCase);
        await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, await PackClassAsync(c, LightingClass), template));
    }

    [Fact] // HCF-14-AC5: a PM create sent three times with one id makes one schedule
    public async Task HCF14_AC5_GivenCreate_WhenReplayed_ThenOneSchedule()
    {
        var (c, _) = await PmWorldAsync("14a5");
        var input = RegulatedOn(c, await PackClassAsync(c, LightingClass), await LicenseeTemplateAsync(c));
        var id = Guid.CreateVersion7();
        // QA self-correction: a replay is the same request with the same operation key (X-Client-Operation-Id), not only the same body id
        var body = new Dictionary<string, object?> { ["id"] = id, ["schedule"] = input };
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) Assert.True((await R9Calc.OpPostAsync(c.Admin, R2Pm.Pm, body, op)).IsSuccessStatusCode, $"send {i + 1}");
        Assert.Equal(1L, await R2Pm.PmRowsAsync(fx, c.Org, id));
    }

    // ============================================================================ HCF-15

    [Fact] // HCF-15-AC1 (source acceptance): a regulated PM on "Sprinkler system" with an empty citation is 422 sourceCitation with the message; nothing is written
    public async Task HCF15_AC1_GivenNoCitation_WhenSaved_Then422()
    {
        var (c, _) = await PmWorldAsync("15a1");
        var input = RegulatedOn(c, await PackClassAsync(c, SprinklerClass), null, citation: null, hardMax: 4, interval: 3);
        await R9Calc.RefusedAsync(await R2Pm.CreateAsync(c.Admin, input), 422, null, CitationRequiredText, "no citation");
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)input["name"]!));
    }

    [Fact] // HCF-15-AC2: no effective date is 422 intervalEffectiveDate; no hard maximum is 422 on the hard maximum; with all three it saves and audits
    public async Task HCF15_AC2_GivenMissingDateThenMax_WhenSaved_Then422ThenSaved()
    {
        var (c, _) = await PmWorldAsync("15a2");
        var sprinkler = await PackClassAsync(c, SprinklerClass);
        await R9Calc.RefusedAsync(await R2Pm.CreateAsync(c.Admin, RegulatedOn(c, sprinkler, null, "Customer program section 7", effective: null, hardMax: 4, interval: 3)), 422, null,
            "intervalEffectiveDate", "no effective date");
        await R9Calc.RefusedAsync(await R2Pm.CreateAsync(c.Admin, RegulatedOn(c, sprinkler, null, "Customer program section 7", hardMax: null, interval: 3)), 422, null, "hardMax", "no hard maximum");
        var made = await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, sprinkler, null, "Customer program section 7", hardMax: 4, interval: 3));
        Assert.True(await R9Calc.AuditAsync(fx, c.Org, "scheduling.pm.created", R9Calc.Id(made)) + await fx.CountAsync(c.Org,
            "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e", ("e", R9Calc.Id(made))) >= 1, "the save is audited");
    }

    [Fact] // HCF-15-AC3: changing the interval of the Active regulated PM from 3 to 6 months is 409 proposal_required and keeps 3; the author cannot approve the proposal; another person applies it
    public async Task HCF15_AC3_GivenActiveRegulatedPm_WhenIntervalChanged_ThenProposalAndSecondPerson()
    {
        var (c, _) = await PmWorldAsync("15a3");
        var id = R9Calc.Id(await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, await PackClassAsync(c, SprinklerClass), await LicenseeTemplateAsync(c, "Sprinkler flow test (licensee)"), "Customer program section 7", hardMax: 4, interval: 3)));
        var admin2 = await R2Pm.Admin2Async(fx, c);
        await R2Pm.ActivateOkAsync(admin2, id);
        // QA self-correction (item 3): the edit stays valid (interval 3 to 6 months with the hard maximum raised from 4 to 7 months in the same edit)
        static void Six(Dictionary<string, object?> d)
        {
            R2Pm.CalendarOf(R2Pm.Triggers(d)[0])["intervalN"] = 6;
            d["hardMaxValue"] = 7;
        }
        await R9Calc.RefusedAsync(await R2Pm.EditAsync(c.Admin, id, Six), 409, "proposal_required", null, "a direct edit of the regulated interval");
        Assert.Equal("3", R9Calc.S(R2Pm.TriggersOf(await R2Pm.ViewAsync(c.Admin, id))[0]["calendar"], "intervalN"));

        var proposal = R9Calc.Id(await R2Pm.ProposeOkAsync(c.Admin, id, Six, "Customer program section 7 revised to six months"));
        Assert.False((await R2Pm.DecideAsync(c.Admin, proposal, true)).IsSuccessStatusCode, "the author cannot approve his own proposal");
        await R9Calc.OkAsync(await R2Pm.DecideAsync(admin2, proposal, true), "another person approves");
        Assert.Equal("6", R9Calc.S(R2Pm.TriggersOf(await R2Pm.ViewAsync(c.Admin, id))[0]["calendar"], "intervalN"));
    }

    [Fact] // HCF-15-AC5 (cross-org negative): a Bravo planner reading the Alpha regulated PM gets the unknown-id 404; control: Bravo reads its own PM
    public async Task HCF15_AC5_GivenOtherOrg_WhenReadingPm_Then404()
    {
        var (c, _) = await PmWorldAsync("15a5");
        var (b, _) = await PmWorldAsync("15a5b");
        var alpha = R9Calc.Id(await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, await PackClassAsync(c, SprinklerClass), null)));
        await SameNotFoundAsync(() => R2Pm.GetAsync(b.Admin, Guid.CreateVersion7()), () => R2Pm.GetAsync(b.Admin, alpha), "Bravo reads the Alpha PM");
        var own = R9Calc.Id(await R2Pm.CreateOkAsync(b.Admin, RegulatedOn(b, await PackClassAsync(b, SprinklerClass), null)));
        await R9Calc.OkAsync(await R2Pm.GetAsync(b.Admin, own), "NC: Bravo reads its own PM");
    }

    [Fact] // HCF-15-AC6: a proposal sent three times with one operation key leaves one proposal row
    public async Task HCF15_AC6_GivenProposal_WhenReplayed_ThenOneRow()
    {
        var (c, _) = await PmWorldAsync("15a6");
        var id = R9Calc.Id(await R2Pm.CreateOkAsync(c.Admin, RegulatedOn(c, await PackClassAsync(c, SprinklerClass), await LicenseeTemplateAsync(c, "Sprinkler flow test (licensee)"),
            "Customer program section 7", hardMax: 4, interval: 3)));
        await R2Pm.ActivateOkAsync(await R2Pm.Admin2Async(fx, c), id);
        var view = await R2Pm.ViewAsync(c.Admin, id);
        var input = R2Pm.InputOf(view);
        R2Pm.CalendarOf(R2Pm.Triggers(input)[0])["intervalN"] = 6;
        input["hardMaxValue"] = 7; // QA self-correction (item 3): the proposed definition stays valid
        var body = new Dictionary<string, object?> { ["schedule"] = input, ["reason"] = "Customer program section 7 revised", ["effectiveDate"] = null, ["rowVersion"] = R2Pm.Rv(view) };
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) await R9Calc.OpPostAsync(c.Admin, $"{R2Pm.Pm}/{id}/proposals", body, op);
        Assert.Equal(1L, await R2Pm.ProposalRowsAsync(fx, c.Org, id));
    }

    // ============================================================================ HCF-16

    private async Task<(R2Pm.Ctx C, Guid Wo, Guid Line, Guid Asset)> InspectionOrderAsync(string key, string onFail = "follow_up")
    {
        var (c, _) = await PmWorldAsync(key);
        var power = await PackClassAsync(c, PowerClass);
        var asset = await R2Pm.AssetAsync(c, power, c.X.S.Room1, "Emergency power source 1");
        var (t, _) = await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique("Emergency power source test"), [R4aQa.Step("check", "Transfer under load", onFail: onFail, repeatPerAsset: true)] /* QA self-correction (item 5): a per-asset step, so it is on the asset line */, kind: "inspection",
            producesInspectionRecord: true);
        var (wo, view) = await WoQa.OrderInAsync(fx, c.X, "in_progress", R4aQa.With(WoQa.NewWo(c.X, "PM-EP-0007", type: c.X.TypeRoutinePm, assets: [asset]), t));
        return (c, wo, R4aQa.Lines(view)[0], asset);
    }

    [Fact] // HCF-16-AC1 (source acceptance): Tomas fails "Transfer under load" (on_fail follow_up): a follow-up work order is linked and the completed order's inspection record reads fail
    public async Task HCF16_AC1_GivenFailedStep_WhenCompleted_ThenFollowUpAndFailedRecord()
    {
        var (c, wo, line, _) = await InspectionOrderAsync("16a1");
        var step = await R4aQa.StepIdAsync(c.Admin, wo, "Transfer under load", line);
        await R4aQa.RecordOkAsync(c.Admin, wo, step, "failed", note: "transfer time 14 s");
        var child = await R4aQa.FollowUpOkAsync(c.Admin, wo, step);
        Assert.NotEqual(Guid.Empty, child);
        await WoQa.OkAsync(await R4aQa.CompleteAsync(c.Admin, wo), "complete");
        var record = Assert.Single(await R4aQa.InspectionRecordsAsync(c.Admin, wo));
        Assert.Equal("fail", (string?)record["result"]);
    }

    [Fact] // HCF-16-AC3: "nothing found" is explicit: one checklists.step.nothing_found row
    public async Task HCF16_AC3_GivenNoFinding_WhenNothingFoundTapped_ThenOneRow()
    {
        var (c, wo, line, _) = await InspectionOrderAsync("16a3", "none");
        Assert.True((await R4aQa.NothingFoundAsync(c.Admin, wo, line)).IsSuccessStatusCode, "nothing found is recorded");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.Org, "checklists.step.nothing_found"));
    }

    [Fact] // HCF-16-AC5 (cross-org negative): a Bravo user reading the Alpha inspection record gets the unknown-id 404; control: Alpha reads it
    public async Task HCF16_AC5_GivenOtherOrg_WhenReadingInspectionRecord_Then404()
    {
        var (c, wo, line, _) = await InspectionOrderAsync("16a5");
        var step = await R4aQa.StepIdAsync(c.Admin, wo, "Transfer under load", line);
        await R4aQa.RecordOkAsync(c.Admin, wo, step, "passed");
        await WoQa.OkAsync(await R4aQa.CompleteAsync(c.Admin, wo), "complete");
        var record = WoQa.Id(Assert.Single(await R4aQa.InspectionRecordsAsync(c.Admin, wo)));
        var (b, _) = await PmWorldAsync("16a5b");
        await SameNotFoundAsync(() => R4aQa.InspectionRecordAsync(b.Admin, wo, Guid.CreateVersion7()), () => R4aQa.InspectionRecordAsync(b.Admin, wo, record), "Bravo reads the Alpha inspection record");
        await WoQa.OkAsync(await R4aQa.InspectionRecordAsync(c.Admin, wo, record), "NC: Alpha reads its record");
    }
}
