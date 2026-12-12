namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 12 R4 (SAF-05; Functional Spec Safety R4 sections 2, 4, 5, 9; Addendum S19). CONTRACT written red first by the QA Engineer (QA17): the
// shapes the unit tests Wrenchwell.Tests.Unit/Run12/PmBasisRulesTests assume. Every member throws until the Developer builds it. Whether a
// basis is required is decided by DATA (the protected process_critical flag on a target asset and the pack list of basis-required PM kinds),
// never by a flag code literal in core (structural scan Run12RoundR4Tests).

/// <summary>The three inspection basis codes of pm_schedule.basis_kind (M124 ck_pm_schedule_basis_kind).</summary>
public static class PmBasisKinds
{
    public const string ManufacturerRecommendation = "manufacturer_recommendation";
    public const string RecognizedGoodPractice = "recognized_good_practice";
    public const string OperatingExperience = "operating_experience";
}

/// <summary>Run 12 R4 refusal codes of the PM save (SAF-05).</summary>
public static class PmBasisCodes
{
    /// <summary>422: a basis-required PM (flagged target asset, kind in the pack list) saved without basis_kind.</summary>
    public const string BasisRequired = "basis_required";

    /// <summary>422: operating_experience without a note of 3 to 1000 characters (trimmed).</summary>
    public const string BasisNoteRequired = "basis_note_required";

    /// <summary>422: a basis code outside the three (QA naming).</summary>
    public const string BasisInvalid = "basis_invalid";
}

/// <summary>Run 12 R4 events of the PM basis (spec 7).</summary>
public static class PmBasisEvents
{
    /// <summary>A protected flag the basis rule names was set on an asset with basis-less inspection PMs (one row listing them; the PMs keep running).</summary>
    public const string BasisMissingFlagged = "scheduling.pmschedule.basis_missing_flagged";
}

/// <summary>SAF-05: the basis validation of PmScheduleSupport.</summary>
public static class PmBasisRules
{
    /// <summary>
    /// null when the basis is acceptable. Order: an unknown <paramref name="basisKind"/> -&gt; basis_invalid; a blank kind when
    /// <paramref name="basisRequired"/> -&gt; basis_required; operating_experience with a trimmed note shorter than 3 or longer than 1000 -&gt;
    /// basis_note_required. A blank kind when not required is acceptable (the note is then ignored).
    /// </summary>
    public static string? Validate(bool basisRequired, string? basisKind, string? basisNote)
    {
        if (string.IsNullOrWhiteSpace(basisKind)) return basisRequired ? PmBasisCodes.BasisRequired : null;
        var kind = basisKind.Trim();
        if (!Kinds.Contains(kind, StringComparer.Ordinal)) return PmBasisCodes.BasisInvalid;
        if (kind != PmBasisKinds.OperatingExperience) return null;
        var note = basisNote?.Trim() ?? string.Empty;
        return note.Length is >= NoteMin and <= NoteMax ? null : PmBasisCodes.BasisNoteRequired;
    }

    /// <summary>The note bounds of operating_experience (M124 ck_pm_schedule_basis_note: 3 to 1000 characters trimmed; a column bound, not a rule value).</summary>
    public const int NoteMin = 3;

    public const int NoteMax = 1000;

    public static IReadOnlyList<string> Kinds { get; } = [PmBasisKinds.ManufacturerRecommendation, PmBasisKinds.RecognizedGoodPractice, PmBasisKinds.OperatingExperience];
}
