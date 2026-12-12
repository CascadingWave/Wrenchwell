using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R3 (SAF-25-AC2, SAF-32; Functional Spec Safety R3 sections 3.1, 3.2, 4 InspectionCertificationService; Addendum S5f, S13; forks
/// F501, F739): the certification of a periodic inspection IS the slot 2 record_signature that locks the lockout_inspection record (no
/// app.certification row). In that signature's transaction, after R1's lock (PackRecordService.LockAsync: status locked, locked_at, closed,
/// sealed, retention stamp), this hook completes the open inspection review tasks of the procedure (any of its headers; the clock template
/// safety.proc_inspection) and opens the successor of the renewing template from the inspection's time (its site-local date plus the clock),
/// writing records.inspection.certified and records.inspectionclock.renewed; a failure of either rolls the signature back. No new lock logic.
/// The certificate page (GET /pack-records/{id}/certificate) reads the locked record and its signature and writes
/// records.inspection.certificate_printed.
/// </summary>
public sealed class InspectionCertificationService(AppDbContext db, IAuditWriter audit, IServiceProvider services, InspectionEligibilityService eligibility)
    : IPackRecordLifecycle
{
    public const string Outcome = "Certified by the inspection record";

    public async Task ClosedAsync(Guid packRecordId, CancellationToken ct = default)
    {
        var hit = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == packRecordId
                         select new { Row = r, t.Code }).SingleOrDefaultAsync(ct);
        if (hit is null || hit.Code != InspectionR12Values.InspectionType || hit.Row.LockedAt is null || hit.Row.LockedBySignatureId is not { } signatureId) return;
        var row = hit.Row;
        var values = PackRecordFields.Read(row.Fields);
        if (!Guid.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldProcedure), out var doc)) return;
        var occurred = InspectionEligibilityService.OccurredAt(row) ?? row.CreatedAt; // Run 12 RF D (r3 item 7): the one occurred_at parse
        var date = await eligibility.InspectionDateAsync(row, ct);
        var headers = (await R12Procedures.RevisionsAsync(db, [doc], ct)).Where(r => r.HeaderId != null).Select(r => r.HeaderId!.Value).Distinct().ToList();
        var open = await (from task in db.Set<ReviewTask>().AsNoTracking()
                          join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on task.TemplateId equals tt.Id
                          where task.State == "open" && task.SubjectKind == ReviewSubjectKinds.PackRecord && task.SubjectId != null && headers.Contains(task.SubjectId.Value)
                                && tt.ClockTemplateCode == InspectionR12Values.ClockTemplate && task.AssigneeUserId == null
                          orderby task.CreatedAt
                          select new { task.Id, tt.Code }).ToListAsync(ct);
        var openDeviations = await db.Set<PackRecordEntry>().AsNoTracking()
            .CountAsync(e => e.PackRecordId == row.Id && e.EntryKind == InspectionR12Values.DeviationKind && e.Status == "open", ct);
        var link = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null)
            .Select(l => new { l.TargetId, l.TargetRevisionNo }).FirstOrDefaultAsync(ct);
        await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.Certified, PackRecordEntityTypes.Record, row.Id, null,
            new
            {
                pack_record_id = row.Id, signature_id = signatureId, document_id = doc, document_revision_id = link?.TargetId, revision_no = link?.TargetRevisionNo, inspection_date = date,
                open_deviations = openDeviations, completed_tasks = open.Select(t => t.Id).ToArray(),
            }, null, SiteId: row.SiteId), ct);
        var engine = services.GetRequiredService<IReviewTaskEngine>();
        foreach (var task in open)
        {
            var renewed = await engine.CompleteFromRecordAsync(task.Id, Outcome, occurred, ct);
            if (renewed.SuccessorTaskId is not { } next) continue;
            await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.ClockRenewed, ReviewEntityTypes.Task, next, null,
                new
                {
                    review_task_id = next, completed_task_id = task.Id, template_code = task.Code, pack_record_id = row.Id, document_id = doc, inspection_date = date,
                    due_local_date = renewed.SuccessorDue,
                }, null, SiteId: row.SiteId), ct);
        }
    }

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// SAF-32-AC4: the certificate of a certified inspection (404 with the unknown-id body outside the caller's organization or sites; 409
    /// record_not_certified before the certification), written records.inspection.certificate_printed in the request's transaction.
    /// </summary>
    public async Task<InspectionCertificateView> CertificateAsync(PackRecordService records, Guid recordId, CancellationToken ct)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false);
        if (type.Code != InspectionR12Values.InspectionType) throw new NotFoundException(PackRecordService.Entity);
        if (row.LockedAt is not { } lockedAt || row.LockedBySignatureId is not { } signatureId)
            throw new CodedException(409, SafetyInspectionCodes.NotCertified, SafetyInspectionCodes.NotCertifiedText);
        var values = PackRecordFields.Read(row.Fields);
        var signature = await db.Set<RecordSignature>().AsNoTracking().SingleAsync(s => s.Id == signatureId, ct);
        var doc = Guid.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldProcedure), out var d) ? d : (Guid?)null;
        var identifier = doc is { } docId ? (await R12Procedures.IdentifiersAsync(db, [docId], ct)).GetValueOrDefault(docId) : null;
        var revisionNo = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null)
            .Select(l => l.TargetRevisionNo).FirstOrDefaultAsync(ct);
        var assets = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on l.TargetId equals a.Id
                            where l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkAsset && l.EndedAt == null
                            orderby l.CreatedAt, l.Id
                            select a.Name).ToListAsync(ct);
        var roster = await db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.SlotNo == InspectionR12Values.RosterSlot && a.WithdrawnAt == null)
            .Select(a => a.AssignedUserId).ToListAsync(ct);
        var signedSlot1 = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo == InspectionR12Values.RosterSlot)
            .Select(s => s.SignerUserId).ToListAsync(ct);
        var people = roster.Concat(signedSlot1).Distinct().ToList();
        if (Guid.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldPerformedBy), out var performer)) people.Add(performer);
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var employees = roster.Concat(signedSlot1).Distinct().Select(u => names.GetValueOrDefault(u) ?? string.Empty).Where(n => n.Length > 0).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var pending = roster.Count(u => !signedSlot1.Contains(u));
        // the deviations open at the instant of the lock (recorded before it, and still open then)
        var openAtLock = await db.Set<PackRecordEntry>().AsNoTracking()
            .CountAsync(e => e.PackRecordId == row.Id && e.EntryKind == InspectionR12Values.DeviationKind && e.RecordedAt <= lockedAt
                             && (e.Status == "open" || (e.StatusChangedAt != null && e.StatusChangedAt > lockedAt)), ct);
        var zone = await eligibility.ZoneAsync(row.SiteId, ct);
        var date = DateTimeOffset.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldOccurredAt), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var occurred)
            ? SiteDateMath.ToSiteLocalDate(occurred, zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : null;
        var view = new InspectionCertificateView(row.Id, identifier, revisionNo, assets, date, employees, pending,
            Guid.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldPerformedBy), out var p) ? names.GetValueOrDefault(p) : null,
            values.GetValueOrDefault(InspectionR12Values.FieldMethod), values.GetValueOrDefault(InspectionR12Values.FieldResult), openAtLock, signature.SignerNamePrinted, signature.Meaning,
            signature.Level, Convert.ToHexStringLower(signature.RecordHash), signature.HashAlg, row.LayoutVersion, signature.SignedAt, row.Status);
        await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.CertificatePrinted, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, signature_id = signatureId, record_type = type.Code }, null, SiteId: row.SiteId), ct);
        return view;
    }
}
