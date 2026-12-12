using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>Look-ahead (computed, never stored), cycle facts (read-only, PLN-14), KPI definitions (versioned, D19) and the worker status (7.2 item 5).</summary>
public sealed partial class PmGenerator
{
    private static readonly int[] Horizons = [30, 60, 90];
    private const int FactsMax = 5000;
    private const int CountMax = 40;
    private const int NoDays = 0;

    // ------------------------------------------------------------------------------------------------ look-ahead (PMS-10 AC6, spec 7.3)

    public async Task<IReadOnlyList<PmLookaheadItem>> LookaheadAsync(int days, CancellationToken ct = default)
    {
        if (!Horizons.Contains(days)) throw new ValidationException("days", "Choose 30, 60 or 90 days.");
        var sites = await SitesAsync(Actions.View, ct);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Active).ToDictionaryAsync(p => p.Id, ct);
        var ids = pms.Keys.ToList();
        var instances = (await db.Set<PmInstance>().AsNoTracking()
                .Where(i => ids.Contains(i.PmScheduleId) && i.State != PmInstanceStates.Retired && i.State != PmInstanceStates.Suspended).ToListAsync(ct))
            .Where(i => InScope(sites, i.SiteId)).ToList();
        var instanceIds = instances.Select(i => i.Id).ToList();
        var keys = (await db.Set<PmCycle>().AsNoTracking().Where(c => instanceIds.Contains(c.InstanceId)).Select(c => new { c.InstanceId, c.CycleKey }).ToListAsync(ct))
            .Select(c => (c.InstanceId, c.CycleKey)).ToHashSet();
        var assetIds = instances.Select(i => i.AssetId).Distinct().ToList();
        var labels = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var rulesOf = new Dictionary<Guid, PmRuleSet>();
        var result = new List<PmLookaheadItem>();
        foreach (var i in instances)
        {
            var p = pms[i.PmScheduleId];
            if (!rulesOf.TryGetValue(p.Id, out var rule)) rulesOf[p.Id] = rule = await PmShared.RuleOfAsync(db, p, ct);
            if (rule.Rule.Triggers.Count == 0 || i.EffectiveDueLocalDate is not { } first) continue;
            var horizon = SiteDateMath.Today(clock, i.SiteTzId).AddDays(days);
            var due = first;
            DateOnly? latest = i.HardMaxDueLocalDate;
            var state = new PmAnchorState(i.ActivatedLocalDate, i.LastDueLocalDate, i.LastCompletionLocalDate);
            for (var n = 0; n < WalkLimit && due <= horizon; n++)
            {
                if (p.ActiveTo is { } to && due > to) break;
                result.Add(new PmLookaheadItem(p.Id, p.Number, p.Name, i.Id, i.AssetId, labels.GetValueOrDefault(i.AssetId), i.SiteId, i.SiteTzId, due, p.Regulated ? latest : null,
                    PmTriggerKinds.Calendar, p.Regulated, false, keys.Contains((i.Id, PmShared.Key(due)))));
                // forecast: the next cycle as if this one were completed on its due date
                state = state with { LastDue = due, LastCompletion = due };
                var next = PmCalendar.Next(rule.Rule, state);
                if (next.EffectiveDue <= due) break;
                due = next.EffectiveDue;
                latest = next.LatestAllowed;
            }
        }

        // K78 (spec 7.10, PMS-17): the next meter cycle of each meter trigger appears as a Forecast row on its forecast date (rolling usage rate, K58)
        // when that date falls inside the horizon; never a due date, never generated from here.
        var lookaheadInstances = instances.Select(i => i.Id).ToHashSet();
        var meterPms = await db.Set<PmTrigger>().AsNoTracking()
            .Where(t => ids.Contains(t.PmScheduleId) && t.Kind == PmTriggerKinds.Meter && t.Active).Select(t => t.PmScheduleId).Distinct().ToListAsync(ct);
        foreach (var pmId in meterPms)
        {
            var p = pms[pmId];
            foreach (var f in await MeterForecastAsync(pmId, ct))
            {
                if (!lookaheadInstances.Contains(f.InstanceId) || f.ForecastDate is not { } date) continue;
                if (date > SiteDateMath.Today(clock, f.SiteTzId).AddDays(days)) continue;
                var i = instances.First(x => x.Id == f.InstanceId);
                result.Add(new PmLookaheadItem(p.Id, p.Number, p.Name, i.Id, i.AssetId, labels.GetValueOrDefault(i.AssetId), i.SiteId, i.SiteTzId, date, null,
                    PmTriggerKinds.Meter, p.Regulated, true, false));
            }
        }

        return [.. result.OrderBy(x => x.Due).ThenBy(x => x.PmNumber)];
    }

    // ------------------------------------------------------------------------------------------------ cycle facts (PLN-14, PMS-11; read-only)

    public async Task<IReadOnlyList<PmCycleFact>> FactsAsync(Guid? pmScheduleId, DateOnly? from, DateOnly? to, string? outcome, CancellationToken ct = default)
    {
        var sites = await SitesAsync(Actions.View, ct);
        var q = from c in db.Set<PmCycle>().AsNoTracking()
                join i in db.Set<PmInstance>().AsNoTracking() on c.InstanceId equals i.Id
                join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                select new { c, i.AssetId, i.SiteId, p.Number, p.Name };
        if (pmScheduleId is { } pm) q = q.Where(x => x.c.PmScheduleId == pm);
        if (from is { } f) q = q.Where(x => x.c.DueLocalDate >= f);
        if (to is { } t) q = q.Where(x => x.c.DueLocalDate <= t);
        if (!string.IsNullOrWhiteSpace(outcome)) q = q.Where(x => x.c.Outcome == outcome);
        var rows = (await q.OrderBy(x => x.c.DueLocalDate).ThenBy(x => x.c.Id).Take(FactsMax).ToListAsync(ct)).Where(x => InScope(sites, x.SiteId)).ToList();
        var orderIds = rows.Where(x => x.c.WorkOrderId != null).Select(x => x.c.WorkOrderId!.Value).Distinct().ToList();
        var orderRows = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).Select(w => new { w.Id, w.Number, w.Status }).ToListAsync(ct);
        var numbers = orderRows.ToDictionary(w => w.Id, w => w.Number);
        var openOrders = orderRows.Where(w => !PmShared.SealedOrderStatuses.Contains(w.Status) && w.Status != "completed").Select(w => w.Id).ToHashSet();
        var followUps = (await db.Set<WorkOrder>().AsNoTracking()
                .Where(w => w.ParentWorkOrderId != null && orderIds.Contains(w.ParentWorkOrderId.Value) && w.Source == WorkOrderSources.FollowUp)
                .OrderBy(w => w.CreatedAt).Select(w => new { Parent = w.ParentWorkOrderId!.Value, w.Id }).ToListAsync(ct))
            .GroupBy(x => x.Parent).ToDictionary(g => g.Key, g => g.First().Id);
        var assetIds = rows.Select(x => x.AssetId).Distinct().ToList();
        var labels = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var requesters = rows.Where(x => x.c.SkipRequestedBy != null).Select(x => x.c.SkipRequestedBy!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => requesters.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        // R6a (K106, spec 7.11): reschedules of the order are the moved schedule_change rows of an already scheduled order (the first scheduling and
        // unschedules are not reschedules); the last reason is the newest reschedule's code (or its text)
        var moves = (await db.Set<ScheduleChange>().AsNoTracking()
                .Where(m => orderIds.Contains(m.WorkOrderId) && m.Outcome == Run4PlanningValues.OutcomeMoved && !m.Unschedule && m.FromStart != null && m.ToStart != null)
                .Select(m => new { m.WorkOrderId, m.CreatedAt, m.Id, m.ReasonCode, m.ReasonText }).ToListAsync(ct))
            .GroupBy(m => m.WorkOrderId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToList());
        return [.. rows.Select(x =>
        {
            var c = x.c;
            var onTime = c.Outcome == PmCycleOutcomes.Completed && c.CompletedLocalDate is { } done && done <= c.DueLocalDate.AddDays(c.GraceDaysApplied ?? default);
            return new PmCycleFact(c.Id, c.PmScheduleId, x.Number, x.Name, c.InstanceId, x.AssetId, labels.GetValueOrDefault(x.AssetId), x.SiteId, c.SiteTzId, c.CycleKey,
                c.TriggerKind, c.DueLocalDate, c.HardMaxLocalDate, c.GeneratedAt, c.GeneratedLocalDate, c.WorkOrderId,
                c.WorkOrderId is { } wo ? numbers.GetValueOrDefault(wo) : null, c.CompletedLocalDate, c.Outcome, c.Regulated, onTime, c.LateDays, c.GraceDaysApplied,
                c.FindingLevel, c.KpiDefinitionVersion, c.PlannedFlag, c.BreakInFlag, c.Source, c.SkipState, c.OriginalDueLocalDate, c.ExclusionMoved, c.FallsOnClosedDay,
                c.FindingNote, c.WorkOrderId is { } w2 && followUps.TryGetValue(w2, out var fu) ? fu : null, c.SkipRequestedBy,
                c.SkipRequestedBy is { } sr ? names.GetValueOrDefault(sr) : null,
                c.ConsolidatedIntoCycleId, c.Outcome == PmCycleOutcomes.Consolidated && c.WorkOrderId is { } w3 && openOrders.Contains(w3), c.ReopenCount,
                c.CorrectedCompletedLocalDate, c.CancelCause, c.HardMaxBreachedAt, c.FrozenFlag,
                c.WorkOrderId is { } w4 && moves.TryGetValue(w4, out var m4) ? m4.Count : default,
                c.WorkOrderId is { } w5 && moves.TryGetValue(w5, out var m5) ? m5[^1].ReasonCode ?? m5[^1].ReasonText : null);
        })];
    }

    // ------------------------------------------------------------------------------------------------ KPI definitions (D19; a change is a new version)

    public async Task<IReadOnlyList<PmKpiDefinition>> KpiDefinitionsAsync(CancellationToken ct = default) =>
        [.. (await PmKpi.EnsureAsync(db, rules, Me, ct)).OrderBy(k => k.Version).Select(PmKpi.View)];

    public async Task<PmKpiDefinition> SaveKpiDefinitionAsync(SavePmKpiDefinition request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).Has(Areas.Scheduling, Actions.Administer))
        {
            throw new ForbiddenException("Changing the KPI definition needs scheduling.administer.");
        }

        var e = new Dictionary<string, string[]>();
        if (request.GraceDaysRegulated is not { } graceRegulated || graceRegulated < NoDays || graceRegulated > CountMax) e["graceDaysRegulated"] = [$"Grace days are 0 to {CountMax}."];
        if (request.GraceDaysNonRegulated is not { } gracePlain || gracePlain < NoDays || gracePlain > CountMax) e["graceDaysNonRegulated"] = [$"Grace days are 0 to {CountMax}."];
        string[] counts = [PmKpi.Excluded, PmKpi.NotCompleted, PmKpi.CompletedIfSurvivorOnTime];
        if (!counts.Contains(request.CountCancelled)) e["countCancelled"] = ["Choose how cancelled cycles count."];
        if (!counts.Contains(request.CountSkipped)) e["countSkipped"] = ["Choose how skipped cycles count."];
        if (!counts.Contains(request.CountSuspended)) e["countSuspended"] = ["Choose how suspended cycles count."];
        if (!counts.Contains(request.CountConsolidated)) e["countConsolidated"] = ["Choose how consolidated cycles count."];
        if (request.EffectiveFrom is null) e["effectiveFrom"] = ["Enter the date the definition applies from."];
        // G4-A7: a new definition never re-scores the past (cycles snapshot the version in force on their completion date)
        else if (request.EffectiveFrom.Value < await BusinessDate.DateOfAsync(db, clock.UtcNow, ct)) e["effectiveFrom"] = ["The definition can apply from today or a later date, not a past date."];
        var reason = Clean(request.Reason);
        if (reason is { Length: > ReasonMax }) e["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (e.Count > 0) throw new ValidationException(e);
        var versions = await PmKpi.EnsureAsync(db, rules, Me, ct);
        var row = new PmKpiDefinitionVersion
        {
            Id = Ids.New(), Version = versions.Max(v => v.Version) + 1, GraceDaysRegulated = request.GraceDaysRegulated!.Value, GraceDaysNonregulated = request.GraceDaysNonRegulated!.Value,
            CountCancelled = request.CountCancelled!, CountSkipped = request.CountSkipped!, CountSuspended = request.CountSuspended!, CountConsolidated = request.CountConsolidated!,
            EffectiveFrom = request.EffectiveFrom!.Value, Reason = reason,
            FormulaText = PmKpi.FormulaText(request.GraceDaysRegulated!.Value, request.GraceDaysNonRegulated!.Value, request.CountCancelled!, request.CountSkipped!,
                request.CountSuspended!, request.CountConsolidated!), // G4-A7: built from the saved values
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "Someone saved a KPI definition at the same moment. Reload and try again.");
        }

        // spec 8: a KPI definition change is a new versioned rule row with the rule-data audit (no scheduling name is invented)
        await audit.WriteAsync(new AuditEntry("rule_set.approved", "pm_kpi_definition", row.Id, new { version = row.Version - 1 },
            new
            {
                version = row.Version, grace_days_regulated = row.GraceDaysRegulated, grace_days_nonregulated = row.GraceDaysNonregulated, count_cancelled = row.CountCancelled,
                count_skipped = row.CountSkipped, count_suspended = row.CountSuspended, count_consolidated = row.CountConsolidated, effective_from = row.EffectiveFrom,
            }, reason), ct);
        return PmKpi.View(row);
    }

    // ------------------------------------------------------------------------------------------------ worker status (CG-42)

    public async Task<PmWorkerStatus> WorkerStatusAsync(CancellationToken ct = default)
    {
        var r = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var last = await db.Set<PmWorkerHeartbeat>().AsNoTracking().Select(h => (DateTimeOffset?)h.LastSweepAt).FirstOrDefaultAsync(ct);
        var stale = last is not { } l || clock.UtcNow - l > TimeSpan.FromMinutes(r.StaleMinutes);
        var zones = await db.Set<Site>().AsNoTracking().Select(x => new { x.Id, x.TimeZone }).ToListAsync(ct);
        var unresolvable = zones.Where(z => !SiteDateMath.IsKnownZone(z.TimeZone)).Select(z => z.Id).OrderBy(id => id).ToList(); // G4-A6
        return new PmWorkerStatus(last, stale, r.StaleMinutes, unresolvable);
    }
}
