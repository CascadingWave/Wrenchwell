// Run 3 R3a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R3A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work; pure, no database; Developer rules at Gate 3):
//   public sealed record DuplicateCandidate(Guid Id, string Kind /* "request" | "work_order" */, Guid? AssetId, Guid LocationId, Guid? CategoryId,
//       string Text, DateTimeOffset At);
//   public sealed record DuplicateProbe(Guid? Id, Guid? AssetId, Guid LocationId, Guid? CategoryId, string Text);
//   public sealed record DuplicateMatch(DuplicateCandidate Candidate, double Score);
//   public static class DuplicateScorer
//   {
//       public static IReadOnlyList<string> Tokens(string? text);           // normalised: lower case, punctuation dropped, distinct
//       public static double Score(string? a, string? b);                   // token overlap in [0, 1]; symmetric; deterministic
//       // candidates (already open and in the viewer's scope) on the same asset, or the same location (and the same category when
//       // both have one), inside windowDays before now, scoring at least minScore; best score first, never the probe itself
//       public static IReadOnlyList<DuplicateMatch> Match(DuplicateProbe probe, IEnumerable<DuplicateCandidate> candidates,
//           int windowDays, double minScore, DateTimeOffset now);
//   }
// Window and threshold come from rule data (requests.duplicate_window_days 30, requests.duplicate_min_score 0.3): parameters here.
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R3a rule-based duplicate suggestions (WRQ-15; spec 8.3; contract F42). No AI: normalised token overlap only.</summary>
public sealed class DuplicateScorerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Asset = Guid.CreateVersion7();
    private static readonly Guid OtherAsset = Guid.CreateVersion7();
    private static readonly Guid Room = Guid.CreateVersion7();
    private static readonly Guid OtherRoom = Guid.CreateVersion7();
    private static readonly Guid Electrical = Guid.CreateVersion7();
    private static readonly Guid Plumbing = Guid.CreateVersion7();
    private const string Text = "Hand dryer in the east hall makes a loud grinding noise";

    private static DuplicateCandidate C(string text, Guid? asset = null, Guid? location = null, Guid? category = null, int daysAgo = 1, string kind = "request") =>
        new(Guid.CreateVersion7(), kind, asset, location ?? Room, category, text, Now.AddDays(-daysAgo));

    private static IReadOnlyList<DuplicateMatch> Match(DuplicateProbe p, params DuplicateCandidate[] cs) => DuplicateScorer.Match(p, cs, 30, 0.3, Now);

    // ============================================================================ normalisation and score

    [Fact] // case, punctuation and repeated words do not matter
    public void WRQ15_GivenDifferentCaseAndPunctuation_WhenTokenised_ThenSameTokens()
    {
        Assert.Equal(DuplicateScorer.Tokens("hand dryer grinding").Order(), DuplicateScorer.Tokens("Hand DRYER, grinding!! grinding").Order());
        Assert.Equal(1.0, DuplicateScorer.Score("Hand dryer, GRINDING!", "hand dryer grinding"), 6);
    }

    [Theory] // empty and whitespace input: no tokens, score 0, never throws
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!! ,,, ...")]
    public void WRQ15_GivenEmptyText_WhenScored_ThenZero(string? text)
    {
        Assert.Empty(DuplicateScorer.Tokens(text));
        Assert.Equal(0.0, DuplicateScorer.Score(text, Text));
        Assert.Equal(0.0, DuplicateScorer.Score(Text, text));
    }

    [Fact] // identical 1, disjoint 0, symmetric, in [0, 1], more shared words never score lower
    public void WRQ15_GivenTexts_WhenScored_ThenBoundedSymmetricMonotonic()
    {
        Assert.Equal(1.0, DuplicateScorer.Score(Text, Text), 6);
        Assert.Equal(0.0, DuplicateScorer.Score("window latch broken", "boiler pressure low"));
        var a = DuplicateScorer.Score(Text, "dryer grinding noise in hall");
        Assert.Equal(a, DuplicateScorer.Score("dryer grinding noise in hall", Text), 9);
        Assert.InRange(a, 0.0, 1.0);
        var fewer = DuplicateScorer.Score("hand dryer noise", "hand dryer broken today");
        var more = DuplicateScorer.Score("hand dryer noise", "hand dryer noise today");
        Assert.True(more >= fewer, $"{more} >= {fewer}");
    }

    [Fact] // deterministic: the same inputs give the same score every time
    public void WRQ15_GivenSameInputs_WhenScoredTwice_ThenSame() =>
        Assert.Equal(DuplicateScorer.Score(Text, "east hall dryer"), DuplicateScorer.Score(Text, "east hall dryer"));

    // ============================================================================ match rules

    [Fact] // same asset, similar text, inside the window: matched (requests and work orders alike)
    public void WRQ15_GivenSameAssetSimilarText_WhenMatched_ThenListed()
    {
        var req = C(Text + " again", asset: Asset);
        var wo = C("Hand dryer grinding noise east hall", asset: Asset, kind: "work_order");
        var found = Match(new DuplicateProbe(null, Asset, Room, null, Text), req, wo);
        Assert.Contains(found, m => m.Candidate.Id == req.Id);
        Assert.Contains(found, m => m.Candidate.Id == wo.Id);
    }

    [Fact] // the window (30 days, rule data): 31 days old is out, 29 is in
    public void WRQ15_GivenWindow_WhenMatched_ThenOlderExcluded()
    {
        var old = C(Text, asset: Asset, daysAgo: 31);
        var recent = C(Text, asset: Asset, daysAgo: 29);
        var found = Match(new DuplicateProbe(null, Asset, Room, null, Text), old, recent);
        Assert.DoesNotContain(found, m => m.Candidate.Id == old.Id);
        Assert.Contains(found, m => m.Candidate.Id == recent.Id);
    }

    [Fact] // another asset at another location is never listed, even with identical text
    public void WRQ15_GivenOtherAssetAndLocation_WhenMatched_ThenNotListed() =>
        Assert.Empty(Match(new DuplicateProbe(null, Asset, Room, null, Text), C(Text, asset: OtherAsset, location: OtherRoom)));

    [Fact] // same location: a different category (both set) is not listed; the same category is
    public void WRQ15_GivenSameLocation_WhenCategoriesDiffer_ThenNotListed()
    {
        var sameCat = C(Text, location: Room, category: Electrical);
        var otherCat = C(Text, location: Room, category: Plumbing);
        var found = Match(new DuplicateProbe(null, null, Room, Electrical, Text), sameCat, otherCat);
        Assert.Contains(found, m => m.Candidate.Id == sameCat.Id);
        Assert.DoesNotContain(found, m => m.Candidate.Id == otherCat.Id);
    }

    [Fact] // same location, text below the threshold: not listed
    public void WRQ15_GivenSameLocationLowScore_WhenMatched_ThenNotListed() =>
        Assert.Empty(Match(new DuplicateProbe(null, null, Room, null, Text), C("Window latch broken on the north side", location: Room)));

    [Fact] // the threshold is a parameter (rule data): a high threshold drops a partial match a low one keeps
    public void WRQ15_GivenThreshold_WhenRaised_ThenPartialMatchDropped()
    {
        var partial = C("dryer grinding in the corridor near stairs", location: Room);
        var probe = new DuplicateProbe(null, null, Room, null, Text);
        var score = DuplicateScorer.Score(Text, partial.Text);
        Assert.Contains(DuplicateScorer.Match(probe, [partial], 30, Math.Max(0.0, score - 0.01), Now), m => m.Candidate.Id == partial.Id);
        Assert.Empty(DuplicateScorer.Match(probe, [partial], 30, Math.Min(1.0, score + 0.01), Now));
    }

    [Fact] // best first, and never the probe itself
    public void WRQ15_GivenSeveral_WhenMatched_ThenBestFirstAndNotSelf()
    {
        var self = C(Text, asset: Asset);
        var best = C(Text, asset: Asset);
        var weaker = C("hand dryer east hall", asset: Asset);
        var found = Match(new DuplicateProbe(self.Id, Asset, Room, null, Text), weaker, self, best);
        Assert.DoesNotContain(found, m => m.Candidate.Id == self.Id);
        Assert.Equal(best.Id, found[0].Candidate.Id);
        Assert.True(found.Zip(found.Skip(1)).All(p => p.First.Score >= p.Second.Score));
    }
}
