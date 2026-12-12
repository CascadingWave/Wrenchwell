using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 12 R1d (SAF-21; Addendum S9; forks F511, F520, F607 to F609): retraining tasks of a procedure revision. A task is an app.review_task of
/// the organization's procedure retraining template (made at the first use), subject the header pack record of the revision it is about,
/// assigned to one person (assignee_user_id), due on a date (the approval's site-local date plus the kind's retraining.due_days, pack data),
/// with its trigger (revision_approved, or a manual job_assignment_change, hazard_change or other with a reason). Completing a task writes the
/// training record: a qualification scoped to the document and the task's revision, its trainer as the assessor (or the trainer's name in the
/// basis); the earlier retraining flags clear (PEN-29 rule). Every change is audited in the caller's unit of work.
/// </summary>
public sealed class ProcedureRetrainingService(AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor, IAccessEvaluator access, QualificationService qualifications,
    IRefusalAudit refusals)
    : IProcedureRetraining
{
    private const string Entity = "Retraining task";
    private const int ReasonMin = 10;
    private const int ReasonMax = 500;
    private const int CancelReasonMin = 3;
    private const int UsersPerCall = 50;
    private const int ListMax = 1000;
    private const string Outcome = "trained";

    public async Task<int> CreateForApprovalAsync(Guid documentId, int revisionNo, Guid headerId, Guid siteId, DateOnly dueOn, CancellationToken ct = default)
    {
        var holders = await (from q in db.Set<Qualification>().AsNoTracking()
                             join u in db.Set<AppUser>().AsNoTracking() on q.UserId equals u.Id
                             where q.ScopeKind == QualificationScopes.Document && q.ScopeRefId == documentId && QualificationStatus.NotTerminal.Contains(q.Status)
                                   && (q.RoleCode == "authorized" || q.RoleCode == "affected") && u.Status == "active" && u.Id != SystemActor.Id
                             select new { q.UserId, q.EndedOn }).ToListAsync(ct);
        var now = clock.UtcNow;
        var local = await R5Reads.LocalDateAsync(db, siteId, now, ct);
        var users = holders.Where(h => Wrenchwell.SharedKernel.QualificationEndedRule.IsCurrentOn(h.EndedOn, local)).Select(h => h.UserId).Distinct().OrderBy(u => u).ToList(); // Run 16 R3 (FX16-2)
        var created = 0;
        foreach (var user in users)
        {
            if (await NewTaskAsync(user, documentId, revisionNo, headerId, siteId, dueOn, Run12ProcedureValues.TriggerRevisionApproved, null, ct) is not null) created++;
        }

        return created;
    }

    // ------------------------------------------------------------------------------------------------ the routes

    /// <summary>GET /retraining-tasks[?documentId=]: the tasks of the caller's qualifications.view sites (another organization's are never listed).</summary>
    public async Task<IReadOnlyList<RetrainingTaskView>> ListAsync(Guid? documentId, CancellationToken ct = default)
    {
        var template = await TemplateIdAsync(create: false, ct);
        if (template is null) return [];
        var query = db.Set<ReviewTask>().AsNoTracking().Where(t => t.TemplateId == template && t.AssigneeUserId != null && t.SubjectId != null);
        // Run 12 final-head review FR-1: the site and documentId predicates run in SQL BEFORE the ListMax cap (filtering after the cap could
        // answer an empty list while open tasks exist once an organization holds more than ListMax tasks)
        if (ActorKinds.IsEvaluated(actor.ActorKind))
        {
            var sites = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor($"{Areas.Qualifications}.{Actions.View}");
            if (sites is null) return [];
            if (!sites.AllSites)
            {
                var siteIds = sites.SiteIds.ToList();
                query = query.Where(t => siteIds.Contains(t.SiteId));
            }
        }

        if (documentId is { } d)
        {
            var kind = Run12SafetyValues.LinkDocumentRevision;
            query = query.Where(t => db.Set<PackRecordLink>().Any(l => l.PackRecordId == t.SubjectId && l.LinkKind == kind && l.EndedAt == null
                                                                         && db.Set<DocumentRevision>().Any(r => r.Id == l.TargetId && r.DocumentId == d)));
        }

        var rows = await query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).Take(ListMax).ToListAsync(ct);
        var views = await ViewsAsync(rows, ct);
        // the in-memory pass keeps the exact earlier semantics (ViewsAsync's first active link names the document)
        return documentId is { } doc ? [.. views.Where(v => v.DocumentId == doc)] : views;
    }

    /// <summary>POST /retraining-tasks (pack_records.create): one task per person for a trigger other than an approval; a reason of 10 to 500 characters.</summary>
    public async Task<IReadOnlyList<RetrainingTaskView>> CreateAsync(CreateRetrainingTasks req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var trigger = req.TriggerKind?.Trim();
        if (trigger is null || !Run12ProcedureValues.ManualTriggers.Contains(trigger, StringComparer.Ordinal))
            throw new CodedException(422, ProcedureTrainingCodes.TriggerInvalid, "Choose the trigger: job_assignment_change, hazard_change or other.");
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ProcedureTrainingCodes.ReasonRequired, $"Give the reason for the retraining ({ReasonMin} to {ReasonMax} characters).");
        var users = (req.UserIds ?? []).Where(u => u != Guid.Empty).Distinct().ToList();
        if (users.Count == 0) throw new ValidationException("userIds", "Choose at least one person.");
        if (users.Count > UsersPerCall) throw new ValidationException("userIds", $"Choose at most {UsersPerCall} people at a time.");
        if (req.DocumentId is not { } documentId) throw new ValidationException("documentId", "Choose the procedure.");
        var (site, kind) = await ProcedureAsync(documentId, ct);
        if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.Create, site))
            throw new ForbiddenException("You cannot enter retraining tasks at this site.");
        var revisions = await R12Procedures.RevisionsAsync(db, [documentId], ct);
        var inForce = R12Procedures.InForce(revisions);
        if (inForce?.HeaderId is not { } header) throw new CodedException(409, "procedure_not_approved", "This procedure has no approved revision yet.");
        foreach (var u in users)
        {
            if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(x => x.Id == u && x.Id != SystemActor.Id && x.Status == "active", ct)) throw new NotFoundException("User");
        }

        var local = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var due = local.AddDays(kind?.RetrainingDueDays ?? 0);
        var made = new List<ReviewTask>();
        foreach (var u in users)
        {
            if (await NewTaskAsync(u, documentId, inForce.RevisionNo, header, site, due, trigger, reason, ct) is { } t) made.Add(t);
        }

        return await ViewsAsync(made, ct);
    }

    /// <summary>POST /retraining-tasks/{id}/complete (qualifications.create): the training record, then the task done.</summary>
    public async Task<CompletedRetrainingTask> CompleteAsync(Guid id, CompleteRetrainingTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 (CSE-33, Developer ruling F1064; S14): a training record is a certification-class regulated write: a person only (S27),
        // before anything else, with exactly one records.regulatedaction.refused row in its own unit; nothing is written for the refused attempt
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, ProcedureTrainingEntityTypes.RetrainingTask, id, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "complete", subject_kind = RegulatedSubjects.Certification, reason = "human_only",
                    code = RegulatedActorGuard.Code,
                }), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        var (task, documentId, revisionNo) = await VisibleAsync(id, ct);
        if (task.State != "open") throw new CodedException(409, ProcedureTrainingCodes.TaskNotOpen, "This retraining task is already done or cancelled.");
        if (req.RevisionNo is { } asked && asked != revisionNo)
            throw new CodedException(422, ProcedureTrainingCodes.TrainingRevisionMismatch, $"This task is about revision {revisionNo}; the training was given for revision {asked}. Record the training on revision {revisionNo}, or use the task for that revision.");
        if (req.TrainedOn is not { } trainedOn) throw new ValidationException("trainedOn", "Give the date of the training.");
        // Run 12 R1 review item 6: a training is never dated after the task site's local today
        if (trainedOn > await R5Reads.LocalDateAsync(db, task.SiteId, clock.UtcNow, ct))
            throw new CodedException(422, ProcedureTrainingCodes.TrainedOnFuture, "The training date is after today at this site. Give the date the training took place.");
        var trainerName = req.TrainerName?.Trim();
        if (req.TrainerUserId is null && string.IsNullOrEmpty(trainerName)) throw new ValidationException("trainerUserId", "Name the trainer (a person or a name).");
        if (trainerName is { Length: > 200 }) throw new ValidationException("trainerName", "Keep the trainer's name to 200 characters.");
        var userId = task.AssigneeUserId!.Value;
        var earlier = await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == userId && q.ScopeKind == QualificationScopes.Document && q.ScopeRefId == documentId)
            .OrderByDescending(q => q.ScopeRevision).ThenByDescending(q => q.CreatedAt).FirstOrDefaultAsync(ct);
        var typeId = earlier?.QualificationTypeId ?? await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.SubjectKind == "document" && r.SubjectId == documentId && r.RetiredAt == null).Select(r => (Guid?)r.QualificationTypeId).FirstOrDefaultAsync(ct)
            ?? throw new CodedException(409, "procedure_requirement_missing", "No qualification type is named for this procedure.");
        var basis = trainerName is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["trainer_name"] = trainerName });
        var qualificationId = await qualifications.AddAsync(userId, new SaveQualification(typeId, null, null, trainedOn, null, true, null, QualificationScopes.Document, documentId,
            revisionNo, earlier?.RoleCode ?? "authorized", basis, null, req.TrainerUserId), ct);
        var tracked = await db.Set<ReviewTask>().SingleAsync(t => t.Id == id, ct);
        tracked.State = "done";
        tracked.Outcome = Outcome;
        tracked.CompletedBy = actor.ActorId;
        tracked.CompletedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ProcedureTrainingEvents.RetrainingTaskCompleted, ProcedureTrainingEntityTypes.RetrainingTask, id, new { state = "open" },
            new
            {
                user_id = userId, document_id = documentId, revision_no = revisionNo, qualification_id = qualificationId, trainer_user_id = req.TrainerUserId, trainer_name = trainerName,
                trained_on = trainedOn, state = tracked.State,
            }, null, SiteId: task.SiteId), ct);
        return new CompletedRetrainingTask(id, tracked.State, qualificationId, revisionNo);
    }

    /// <summary>POST /retraining-tasks/{id}/cancel {reason}: cancelled with a reason; a done or cancelled task is 409.</summary>
    public async Task<RetrainingTaskView> CancelAsync(Guid id, CancelRetrainingTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (task, _, _) = await VisibleAsync(id, ct);
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < CancelReasonMin || reason.Length > ReasonMax)
            throw new ValidationException("reason", $"Say why the task is cancelled ({CancelReasonMin} to {ReasonMax} characters).");
        if (task.State != "open") throw new CodedException(409, ProcedureTrainingCodes.TaskNotOpen, "This retraining task is already done or cancelled.");
        var tracked = await db.Set<ReviewTask>().SingleAsync(t => t.Id == id, ct);
        tracked.State = "cancelled";
        tracked.CancelReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ProcedureTrainingEvents.RetrainingTaskCancelled, ProcedureTrainingEntityTypes.RetrainingTask, id, new { state = "open" },
            new { user_id = tracked.AssigneeUserId, state = tracked.State }, reason, SiteId: tracked.SiteId), ct);
        return (await ViewsAsync([tracked], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<ReviewTask?> NewTaskAsync(Guid userId, Guid documentId, int revisionNo, Guid headerId, Guid siteId, DateOnly dueOn, string trigger, string? reason,
        CancellationToken ct)
    {
        var template = await TemplateIdAsync(create: true, ct) ?? throw new InvalidOperationException("The retraining template could not be made.");
        var exists = await db.Set<ReviewTask>().AsNoTracking().AnyAsync(t => t.TemplateId == template && t.SubjectKind == "pack_record" && t.SubjectId == headerId
                                                                             && t.AssigneeUserId == userId && t.State == "open", ct);
        if (exists) return null; // one open task per revision and person (ux_review_task_open_subject)
        var task = new ReviewTask
        {
            Id = Ids.New(), SiteId = siteId, TemplateId = template, SubjectKind = "pack_record", SubjectId = headerId, AssigneeRoleId = null, AssigneeUserId = userId, State = "open",
            DueOn = dueOn, TriggerKind = trigger, TriggerReason = reason,
        };
        db.Add(task);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ProcedureTrainingEvents.RetrainingTaskCreated, ProcedureTrainingEntityTypes.RetrainingTask, task.Id, null,
            new
            {
                user_id = userId, document_id = documentId, revision_no = revisionNo, header_record_id = headerId, due_on = dueOn, trigger_kind = trigger, reason,
            }, null, SiteId: siteId), ct);
        return task;
    }

    /// <summary>The organization's procedure retraining template (made once, claimed by its unique code).</summary>
    private async Task<Guid?> TemplateIdAsync(bool create, CancellationToken ct)
    {
        var code = Run12ProcedureValues.RetrainingTemplateCode;
        var id = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => t.Code == code).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
        if (id is not null || !create) return id;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var role = await db.Set<Role>().AsNoTracking().Where(r => r.Baseline && r.Name == BaselineRoles.Supervisor).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct)
                   ?? await db.Set<Role>().AsNoTracking().Where(r => r.Baseline).OrderBy(r => r.CreatedAt).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct)
                   ?? throw new InvalidOperationException("The organization has no baseline role for the retraining template.");
        var newId = Ids.New();
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.review_task_template (org_id, id, code, name, assignee_role_id, clock_template_code, subject_kinds, created_by, updated_by)
            VALUES ({org}, {newId}, {code}, {"Procedure retraining"}, {role}, {code}, ARRAY['pack_record']::text[], {me}, {me})
            ON CONFLICT ON CONSTRAINT uq_review_task_template_code DO NOTHING
            """, ct);
        return await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => t.Code == code).Select(t => (Guid?)t.Id).SingleAsync(ct);
    }

    /// <summary>
    /// A task of the caller's organization at one of the caller's qualifications.create sites (the writes complete and cancel; Run 12 R1 review
    /// item 2: the route's create at any site is not enough), with its document and revision; else the unknown-id 404.
    /// </summary>
    private async Task<(ReviewTask Task, Guid DocumentId, int RevisionNo)> VisibleAsync(Guid id, CancellationToken ct)
    {
        var template = await TemplateIdAsync(create: false, ct) ?? throw new NotFoundException(Entity);
        var task = await db.Set<ReviewTask>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id && t.TemplateId == template && t.AssigneeUserId != null, ct)
                   ?? throw new NotFoundException(Entity);
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Qualifications, Actions.Create, task.SiteId))
            throw new NotFoundException(Entity);
        var link = await RevisionOfHeaderAsync([task.SubjectId!.Value], ct);
        if (!link.TryGetValue(task.SubjectId!.Value, out var rev)) throw new NotFoundException(Entity);
        return (task, rev.DocumentId, rev.RevisionNo);
    }

    private async Task<Dictionary<Guid, (Guid DocumentId, int RevisionNo)>> RevisionOfHeaderAsync(IReadOnlyCollection<Guid> headers, CancellationToken ct)
    {
        var kind = Run12SafetyValues.LinkDocumentRevision;
        var rows = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                          join r in db.Set<DocumentRevision>().AsNoTracking() on l.TargetId equals r.Id
                          where headers.Contains(l.PackRecordId) && l.LinkKind == kind && l.EndedAt == null
                          select new { l.PackRecordId, r.DocumentId, r.RevisionNo, l.CreatedAt, l.Id }).ToListAsync(ct);
        // Run 13 R5 FX13-4 AC8: the FIRST active link of the header names the document (by its creation, then id), never an unordered pick
        return rows.GroupBy(r => r.PackRecordId).ToDictionary(g => g.Key, g =>
        {
            var first = g.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).First();
            return (first.DocumentId, first.RevisionNo);
        });
    }

    /// <summary>The procedure's site (its register row) and kind, or the unknown-id 404 (another organization's id answers the same).</summary>
    private async Task<(Guid Site, R12Procedures.KindInfo? Kind)> ProcedureAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await (from d in db.Set<Document>().AsNoTracking()
                         join c in db.Set<ControlledDocument>().AsNoTracking() on d.Id equals c.DocumentId
                         where d.Id == documentId && d.DocumentKindCode != null
                         select new { d.DocumentKindCode, c.SiteId }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Document");
        if (doc.SiteId is not { } site) throw new NotFoundException("Document");
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Documents, Actions.View, site))
            throw new NotFoundException("Document");
        return (site, await R12Procedures.KindAsync(db, doc.DocumentKindCode, ct));
    }

    private async Task<List<RetrainingTaskView>> ViewsAsync(IReadOnlyList<ReviewTask> tasks, CancellationToken ct)
    {
        if (tasks.Count == 0) return [];
        var revs = await RevisionOfHeaderAsync([.. tasks.Select(t => t.SubjectId!.Value).Distinct()], ct);
        var userIds = tasks.Select(t => t.AssigneeUserId!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var result = new List<RetrainingTaskView>();
        foreach (var t in tasks)
        {
            if (!revs.TryGetValue(t.SubjectId!.Value, out var rev)) continue;
            var qual = t.State == "done"
                ? await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == t.AssigneeUserId && q.ScopeKind == QualificationScopes.Document && q.ScopeRefId == rev.DocumentId
                                                                          && q.ScopeRevision == rev.RevisionNo).OrderByDescending(q => q.CreatedAt).Select(q => (Guid?)q.Id).FirstOrDefaultAsync(ct)
                : null;
            result.Add(new RetrainingTaskView(t.Id, t.AssigneeUserId!.Value, names.GetValueOrDefault(t.AssigneeUserId!.Value), rev.DocumentId, rev.RevisionNo, t.SubjectId!.Value,
                t.DueOn, t.State, t.TriggerKind ?? Run12ProcedureValues.TriggerRevisionApproved, t.TriggerReason, t.CreatedAt, t.CompletedAt, qual));
        }

        return result;
    }
}

/// <summary>
/// Run 12 R1d (SAF-35; Addendum S9, S15; forks F505, F540, F610): the scope-aware authorized-employee warning of a person on a work order at
/// assignment or start. For each asset of the order carrying a flag named by an asset_flag requirement of the check point (the shipped
/// safety.lockout_required): no procedure linked is lockout_no_procedure (and the flag requirement itself is checked by type); with procedures
/// linked, each procedure's document-subject requirements are matched by scope (document, role; <see cref="ScopedQualificationMatch"/>):
/// not_authorized or retraining_due. A procedure linked to an unflagged asset is checked the same way. Warnings only, never a block (D6, F540).
/// </summary>
public sealed class ProcedureQualificationCheck(AppDbContext db, IClock clock, IRefusalAudit ownUnitAudit, IAuditWriter audit) : IProcedureQualificationCheck
{
    public async Task<IReadOnlyList<ProcedureWarning>> ForWorkOrderAsync(Guid workOrderId, Guid userId, string checkAt, CancellationToken ct = default)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == workOrderId).Select(x => new { x.Id, x.SiteId }).SingleOrDefaultAsync(ct);
        if (w is null) return [];
        var assets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).Distinct().ToListAsync(ct);
        if (assets.Count == 0) return [];
        var requirements = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectId != null && (r.SubjectKind == "asset_flag" || r.SubjectKind == "document")).ToListAsync(ct);
        requirements = [.. requirements.Where(r => r.CheckAt.Contains(checkAt))];
        if (requirements.Count == 0) return [];
        // Run 12 R4 (S9, SAF-09): only the flag requirements naming a procedure role (role_code) are the authorized-employee warning; any other
        // flag requirement (an authorized repairer) is the qualification gate's (QualificationGate.ForWorkOrderAsync)
        var flagReqs = requirements.Where(r => r.SubjectKind == "asset_flag" && r.RoleCode != null).ToList();
        var flagIds = flagReqs.Select(r => r.SubjectId!.Value).Distinct().ToList();
        var flagged = await db.Set<AssetPackFlag>().AsNoTracking().Where(f => assets.Contains(f.AssetId) && flagIds.Contains(f.PackFlagDefinitionId) && f.ClearedAt == null)
            .Select(f => new { f.AssetId, f.PackFlagDefinitionId }).ToListAsync(ct);
        var procedures = await R12Procedures.OfAssetsAsync(db, assets, ct);
        var docIds = procedures.Select(p => p.DocumentId).Distinct().ToList();
        var identifiers = await R12Procedures.IdentifiersAsync(db, docIds, ct);
        var titles = await db.Set<Document>().AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Title, ct);
        var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "This person";
        var typeIds = requirements.Select(r => r.QualificationTypeId).Distinct().ToList();
        var typeNames = await db.Set<QualificationType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var held = (await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == userId && typeIds.Contains(q.QualificationTypeId)).ToListAsync(ct))
            .Select(q => new ScopedQualificationFact(q.QualificationTypeId, q.ScopeKind, q.ScopeRefId, q.ScopeRevision, q.RoleCode, q.RetrainingForRevision, q.EndedOn, q.ExpiresOn,
                q.Status)).ToList();
        var today = await R5Reads.LocalDateAsync(db, w.SiteId, clock.UtcNow, ct);
        var warnings = new List<ProcedureWarning>();
        var keys = new List<(string Code, Guid? DocumentId, Guid? AssetId, Guid? RequirementId)>();

        // Run 12 final-head review FR-2 (F1126): a document warning is de-duplicated per failing requirement (code, document, requirement id), so a
        // second failing requirement on the same procedure (another type or another role) is kept in the 409 body and the audit rows; the same
        // requirement reached through a second asset linked to the procedure still warns once. Flag warnings keep (code, asset).
        void Add(ProcedureWarning p, Guid? requirementId = null)
        {
            // Run 13 R5 FX13-4 F1127: the requirement id is always part of the key (a flag warning of a second requirement on the same asset is kept)
            var key = (p.Code, p.DocumentId, p.DocumentId is null ? p.AssetId : null, requirementId);
            if (keys.Contains(key)) return;
            keys.Add(key);
            warnings.Add(p);
        }

        foreach (var asset in assets)
        {
            var linked = procedures.Where(p => p.AssetId == asset).Select(p => p.DocumentId).Distinct().ToList();
            var flags = flagged.Where(f => f.AssetId == asset).Select(f => f.PackFlagDefinitionId).ToHashSet();
            if (flags.Count > 0 && linked.Count == 0)
            {
                // Run 12 R1 review item 5: labelled with the type of the flag requirement that raised it (never an unrelated requirement's type)
                var raised = flagReqs.Where(r => flags.Contains(r.SubjectId!.Value)).ToList();
                var label = raised.Select(r => typeNames.GetValueOrDefault(r.QualificationTypeId)).FirstOrDefault(n => n is not null) ?? "Procedure";
                Add(new ProcedureWarning(ScopedQualificationMatch.LockoutNoProcedure, userId, null, null, asset, label, "No procedure is linked to this lockout-required asset."));
                foreach (var r in raised)
                {
                    var m = ScopedQualificationMatch.Evaluate(new ScopedRequirementFact(r.QualificationTypeId, null, null, null, null), held, today);
                    if (!m.Matched)
                    {
                        var name = typeNames.GetValueOrDefault(r.QualificationTypeId, "Qualification");
                        Add(new ProcedureWarning(ScopedQualificationMatch.NotAuthorized, userId, null, null, asset, name,
                            $"{user} is not recorded as {name}. Give a reason to assign anyway."), r.Id);
                    }
                }

                continue;
            }

            foreach (var doc in linked)
            {
                var identifier = identifiers.GetValueOrDefault(doc) ?? titles.GetValueOrDefault(doc) ?? "this procedure";
                foreach (var r in requirements.Where(r => r.SubjectKind == "document" && r.SubjectId == doc))
                {
                    var fact = new ScopedRequirementFact(r.QualificationTypeId, r.ScopeKind ?? QualificationScopes.Document, r.ScopeRefId ?? doc, r.ScopeRevision, r.RoleCode);
                    var m = ScopedQualificationMatch.Evaluate(fact, held, today);
                    var name = typeNames.GetValueOrDefault(r.QualificationTypeId, "Qualification");
                    if (!m.Matched)
                    {
                        var role = r.RoleCode ?? "qualified";
                        Add(new ProcedureWarning(ScopedQualificationMatch.NotAuthorized, userId, doc, identifier, asset, name,
                            $"{user} is not recorded as {role} for {identifier}. Give a reason to assign anyway."), r.Id);
                    }
                    else if (m.Codes.Contains(ScopedQualificationMatch.RetrainingDue))
                    {
                        var due = held.Where(q => q.ScopeKind == fact.ScopeKind && q.ScopeRefId == fact.ScopeRefId && q.RetrainingForRevision is not null)
                            .Max(q => q.RetrainingForRevision) ?? 0;
                        Add(new ProcedureWarning(ScopedQualificationMatch.RetrainingDue, userId, doc, identifier, asset, name,
                            $"Retraining on revision {due.ToString(CultureInfo.InvariantCulture)} is due for {user} on {identifier}. Give a reason to assign anyway."), r.Id);
                    }
                }
            }
        }

        return warnings;
    }

    public async Task ShownAsync(Guid workOrderId, Guid siteId, Guid userId, string checkAt, IReadOnlyList<ProcedureWarning> warnings, bool acknowledged, string? overrideReason,
        CancellationToken ct = default, bool ownUnit = true)
    {
        if (warnings.Count == 0) return;
        var docs = warnings.Where(w => w.DocumentId is not null).Select(w => w.DocumentId!.Value).Distinct().ToArray();
        var entry = new AuditEntry(ProcedureTrainingEvents.WarningShown, ProcedureTrainingEntityTypes.Warning, workOrderId, null,
            new
            {
                work_order_id = workOrderId, user_id = userId, document_id = docs.Length == 0 ? (Guid?)null : docs[0], document_ids = docs,
                codes = warnings.Select(w => w.Code).Distinct().ToArray(), check_at = checkAt, acknowledged, override_reason = acknowledged ? overrideReason : null,
            }, null, SiteId: siteId);
        if (ownUnit) await ownUnitAudit.WriteAsync(entry, ct);
        else await audit.WriteAsync(entry, ct);
    }
}

/// <summary>
/// Run 12 R1d (SAF-35-AC5, AC6): GET /qualifications/warnings?siteId&amp;from&amp;to: the warnings shown at the site in the site-local date range
/// (identity.qualificationwarning.shown rows), abandoned ones (acknowledged false) and overrides with their reason. qualifications.view at the
/// site; another site or organization answers the unknown-site 404.
/// </summary>
public sealed class QualificationWarningReport(AppDbContext db, IActorContext actor, IAccessEvaluator access)
{
    private const int ListMax = 1000;

    public async Task<IReadOnlyList<QualificationWarningRow>> ListAsync(Guid? siteId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct)) throw new NotFoundException("Site");
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Qualifications, Actions.View, site))
            throw new NotFoundException("Site");
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site).Select(s => s.TimeZone).SingleAsync(ct);
        var action = ProcedureTrainingEvents.WarningShown;
        // Run 12 R1 review item 4: the site-local date range in SQL (from local midnight to the next local midnight after `to`), newest first,
        // the cap applied after the filter
        // Run 12 RF (r1c item 2): a row whose new_value is null or not a JSON object is dropped in SQL (jsonb @> '{}' holds for objects only),
        // before the cap
        var query = db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == action && e.SiteId == site && e.NewValue != null && EF.Functions.JsonContains(e.NewValue, "{}"));
        if (from is { } f)
        {
            var start = SiteDateMath.StartOfLocalDay(f, zone).ToUniversalTime();
            query = query.Where(e => e.OccurredAt >= start);
        }

        if (to is { } t && t < DateOnly.MaxValue)
        {
            var end = SiteDateMath.StartOfLocalDay(t.AddDays(1), zone).ToUniversalTime();
            query = query.Where(e => e.OccurredAt < end);
        }

        var rows = await query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Seq).Take(ListMax).ToListAsync(ct);
        var result = new List<QualificationWarningRow>();
        var userIds = new HashSet<Guid>();
        var parsed = new List<(AuditEvent E, JsonObject V)>();
        foreach (var e in rows)
        {
            if (e.NewValue is null || JsonNode.Parse(e.NewValue) is not JsonObject v) continue;
            parsed.Add((e, v));
            if (Guid.TryParse((string?)v["user_id"], out var u)) userIds.Add(u);
        }

        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        foreach (var (e, v) in parsed)
        {
            var user = Guid.TryParse((string?)v["user_id"], out var u) ? u : Guid.Empty;
            Guid? doc = Guid.TryParse((string?)v["document_id"], out var d) ? d : null;
            var codes = v["codes"] is JsonArray a ? a.Select(x => (string?)x).OfType<string>().ToList() : [];
            result.Add(new QualificationWarningRow(e.OccurredAt, user, names.GetValueOrDefault(user), Guid.TryParse((string?)v["work_order_id"], out var wo) ? wo : e.EntityId, doc, codes,
                (string?)v["check_at"] ?? string.Empty, v["acknowledged"] is JsonValue ack && ack.TryGetValue<bool>(out var b) && b, (string?)v["override_reason"]));
        }

        return result;
    }
}
