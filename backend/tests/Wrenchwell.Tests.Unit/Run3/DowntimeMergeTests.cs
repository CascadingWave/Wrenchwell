// Run 3 R5a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R5A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record DowntimeSpan(DateTimeOffset Start, DateTimeOffset? End, string Source);          // one raw interval; End null = still down
//   public sealed record DowntimeInterval(DateTimeOffset Start, DateTimeOffset? End, IReadOnlyList<string> Sources); // a merged interval, sources distinct
//   public static class DowntimeMerge
//   {
//       // F69 / D14: overlapping or touching spans merge into one interval covering the union; ordered by start; an open span keeps
//       // the merged interval open
//       public static IReadOnlyList<DowntimeInterval> Merge(IEnumerable<DowntimeSpan> spans);
//       // counted hours of merged intervals (an open interval counts up to now); an hour never counts twice
//       public static decimal Hours(IReadOnlyList<DowntimeInterval> merged, DateTimeOffset now);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R5a: the order's downtime view merges asset status intervals (WOM-19-AC2; D14; contract F69): overlap and touch merge into the
/// union, an open interval stays open, sources are kept, and counted hours never double count. DowntimeTests (integration) proves the
/// HTTP side over app.asset_status_event.
/// </summary>
public sealed class DowntimeMergeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 6, 0, 0, TimeSpan.Zero);

    private static DowntimeSpan S(double fromH, double? toH, string source) => new(T0.AddHours(fromH), toH is { } t ? T0.AddHours(t) : null, source);

    [Fact] // WOM-19-AC2: manual 0-3 and work order 1-4 merge into 0-4 with both sources; 4 h counted, not 6
    public void WOM19_AC2_GivenOverlappingSpans_WhenMerged_ThenUnionAndBothSources()
    {
        var merged = DowntimeMerge.Merge([S(0, 3, "manual"), S(1, 4, "work_order")]);
        var one = Assert.Single(merged);
        Assert.Equal(T0, one.Start);
        Assert.Equal(T0.AddHours(4), one.End);
        Assert.Equal(["manual", "work_order"], one.Sources.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(4m, DowntimeMerge.Hours(merged, T0.AddHours(10)));
    }

    [Fact] // a span wholly inside another adds nothing; the same source twice is listed once
    public void WOM19_GivenContainedSpan_WhenMerged_ThenNoExtraHours()
    {
        var merged = DowntimeMerge.Merge([S(0, 5, "work_order"), S(1, 2, "work_order")]);
        var one = Assert.Single(merged);
        Assert.Equal(["work_order"], one.Sources);
        Assert.Equal(5m, DowntimeMerge.Hours(merged, T0.AddHours(10)));
    }

    [Fact] // separate spans stay separate and in start order; hours are the sum of the separate spans
    public void WOM12_AC3_GivenSeparateSpans_WhenMerged_ThenKeptApartInOrder()
    {
        var merged = DowntimeMerge.Merge([S(5, 6, "work_order"), S(0, 1, "manual")]);
        Assert.Equal(2, merged.Count);
        Assert.Equal(T0, merged[0].Start);
        Assert.Equal(T0.AddHours(5), merged[1].Start);
        Assert.Equal(2m, DowntimeMerge.Hours(merged, T0.AddHours(10)));
    }

    [Fact] // boundary: spans that touch (end == start) merge into one
    public void WOM19_GivenTouchingSpans_WhenMerged_ThenOne()
    {
        var one = Assert.Single(DowntimeMerge.Merge([S(0, 2, "manual"), S(2, 3, "work_order")]));
        Assert.Equal(T0.AddHours(3), one.End);
    }

    [Fact] // an open span (still down) keeps the merged interval open and counts up to now
    public void WOM19_GivenOpenSpan_WhenMerged_ThenOpenAndCountedToNow()
    {
        var merged = DowntimeMerge.Merge([S(0, 2, "manual"), S(1, null, "work_order")]);
        var one = Assert.Single(merged);
        Assert.Null(one.End);
        Assert.Equal(7m, DowntimeMerge.Hours(merged, T0.AddHours(7)));
    }

    [Fact] // nothing in, nothing out
    public void WOM19_GivenNoSpans_WhenMerged_ThenEmptyAndZeroHours()
    {
        var merged = DowntimeMerge.Merge([]);
        Assert.Empty(merged);
        Assert.Equal(0m, DowntimeMerge.Hours(merged, T0));
    }
}
