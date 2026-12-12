namespace Wrenchwell.Modules.Assets.Contracts;

/// <summary>The fixed asset statuses (AST-15; CHECK-constrained in app.asset, PDM D-10).</summary>
public static class AssetStatuses
{
    public const string InService = "in_service";
    public const string OutOfService = "out_of_service";
    public const string Standby = "standby";
    public const string Mothballed = "mothballed"; // Run 9 R5 (PEN-38, D17): an idle asset with a review date; never downtime
    public const string Retired = "retired";
    public const string Disposed = "disposed";

    public static readonly string[] Operating = [InService, OutOfService, Standby, Mothballed];
    public static readonly string[] All = [InService, OutOfService, Standby, Mothballed, Retired, Disposed];

    /// <summary>PEN-38-AC3: the idle statuses (the idle list and the detail's idle-since).</summary>
    public static readonly string[] Idle = [Standby, Mothballed];

    public static bool IsLive(string status) => status is not (Retired or Disposed);
}

/// <summary>Warning codes the create and edit checks raise (AST-02, AST-05, AST-06, AST-18). Warnings never block once acknowledged.</summary>
public static class AssetWarningCodes
{
    public const string DuplicateSerial = "duplicate_serial";
    public const string SimilarName = "similar_name";
    public const string NamingConvention = "naming_convention";
    public const string ParentInOtherLocation = "parent_other_location";
    public const string PurchaseAfterInstall = "purchase_after_install";
    public const string TagReuse = "tag_reuse";
}

// ---------- browser (scr-ast-asset-list, AST-04) ----------

public sealed record AssetQuery(
    Guid? LocationId,
    bool IncludeBelow,
    string? Search,
    Guid? ClassId,
    string? Status,
    Guid? CriticalityLevelId,
    bool? SafetyCritical,
    Guid? SiteId,
    string? PackFlag,
    bool ShowRetired,
    int Page,
    int PageSize,
    Wrenchwell.SharedKernel.SortRequest? Sort = null,
    bool? CheckedOut = null,
    string? Attr = null); // Run 15 R7 (FDA-34, spec 4.4): attr=<code>:<value>[,<code>:<value>] (at most 2), the value in force today

public sealed record AssetListItem(
    Guid Id,
    string ShortCode,
    string Tag,
    string Name,
    Guid ClassId,
    string ClassName,
    Guid LocationId,
    string LocationPath,
    string Status,
    string? CriticalityLabel,
    bool SafetyCritical,
    bool NeedsCompletion,
    bool IsCatchAll,
    IReadOnlyList<string> PackFlags,
    string? MatchedOldTag,
    bool CheckedOut = false,
    bool CustodyOverdue = false)
{
    /// <summary>Run 15 R7 (FDA-34): the values in force of the attributes the list was filtered by (code to value); null without an attr filter.</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }
}

public sealed record AssetPage(IReadOnlyList<AssetListItem> Items, int Total, int PageNumber, int PageSize, bool AnyAssets);

/// <summary>One node of the browser's location tree with the count of visible live assets in its subtree.</summary>
public sealed record BrowseLocation(Guid Id, Guid? ParentId, string Name, string? ShortCode, bool IsSite, string Status, bool HasChildren, int AssetCount);

// ---------- lookups for forms and filters ----------

public sealed record LookupItem(Guid Id, string Label, bool Active, string? Detail = null);

public sealed record LocationOption(Guid Id, string Path, Guid SiteId, bool Open);

public sealed record PackFlagOption(string Code, string Name, string Meaning, string PackCode);

public sealed record AssetLookups(
    IReadOnlyList<LookupItem> Classes,
    IReadOnlyList<LookupItem> CriticalityLevels,
    IReadOnlyList<LookupItem> Sites,
    IReadOnlyList<LocationOption> Locations,
    IReadOnlyList<LookupItem> OutOfServiceReasons,
    IReadOnlyList<LookupItem> RetirementReasons,
    IReadOnlyList<LookupItem> TransferReasons,
    IReadOnlyList<PackFlagOption> PackFlags,
    IReadOnlyList<LookupItem> Roles,
    bool CanCreate,
    bool CanEdit,
    bool CanAdminister,
    IReadOnlyList<LookupItem>? HoldReasons = null); // Run 9 R5 (PEN-37): the "Hold reason" list (code = a clearance rule's template code)

// ---------- create / edit (scr-ast-asset-add, scr-ast-asset-detail) ----------

/// <summary>
/// Create request. Id is optional: a client-generated UUIDv7 makes the create idempotent (PDM Decision 1): the same
/// payload replays the original result, a different payload under the same id is a conflict.
/// </summary>
public sealed record CreateAsset(
    Guid? Id,
    string? Name,
    Guid? ClassId,
    Guid? LocationId,
    Guid? ParentAssetId,
    string? Tag,
    string? Description,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    Guid? CriticalityLevelId,
    bool SafetyCritical,
    DateOnly? InstallDate,
    DateOnly? PurchaseDate,
    decimal? PurchaseCost,
    decimal? ReplacementValue,
    string? SupplierName,
    bool CatchAll,
    bool QuickCreate,
    IReadOnlyList<string>? AcknowledgedWarnings,
    DateTimeOffset? ClientTime,
    string? DeviceId,
    // R5c (AST-09 S2): class field values; a class field not listed gets the class default
    IReadOnlyList<CustomFieldInput>? CustomFields = null,
    // Run 13 R1 (FLT-12, 13): attribute values saved with the asset (effective from the save date), checked by the class rules
    IReadOnlyList<AssetAttributeInput>? Attributes = null);

public sealed record UpdateAsset(
    string? Name,
    Guid? ClassId,
    Guid? ParentAssetId,
    string? Description,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    Guid? CriticalityLevelId,
    bool SafetyCritical,
    DateOnly? InstallDate,
    DateOnly? PurchaseDate,
    decimal? PurchaseCost,
    decimal? ReplacementValue,
    string? SupplierName,
    bool MarkComplete,
    IReadOnlyList<string>? AcknowledgedWarnings,
    int RowVersion,
    // Run 13 R1 (FLT-12, 13, 56): attribute values of the edit (effective from the save date) and the reason of a protected field change
    IReadOnlyList<AssetAttributeInput>? Attributes = null,
    string? Reason = null);

public sealed record AssetWarning(string Code, string Field, string Message, Guid? RelatedAssetId, string? RelatedShortCode);

public sealed record AssetCheckResult(IReadOnlyList<AssetWarning> Warnings);

public sealed record CreatedAsset(Guid Id, string ShortCode, bool Replayed)
{
    /// <summary>Run 13b R3 (HCF-30, F1517): the value check findings of the saved asset (derived on read, never stored; empty when none).</summary>
    public IReadOnlyList<ValueCheckFinding> ValueCheckFindings { get; init; } = [];
}

public sealed record ChangeTag(string? Tag, string? Reason, int RowVersion);

/// <summary>
/// Run 9 R5 (PEN-38): <see cref="MothballIntervalDays"/> is required (above 0) for a move to mothballed and stored on its status event.
/// Run 12 R4 (SAF-60): <see cref="IdleSince"/> is the site-local date the asset became idle on a move to standby or mothballed (default today, never later).
/// </summary>
public sealed record ChangeStatus(string? Status, Guid? ReasonValueId, string? ReasonText, DateTimeOffset? EffectiveAt, string? BackdateReason, int RowVersion,
    int? MothballIntervalDays = null, DateOnly? IdleSince = null, string? OverdueRegulatedReason = null, // Run 13 R3 (FLT-42): the warn-mode reason of a return
    IReadOnlyList<string>? Confirmations = null); // Run 14 R3 (spec 2.4): the codes of the class's status_confirmations the person confirms

/// <summary>Children: "block" (default; refused while active children exist), "retire" (retire them too), "detach" (make them top level).</summary>
public sealed record RetireAsset(Guid? ReasonValueId, string? ReasonText, DateTimeOffset? EffectiveAt, string? BackdateReason, string? Children, int RowVersion);

public sealed record ReactivateAsset(string? Reason, string? NewTag, int RowVersion, string? OverdueRegulatedReason = null); // Run 13 Gate 4 (CS13-2): the FLT-42 warn-mode reason

public sealed record DisposeAsset(DateOnly? DisposalDate, string? DisposalMethod, decimal? DisposalValue, Guid? ReasonValueId, string? ReasonText, int RowVersion);

public sealed record SetPackFlag(string? Code, string? Note);

/// <summary>Run 15 R5 (FDA-05, spec Pack D R5 4.2): the optional body of a flag clear; the note is required (3 to 500) for a reason_required flag.</summary>
public sealed record ClearPackFlag(string? Note);

/// <summary>
/// Run 15 R5 (FDA-06, spec Pack D R5 4.2): told after a person's successful pack flag set or clear, in the same unit of work (never on a
/// refusal). A pack module implements it for the flags it knows; core code names no flag. <paramref name="flagAssignmentId"/> is the
/// asset_pack_flag row set or cleared (a dedupe key for a notice). An observer never blocks the flag change: its failure is logged.
/// </summary>
public interface IAssetFlagObserver
{
    Task OnFlagChangedAsync(Guid assetId, Guid siteId, string flagCode, bool set, Guid flagAssignmentId, CancellationToken ct = default);
}

/// <summary>
/// Run 15 G4 (CR1-2; REC-46): the "Controlled document type" value ids the caller may not read (the restricted register document types while
/// the regulated_records pack is on and the caller holds none of the protected roles; empty: nothing restricted). Other modules (the mobile
/// offline-mark path) read it so a restricted document is never offered anywhere (unknown-id 404, absent from lists).
/// </summary>
public interface IRestrictedDocumentTypes
{
    Task<IReadOnlyCollection<Guid>> HiddenTypeValueIdsAsync(CancellationToken ct);
}

/// <summary>Run 15 R5 (FDA-05, spec Pack D R5 4.2): a flag whose content item says reason_required needs a note of 3 to 500 characters on set and clear.</summary>
public static class PackFlagReasons
{
    public const string ReasonRequiredCode = "flag_reason_required";
    public const string ContentKey = "reason_required";
    public const int Min = 3;
    public const int Max = 500;
    public const string Message = "Give a reason of 3 to 500 characters for this flag change.";
}

public sealed record SetDowntimeRate(decimal? RatePerHour, string? Note);

// ---------- detail ----------

public sealed record AssetRef(Guid Id, string ShortCode, string Tag, string Name, string Status, Guid LocationId, string LocationPath);

public sealed record TagHistoryRow(string Tag, DateTimeOffset ValidFrom, DateTimeOffset? ValidTo, string ChangeReason, string ChangedByName);

public sealed record StatusEventRow(
    Guid Id,
    string FromStatus,
    string ToStatus,
    string? Reason,
    DateTimeOffset EffectiveAt,
    DateTimeOffset RecordedAt,
    string? BackdateReason,
    string ByName,
    string LocationPathAtTime);

/// <summary>One out-of-service interval derived from two status events (AST-15 S2); End null means still out of service.</summary>
public sealed record DowntimeInterval(DateTimeOffset Start, DateTimeOffset? End, decimal? Hours, string? Reason);

public sealed record PackFlagRow(string Code, string Name, string Meaning, string? Note, DateTimeOffset SetAt, string SetByName);

public sealed record DowntimeRateView(decimal? AssetRate, DateOnly? AssetRateFrom, decimal? ClassRate, decimal? EffectiveRate, string? EffectiveSource, IReadOnlyList<DowntimeRateHistoryRow> History);

public sealed record DowntimeRateHistoryRow(decimal RatePerHour, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string? Note, string ByName);

public sealed record RestrictionInfo(bool Restricted, IReadOnlyList<string> RoleNames, bool UserHoldsRole, string? Reason);

public sealed record AssetTransferRow(Guid Id, string Reference, string FromPath, string ToPath, string Status, DateTimeOffset RequestedAt, DateTimeOffset? EffectiveAt);

public sealed record DataQualityRow(Guid Id, string Kind, DateTimeOffset DetectedAt, string Status, string? StatusReason);

public sealed record AssetPermissions(bool CanEdit, bool CanChangeStatus, bool CanRetire, bool CanDispose, bool CanRequestTransfer, bool CanSetRate, bool CanSetFlags, bool CanReactivate, string? ReadOnlyReason);

public sealed record AssetDetail(
    Guid Id,
    string ShortCode,
    string Tag,
    string Name,
    string? Description,
    Guid ClassId,
    string ClassName,
    string? NamingConvention,
    Guid LocationId,
    string LocationPath,
    Guid SiteId,
    string SiteName,
    string SiteTimeZone,
    AssetRef? Parent,
    IReadOnlyList<AssetRef> Children,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    Guid? CriticalityLevelId,
    string? CriticalityLabel,
    string? CriticalityConsequence,
    bool SafetyCritical,
    string Status,
    string? OutOfServiceReason,
    DateTimeOffset? OutOfServiceSince,
    DateTimeOffset? RetiredAt,
    string? RetiredByName,
    string? RetirementReason,
    DateOnly? DisposalDate,
    string? DisposalMethod,
    decimal? DisposalValue,
    DateOnly? InstallDate,
    DateOnly? PurchaseDate,
    decimal? PurchaseCost,
    decimal? ReplacementValue,
    string? SupplierName,
    bool IsCatchAll,
    bool NeedsCompletion,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    DateTimeOffset UpdatedAt,
    string UpdatedByName,
    int RowVersion,
    IReadOnlyList<TagHistoryRow> TagHistory,
    IReadOnlyList<StatusEventRow> StatusHistory,
    IReadOnlyList<DowntimeInterval> Downtime,
    decimal TotalDowntimeHours,
    IReadOnlyList<PackFlagRow> PackFlags,
    IReadOnlyList<PackFlagOption> AvailablePackFlags,
    DowntimeRateView DowntimeRate,
    RestrictionInfo Restriction,
    IReadOnlyList<AssetTransferRow> Transfers,
    IReadOnlyList<DataQualityRow> DataQuality,
    AssetPermissions Permissions,
    bool IsPortable = false,
    AssetCustodyMarker? Custody = null,
    bool MeasuringInstrument = false,
    string? CalibrationStatus = null,
    bool CanRequestPacket = false,
    IReadOnlyList<AssetHoldView>? Holds = null, // Run 9 R5 (PEN-37, T8): the open holds of the asset and the instant they were read (asOf)
    DateTimeOffset? AsOf = null,
    DateOnly? MothballReviewOn = null, // Run 9 R5 (PEN-38): the review date of a mothballed asset, the site-local day an idle status began and its age
    DateOnly? IdleSince = null,
    int? IdleDays = null,
    // Run 14 R3 (spec 2.4, 8 screen 6): the class content the status dialog shows (status_confirmations; the mothball interval default)
    IReadOnlyList<ClassStatusConfirmation>? StatusConfirmations = null,
    int? MothballIntervalDays = null,
    // Run 13b R2 (HR13, HCF-26): the non-blocking prompts of a move to out of service (open an impairment record?); absent on every other read
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<Wrenchwell.SharedKernel.ShutdownPromptView>? Prompts = null) // Run 6 R4b K330: the server decision behind "Request audit packet" (records.export on all sites + reports.export). Run 5 R4 (K227, INV-30): the measuring instrument flag and its calibration status (current, due_soon, overdue, never)

{
    /// <summary>Run 13b R3 (HCF-30, F1517): the value check findings of the asset (derived on read, never stored; empty when none).</summary>
    public IReadOnlyList<ValueCheckFinding> ValueCheckFindings { get; init; } = [];
}

// ---------- transfers (AST-17) ----------

public sealed record RequestTransfer(Guid? AssetId, Guid? ToLocationId, Guid? ReasonValueId, string? ReasonText, bool ChildrenFollow);

public sealed record TransferDecision(string? Reason, int RowVersion);

public sealed record TransferQuery(string? Status, Guid? SiteId, bool AwaitingMe, Guid? AssetId, int Page, int PageSize, Wrenchwell.SharedKernel.SortRequest? Sort = null);

public sealed record TransferListItem(
    Guid Id,
    string Reference,
    Guid AssetId,
    string AssetLabel,
    string FromPath,
    string ToPath,
    string RequesterName,
    string Status,
    DateTimeOffset RequestedAt,
    DateTimeOffset? EffectiveAt,
    bool FollowedParent);

public sealed record TransferPage(IReadOnlyList<TransferListItem> Items, int Total, int PageNumber, int PageSize, int AwaitingMeCount, bool AnyTransfers);

public sealed record TransferHistoryRow(DateTimeOffset At, string Action, string ByName, string? Reason);

public sealed record TransferDetail(
    Guid Id,
    string Reference,
    AssetRef Asset,
    Guid FromLocationId,
    string FromPath,
    Guid ToLocationId,
    string ToPath,
    bool CrossSite,
    string Reason,
    bool ChildrenFollow,
    IReadOnlyList<AssetRef> Children,
    Guid RequestedById,
    string RequesterName,
    DateTimeOffset RequestedAt,
    string Status,
    string? Decision,
    string? ApproverName,
    DateTimeOffset? DecidedAt,
    DateTimeOffset? EffectiveAt,
    int RowVersion,
    bool CanApprove,
    bool CanComplete,
    bool CanCancel,
    string? ApproveUnavailableReason,
    IReadOnlyList<TransferHistoryRow> History);

public sealed record CreatedTransfer(Guid Id, string Reference);

// ---------- data quality (scr-ast-dq-list) ----------

public sealed record DataQualityQuery(string? Kind, string? Status, int Page, int PageSize, Wrenchwell.SharedKernel.SortRequest? Sort = null);

public sealed record DataQualityListItem(
    Guid Id,
    string Kind,
    string SubjectType,
    Guid SubjectId,
    string SubjectLabel,
    DateTimeOffset DetectedAt,
    string DetectedBy,
    string Status,
    string? StatusReason,
    int RowVersion);

public sealed record DataQualityPage(IReadOnlyList<DataQualityListItem> Items, int Total, int PageNumber, int PageSize, bool AnyItems, bool CanEdit);

public sealed record DataQualityAction(string? Reason, int RowVersion);

// ---------- edit restrictions (ref-ast-edit-restrictions, AST-26) ----------

public sealed record RestrictionView(
    Guid Id,
    string AppliesTo,
    Guid TargetId,
    string TargetLabel,
    IReadOnlyList<LookupItem> Roles,
    string? Reason,
    bool Active,
    DateTimeOffset CreatedAt,
    string CreatedByName,
    int RowVersion);

public sealed record SaveRestriction(string? AppliesTo, Guid? TargetId, IReadOnlyList<Guid>? RoleIds, string? Reason);

public sealed record SetRestrictionRoles(IReadOnlyList<Guid>? RoleIds, int RowVersion);

public sealed record DeactivateRestriction(string? Reason, int RowVersion);

/// <summary>
/// Run 3 R5a (F69, D14; WOM-19): an asset status change recorded from a work order. <see cref="Down"/> true = out of service with
/// a reason of the "Out-of-service reason" list; false = back in service. <see cref="EffectiveAt"/> null = now; a past time needs
/// <see cref="BackdateReason"/> (the asset's own back-dating rule).
/// Run 3 R6a (F101): <see cref="Source"/> out_of_service for an out-of-service episode of the order (null = work_order); a return to
/// service of an open episode carries <see cref="SignoffRef"/>, the sign-off signature (without it the up is refused 409 signoff_required).
/// </summary>
public sealed record WorkOrderStatusChange(Guid AssetId, Guid WorkOrderId, bool Down, Guid? ReasonValueId, DateTimeOffset? EffectiveAt, string? BackdateReason,
    string? Source = null, Guid? SignoffRef = null,
    Guid? Id = null, // Run 8 MR8-10 (D10): optional client UUIDv7 id of the status event (validated and replay-checked by the caller)
    string? OverdueRegulatedReason = null); // Run 13 Gate 4 (CS13-2): the FLT-42 warn-mode reason of a back up without a sign-off

public sealed record WorkOrderStatusResult(Guid EventId, string Status);

/// <summary>
/// Run 3 R5a (F69): the narrow asset status path beside ChangeStatusAsync for downtime recorded on a work order. It writes the
/// app.asset_status_event row with source work_order and the order id through the asset module's own status rules (reason list,
/// effective time, back-dating) and its audit event. The caller (the work order service) has already authorized the person
/// through the order (work_orders.execute or work_orders.edit at the order's site, the asset on the order): this path is the
/// only one where a work order permission changes an asset's status, and it never edits anything else of the asset.
/// </summary>
public interface IWorkOrderDowntime
{
    Task<WorkOrderStatusResult> RecordAsync(WorkOrderStatusChange change, CancellationToken ct = default);
}

/// <summary>Run 9 R4 (PEN-39; Addendum D18): the refusal of a pack flag change by a non-person actor (three segments, event catalog).</summary>
public static class AssetR4Events
{
    public const string PackFlagRefused = "assets.packflag.refused";
}

/// <summary>Run 9 R4 (D18): a flag registered for locations cannot be set on an asset.</summary>
public static class AssetR4Codes
{
    public const string FlagNotForAsset = "flag_not_for_asset";
}
