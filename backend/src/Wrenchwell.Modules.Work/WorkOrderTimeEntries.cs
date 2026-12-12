using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V = Wrenchwell.Data.Entities.ExecutionDataValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Time entries and their corrections (Run 3 R5a: WOM-17, MOB-09; Functional Spec Work Orders v1 sections 6.4 and 11; contract
/// F68, F74). TE1 start (In progress, the person's own, one running timer per person), TE2 stop (the owner or a supervisor; the
/// start is kept), TE3 manual (own with work_orders.execute; another person's with work_orders.edit), TE4 "Ask for a fix" (the
/// owner, a reason) and TE5 a correction (work_orders.correct, a reason): an entry never changes after stop (WW001), a fix is a
/// time_entry_correction row that keeps the original and is shown beside it, and the technician is told. Office edits of the
/// order never touch an entry (F74). A Closed order answers 409 use_addendum. The timer limit is rule data (workorders.time):
/// a timer past it is flagged when the order's time is next opened and its owner told once. The rate snapshot is the role's
/// rate at the time, null when there is none ("Rate missing", never 0). Retries are idempotent through the client operation id.
/// </summary>
public sealed class TimeEntryService(
    AppDbContext db,
    IAuditWriter audit,
    WorkOrderService orders,
    WorkOrderNotices notices,
    RuleLookup rules,
    IClock clock,
    ILogger<TimeEntryService> log)
{
    private const string EntryEntity = "Time entry";
    private const int NoteMax = 1000;
    private const int ReasonMax = 500;
    private const decimal HoursMax = 744m; // one entry of at most a month of hours; the field cap, not a rule
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(2);

    private WorkAccess Access => orders.Access;

    private Guid Me => orders.Me;

    // ------------------------------------------------------------------------------------------------ TE1 start

    public async Task<(TimeEntryView View, bool Replayed)> StartAsync(Guid workOrderId, StartTimerRequest? start, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(start?.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await Access.EnsureAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, "You cannot record time on work orders at this site.", ct);
        if (!await orders.HoldsAsync(w, ct) && !await Access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct))
        {
            throw new ForbiddenException("Only the people working on this order can start a timer on it.");
        }

        // Run 8 MR8-10: a replayed start answers the caller's own timer entry; a foreign or different use of the id is a conflict
        if (start?.Id is { } clientId && await db.Set<TimeEntry>().SingleOrDefaultAsync(e => e.Id == clientId, ct) is { } prior)
        {
            if (prior.WorkOrderId == w.Id && prior.UserId == Me && prior.EntryKind == V.KindTimer) return (await ViewAsync(w, prior, ct), true);
            throw ClientIds.Conflict("time entry");
        }

        var running = await db.Set<TimeEntry>().AnyAsync(e => e.UserId == Me && e.State == V.Running, ct);
        switch (TimeEntryRules.StartRefusal(w.Status, running))
        {
            case TimeEntryRules.NotInProgress:
                throw new CodedException(409, ExecutionCodes.NotInProgress, "Start the work order before starting a timer.");
            case TimeEntryRules.TimerRunning:
                throw new CodedException(409, ExecutionCodes.TimerRunning, "You already have a timer running. Stop it before starting another.");
        }

        var now = clock.UtcNow;
        var (role, rateId, rate) = await RoleAndRateAsync(Me, now, ct);
        var entry = new TimeEntry
        {
            Id = start?.Id ?? Ids.New(), WorkOrderId = w.Id, UserId = Me, RoleId = role, EntryKind = V.KindTimer, State = V.Running, StartedAt = now, OccurredAt = now,
            RecordedAt = now, LaborRateId = rateId, RateSnapshotUsd = TimeEntryRules.RateSnapshot(rate), EnteredBy = Me,
        };
        db.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: V.RunningIndex })
        {
            throw new CodedException(409, ExecutionCodes.TimerRunning, "You already have a timer running. Stop it before starting another.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && start?.Id is not null)
        {
            // Run 8 MR8-10: the same client id arrived twice at once; the first one won the primary key
            throw ClientIds.Conflict("time entry");
        }

        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeStarted, ExecutionEntityTypes.TimeEntry, entry.Id, null,
            new { work_order_id = w.Id, number = w.Number, user_id = entry.UserId, role_id = entry.RoleId, started_at = entry.StartedAt, recorded_at = entry.RecordedAt },
            SiteId: w.SiteId), ct);
        log.LogInformation("Timer {EntryId} started on work order {WorkOrderId}", entry.Id, w.Id);
        return (await ViewAsync(w, entry, ct), false);
    }

    // ------------------------------------------------------------------------------------------------ TE2 stop

    public async Task<TimeEntryView> StopAsync(Guid workOrderId, Guid entryId, StopTimerRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var entry = await db.Set<TimeEntry>().SingleOrDefaultAsync(e => e.Id == entryId && e.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(EntryEntity);
        if (entry.UserId != Me && !Access.IsSystem && !await Access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct))
        {
            throw new ForbiddenException("Only the person whose timer this is, or a supervisor, can stop it.");
        }

        if (entry.State != V.Running) throw new CodedException(409, ExecutionCodes.EntryNotRunning, "This timer is already stopped.");
        WorkOrderService.EnsureTakesExecutionData(w);
        var now = clock.UtcNow;
        var endedAt = req.EndedAt?.ToUniversalTime() ?? now;
        var reason = WorkOrderService.Clean(req.LateReason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("lateReason", $"Keep the reason to {ReasonMax} characters.");
        if (endedAt > now + FutureTolerance) throw new ValidationException("endedAt", "The stop time cannot be in the future.");
        if (entry.StartedAt is not { } started || !TimeEntryRules.DurationValid(endedAt - started)) throw new ValidationException("endedAt", "The stop time must be after the start.");
        var margin = await orders.LateMarginAsync(ct);
        var late = TimeEntryRules.IsLate(endedAt, now, margin);
        if (late && reason is null) throw new ValidationException("lateReason", $"This stop time is more than {margin} minutes ago. Say why it is entered late.");

        entry.State = V.Stopped;
        entry.EndedAt = endedAt;
        entry.StopRecordedAt = now;
        entry.DurationMinutes = TimeEntryRules.MinutesOf(endedAt - started);
        if (late)
        {
            entry.LateEntry = true;
            entry.LateReason = reason;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeStopped, ExecutionEntityTypes.TimeEntry, entry.Id, new { state = V.Running },
            new
            {
                work_order_id = w.Id, number = w.Number, user_id = entry.UserId, state = entry.State, started_at = entry.StartedAt, ended_at = entry.EndedAt,
                duration_minutes = entry.DurationMinutes, late_entry = entry.LateEntry, stopped_by = Me,
            }, entry.LateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Timer {EntryId} stopped on work order {WorkOrderId}", entry.Id, w.Id);
        return await ViewAsync(w, entry, ct);
    }

    // ------------------------------------------------------------------------------------------------ TE3 manual

    public async Task<(TimeEntryView View, bool Replayed)> AddAsync(Guid workOrderId, AddTimeRequest req, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var user = req.UserId ?? Me;
        if (user == Me)
        {
            await Access.EnsureAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, "You cannot record time on work orders at this site.", ct);
        }
        else
        {
            await Access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "Only a supervisor can enter time for another person.", ct);
        }

        WorkOrderService.EnsureTakesExecutionData(w);
        var minutes = Minutes(req.Hours, "hours");
        var note = WorkOrderService.Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        var (at, late, lateReason) = await orders.EntryTimingAsync(req.OccurredAt?.ToUniversalTime(), req.LateReason, "occurredAt", ct);
        if (user != Me && !await db.Set<AppUser>().AnyAsync(u => u.Id == user && u.Status == "active" && u.Id != SystemActor.Id, ct))
        {
            throw new ValidationException("userId", "Choose an active person.");
        }

        // Run 8 MR8-10: the same id with the same payload replays the original; a different payload is 422 (spec 2.5)
        if (req.Id is { } clientId && await db.Set<TimeEntry>().SingleOrDefaultAsync(e => e.Id == clientId, ct) is { } prior)
        {
            var same = prior.WorkOrderId == w.Id && prior.UserId == user && prior.DurationMinutes == minutes
                       && (req.OccurredAt is null || ClientIds.SameInstant(prior.OccurredAt, at)) && prior.Note == note;
            if (same) return (await ViewAsync(w, prior, ct), true);
            throw ClientIds.Conflict("time entry");
        }

        var (role, rateId, rate) = await RoleAndRateAsync(user, at, ct);
        var entry = new TimeEntry
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w.Id, UserId = user, RoleId = role, EntryKind = V.KindManual, State = V.Stopped, DurationMinutes = minutes, OccurredAt = at,
            RecordedAt = clock.UtcNow, LateEntry = late, LateReason = lateReason, LaborRateId = rateId, RateSnapshotUsd = TimeEntryRules.RateSnapshot(rate), Note = note,
            EnteredBy = Me,
        };
        db.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("time entry");
        }
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeAdded, ExecutionEntityTypes.TimeEntry, entry.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, user_id = entry.UserId, entered_by = entry.EnteredBy, duration_minutes = entry.DurationMinutes,
                occurred_at = entry.OccurredAt, recorded_at = entry.RecordedAt, late_entry = entry.LateEntry, role_id = entry.RoleId, rate_missing = entry.RateSnapshotUsd is null,
            }, entry.LateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Time entry {EntryId} added on work order {WorkOrderId}", entry.Id, w.Id);
        return (await ViewAsync(w, entry, ct), false);
    }

    /// <summary>
    /// Run 8 R2 (MR8-15-AC2, D13): replays an ACCEPTED quarantined time entry THROUGH THIS OWNING SERVICE as the
    /// ORIGINAL user. The caller is the quarantine decision route, already gated by devices.administer and the
    /// author-separation rule, so the per-site execute check and the active-person check of <see cref="AddAsync"/>
    /// deliberately do not apply here - the user is typically deactivated, which is exactly WHY the op was held.
    /// entered_by records the deciding administrator; everything else (closed-order guard, timing, rate snapshot,
    /// client-id idempotency, audit) is the normal path.
    /// </summary>
    public async Task<TimeEntryView> AddQuarantineAcceptedAsync(Guid workOrderId, AddTimeRequest req, Guid originalUserId, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        WorkOrderService.EnsureTakesExecutionData(w); // C5/D12: a closed order still refuses - the addendum route is the answer
        var minutes = Minutes(req.Hours, "hours");
        var note = WorkOrderService.Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        var (at, late, lateReason) = await orders.EntryTimingAsync(req.OccurredAt?.ToUniversalTime(), req.LateReason, "occurredAt", ct);
        if (req.Id is { } clientId && await db.Set<TimeEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == clientId, ct) is { } prior)
        {
            return await ViewAsync(w, prior, ct); // the op already applied once; accept answers the original (MR8-10)
        }

        var (role, rateId, rate) = await RoleAndRateAsync(originalUserId, at, ct);
        var entry = new TimeEntry
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w.Id, UserId = originalUserId, RoleId = role, EntryKind = V.KindManual, State = V.Stopped,
            DurationMinutes = minutes, OccurredAt = at, RecordedAt = clock.UtcNow, LateEntry = late, LateReason = lateReason,
            LaborRateId = rateId, RateSnapshotUsd = TimeEntryRules.RateSnapshot(rate), Note = note, EnteredBy = Me,
        };
        db.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("time entry");
        }

        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeAdded, ExecutionEntityTypes.TimeEntry, entry.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, user_id = entry.UserId, entered_by = entry.EnteredBy, duration_minutes = entry.DurationMinutes,
                occurred_at = entry.OccurredAt, recorded_at = entry.RecordedAt, late_entry = entry.LateEntry, role_id = entry.RoleId,
                rate_missing = entry.RateSnapshotUsd is null, accepted_from_quarantine = true,
            }, entry.LateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Quarantine-accepted time entry {EntryId} replayed on work order {WorkOrderId}", entry.Id, w.Id);
        return await ViewAsync(w, entry, ct);
    }

    // ------------------------------------------------------------------------------------------------ TE4 ask for a fix

    public async Task<TimeEntryView> AskFixAsync(Guid workOrderId, Guid entryId, AskFixRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var entry = await db.Set<TimeEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(EntryEntity);
        if (entry.UserId != Me) throw new ForbiddenException("Only the person whose time this is can ask for a fix.");
        var reason = WorkOrderService.Clean(req.Reason) ?? throw new ValidationException("reason", "Say what is wrong with the entry.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        WorkOrderService.EnsureTakesExecutionData(w);
        if (entry.State == V.Running) throw new CodedException(409, ExecutionCodes.EntryRunning, "Stop the timer first; then ask for a fix.");

        var now = clock.UtcNow;
        var row = new TimeEntryCorrection
        {
            Id = Ids.New(), WorkOrderId = w.Id, TimeEntryId = entry.Id, Kind = V.CorrectionRequest, Reason = reason, ActorUserId = Me, OccurredAt = now, RecordedAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeCorrectionRequested, ExecutionEntityTypes.TimeEntry, entry.Id, null,
            new { work_order_id = w.Id, number = w.Number, correction_id = row.Id, user_id = entry.UserId }, reason, SiteId: w.SiteId), ct);

        // TE4: the request reaches the office (the holders of work_orders.correct at the site)
        var office = await notices.UsersWithAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, ct);
        await notices.TimeEntryNoticeAsync(w, ExecutionNotices.FixRequested, office, $"{row.Id:N}", false, ct, ("person", await NameAsync(Me, ct)));
        return await ViewAsync(w, entry, ct);
    }

    // ------------------------------------------------------------------------------------------------ TE5 correction

    public async Task<TimeEntryView> CorrectAsync(Guid workOrderId, Guid entryId, CorrectTimeRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var entry = await db.Set<TimeEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(EntryEntity);
        await Access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, "You cannot correct time entries at this site.", ct);
        switch (TimeEntryRules.CorrectionRefusal(w.Status, req.Reason))
        {
            case TimeEntryRules.UseAddendum:
                throw new CodedException(409, ExecutionCodes.UseAddendum, "This work order is closed. A correction to a closed order is a dated addendum.");
            case TimeEntryRules.ReasonRequired:
                throw new ValidationException("reason", "Give the reason for the correction.");
        }

        var reason = WorkOrderService.Clean(req.Reason)!;
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        WorkOrderService.EnsureTakesExecutionData(w);
        if (entry.State == V.Running) throw new CodedException(409, ExecutionCodes.EntryRunning, "Stop the timer first; a running timer is not corrected.");

        var values = req.NewValues;
        if (values is null || (values.Hours is null && values.OccurredAt is null && values.Note is null))
        {
            throw new ValidationException("newValues", "Give the corrected hours, time or note.");
        }

        var newNote = WorkOrderService.Clean(values.Note);
        if (newNote is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        int? newMinutes = values.Hours is null ? null : Minutes(values.Hours, "hours");
        if (values.OccurredAt is { } o && o.ToUniversalTime() > clock.UtcNow + FutureTolerance) throw new ValidationException("occurredAt", "The time cannot be in the future.");

        var corrections = await db.Set<TimeEntryCorrection>().AsNoTracking().Where(c => c.TimeEntryId == entry.Id).OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var current = Effective(entry, corrections);
        var original = new JsonObject();
        var changed = new JsonObject();
        if (newMinutes is { } m)
        {
            original["hours"] = current.Hours;
            changed["hours"] = TimeEntryRules.HoursOf(m);
        }

        if (values.OccurredAt is { } occurred)
        {
            original["occurredAt"] = current.OccurredAt;
            changed["occurredAt"] = occurred.ToUniversalTime();
        }

        if (newNote is not null)
        {
            original["note"] = current.Note;
            changed["note"] = newNote;
        }

        var now = clock.UtcNow;
        var row = new TimeEntryCorrection
        {
            Id = Ids.New(), WorkOrderId = w.Id, TimeEntryId = entry.Id, Kind = V.CorrectionFiled, Reason = reason, OriginalValues = original.ToJsonString(),
            NewValues = changed.ToJsonString(), ActorUserId = Me, OccurredAt = now, RecordedAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeCorrected, ExecutionEntityTypes.TimeEntry, entry.Id, JsonNode.Parse(row.OriginalValues),
            new { work_order_id = w.Id, number = w.Number, correction_id = row.Id, user_id = entry.UserId, new_values = JsonNode.Parse(row.NewValues) },
            reason, SiteId: w.SiteId), ct);

        // TE5 / MOB-09: the technician is told and sees both values
        await notices.TimeEntryNoticeAsync(w, ExecutionNotices.Corrected, [entry.UserId], $"{row.Id:N}", false, ct, ("person", await NameAsync(Me, ct)), ("reason", reason));
        log.LogInformation("Time entry {EntryId} corrected on work order {WorkOrderId}", entry.Id, w.Id);
        return await ViewAsync(w, entry, ct);
    }

    // ------------------------------------------------------------------------------------------------ read (the time view; F68 timer limit)

    public async Task<TimeSheetView> SheetAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var entries = await db.Set<TimeEntry>().Where(e => e.WorkOrderId == w.Id).OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(ct);
        await FlagOverLimitAsync(w, entries, ct);
        var views = await ViewsAsync(w, entries, ct);
        var costs = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct);
        var done = views.Where(v => v.State == V.Stopped).ToList();
        var actual = done.Sum(v => v.CorrectedHours ?? v.Hours ?? 0m);
        decimal? labor = null;
        int? missing = null;
        if (costs)
        {
            missing = done.Count(v => v.RateSnapshotUsd is null);
            labor = missing == 0 ? done.Sum(v => v.LaborCostUsd!.Value) : null; // a missing rate shows "Rate missing", never a partial sum
        }

        return new TimeSheetView(w.Id, views, w.EstimatedHours, actual, TimeEntryRules.Variance(w.EstimatedHours, actual), labor, missing);
    }

    /// <summary>
    /// Run 8 R5b (MOB-10-AC4): the entries of a page of orders (the mobile feed) as <see cref="SheetAsync"/> shows them - the same
    /// visibility rule, rows, order and views, in a fixed number of queries - each with the display name of the person who typed it.
    /// A read only: the F68 over-limit flag stays with the time view itself. An order the caller may not see is absent.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TimeEntryFeedLine>>> EntriesForOrdersAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct = default)
    {
        var ws = await orders.VisibleOrdersAsync(workOrderIds, ct);
        if (ws.Count == 0) return new Dictionary<Guid, IReadOnlyList<TimeEntryFeedLine>>();
        var ids = ws.Select(w => w.Id).ToList();
        var entries = await db.Set<TimeEntry>().AsNoTracking().Where(e => ids.Contains(e.WorkOrderId)).OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(ct);
        var views = await ViewsAsync(ws, entries, ct);
        var names = await orders.NamesAsync(entries.Select(e => e.EnteredBy), ct);
        var enteredBy = entries.ToDictionary(e => e.Id, e => names.GetValueOrDefault(e.EnteredBy, string.Empty));
        return ids.ToDictionary(id => id, id => (IReadOnlyList<TimeEntryFeedLine>)[.. views.Where(v => v.WorkOrderId == id).Select(v => new TimeEntryFeedLine(v, enteredBy[v.Id]))]);
    }

    /// <summary>F68: a running timer past the limit (rule workorders.time) is flagged when the order is opened, and its owner told once.</summary>
    private async Task FlagOverLimitAsync(WorkOrder w, List<TimeEntry> entries, CancellationToken ct)
    {
        var running = entries.Where(e => e.State == V.Running && e.LimitNotifiedAt is null && e.StartedAt is not null).ToList();
        if (running.Count == 0) return;
        var limit = await TimerLimitHoursAsync(ct);
        var now = clock.UtcNow;
        foreach (var e in running.Where(e => TimeEntryRules.OverLimit(e.StartedAt!.Value, now, limit)))
        {
            e.LimitNotifiedAt = now;
            await db.SaveChangesAsync(ct);
            // Run 6 CO-R6-4 CSE-27 #1: the flag is a state change, audited in the same unit of work (once: LimitNotifiedAt is set once)
            await audit.WriteAsync(new AuditEntry(ExecutionEvents.TimeLimitFlagged, ExecutionEntityTypes.TimeEntry, e.Id, new { limit_notified_at = (DateTimeOffset?)null },
                new { work_order_id = w.Id, limit_hours = limit, limit_notified_at = now, owner_user_id = e.UserId }, null, SiteId: w.SiteId), ct);
            await notices.TimeEntryNoticeAsync(w, ExecutionNotices.TimerLimit, [e.UserId], $"{e.Id:N}", true, ct,
                ("hours", limit.ToString(CultureInfo.InvariantCulture)), ("started", e.StartedAt!.Value.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)));
            log.LogInformation("Timer {EntryId} on work order {WorkOrderId} passed the limit; owner told", e.Id, w.Id);
        }
    }

    [RuleGoverned]
    private async Task<decimal> TimerLimitHoursAsync(CancellationToken ct) =>
        (await rules.GetAsync(TimeEntryRules.RuleSet, TimeEntryRules.TimerMaxHoursKey, null, ct)).Number
        ?? throw new InvalidOperationException($"Rule {TimeEntryRules.RuleSet}/{TimeEntryRules.TimerMaxHoursKey} is not a number.");

    // ------------------------------------------------------------------------------------------------ R6a cost roll-up (F96)

    /// <summary>The stopped entries of the order with their effective hours (after filed corrections) and rate snapshot (WOM-18; no cost permission check here).</summary>
    internal async Task<List<(Guid Id, Guid UserId, LaborLine Line)>> LaborLinesAsync(Guid workOrderId, CancellationToken ct)
    {
        var entries = await db.Set<TimeEntry>().AsNoTracking().Where(e => e.WorkOrderId == workOrderId && e.State == V.Stopped)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(ct);
        if (entries.Count == 0) return [];
        var ids = entries.Select(e => e.Id).ToList();
        var fixes = await db.Set<TimeEntryCorrection>().AsNoTracking().Where(c => ids.Contains(c.TimeEntryId) && c.Kind == V.CorrectionFiled)
            .OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var result = new List<(Guid, Guid, LaborLine)>();
        foreach (var e in entries)
        {
            if (Effective(e, fixes.Where(f => f.TimeEntryId == e.Id)).Hours is not { } hours) continue;
            result.Add((e.Id, e.UserId, new LaborLine(hours, e.RateSnapshotUsd)));
        }

        return result;
    }

    /// <summary>
    /// Run 3 R6b (F105, F115): an entry of the order with its values after its filed corrections - the old value an addendum or a
    /// correction request reads from the record (never from the client). Null when the entry is not of the order.
    /// </summary>
    internal async Task<(decimal? Hours, DateTimeOffset OccurredAt, string? Note)?> EffectiveOfAsync(Guid workOrderId, Guid entryId, CancellationToken ct)
    {
        var e = await db.Set<TimeEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == entryId && x.WorkOrderId == workOrderId, ct);
        if (e is null) return null;
        var fixes = await db.Set<TimeEntryCorrection>().AsNoTracking().Where(c => c.TimeEntryId == e.Id && c.Kind == V.CorrectionFiled)
            .OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var v = Effective(e, fixes);
        return (v.Hours, v.OccurredAt, v.Note);
    }

    // ------------------------------------------------------------------------------------------------ views

    private async Task<TimeEntryView> ViewAsync(WorkOrder w, TimeEntry entry, CancellationToken ct) => (await ViewsAsync(w, [entry], ct))[0];

    private Task<List<TimeEntryView>> ViewsAsync(WorkOrder w, IReadOnlyList<TimeEntry> entries, CancellationToken ct) => ViewsAsync([w], entries, ct);

    /// <summary>The views of entries of one or more orders (the cost members per the caller's work_orders.view_costs at each order's site).</summary>
    private async Task<List<TimeEntryView>> ViewsAsync(IReadOnlyList<WorkOrder> ws, IReadOnlyList<TimeEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0) return [];
        var ids = entries.Select(e => e.Id).ToList();
        var rows = await db.Set<TimeEntryCorrection>().AsNoTracking().Where(c => ids.Contains(c.TimeEntryId)).OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var names = await orders.NamesAsync(entries.Select(e => e.UserId).Concat(rows.Select(r => r.ActorUserId)), ct);
        var siteOf = ws.ToDictionary(x => x.Id, x => x.SiteId);
        var costsAt = new Dictionary<Guid, bool>();
        foreach (var site in siteOf.Values.Distinct()) costsAt[site] = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, site, ct);
        var limit = entries.Any(e => e.State == V.Running) ? await TimerLimitHoursAsync(ct) : (decimal?)null;
        var now = clock.UtcNow;
        return [.. entries.Select(e =>
        {
            var costs = costsAt[siteOf.GetValueOrDefault(e.WorkOrderId, ws[0].SiteId)]; // one-order callers: that order's site, as before
            var mine = rows.Where(r => r.TimeEntryId == e.Id).ToList();
            var fixes = mine.Where(r => r.Kind == V.CorrectionFiled).ToList();
            var asks = mine.Where(r => r.Kind == V.CorrectionRequest).ToList();
            var effective = Effective(e, fixes);
            var hours = e.DurationMinutes is { } dm ? TimeEntryRules.HoursOf(dm) : (decimal?)null;
            var display = e.State == V.Running ? "running"
                : asks.Count > 0 && (fixes.Count == 0 || asks[^1].RecordedAt > fixes[^1].RecordedAt) ? "correction_requested"
                : fixes.Count > 0 ? "corrected" : V.Stopped;
            var overLimit = e.State == V.Running && e.StartedAt is { } s && limit is { } l && TimeEntryRules.OverLimit(s, now, l);
            var counted = fixes.Count > 0 ? effective.Hours : hours;
            return new TimeEntryView(e.Id, e.WorkOrderId, e.UserId, names.GetValueOrDefault(e.UserId, string.Empty), e.EntryKind, e.State, display, e.StartedAt, e.EndedAt,
                e.OccurredAt, e.RecordedAt, hours, fixes.Count > 0 ? effective.Hours : null, e.LateEntry, e.LateReason, e.Note,
                fixes.Count > 0 ? effective.Note : null, fixes.Count > 0 ? effective.OccurredAt : null, overLimit, e.EnteredBy,
                [.. fixes.Select(f => new TimeCorrectionView(f.Id, Parse(f.OriginalValues), Parse(f.NewValues), f.Reason, f.ActorUserId, names.GetValueOrDefault(f.ActorUserId), f.CreatedAt))],
                [.. asks.Select(a => new TimeFixRequestView(a.Id, a.Reason, a.ActorUserId, names.GetValueOrDefault(a.ActorUserId), a.CreatedAt))],
                e.RowVersion,
                costs ? e.RateSnapshotUsd : null,
                costs && counted is { } c ? TimeEntryRules.LaborCost(c, e.RateSnapshotUsd) : null,
                costs ? e.RateSnapshotUsd is null : null);
        })];
    }

    private sealed record Values(decimal? Hours, DateTimeOffset OccurredAt, string? Note);

    /// <summary>The entry's values after its corrections, in the order they were filed (the entry row itself never changes).</summary>
    private static Values Effective(TimeEntry e, IEnumerable<TimeEntryCorrection> corrections)
    {
        var v = new Values(e.DurationMinutes is { } m ? TimeEntryRules.HoursOf(m) : null, e.OccurredAt, e.Note);
        foreach (var c in corrections.Where(c => c.Kind == V.CorrectionFiled && c.NewValues is not null))
        {
            if (JsonNode.Parse(c.NewValues!) is not JsonObject n) continue;
            if (n["hours"] is JsonValue h && h.TryGetValue<decimal>(out var hours)) v = v with { Hours = hours };
            if (n["occurredAt"] is JsonValue o && o.TryGetValue<DateTimeOffset>(out var at)) v = v with { OccurredAt = at };
            if (n["note"] is JsonValue t && t.TryGetValue<string>(out var note)) v = v with { Note = note };
        }

        return v;
    }

    private static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>Whole minutes of an hours value; a field error unless above zero and within the cap.</summary>
    private static int Minutes(decimal? hours, string field)
    {
        if (hours is not { } h || h <= 0) throw new ValidationException(field, "Enter the hours, more than zero.");
        if (h > HoursMax) throw new ValidationException(field, $"One entry holds at most {HoursMax.ToString(CultureInfo.InvariantCulture)} hours.");
        var minutes = (int)Math.Round(h * 60m, MidpointRounding.AwayFromZero);
        if (!TimeEntryRules.DurationValid(TimeSpan.FromMinutes(minutes))) throw new ValidationException(field, "Enter at least one minute.");
        return minutes;
    }

    /// <summary>
    /// The person's role when the time is recorded (the rate key) and that role's rate in force on the entry's date (F68): roles
    /// active now, the first one with an active rate on the date; none = no rate (snapshot null, "Rate missing", never 0).
    /// </summary>
    private async Task<(Guid? Role, Guid? RateId, decimal? Rate)> RoleAndRateAsync(Guid userId, DateTimeOffset at, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var held = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                           join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                           where ra.UserId == userId && r.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select new { r.Id, ra.EffectiveFrom, r.Name }).ToListAsync(ct);
        var roles = held.OrderBy(h => h.EffectiveFrom).ThenBy(h => h.Name, StringComparer.Ordinal).Select(h => h.Id).Distinct().ToList();
        if (roles.Count == 0) return (null, null, null);
        var date = DateOnly.FromDateTime(at.UtcDateTime);
        var rates = await db.Set<LaborRate>().AsNoTracking().Where(l => roles.Contains(l.RoleId) && l.Active && l.EffectiveFrom <= date).ToListAsync(ct);
        foreach (var role in roles)
        {
            if (rates.Where(l => l.RoleId == role).OrderByDescending(l => l.EffectiveFrom).FirstOrDefault() is { } rate) return (role, rate.Id, rate.RatePerHourUsd);
        }

        return (roles[0], null, null);
    }

    private async Task<string> NameAsync(Guid userId, CancellationToken ct) => (await orders.NamesAsync([userId], ct)).GetValueOrDefault(userId, string.Empty);
}
