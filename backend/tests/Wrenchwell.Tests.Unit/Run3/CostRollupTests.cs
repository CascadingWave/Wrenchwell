// Run 3 R6a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record LaborLine(decimal Hours, decimal? RateSnapshotUsd);
//   public sealed record CostRollupResult(decimal LaborUsd, decimal? PartsUsd, decimal OtherUsd, decimal TotalUsd, int EntriesWithoutRate, bool IncompleteCost,
//       bool PartsIncluded, string Currency);
//   public static class CostRollup
//   {
//       public const string Usd = "USD";
//       public const string PartsNotAvailable = "Not available";
//       public const string PartsNotIncluded = "Parts not included";
//       // F96: labor = sum of hours x rate snapshot (2 decimals per line); lines without a rate counted, never 0 silently; parts NOT computed
//       // (PartsUsd null, PartsIncluded false) whatever unit costs were entered; other = sum; total = labor + other
//       public static CostRollupResult Compute(IEnumerable<LaborLine> labor, IEnumerable<decimal?> partUnitCostsUsd, IEnumerable<decimal> otherAmountsUsd);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6a: the work order cost roll-up as a pure function (WOM-18 AC1, AC3; contract F96 - parts "Not available" and excluded from the
/// total, Closeout spec 9.1's quantity x unit cost overruled for this run). CostSnapshotTests (integration) proves the HTTP side and the
/// snapshot at close.
/// </summary>
public sealed class CostRollupTests
{
    [Fact] // WOM-18-AC1: 2 h at a 40 USD snapshot -> 80.00 labour; total 80.00 in USD
    public void WOM18_AC1_GivenTwoHoursAtForty_WhenRolledUp_ThenLabor80()
    {
        var r = CostRollup.Compute([new LaborLine(2m, 40m)], [], []);
        Assert.Equal(80.00m, r.LaborUsd);
        Assert.Equal(80.00m, r.TotalUsd);
        Assert.Equal("USD", r.Currency);
        Assert.Equal(CostRollup.Usd, r.Currency);
        Assert.Equal(0, r.EntriesWithoutRate);
        Assert.False(r.IncompleteCost);
    }

    [Fact] // F96: lines at different snapshots sum per line (a later rate never rewrites an earlier line)
    public void WOM18_GivenLinesAtDifferentRates_WhenRolledUp_ThenEachAtItsSnapshot()
    {
        var r = CostRollup.Compute([new LaborLine(2m, 40m), new LaborLine(1.5m, 50m), new LaborLine(0.25m, 40m)], [], []);
        Assert.Equal(80m + 75m + 10m, r.LaborUsd);
    }

    [Fact] // spec 9.1: entries without a rate are counted and flag the cost incomplete; they add nothing and never read as a priced 0
    public void WOM18_GivenEntriesWithoutRate_WhenRolledUp_ThenCountedAndIncomplete()
    {
        var r = CostRollup.Compute([new LaborLine(2m, 40m), new LaborLine(1m, null), new LaborLine(3m, null)], [], []);
        Assert.Equal(80m, r.LaborUsd);
        Assert.Equal(2, r.EntriesWithoutRate);
        Assert.True(r.IncompleteCost);
    }

    [Fact] // WOM-18-AC3 / F96: entered unit costs on part lines are NOT used: parts null (not 0), excluded from the total, the copy says so
    public void WOM18_AC3_GivenPartUnitCosts_WhenRolledUp_ThenPartsNullAndExcluded()
    {
        var r = CostRollup.Compute([new LaborLine(1m, 40m)], [120m, null, 3.5m], [15.50m]);
        Assert.Null(r.PartsUsd);
        Assert.False(r.PartsIncluded);
        Assert.Equal(15.50m, r.OtherUsd);
        Assert.Equal(55.50m, r.TotalUsd);
        Assert.Equal("Not available", CostRollup.PartsNotAvailable);
        Assert.Equal("Parts not included", CostRollup.PartsNotIncluded);
    }

    [Fact] // boundaries: nothing at all -> zeros for labour, other and total (a real 0, the order has no cost lines), parts still null
    public void WOM18_GivenNothing_WhenRolledUp_ThenZeroLaborOtherTotalAndPartsNull()
    {
        var r = CostRollup.Compute([], [], []);
        Assert.Equal(0m, r.LaborUsd);
        Assert.Equal(0m, r.OtherUsd);
        Assert.Equal(0m, r.TotalUsd);
        Assert.Null(r.PartsUsd);
        Assert.False(r.IncompleteCost);
    }

    [Fact] // rounding: each line to cents (1/3 h at 40 -> 13.33), the total the sum of rounded lines
    public void WOM18_GivenFractionalHours_WhenRolledUp_ThenCentsPerLine()
    {
        var r = CostRollup.Compute([new LaborLine(1m / 3m, 40m), new LaborLine(1m / 3m, 40m)], [], [0.01m]);
        Assert.Equal(26.66m, r.LaborUsd);
        Assert.Equal(26.67m, r.TotalUsd);
    }
}
