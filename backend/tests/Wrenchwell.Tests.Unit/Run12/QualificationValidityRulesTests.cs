using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first): the validity cap of a qualification type (SAF-36, Addendum S14, S38) and the PM inspection basis (SAF-05),
/// pushed down to the unit layer. Contract skeletons: Wrenchwell.Modules.Identity.Contracts/QualificationValidityR12Rules.cs and
/// Wrenchwell.Modules.Scheduling.Contracts/PmBasisR12Rules.cs (every member throws until built). The cap 36 is test data here; in the
/// product it is qualification_type.max_validity_months shipped as pack data with a citation.
/// </summary>
public sealed class QualificationValidityRulesTests
{
    private const int Cap = 36; // the shipped "Truck operator" data value (test data, never a core literal)

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    // ============================================================================ SAF-36 validity cap

    [Theory] // S38: evaluated_on + max_validity_months calendar months, month end clamped
    [InlineData("2027-02-10", "2030-02-10")] // SAF-36-AC1
    [InlineData("2028-02-29", "2031-02-28")] // leap day clamps
    [InlineData("2027-01-31", "2030-01-31")]
    [InlineData("2026-12-31", "2029-12-31")]
    public void SAF36_GivenEvaluation_WhenMaxExpiry_ThenCalendarMonths(string evaluated, string max) =>
        Assert.Equal(DateOnly.Parse(max), QualificationValidityRules.MaxExpiry(DateOnly.Parse(evaluated), Cap));

    [Fact] // SAF-36-AC1: no expiry given -> defaults to evaluated_on + 36 months
    public void SAF36_AC1_GivenNoExpiry_WhenDecided_ThenDefaultExpiry()
    {
        var d = QualificationValidityRules.Decide(D(2027, 2, 10), null, Cap);
        Assert.Null(d.Code);
        Assert.Equal(D(2030, 2, 10), d.ExpiresOn);
    }

    [Fact] // SAF-36-AC2: expiry 2030-03-01 -> 422 qualification_validity_exceeds_maximum with the latest allowed date
    public void SAF36_AC2_GivenExpiryBeyondCap_WhenDecided_ThenExceedsMaximum()
    {
        var d = QualificationValidityRules.Decide(D(2027, 2, 10), D(2030, 3, 1), Cap);
        Assert.Equal(QualificationValidityCodes.ExceedsMaximum, d.Code);
        Assert.Equal(D(2030, 2, 10), d.MaxExpiry);
    }

    [Theory] // SAF-36: the boundary - exactly the cap date is allowed, one day after is refused; an earlier expiry is kept as given
    [InlineData("2030-02-10", null)]
    [InlineData("2030-02-11", QualificationValidityCodes.ExceedsMaximum)]
    [InlineData("2028-06-30", null)]
    public void SAF36_GivenExpiryAtBoundary_WhenDecided_ThenInclusive(string expires, string? code)
    {
        var d = QualificationValidityRules.Decide(D(2027, 2, 10), DateOnly.Parse(expires), Cap);
        Assert.Equal(code, d.Code);
        if (code is null) Assert.Equal(DateOnly.Parse(expires), d.ExpiresOn);
    }

    [Fact] // SAF-36 / S38: under a capped type evaluated_on is required (422 evaluated_on_required)
    public void SAF36_GivenCappedTypeWithoutEvaluation_WhenDecided_ThenEvaluatedOnRequired() =>
        Assert.Equal(QualificationValidityCodes.EvaluatedOnRequired, QualificationValidityRules.Decide(null, D(2030, 2, 10), Cap).Code);

    [Theory] // SAF-36: a type without a cap keeps today's behaviour (expiry as given or none, no evaluation needed)
    [InlineData(null)]
    [InlineData("2040-01-01")]
    public void SAF36_GivenUncappedType_WhenDecided_ThenUnchanged(string? expires)
    {
        var e = expires is null ? (DateOnly?)null : DateOnly.Parse(expires);
        var d = QualificationValidityRules.Decide(null, e, null);
        Assert.Null(d.Code);
        Assert.Equal(e, d.ExpiresOn);
    }

    [Fact] // SAF-36-AC2: the message names the latest date and the months from the data
    public void SAF36_AC2_GivenExceeded_WhenMessage_ThenNamesDateAndMonths() =>
        Assert.Equal("Expiry cannot be later than 2030-02-10, 36 months after the evaluation", QualificationValidityRules.ExceedsMessage(D(2030, 2, 10), Cap));

    // ============================================================================ SAF-05 inspection basis

    [Theory] // SAF-05-AC1 / AC2 and the checklist floor (null, empty, whitespace, 2 and 3, 1000 and 1001 characters)
    [InlineData(true, null, null, PmBasisCodes.BasisRequired)] // AC1: no basis on a flagged asset
    [InlineData(true, "", null, PmBasisCodes.BasisRequired)]
    [InlineData(true, "   ", null, PmBasisCodes.BasisRequired)]
    [InlineData(true, PmBasisKinds.ManufacturerRecommendation, null, null)] // AC1: saves
    [InlineData(true, PmBasisKinds.RecognizedGoodPractice, null, null)]
    [InlineData(true, PmBasisKinds.OperatingExperience, null, PmBasisCodes.BasisNoteRequired)] // AC2: empty note
    [InlineData(true, PmBasisKinds.OperatingExperience, "", PmBasisCodes.BasisNoteRequired)]
    [InlineData(true, PmBasisKinds.OperatingExperience, "  ab  ", PmBasisCodes.BasisNoteRequired)] // trimmed to 2
    [InlineData(true, PmBasisKinds.OperatingExperience, "abc", null)] // 3 is enough
    [InlineData(true, PmBasisKinds.OperatingExperience, "Seal wear found at 8 months in 2026 audit", null)] // AC2: saves
    [InlineData(false, null, null, null)] // not flagged: nothing required
    [InlineData(false, PmBasisKinds.OperatingExperience, "ab", PmBasisCodes.BasisNoteRequired)] // a given basis is still validated
    [InlineData(true, "manufacturer", null, PmBasisCodes.BasisInvalid)] // unknown code
    [InlineData(false, "regulation", null, PmBasisCodes.BasisInvalid)]
    public void SAF05_GivenBasis_WhenValidated_ThenCode(bool required, string? kind, string? note, string? code) =>
        Assert.Equal(code, PmBasisRules.Validate(required, kind, note));

    [Theory] // SAF-05: the note is at most 1000 characters
    [InlineData(1000, null)]
    [InlineData(1001, PmBasisCodes.BasisNoteRequired)]
    public void SAF05_GivenLongNote_WhenValidated_ThenCapped(int length, string? code) =>
        Assert.Equal(code, PmBasisRules.Validate(true, PmBasisKinds.OperatingExperience, new string('n', length)));
}
