using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 6 round R3a contracts of builder C3 (r3_contract.md sections 4 to 6): dashboards (RPT-19, RPT-22), the operations leader page
// (RPT-20), KPI threshold alerts (RPT-04) and the import and export catalog (PLT-31). The R1/R2 codes stay in ReportingErrors; the codes of
// this round live here so the three R3 builders never edit one shared list at the same time.

/// <summary>The stable problem codes of the dashboard, alert and import/export catalog routes.</summary>
public static class ReportingDashErrors
{
    public const string DashboardTileLimit = "dashboard_tile_limit";
    public const string DashboardTileInvalid = "dashboard_tile_invalid";
    public const string DashboardNameTaken = "dashboard_name_taken";
    public const string DashboardProtected = "dashboard_protected";
    public const string DashboardRetired = "dashboard_retired";
    public const string CopyNotShareable = "copy_not_shareable";
    public const string AlertRuleNameTaken = "alert_rule_name_taken";
    public const string AlertThresholdRequired = "alert_threshold_required";
    public const string AlertComparisonInvalid = "alert_comparison_invalid";
    public const string AlertCooldownOutOfRange = "alert_cooldown_out_of_range";
    public const string AlertRecipientsTooMany = "alert_recipients_too_many";
    public const string AlertKpiRequired = "alert_kpi_required";
    public const string AlertRuleRetired = "alert_rule_retired";
    public const string RecipientInvalid = "recipient_invalid";
}

/// <summary>Notification types of this round (platform.notification_type, seeded from system-seed.json).</summary>
public static class ReportingDashNotificationTypes
{
    /// <summary>A KPI threshold alert fired (in-app and an ENQUEUED email through INotifier; only to recipients who may read the KPI there).</summary>
    public const string KpiAlertFired = "kpi_alert_fired";
}

/// <summary>Rule data of this round (system-seed.json rule_sets; every value an orchestrator default, to confirm).</summary>
public static class ReportingDashRules
{
    public const string DashboardSet = "reporting.dashboard";
    public const string MaxTiles = "max_tiles";
    public const string AlertSet = "reporting.alert";
    public const string CooldownMinHours = "cooldown_min_hours";
    public const string CooldownMaxHours = "cooldown_max_hours";
    public const string CooldownDefaultHours = "cooldown_default_hours";
    public const string MaxRecipients = "max_recipients";
}

// ------------------------------------------------------------------------------------------------ dashboards (RPT-19, RPT-22)

/// <summary>One tile as posted: <see cref="Kind"/> kpi | report | list | note; <see cref="Ref"/> the KPI code, the catalog report code or saved report id, the list code, or the note text.</summary>
public sealed record DashboardTileBody(string? Kind, string? Ref, JsonObject? Settings);

public sealed record DashboardBody(string? Name, string? Description, IReadOnlyList<DashboardTileBody>? Tiles, JsonObject? Layout = null, int? RowVersion = null);

public sealed record DashboardCopyBody(string? Name);

/// <summary>The audience of a custom dashboard (replaces the previous audience): baseline or custom roles, optionally narrowed to sites (never a grant of data).</summary>
public sealed record DashboardShareBody(IReadOnlyList<Guid>? Roles, IReadOnlyList<Guid>? SiteIds, int? RowVersion = null);

public sealed record DashboardRetireBody(string? Reason, int? RowVersion = null);

/// <summary>One trend period of a tile (from current snapshots). <see cref="Value"/> absent when there is no figure.</summary>
public sealed record DashboardTrendPoint(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    string? ReasonCode);

/// <summary>
/// A tile RESOLVED with the VIEWER's access (D11, RS1): <see cref="Value"/> and <see cref="Trend"/> are absent when there is no figure or the
/// viewer may not see it (<see cref="Restricted"/> true with <see cref="Notice"/> "Not available for your role", or a shared tile the viewer
/// cannot read: "You do not have access to this tile"); never 0 for unavailable data. <see cref="AsOf"/> for snapshot figures; live lists say
/// <see cref="Live"/> and carry no as-of.
/// </summary>
public sealed record DashboardTileView(
    Guid? Id,
    string Kind,
    string Ref,
    string Title,
    int Position,
    JsonObject Settings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    string? Unit,
    DateTimeOffset? AsOf,
    string? AsOfText,
    bool Live,
    string? Rag,
    string? RagText,
    string? ReasonCode,
    string? Notice,
    bool Restricted,
    string? Link,
    int? VersionNo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DashboardTrendPoint>? Trend,
    string? ScopeLabel,
    string? DefinitionLink);

public sealed record DashboardRoleRef(Guid RoleId, string? RoleName);

public sealed record DashboardAudienceView(IReadOnlyList<DashboardRoleRef> Roles, IReadOnlyList<Guid> SiteIds);

/// <summary>The server's decision on what the viewer may do with the dashboard (the client never re-derives it).</summary>
public sealed record DashboardActionsView(bool CanEdit, bool CanCopy, bool CanShare, bool CanRetire);

public sealed record DashboardView(
    Guid Id,
    string Kind,
    string Name,
    string? Description,
    Guid? OwnerUserId,
    string? OwnerName,
    Guid? RoleId,
    string? RoleName,
    Guid? CopiedFromId,
    string Visibility,
    string State,
    DateTimeOffset? RetiredAt,
    string? RetiredReason,
    int RowVersion,
    JsonObject Layout,
    IReadOnlyList<DashboardTileView> Tiles,
    DashboardAudienceView Audience,
    DashboardActionsView Actions,
    bool IsHome,
    string? Link,
    string? PageCode = null); // Run 12 R6 (SAF-70, D12): the pack page a role template's default_page names (safety_compliance); null on every stored dashboard

public sealed record DashboardListItem(Guid Id, string Kind, string Name, string? Description, Guid? OwnerUserId, string? OwnerName, Guid? RoleId, string? RoleName,
    string Visibility, string State, int TileCount, bool Mine, bool SharedWithMe, int RowVersion, string? Link);

/// <summary>A person for the recipient and share pickers (K320): id and display name only, never an address.</summary>
public sealed record ReportPersonView(Guid Id, string Name);

/// <summary>A share audience (a role holding reports.view, RPT-22-AC5).</summary>
public sealed record ReportAudienceView(Guid Id, string Name);

// ------------------------------------------------------------------------------------------------ operations leader page (RPT-20)

public sealed record OpsSiteOption(Guid Id, string Name);

/// <summary>The fixed operations-leader page (D11): one site or "all my sites"; every tile from snapshots with its trend and as-of.</summary>
public sealed record OpsLeaderView(Guid? SiteId, string ScopeLabel, DateTimeOffset? AsOf, IReadOnlyList<DashboardTileView> Tiles, IReadOnlyList<OpsSiteOption> Sites);

// ------------------------------------------------------------------------------------------------ alerts (RPT-04)

/// <summary>
/// A threshold alert rule: <see cref="Comparison"/> below | above (a fixed <see cref="Threshold"/>) | below_target | above_target (the target
/// in force); <see cref="Recipients"/> USER ids of the organization only (an address or anything else is 422 recipient_invalid).
/// <see cref="CooldownHours"/> wins over <see cref="CooldownPeriods"/> (periods of <see cref="PeriodKind"/>); neither = the rule default.
/// </summary>
public sealed record KpiAlertBody(string? Name, string? KpiCode, Guid? SiteId, string? Comparison, decimal? Threshold, string? ThresholdSource, int? CooldownHours,
    int? CooldownPeriods, string? PeriodKind, JsonArray? Recipients, int? RowVersion = null);

public sealed record KpiAlertReasonBody(string? Reason, int? RowVersion = null);

public sealed record KpiAlertRecipientView(Guid UserId, string? Name);

public sealed record KpiAlertFiringView(Guid Id, Guid? SiteId, string PeriodKind, DateOnly PeriodStart, DateOnly PeriodEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ThresholdApplied,
    DateTimeOffset FiredAt, int NotificationCount, int SkippedCount, bool SuppressedByCooldown);

public sealed record KpiAlertView(Guid Id, string Name, string KpiCode, string KpiName, Guid? SiteId, string? SiteName, string Comparison,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Threshold,
    string ThresholdSource, string PeriodKind, int CooldownHours, string State, string? PausedReason, Guid OwnerUserId, string? OwnerName,
    IReadOnlyList<KpiAlertRecipientView> Recipients, DateTimeOffset? LastFiredAt, DateTimeOffset? RetiredAt, string? RetiredReason, int RowVersion,
    IReadOnlyList<KpiAlertFiringView>? History);

/// <summary>One evaluation pass of the alert rules for an organization (the snapshot job, after the snapshots).</summary>
public sealed record KpiAlertRunResult(int Rules, int Fired, int Suppressed);

// ------------------------------------------------------------------------------------------------ import and export catalog (PLT-31)

/// <summary>
/// One import template or export of the catalog: <see cref="Direction"/> import | export; the permission (<see cref="Area"/>.<see cref="Verb"/>
/// plus <see cref="AlsoRequires"/>), whether the CALLER may run it (<see cref="Allowed"/>) and the limit rule (rule set and key) with the value
/// in force. <see cref="Seam"/> an entry with its own import path (PM schedules).
/// </summary>
public sealed record ImportExportEntryView(string Code, string Title, string Direction, string Area, string Verb, string Permission, IReadOnlyList<string> AlsoRequires,
    bool Allowed, string? LimitRule, int? Limit, string Scope, string? Route, string Formats, bool CostColumns, bool Seam, string? Note);

public sealed record ImportExportCatalogView(IReadOnlyList<ImportExportEntryView> Imports, IReadOnlyList<ImportExportEntryView> Exports, DateTimeOffset AsOf);
