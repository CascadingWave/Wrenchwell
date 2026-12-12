namespace Wrenchwell.SharedKernel;

/// <summary>One quick-find result (UI Standard v2 rule 9.2) or one recent item (rule 9.7).</summary>
public sealed record SearchHit(string Kind, Guid Id, string Title, string? Meta);

/// <summary>
/// The server side of the quick-find search registry (UX1, rule 9.2). Each module registers the entity groups it
/// makes searchable; the search endpoint runs every provider the caller may use, in Order. A provider returns only
/// records the caller may open, with the same tenant, permission and site scope as the record's own page, and never
/// reveals a count or a name the caller could not see there. Later runs register work orders, parts and so on.
/// </summary>
public interface ISearchProvider
{
    /// <summary>Group key in the response, for example "assets" or "labels".</summary>
    string Key { get; }

    /// <summary>Position of the group in the response (registry order).</summary>
    int Order { get; }

    /// <summary>Whether the caller holds the permission the group needs; no group at all otherwise.</summary>
    Task<bool> AllowedAsync(CancellationToken ct);

    /// <summary>Up to <paramref name="limit"/> hits for the trimmed text; More is true when there were more.</summary>
    Task<(IReadOnlyList<SearchHit> Items, bool More)> SearchAsync(string text, int limit, CancellationToken ct);
}

/// <summary>
/// Whether the caller can open records of one kind now (recent items, rule 9.7): the same check as the record page.
/// Returns the openable ids with their display title and meta; ids missing from the result are not openable.
/// </summary>
public interface IRecordOpenCheck
{
    /// <summary>Record kind, for example "asset".</summary>
    string Kind { get; }

    Task<IReadOnlyDictionary<Guid, SearchHit>> OpenableAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
}
