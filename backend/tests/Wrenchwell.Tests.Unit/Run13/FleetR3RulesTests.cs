using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Scheduling;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R3 (QA, red first where the round adds a value): the R3 rule arithmetic pushed down to the unit layer against the EXISTING public
/// APIs only (spec 9 "Unit"): the day-unit and month-unit hard maximum (PmCalendar.LatestAllowed, PD23 clamp), the two-slot month-end clamp
/// (SiteDateMath.AddMonths, DateOnly), the required-at-certify order (PackCertifyRules.Missing), and the registries the round extends
/// (ValidityDeriver.Derivations gains earliest_component_plus_months, PmEventCodes gains the signed pack record code, PackManifestKeys gains
/// custom_fields and retention_policies, RetentionAnchors gains the field-date anchor pack_record.field:&lt;code&gt; while qualification.ended
/// stays unavailable until R4). The arithmetic cases are guards (green today, kept green by the round); the registry cases are red until
/// the round lands. The gate decision (warn, block), the overdue item rules and the component-set derivation have no public API yet; they are
/// covered by the Run13 FleetR3 integration classes until the Developer exposes pure rule types. Dates are scenario-year dates (Y = the next
/// year of the run, leap cases on the first leap year from Y on), never a literal year.
/// </summary>
public sealed class FleetR3RulesTests
{
    private static readonly int Y = DateTime.UtcNow.Year + 1;

    private static int Leap()
    {
        for (var y = Y; y < Y + 4; y++)
            if (DateTime.IsLeapYear(y)) return y;
        throw new InvalidOperationException("a leap year within four years");
    }

    [Fact] // FLT-20-AC3 guard: a bus test signed 2 April plus 90 days is 1 July (days, not three months)
    public void FLT20_AC3_GivenNinetyDayMaximum_WhenFromSecondApril_ThenFirstJuly()
    {
        var max = PmCalendar.LatestAllowed(new HardMaximum(90, "days"), new PmAnchorState(new DateOnly(Y, 1, 16), null, new DateOnly(Y, 4, 2)));
        Assert.Equal(new DateOnly(Y, 7, 1), max);
        Assert.NotEqual(new DateOnly(Y, 7, 2), max);
    }

    [Fact] // FLT-20-AC4 guard: with no completion the 90 days count from the activation (10 May -> 8 August)
    public void FLT20_AC4_GivenNoCompletion_WhenActivatedTenthMay_ThenEighthAugust()
    {
        Assert.Equal(new DateOnly(Y, 8, 8), PmCalendar.LatestAllowed(new HardMaximum(90, "days"), new PmAnchorState(new DateOnly(Y, 5, 10), null, null)));
    }

    [Fact] // FLT-35-AC3 guard (PD23): 29 February plus 12 months is 28 February of the next year; 10 January plus 12 months is 10 January
    public void FLT35_AC3_GivenTwelveMonthMaximum_WhenLeapDay_ThenLastDayOfShortMonth()
    {
        var leap = Leap();
        Assert.Equal(new DateOnly(leap + 1, 2, 28), PmCalendar.LatestAllowed(new HardMaximum(12, "months"), new PmAnchorState(new DateOnly(leap, 1, 1), null, new DateOnly(leap, 2, 29))));
        Assert.Equal(new DateOnly(Y + 1, 1, 10), PmCalendar.LatestAllowed(new HardMaximum(12, "months"), new PmAnchorState(new DateOnly(Y, 1, 16), null, new DateOnly(Y, 1, 10))));
    }

    [Fact] // FLT-21-AC2 guard: 31 August plus 6 months clamps to the end of February; the later of the two slots is the effective end
    public void FLT21_AC2_GivenMonthEnd_WhenSixMonthsAdded_ThenClampedAndLaterWins()
    {
        var slot2 = SiteDateMath.AddMonths(new DateOnly(Y + 1, 8, 31), 6);
        Assert.Equal(new DateOnly(Y + 2, 2, DateTime.DaysInMonth(Y + 2, 2)), slot2);
        var slot1 = SiteDateMath.AddMonths(new DateOnly(Y, 2, 1), 12);
        Assert.Equal(slot2, slot1 > slot2 ? slot1 : slot2);
        var early = SiteDateMath.AddMonths(new DateOnly(Y, 6, 1), 6);
        var record = SiteDateMath.AddMonths(new DateOnly(Y, 3, 10), 12);
        Assert.Equal(record, record > early ? record : early);
    }

    [Fact] // FLT-22-AC3 guard: the site-local date of 22:30 Chicago on 2 March (04:30 UTC on 3 March) is 2 March, plus 3 months 2 June; 30 November plus 3 months clamps
    public void FLT22_AC3_GivenEveningInstant_WhenSiteLocalDateTaken_ThenSecondMarch()
    {
        var instant = new DateTimeOffset(Y, 3, 3, 4, 30, 0, TimeSpan.Zero);
        var local = SiteDateMath.ToSiteLocalDate(instant, "America/Chicago");
        Assert.Equal(new DateOnly(Y, 3, 2), local);
        Assert.Equal(new DateOnly(Y, 6, 2), SiteDateMath.AddMonths(local, 3));
        Assert.Equal(new DateOnly(Y + 1, 2, DateTime.DaysInMonth(Y + 1, 2)), SiteDateMath.AddMonths(new DateOnly(Y, 11, 30), 3));
    }

    [Fact] // FLT-20-AC2 / FLT-36-AC1 guard: the required-at-certify check names the empty fields in layout order (the first is the one the answer names)
    public void FLT36_AC1_GivenEmptyCertifyFields_WhenChecked_ThenNamedInLayoutOrder()
    {
        var layout = new[]
        {
            new PackLayoutFieldRule("occurred_at", "datetime", null), new PackLayoutFieldRule("tester", "user_ref", "certify"),
            new PackLayoutFieldRule("result_pushout_windows", "choice", "certify"), new PackLayoutFieldRule("result_emergency_doors", "choice", "certify"),
            new PackLayoutFieldRule("result_door_marking_lights", "choice", "certify"),
        };
        var values = new Dictionary<string, string?> { ["tester"] = Guid.NewGuid().ToString(), ["result_pushout_windows"] = "pass", ["result_emergency_doors"] = "fail" };
        Assert.Equal(["result_door_marking_lights"], PackCertifyRules.Missing(layout, values));
        Assert.Equal("required_fields_missing", PackCertifyRules.Code);
    }

    [Fact] // FLT-39 / spec 2 (red until R3): the derivation registry gains earliest_component_plus_months beside the three existing derivations
    public void FLT39_GivenDerivations_WhenRead_ThenEarliestComponentPlusMonthsAdded()
    {
        Assert.Contains("earliest_component_plus_months", ValidityDeriver.Derivations);
        foreach (var d in new[] { "inspection_hard_max", "end_of_month_plus_months", "performed_plus_days" }) Assert.Contains(d, ValidityDeriver.Derivations);
    }

    [Fact] // FLT-35 / spec 4 (red until R3): the signed pack record code is an allowed PM event code mapped to records.packsignature.signed
    public void FLT35_GivenPmEventCodes_WhenRead_ThenSignedPackRecordAllowed()
    {
        Assert.True(PmEventCodes.IsAllowed("pack_record_signed") || PmEventCodes.IsAllowed("pack_record.signed"), "the signed pack record event code is allowed");
    }

    [Fact] // FLT-19 / FLT-21 (red until R3): the manifest declares the new keys custom_fields and retention_policies
    public void FLT19_GivenManifestKeys_WhenRead_ThenCustomFieldsAndRetentionPoliciesDeclared()
    {
        Assert.Contains("custom_fields", PackManifestKeys.Declared);
        Assert.Contains("retention_policies", PackManifestKeys.Declared);
    }

    [Fact] // FLT-22 / contract 5 (red until R3): the field-date anchor pack_record.field:<code> is an available source; qualification.ended stays unavailable until R4; work_order.asset stays a relation
    public void FLT22_GivenRetentionAnchors_WhenRead_ThenFieldDateAvailableQualificationNot()
    {
        var anchors = new RetentionAnchors(null!);
        Assert.True(anchors.IsAvailableSource("pack_record.field:occurred_at"), "the field-date anchor is available");
        Assert.True(anchors.IsAvailableSource("pack_record.field:inspection_date"), "the field-date anchor takes any layout field code");
        // Developer fix (Run 13 R4, FL6, QA-listed): qualification.ended is available from R4 (FLT-47); the still-unavailable source asset.use_discontinued (R5) keeps the check
        Assert.True(anchors.IsAvailableSource("qualification.ended"), "qualification.ended is available from R4 (FLT-47)");
        Assert.False(anchors.IsAvailableSource("asset.use_discontinued"), "asset.use_discontinued stays unavailable until R5");
        Assert.True(anchors.IsKnownRelation("work_order.asset"), "the work order relation is registered");
        Assert.True(anchors.IsAvailableSource("asset.disposed"), "the slot 2 anchor is available");
    }
}
