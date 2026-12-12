using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using A = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentStates;
using R = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentRules;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Work order assignment and the unassigned queue (Run 3 R3b: WOM-09, WOM-11; Functional Spec Work Orders v1 sections 6.2
/// AS1-AS4, 6.1 WO9 and 7.3; contract F47, F48). One row per assignee in app.work_order_assignment (a person or a team);
/// released and superseded rows are kept as history. Every event is written on the assignment row (entity
/// work_order_assignment), so the order keeps exactly one workorders.workorder.* event per step. The qualification check
/// (REUSE IQualificationCheck) only warns (D6): proceeding needs an acknowledgement and a reason, recorded once per order and
/// person through RecordOverrideAsync. The pick race (AS2): picks of one order are serialized by a row lock on the order,
/// and the partial unique index ux_work_order_assignment_pick refuses a second active pick in any case (409 wo_already_taken).
/// </summary>
public sealed partial class WorkOrderService
{
    private const string AssignmentEntity = "Assignment";
    private const int AssignmentReasonMax = 500; // warning_override_reason and the release reason (M036 CHECK)
    private const int AssigneesPerCall = 50;
    private const int WarningCodesMax = 20; // ck_work_order_assignment_warning_codes (M036)

    private bool IsPerson => actor.ActorKind == ActorKind.User;

    /// <summary>The id written as the actor of an assignment change: the person, or the system user for a job.</summary>
    private Guid ActorUserId => IsPerson ? actor.ActorId : SystemActor.Id;

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>Spec 6.2: queue statuses with no live row (a released, superseded or inactive-flagged row does not count).</summary>
    private IQueryable<WorkOrder> UnassignedOnly(IQueryable<WorkOrder> rows)
    {
        var statuses = R.QueueStatuses.ToArray();
        return rows.Where(w => statuses.Contains(w.Status)
                               && !db.Set<WorkOrderAssignment>().Any(a => a.WorkOrderId == w.Id && a.State == A.Active && a.AssigneeInactiveAt == null));
    }

    /// <summary>B12 / F51: the active rows of an order (the assignee panel), flagged inactive ones included.</summary>
    private async Task<IReadOnlyList<WorkOrderAssigneeView>> AssigneesAsync(Guid workOrderId, CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId && a.State == A.Active)
            .OrderBy(a => a.AssignedAt).ThenBy(a => a.Id).ToListAsync(ct);
        return await AssigneeViewsAsync(rows, ct);
    }

    private async Task<IReadOnlyList<WorkOrderAssigneeView>> AssigneeViewsAsync(IReadOnlyList<WorkOrderAssignment> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var userIds = rows.Where(r => r.AssigneeUserId != null).Select(r => r.AssigneeUserId!.Value).Concat(rows.Select(r => r.AssignedBy)).Distinct().ToList();
        var teamIds = rows.Where(r => r.AssigneeTeamId != null).Select(r => r.AssigneeTeamId!.Value).Distinct().ToList();
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var teams = await db.Set<Team>().AsNoTracking().Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return rows.Select(r => new WorkOrderAssigneeView(r.Id, r.AssigneeUserId is not null ? "person" : "team", r.AssigneeUserId, r.AssigneeTeamId,
            r.AssigneeUserId is { } u ? users.GetValueOrDefault(u, string.Empty) : teams.GetValueOrDefault(r.AssigneeTeamId!.Value, string.Empty),
            r.AssigneeInactiveAt is not null, r.WarningCodes, r.Origin, r.AssignedAt, users.GetValueOrDefault(r.AssignedBy))).ToList();
    }

    private async Task<List<AssignmentSnapshot>> SnapshotsAsync(Guid workOrderId, CancellationToken ct) =>
        await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId)
            .Select(a => new AssignmentSnapshot(a.Id, a.AssigneeUserId, a.AssigneeTeamId, a.State, a.AssigneeInactiveAt)).ToListAsync(ct);

    private static AssignmentSnapshot Snapshot(WorkOrderAssignment a) => new(a.Id, a.AssigneeUserId, a.AssigneeTeamId, a.State, a.AssigneeInactiveAt);

    // ------------------------------------------------------------------------------------------------ WO9 start

    /// <summary>
    /// WO9 (spec 6.1, Developer rulings): who may start now. An unassigned order is taken by its starter when the starter may
    /// pick it (technician) or assign it (supervisor, administrator): Take. An assigned order is started by a live assignee or
    /// a current member of an assigned team (who becomes the executor: Take), or by a holder of work_orders.assign at the site
    /// (a supervisor starting someone else's order, no new row). A system actor is not checked.
    /// </summary>
    private async Task<(bool Allowed, bool Take)> StartAssigneeAsync(WorkOrder w, CancellationToken ct)
    {
        if (access.IsSystem || !IsPerson) return (true, false);
        var me = actor.ActorId;
        var live = (await SnapshotsAsync(w.Id, ct)).Where(R.IsLive).ToList();
        if (live.Count == 0)
        {
            var may = await access.HasForSiteAsync(Areas.WorkOrders, Actions.Pick, w.SiteId, ct) || await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct);
            return (may, may);
        }

        if (live.Any(r => r.UserId == me)) return (true, false);
        var teams = live.Where(r => r.TeamId is not null).Select(r => r.TeamId!.Value).ToList();
        if (teams.Count > 0 && await db.Set<TeamMember>().AnyAsync(m => teams.Contains(m.TeamId) && m.UserId == me && m.LeftOn == null, ct)) return (true, true);
        return (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct), false);
    }

    /// <summary>WO9: the starter takes the order (origin start; audited as a pick on the new row).</summary>
    private async Task TakeOnStartAsync(WorkOrder w, CancellationToken ct)
    {
        var row = NewRow(w.Id, actor.ActorId, null, WorkOrderAssignmentValues.OriginStart, [], null);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await AssignmentAuditAsync(WorkOrderEvents.AssignmentPicked, row, w, null, null, ct);
    }

    /// <summary>The person who started the order last (the executor, AS3 guard).</summary>
    private async Task<Guid?> ExecutorAsync(Guid workOrderId, CancellationToken ct) =>
        await db.Set<WorkOrderStatusEvent>().AsNoTracking().Where(e => e.WorkOrderId == workOrderId && e.Transition == WorkOrderTransitions.Start)
            .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).Select(e => e.ActorUserId).FirstOrDefaultAsync(ct);

    // ------------------------------------------------------------------------------------------------ AS1 assign

    /// <summary>
    /// AS1: people and/or one team in one call, each evaluated separately (one not assignable is listed as refused, the rest
    /// are assigned). With unacknowledged qualification warnings nothing is assigned (409 qualification_warning with the
    /// warnings); acknowledging needs a reason (422).
    /// </summary>
    public async Task<AssignResult> AssignAsync(Guid id, AssignRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, "You cannot assign work orders at this site.", ct);
        var users = (req.UserIds ?? []).Where(u => u != Guid.Empty).Distinct().ToList();
        if (users.Count == 0 && req.TeamId is null) throw new ValidationException("userIds", "Choose at least one person or a team.");
        if (users.Count > AssigneesPerCall) throw new ValidationException("userIds", $"Choose at most {AssigneesPerCall} people at a time.");
        var (ack, reason) = Acknowledgement(req.AcknowledgeWarnings, req.Reason);
        if (R.AssignRefusal(w.Status) is { } sealedCode) throw new CodedException(409, sealedCode, "This work order is closed, cancelled or declined and cannot be assigned.");

        var live = (await SnapshotsAsync(w.Id, ct)).Where(R.IsLive).ToList();
        var required = await RequiredQualificationsAsync(w, ct);
        var warned = await WarnedUsersAsync(w.Id, ct);
        var refused = new List<AssignmentRefusal>();
        var accepted = new List<(Guid User, IReadOnlyList<AssignmentWarning> Warnings)>();
        foreach (var user in users)
        {
            if (await PersonRefusalAsync(w, user, live, ct) is { } r)
            {
                refused.Add(r);
                continue;
            }

            // Run 12 R1d (SAF-35, F540): the scope-aware warnings join the Run 3 warnings (warned once per order and person, WOM-11-AC4)
            var procedureWarnings = R.ShouldWarn(user, warned) ? await ProcedureWarningsAsync(w, user, QualificationCheckPoints.Assignment, ct) : [];
            if (procedureWarnings.Count > 0) await procedureChecks.ShownAsync(w.Id, w.SiteId, user, QualificationCheckPoints.Assignment, procedureWarnings, ack, reason, ct);
            accepted.Add((user, [.. await WarningsAsync(user, required, warned, ct), .. AsAssignmentWarnings(procedureWarnings)]));
        }

        Guid? team = null;
        if (req.TeamId is { } teamId)
        {
            if (await TeamRefusalAsync(w, teamId, live, ct) is { } r) refused.Add(r);
            else team = teamId;
        }

        var warnings = accepted.SelectMany(a => a.Warnings).ToList();
        if (warnings.Count > 0 && !ack) throw WarningRefusal(warnings);

        var rows = new List<WorkOrderAssignment>();
        foreach (var (user, userWarnings) in accepted)
        {
            rows.Add(NewRow(w.Id, user, null, WorkOrderAssignmentValues.OriginAssign, userWarnings, userWarnings.Count > 0 ? reason : null));
        }

        if (team is { } t) rows.Add(NewRow(w.Id, null, t, WorkOrderAssignmentValues.OriginAssign, [], null));
        if (rows.Count > 0)
        {
            db.AddRange(rows);
            await SaveAssignmentsAsync(ct);
            foreach (var row in rows)
            {
                await AssignmentAuditAsync(WorkOrderEvents.AssignmentAssigned, row, w, null, row.WarningOverrideReason, ct);
                await OverrideIfWarnedAsync(row, w, accepted.FirstOrDefault(a => a.User == row.AssigneeUserId).Warnings, reason, ct);
                await NotifyAssigneeAsync(w, row, "Assigned to you", ct);
            }

            log.LogInformation("Work order {WorkOrderId}: {Count} assignment(s) added, {Refused} refused", w.Id, rows.Count, refused.Count);
            // Run 13 R4 (FLT-45-AC2): an empty responsible inspector field takes the first qualified assignee
            await ResponsibleDefaultAsync(w, [.. rows.Where(r => r.AssigneeUserId is not null).Select(r => r.AssigneeUserId!.Value)], ct);
        }

        return new AssignResult(await AssigneeViewsAsync(rows, ct), refused, warnings, await GetAsync(w.Id, ct));
    }

    // ------------------------------------------------------------------------------------------------ AS2 pick

    /// <summary>
    /// AS2: the caller takes an order from the unassigned queue. Picks of one order are serialized (row lock on the order), so
    /// the second of two simultaneous picks sees the first and answers 409 wo_already_taken "Already taken by &lt;name&gt;"; the
    /// partial unique index ux_work_order_assignment_pick is the floor. The order's creator is told.
    /// </summary>
    public async Task<WorkOrderView> PickAsync(Guid id, PickRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Pick, w.SiteId, "You cannot pick work orders at this site.", ct);
        if (!IsPerson) throw new ForbiddenException("Only a person can pick a work order.");
        var (ack, reason) = Acknowledgement(req.AcknowledgeWarnings, req.Reason);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");

        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.work_order WHERE id = {w.Id} FOR UPDATE", ct);
        var rows = await SnapshotsAsync(w.Id, ct);
        if (R.PickRefusal(w.Status, rows) is { } refusal)
        {
            if (refusal == WorkOrderCodes.AlreadyTaken) throw await AlreadyTakenAsync(rows, ct);
            throw new CodedException(409, refusal, "This work order is not in the unassigned queue.");
        }

        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        var warnings = await WarningsAsync(actor.ActorId, await RequiredQualificationsAsync(w, ct), await WarnedUsersAsync(w.Id, ct), ct);
        if (warnings.Count > 0 && !ack) throw WarningRefusal(warnings);

        var row = NewRow(w.Id, actor.ActorId, null, WorkOrderAssignmentValues.OriginPick, warnings, warnings.Count > 0 ? reason : null);
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, WorkOrderCodes.AlreadyTaken, "Already taken by another person.");
        }

        await AssignmentAuditAsync(WorkOrderEvents.AssignmentPicked, row, w, null, row.WarningOverrideReason, ct);
        await OverrideIfWarnedAsync(row, w, warnings, reason, ct);
        var me = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == actor.ActorId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? actor.ActorName;
        await notices.CreatorAsync(w, $"Picked by {me}", $"picked:{row.Id:N}", ct);
        log.LogInformation("Work order {WorkOrderId} picked by {UserId}", w.Id, actor.ActorId);
        return await GetAsync(w.Id, ct);
    }

    private async Task<CodedException> AlreadyTakenAsync(IReadOnlyList<AssignmentSnapshot> rows, CancellationToken ct)
    {
        var holder = rows.Where(R.IsLive).Select(r => r.UserId).FirstOrDefault(u => u is not null);
        var name = holder is { } h ? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == h).Select(u => u.FullName).SingleOrDefaultAsync(ct) : null;
        return new CodedException(409, WorkOrderCodes.AlreadyTaken, $"Already taken by {name ?? "another person"}.",
            new Dictionary<string, object?> { ["takenBy"] = name });
    }

    // ------------------------------------------------------------------------------------------------ AS3 release, AS4 reassign

    /// <summary>AS3: the assignee, or a holder of work_orders.assign, releases a row; not while its person is working on the order unless a supervisor.</summary>
    public async Task<WorkOrderView> ReleaseAsync(Guid id, Guid assignmentId, ReleaseAssignmentRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        var row = await db.Set<WorkOrderAssignment>().SingleOrDefaultAsync(a => a.Id == assignmentId && a.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(AssignmentEntity);
        var reason = Clean(req.Reason);
        if (reason is { Length: > AssignmentReasonMax }) throw new ValidationException("reason", $"Keep the reason to {AssignmentReasonMax} characters.");
        var mayAssign = await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct);
        var supervisor = await access.HasForSiteAsync(Areas.WorkOrders, Actions.Override, w.SiteId, ct);
        var caller = IsPerson ? actor.ActorId : Guid.Empty;
        switch (R.ReleaseRefusal(Snapshot(row), caller, mayAssign || access.IsSystem, supervisor || access.IsSystem, w.Status, await ExecutorAsync(w.Id, ct)))
        {
            case WorkOrderCodes.Forbidden: throw new ForbiddenException("Only the assignee or a planner can release this assignment.");
            case WorkOrderCodes.AssignmentNotActive: throw new CodedException(409, WorkOrderCodes.AssignmentNotActive, "This assignment was already released or replaced.");
            case WorkOrderCodes.InProgress: throw new CodedException(409, WorkOrderCodes.InProgress, "This person is working on the order. A supervisor can release it.");
        }

        if (R.AssignRefusal(w.Status) is { } sealedCode) throw new CodedException(409, sealedCode, "This work order is closed, cancelled or declined.");
        row.State = A.Released;
        row.ReleasedAt = clock.UtcNow;
        row.ReleasedBy = ActorUserId;
        await db.SaveChangesAsync(ct);
        await AssignmentAuditAsync(WorkOrderEvents.AssignmentReleased, row, w, new { state = A.Active }, reason, ct);
        log.LogInformation("Work order {WorkOrderId} assignment {AssignmentId} released", w.Id, row.Id);
        return await GetAsync(w.Id, ct);
    }

    /// <summary>AS4: the row is superseded (kept) and a new active row is created by the AS1 rules; one reassigned event on the new row.</summary>
    public async Task<WorkOrderView> ReassignAsync(Guid id, Guid assignmentId, ReassignRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, "You cannot assign work orders at this site.", ct);
        var old = await db.Set<WorkOrderAssignment>().SingleOrDefaultAsync(a => a.Id == assignmentId && a.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(AssignmentEntity);
        if (!R.ValidTarget(req.UserId, req.TeamId)) throw new ValidationException("userId", "Choose one person or one team.");
        var (ack, reason) = Acknowledgement(req.AcknowledgeWarnings, req.Reason);
        if (R.AssignRefusal(w.Status) is { } sealedCode) throw new CodedException(409, sealedCode, "This work order is closed, cancelled or declined and cannot be assigned.");
        if (old.State != A.Active) throw new CodedException(409, WorkOrderCodes.AssignmentNotActive, "This assignment was already released or replaced.");

        var live = (await SnapshotsAsync(w.Id, ct)).Where(R.IsLive).ToList();
        var refusal = req.UserId is { } u ? await PersonRefusalAsync(w, u, live, ct) : await TeamRefusalAsync(w, req.TeamId!.Value, live, ct);
        if (refusal is not null) throw new CodedException(422, refusal.Code, refusal.Message);
        IReadOnlyList<AssignmentWarning> warnings = req.UserId is { } person
            ? await WarningsAsync(person, await RequiredQualificationsAsync(w, ct), await WarnedUsersAsync(w.Id, ct), ct)
            : [];
        if (req.UserId is { } reassignee && R.ShouldWarn(reassignee, await WarnedUsersAsync(w.Id, ct))) // Run 12 R1d (SAF-35, F540)
        {
            var procedureWarnings = await ProcedureWarningsAsync(w, reassignee, QualificationCheckPoints.Assignment, ct);
            if (procedureWarnings.Count > 0) await procedureChecks.ShownAsync(w.Id, w.SiteId, reassignee, QualificationCheckPoints.Assignment, procedureWarnings, ack, reason, ct);
            warnings = [.. warnings, .. AsAssignmentWarnings(procedureWarnings)];
        }
        if (warnings.Count > 0 && !ack) throw WarningRefusal(warnings);

        old.State = A.Superseded;
        old.SupersededAt = clock.UtcNow;
        old.SupersededBy = ActorUserId;
        await db.SaveChangesAsync(ct);
        var row = NewRow(w.Id, req.UserId, req.TeamId, WorkOrderAssignmentValues.OriginAssign, warnings, warnings.Count > 0 ? reason : null);
        db.Add(row);
        await SaveAssignmentsAsync(ct);
        await AssignmentAuditAsync(WorkOrderEvents.AssignmentReassigned, row, w,
            new { assignment_id = old.Id, assignee_user_id = old.AssigneeUserId, assignee_team_id = old.AssigneeTeamId, state = A.Active }, reason, ct);
        await OverrideIfWarnedAsync(row, w, warnings, reason, ct);
        await NotifyAssigneeAsync(w, row, "Assigned to you", ct);
        log.LogInformation("Work order {WorkOrderId} assignment {Old} reassigned to {New}", w.Id, old.Id, row.Id);
        return await GetAsync(w.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ WOM-11 check

    /// <summary>B4: the qualification warnings of a person for the order (and whether an acknowledgement would be needed now).</summary>
    public async Task<AssignmentCheckResult> CheckAssignmentAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, "You cannot assign work orders at this site.", ct);
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        var required = await RequiredQualificationsAsync(w, ct);
        List<AssignmentWarning> all = required.None ? [] : Warnings(await CheckRequiredAsync(userId, required, ct));
        var warned = await WarnedUsersAsync(w.Id, ct);
        // Run 9 R4-FIX2 R4-2: the preview shows the block (whether or not the person was warned on this order before), as AS1 would refuse it
        var gaps = BlockGaps(all, required.Blocks); // the Run 3/R4 types only: a procedure warning never blocks (F540)
        // Run 12 R1g (D1, SAF-35 "shown at assignment"): the procedure warnings the assign POST would answer, by the same rule (only for a person
        // not yet warned on the order); a preview is not a showing, so no identity.qualificationwarning.shown row is written here (AS1/AS4/start do)
        if (R.ShouldWarn(userId, warned)) all = [.. all, .. AsAssignmentWarnings(await ProcedureWarningsAsync(w, userId, QualificationCheckPoints.Assignment, ct))];
        return new AssignmentCheckResult(userId, all, all.Count > 0 && R.ShouldWarn(userId, warned), gaps.Count > 0, gaps.Count > 0 ? BlockText(gaps) : null);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private static (bool Ack, string? Reason) Acknowledgement(bool? acknowledge, string? reasonText)
    {
        var ack = acknowledge == true;
        var reason = Clean(reasonText);
        if (ack && reason is null) throw new ValidationException("reason", "Give the reason for assigning despite the qualification warning.");
        if (reason is { Length: > AssignmentReasonMax }) throw new ValidationException("reason", $"Keep the reason to {AssignmentReasonMax} characters.");
        return (ack, reason);
    }

    private static CodedException WarningRefusal(IReadOnlyList<AssignmentWarning> warnings) =>
        new(409, WorkOrderCodes.QualificationWarning, "Qualification warning: " + string.Join(" ", warnings.Select(w => w.Message)) + " Acknowledge it and give a reason to assign anyway.",
            new Dictionary<string, object?> { ["warnings"] = warnings });

    /// <summary>
    /// F48: the qualification types the order's type requires. Run 9 R4 (PEN-30-AC1, AC2; K527, disclosed behaviour change): merged with the
    /// requirement gate's set at assignment (the template's required_qualification_type_ids, the requirement rows of the template, the asset
    /// classes, the checklists and the permits); a block row's gap refuses the assignment (409 qualification_required), a warn row warns.
    /// </summary>
    private async Task<AssignmentRequirements> RequiredQualificationsAsync(WorkOrder w, CancellationToken ct)
    {
        var own = await OrderTypeQualificationsAsync(w, ct);
        var mapped = await qualificationGate.ForWorkOrderAsync(w.Id, QualificationScopes.AtAssignment, ct);
        // Run 14 R6 (REF-61, REF-62; spec 5): the any-of groups are one OR requirement each (never a block at assignment, D6); the ungrouped rows as before
        var plain = mapped.Where(m => m.AnyOfGroup is null).ToList();
        var groups = mapped.Where(m => m.AnyOfGroup is not null).GroupBy(m => m.AnyOfGroup!, StringComparer.Ordinal)
            .Select(g => new RequirementGroup(g.Key, [.. g.Select(m => m.QualificationTypeId).Distinct()], [.. g.Select(m => m.TypeName).Distinct()])).ToList();
        return new AssignmentRequirements([.. own.Union(plain.Select(m => m.QualificationTypeId))], [.. plain.Where(m => m.Enforcement == QualificationScopes.Block)], groups);
    }

    /// <summary>Run 9 R4-FIX2 R4-2: the required types of an order and its block rows (passed along, no state kept on the service); Run 14 R6: and its any-of groups.</summary>
    private sealed record AssignmentRequirements(IReadOnlyList<Guid> Types, IReadOnlyList<RequiredQualification> Blocks, IReadOnlyList<RequirementGroup> Groups)
    {
        public bool None => Types.Count == 0 && Groups.Count == 0;
    }

    /// <summary>Run 14 R6: the per-type warnings and one warning per unsatisfied any-of group (codes qualification_group_*).</summary>
    private async Task<IReadOnlyList<QualificationWarning>> CheckRequiredAsync(Guid userId, AssignmentRequirements required, CancellationToken ct)
    {
        var list = new List<QualificationWarning>();
        if (required.Types.Count > 0) list.AddRange(await qualifications.CheckAssignmentAsync(userId, required.Types, ct));
        if (required.Groups.Count > 0) list.AddRange(await qualifications.CheckGroupsAsync(userId, required.Groups, ct));
        return list;
    }

    /// <summary>The order type's own required types (the Run 3 F48 set; the verifier block reads only these, K527).</summary>
    private async Task<IReadOnlyList<Guid>> OrderTypeQualificationsAsync(WorkOrder w, CancellationToken ct) =>
        await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => s.TypeValueId == w.TypeId).Select(s => s.RequiredQualificationTypeIds).SingleOrDefaultAsync(ct) ?? [];

    /// <summary>Run 9 R4 (PEN-30, PK2): the gaps (expired, ended or missing) on a type a block row requires; any gap refuses the assignment.</summary>
    private static List<string> BlockGaps(IReadOnlyList<AssignmentWarning> warnings, IReadOnlyList<RequiredQualification> blocks)
    {
        if (blocks.Count == 0) return [];
        var names = blocks.Select(b => b.TypeName).ToHashSet(StringComparer.Ordinal);
        return warnings.Where(w => w.Status != "expiring" && names.Contains(w.TypeName)).Select(w => $"{w.TypeName} ({w.Status})").Distinct().ToList();
    }

    private static string BlockText(IReadOnlyList<string> gaps) =>
        $"The person does not hold the required qualification: {string.Join(", ", gaps)}. A requirement blocks this assignment.";

    private static void EnsureNotBlocked(IReadOnlyList<AssignmentWarning> warnings, IReadOnlyList<RequiredQualification> blocks)
    {
        var gaps = BlockGaps(warnings, blocks);
        if (gaps.Count > 0) throw new CodedException(409, IdentityR4Codes.QualificationRequired, BlockText(gaps));
    }

    /// <summary>WOM-11-AC4: the people already warned (and overridden) on this order: a row of theirs carries warning codes.</summary>
    private async Task<List<Guid>> WarnedUsersAsync(Guid workOrderId, CancellationToken ct) =>
        await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId && a.AssigneeUserId != null && a.WarningCodes.Length > 0)
            .Select(a => a.AssigneeUserId!.Value).Distinct().ToListAsync(ct);

    /// <summary>
    /// The warnings to acknowledge for a person. Run 9 R4-FIX2 R4-2: the block check runs whenever block rows exist, also for a person already
    /// warned (and overridden) on this order; only then does WOM-11-AC4 (warned once per order and person) drop the warnings.
    /// </summary>
    private async Task<IReadOnlyList<AssignmentWarning>> WarningsAsync(Guid user, AssignmentRequirements required, IReadOnlyCollection<Guid> warned, CancellationToken ct)
    {
        if (required.None) return [];
        var shouldWarn = R.ShouldWarn(user, warned);
        if (!shouldWarn && required.Blocks.Count == 0) return [];
        var warnings = Warnings(await CheckRequiredAsync(user, required, ct));
        EnsureNotBlocked(warnings, required.Blocks);
        return shouldWarn ? warnings : [];
    }

    private static List<AssignmentWarning> Warnings(IReadOnlyList<QualificationWarning> list) =>
        [.. list.Select(q => new AssignmentWarning(q.UserId, q.QualificationId, q.TypeName, q.Status, q.ExpiresOn, q.Message))];

    /// <summary>AS1 guards for a person: an active user of the organization with work order access at the order's site, not already assigned.</summary>
    private async Task<AssignmentRefusal?> PersonRefusalAsync(WorkOrder w, Guid user, IReadOnlyList<AssignmentSnapshot> live, CancellationToken ct)
    {
        var status = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == user && u.Id != SystemActor.Id).Select(u => u.Status).SingleOrDefaultAsync(ct);
        if (status is null) return new AssignmentRefusal(user, null, "user_not_found", "This person was not found.");
        if (status != "active") return new AssignmentRefusal(user, null, "user_inactive", "This person is not active and cannot be assigned.");
        if (!(await access.OfUserAsync(user, ct)).HasForSite(Areas.WorkOrders, Actions.View, w.SiteId))
        {
            return new AssignmentRefusal(user, null, "no_site_access", "This person has no access to work orders at this site.");
        }

        return live.Any(r => r.UserId == user) ? new AssignmentRefusal(user, null, "already_assigned", "This person is already assigned.") : null;
    }

    /// <summary>AS1 guards for a team: an active team of the order's site (or of no site), not already assigned.</summary>
    private async Task<AssignmentRefusal?> TeamRefusalAsync(WorkOrder w, Guid teamId, IReadOnlyList<AssignmentSnapshot> live, CancellationToken ct)
    {
        var team = await db.Set<Team>().AsNoTracking().Where(t => t.Id == teamId).Select(t => new { t.Status, t.SiteId }).SingleOrDefaultAsync(ct);
        if (team is null) return new AssignmentRefusal(null, teamId, "team_not_found", "This team was not found.");
        if (team.Status != "active") return new AssignmentRefusal(null, teamId, "team_inactive", "This team is retired and cannot be assigned.");
        if (team.SiteId is { } site && site != w.SiteId) return new AssignmentRefusal(null, teamId, "no_site_access", "This team belongs to another site.");
        return live.Any(r => r.TeamId == teamId) ? new AssignmentRefusal(null, teamId, "already_assigned", "This team is already assigned.") : null;
    }

    private WorkOrderAssignment NewRow(Guid workOrderId, Guid? user, Guid? team, string origin, IReadOnlyList<AssignmentWarning> warnings, string? overrideReason) => new()
    {
        Id = Ids.New(), WorkOrderId = workOrderId, AssigneeUserId = user, AssigneeTeamId = team, State = A.Active, Origin = origin, AssignedBy = ActorUserId,
        AssignedAt = clock.UtcNow, WarningCodes = [.. warnings.Select(x => R.WarningCode(x.Status)).Distinct().Take(WarningCodesMax)],
        WarningOverrideReason = warnings.Count > 0 ? overrideReason : null,
    };

    private async Task SaveAssignmentsAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, "already_assigned", "Someone assigned this work order at the same moment. Reload and try again.");
        }
    }

    private async Task AssignmentAuditAsync(string action, WorkOrderAssignment row, WorkOrder w, object? old, string? reason, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["work_order_id"] = w.Id, ["number"] = w.Number, ["assignment_id"] = row.Id, ["assignee_user_id"] = row.AssigneeUserId,
            ["assignee_team_id"] = row.AssigneeTeamId, ["state"] = row.State, ["origin"] = row.Origin, ["warning_codes"] = row.WarningCodes,
            ["inactive"] = row.AssigneeInactiveAt is not null,
        };
        if (BulkOperationId is { } op) payload[BulkPayloadKey] = op; // R7a F123
        await audit.WriteAsync(new AuditEntry(action, WorkEntityTypes.Assignment, row.Id, old, payload, reason, SiteId: w.SiteId), ct);
    }

    /// <summary>WOM-11-AC1: proceeding with warnings records qualification.warning_overridden (REUSE, two segments as built) once per order and person.</summary>
    private async Task OverrideIfWarnedAsync(WorkOrderAssignment row, WorkOrder w, IReadOnlyList<AssignmentWarning>? warnings, string? reason, CancellationToken ct)
    {
        if (row.AssigneeUserId is not { } user || warnings is not { Count: > 0 } || reason is null) return;
        var list = warnings.Select(x => new QualificationWarning(x.UserId, x.QualificationId, x.TypeName, x.Status, x.ExpiresOn, x.Message)).ToList();
        await qualifications.RecordOverrideAsync(user, WorkEntityTypes.WorkOrder, w.Id, list, reason, ct);
        // Run 12 R4 (SAF-09-AC1, AC5; F775): the one acknowledgment event of the warned assignment (user, reason, requirement), in this unit
        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Identity.Contracts.ProcedureTrainingEvents.WarningAcknowledged, WorkEntityTypes.WorkOrder, w.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, user_id = user, assignment_id = row.Id, check_at = QualificationScopes.AtAssignment, reason,
                requirements = warnings.Select(x => x.TypeName).Distinct().ToArray(), qualification_ids = warnings.Where(x => x.QualificationId != null).Select(x => x.QualificationId).ToArray(),
            }, reason, SiteId: w.SiteId), ct);
    }

    private async Task NotifyAssigneeAsync(WorkOrder w, WorkOrderAssignment row, string change, CancellationToken ct)
    {
        List<Guid> to = row.AssigneeUserId is { } u ? [u] : await notices.TeamMembersAsync([row.AssigneeTeamId!.Value], ct);
        await notices.AssignedAsync(w, to, change, row.Id, ct);
    }
}
