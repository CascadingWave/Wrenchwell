using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 QA26 dashboard helpers (SAF-70; Addendum S25; F508, F541). Seams (merged into R12R6Support.cs K-RPT):
/// K-RPT6. Page: GET /api/v1/reports/dashboards/home answers the existing DashboardView; a holder of the safety_coordinator template (at any of
///         their sites) lands on the pack page whose view carries pageCode (or code) "safety_compliance"; every other person keeps their
///         baseline role default (S22: baseline roles unchanged). Revoking the template (role_assignment effective_to set) restores the baseline.
/// K-RPT7. Tiles of the page are the registered shipped dashboard_tiles in this order (F541: SAF-70's eight then R3's three = eleven):
///         safety.inspections_overdue (1, procedures inspection due), safety.procedures_gaps (2), permit_board (3, open with the expired count in
///         settings.expired), safety.open_lockouts (4), safety.trucks_cranes_out_of_service (5), safety.crane_certifications_overdue (6),
///         safety.certs_training_expiring (7), safety.incidents_open (8), then safety.inspections_due_soon, safety.open_deviations,
///         safety.reviews_pending. Tile view = DashboardTileView: ref = the tile code, value = the figure, link = its list. A tile whose source
///         (record type, class, KPI, report) is not registered or whose pack is off reads notice "Not set up" with NO value (never 0); a tile
///         whose source verb the viewer lacks is omitted.
/// K-RPT8. Incident tile (SAF-65, SAF-11 AC3): safety.incidents_open is shown only to viewers with the incident view and then replaces the
///         stopgap list tile safety_flagged_open; the stopgap title no longer carries "Safety pack incident log not set up" once safety_incident
///         is registered and reads "Safety concerns open" (requests flagged safety concern); the operations-leader page (GET
///         /reports/operations) follows the same rule.
/// K-RPT9. Registration: switching a pack on registers its tiles and report definitions once per organization and content version:
///         reporting.dashboardtile.registered (one row per tile code) and reporting.reportdefinition.registered (one per report code) in the
///         switch's transaction; a later switch-on of the same content version writes none; a refused registration row fails the switch and
///         registers nothing. RPT-16 is the shipped cmp_lockout_inspections (entry name rpt16_lockout_inspection_certificates, A-RPT6).
/// </summary>
public static class R6Dash
{
    public const string Home = "/api/v1/reports/dashboards/home";
    public const string Ops = "/api/v1/reports/operations";
    public const string Page = "safety_compliance";
    public const string NotSetUp = "Not set up";
    public const string Stopgap = "safety_flagged_open";
    public const string StopgapOldTitle = "Safety pack incident log not set up";
    public const string StopgapTitle = "Safety concerns open";
    public const string Rpt16 = "cmp_lockout_inspections";

    public static readonly string[] Eight =
    [
        "safety.inspections_overdue", "safety.procedures_gaps", "permit_board", "safety.open_lockouts", "safety.trucks_cranes_out_of_service",
        "safety.crane_certifications_overdue", "safety.certs_training_expiring", "safety.incidents_open",
    ];

    public static readonly string[] R3Three = ["safety.inspections_due_soon", "safety.open_deviations", "safety.reviews_pending"];

    public static async Task<JsonObject> HomeAsync(ApiClient c, string who) => await R9Calc.OkAsync(await c.GetAsync(Home), $"{who} opens the home page");

    public static string? PageCode(JsonObject view) => (string?)view["pageCode"] ?? (string?)view["code"];

    public static JsonObject[] Tiles(JsonObject view) => [.. (view["tiles"] as JsonArray ?? []).OfType<JsonObject>()];

    public static string[] Refs(JsonObject view) => [.. Tiles(view).Select(t => (string?)t["ref"] ?? string.Empty)];

    public static JsonObject? Tile(JsonObject view, string code) => Tiles(view).FirstOrDefault(t => (string?)t["ref"] == code);

    public static JsonObject Must(JsonObject view, string code) =>
        Tile(view, code) ?? throw new Xunit.Sdk.XunitException($"K-RPT7: tile {code} is on the page; refs: {string.Join(", ", Refs(view))}");

    public static decimal? Value(JsonObject tile) => tile["value"] is JsonValue v ? v.GetValue<decimal>() : null;

    public static void Figure(JsonObject view, string code, decimal expected)
    {
        var t = Must(view, code);
        Assert.True(Value(t) == expected, $"tile {code}: expected {expected}, got {t.ToJsonString()}");
        Assert.False(string.IsNullOrWhiteSpace((string?)t["link"]), $"tile {code} links to its list: {t.ToJsonString()}");
    }

    public static void NotSetUpTile(JsonObject view, string code)
    {
        var t = Must(view, code);
        Assert.True(Value(t) is null && (string?)t["notice"] == NotSetUp, $"tile {code} reads \"Not set up\" with no figure (never 0): {t.ToJsonString()}");
    }

    /// <summary>Set-up SQL (never asserted): ends every template role assignment of <paramref name="user"/> (no revoke route exists).</summary>
    /// <remarks>
    /// Run 12 R6 (QA set-up fix, B29d): the assignment starts at the API's test clock (R9Clk.Now, 2027), so ending it at the database clock
    /// now() (the run date) broke ck_role_assignment_range (23514); it now ends at the test clock instant (starting a minute before it when it
    /// started at that instant), so the assignment is no longer live at R9Clk.Now. Nothing asserted changes.
    /// </remarks>
    public static Task RevokeTemplatesAsync(TestDatabase fx, Guid user, Guid by) => fx.SuperExecWithoutTriggersAsync("""
        UPDATE app.role_assignment a SET effective_from = least(a.effective_from, @t - interval '1 minute'), effective_to = @t, revoked_by = @b,
               revoke_reason = 'QA26 template removed', row_version = a.row_version + 1
        FROM app.role r WHERE r.org_id = a.org_id AND r.id = a.role_id AND r.template_code IS NOT NULL AND a.user_id = @u
        """, ("u", user), ("b", by), ("t", Now));

    /// <summary>Set-up SQL (never asserted): a truck of the materialized truck class, out of service.</summary>
    public static async Task<Guid> OosTruckAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string name)
    {
        var cls = await R12Eq.ClassAsync(fx, x.Org, R12Eq.TruckClass);
        var a = await R2Pack.AssetAsync(fx, x, site, name, "FL" + Hex(4).ToUpperInvariant());
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET asset_class_id = @c, status = 'out_of_service', row_version = row_version + 1 WHERE id = @a", ("c", cls), ("a", a));
        return a;
    }

    public static Task<long> RegisteredAsync(TestDatabase fx, Guid org, string action) => R9Calc.AuditAsync(fx, org, action);

    public static int ShippedCount(string key) => R12R6.Shipped(key).Select(e => e.GetProperty("code").GetString()).Distinct().Count();
}

/// <summary>
/// Run 12 R6 (QA26, red first; RS roles, isolation, audit): SAF-70 safety and compliance dashboard page (Functional Spec Safety R6 4, 5, 6;
/// Addendum S22, S25; forks F508, F541; brief: figures computed exactly per the displayed definition). One shared Alpha seed on the R5 lockout
/// world (Plant 1 = x.South, Chicago; every shipped Safety file on), as of 2027-06-30 09:00 Chicago: Dana Ortiz (baseline Technician +
/// safety_coordinator at Plant 1), two open lockout records, one open incident (INC-0007), one truck out of service, two lockout-required
/// assets of which ONE has a procedure (Stamping Press 4) plus Conveyor 5 and Press 6 without (gaps 2), Ray Pruitt (baseline Supervisor, no
/// template). The entries' other figures (3 procedures overdue, 4 open / 1 expired permits, 1 crane certification overdue, 5 certifications
/// expiring) need R2-R4 fixtures; here those tiles are compared with their definitions' own sources (the registers and SQL over the same
/// rows), assumption A-RPT3. Contract: K-RPT6 to K-RPT9. Red today: no pack page, no tile registry consumer, no R6 tiles.
/// </summary>
public sealed class R6DashboardTests(TestDatabase fx)
{
    private sealed record Seed(R12Lock.W W, R2Pack.Person Dana, R2Pack.Person Ray, Guid Incident, List<Guid> Lockouts);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    public static readonly DateTimeOffset AsOf = R12R6.Chi(2027, 6, 30, 9);

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var w = await R12Lock.WorldAsync(fx, "r6dash");
            await R6Rpt.RestOnAsync(fx, w.X, w.Site);
            var dana = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Technician, "Dana", w.Site);
            await R12R6.GrantAsync(w.X, dana, R12R6.SafetyCoordinator, w.Site);
            // Run 12 R6 (QA set-up fix, B29d, F907): the incident rule names the Safety Coordinator template AND the baseline Supervisor role
            // (entry SAF-65b, ruling F907), so a baseline Supervisor is an incident viewer; the leader who "cannot view incidents" (entry SAF-70
            // AC3) is therefore an Administrator without the template (F538: Administrator is never named), as SAF-11 AC3's Raymond
            var ray = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Administrator, "Ray", w.Site);
            Now = R12Lock.Mar8(6, 30);
            var o1 = await R12Lock.PinnedOrderAsync(fx, w, "WO-2001 press work");
            var o2 = await R12Lock.PinnedOrderAsync(fx, w, "WO-2002 press work");
            Now = R12Lock.Mar8(7, 10);
            var lockouts = new List<Guid> { await R12Lock.OpenAsync(w.Ana.Client, o1), await R12Lock.OpenAsync(w.Ana.Client, o2) };
            var press6 = await R2Pack.AssetAsync(fx, w.X, w.Site, "Press 6", "PR6" + Hex(3));
            foreach (var a in new[] { w.Press4, w.Press5, press6 }) await R12Proc.FlagAsync(w.X.AdminA, a);
            await R6Dash.OosTruckAsync(fx, w.X, w.Site, "Forklift 12");
            Now = R12R6.Chi(2027, 5, 13, 10, 5);
            var inc = await R12R6.CreatedIdAsync(dana.Client, R12R6.Body(R12R6.Incident, w.Site, "INC-0007", R6Rpt.IncidentFields(), w.Press4), "Dana records INC-0007");
            Now = AsOf;
            _seed = new Seed(w, dana, ray, inc, lockouts);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ============================================================================ AC1

    [Fact] // SAF-70-AC1 / K-RPT6, K-RPT7, F541: Dana lands on safety_compliance; eleven tiles, the eight in order then R3's three; open lockouts 2, gaps 2, trucks/cranes out of service 1, open incidents 1; the register-backed tiles equal their sources; each tile links to its list
    public async Task SAF70_AC1_GivenCoordinator_WhenHomeOpened_ThenElevenTilesInOrderWithFigures()
    {
        var s = await SeedAsync();
        Now = AsOf;
        var home = await R6Dash.HomeAsync(s.Dana.Client, "Dana");
        Assert.Equal(R6Dash.Page, R6Dash.PageCode(home));
        Assert.Equal([.. R6Dash.Eight, .. R6Dash.R3Three], R6Dash.Refs(home));
        R6Dash.Figure(home, "safety.procedures_gaps", 2);
        R6Dash.Figure(home, "safety.open_lockouts", 2);
        R6Dash.Figure(home, "safety.trucks_cranes_out_of_service", 1);
        R6Dash.Figure(home, "safety.incidents_open", 1);
        var open = await fx.CountAsync(s.W.Org, "SELECT count(*) FROM app.work_order_permit p JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id WHERE p.status = 'current' AND w.site_id = @s", ("s", s.W.Site));
        R6Dash.Figure(home, "permit_board", open);
        var permits = R6Dash.Must(home, "permit_board");
        Assert.True(permits["settings"]?["expired"] is not null, $"tile 3 carries the expired count: {permits.ToJsonString()}");
        foreach (var code in new[] { "safety.inspections_overdue", "safety.crane_certifications_overdue", "safety.certs_training_expiring" })
        {
            var t = R6Dash.Must(home, code);
            Assert.True(R6Dash.Value(t) is not null && (string?)t["notice"] != R6Dash.NotSetUp, $"tile {code} has a source in Alpha (figure, not \"Not set up\"): {t.ToJsonString()}");
        }

        Assert.All(R6Dash.Tiles(home), t => Assert.False(string.IsNullOrWhiteSpace((string?)t["link"]), $"every tile links to its list: {t.ToJsonString()}"));
    }

    // ============================================================================ AC2

    [Fact] // SAF-70-AC2 (negative): Charlie with every Safety file on except the equipment file (no crane certification type, no truck or crane class): tiles 5 and 6 read "Not set up" with no figure (never 0), tile 4 shows the figure 0 (F917); a coordinator lacking work_orders.view does not see the permit tile
    public async Task SAF70_AC2_GivenMissingSources_WhenPageOpened_ThenNotSetUpAndVerbLessTileHidden()
    {
        Now = AsOf;
        var x = await R12Pack.OrgAsync(fx, "r6-charlie", R12R6.SwitchOn);
        await R12R6.ShippedLoadedAsync();
        foreach (var file in R12R6.ShippedFiles())
        {
            var code = file.GetProperty("pack").GetProperty("code").GetString()!;
            if (file.GetProperty("content").TryGetProperty("asset_classes", out _)) continue; // the equipment file stays off
            object[] confirmations = file.GetProperty("content").TryGetProperty("notices", out var n)
                ? [.. n.EnumerateArray().Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32()))]
                : [];
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, await R12Pack.PackIdAsync(fx, code), "on", x.South, $"{code} at Charlie (QA26)", confirmations), $"{code} on");
        }

        var cy = await R4P.PersonAsync(fx, x, "Cy", [x.South], "reports.view");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(x.AdminA, R12R6.SafetyCoordinator, cy.Id, x.South, "Charlie coordinator (QA26)"), "Cy gets the template");
        Now = AsOf;
        var home = await R6Dash.HomeAsync(cy.Client, "Cy");
        Assert.Equal(R6Dash.Page, R6Dash.PageCode(home));
        R6Dash.NotSetUpTile(home, "safety.trucks_cranes_out_of_service");
        R6Dash.NotSetUpTile(home, "safety.crane_certifications_overdue");
        // Run 12 R6 (Developer ruling F917): lockout_record stays in the energy control file, so Charlie's tile 4 has a source and shows a figure (0 open lockouts), never "Not set up"
        R6Dash.Figure(home, "safety.open_lockouts", 0);
        Assert.Null(R6Dash.Tile(home, "permit_board"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-70-AC3 / K-RPT8 (RS privacy): Dana sees "Open incidents" 1 and no stopgap tile; Ray (no incident view) sees the stopgap "Safety concerns open" and no incident tile or count; nobody sees the old stopgap title once the type is registered
    public async Task SAF70_AC3_GivenIncidentViewOrNot_WhenPagesOpened_ThenTileOrStopgap()
    {
        var s = await SeedAsync();
        Now = AsOf;
        var dana = await R6Dash.HomeAsync(s.Dana.Client, "Dana");
        R6Dash.Figure(dana, "safety.incidents_open", 1);
        Assert.Null(R6Dash.Tile(dana, R6Dash.Stopgap));
        var ray = await R9Calc.OkAsync(await s.Ray.Client.GetAsync($"{R6Dash.Ops}?siteId={s.W.Site}"), "Ray opens the leadership page");
        Assert.Null(R6Dash.Tile(ray, "safety.incidents_open"));
        var stop = R6Dash.Must(ray, R6Dash.Stopgap);
        Assert.Equal(R6Dash.StopgapTitle, (string?)stop["title"]);
        var danaOps = await R9Calc.OkAsync(await s.Dana.Client.GetAsync($"{R6Dash.Ops}?siteId={s.W.Site}"), "Dana opens the leadership page");
        foreach (var page in new[] { dana, ray, danaOps })
            Assert.DoesNotContain(R6Dash.StopgapOldTitle, page.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("INC-0007", ray.ToJsonString(), StringComparison.Ordinal);
    }

    // ============================================================================ AC4

    [Fact] // SAF-70-AC4 / S22 (RS roles): Planner Pat Kim keeps the Planner default; only Dana lands on safety_compliance; removing Dana's template returns her to the Technician baseline page
    public async Task SAF70_AC4_GivenPlannerAndCoordinator_WhenHome_ThenOnlyTemplateHolderGetsPage()
    {
        var s = await SeedAsync();
        Now = AsOf;
        var pat = await R2Pack.BaselinePersonAsync(fx, s.W.X, BaselineRoles.Planner, "Pat", s.W.Site);
        var patHome = await R6Dash.HomeAsync(pat.Client, "Pat");
        Assert.NotEqual(R6Dash.Page, R6Dash.PageCode(patHome));
        Assert.Equal(["wo.schedule_compliance", "wo.planned_pct", "pm_due_14_days", "wo.overdue_count"], R6Dash.Refs(patHome));

        var dana2 = await R2Pack.BaselinePersonAsync(fx, s.W.X, BaselineRoles.Technician, "Dana2", s.W.Site);
        await R12R6.GrantAsync(s.W.X, dana2, R12R6.SafetyCoordinator, s.W.Site);
        Assert.Equal(R6Dash.Page, R6Dash.PageCode(await R6Dash.HomeAsync(dana2.Client, "Dana2 with the template")));
        await R6Dash.RevokeTemplatesAsync(fx, dana2.Id, s.W.X.AdminAId);
        var back = await R6Dash.HomeAsync(dana2.Client, "Dana2 without the template");
        Assert.NotEqual(R6Dash.Page, R6Dash.PageCode(back));
        Assert.Equal(["my_open_work_orders", "my_overdue_work_orders", "my_qualifications_expiring", "pm_due_my_assets_week"], R6Dash.Refs(back));
    }

    // ============================================================================ AC5

    [Fact] // SAF-70-AC5 (RS isolation): Bravo (packs on, no records, its own coordinator) sees its own counts only (0 or "Not set up", never Alpha's); an Alpha record id taken from Alpha's incident tile answers Bravo the unknown-id 404; NC1 Dana's counts equal Alpha's rows; NC2 Dana follows the link (200)
    public async Task SAF70_AC5_GivenBravo_WhenPageAndAlphaLink_ThenOwnCountsAnd404AndNc()
    {
        var s = await SeedAsync();
        Now = AsOf;
        var bravo = await R12R6.BravoAsync(fx, "dash-ac5");
        await R12R6.ShippedOnAsync(fx, bravo, bravo.Main);
        var bruno = await R2Pack.BaselinePersonAsync(fx, bravo, BaselineRoles.Technician, "Bruno", bravo.Main);
        await R12R6.GrantAsync(bravo, bruno, R12R6.SafetyCoordinator, bravo.Main);
        var page = await R6Dash.HomeAsync(bruno.Client, "Bruno");
        Assert.Equal(R6Dash.Page, R6Dash.PageCode(page));
        foreach (var code in new[] { "safety.open_lockouts", "safety.incidents_open", "safety.procedures_gaps" })
        {
            var t = R6Dash.Must(page, code);
            Assert.True(R6Dash.Value(t) is null or 0m, $"Bravo's {code} shows its own rows only (0 or Not set up): {t.ToJsonString()}");
        }

        await R12R6.SameAsUnknownAsync(bruno.Client, await R12R6.GetAsync(bruno.Client, s.Incident), "Bravo follows Alpha's incident id");
        await R12R6.SameAsUnknownAsync(bravo.AdminA, await R12R6.GetAsync(bravo.AdminA, s.Lockouts[0]), "Bravo admin reads Alpha's lockout record");

        var dana = await R6Dash.HomeAsync(s.Dana.Client, "Dana (NC1)");
        var openLockouts = await fx.CountAsync(s.W.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = 'lockout_record' AND p.status = 'open'");
        R6Dash.Figure(dana, "safety.open_lockouts", openLockouts);
        R6Dash.Figure(dana, "safety.incidents_open", await fx.CountAsync(s.W.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = 'safety_incident' AND p.status IN ('open', 'investigating')"));
        await R9Calc.OkAsync(await R12R6.GetAsync(s.Dana.Client, s.Incident), "NC2: Dana follows the incident link");
    }

    // ============================================================================ AC6

    [Fact] // SAF-70-AC6 / K-RPT9 (RS audit): a refused reporting.dashboardtile.registered fails the switch-on and registers nothing; the normal switch-on writes one row per shipped tile and report definition; a second switch-on (Plant 2) writes none; RPT-16 runs and exports with machine, date and signer columns
    public async Task SAF70_AC6_GivenSwitchOn_WhenRegistered_ThenAuditedOnceAndReportRuns()
    {
        var w = await R12R6.WorldAsync(fx, "dash-ac6", packsOn: false);
        await R12R6.ShippedLoadedAsync();
        var energy = await R12Pack.PackIdAsync(fx, R12Rec.ShippedPack);
        var notices = R12R6.ShippedFiles().Single(f => f.GetProperty("pack").GetProperty("code").GetString() == R12Rec.ShippedPack)
            .GetProperty("content").GetProperty("notices").EnumerateArray()
            .Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32())).ToArray();
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12R6.TileRegistered,
            () => R12Pack.SwitchAsync(w.Alex, energy, "on", w.Plant1, "energy control on (QA26 failing registration)", notices));
        Assert.False(failed.IsSuccessStatusCode, "the switch-on fails with its registration row");
        Assert.Equal(0L, await R6Dash.RegisteredAsync(fx, w.Org, R12R6.TileRegistered));
        Assert.Equal(0L, await R6Dash.RegisteredAsync(fx, w.Org, R12R6.ReportDefinitionRegistered));

        await R12R6.ShippedOnAsync(fx, w.X, w.Plant1);
        Assert.Equal(R6Dash.ShippedCount("dashboard_tiles"), await R6Dash.RegisteredAsync(fx, w.Org, R12R6.TileRegistered));
        Assert.Equal(R6Dash.ShippedCount("report_definitions"), await R6Dash.RegisteredAsync(fx, w.Org, R12R6.ReportDefinitionRegistered));
        var tiles = await R6Dash.RegisteredAsync(fx, w.Org, R12R6.TileRegistered);
        await R12R6.ShippedOnAsync(fx, w.X, w.Plant2);
        Assert.Equal(tiles, await R6Dash.RegisteredAsync(fx, w.Org, R12R6.TileRegistered));

        Now = AsOf;
        var rae = await R4P.PersonAsync(fx, w.X, "Rae", [], "reports.view", "reports.export", "pack_records.view");
        var rows = await rae.Client.GetAsync(Run6.R4Fix.RowsPath(R6Dash.Rpt16));
        Assert.Equal(HttpStatusCode.OK, rows.StatusCode);
        var csv = await rae.Client.GetAsync(Run6.R4Fix.CsvPath(R6Dash.Rpt16));
        var text = await csv.Content.ReadAsStringAsync();
        Assert.True(csv.StatusCode == HttpStatusCode.OK, $"RPT-16 exports: {(int)csv.StatusCode} {text}");
        var header = text.Split('\n')[0];
        foreach (var col in new[] { "Machine", "Inspector" })
            Assert.Contains(col, header, StringComparison.OrdinalIgnoreCase);
    }
}
