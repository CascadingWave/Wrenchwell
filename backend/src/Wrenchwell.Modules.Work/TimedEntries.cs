using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R6 repeating timed entries inside one record (PEN-47, D6, SAF-47a/b; contract R6Support T8; forks K712 to K716). A plan (a fire watch,
/// a gas test) on a work order or a pack record has slots due every interval from its start (real minutes: across a daylight-saving change the
/// slots stay exactly one interval apart; the local time is shown in the parent's site zone). An entry fills a slot (the next open one when none
/// is named); recorded_at is the server time and the timeliness is on_time up to due + grace inclusive, late after (never refused or
/// backdated). Two devices on one slot: one wins, the other 409 timed_entry_slot_taken naming the stored entry (the plan is serialised by a
/// transaction advisory lock). Once the parent record is closed only an addendum with a reason of 3 characters or more is written (the database
/// floor tg_record_timed_entry_guard); an addendum on an open record is refused. Reading needs view of the parent, writing its edit right
/// (work_orders.execute or .assign at the order's site; pack_records.edit at the record's site); another organization's, another site's, a
/// hidden record type's or an unknown parent is the unknown-id 404, and a person holding an external account reads and writes none (K714).
/// Every change is audited in its transaction (records.timedentryplan.started, .ended; records.timedentry.recorded, .addended).
/// </summary>
public sealed class TimedEntryService(AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock, WorkOrderService orders, IRecordVisibility visibility,
    ILogger<TimedEntryService> log) : IPackRecordLifecycle, ITimedEntryPlans
{
    private const string ParentEntity = "Record";
    private const int NoteMax = 2000;
    private const int AreaMax = 120; // Run 13b R2 (M259 ck_record_timed_entry_area)
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;

    private const int OccurredSkewMinutes = 5; // K747

    /// <summary>Run 9 R6-FIX (R6-5, F5): the clock skew an occurredAt may lie ahead of the server (a technical tolerance, not a regulatory value).</summary>
    private static readonly TimeSpan OccurredSkew = TimeSpan.FromMinutes(OccurredSkewMinutes);

    private sealed record Parent(string Kind, Guid Id, Guid SiteId, bool Closed, string Label);

    // ------------------------------------------------------------------------------------------------ read

    public async Task<TimedEntriesView> EntriesAsync(string kind, Guid parentId, CancellationToken ct = default)
    {
        var parent = await ParentAsync(kind, parentId, write: false, ct);
        var plans = await db.Set<TimedEntryPlan>().AsNoTracking().Where(p => p.ParentKind == parent.Kind && p.ParentId == parent.Id).OrderBy(p => p.StartedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var views = new List<TimedPlanView>();
        foreach (var p in plans) views.Add(await PlanViewAsync(p, ct));
        return new TimedEntriesView(parent.Kind, parent.Id, parent.Closed, views);
    }

    // ------------------------------------------------------------------------------------------------ plans

    /// <summary>POST /records/{kind}/{id}/timed-plans (PEN-47-AC1, AC7): a running plan; one running plan per parent and key (409 timed_plan_running).</summary>
    public async Task<TimedPlanView> StartAsync(string kind, Guid parentId, StartTimedPlan req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var parent = await ParentAsync(kind, parentId, write: true, ct);
        var errors = new Dictionary<string, string[]>();
        var key = Clean(req.PlanKey);
        if (key is null || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-z][a-z0-9_]{0,59}$")) errors["planKey"] = ["Use lower-case letters, digits and underscores (start with a letter)."];
        if (req.StartedAt is null) errors["startedAt"] = ["Enter when the plan starts."];
        if (req.IntervalMinutes is not (>= TimedEntryLimits.IntervalMin and <= TimedEntryLimits.IntervalMax))
            errors["intervalMinutes"] = [$"Choose {TimedEntryLimits.IntervalMin} to {TimedEntryLimits.IntervalMax} minutes."];
        if (req.SlotCount is not (>= TimedEntryLimits.SlotsMin and <= TimedEntryLimits.SlotsMax)) errors["slotCount"] = [$"Choose {TimedEntryLimits.SlotsMin} to {TimedEntryLimits.SlotsMax} entries."];
        if (req.GraceMinutes is { } g && g is < TimedEntryLimits.GraceMin or > TimedEntryLimits.GraceMax)
            errors["graceMinutes"] = [$"Choose {TimedEntryLimits.GraceMin} to {TimedEntryLimits.GraceMax} minutes of grace."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (parent.Closed) throw new CodedException(422, WorkR6Codes.ClosedAddendumOnly, WorkR6Codes.ClosedText);
        if (req.RemindUserId is { } remind && !await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == remind && u.Status == "active", ct))
            throw new ValidationException("remindUserId", "Choose an active person of this organization.");
        await LockAsync($"timed_plan_key:{parent.Kind}:{parent.Id:D}:{key}", ct);
        if (await db.Set<TimedEntryPlan>().AsNoTracking().AnyAsync(p => p.ParentKind == parent.Kind && p.ParentId == parent.Id && p.PlanKey == key && p.State == R6Values.PlanRunning, ct))
            throw new CodedException(409, WorkR6Codes.PlanRunning, WorkR6Codes.PlanRunningText);
        var plan = new TimedEntryPlan
        {
            Id = Ids.New(), ParentKind = parent.Kind, ParentId = parent.Id, WorkOrderId = parent.Kind == R6Values.ParentWorkOrder ? parent.Id : null,
            PackRecordId = parent.Kind == R6Values.ParentPackRecord ? parent.Id : null, SiteId = parent.SiteId, PlanKey = key!, StartedAt = req.StartedAt!.Value.ToUniversalTime(),
            IntervalMinutes = req.IntervalMinutes!.Value, SlotCount = req.SlotCount!.Value, GraceMinutes = req.GraceMinutes ?? 0, RemindUserId = req.RemindUserId, State = R6Values.PlanRunning,
        };
        db.Add(plan);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: R6Values.TimedPlanRunningUnique })
        {
            throw new CodedException(409, WorkR6Codes.PlanRunning, WorkR6Codes.PlanRunningText);
        }

        await audit.WriteAsync(new AuditEntry(WorkR6Events.PlanStarted, WorkR6EntityTypes.TimedEntryPlan, plan.Id, null, new
        {
            parent_kind = plan.ParentKind, parent_id = plan.ParentId, plan_key = plan.PlanKey, started_at = plan.StartedAt, interval_minutes = plan.IntervalMinutes,
            slot_count = plan.SlotCount, grace_minutes = plan.GraceMinutes, remind_user_id = plan.RemindUserId,
        }, SiteId: plan.SiteId), ct);
        return await PlanViewAsync(plan, ct);
    }

    /// <summary>POST .../timed-plans/{planId}/end: a running plan ends (a reason is required); unmet slots are no longer reminded.</summary>
    public async Task<TimedPlanView> EndAsync(string kind, Guid parentId, Guid planId, EndTimedPlan req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var parent = await ParentAsync(kind, parentId, write: true, ct);
        var plan = await PlanAsync(parent, planId, track: true, ct);
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin) throw new CodedException(422, WorkR6Codes.AddendumReasonRequired, WorkR6Codes.AddendumReasonText);
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (plan.State != R6Values.PlanRunning) throw new CodedException(409, WorkR6Codes.PlanNotRunning, "This plan is not running.");
        await EndPlanAsync(plan, R6Values.PlanEnded, reason, ct);
        return await PlanViewAsync(plan, ct);
    }

    // ------------------------------------------------------------------------------------------------ entries

    /// <summary>POST .../timed-plans/{planId}/entries (PEN-47-AC1, AC2, AC6, AC7).</summary>
    public async Task<TimedEntryView> RecordAsync(string kind, Guid parentId, Guid planId, RecordTimedEntryRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var parent = await ParentAsync(kind, parentId, write: true, ct);
        var plan = await PlanAsync(parent, planId, track: true, ct);
        if (parent.Closed) throw new CodedException(422, WorkR6Codes.ClosedAddendumOnly, WorkR6Codes.ClosedText);
        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        var area = Clean(req.Area); // Run 13b R2 (HCF-23, M259)
        if (area is { Length: > AreaMax }) throw new ValidationException("area", $"Keep the area to {AreaMax} characters.");
        if (req.SlotNo is { } n && (n < 1 || n > plan.SlotCount)) throw new ValidationException("slotNo", $"Choose a slot from 1 to {plan.SlotCount}.");
        await LockAsync($"timed_plan:{plan.Id:D}", ct); // two devices on one slot: the second waits and then sees the first one's entry
        await db.Entry(plan).ReloadAsync(ct);
        if (plan.State != R6Values.PlanRunning) throw new CodedException(409, WorkR6Codes.PlanNotRunning, "This plan is not running.");
        var taken = await db.Set<RecordTimedEntry>().AsNoTracking().Where(e => e.PlanId == plan.Id && !e.IsAddendum && e.SlotNo != null).Select(e => new { e.Id, Slot = e.SlotNo!.Value })
            .ToListAsync(ct);
        int slot;
        if (req.SlotNo is { } chosen)
        {
            if (taken.FirstOrDefault(t => t.Slot == chosen) is { } stored)
                throw new CodedException(409, WorkR6Codes.SlotTaken, WorkR6Codes.SlotTakenText, new Dictionary<string, object?> { ["entryId"] = stored.Id, ["slotNo"] = chosen });
            slot = chosen;
        }
        else
        {
            slot = Enumerable.Range(1, plan.SlotCount).FirstOrDefault(i => taken.All(t => t.Slot != i));
            if (slot == 0) throw new CodedException(409, WorkR6Codes.NoOpenSlot, "Every slot of this plan has an entry.");
        }

        var now = clock.UtcNow;
        var occurred = Occurred(plan, req.OccurredAt, now);
        var due = Due(plan, slot);
        var entry = new RecordTimedEntry
        {
            Id = Ids.New(), PlanId = plan.Id, SlotNo = slot, DueAt = due, OccurredAt = occurred, RecordedAt = now,
            Timeliness = Timeliness(plan, due, now), IsAddendum = false, Note = note, RecordedBy = Me, Area = area,
        };
        db.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: R6Values.TimedSlotUnique })
        {
            throw new CodedException(409, WorkR6Codes.SlotTaken, WorkR6Codes.SlotTakenText);
        }

        if (taken.Count + 1 >= plan.SlotCount)
        {
            plan.State = R6Values.PlanCompleted;
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry(WorkR6Events.EntryRecorded, WorkR6EntityTypes.TimedEntry, entry.Id, null, new
        {
            plan_id = plan.Id, parent_kind = plan.ParentKind, parent_id = plan.ParentId, plan_key = plan.PlanKey, slot_no = slot, due_at = due, occurred_at = entry.OccurredAt,
            recorded_at = now, timeliness = entry.Timeliness, note, area, plan_completed = plan.State == R6Values.PlanCompleted,
        }, SiteId: plan.SiteId), ct);
        return (await EntryViewsAsync([entry], ct))[0];
    }

    /// <summary>Run 9 R6-FIX (R6-5, F5): an occurredAt no later than now plus the skew and not before the plan started, else 422 and nothing stored.</summary>
    private static DateTimeOffset Occurred(TimedEntryPlan plan, DateTimeOffset? given, DateTimeOffset now)
    {
        var at = (given ?? now).ToUniversalTime();
        if (at > now + OccurredSkew) throw new CodedException(422, WorkR6Codes.OccurredOutOfRange, WorkR6Codes.OccurredFutureText);
        if (at < plan.StartedAt) throw new CodedException(422, WorkR6Codes.OccurredOutOfRange, WorkR6Codes.OccurredBeforeStartText);
        return at;
    }

    /// <summary>POST .../timed-plans/{planId}/entries/addendum (PEN-47-AC3, SAF-47b): only once the parent is closed, with a reason of 3+ characters.</summary>
    public Task<TimedEntryView> AddendumAsync(string kind, Guid parentId, Guid planId, AddTimedAddendum req, CancellationToken ct = default) =>
        AddendumCoreAsync(kind, parentId, planId, req, false, ct);

    /// <inheritdoc cref="ITimedEntryPlans.AddendumWhileOpenAsync"/>
    public Task<TimedEntryView> AddendumWhileOpenAsync(string kind, Guid parentId, Guid planId, AddTimedAddendum req, CancellationToken ct = default) =>
        AddendumCoreAsync(kind, parentId, planId, req, true, ct);

    private async Task<TimedEntryView> AddendumCoreAsync(string kind, Guid parentId, Guid planId, AddTimedAddendum req, bool whileOpen, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var parent = await ParentAsync(kind, parentId, write: true, ct);
        var plan = await PlanAsync(parent, planId, track: false, ct);
        if (!parent.Closed && !whileOpen) throw new CodedException(422, WorkR6Codes.OpenNoAddendum, WorkR6Codes.OpenNoAddendumText);
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin) throw new CodedException(422, WorkR6Codes.AddendumReasonRequired, WorkR6Codes.AddendumReasonText);
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        if (req.SlotNo is { } n && (n < 1 || n > plan.SlotCount)) throw new ValidationException("slotNo", $"Choose a slot from 1 to {plan.SlotCount}.");
        var now = clock.UtcNow;
        var occurred = Occurred(plan, req.OccurredAt, now);
        DateTimeOffset? due = req.SlotNo is { } s ? Due(plan, s) : null;
        var entry = new RecordTimedEntry
        {
            Id = Ids.New(), PlanId = plan.Id, SlotNo = req.SlotNo, DueAt = due, OccurredAt = occurred, RecordedAt = now,
            Timeliness = due is { } d ? Timeliness(plan, d, now) : R6Values.Late, IsAddendum = true, AddendumReason = reason, Note = note, RecordedBy = Me,
        };
        db.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkR6Events.EntryAddended, WorkR6EntityTypes.TimedEntry, entry.Id, null, new
        {
            plan_id = plan.Id, parent_kind = plan.ParentKind, parent_id = plan.ParentId, plan_key = plan.PlanKey, slot_no = req.SlotNo, due_at = due, occurred_at = entry.OccurredAt,
            recorded_at = now, timeliness = entry.Timeliness, note, reason,
        }, reason, SiteId: plan.SiteId), ct);
        return (await EntryViewsAsync([entry], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ parent closed (IPackRecordLifecycle)

    /// <summary>PEN-47-AC3: closing the pack record ends its running plans early (unmet slots are never reminded after close).</summary>
    public async Task ClosedAsync(Guid packRecordId, CancellationToken ct = default)
    {
        var plans = await db.Set<TimedEntryPlan>().Where(p => p.ParentKind == R6Values.ParentPackRecord && p.ParentId == packRecordId && p.State == R6Values.PlanRunning).ToListAsync(ct);
        foreach (var p in plans) await EndPlanAsync(p, R6Values.PlanEndedEarly, "The record was closed.", ct);
    }

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    internal async Task EndPlanAsync(TimedEntryPlan plan, string state, string reason, CancellationToken ct)
    {
        var old = plan.State;
        plan.State = state;
        plan.EndedAt = clock.UtcNow;
        plan.EndedBy = actor.ActorKind == ActorKind.User ? actor.ActorId : null;
        plan.EndReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkR6Events.PlanEnded, WorkR6EntityTypes.TimedEntryPlan, plan.Id, new { state = old },
            new { state, parent_kind = plan.ParentKind, parent_id = plan.ParentId, plan_key = plan.PlanKey, ended_at = plan.EndedAt, reason }, reason, SiteId: plan.SiteId), ct);
        log.LogInformation("Timed entry plan {PlanId} ended ({State})", plan.Id, state);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    internal static DateTimeOffset Due(TimedEntryPlan p, int slot) => p.StartedAt.ToUniversalTime().AddMinutes((double)p.IntervalMinutes * slot);

    /// <summary>On time up to due + grace inclusive (PEN-47-AC2 boundary), late after.</summary>
    private static string Timeliness(TimedEntryPlan p, DateTimeOffset due, DateTimeOffset recorded) => recorded <= due.AddMinutes(p.GraceMinutes) ? R6Values.OnTime : R6Values.Late;

    private async Task<TimedPlanView> PlanViewAsync(TimedEntryPlan p, CancellationToken ct)
    {
        var entries = await db.Set<RecordTimedEntry>().AsNoTracking().Where(e => e.PlanId == p.Id).OrderBy(e => e.RecordedAt).ThenBy(e => e.Id).ToListAsync(ct);
        var dues = Enumerable.Range(1, p.SlotCount).Select(i => Due(p, i)).ToList();
        var locals = await LocalTimesAsync(p.SiteId, dues, ct);
        var now = clock.UtcNow;
        var slots = new List<TimedSlotView>();
        for (var i = 1; i <= p.SlotCount; i++)
        {
            var primary = entries.FirstOrDefault(e => !e.IsAddendum && e.SlotNo == i);
            var due = dues[i - 1];
            var status = primary?.Timeliness ?? (now > due.AddMinutes(p.GraceMinutes) ? TimedSlotStatuses.Missed : TimedSlotStatuses.Open);
            slots.Add(new TimedSlotView(i, due, locals[i - 1], status));
        }

        return new TimedPlanView(p.Id, p.ParentKind, p.ParentId, p.PlanKey, p.State, p.StartedAt, p.IntervalMinutes, p.SlotCount, p.GraceMinutes, p.RemindUserId, p.EndedAt, p.EndReason,
            slots, await EntryViewsAsync(entries, ct), p.RowVersion);
    }

    private async Task<List<TimedEntryView>> EntryViewsAsync(IReadOnlyList<RecordTimedEntry> entries, CancellationToken ct)
    {
        var ids = entries.Select(e => e.RecordedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. entries.Select(e => new TimedEntryView(e.Id, e.PlanId, e.SlotNo, e.DueAt, e.OccurredAt, e.RecordedAt, e.Timeliness, e.IsAddendum, e.AddendumReason, e.Note,
            e.RecordedBy, names.GetValueOrDefault(e.RecordedBy)))];
    }

    /// <summary>The site-local "HH:mm" of each instant (the site's IANA zone; one query).</summary>
    internal async Task<List<string>> LocalTimesAsync(Guid siteId, IReadOnlyList<DateTimeOffset> instants, CancellationToken ct)
    {
        if (instants.Count == 0) return [];
        var ats = instants.Select(i => i.ToUniversalTime()).ToArray();
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT to_char(u.at AT TIME ZONE s.time_zone, 'HH24:MI') AS "Value"
            FROM unnest({ats}::timestamptz[]) WITH ORDINALITY AS u(at, n) CROSS JOIN app.site s WHERE s.id = {siteId} ORDER BY u.n
            """).ToListAsync(ct);
        return rows.Count == instants.Count ? rows : [.. instants.Select(i => i.ToUniversalTime().ToString("HH:mm", CultureInfo.InvariantCulture))];
    }

    private async Task<TimedEntryPlan> PlanAsync(Parent parent, Guid planId, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<TimedEntryPlan>() : db.Set<TimedEntryPlan>().AsNoTracking();
        return await q.SingleOrDefaultAsync(p => p.Id == planId && p.ParentKind == parent.Kind && p.ParentId == parent.Id, ct)
               ?? throw new CodedException(404, WorkR6Codes.PlanNotFound, "The record was not found.");
    }

    /// <summary>The parent the caller may read (and, for a write, edit); every other case is the unknown-id 404 (no oracle).</summary>
    private async Task<Parent> ParentAsync(string kind, Guid parentId, bool write, CancellationToken ct)
    {
        if (!access.IsSystem && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) throw new NotFoundException(ParentEntity);
        switch (kind)
        {
            case R6Values.ParentWorkOrder:
            {
                WorkOrder w;
                try
                {
                    w = await orders.VisibleOrderAsync(parentId, ct);
                }
                catch (NotFoundException)
                {
                    throw new NotFoundException(ParentEntity);
                }

                if (write && !access.IsSystem && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)
                    && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct))
                    throw new ForbiddenException("You cannot record timed entries on work orders at this site.");
                return new Parent(kind, w.Id, w.SiteId, w.Status is WorkOrderStatuses.Closed or WorkOrderStatuses.Cancelled, w.Number);
            }

            case R6Values.ParentPackRecord:
            {
                var r = await (from p in db.Set<PackRecord>().AsNoTracking()
                               join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                               where p.Id == parentId
                               select new { p.Id, p.SiteId, p.ClosedAt, p.Title, t.Code }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(ParentEntity);
                if (!access.IsSystem)
                {
                    if (!await access.HasForSiteAsync(Areas.PackRecords, Actions.View, r.SiteId, ct)) throw new NotFoundException(ParentEntity);
                    if ((await visibility.HiddenTypesAsync(ct)).Contains(r.Code)) throw new NotFoundException(ParentEntity);
                    if (write && !await access.HasForSiteAsync(Areas.PackRecords, Actions.Edit, r.SiteId, ct)) throw new ForbiddenException("You cannot record timed entries on records at this site.");
                }

                return new Parent(kind, r.Id, r.SiteId, r.ClosedAt is not null, r.Title);
            }

            default:
                throw new NotFoundException(ParentEntity);
        }
    }

    private async Task LockAsync(string key, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>The CHECK ranges of app.timed_entry_plan (M100) the service refuses first (422).</summary>
public static class TimedEntryLimits
{
    public const int IntervalMin = TimedEntryPlanLimits.IntervalMin; // Run 13b R2: one value, in the contracts (a pack facade reads it)
    public const int IntervalMax = TimedEntryPlanLimits.IntervalMax;
    public const int SlotsMin = 1;
    public const int SlotsMax = TimedEntryPlanLimits.SlotsMax;
    public const int GraceMin = 0;
    public const int GraceMax = 120;
}

/// <summary>The slot statuses of the timed entries view (T8).</summary>
public static class TimedSlotStatuses
{
    public const string Open = "open";
    public const string Missed = "missed";
}

/// <summary>
/// Run 9 R6 TimedEntryReminderJobs sweep (PEN-47-AC2, AC7; D6; T8): every slot of a running plan without a primary entry by due + grace is
/// missed: claimed in app.reminder_log (item_type timed_entry, item_id the plan, threshold "slot-n", due_local_date the slot's site-local
/// date, site_id the parent's site) for the plan's reminder person, or the site's supervisors when none; one timed_entry_missed notice and one
/// records.timedentry.missed event per slot (the plan is serialised by a transaction advisory lock, so two workers claim once). A plan whose
/// parent was closed outside the record's own close (a work order) is ended early here and never reminded again.
/// </summary>
public sealed class TimedEntryReminders(AppDbContext db, IAuditWriter audit, IClock clock, WorkOrderNotices notices, INotifier notifier, TimedEntryService entries,
    ILogger<TimedEntryReminders> log)
{
    public const string ItemType = "timed_entry";

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var plans = await db.Set<TimedEntryPlan>().Where(p => p.State == R6Values.PlanRunning).ToListAsync(ct);
        var sent = 0;
        foreach (var plan in plans)
        {
            var closed = await db.Database.SqlQuery<bool>($"SELECT app.record_is_closed({plan.ParentKind}, {plan.ParentId}) AS \"Value\"").SingleAsync(ct);
            if (closed)
            {
                await entries.EndPlanAsync(plan, R6Values.PlanEndedEarly, "The record was closed.", ct);
                continue;
            }

            var filled = await db.Set<RecordTimedEntry>().AsNoTracking().Where(e => e.PlanId == plan.Id && !e.IsAddendum && e.SlotNo != null).Select(e => e.SlotNo!.Value).ToListAsync(ct);
            var missed = Enumerable.Range(1, plan.SlotCount).Where(i => !filled.Contains(i) && now > TimedEntryService.Due(plan, i).AddMinutes(plan.GraceMinutes)).ToList();
            if (missed.Count == 0) continue;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"timed_plan:" + plan.Id.ToString("D")}, 0))", ct);
            var to = plan.RemindUserId is { } remind && await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == remind && u.Status == "active", ct)
                ? [remind]
                : (await notices.SupervisorsAsync(plan.SiteId, ct)).ToList();
            if (to.Count == 0) continue;
            var dues = missed.Select(i => TimedEntryService.Due(plan, i)).ToList();
            var days = await R5Reads.LocalDatesOfAsync(db, [.. dues.Select(d => (plan.SiteId, d))], ct);
            var locals = await entries.LocalTimesAsync(plan.SiteId, dues, ct);
            for (var k = 0; k < missed.Count; k++)
            {
                var slot = missed[k];
                var threshold = "slot-" + slot.ToString(CultureInfo.InvariantCulture);
                if (!days.TryGetValue(k, out var day)) continue;
                if (await db.Set<ReminderLog>().AsNoTracking().AnyAsync(r => r.ItemType == ItemType && r.ItemId == plan.Id && r.Threshold == threshold, ct)) continue;
                var claimed = new List<Guid>();
                foreach (var user in to)
                {
                    var id = Ids.New();
                    var me = SystemActor.Id;
                    var hit = await db.Database.SqlQuery<Guid>($"""
                        INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                        VALUES ({org}, {id}, {ItemType}, {plan.Id}, {threshold}, {day}, {user}, {plan.SiteId}, {day}, 'immediate', {now}, {me}, {me})
                        ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                        RETURNING id AS "Value"
                        """).ToListAsync(ct);
                    if (hit.Count > 0) claimed.Add(hit[0]);
                }

                if (claimed.Count == 0) continue;
                var logs = await db.Set<ReminderLog>().Where(x => claimed.Contains(x.Id)).ToListAsync(ct);
                var result = await notifier.NotifyAsync(new NotifyRequest(WorkR6NoticeTypes.TimedEntryMissed, [.. logs.Select(l => l.RecipientUserId)],
                    new Dictionary<string, string> { ["plan"] = plan.PlanKey, ["slot"] = slot.ToString(CultureInfo.InvariantCulture), ["time"] = locals[k], ["record"] = plan.ParentKind },
                    WorkR6EntityTypes.TimedEntryPlan, plan.Id, $"{WorkR6NoticeTypes.TimedEntryMissed}:{plan.Id:N}:{threshold}"), ct);
                foreach (var l in logs)
                {
                    var notice = result.Recipients.FirstOrDefault(x => x.UserId == l.RecipientUserId);
                    l.State = notice is null ? "suppressed" : "sent";
                    l.SentAt = notice is null ? null : now;
                    l.NotificationId = notice?.NotificationId;
                }

                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(WorkR6Events.EntryMissed, WorkR6EntityTypes.TimedEntryPlan, plan.Id, null, new
                {
                    plan_id = plan.Id, parent_kind = plan.ParentKind, parent_id = plan.ParentId, plan_key = plan.PlanKey, slot_no = slot, due_at = dues[k], due_local = locals[k],
                    recipients = logs.Select(l => l.RecipientUserId).ToArray(),
                }, SiteId: plan.SiteId), ct);
                sent++;
            }
        }

        if (sent > 0) log.LogInformation("Timed entry missed reminders: {Count} sent", sent);
        return sent;
    }
}
