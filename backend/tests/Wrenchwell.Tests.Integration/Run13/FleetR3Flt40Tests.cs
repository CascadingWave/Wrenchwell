using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-40 (red first): an outside garage inspection on the same record type (performed_by_kind outside; entity_name,
/// entity_address and inspector_name required when outside; scan required at signing when copy_on_file is true), the conditional slot
/// (slots_when): slot 2 meaning recorded signed by recorded_by, records.periodic.outside_recorded, the register source pack_outside_copies
/// (report "Outside inspection copy missing": rows assetNumber, entityName, reportDate, daysSince), the copy obtained later by addendum, and
/// the import refused (person-only, driven through the service with source import_batch). The recorder is Dana as a person with the inspector
/// verbs (the slot route takes a person).
/// </summary>
public sealed class FleetR3Flt40Tests(TestDatabase fx)
{
    private sealed record Ow(Pi P, R2Pack.Person Dana);

    private async Task<Ow> OutsideWorldAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        var dana = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], [.. InspectorVerbs, "reports.view", "reports.export"]);
        return new Ow(p, dana);
    }

    private static readonly (string, string)[] FivePass = [("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "pass"), ("Lighting", "pass"), ("Coupling devices", "pass")];

    private async Task<Guid> OutsideRecordAsync(Ow o, Dictionary<string, object?> fields, string title = "PIR-PELICAN")
    {
        var rec = await ReportAsync(o.Dana.Client, o.P.North, o.P.Trk101, fields, title);
        await ComponentsAsync(o.Dana.Client, rec, FivePass);
        return rec;
    }

    [Fact] // FLT-40-AC1: Pelican Truck Repair's report of 15 February with five passing components and no copy on file, recorded and signed (slot 2) by Dana on 16 February: locked with meaning recorded, outside_recorded, and the register lists TRK-101 with the entity, 15 February and 1 day since
    public async Task FLT40_AC1_GivenOutsideInspection_WhenRecorded_ThenLockedRecordedAndRegistered()
    {
        var o = await OutsideWorldAsync("40a1");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101));
        await SignOkAsync(fx, o.Dana, rec, 2, "Dana records the outside report");
        Assert.Equal("true", (await RecordStateAsync(fx, o.P.Org, rec)).Split('|')[1]);
        Assert.Contains("recorded", string.Join(",", await F2.SignatureRowsAsync(fx, o.P.Org, rec)), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAboutAsync(fx, o.P.Org, OutsideRecorded, rec));

        var row = RowOfTag(await RowsAsync(o.Dana.Client, await ReportCodeAsync(o.Dana.Client, OutsideTitle)), "TRK-101");
        Assert.True(row is not null, "the register lists TRK-101");
        Assert.Equal("Pelican Truck Repair", R9Calc.S(row, "entityName"));
        Assert.Equal(R5.Iso(Date(2, 15)), R9Calc.S(row, "reportDate"));
        Assert.Equal("1", R9Calc.S(row, "daysSince"));
    }

    [Fact] // FLT-40-AC2 (negative): an outside record with entity_name empty is refused naming entity_name; one with copy_on_file true and no scan names scan; neither locks
    public async Task FLT40_AC2_GivenMissingOutsideFields_WhenSigned_Then422AndOpen()
    {
        var o = await OutsideWorldAsync("40a2");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var noEntity = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101, entity: null), "PIR-NOENTITY");
        var noScan = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101, copy: true), "PIR-NOSCAN");
        await RefusedAsync(await SignAsync(fx, o.Dana, noEntity, 2), 422, RequiredMissing, "entity_name empty", "entity_name");
        await RefusedAsync(await SignAsync(fx, o.Dana, noScan, 2), 422, RequiredMissing, "copy on file without scan", "scan");
        foreach (var r in new[] { noEntity, noScan }) Assert.Equal("false", (await RecordStateAsync(fx, o.P.Org, r)).Split('|')[1]);
    }

    [Fact] // FLT-40-AC3: on 1 March Dana adds addenda setting copy_on_file true and scan to the uploaded "pelican-2027-02-15.pdf" with the reason "Copy received by mail": the originals stay, TRK-101 leaves the register, records.packaddendum.added
    public async Task FLT40_AC3_GivenCopyLater_WhenAddended_ThenOriginalKeptAndRegisterCleared()
    {
        var o = await OutsideWorldAsync("40a3");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101));
        await SignOkAsync(fx, o.Dana, rec, 2);
        await MoveAsync(fx, o.P.W, At(3, 1, 10));
        var scan = await ScanAsync(fx, o.P.W, o.P.Trk101);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(o.Dana.Client, rec, "copy_on_file", "true", "Copy received by mail"), "addendum copy_on_file");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(o.Dana.Client, rec, "scan", scan.ToString(), "Copy received by mail"), "addendum scan");
        Assert.Equal("false", Str(await StoredFieldsAsync(fx, o.P.Org, rec), "copy_on_file"));
        Assert.True(await AuditAboutAsync(fx, o.P.Org, AddendumAdded, rec) >= 2, "two addenda audited");
        Assert.Null(RowOfTag(await RowsAsync(o.Dana.Client, await ReportCodeAsync(o.Dana.Client, OutsideTitle)), "TRK-101"));
    }

    [Fact] // FLT-40-AC4 (negative): an import creating an outside inspection with results is refused with actor kind import (one records.regulatedaction.refused row) and no pack record exists
    public async Task FLT40_AC4_GivenImport_WhenOutsideReportCreated_ThenRefusedNothingStored()
    {
        var o = await OutsideWorldAsync("40a4");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var seq = await R12Rec.SeqAsync(fx, o.P.Org);
        var ex = await R12Rec.InvokeAsync(o.P.Org, ActorKind.User, o.Dana.Id, "import_batch", "PackRecordService", "CreateAsync",
            new { recordTypeCode = Report, siteId = o.P.North, assetId = o.P.Trk101, title = "PIR-IMPORT", fields = OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101) });
        Assert.True(ex is CodedException { Status: 403 } c && c.Code == PersonOnly, $"import: 403 {PersonOnly}, got {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, o.P.Org, seq, "user", "the import of an outside report");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, o.P.Org, Report));
    }

    [Fact] // FLT-40-AC5: the outside record signed derives valid through 15 February Y+1 and completes the PM with performed date 15 February; an own-shop record is unaffected by the outside fields
    public async Task FLT40_AC5_GivenOutsideAllPass_WhenSigned_ThenValidThroughAndPmCompletion()
    {
        var o = await OutsideWorldAsync("40a5");
        var pm = await PeriodicPmAsync(fx, o.P.Org);
        var trk102 = await VehicleAsync(fx, o.P.W, "TRK-102");
        await SweepAsync(o.P.Org, At(1, 17, 5));
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101));
        await SignOkAsync(fx, o.Dana, rec, 2);
        Assert.Equal([R5.Iso(Date(2, 15, 1))], await CurrentValidityAsync(fx, o.P.Org, o.P.Trk101, Report));
        Assert.Equal(R5.Iso(Date(2, 15)), (await InstanceOkAsync(fx, o.P.Org, pm, o.P.Trk101)).LastCompletion);
        var own = await SignedReportAsync(fx, o.P, Date(2, 16), FourPass, asset: trk102, title: "PIR-OWN");
        Assert.Equal("true", (await RecordStateAsync(fx, o.P.Org, own)).Split('|')[1]);
    }

    [Fact] // FLT-40-AC6: Bravo and an Alpha user outside Depot North opening the record and running the register get the unknown 404 bodies; Bravo naming Alpha's document as scan gets the same answer as an unknown document id
    public async Task FLT40_AC6_GivenOtherOrgOrOutOfSite_WhenRecordRegisterAndScan_Then404()
    {
        var o = await OutsideWorldAsync("40a6");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101));
        await SignOkAsync(fx, o.Dana, rec, 2);
        var alphaDoc = await ScanAsync(fx, o.P.W, o.P.Trk101);
        var code = await ReportCodeAsync(o.Dana.Client, OutsideTitle);
        var bravo = await F2.BravoFleetAsync(fx, o.P.W, "40a6");
        var unknownReport = await NotFoundAsync(await RunAsync(o.Dana.Client, "fleet_qa_unknown_" + Hex(4)), "unknown report");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (o.P.X.OutOfSite, "out of site") })
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who + " record");
        var bravoRun = await RunAsync(bravo.AdminA, code);
        if (!Ok(bravoRun)) Assert.Equal(unknownReport, await NotFoundAsync(bravoRun, "Bravo's register"));
        else Assert.DoesNotContain("TRK-101", await bravoRun.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var bw = new W(bravo, o.P.W.PackId, await VehicleClassAsync(fx, bravo.Org));
        var bTruck = await VehicleAsync(fx, bw, "BTR-1");
        var withAlpha = await CreateReportAsync(bravo.AdminA, bravo.South, bTruck, OutsideFields(bravo.AdminAId, Date(2, 15), bTruck, copy: true, scan: alphaDoc), "B-PIR-1");
        var withUnknown = await CreateReportAsync(bravo.AdminA, bravo.South, bTruck, OutsideFields(bravo.AdminAId, Date(2, 15), bTruck, copy: true, scan: Guid.CreateVersion7()), "B-PIR-2");
        Assert.Equal((int)withUnknown.StatusCode, (int)withAlpha.StatusCode);
        Assert.Equal(await NotFoundOrTextAsync(withUnknown), await NotFoundOrTextAsync(withAlpha));
    }

    private static async Task<string> NotFoundOrTextAsync(HttpResponseMessage res) =>
        res.StatusCode == System.Net.HttpStatusCode.NotFound ? await NotFoundAsync(res, "document reference") : System.Text.RegularExpressions.Regex.Replace(await res.Content.ReadAsStringAsync(),
            "\"(traceId|id)\":\"[^\"]*\"", string.Empty);

    [Fact] // FLT-40-AC6 negative controls: NC1 an Alpha user runs the register and sees TRK-101; NC2 an Alpha user adds an addendum (200)
    public async Task FLT40_AC6_NC_GivenAlpha_WhenRegisterAndAddendum_ThenServed()
    {
        var o = await OutsideWorldAsync("40a6n");
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await OutsideRecordAsync(o, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101));
        await SignOkAsync(fx, o.Dana, rec, 2);
        Assert.NotNull(RowOfTag(await RowsAsync(o.Dana.Client, await ReportCodeAsync(o.Dana.Client, OutsideTitle)), "TRK-101")); // NC1
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(o.Dana.Client, rec, "report_kept_by", "Fleet office, Depot North", "Paper copy filed in the office"), "NC2");
    }
}
