using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity.Contracts;

// Run 12 R4 (SAF-36; Functional Spec Safety R4 sections 2, 5, 9; Addendum S14, S38). CONTRACT written red first by the QA Engineer (QA17): the
// shapes the unit tests Wrenchwell.Tests.Unit/Run12/QualificationValidityRulesTests assume. Every member throws until the Developer builds it.
// The cap (36 for the shipped "Truck operator" type) is qualification_type.max_validity_months, pack DATA with its citation: it is passed in,
// never a literal here (structural scan Run12RoundR4Tests).

/// <summary>Run 12 R4 refusal codes of the qualification save (SAF-36).</summary>
public static class QualificationValidityCodes
{
    /// <summary>422: expires_on later than evaluated_on + the type's max_validity_months.</summary>
    public const string ExceedsMaximum = "qualification_validity_exceeds_maximum";

    /// <summary>422: no evaluated_on under a type that carries max_validity_months (QA naming; the spec says only "required when the type has a max").</summary>
    public const string EvaluatedOnRequired = "evaluated_on_required";
}

/// <summary>The outcome of the validity check: the expiry to store (the default when none was given), or the refusal code with the latest allowed expiry.</summary>
public sealed record QualificationValidityDecision(DateOnly? ExpiresOn, string? Code, DateOnly? MaxExpiry);

/// <summary>SAF-36 / S38: the evaluation cap of a qualification type.</summary>
[RuleGoverned]
public static class QualificationValidityRules
{
    /// <summary>The latest allowed expiry: <paramref name="evaluatedOn"/> + <paramref name="maxValidityMonths"/> calendar months (SiteDateMath.AddMonths, month end clamped: 2028-02-29 + 36 = 2031-02-28).</summary>
    public static DateOnly MaxExpiry(DateOnly evaluatedOn, int maxValidityMonths) => SiteDateMath.AddMonths(evaluatedOn, maxValidityMonths);

    /// <summary>
    /// No cap (<paramref name="maxValidityMonths"/> null): the given expiry unchanged, no code. Under a cap: evaluated_on missing -&gt;
    /// evaluated_on_required; expiry missing -&gt; the default <see cref="MaxExpiry"/>; expiry after it -&gt; qualification_validity_exceeds_maximum
    /// (MaxExpiry set); expiry on or before it -&gt; stored as given.
    /// </summary>
    public static QualificationValidityDecision Decide(DateOnly? evaluatedOn, DateOnly? expiresOn, int? maxValidityMonths)
    {
        if (maxValidityMonths is not { } months) return new QualificationValidityDecision(expiresOn, null, null);
        if (evaluatedOn is not { } evaluated) return new QualificationValidityDecision(expiresOn, QualificationValidityCodes.EvaluatedOnRequired, null);
        var max = MaxExpiry(evaluated, months);
        if (expiresOn is not { } expires) return new QualificationValidityDecision(max, null, max);
        return expires > max ? new QualificationValidityDecision(null, QualificationValidityCodes.ExceedsMaximum, max) : new QualificationValidityDecision(expires, null, max);
    }

    /// <summary>The 422 text: "Expiry cannot be later than 2030-02-10, 36 months after the evaluation" (the months from the type's data).</summary>
    public static string ExceedsMessage(DateOnly maxExpiry, int maxValidityMonths) =>
        $"Expiry cannot be later than {maxExpiry.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}, {maxValidityMonths.ToString(System.Globalization.CultureInfo.InvariantCulture)} months after the evaluation";
}
