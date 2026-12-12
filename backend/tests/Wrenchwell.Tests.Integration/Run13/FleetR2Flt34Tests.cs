using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-34 (red first): a defect reported by someone else (FL11, contract 9; D7). A staff request with defectReport true on a vehicle
/// is converted in the same transaction when fleet.dvir.request_auto_convert is on (default) into a dvir record with source reported_by and
/// status reported (no driver signature), one hold per defect, a work order; a person with requests.triage converts any other request through
/// POST /requests/{id}/convert-to-record (status converted_to_record, a second conversion 409 request_already_converted); the driver's next report
/// links the reported-by record; all or nothing.
/// QA note: the anonymous public intake form needs the Run 3 mail-sink harness (TriageQa); AC2's "public submission" is driven here as an
/// ordinary request without the defect flag (it is never auto-converted); the anonymous path itself is owed to the E2E slice.
/// </summary>
public sealed class FleetR2Flt34Tests(TestDatabase fx)
{
    private const string Cracked = "Fifth wheel lock looks cracked";

    private sealed record Rq(Dv D, R2Pack.Person Priya, R2Pack.Person Sofia);

    private async Task<Rq> RqWorldAsync(string key, bool alsoSouth = false)
    {
        var d = await DvirWorldAsync(fx, key, alsoSouth);
        var priya = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Priya", d.North);
        var sofia = await ReviewerAsync(fx, d.W.X, "Sofia", d.North);
        await R12Rec.CreatedAsync(await InstantiateAsync(d.Dana, CertifierTemplate, sofia.Id, d.North, "Certifies DVIR repairs at the depot"), "Sofia: certifier template");
        return new Rq(d, priya, sofia);
    }

    private async Task<(Guid Request, Guid Record)> AutoConvertedAsync(Rq q)
    {
        // Developer fix (review R2 item 3a, F1279): only a staff entry (requests.triage at the site) auto-converts; Priya (Operator, no triage)
        // now leaves an ordinary new request (FleetFix1Tests 3a), so a triage user, Ravi, enters the defect report. Not Sofia: with fix 3b the
        // requester is reported_by and is separated from certifying it, and Sofia certifies in AC3
        var ravi = await ReviewerAsync(fx, q.D.W.X, "Ravi", q.D.North);
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var res = await RequestAsync(fx, ravi.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: true, group: "coupling");
        var request = R9Calc.Id(await R12Rec.CreatedAsync(res, "Ravi (triage) reports the cracked lock"));
        var row = (await RequestRowAsync(fx, q.D.Org, request)).Split('|');
        Assert.Equal("converted_to_record", row[0]);
        return (request, Guid.Parse(row[1]));
    }

    [Fact] // FLT-34-AC1 (Developer fix, review R2 item 3a, F1279: a triage user, Ravi, submits; Priya's own request stays new): Priya (Operator) submits a request on T-114 with defectReport true at 11:15, group coupling: the request is converted_to_record, a dvir record source reported_by status reported, one active defect_report hold, the defect review first, a work order; requests.request.converted_to_record and records.dvir.reported_by_recorded
    public async Task FLT34_AC1_GivenStaffDefectRequest_WhenSubmitted_ThenReportedByRecordHoldOrder()
    {
        var q = await RqWorldAsync("34a1");
        var (request, record) = await AutoConvertedAsync(q);
        var row = (await RecordRowAsync(fx, q.D.Org, record)).Split('|');
        Assert.Equal("reported", row[0]);
        Assert.Equal("reported_by", Str(await StoredFieldsAsync(fx, q.D.Org, record), "source"));
        var holds = (await HoldRowsAsync(fx, q.D.Org, q.D.T114)).Select(h => h.Split('|')).ToList();
        Assert.Single(holds);
        Assert.Equal(("active", "defect_report"), (holds[0][1], holds[0][2]));
        Assert.Equal("true", (await DefectRowsAsync(fx, q.D.Org, record)).Single().Split('|')[3]);
        Assert.Single(await WorkOrdersOfAsync(fx, q.D.Org, record));
        Assert.Empty(await SignatureRowsAsync(fx, q.D.Org, record));
        Assert.Equal(1L, await AuditAboutAsync(fx, q.D.Org, ConvertedToRecord, request));
        Assert.Equal(1L, await AuditAboutAsync(fx, q.D.Org, ReportedByRecorded, record));
    }

    [Fact] // FLT-34-AC2: an ordinary request (no defect flag) places no hold and is an ordinary request; after Sofia's convert-to-record the record and the hold exist and the request is converted_to_record; converting twice is 409 request_already_converted
    public async Task FLT34_AC2_GivenOrdinaryRequest_WhenSofiaConvertsTwice_ThenRecordThen409()
    {
        var q = await RqWorldAsync("34a2");
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: false, safety: true), "ordinary request"));
        Assert.Empty(await HoldRowsAsync(fx, q.D.Org, q.D.T114));
        Assert.NotEqual("converted_to_record", (await RequestRowAsync(fx, q.D.Org, request)).Split('|')[0]);
        Assert.Equal(0L, await DvirCountAsync(fx, q.D.Org));

        await MoveAsync(fx, q.D.W, At(3, 8, 13));
        await R12Rec.CreatedAsync(await ConvertAsync(q.Sofia.Client, request, ConvertBody(FifthWheel)), "Sofia converts");
        var row = (await RequestRowAsync(fx, q.D.Org, request)).Split('|');
        Assert.Equal("converted_to_record", row[0]);
        Assert.Equal(1L, await DvirCountAsync(fx, q.D.Org, q.D.T114));
        Assert.Equal(1L, await ActiveHoldsAsync(fx, q.D.Org, q.D.T114));
        await R9Calc.RefusedAsync(await ConvertAsync(q.Sofia.Client, request, ConvertBody(FifthWheel)), 409, RequestAlready, null, "the second conversion");
        Assert.Equal(1L, await DvirCountAsync(fx, q.D.Org));
    }

    [Fact] // FLT-34-AC2 (concurrency): two reviewers convert the same request at once: one succeeds, the other 409 request_already_converted, one record
    public async Task FLT34_AC2_GivenTwoReviewers_WhenConvertingAtOnce_ThenOneRecord()
    {
        var q = await RqWorldAsync("34a2c");
        var rita = await ReviewerAsync(fx, q.D.W.X, "Rita", q.D.North);
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: false), "ordinary request"));
        var both = await Task.WhenAll(ConvertAsync(q.Sofia.Client.Clone(Host(fx)), request, ConvertBody(FifthWheel)), ConvertAsync(rita.Client.Clone(Host(fx)), request, ConvertBody(FifthWheel)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, RequestAlready, null, "the losing conversion");
        Assert.Equal(1L, await DvirCountAsync(fx, q.D.Org));
        Assert.Equal(1L, await ActiveHoldsAsync(fx, q.D.Org, q.D.T114));
    }

    [Fact] // FLT-34-AC3 (Developer fix, review R2 item 3a, F1279: the reported-by record is entered by a triage user, Ravi, through AutoConvertedAsync): Jamal's start read on 9 March lists "reported by others: 1 open"; his report links the reported-by record (pack_record link); the hold clears only by Sofia's certified against a completed order; the reported-by record has no driver signature
    public async Task FLT34_AC3_GivenReportedByRecord_WhenDriverReportsAndShopCertifies_ThenLinkedAndCleared()
    {
        var q = await RqWorldAsync("34a3");
        var (_, record) = await AutoConvertedAsync(q);
        await MoveAsync(fx, q.D.W, At(3, 9, 6));
        var start = await StartAsync(q.D.Jamal.Client, q.D.T114);
        Assert.Equal("1", R9Calc.S(start["reportedByOthers"], "open"));
        var mine = IdOf(await DefectReportAsync(q.D.Jamal, q.D.T114, HornDead));
        Assert.Equal(1L, await fx.CountAsync(q.D.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind = 'pack_record' AND target_id = @t AND ended_at IS NULL",
            ("r", mine), ("t", record)));
        Assert.Equal(2L, await ActiveHoldsAsync(fx, q.D.Org, q.D.T114)); // no hold duplicated: the lock hold plus Jamal's horn hold

        var defect = (await DefectIdsAsync(fx, q.D.Org, record)).Single();
        var hold = await HoldOfDefectAsync(fx, q.D.Org, defect);
        var wo = (await WorkOrdersOfAsync(fx, q.D.Org, record)).Single();
        await MoveAsync(fx, q.D.W, At(3, 9, 14));
        await OrderStatusAsync(fx, wo, "completed");
        await CertifiedAsync(q.Sofia.Client, record, CertBody("certified", [defect], workOrder: wo), "Sofia certifies the reported-by defect");
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, q.D.Org, hold));
        Assert.Empty(await SignatureRowsAsync(fx, q.D.Org, record));
    }

    [Fact] // FLT-34-AC4 (negative): Priya (no assets.edit) placing a hold directly is 403; a defect request on an asset of a class without an intake target is an ordinary request (no hold, no record, no error)
    public async Task FLT34_AC4_GivenRequester_WhenHoldDirectOrNonVehicle_Then403AndOrdinaryRequest()
    {
        var q = await RqWorldAsync("34a4");
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var reason = await DefectReasonAsync(fx, q.D.W);
        Assert.Equal(HttpStatusCode.Forbidden, (await R5.PlaceAsync(q.Priya.Client, R5.HoldBody("asset", q.D.T114, reason, "Cracked fifth wheel lock"))).StatusCode);
        var cls = await fx.ClassAsync(q.D.Org, "Forklift " + Hex(4));
        var loc = await fx.LocationAsync(q.D.Org, q.D.North, "Dock " + Hex(4));
        var forklift = await R4Assets.CreateAssetAsync(q.D.Dana, R4Assets.NewAsset(cls, loc, "Forklift 2", "FL-" + Hex(4).ToUpperInvariant()));
        var res = await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, forklift, "Mast chain looks worn", defectReport: true, group: "other");
        var request = R9Calc.Id(await R12Rec.CreatedAsync(res, "a defect flag on a forklift"));
        Assert.NotEqual("converted_to_record", (await RequestRowAsync(fx, q.D.Org, request)).Split('|')[0]);
        Assert.Empty(await HoldRowsAsync(fx, q.D.Org, forklift));
        Assert.Equal(0L, await DvirCountAsync(fx, q.D.Org));
        Assert.Equal(1L, await fx.CountAsync(q.D.Org, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.work_request'::regclass AND conname = 'work_request_status_check'
            AND pg_get_constraintdef(oid) LIKE '%converted_to_incident%' AND pg_get_constraintdef(oid) LIKE '%converted_to_record%'
            """));
    }

    [Fact] // FLT-34-AC5: Bravo's reviewer and an Alpha reviewer at Depot South only converting Alpha's request and reading the record get the unknown-id 404 body; nothing is created
    public async Task FLT34_AC5_GivenBravoAndOutOfSiteReviewers_WhenConverting_ThenSame404()
    {
        var q = await RqWorldAsync("34a5", alsoSouth: true);
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: false), "ordinary request"));
        var bravo = await BravoFleetAsync(fx, q.D.W, "34a5");
        var bravoReviewer = await ReviewerAsync(fx, bravo, "BravoRev");
        var south = await ReviewerAsync(fx, q.D.W.X, "SouthRev", q.D.South);
        foreach (var c in new[] { bravoReviewer.Client, south.Client })
            await SameNotFoundAsync(() => ConvertAsync(c, Guid.CreateVersion7(), ConvertBody(FifthWheel)), () => ConvertAsync(c, request, ConvertBody(FifthWheel)), "convert Alpha's request");
        Assert.Equal(0L, await DvirCountAsync(fx, q.D.Org));
        Assert.Equal(0L, await DvirCountAsync(fx, bravo.Org));
    }

    [Fact] // FLT-34-AC5 NC1/NC2: Sofia at Depot North converts (2xx) and reads the converted record
    public async Task NC2_FLT34_AC5_GivenSofia_WhenConvertingAndReading_ThenServed()
    {
        var q = await RqWorldAsync("34a5n");
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: false), "ordinary request"));
        await R12Rec.CreatedAsync(await ConvertAsync(q.Sofia.Client, request, ConvertBody(FifthWheel)), "NC1: Sofia converts");
        var record = Guid.Parse((await RequestRowAsync(fx, q.D.Org, request)).Split('|')[1]);
        await R2Pack.GetAsync(q.Sofia.Client, record); // NC2
    }

    [Fact] // FLT-34-AC6: with the hold placement failing after the record row is written, Sofia's conversion fails: the request keeps its status, no record, hold or work order; the retry with the same X-Client-Operation-Id succeeds with exactly one record
    public async Task FLT34_AC6_GivenHoldPlacementFails_WhenConverting_ThenNothingThenRetryOne()
    {
        var q = await RqWorldAsync("34a6");
        await MoveAsync(fx, q.D.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, q.Priya.Client, q.D.Org, q.D.North, q.D.T114, Cracked, defectReport: false), "ordinary request"));
        var prior = (await RequestRowAsync(fx, q.D.Org, request)).Split('|')[0];
        var op = Guid.NewGuid().ToString();
        var failed = await WithInsertRefusedAsync(fx, "hold", q.D.Org, () => ConvertAsync(q.Sofia.Client, request, ConvertBody(FifthWheel), op));
        Assert.False(failed.IsSuccessStatusCode, $"the conversion fails with its hold: {(int)failed.StatusCode}");
        Assert.Equal(prior, (await RequestRowAsync(fx, q.D.Org, request)).Split('|')[0]);
        Assert.Equal(0L, await DvirCountAsync(fx, q.D.Org));
        Assert.Empty(await HoldRowsAsync(fx, q.D.Org, q.D.T114));
        Assert.Equal(0L, await WorkOrdersOnAssetAsync(fx, q.D.Org, q.D.T114));

        await R12Rec.CreatedAsync(await ConvertAsync(q.Sofia.Client, request, ConvertBody(FifthWheel), op), "the retry");
        Assert.Equal(1L, await DvirCountAsync(fx, q.D.Org));
        Assert.Equal("converted_to_record", (await RequestRowAsync(fx, q.D.Org, request)).Split('|')[0]);
    }
}
