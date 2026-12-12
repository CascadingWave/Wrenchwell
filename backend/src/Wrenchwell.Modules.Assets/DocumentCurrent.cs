using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13b Gate 4 (CSE-5, orchestrator ruling: "the earlier revision stays current and approved while a later effective date is pending, in the
/// stored value and on reads"): the one rule for which revision of a document is current on a date. The current revision is the newest (by
/// number) revision that is approved, or since superseded, whose effective date is on or before the date. A document none of whose revisions
/// carries an effective date keeps its stored current revision (documents without a kind behave as before). The stored
/// document.current_revision_no catches up on the effective date through <see cref="DocumentService.SwitchDueRevisionsAsync"/> (the Worker's
/// DocumentEffectiveRevisionJob); a read never writes, it computes the same answer from the dates.
/// </summary>
public static class DocumentCurrent
{
    /// <summary>The audit event of the effective-date switch (the pending revision became current; written by the Worker job, never by a read).</summary>
    public const string BecameCurrentEvent = "assets.documentrevision.became_current";

    /// <summary>The revision number current on <paramref name="day"/>, or <paramref name="stored"/> when no revision carries an effective date.</summary>
    public static int? NoOn(IEnumerable<(int RevisionNo, string State, DateOnly? EffectiveDate)> revisions, DateOnly day, int? stored)
    {
        var list = revisions.ToList();
        // a document none of whose revisions carries an effective date keeps its stored current revision (an explicit date answers the same)
        if (!list.Any(r => r.EffectiveDate is not null)) return stored;
        // review fix (G4 r2): one rule with or without an explicit date. A revision with no effective date (approved before the date was recorded)
        // governs from its approval; a first revision's effective date is its approval date (Documents.ProcedureApprovalAsync); none in force on
        // the day answers none, never the stored number (the stored number may name a revision not yet effective).
        return list.Where(r => (r.State == R5Values.RevisionApproved || r.State == R5Values.RevisionSuperseded) && (r.EffectiveDate is null || r.EffectiveDate <= day))
            .Select(r => (int?)r.RevisionNo).Max();
    }
}
