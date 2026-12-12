using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets.Contracts;

// Run 12 R1d (SAF-16, SAF-19, SAF-20, SAF-21, SAF-22; Addendum S6, S8, S9; forks F503, F516, F519). QA compile skeletons, written red first: the
// unit tests (Wrenchwell.Tests.Unit/Run12/ProcedureRulesTests) assume these shapes; every body throws until the Developer implements it. This
// assembly references only SharedKernel; nothing here touches the database.

/// <summary>One revision of a procedure document as the pin rules read it: its number, its state (draft, approved, superseded) and its effective date.</summary>
public sealed record ProcedureRevisionFact(int RevisionNo, string State, DateOnly? EffectiveDate);

/// <summary>
/// S8 / F519 (SAF-20, SAF-22): the revision in force is the newest APPROVED revision (a draft is never in force and never "newer"); a pin is set
/// at safety-panel acknowledgment to the revision in force; a superseded revision is never pinned anew (422 revision_superseded).
/// </summary>
public static class ProcedurePinRules
{
    public const string SupersededCode = "revision_superseded";

    /// <summary>The newest approved revision, or null when no revision is approved.</summary>
    public static ProcedureRevisionFact? InForce(IReadOnlyList<ProcedureRevisionFact> revisions) =>
        // Gate 4 fix (CSE-5): approval supersedes every earlier revision, so only one revision was ever approved; a revision approved with a LATER
        // effective date now stays approved ABOVE the current one until DocumentEffectiveRevisionJob switches it (superseding those below), so the
        // revision in force is the LOWEST approved one (a pending revision is never in force, never pinned and never the newer banner early)
        revisions.Where(r => r.State == "approved").OrderBy(r => r.RevisionNo).FirstOrDefault();

    /// <summary>The newest approved revision above <paramref name="pinnedRevisionNo"/> (the banner's newer revision), or null; drafts never count.</summary>
    public static ProcedureRevisionFact? NewerApproved(int pinnedRevisionNo, IReadOnlyList<ProcedureRevisionFact> revisions)
    {
        var f = InForce(revisions);
        return f is not null && f.RevisionNo > pinnedRevisionNo ? f : null;
    }

    /// <summary>
    /// Throws a 422 <see cref="SupersededCode"/> CodedException ("Revision 2 is no longer in force. Use revision 3.") when
    /// <paramref name="revisionNo"/> is not the revision in force; an unknown revision number is a NotFoundException.
    /// </summary>
    public static void EnsurePinnable(int revisionNo, IReadOnlyList<ProcedureRevisionFact> revisions)
    {
        if (!revisions.Any(r => r.RevisionNo == revisionNo)) throw new NotFoundException("Revision");
        var f = InForce(revisions);
        if (f is not null && f.RevisionNo == revisionNo) return;
        throw new CodedException(422, SupersededCode, f is null ? $"Revision {revisionNo} is not in force." : SupersededMessage(revisionNo, f.RevisionNo));
    }

    /// <summary>"Revision 2 is no longer in force. Use revision 3."</summary>
    public static string SupersededMessage(int revisionNo, int inForceRevisionNo) => $"Revision {revisionNo} is no longer in force. Use revision {inForceRevisionNo}.";

    /// <summary>The acknowledgment banner: "Revision 3 was approved on 2027-04-12; you acknowledged revision 3."</summary>
    public static string AcknowledgedBanner(ProcedureRevisionFact pinned) =>
        $"Revision {pinned.RevisionNo} was approved on {Iso(pinned.EffectiveDate)}; you acknowledged revision {pinned.RevisionNo}.";

    /// <summary>The newer-revision banner: "A newer revision (4, effective 2027-04-20) has been approved".</summary>
    public static string NewerBanner(ProcedureRevisionFact newer) => $"A newer revision ({newer.RevisionNo}, effective {Iso(newer.EffectiveDate)}) has been approved";

    private static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "not set";
}

/// <summary>
/// S6 / S9 (SAF-16-AC1, SAF-19-AC4, SAF-21-AC2): the inputs of a procedure revision. The reason for change is 3 to 500 characters after trimming
/// (422 revision_note_required); the "no retraining needed" reason is 10 to 500 characters after trimming (422 retraining_reason_required); the
/// sections a revision still lacks at approval are named in one 422 required_fields_missing message (F503).
/// </summary>
public static class ProcedureRevisionRules
{
    public const string NoteRequired = "revision_note_required";
    public const string WaiverReasonRequired = "retraining_reason_required";

    /// <summary>The trimmed reason for change, or a 422 <see cref="NoteRequired"/> CodedException.</summary>
    public static string RevisionNote(string? note)
    {
        var t = note?.Trim() ?? "";
        if (t.Length < 3 || t.Length > 500) throw new CodedException(422, NoteRequired, "Give a reason for change (3 to 500 characters).");
        return t;
    }

    /// <summary>The trimmed waiver reason, or a 422 <see cref="WaiverReasonRequired"/> CodedException.</summary>
    public static string WaiverReason(string? reason)
    {
        var t = reason?.Trim() ?? "";
        if (t.Length < 10 || t.Length > 500) throw new CodedException(422, WaiverReasonRequired, "Give a reason why no retraining is needed (10 to 500 characters).");
        return t;
    }

    /// <summary>"Complete these sections before approval: stored_energy_steps." (the codes in layout order, comma separated).</summary>
    public static string SectionsMessage(IReadOnlyList<string> missing) => $"Complete these sections before approval: {string.Join(", ", missing)}.";
}
