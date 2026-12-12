namespace Wrenchwell.Modules.Work;

/// <summary>An active or retired routing rule as the resolver sees it (fork F34).</summary>
public sealed record RoutingRuleCandidate(Guid Id, Guid? CategoryId, Guid? LocationId, Guid TeamId, bool Active);

/// <summary>
/// The outcome of routing one request: the team (null = unrouted), the winning rule (null for the site queue), the reason
/// code stored on the request, and whether the winning rule's team was retired (the administrator is then notified).
/// </summary>
public sealed record RoutingResult(Guid? TeamId, Guid? RuleId, string Reason, bool TeamRetired);

/// <summary>Reason codes of a routing decision (stored in work_request.routing_reason and the requests.request.routed payload).</summary>
public static class RoutingReasons
{
    /// <summary>A rule with both a category and a location subtree.</summary>
    public const string CategoryAndLocation = "category_location";

    /// <summary>A location-subtree rule (no category).</summary>
    public const string Location = "location";

    /// <summary>A category rule (no location).</summary>
    public const string Category = "category";

    /// <summary>No rule matched: the site default queue.</summary>
    public const string SiteQueue = "site_queue";

    /// <summary>The winning rule's team is retired: the site default queue.</summary>
    public const string RetiredTeam = "retired_team_fallback";

    /// <summary>No match and no (usable) default queue: the request stays visible to every reviewer of the site.</summary>
    public const string Unrouted = "unrouted";
}

/// <summary>
/// Request routing (WRQ-10; fork F34; Functional Spec Requests v1 section 14), pure and deterministic. The most specific
/// active rule wins: category and location subtree (deepest location first) &gt; location subtree (deepest first) &gt;
/// category &gt; the site default queue. A rule matches a location when its location is the request's location or one of
/// its ancestors (closure order: depth 0 is the request's own location). A request without a category matches location
/// rules only. A winning rule whose team is retired falls to the site default queue (never to the next rule) and is flagged;
/// no match and no usable default queue leaves the request unrouted, never lost.
/// </summary>
public static class RoutingResolver
{
    public static RoutingResult Resolve(Guid? categoryId, IReadOnlyList<Guid> locationPath, IReadOnlyList<RoutingRuleCandidate> rules,
        Guid? siteQueueTeamId, IReadOnlySet<Guid> activeTeamIds)
    {
        var depth = new Dictionary<Guid, int>();
        for (var i = 0; i < locationPath.Count; i++) depth.TryAdd(locationPath[i], i);
        var active = rules.Where(r => r.Active).ToList();

        int DepthOf(RoutingRuleCandidate r) => r.LocationId is { } l && depth.TryGetValue(l, out var d) ? d : -1;

        static RoutingRuleCandidate? Deepest(IEnumerable<(RoutingRuleCandidate Rule, int Depth)> matches) =>
            matches.OrderBy(m => m.Depth).ThenBy(m => m.Rule.Id).Select(m => m.Rule).FirstOrDefault();

        RoutingRuleCandidate? winner = null;
        var reason = RoutingReasons.SiteQueue;
        if (categoryId is { } cat)
        {
            winner = Deepest(active.Where(r => r.CategoryId == cat && r.LocationId is not null).Select(r => (r, DepthOf(r))).Where(m => m.Item2 >= 0));
            if (winner is not null) reason = RoutingReasons.CategoryAndLocation;
        }

        if (winner is null)
        {
            winner = Deepest(active.Where(r => r.CategoryId is null && r.LocationId is not null).Select(r => (r, DepthOf(r))).Where(m => m.Item2 >= 0));
            if (winner is not null) reason = RoutingReasons.Location;
        }

        if (winner is null && categoryId is { } c)
        {
            winner = active.Where(r => r.CategoryId == c && r.LocationId is null).OrderBy(r => r.Id).FirstOrDefault();
            if (winner is not null) reason = RoutingReasons.Category;
        }

        Guid? queue = siteQueueTeamId is { } q && activeTeamIds.Contains(q) ? q : null;
        if (winner is not null)
        {
            if (activeTeamIds.Contains(winner.TeamId)) return new RoutingResult(winner.TeamId, winner.Id, reason, false);
            return new RoutingResult(queue, winner.Id, RoutingReasons.RetiredTeam, true);
        }

        if (queue is not null) return new RoutingResult(queue, null, RoutingReasons.SiteQueue, false);

        // no rule and no usable default queue: unrouted (flagged when a default queue exists but its team is retired)
        return new RoutingResult(null, null, RoutingReasons.Unrouted, siteQueueTeamId is not null);
    }
}
