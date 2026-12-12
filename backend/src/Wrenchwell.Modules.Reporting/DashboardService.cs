using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>A live-list tile the code knows (D11: never a cached operational list): its title, the verb the viewer needs and the screen it opens.</summary>
public sealed record DashboardListDefinition(string Code, string Title, string Area, string Verb, string Link);

/// <summary>A tile of a code-held dashboard definition (the role defaults and the operations-leader page).</summary>
public sealed record DashboardTileSeed(string Kind, string Ref);

/// <summary>
/// Code-held dashboard definitions (RPT-19 shipped defaults, RPT-20 fixed page; orchestrator defaults to confirm, RS12). The role table is the
/// entry RPT-19's (it wins over the digest); a tile whose KPI is deferred (KpiComputeRegistry.Deferred) is not seeded (Planner "ready backlog"
/// = wo.backlog_weeks is deferred, so the Planner default has four tiles). Live lists are links to the existing screens.
/// </summary>
public static class DashboardDefinitions
{
    public const string NotForRole = "Not available for your role";
    public const string NoAccess = "You do not have access to this tile";
    public const string ReportHidden = "You cannot see this report";
    public const string ReportRetired = "This report was retired";
    public const string NotSetUp = "Not set up";
    public const string NoBudget = "No budget set up";
    public const string NoData = "No data this period";
    public const string LiveList = "live_list";
    public const string OpsName = "Operations overview";
    public const string OpsLink = "/reports/operations";

    public static readonly IReadOnlyList<DashboardListDefinition> Lists =
    [
        new("approvals_waiting", "Approvals waiting", Areas.WorkOrders, Actions.Approve, "/work-orders/approvals"),
        // K320: every link is a real frontend route (app.routes.ts and the lazy route tables)
        new("pm_due_14_days", "PM due in the next 14 days", Areas.Scheduling, Actions.View, "/scheduling/pm/lookahead"),
        new("my_open_work_orders", "My open work orders", Areas.WorkOrders, Actions.View, "/work/my"),
        new("my_overdue_work_orders", "Overdue work orders assigned to me", Areas.WorkOrders, Actions.View, "/work/my"),
        // Run 12 R6 (SAF-70 AC4, Developer fork F996): the caller's OWN qualifications need no qualifications verb (GET /users/{id}/qualifications reads
        // one's own without it), so the tile is open to every viewer of the dashboard; the Technician default (RPT-19) carried it but never showed it
        new("my_qualifications_expiring", "My qualifications expiring", Areas.Reports, Actions.View, "/account"),
        new("pm_due_my_assets_week", "PM due on my assets this week", Areas.Scheduling, Actions.View, "/scheduling/my-day"),
        new("parts_below_reorder", "Parts below reorder point", Areas.Inventory, Actions.View, "/parts/stock/reorder"),
        new("receipts_held", "Held receipt lines", Areas.Purchasing, Actions.View, "/purchasing/receiving"),
        new("po_expected_this_week", "Purchase orders expected this week", Areas.Purchasing, Actions.View, "/purchasing/orders"),
        // Run 12 R6 (SAF-11 AC3, F541): the stopgap is titled "Safety concerns open"; a viewer of the incident type sees the pack's "Open incidents" in its place
        new("safety_flagged_open", "Safety concerns open", Areas.WorkOrders, Actions.View, "/work-orders?safety=true"),
        // Run 12 R2c (SAF-53, S25, F508): the permit board list tile (the shipped safety_permits dashboard_tiles entry) opens the board screen
        new("permit_board", "Permits", Areas.WorkOrders, Actions.View, "/permits"),
    ];

    public static DashboardListDefinition? List(string? code) => Lists.FirstOrDefault(l => l.Code == code);

    private static DashboardTileSeed K(string code) => new(Run6ReportingValues.TileKpi, code);

    private static DashboardTileSeed L(string code) => new(Run6ReportingValues.TileList, code);

    /// <summary>The shipped default of each baseline role holding reports.view (entry RPT-19 table). Requester and Operator and Driver have none.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<DashboardTileSeed>> RoleDefaults = new Dictionary<string, IReadOnlyList<DashboardTileSeed>>(StringComparer.Ordinal)
    {
        [BaselineRoles.Administrator] = [K("wo.backlog_open"), K("wo.overdue_count"), K("pm.compliance"), K("dq.open_by_kind"), L("approvals_waiting"), K("asset.availability_pct")],
        [BaselineRoles.Supervisor] = [K("wo.backlog_open"), K("wo.overdue_count"), K("pm.compliance"), L("approvals_waiting"), K("asset.availability_pct"), K("cost.by_type")],
        [BaselineRoles.Planner] = [K("wo.backlog_weeks"), K("wo.schedule_compliance"), K("wo.planned_pct"), L("pm_due_14_days"), K("wo.overdue_count")],
        [BaselineRoles.Technician] = [L("my_open_work_orders"), L("my_overdue_work_orders"), L("my_qualifications_expiring"), L("pm_due_my_assets_week")],
        [BaselineRoles.Storeroom] = [L("parts_below_reorder"), L("receipts_held"), K("inv.stockout_count"), L("po_expected_this_week"), K("inv.stock_value")],
        [BaselineRoles.Auditor] = [K("cmp.inspections_overdue"), K("cmp.calibration_overdue"), K("cmp.clock_breaches"), K("pm.compliance"), K("dq.open_by_kind"), K("cmp.certificates_expiring")],
    };

    /// <summary>Home precedence for a person with several roles (D28, entry RPT-19); a custom role falls back to the Technician default [INF].</summary>
    public static readonly IReadOnlyList<string> HomeOrder =
        [BaselineRoles.Administrator, BaselineRoles.Supervisor, BaselineRoles.Planner, BaselineRoles.Auditor, BaselineRoles.Storeroom, BaselineRoles.Technician];

    /// <summary>The fixed operations-leader page (RPT-20, D11): nine tile kinds of the entry, at most 12 tiles; only the site filter is editable.</summary>
    public static readonly IReadOnlyList<DashboardTileSeed> OpsLeader =
    [
        K("wo.backlog_open"), K("wo.overdue_count"), K("wo.schedule_compliance"), K("pm.compliance"), K("asset.downtime_hours"), K("cost.downtime"),
        K("cost.budget_vs_actual"), K("inv.stock_value"), K("inv.stockout_count"), K("asset.bad_actors"), K("cmp.inspections_overdue"), L("safety_flagged_open"),
    ];

    /// <summary>The roles whose reports.view is "own dashboard only" (D2): not offered the operations-leader page, and they cannot copy or edit (F-28).</summary>
    public static readonly IReadOnlySet<string> DashboardOnlyRoles = new HashSet<string>(StringComparer.Ordinal) { BaselineRoles.Technician, BaselineRoles.Storeroom };
}

/// <summary>
/// Dashboards (RPT-19, RPT-22, D11, D28; r3_contract.md section 4). Role defaults (one per baseline role, seeded by
/// <see cref="DashboardBaseline"/>) and the operations-leader page are organization dashboards: shared by construction, never retired
/// (409 dashboard_protected); a role default is edited only with reports.administer. A custom dashboard and a personal copy belong to their
/// owner; a custom dashboard is shared with roles (report_share lines; the audience rides in reporting.dashboard.saved, A2); a personal copy is
/// never shared. Every tile is RESOLVED with the VIEWER's access (sharing never widens data): a cost tile without the cost right reads "Not
/// available for your role" with no figure; on a role dashboard a tile whose source verb the viewer lacks is omitted, on a shared one it is a
/// notice. Retire only (DeleteGuard refuses DELETE); another organization's id is 404 by RLS.
/// </summary>
public sealed class DashboardService(AppDbContext db, ReportAccess gate, KpiStore store, KpiSnapshotService snapshots, IAuditWriter audit, IClock clock, RuleLookup rules,
    PackDashboardPage packPages)
{
    private const int NameMax = 80;
    private const int DescriptionMax = 300;
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int NoteMax = 200;

    private List<(Guid Id, string Name, bool Baseline)>? _roles;
    private Dictionary<string, KpiDefinition>? _kpis;

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<DashboardListItem>> ListAsync(bool retired, CancellationToken ct)
    {
        var me = gate.ActorId;
        var roles = (await MyRolesAsync(ct)).Select(r => r.Id).ToList();
        var shared = await SharedWithMeAsync(roles, ct);
        var q = db.Set<Dashboard>().AsNoTracking().Where(d =>
            d.OwnerUserId == me || d.Kind == Run6ReportingValues.DashboardRoleDefault || d.Kind == Run6ReportingValues.DashboardOperationsLeader || shared.Contains(d.Id));
        if (!retired) q = q.Where(d => d.State == Run6ReportingValues.StateActive);
        var rows = await q.OrderBy(d => d.Kind).ThenBy(d => d.Name).ToListAsync(ct);
        var ops = rows.Any(r => r.Kind == Run6ReportingValues.DashboardOperationsLeader) && await OpsAllowedAsync(ct);
        rows = [.. rows.Where(r => (r.Kind != Run6ReportingValues.DashboardOperationsLeader || ops) && (r.State == Run6ReportingValues.StateActive || r.OwnerUserId == me))];
        var ids = rows.Select(r => r.Id).ToList();
        var counts = await db.Set<DashboardTile>().AsNoTracking().Where(t => ids.Contains(t.DashboardId) && t.RemovedAt == null).GroupBy(t => t.DashboardId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var names = await store.NamesAsync(rows.Select(r => r.OwnerUserId), ct);
        var roleNames = await RoleNamesAsync(rows.Select(r => r.RoleId), ct);
        return
        [
            .. rows.Select(r => new DashboardListItem(r.Id, r.Kind, r.Name, r.Description, r.OwnerUserId, r.OwnerUserId is { } o ? names.GetValueOrDefault(o) : null, r.RoleId,
                r.RoleId is { } rid ? roleNames.GetValueOrDefault(rid) : null, r.Visibility, r.State, counts.GetValueOrDefault(r.Id), r.OwnerUserId == me,
                shared.Contains(r.Id) && r.OwnerUserId != me, r.RowVersion, Link(r))),
        ];
    }

    /// <summary>
    /// Home (D28): the caller's personal copy, else the role default of the first baseline role in the precedence order, else the Technician default.
    /// Run 12 R6 (SAF-70, S22, D12): with no personal copy, a person holding a live role template assignment whose template names a default
    /// page lands on that pack page (<see cref="PackDashboardPage"/>); baseline roles are unchanged and ending the assignment restores them.
    /// </summary>
    public async Task<DashboardView> HomeAsync(CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.View, ct)) throw new ForbiddenException("Home dashboards need reports.view.");
        if (!await HasPersonalCopyAsync(ct) && await packPages.PageCodeAsync(ct) is { } page) return await packPages.ViewAsync(page, ct);
        var id = await HomeIdAsync(ct) ?? throw new NotFoundException("Dashboard");
        return await ReadAsync(id, ct, home: true);
    }

    private Task<bool> HasPersonalCopyAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        return db.Set<Dashboard>().AsNoTracking()
            .AnyAsync(d => d.OwnerUserId == me && d.Kind == Run6ReportingValues.DashboardPersonalCopy && d.State == Run6ReportingValues.StateActive, ct);
    }

    public async Task<DashboardView> GetAsync(Guid id, CancellationToken ct) => await ReadAsync(id, ct, home: false);

    private async Task<Guid?> HomeIdAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        var copy = await db.Set<Dashboard>().AsNoTracking()
            .Where(d => d.OwnerUserId == me && d.Kind == Run6ReportingValues.DashboardPersonalCopy && d.State == Run6ReportingValues.StateActive)
            .OrderByDescending(d => d.UpdatedAt).ThenByDescending(d => d.Id).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        if (copy is not null) return copy;
        var mine = (await MyRolesAsync(ct)).Where(r => r.Baseline).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var order = DashboardDefinitions.HomeOrder.Where(mine.Contains).Append(BaselineRoles.Technician).ToList();
        var defaults = await (from d in db.Set<Dashboard>().AsNoTracking()
                              join r in db.Set<Role>().AsNoTracking() on d.RoleId equals r.Id
                              where d.Kind == Run6ReportingValues.DashboardRoleDefault && d.State == Run6ReportingValues.StateActive && r.Baseline
                              select new { d.Id, r.Name }).ToListAsync(ct);
        foreach (var name in order)
        {
            if (defaults.FirstOrDefault(x => x.Name == name) is { } hit) return hit.Id;
        }

        return null;
    }

    private async Task<DashboardView> ReadAsync(Guid id, CancellationToken ct, bool home)
    {
        var d = await db.Set<Dashboard>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Dashboard");
        await EnsureVisibleAsync(d, ct);
        var tiles = await db.Set<DashboardTile>().AsNoTracking().Where(t => t.DashboardId == id && t.RemovedAt == null).OrderBy(t => t.Position).ToListAsync(ct);
        var omit = d.Kind is Run6ReportingValues.DashboardRoleDefault or Run6ReportingValues.DashboardOperationsLeader;
        var resolved = new List<DashboardTileView>();
        foreach (var t in tiles)
        {
            if (await ResolveAsync(t, omit, ct) is { } v) resolved.Add(v);
        }

        return await ViewAsync(d, resolved, home, ct);
    }

    // ------------------------------------------------------------------------------------------------ writes

    public async Task<DashboardView> CreateAsync(DashboardBody body, CancellationToken ct)
    {
        await EnsureMayAuthorAsync(ct);
        var (name, description) = Clean(body.Name, body.Description);
        var tiles = await ValidateTilesAsync(body.Tiles ?? [], ct);
        await EnsureNameFreeAsync(gate.ActorId, name, null, ct);
        var d = new Dashboard
        {
            OrgId = OrgId, Id = Ids.New(), Kind = Run6ReportingValues.DashboardCustom, OwnerUserId = gate.ActorId, Name = name, Description = description,
            Layout = Layout(body.Layout), Visibility = Run6ReportingValues.VisibilityPrivate, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
        };
        db.Add(d);
        AddTiles(d.Id, tiles);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardSaved, ReportingEntityTypes.Dashboard, d.Id, null,
            new { kind = "created", dashboard_kind = d.Kind, name, tiles = tiles.Select(t => t.Summary).ToList() }), ct);
        return await ReadAsync(d.Id, ct, home: false);
    }

    public async Task<DashboardView> UpdateAsync(Guid id, DashboardBody body, CancellationToken ct)
    {
        var d = await db.Set<Dashboard>().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Dashboard");
        await EnsureVisibleAsync(d, ct);
        if (d.Kind == Run6ReportingValues.DashboardOperationsLeader)
            throw new CodedException(409, ReportingDashErrors.DashboardProtected, "The operations overview is a fixed page; only its site filter changes.");
        var roleDefault = d.Kind == Run6ReportingValues.DashboardRoleDefault;
        if (roleDefault && !await gate.HasAsync(Areas.Reports, Actions.Administer, ct))
            throw new ForbiddenException("A role dashboard is edited only with reports.administer; make a personal copy instead.");
        if (!roleDefault)
        {
            await EnsureMayAuthorAsync(ct);
            if (d.OwnerUserId != gate.ActorId) throw new ForbiddenException("Only the owner edits this dashboard; make a copy instead.");
        }

        if (d.State != Run6ReportingValues.StateActive) throw new CodedException(409, ReportingDashErrors.DashboardRetired, "This dashboard is retired and cannot change.");
        if (body.RowVersion is { } rv && rv != d.RowVersion) throw new ConcurrencyException(new { d.Id, d.RowVersion });
        var (name, description) = Clean(body.Name ?? d.Name, body.Description ?? d.Description);
        if (!string.Equals(name, d.Name, StringComparison.OrdinalIgnoreCase)) await EnsureNameFreeAsync(d.OwnerUserId, name, d.Id, ct);
        var before = await LiveTilesAsync(d.Id, track: true, ct);
        var beforeSummary = before.Select(Summary).ToList();
        List<TileSpec>? next = null;
        if (body.Tiles is { } posted) next = await ValidateTilesAsync(posted, ct);

        var now = clock.UtcNow;
        d.Name = name;
        d.Description = description;
        if (body.Layout is not null) d.Layout = Layout(body.Layout);
        d.UpdatedAt = now;
        d.UpdatedBy = gate.ActorId;
        if (next is not null)
        {
            // the live position index is not deferrable: the old tiles are removed first, then the new ones written (one unit of work)
            foreach (var t in before)
            {
                t.RemovedAt = now;
                t.RemovedBy = gate.ActorId;
            }

            await SaveAsync(ct);
            AddTiles(d.Id, next);
        }

        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardSaved, ReportingEntityTypes.Dashboard, d.Id,
            new { tiles = beforeSummary },
            new { kind = roleDefault ? "role_default_edited" : "edited", dashboard_kind = d.Kind, role_id = d.RoleId, name, tiles = next?.Select(t => t.Summary).ToList() ?? beforeSummary }), ct);
        return await ReadAsync(d.Id, ct, home: false);
    }

    public async Task<DashboardView> CopyAsync(Guid id, DashboardCopyBody body, CancellationToken ct)
    {
        await EnsureMayAuthorAsync(ct);
        var source = await db.Set<Dashboard>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Dashboard");
        await EnsureVisibleAsync(source, ct);
        if (source.Kind == Run6ReportingValues.DashboardOperationsLeader)
            throw new CodedException(409, ReportingDashErrors.DashboardProtected, "The operations overview is one fixed page for every leader; it is not copied.");
        if (source.State != Run6ReportingValues.StateActive) throw new CodedException(409, ReportingDashErrors.DashboardRetired, "A retired dashboard is not copied.");
        var (name, _) = Clean(string.IsNullOrWhiteSpace(body.Name) ? Truncate(source.Name + " (my copy)", NameMax) : body.Name, source.Description);
        await EnsureNameFreeAsync(gate.ActorId, name, null, ct);
        var tiles = await LiveTilesAsync(source.Id, track: false, ct);
        var copy = new Dashboard
        {
            OrgId = OrgId, Id = Ids.New(), Kind = Run6ReportingValues.DashboardPersonalCopy, OwnerUserId = gate.ActorId, Name = name, Description = source.Description,
            CopiedFromId = source.Id, Layout = source.Layout, Visibility = Run6ReportingValues.VisibilityPrivate, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
        };
        db.Add(copy);
        var position = 0;
        foreach (var t in tiles)
        {
            db.Add(new DashboardTile
            {
                OrgId = OrgId, Id = Ids.New(), DashboardId = copy.Id, TileKind = t.TileKind, KpiDefinitionId = t.KpiDefinitionId, SavedReportId = t.SavedReportId,
                ReportCode = t.ReportCode, ListCode = t.ListCode, NoteText = t.NoteText, Options = t.Options, Position = position++, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
            });
        }

        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardSaved, ReportingEntityTypes.Dashboard, copy.Id, null,
            new { kind = "copied", dashboard_kind = copy.Kind, name, copied_from_id = source.Id, tiles = tiles.Select(Summary).ToList() }), ct);
        return await ReadAsync(copy.Id, ct, home: false);
    }

    /// <summary>Replaces the audience of a custom dashboard (A2: the audience rides in reporting.dashboard.saved; there is no dashboard.shared event).</summary>
    public async Task<DashboardView> ShareAsync(Guid id, DashboardShareBody body, CancellationToken ct)
    {
        await EnsureMayAuthorAsync(ct);
        var d = await db.Set<Dashboard>().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Dashboard");
        await EnsureVisibleAsync(d, ct);
        if (d.Kind == Run6ReportingValues.DashboardPersonalCopy)
            throw new CodedException(422, ReportingDashErrors.CopyNotShareable, "A personal copy is never shared; make a custom dashboard to share it.");
        if (d.Kind != Run6ReportingValues.DashboardCustom)
            throw new CodedException(409, ReportingDashErrors.DashboardProtected, "Role dashboards and the operations overview are shared by construction.");
        if (d.OwnerUserId != gate.ActorId) throw new ForbiddenException("Only the owner shares this dashboard.");
        if (d.State != Run6ReportingValues.StateActive) throw new CodedException(409, ReportingDashErrors.DashboardRetired, "A retired dashboard is not shared.");
        if (body.RowVersion is { } rv && rv != d.RowVersion) throw new ConcurrencyException(new { d.Id, d.RowVersion });
        var roleIds = (body.Roles ?? []).Distinct().ToList();
        var siteIds = (body.SiteIds ?? []).Distinct().ToList();
        var known = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id) && r.Status == "active").Select(r => r.Id).ToListAsync(ct);
        if (known.Count != roleIds.Count) throw new NotFoundException("Role");
        if (siteIds.Count > 0)
        {
            var scope = await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
            var sites = await store.SitesAsync(ct);
            if (siteIds.Any(s => !sites.ContainsKey(s) || !scope.Covers(s))) throw new NotFoundException("Site");
        }

        var lines = await db.Set<ReportShare>().Where(s => s.DashboardId == d.Id && s.RemovedAt == null).ToListAsync(ct);
        var before = new { roles = lines.Where(l => l.RoleId != null).Select(l => l.RoleId).ToList(), site_ids = lines.Where(l => l.SiteId != null).Select(l => l.SiteId).ToList() };
        var now = clock.UtcNow;
        foreach (var l in lines.Where(l => (l.RoleId is { } r && !roleIds.Contains(r)) || (l.SiteId is { } s && !siteIds.Contains(s))))
        {
            l.RemovedAt = now;
            l.RemovedBy = gate.ActorId;
        }

        await SaveAsync(ct);
        foreach (var r in roleIds.Where(r => lines.All(l => l.RemovedAt != null || l.RoleId != r)))
            db.Add(Share(d.Id, Run6ReportingValues.ShareRole, r, null, now));
        foreach (var s in siteIds.Where(s => lines.All(l => l.RemovedAt != null || l.SiteId != s)))
            db.Add(Share(d.Id, Run6ReportingValues.ShareSite, null, s, now));
        d.Visibility = roleIds.Count > 0 ? Run6ReportingValues.VisibilityShared : Run6ReportingValues.VisibilityPrivate;
        d.UpdatedAt = now;
        d.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardSaved, ReportingEntityTypes.Dashboard, d.Id, new { audience = before },
            new { kind = "shared", dashboard_kind = d.Kind, name = d.Name, visibility = d.Visibility, audience = new { roles = roleIds, site_ids = siteIds } }), ct);
        return await ReadAsync(d.Id, ct, home: false);
    }

    public async Task<DashboardView> RetireAsync(Guid id, DashboardRetireBody body, CancellationToken ct)
    {
        var d = await db.Set<Dashboard>().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Dashboard");
        await EnsureVisibleAsync(d, ct);
        if (d.Kind is Run6ReportingValues.DashboardRoleDefault or Run6ReportingValues.DashboardOperationsLeader)
            throw new CodedException(409, ReportingDashErrors.DashboardProtected, "Role dashboards and the operations overview are never retired.");
        if (d.OwnerUserId != gate.ActorId) throw new ForbiddenException("Only the owner retires this dashboard.");
        if (d.State != Run6ReportingValues.StateActive) throw new CodedException(409, ReportingDashErrors.DashboardRetired, "This dashboard is already retired.");
        if (body.RowVersion is { } rv && rv != d.RowVersion) throw new ConcurrencyException(new { d.Id, d.RowVersion });
        var reason = KpiLibraryService.Clean(body.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason for retiring the dashboard ({ReasonMin} to {ReasonMax} characters).",
                KpiLibraryService.Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
        var now = clock.UtcNow;
        d.State = Run6ReportingValues.StateRetired;
        d.RetiredAt = now;
        d.RetiredBy = gate.ActorId;
        d.RetiredReason = reason;
        d.UpdatedAt = now;
        d.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardRetired, ReportingEntityTypes.Dashboard, d.Id, new { state = Run6ReportingValues.StateActive },
            new { state = d.State, dashboard_kind = d.Kind, name = d.Name }, reason), ct);
        return await ReadAsync(d.Id, ct, home: false);
    }

    // ------------------------------------------------------------------------------------------------ access

    /// <summary>
    /// The operations-leader page (RPT-20 access): reports.view through a role other than the "own dashboard only" baseline roles Technician and
    /// Storeroom (D2); a service account with reports.view reads it (cost fields absent, RS1); the system actor always.
    /// </summary>
    public Task<bool> OpsAllowedAsync(CancellationToken ct) => gate.OperationsAllowedAsync(ct); // one rule, also behind GET /reports/access operations (K320)

    // ------------------------------------------------------------------------------------------------ pickers (K320)

    private const int PeopleMax = 50;

    /// <summary>
    /// GET /reports/people?q=: active people of the organization (id and display name only, never an address) for alert recipients and
    /// shares; needs reports.create or reports.edit. At most 50, matched on the name ignoring case; the system actor is never listed.
    /// </summary>
    public async Task<IReadOnlyList<ReportPersonView>> PeopleAsync(string? q, CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.Create, ct) && !await gate.HasAsync(Areas.Reports, Actions.Edit, ct))
            throw new ForbiddenException("Choosing people needs reports.create or reports.edit.");
        var query = db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id);
        if (KpiLibraryService.Clean(q) is { } text)
        {
            var key = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").ToLowerInvariant() + "%";
            query = query.Where(u => EF.Functions.Like(u.FullName.ToLower(), key, "\\")); // Run 17 Gate 4 (G4-5): the escape is named (Npgsql sends ESCAPE '' otherwise)
        }

        return await query.OrderBy(u => u.FullName).ThenBy(u => u.Id).Take(PeopleMax).Select(u => new ReportPersonView(u.Id, u.FullName)).ToListAsync(ct);
    }

    /// <summary>GET /reports/audiences: the active roles holding reports.view (id and name), the share audiences of RPT-22-AC5.</summary>
    public async Task<IReadOnlyList<ReportAudienceView>> AudiencesAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (from r in db.Set<Role>().AsNoTracking()
                      where r.Status == "active"
                            && (from rp in db.Set<RolePermission>()
                                join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                where rp.RoleId == r.Id && p.Area == Areas.Reports && p.Action == Actions.View && rp.EffectiveFrom <= now
                                      && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                select rp.Id).Any()
                      orderby r.Name
                      select new ReportAudienceView(r.Id, r.Name)).ToListAsync(ct);
    }

    private async Task EnsureMayAuthorAsync(CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.Create, ct)) throw new ForbiddenException("Making or changing a dashboard needs reports.create.");
    }

    /// <summary>404 (the missing-record body) for a dashboard the caller may not open; 403 for the operations page outside its roles.</summary>
    private async Task EnsureVisibleAsync(Dashboard d, CancellationToken ct)
    {
        var me = gate.ActorId;
        switch (d.Kind)
        {
            case Run6ReportingValues.DashboardRoleDefault:
                if (!gate.IsSystem && !await gate.HasAsync(Areas.Reports, Actions.View, ct)) throw new NotFoundException("Dashboard");
                return;
            case Run6ReportingValues.DashboardOperationsLeader:
                if (!await OpsAllowedAsync(ct)) throw new ForbiddenException("The operations overview is not offered to this role.");
                return;
        }

        if (d.OwnerUserId == me) return;
        if (d.State == Run6ReportingValues.StateActive && d.Kind == Run6ReportingValues.DashboardCustom
                                                       && (await SharedWithMeAsync((await MyRolesAsync(ct)).Select(r => r.Id).ToList(), ct)).Contains(d.Id))
            return;
        throw new NotFoundException("Dashboard");
    }

    /// <summary>The custom dashboards shared with one of the caller's roles, narrowed by the site lines (the caller holds reports.view at one of them).</summary>
    private async Task<HashSet<Guid>> SharedWithMeAsync(List<Guid> roles, CancellationToken ct)
    {
        if (roles.Count == 0) return [];
        var lines = await db.Set<ReportShare>().AsNoTracking().Where(s => s.DashboardId != null && s.RemovedAt == null).Select(s => new { s.DashboardId, s.RoleId, s.SiteId })
            .ToListAsync(ct);
        var byRole = lines.Where(l => l.RoleId is { } r && roles.Contains(r)).Select(l => l.DashboardId!.Value).ToHashSet();
        var narrowed = lines.Where(l => l.SiteId is not null && byRole.Contains(l.DashboardId!.Value)).GroupBy(l => l.DashboardId!.Value).ToList();
        if (narrowed.Count == 0) return byRole;
        DatasetScope? scope = null;
        try
        {
            scope = await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
        }
        catch (DomainException e) when (e.Status == 403)
        {
            return [];
        }

        foreach (var g in narrowed)
        {
            if (!g.Any(l => scope.Covers(l.SiteId!.Value))) byRole.Remove(g.Key);
        }

        return byRole;
    }

    private async Task<List<(Guid Id, string Name, bool Baseline)>> MyRolesAsync(CancellationToken ct)
    {
        if (_roles is not null) return _roles;
        var me = gate.ActorId;
        var now = clock.UtcNow;
        var rows = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                          join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                          where ra.UserId == me && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now) && r.Status == "active"
                          select new { r.Id, r.Name, r.Baseline }).Distinct().ToListAsync(ct);
        return _roles = [.. rows.Select(r => (r.Id, r.Name, r.Baseline))];
    }

    // ------------------------------------------------------------------------------------------------ tile resolution (the VIEWER's access)

    private async Task<DashboardTileView?> ResolveAsync(DashboardTile t, bool omitUnreadable, CancellationToken ct)
    {
        var settings = Json(t.Options);
        switch (t.TileKind)
        {
            case Run6ReportingValues.TileKpi:
                var d = (await KpisByIdAsync(ct)).GetValueOrDefault(t.KpiDefinitionId!.Value);
                if (d is null) return null;
                return await KpiTileAsync(d, t.Id, t.Position, settings, SiteOf(settings), omitUnreadable, ct);
            case Run6ReportingValues.TileList:
                return await ListTileAsync(t.ListCode!, t.Id, t.Position, settings, omitUnreadable, ct);
            case Run6ReportingValues.TileReport:
                return await ReportTileAsync(t, settings, ct);
            default:
                return new DashboardTileView(t.Id, t.TileKind, t.NoteText ?? string.Empty, t.NoteText ?? string.Empty, t.Position, settings, null, null, null, null, false, null, null,
                    null, null, false, null, null, null, null, null);
        }
    }

    /// <summary>
    /// A KPI tile for the viewer (RPT-19 tile states, D3, RS1): source verb missing = omitted (role and fixed pages) or a notice (shared);
    /// a cost KPI without the cost right = "Not available for your role" with no figure; a deferred KPI = "Not set up"; otherwise the latest
    /// figure of the snapshot trend with its as-of, target status and the trend (never 0 for no data).
    /// </summary>
    internal async Task<DashboardTileView?> KpiTileAsync(KpiDefinition d, Guid? tileId, int position, JsonObject settings, Guid? siteId, bool omitUnreadable, CancellationToken ct)
    {
        var defLink = $"/reports/kpi/{d.Code}/versions"; // K320: the definition screen route
        DashboardTileView Restricted(string notice, string reason) =>
            new(tileId, Run6ReportingValues.TileKpi, d.Code, d.Name, position, settings, null, d.Unit, null, null, false, null, null, reason, notice, true, defLink, null, null, null,
                defLink);

        if (KpiComputeRegistry.Find(d.ComputeKey) is not { } f) return null;
        DatasetScope scope;
        try
        {
            scope = await gate.ScopeAsync(f.Sources, null, ct);
        }
        catch (DomainException e) when (e.Status == 403)
        {
            if (d.NeedsCost) return Restricted(DashboardDefinitions.NotForRole, Run6ReportingValues.ReasonRestricted);
            return omitUnreadable ? null : Restricted(DashboardDefinitions.NoAccess, Run6ReportingValues.ReasonRestricted);
        }

        if (siteId is { } only && !scope.Covers(only))
        {
            if (d.NeedsCost) return Restricted(DashboardDefinitions.NotForRole, Run6ReportingValues.ReasonRestricted);
            return omitUnreadable ? null : Restricted(DashboardDefinitions.NoAccess, Run6ReportingValues.ReasonRestricted);
        }

        if (d.NeedsCost && !scope.CostAllowed && !(siteId is { } one && await gate.CostAllowedAtAsync(one, ct)))
            return Restricted(DashboardDefinitions.NotForRole, Run6ReportingValues.ReasonRestricted);

        if (!KpiComputeRegistry.IsComputed(d.ComputeKey))
        {
            return new DashboardTileView(tileId, Run6ReportingValues.TileKpi, d.Code, d.Name, position, settings, null, d.Unit, null, null, false, null, null,
                Run6ReportingValues.ReasonNotSetUp, DashboardDefinitions.NotSetUp, false, defLink, null, null, null, defLink);
        }

        if (KpiComputeRegistry.IsLiveOnly(d.ComputeKey))
        {
            return new DashboardTileView(tileId, Run6ReportingValues.TileKpi, d.Code, d.Name, position, settings, null, d.Unit, null, null, true, null, null,
                DashboardDefinitions.LiveList, null, false, $"/reports/kpi/{d.Code}/trend", null, null, null, defLink);
        }

        var kind = settings["period"] is JsonValue pv && pv.TryGetValue<string>(out var period) && KpiPeriods.IsKind(period) ? period : Run6ReportingValues.PeriodDay;
        var trend = await snapshots.TileTrendAsync(d.Code, siteId, kind, null, ct);
        var last = trend.Points.LastOrDefault(p => p.Value is not null);
        var latestReason = trend.Points.LastOrDefault(p => p.PeriodEnd < DateOnly.FromDateTime(clock.UtcNow.UtcDateTime))?.ReasonCode ?? Run6ReportingValues.ReasonNoData;
        var reason = last is null ? latestReason : null;
        var notice = reason switch
        {
            null => null,
            Run6ReportingValues.ReasonNotSetUp when d.Code == BudgetService.KpiCode => DashboardDefinitions.NoBudget,
            Run6ReportingValues.ReasonNotSetUp => DashboardDefinitions.NotSetUp,
            _ => DashboardDefinitions.NoData,
        };
        var points = trend.Points.Select(p => new DashboardTrendPoint(p.PeriodStart, p.PeriodEnd, p.Value, p.Value is null ? p.ReasonCode : null)).ToList();
        var asOf = last?.ComputedAt ?? trend.AsOf;
        var zone = siteId is { } z && (await store.SitesAsync(ct)).TryGetValue(z, out var site) ? site.TimeZone : null;
        return new DashboardTileView(tileId, Run6ReportingValues.TileKpi, d.Code, d.Name, position, settings, last?.Value, d.Unit, asOf, AsOfText(asOf, zone), false,
            last?.Rag, last?.RagText, reason, notice, false, $"/reports/kpi/{d.Code}/trend", last?.VersionNo, points, trend.ScopeLabel, defLink);
    }

    internal async Task<DashboardTileView?> ListTileAsync(string code, Guid? tileId, int position, JsonObject settings, bool omitUnreadable, CancellationToken ct)
    {
        var def = DashboardDefinitions.List(code);
        if (def is null) return null;
        if (!await gate.HasAsync(def.Area, def.Verb, ct))
        {
            return omitUnreadable ? null
                : new DashboardTileView(tileId, Run6ReportingValues.TileList, code, def.Title, position, settings, null, null, null, null, true, null, null,
                    Run6ReportingValues.ReasonRestricted, DashboardDefinitions.NoAccess, true, null, null, null, null, null);
        }

        // a live list: a link to the screen that lists it (D11: no cached operational list, no as-of)
        return new DashboardTileView(tileId, Run6ReportingValues.TileList, code, def.Title, position, settings, null, null, null, null, true, null, null, DashboardDefinitions.LiveList,
            null, false, def.Link, null, null, null, null);
    }

    private async Task<DashboardTileView> ReportTileAsync(DashboardTile t, JsonObject settings, CancellationToken ct)
    {
        if (t.ReportCode is { } code)
        {
            // R3b E2E fix (K322): a catalog report tile is titled with the report's title, never its code
            var title = ReportCatalog.All.FirstOrDefault(d => d.Code == code)?.Title ?? code;
            return new DashboardTileView(t.Id, Run6ReportingValues.TileReport, code, title, t.Position, settings, null, null, null, null, true, null, null, null, null, false,
                $"/reports/catalog/{code}", null, null, null, null);
        }

        var id = t.SavedReportId!.Value;
        var report = await db.Set<SavedReport>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        DashboardTileView Notice(string text) =>
            new(t.Id, Run6ReportingValues.TileReport, id.ToString(), text, t.Position, settings, null, null, null, null, false, null, null, Run6ReportingValues.ReasonRestricted, text,
                true, null, null, null, null, null);
        if (report is null) return Notice(DashboardDefinitions.ReportHidden);
        if (report.RetiredAt is not null) return Notice(DashboardDefinitions.ReportRetired);
        if (report.OwnerUserId != gate.ActorId)
        {
            var roles = (await MyRolesAsync(ct)).Select(r => r.Id).ToList();
            var shared = await db.Set<ReportShare>().AsNoTracking().AnyAsync(s => s.SavedReportId == id && s.RemovedAt == null && s.RoleId != null && roles.Contains(s.RoleId.Value), ct);
            if (!shared) return Notice(DashboardDefinitions.ReportHidden);
            // Run 7 CO-R7-7 (S2): a share recipient sees the report's name only when they may run its dataset (the gate the saved-report run
            // uses, with the dataset's every-site rule); otherwise the same notice, never the name (a name can itself disclose)
            if (ReportDatasets.Find(report.DatasetCode) is not { } ds) return Notice(DashboardDefinitions.ReportHidden);
            try
            {
                var scope = await gate.ScopeAsync(ds.Sources, null, ct);
                if (ds.AllSites && !scope.AllSitesVisible) return Notice(DashboardDefinitions.ReportHidden);
            }
            catch (DomainException e) when (e.Status == 403)
            {
                return Notice(DashboardDefinitions.ReportHidden);
            }
        }

        return new DashboardTileView(t.Id, Run6ReportingValues.TileReport, id.ToString(), report.Name, t.Position, settings, null, null, null, null, true, null, null, null, null, false,
            $"/reports/saved/{id}", null, null, null, null);
    }

    // ------------------------------------------------------------------------------------------------ tile validation (the SAVER's access)

    private sealed record TileSpec(string Kind, Guid? KpiId, Guid? SavedReportId, string? ReportCode, string? ListCode, string? NoteText, string Options, string Summary);

    private async Task<List<TileSpec>> ValidateTilesAsync(IReadOnlyList<DashboardTileBody> tiles, CancellationToken ct)
    {
        var max = await rules.IntAsync(ReportingDashRules.DashboardSet, ReportingDashRules.MaxTiles, ct);
        if (tiles.Count > max)
        {
            throw new CodedException(422, ReportingDashErrors.DashboardTileLimit,
                $"A dashboard holds at most {max.ToString(CultureInfo.InvariantCulture)} tiles ({tiles.Count.ToString(CultureInfo.InvariantCulture)} of {max.ToString(CultureInfo.InvariantCulture)}).",
                new Dictionary<string, object?> { ["maxTiles"] = max, ["tiles"] = tiles.Count });
        }

        var specs = new List<TileSpec>();
        var sites = await store.SitesAsync(ct);
        for (var i = 0; i < tiles.Count; i++)
        {
            var b = tiles[i];
            var field = $"tiles[{i.ToString(CultureInfo.InvariantCulture)}]";
            var kind = b.Kind?.Trim().ToLowerInvariant();
            var reference = b.Ref?.Trim();
            var options = b.Settings ?? [];
            var optionsText = options.ToJsonString();
            if (System.Text.Encoding.UTF8.GetByteCount(optionsText) > Run6ReportingValues.TileOptionsMaxBytes) throw TileInvalid(field, "The tile settings are too large.");
            if (SiteOf(options) is { } site && !sites.ContainsKey(site)) throw new NotFoundException("Site");
            if (string.IsNullOrEmpty(reference)) throw TileInvalid(field, "Name what the tile shows.");
            switch (kind)
            {
                case Run6ReportingValues.TileKpi:
                    var d = (await KpisAsync(ct)).GetValueOrDefault(reference) ?? throw TileInvalid(field, $"There is no KPI {reference}.");
                    var f = KpiComputeRegistry.Find(d.ComputeKey) ?? throw TileInvalid(field, $"There is no KPI {reference}.");
                    var scope = await gate.ScopeAsync(f.Sources, null, ct); // the saver may see the KPI (403 report_source_forbidden otherwise)
                    if (SiteOf(options) is { } s && !scope.Covers(s)) throw new NotFoundException("Site");
                    specs.Add(new TileSpec(kind, d.Id, null, null, null, null, optionsText, "kpi:" + d.Code));
                    break;
                case Run6ReportingValues.TileList:
                    var list = DashboardDefinitions.List(reference) ?? throw TileInvalid(field, $"There is no list {reference}.");
                    if (!await gate.HasAsync(list.Area, list.Verb, ct)) throw new ForbiddenException($"This list needs {list.Area}.{list.Verb}.");
                    specs.Add(new TileSpec(kind, null, null, null, list.Code, null, optionsText, "list:" + list.Code));
                    break;
                case Run6ReportingValues.TileReport:
                    if (Guid.TryParse(reference, out var savedId))
                    {
                        if (!await db.Set<SavedReport>().AsNoTracking().AnyAsync(r => r.Id == savedId && r.RetiredAt == null, ct)) throw new NotFoundException("Saved report");
                        specs.Add(new TileSpec(kind, null, savedId, null, null, null, optionsText, "report:" + savedId));
                    }
                    else
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(reference, "^RW-[A-Z]{2}-[0-9]{2}$")) throw TileInvalid(field, $"There is no report {reference}.");
                        specs.Add(new TileSpec(kind, null, null, reference, null, null, optionsText, "report:" + reference));
                    }

                    break;
                case Run6ReportingValues.TileNote:
                    if (reference.Length > NoteMax) throw TileInvalid(field, $"Keep a note to {NoteMax.ToString(CultureInfo.InvariantCulture)} characters.");
                    specs.Add(new TileSpec(kind, null, null, null, null, reference, optionsText, "note"));
                    break;
                default:
                    throw TileInvalid(field, "Choose kpi, report, list or note.");
            }
        }

        return specs;
    }

    private void AddTiles(Guid dashboardId, IReadOnlyList<TileSpec> tiles)
    {
        for (var i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            db.Add(new DashboardTile
            {
                OrgId = OrgId, Id = Ids.New(), DashboardId = dashboardId, TileKind = t.Kind, KpiDefinitionId = t.KpiId, SavedReportId = t.SavedReportId, ReportCode = t.ReportCode,
                ListCode = t.ListCode, NoteText = t.NoteText, Options = t.Options, Position = i, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
            });
        }
    }

    private static CodedException TileInvalid(string field, string message) =>
        new(422, ReportingDashErrors.DashboardTileInvalid, message, KpiLibraryService.Errors(field, message));

    // ------------------------------------------------------------------------------------------------ helpers

    private Guid OrgId => db.ScopeOrgId ?? throw new TenantContextRequiredException();

    private async Task<Dictionary<string, KpiDefinition>> KpisAsync(CancellationToken ct) =>
        _kpis ??= (await store.DefinitionsAsync(ct)).ToDictionary(d => d.Code, StringComparer.Ordinal);

    private async Task<Dictionary<Guid, KpiDefinition>> KpisByIdAsync(CancellationToken ct) => (await KpisAsync(ct)).Values.ToDictionary(d => d.Id);

    internal async Task<KpiDefinition?> KpiAsync(string code, CancellationToken ct) => (await KpisAsync(ct)).GetValueOrDefault(code);

    private Task<List<DashboardTile>> LiveTilesAsync(Guid dashboardId, bool track, CancellationToken ct)
    {
        var q = db.Set<DashboardTile>().Where(t => t.DashboardId == dashboardId && t.RemovedAt == null).OrderBy(t => t.Position);
        return (track ? q : q.AsNoTracking()).ToListAsync(ct);
    }

    private string Summary(DashboardTile t) => t.TileKind switch
    {
        Run6ReportingValues.TileKpi => "kpi:" + (_kpis?.Values.FirstOrDefault(k => k.Id == t.KpiDefinitionId)?.Code ?? t.KpiDefinitionId.ToString()),
        Run6ReportingValues.TileList => "list:" + t.ListCode,
        Run6ReportingValues.TileReport => "report:" + (t.ReportCode ?? t.SavedReportId.ToString()),
        _ => "note",
    };

    private async Task EnsureNameFreeAsync(Guid? owner, string name, Guid? except, CancellationToken ct)
    {
        var key = name.ToLowerInvariant();
        if (await db.Set<Dashboard>().AsNoTracking().AnyAsync(d => d.OwnerUserId == owner && d.State == Run6ReportingValues.StateActive && d.Id != except
                                                                   && d.Name.ToLower() == key, ct))
            throw NameTaken();
    }

    private static CodedException NameTaken() =>
        new(409, ReportingDashErrors.DashboardNameTaken, "A dashboard with this name exists; choose another name.", KpiLibraryService.Errors("name", "Choose another name."));

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } pg)
        {
            if (pg.ConstraintName == Run6ReportingValues.DashboardOwnerNameUnique) throw NameTaken();
            throw new ConflictException("Someone changed this dashboard at the same moment. Reload and try again.");
        }
    }

    private static (string Name, string? Description) Clean(string? name, string? description)
    {
        var n = KpiLibraryService.Clean(name);
        if (n is null || n.Length > NameMax) throw new ValidationException("name", $"Enter a name of 1 to {NameMax.ToString(CultureInfo.InvariantCulture)} characters.");
        var d = KpiLibraryService.Clean(description);
        if (d is { Length: > DescriptionMax }) throw new ValidationException("description", $"Keep the description to {DescriptionMax.ToString(CultureInfo.InvariantCulture)} characters.");
        return (n, d);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static string Layout(JsonObject? layout)
    {
        var text = (layout ?? []).ToJsonString();
        if (System.Text.Encoding.UTF8.GetByteCount(text) > Run6ReportingValues.DashboardLayoutMaxBytes) throw new ValidationException("layout", "The layout is too large.");
        return text;
    }

    private static JsonObject Json(string text) => JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject ?? [];

    private static Guid? SiteOf(JsonObject settings) =>
        (settings["siteId"] ?? settings["site_id"] ?? settings["site"]) is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g : null;

    internal static string? AsOfText(DateTimeOffset? asOf, string? zone)
    {
        if (asOf is not { } at) return null;
        if (zone is null) return $"As of {at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} (UTC)";
        var tz = SiteDateMath.ResolveZone(zone);
        return $"As of {TimeZoneInfo.ConvertTime(at, tz).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} ({zone})";
    }

    private ReportShare Share(Guid dashboardId, string kind, Guid? role, Guid? site, DateTimeOffset now) => new()
    {
        OrgId = OrgId, Id = Ids.New(), DashboardId = dashboardId, ShareKind = kind, RoleId = role, SiteId = site, SharedBy = gate.ActorId, SharedAt = now,
        CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
    };

    private async Task<Dictionary<Guid, string>> RoleNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Set<Role>().AsNoTracking().Where(r => list.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
    }

    private static string? Link(Dashboard d) => d.Kind == Run6ReportingValues.DashboardOperationsLeader ? DashboardDefinitions.OpsLink : $"/reports/dashboards/{d.Id}";

    private async Task<DashboardView> ViewAsync(Dashboard d, List<DashboardTileView> tiles, bool home, CancellationToken ct)
    {
        var me = gate.ActorId;
        var names = await store.NamesAsync([d.OwnerUserId], ct);
        var roleNames = await RoleNamesAsync([d.RoleId], ct);
        var lines = await db.Set<ReportShare>().AsNoTracking().Where(s => s.DashboardId == d.Id && s.RemovedAt == null).ToListAsync(ct);
        var shareRoles = await RoleNamesAsync(lines.Select(l => l.RoleId), ct);
        var audience = new DashboardAudienceView([.. lines.Where(l => l.RoleId is not null).Select(l => new DashboardRoleRef(l.RoleId!.Value, shareRoles.GetValueOrDefault(l.RoleId!.Value)))],
            [.. lines.Where(l => l.SiteId is not null).Select(l => l.SiteId!.Value)]);
        var active = d.State == Run6ReportingValues.StateActive;
        var create = await gate.HasAsync(Areas.Reports, Actions.Create, ct);
        var administer = await gate.HasAsync(Areas.Reports, Actions.Administer, ct);
        var own = d.OwnerUserId == me;
        var actions = new DashboardActionsView(
            active && (d.Kind == Run6ReportingValues.DashboardRoleDefault ? administer : d.Kind != Run6ReportingValues.DashboardOperationsLeader && own && create),
            active && create && d.Kind != Run6ReportingValues.DashboardOperationsLeader,
            active && create && own && d.Kind == Run6ReportingValues.DashboardCustom,
            active && own && d.Kind is Run6ReportingValues.DashboardCustom or Run6ReportingValues.DashboardPersonalCopy);
        return new DashboardView(d.Id, d.Kind, d.Name, d.Description, d.OwnerUserId, d.OwnerUserId is { } o ? names.GetValueOrDefault(o) : null, d.RoleId,
            d.RoleId is { } rid ? roleNames.GetValueOrDefault(rid) : null, d.CopiedFromId, d.Visibility, d.State, d.RetiredAt, d.RetiredReason, d.RowVersion, Json(d.Layout), tiles,
            audience, actions, home, Link(d));
    }
}

/// <summary>
/// Run 6 R3a (RPT-19-AC1, RPT-20; contract 0): one role dashboard per baseline role holding reports.view and the operations-leader page,
/// seeded from <see cref="DashboardDefinitions"/> for a new organization (provisioning runs the upgrade steps) and by the release upgrade
/// for an existing one (TenantBaselineUpgrades). Idempotent: a role that already has an active role default, or an organization that already
/// has its operations page, is left as it is (an administrator's edits are kept). Each seeded dashboard writes reporting.dashboard.saved
/// (kind seeded) as the system actor. Runs after <see cref="ReportingBaseline"/> (the KPI definitions the tiles name).
/// </summary>
public sealed class DashboardBaseline(AppDbContext db, IAuditWriter audit) : ITenantUpgradeStep
{
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var kpis = await db.Set<KpiDefinition>().AsNoTracking().Where(d => d.RetiredAt == null).ToDictionaryAsync(d => d.Code, StringComparer.Ordinal, ct);
        if (kpis.Count == 0) return; // the KPI baseline runs first; nothing to point a tile at yet
        var roles = await db.Set<Role>().AsNoTracking().Where(r => r.Baseline && r.Status == "active").OrderBy(r => r.Name).ToListAsync(ct);
        var existing = await db.Set<Dashboard>().AsNoTracking().Where(d => d.State == Run6ReportingValues.StateActive
                                                                           && (d.Kind == Run6ReportingValues.DashboardRoleDefault || d.Kind == Run6ReportingValues.DashboardOperationsLeader))
            .Select(d => new { d.Kind, d.RoleId }).ToListAsync(ct);
        var seeded = new List<(Dashboard D, List<string> Tiles)>();
        foreach (var role in roles)
        {
            if (!DashboardDefinitions.RoleDefaults.TryGetValue(role.Name, out var tiles) || existing.Any(e => e.RoleId == role.Id)) continue;
            seeded.Add(Seed(orgId, Run6ReportingValues.DashboardRoleDefault, role.Id, role.Name, tiles, kpis));
        }

        if (existing.All(e => e.Kind != Run6ReportingValues.DashboardOperationsLeader))
            seeded.Add(Seed(orgId, Run6ReportingValues.DashboardOperationsLeader, null, DashboardDefinitions.OpsName, DashboardDefinitions.OpsLeader, kpis));
        if (seeded.Count == 0) return;
        await db.SaveChangesAsync(ct);
        foreach (var (d, tiles) in seeded)
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.DashboardSaved, ReportingEntityTypes.Dashboard, d.Id, null,
                new { kind = "seeded", dashboard_kind = d.Kind, role_id = d.RoleId, name = d.Name, tiles }, "Shipped default dashboard (release baseline)"), ct);
        }
    }

    private (Dashboard, List<string>) Seed(Guid orgId, string kind, Guid? roleId, string name, IReadOnlyList<DashboardTileSeed> tiles, Dictionary<string, KpiDefinition> kpis)
    {
        var d = new Dashboard
        {
            OrgId = orgId, Id = Ids.New(), Kind = kind, RoleId = roleId, Name = name, Visibility = Run6ReportingValues.VisibilityShared, CreatedBy = SystemActor.Id,
            UpdatedBy = SystemActor.Id,
        };
        db.Add(d);
        var position = 0;
        var summary = new List<string>();
        foreach (var t in tiles)
        {
            var tile = new DashboardTile
            {
                OrgId = orgId, Id = Ids.New(), DashboardId = d.Id, TileKind = t.Kind, Position = position, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            };
            if (t.Kind == Run6ReportingValues.TileKpi)
            {
                // a deferred KPI ("Definition only, not yet computed") is not seeded on a shipped page
                if (!kpis.TryGetValue(t.Ref, out var def) || KpiComputeRegistry.Deferred.Contains(t.Ref)) continue;
                tile.KpiDefinitionId = def.Id;
            }
            else
            {
                tile.ListCode = t.Ref;
            }

            db.Add(tile);
            summary.Add(t.Kind + ":" + t.Ref);
            position++;
        }

        return (d, summary);
    }
}
