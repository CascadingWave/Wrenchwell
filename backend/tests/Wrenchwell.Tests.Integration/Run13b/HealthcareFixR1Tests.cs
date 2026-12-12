using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1 review fix items (QA, red first; orchestrator review of 07d172fe), integration part. Reuses the R1 world (HR1: the shipped
/// healthcare pack on at Plant 1). Synthetic data only.
/// FX3. GET /reports/{code}/rows: the reserved keys (siteId, from, to, page, pageSize, asOf) are excluded before the at-most-20 filter bound;
///      a filter value over 200 characters is a 400 validation problem naming the parameter (never silently dropped). The asOf case is a
///      PIN with the code of 07d172fe: asOf is read by its own Day(req, "asOf"), independent of ReportFilters, so the reserved-key bound cannot
///      drop it today; it guards the fix.
/// FX4. A FAILED hcf_outside_party_test with no asset (no assetId, no asset field) is 422 naming assetId and nothing is written. PIN with the
///      code of 07d172fe (the refusal is thrown in CreatedAsync inside the request transaction, which rolls back); the red half of the item is
///      the structural Run13bFixR1Tests.FX4.
/// </summary>
public sealed class HealthcareFixR1Tests(TestDatabase fx)
{
    private static string RowsPath(string code) => $"{Reports}/{code}/rows";

    [Fact] // FX3 (red): a filter value of 201 characters answers 400 naming the parameter
    public async Task FX3_GivenFilterValueOver200_WhenReportRun_Then400NamingParameter()
    {
        var w = await WorldAsync(fx, "fx3a");
        var res = await w.Ines.GetAsync($"{RowsPath(WaiversReport)}?siteId={w.Plant1}&kind={new string('a', 201)}");
        await R9Calc.RefusedAsync(res, 400, null, "kind", "a filter value of 201 characters");
    }

    [Fact] // FX3 (boundary pin): a filter value of exactly 200 characters is accepted
    public async Task FX3_GivenFilterValueOf200_WhenReportRun_ThenOk()
    {
        var w = await WorldAsync(fx, "fx3b");
        var res = await w.Ines.GetAsync($"{RowsPath(WaiversReport)}?siteId={w.Plant1}&kind={new string('a', 200)}");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"a filter value of 200 characters is accepted: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // FX3 (pin): 25 query parameters (19 others first, then the six reserved keys): the as-of date still applies
    public async Task FX3_GivenTwentyFiveParameters_WhenReportRun_ThenAsOfHonoured()
    {
        var w = await WorldAsync(fx, "fx3c"); // site today is 03-02 (H1)
        var doc = await DocumentAsync(fx, w, "CMS waiver letter");
        var id = await RecordAsync(w.Ines, Body(RecordType(w, Waiver), w.Plant1, "CMS waiver east wing", WaiverFields(w.Plant1, doc, Dy(6, 1))), "the waiver");
        var others = string.Join("&", Enumerable.Range(1, 19).Select(i => $"x{i:00}=v{i}"));
        var reserved = $"siteId={w.Plant1}&from={Dy(1, 1)}&to={Dy(12, 31)}&page=1&pageSize=500&asOf={Dy(7, 1)}";
        var body = await R9Calc.OkAsync(await w.Ines.GetAsync($"{RowsPath(WaiversReport)}?{others}&{reserved}"), "the waiver report with 25 parameters");
        var row = RowWith(R9Calc.Items(body["items"]), "recordId", id.ToString());
        Assert.True(row is not null, "the waiver report lists the waiver: " + body.ToJsonString());
        // review 06-01 is after the site today (03-02) and before asOf (07-01): true only when asOf is honoured
        Assert.Equal("true", S(row, "reviewPassed"));
    }

    [Fact] // FX4 (pin): a failed outside-party test with no asset is 422 naming assetId; no record of the type, no records.packrecord.created row, no work order
    public async Task FX4_GivenFailedOutsideTestWithoutAsset_WhenCreated_Then422NothingWritten()
    {
        var w = await WorldAsync(fx, "fx4", At(11, 27, 10));
        // the recorder may create work orders, so the only refusal left is the missing asset
        var marcus = await PersonAsync(fx, w, "Marcus", [.. RecorderVerbs, "work_orders.view", "work_orders.create"]);
        var report = await DocumentAsync(fx, w, "Vendor load test report");
        var fields = new Dictionary<string, object?>
        {
            ["asset"] = null, ["company"] = "Northline Power", ["person"] = "R. Dube", ["performed_at"] = Iso(At(11, 27, 9)), ["result"] = "fail",
            ["report"] = report.ToString(), ["note"] = null, ["late_reason"] = null,
        };
        var seq = await Wrenchwell.Tests.Integration.Run12.R12Rec.SeqAsync(fx, w.Org);
        var res = await CreateRecordAsync(marcus.Client, Body(RecordType(w, Outside), w.Plant1, "Vendor load test", fields));
        await R9Calc.RefusedAsync(res, 422, null, "assetId", "a failed outside-party test with no asset");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Outside));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RecordCreated)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order"));
    }
}
