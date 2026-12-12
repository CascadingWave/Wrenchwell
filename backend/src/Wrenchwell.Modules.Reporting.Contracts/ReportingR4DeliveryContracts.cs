namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 6 R4a (builder B4; r4_contract.md section 0): scheduled delivery (RPT-03), the monthly executive summary (RPT-21) and the record audit
// packet (RPT-17). Recipients are USERS only; every recipient is evaluated as that user at each send; email carries a LINK only.

/// <summary>A schedule (R4Q2). Recipients are user ids (an address is not a user: the body does not bind, 400).</summary>
public sealed record ReportScheduleBody(
    string? Name, string? Kind, Guid? SavedReportId, Guid? DashboardId, string? Frequency, int? DayOfWeek, int? DayOfMonth, bool? LastDay, string? TimeOfDay,
    string? Format, IReadOnlyList<Guid>? Recipients);

public sealed record ReportScheduleReasonBody(string? Reason, int? RowVersion);

public sealed record ReportScheduleRecipientView(Guid UserId, string Name, bool Live, string? RemovedReason, DateTimeOffset? RemovedAt);

public sealed record ReportScheduleView(
    Guid Id, string Name, string Kind, Guid? SavedReportId, Guid? DashboardId, string Frequency, int? DayOfWeek, int? DayOfMonth, bool LastDay, string TimeOfDay,
    string Format, string State, string? PausedReason, Guid OwnerUserId, string OwnerName, DateTime? NextRunLocal, DateTimeOffset? LastRunAt,
    IReadOnlyList<ReportScheduleRecipientView> Recipients, int SkippedLastRun, string? SkippedText, DateTimeOffset? RetiredAt, string? RetiredReason, int RowVersion);

public sealed record ReportDeliveryView(
    Guid Id, Guid? ScheduleId, string? ScheduleName, Guid? RunId, Guid RecipientUserId, string RecipientName, string? PeriodKey, string? Method, string Status,
    string? ReasonCode, int? RowCount, bool CostIncluded, DateTimeOffset DeliveredAt, string? Link);

/// <summary>One tile of the executive summary: the snapshot's value, the definition version stored on the snapshot row and its as-of (RPT-21).</summary>
public sealed record ExecSummaryTile(
    string Code, string Name, string Unit, Guid? SiteId, string? SiteName, decimal? Value, int? DefinitionVersion, DateTimeOffset? AsOf, string? Reason, string? Notice,
    bool Restricted, Guid? SnapshotId, string Link);

public sealed record ExecSummaryView(
    string Month, string Title, Guid? SiteId, string ScopeLabel, DateTimeOffset? AsOf, string AsOfText, IReadOnlyList<ExecSummaryTile> Tiles, string PrintLink,
    string Note, bool CanSend = false);

/// <summary>An audit packet (E-26). Run 13b R4 (HCF-40, M263): the build's progress (sections done of the total) when the job reports one.</summary>
public sealed record RecordPacketView(
    Guid Id, string Kind, string EntityType, Guid EntityId, string State, DateTimeOffset RequestedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt,
    long? Bytes, int? FileCount, string? Error, string? Sha256, int? SectionsDone = null, int? SectionsTotal = null)
{
    /// <summary>Run 15 R3 (REC-37, additive): an inspection_set's counts {records_included, records_excluded, signatures_included} as its manifest states them (null otherwise).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.Nodes.JsonObject? Counts { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Partial { get; init; }

    /// <summary>Reason codes only (never an id or a name).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ExcludedReasons { get; init; }
}

public static class ReportingDeliveryErrors
{
    public const string RecipientNoAccess = "recipient_no_access";
    public const string RecipientInvalid = "schedule_recipient_invalid";
    public const string RecipientsTooMany = "schedule_recipients_too_many";
    public const string SourceInvalid = "schedule_source_invalid";
    public const string FormatInvalid = "schedule_format_invalid";
    public const string TimeInvalid = "schedule_time_invalid";
    public const string NameTaken = "schedule_name_taken";
    public const string SourceRetired = "schedule_source_retired";
    public const string DashboardCopyNotAllowed = "schedule_dashboard_copy_not_allowed";
    public const string ScheduleState = "schedule_state_invalid";
    public const string PacketNeedsAllSites = "packet_needs_all_sites";
    public const string PacketRecordUnsupported = "packet_record_unsupported";
    public const string PacketNotReady = "packet_not_ready";
    public const string PacketExpired = "packet_expired";
    public const string PacketNotCancellable = "packet_not_cancellable";
    public const string FormatsInvalid = "formats_invalid";
}

public static class ReportingDeliveryNotificationTypes
{
    /// <summary>A scheduled report or summary was delivered (in-app + ENQUEUED email; subject and body hold the title, period and a link, never rows).</summary>
    public const string ReportDelivered = "report_delivered";

    /// <summary>The owner is told once that a recipient was dropped (inactive or lost access).</summary>
    public const string RecipientDropped = "report_schedule_recipient_dropped";

    /// <summary>R4_05: the owner is told a run failed as a whole (the report cannot be built, e.g. its site filter names a site that no longer exists); a link only.</summary>
    public const string ScheduleFailed = "report_schedule_failed";
}

/// <summary>Rule data of R4a (system-seed.json rule_sets; orchestrator defaults, to confirm).</summary>
public static class ReportingDeliveryRules
{
    public const string ScheduleSet = "reporting.schedule";
    public const string MaxRecipients = "max_recipients";
    public const string ClaimTimeoutMinutes = "claim_timeout_minutes";
    public const string MaxPerCycle = "max_per_cycle";
    public const string DeliveryRetentionDays = "delivery_retention_days";
    public const string PacketSet = "reporting.packet";
    public const string PacketRetentionDays = "packet_retention_days";
    public const string PacketMaxTotalMb = "max_total_mb";
}

public static class ReportingDeliveryKinds
{
    /// <summary>background_job_record.job_kind of the queued audit packet (P 3.8).</summary>
    public const string RecordPacket = "record_packet";

    /// <summary>The record type of a packet's job record (retention stamp of the packet, reporting.packet packet_retention_days).</summary>
    public const string RecordTypePacket = "record_packet";
}

/// <summary>K329: the frontend routes every link the server emits points at (the file itself stays /api/v1/reports/deliveries/{id}/file).</summary>
public static class ReportingDeliveryLinks
{
    public static string Delivery(Guid id) => $"/reports/schedules/deliveries/{id}";

    public static string ExecSummary(string month) => $"/reports/exec-summary?month={month}";

    public static string PacketFile(Guid id) => $"/api/v1/exports/{id}/file";
}

/// <summary>K329 (RPT-21 recorded send): POST /reports/exec-summary/send.</summary>
public sealed record ExecSummarySendBody(string? Month, IReadOnlyList<Guid>? RecipientIds);

public sealed record ExecSummarySendRecipient(Guid UserId, string Status, string? ReasonCode, IReadOnlyList<string> Methods, Guid? DeliveryId);

public sealed record ExecSummarySendResult(string Month, Guid DashboardId, IReadOnlyList<ExecSummarySendRecipient> Recipients, string Link);

/// <summary>K329: GET /reports/packets, the caller's own record packets.</summary>
public sealed record RecordPacketListItem(Guid Id, string RecordType, Guid RecordId, string? RecordNumber, string Status, DateTimeOffset RequestedAt, DateTimeOffset? ExpiresAt,
    string? DownloadLink);
