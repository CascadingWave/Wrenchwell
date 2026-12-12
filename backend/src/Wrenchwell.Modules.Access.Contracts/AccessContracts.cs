namespace Wrenchwell.Modules.Access.Contracts;

/// <summary>The eight actions of the permission catalog (A11, PLT-16).</summary>
public static class Actions
{
    public const string View = "view";
    public const string Create = "create";
    public const string Edit = "edit";
    public const string Approve = "approve";
    public const string Sign = "sign";
    public const string Close = "close";
    public const string Export = "export";
    public const string Administer = "administer";

    public static readonly string[] All = [View, Create, Edit, Approve, Sign, Close, Export, Administer];

    // Run 3 R1a (Functional Spec Work Orders v1 section 8, change set section 8): verbs of the work areas (M031 widens the
    // platform.permission action CHECK). They exist only in the areas of AreaActions, never in the classic areas.
    public const string Triage = "triage";
    public const string Spam = "spam";
    public const string Assign = "assign";
    public const string Pick = "pick";
    public const string Execute = "execute";
    public const string Verify = "verify";
    public const string VerifyRemote = "verify_remote";
    public const string Reopen = "reopen";
    public const string Correct = "correct";
    public const string ViewCosts = "view_costs";
    public const string Override = "override";
    public const string Import = "import";
    public const string ViewInternal = "view_internal";

    // Run 4 R1a (Addendum D24 + amendment A1, change set section 8; M046 widens the CHECK): verbs of the scheduling and automation areas.
    public const string Suspend = "suspend";
    public const string Move = "move";
    public const string Freeze = "freeze";
    public const string Availability = "availability";
    public const string Generate = "generate";
    public const string Enable = "enable";

    // Run 5 R1 (Addendum D23, change set section 7; M059 widens the CHECK): verbs of the inventory and purchasing areas.
    public const string Receive = "receive";
    // Run 6 CO-R6-7 item 3 (CSE-R5-33, A7): inventory.issue is RESERVED and unenforced by design: no route or service honours it (the
    // part-line routes declare work_orders.execute OR work_orders.edit with RequireAnyPermission); granting it alone gives nothing.
    public const string Issue = "issue"; // reserved (see above)
    public const string Adjust = "adjust";
    public const string Transfer = "transfer";
    public const string Count = "count";
    public const string Order = "order";

    // Run 12 R1 (S22, S31, F506; M117 widens the CHECK): the verbs of the permits and retention areas (permits.templates, retention.acknowledge_floor)
    public const string Templates = "templates";
    public const string AcknowledgeFloor = "acknowledge_floor";

    // Run 14 R1 (RR26, RR27, RC4; M223 widens the CHECK): the verb of the refrigerant area that accepts imported history (template-only)
    public const string AcceptHistory = "accept_history";

    /// <summary>
    /// Run 14 R5 (spec 5, RR27, RC4, F1337; REF-48): the verb word of refrigerant.release_schedule (a person releases an inspection schedule).
    /// M245 widens platform.permission permission_action_check for the word; it is in <see cref="AreaActions"/> (refrigerant), in
    /// system-seed.json (area_actions refrigerant and sensitive_actions) and template-only (<see cref="TemplateOnlyPermissions"/>), so no
    /// baseline role (the Administrator's all-areas grant included) gains it (F1410, F1418).
    /// </summary>
    public const string ReleaseSchedule = "release_schedule";

    /// <summary>
    /// Run 14 R7 (REF-73, RR27, ruling F1465: additive): the verb words of refrigerant.decide_start (decide a corrected start record, REF-36: the
    /// clock governance start_verb admits it on the start correction) and refrigerant.approve_migration (approve a clock migration, REF-35:
    /// the clock governance migration_verb admits it on a version change decision). M251 widens permission_action_check for the two words;
    /// both are template-only (<see cref="TemplateOnlyPermissions"/>), so no baseline role gains them. refrigerant.correct reuses the existing
    /// word <see cref="Correct"/> (no widening).
    /// </summary>
    public const string DecideStart = "decide_start";

    public const string ApproveMigration = "approve_migration";

    /// <summary>Run 15 R5 (F1609, SA23): food.reclassify, the change of a food-contact classification (M274 widens the action CHECK).</summary>
    public const string Reclassify = "reclassify";
}

/// <summary>Permission areas (seeded in platform.permission).</summary>
public static class Areas
{
    public const string Organization = "organization";
    public const string Sites = "sites";
    public const string Locations = "locations";
    public const string Assets = "assets";
    public const string AssetClasses = "asset_classes";
    public const string Transfers = "transfers";
    public const string Imports = "imports";
    public const string Labels = "labels";
    public const string Documents = "documents";
    public const string Meters = "meters";
    public const string Users = "users";
    public const string Roles = "roles";
    public const string Teams = "teams";
    public const string Qualifications = "qualifications";
    public const string Delegations = "delegations";
    public const string ServiceAccounts = "service_accounts";
    public const string Audit = "audit";
    public const string Records = "records";
    public const string Configuration = "configuration";
    public const string Notifications = "notifications";
    public const string DataQuality = "data_quality";

    /// <summary>Custody of portable assets (Run 2 AST-30 / INV-29, Functional Spec Custody v1 section 4.7): view, create, edit, administer.</summary>
    public const string Custody = "custody";

    /// <summary>Work requests (Run 3; Functional Spec Requests): view, create, edit, administer, triage, spam.</summary>
    public const string Requests = "requests";

    /// <summary>Work orders (Run 3 R1a; Functional Spec Work Orders v1 section 8): the eight classic actions plus the work verbs.</summary>
    public const string WorkOrders = "work_orders";

    /// <summary>Checklists and their templates (Run 3; Functional Spec Checklists): view, create, edit, approve, administer.</summary>
    public const string Checklists = "checklists";

    /// <summary>Comments on requests and work orders (Run 3; Functional Spec Comments): view, create, edit, administer, view_internal.</summary>
    public const string Comments = "comments";

    /// <summary>Run 4 (Addendum D24, A1): PM schedules, planning board, availability, freeze, inspections tracker.</summary>
    public const string Scheduling = "scheduling";

    /// <summary>Run 4 (PEN-01, PMS-21): clock templates (clock actions on orders use work_orders verbs).</summary>
    public const string Clocks = "clocks";

    /// <summary>Run 4 (E5, PLT-55..61): workflow automation rules. Administrator only by default (R-A1, RS).</summary>
    public const string Automation = "automation";

    /// <summary>Run 4 (E6, WOM-61..63): projects grouping work orders.</summary>
    public const string Projects = "projects";

    /// <summary>Run 5 (S4, INV-01..33): parts, storerooms, stock ledger, reservations, transfers, counts, calibration (Addendum D23).</summary>
    public const string Inventory = "inventory";

    /// <summary>Run 5 (S4, INV-18..24): vendors, requisitions, purchase orders and receiving (Addendum D23).</summary>
    public const string Purchasing = "purchasing";

    /// <summary>Run 6 (S5, RPT-05): reports, dashboards, KPI definitions, targets and snapshots (Addendum D2; existing verbs only).</summary>
    public const string Reports = "reports";

    /// <summary>Run 8 (PLT-62, D14): mobile device registry, revoke, wipe, quarantine decisions and mobile settings. Administrator only by baseline (DS1).</summary>
    public const string Devices = "devices";
    /// <summary>Run 9 R1 (PEN-06 to PEN-09, Addendum D38): calculation registry, parameter sets and stored runs (existing verbs only).</summary>
    public const string Calculations = "calculations";

    /// <summary>Run 9 R1b (PEN-10, Addendum D38): review task templates and review tasks with a due clock (existing verbs only).</summary>
    public const string Reviews = "reviews";

    /// <summary>Run 9 R2 (PEN-13, Addendum D38, K525): generic pack records, their addenda and signatures (existing verbs only; never the retention area records).</summary>
    public const string PackRecords = "pack_records";

    /// <summary>Run 12 R1 (S22, S31, F506): permit administration and templates (administer, templates); granted only through role templates (F537).</summary>
    public const string Permits = "permits";

    /// <summary>Run 12 R1 (S31, F506): the retention floor acknowledgment (acknowledge_floor); granted only through role templates (F537).</summary>
    public const string Retention = "retention";

    /// <summary>Run 13 R1 (FL34, FLT-57, RS-23): the Fleet area (existing verb words, no CHECK widening): view, create, edit (vehicle identification
    /// and ownership through the class action verbs), approve (dispose), administer (pack settings). Never granted to the Operator/Driver baseline.</summary>
    public const string Fleet = "fleet";

    /// <summary>Run 14 R1 (RR27, RC4, F1337; spec R1 2.5): the refrigerant area: view, create (post a transaction, minimal appliance), edit
    /// (identification, reverse or correct), approve (provisional decision), sign and accept_history (template-only), export, administer
    /// (protected appliance values, pack settings), import. The one pack-named literal outside pack content, like Fleet.</summary>
    public const string Refrigerant = "refrigerant";

    /// <summary>Run 13b R2 (RC4, RS-13; spec R2 section 7): the one Healthcare area: view, create (impairment, response, restoration, fire watch,
    /// prompt), edit, sign (restoration sign-off), verify_remote (the on-call remote sign-off), approve (a protected setting), export, administer.
    /// The one pack-named literal outside pack content, like Fleet and Refrigerant.</summary>
    public const string Healthcare = "healthcare";

    /// <summary>Run 15 R5 (F1609, SA23, RC4): the Food area: view, create and reclassify (the R5 routes use existing verbs of other areas; R7 and R8
    /// use this one). The one pack-named literal outside pack content, like Fleet, Refrigerant and Healthcare.</summary>
    public const string Food = "food";
}

/// <summary>
/// Run 12 RF (r1c item 1, RS roles): the grant ceiling for a set of permission keys at sites, for a module that grants without a role row
/// yet (the role template instance). Implemented by the Identity module's one GrantCeiling (the same rules and the same 403 texts).
/// </summary>
public interface IGrantCeiling
{
    /// <summary>Refuses 403 (before anything is written) unless the actor holds users.administer and every key at the sites (template-only keys: roles.administer).</summary>
    Task EnsureKeysWithinAsync(IReadOnlyCollection<string> keys, bool allSites, IReadOnlyList<Guid>? siteIds, CancellationToken ct);
}

/// <summary>
/// Run 12 R1c (S22, F537, RS): the permissions no baseline role holds (the Administrator and the Auditor included, before and after the
/// baseline upgrades): a person gets them only through a role template instance or a custom role an administrator builds. The baseline
/// definitions leave them out; the grant ceiling lets a holder of roles.administer give them although no administrator holds them.
/// </summary>
public static class TemplateOnlyPermissions
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        $"{Areas.PackRecords}.{Actions.Approve}", $"{Areas.Permits}.{Actions.Administer}", $"{Areas.Permits}.{Actions.Templates}", $"{Areas.Retention}.{Actions.AcknowledgeFloor}",
        // Run 14 R1 (RR27, RC4): granted only through role templates (authorized_company_official, refrigerant_history_approver)
        $"{Areas.Refrigerant}.{Actions.Sign}", $"{Areas.Refrigerant}.{Actions.AcceptHistory}",
        // Run 14 R5 (M245, REF-48; F1410, F1418): no baseline role gains release_schedule through the all-areas grant
        $"{Areas.Refrigerant}.{Actions.ReleaseSchedule}",
        // Run 14 R7 (REF-73, F1465; M251): the two additive decision verbs are template-only too (correct is not: the Administrator holds it)
        $"{Areas.Refrigerant}.{Actions.DecideStart}", $"{Areas.Refrigerant}.{Actions.ApproveMigration}",
    };

    /// <summary>The areas whose every verb is template-only (never in a baseline role's AllAreas grant).</summary>
    public static readonly IReadOnlyList<string> OwnAreas = [Areas.Permits, Areas.Retention];

    public static bool Contains(string area, string action) => All.Contains($"{area}.{action}");
}

/// <summary>Run 12 R1c (S22, E6): the audit event of a role template instance (role, grants and one site-scoped assignment).</summary>
public static class RoleTemplateEvents
{
    public const string Instantiated = "access.roletemplate.instantiated";
}

/// <summary>
/// The actions of each permission area (Run 3 R1a). The four work areas have their own verb lists (system-seed.json
/// area_actions holds the same lists for the seeder); every other area has the eight classic <see cref="Actions.All"/>.
/// </summary>
public static class AreaActions
{
    private static readonly Dictionary<string, string[]> Own = new(StringComparer.Ordinal)
    {
        [Areas.Requests] = [Actions.View, Actions.Create, Actions.Edit, Actions.Administer, Actions.Triage, Actions.Spam, Actions.Export], // R7a F124: export (WRQ-12 AC4)
        [Areas.WorkOrders] =
        [
            Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Sign, Actions.Close, Actions.Export, Actions.Administer, Actions.Assign, Actions.Pick,
            Actions.Execute, Actions.Verify, Actions.VerifyRemote, Actions.Reopen, Actions.Correct, Actions.ViewCosts, Actions.Override, Actions.Import,
        ],
        [Areas.Checklists] = [Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Administer, Actions.Execute], // Run 4 R5 (K81): execute = submit a pre-use check
        [Areas.Comments] = [Actions.View, Actions.Create, Actions.Edit, Actions.Administer, Actions.ViewInternal],
        // Run 4 R1a (change set section 8; stage3 registry; A1)
        [Areas.Scheduling] =
        [
            Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Suspend, Actions.Administer, Actions.Move, Actions.Freeze,
            Actions.Availability, Actions.Generate, Actions.Export,
        ],
        [Areas.Clocks] = [Actions.View, Actions.Administer],
        [Areas.Automation] = [Actions.View, Actions.Create, Actions.Edit, Actions.Enable, Actions.Administer],
        [Areas.Projects] = [Actions.View, Actions.Create, Actions.Edit, Actions.Administer],
        // Run 5 R1 (Addendum D23, registry): inventory 12 verbs, purchasing 9 verbs
        [Areas.Inventory] =
        [
            Actions.View, Actions.Create, Actions.Edit, Actions.Receive, Actions.Issue, Actions.Adjust, Actions.Transfer, Actions.Count, Actions.Override,
            Actions.Import, Actions.Export, Actions.Administer,
        ],
        [Areas.Purchasing] =
        [
            Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Order, Actions.Receive, Actions.Import, Actions.Export, Actions.Administer,
        ],
        // Run 6 R1 (Addendum D2, RPT-05): six existing verbs, no CHECK widening
        [Areas.Reports] = [Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Export, Actions.Administer],
        // Run 8 (D14, DS1): device security has exactly two verbs; nothing else fits a registry of credentials
        [Areas.Devices] = [Actions.View, Actions.Administer],
        // Run 9 R1 (Addendum D38, PEN-06): five existing verbs, no CHECK widening
        [Areas.Calculations] = [Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Administer],
        // Run 9 R1b (PEN-10): four existing verbs, no CHECK widening
        [Areas.Reviews] = [Actions.View, Actions.Create, Actions.Approve, Actions.Administer],
        // Run 9 R2 (PEN-13, K525): five existing verbs, no CHECK widening
        // Run 12 R1 (S22, S31, F506): pack_records gains approve (a requires_verb status); permits and retention are new areas (M117 widens the CHECK)
        [Areas.PackRecords] = [Actions.View, Actions.Create, Actions.Edit, Actions.Sign, Actions.Administer, Actions.Approve],
        [Areas.Permits] = [Actions.Administer, Actions.Templates],
        [Areas.Retention] = [Actions.AcknowledgeFloor],
        // Run 13 R1 (FL34): five existing verbs, no CHECK widening
        [Areas.Fleet] = [Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Administer],
        // Run 14 R1 (RR27, RC4, F1337): eight verbs; accept_history is new (M223), the others exist
        [Areas.Refrigerant] = [Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Sign, Actions.Export, Actions.Administer, Actions.AcceptHistory, Actions.Import, Actions.ReleaseSchedule,
            // Run 14 R7 (REF-73, F1465, additive): correct (an existing word), decide_start and approve_migration (M251 widens the CHECK)
            Actions.Correct, Actions.DecideStart, Actions.ApproveMigration],
        // Run 13b R2 (RC4): eight existing verbs (no CHECK change)
        [Areas.Healthcare] = [Actions.View, Actions.Create, Actions.Edit, Actions.Sign, Actions.VerifyRemote, Actions.Approve, Actions.Export, Actions.Administer],
        // Run 15 R5 (F1609): view and create (existing words) and reclassify (M274 widens the CHECK)
        [Areas.Food] = [Actions.View, Actions.Create, Actions.Reclassify],
    };

    /// <summary>Every action that exists in the area.</summary>
    public static string[] Of(string area) => Own.TryGetValue(area, out var a) ? a : Actions.All;
}

/// <summary>
/// What a principal may do now: permissions as "area.action" and the sites each applies to. Grants reached only through a
/// delegation (PLT-17) are kept apart: using one reports the delegator (the action is audited "on behalf of").
/// </summary>
public sealed class EffectiveAccess
{
    public static readonly EffectiveAccess None = new(new Dictionary<string, SiteSet>());

    private readonly Action<DelegatedGrant>? _onDelegatedUse;

    public EffectiveAccess(IReadOnlyDictionary<string, SiteSet> grants, IReadOnlyList<DelegatedGrant>? delegated = null, Action<DelegatedGrant>? onDelegatedUse = null)
    {
        OwnGrants = grants;
        Delegated = delegated ?? [];
        _onDelegatedUse = onDelegatedUse;
        if (Delegated.Count == 0)
        {
            Grants = grants;
        }
        else
        {
            var all = new Dictionary<string, SiteSet>(grants);
            foreach (var d in Delegated) all[d.Key] = all.TryGetValue(d.Key, out var e) ? e.Union(d.Sites) : d.Sites;
            Grants = all;
        }
    }

    /// <summary>Own and delegated grants together (what the principal may do).</summary>
    public IReadOnlyDictionary<string, SiteSet> Grants { get; }

    /// <summary>The principal's own grants (roles, teams, service-account scope), without delegations.</summary>
    public IReadOnlyDictionary<string, SiteSet> OwnGrants { get; }

    public IReadOnlyList<DelegatedGrant> Delegated { get; }

    public bool Has(string area, string action)
    {
        var key = $"{area}.{action}";
        if (OwnGrants.ContainsKey(key)) return true;
        var d = Delegated.FirstOrDefault(g => g.Key == key);
        if (d is null) return false;
        _onDelegatedUse?.Invoke(d);
        return true;
    }

    public bool HasForSite(string area, string action, Guid siteId)
    {
        var key = $"{area}.{action}";
        if (OwnGrants.TryGetValue(key, out var s) && (s.AllSites || s.SiteIds.Contains(siteId))) return true;
        var d = Delegated.FirstOrDefault(g => g.Key == key && (g.Sites.AllSites || g.Sites.SiteIds.Contains(siteId)));
        if (d is null) return false;
        _onDelegatedUse?.Invoke(d);
        return true;
    }

    public IEnumerable<string> PermissionKeys => Grants.Keys.OrderBy(k => k, StringComparer.Ordinal);

    /// <summary>
    /// Run 7 fix round 3 FR-R7-4 (ruling 9, CSE-R7-G4-12): THE one rule for site decisions on own versus delegated grants: the own grants of
    /// <paramref name="key"/> united with the delegated grants of exactly that key (a delegation counts only for the verb it delegates, never
    /// for another verb of the area). A delegated grant whose sites add to the own ones is reported (audited on behalf of the delegator).
    /// Null when neither holds the key. For SITE-SCOPED decisions only (LocationExport, AssetAccess.SitesAsync); an all-sites requirement
    /// uses <see cref="OwnSitesFor"/> (ruling RS).
    /// </summary>
    public SiteSet? SitesFor(string key)
    {
        var own = OwnGrants.TryGetValue(key, out var o) ? o : null;
        var result = own;
        foreach (var d in Delegated.Where(g => string.Equals(g.Key, key, StringComparison.Ordinal)))
        {
            // ruling RS (review item 5): a delegated grant adds only the sites it NAMES; its all-sites flag is ignored, so a delegation never
            // gives an all-sites result (an all-sites delegation names no site and adds nothing here; the per-site check HasAt still counts it)
            var named = d.Sites.SiteIds;
            if (named.Count == 0 || (result is not null && (result.AllSites || named.All(result.SiteIds.Contains)))) continue;
            var adds = new SiteSet(false, named);
            result = result is null ? adds : result.Union(adds);
            _onDelegatedUse?.Invoke(d);
        }

        return result;
    }

    /// <summary>
    /// Run 7 fix round 3 ruling RS (CSE-FR3-5, Orchestrator): the sites of the principal's OWN grant of <paramref name="key"/>, never a
    /// delegated one (no delegated use reported). An ALL-SITES (organization-wide) requirement decides through it: AllSitesFilter (retention
    /// proposal approve, legal hold release, purge approval, checklist publish and every other OnAllSites route) and the first steps check.
    /// Null when the principal holds no own grant of the key.
    /// </summary>
    public SiteSet? OwnSitesFor(string key) => OwnGrants.TryGetValue(key, out var own) ? own : null;
}

/// <summary>An approval right held for someone else for a period (PLT-17): never wider than the delegator's own rights.</summary>
public sealed record DelegatedGrant(string Key, SiteSet Sites, Guid DelegationId, Guid DelegatorId, string DelegatorName);

public sealed record SiteSet(bool AllSites, IReadOnlySet<Guid> SiteIds)
{
    public static SiteSet All { get; } = new(true, new HashSet<Guid>());

    public SiteSet Union(SiteSet other) =>
        AllSites || other.AllSites ? All : new SiteSet(false, new HashSet<Guid>(SiteIds.Concat(other.SiteIds)));

    /// <summary>The sites in both sets (review fix round 1 F10: scheduling.export within scheduling.view).</summary>
    public SiteSet Intersect(SiteSet other) =>
        AllSites ? other : other.AllSites ? this : new SiteSet(false, new HashSet<Guid>(SiteIds.Where(other.SiteIds.Contains)));
}

public interface IAccessEvaluator
{
    /// <summary>Effective access of a user now (or at a point in time: "was this person allowed then?").</summary>
    Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default);

    /// <summary>
    /// Run 15 R2 (REC-19, RC5): whether the person is now an active delegate of anyone for <paramref name="area"/> (the delegation's period covers
    /// the organization's business date, not revoked, its scope names the area). A delegation never covers a signature: the signing routes use
    /// this to answer signature_delegate_not_allowed by name.
    /// </summary>
    Task<bool> HasActiveDelegationAsync(Guid userId, string area, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>Endpoint metadata: the permission an endpoint requires (structural test: every endpoint declares one).</summary>
public sealed record RequirePermissionAttribute(string Area, string Action);

/// <summary>
/// Endpoint metadata (Run 6 CO-R6-7 item 3, A7): the endpoint requires ANY ONE of <paramref name="Actions"/> on <paramref name="Area"/>
/// (for example work_orders.execute OR work_orders.edit). Enforced at the route by the permission filter before the handler runs, accepted
/// by the structural access-marker test and listed as x-ww-permission ("area.a or area.b") in the OpenAPI document (PLT-29).
/// </summary>
public sealed record RequireAnyPermissionAttribute(string Area, IReadOnlyList<string> Actions)
{
    /// <summary>"work_orders.execute or work_orders.edit".</summary>
    public string Describe() => string.Join(" or ", Actions.Select(a => $"{Area}.{a}"));
}

/// <summary>Endpoint metadata: any signed-in principal of the organization (own account, own preferences).</summary>
public sealed record RequireSignedInAttribute;

/// <summary>
/// Run 15 R3 (REC-44, spec Pack D R3 4.10): the default grants of the baseline roles as shipped (the provisioning definitions plus the release
/// upgrade verbs), keyed by baseline role name, each a set of "area.action" keys. The install self-check (permission_smoke) compares the stored
/// baseline grants with these; the Tenancy module owns the definitions.
/// </summary>
public interface IBaselineRoleDefaults
{
    IReadOnlyDictionary<string, IReadOnlySet<string>> DefaultGrants();
}
