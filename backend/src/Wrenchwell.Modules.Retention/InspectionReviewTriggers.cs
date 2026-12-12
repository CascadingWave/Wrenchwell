using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R3 (SAF-25, SAF-26; Functional Spec Safety R3 sections 3.1, 4 ReviewTaskEventCreator; Addendum S6, S11; forks F509, F739): the
/// subjects of the procedure inspection review tasks the event starter (ClockEventStarterJob) creates from the allow-listed codes.
/// <list type="bullet">
/// <item>document_revision_approved (assets.documentrevision.approved of a procedure revision): ONE task per procedure, on the header pack record
/// of the approved revision, its regulated due clock from the approval's instant; when any task of the template exists on any header of the
/// procedure (a later revision's approval, a replay) nothing is created. records.inspectionclock.started is written with the task.</item>
/// <item>work_order_pinned / lockout_record_opened (a use of a procedure): only for a procedure with an ACTIVE rarely-used marker, no open use
/// task, an open inspection task to share the maximum with, and no certified inspection dated on or after the use: one use task on the
/// open task's subject with its due clock started where the open one started (the same maximum, S11), triggered_by_event and triggered_by_ref
/// (the work order or the lockout record) stamped; records.inspectionclock.use_triggered.</item>
/// </list>
/// Other templates and codes are left to the PEN-10 rule (null). Reads only; the starter writes the task and the event in its savepoint.
/// </summary>
public sealed class InspectionReviewTriggers(AppDbContext db) : IReviewEventSubjects
{
    public async Task<IReadOnlyList<ReviewEventSubject>?> SubjectsAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(row);
        return template.CreateOnEventCode switch
        {
            ClockEventCodes.DocumentRevisionApproved => await FirstApprovalAsync(template, row, ct),
            ClockEventCodes.WorkOrderPinned or ClockEventCodes.LockoutRecordOpened => await UseAsync(template, row, ct),
            _ => null,
        };
    }

    private async Task<IReadOnlyList<ReviewEventSubject>> FirstApprovalAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct)
    {
        var revision = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == row.EntityId).Select(r => new { r.Id, r.DocumentId }).SingleOrDefaultAsync(ct);
        if (revision is null) return [];
        var revisions = await R12Procedures.RevisionsAsync(db, [revision.DocumentId], ct);
        var header = revisions.FirstOrDefault(r => r.Id == revision.Id)?.HeaderId;
        if (header is not { } h) return [];
        var headers = revisions.Where(r => r.HeaderId != null).Select(r => r.HeaderId!.Value).ToList();
        // the first approval only: a task of this template on any header of the procedure means the clock already runs (or ran)
        if (await db.Set<ReviewTask>().AsNoTracking().AnyAsync(t => t.TemplateId == template.Id && t.SubjectKind == ReviewSubjectKinds.PackRecord && t.SubjectId != null
                                                                    && headers.Contains(t.SubjectId.Value), ct))
            return [];
        var site = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == h).Select(p => (Guid?)p.SiteId).SingleOrDefaultAsync(ct);
        if (site is not { } siteId) return [];
        var identifier = (await R12Procedures.IdentifiersAsync(db, [revision.DocumentId], ct)).GetValueOrDefault(revision.DocumentId);
        return [new ReviewEventSubject(ReviewSubjectKinds.PackRecord, h, siteId, row.OccurredAt, null, null, SafetyInspectionEvents.ClockStarted,
            new Dictionary<string, object?> { ["document_id"] = revision.DocumentId, ["document_revision_id"] = revision.Id, ["procedure_identifier"] = identifier, ["approved_at"] = row.OccurredAt })];
    }

    private async Task<IReadOnlyList<ReviewEventSubject>> UseAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct)
    {
        var payload = row.Payload is null ? null : JsonNode.Parse(row.Payload) as JsonObject;
        Guid? doc = null;
        Guid useRef = row.EntityId;
        if (template.CreateOnEventCode == ClockEventCodes.WorkOrderPinned)
        {
            doc = Guid.TryParse((string?)payload?["document_id"], out var d) ? d : null;
            if (Guid.TryParse((string?)payload?["work_order_id"], out var wo)) useRef = wo;
        }
        else
        {
            // R5 (F739m): a lockout record opened (records.packrecord.created of a lockout_record) names its procedure by its document_revision link
            if ((string?)payload?["record_type"] != InspectionR12Values.LockoutRecordType) return [];
            var revision = await db.Set<PackRecordLink>().AsNoTracking()
                .Where(l => l.PackRecordId == row.EntityId && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null)
                .OrderBy(l => l.CreatedAt).Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
            doc = revision is { } revId
                ? await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == revId).Select(r => (Guid?)r.DocumentId).SingleOrDefaultAsync(ct)
                : null;
        }

        if (doc is not { } documentId) return [];
        var headers = (await R12Procedures.RevisionsAsync(db, [documentId], ct)).Where(r => r.HeaderId != null).Select(r => r.HeaderId!.Value).ToList();
        if (headers.Count == 0) return [];
        if (!await ActiveMarkerAsync(documentId, ct)) return [];
        var subjects = db.Set<ReviewTask>().AsNoTracking().Where(t => t.State == "open" && t.SubjectKind == ReviewSubjectKinds.PackRecord && t.SubjectId != null
                                                                      && headers.Contains(t.SubjectId.Value));
        // R5 (F739m): the use templates of the clock (the pin listener and the lockout listener) share one open use task (dedupe across both)
        var useTemplates = await db.Set<ReviewTaskTemplate>().AsNoTracking()
            .Where(tt => tt.ClockTemplateCode == template.ClockTemplateCode
                         && (tt.CreateOnEventCode == ClockEventCodes.WorkOrderPinned || tt.CreateOnEventCode == ClockEventCodes.LockoutRecordOpened))
            .Select(tt => tt.Id).ToListAsync(ct);
        if (!useTemplates.Contains(template.Id)) useTemplates.Add(template.Id);
        if (await subjects.AnyAsync(t => useTemplates.Contains(t.TemplateId), ct)) return []; // one open use task (dedupe)
        var shared = await (from t in subjects
                            join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tt.Id
                            join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals (Guid?)k.Id
                            where tt.ClockTemplateCode == template.ClockTemplateCode && !useTemplates.Contains(tt.Id) && k.StartedAt != null
                            orderby t.CreatedAt
                            select new { t.SubjectId, t.SiteId, k.StartedAt }).FirstOrDefaultAsync(ct);
        if (shared is null) return [];
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == shared.SiteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";
        var used = SiteDateMath.ToSiteLocalDate(row.OccurredAt, zone);
        if (await InspectedOnOrAfterAsync(documentId, used, zone, ct)) return [];
        return [new ReviewEventSubject(ReviewSubjectKinds.PackRecord, shared.SubjectId!.Value, shared.SiteId, shared.StartedAt!.Value, template.CreateOnEventCode, useRef,
            SafetyInspectionEvents.ClockUseTriggered, new Dictionary<string, object?> { ["document_id"] = documentId, ["used_on"] = used, ["use_ref"] = useRef })];
    }

    /// <summary>An active procedure_inspection_marker names the procedure.</summary>
    private async Task<bool> ActiveMarkerAsync(Guid documentId, CancellationToken ct)
    {
        var text = documentId.ToString();
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [InspectionR12Values.FieldProcedure] = text });
        return await (from p in db.Set<PackRecord>().AsNoTracking()
                      join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                      where t.Code == InspectionR12Values.MarkerType && p.Status == InspectionR12Values.MarkerActive && EF.Functions.JsonContains(p.Fields, json)
                      select p.Id).AnyAsync(ct);
    }

    /// <summary>A certified (locked) inspection of the procedure dated on or after the use (site-local dates).</summary>
    private async Task<bool> InspectedOnOrAfterAsync(Guid documentId, DateOnly used, string zone, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [InspectionR12Values.FieldProcedure] = documentId.ToString() });
        var dates = await (from p in db.Set<PackRecord>().AsNoTracking()
                           join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                           where t.Code == InspectionR12Values.InspectionType && p.LockedAt != null && EF.Functions.JsonContains(p.Fields, json)
                           select p.Fields).ToListAsync(ct);
        foreach (var f in dates.Select(PackRecordFields.Read))
        {
            if (DateTimeOffset.TryParse(f.GetValueOrDefault(InspectionR12Values.FieldOccurredAt), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var at) && SiteDateMath.ToSiteLocalDate(at, zone) >= used)
                return true;
        }

        return false;
    }
}
