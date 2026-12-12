namespace Wrenchwell.Modules.Tenancy.Contracts;

public sealed record SiteInput(
    string Name,
    string? ShortCode,
    string AddressLine1,
    string? AddressLine2,
    string City,
    string? Region,
    string? PostalCode,
    string Country,
    string TimeZone,
    string? ContactName,
    string? ContactDetails,
    decimal? Latitude = null,
    decimal? Longitude = null);

public sealed record SiteSummary(Guid Id, string Name, string? ShortCode, string City, string Country, string TimeZone, string Status);

/// <summary>A site row of the site list (scr-plt-site-list): name, address, time zone and status.</summary>
public sealed record SiteListItem(Guid Id, string Name, string? ShortCode, string AddressLine1, string City, string? Region, string Country, string TimeZone, string Status);

/// <summary>scr-plt-site-detail overview. Status is "active" (shown as Open) or "closed".</summary>
public sealed record SiteDetail(
    Guid Id, string Name, string? ShortCode, string AddressLine1, string? AddressLine2, string City, string? Region, string? PostalCode,
    string Country, decimal? Latitude, decimal? Longitude, string TimeZone, string? ContactName, string? ContactDetails, string Status,
    int RowVersion, DateTimeOffset UpdatedAt);

public sealed record SiteUpdate(
    string Name, string? ShortCode, string AddressLine1, string? AddressLine2, string City, string? Region, string? PostalCode, string Country,
    string TimeZone, string? ContactName, string? ContactDetails, decimal? Latitude, decimal? Longitude, int RowVersion);

public sealed record SiteStatusChange(string Reason, int RowVersion);

public interface ISiteService
{
    Task<Guid> CreateAsync(SiteInput input, CancellationToken ct = default);
    Task<IReadOnlyList<SiteSummary>> ListAsync(CancellationToken ct = default);

    /// <summary>Sites inside the signed-in user's site scope for sites.view (PLT-11 AC1); all sites for a system actor.</summary>
    Task<IReadOnlyList<SiteListItem>> ListVisibleAsync(string? status, string? search, CancellationToken ct = default);

    /// <summary>404 for another organization's site and for a site outside the user's scope (PLT-11 AC3, AC6).</summary>
    Task<SiteDetail> GetAsync(Guid id, CancellationToken ct = default);

    Task<SiteDetail> UpdateAsync(Guid id, SiteUpdate update, CancellationToken ct = default);

    Task<SiteDetail> CloseAsync(Guid id, SiteStatusChange change, CancellationToken ct = default);

    Task<SiteDetail> ReopenAsync(Guid id, SiteStatusChange change, CancellationToken ct = default);
}

// ---------- business calendar per site (PLT-39) ----------

/// <summary>One working period of a weekday (0 = Sunday ... 6 = Saturday), local times "HH:mm" in the site's zone.</summary>
public sealed record WorkingPeriod(int Weekday, string Start, string End);

/// <summary>State: current, superseded (replaced by a newer entry) or withdrawn.</summary>
/// <para>Run 4 R1a (PLN-08, M046): <see cref="Name"/> (holiday or shutdown name), <see cref="ExclusionKind"/> (holiday or shutdown;
/// null for a Run 1 exception) and <see cref="Affects"/> (generation_and_capacity, the default, or capacity_only: a capacity-only
/// exclusion never changes date arithmetic).</para>
public sealed record CalendarExceptionView(
    Guid Id, DateOnly Date, string Kind, string? Start, string? End, bool RepeatsYearly, string? Note, string State, Guid? SupersededById, DateTimeOffset EnteredAt,
    string? Name = null, string? ExclusionKind = null, string? Affects = null);

public sealed record CalendarView(Guid SiteId, string TimeZone, Guid? CalendarId, DateOnly? EffectiveFrom, IReadOnlyList<WorkingPeriod> Pattern, IReadOnlyList<CalendarExceptionView> Exceptions);

public sealed record SetWorkingPattern(IReadOnlyList<WorkingPeriod> Days, DateOnly? EffectiveFrom, string? Note);

/// <summary>Kind: closed or extra_working_day (times required for an extra working day).</summary>
public sealed record SaveCalendarException(DateOnly Date, string Kind, string? Start, string? End, bool RepeatsYearly, string? Note);

public interface ISiteCalendar
{
    Task<CalendarView> GetAsync(Guid siteId, CancellationToken ct = default);

    Task<CalendarView> SetPatternAsync(Guid siteId, SetWorkingPattern pattern, CancellationToken ct = default);

    Task<CalendarView> AddExceptionAsync(Guid siteId, SaveCalendarException exception, CancellationToken ct = default);

    /// <summary>PLT-39 AC3: the earlier entry is kept as superseded and a new entry is added (never overwritten).</summary>
    Task<CalendarView> ChangeExceptionAsync(Guid siteId, Guid exceptionId, SaveCalendarException exception, CancellationToken ct = default);

    Task<CalendarView> WithdrawExceptionAsync(Guid siteId, Guid exceptionId, string? note, CancellationToken ct = default);
}

/// <summary>Per-organization seed run when an organization is provisioned (PDM section 12, written as ww_app in scope).</summary>
public interface ITenantProvisioning
{
    /// <summary>Baseline roles, all-sites scope, configuration from platform defaults, audit chain head. Idempotent.</summary>
    Task EnsureTenantBaselineAsync(string licenseeDisplayName, CancellationToken ct = default);

    Task<Guid> RoleIdAsync(string baselineRoleName, CancellationToken ct = default);

    Task<Guid> AllSitesScopeIdAsync(CancellationToken ct = default);

    /// <summary>
    /// Release upgrade of an EXISTING organization's baseline (Run 2 fork F16): a baseline role that has never held any
    /// permission in an area added after it was created (custody, M028) gets that area's default grants, and the
    /// configuration baseline lists added since (Custody condition) are created. Never removes or ends a grant, never
    /// touches a custom role, and leaves an area alone once the role held any grant in it (an administrator's removal
    /// stands). Idempotent; returns the number of grants added. Runs as ww_app inside the organization's scope.
    /// </summary>
    Task<int> EnsureBaselineUpgradesAsync(CancellationToken ct = default);
}

/// <summary>
/// A module's own per-organization baseline (R4: the site node type, the default criticality scale), run by
/// <see cref="ITenantProvisioning.EnsureTenantBaselineAsync"/> after the core baseline, inside the organization's scope.
/// Must be idempotent. Registered in DI by each module; provisioning runs every registered step.
/// </summary>
public interface ITenantBaselineStep
{
    Task EnsureAsync(CancellationToken ct = default);
}

/// <summary>
/// Run 5 R1 (O6): a module baseline that must also reach organizations provisioned before the module existed. The release upgrade
/// (EnsureBaselineUpgradesAsync, Worker start) runs these after the role and list backfill; each must be idempotent.
/// </summary>
public interface ITenantUpgradeStep
{
    Task EnsureAsync(CancellationToken ct = default);
}

public static class BaselineRoles
{
    public const string Administrator = "Administrator";
    public const string Planner = "Planner/Scheduler";
    public const string Supervisor = "Supervisor/Approver";
    public const string Technician = "Technician";
    public const string Auditor = "Read-only/Auditor";
    public const string OperatorDriver = "Operator and Driver";
    public const string Storeroom = "Storeroom";
    public const string Requester = "Requester";
}
