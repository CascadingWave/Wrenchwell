using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using PV = Wrenchwell.Data.Entities.Run4PlanningValues;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Planning (Run 4 R6a; PLN-01, PLN-02, PLN-03, PLN-04, PLN-14 AC3, PLN-10 AC4; Functional Spec Planning v1 sections 4.1-4.3, 6.1-6.3, 7.4-7.7,
/// 7.11, 8, 10-13; forks K100-K110). The ONE schedule command used by drag, dialog, bulk, rules and imports: the decision table SC1-SC10 in front
/// of the Run 3 schedule step (reached through <see cref="IWorkOrderSchedulePort"/>), an append-only schedule_change row per decision and its
/// scheduling.schedulechange.* event in the same transaction (a recorded refusal commits with its answer: the result carries it); the board read
/// model with capacity; availability; the frozen week, its job and the derived break-ins. Area scheduling, site-scoped: an order, site or entry
/// outside the caller's scheduling.view sites (or of another organization) answers 404; the verb is checked at the site (403). Every number is
/// rule data (scheduling.board, scheduling.freeze, scheduling.capacity, scheduling.reschedule); addresses and leave reasons never reach a log.
/// </summary>
public sealed partial class PlanningService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, IClock clock, INotifier notifier,
    IWorkOrderSchedulePort orders, IPmPartsEvents parts, IWorkOrderReadinessPort readinessPort, ILogger<PlanningService> log,
    Wrenchwell.Modules.Inventory.Contracts.IPartsAvailability partsAvailability) : IPlanningService
{
    private const string OrderEntity = "Work order";
    private const string WorkOrderRecord = "work_order";
    private const int ReasonTextMax = 200; // schedule_change.reason_text CHECK (M053)
    private const decimal DurationMax = 9_999m;
    private const string ReplayRuleSet = "platform.request_limits";
    private const string ReplayRetentionKey = "idempotency.key_retention_hours";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string[] TerminalStatuses = [WorkOrderStatuses.Completed, WorkOrderStatuses.Closed, WorkOrderStatuses.Cancelled, WorkOrderStatuses.Declined];
    private static readonly string[] NotYetApproved = [WorkOrderStatuses.Draft, WorkOrderStatuses.PendingApproval];
    private static readonly string[] ManualKinds = [PV.MoveKindDrag, PV.MoveKindDialog, PV.MoveKindBulk];
    private static readonly string[] ConfirmGuards = [PV.GuardHardMaxWarned, PV.GuardFrozenWeekConfirmed, PV.GuardLeaveOverlapConfirmed];

    private bool IsPerson => actor.ActorKind == ActorKind.User;

    private Guid Me => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    // ================================================================================================ the schedule command (K102, SC1-SC10)

    public async Task<ScheduleResult> ScheduleAsync(Guid workOrderId, ScheduleCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var w = await OrderAsync(workOrderId, ct);
        await EnsureAtSiteAsync(Actions.Move, w.SiteId, "You cannot schedule work orders at this site.", ct);
        var (row, stored) = await ClaimAsync("schedule", workOrderId, command.ClientOperationId, command, ct);
        if (stored is not null) return stored;
        var result = await ScheduleCoreAsync(w, command, ct);
        await StoreAsync(row, result, ct);
        return result;
    }

    public async Task<ScheduleResult> UnscheduleAsync(Guid workOrderId, UnscheduleCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var w = await OrderAsync(workOrderId, ct);
        await EnsureAtSiteAsync(Actions.Move, w.SiteId, "You cannot schedule work orders at this site.", ct);
        var (row, stored) = await ClaimAsync("unschedule", workOrderId, command.ClientOperationId, command, ct);
        if (stored is not null) return stored;
        var result = await UnscheduleCoreAsync(w, command, ct);
        await StoreAsync(row, result, ct);
        return result;
    }

    private async Task<ScheduleResult> ScheduleCoreAsync(WorkOrder w, ScheduleCommand command, CancellationToken ct)
    {
        var zone = await PmShared.ZoneAsync(db, w.SiteId, ct);
        var kind = MoveKindOf(command.MoveKind);
        var manual = ManualKinds.Contains(kind);
        var errors = new Dictionary<string, string[]>();
        if (command.Start is null) errors["start"] = ["Choose the date and the start time."];
        if (command.DurationHours is { } d && (d <= 0 || d > DurationMax)) errors["durationHours"] = [$"The duration is more than 0 and at most {DurationMax} hours."];
        var reasonText = Clean(command.ReasonText);
        if (reasonText is { Length: > ReasonTextMax }) errors["reasonText"] = [$"Keep the reason to {ReasonTextMax} characters."];
        if (command.AssigneeUserId is { } u && !await db.Set<AppUser>().AsNoTracking().AnyAsync(x => x.Id == u && x.Id != SystemActor.Id, ct)) errors["assigneeUserId"] = ["Choose a person of this organization."];
        if (command.AssigneeTeamId is { } t && !await db.Set<Team>().AsNoTracking().AnyAsync(x => x.Id == t, ct)) errors["assigneeTeamId"] = ["Choose a crew of this organization."];
        if (command.RowVersion is null && IsPerson) errors["rowVersion"] = ["The row version is required."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // SC9: a stale row version (another planner moved it first) answers 412 with the current values; nothing is written
        if (command.RowVersion is { } rv && rv != w.RowVersion) throw await StaleAsync(w, ct);

        var start = command.Start!.Value.ToUniversalTime();
        var hours = command.DurationHours ?? w.EstimatedHours ?? await rules.IntAsync(PlanningRuleKeys.Board, PlanningRuleKeys.DefaultBlockHoursNoEstimate, ct);
        var end = start + TimeSpan.FromHours((double)hours);
        var before = await AssigneesAsync(w.Id, ct);
        var toUser = command.AssigneeUserId ?? before.User;
        var toTeam = command.AssigneeTeamId ?? before.Team;
        var e = await EvaluateAsync(w, zone, start, end, toUser, ct);

        // SC1: a terminal (or not yet approved) order is refused and the refusal recorded; the board card is not draggable
        if (e.NotSchedulable)
        {
            var refused = await RecordAsync(w, zone, kind, before, toUser, toTeam, start, end, e, [PV.GuardWoNotSchedulable], null, null, false, false, ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleChangeRefused, PlanningEntityTypes.ScheduleChange, refused.Id, null,
                new { work_order_id = w.Id, number = w.Number, guard = PV.GuardWoNotSchedulable, status = w.Status, to_start = start, move_kind = kind }, null, w.SiteId), ct);
            log.LogInformation("Schedule of work order {WorkOrderId} refused: {Guard}", w.Id, PV.GuardWoNotSchedulable);
            var message = NotYetApproved.Contains(w.Status) ? "Approve the work order before scheduling it." : "This work order is completed, closed, cancelled or declined and cannot be scheduled.";
            return Refused(w, refused, zone, new ScheduleRefusal(409, PlanningCodes.NotSchedulable, message,
                new Dictionary<string, object?> { ["guards"] = new[] { PV.GuardWoNotSchedulable }, ["status"] = w.Status, ["scheduleChangeId"] = refused.Id }));
        }

        // SC2: past the hard maximum in block mode: refused, citing the date and its source; only the refusal is written (the maximum never moves)
        if (e.HardMax is { } hm && e.PastHardMax && hm.Mode == PmHardMaxActions.Block)
        {
            var refused = await RecordAsync(w, zone, kind, before, toUser, toTeam, start, end, e, [PV.GuardHardMaxBlocked], null, null, false, false, ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleChangeRefused, PlanningEntityTypes.ScheduleChange, refused.Id, null,
                new
                {
                    work_order_id = w.Id, number = w.Number, guard = PV.GuardHardMaxBlocked, hard_max_local = hm.LocalDate, citation = hm.Citation, pm_schedule_id = hm.PmId,
                    pm_number = hm.PmNumber, pm_name = hm.PmName, to_start = start, site_tz_id = zone, move_kind = kind,
                }, null, w.SiteId), ct);
            log.LogInformation("Schedule of work order {WorkOrderId} refused: {Guard}", w.Id, PV.GuardHardMaxBlocked);
            var message = $"Refused: the latest allowed date is {Day(hm.LocalDate)} ({zone}), from PM {hm.PmNumber} {hm.PmName}" + (hm.Citation is null ? "." : $" ({hm.Citation}).");
            return Refused(w, refused, zone, new ScheduleRefusal(422, PlanningCodes.HardMaxBlocked, message, new Dictionary<string, object?>
            {
                ["guards"] = new[] { PV.GuardHardMaxBlocked }, ["scheduleChangeId"] = refused.Id,
                ["hardMax"] = new Dictionary<string, object?>
                {
                    ["localDate"] = Day(hm.LocalDate), ["mode"] = hm.Mode, ["pmName"] = hm.PmName, ["pmNumber"] = hm.PmNumber, ["citation"] = hm.Citation, ["siteTzId"] = zone,
                },
            }));
        }

        var guards = e.Guards.ToList();
        var confirmed = (command.Confirm ?? []).Select(c => c?.Trim()).Where(c => !string.IsNullOrEmpty(c)).ToHashSet(StringComparer.Ordinal);
        var missing = guards.Where(g => ConfirmGuards.Contains(g) && !confirmed.Contains(g)).ToList();
        if (missing.Count > 0)
        {
            throw new CodedException(409, PlanningCodes.ConfirmRequired, "Confirm to continue: " + string.Join(" ", missing.Select(g => GuardMessage(g, e, zone))),
                new Dictionary<string, object?> { ["guards"] = missing, ["messages"] = missing.Select(g => GuardMessage(g, e, zone)).ToArray() });
        }

        // reasons: a warn-mode override (SC3), a break-in (SC4, rule breakin_reason_required) and a later date by a person (SC7); never for rule or import (SC10)
        var reasonCode = Clean(command.ReasonCode);
        var breakInReason = guards.Contains(PV.GuardFrozenWeekConfirmed) && await rules.BoolAsync(PlanningRuleKeys.Freeze, PlanningRuleKeys.BreakInReasonRequired, ct);
        // Gate 4 G4-C5: every evaluated actor's manual move (a person or a service account) needs the reasons
        var needReason = ActorKinds.IsEvaluated(actor.ActorKind) && manual && (guards.Contains(PV.GuardHardMaxWarned) || breakInReason || e.LaterThanOriginal);
        if (needReason && reasonCode is null && reasonText is null)
        {
            throw new ValidationException("reason", guards.Contains(PV.GuardHardMaxWarned) ? "Give the reason for scheduling past the latest allowed date."
                : breakInReason ? "Frozen week: this is a break-in. Give the reason." : "Say why the work moves later than its original date.");
        }

        if (reasonCode is not null)
        {
            var value = await ReasonValueAsync(reasonCode, ct);
            if (value is null) throw new ValidationException("reasonCode", "Choose a reason from the list.");
            if (value.Code == WorkOrderLists.OtherCode && reasonText is null) throw new ValidationException("reasonText", "Describe the reason.");
        }

        var readinessBefore = (await EvaluateReadinessAsync([w], null, ct))[w.Id];
        var applied = await orders.ScheduleAsync(new ApplySchedule(w.Id, start, end, command.AssigneeUserId, command.AssigneeTeamId, reasonText ?? reasonCode), ct);
        var movedOrder = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == w.Id, ct);
        var readinessAfter = (await EvaluateReadinessAsync([movedOrder], null, ct))[w.Id];
        var isOverride = guards.Contains(PV.GuardHardMaxWarned); // SC3; Gate 4 G4-C5: a warn-mode maximum passed is an override whatever the reason (rule moves too)
        var breakIn = guards.Contains(PV.GuardFrozenWeekConfirmed);
        var change = await RecordAsync(w, zone, kind, before, toUser, toTeam, start, end, e, guards, reasonCode, reasonText, breakIn, isOverride, ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleChangeMoved, PlanningEntityTypes.ScheduleChange, change.Id,
            new { start = change.FromStart, end = change.FromEnd, assignee_user_id = change.FromAssigneeUserId, assignee_team_id = change.FromAssigneeTeamId },
            new
            {
                work_order_id = w.Id, number = w.Number, from_start = change.FromStart, to_start = start, from_end = change.FromEnd, to_end = end,
                to_assignee_user_id = toUser, to_assignee_team_id = toTeam, guards, guard_result = change.GuardResult, reason_code = reasonCode, reason_text = reasonText,
                @override = isOverride, hard_max_local = e.HardMax?.LocalDate, later_than_original = e.LaterThanOriginal, move_kind = kind, break_in = breakIn,
                site_tz_id = zone, status = applied.Status, readiness = ReadinessPayload(readinessBefore, readinessAfter, applied.ReadinessForceCleared),
                qualification_warnings = applied.QualificationWarnings ?? [],
            }, reasonText ?? reasonCode, w.SiteId), ct);

        if (breakIn && e.Freeze is { } frozen) await BreakInAsync(frozen, w.Id, change.Id, reasonCode, reasonText, ct);
        if (w.PmScheduleId is { } pm && w.PmCycleId is { } cycleId)
        {
            var cycle = await db.Set<PmCycle>().AsNoTracking().Where(c => c.Id == cycleId).Select(c => new { c.InstanceId, c.DueLocalDate }).SingleOrDefaultAsync(ct);
            if (cycle is not null)
            {
                var oldDue = w.ScheduledStart is { } os ? SiteDateMath.ToSiteLocalDate(os, zone) : cycle.DueLocalDate;
                await parts.PmRescheduledAsync(new PmRescheduled(w.OrgId, pm, cycle.InstanceId, oldDue, SiteDateMath.ToSiteLocalDate(start, zone), "schedule_move"), ct); // spec 12 seam
            }
        }

        if (command.NotifyAssignee != false) await NotifyChangedAsync(w, change, toUser, toTeam, start, zone, ct);
        log.LogInformation("Work order {WorkOrderId} scheduled by the schedule command ({MoveKind}, {GuardResult})", w.Id, kind, change.GuardResult);
        return new ScheduleResult(w.Id, change.Id, PV.OutcomeMoved, start, end, toUser, toTeam, guards, breakIn, isOverride, e.LaterThanOriginal, zone, applied.RowVersion, applied.Status);
    }

    private async Task<ScheduleResult> UnscheduleCoreAsync(WorkOrder w, UnscheduleCommand command, CancellationToken ct)
    {
        var zone = await PmShared.ZoneAsync(db, w.SiteId, ct);
        var reasonText = Clean(command.ReasonText);
        if (reasonText is { Length: > ReasonTextMax }) throw new ValidationException("reasonText", $"Keep the reason to {ReasonTextMax} characters.");
        if (command.RowVersion is null && IsPerson) throw new ValidationException("rowVersion", "The row version is required.");
        if (command.RowVersion is { } rv && rv != w.RowVersion) throw await StaleAsync(w, ct);
        var reasonCode = Clean(command.ReasonCode);
        if (reasonCode is not null && await ReasonValueAsync(reasonCode, ct) is null) throw new ValidationException("reasonCode", "Choose a reason from the list.");
        if (w.ScheduledStart is null || TerminalStatuses.Contains(w.Status))
        {
            throw new CodedException(409, PlanningCodes.NotSchedulable, "This work order is not on the schedule.");
        }

        var before = await AssigneesAsync(w.Id, ct);
        var readinessBefore = (await EvaluateReadinessAsync([w], null, ct))[w.Id];
        var applied = await orders.UnscheduleAsync(w.Id, reasonText ?? reasonCode, ct);
        var readinessAfter = (await EvaluateReadinessAsync([await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == w.Id, ct)], null, ct))[w.Id];
        var change = new ScheduleChange
        {
            Id = Ids.New(), WorkOrderId = w.Id, SiteId = w.SiteId, Outcome = PV.OutcomeMoved, Unschedule = true, FromStart = w.ScheduledStart, FromEnd = w.ScheduledEnd,
            OriginalStart = await OriginalStartAsync(w, ct), FromAssigneeUserId = before.User, ToAssigneeUserId = before.User, FromAssigneeTeamId = before.Team,
            ToAssigneeTeamId = before.Team, FromDueLocal = w.DueDate, ToDueLocal = w.DueDate, SiteTzId = zone, MoveKind = MoveKindOf(null), ReasonCode = reasonCode,
            ReasonText = reasonText, Guards = [], GuardResult = PV.GuardNone, ActorUserId = IsPerson ? actor.ActorId : null, ActorKind = ActorKindOf(PV.MoveKindDialog),
        };
        db.Add(change);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleChangeMoved, PlanningEntityTypes.ScheduleChange, change.Id,
            new { start = change.FromStart, end = change.FromEnd },
            new
            {
                work_order_id = w.Id, number = w.Number, unschedule = true, from_start = change.FromStart, from_end = change.FromEnd, reason_code = reasonCode, reason_text = reasonText,
                status = applied.Status, readiness = ReadinessPayload(readinessBefore, readinessAfter, false),
            },
            reasonText ?? reasonCode, w.SiteId), ct);
        await NotifyChangedAsync(w, change, before.User, before.Team, null, zone, ct);
        log.LogInformation("Work order {WorkOrderId} taken off the schedule", w.Id);
        return new ScheduleResult(w.Id, change.Id, PV.OutcomeMoved, null, null, before.User, before.Team, [], false, false, false, zone, applied.RowVersion, applied.Status);
    }

    // ================================================================================================ preview and history

    public Task<SchedulePreview> PreviewAsync(Guid workOrderId, DateTimeOffset? start, Guid? assignee, decimal? duration, CancellationToken ct = default) =>
        PreviewAsync(workOrderId, start, assignee, duration, null, ct);

    public async Task<SchedulePreview> PreviewAsync(Guid workOrderId, DateTimeOffset? start, Guid? assignee, decimal? duration, Guid? team, CancellationToken ct = default)
    {
        var w = await OrderAsync(workOrderId, ct);
        if (start is not { } s) throw new ValidationException("start", "Choose the date and the start time.");
        if (duration is { } d && (d <= 0 || d > DurationMax)) throw new ValidationException("duration", $"The duration is more than 0 and at most {DurationMax} hours.");
        var zone = await PmShared.ZoneAsync(db, w.SiteId, ct);
        var from = s.ToUniversalTime();
        var hours = duration ?? w.EstimatedHours ?? await rules.IntAsync(PlanningRuleKeys.Board, PlanningRuleKeys.DefaultBlockHoursNoEstimate, ct);
        var end = from + TimeSpan.FromHours((double)hours);
        Guid? user = null;
        Guid? crew = null;
        if (team is { } tm && await db.Set<Team>().AsNoTracking().AnyAsync(x => x.Id == tm, ct)) crew = tm;
        if (assignee is { } a && await db.Set<AppUser>().AsNoTracking().AnyAsync(x => x.Id == a && x.Id != SystemActor.Id, ct)) user = a;
        else if (assignee is null && crew is null) user = (await AssigneesAsync(w.Id, ct)).User;
        var e = await EvaluateAsync(w, zone, from, end, user, ct);
        // Run 7 CO-R7-16 (S4, RS disclosure): below scheduling.availability at the order's site the preview names neither the leave type nor
        // whether it is leave or the working pattern (the colleague's personal data); the confirm guard is unchanged
        if (e.Leave is { } lf && !InScope(await SitesAsync(Actions.Availability, ct), w.SiteId)) e = e with { Leave = lf with { LeaveType = null, Withheld = true } };
        var breakInReason = e.Guards.Contains(PV.GuardFrozenWeekConfirmed) && await rules.BoolAsync(PlanningRuleKeys.Freeze, PlanningRuleKeys.BreakInReasonRequired, ct);
        var guards = new List<PreviewGuard>();
        if (e.NotSchedulable) guards.Add(new PreviewGuard(PV.GuardWoNotSchedulable, true, false, false, GuardMessage(PV.GuardWoNotSchedulable, e, zone)));
        if (e.HardMax is not null && e.PastHardMax && e.HardMax.Mode == PmHardMaxActions.Block)
        {
            guards.Add(new PreviewGuard(PV.GuardHardMaxBlocked, true, false, false, GuardMessage(PV.GuardHardMaxBlocked, e, zone)));
        }

        foreach (var g in e.Guards)
        {
            var reason = g == PV.GuardHardMaxWarned || (g == PV.GuardFrozenWeekConfirmed && breakInReason);
            guards.Add(new PreviewGuard(g, false, ConfirmGuards.Contains(g), reason, GuardMessage(g, e, zone)));
        }

        if (e.LaterThanOriginal) guards.Add(new PreviewGuard("later_than_original", false, false, true, "The new date is later than the original scheduled date: give a reason."));

        // R6b (K125, PLN-15 AC2): the qualification warning of the person (warning only: never blocking, no confirm, the save goes through)
        PreviewQualification? qualification = null;
        if (user is { } qu)
        {
            var required = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(x => x.TypeValueId == w.TypeId).Select(x => x.RequiredQualificationTypeIds).FirstOrDefaultAsync(ct) ?? [];
            // Run 9 R4 (K527): the work order template's required types join the order type's (disclosed behaviour change)
            if (w.WorkOrderTemplateId is { } wt)
                required = [.. required.Union(await db.Set<WorkOrderTemplate>().AsNoTracking().Where(t => t.Id == wt).Select(t => t.RequiredQualificationTypeIds).FirstOrDefaultAsync(ct) ?? [])];
            var notices = required.Length == 0 ? [] : await readinessPort.QualificationNoticesAsync(qu, required, ct);
            qualification = new PreviewQualification(notices.Count > 0, [.. notices.Select(n => n.TypeName).Distinct()], [.. notices.Select(n => n.Message)]);
            if (notices.Count > 0)
            {
                guards.Add(new PreviewGuard(ReadinessValues.GuardQualificationWarned, false, false, false,
                    "Qualification warning (the save is allowed): " + string.Join(" ", notices.Select(n => n.Message))));
            }
        }

        // R6b (K121): the readiness at the previewed start, for the previewed person
        var readiness = (await EvaluateReadinessAsync([w], new Dictionary<Guid, (DateTimeOffset?, Guid?)> { [w.Id] = (from, user) }, ct))[w.Id];
        var hm = e.HardMax is { } h ? new PreviewHardMax(h.LocalDate, h.Mode, h.PmName, h.PmNumber, h.Citation, zone) : null;
        var freeze = e.Freeze is { } f ? new PreviewFreeze(f.State, f.WeekStart) : e.FreezeWeek is { } week ? new PreviewFreeze(PV.FreezeOpen, week) : null;
        var capacity = crew is { } crewId && user is null ? await CrewCapacityAsync(w, crewId, zone, from, ct)
            : user is null ? null : new PreviewCapacity(e.ScheduledHours, e.AvailableHours, e.CapacityNotSet, e.Unestimated);
        var leave = e.Leave is { } l ? new PreviewLeave(l.PersonName, l.LocalDate, l.LeaveType) : null;
        return new SchedulePreview(w.Id, zone, from, end, guards, e.LaterThanOriginal, e.OriginalStart, hm, freeze, capacity, leave, readiness.Overall,
            guards.Any(g => g.Blocking), readiness, qualification, qualification?.Missing ?? []);
    }

    /// <summary>K125 / spec 7.6: a crew's capacity on the local day of the start = the sum of its members' (members on the crew that day).</summary>
    private async Task<PreviewCapacity> CrewCapacityAsync(WorkOrder w, Guid team, string zone, DateTimeOffset start, CancellationToken ct)
    {
        var day = SiteDateMath.ToSiteLocalDate(start, zone);
        var members = await db.Set<TeamMember>().AsNoTracking().Where(m => m.TeamId == team && m.JoinedOn <= day && (m.LeftOn == null || m.LeftOn > day))
            .Select(m => m.UserId).Distinct().ToListAsync(ct);
        var model = await CapacityModel.LoadAsync(db, w.SiteId, members, day.AddDays(-1), day.AddDays(1), ct);
        decimal available = 0, scheduled = 0;
        var anySet = false;
        var unestimated = w.EstimatedHours is null ? 1 : 0;
        foreach (var m in members)
        {
            var cap = model.Day(m, day);
            if (!cap.NotSet)
            {
                anySet = true;
                available += cap.Available;
            }

            var load = await LoadOfDayAsync(m, w.SiteId, zone, day, w.Id, ct);
            scheduled += load.Hours;
            unestimated += load.Unestimated;
        }

        var unestimatedHours = await rules.IntAsync(PlanningRuleKeys.Capacity, PlanningRuleKeys.UnestimatedCountsAsHours, ct);
        scheduled += (w.EstimatedHours ?? 0) + unestimated * unestimatedHours;
        return new PreviewCapacity(scheduled, available, !anySet, unestimated);
    }

    public async Task<IReadOnlyList<ScheduleHistoryItem>> HistoryAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await OrderAsync(workOrderId, ct);
        var rows = await db.Set<ScheduleChange>().AsNoTracking().Where(c => c.WorkOrderId == w.Id).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var ids = rows.SelectMany(r => new[] { r.ActorUserId, r.FromAssigneeUserId, r.ToAssigneeUserId }).Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? Name(Guid? id) => id is { } x ? names.GetValueOrDefault(x) : null;
        return [.. rows.Select(r => new ScheduleHistoryItem(r.Id, r.Outcome, r.Unschedule, r.FromStart, r.ToStart, r.FromEnd, r.ToEnd, r.FromAssigneeUserId, Name(r.FromAssigneeUserId),
            r.ToAssigneeUserId, Name(r.ToAssigneeUserId), r.FromAssigneeTeamId, r.ToAssigneeTeamId, r.ReasonCode, r.ReasonText, r.ActorUserId,
            r.ActorUserId is null ? SystemActor.Name : Name(r.ActorUserId), r.ActorKind == PV.ActorHuman ? "user" : r.ActorKind, r.MoveKind, r.Guards, r.GuardResult,
            r.LaterThanOriginal, r.BreakIn, r.Override, r.HardMaxLocal, r.SiteTzId, r.CreatedAt))];
    }

    // ================================================================================================ evaluation (the guards of spec 6.3)

    private sealed record HardMaxFact(DateOnly LocalDate, string Mode, Guid PmId, string PmName, string PmNumber, string? Citation);

    private sealed record LeaveFact(string PersonName, DateOnly LocalDate, string? LeaveType, bool Withheld = false);

    private sealed record Evaluation(
        bool NotSchedulable, HardMaxFact? HardMax, bool PastHardMax, ScheduleFreeze? Freeze, DateOnly? FreezeWeek, IReadOnlyList<string> Guards, DateTimeOffset? OriginalStart,
        bool LaterThanOriginal, decimal ScheduledHours, decimal AvailableHours, bool CapacityNotSet, int Unestimated, LeaveFact? Leave);

    /// <summary>Every guard of a move (spec 6.3: all evaluated, the most severe applies); writes nothing.</summary>
    private async Task<Evaluation> EvaluateAsync(WorkOrder w, string zone, DateTimeOffset start, DateTimeOffset end, Guid? user, CancellationToken ct)
    {
        var notSchedulable = TerminalStatuses.Contains(w.Status) || NotYetApproved.Contains(w.Status);
        var localDay = SiteDateMath.ToSiteLocalDate(start, zone);
        var guards = new List<string>();

        // SC2 / SC3: the PM instance's latest allowed date (the cycle's hard maximum, else the instance's); the mode is pm_schedule.hard_max_action (K109)
        var hm = await HardMaxOfAsync(w, ct);
        // Gate 4 G4-C9 (conservative ruling): the scheduled END's site-local date (start + duration) counts as well as the start
        var past = hm is not null && (localDay > hm.LocalDate || SiteDateMath.ToSiteLocalDate(end > start ? end.AddTicks(-1) : end, zone) > hm.LocalDate);
        if (hm is not null) guards.Add(past ? (hm.Mode == PmHardMaxActions.Block ? PV.GuardHardMaxBlocked : PV.GuardHardMaxWarned) : PV.GuardHardMaxOk);
        guards.Remove(PV.GuardHardMaxBlocked); // a block is a refusal, recorded on its own row (SC2)

        // SC4: a Frozen week of the site, the order not in its snapshot and not a PM the sweep generated into it
        var (freeze, week) = await FrozenWeekOfAsync(w.SiteId, localDay, zone, ct);
        if (freeze is not null && !await ExemptAsync(freeze, w, ct)) guards.Add(PV.GuardFrozenWeekConfirmed);

        // SC5 / SC6: the person's capacity that day (warning only) and leave or time outside the working pattern (confirm)
        decimal scheduled = 0, available = 0;
        var notSet = true;
        var unestimated = 0;
        LeaveFact? leave = null;
        if (user is { } person)
        {
            var model = await CapacityModel.LoadAsync(db, w.SiteId, [person], localDay.AddDays(-1), SiteDateMath.ToSiteLocalDate(end, zone).AddDays(1), ct);
            var cap = model.Day(person, localDay);
            available = cap.Available;
            notSet = cap.NotSet;
            var load = await LoadOfDayAsync(person, w.SiteId, zone, localDay, w.Id, ct);
            var unestimatedHours = await rules.IntAsync(PlanningRuleKeys.Capacity, PlanningRuleKeys.UnestimatedCountsAsHours, ct);
            unestimated = load.Unestimated + (w.EstimatedHours is null ? 1 : 0);
            scheduled = load.Hours + (w.EstimatedHours ?? 0) + unestimated * unestimatedHours;
            var pct = await rules.IntAsync(PlanningRuleKeys.Capacity, PlanningRuleKeys.WarnThresholdPercent, ct);
            if (!notSet && scheduled * 100 > available * pct) guards.Add(PV.GuardCapacityWarned);

            var localStart = Local(start, zone);
            var localEnd = Local(end, zone);
            var onLeave = model.LeaveOverlapping(person, localStart, localEnd);
            // R6b (K125 multi-day spread): a job running over several local days spans the nights by nature; its START must lie in a working
            // period (leave anywhere in the span still applies)
            var multiDay = DateOnly.FromDateTime(localEnd.AddTicks(-1)) > DateOnly.FromDateTime(localStart);
            var inPattern = model.WithinPattern(person, localStart, localEnd) || (multiDay && model.WithinPattern(person, localStart, localStart.AddMinutes(1)));
            if (onLeave is not null || (!notSet && !inPattern))
            {
                var name = await db.Set<AppUser>().AsNoTracking().Where(x => x.Id == person).Select(x => x.FullName).SingleOrDefaultAsync(ct) ?? "This person";
                leave = new LeaveFact(name, localDay, onLeave?.LeaveType);
                guards.Add(PV.GuardLeaveOverlapConfirmed);
            }
        }

        // SC7 / SC8: later than the ORIGINAL scheduled date (the order's first ever scheduled start; a first scheduling is never later)
        var original = await OriginalStartAsync(w, ct);
        var later = original is { } o && localDay > SiteDateMath.ToSiteLocalDate(o, zone);
        return new Evaluation(notSchedulable, hm, past, freeze, week, guards, original, later, scheduled, available, notSet, unestimated, leave);
    }

    private async Task<HardMaxFact?> HardMaxOfAsync(WorkOrder w, CancellationToken ct)
    {
        if (w.PmScheduleId is not { } pmId || w.PmCycleId is not { } cycleId) return null;
        var cycle = await db.Set<PmCycle>().AsNoTracking().Where(c => c.Id == cycleId).Select(c => new { c.HardMaxLocalDate, c.InstanceId }).SingleOrDefaultAsync(ct);
        if (cycle is null) return null;
        var max = cycle.HardMaxLocalDate ?? await db.Set<PmInstance>().AsNoTracking().Where(i => i.Id == cycle.InstanceId).Select(i => i.HardMaxDueLocalDate).SingleOrDefaultAsync(ct);
        if (max is not { } m) return null;
        var p = await db.Set<PmSchedule>().AsNoTracking().Where(x => x.Id == pmId).Select(x => new { x.Name, x.Number, x.SourceCitation, x.HardMaxAction }).SingleAsync(ct);
        var mode = p.HardMaxAction;
        if (string.IsNullOrEmpty(mode)) mode = await TextRuleAsync(PlanningRuleKeys.Reschedule, PlanningRuleKeys.HardMaxModeDefault, ct);
        return new HardMaxFact(m, mode, pmId, p.Name, p.Number, p.SourceCitation);
    }

    /// <summary>The order's first ever scheduled start: the first move with a start in schedule_change, else its current start (scheduled before R6a).</summary>
    private async Task<DateTimeOffset?> OriginalStartAsync(WorkOrder w, CancellationToken ct) =>
        await db.Set<ScheduleChange>().AsNoTracking().Where(c => c.WorkOrderId == w.Id && c.Outcome == PV.OutcomeMoved && c.ToStart != null)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => c.ToStart).FirstOrDefaultAsync(ct) ?? w.ScheduledStart;

    /// <summary>The estimated hours (and the unestimated count) of the person's other orders at the site starting on the local day.</summary>
    private async Task<(decimal Hours, int Unestimated)> LoadOfDayAsync(Guid user, Guid siteId, string zone, DateOnly day, Guid except, CancellationToken ct)
    {
        var dayFrom = SiteDateMath.StartOfLocalDay(day, zone);
        var dayTo = SiteDateMath.StartOfLocalDay(day.AddDays(1), zone);
        var rows = await (from wo in db.Set<WorkOrder>().AsNoTracking()
                          join a in db.Set<WorkOrderAssignment>().AsNoTracking() on wo.Id equals a.WorkOrderId
                          where wo.SiteId == siteId && wo.Id != except && wo.ScheduledStart >= dayFrom && wo.ScheduledStart < dayTo && a.AssigneeUserId == user
                                && a.State == WorkOrderAssignmentStates.Active && wo.Status != WorkOrderStatuses.Cancelled && wo.Status != WorkOrderStatuses.Declined
                          select new { wo.Id, wo.EstimatedHours }).Distinct().ToListAsync(ct);
        return (rows.Sum(r => r.EstimatedHours ?? 0), rows.Count(r => r.EstimatedHours is null));
    }

    private static string GuardMessage(string guard, Evaluation e, string zone) => guard switch
    {
        PV.GuardWoNotSchedulable => "This work order is completed, closed, cancelled, declined or not yet approved and cannot be scheduled.",
        PV.GuardHardMaxBlocked or PV.GuardHardMaxWarned or PV.GuardHardMaxOk when e.HardMax is { } hm =>
            $"Latest allowed date {Day(hm.LocalDate)} {zone}, from PM {hm.PmNumber} {hm.PmName}" + (hm.Citation is null ? "." : $" ({hm.Citation}).")
            + (guard == PV.GuardHardMaxWarned ? " This date is past it: confirm and give a reason." : guard == PV.GuardHardMaxBlocked ? " This date is past it and is refused." : string.Empty),
        PV.GuardFrozenWeekConfirmed => "Frozen week: this is a break-in. Confirm and give a reason.",
        PV.GuardCapacityWarned => $"{Hours(e.ScheduledHours)} h scheduled, {Hours(e.AvailableHours)} h available.",
        PV.GuardLeaveOverlapConfirmed when e.Leave is { Withheld: true } l => $"{l.PersonName} is not available at that time on {Day(l.LocalDate)}. Schedule anyway?",
        PV.GuardLeaveOverlapConfirmed when e.Leave is { } l => l.LeaveType is null
            ? $"{l.PersonName} is not working at that time on {Day(l.LocalDate)}. Schedule anyway?"
            : $"{l.PersonName} is on leave {Day(l.LocalDate)}. Schedule anyway?",
        _ => guard,
    };

    private static string Hours(decimal h) => h.ToString("0.##", CultureInfo.InvariantCulture);

    // ================================================================================================ the decision row and its notices

    private async Task<ScheduleChange> RecordAsync(WorkOrder w, string zone, string kind, (Guid? User, Guid? Team) before, Guid? toUser, Guid? toTeam, DateTimeOffset start,
        DateTimeOffset end, Evaluation e, IReadOnlyList<string> guards, string? reasonCode, string? reasonText, bool breakIn, bool isOverride, CancellationToken ct)
    {
        var result = PV.MostSevere(guards);
        var refused = PV.BlockGuards.Contains(result);
        var hasHardMaxGuard = guards.Any(g => g is PV.GuardHardMaxOk or PV.GuardHardMaxWarned or PV.GuardHardMaxBlocked);
        var change = new ScheduleChange
        {
            Id = Ids.New(), WorkOrderId = w.Id, SiteId = w.SiteId, Outcome = refused ? PV.OutcomeRefused : PV.OutcomeMoved, FromStart = w.ScheduledStart, ToStart = start,
            FromEnd = w.ScheduledStart is null ? null : w.ScheduledEnd, ToEnd = end, OriginalStart = e.OriginalStart ?? (refused ? null : start),
            FromAssigneeUserId = before.User, ToAssigneeUserId = toUser, FromAssigneeTeamId = before.Team, ToAssigneeTeamId = toTeam, FromDueLocal = w.DueDate, ToDueLocal = w.DueDate,
            SiteTzId = zone, MoveKind = kind, LaterThanOriginal = !refused && e.LaterThanOriginal, ReasonCode = reasonCode, ReasonText = reasonText, Guards = [.. guards],
            GuardResult = result, HardMaxLocal = hasHardMaxGuard ? e.HardMax?.LocalDate : null, BreakIn = !refused && breakIn, Override = !refused && isOverride,
            ActorUserId = IsPerson ? actor.ActorId : null, ActorKind = ActorKindOf(kind),
        };
        db.Add(change);
        await db.SaveChangesAsync(ct);
        return change;
    }

    private static ScheduleResult Refused(WorkOrder w, ScheduleChange refused, string zone, ScheduleRefusal refusal) =>
        new(w.Id, refused.Id, PV.OutcomeRefused, refused.ToStart, refused.ToEnd, refused.ToAssigneeUserId, refused.ToAssigneeTeamId, refused.Guards, false, false, false, zone,
            w.RowVersion, w.Status, refusal);

    /// <summary>schedule_changed to the assignee (in-app and email, immediate; one per decision through the dedupe key).</summary>
    private async Task NotifyChangedAsync(WorkOrder w, ScheduleChange change, Guid? user, Guid? team, DateTimeOffset? start, string zone, CancellationToken ct)
    {
        var to = new HashSet<Guid>();
        if (user is { } u) to.Add(u);
        if (team is { } t)
        {
            var today = SiteDateMath.Today(clock, zone);
            foreach (var m in await db.Set<TeamMember>().AsNoTracking().Where(x => x.TeamId == t && (x.LeftOn == null || x.LeftOn > today)).Select(x => x.UserId).ToListAsync(ct)) to.Add(m);
        }

        var active = await db.Set<AppUser>().AsNoTracking().Where(x => to.Contains(x.Id) && x.Status == "active" && x.Id != SystemActor.Id).Select(x => x.Id).ToListAsync(ct);
        if (active.Count == 0) return;
        var when = start is { } s ? $"{TimeZoneInfo.ConvertTime(s, SiteDateMath.ResolveZone(zone)):ddd d MMM yyyy, HH:mm} {zone}" : "not scheduled";
        var data = new Dictionary<string, string> { ["number"] = w.Number, ["title"] = w.Title, ["when"] = when, ["zone"] = zone };
        await notifier.NotifyAsync(new NotifyRequest(PlanningNotices.Changed, active, data, WorkOrderRecord, w.Id, $"{PlanningNotices.Changed}:{change.Id:N}"), ct);
    }

    private async Task<(Guid? User, Guid? Team)> AssigneesAsync(Guid workOrderId, CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null)
            .OrderBy(a => a.AssignedAt).ThenBy(a => a.Id).Select(a => new { a.AssigneeUserId, a.AssigneeTeamId }).ToListAsync(ct);
        return (rows.Select(r => r.AssigneeUserId).FirstOrDefault(x => x is not null), rows.Select(r => r.AssigneeTeamId).FirstOrDefault(x => x is not null));
    }

    private async Task<CodedException> StaleAsync(WorkOrder w, CancellationToken ct)
    {
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == w.UpdatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? SystemActor.Name;
        var current = await AssigneesAsync(w.Id, ct);
        var assignee = current.User is { } cu ? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == cu).Select(u => u.FullName).SingleOrDefaultAsync(ct) : null;
        return new CodedException(412, PlanningCodes.RowVersionStale, $"Changed by {name}. Reload and try again.", new Dictionary<string, object?>
        {
            ["changedByName"] = name,
            ["current"] = new Dictionary<string, object?>
            {
                ["rowVersion"] = w.RowVersion, ["status"] = w.Status, ["start"] = w.ScheduledStart, ["end"] = w.ScheduledEnd, ["assigneeUserId"] = current.User, ["assigneeName"] = assignee,
            },
        });
    }

    // ================================================================================================ idempotency (spec 2.6: same id and payload answers the original)

    /// <summary>
    /// Claims the command's client operation id in app.idempotency_key (namespace "planning:", per principal; the store and retention of the
    /// X-Client-Operation-Id middleware). A second arrival of the same id answers the stored result; the same id with another payload is a field
    /// error. A failed attempt keeps nothing (the request rolls back), so the client can send it again.
    /// </summary>
    private async Task<(Guid Row, ScheduleResult? Stored)> ClaimAsync(string what, Guid workOrderId, Guid? operationId, object command, CancellationToken ct)
    {
        if (operationId is not { } op || op == Guid.Empty) return (Guid.Empty, null);
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = $"planning:{what}:{op}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{what}\n{workOrderId}\n" + JsonSerializer.Serialize(command, command.GetType(), Json)));
        var hours = await rules.IntAsync(ReplayRuleSet, ReplayRetentionKey, ct);
        var rowId = Ids.New();
        var path = $"/api/v1/scheduling/work-orders/{workOrderId}/{what}";
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.idempotency_key (org_id, id, principal_id, idempotency_key, request_method, request_path, request_hash, expires_at, created_by, updated_by)
            VALUES ({org}, {rowId}, {Me}, {key}, {"POST"}, {path}, {hash}, {clock.UtcNow.AddHours(hours)}, {Me}, {Me})
            ON CONFLICT (org_id, principal_id, idempotency_key) DO NOTHING
            """, ct);
        if (inserted > 0) return (rowId, null);
        var stored = await db.Database.SqlQuery<StoredOperation>($"""
            SELECT request_hash AS "Hash", response_body::text AS "Body" FROM app.idempotency_key WHERE principal_id = {Me} AND idempotency_key = {key}
            """).SingleAsync(ct);
        if (!CryptographicOperations.FixedTimeEquals(stored.Hash, hash))
        {
            throw new ValidationException("clientOperationId", "This client operation id was already used for a different command. Send a new id for a new command.");
        }

        if (stored.Body is null) throw new ConflictException("This command is still being processed. Try again shortly.");
        return (Guid.Empty, JsonSerializer.Deserialize<ScheduleResult>(stored.Body, Json));
    }

    private async Task StoreAsync(Guid row, ScheduleResult result, CancellationToken ct)
    {
        if (row == Guid.Empty) return;
        var body = JsonSerializer.Serialize(result, Json);
        var status = (short)(result.Refusal?.Status ?? 200);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE app.idempotency_key SET response_status = {status}, response_body = {body}::jsonb, completed_at = {clock.UtcNow}, updated_at = {clock.UtcNow},
              row_version = row_version + 1
            WHERE id = {row}
            """, ct);
    }

    private sealed class StoredOperation
    {
        public byte[] Hash { get; set; } = [];
        public string? Body { get; set; }
    }

    // ================================================================================================ scope, kinds and small helpers

    /// <summary>404 for another organization's order or one outside the caller's scheduling.view sites (spec 2.1, E13, E14).</summary>
    private async Task<WorkOrder> OrderAsync(Guid id, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(OrderEntity);
        if (!InScope(await SitesAsync(Actions.View, ct), w.SiteId)) throw new NotFoundException(OrderEntity);
        return w;
    }

    private async Task<SiteSet?> SitesAsync(string action, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.Grants.TryGetValue($"{Areas.Scheduling}.{action}", out var s) ? s : new SiteSet(false, new HashSet<Guid>());
    }

    private static bool InScope(SiteSet? sites, Guid site) => sites is null || sites.AllSites || sites.SiteIds.Contains(site);

    private async Task EnsureAtSiteAsync(string action, Guid site, string message, CancellationToken ct)
    {
        if (!InScope(await SitesAsync(action, ct), site)) throw new ForbiddenException(message);
    }

    /// <summary>A person moves by drag, dialog or bulk (default dialog); a rule, an import or the system by its own kind (SC10).</summary>
    private string MoveKindOf(string? requested)
    {
        var k = Clean(requested)?.ToLowerInvariant();
        if (IsPerson || actor.ActorKind == ActorKind.ServiceAccount)
        {
            if (k is null) return PV.MoveKindDialog;
            return ManualKinds.Contains(k) ? k : throw new ValidationException("moveKind", "Choose drag, dialog or bulk.");
        }

        if (k is PV.MoveKindRule or PV.MoveKindImport or PV.MoveKindSystem) return k;
        return actor.ActorKind == ActorKind.Rule ? PV.MoveKindRule : PV.MoveKindSystem;
    }

    private string ActorKindOf(string moveKind) => actor.ActorKind switch
    {
        ActorKind.User => PV.ActorHuman,
        ActorKind.Rule => PV.ActorRule,
        _ => moveKind == PV.MoveKindImport ? PV.ActorImport : PV.ActorSystem,
    };

    private async Task<ConfigListValue?> ReasonValueAsync(string code, CancellationToken ct)
    {
        var list = PV.RescheduleReasonList.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && v.Code == code && v.Active
                      select v).FirstOrDefaultAsync(ct);
    }

    private async Task<string> TextRuleAsync(string set, string key, CancellationToken ct)
    {
        var v = await rules.GetAsync(set, key, null, ct);
        if (v.Text is { } text) return text;
        if (v.Json is { } json) return JsonSerializer.Deserialize<string>(json) ?? throw new InvalidOperationException($"Rule {set}/{key} is not text.");
        throw new InvalidOperationException($"Rule {set}/{key} is not text.");
    }

    private static DateTime Local(DateTimeOffset instant, string zone) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(instant, SiteDateMath.ResolveZone(zone)).DateTime, DateTimeKind.Unspecified);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
