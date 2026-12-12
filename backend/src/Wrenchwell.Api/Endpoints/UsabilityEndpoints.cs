using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Identity;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Change run UX1 (UI Standard v2 section 9): the signed-in person's own preferences (9.12) and recent items (9.7),
/// and quick find over the search registry (9.2). Nothing here takes a person id from the request; the search text is
/// never logged (the request log records the route template only).
/// </summary>
public static class UsabilityEndpoints
{
    public const int GroupLimit = 8;
    public const int SingleGroupLimit = 25;

    public static void MapUsability(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me");
        me.MapGet("/preferences", async (PersonPreferenceService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).SignedIn();
        me.MapPut("/preferences/{key}", async (string key, PreferenceWrite body, PersonPreferenceService svc, CancellationToken ct) =>
            Results.Ok(await svc.SaveAsync(key, body, ct))).SignedIn();
        me.MapPost("/recents", async (RecentWrite body, PersonPreferenceService svc, CancellationToken ct) =>
        {
            await svc.AddRecentAsync(body, ct);
            return Results.NoContent();
        }).SignedIn();
        me.MapGet("/recents", async (PersonPreferenceService svc, CancellationToken ct) => Results.Ok(await svc.RecentsAsync(ct))).SignedIn();

        api.MapGet("/search", SearchAsync).SignedIn();
    }

    /// <summary>
    /// Quick find: every provider the caller may use, in registry order, at most 8 hits per group (25 when one group is
    /// asked for), each limited by the provider to records the caller may open. A group the caller has no permission for
    /// is absent; an empty one is present with no items.
    /// </summary>
    public static async Task<IResult> SearchAsync(string? q, string? group, IEnumerable<ISearchProvider> providers, CancellationToken ct)
    {
        var text = (q ?? string.Empty).Trim();
        if (text.Length is < 2 or > 100) throw new ValidationException("q", "Type 2 to 100 characters.");
        var chosen = providers.OrderBy(p => p.Order).Where(p => string.IsNullOrEmpty(group) || p.Key == group).ToList();
        var limit = string.IsNullOrEmpty(group) ? GroupLimit : SingleGroupLimit;
        var groups = new List<object>();
        foreach (var p in chosen)
        {
            if (!await p.AllowedAsync(ct)) continue;
            var (items, more) = await p.SearchAsync(text, limit, ct);
            groups.Add(new { key = p.Key, items = items.Select(i => new { kind = i.Kind, id = i.Id, title = i.Title, meta = i.Meta }), more });
        }

        return Results.Ok(new { groups });
    }
}
