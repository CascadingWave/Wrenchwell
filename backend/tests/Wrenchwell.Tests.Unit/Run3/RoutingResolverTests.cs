// Run 3 R2b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R2B (or removes the guard).
// Expected contract types (contract F34; namespace Wrenchwell.Modules.Work; pure, no database):
//   public sealed record RoutingRuleCandidate(Guid Id, Guid? CategoryId, Guid? LocationId, Guid TeamId, bool Active);
//   public sealed record RoutingResult(Guid? TeamId, Guid? RuleId, string Reason, bool TeamRetired);
//   public static class RoutingReasons
//   {
//       public const string CategoryAndLocation = "category_location"; // a rule with both a category and a location subtree
//       public const string Location = "location";                     // a location-subtree rule (no category)
//       public const string Category = "category";                     // a category rule (no location)
//       public const string SiteQueue = "site_queue";                  // no rule matched: the site default queue
//       public const string RetiredTeam = "retired_team_fallback";     // the winning rule's team is retired: the site default queue
//       public const string Unrouted = "unrouted";                     // no match and no default queue: visible to every site reviewer
//   }
//   public static class RoutingResolver
//   {
//       // locationPath: the request's location first, then each ancestor up to the site root (closure order, depth 0, 1, 2 ...).
//       // activeTeamIds: the teams that are not retired.
//       public static RoutingResult Resolve(Guid? categoryId, IReadOnlyList<Guid> locationPath, IReadOnlyList<RoutingRuleCandidate> rules,
//           Guid? siteQueueTeamId, IReadOnlySet<Guid> activeTeamIds);
//   }
// Order (F34): category + location subtree (deepest location first) > location subtree (deepest first) > category > site default
// queue. Inactive rules never match. A winning rule whose team is retired falls to the site default queue (not to the next
// rule) with TeamRetired = true (the service then notifies the administrator, WRQ-10-AC2).
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R2b routing resolution table (WRQ-10 AC1/AC2 backend half; contract F34; spec 14).</summary>
public sealed class RoutingResolverTests
{
    private static readonly Guid Electrical = Guid.CreateVersion7();
    private static readonly Guid Plumbing = Guid.CreateVersion7();
    private static readonly Guid Site = Guid.CreateVersion7();
    private static readonly Guid Building2 = Guid.CreateVersion7();
    private static readonly Guid Floor1 = Guid.CreateVersion7();
    private static readonly Guid Room7 = Guid.CreateVersion7();
    private static readonly Guid TeamE = Guid.CreateVersion7();
    private static readonly Guid TeamB2 = Guid.CreateVersion7();
    private static readonly Guid TeamFloor = Guid.CreateVersion7();
    private static readonly Guid TeamCat = Guid.CreateVersion7();
    private static readonly Guid TeamDefault = Guid.CreateVersion7();

    /// <summary>Room 7 inside Floor 1 inside Building 2 inside the site.</summary>
    private static readonly IReadOnlyList<Guid> Room7Path = [Room7, Floor1, Building2, Site];

    private static readonly HashSet<Guid> AllActive = [TeamE, TeamB2, TeamFloor, TeamCat, TeamDefault];

    private static RoutingRuleCandidate Rule(Guid team, Guid? category = null, Guid? location = null, bool active = true) =>
        new(Guid.CreateVersion7(), category, location, team, active);

    private static RoutingResult Resolve(Guid? category, IReadOnlyList<RoutingRuleCandidate> rules, Guid? siteQueue = null, IReadOnlySet<Guid>? active = null) =>
        RoutingResolver.Resolve(category, Room7Path, rules, siteQueue ?? TeamDefault, active ?? AllActive);

    [Fact] // WRQ-10-AC1: category Electrical at Building 2 -> Team E (the category+location rule beats a location-only and a category-only rule)
    public void WRQ10_AC1_GivenCategoryAndLocationRule_WhenRequestMatchesBoth_ThenThatRuleWins()
    {
        var both = Rule(TeamE, Electrical, Building2);
        var r = Resolve(Electrical, [Rule(TeamCat, Electrical), Rule(TeamFloor, location: Floor1), both]);
        Assert.Equal(TeamE, r.TeamId);
        Assert.Equal(both.Id, r.RuleId);
        Assert.Equal(RoutingReasons.CategoryAndLocation, r.Reason);
        Assert.False(r.TeamRetired);
    }

    [Fact] // F34: among category+location rules the deepest location wins (Floor 1 beats Building 2 for a Room 7 request)
    public void WRQ10_GivenTwoCategoryLocationRules_WhenBothMatch_ThenDeepestLocationWins()
    {
        var deep = Rule(TeamFloor, Electrical, Floor1);
        var r = Resolve(Electrical, [Rule(TeamE, Electrical, Building2), deep]);
        Assert.Equal(TeamFloor, r.TeamId);
        Assert.Equal(deep.Id, r.RuleId);
    }

    [Fact] // F34: a location-subtree rule beats a category rule; the deepest location rule wins among location rules
    public void WRQ10_GivenLocationAndCategoryRules_WhenNoCombinedRule_ThenDeepestLocationRuleWins()
    {
        var floor = Rule(TeamFloor, location: Floor1);
        var r = Resolve(Electrical, [Rule(TeamCat, Electrical), Rule(TeamB2, location: Building2), floor]);
        Assert.Equal(TeamFloor, r.TeamId);
        Assert.Equal(RoutingReasons.Location, r.Reason);
    }

    [Fact] // F34: a category rule applies when no location rule matches
    public void WRQ10_GivenOnlyCategoryRule_WhenCategoryMatches_ThenCategoryTeam()
    {
        var r = Resolve(Electrical, [Rule(TeamCat, Electrical), Rule(TeamB2, Plumbing, Building2)]);
        Assert.Equal(TeamCat, r.TeamId);
        Assert.Equal(RoutingReasons.Category, r.Reason);
    }

    [Fact] // F34: a rule for another category or another subtree does not match; the site default queue takes the request
    public void WRQ10_AC2_GivenNoMatchingRule_WhenResolved_ThenSiteDefaultQueue()
    {
        var other = Guid.CreateVersion7();
        var r = Resolve(Electrical, [Rule(TeamCat, Plumbing), Rule(TeamB2, location: other), Rule(TeamE, Plumbing, Building2)]);
        Assert.Equal(TeamDefault, r.TeamId);
        Assert.Null(r.RuleId);
        Assert.Equal(RoutingReasons.SiteQueue, r.Reason);
        Assert.False(r.TeamRetired);
    }

    [Fact] // F34: a request with no category matches location rules but never category rules (or category+location rules)
    public void WRQ10_GivenNoCategory_WhenResolved_ThenOnlyLocationRulesApply()
    {
        Assert.Equal(TeamDefault, Resolve(null, [Rule(TeamCat, Electrical), Rule(TeamE, Electrical, Building2)]).TeamId);
        Assert.Equal(TeamB2, Resolve(null, [Rule(TeamCat, Electrical), Rule(TeamB2, location: Building2)]).TeamId);
    }

    [Fact] // F34: an inactive (retired) rule never matches
    public void WRQ10_GivenInactiveRule_WhenOtherwiseMatching_ThenIgnored()
    {
        var r = Resolve(Electrical, [Rule(TeamE, Electrical, Building2, active: false), Rule(TeamCat, Electrical)]);
        Assert.Equal(TeamCat, r.TeamId);
    }

    [Fact] // WRQ-10-AC2: the winning rule's team is retired -> the site default queue (not the next rule), flagged for the administrator
    public void WRQ10_AC2_GivenWinningRuleTeamRetired_WhenResolved_ThenDefaultQueueAndFlagged()
    {
        var active = new HashSet<Guid>(AllActive);
        active.Remove(TeamE);
        var retiredRule = Rule(TeamE, Electrical, Building2);
        var r = Resolve(Electrical, [retiredRule, Rule(TeamCat, Electrical)], active: active);
        Assert.Equal(TeamDefault, r.TeamId);
        Assert.True(r.TeamRetired);
        Assert.Equal(RoutingReasons.RetiredTeam, r.Reason);
    }

    [Fact] // F34 "never lost": no match and no default queue -> unrouted (TeamId null), never an exception
    public void WRQ10_AC2_GivenNoMatchAndNoDefaultQueue_WhenResolved_ThenUnrouted()
    {
        var r = RoutingResolver.Resolve(Electrical, Room7Path, [], null, AllActive);
        Assert.Null(r.TeamId);
        Assert.Equal(RoutingReasons.Unrouted, r.Reason);
    }

    [Fact] // boundary: a rule on the request's own location (depth 0) matches; a rule on the site root (deepest ancestor) matches as a location rule
    public void WRQ10_GivenRuleOnOwnLocationOrSiteRoot_WhenResolved_ThenSubtreeIncludesSelfAndRoot()
    {
        Assert.Equal(TeamFloor, Resolve(null, [Rule(TeamB2, location: Site), Rule(TeamFloor, location: Room7)]).TeamId);
        Assert.Equal(TeamB2, Resolve(null, [Rule(TeamB2, location: Site)]).TeamId);
    }

    [Fact] // determinism: the same input in a different rule order gives the same team
    public void WRQ10_GivenRulesInAnyOrder_WhenResolved_ThenSameResult()
    {
        RoutingRuleCandidate[] rules = [Rule(TeamCat, Electrical), Rule(TeamB2, location: Building2), Rule(TeamE, Electrical, Building2), Rule(TeamFloor, location: Floor1)];
        var a = Resolve(Electrical, rules);
        var b = Resolve(Electrical, [.. Enumerable.Reverse(rules)]);
        Assert.Equal(a.TeamId, b.TeamId);
        Assert.Equal(TeamE, a.TeamId);
    }
}
