namespace Wrenchwell.Modules.Work.Contracts;

// ---------- execution data (Run 3 R5a; contract F68-F74, "API summary", events) ----------

/// <summary>The R5a audit events (three segments workorders.entity.transition; contract "Events").</summary>
public static class ExecutionEvents
{
    public const string TimeStarted = "workorders.timeentry.started";
    public const string TimeStopped = "workorders.timeentry.stopped";
    public const string TimeAdded = "workorders.timeentry.added";
    public const string TimeCorrectionRequested = "workorders.timeentry.correction_requested";
    public const string TimeCorrected = "workorders.timeentry.corrected";
    public const string TimeLimitFlagged = "workorders.timeentry.limit_flagged"; // Run 6 CO-R6-4 CSE-27 #1: a running timer passed the limit and its owner was told
    public const string DowntimeRecorded = "workorders.downtime.recorded";
    public const string PartLineAdded = "workorders.partline.added";
    public const string PartLineReleased = "workorders.partline.released"; // R7a F129 (WOM-21 AC2): a planned line released by the order's cancel
    public const string PartLineUpdated = "workorders.partline.updated";
    // Run 5 R2 (WOM-21, INV-15; spec 9.2 PL2-PL6): structured consumption of catalogue part lines
    public const string PartLineReserved = "workorders.partline.reserved";
    public const string PartLineIssued = "workorders.partline.issued";
    public const string PartLineReturned = "workorders.partline.returned";
    public const string PartLineSubstituted = "workorders.partline.substituted";
    public const string OtherCostAdded = "workorders.othercost.added";
    public const string AttachmentAdded = "workorders.attachment.added";
    public const string AttachmentDownloaded = "workorders.attachment.downloaded";
    public const string OutcomeRecorded = "workorders.workorderasset.outcome_recorded";
    public const string AssetLineAdded = "workorders.workorderasset.added";
    public const string AssetLineRemoved = "workorders.workorderasset.removed";
    public const string SafetyUnflagged = "workorders.workorder.safety_unflagged";
}

/// <summary>The audit entity types of the R5a rows.</summary>
public static class ExecutionEntityTypes
{
    public const string TimeEntry = "time_entry";
    public const string PartLine = "work_order_part_line";
    public const string OtherCost = "work_order_other_cost";
    public const string Attachment = "work_order_attachment";
    public const string AssetLine = "work_order_asset";
}

/// <summary>The R5a refusal codes (top-level "code" of the problem body).</summary>
public static class ExecutionCodes
{
    /// <summary>A change to a Closed order is a dated addendum (Closeout spec; built in R6).</summary>
    public const string UseAddendum = TimeEntryRules.UseAddendum;

    public const string TimerRunning = TimeEntryRules.TimerRunning;
    public const string NotInProgress = TimeEntryRules.NotInProgress;
    public const string EntryRunning = TimeEntryRules.EntryRunning;
    public const string EntryNotRunning = TimeEntryRules.EntryNotRunning;
    public const string LineHasWork = "asset_line_has_work";
    public const string TechnicianOwned = "technician_owned";
    public const string NotOpen = "wo_not_open";
    public const string AssetNotDown = "asset_not_down";

    /// <summary>Run 8 MR8-10 (D10): a client-supplied id that is not a version 7 UUID.</summary>
    public const string InvalidId = "invalid_id";

    /// <summary>Run 8 MR8-10: the client id is already used by a record with a different payload.</summary>
    public const string ClientIdConflict = "client_id_conflict";
}

/// <summary>Notification types of the round (seeded in system-seed.json with their templates).</summary>
public static class ExecutionNotices
{
    /// <summary>F68: a running timer passed the limit (the owner, once per entry).</summary>
    public const string TimerLimit = "time_entry_timer_limit";

    /// <summary>TE5: the office filed a correction of the technician's entry (the owner).</summary>
    public const string Corrected = "time_entry_corrected";

    /// <summary>TE4: the owner asked for a fix (the holders of work_orders.correct at the site).</summary>
    public const string FixRequested = "time_entry_fix_requested";
}

// ---------- files and photos (WOM-23; F71) ----------

public static class AttachmentLabels
{
    public const string Before = "before";
    public const string After = "after";
    public const string None = "none";

    public static readonly string[] All = [Before, After, None];
}

public sealed record WorkOrderAttachmentView(
    Guid Id, Guid WorkOrderId, Guid FileId, string FileName, string ContentType, long SizeBytes, string Label, bool Photo, Guid CreatedBy, string? CreatedByName,
    DateTimeOffset CreatedAt,
    Guid? AddendumId = null, // R6b F106: the addendum a file added after close belongs to
    bool Held = false, // CSE-1 (F143): the bytes wait for the safety check (pending_scan or infected); no preview, no download
    bool Previewable = false); // CSE-1 (F143): an image the client may show inline; false when held

/// <summary>A file of an order to download (always as an attachment, never inline).</summary>
public sealed record WorkOrderAttachmentFile(string FileName, string ContentType, byte[] Content);

// ---------- per-asset outcomes and asset lines (WOM-12, WOM-08 AC3; F72) ----------

public static class AssetOutcomes
{
    public const string NotDone = "not_done";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string NotApplicable = "not_applicable";

    public static readonly string[] All = [NotDone, Done, Failed, NotApplicable];
}

/// <summary>PUT /work-orders/{id}/assets/{lineId}/outcome; <see cref="RowVersion"/> is the line's.</summary>
public sealed record AssetOutcomeRequest(string? Outcome, DateTimeOffset? FailureOccurredAt, bool? FailureTimeUnknown, string? Notes, int? RowVersion);

/// <summary>POST /work-orders/{id}/assets: adds an asset line to an open order (a removed line of the same asset is restored).</summary>
public sealed record AddAssetLineRequest(Guid? AssetId);

/// <summary>POST /work-orders/{id}/assets/{lineId}/remove: marks the line removed (never deleted).</summary>
public sealed record RemoveAssetLineRequest(string? Reason);

/// <summary>Run 4 R5 (PMS-24, K82, K88): skip a route stop with a reason (the line becomes not_applicable with skip_reason; only while the order is open).</summary>
public sealed record SkipAssetLineRequest(string? Reason);

// ---------- asset history (WOM-16 AC4; F73) ----------

public sealed record AssetHistoryItem(
    Guid WorkOrderId, string Number, string Title, string Status, string Outcome, DateTimeOffset? FailureOccurredAt, bool FailureTimeUnknown, string? Notes,
    DateTimeOffset? CompletedAt, DateTimeOffset CreatedAt);

/// <summary>GET /work-orders/{id}/asset-history: newest first; <see cref="NextCursor"/> null on the last page; <see cref="TimelineLink"/> the full asset history.</summary>
public sealed record AssetHistoryPage(Guid AssetId, IReadOnlyList<AssetHistoryItem> Items, string? NextCursor, string TimelineLink);
