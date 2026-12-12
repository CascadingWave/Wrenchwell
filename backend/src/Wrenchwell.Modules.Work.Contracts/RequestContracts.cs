using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- staff and signed-in requests (R2a contract section 3 "Staff") ----------

/// <summary>A caller recorded by staff (T3): any of name, email, phone. The email never reaches the audit trail in clear.</summary>
public sealed record EnteredFor(string? Name, string? Email, string? Phone);

/// <summary>POST /requests (T2 signed-in, T3 staff-entered when <see cref="EnteredFor"/> is given). <see cref="Id"/> is an optional client UUIDv7.</summary>
public sealed record CreateRequest(
    Guid? Id,
    Guid? SiteId,
    Guid? LocationId,
    Guid? AssetId,
    string? Description,
    string? SuggestedUrgency,
    bool? SafetyConcern,
    EnteredFor? EnteredFor,
    Guid? CategoryId = null,
    JsonObject? CustomValues = null,
    bool? DefectReport = null, // Run 13 R2 (FL11, FLT-34): a staff defect report on an asset becomes a pack record at submit (the intake target's setting)
    string? DefectGroupCode = null);

/// <summary>An attachment as staff see it: never the original file name; held files (pending_scan) have no download.</summary>
public sealed record RequestAttachmentView(Guid Id, Guid FileId, int Ordinal, string SniffedType, long SizeBytes, string ScanStatus, bool Held, bool Photo = false);

/// <summary>
/// The request as the caller may see it. The contact email is omitted (not only hidden) for a caller without
/// requests.triage; there are no cost or rate fields (R-15).
/// </summary>
public sealed record RequestView(
    Guid Id,
    string ReferenceCode,
    string Status,
    string StatusLabel,
    string Source,
    Guid SiteId,
    string SiteName,
    Guid LocationId,
    string LocationLabel,
    Guid? AssetId,
    string? AssetName,
    string Description,
    string SubmittedDescription,
    string SuggestedUrgency,
    bool SafetyFlag,
    string RequesterKind,
    Guid? RequesterUserId,
    string? RequesterName,
    string? ContactName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ContactEmail,
    bool? ContactVerified,
    string? HeldReason,
    DateTimeOffset SubmittedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RequestAttachmentView> Attachments,
    int RowVersion,
    RequestCategoryValues? Category = null,
    RequestTeamRef? RoutedTeam = null,
    string? RoutingReason = null,
    int AgeDays = 0,
    IReadOnlyList<RequestHistoryEntry>? History = null,
    IReadOnlyList<CommentView>? Comments = null,
    IReadOnlyList<string>? AllowedActions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ConvertedWorkOrderId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RequestWorkOrderRef? WorkOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DeclineReasonId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeclineReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeclineReasonText = null,
    RequestTriageInfo? Triage = null,
    // Run 12 R6 screens (SAF-67, F1006): the incident a request was converted to, only for a staff reader who sees that incident by its detail rule
    // (IPackRecordSubjectGate); absent for everyone else (the requester, a reader without the incident view), so its existence is never named
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ConvertedIncidentId = null);

/// <summary>R2b (F36): the category of a request at the form version it was captured under, with the captured values.</summary>
public sealed record RequestCategoryValues(Guid Id, string Name, bool Active, int Version, IReadOnlyList<CategoryFieldView> Fields, JsonObject Values);

/// <summary>R2b (F34, F36): the team a request was routed to.</summary>
public sealed record RequestTeamRef(Guid Id, string Name, bool Active);

/// <summary>R2b (F36): one status history row of a request (History tab).</summary>
public sealed record RequestHistoryEntry(string? From, string To, string Transition, string ActorKind, string? ActorName, DateTimeOffset At, string? Reason);

/// <summary>
/// One row of the triage queue / My requests (spec 8.1, contract "Queue"). No cost or rate fields (R-15); the requester is
/// the signed-in person's name or the contact name.
/// </summary>
public sealed record RequestListItem(
    Guid Id,
    string ReferenceCode,
    string Status,
    string StatusLabel,
    DateTimeOffset SubmittedAt,
    Guid SiteId,
    Guid LocationId,
    string LocationLabel,
    bool SafetyFlag,
    string Source,
    string Description,
    string SiteName,
    string? AssetName,
    Guid? CategoryId,
    string? CategoryName,
    string SuggestedUrgency,
    string? RequesterName,
    int AgeDays,
    Guid? RoutedTeamId,
    string? RoutedTeamName);

/// <summary>Counts per queue tab (with the same filters). <see cref="Spam"/> is omitted for a caller without requests.spam or administer.</summary>
public sealed record RequestQueueCounts(
    int NeedsTriage,
    int Held,
    int NeedsInformation,
    int Closed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Spam);

public sealed record RequestPage(IReadOnlyList<RequestListItem> Items, int Total, int Page, int PageSize, RequestQueueCounts? Counts = null, string? Tab = null);

/// <summary>GET /requests/lookups: the add form's sites and open locations where the caller holds requests.create.</summary>
public sealed record RequestLookupLocation(Guid Id, Guid SiteId, string Label);

/// <summary>R3a (frontend builder): <see cref="DeclineReasons"/> are the active values of the "Request decline reason" list.</summary>
public sealed record RequestLookups(IReadOnlyList<LookupSite> Sites, IReadOnlyList<RequestLookupLocation> Locations, IReadOnlyList<LookupCategory> Categories,
    IReadOnlyList<LookupValue>? DeclineReasons = null);

/// <summary>
/// GET /requests (spec 8.1, contract "Queue"). <see cref="Tab"/>: needs_triage (default), held, needs_information, closed, spam.
/// <see cref="Mine"/>: only the caller's own requests, any status (My requests).
/// </summary>
public sealed record RequestQuery(
    string? Status,
    Guid? SiteId,
    int? Page,
    int? PageSize,
    string? Tab = null,
    Guid? LocationId = null,
    Guid? CategoryId = null,
    bool? Safety = null,
    string? Source = null,
    bool? MyTeams = null,
    string? Q = null,
    bool? Mine = null);

// ---------- public intake (R2a contract section 3 "Public") ----------

public sealed record PublicLocation(Guid Id, string Label);

/// <summary>GET /public/intake/{token}/form: what an anonymous person sees before submit (spec 7.1, 7.2). No tenant name.</summary>
public sealed record PublicForm(
    string Status,
    string? EmergencyNotice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SiteName,
    IReadOnlyList<PublicLocation> Locations,
    bool PhotosAccepted,
    int MaxPhotos,
    int MaxPhotoMb,
    string FormToken,
    IReadOnlyList<LookupCategory>? Categories = null) { public override string ToString() => "PublicForm { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>POST /public/intake/{token}/requests. <see cref="Website"/> is the honeypot and must be empty.</summary>
public sealed record PublicSubmission(
    string? FormToken,
    string? Website,
    Guid? LocationId,
    string? AssetCode,
    string? Description,
    string? SuggestedUrgency,
    bool? SafetyConcern,
    string? ContactName,
    string? ContactEmail,
    string? ContactPhone,
    IReadOnlyList<Guid>? AttachmentIds,
    Guid? CategoryId = null,
    JsonObject? CustomValues = null) { public override string ToString() => "PublicSubmission { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>
/// SF-19: an in-scope, not retired asset found through a link (short code or tag). R3a (WRQ-15-AC2, R-2): when the asset has
/// an open report, <see cref="OpenReports"/> is the fixed capped text only (no count beyond "1 or more", no detail).
/// </summary>
public sealed record PublicAsset(Guid AssetId, string Label, Guid LocationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OpenReports = null);

public sealed record ConfirmBody(string? Token) { public override string ToString() => "ConfirmBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

public sealed record ConfirmResult(string ReferenceCode, string Status, bool AlreadyConfirmed);

public sealed record StatusBody(string? Code, string? Token) { public override string ToString() => "StatusBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>F29: requester-visible fields only (spec 7.6; R2a read-only).</summary>
public sealed record PublicStatusView(string ReferenceCode, string Status, string StatusLabel, DateTimeOffset SubmittedAt, string LocationLabel, string Description, DateTimeOffset LastUpdate,
    IReadOnlyList<PublicComment>? Comments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeclineReason = null,
    IReadOnlyList<string>? Actions = null);

// ---------- intake links (R2a contract section 3 "Admin") ----------

public sealed record SaveIntakeLink(
    Guid? SiteId,
    string? Label,
    Guid? ScopeLocationId,
    string? EmergencyNotice,
    bool? ShowSiteName,
    bool? HoldUnknownContacts,
    DateTimeOffset? ExpiresAt,
    int? RowVersion,
    int? RatePerIpHour = null,
    int? RatePerLinkHour = null,
    int? RatePerContactDay = null,
    int? SafetyBypassPerLinkHour = null,
    int? SafetyBypassPerContactDay = null);

/// <summary>Allowed ranges of a link's own public-intake limits (Requests spec section 6; null = the requests.intake rule value).</summary>
public static class IntakeLinkLimitRanges
{
    public const int PerIpHourMax = 100;
    public const int PerLinkHourMax = 1000;
    public const int PerContactDayMax = 50;
    public const int SafetyBypassPerLinkHourMax = 50;
    public const int SafetyBypassPerContactDayMax = 20;

    /// <summary>Run 3 R7b (F137): the product range of the rule value intake.rotation_grace_days_max (the value in force is held to it).</summary>
    public const int GraceDaysMaxFloor = 1;

    /// <summary>Run 3 R7b (F137): see <see cref="GraceDaysMaxFloor"/>.</summary>
    public const int GraceDaysMaxCeiling = 90;
}

public sealed record LinkActionBody(int? RowVersion, int? GraceDays, string? Reason, DateTimeOffset? ExpiresAt);

public sealed record ReviewersBody(IReadOnlyList<Guid>? Designated, IReadOnlyList<Guid>? Fallback, int? RowVersion);

public sealed record IntakeReviewerView(Guid UserId, string Name, string Kind, bool Eligible);

public sealed record IntakeLinkView(
    Guid Id,
    Guid SiteId,
    string SiteName,
    string Label,
    string Status,
    DateTimeOffset? ExpiresAt,
    Guid ScopeLocationId,
    string ScopeLabel,
    string? EmergencyNotice,
    bool ShowSiteName,
    bool HoldUnknownContacts,
    Guid? RotatedFromId,
    DateTimeOffset? RetiredAt,
    DateTimeOffset? GraceUntil,
    IReadOnlyList<IntakeReviewerView> Reviewers,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion,
    int? RatePerIpHour = null,
    int? RatePerLinkHour = null,
    int? RatePerContactDay = null,
    int? SafetyBypassPerLinkHour = null,
    int? SafetyBypassPerContactDay = null);

/// <summary>The create or rotate answer: the plain token and URL exist only here (and once in GET /qr right after).</summary>
public sealed record IntakeLinkIssued(IntakeLinkView Link, string Token, string Url) { public override string ToString() => "IntakeLinkIssued { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>A refusal of the public intake that answers 429 with Retry-After (per-contact and safety bypass limits, counted in the service).</summary>
public sealed class IntakeLimitException(TimeSpan retryAfter) : DomainException("Too many reports have been sent. Try again later.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;

    public override int Status => StatusCodes429;

    public override string ProblemType => "urn:wrenchwell:problem:rate-limited";

    public override string Title => "Too many requests";

    public override string? Code => RequestCodes.RateLimited;

    private const int StatusCodes429 = 429;
}
