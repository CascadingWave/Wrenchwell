using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Mobile.Contracts;

// Run 8 R2 (OfflineSync spec v1 sections 5, 10, 13; D8, D11, D13, D28, D34; MR8-12..15, MOB-09-R8): the sync read
// side, the run report, reconcile, quarantine and conflicts. DTO names follow the QA assumptions A9-A15 (R8Support).

/// <summary>POST /mobile/sync/reconcile (MR8-12, A9): at most 500 op ids per call (R8-15).</summary>
public sealed record ReconcileRequest(IReadOnlyList<Guid>? OpIds);

public sealed record ReconcileItem(string OpId, string State); // applied | quarantined | conflict | unknown

/// <summary>POST /mobile/sync/runs (MR8-12, A10): counts only, never content (D34).</summary>
public sealed record ReportSyncRunRequest(
    int? Applied, int? Conflicts, int? Rejected, int? Quarantined, int? Withdrawn, int? UnsyncedAfter,
    string? AppVersion, string? Result, DateTimeOffset? StartedAt);

/// <summary>One row of the manifest / change feed / fetch answer (MR8-13): id + rowVersion drive idempotent apply.</summary>
public sealed record SyncRecordRow(Guid Id, int RowVersion, DateTimeOffset UpdatedAt, string? Number, string? Title,
    string? Status, Guid? SiteId, DateOnly? DueLocalDate)
{
    /// <summary>Run 8 R5a (K8-67 (1), K8-68 S1): the nested detail the technician screens read; absent on the manifest.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkOrderSyncDetail? Detail { get; init; }

    /// <summary>Run 8 W6-G (K8-114 (4)): the order's scheduled start (My day sorts by it); null when the order is unscheduled.</summary>
    public DateTimeOffset? ScheduledStart { get; init; }
}

// ------------------------------------------------------------------------------------------------ Run 8 R5a (A3 download plumbing)

/// <summary>
/// The work order's detail on the feed (K8-67 (1), K8-68, K8-70), assembled from the server's EXISTING sources only - the steps
/// view, the order's assets' meters, the part lines with the storeroom figure, the order view (as the caller) and its safety
/// panel, and the closeout view. Nothing is invented for a regulated record: a field with no source is absent.
/// Run 8 R5b (D1, D4): the order's files (Documents), its time entries (TimeEntries) and the site's IANA time zone (SiteTimeZone).
/// Run 8 K8-82 (a8): PriorStatus = the status a Release returns the order to (WorkOrderView.PriorStatus; null when not on hold).
/// </summary>
public sealed record WorkOrderSyncDetail(
    IReadOnlyList<SyncStep> Steps,
    IReadOnlyList<SyncMeter> Meters,
    IReadOnlyList<SyncPartLine> PartLines,
    IReadOnlyList<string> AllowedTransitions,
    int RowVersion,
    bool PermitRequired,
    SyncPermit? Permit,
    SyncCloseoutRules? CloseoutRules,
    string? Priority,
    string? Asset,
    string? Location,
    SyncSafety Safety,
    IReadOnlyList<SyncDocument> Documents,
    IReadOnlyList<SyncTimeEntry> TimeEntries,
    string SiteTimeZone,
    string? PriorStatus = null)
{
    /// <summary>
    /// Run 8 W5b (K8-102 (4), MOB-24-R8-AC2): one entry per failure kind the closeout requires for the order's level (closeoutRules
    /// .requiredFailureKinds, the same order), each with the codes GET /work-orders/failure-codes offers for the order's asset class.
    /// Empty when no failure code is required.
    /// </summary>
    public IReadOnlyList<SyncFailureKind> FailureCodes { get; init; } = [];

    /// <summary>Run 8 W5b (K8-102, K8-89 (3)): the order's live asset lines (the device renders "code name" and opens the Asset screen).</summary>
    public IReadOnlyList<SyncAssetLine> AssetLines { get; init; } = [];

    /// <summary>Run 8 W5b: the asset id of the first asset line (the line <see cref="Asset"/> names); null without one.</summary>
    public Guid? AssetId { get; init; }

    /// <summary>Run 8 W5b: the asset code (short code) of the first asset line; null without one.</summary>
    public string? AssetCode { get; init; }

    /// <summary>
    /// Run 12 R2c (QA skeleton, F534): every open permit of the order's safety closure - its own, the asset and location permits of its assets
    /// and linked permits - pending, current or expired-not-cancelled, each with the SAF-52 fields; the device gate reads them offline.
    /// </summary>
    public IReadOnlyList<SyncPermit> Permits { get; init; } = [];
}

/// <summary>Run 8 W5b (MOB-24-R8-AC2): a required failure kind, its label (FailureRules.Label) and the offered codes.</summary>
public sealed record SyncFailureKind(string Kind, string Label, IReadOnlyList<SyncFailureCode> Codes);

/// <summary>One offered failure code (the id the closeout's assetFailures takes).</summary>
public sealed record SyncFailureCode(Guid Id, string Code, string Label);

/// <summary>Run 8 W5b: one asset line of the order (lineId = the line the closeout's assetFailures names; code = the asset's short code).</summary>
public sealed record SyncAssetLine(Guid LineId, Guid AssetId, string Code, string Name, string Tag);

/// <summary>
/// Run 8 R5b (MOB-06-AC2, D1): one file of the order exactly as GET /work-orders/{id}/attachments shows the same caller - id = the
/// attachment id (the id the content route takes), name = its file name. Never a storage key, hash or a person's email.
/// </summary>
public sealed record SyncDocument(Guid Id, string Name);

/// <summary>
/// Run 8 R5b (MOB-10-AC4, D1): one time entry of the order as GET /work-orders/{id}/time shows it. RecordedAt is the SERVER time of
/// record; Hours the entry as recorded; EnteredBy the display NAME of the person who typed it (never an id or email).
/// </summary>
public sealed record SyncTimeEntry(Guid Id, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string EnteredBy, decimal? Hours, bool Late,
    string? LateReason);

/// <summary>A step (title = the step's label). Safety: K8-68 #1 - true only for a safety step TYPE; the checklist vocabulary has none.</summary>
/// <param name="Result">K8-71: the step's recorded result (WorkOrderStepView.Result).</param>
public sealed record SyncStep(Guid Id, string Title, bool Required, bool Safety, string StepType, int RowVersion, string? Result);

/// <summary>A meter of one of the order's assets (unit = unit label, min/max = plausible bounds). No "decimals": no source (K8-68 #2).</summary>
/// <param name="UnitCode">Run 8 W6-G (K8-114 (4)): the unit's CODE (MeterSummary.UnitCode) beside its label; the reading op carries it.</param>
public sealed record SyncMeter(Guid Id, Guid AssetId, string Name, string Unit, decimal? Min, decimal? Max, decimal? LastValue, bool Cumulative, string UnitCode);

/// <summary>
/// A part line: binId is what the issue route takes, bin its display code (K8-68 S2); onHand is the storeroom figure as of AsOf.
/// Code = the catalogue part number; Run 8 W6-G (K8-114 (4)): the line's own item reference when no catalogue part is linked.
/// </summary>
public sealed record SyncPartLine(Guid Id, string Part, string? Code, Guid? BinId, string? Bin, decimal? OnHand, DateTimeOffset AsOf);

/// <summary>The order's current permit from the safety panel.</summary>
/// <remarks>
/// Run 12 R2c (QA skeleton, SAF-52, F534, S28): each permit carries its id, status, template code (pack_template_code), whether its version is a
/// hard stop, whether an offline start is allowed, the version's offline_staleness_minutes and the instant the feed read it (SyncedAt).
/// </remarks>
public sealed record SyncPermit(string? Number, DateTimeOffset ValidTo)
{
    public Guid? Id { get; init; }

    public string? Status { get; init; }

    public string? TemplateCode { get; init; }

    public bool HardStop { get; init; }

    public bool OfflineAllowed { get; init; }

    public int? OfflineStalenessMinutes { get; init; }

    public DateTimeOffset? SyncedAt { get; init; }

    /// <summary>work_order, asset or location: the order's own permit, or a subject permit of one of the order's assets or its location.</summary>
    public string? SubjectKind { get; init; }
}

/// <summary>From the closeout view: failureRequired, verificationMode == self_certify, level != routine.</summary>
/// <param name="RequiredFailureKinds">Run 8 W5b (K8-102 (4)): the closeout view's RequiredFailureKinds (empty when none is required).</param>
public sealed record SyncCloseoutRules(bool FailureCodeRequired, bool SelfCertReason, bool WhatWasDoneRequired, IReadOnlyList<string>? RequiredFailureKinds = null);

/// <summary>K8-70: the ORDER-level safety acknowledgement and the panel's items, never invented text.</summary>
public sealed record SyncSafety(bool Acknowledged, IReadOnlyList<SyncSafetyItem> Items);

/// <summary>
/// Run 12 R1d (SAF-22-AC3, S28, F548): a lockout item of a procedure also carries the revision shown (pinned, or in force while unpinned), its
/// effective date, whether a newer revision is approved and when the feed was read (the device warning is an owed human check).
/// </summary>
public sealed record SyncSafetyItem(Guid Id, string Kind, string? Text, bool Required,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? RevisionNo = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateOnly? EffectiveDate = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? NewerRevisionApproved = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SyncedAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? DocumentId = null);

/// <summary>
/// A FLAT row of the non-work-order collections (K8-68 S5): a string id, a rowVersion that only grows when the content can have
/// changed, and the time the keyset cursor pages by. Collection-specific fields are added by the derived row.
/// </summary>
public abstract record SyncFlatRow(string Id, int RowVersion, DateTimeOffset UpdatedAt);

/// <summary>An in-scope asset (code = the short code a printed label carries).</summary>
public sealed record AssetSyncRow(string Id, int RowVersion, DateTimeOffset UpdatedAt, string Code, string Tag, string Name, Guid? SiteId, Guid LocationId,
    string Status) : SyncFlatRow(Id, RowVersion, UpdatedAt)
{
    /// <summary>
    /// Run 8 W5b (K8-102, scr-mob-asset): the Asset screen's details and short history "as of", read as the caller from the asset detail
    /// and timeline services. Absent when the caller may not read the asset's detail (the device then shows "Not available offline").
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssetSyncDetail? Detail { get; init; }
}

/// <summary>
/// Run 8 W5b: the asset's details (name, location path, class, status, the site's IANA zone) and the newest timeline events as of
/// HistoryAsOf (the server time they were read). Never a cost, value or a person's email.
/// </summary>
public sealed record AssetSyncDetail(string Name, string Location, string ClassName, string Status, string SiteTimeZone, bool SafetyCritical,
    string? Manufacturer, string? Model, string? SerialNumber, DateTimeOffset HistoryAsOf, IReadOnlyList<SyncAssetHistoryItem> History);

/// <summary>One timeline event of the asset (the timeline's own summary words; actor = display name).</summary>
public sealed record SyncAssetHistoryItem(DateTimeOffset OccurredAt, string EventType, string Summary, string? ActorName);

/// <summary>A count sheet for an inventory.count holder: NEVER a snapshot, expected or variance figure (K230).</summary>
public sealed record CountSyncRow(string Id, int RowVersion, DateTimeOffset UpdatedAt, string Code, string Storeroom, Guid StoreroomId, Guid SiteId,
    string State, bool Blind, IReadOnlyList<CountSyncLine> Lines) : SyncFlatRow(Id, RowVersion, UpdatedAt);

public sealed record CountSyncLine(Guid Id, Guid PartId, string Part, string PartNumber, Guid BinId, string Bin, int Round);

/// <summary>
/// The parts of the feed only the API composition can assemble (they read other modules' services as the caller): the work
/// order detail of a page of orders, and the lookup rows. Passed by the sync endpoints; the sync service pages and scopes.
/// </summary>
public interface IMobileFeedExtras
{
    Task<IReadOnlyDictionary<Guid, WorkOrderSyncDetail>> WorkOrderDetailsAsync(IReadOnlyList<Guid> workOrderIds, CancellationToken ct);

    Task<IReadOnlyList<SyncFlatRow>> LookupsAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Run 8 W5b: the Asset screen's detail of a page of assets, read as the caller; an asset it may not read is absent.</summary>
    Task<IReadOnlyDictionary<Guid, AssetSyncDetail>> AssetDetailsAsync(IReadOnlyList<Guid> assetIds, CancellationToken ct);
}

/// <summary>
/// GET /mobile/sync/manifest (MR8-13-AC1): the caller's full download scope; parameters only narrow (D28). Run 8 K8-82 (a2, a3):
/// Assets / Counts = the ids of every record the caller's asset / count collection serves (the full collection scope, not narrowed
/// by the parameters); the device fetches every id it lacks through /sync/fetch and removes every id no longer listed.
/// </summary>
public sealed record SyncManifestView(
    DateTimeOffset AsOf, int HorizonDays,
    IReadOnlyList<SyncRecordRow> WorkOrders,
    IReadOnlyList<MarkedDocumentRow> Documents,
    IReadOnlyList<SdsRefRow> Sds,
    IReadOnlyList<Guid> Assets,
    IReadOnlyList<Guid> Counts);

/// <summary>
/// A live offline mark. Run 8 K8-82 (MOB-06): CurrentRevision = the document's current revision number, so the device fetches
/// GET /documents/{id}/revisions/{n}/file.
/// </summary>
public sealed record MarkedDocumentRow(Guid DocumentId, string? Title, int CurrentRevision);

/// <summary>The SDS of a part on a downloaded job (MR8-14-AC4), or a marked part attachment.</summary>
public sealed record SdsRefRow(Guid PartAttachmentId, Guid PartId);

/// <summary>Items are SyncRecordRow (work_order) or a SyncFlatRow (every other collection), serialized by their runtime type.</summary>
public sealed record SyncChangesView(IReadOnlyList<object> Items, string Cursor);

/// <summary>POST /mobile/sync/fetch (MR8-13-AC2): bodies for in-scope ids; out-of-scope = unknown (R8-16).</summary>
public sealed record SyncFetchRequest(string? Collection, IReadOnlyList<Guid>? Ids);

public sealed record SyncFetchView(IReadOnlyList<object> Items);

/// <summary>GET /mobile/sync/catalogue (MR8-13-AC3): parts of ONE of the caller's storerooms.</summary>
public sealed record CataloguePartRow(Guid PartId, string PartNumber, string Description, bool Hazardous,
    decimal OnHand, IReadOnlyList<Guid> Sds)
{
    /// <summary>Only with work_orders.view_costs at the storeroom's site; ABSENT otherwise, never null-rendered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitCostUsd { get; init; }
}

public sealed record CatalogueView(Guid StoreroomId, IReadOnlyList<CataloguePartRow> Items, string? Cursor);

/// <summary>POST /mobile/sync/quarantine (MR8-15, A12, D13): one held envelope. File bytes are never accepted (R8-17).</summary>
/// <param name="UserId">Run 8 K8-66 S4 (additive): the op's author (the partition's user). Recorded ONLY when that person has
/// held a session on this device; otherwise the device owner is recorded and the author marked unverified.</param>
/// <param name="ApplyStatus">Run 8 W6-E (K8-116 (3), MR8-19-AC3, additive): the HTTP status the op was refused with at apply.
/// 403 is recorded as reasonCode forbidden while the user and the device are still active; user_deactivated and device_revoked
/// are checked by the server and keep precedence; any other value (or none) is auth_lost.</param>
public sealed record QuarantineEnvelope(Guid? OpId, string? Kind, string? Method, string? Path, JsonElement? Body,
    DateTimeOffset? OccurredAt, DateTimeOffset? ClientTime, Guid? UserId = null, int? ApplyStatus = null);

public sealed record QuarantineIntakeRequest(IReadOnlyList<QuarantineEnvelope>? Items);

public sealed record QuarantineItemRow(Guid Id, string Kind, string Method, string Path, string ReasonCode,
    string Status, Guid DeviceId, Guid UserId, string? UserName, DateTimeOffset? OccurredAt, DateTimeOffset CreatedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionReason,
    // Run 8 R4b (K8-62(7), additive): WHAT an administrator accepts - the device's name and a short label of the record the entry
    // belongs to (the work order number); never the device secret or the envelope's credential
    string? DeviceName = null, string? RecordLabel = null,
    // Run 8 K8-66 S4 (additive): false when the envelope named an author never seen on this device - the owner is recorded instead
    bool AuthorVerified = true);

public sealed record QuarantineDecisionRequest(string? Reason);

/// <summary>GET /mobile/sync/quarantine (Run 8 W6-E, K8-116 (4), MR8-18-AC3): one of the CALLING device's own held or decided
/// envelopes, metadata only (never the body, the path or a credential). Status held | accepted | rejected; reasonCode
/// user_deactivated | device_revoked | forbidden | out_of_scope | auth_lost; the administrator's reason and time once decided.
/// Run 8 K8-136 F2 (additive): <paramref name="Replayed"/> is true ONLY for an accepted envelope the server replayed through
/// its owning service; an accept of a never-replayed kind (signature, closeout, transition, stock issue: re-entered at the
/// office) is false - the phone never shows it as sent.</summary>
public sealed record DeviceQuarantineRow(Guid Id, string OpId, string Kind, string Status, string ReasonCode,
    string? DecisionReason, DateTimeOffset? DecidedAt, DateTimeOffset CreatedAt, bool Replayed = false);

/// <summary>POST /mobile/sync/conflicts (MOB-09-R8, A14): the app raises a conflict with BOTH values (D11).</summary>
public sealed record RaiseConflictRequest(string? RecordType, Guid? RecordId, string? Field,
    JsonElement? DeviceValue, JsonElement? ServerValue,
    // Run 8 W4a (K8-96 (2)/(4), additive): the technician's "Keep mine" reason (trimmed, at most 500) and the decision taken
    // on the phone: keep_mine (default - open for the planner) | keep_theirs (recorded resolved_server, device value kept)
    string? Reason = null, string? Decision = null);

public sealed record SyncConflictRow(Guid Id, string RecordType, Guid RecordId, string Field,
    JsonElement? DeviceValue, JsonElement? ServerValue, string Status, Guid RaisedBy, string? RaisedByName,
    DateTimeOffset RaisedAt, Guid? ResolvedBy, DateTimeOffset? ResolvedAt, string? ResolutionReason,
    string? WorkOrderNumber = null, // Run 8 R4b (K8-62(7), additive): the number of the work order the record belongs to
    string? DeviceReason = null); // Run 8 W4a (K8-96 (4), additive): the technician's Keep mine reason

/// <summary>
/// GET /mobile/sync/conflicts (Run 8 W4a, K8-96 (3)): the calling DEVICE's own conflicts with their status, the decision
/// (server | device | merged; null while open) and the planner's reason, read by the app after each sync.
/// </summary>
public sealed record DeviceConflictRow(Guid Id, string RecordType, Guid RecordId, string Field,
    JsonElement? DeviceValue, JsonElement? ServerValue, string Status, string? Decision, string? DeviceReason,
    DateTimeOffset RaisedAt, DateTimeOffset? ResolvedAt, string? ResolutionReason, string? WorkOrderNumber);

public sealed record ResolveConflictRequest(string? Choice, string? Reason); // server | device | merged

/// <summary>POST /documents/{id}/offline-mark family (MR8-14, A15).</summary>
public sealed record OfflineMarkRow(Guid Id, Guid? DocumentId, Guid? PartAttachmentId, string MarkedBy,
    DateTimeOffset MarkedAt, DateTimeOffset? RetiredAt);

/// <summary>
/// Replays an ACCEPTED quarantined fact op through its owning service as the ORIGINAL user (D13). Implemented in the
/// API layer, which can reach every owning module; the quarantine service itself never interprets op bodies.
/// </summary>
public interface IQuarantineReplayer
{
    Task<QuarantineReplayOutcome> ReplayAsync(QuarantineReplayItem item, string reason, CancellationToken ct = default);
}

/// <summary>Replayed = the fact now exists under the original user; ReviewedOnly = never replayed (D13: signatures,
/// closeout, transitions, stock issues - and fact kinds whose mobile capture arrives in a later round, K8 fork).</summary>
public enum QuarantineReplayOutcome { Replayed, ReviewedOnly }

public sealed record QuarantineReplayItem(Guid ItemId, string OpKind, string Method, string Path, string? BodyJson,
    Guid OriginalUserId, DateTimeOffset? OccurredAt);
