using System.Net;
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
/// Run 13 R4, FLT-52 (red first): the Fleet board, a pack report definition over the registered source pack_fleet_board (contract 8: the
/// definition is fleet_*, the source pack_*), one row per live vehicle of the class within the caller's sites, the pack-declared
/// board_columns (an unknown kind is "not set up", never a throw), periodic_status "valid through &lt;date&gt;" / "past valid-through" /
/// "no report" (never compliant), the late-entry count by site-local month, the Fleet tiles ("Not set up" never 0) and read-only derived data.
/// Seam G10. Vehicle 311 "with no scheduled operation" is set up by retiring its instance of the pack PM (R3 Flt18 reading).
/// </summary>
public sealed class FleetR4Flt52Tests(TestDatabase fx)
{
    private sealed record Bd(Pi P, R2Pack.Person Gina, Guid T114, Guid T207, Guid T311);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Bd? _board;

    private async Task<Bd> BoardAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_board is not null) return _board;
            var p = await R4WorldAsync(fx, "52seed", alsoSouth: true);
            var gina = await GinaAsync(fx, p.W);
            await QualifyAsync(fx, p.W, p.Luis.Id);
            var t114 = await F2.TruckAsync(fx, p.W, "T-114");
            var t207 = await BusAsync(fx, p.W, "T-207");
            var t311 = await VehicleAsync(fx, p.W, "T-311");
            var pm = await PeriodicPmAsync(fx, p.Org);
            await SweepAsync(p.Org, At(2, 2, 5));
            await RetirePmInstanceAsync(fx, pm, t311);

            await MoveAsync(fx, p.W, At(3, 14, 14));
            var scan = await ScanAsync(fx, p.W, t114, "state-annual-114.pdf");
            var state = await ReportAsync(p.Luis.Client, p.North, t114,
                new Dictionary<string, object?> { ["performed_on"] = D(3, 14), ["program_name"] = "State annual inspection", ["scan"] = scan.ToString() }, "SPI-114", StateProgram);
            await R9Calc.OkAsync(await R2Pack.StatusAsync(p.Luis.Client, state, "recorded"), "close the state-program record");

            var recorder = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], [.. InspectorVerbs, "reports.view"]);
            var outside = await ReportAsync(recorder.Client, p.North, t207, OutsideFields(recorder.Id, Date(3, 13), t207, entity: "Gulf Coast Truck Repair"), "PIR-GULF-207");
            await ComponentsAsync(recorder.Client, outside, FourPass);
            await SignOkAsync(fx, recorder, outside, 2, "record the outside report");
            await SignedBusTestAsync(fx, p, t207, At(5, 1, 10));
            await MoveAsync(fx, p.W, At(5, 2, 8));
            await OrderWithRepairsAsync(fx, p.W, gina.Client, t207, At(5, 2, 7), "OOS-207", "Repair air line leak at gladhand");

            await MoveAsync(fx, p.W, At(9, 30, 23, 45));
            var jamal = await DriverOfAsync(fx, p.W);
            // Developer fix (R4 green run): the three no-defect DVIRs are posted BEFORE the defect report; once the defect holds the vehicle a
            // no-defect report on it is refused (R2 layout refuse_when_hold, 409 fleet_dvir_vehicle_held), which failed the shared seed
            foreach (var at in new[] { At(9, 30, 23, 40), At(10, 1, 0, 10), At(10, 3, 7) })
            {
                var dvir = F2.IdOf(await F2.NoDefectReportAsync(jamal, t114));
                await DvirAtAsync(fx, dvir, at, late: true);
            }

            await F2.DefectReportAsync(jamal, t114, F2.TireBulge);

            await MoveAsync(fx, p.W, At(10, 4, 9));
            _board = new Bd(p, gina, t114, t207, t311);
            return _board;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<JsonObject[]> BoardRowsAsync(ApiClient c) => await RowsAsync(c, await BoardCodeAsync(c));

    [Fact] // FLT-52-AC1: on 4 October Gina's board shows 114 "valid through 31 March Y+1" with 1 hold, 207 bus test due 30 July (overdue), outside copy missing and 1 open order, 311 flagged no scheduled operation, each row its maintained site; no string reads compliant
    public async Task FLT52_AC1_GivenThreeVehicles_WhenBoardRead_ThenPerVehicleItems()
    {
        var b = await BoardAsync();
        await MoveAsync(fx, b.P.W, At(10, 4, 9));
        var rows = await BoardRowsAsync(b.Gina.Client);
        var r114 = RowOf(rows, "T-114") ?? throw new Xunit.Sdk.XunitException("the board lists T-114: " + string.Join(" | ", rows.Select(r => r.ToJsonString())));
        Assert.Contains("valid through", Col(r114, "periodic_status") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(D(3, 31, yearOffset: 1), Col(r114, "periodic_valid_through"));
        Assert.Equal("1", Col(r114, "holds_awaiting_certification"));
        Assert.Equal("0", Col(r114, "open_out_of_service_orders"));
        var r207 = RowOf(rows, "T-207")!;
        Assert.Equal(D(7, 30), Col(r207, "bus_test_due_on"));
        Assert.False(string.IsNullOrEmpty(Col(r207, "bus_test_status")), "the bus test status is shown");
        Assert.Equal("true", Col(r207, "outside_copy_missing"));
        Assert.Equal("1", Col(r207, "open_out_of_service_orders"));
        Assert.Equal("true", Col(RowOf(rows, "T-311"), "no_scheduled_operation"));
        Assert.All(new[] { r114, r207, RowOf(rows, "T-311")! }, r => Assert.False(string.IsNullOrEmpty(Col(r, "maintained_site")), "each row shows its maintained site"));
        Assert.True(string.IsNullOrEmpty(Col(r114, "bus_test_due_on")) || Col(r114, "bus_test_due_on") == "null", "no bus test column value without the bus flag");
        NoClaim(string.Join(" ", rows.Select(r => r.ToJsonString())), "the board");
    }

    [Fact] // FLT-52-AC2: late DVIRs of 114 at 30 September 23:40, 1 October 00:10 and 3 October 07:00 (Chicago): the October count is 2 (the 30 September report counts in September) and the late-entry tile sums the site's vehicles
    public async Task FLT52_AC2_GivenLateDvirsAroundMonthEnd_WhenBoardRead_ThenSiteLocalMonth()
    {
        var b = await BoardAsync();
        await MoveAsync(fx, b.P.W, At(10, 4, 9));
        Assert.Equal("2", Col(RowOf(await BoardRowsAsync(b.Gina.Client), "T-114"), "late_dvir_count_month"));
        var harriet = await F2.FleetManagerAsync(fx, b.P.W, "Harriet" + Hex(3));
        var home = await R6Dash.HomeAsync(harriet.Client, "the fleet manager");
        var late = R6Dash.Tiles(home).FirstOrDefault(t => ((string?)t["ref"] ?? string.Empty).Contains("late", StringComparison.Ordinal));
        Assert.True(late is not null, "the late-entry DVIR tile is on the fleet manager's page: " + string.Join(", ", R6Dash.Refs(home)));
        Assert.Equal((decimal?)2m, R6Dash.Value(late!));
    }

    [Fact] // FLT-52-AC3 (negative): an organization with Fleet on and no vehicle: the Fleet tiles read "Not set up" (not 0); a manifest board column of an unknown kind loads (that column is "not set up"), nothing throws
    public async Task FLT52_AC3_GivenNoVehicleOrUnknownColumn_WhenPageLoads_ThenNotSetUp()
    {
        var p = await R4WorldAsync(fx, "52a3");
        var harriet = await F2.FleetManagerAsync(fx, p.W);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE id = @a", ("a", p.Trk101));
        var home = await R6Dash.HomeAsync(harriet.Client, "the fleet manager");
        var fleetTiles = Items(FleetRoot(), "dashboard_tiles").Select(t => (string?)t["code"] ?? string.Empty).Where(c => c.Length > 0).ToList();
        Assert.NotEmpty(fleetTiles);
        var shown = R6Dash.Tiles(home).Where(t => fleetTiles.Contains((string?)t["ref"] ?? string.Empty)).ToList();
        Assert.NotEmpty(shown);
        Assert.All(shown, t => R6Dash.NotSetUpTile(home, (string)t["ref"]!));

        var code = NewCode();
        var o = await CopyAsync(code, ContentR4, ["report_definitions"], root =>
        {
            foreach (var def in Items(root, "report_definitions"))
                if (def["board_columns"] is JsonArray cols && cols.Count > 0) cols[0]!["kind"] = "no_such_kind";
        });
        Assert.True(o.Outcome == PackFileOutcome.Loaded, "an unknown board column kind is not a load error: " + R12Pack.Show(o));
    }

    [Fact] // FLT-52-AC4: read on 2 April Y+1, vehicle 114 shows "past valid-through" and vehicle 400 (a failed component and no follow-up pass) shows "no report"
    public async Task FLT52_AC4_GivenExpiredAndFailed_WhenBoardRead_ThenPastValidThroughAndNoReport()
    {
        var b = await BoardAsync();
        var t400 = await VehicleAsync(fx, b.P.W, "T-400");
        await SignedReportAsync(fx, b.P, Date(10, 5), TiresFail, asset: t400, title: "PIR-400");
        await MoveAsync(fx, b.P.W, At(4, 2, 9, yearOffset: 1));
        var rows = await BoardRowsAsync(b.Gina.Client);
        Assert.Equal("past valid-through", Col(RowOf(rows, "T-114"), "periodic_status"));
        Assert.Equal("no report", Col(RowOf(rows, "T-400"), "periodic_status"));
        NoClaim(string.Join(" ", rows.Select(r => r.ToJsonString())), "the board");
        await MoveAsync(fx, b.P.W, At(10, 6, 9));
    }

    [Fact] // FLT-52-AC5: Bravo's administrator and an Alpha user with reports.view at Depot South only run the board and see no row for 114; the vehicle detail answers 404
    public async Task FLT52_AC5_GivenOtherOrgOrOtherSite_WhenBoardRun_ThenNoRow()
    {
        var b = await BoardAsync();
        // Run 15 R6 (disclosed amendment, F1692): order-dependence fix. This test read the board on whatever clock the previous test left; after
        // FLT52_AC3 (a new world on its January clock) the SouthRep role reused from FLT52_AC2 (grants effective 4 October Y) was not yet in
        // force, so the reader was 403 instead of seeing no row. The board's own read date is set here, as FLT52_AC1 and AC2 do
        await MoveAsync(fx, b.P.W, At(10, 4, 9));
        // Run 16 R3 (disclosed amendment, F1859; the F1692 order-dependence, root cause): R4P.PersonAsync reuses one cached role per organization
        // and verb set, whose grants are dated by the clock of the test that created it first (FLT52_AC2 on a later October date in some orders,
        // so the grants were not yet in force on 4 October: 403). This test makes its own role on its own clock
        var role = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(b.P.X.AdminA, "FLT52 AC5 south reader " + Guid.NewGuid().ToString("N")[..6],
            "assets.view", "reports.view", "pack_records.view");
        var south = await R2Pack.PersonAsync(fx, b.P.X, role, "SouthRep", b.P.South);
        var bravo = await F2.BravoFleetAsync(fx, b.P.W, "52a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (south.Client, "Depot South reader") })
        {
            var list = await R9Calc.ListAsync(c, Compliance);
            var code = list.Select(i => R9Calc.S(i, "code") ?? string.Empty).FirstOrDefault(x => x.Contains("board", StringComparison.OrdinalIgnoreCase));
            if (code is not null)
            {
                var run = await RunAsync(c, code);
                Assert.DoesNotContain(b.T114.ToString(), await run.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            }

            await SameNotFoundAsync(() => c.GetAsync($"{F13.Assets}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{F13.Assets}/{b.T114}"), who + " vehicle detail");
        }
    }

    [Fact] // FLT-52-AC5 negative controls: NC1 Gina sees 114, 207 and 311; NC2 Gina exports the board (200)
    public async Task FLT52_AC5_NC_GivenGina_WhenRunAndExport_ThenServed()
    {
        var b = await BoardAsync();
        await MoveAsync(fx, b.P.W, At(10, 4, 10));
        var rows = await BoardRowsAsync(b.Gina.Client);
        foreach (var tag in new[] { "T-114", "T-207", "T-311" }) Assert.True(RowOf(rows, tag) is not null, $"NC1: the board lists {tag}");
        Assert.Equal(HttpStatusCode.OK, (await ExportAsync(b.Gina.Client, await BoardCodeAsync(b.Gina.Client))).StatusCode); // NC2
    }

    [Fact] // FLT-52-AC6: with the DVIR defect description hidden from a reader's role, the reader sees the hold count but no defect text; a rule and an import writing the underlying record are refused person-only (the board is derived, read only)
    public async Task FLT52_AC6_GivenHiddenDefectTextAndMachineWrites_WhenRead_ThenCountOnlyAndRefused()
    {
        var b = await BoardAsync();
        await MoveAsync(fx, b.P.W, At(10, 4, 11));
        var role = await R4P.RoleAsync(b.P.X, "assets.view", "reports.view", "pack_records.view");
        var reader = await R2Pack.PersonAsync(fx, b.P.X, role, "Orrin", b.P.North);
        await R4P.RuleOkAsync(b.P.Dana, "field", F2.Rt, "description", role, "hide");
        var rows = await BoardRowsAsync(reader.Client);
        Assert.Equal("1", Col(RowOf(rows, "T-114"), "holds_awaiting_certification"));
        Assert.DoesNotContain(F2.TireBulge.Description, string.Join(" ", rows.Select(r => r.ToJsonString())), StringComparison.Ordinal);

        var state = await fx.AsAppAsync(b.P.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT p.id FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @t AND p.asset_id = @a",
            ("t", StateProgram), ("a", b.T114)));
        var version = R2Pack.RowVersion(await R2Pack.GetAsync(b.P.Dana, state));
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.User, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(b.P.Org, kind, kind == ActorKind.User ? b.P.X.AdminAId : Guid.CreateVersion7(), source, "PackRecordService", "EditAsync",
                new { fields = new Dictionary<string, object?> { ["performed_on"] = D(9, 1) }, rowVersion = version }, [state]);
            // Developer fix (R4 green run): the state-program record type is not regulated (Run 13 R3), so its person-only refusal answers the
            // generic pack record code pack_record_actor_not_allowed (403); a regulated type answers regulated_action_person_only
            Assert.True(ex is CodedException { Status: 403 } c && (c.Code == PersonOnly || c.Code == "pack_record_actor_not_allowed"), $"{kind}/{source}: 403 person only, got {R12Rec.Show(ex)}");
        }

        Assert.Equal(D(3, 14), Str(await StoredFieldsAsync(fx, b.P.Org, state), "performed_on"));
    }
}
