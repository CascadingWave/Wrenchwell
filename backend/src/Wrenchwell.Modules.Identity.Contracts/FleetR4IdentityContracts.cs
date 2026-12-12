namespace Wrenchwell.Modules.Identity.Contracts;

// Run 13 R4 (FLT-44 to FLT-47; Functional Spec Fleet R4 sections 3, 4, 7; Addendum FL6, FL20; build contract r4_contract.md items 5, 6).
// Generic over pack data: no pack, qualification type or notification type code is named here (the basis schema, the ends-on-deactivation flag
// and the override notice type are the type's and the requirement's data).

/// <summary>The R4 identity audit events (three segments; backticked rows of docs/audit/event-catalog.md).</summary>
public static class IdentityFleetR4Events
{
    /// <summary>A qualification of a type flagged ends_on_deactivation ended by its holder's deactivation (one row per qualification).</summary>
    public const string EndedByDeactivation = "identity.qualification.ended_by_deactivation";

    /// <summary>The supervisor notice of a signing warning override was sent (names the override audit id; once per override).</summary>
    public const string OverrideNoticeSent = "identity.qualification.override_notice_sent";
}

/// <summary>The R4 identity refusal codes.</summary>
public static class IdentityFleetR4Codes
{
    /// <summary>422: a qualification save without an item its type's basis schema requires (names the item).</summary>
    public const string BasisIncomplete = "qualification_basis_incomplete";

    /// <summary>409: a correction of a qualification's ended date that would shorten a written retention stamp.</summary>
    public const string RetentionPeriodShortened = "retention_period_shortened";

    public const string ChooseBasis = "Choose a basis";
    public const string NameAssessor = "Name who assessed";
    public const string AttachEvidence = "Attach the evidence document";

    /// <summary>"Tick: has mastered the methods, procedures, tools and equipment" (the attestation text, first letter lower case).</summary>
    public static string Tick(string text) => "Tick: " + (string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text[1..]);
}
