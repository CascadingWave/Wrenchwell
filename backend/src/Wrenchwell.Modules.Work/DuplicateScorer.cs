namespace Wrenchwell.Modules.Work;

/// <summary>An open request or work order that may be a duplicate (already filtered to the viewer's scope).</summary>
public sealed record DuplicateCandidate(Guid Id, string Kind, Guid? AssetId, Guid LocationId, Guid? CategoryId, string Text, DateTimeOffset At);

/// <summary>The request the suggestions are for (<see cref="Id"/> null for a report not yet stored).</summary>
public sealed record DuplicateProbe(Guid? Id, Guid? AssetId, Guid LocationId, Guid? CategoryId, string Text);

public sealed record DuplicateMatch(DuplicateCandidate Candidate, double Score);

/// <summary>
/// Rule-based duplicate suggestions (WRQ-15; Functional Spec Requests v1 section 8.3; contract F42). No model: a candidate
/// matches when it is on the same asset, or at the same location (and of the same category when both have one), was
/// raised inside the window, and its text overlaps the probe's by at least the minimum score. The score is the Jaccard
/// overlap of the normalised word sets (lower case, punctuation dropped, each word once): symmetric, in [0, 1],
/// deterministic. The window and the minimum score are rule data (requests.duplicate_window_days,
/// requests.duplicate_min_score), passed in.
/// </summary>
public static class DuplicateScorer
{
    public static IReadOnlyList<string> Tokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(char.ToLowerInvariant(c));
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0) words.Add(current.ToString());
        return [.. words.Distinct(StringComparer.Ordinal)];
    }

    public static double Score(string? a, string? b)
    {
        var x = Tokens(a).ToHashSet(StringComparer.Ordinal);
        var y = Tokens(b).ToHashSet(StringComparer.Ordinal);
        if (x.Count == 0 || y.Count == 0) return 0.0;
        var shared = x.Count(y.Contains);
        var union = x.Count + y.Count - shared;
        return union == 0 ? 0.0 : (double)shared / union;
    }

    public static IReadOnlyList<DuplicateMatch> Match(DuplicateProbe probe, IEnumerable<DuplicateCandidate> candidates, int windowDays, double minScore, DateTimeOffset now)
    {
        var since = now.AddDays(-windowDays);
        var result = new List<DuplicateMatch>();
        foreach (var c in candidates)
        {
            if (probe.Id is { } self && c.Id == self) continue;
            if (c.At < since) continue;
            var sameAsset = probe.AssetId is { } pa && c.AssetId == pa;
            var sameLocation = c.LocationId == probe.LocationId && (probe.CategoryId is null || c.CategoryId is null || c.CategoryId == probe.CategoryId);
            if (!sameAsset && !sameLocation) continue;
            var score = Score(probe.Text, c.Text);
            if (score < minScore) continue;
            result.Add(new DuplicateMatch(c, score));
        }

        return [.. result.OrderByDescending(m => m.Score).ThenByDescending(m => m.Candidate.At).ThenBy(m => m.Candidate.Id)];
    }
}
