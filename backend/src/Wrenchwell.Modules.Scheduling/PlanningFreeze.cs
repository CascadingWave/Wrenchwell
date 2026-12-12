using System.Globalization;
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

public sealed partial class PlanningService
{
    private const string ExportEntity = "schedule_breakin_export";
    private const int ThawReasonMax = 500; // schedule_freeze.thaw_reason CHECK (M053)

    // ================================================================================================ the frozen week screen (K105, spec 6.1, 7.7)

    public async Task<FreezeView> FreezeAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        await VisibleSiteAsync(site, ct);
        return await FreezeViewAsync(site, ct);
    }

    /// <summary>FZ2 by a person (scheduling.freeze): an Open week (or one the job has not created yet) is frozen now; a re-freeze after a thaw re-uses the snapshot.</summary>
    public async Task<FreezeView> FreezeNowAsync(Guid siteId, DateOnly weekStart, FreezeNowRequest request, CancellationToken ct = default)
    {
        await VisibleSiteAsync(siteId, ct);
        await EnsureAtSiteAsync(Actions.Freeze, siteId, "You cannot freeze the schedule at this site.", ct);
        var rule = await RuleOfSiteAsync(siteId, ct);
        if (rule is not { Enabled: true }) throw new CodedException(409, PlanningCodes.FreezeNoRule, "No frozen week is configured for this site.");
        var zone = await PmShared.ZoneAsync(db, siteId, ct);
        var startDay = Weekday(rule.WeekStartDay);
        if (SiteDateMath.StartOfWeek(weekStart, startDay) != weekStart) throw new ValidationException("weekStart", $"A week of this site starts on {rule.WeekStartDay}.");
        if (weekStart.AddDays(7) <= SiteDateMath.Today(clock, zone)) throw new CodedException(409, PlanningCodes.FreezeInvalidTransition, "This week has ended.");
        var f = await db.Set<ScheduleFreeze>().SingleOrDefaultAsync(x => x.SiteId == siteId && x.WeekStart == weekStart, ct);
        if (f is null)
        {
            f = NewWeek(siteId, weekStart, rule, zone);
            db.Add(f);
        }
        else if (f.State == PV.FreezeElapsed)
        {
            throw new CodedException(409, PlanningCodes.FreezeInvalidTransition, "This week has elapsed and cannot be frozen.");
        }
        else if (f.State == PV.FreezeFrozen)
        {
            return await FreezeViewAsync(siteId, ct);
        }

        await FreezeWeekAsync(f, human: true, ct);
        return await FreezeViewAsync(siteId, ct);
    }

    /// <summary>FZ4: a Frozen week returns to Open with a reason, before the week starts (site zone); the snapshot is kept and re-used.</summary>
    public async Task<FreezeView> ThawAsync(Guid siteId, DateOnly weekStart, ThawRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await VisibleSiteAsync(siteId, ct);
        await EnsureAtSiteAsync(Actions.Freeze, siteId, "You cannot thaw the schedule at this site.", ct);
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why the week is thawed.");
        if (reason.Length > ThawReasonMax) throw new ValidationException("reason", $"Keep the reason to {ThawReasonMax} characters.");
        var f = await db.Set<ScheduleFreeze>().SingleOrDefaultAsync(x => x.SiteId == siteId && x.WeekStart == weekStart, ct)
                ?? throw new CodedException(409, PlanningCodes.FreezeInvalidTransition, "This week is not frozen.");
        if (request.RowVersion is { } rv && rv != f.RowVersion) throw new ConcurrencyException(await FreezeViewAsync(siteId, ct));
        if (f.State != PV.FreezeFrozen) throw new CodedException(409, PlanningCodes.FreezeInvalidTransition, "Only a frozen week can be thawed.");
        if (SiteDateMath.Today(clock, f.SiteTzId) >= f.WeekStart) throw new CodedException(409, PlanningCodes.FreezeWeekStarted, "This week has started and can no longer be thawed.");
        f.State = PV.FreezeOpen;
        f.ThawedAt = clock.UtcNow;
        f.ThawedByUserId = Me;
        f.ThawReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleFreezeThawed, PlanningEntityTypes.ScheduleFreeze, f.Id, new { state = PV.FreezeFrozen },
            new { site_id = siteId, week_start = f.WeekStart, state = f.State, reason }, reason, siteId), ct);
        log.LogInformation("Schedule freeze {FreezeId} thawed", f.Id);
        return await FreezeViewAsync(siteId, ct);
    }

    /// <summary>The break-ins CSV (spec 7.7, 7.10; scheduling.export): the server writer neutralises formula-leading text; audited scheduling.export.created.</summary>
    public async Task<PmCsvFile> BreakInsCsvAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        await VisibleSiteAsync(site, ct);
        // review fix round 2 (G7): scheduling.export AT THIS SITE (as the planning print CSV), not only somewhere (the route's Requires); 403
        await EnsureAtSiteAsync(Actions.Export, site, "You cannot export the break-ins of this site.", ct);
        var zone = await PmShared.ZoneAsync(db, site, ct);
        var items = await BreakInsAsync(site, ct);
        string[] columns = ["work_order_number", "title", "week_start", "broke_in_at_local", "site_time_zone", "broke_in_at_utc", "reason_code", "reason_text", "added_by", "reactive"];
        // Run 6 R3a (CO-R6-6, K313): capped by rule exports max_rows before the first byte; the event is committed before streaming
        await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, items.Count, ct);
        var data = items.Select(b => (IReadOnlyList<object?>)
        [
            b.WorkOrderNumber, b.Title, b.WeekStart, Local(b.At, zone), zone, b.At, b.ReasonCode, b.ReasonText, b.ActorName, b.Reactive,
        ]);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ExportCreated, ExportEntity, Ids.New(), null,
            new { filter = new { site_id = site }, row_count = items.Count, format = "csv", columns = columns.Length, subject = "breakins" }, null, site), ct);
        log.LogInformation("Break-in export of {Rows} rows", items.Count);
        return new PmCsvFile(await ExportPlan.StreamAsync(db, $"breakins-{clock.UtcNow:yyyyMMdd-HHmmss}.csv", columns, CsvStream.FromList(data), ct, rules: rules), items.Count);
    }

    private async Task<FreezeView> FreezeViewAsync(Guid site, CancellationToken ct)
    {
        var zone = await PmShared.ZoneAsync(db, site, ct);
        var rule = await RuleOfSiteAsync(site, ct);
        var weeks = await db.Set<ScheduleFreeze>().AsNoTracking().Where(f => f.SiteId == site).OrderByDescending(f => f.WeekStart).ToListAsync(ct);
        var ids = weeks.Select(f => f.Id).ToList();
        var counts = await db.Set<ScheduleFreezeItem>().AsNoTracking().Where(i => ids.Contains(i.FreezeId)).GroupBy(i => new { i.FreezeId, i.InSnapshot })
            .Select(g => new { g.Key.FreezeId, g.Key.InSnapshot, Count = g.Count() }).ToListAsync(ct);
        var names = await NamesAsync(weeks.Where(f => f.FrozenByUserId != null).Select(f => f.FrozenByUserId!.Value), ct);
        var views = weeks.Select(f => new FreezeWeekView(f.Id, f.WeekStart, f.State, f.FreezeAt, f.FrozenAt, f.FrozenByKind,
            f.FrozenByUserId is { } u ? names.GetValueOrDefault(u) : f.FrozenByKind == PV.FrozenBySystem ? SystemActor.Name : null, f.ThawedAt, f.ThawReason,
            counts.Where(c => c.FreezeId == f.Id && c.InSnapshot).Sum(c => c.Count), counts.Where(c => c.FreezeId == f.Id && !c.InSnapshot).Sum(c => c.Count), f.RowVersion, f.SiteTzId)).ToList();
        FreezeRuleView? ruleView = rule is null ? null
            : new FreezeRuleView(rule.Enabled, rule.FreezeWeekday, rule.FreezeLocalTime.ToString("HH:mm", CultureInfo.InvariantCulture), rule.LeadWeeks, rule.WeekStartDay, rule.EffectiveFrom);
        DateTimeOffset? next = null;
        if (rule is { Enabled: true })
        {
            var now = clock.UtcNow;
            var current = SiteDateMath.StartOfWeek(SiteDateMath.Today(clock, zone), Weekday(rule.WeekStartDay));
            for (var k = 0; k <= rule.LeadWeeks && next is null; k++)
            {
                var week = current.AddDays(7 * k);
                var row = weeks.FirstOrDefault(f => f.WeekStart == week);
                var moment = row?.FreezeAt ?? FreezeMoment(week, rule, zone);
                if (moment > now && row is not { State: PV.FreezeFrozen }) next = moment;
            }
        }

        return new FreezeView(site, zone, ruleView, next, views, await BreakInsAsync(site, ct));
    }

    private async Task<List<BreakInView>> BreakInsAsync(Guid site, CancellationToken ct)
    {
        var rows = await (from i in db.Set<ScheduleFreezeItem>().AsNoTracking()
                          join f in db.Set<ScheduleFreeze>().AsNoTracking() on i.FreezeId equals f.Id
                          join w in db.Set<WorkOrder>().AsNoTracking() on i.WorkOrderId equals w.Id
                          where f.SiteId == site && !i.InSnapshot
                          orderby i.CreatedAt descending
                          select new { i.WorkOrderId, w.Number, w.Title, w.PlannedWork, f.WeekStart, i.CreatedAt, i.CreatedBy, i.ScheduleChangeId }).ToListAsync(ct);
        var changeIds = rows.Where(r => r.ScheduleChangeId != null).Select(r => r.ScheduleChangeId!.Value).ToList();
        var changes = await db.Set<ScheduleChange>().AsNoTracking().Where(c => changeIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => new { c.ReasonCode, c.ReasonText, c.ActorUserId }, ct);
        var names = await NamesAsync(rows.Select(r => r.CreatedBy).Concat(changes.Values.Where(c => c.ActorUserId != null).Select(c => c.ActorUserId!.Value)), ct);
        return [.. rows.Select(r =>
        {
            var c = r.ScheduleChangeId is { } id ? changes.GetValueOrDefault(id) : null;
            var actorId = c?.ActorUserId ?? r.CreatedBy;
            return new BreakInView(r.WorkOrderId, r.Number, r.Title, r.WeekStart, r.CreatedAt, c?.ReasonCode, c?.ReasonText, names.GetValueOrDefault(actorId) ?? SystemActor.Name, !r.PlannedWork);
        })];
    }

    // ================================================================================================ the freeze job (FZ1, FZ2, FZ5)

    /// <summary>
    /// One cycle of the frozen week for the organization in scope (system job): for every site with an enabled freeze rule, the Open rows of
    /// the coming weeks (freeze_lead_weeks ahead, FZ1, silent), then the freeze of every never-frozen Open row whose freeze moment has come
    /// (FZ2, snapshot + scheduling.schedulefreeze.frozen), then Elapsed for every week whose last day has passed in its site zone (FZ5; Run 7 CO-R7-16 A15: audited once per week).
    /// A thawed week is not frozen again by the job (only by a person). Returns the number of weeks frozen.
    /// </summary>
    public async Task<int> RunFreezeCycleAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var frozen = 0;
        var siteRules = await db.Set<SiteFreezeRule>().AsNoTracking().Where(r => r.Enabled).ToListAsync(ct);
        foreach (var rule in siteRules)
        {
            var zone = await PmShared.ZoneAsync(db, rule.SiteId, ct);
            var today = SiteDateMath.Today(clock, zone);
            if (rule.EffectiveFrom > today) continue;
            var current = SiteDateMath.StartOfWeek(today, Weekday(rule.WeekStartDay));
            for (var k = 0; k < rule.LeadWeeks; k++)
            {
                var week = current.AddDays(7 * (k + 1));
                var f = NewWeek(rule.SiteId, week, rule, zone);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO app.schedule_freeze (org_id, id, site_id, week_start, freeze_at, state, site_tz_id, rule_snapshot, created_by, updated_by)
                    VALUES ({rule.OrgId}, {f.Id}, {rule.SiteId}, {week}, {f.FreezeAt}, {PV.FreezeOpen}, {zone}, {f.RuleSnapshot}::jsonb, {Me}, {Me})
                    ON CONFLICT ON CONSTRAINT uq_schedule_freeze_week DO NOTHING
                    """, ct);
            }

            var due = await db.Set<ScheduleFreeze>()
                .Where(f => f.SiteId == rule.SiteId && f.State == PV.FreezeOpen && f.FrozenAt == null && f.FreezeAt <= now && f.WeekStart > current.AddDays(-7))
                .OrderBy(f => f.WeekStart).ToListAsync(ct);
            foreach (var f in due.Where(f => f.WeekStart.AddDays(7) > today))
            {
                await FreezeWeekAsync(f, human: false, ct);
                frozen++;
            }
        }

        foreach (var f in await db.Set<ScheduleFreeze>().Where(f => f.State != PV.FreezeElapsed).ToListAsync(ct))
        {
            if (f.WeekStart.AddDays(7) > SiteDateMath.Today(clock, f.SiteTzId)) continue;
            var prior = f.State;
            f.State = PV.FreezeElapsed;
            await db.SaveChangesAsync(ct);
            // Run 7 CO-R7-16 (A15): one row per week, written once (the loop selects only weeks not yet elapsed); system actor, no personal data
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleFreezeElapsed, PlanningEntityTypes.ScheduleFreeze, f.Id, new { state = prior },
                new { site_id = f.SiteId, week_start = f.WeekStart, prior_state = prior, state = f.State }, null, f.SiteId), ct);
        }

        if (frozen > 0) log.LogInformation("Freeze job froze {Count} week(s)", frozen);
        return frozen;
    }

    private ScheduleFreeze NewWeek(Guid site, DateOnly week, SiteFreezeRule rule, string zone) => new()
    {
        Id = Ids.New(), SiteId = site, WeekStart = week, FreezeAt = FreezeMoment(week, rule, zone), State = PV.FreezeOpen, SiteTzId = zone,
        RuleSnapshot = JsonSerializer.Serialize(new
        {
            rule_id = rule.Id, weekday = rule.FreezeWeekday, local_time = rule.FreezeLocalTime.ToString("HH:mm", CultureInfo.InvariantCulture), week_start_day = rule.WeekStartDay,
            lead_weeks = rule.LeadWeeks,
        }),
    };

    /// <summary>
    /// FZ2: the week is Frozen now (system at its moment, or a person) and, at the FIRST freeze only, the snapshot of every order scheduled in
    /// the week (site zone) is written (schedule_freeze_item in_snapshot); one scheduling.schedulefreeze.frozen event with the snapshot count.
    /// </summary>
    private async Task FreezeWeekAsync(ScheduleFreeze f, bool human, CancellationToken ct)
    {
        var firstFreeze = f.ThawedAt is null;
        f.State = PV.FreezeFrozen;
        f.FrozenAt = clock.UtcNow;
        f.FrozenByKind = human && IsPerson ? PV.FrozenByHuman : PV.FrozenBySystem;
        f.FrozenByUserId = human && IsPerson ? actor.ActorId : null;
        await db.SaveChangesAsync(ct);
        var count = 0;
        if (firstFreeze)
        {
            var from = SiteDateMath.StartOfLocalDay(f.WeekStart, f.SiteTzId);
            var to = SiteDateMath.StartOfLocalDay(f.WeekStart.AddDays(7), f.SiteTzId);
            var inWeek = await db.Set<WorkOrder>().AsNoTracking()
                .Where(w => w.SiteId == f.SiteId && w.ScheduledStart >= from && w.ScheduledStart < to && w.Status != WorkOrderStatuses.Cancelled && w.Status != WorkOrderStatuses.Declined)
                .Select(w => w.Id).ToListAsync(ct);
            foreach (var wo in inWeek)
            {
                count += await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO app.schedule_freeze_item (org_id, id, freeze_id, work_order_id, in_snapshot, created_by, updated_by)
                    VALUES ({f.OrgId}, {Ids.New()}, {f.Id}, {wo}, true, {Me}, {Me})
                    ON CONFLICT ON CONSTRAINT uq_schedule_freeze_item_order DO NOTHING
                    """, ct);
            }
        }
        else
        {
            count = await db.Set<ScheduleFreezeItem>().AsNoTracking().CountAsync(i => i.FreezeId == f.Id && i.InSnapshot, ct);
        }

        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleFreezeFrozen, PlanningEntityTypes.ScheduleFreeze, f.Id, new { state = PV.FreezeOpen },
            new
            {
                site_id = f.SiteId, week_start = f.WeekStart, freeze_at = f.FreezeAt, site_tz_id = f.SiteTzId, snapshot_count = count, frozen_by_kind = f.FrozenByKind,
                snapshot_reused = !firstFreeze,
            }, null, f.SiteId), ct);
        log.LogInformation("Schedule freeze {FreezeId} frozen ({Kind}, {Count} orders in the snapshot)", f.Id, f.FrozenByKind, count);
    }

    /// <summary>
    /// The freeze moment of the week (spec 5, 6.1; DST-correct in the site zone): the rule weekday before the week's first day at the rule's local
    /// time, freeze_lead_weeks ahead (a lead of one freezes the NEXT week; each further week of lead is one week earlier).
    /// </summary>
    internal static DateTimeOffset FreezeMoment(DateOnly weekStart, SiteFreezeRule rule, string zone)
    {
        var back = ((int)Weekday(rule.WeekStartDay) - (int)Weekday(rule.FreezeWeekday) + 7) % 7;
        if (back == 0) back = 7;
        int lead = rule.LeadWeeks;
        var ahead = Math.Max(lead, 1) - 1;
        return SiteDateMath.ResolveLocalTime(weekStart.AddDays(-back - 7 * ahead), rule.FreezeLocalTime, zone);
    }

    private Task<SiteFreezeRule?> RuleOfSiteAsync(Guid site, CancellationToken ct) =>
        db.Set<SiteFreezeRule>().AsNoTracking().SingleOrDefaultAsync(r => r.SiteId == site, ct);

    // ================================================================================================ break-ins (FZ3, SC4, K105, K106)

    /// <summary>The Frozen week of the site containing the local date (null when not frozen) and the week's first date when the site has a rule.</summary>
    private async Task<(ScheduleFreeze? Frozen, DateOnly? Week)> FrozenWeekOfAsync(Guid site, DateOnly localDay, string zone, CancellationToken ct)
    {
        var rule = await RuleOfSiteAsync(site, ct);
        if (rule is null) return (null, null);
        var week = SiteDateMath.StartOfWeek(localDay, Weekday(rule.WeekStartDay));
        var f = await db.Set<ScheduleFreeze>().AsNoTracking().SingleOrDefaultAsync(x => x.SiteId == site && x.WeekStart == week && x.State == PV.FreezeFrozen, ct);
        return (f, week);
    }

    /// <summary>Not a break-in: an order of the week's snapshot (moved within the week, or out and back), or a PM the sweep generated into the Frozen week.</summary>
    private async Task<bool> ExemptAsync(ScheduleFreeze f, WorkOrder w, CancellationToken ct)
    {
        if (await db.Set<ScheduleFreezeItem>().AsNoTracking().AnyAsync(i => i.FreezeId == f.Id && i.WorkOrderId == w.Id && i.InSnapshot, ct)) return true;
        if (!w.Generated || w.PmCycleId is not { } cycleId) return false;
        var cycle = await db.Set<PmCycle>().AsNoTracking().Where(c => c.Id == cycleId).Select(c => new { c.FrozenFlag, c.DueLocalDate }).SingleOrDefaultAsync(ct);
        return cycle is { FrozenFlag: true } && cycle.DueLocalDate >= f.WeekStart && cycle.DueLocalDate < f.WeekStart.AddDays(7);
    }

    /// <summary>
    /// FZ3: an order not in the snapshot added to a Frozen week: the break-in marker (schedule_freeze_item, in_snapshot false; the unique key makes
    /// it once per order per week), work_order.broke_into_schedule = true, the PM cycle's break_in_flag, scheduling.schedulefreeze.breakin with the
    /// reactive flag (work_order.planned_work false) and schedule_break_in to the site's supervisors (holders of scheduling.freeze) once.
    /// </summary>
    private async Task<bool> BreakInAsync(ScheduleFreeze f, Guid workOrderId, Guid? changeId, string? reasonCode, string? reasonText, CancellationToken ct)
    {
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.schedule_freeze_item (org_id, id, freeze_id, work_order_id, in_snapshot, schedule_change_id, created_by, updated_by)
            VALUES ({f.OrgId}, {Ids.New()}, {f.Id}, {workOrderId}, false, {changeId}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_schedule_freeze_item_order DO NOTHING
            """, ct);
        if (inserted == 0) return false;
        await orders.MarkBrokeInAsync(workOrderId, ct);
        var w = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == workOrderId).Select(x => new { x.Id, x.Number, x.Title, x.PlannedWork, x.PmCycleId, x.SiteId })
            .SingleAsync(ct);
        if (w.PmCycleId is { } cycleId)
        {
            var cycle = await db.Set<PmCycle>().SingleOrDefaultAsync(c => c.Id == cycleId, ct);
            if (cycle is { Outcome: PmCycleOutcomes.Open, BreakInFlag: false })
            {
                cycle.BreakInFlag = true;
                await db.SaveChangesAsync(ct);
            }
        }

        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ScheduleFreezeBreakIn, PlanningEntityTypes.ScheduleFreeze, f.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, week_start = f.WeekStart, site_id = f.SiteId, reason_code = reasonCode, reason_text = reasonText, reactive = !w.PlannedWork,
                schedule_change_id = changeId,
            }, reasonText ?? reasonCode, f.SiteId), ct);
        var supervisors = await ScheduleHoldersAsync(Actions.Freeze, f.SiteId, ct);
        if (supervisors.Count > 0)
        {
            var data = new Dictionary<string, string> { ["number"] = w.Number, ["title"] = w.Title, ["week"] = Day(f.WeekStart), ["zone"] = f.SiteTzId };
            await notifier.NotifyAsync(new NotifyRequest(PlanningNotices.BreakIn, supervisors, data, WorkOrderRecord, w.Id, $"{PlanningNotices.BreakIn}:{f.Id:N}:{w.Id:N}"), ct);
        }

        log.LogInformation("Work order {WorkOrderId} broke into frozen week {FreezeId}", w.Id, f.Id);
        return true;
    }

    /// <summary>
    /// PLN-14 AC3 / PLN-10 AC4 (K106): a PM order generated with a due date inside a Frozen week of its site. Generated by the sweep (system):
    /// planned, frozen flag true, never a break-in and no notice. Generated now by a person: a break-in (cycle break_in_flag, the order's flag,
    /// the breakin event, the supervisors' notice).
    /// </summary>
    internal async Task OnGeneratedAsync(Guid siteId, string zone, Guid cycleId, Guid workOrderId, DateOnly due, bool byPerson, CancellationToken ct)
    {
        var (f, _) = await FrozenWeekOfAsync(siteId, due, zone, ct);
        if (f is null) return;
        var cycle = await db.Set<PmCycle>().SingleOrDefaultAsync(c => c.Id == cycleId, ct);
        if (cycle is null || cycle.Outcome != PmCycleOutcomes.Open) return;
        if (!byPerson)
        {
            cycle.PlannedFlag = true;
            cycle.FrozenFlag = true;
            cycle.BreakInFlag = false;
            await db.SaveChangesAsync(ct);
            return;
        }

        await BreakInAsync(f, workOrderId, null, null, null, ct);
    }
}

/// <summary>
/// The schedule freeze point (spec 6.1, 12; K105): the first real implementation of the Run 3 seam. The week's freeze moment from its
/// schedule_freeze row, else computed from the site's enabled freeze rule; no rule configured = null ("unknown", not false).
/// </summary>
public sealed class ScheduleFreezePoint(AppDbContext db) : IScheduleFreezePoint
{
    public async Task<DateTimeOffset?> FreezePointAsync(Guid siteId, DateOnly week, CancellationToken ct = default)
    {
        var rule = await db.Set<SiteFreezeRule>().AsNoTracking().SingleOrDefaultAsync(r => r.SiteId == siteId, ct);
        if (rule is null) return null;
        var first = SiteDateMath.StartOfWeek(week, Enum.Parse<DayOfWeek>(rule.WeekStartDay, ignoreCase: true));
        var row = await db.Set<ScheduleFreeze>().AsNoTracking().Where(f => f.SiteId == siteId && f.WeekStart == first).Select(f => (DateTimeOffset?)f.FreezeAt).SingleOrDefaultAsync(ct);
        if (row is not null) return row;
        if (!rule.Enabled) return null;
        var zone = await PmShared.ZoneAsync(db, siteId, ct);
        return PlanningService.FreezeMoment(first, rule, zone);
    }
}
