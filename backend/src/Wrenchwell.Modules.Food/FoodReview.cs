using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R7 (FDA-36; spec Pack D R7 4.6; PD27, RC13): POST /api/v1/food/review-tasks/{taskId}/record. A person who holds the task's review role at
/// its site opens the fda_record_review record of a complete-by-record review task. A caller that is not a person acting directly is refused
/// FIRST with one food.review.refused row in its own unit (403). Another organization's task, an unknown id, a task whose template does not
/// complete by record and a caller who does not hold the role (or holds no pack_records.create at the site) all answer the same 404. The record is
/// created ONCE per task (source_ref review_task:&lt;taskId&gt;) through the keyed create (the regulated actor gate, RegulatedActorGate), status
/// open, with the reviewed subject, the task and the reviewer (the caller) written once; it is linked to the task and to the reviewed record; the
/// open task is claimed for the caller. Replays answer the same record (Created false). The product never writes the result or a finding: the
/// reviewer does, and signs slot 1 through the generic signature route; that signature completes the task (<see cref="FoodReviewCompletion"/>).
/// </summary>
public sealed class FoodReviewService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IPackActivityGuard activity, IKeyedPackRecords keyed,
    IReviewTaskRecordPort tasks, IAuditWriter audit, IRefusalAudit refusals, FoodRouteScope scope)
{
    private const string TaskEntity = "Review task";

    public async Task<FoodRecordAnswer> RecordReviewAsync(Guid taskId, CancellationToken ct = default)
    {
        await FoodRecords.RefuseNonPersonAsync(actor, refusals, FoodEvents.ReviewRefused, "review_task", taskId,
            new { actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "review_record", review_task_id = taskId, code = RegulatedActorGuard.Code }, ct);
        var task = await tasks.FactsAsync(taskId, ct);
        if (task is null || !task.CompleteByRecord || task.SubjectId is not { } subject) throw new NotFoundException(TaskEntity);
        if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.Create, task.SiteId) || !await tasks.IsHolderAsync(taskId, ct))
            throw new NotFoundException(TaskEntity);
        var sourceRef = $"review_task:{taskId}";
        if (await keyed.FindAsync(FoodPack.ReviewType, sourceRef, ct) is { } existing) return await FoodRecords.AnswerAsync(db, existing, false, ct);
        if (task.State != "open") throw new CodedException(409, ReviewCodes.InvalidTransition, "This review task is no longer open.");
        var (linkKind, assetId) = task.SubjectKind switch
        {
            ReviewSubjectKinds.PackRecord => (Run12SafetyValues.LinkPackRecord,
                await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == subject).Select(r => r.AssetId).SingleOrDefaultAsync(ct)),
            ReviewSubjectKinds.CalibrationRecord => (Run15R7Values.LinkCalibrationRecord,
                await db.Set<CalibrationRecord>().AsNoTracking().Where(r => r.Id == subject).Select(r => (Guid?)r.AssetId).SingleOrDefaultAsync(ct)),
            _ => throw new NotFoundException(TaskEntity),
        };
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == FoodPack.Code).Select(p => p.Id).SingleAsync(ct);
        await activity.EnsureActiveAsync(packId, task.SiteId, ct);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["reviewed_kind"] = task.SubjectKind, ["reviewed_id"] = subject.ToString(), ["review_task_id"] = taskId.ToString(), ["reviewed_by"] = actor.ActorId.ToString(),
        };
        var made = await scope.RunAsync(() => keyed.GetOrCreateAsync(new KeyedPackRecordRequest(FoodPack.ReviewType, task.SiteId, assetId, "Records review", fields, sourceRef), ct));
        if (made.Created)
        {
            await keyed.LinkAsync(made.Id, Run12SafetyValues.LinkReviewTask, taskId, "review_task", ct);
            await keyed.LinkAsync(made.Id, linkKind, subject, "reviewed", ct);
            await tasks.ClaimAsync(taskId, ct);
            await audit.WriteAsync(new AuditEntry(FoodEvents.ReviewRecordCreated, "pack_record", made.Id, null,
                new { review_task_id = taskId, template_code = task.TemplateCode, reviewed_kind = task.SubjectKind, reviewed_id = subject, reviewed_by = actor.ActorId },
                null, SiteId: task.SiteId), ct);
        }

        return await FoodRecords.AnswerAsync(db, made.Id, made.Created, ct);
    }
}

/// <summary>
/// Run 15 R7 (FDA-36; spec 4.6; PD27, RC13): the signature of a review record's slot (in the signing transaction, after the lock) completes the
/// review task the record names, by <see cref="IReviewTaskEngine.CompleteFromRecordAsync"/> (the due clock satisfied; the generic complete stays
/// refused), with the outcome "reviewed" or "finding recorded", audited food.review.completed. The product never says the reviewed record is
/// correct or adequate. A task no longer open is left as it is. The engine is resolved lazily (its graph reaches the record services).
/// </summary>
public sealed class FoodReviewCompletion(AppDbContext db, IAuditWriter audit, IServiceProvider services) : IPackRecordLifecycle
{
    public Task ClosedAsync(Guid packRecordId, CancellationToken ct = default) => Task.CompletedTask;

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    public async Task SlotSignedAsync(Guid packRecordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct = default)
    {
        if (afterLock) return;
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == packRecordId && t.Code == FoodPack.ReviewType
                         select new { r.Id, r.Fields, r.SiteId, r.LockedAt }).SingleOrDefaultAsync(ct);
        if (row is null || row.LockedAt is null) return; // only the final (locking) signature completes the task
        var fields = FoodRecords.Fields(row.Fields);
        if (!Guid.TryParse(fields.GetValueOrDefault("review_task_id"), out var taskId)) return;
        var state = await db.Set<ReviewTask>().AsNoTracking().Where(k => k.Id == taskId).Select(k => k.State).SingleOrDefaultAsync(ct);
        if (state != "open") return;
        var finding = fields.GetValueOrDefault("result") == "finding";
        var outcome = finding ? "finding recorded" : "reviewed";
        var signedAt = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.Id == signatureId).Select(s => s.SignedAt).SingleAsync(ct);
        await services.GetRequiredService<IReviewTaskEngine>().CompleteFromRecordAsync(taskId, outcome, signedAt, ct);
        await audit.WriteAsync(new AuditEntry(FoodEvents.ReviewCompleted, "review_task", taskId, new { state = "open" },
            new { review_task_id = taskId, review_record_id = row.Id, signature_id = signatureId, outcome, slot_no = slotNo }, null, SiteId: row.SiteId), ct);
    }
}
