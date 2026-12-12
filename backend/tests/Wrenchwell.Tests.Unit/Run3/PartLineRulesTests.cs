// Run 3 R5a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R5A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public static class PartLineRules
//   {
//       public const string StockNotice = "Parts are listed here for the record. Stock is not tracked yet.";
//       public const string NotTracked = "Not tracked";            // availability text, never a number
//       public const string CostNotAvailable = "Not available";    // cost text when no unit cost was entered, never 0
//       public const string SafetyWarning = "Unreviewed part on a safety-flagged asset";
//       public static bool ReviewFlag(bool nonCatalogue);           // D15: set when non-catalogue
//       public static decimal? LineCost(decimal quantity, decimal? unitCostUsd); // null when unit cost is null
//       public static string CostText(decimal? cost);               // CostNotAvailable for null, else invariant "0.00" format
//       public static string NormalizeDescription(string? text);    // trim, collapse inner whitespace, lower invariant (matching only)
//       public static bool SameDescription(string? a, string? b);   // WOM-22-AC2: equal after normalising
//       public static string? SafetyWarningFor(bool reviewFlag, bool orderSafetyFlag); // WOM-22-AC3: the warning or null
//       public static bool QuantityValid(decimal? quantity);        // > 0
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R5a: the parts placeholder rules (WOM-21, WOM-22; D15; contract F70): one-off parts are flagged for review, a missing unit cost
/// is "Not available" (never 0), availability is "Not tracked", one-off descriptions match regardless of case and spacing.
/// PartPlaceholderTests (integration) proves the HTTP side.
/// </summary>
public sealed class PartLineRulesTests
{
    [Fact] // D15 copy: the notice and availability text are the spec's words
    public void WOM21_GivenPlaceholder_WhenTextsRead_ThenSpecWording()
    {
        Assert.Equal("Parts are listed here for the record. Stock is not tracked yet.", PartLineRules.StockNotice);
        Assert.Equal("Not tracked", PartLineRules.NotTracked);
        Assert.Equal("Not available", PartLineRules.CostNotAvailable);
    }

    [Theory] // WOM-22-AC1: the review flag follows non-catalogue
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void WOM22_AC1_GivenCatalogueState_WhenFlagged_ThenReviewOnlyForOneOff(bool nonCatalogue, bool expected) =>
        Assert.Equal(expected, PartLineRules.ReviewFlag(nonCatalogue));

    [Fact] // WOM-21-AC3: no unit cost -> null cost and "Not available"; a unit cost multiplies; the text never shows 0 for missing
    public void WOM21_AC3_GivenMissingUnitCost_WhenCosted_ThenNotAvailableNeverZero()
    {
        Assert.Null(PartLineRules.LineCost(3m, null));
        Assert.Equal("Not available", PartLineRules.CostText(PartLineRules.LineCost(3m, null)));
        Assert.Equal(25m, PartLineRules.LineCost(2m, 12.5m));
        Assert.Equal("25.00", PartLineRules.CostText(25m));
        Assert.NotEqual("0.00", PartLineRules.CostText(null));
    }

    [Fact] // WOM-22-AC2: case, trailing and doubled spaces do not make a new variant
    public void WOM22_AC2_GivenVariantSpelling_WhenCompared_ThenSameDescription()
    {
        Assert.True(PartLineRules.SameDescription("Hydraulic hose 3/8 x 24", "hydraulic hose 3/8 x 24 "));
        Assert.True(PartLineRules.SameDescription("Hydraulic hose 3/8 x 24", "  HYDRAULIC  hose 3/8 x 24"));
        Assert.False(PartLineRules.SameDescription("Hydraulic hose 3/8 x 24", "Hydraulic hose 1/2 x 24"));
        Assert.False(PartLineRules.SameDescription(null, "x"));
        Assert.Equal("hydraulic hose 3/8 x 24", PartLineRules.NormalizeDescription(" Hydraulic   hose 3/8 x 24 "));
    }

    [Fact] // WOM-22-AC3: the warning appears only for an unreviewed line on a safety-flagged order (no hard stop)
    public void WOM22_AC3_GivenSafetyFlaggedOrder_WhenOneOff_ThenWarning()
    {
        Assert.Equal("Unreviewed part on a safety-flagged asset", PartLineRules.SafetyWarningFor(true, true));
        Assert.Null(PartLineRules.SafetyWarningFor(false, true));
        Assert.Null(PartLineRules.SafetyWarningFor(true, false));
    }

    [Theory] // checklist floor: zero, negative and missing quantities are invalid
    [InlineData(null, false)]
    [InlineData(0.0, false)]
    [InlineData(-1.0, false)]
    [InlineData(0.25, true)]
    [InlineData(1.0, true)]
    public void WOM21_GivenQuantity_WhenValidated_ThenOnlyPositive(double? q, bool valid) =>
        Assert.Equal(valid, PartLineRules.QuantityValid(q is null ? null : (decimal)q.Value));
}
