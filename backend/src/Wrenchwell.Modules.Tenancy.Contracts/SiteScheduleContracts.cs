namespace Wrenchwell.Modules.Tenancy.Contracts;

// Run 4 R1b (PLN-09 site time zone and history; PLN-08 calendar exclusions). Routes under /api/v1/scheduling/sites/{siteId}.

/// <summary>The one constants class of the site zone and exclusion audit names (fork K14; stage3 registry, module.entity.transition).</summary>
public static class SiteCalendarEvents
{
    public const string TimeZoneChanged = "scheduling.sitetimezone.changed";

    /// <summary>Run 9 R2 (PEN-17-AC4, K515): a zone entered by mistake, corrected (edit kind correction; the recompute is queued).</summary>
    public const string TimeZoneCorrected = "scheduling.sitetimezone.corrected";
    public const string ExclusionAdded = "scheduling.calendarexception.added";
    public const string ExclusionRemoved = "scheduling.calendarexception.removed";
    public static readonly string[] All = [TimeZoneChanged, ExclusionAdded, ExclusionRemoved, TimeZoneCorrected];
}

/// <summary>Review fix round 1 F7: the site form (PUT /sites/{id}) refuses a zone change and names the dedicated route.</summary>
public static class SiteCodes
{
    public const string UseTimeZoneChange = "site_time_zone_use_dedicated_route";
}

public static class SiteCalendarEntityTypes
{
    public const string Site = "site";
    public const string Exclusion = "calendar_exclusion";
}

public static class SiteExclusionKinds
{
    public const string Holiday = "holiday";
    public const string Shutdown = "shutdown";
    public const string GenerationAndCapacity = "generation_and_capacity";
    public const string CapacityOnly = "capacity_only";
}

public sealed record SiteTimeZoneHistoryItem(Guid Id, string TzId, string? PreviousTzId, DateTimeOffset EffectiveFrom, string Reason, Guid? ChangedBy, string? ChangedByName,
    string EditKind = "changed");

/// <summary>The site zone (IANA) with its history; <see cref="RowVersion"/> is the site's row version (the PUT sends it back).</summary>
/// <remarks><see cref="SiteToday"/> is the site-local date now (the form's default and the only effective date accepted in Run 4, fork K30).</remarks>
public sealed record SiteTimeZoneView(Guid SiteId, string SiteName, string TimeZone, bool Confirmed, int RowVersion, IReadOnlyList<SiteTimeZoneHistoryItem> History, DateOnly SiteToday = default);

public sealed record SiteTimeZonePreview(bool Valid, int OpenDeadlineClocks, string Note);

public sealed record PreviewSiteTimeZone(string? TimeZone);

/// <remarks>Fork K30: <see cref="EffectiveDate"/> (site-local) must be today; a scheduled future switch is not built in Run 4. Review fix round 1 F4:
/// <see cref="EffectiveFrom"/> is never used (the change is effective at the server clock); a value more than 5 minutes from the server clock is 422.</remarks>
/// <remarks>Run 9 R2 (PEN-17-AC4, AM-16; fork K574): with <see cref="EditKind"/> (changed or correction) the change is effective-dated: a changed zone takes
/// effect at the site-local midnight of <see cref="EffectiveDate"/> (today or later); a correction (reason of 10 or more characters) replaces the zone of
/// the change it names (by <see cref="EffectiveFrom"/>, the corrected row's instant, or by its date) and queues the recompute. Without it the Run 4
/// rules above apply unchanged.</remarks>
public sealed record ChangeSiteTimeZone(string? TimeZone, string? Reason, DateTimeOffset? EffectiveFrom, int RowVersion, DateOnly? EffectiveDate = null, string? EditKind = null);

/// <summary>One exclusion (one date, or a multi-day range sharing <see cref="RangeId"/>); <see cref="Id"/> is its first row.</summary>
public sealed record SiteExclusionView(Guid Id, Guid? RangeId, string? Name, string ExclusionKind, string Affects, DateOnly FromDate, DateOnly ToDate, bool RepeatsYearly, string? Note,
    string State, DateTimeOffset? RetiredAt);

public sealed record SiteExclusionList(string TimeZone, IReadOnlyList<SiteExclusionView> Items);

public sealed record AddSiteExclusion(string? Name, string? ExclusionKind, string? Affects, DateOnly? FromDate, DateOnly? ToDate, bool? RepeatsYearly, string? Note);

/// <summary>An order generated for a date the new exclusion covers: listed for the planner, never moved (PLN-08 AC4).</summary>
public sealed record AffectedOrder(Guid Id, string Number, DateOnly? DueDate);

public sealed record SiteExclusionAdded(SiteExclusionView Exclusion, IReadOnlyList<AffectedOrder> AffectedOrders);

public sealed record RetireSiteExclusion(string? Reason);

public interface ISiteSchedule
{
    Task<SiteTimeZoneView> TimeZoneAsync(Guid siteId, CancellationToken ct = default);

    Task<SiteTimeZonePreview> PreviewTimeZoneAsync(Guid siteId, string? timeZone, CancellationToken ct = default);

    Task<SiteTimeZoneView> ChangeTimeZoneAsync(Guid siteId, ChangeSiteTimeZone request, CancellationToken ct = default);

    Task<SiteExclusionList> ExclusionsAsync(Guid siteId, bool includeRetired, CancellationToken ct = default);

    Task<SiteExclusionAdded> AddExclusionAsync(Guid siteId, AddSiteExclusion request, CancellationToken ct = default);

    Task<SiteExclusionList> RetireExclusionAsync(Guid siteId, Guid exclusionId, RetireSiteExclusion request, CancellationToken ct = default);

    /// <summary>
    /// PEN-17 (R-FIX2 R2-1): the zone of the site at an instant from its zone history (a future-dated changed zone is in force from its moment);
    /// the site's current zone when no history row applies.
    /// </summary>
    Task<string> ZoneAtAsync(Guid siteId, DateTimeOffset instant, CancellationToken ct = default);
}
