using System.Linq.Expressions;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// Server sort of a paged list (UI Standard v2 rule 9.3; change run UX1 contract E). A list endpoint accepts
/// <c>sort</c> (one of its whitelisted keys, which are the list item's JSON field names) and <c>dir</c> (<c>asc</c> or
/// <c>desc</c>). An unknown key or direction is a 422 at the field (never passed to the database as text); an absent
/// sort keeps the endpoint's own default order unchanged. Every sorted order ends with a stable tiebreaker (the row id),
/// so paging never repeats or skips a row.
/// </summary>
public sealed record SortRequest(string? Sort, string? Dir)
{
    public static readonly SortRequest None = new(null, null);
}

/// <summary>
/// The whitelist of one list: key -> column expression, plus the tiebreaker. Build it once per list (static), then
/// <see cref="Apply"/> it to the query: it returns null when no sort was asked for, so the caller keeps its default.
/// Works on database queries and, through <c>AsQueryable()</c>, on lists already in memory.
/// </summary>
public sealed class SortMap<T>
{
    private readonly Dictionary<string, Func<IQueryable<T>, bool, IOrderedQueryable<T>>> _keys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IOrderedQueryable<T>, bool, IOrderedQueryable<T>>> _thenKeys = new(StringComparer.Ordinal);
    private readonly Func<IOrderedQueryable<T>, IOrderedQueryable<T>> _tiebreak;

    private SortMap(Func<IOrderedQueryable<T>, IOrderedQueryable<T>> tiebreak) => _tiebreak = tiebreak;

    /// <summary>A whitelist whose orders all end with <paramref name="tiebreak"/> ascending (normally the id).</summary>
    public static SortMap<T> By<TKey>(Expression<Func<T, TKey>> tiebreak) => new(q => q.ThenBy(tiebreak));

    /// <summary>Whitelists one sort key (the item's JSON field name) and the column it orders by.</summary>
    public SortMap<T> Key<TKey>(string key, Expression<Func<T, TKey>> column)
    {
        _keys[key] = (q, desc) => desc ? q.OrderByDescending(column) : q.OrderBy(column);
        _thenKeys[key] = (q, desc) => desc ? q.ThenByDescending(column) : q.ThenBy(column);
        return this;
    }

    public IReadOnlyCollection<string> Keys => _keys.Keys;

    /// <summary>The query ordered by the requested key and direction, or null when the request names no sort.</summary>
    /// <exception cref="ValidationException">An unknown sort key or direction (422 at "sort" or "dir").</exception>
    public IOrderedQueryable<T>? Apply(IQueryable<T> query, SortRequest? request)
    {
        var parsed = ListSort.Parse(request, _keys.Keys);
        if (parsed is not { } p) return null;
        return _tiebreak(_keys[p.Key](query, p.Descending));
    }

    /// <summary>
    /// Like <see cref="Apply"/>, after an order the list always keeps first (for example unacknowledged emergencies on
    /// top of the inbox): the requested key becomes the next level. Null when the request names no sort.
    /// </summary>
    public IOrderedQueryable<T>? ApplyAfter(IOrderedQueryable<T> pinned, SortRequest? request)
    {
        var parsed = ListSort.Parse(request, _keys.Keys);
        if (parsed is not { } p) return null;
        return _tiebreak(_thenKeys[p.Key](pinned, p.Descending));
    }
}

/// <summary>Parsing of sort and dir against a whitelist (shared by every list).</summary>
public static class ListSort
{
    public const string Ascending = "asc";
    public const string Descending = "desc";

    /// <summary>
    /// The validated key and direction, or null when no sort is given (blank). A direction without a sort is checked and
    /// then ignored (the default order applies). A sort without a direction is ascending.
    /// </summary>
    public static (string Key, bool Descending)? Parse(SortRequest? request, IReadOnlyCollection<string> keys)
    {
        var sort = request?.Sort?.Trim();
        var dir = request?.Dir?.Trim();
        var errors = new Dictionary<string, string[]>();
        bool? descending = null;
        if (!string.IsNullOrEmpty(dir))
        {
            if (string.Equals(dir, Ascending, StringComparison.OrdinalIgnoreCase)) descending = false;
            else if (string.Equals(dir, Descending, StringComparison.OrdinalIgnoreCase)) descending = true;
            else errors["dir"] = ["Choose asc or desc for the sort direction."];
        }

        if (!string.IsNullOrEmpty(sort) && !keys.Contains(sort))
        {
            errors["sort"] = [$"This list cannot be sorted by that column. Choose one of: {string.Join(", ", keys)}."];
        }

        if (errors.Count > 0) throw new ValidationException(errors, "The sort is not valid.");
        if (string.IsNullOrEmpty(sort)) return null;
        return (sort, descending ?? false);
    }
}
