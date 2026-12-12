using System.Net;
using System.Text.Json.Nodes;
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
/// Run 13 R4, FLT-51 (red first): the file after disposal. The vehicle packet builds for a disposed vehicle with the disposal date and reason
/// on the cover and the "files in retention" section; the report fleet files in retention (source pack_files_in_retention) has one row per
/// disposed vehicle and record type (count, earliest review date, on legal hold, waiting) and no purge action; the stamps read gains the
/// filter assetId; Fleet types stay purge:false (422 "cannot be purged"); a legal hold removes the review date. Seams G9, G10 and:
/// G11 (QA, assumed beyond the contract): a person corrects the disposal date with PATCH /assets/{id}/disposal {disposalDate, reason,
///     rowVersion} (the FL3 protected-attribute path; audited assets.protectedfield.changed with old and new date); AI and import callers
///     are refused 403 (protected_attribute_person_only per the entry, or regulated_action_person_only per F1239: both accepted, raised at Gate 4).
/// The disposal date itself is set by set-up SQL (the database clock checks it, contract 10).
/// </summary>
public sealed class FleetR4Flt51Tests(TestDatabase fx)
{
    private sealed record Dw(Pi P, R2Pack.Person Gina, Guid T207, Guid Report1, Guid Report2, Guid Wo);

    private async Task<Dw> DisposedWorldAsync(string key, bool alsoSouth = false, int dvirs = 90)
    {
        var p = await R4WorldAsync(fx, key, alsoSouth: alsoSouth);
        var gina = await GinaAsync(fx, p.W);
        var t207 = await F2.TruckAsync(fx, p.W, "T-207", company: "AF-207");
        await QualifyAsync(fx, p.W, p.Luis.Id);
        var r1 = await SignedReportAsync(fx, p, Date(2, 3), FourPass, asset: t207, title: "PIR-0203");
        var r2 = await SignedReportAsync(fx, p, Date(3, 3), FourPass, asset: t207, title: "PIR-0303");
        var wo = await F3.OrderAsync(fx, p.W, t207, await TypeAsync(fx, p.Org, "corrective"), "WO-2027-0120 Mirror bracket");
        await MoveAsync(fx, p.W, At(3, 10, 7));
        var jamal = await DriverOfAsync(fx, p.W);
        var dvir = F2.IdOf(await F2.NoDefectReportAsync(jamal, t207));
        if (dvirs > 1) await CopyDvirsAsync(fx, dvir, Date(12, 10, -1), dvirs - 1);
        await MoveAsync(fx, p.W, At(3, 15, 12));
        await DisposedOnAsync(fx, t207, Date(3, 15));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET disposal_method = 'Sold at auction' WHERE id = @a", ("a", t207));
        return new Dw(p, gina, t207, r1, r2, wo);
    }

    private static string DisposalPath(Guid asset) => $"{F13.Assets}/{asset}/disposal";

    [Fact] // FLT-51-AC1: vehicle 207 disposed 15 March "Sold at auction": on 4 October Gina's vehicle packet builds and the cover shows the disposal date, the reason and the files-in-retention section; the vehicle is found under the disposed filter
    public async Task FLT51_AC1_GivenDisposedVehicle_WhenPacketRequested_ThenBuildsWithDisposalOnCover()
    {
        var d = await DisposedWorldAsync("51a1", dvirs: 3);
        await MoveAsync(fx, d.P.W, At(10, 4, 9));
        var pk = Ready(await PacketAsync(d.P.X, d.Gina.Client, d.T207));
        Assert.Contains(D(3, 15), pk.Text, StringComparison.Ordinal);
        Assert.Contains("Sold at auction", pk.Text, StringComparison.Ordinal);
        Assert.Contains("files in retention", pk.Text, StringComparison.OrdinalIgnoreCase);
        var list = await R9Calc.ListAsync(d.Gina.Client, F13.V1 + "/fleet/vehicles?status=disposed");
        Assert.Contains(list, v => R9Calc.G(v, "id") == d.T207 || R9Calc.G(v, "assetId") == d.T207);
    }

    [Fact] // FLT-51-AC2: the files in retention report on 4 October shows per record type the count, the earliest review date and 0 on hold for the stamped files, "waiting" for the open work order, and no row offers a purge action
    public async Task FLT51_AC2_GivenStampedFiles_WhenReportRead_ThenReviewDatesAndWaiting()
    {
        var d = await DisposedWorldAsync("51a2");
        await PassAsync(d.P.Dana, At(10, 4, 6));
        await MoveAsync(fx, d.P.W, At(10, 4, 9));
        var code = await FilesCodeAsync(d.Gina.Client);
        var rows = (await RowsAsync(d.Gina.Client, code)).Where(r => r.ToJsonString().Contains("T-207", StringComparison.Ordinal) || r.ToJsonString().Contains(d.T207.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(rows);
        var dvir = rows.FirstOrDefault(r => Col(r, "record_type") == Dvir);
        Assert.True(dvir is not null, "a DVIR row for vehicle 207: " + string.Join(" | ", rows.Select(r => r.ToJsonString())));
        Assert.Equal("90", Col(dvir, "count"));
        Assert.False(string.IsNullOrEmpty(Col(dvir, "earliest_review_date")), "the DVIR row shows its earliest review date");
        Assert.Equal("0", Col(dvir, "on_hold"));
        var report = rows.First(r => Col(r, "record_type") == Report);
        Assert.Equal("2", Col(report, "count"));
        var wo = rows.FirstOrDefault(r => Col(r, "record_type") == "work_order");
        Assert.True(wo is not null && wo.ToJsonString().Contains("waiting", StringComparison.OrdinalIgnoreCase), "the work order row reads waiting");
        Assert.All(rows, r => Assert.DoesNotContain("purge", r.ToJsonString(), StringComparison.OrdinalIgnoreCase));
        NoClaim(string.Join(" ", rows.Select(r => r.ToJsonString())), "files in retention rows");
    }

    [Fact] // FLT-51-AC3 (negative): a purge policy for the periodic report type answers 422 (cannot be purged); a pass on 1 January Y+3 removes nothing of the vehicle file
    public async Task FLT51_AC3_GivenPurgeAttempts_WhenSavedAndRun_ThenRefusedAndNothingRemoved()
    {
        var d = await DisposedWorldAsync("51a3", dvirs: 3);
        var type = await R2Pack.TypeIdAsync(fx, d.P.Org, Report);
        await RefusedAsync(await PurgePolicyAsync(d.P.Dana, type), 422, "cannot be purged", "purge policy for the periodic report");
        var before = await fx.CountAsync(d.P.Org, "SELECT count(*) FROM app.pack_record WHERE asset_id = @a", ("a", d.T207));
        await PassAsync(d.P.Dana, At(1, 1, 6, yearOffset: 3));
        Assert.Equal(before, await fx.CountAsync(d.P.Org, "SELECT count(*) FROM app.pack_record WHERE asset_id = @a", ("a", d.T207)));
    }

    [Fact] // FLT-51-AC4: a legal hold placed on 20 September over the two periodic reports: the list shows them on legal hold with no review date, the packet still builds and its cover counts 2 files on hold
    public async Task FLT51_AC4_GivenLegalHold_WhenListAndPacket_ThenOnHoldNoReviewDate()
    {
        var d = await DisposedWorldAsync("51a4", dvirs: 3);
        await PassAsync(d.P.Dana, At(9, 19, 6));
        await MoveAsync(fx, d.P.W, At(9, 20, 9));
        foreach (var r in new[] { d.Report1, d.Report2 }) await R9Calc.OkAsync(await HoldRecordAsync(d.P.Dana, r), "legal hold");
        await MoveAsync(fx, d.P.W, At(10, 4, 9));
        var rows = await RowsAsync(d.Gina.Client, await FilesCodeAsync(d.Gina.Client));
        var report = rows.First(r => Col(r, "record_type") == Report && r.ToJsonString().Contains("T-207", StringComparison.Ordinal));
        Assert.Equal("2", Col(report, "on_hold"));
        Assert.Contains("on legal hold", report.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(string.IsNullOrEmpty(Col(report, "earliest_review_date")) || Col(report, "earliest_review_date") == "null", "no review date on hold");
        var pk = Ready(await PacketAsync(d.P.X, d.Gina.Client, d.T207));
        Assert.Matches("(?i)2[^0-9]{0,40}hold|hold[^0-9]{0,40}2", pk.Text);
    }

    [Fact] // FLT-51-AC5: Bravo's administrator and the Alpha administrator limited to Depot South see no rows for vehicle 207: GET /records/stamps?assetId= answers an empty page, the files report lists no row and the vehicle detail answers 404
    public async Task FLT51_AC5_GivenOtherOrgOrOutOfSite_WhenStampsAndReportRead_ThenNoRows()
    {
        var d = await DisposedWorldAsync("51a5", dvirs: 3);
        await PassAsync(d.P.Dana, At(10, 4, 6));
        var bravo = await F2.BravoFleetAsync(fx, d.P.W, "51a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (d.P.X.OutOfSite, "Depot South only") })
        {
            Assert.Empty(await R9Calc.ListAsync(c, StampsOfAsset(d.T207)));
            var run = await RunAsync(c, await FilesCodeAsync(c));
            if (run.StatusCode == HttpStatusCode.OK)
                Assert.DoesNotContain(d.T207.ToString(), await run.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            await SameNotFoundAsync(() => c.GetAsync($"{F13.Assets}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{F13.Assets}/{d.T207}"), who + " vehicle detail");
        }
    }

    [Fact] // FLT-51-AC5 negative controls: NC1 Gina sees the stamp rows of vehicle 207; NC2 Gina requests the packet (2xx)
    public async Task FLT51_AC5_NC_GivenGina_WhenStampsAndPacket_ThenServed()
    {
        var d = await DisposedWorldAsync("51a5n", dvirs: 3);
        await PassAsync(d.P.Dana, At(10, 4, 6));
        Assert.NotEmpty(await R9Calc.ListAsync(d.Gina.Client, StampsOfAsset(d.T207))); // NC1
        Assert.True((await RequestPacketAsync(d.Gina.Client, d.T207)).IsSuccessStatusCode, "NC2 packet request");
    }

    [Fact] // FLT-51-AC6: an AI actor and an import changing the disposal date to 1 March are refused 403 and change nothing; the person's correction to 14 March with a reason is audited with old and new date, actor kind and source (seam G11)
    public async Task FLT51_AC6_GivenNonPersonAndPerson_WhenDisposalDateChanged_ThenPersonOnlyAndAudited()
    {
        var d = await DisposedWorldAsync("51a6", dvirs: 1);
        var rv = await Wrenchwell.Tests.Integration.Infrastructure.R4Assets.RowVersionAsync(d.P.Dana, d.T207);
        foreach (var (kind, source) in new[] { (ActorKind.Ai, "ai"), (ActorKind.User, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(d.P.Org, kind, kind == ActorKind.User ? d.P.X.AdminAId : Guid.CreateVersion7(), source, "AssetService", "DisposeAsync",
                new { disposalDate = D(3, 1), disposalMethod = "Sold at auction", reasonText = "Date from the auction house", rowVersion = rv }, [d.T207]);
            Assert.True(ex is CodedException { Status: 403 } c && (c.Code == AttributePersonOnly || c.Code == ActionPersonOnly), $"{kind}/{source}: 403 person only, got {R12Rec.Show(ex)}");
        }

        Assert.Equal(D(3, 15), await AssetColumnAsync(fx, d.P.Org, d.T207, "disposal_date"));
        // Run 13 R5 F1288 (disclosed existing-test change, owed by r5_contract.md): PATCH /assets/{id}/disposal now checks "not in the future"
        // against the DATABASE business date, so the scenario-year date D(3, 14) of Y (a real future date) is refused. The correction moves to a
        // real past date (the day before the database business date); every assertion is kept, on that date.
        var corrected = RealDay(-1);
        var res = await d.P.Dana.SendAsync(HttpMethod.Patch, DisposalPath(d.T207),
            new Dictionary<string, object?> { ["disposalDate"] = corrected, ["reason"] = "Bill of sale dated the 14th", ["rowVersion"] = rv });
        await R9Calc.OkAsync(res, "the person corrects the disposal date");
        Assert.Equal(corrected, await AssetColumnAsync(fx, d.P.Org, d.T207, "disposal_date"));
        var audit = await AuditTextAsync(fx, d.P.Org, ProtectedChanged, d.T207);
        foreach (var t in new[] { D(3, 15), corrected, "Bill of sale dated the 14th", "user" }) Assert.Contains(t, audit, StringComparison.Ordinal);
    }
}
