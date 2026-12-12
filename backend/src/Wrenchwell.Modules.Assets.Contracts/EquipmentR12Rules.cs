using System.Globalization;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets.Contracts;

// Run 12 R4 (equipment: SAF-57 to SAF-61, SAF-05; Functional Spec Safety R4 sections 3, 4, 9; Addendum S19, S38; forks F528, F529).
// CONTRACT written red first by the QA Engineer (QA17): the shapes the unit tests Wrenchwell.Tests.Unit/Run12/EquipmentRulesTests assume.
// Every member throws until the Developer builds it. Pure functions, nothing here touches the database. No regulatory number lives here: the
// month bands of the idle rule set (1, 6) are pack DATA (rule set assets.idle_inspection) handed in as IdleInspectionRule; the structural
// scan Run12RoundR4Tests refuses the literals 6, 12 and 36 in this file and in the R4 core services.

/// <summary>The inspection tiers of checklist_template.inspection_tier (M124 ck_checklist_template_inspection_tier).</summary>
public static class ChecklistInspectionTiers
{
    public const string Initial = "initial";
    public const string Frequent = "frequent";
    public const string Periodic = "periodic";
}

/// <summary>The source of an out-of-service episode started by a check (F528, spec 3: assets.outofservice.set_by_check payload source).</summary>
public static class OutOfServiceSources
{
    public const string PreUse = "preuse";
    public const string Inspection = "inspection";
    public const string StepLimit = "step_limit";

    /// <summary>Run 13 R4 (FLT-48, FL21, M219): an episode set by an official out-of-service order record (no override at return).</summary>
    public const string OfficialOrder = "official_order";

    /// <summary>Run 15 R6 (FDA-28, PD26, M277): an episode set by the approval of an out-of-tolerance calibration record (reason key out_of_calibration).</summary>
    public const string Calibration = "calibration";
}

/// <summary>Run 12 R4 refusal codes of the equipment paths (spec 5; entries SAF-57 to SAF-61).</summary>
public static class EquipmentR12Codes
{
    /// <summary>409: a pre-use (or attached checklist) pass on an asset that is out of service (SAF-58).</summary>
    public const string AssetOutOfService = "asset_out_of_service";

    /// <summary>409: return to service out of standby or mothballed without the required tier inspections (SAF-60).</summary>
    public const string ReturnInspectionRequired = "return_to_service_inspection_required";

    /// <summary>409: a return-confirmation item is not passed (SAF-61).</summary>
    public const string ReturnConfirmationIncomplete = "return_confirmation_incomplete";

    /// <summary>409: the repair signer or the return signer lacks a qualification required with enforcement block at signing (SAF-61).</summary>
    public const string QualificationRequired = "qualification_required";

    /// <summary>422: an idle_since date after the site-local today (SAF-60-AC4; QA naming, the entry names only the status).</summary>
    public const string IdleSinceInFuture = "idle_since_in_future";

    /// <summary>Review fix cluster E (fixitems_r4 2): a move between idle statuses given an idle date later than the current period's (422).</summary>
    public const string IdleSinceAfterCurrent = "idle_since_after_current";
}

/// <summary>
/// One band of the rule set assets.idle_inspection: an idle period of at least <paramref name="MinMonths"/> whole calendar months and (when
/// <paramref name="BelowMonths"/> is set) fewer than <paramref name="BelowMonths"/> requires <paramref name="Tiers"/>.
/// </summary>
public sealed record IdleTierBand(int MinMonths, int? BelowMonths, IReadOnlyList<string> Tiers);

/// <summary>The rule set assets.idle_inspection as data (pack content; S38 working default: an idle period of exactly the upper bound counts as the longer band).</summary>
public sealed record IdleInspectionRule(IReadOnlyList<IdleTierBand> Bands);

/// <summary>SAF-60 / S38: whole months idle and the tiers a return to service needs.</summary>
[RuleGoverned]
public static class IdleInspectionRules
{
    /// <summary>
    /// The whole calendar months from <paramref name="idleSince"/> to <paramref name="returnOn"/>: the largest n with
    /// SiteDateMath.AddMonths(idleSince, n) &lt;= returnOn (the day clamped to the month end: 2026-08-31 + 6 = 2027-02-28). 0 when the return is
    /// less than one month after the idle date.
    /// </summary>
    public static int MonthsIdle(DateOnly idleSince, DateOnly returnOn)
    {
        // counted month by month from the idle day (the anchor), so no calendar constant is needed and the month-end clamp is SiteDateMath's
        var months = 0;
        while (SiteDateMath.AddMonths(idleSince, months + 1) <= returnOn) months++;
        return months;
    }

    /// <summary>The tiers of the first band that holds <see cref="MonthsIdle"/> (an empty list when no band holds it), in band order.</summary>
    public static IReadOnlyList<string> RequiredTiers(IdleInspectionRule rule, DateOnly idleSince, DateOnly returnOn)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var months = MonthsIdle(idleSince, returnOn);
        var band = rule.Bands.FirstOrDefault(b => months >= b.MinMonths && (b.BelowMonths is null || months < b.BelowMonths));
        return band is null ? [] : [.. band.Tiers];
    }
}

/// <summary>An inspection instance of the asset as the gate sees it: its template tier, site-local completion date, passed and sealed.</summary>
public sealed record GateInspection(string? Tier, DateOnly CompletedOn, bool Passed, bool Sealed);

/// <summary>One return-confirmation item (crane_return_confirmation): a skipped item counts as not passed (SAF-61 design).</summary>
public sealed record GateConfirmation(string Label, bool Passed);

/// <summary>
/// The facts of one return to service (IReturnToServiceGate, F529): the tiers the idle rule requires (empty when the asset is not idle),
/// the idle date, the inspections of the asset, the confirmation items when the class carries a confirmation template (null when it has none),
/// and the persons (repair signer, return signer) who lack a block-at-signing requirement (names, in that order).
/// </summary>
public sealed record ReturnGateFacts(
    IReadOnlyList<string> RequiredTiers,
    DateOnly? IdleSince,
    IReadOnlyList<GateInspection> Inspections,
    IReadOnlyList<GateConfirmation>? Confirmations,
    IReadOnlyList<string> UnqualifiedSigners);

/// <summary>The gate's answer: passed, or the refusal code with what is missing (tier codes, confirmation labels or signer names).</summary>
public sealed record ReturnGateDecision(bool Passed, string? Code, IReadOnlyList<string> Missing);

/// <summary>
/// The decision of IReturnToServiceGate (S38, F529). Order of the checks (QA reading, each a 409): 1. every required tier has a sealed,
/// passed inspection completed on or after the idle date (return_to_service_inspection_required, the missing tiers in rule order);
/// 2. every confirmation item passed (return_confirmation_incomplete, the labels not passed in template order); 3. no unqualified signer
/// (qualification_required, the names). Passed only when all three hold.
/// </summary>
[RuleGoverned]
public static class ReturnToServiceGateRules
{
    public static ReturnGateDecision Decide(ReturnGateFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var missingTiers = facts.RequiredTiers.Where(tier => !facts.Inspections.Any(i =>
            i.Passed && i.Sealed && string.Equals(i.Tier, tier, StringComparison.Ordinal) && (facts.IdleSince is null || i.CompletedOn >= facts.IdleSince.Value))).ToList();
        if (missingTiers.Count > 0) return new ReturnGateDecision(false, EquipmentR12Codes.ReturnInspectionRequired, missingTiers);
        var open = (facts.Confirmations ?? []).Where(c => !c.Passed).Select(c => c.Label).ToList();
        if (open.Count > 0) return new ReturnGateDecision(false, EquipmentR12Codes.ReturnConfirmationIncomplete, open);
        if (facts.UnqualifiedSigners.Count > 0) return new ReturnGateDecision(false, EquipmentR12Codes.QualificationRequired, [.. facts.UnqualifiedSigners]);
        return new ReturnGateDecision(true, null, []);
    }
}

/// <summary>The reason texts of an out-of-service episode started by a check (SAF-57-AC1, SAF-61-AC1, SAF-05-AC3; invariant culture).</summary>
public static class OutOfServiceReasons
{
    /// <summary>"Failed pre-use: &lt;item label&gt;".</summary>
    public static string PreUse(string itemLabel) => "Failed pre-use: " + itemLabel;

    /// <summary>"Failed inspection: &lt;item label&gt;".</summary>
    public static string Inspection(string itemLabel) => "Failed inspection: " + itemLabel;

    /// <summary>"Reading 5.1 mm outside 0 to 4.5 mm" (value, unit, the limit set's bounds; no trailing zeros; a missing unit is left out).</summary>
    public static string StepLimit(decimal value, string? unit, decimal? min, decimal? max)
    {
        var u = string.IsNullOrWhiteSpace(unit) ? string.Empty : " " + unit.Trim();
        var bounds = (min, max) switch
        {
            ({ } lo, { } hi) => $"{N(lo)} to {N(hi)}{u}",
            ({ } lo, null) => $"below {N(lo)}{u}",
            (null, { } hi) => $"above {N(hi)}{u}",
            _ => "the limits",
        };
        return min is not null && max is not null ? $"Reading {N(value)}{u} outside {bounds}" : $"Reading {N(value)}{u} {bounds}";

        static string N(decimal d) => d.ToString("0.############################", CultureInfo.InvariantCulture);
    }
}
