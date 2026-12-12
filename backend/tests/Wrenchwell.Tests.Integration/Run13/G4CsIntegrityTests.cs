using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run6;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Gate 4 Compliance/Security pass (red first, STAGED: not compiled, not run). Synthetic data only. One test per Medium-or-higher finding of
/// docs/security/run13_gate4_compliance_security.md other than the return paths (G4CsReturnPathTests):
/// CS13-3 (N1) the attribute batch "correction" with no value starting on that date becomes a back-dated "changed" row (ClassPackRules.cs:227-236),
///        skipping the R-FIX2 R2-5 refusal that EnsureBatchAsync applies to "changed" only (AttributeValues.cs:278).
/// CS13-4 (N3) concurrent wrong signature PINs: BadgePinCheck.cs:25 reads the badge without a row lock; the row_version loser answers 409 before its
///        failed attempt and its sign_in_failed row are written, so N parallel guesses count about one.
/// CS13-5 (DF-1) the Fleet dashboard tile sums one report page (PackDashboardPage.cs:178 asks 500, ReportRunner.cs:25/:132 caps at 200).
/// CS13-6 (DF-2) the board counts open orders (and roadside due, outside copy, late DVIRs) by asset_id, not the effective vehicle
///        (FleetR4BoardSources.cs:171, :179, :188, :207; rule Data/PackRecordVehicles.cs:8-11).
/// CS13-7 (DF-3) the vehicle-file cover reads the outside-copy flag from the raw locked fields (FleetR4CoverFinders.cs:145-150), not the fields
///        with addenda applied, so it contradicts the board and the outside-copies report.
/// CS13-8 (DF-4) the single-record export nulls the incident role but keeps the target of a link of kind incident (ExportService.cs:119, :868-872;
///        the packet removes it, PacketSafetyKinds.cs:219-220).
/// </summary>
public sealed class G4CsIntegrityTests(TestDatabase fx)
{
    // ============================================================================ CS13-3 (N1)

    [Fact] // CS13-3 (red): owner Delta Lease Co from 1 March and Echo Lease Co from 1 April; on 1 May Hannah posts a batch "correction" dated 15 March (no value starts that day) with a reason: 422 on effectiveFrom, no row, the value on 20 March is still Delta Lease Co (today 200: a "changed" row on 15 March rewrites March)
    public async Task CS13_3_GivenNoChainHead_WhenBatchCorrectionBackdated_Then422AndHistoryKept()
    {
        var w = await WorldAsync(fx, "g4cs3", At(2, 20, 9));
        var hannah = await HannahAsync(fx, w);
        var t102 = await VehicleAsync(fx, w, "T-102");
        Now = At(3, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(3, 1), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"))), "Delta from 1 March");
        Now = At(4, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(4, 1), "changed", null, (OwnerName, "Echo Lease Co"))), "Echo from 1 April");
        Now = At(5, 1, 9);
        var rowsBefore = await AttrRowsAsync(fx, w.Org, t102, OwnerName);

        var res = await BatchAsync(hannah.Client, t102, BatchBody(D(3, 15), "correction", "Lease paperwork shows a mid-March change", (OwnerName, "Shadow Lease Co")));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest,
            $"a correction where no value starts on that date is refused like the single route (AttributeValues.cs:108-109): {(int)res.StatusCode} {text}");
        Assert.Contains("effectiveFrom", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rowsBefore, await AttrRowsAsync(fx, w.Org, t102, OwnerName));
        Assert.Equal("Delta Lease Co", await AttrValueAsync(hannah.Client, t102, OwnerName, D(3, 20)));
    }

    [Fact] // CS13-3 control (F1249 kept): an attribute with NO value at all takes its first value through a batch correction (the owner name the wrong value lacked)
    public async Task CS13_3_NC_GivenNoValueAtAll_WhenBatchCorrection_ThenFirstValue()
    {
        var w = await WorldAsync(fx, "g4cs3n", At(2, 20, 9));
        var hannah = await HannahAsync(fx, w);
        var t103 = await VehicleAsync(fx, w, "T-103");
        Now = At(3, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t103, BatchBody(D(3, 1), "correction", "Owner name was missing on the lease entry", (OwnerName, "Delta Lease Co"))),
            "first value by correction");
        Assert.Equal("Delta Lease Co", await AttrValueAsync(hannah.Client, t103, OwnerName, D(3, 2)));
    }

    // ============================================================================ CS13-4 (N3)

    [Fact] // CS13-4 (red): 12 wrong PINs posted at once on Jamal's badge session: every 403 pin_invalid is counted and audited (failed_pin_attempts and sign_in_failed rows equal the refusals, or the badge locks at the threshold); no 409 concurrency answer leaks an uncounted guess
    public async Task CS13_4_GivenParallelWrongPins_WhenPosted_ThenEveryGuessCounted()
    {
        var d = await DvirWorldAsync(fx, "g4cs4");
        await F2.MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var threshold = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold::int FROM app.tenant_configuration"));
        var tries = Math.Max(12, threshold + 2);
        var results = await Task.WhenAll(Enumerable.Range(0, tries).Select(i => PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], (1000 + i).ToString("0000")))));
        Assert.DoesNotContain(results, r => r.StatusCode == HttpStatusCode.Conflict); // a lost concurrency race must not answer an uncounted guess
        var refused = results.Count(r => r.StatusCode == HttpStatusCode.Forbidden);
        var attempts = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c,
            "SELECT coalesce(max(failed_pin_attempts), 0)::int FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", d.Jamal.Id)));
        var locked = await fx.CountAsync(d.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND locked_until IS NOT NULL", ("u", d.Jamal.Id));
        var audited = await fx.CountAsync(d.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.sign_in_failed' AND entity_type = 'badge_token' AND new_value->>'path' = 'signature'");
        Assert.True(locked == 1, $"{tries} wrong PINs at once lock the badge (threshold {threshold}); attempts counted {attempts}");
        Assert.True(audited >= Math.Min(refused, threshold), $"each refused guess before the lock is audited: {audited} rows for {refused} refusals");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
    }

    // ============================================================================ CS13-5 (DF-1)

    [Fact] // CS13-5 (red; Tier 1 candidate: a figure computed differently from its definition): 205 vehicles at Depot North, one hold on the vehicle whose tag sorts last: the "holds awaiting certification" tile reads 1 (today 0: the tile sums the first 200 rows only)
    public async Task CS13_5_GivenMoreThanOnePage_WhenTileRead_ThenAllVehiclesSummed()
    {
        var p = await R4WorldAsync(fx, "g4cs5");
        var yard = await YardAsync(fx, p.W);
        for (var i = 0; i < 205; i++) await fx.AssetAsync(p.Org, p.W.VehicleClass, yard, $"A-{i:000}");
        var last = await VehicleAsync(fx, p.W, "ZZ-999");
        await HoldOnAsync(fx, p.W, last);
        var harriet = await FleetManagerAsync(fx, p.W, "Harriet");
        var home = await R6Dash.HomeAsync(harriet.Client, "the fleet manager");
        var holds = R6Dash.Tiles(home).FirstOrDefault(t => ((string?)t["ref"] ?? string.Empty).Contains("hold", StringComparison.Ordinal));
        Assert.True(holds is not null, "the holds tile is on the fleet manager's page: " + string.Join(", ", R6Dash.Refs(home)));
        Assert.True(R6Dash.Value(holds!) >= 1m, "the tile sums every vehicle of the viewer's sites, not the first report page");
    }

    // ============================================================================ CS13-6 (DF-2)

    [Fact] // CS13-6 (red; Tier 1 candidate): an open out-of-service order filed on T-114 and corrected by addendum to T-115: the board shows 1 open order on T-115 and 0 on T-114 (today 1 on T-114, 0 on T-115)
    public async Task CS13_6_GivenOrderCorrectedToAnotherVehicle_WhenBoardRead_ThenCountedOnEffectiveVehicle()
    {
        var p = await R4WorldAsync(fx, "g4cs6");
        var gina = await GinaAsync(fx, p.W);
        var t114 = await TruckAsync(fx, p.W, "T-114");
        var t115 = await TruckAsync(fx, p.W, "T-115", company: "AF-115");
        await F2.MoveAsync(fx, p.W, At(3, 10, 8, 15));
        var order = await OrderWithRepairsAsync(fx, p.W, gina.Client, t114, At(3, 10, 8, 15), "OOS-G4CS6");
        await R9Calc.OkAsync(await F5.CorrectVehicleAsync(gina.Client, order.Record, t115, "Officer wrote the wrong unit number"), "vehicle corrected to T-115");
        Assert.Equal(t115.ToString(), await F5.EffectiveVehicleAsync(gina.Client, order.Record), ignoreCase: true);
        var rows = await RowsAsync(gina.Client, await BoardCodeAsync(gina.Client));
        Assert.Equal("1", Col(RowOf(rows, "T-115"), "open_out_of_service_orders"));
        Assert.Equal("0", Col(RowOf(rows, "T-114"), "open_out_of_service_orders"));
    }

    // ============================================================================ CS13-7 (DF-3)

    [Fact] // CS13-7 (red): T-207's outside periodic report signed with no copy on file, then the copy is added by addendum: the vehicle-file cover shows the outside copy as found (today "missing", while the board and the outside-copies report show it on file)
    public async Task CS13_7_GivenCopyAddedByAddendum_WhenPacketBuilt_ThenCoverMatchesBoard()
    {
        var p = await R4WorldAsync(fx, "g4cs7");
        var gina = await GinaAsync(fx, p.W);
        var t207 = await BusAsync(fx, p.W, "T-207");
        var recorder = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], [.. InspectorVerbs, "reports.view"]);
        await F2.MoveAsync(fx, p.W, At(2, 2, 10));
        var outside = await ReportAsync(recorder.Client, p.North, t207, OutsideFields(recorder.Id, Date(1, 20), t207, entity: "Gulf Coast Truck Repair"), "PIR-GULF");
        await ComponentsAsync(recorder.Client, outside, FourPass);
        await SignOkAsync(fx, recorder, outside, 2, "record the outside report");
        await F2.MoveAsync(fx, p.W, At(2, 10, 10));
        var scan = await ScanAsync(fx, p.W, t207);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(recorder.Client, outside, "copy_on_file", "true", "Copy received by mail"), "addendum copy_on_file");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(recorder.Client, outside, "scan", scan.ToString(), "Copy received by mail"), "addendum scan");
        var board = RowOf(await RowsAsync(gina.Client, await BoardCodeAsync(gina.Client)), "T-207");
        Assert.NotEqual("true", Col(board, "outside_copy_missing")); // premise: the board applies the addenda
        var pk = Ready(await PacketAsync(p.X, gina.Client, t207));
        Assert.NotEqual("missing", Status(CoverItem(pk, "outside")));
    }

    // ============================================================================ CS13-8 (DF-4)

    private static readonly Regex IncidentRole = new("\"role\"\\s*:\\s*\"incident\"", RegexOptions.CultureInvariant);

    [Fact] // CS13-8 (red): PR-2027-01 carries a link of KIND incident to INC-0008; Quinn (fails the incident rule) exports PR-2027-01: neither the incident id nor role incident is in the file (today related.json and the records.packlink.added payload keep target_id = INC-0008)
    public async Task CS13_8_GivenIncidentKindLink_WhenNonIncidentViewerExports_ThenTargetNotInFile()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "g4cs8");
        await R12R6.ShippedOnAsync(fx, r.X, r.X.South);
        var review = await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var inc8 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(r.Ines.Client, r.X.South, "INC-0008", R6Inv.Fields(R6Inv.PermitSpaceEntry, Now.AddHours(-1))), "INC-0008"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, review, "incident", inc8), "PR-2027-01 links INC-0008 (kind incident)");
        Assert.Equal(1L, await fx.CountAsync(r.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND target_id = @t", ("r", review), ("t", inc8))); // NC premise
        var quinn = await R4P.PersonAsync(fx, r.X, "Quinn", [r.X.South], "pack_records.view", "records.export");
        await R12R6.SameAsUnknownAsync(quinn.Client, await R12R6.GetAsync(quinn.Client, inc8), "premise: Quinn cannot read INC-0008");
        var export = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(quinn.Client, R2Pack.Exports,
            new { kind = "single_record", entityType = "pack_record", entityId = review, formats = new[] { "electronic" } }), "Quinn exports PR-2027-01"));
        var text = string.Join("\n", (await R2.DownloadExportAsync(quinn.Client, export)).Values.Select(b => Encoding.UTF8.GetString(b)));
        Assert.DoesNotContain(inc8.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(IncidentRole, text); // G4 copy-in: xUnit2008 (was Assert.False(IncidentRole.IsMatch(text)))
    }
}
