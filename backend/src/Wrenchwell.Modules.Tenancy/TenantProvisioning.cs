using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Access.Contracts.Actions;
using A = Wrenchwell.Modules.Access.Contracts.Areas;

namespace Wrenchwell.Modules.Tenancy;

/// <summary>Per-organization baseline (PLT-09, PLT-16 baseline roles). Runs as ww_app inside the organization's scope.</summary>
public sealed class TenantProvisioning(AppDbContext db, IAuditWriter audit, RuleLookup rules, IClock clock, IConfigBaseline configBaseline,
    IEnumerable<ITenantBaselineStep> moduleSteps, IEnumerable<ITenantUpgradeStep> upgradeSteps) : ITenantProvisioning
{
    // Baseline role definitions: area -> actions. Custom roles are data created by administrators.
    private static readonly string[] OpsAreas = [A.Locations, A.Assets, A.AssetClasses, A.Transfers, A.Imports, A.Labels, A.Documents, A.Meters, A.DataQuality];

    internal static readonly Dictionary<string, (string Description, (string Area, string[] Actions)[] Grants)> Definitions = new()
    {
        // Run 12 R1c (S22, F537, RS): the template-only permissions (pack_records.approve; the permits and retention areas) are left out of every
        // baseline role, the Administrator included: a person gets them through a role template instance or a custom role only
        [BaselineRoles.Administrator] = ("Administer the organization", [.. AllAreas().Select(a => (a, AreaActions.Of(a).Where(v => !TemplateOnlyPermissions.Contains(a, v)).ToArray()))]),
        [BaselineRoles.Planner] = ("Plan and schedule work; manage locations, assets and imports",
            [.. OpsAreas.Select(a => (a, new[] { View, Create, Edit, Export })), (A.Sites, [View]), (A.Users, [View]), (A.Teams, [View]), (A.Qualifications, [View]),
             (A.Custody, [View, Create, Edit]),
             // Run 3 R1a, Functional Spec Work Orders v1 section 8 (binding over the contract summary: close, correct and view_costs; no import)
             (A.WorkOrders, [View, Create, Edit, Close, Export, Assign, Correct, ViewCosts]), (A.Requests, [View, Create, Edit, Triage]),
             (A.Checklists, [View, Create, Edit]), (A.Comments, [View, Create, Edit, ViewInternal]),
             // Run 4 R1a (change set section 8, amendment A1, fork K5): no approve, suspend, freeze, export or administer; no automation
             (A.Scheduling, [View, Create, Edit, Move, Availability, Generate]), (A.Projects, [View, Create, Edit]), (A.Clocks, [View]),
             // Run 5 R1 (Addendum D23, change set section 7): parts and stock are seen; reservations go through work_orders.edit
             (A.Inventory, [View]),
             // Run 6 R1 (Addendum D2, RPT-05): reports view and create (catalog, saved reports); no export, no drafting or approval
             (A.Reports, [View, Create]),
             (A.PackRecords, [View])]), // Run 9 R2 (K525): pack records are read; creating, signing and administering stay with the Administrator
        [BaselineRoles.Supervisor] = ("Approve and delegate",
            [.. OpsAreas.Select(a => (a, new[] { View })), (A.Assets, [View, Edit]), (A.Transfers, [View, Create, Approve]), (A.Sites, [View]), (A.Users, [View]), (A.Teams, [View]), (A.Qualifications, [View]),
             (A.Custody, [View, Create, Edit, Administer]),
             (A.WorkOrders, [View, Create, Edit, Approve, Sign, Close, Export, Assign, Pick, Execute, Verify, VerifyRemote, Reopen, Correct, ViewCosts, Override]),
             (A.Healthcare, [View, Create, Edit]), // Run 13b R2 (spec R2 7): the manager opens and edits impairments; sign and verify_remote by named roles only
             // Run 3 R2a, Functional Spec Requests v1 section 13: Supervisor/Approver administers requests (intake links, reviewers) and is reviewer-eligible
             (A.Requests, [View, Create, Edit, Triage, Spam, Administer, Export]), (A.Checklists, [View, Create, Edit, Approve, Execute]), // R7a F124: requests.export; Run 4 R5 (K81): checklists.execute
             // Run 3 R5b F83, Functional Spec Comments v1 section 11: Supervisor/Approver administers comments (hide, unhide, visibility, revisions)
             (A.Comments, [View, Create, Edit, ViewInternal, Administer]),
             // Run 4 R1a (K5): Planner's scheduling verbs plus approve, suspend, freeze and export (A1); projects administer; no scheduling.administer (Q1, RS), no automation
             (A.Scheduling, [View, Create, Edit, Move, Availability, Generate, Approve, Suspend, Freeze, Export]), (A.Projects, [View, Create, Edit, Administer]), (A.Clocks, [View]),
             // Run 5 R1 (D23, A2, Gate 3 Q2): count variance approval (count, by a non-counter), negative-stock override, calibration approval (edit, by a non-performer); requisition approval
             (A.Inventory, [View, Edit, Count, Override]), (A.Purchasing, [View, Approve]),
             // Run 6 R1 (Addendum D2, RPT-05): reports view, create and export; drafting and approval of KPI definitions stay with the Administrator
             (A.Reports, [View, Create, Export]),
             // Run 9 R1 (D38, PEN-06): calculations view and create (store a run); parameter sets and approval stay with the Administrator
             (A.Calculations, [View, Create]),
             // Run 9 R1b (PEN-10): reviews view, create (a task) and approve (claim, complete, ask for an extension); templates, cancel and decisions stay with the Administrator
             (A.Reviews, [View, Create, Approve]),
             (A.PackRecords, [View])]), // Run 9 R2 (K525): view only
        // custody create for a technician is the plain grant; checking out to someone else needs custody edit as well (the service's rule)
        [BaselineRoles.Technician] = ("Inspect, report and complete work",
            [(A.Locations, [View]), (A.Assets, [View, Create]), (A.Documents, [View]), (A.Meters, [View, Create]), (A.Labels, [View]), (A.Transfers, [View]), (A.Sites, [View]),
             (A.Custody, [View, Create]),
             // spec 8: "edit own draft" is the creator rule of the work order service (submit, cancel own draft), not a grant
             (A.WorkOrders, [View, Create, Sign, Pick, Execute]), (A.Requests, [View, Create]), (A.Checklists, [View, Execute]), (A.Comments, [View, Create, Edit, ViewInternal]), // Run 4 R5 (K81): checklists.execute
             (A.Scheduling, [View]), // Run 4 R1a (K5): own orders in My day (the service narrows to own orders)
             (A.Inventory, [View]), // Run 5 R1 (D23): issue and return only through the work order parts panel (work_orders.execute)
             (A.Reports, [View]), // Run 6 R1 (D2, A11): reports.view alone = the role dashboard and Home only
             (A.Calculations, [View, Create]), // Run 9 R1 (D38, PEN-06): a technician stores a run (a calculated step or a reading)
             (A.Refrigerant, [View, Create]), // Run 14 R1 (RR27, RS-8)
             (A.Healthcare, [View, Create])]), // Run 13b R2 (spec R2 7): a technician opens an impairment, records a response, a restoration and fire watch entries; Run 14 R1 (RR27, RS-8): the technician baseline posts refrigerant transactions and tests (deviation from Fleet, stated in RR27)
        [BaselineRoles.Auditor] = ("View and export; no changes",
            // Run 8 (D14, DS1): the Auditor has NO devices grant by default (device security is Administrator only)
            [.. AllAreas().Where(a => a != A.Devices).Select(a => (a, new[] { View })), (A.Audit, [View, Export]), (A.Records, [View, Export]), (A.Assets, [View, Export]), (A.Locations, [View, Export]),
             (A.WorkOrders, [View, Export, ViewCosts]), (A.Comments, [View, ViewInternal]), (A.Requests, [View, Export]), // R7a F124: requests.export
             (A.Scheduling, [View, Export]), // Run 4 R1a (K5, A1): view on the four new areas through AllAreas, plus scheduling.export
             (A.Inventory, [View, Export]), (A.Purchasing, [View, Export]), // Run 5 R1 (D23, RS9): view through AllAreas plus the two export verbs
             (A.Reports, [View, Export])]), // Run 6 R1 (D2): view through AllAreas plus reports.export
        // PEN-31 / R-15: the Operator submits requests and reads requester-visible comments; no work_orders access, no execute, no costs
        [BaselineRoles.OperatorDriver] = ("Inspect and report; badge sign-in (exempt from MFA by design, PLT-53)",
            [(A.Assets, [View]), (A.Meters, [View, Create]), (A.Requests, [View, Create]), (A.Comments, [View]),
             (A.Checklists, [Execute])]), // Run 4 R5 (K81, Q4 RS): submit pre-use checks only (least privilege)
        // Run 5 R1 (D23, A7): inventory all but administer and override; purchasing view, create, edit, order and receive (approval stays with the Supervisor)
        [BaselineRoles.Storeroom] = ("Manage parts, storerooms, stock and purchasing",
            [(A.Assets, [View]), (A.Locations, [View]), (A.WorkOrders, [View]), (A.Sites, [View]), // sites.view: the user's own sites in /me (storeroom site choice; K203)
             (A.Inventory, [View, Create, Edit, Receive, Issue, Adjust, Transfer, Count, Import, Export]),
             // Run 6 R1 (D2, A11): reports.view alone = the role dashboard and Home only
             (A.Purchasing, [View, Create, Edit, Order, Receive]), (A.Reports, [View])]),
        [BaselineRoles.Requester] = ("Submit and track requests", [(A.Assets, [View]), (A.Locations, [View]), (A.Requests, [View, Create]), (A.Comments, [View, Create])]),
    };

    private static IEnumerable<string> AllAreas() =>
        [A.Organization, A.Sites, A.Locations, A.Assets, A.AssetClasses, A.Transfers, A.Imports, A.Labels, A.Documents, A.Meters, A.Users, A.Roles, A.Teams,
         A.Qualifications, A.Delegations, A.ServiceAccounts, A.Audit, A.Records, A.Configuration, A.Notifications, A.DataQuality, A.Custody,
         A.Requests, A.WorkOrders, A.Checklists, A.Comments, A.Scheduling, A.Clocks, A.Automation, A.Projects, A.Inventory, A.Purchasing, A.Reports,
         A.Devices, A.Calculations, A.Reviews, A.PackRecords, A.Fleet, A.Refrigerant, A.Healthcare,
         A.Food]; // Run 15 R7 (F1698, spec 7): food for the Administrator (view, create, reclassify) and the Auditor (view). Run 13b R2 (RC4): healthcare for the Administrator (all verbs) and the Auditor (view). Run 14 R1 (RR27): refrigerant for the Administrator (all verbs but the template-only sign and accept_history) and the Auditor (view). Run 13 R1 (FL34, F1211): fleet for the Administrator (all verbs) and the Auditor (view). Run 8 (D14): through AllAreas only the Administrator gets devices (the Auditor's selection excludes it, DS1)

    /// <summary>
    /// Areas added to the baseline definitions after organizations already existed (Run 2 F16). <see cref="EnsureBaselineUpgradesAsync"/>
    /// gives an existing baseline role the area's grants from <see cref="Definitions"/> when it never held any grant in the area.
    /// Spec Custody v1 section 4.7: ADM all, PLN view/create/edit, SUP view/create/edit/administer, TEC view/create, AUD view,
    /// DRV none (Operator and Driver, Storeroom and Requester have no custody grant).
    /// Run 3 R1a (WOM-41-AC4): requests, work_orders, checklists and comments (Functional Spec Work Orders v1 section 8).
    /// Run 5 R1 (D23, O6): inventory and purchasing for every baseline role that holds them in <see cref="Definitions"/>.
    /// Run 6 R1 (D2, RPT-05, O6): reports for every baseline role that holds it in <see cref="Definitions"/>.
    /// </summary>
    /// Run 8 (D14, DS1, O10): devices for the Administrator of every existing organization (the only baseline role holding it in Definitions).
    internal static readonly string[] UpgradeAreas =
        [A.Custody, A.Requests, A.WorkOrders, A.Checklists, A.Comments, A.Scheduling, A.Clocks, A.Automation, A.Projects, A.Inventory, A.Purchasing, A.Reports, A.Devices, A.Calculations, A.Reviews, A.PackRecords, A.Fleet, A.Refrigerant, A.Healthcare, A.Food]; // Run 15 R7 (F1698): food (Administrator, Auditor). Run 13b R2 (RC4): healthcare (Administrator, Auditor, Supervisor, Technician). Run 14 R1 (RR27): refrigerant (Administrator, Auditor, Technician). Run 13 R1 (FLT-57 AC6): fleet. Run 9 R1 (D38): calculations; R1b (PEN-10): reviews; R2 (K525): pack_records

    /// <summary>
    /// Single verbs added to an area a baseline role already held (UpgradeAreas only backfills areas never held). Each is added to an
    /// existing baseline role that never held that permission (live or ended: a grant an administrator removed is not given back).
    /// Run 3 R7a F124 (Requests spec 13, WRQ-12 AC4): requests.export for Administrator, Supervisor/Approver and Read-only/Auditor.
    /// </summary>
    internal static readonly (string Role, string Area, string Action)[] UpgradeVerbs =
    [
        (BaselineRoles.Administrator, A.Requests, Export), (BaselineRoles.Supervisor, A.Requests, Export), (BaselineRoles.Auditor, A.Requests, Export),
        // Run 4 R5 (K81, K89): checklists.execute for the roles that already held checklists (the Operator, who never did, through UpgradeAreas)
        (BaselineRoles.Administrator, A.Checklists, Execute), (BaselineRoles.Supervisor, A.Checklists, Execute), (BaselineRoles.Technician, A.Checklists, Execute),
        // Run 5 R1 (K203): the Storeroom role sees its own sites (sites.view), which the storeroom and stock screens choose from
        (BaselineRoles.Storeroom, A.Sites, View),
        // Run 14 R7 (REF-73-AC4, F1465): refrigerant.correct for the Administrator that already held refrigerant (a new organization gets it through
        // AllAreas; decide_start and approve_migration are template-only, the Technician keeps view and create only)
        (BaselineRoles.Administrator, A.Refrigerant, Correct),
    ];

    public async Task EnsureTenantBaselineAsync(string licenseeDisplayName, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (!await db.Set<AuditChainHead>().AnyAsync(ct))
        {
            db.Add(new AuditChainHead { OrgId = orgId, LastSeq = 0, LastHash = new byte[32] });
            await db.SaveChangesAsync(ct);
        }

        // Reserved system actor as a user row (decision D22): grantor of baseline role permissions, which reference
        // app_user. Deactivated from the start and without a credential, so it can never sign in.
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == SystemActor.Id, ct))
        {
            db.Add(new AppUser
            {
                OrgId = orgId, Id = SystemActor.Id, FullName = SystemActor.Name, Email = "system@wrenchwell.invalid", Status = "deactivated",
                DeactivatedAt = clock.UtcNow, DeactivatedBy = SystemActor.Id, DeactivationReason = "Reserved system actor; cannot sign in",
            });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Set<TenantConfiguration>().AnyAsync(ct))
        {
            var cfg = new TenantConfiguration
            {
                OrgId = orgId,
                Id = Ids.New(),
                LicenseeDisplayName = licenseeDisplayName,
                PasswordMinLength = (short)await rules.IntAsync(RuleSets.Security, "password.min_length", ct),
                PasswordHistoryDepth = (short)await rules.IntAsync(RuleSets.Security, "password.history_depth", ct),
                LockoutThreshold = (short)await rules.IntAsync(RuleSets.Security, "lockout.threshold", ct),
                LockoutMinutes = await rules.IntAsync(RuleSets.Security, "lockout.base_minutes", ct),
                SessionIdleMinutes = await rules.IntAsync(RuleSets.Security, "session.idle_minutes", ct),
                SessionAbsoluteMinutes = await rules.IntAsync(RuleSets.Security, "session.absolute_hours", ct) * 60,
            };
            var aging = await rules.IntAsync(RuleSets.Security, "password.max_age_days", ct);
            cfg.PasswordAgingDays = aging > 0 ? aging : null;
            db.Add(cfg);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("configuration.created", "tenant_configuration", cfg.Id, null,
                new { cfg.LicenseeDisplayName, cfg.PasswordMinLength, cfg.LockoutThreshold, cfg.SessionIdleMinutes }), ct);
        }

        if (!await db.Set<SiteScope>().AnyAsync(s => s.AppliesToAll, ct))
        {
            db.Add(new SiteScope { OrgId = orgId, Id = Ids.New(), AppliesToAll = true });
            await db.SaveChangesAsync(ct);
        }

        var permissions = await db.Set<Permission>().ToDictionaryAsync(p => $"{p.Area}.{p.Action}", p => p.Id, ct);
        var existing = await db.Set<Role>().Where(r => r.Baseline).Select(r => r.Name).ToListAsync(ct);
        foreach (var (name, def) in Definitions)
        {
            if (existing.Contains(name)) continue;
            var role = new Role { OrgId = orgId, Id = Ids.New(), Name = name, Description = def.Description, Baseline = true };
            db.Add(role);
            foreach (var key in def.Grants.SelectMany(g => g.Actions.Select(a => $"{g.Area}.{a}")).Distinct())
            {
                db.Add(new RolePermission
                {
                    OrgId = orgId, Id = Ids.New(), RoleId = role.Id, PermissionId = permissions[key],
                    EffectiveFrom = clock.UtcNow, GrantedBy = SystemActor.Id,
                });
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("role.created", "role", role.Id, null, new { role.Name, baseline = true }), ct);
        }

        // R3 (PLT-36): configuration lists and numbering sequences, from the Config module's baseline data
        await configBaseline.EnsureAsync(ct);
        foreach (var step in moduleSteps) await step.EnsureAsync(ct); // R4: module baselines (site node type, default criticality scale)
        await EnsureBaselineUpgradesAsync(ct); // F16: a no-op for a new organization (the roles above already hold the grants)
    }

    public async Task<int> EnsureBaselineUpgradesAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var catalog = await db.Set<Permission>().Select(p => new { p.Id, p.Area, p.Action }).ToListAsync(ct);
        var idOf = catalog.ToDictionary(p => $"{p.Area}.{p.Action}", p => p.Id);
        var keyOf = catalog.ToDictionary(p => p.Id, p => $"{p.Area}.{p.Action}");
        var areaOf = catalog.ToDictionary(p => p.Id, p => p.Area);
        var roles = await db.Set<Role>().Where(r => r.Baseline && r.Status == "active").OrderBy(r => r.Name).ToListAsync(ct);
        var added = 0;
        foreach (var role in roles)
        {
            if (!Definitions.TryGetValue(role.Name, out var def)) continue;
            var rows = await db.Set<RolePermission>().Where(rp => rp.RoleId == role.Id).Select(rp => new { rp.PermissionId, rp.EffectiveTo }).ToListAsync(ct);
            var everHeldAreas = rows.Select(r => areaOf.GetValueOrDefault(r.PermissionId)).ToHashSet(); // live or ended
            var everHeld = rows.Select(r => r.PermissionId).ToHashSet();
            var keys = def.Grants.Where(g => UpgradeAreas.Contains(g.Area) && !everHeldAreas.Contains(g.Area))
                .SelectMany(g => g.Actions.Select(a => $"{g.Area}.{a}"))
                .Concat(UpgradeVerbs.Where(v => v.Role == role.Name).Select(v => $"{v.Area}.{v.Action}").Where(k => idOf.TryGetValue(k, out var pid) && !everHeld.Contains(pid)))
                .Distinct().Where(idOf.ContainsKey).ToList();
            if (keys.Count == 0) continue;
            var before = rows.Where(r => r.EffectiveTo == null).Select(r => keyOf[r.PermissionId]).Order(StringComparer.Ordinal).ToList();
            var now = clock.UtcNow;
            foreach (var key in keys)
            {
                db.Add(new RolePermission { OrgId = orgId, Id = Ids.New(), RoleId = role.Id, PermissionId = idOf[key], EffectiveFrom = now, GrantedBy = SystemActor.Id });
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("role.updated", "role", role.Id, new { permissions = before },
                new { role.Name, permissions = before.Concat(keys).Order(StringComparer.Ordinal).ToList(), added = keys, baseline = true },
                "Release upgrade: default grants of a permission area added to the baseline roles (custody M028; requests, work orders, checklists, comments M031; scheduling, clocks, automation, projects M046; inventory, purchasing M059)"), ct);
            added += keys.Count;
        }

        // configuration lists added to the baseline since the organization was provisioned (Custody condition); idempotent
        await configBaseline.EnsureAsync(ct);
        // Run 5 R1 (O6): module baselines of later releases (inventory units of measure); each idempotent
        foreach (var step in upgradeSteps) await step.EnsureAsync(ct);
        return added;
    }

    public async Task<Guid> RoleIdAsync(string baselineRoleName, CancellationToken ct = default) =>
        await db.Set<Role>().Where(r => r.Baseline && r.Name == baselineRoleName).Select(r => r.Id).SingleAsync(ct);

    public async Task<Guid> AllSitesScopeIdAsync(CancellationToken ct = default) =>
        await db.Set<SiteScope>().Where(s => s.AppliesToAll).OrderBy(s => s.Id).Select(s => s.Id).FirstAsync(ct);
}

/// <summary>Run 15 R3 (REC-44): the shipped default grants of the baseline roles, from <see cref="TenantProvisioning.Definitions"/> and the upgrade verbs.</summary>
public sealed class BaselineRoleDefaults : IBaselineRoleDefaults
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Grants = Build();

    public IReadOnlyDictionary<string, IReadOnlySet<string>> DefaultGrants() => Grants;

    private static Dictionary<string, IReadOnlySet<string>> Build()
    {
        var all = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var (name, def) in TenantProvisioning.Definitions)
        {
            var keys = new HashSet<string>(def.Grants.SelectMany(g => g.Actions.Select(a => $"{g.Area}.{a}")), StringComparer.Ordinal);
            foreach (var v in TenantProvisioning.UpgradeVerbs.Where(v => v.Role == name)) keys.Add($"{v.Area}.{v.Action}");
            all[name] = keys;
        }

        return all;
    }
}
