using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-49 (red first): the roadside inspection report (record type roadside_inspection). The occurred-at is the layout
/// occurrence.field inspected_at (F1215: one occurred-at key, R2's); the copy-delivery clock counts hours from the inspection instant and the
/// certification clock 15 days (start day not counted, end day included) from its site-local date; a clock already past due at creation
/// starts breached (started_late, records.roadside.clock_started_late); copy_on_file needs copy_received_on; certification needs every
/// violation corrected (409 status_clearance_required) and name, title and date (422 required_fields_missing, F1222); the copy is kept 12
/// months from the inspection date (anchor pack_record.field:inspected_at, built in R3, F1223; the roadside default row loads in R4).
/// Contradiction raised at Gate 4: FLT-49-AC5 refuses hours on a regulated template; F1225 (fork wins) allows hours on regulated templates,
/// so AC5 asserts the regulated hours template is ACCEPTED when it carries its hard maximum, citation and effective date. Seam G8.
/// </summary>
public sealed class FleetR4Flt49Tests(TestDatabase fx)
{
    private sealed record Rw(Pi P, R2Pack.Person Colette, R2Pack.Person Gina, R2Pack.Person Driver, Guid T114);

    private async Task<Rw> RoadsideWorldAsync(string key, bool alsoSouth = false)
    {
        var p = await R4WorldAsync(fx, key, alsoSouth: alsoSouth);
        var colette = await ClerkAsync(fx, p.W);
        var gina = await GinaAsync(fx, p.W);
        var driver = await TechAsync(fx, p.W, "LuisO");
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        return new Rw(p, colette, gina, driver, t114);
    }

    /// <summary>The AC1 report: keyed at 09:00 on 12 March for an inspection at 08:15 on 10 March, two violations; the clock starter run.</summary>
    private async Task<(Guid Rec, Guid V1, Guid V2)> ReportAsync(Rw r, string title = "RSI-0310")
    {
        await MoveAsync(fx, r.P.W, At(3, 12, 9));
        var doc = await DocAsync(fx, r.P.W, r.T114, "dver-0310.pdf");
        var rec = await RecordAsync(r.Colette.Client, RoadsideType, r.P.North, title, RoadsideFields(r.T114, At(3, 10, 8, 15), r.Driver.Id, document: doc), r.T114);
        var v1 = await ViolationAsync(r.Colette.Client, rec, "Brake out of adjustment, axle 2 right");
        var v2 = await ViolationAsync(r.Colette.Client, rec, "Clearance lamp inoperative");
        await StarterAsync(r.P.Org, Now);
        return (rec, v1, v2);
    }

    private async Task CertFieldsAsync(Rw r, Guid rec, string? title = "Fleet Manager")
    {
        var view = await R2Pack.GetAsync(r.Gina.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(r.Gina.Client, rec, new Dictionary<string, object?>
        {
            ["certified_by_name"] = "Gina Broussard", ["certified_title"] = title, ["certified_on"] = D(3, 20),
        }, R2Pack.RowVersion(view)), "fill the certification fields");
    }

    [Fact] // FLT-49-AC1: keyed on 12 March 09:00 for an inspection at 10 March 08:15: the delivery clock is due 11 March 08:15 and created breached (started_late, clock_started_late written), the certification clock is due 25 March (start day not counted, end day included) and the review task is due 25 March
    public async Task FLT49_AC1_GivenLateKeyedReport_WhenCreated_ThenClocksStartAtInspectionTime()
    {
        var r = await RoadsideWorldAsync("49a1");
        var (rec, _, _) = await ReportAsync(r);
        Assert.Equal((DateTimeOffset?)At(3, 10, 8, 15), await F2.OccurredAtAsync(fx, r.P.Org, rec));
        var clocks = await ClocksOfAsync(fx, r.P.Org, rec);
        var delivery = Clock(clocks, "copy_delivery") ?? throw new Xunit.Sdk.XunitException("the copy delivery clock started: " + string.Join("; ", clocks));
        Assert.Equal(Iso(At(3, 11, 8, 15)), delivery[1]);
        Assert.Equal("breached", delivery[3]);
        Assert.Equal("true", delivery[4]);
        var cert = Clock(clocks, "certification") ?? throw new Xunit.Sdk.XunitException("the certification clock started: " + string.Join("; ", clocks));
        Assert.Equal(D(3, 25), cert[2]);
        Assert.True(await AuditAboutAsync(fx, r.P.Org, ClockStartedLate, rec) >= 1, "records.roadside.clock_started_late");
        Assert.Contains(await ReviewTasksOfAsync(fx, r.P.Org, rec), t => t == "open|" + D(3, 25));
    }

    [Fact] // FLT-49-AC1 (boundary): an inspection keyed within the 24 hours starts the delivery clock running (not late)
    public async Task FLT49_AC1_GivenTimelyKeying_WhenCreated_ThenDeliveryClockRunning()
    {
        var r = await RoadsideWorldAsync("49a1b");
        await MoveAsync(fx, r.P.W, At(3, 10, 9));
        var rec = await RecordAsync(r.Colette.Client, RoadsideType, r.P.North, "RSI-TIMELY", RoadsideFields(r.T114, At(3, 10, 8, 15), r.Driver.Id), r.T114);
        await StarterAsync(r.P.Org, Now);
        var delivery = Clock(await ClocksOfAsync(fx, r.P.Org, rec), "copy_delivery") ?? throw new Xunit.Sdk.XunitException("the delivery clock started");
        Assert.Equal("running", delivery[3]);
        Assert.Equal("false", delivery[4]);
        Assert.Equal(0L, await AuditAboutAsync(fx, r.P.Org, ClockStartedLate, rec));
    }

    [Fact] // FLT-49-AC2: copy_received_on 12 March 09:30 then copy_on_file stops the delivery clock with records.packrecord.status_changed; copy_on_file with the field empty is refused naming copy_received_on and the clock keeps running
    public async Task FLT49_AC2_GivenCopyReceived_WhenCopyOnFile_ThenDeliveryClockStops()
    {
        var r = await RoadsideWorldAsync("49a2");
        var (rec, _, _) = await ReportAsync(r);
        var empty = await R2Pack.StatusAsync(r.Colette.Client, rec, "copy_on_file");
        var text = await empty.Content.ReadAsStringAsync();
        Assert.True((int)empty.StatusCode is 409 or 422 && text.Contains(RequiredMissing, StringComparison.Ordinal) && text.Contains("copy_received_on", StringComparison.Ordinal),
            $"copy_on_file without copy_received_on: {(int)empty.StatusCode} {text}");
        Assert.Equal("false", (Clock(await ClocksOfAsync(fx, r.P.Org, rec), "copy_delivery") ?? ["", "", "", "", "", "x"])[5]);

        await MoveAsync(fx, r.P.W, At(3, 12, 9, 35));
        var view = await R2Pack.GetAsync(r.Colette.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(r.Colette.Client, rec, new Dictionary<string, object?> { ["copy_received_on"] = Iso(At(3, 12, 9, 30)) }, R2Pack.RowVersion(view)),
            "set copy_received_on");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(r.Colette.Client, rec, "copy_on_file"), "copy on file");
        Assert.True(await AuditAboutAsync(fx, r.P.Org, StatusChanged, rec) >= 1, "records.packrecord.status_changed");
        await StarterAsync(r.P.Org, Now);
        Assert.Equal("true", Clock(await ClocksOfAsync(fx, r.P.Org, rec), "copy_delivery")![5]);
    }

    [Fact] // FLT-49-AC3 (negative): with one violation open the certification signature answers 409 status_clearance_required listing it; after correcting it, without the title it answers 422 required_fields_missing naming certified_title; with every item the record is signed, locked and closed, the certification clock stops and the review task closes
    public async Task FLT49_AC3_GivenOpenViolationOrMissingTitle_WhenCertified_ThenRefusedThenClosed()
    {
        var r = await RoadsideWorldAsync("49a3");
        var (rec, v1, v2) = await ReportAsync(r);
        await R9Calc.OkAsync(await CorrectAsync(r.Colette.Client, rec, v1), "correct violation 1");
        await MoveAsync(fx, r.P.W, At(3, 20, 10));
        await CertFieldsAsync(r, rec);
        await RefusedAsync(await SignSlotAsync(fx, r.Gina, rec), 409, ClearanceRequired, "certify with a violation open", "Clearance lamp inoperative");
        await R9Calc.OkAsync(await CorrectAsync(r.Colette.Client, rec, v2), "correct violation 2");
        await CertFieldsAsync(r, rec, title: null);
        await RefusedAsync(await SignSlotAsync(fx, r.Gina, rec), 422, RequiredMissing, "certify without the title", "certified_title");
        await CertFieldsAsync(r, rec);
        await R9Calc.OkAsync(await SignSlotAsync(fx, r.Gina, rec), "certify");
        Assert.Equal("true|true", string.Join('|', (await RecordStateAsync(fx, r.P.Org, rec)).Split('|')[1..]));
        await StarterAsync(r.P.Org, Now);
        Assert.Equal("true", Clock(await ClocksOfAsync(fx, r.P.Org, rec), "certification")![5]);
        Assert.Contains(await ReviewTasksOfAsync(fx, r.P.Org, rec), t => t.StartsWith("done|", StringComparison.Ordinal));
    }

    [Fact] // FLT-49-AC4: the signed record of 10 March entered 12 March is stamped by the pass of 21 March until 10 March Y+1 from the field date (source pack_record.field:inspected_at); lowering 12 months to 6 without the acknowledgment is 422 retention_period_below_floor
    public async Task FLT49_AC4_GivenSignedRoadside_WhenPassRuns_ThenKeptTwelveMonthsFromInspection()
    {
        var r = await RoadsideWorldAsync("49a4");
        var (rec, v1, v2) = await ReportAsync(r);
        foreach (var v in new[] { v1, v2 }) await R9Calc.OkAsync(await CorrectAsync(r.Colette.Client, rec, v), "correct");
        await MoveAsync(fx, r.P.W, At(3, 20, 10));
        await CertFieldsAsync(r, rec);
        await R9Calc.OkAsync(await SignSlotAsync(fx, r.Gina, rec), "certify");
        await PassAsync(r.P.Dana, At(3, 21, 6));
        Assert.Equal(D(3, 10, yearOffset: 1), (await R2Pack.StampAsync(fx, r.P.Org, rec)).Until);
        Assert.Contains("pack_record.field:inspected_at", await PayloadAsync(fx, r.P.Org, StampAnchored, rec), StringComparison.Ordinal);
        var type = await R2Pack.TypeIdAsync(fx, r.P.Org, RoadsideType);
        await RefusedAnyAsync(await R2Pack.ProposeAsync(r.P.Dana, R2Pack.ProposalBody(type, 6, "month")), 422, BelowFloor, "lower the roadside period");
        Assert.Contains(await PolicyRowsAsync(fx, r.P.Org, RoadsideType), row => row.Contains("|12|month", StringComparison.Ordinal));
    }

    private static JsonArray ClockItems(params (string Code, string Unit, bool Regulated)[] items)
    {
        var a = new JsonArray();
        foreach (var i in items)
        {
            var o = new JsonObject
            {
                ["code"] = i.Code, ["name"] = "QA clock " + i.Code, ["regulated"] = i.Regulated, ["unit"] = i.Unit, ["value"] = 24, ["start_day_counts"] = false,
                ["end_inclusive"] = true, ["roll"] = "none",
                ["citation"] = "none stated", // Developer fix (R4 green run): the Fleet file is strictCitations, so every list item states a citation (else the load refuses before the unit check)
            };
            if (i.Regulated)
            {
                o["hard_max_months"] = 1;
                o["citation"] = "QA citation"; // (overrides the "none stated" above)
                o["effective_from"] = "2027-01-15";
            }

            a.Add(o);
        }

        return a;
    }

    [Fact] // FLT-49-AC5 (handler change): a clock template in hours (value 24) loads; one in "fortnights" is refused at load with a message naming the unit list (days, months, hours, working_days); a regulated hours template with its hard maximum loads (F1225 wins over the entry)
    public async Task FLT49_AC5_GivenClockUnits_WhenLoaded_ThenHoursAcceptedUnknownRefused()
    {
        _ = await RoadsideWorldAsync("49a5");
        var ok = await CopyAsync(NewCode(), ContentR4, ["clock_templates"], root => Content(root)["clock_templates"] = ClockItems(("qa_copy_hours", "hours", false), ("qa_reg_hours", "hours", true)));
        Assert.True(ok.Outcome is PackFileOutcome.Loaded, "hours templates load: " + R12Pack.Show(ok));
        var bad = await CopyAsync(NewCode(), ContentR4, ["clock_templates"], root => Content(root)["clock_templates"] = ClockItems(("qa_fortnight", "fortnights", false)));
        Assert.True(bad.Outcome == PackFileOutcome.Refused, "fortnights is refused: " + R12Pack.Show(bad));
        var problems = string.Join(" ", bad.Problems.Select(x => x.Message));
        foreach (var unit in new[] { "days", "months", "hours", "working_days" }) Assert.Contains(unit, problems, StringComparison.Ordinal);
    }

    [Fact] // FLT-49-AC6: an AI actor signing is refused 403 regulated_action_person_only (one refusal row); a rule setting a field is refused person-only (the rule run's result is denied_regulated); Bravo and the Depot South administrator get the unknown-record 404
    public async Task FLT49_AC6_GivenAiRuleOtherOrgOutOfSite_WhenActing_ThenRefused()
    {
        var r = await RoadsideWorldAsync("49a6");
        var (rec, _, _) = await ReportAsync(r);
        var seq = await R12Rec.SeqAsync(fx, r.P.Org);
        var ai = await R12Rec.InvokeAsync(r.P.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password, meaning = "certified" }, [rec]);
        Assert.True(ai is CodedException { Status: 403 } c1 && c1.Code == PersonOnly, $"AI: 403 {PersonOnly}, got {R12Rec.Show(ai)}");
        await R12Rec.OneRefusalAsync(fx, r.P.Org, seq, "ai", "AI signs the roadside record");
        var version = R2Pack.RowVersion(await R2Pack.GetAsync(r.Colette.Client, rec));
        var rule = await R12Rec.InvokeAsync(r.P.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PackRecordService", "EditAsync",
            new { fields = new Dictionary<string, object?> { ["report_number"] = "RULE-SET" }, rowVersion = version }, [rec]);
        Assert.True(rule is CodedException { Status: 403 } c2 && c2.Code == PersonOnly, $"rule: 403 {PersonOnly}, got {R12Rec.Show(rule)}");
        Assert.Equal("TX-RI-2027-0310", Str(await StoredFieldsAsync(fx, r.P.Org, rec), "report_number"));

        var bravo = await F2.BravoFleetAsync(fx, r.P.W, "49a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (r.P.X.OutOfSite, "Depot South only") })
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who);
    }

    [Fact] // FLT-49-AC6 negative controls: NC1 Colette reads the record (200); NC2 Colette adds an addendum on the signed record (200)
    public async Task FLT49_AC6_NC_GivenColette_WhenReadAndAddendum_ThenServed()
    {
        var r = await RoadsideWorldAsync("49a6n");
        var (rec, v1, v2) = await ReportAsync(r);
        await R2Pack.GetAsync(r.Colette.Client, rec); // NC1
        foreach (var v in new[] { v1, v2 }) await R9Calc.OkAsync(await CorrectAsync(r.Colette.Client, rec, v), "correct");
        await MoveAsync(fx, r.P.W, At(3, 20, 10));
        await CertFieldsAsync(r, rec);
        await R9Calc.OkAsync(await SignSlotAsync(fx, r.Gina, rec), "certify");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(r.Colette.Client, rec, "report_number", "TX-RI-2027-0310-B", "Agency reissued the report number"), "NC2 addendum");
    }
}
