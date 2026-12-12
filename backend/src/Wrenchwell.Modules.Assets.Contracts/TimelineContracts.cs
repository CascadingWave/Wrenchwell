namespace Wrenchwell.Modules.Assets.Contracts;

/// <summary>
/// Timeline (AST-25, AST-03): a query, not a table. Every module that has history for an asset registers a read-only
/// source; the timeline service asks each registered source for its events in the requested scope, merges them by
/// occurred_at (ties by recorded_at) and pages the result. Later modules (work orders, inspections, meters, documents)
/// add a source by registering another <see cref="ITimelineSource"/> in DI; nothing here changes.
/// </summary>
public interface ITimelineSource
{
    /// <summary>The event type this source returns (one of <see cref="TimelineEventTypes"/>, or a later module's own code).</summary>
    string EventType { get; }

    /// <summary>
    /// The source's events in scope, newest first, at most <paramref name="take"/> rows. The source applies the scope
    /// (asset set or location subtree, tree basis), the date range and the viewer's site scope itself.
    /// </summary>
    Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope scope, int take, CancellationToken ct = default);
}

/// <summary>One event as every source returns it (Consult_Anil_Raman s7).</summary>
public sealed record TimelineEvent(
    string EventType,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    Guid? ActorId,
    string? ActorName,
    string Summary,
    string DetailRef,
    Guid? LocationIdAtTime,
    Guid SubjectId);

public static class TimelineEventTypes
{
    public const string StatusChange = "status_change";
    public const string Transfer = "transfer";
    public const string TagChange = "tag_change";
    public const string LocationMove = "location_move";
    public const string AssetChange = "asset_change";

    // registered by later modules; listed so the screen can say which sources are not yet available (AST-25 S2)
    public const string MeterReading = "meter_reading";
    public const string Document = "document";
    public const string Warranty = "warranty";
    public const string Import = "import";
    public const string WorkOrder = "work_order";
    public const string Inspection = "inspection";
    public const string DowntimeFromWork = "downtime_from_work";
    public const string PartsUsed = "parts_used";
    public const string Certification = "certification";
    public const string Custody = "custody"; // Run 2 AST-30: check-outs and check-ins (spec 8, custody panel)

    /// <summary>Every source type the product plans; the ones with no registered source are reported as not yet available.</summary>
    public static readonly string[] Planned =
        [StatusChange, Transfer, TagChange, LocationMove, AssetChange, MeterReading, Document, Warranty, Import, WorkOrder, Inspection, DowntimeFromWork, PartsUsed, Certification, Custody];
}

/// <summary>Which tree the roll-up uses: the tree as it is now, or the location each event happened in (AST-03 S3).</summary>
public static class TreeBasis
{
    public const string Current = "current";
    public const string AsAtEvent = "as_at_event";
}

/// <summary>
/// The resolved scope a source reads. For an asset subject, AssetIds is the asset (and its current descendants when
/// IncludeBelow). For a location subject, LocationIds is the node (and its current descendants when IncludeBelow):
/// under the current basis the events of assets now in those locations count; under the as-at-event basis the events
/// whose location at the time was one of them count. AllowedSiteIds null means every site.
/// </summary>
public sealed record TimelineScope(
    Guid OrgId,
    string SubjectKind,
    Guid SubjectId,
    bool IncludeBelow,
    string Basis,
    IReadOnlyList<Guid> AssetIds,
    IReadOnlyList<Guid> LocationIds,
    DateTimeOffset? From,
    DateTimeOffset? To,
    IReadOnlyCollection<Guid>? AllowedSiteIds);

public sealed record TimelineRequest(string? Level, string? Basis, string? EventType, DateOnly? From, DateOnly? To, int Page, int PageSize,
    bool IncludeCoupled = false); // Run 9 R6 (PEN-41, K5 A8): the partners' events of each coupling period are added (viaCoupling = the partner's tag)

public sealed record TimelineItem(
    string EventType,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    string? ActorName,
    string Summary,
    string DetailRef,
    Guid SubjectId,
    string? SubjectLabel,
    string? LocationPathAtTime)
{
    /// <summary>Run 9 R6 (PEN-41-AC1): the partner's tag when the item is a coupled partner's event (includeCoupled=true); null for the asset's own items.</summary>
    public string? ViaCoupling { get; init; }
}

public sealed record TimelinePage(
    string SubjectKind,
    Guid SubjectId,
    string SubjectLabel,
    string Level,
    string Basis,
    string BasisNote,
    string TimeZone,
    IReadOnlyList<string> AvailableTypes,
    IReadOnlyList<string> NotYetAvailableTypes,
    IReadOnlyList<TimelineItem> Items,
    int PageNumber,
    int PageSize,
    bool HasMore);
