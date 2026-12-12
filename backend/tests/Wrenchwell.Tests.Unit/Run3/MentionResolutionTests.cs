// Run 3 R5b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R5B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
// The database query decides who CAN view the subject (role grant at the subject's site incl. team membership); these rules filter
// and shape the result so the refusal never leaks why.
//   public sealed record MentionPerson(Guid Id, string Name, bool Active, bool CanViewSubjectType, bool AllSites, IReadOnlyCollection<Guid> Sites);
//   public static class MentionRules
//   {
//       public const int MinQuery = 2;
//       public const int MaxResults = 8;
//       public const int RoleExpansionCap = 25;
//       public const string NotAllowed = "mention_not_allowed";
//       public const string GenericMessage = "One or more people you mentioned cannot be notified about this record";
//       // F77: the typeahead runs from MinQuery characters (trimmed)
//       public static bool QueryLongEnough(string? q);
//       // true when the person may be offered or notified for a subject at subjectSite: active, can view the subject type, and
//       // holds the site (or all sites)
//       public static bool CanBeMentioned(MentionPerson p, Guid subjectSite);
//       // F77 typeahead: the people who CanBeMentioned whose name contains q (case-insensitive), ordered by name, at most MaxResults
//       public static IReadOnlyList<Guid> Candidates(IEnumerable<MentionPerson> people, Guid subjectSite, string q);
//       // F77 role expansion at post time: the members who CanBeMentioned, each once, at most RoleExpansionCap (ordered by name)
//       public static IReadOnlyList<Guid> ExpandRole(IEnumerable<MentionPerson> members, Guid subjectSite);
//       // F77 post-time re-validation: null when every mentioned id is in allowed; otherwise NotAllowed (one code whatever the reason)
//       public static string? Refusal(IEnumerable<Guid> mentioned, IEnumerable<Guid> allowed);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R5b: mention candidates, role expansion and the generic refusal as pure functions (Comments spec 6; WOM-58 AC1, AC3, AC5;
/// contract F77). MentionTests (integration) proves the HTTP side and the view-right query.
/// </summary>
public sealed class MentionResolutionTests
{
    private static readonly Guid SiteA = Guid.Parse("01900000-0000-7000-8000-00000000000a");
    private static readonly Guid SiteB = Guid.Parse("01900000-0000-7000-8000-00000000000b");

    private static MentionPerson P(string name, bool active = true, bool canView = true, bool allSites = false, params Guid[] sites) =>
        new(Guid.CreateVersion7(), name, active, canView, allSites, sites);

    [Theory] // F77: minimum 2 characters (whitespace does not count)
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("a", false)]
    [InlineData(" a ", false)]
    [InlineData("ab", true)]
    [InlineData("Sam", true)]
    public void WOM58_GivenQuery_WhenChecked_ThenTwoCharacterMinimum(string? q, bool ok) => Assert.Equal(ok, MentionRules.QueryLongEnough(q));

    [Fact] // WOM-58-AC1: only active people who can view the subject at its site (or all sites) are offered
    public void WOM58_AC1_GivenPeople_WhenCandidatesFiltered_ThenOnlyViewersAtSite()
    {
        var atA = P("Sam Site A", sites: SiteA);
        var everywhere = P("Sam Everywhere", allSites: true);
        var atB = P("Sam Site B", sites: SiteB);
        var inactive = P("Sam Gone", active: false, sites: SiteA);
        var noView = P("Sam Requester", canView: false, sites: SiteA);
        var otherName = P("Pat Site A", sites: SiteA);

        var found = MentionRules.Candidates([atA, everywhere, atB, inactive, noView, otherName], SiteA, "sam");

        Assert.Equal(2, found.Count);
        Assert.Contains(atA.Id, found);
        Assert.Contains(everywhere.Id, found);
    }

    [Fact] // F77: at most 8 results
    public void WOM58_GivenManyMatches_WhenCandidatesListed_ThenAtMostEight()
    {
        var people = Enumerable.Range(0, 12).Select(i => P($"Sam {i:00}", sites: SiteA)).ToList();
        Assert.Equal(MentionRules.MaxResults, MentionRules.Candidates(people, SiteA, "Sam").Count);
        Assert.Equal(8, MentionRules.MaxResults);
    }

    [Fact] // WOM-58-AC5: the role expands to members who can view at the site, each once, capped at 25
    public void WOM58_AC5_GivenRoleMembers_WhenExpanded_ThenViewersOnlyCapped()
    {
        var viewers = Enumerable.Range(0, 30).Select(i => P($"Sup {i:00}", sites: SiteA)).ToList();
        var outside = P("Sup Other site", sites: SiteB);
        var inactive = P("Sup Gone", active: false, sites: SiteA);

        var expanded = MentionRules.ExpandRole([.. viewers, viewers[0], outside, inactive], SiteA);

        Assert.Equal(MentionRules.RoleExpansionCap, expanded.Count);
        Assert.Equal(25, MentionRules.RoleExpansionCap);
        Assert.Equal(expanded.Count, expanded.Distinct().Count());
        Assert.DoesNotContain(outside.Id, expanded);
        Assert.DoesNotContain(inactive.Id, expanded);
        Assert.Empty(MentionRules.ExpandRole([outside, inactive], SiteA));
    }

    [Fact] // WOM-58-AC3: any mentioned id outside the allowed set gives the one code; the message is the contract's generic sentence
    public void WOM58_AC3_GivenForcedIds_WhenRevalidated_ThenOneGenericRefusal()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var stranger = Guid.CreateVersion7();

        Assert.Null(MentionRules.Refusal([], [a]));
        Assert.Null(MentionRules.Refusal([a, b], [a, b]));
        Assert.Equal(MentionRules.NotAllowed, MentionRules.Refusal([a, stranger], [a, b]));
        Assert.Equal(MentionRules.NotAllowed, MentionRules.Refusal([stranger], []));
        Assert.Equal("mention_not_allowed", MentionRules.NotAllowed);
        Assert.Equal("One or more people you mentioned cannot be notified about this record", MentionRules.GenericMessage);
    }
}
