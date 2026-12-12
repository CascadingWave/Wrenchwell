using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 12 R3 (SAF-31-AC2; Functional Spec Safety R3 3.4; QA A18): completing the per-person retraining task of an inspection deviation
/// (template safety.deviation_retraining, triggered_by the deviation entry) writes the training record of the deviation's employee: a
/// qualification scoped to the inspected procedure and the revision the inspection stamped, issued on the completion's site-local date, the
/// completer as the assessor, the employee's earlier role and type on the procedure (else the procedure requirement's type, role authorized).
/// In the completion's transaction (a failure rolls the completion back). A deviation with no employee writes nothing.
/// </summary>
public sealed class DeviationRetrainingCompletion(AppDbContext db, QualificationService qualifications) : IReviewTaskCompletedHook
{
    public const string TemplateCode = "safety.deviation_retraining";
    public const string TriggeredBy = "deviation";
    private const string EmployeeField = "employee";
    private const string ProcedureField = "procedure";

    public async Task CompletedAsync(CompletedReviewTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.TemplateCode != TemplateCode || task.TriggeredByEvent != TriggeredBy || task.TriggeredByRef is not { } entryId || task.SubjectId is not { } recordId) return;
        var entry = await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == recordId, ct);
        if (entry is null || !Guid.TryParse((string?)(JsonNode.Parse(entry.Fields) as JsonObject)?[EmployeeField], out var employee)) return;
        var record = await db.Set<PackRecord>().AsNoTracking().SingleAsync(p => p.Id == recordId, ct);
        if (!Guid.TryParse((string?)(JsonNode.Parse(record.Fields) as JsonObject)?[ProcedureField], out var documentId)) return;
        var revisionNo = await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.PackRecordId == recordId && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null).Select(l => l.TargetRevisionNo).FirstOrDefaultAsync(ct);
        var earlier = await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == employee && q.ScopeKind == QualificationScopes.Document && q.ScopeRefId == documentId)
            .OrderByDescending(q => q.ScopeRevision).ThenByDescending(q => q.CreatedAt).FirstOrDefaultAsync(ct);
        var typeId = earlier?.QualificationTypeId ?? await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.SubjectKind == "document" && r.SubjectId == documentId && r.RetiredAt == null).Select(r => (Guid?)r.QualificationTypeId).FirstOrDefaultAsync(ct)
            ?? throw new CodedException(409, "procedure_requirement_missing", "No qualification type is named for this procedure.");
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == task.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var issued = SiteDateMath.ToSiteLocalDate(task.CompletedAt, zone);
        await qualifications.AddAsync(employee, new SaveQualification(typeId, null, null, issued, null, true, null, QualificationScopes.Document, documentId, revisionNo,
            earlier?.RoleCode ?? "authorized", null, null, task.CompletedBy), ct);
    }
}
