using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: role dashboards, Home, custom dashboards and sharing (RPT-19, RPT-22; r3_contract.md sections 0 and 4). One role dashboard per
/// baseline role holding reports.view (seeded at provisioning and by the baseline upgrade for an existing organization, idempotent); Home
/// answers the role dashboard only for a reports.view holder; tiles are RESOLVED with the VIEWER's access (a cost tile reads "Not available
/// for your role" with no figure); a personal copy is the caller's own; view-only roles (Technician, Storeroom) cannot copy or edit (F-28); the
/// share audience is in the reporting.dashboard.saved payload (A2); retire only, DELETE refused record-specifically; another organization 404.
/// QA decisions: a role default is a dashboard row with role_id set and owner_user_id null (contract 4); tiles are posted as { kind, ref,
/// settings } (kind kpi | report | list); the tile-limit code is too_many_tiles (RPT-19-AC6) or dashboard_tile_limit (digest R3.4), either
/// accepted. Red until R3 exists.
/// </summary>
public sealed class R3DashboardTests(TestDatabase fx)
{
    private const string CostKpi = "cost.by_type";
    private const string Backlog = "wo.backlog_open";

    private static readonly string[] WithDashboards =
        [BaselineRoles.Administrator, BaselineRoles.Planner, BaselineRoles.Supervisor, BaselineRoles.Technician, BaselineRoles.Auditor, BaselineRoles.Storeroom];

    private Task<List<string>> RoleDefaultsAsync(Guid org) => fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
        SELECT r.name || '|' || (SELECT count(*) FROM app.dashboard_tile t WHERE t.org_id = d.org_id AND t.dashboard_id = d.id)
        FROM app.dashboard d JOIN app.role r ON r.org_id = d.org_id AND r.id = d.role_id
        WHERE d.owner_user_id IS NULL AND d.role_id IS NOT NULL AND d.retired_at IS NULL ORDER BY r.name
        """));

    private static void AssertDefaults(List<string> rows)
    {
        var names = rows.Select(r => r.Split('|')[0].Trim('"')).ToList();
        Assert.Equal(WithDashboards.Order(StringComparer.Ordinal).ToList(), names.Order(StringComparer.Ordinal).ToList());
        foreach (var r in rows)
        {
            var tiles = int.Parse(r.Split('|')[1].Trim('"'), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(tiles is >= 4 and <= 6, $"role default {r}: 4 to 6 tiles (spec 9.4)");
        }
    }

    private async Task<Guid> RoleDefaultIdAsync(Guid org, string role) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT d.id FROM app.dashboard d JOIN app.role r ON r.org_id = d.org_id AND r.id = d.role_id
            WHERE r.name = @n AND d.owner_user_id IS NULL AND d.retired_at IS NULL LIMIT 1
            """, ("n", role)));

    [Fact] // RPT-19-AC1: a new tenant has six role dashboards (Administrator, Supervisor, Planner, Technician, Storeroom, Auditor) with 4 to 6 tiles; none for Requester or Operator and Driver
    public async Task RPT19_AC1_GivenNewTenant_WhenProvisioned_ThenSixRoleDashboards()
    {
        var o = await R2.OrgAsync(fx, "r3d-new");

        AssertDefaults(await RoleDefaultsAsync(o.Org.OrgId));
    }

    [Fact] // RPT-19-AC1 / contract 0: an existing organization (no dashboards) gains the six by the baseline upgrade (system actor, reporting.dashboard.saved); a second run adds nothing
    public async Task RPT19_AC1_GivenExistingTenantWithoutDashboards_WhenBaselineUpgradeRuns_ThenSixAddedIdempotently()
    {
        var o = await R2.OrgAsync(fx, "r3d-old");
        var org = o.Org.OrgId;
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            // simulate an organization provisioned before Run 6 R3 (superuser, triggers off, setup only; the product never deletes these rows)
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, "DELETE FROM app.dashboard_tile WHERE org_id = @o", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.dashboard WHERE org_id = @o", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await RoleDefaultsAsync(org));
        var seq = await SeqAsync(fx, org);

        await TenantBaselineUpgrades.RunAsync(fx.Services, CancellationToken.None);
        AssertDefaults(await RoleDefaultsAsync(org));
        Assert.True(await AuditSinceAsync(fx, org, DashboardSaved, seq) >= 6, "reporting.dashboard.saved per seeded dashboard");

        await TenantBaselineUpgrades.RunAsync(fx.Services, CancellationToken.None);
        Assert.Equal(6, (await RoleDefaultsAsync(org)).Count);
        Assert.Equal(6L, await fx.CountAsync(org, "SELECT count(*) FROM app.dashboard WHERE owner_user_id IS NULL AND role_id IS NOT NULL"));
    }

    [Fact] // RPT-19-AC2 / contract 0: Home answers the Supervisor's role dashboard for a reports.view holder; a Requester (no reports.view) is refused
    public async Task RPT19_AC2_GivenSupervisorAndRequester_WhenHomeRead_ThenRoleDashboardOrRefused()
    {
        var c = await CtxAsync(fx, "r3d-home");
        var sup = await c.BaselineAsync(fx, "homesup", BaselineRoles.Supervisor);
        var req = await c.BaselineAsync(fx, "homereq", BaselineRoles.Requester);
        var expected = await RoleDefaultIdAsync(c.Org, BaselineRoles.Supervisor);

        var home = await Inv.StatusAsync(await sup.Client.GetAsync(Home), HttpStatusCode.OK, "Supervisor Home");

        Assert.Equal(expected, Inv.Id(home));
        Assert.NotEmpty(Tiles(home));
        Assert.Equal(HttpStatusCode.Forbidden, (await req.Client.GetAsync(Home)).StatusCode);
    }

    [Fact] // RPT-22-AC2 / RPT-19-AC3 / contract 0: a dashboard shared by the Administrator with a cost KPI tile: a viewer without view_costs sees "Not available for your role" with no figure; the backlog tile resolves; the Administrator sees the cost figure tile unrestricted
    public async Task RPT22_AC2_GivenSharedCostTile_WhenViewerWithoutCostOpens_ThenRestrictedNoFigure()
    {
        var c = await CtxAsync(fx, "r3d-viewer");
        var roleId = await RoleAsync(c.Admin, "dashviewer", "reports.view", "work_orders.view");
        var viewer = await RoleHolderAsync(c, roleId, "dashviewer");
        var id = await DashboardOkAsync(c.Admin, "Weekly review " + R2Fix.Hex(4), Tile("kpi", CostKpi), Tile("kpi", Backlog));
        await Inv.OkAsync(await ShareAsync(c.Admin, $"{Dashboards}/{id}", [roleId]), "share with the viewer role");

        var mine = await DashboardViewAsync(viewer.Client, id);
        var admin = await DashboardViewAsync(c.Admin, id);

        var cost = Tiles(mine).Single(t => TileRef(t) == CostKpi);
        AssertRestricted(cost, "viewer cost tile");
        var backlog = Tiles(mine).Single(t => TileRef(t) == Backlog);
        Assert.DoesNotContain(NotForRole, backlog.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(NotForRole, Tiles(admin).Single(t => TileRef(t) == CostKpi).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // RPT-22-AC1 / A2: a share is audited in reporting.dashboard.saved with the audience (the role id), and the shared dashboard is listed for that role's holder
    public async Task RPT22_AC1_GivenDashboardShared_WhenAudited_ThenAudienceInSavedPayloadAndListedForRole()
    {
        var c = await CtxAsync(fx, "r3d-share");
        var supRole = await RoleIdAsync(fx, c.Org, BaselineRoles.Supervisor);
        var sup = await c.BaselineAsync(fx, "sharesup", BaselineRoles.Supervisor);
        var id = await DashboardOkAsync(c.Admin, "Shared review " + R2Fix.Hex(4), Tile("kpi", Backlog));
        var seq = await SeqAsync(fx, c.Org);

        await Inv.OkAsync(await ShareAsync(c.Admin, $"{Dashboards}/{id}", [supRole]), "share with Supervisor");

        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, DashboardSaved, seq));
        Assert.Contains(supRole.ToString(), await AuditTextAsync(fx, c.Org, DashboardSaved, seq), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, "reporting.dashboard.shared", seq)); // A2: dropped name
        Assert.Contains(await Inv.ListAsync(sup.Client, Dashboards), d => Inv.Id(d) == id);
    }

    [Fact] // RPT-19-AC5 / F-28: a Planner's personal copy of the role default is the Planner's own (editing it leaves the default unchanged); a Technician (view only) cannot copy or edit (403)
    public async Task RPT19_AC5_GivenRoleDefault_WhenPlannerCopiesAndTechnicianTries_ThenPersonalCopyAndTechnician403()
    {
        var c = await CtxAsync(fx, "r3d-copy");
        var planner = await c.BaselineAsync(fx, "copyplanner", BaselineRoles.Planner);
        var tech = await c.BaselineAsync(fx, "copytech", BaselineRoles.Technician);
        var store = await c.BaselineAsync(fx, "copystore", BaselineRoles.Storeroom);
        var plannerDefault = await RoleDefaultIdAsync(c.Org, BaselineRoles.Planner);
        var techDefault = await RoleDefaultIdAsync(c.Org, BaselineRoles.Technician);
        var tilesBefore = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.dashboard_tile WHERE dashboard_id = @d", ("d", plannerDefault));

        var copy = Inv.Id(await Inv.OkAsync(await WriteAsync(planner.Client, $"{Dashboards}/{plannerDefault}/copy", new { name = "My planner view (QA)" }), "planner copy"));
        Assert.NotEqual(plannerDefault, copy);
        Assert.Equal(planner.Id, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT owner_user_id FROM app.dashboard WHERE id = @d", ("d", copy))));
        var view = await DashboardViewAsync(planner.Client, copy);
        await Inv.OkAsync(await PutOpAsync(planner.Client, $"{Dashboards}/{copy}", new Dictionary<string, object?>
        {
            ["name"] = "My planner view (QA)", ["tiles"] = new[] { Tile("kpi", Backlog) }, ["rowVersion"] = I(view, "rowVersion") ?? 1,
        }), "edit the copy");
        Assert.Equal(tilesBefore, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.dashboard_tile WHERE dashboard_id = @d AND removed_at IS NULL", ("d", plannerDefault)));

        Assert.Equal(HttpStatusCode.Forbidden, (await WriteAsync(tech.Client, $"{Dashboards}/{techDefault}/copy", new { name = "Tech copy (QA)" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WriteAsync(store.Client, $"{Dashboards}/{await RoleDefaultIdAsync(c.Org, BaselineRoles.Storeroom)}/copy", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutOpAsync(tech.Client, $"{Dashboards}/{techDefault}", new Dictionary<string, object?> { ["name"] = "Tech edit", ["tiles"] = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateDashboardAsync(tech.Client, "Tech custom (QA)", Tile("kpi", Backlog))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.dashboard WHERE owner_user_id = @u", ("u", tech.Id)));
    }

    [Fact] // RPT-19-AC5: a role default is edited only with reports.administer (a Planner with reports.create is refused 403 on the Planner default)
    public async Task RPT19_AC5_GivenRoleDefault_WhenPlannerEdits_Then403()
    {
        var c = await CtxAsync(fx, "r3d-admin-edit");
        var planner = await c.BaselineAsync(fx, "editplanner", BaselineRoles.Planner);
        var plannerDefault = await RoleDefaultIdAsync(c.Org, BaselineRoles.Planner);

        var res = await PutOpAsync(planner.Client, $"{Dashboards}/{plannerDefault}", new Dictionary<string, object?> { ["name"] = "Planner", ["tiles"] = new[] { Tile("kpi", Backlog) } });

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact] // RPT-19-AC6 / RPT-22-AC4: a 13th tile is refused 422 (max_tiles 12, rule data); a person may own many dashboards (no count cap)
    public async Task RPT22_AC4_GivenThirteenTiles_WhenCreated_Then422TileLimit()
    {
        var c = await CtxAsync(fx, "r3d-tiles");
        var tiles = Enumerable.Range(0, 13).Select(_ => Tile("kpi", Backlog)).ToArray();

        var res = await CreateDashboardAsync(c.Admin, "Too many (QA)", tiles);
        var body = await res.Content.ReadAsStringAsync();

        Assert.True((int)res.StatusCode == 422 && (HasCode(body, "too_many_tiles") || HasCode(body, "dashboard_tile_limit")), $"13 tiles: {(int)res.StatusCode} {body}");
        for (var i = 0; i < 3; i++) await DashboardOkAsync(c.Admin, $"Many {i} (QA) {R2Fix.Hex(4)}", Tile("kpi", Backlog));
    }

    [Fact] // RPT-19-AC7 / contract 0: retiring a personal copy audits reporting.dashboard.retired and Home falls back to the role default; DELETE is 405 record-specific; another organization 404
    public async Task RPT19_AC7_GivenPersonalCopy_WhenRetiredAndDeleteSent_ThenFallbackAnd405()
    {
        var c = await CtxAsync(fx, "r3d-retire");
        var b = await CtxAsync(fx, "r3d-retire-b");
        var planner = await c.BaselineAsync(fx, "retplanner", BaselineRoles.Planner);
        var plannerDefault = await RoleDefaultIdAsync(c.Org, BaselineRoles.Planner);
        var copy = Inv.Id(await Inv.OkAsync(await WriteAsync(planner.Client, $"{Dashboards}/{plannerDefault}/copy", new { name = "Retire me (QA)" }), "copy"));
        Assert.Equal(copy, Inv.Id(await Inv.StatusAsync(await planner.Client.GetAsync(Home), HttpStatusCode.OK, "Home is the personal copy")));

        await DeleteRefusedAsync(fx, c.Org, planner.Client, $"{Dashboards}/{copy}", copy, "DELETE dashboard");
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(b.Admin, $"{Dashboards}/{copy}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Dashboards}/{copy}")).StatusCode);

        var seq = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await RetireAsync(planner.Client, $"{Dashboards}/{copy}"), "retire the copy");
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, DashboardRetired, seq));
        Assert.Equal(plannerDefault, Inv.Id(await Inv.StatusAsync(await planner.Client.GetAsync(Home), HttpStatusCode.OK, "Home falls back")));
    }

    [Fact] // RPT-22-AC8: reports.view without reports.create posting a dashboard is 403 and nothing is stored
    public async Task RPT22_AC8_GivenNoCreate_WhenDashboardPosted_Then403()
    {
        var c = await CtxAsync(fx, "r3d-perm");
        var viewer = await c.PermsAsync(fx, "dashnocreate", [], "reports.view");
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.dashboard");

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateDashboardAsync(viewer.Client, "No (QA)", Tile("kpi", Backlog))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.dashboard"));
    }

    [Fact] // K322: a catalog report tile (kind report, ref RW-WO-02) is titled with the catalog item's title (not the code) and links /reports/catalog/RW-WO-02; a saved-report tile (kind report, ref = the saved report id: QA assumption) keeps the saved report's name
    public async Task K322_GivenCatalogReportTile_WhenDashboardRead_ThenTileTitledWithReportTitle()
    {
        var c = await CtxAsync(fx, "r3d-k322");
        const string Code = "RW-WO-02";
        var title = S((await CatalogAsync(c.Admin)).Single(i => S(i, "code") == Code), "title")!;
        var savedName = "Overdue by site (QA) " + R2Fix.Hex(4);
        var saved = await SaveOkAsync(c.Admin, savedName, Spec("ds_work_orders", ["number", "status"]));
        var id = await DashboardOkAsync(c.Admin, "K322 (QA) " + R2Fix.Hex(4), Tile("report", Code), Tile("report", saved.ToString()));

        var tiles = Tiles(await DashboardViewAsync(c.Admin, id));

        var catalogTile = tiles.Single(t => TileRef(t) == Code || S(t, "reportCode") == Code);
        Assert.Equal(title, S(catalogTile, "title"));
        Assert.NotEqual(Code, S(catalogTile, "title"));
        Assert.Contains(catalogTile.Where(kv => kv.Key.Contains("link", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value?.ToString()), v => v == "/reports/catalog/" + Code);
        var savedTile = tiles.Single(t => t.ToJsonString().Contains(saved.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(savedName, S(savedTile, "title"));
    }

    /// <summary>A user (cached by key) holding exactly the custom role <paramref name="roleId"/> (all sites).</summary>
    private async Task<Inv.U> RoleHolderAsync(Ctx c, Guid roleId, string key)
    {
        var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{c.I.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(c.Org, $"{key} {R2Fix.Hex(4)}", email, roleId);
        return new Inv.U(id, await fx.SessionAsync(c.I.Code, email), key, email);
    }
}
