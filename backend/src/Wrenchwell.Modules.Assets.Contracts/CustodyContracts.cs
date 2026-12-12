namespace Wrenchwell.Modules.Assets.Contracts;

// ---------- custody (AST-30, INV-29; FunctionalSpec_Wrenchwell_Custody_v1, decision D12) ----------

public static class CustodyStatuses
{
    public const string Out = "out";
    public const string Returned = "returned";
}

/// <summary>Stable error codes of the custody routes (spec section 9, "Error codes").</summary>
public static class CustodyCodes
{
    public const string AlreadyOut = "custody_already_out";
    public const string NotPortable = "custody_not_portable";
    public const string AssetUnavailable = "custody_asset_unavailable";
    public const string NotOpen = "custody_not_open";
    public const string DueInPast = "custody_due_in_past";
    public const string DueTooFar = "custody_due_too_far";
    public const string ConditionInvalid = "custody_condition_invalid";
    public const string ReasonRequired = "custody_reason_required";
    public const string HolderInvalid = "custody_holder_invalid";
    public const string Forbidden = "custody_forbidden";
    public const string AssetCheckedOut = "asset_checked_out";
    public const string ClassHasOpenCustody = "class_has_open_custody";
}

/// <summary>One custody record as the screens show it. HolderName is shown to holders of custody.view at the site only.</summary>
public sealed record CustodyRecordView(
    Guid Id,
    Guid AssetId,
    string AssetShortCode,
    string AssetTag,
    string AssetName,
    string ClassName,
    Guid SiteId,
    string SiteName,
    string SiteTimeZone,
    Guid HolderUserId,
    string? HolderName,
    Guid CheckedOutBy,
    string? CheckedOutByName,
    DateTimeOffset CheckedOutAt,
    DateTimeOffset DueBackAt,
    string ConditionOut,
    string? ConditionOutNote,
    string Status,
    bool Overdue,
    DateTimeOffset? OverdueFlaggedAt,
    int? DaysOverdue,
    DateTimeOffset? CheckedInAt,
    Guid? CheckedInBy,
    string? CheckedInByName,
    string? ConditionIn,
    string? ConditionInNote,
    string? ReturnReason,
    bool? OutOfServiceSet,
    bool Mine,
    bool CanCheckIn,
    bool CanChangeDue,
    int RowVersion);

public sealed record CustodyPage(IReadOnlyList<CustodyRecordView> Items, int Total, int PageNumber, int PageSize);

public sealed record CustodyQuery(
    string? Status,
    bool? Mine,
    Guid? HolderId,
    Guid? AssetId,
    Guid? SiteId,
    Guid? ClassId,
    bool? ToolsOnly,
    DateTimeOffset? DueBefore,
    int? Page,
    int? PageSize,
    string? Sort,
    string? Dir = null);

public sealed record CustodyAssetSummary(Guid Id, string ShortCode, string Tag, string Name, string ClassName, Guid SiteId, string SiteName, string SiteTimeZone, string LocationName, string Status);

/// <summary>The scan landing (GET /custody/lookup): the asset, whether it can be checked out now, and its open record.</summary>
public sealed record CustodyLookup(
    CustodyAssetSummary Asset,
    bool Portable,
    bool Available,
    string? Reason,
    CustodyRecordView? OpenRecord,
    DateTimeOffset DefaultDueBackAt,
    DateTimeOffset MaxDueBackAt,
    bool CanCheckOutForOthers);

public sealed record AssetCustodyView(bool Portable, CustodyRecordView? Current, IReadOnlyList<CustodyRecordView> History);

/// <summary>The "Out" marker on the asset detail (visible to anyone who can view the asset; the holder only with custody.view).</summary>
public sealed record AssetCustodyMarker(bool CheckedOut, bool Overdue, DateTimeOffset CheckedOutAt, DateTimeOffset DueBackAt, string? HolderName, Guid RecordId);

public sealed record CustodyCondition(Guid Id, string Code, string Label);

/// <summary>Run 12 R4 (SAF-36-AC3, F505, F775): <see cref="AcknowledgmentReason"/> answers a qualification warning of the holder (never a block).</summary>
public sealed record CheckOutRequest(Guid? AssetId, Guid? HolderUserId, DateTimeOffset? DueBackAt, string? ConditionOut, string? ConditionOutNote,
    string? AcknowledgmentReason = null);

public sealed record CheckInRequest(string? ConditionIn, string? ConditionInNote, bool? SetOutOfService, string? ReturnReason, int RowVersion);

public sealed record ChangeDueRequest(DateTimeOffset? DueBackAt, string? Reason, int RowVersion);
