using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R3 (REC-39, spec 4.6): the audit events related to one pack record: the record's own events and those of its signatures (record
/// signatures and the signatures of its certifications), addenda, entries, links and certifications, set-based in one query (the subquery
/// pattern of <see cref="PackAuditVisibility"/>). The caller applies the viewer's visibility (hidden types and fields) as for any audit read;
/// another organization's record id selects nothing (RLS).
/// </summary>
public static class PackAuditRelated
{
    public static IQueryable<AuditEvent> RelatedToPackRecord(this IQueryable<AuditEvent> query, AppDbContext db, Guid recordId)
    {
        ArgumentNullException.ThrowIfNull(db);
        var addenda = db.Set<PackRecordAddendum>().Where(a => a.PackRecordId == recordId).Select(a => a.Id);
        var entries = db.Set<PackRecordEntry>().Where(x => x.PackRecordId == recordId).Select(x => x.Id);
        var links = db.Set<PackRecordLink>().Where(l => l.PackRecordId == recordId).Select(l => l.Id);
        var certifications = db.Set<Certification>().Where(c => c.SubjectType == PackRecordSubject && c.SubjectId == recordId).Select(c => c.Id);
        var signatures = db.Set<RecordSignature>()
            .Where(s => s.PackRecordId == recordId || (s.CertificationId != null && certifications.Contains(s.CertificationId.Value)))
            .Select(s => s.Id);
        return query.Where(e => e.EntityId == recordId
                                || (e.EntityType == PackAuditVisibility.SignatureEntityType && signatures.Contains(e.EntityId))
                                || (e.EntityType == PackAuditVisibility.AddendumEntityType && addenda.Contains(e.EntityId))
                                || (e.EntityType == Run12SafetyValues.EntryEntityType && entries.Contains(e.EntityId))
                                || (e.EntityType == Run12SafetyValues.LinkEntityType && links.Contains(e.EntityId))
                                || (e.EntityType == PackAuditVisibility.CertificationEntityType && certifications.Contains(e.EntityId)));
    }

    /// <summary>The subject type of a certification of a pack record.</summary>
    private const string PackRecordSubject = "pack_record";
}
