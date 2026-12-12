namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R2c (SAF-49, SAF-52, SAF-53; Addendum S17 (k) (l) (m), S18; forks F544, F684): the names the permit program review, the board and the
/// offline start read. The problem field and the review record type are the S18 names of the Safety pack's permit data (structure, not a
/// regulatory value); the review reminder goes to the holders of the Safety Coordinator role template at the site.
/// </summary>
public static class PermitR2cValues
{
    /// <summary>The post_sign field whose entries are the problems noted on a permit (SAF-48 AC3, S18).</summary>
    public const string ProblemsField = "problems_noted";

    /// <summary>The pack record type of the permit program review (shipped safety_permits, S18).</summary>
    public const string ReviewRecordType = "permit_program_review";

    /// <summary>The reminder_log item type of a review claim (M120) and the claim threshold.</summary>
    public const string ReviewItemType = "permit_program_review";

    public const string ReviewThreshold = "program_review";

    /// <summary>The role template whose holders at the site are reminded of a due review (S18).</summary>
    public const string ReviewAudienceRoleTemplate = "safety_coordinator";

    /// <summary>The reminder_log threshold of the daily past-end alert of a permit (SAF-53 AC2).</summary>
    public const string PastEndThreshold = "past_end";

    /// <summary>Why a permit is on the review list.</summary>
    public const string ListedProblems = "problems";

    public const string ListedIncident = "incident";
    public const string ListedByDate = "by_date";

    /// <summary>The link the permit_board list tile opens (the board screen, F536).</summary>
    public const string BoardLink = "/permits";
}
