using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// The PM generation engine (Run 4 R3; PMS-10, 11, 12, 07, 08, 09, 14, 15; PLN-08 AC2-AC4, PLN-14; Functional Spec PM v1 6.2, 6.3, 7.2-7.5,
/// 7.8, 7.13; Addendum D2, D3, D10, D11, D19). One sweep per organization (the caller's tenant transaction, the system actor):
/// pg_try_advisory_xact_lock on the organization (a second worker skips), the heartbeat, class/location membership and asset events, then
/// per instance in its own SAVEPOINT: the site-local today, the dues whose lead window opened (walking past cycles that exist), missed
/// cycles after downtime (one order for the latest, earlier ones recorded missed; a regulated PM generates the oldest at once, overdue),
/// the open-order policy (create_new up to max_open_per_instance then suppressed; consolidate for non-regulated; a several-trigger PM makes
/// nothing while an order is open), nested child PMs absorbed into the parent's order, calendar exclusions (non-regulated roll per
/// exclusion_roll; regulated only earlier, never past the hard maximum), then INSERT pm_cycle ... ON CONFLICT ON CONSTRAINT
/// uq_pm_cycle_instance_key DO NOTHING and, when inserted, the order through <see cref="IWorkOrderGenerator"/> with id = cycle id. Every
/// number comes from rule data (<see cref="PmEngineRules"/>).
/// </summary>
public sealed partial class PmGenerator(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, IClock clock, IWorkOrderGenerator orders,
    IPmOrderPort port, IPmScheduleService schedules, IPmPartsEvents parts, INumberingService numbering, ISiteCalendarReader calendars, PlanningService planning,
    ILogger<PmGenerator> log, Wrenchwell.Modules.Inventory.Contracts.IPartsAvailability partsAvailability)
    : IPmGenerator, IPmPlanning
{
    private const string Savepoint = "ww_pm_generate";
    private const int WalkLimit = 400;
    private const string WorkerName = "wrenchwell-worker";

    private Guid Me => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    /// <summary>Review fix cluster E (fixitems_r4 6): InspectionShared.TieredAsync memoized per template for this (scoped) generator, one read per template a sweep.</summary>
    private readonly Dictionary<Guid, bool> tieredTemplates = [];

    private async Task<bool> TieredAsync(Guid? checklistTemplateId, CancellationToken ct)
    {
        if (checklistTemplateId is not { } id) return false;
        if (tieredTemplates.TryGetValue(id, out var known)) return known;
        var tiered = await InspectionShared.TieredAsync(db, id, ct);
        tieredTemplates[id] = tiered;
        return tiered;
    }

    private sealed class Counters
    {
        public int Seen, Generated, Missed, Suppressed, Consolidated, Failed, Created, Suspended;
        public bool CapReached;
    }

    /// <summary>A due whose lead window opened and that has no cycle yet; <see cref="Prev"/> is the due before it (for fired_by).</summary>
    private sealed record Candidate(DateOnly Due, DateOnly? Prev);

    // ================================================================================================ the sweep (spec 7.2)

    public async Task<PmSweepResult> SweepAsync(bool force, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var r = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var now = clock.UtcNow;
        if (!force)
        {
            var last = await db.Set<PmWorkerHeartbeat>().AsNoTracking().Select(h => (DateTimeOffset?)h.LastSweepAt).FirstOrDefaultAsync(ct);
            if (last is { } l && now - l < TimeSpan.FromMinutes(r.SweepMinutes)) return Skipped();
        }

        var orgText = org.ToString();
        var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended('ww.pm.generate.' || {orgText}, 0)) AS \"Value\"").SingleAsync(ct);
        if (!locked)
        {
            log.LogInformation("PM sweep skipped for organization {OrgId}: another worker holds it", org);
            return Skipped();
        }

        var c = new Counters();
        // G4-A2: a manual suspension whose end date (org-local, the date SuspendAsync validated against) was reached resumes through the resume path first
        var orgToday = await BusinessDate.DateOfAsync(db, now, ct);
        var elapsed = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Suspended && p.SuspendUntil != null && p.SuspendUntil <= orgToday)
            .Select(p => p.Id).ToListAsync(ct);
        foreach (var id in elapsed)
        {
            await InSavepointAsync(() => schedules.ResumeElapsedSuspensionAsync(id, orgToday, ct), $"resume of PM {id}", c, ct);
        }

        var active = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Active).ToListAsync(ct);
        foreach (var p in active)
        {
            await InSavepointAsync(() => MembershipAsync(p, c, ct), $"membership of PM {p.Id}", c, ct);
        }

        var byId = active.ToDictionary(p => p.Id);
        var instanceRows = await db.Set<PmInstance>().AsNoTracking()
            .Where(i => i.State != PmInstanceStates.Retired && byId.Keys.Contains(i.PmScheduleId)).Select(i => new { i.Id, i.PmScheduleId }).ToListAsync(ct);
        // parents (and plain PMs) first, so a nested child due the same day is absorbed into its parent's order (PMS-08)
        var ordered = instanceRows.OrderBy(i => byId[i.PmScheduleId].ParentPmScheduleId is null ? 0 : 1).ThenBy(i => i.Id).ToList();
        foreach (var row in ordered)
        {
            if (c.Generated >= r.GenerationCap)
            {
                c.CapReached = true;
                break;
            }

            var p = byId[row.PmScheduleId];
            await InSavepointAsync(() => ProcessAsync(p, row.Id, r, c, active, ct), $"instance {row.Id}", c, ct);
        }

        // R4 (K57, K59): meter and event triggers, inside the same sweep (the cursors advance in this transaction, after the savepoints)
        await MetersAsync(active, r, c, ct);
        await EventsAsync(active, r, c, ct);
        // R5 (K79 IS9, K81): certificate expiry flags and missed pre-use days, inside the same sweep
        await InspectionSweepAsync(active, c, ct); // G4-A6: a savepoint per item inside

        var result = new PmSweepResult(true, c.Seen, c.Generated, c.Missed, c.Suppressed, c.Consolidated, c.Failed, c.Created, c.Suspended, c.CapReached);
        var json = JsonSerializer.Serialize(new
        {
            seen = result.InstancesSeen, generated = result.Generated, missed = result.Missed, suppressed = result.Suppressed, consolidated = result.Consolidated,
            failed = result.Failed, instances_created = result.InstancesCreated, instances_suspended = result.InstancesSuspended, cap_reached = result.CapReached, forced = force,
        });
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_worker_heartbeat (org_id, id, last_sweep_at, last_sweep_result, worker_instance, created_by, updated_by)
            VALUES ({org}, {Ids.New()}, {clock.UtcNow}, {json}::jsonb, {WorkerName}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_pm_worker_heartbeat_org DO UPDATE
            SET last_sweep_at = EXCLUDED.last_sweep_at, last_sweep_result = EXCLUDED.last_sweep_result, worker_instance = EXCLUDED.worker_instance,
                updated_by = EXCLUDED.updated_by, row_version = app.pm_worker_heartbeat.row_version + 1
            """, ct);
        log.LogInformation("PM sweep for organization {OrgId}: {Seen} instances, {Generated} generated, {Missed} missed, {Suppressed} suppressed, {Consolidated} consolidated, {Failed} failed",
            org, c.Seen, c.Generated, c.Missed, c.Suppressed, c.Consolidated, c.Failed);
        return result;
    }

    private static PmSweepResult Skipped() => new(false, 0, 0, 0, 0, 0, 0, 0, 0, false);

    /// <summary>Spec 7.2 item 6: one failure rolls back to its savepoint, is logged with ids only and retried at the next sweep.</summary>
    private async Task InSavepointAsync(Func<Task> work, string what, Counters c, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            await work();
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            c.Failed++;
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            log.LogWarning("PM sweep step failed ({What}): {ErrorType}", what, ex.GetType().Name);
        }
    }

    // ------------------------------------------------------------------------------------------------ membership and asset events (PMS-09, PMS-14)

    private async Task MembershipAsync(PmSchedule p, Counters c, CancellationToken ct)
    {
        c.Created += await PmShared.SyncInstancesAsync(db, clock, audit, p, ct);
        var live = (await PmShared.TargetAssetsAsync(db, p.Id, ct)).ToDictionary(a => a.AssetId, a => a.SiteId);
        var instances = await db.Set<PmInstance>().Where(i => i.PmScheduleId == p.Id && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        var assetIds = instances.Select(i => i.AssetId).ToList();
        var status = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Status, ct);
        var autoSuspended = new List<Guid>();
        var moved = new List<(Guid Instance, DateOnly? Due)>();
        foreach (var i in instances)
        {
            var before = PmProgress.Of(i);
            string? cause = null;
            if (!live.TryGetValue(i.AssetId, out var site))
            {
                // PMS-09 AC4 / E16: the asset left the targets (retired, disposed or out of the class): its instance stops, history kept
                i.State = PmInstanceStates.Retired;
                cause = PmSuspendCauses.AssetRetired;
            }
            else
            {
                if (site != i.SiteId)
                {
                    // PMS-14 AC6 / E15: the schedule follows the asset; future dates are computed in the new site's zone
                    i.SiteId = site;
                    i.SiteTzId = await PmShared.ZoneAsync(db, site, ct);
                    cause = PmSuspendCauses.AssetTransferred;
                    moved.Add((i.Id, i.NextDueLocalDate));
                }

                var outOfService = status.GetValueOrDefault(i.AssetId) == "out_of_service";
                // Run 9 R1b (PEN-12, AM-02): a non-regulated PM that opted in to keep running is not suspended by an asset out of service
                if (outOfService && !p.Regulated && !p.KeepRunningWhenOutOfService && i.State != PmInstanceStates.Suspended)
                {
                    // PMS-14 AC2 / PD1: only NON-regulated instances follow an asset out of service; regulated ones keep running
                    i.State = PmInstanceStates.Suspended;
                    i.SuspendedAt = clock.UtcNow;
                    cause = PmSuspendCauses.AssetOutOfService;
                    c.Suspended++;
                    autoSuspended.Add(i.Id);
                }
                else if ((!outOfService || p.KeepRunningWhenOutOfService) && i.State == PmInstanceStates.Suspended)
                {
                    // PEN-12-AC4: an instance suspended by the asset resumes re-based once the PM is set to keep running (the asset still out)
                    i.State = PmInstanceStates.Waiting;
                    i.SuspendedAt = null;
                    cause = outOfService ? "keep_running" : "asset_returned";
                }
            }

            if (cause is null) continue;
            i.RebasedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id, new { state = before.State },
                new { pm_schedule_id = p.Id, asset_id = i.AssetId, state = i.State, site_id = i.SiteId, site_tz_id = i.SiteTzId, cause }, null, SiteId: i.SiteId), ct);
        }

        // K51: the parts port hears the automatic suspension (asset out of service) and the zone change of a transferred asset
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (autoSuspended.Count > 0) await parts.PmSuspendedAsync(new PmInstancesChanged(org, p.Id, autoSuspended, "asset_status"), ct);
        foreach (var (instance, due) in moved) await parts.PmRescheduledAsync(new PmRescheduled(org, p.Id, instance, due, due, "zone_change"), ct);
    }

    // ------------------------------------------------------------------------------------------------ one instance

    private async Task ProcessAsync(PmSchedule p, Guid instanceId, PmEngineRules r, Counters c, IReadOnlyList<PmSchedule> active, CancellationToken ct)
    {
        var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == instanceId, ct);
        if (i.State is PmInstanceStates.Retired) return;
        if (i.State is PmInstanceStates.Suspended)
        {
            await RecordHardMaxBreachesAsync(i, ct); // K76: also while suspended (an open cycle past its hard maximum is a breach)
            return;
        }

        c.Seen++;
        if (p.Kind == PmKinds.InspectionPreuse)
        {
            // R5 (K81, K88): a pre-use PM makes one "check due" cycle per working day of the site calendar, never an order
            if (await PreuseDayAsync(p, i, r, ct) is not null) c.Generated++;
            return;
        }

        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var rule = await PmShared.RuleOfAsync(db, p, ct);
        var cycles = await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id).ToListAsync(ct);
        var candidates = Walk(p, rule, i, cycles.Select(x => x.CycleKey).ToHashSet(StringComparer.Ordinal), today, window: true);
        var open = cycles.Where(x => x.Outcome == PmCycleOutcomes.Open && x.WorkOrderId != null).OrderBy(x => x.DueLocalDate).ToList();
        if (candidates.Count > 0 && !(rule.TriggerIds.Count > 1 && open.Count > 0))
        {
            // D10: after downtime ONE order for the latest overdue cycle, the earlier ones recorded missed (never silently skipped);
            // a regulated PM generates its oldest cycle at once (flagged overdue), never missed
            var past = candidates.Where(x => x.Due <= today).ToList();
            var missed = !p.Regulated && past.Count > 1 ? past[..^1] : [];
            var target = missed.Count > 0 ? past[^1] : candidates[0];
            foreach (var m in missed) await RecordMissedAsync(p, i, m, today, ct);
            if (missed.Count > 0)
            {
                c.Missed += missed.Count;
                var before = PmProgress.Of(i);
                i.LastDueLocalDate = missed[^1].Due;
                i.NextDueLocalDate = target.Due;
                i.EffectiveDueLocalDate = i.HardMaxDueLocalDate is { } hm && hm < target.Due ? hm : target.Due;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceMissed, SchedulingEntityTypes.PmInstance, i.Id,
                    new { next_due = before.NextDue, last_due = before.LastDue },
                    new { pm_schedule_id = p.Id, missed = missed.Select(m => m.Due).ToArray(), next_due = i.NextDueLocalDate, last_due = i.LastDueLocalDate }, null, SiteId: i.SiteId), ct);
            }

            if (!p.Regulated && p.OpenOrderPolicy == PmOpenOrderPolicies.Consolidate && open.Count > 0)
            {
                await ConsolidateAsync(p, i, rule, target, open[^1], today, ct);
                c.Consolidated++;
            }
            else if (!p.Regulated && open.Count >= r.MaxOpen)
            {
                await SuppressAsync(p, i, rule, target, open.Count, today, ct);
                c.Suppressed++;
            }
            else if (await GenerateCycleAsync(p, i, rule, target, PmSources.Sweep, today, active, ct) is not null)
            {
                c.Generated++;
            }
        }

        await RecordHardMaxBreachesAsync(i, ct); // K76, after generation: a cycle generated already past its hard maximum is recorded at once
        i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
        i.State = PmProgress.StateOf(i, p, today, r.GraceFor(p.Regulated), i.OpenOrderCount);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// PMS-03 AC4 (K76, M050): every open cycle of the instance whose hard maximum is before the site-local today records the
    /// breach once (hard_max_breached_at = now; the M050 trigger keeps it set-once). The cycle stays open, the PM stays active, the
    /// order is untouched and the escalation continues (K49). Runs in the instance savepoint.
    /// </summary>
    private async Task RecordHardMaxBreachesAsync(PmInstance i, CancellationToken ct)
    {
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var breached = await db.Set<PmCycle>()
            .Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Open && x.HardMaxBreachedAt == null && x.HardMaxLocalDate != null && x.HardMaxLocalDate < today)
            .ToListAsync(ct);
        if (breached.Count == 0) return;
        var now = clock.UtcNow;
        foreach (var cycle in breached) cycle.HardMaxBreachedAt = now;

        await db.SaveChangesAsync(ct);
        log.LogWarning("PM instance {InstanceId}: {Count} open cycle(s) past the hard maximum recorded as breached", i.Id, breached.Count);
    }

    /// <summary>
    /// The dues of the instance from its next due on, past those that already have a cycle, while the lead window has opened
    /// (<paramref name="window"/>) or up to the first without a cycle (generate now). Bounded; stops at the active-to date.
    /// </summary>
    private static List<Candidate> Walk(PmSchedule p, PmRuleSet rule, PmInstance i, IReadOnlySet<string> keys, DateOnly today, bool window)
    {
        var result = new List<Candidate>();
        if (rule.Rule.Triggers.Count == 0 && rule.Rule.HardMax is null) return result; // a meter or event PM without a hard maximum has no calendar due
        DateOnly? prev = i.LastDueLocalDate;
        var d = i.EffectiveDueLocalDate ?? i.NextDueLocalDate;
        for (var guard = 0; d is { } due && guard < WalkLimit; guard++)
        {
            if (p.ActiveTo is { } to && due > to) break;
            if (window && due.AddDays(-p.LeadTimeDays) > today) break;
            if (!keys.Contains(PmShared.Key(due)))
            {
                result.Add(new Candidate(due, prev));
                if (!window) break;
            }

            var next = PmShared.Dates(rule.Rule, new PmAnchorState(i.ActivatedLocalDate, due, i.LastCompletionLocalDate)).Effective;
            if (next is not { } n || n <= due) break; // floating without a new completion (or the hard maximum only): no further due is known
            prev = due;
            d = n;
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ outcomes without an order

    private async Task RecordMissedAsync(PmSchedule p, PmInstance i, Candidate m, DateOnly today, CancellationToken ct)
    {
        var id = Ids.New();
        if (!await InsertCycleAsync(id, p, i, m.Due, m.Due, null, false, false, PmCycleOutcomes.Missed, PmSources.CatchUp, null, [], PmTriggerKinds.Calendar, null, today, ct)) return;
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleMissed, SchedulingEntityTypes.PmCycle, id, null,
            new { pm_schedule_id = p.Id, instance_id = i.Id, cycle_key = PmShared.Key(m.Due), due = m.Due, outcome = PmCycleOutcomes.Missed }, null, SiteId: i.SiteId), ct);
    }

    private async Task SuppressAsync(PmSchedule p, PmInstance i, PmRuleSet rule, Candidate t, int openCount, DateOnly today, CancellationToken ct, CycleSpec? spec = null,
        string reason = "Open orders of this PM reached the limit per instance")
    {
        var id = Ids.New();
        var (kind, fired) = spec is null ? FiredBy(rule, i, t) : (spec.Kind, spec.Fired);
        var key = spec?.Key ?? PmShared.Key(t.Due);
        if (!await InsertCycleAsync(id, p, i, t.Due, t.Due, i.HardMaxDueLocalDate, false, false, PmCycleOutcomes.Suppressed, PmSources.Sweep, null, fired, kind, null, today, ct,
                key: key)) return;
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleSuppressed, SchedulingEntityTypes.PmCycle, id, null,
            new { pm_schedule_id = p.Id, instance_id = i.Id, cycle_key = key, due = t.Due, open_orders = openCount, outcome = PmCycleOutcomes.Suppressed, trigger_kind = kind },
            reason, SiteId: i.SiteId), ct);
    }

    private async Task ConsolidateAsync(PmSchedule p, PmInstance i, PmRuleSet rule, Candidate t, PmCycle survivor, DateOnly today, CancellationToken ct, CycleSpec? spec = null)
    {
        var id = Ids.New();
        var (kind, fired) = spec is null ? FiredBy(rule, i, t) : (spec.Kind, spec.Fired);
        var key = spec?.Key ?? PmShared.Key(t.Due);
        if (!await InsertCycleAsync(id, p, i, t.Due, t.Due, i.HardMaxDueLocalDate, false, false, PmCycleOutcomes.Consolidated, PmSources.Sweep, survivor.Id, fired, kind,
                survivor.WorkOrderId, today, ct, key: key)) return;
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleConsolidated, SchedulingEntityTypes.PmCycle, id, null,
            new
            {
                pm_schedule_id = p.Id, instance_id = i.Id, cycle_key = key, due = t.Due, consolidated_into_cycle_id = survivor.Id, work_order_id = survivor.WorkOrderId,
                policy = PmOpenOrderPolicies.Consolidate,
            }, null, SiteId: i.SiteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ generation (CY1, IN3)

    private sealed record Generated(Guid CycleId, GeneratedWorkOrder Order, DateOnly Due);

    /// <summary>R4: a meter or event cycle (K57, K59): its own key, trigger kind and firing trigger; due today; no exclusion roll and no nested children.</summary>
    private sealed record CycleSpec(string Key, string Kind, Guid[] Fired, object? Detail = null);

    /// <summary>Inserts the cycle (ON CONFLICT DO NOTHING) and, when inserted, its order; nested children due the same day ride on it. Null on a conflict.</summary>
    private async Task<Generated?> GenerateCycleAsync(PmSchedule p, PmInstance i, PmRuleSet rule, Candidate t, string source, DateOnly today, IReadOnlyList<PmSchedule>? active,
        CancellationToken ct, CycleSpec? spec = null)
    {
        var anchor = t.Due;
        var (due, original, moved, closedDay) = spec is null ? await ExclusionAsync(p, i, anchor, ct) : (anchor, null, false, false);
        var (kind, fired) = spec is null ? FiredBy(rule, i, t) : (spec.Kind, spec.Fired);
        var key = spec?.Key ?? PmShared.Key(anchor);
        var id = Ids.New();
        if (!await InsertCycleAsync(id, p, i, anchor, due, i.HardMaxDueLocalDate, moved, closedDay, PmCycleOutcomes.Open, source, null, fired, kind, null, today, ct,
                original, generated: true, key: key))
        {
            return null;
        }

        if (spec is not null) active = null; // a meter or event order carries no nested children (they follow their own calendars)

        var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(a => a.Id == i.AssetId, ct);
        var plans = new List<Guid>();
        var route = p.Kind == PmKinds.Route ? await RoutePlanAsync(p, ct) : null; // R5 (K82): the stops are the job plan of a route
        if (p.ChecklistTemplateId is { } plan && route is null) plans.Add(plan);

        // PMS-08 / D9: a non-regulated child PM nested under this one, on the same asset and due the same day, rides on this order
        var children = new List<(PmSchedule Child, PmInstance Instance, Guid CycleId, DateOnly Due)>();
        if (!p.Regulated && active is not null)
        {
            foreach (var child in active.Where(x => x.ParentPmScheduleId == p.Id && !x.Regulated))
            {
                var ci = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.PmScheduleId == child.Id && x.AssetId == i.AssetId
                    && x.State != PmInstanceStates.Retired && x.State != PmInstanceStates.Suspended, ct);
                if (ci is null) continue;
                var childRule = await PmShared.RuleOfAsync(db, child, ct);
                var childKeys = (await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == ci.Id).Select(x => x.CycleKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
                var next = Walk(child, childRule, ci, childKeys, today, window: false).FirstOrDefault();
                if (next is null || next.Due != anchor) continue;
                var childId = Ids.New();
                var (childKind, childFired) = FiredBy(childRule, ci, next);
                if (!await InsertCycleAsync(childId, child, ci, anchor, due, ci.HardMaxDueLocalDate, moved, closedDay, PmCycleOutcomes.Open, source, null, childFired, childKind, null,
                        today, ct, original, generated: true))
                {
                    continue;
                }

                if (child.ChecklistTemplateId is { } childPlan && !plans.Contains(childPlan)) plans.Add(childPlan);
                children.Add((child, ci, childId, next.Due));
            }
        }

        var title = route is null ? $"{p.Number} {p.Name} - {asset.Tag}" : $"{p.Number} {p.Name} - route of {route.StopCount} stops";
        // K60: the PM's live part lines are copied onto the generated order (only at generation, never early)
        var lines = await db.Set<PmPartLine>().AsNoTracking().Where(l => l.PmScheduleId == p.Id && l.RetiredAt == null).OrderBy(l => l.LineNo).ToListAsync(ct);
        var order = await orders.GenerateAsync(new GenerateWorkOrder(id, title, route is null ? p.Description : RouteDescription(p, route), p.WorkOrderTypeId, p.PriorityId,
            asset.LocationId, route is null ? [asset.Id] : [.. route.Stops.Select(s => s.AssetId)], due,
            p.EstimatedHours, plans, p.WorkOrderTemplateId, p.Id, id, p.AutoApprove == PmAutoApprove.Approve, p.AssigneeTeamId,
            PartLines: [.. lines.Select(l => new GeneratedPartLine(l.Id, l.ItemCode, l.Description, l.Quantity, l.Unit))], StopLines: route?.Stops), ct);
        var cycle = await db.Set<PmCycle>().SingleAsync(x => x.Id == id, ct);
        cycle.WorkOrderId = order.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleGenerated, SchedulingEntityTypes.PmCycle, id, null,
            new
            {
                pm_schedule_id = p.Id, pm_number = p.Number, instance_id = i.Id, asset_id = i.AssetId, cycle_key = key, due, original_due = original,
                exclusion_moved = moved, falls_on_closed_day = closedDay, trigger_kind = kind, fired_by = fired, regulated = p.Regulated, work_order_id = order.Id,
                work_order_number = order.Number, status = order.Status, source, site_tz_id = i.SiteTzId, generated_local_date = today, part_lines = lines.Count,
                trigger_detail = spec?.Detail,
            }, null, SiteId: i.SiteId), ct);
        if (lines.Count > 0 && !order.Replayed)
        {
            await parts.PartsPlannedAsync(new PartsPlanned(i.OrgId, p.Id, i.Id, id, order.Id, due,
                [.. lines.Select(l => new PartsPlannedLine(l.ItemCode, l.Description, l.Quantity, l.Unit))]), ct); // K51
        }

        if (moved) await parts.PmRescheduledAsync(new PmRescheduled(i.OrgId, p.Id, i.Id, anchor, due, "exclusion_roll"), ct); // K51

        // R5 IS1 (K79): a regulatory PM's cycle carries its tracker instance, created in this generation transaction (one per cycle and asset)
        // Run 12 R4 (SAF-59, SAF-60, S38): so is the cycle of a PM whose checklist template has an inspection tier (the tier inspections the
        // return-to-service gate and the initial-inspection marker read), regulatory or not
        if ((p.Regulatory || await TieredAsync(p.ChecklistTemplateId, ct)) && !await db.Set<InspectionInstance>().AnyAsync(x => x.PmCycleId == id, ct))
        {
            await InspectionShared.CreateInstanceAsync(db, audit, numbering, rules, p, i, id, due, i.HardMaxDueLocalDate, order.Id, null, ct);
        }

        foreach (var (child, ci, childId, childDue) in children)
        {
            var cc = await db.Set<PmCycle>().SingleAsync(x => x.Id == childId, ct);
            cc.WorkOrderId = order.Id;
            cc.ConsolidatedIntoCycleId = id;
            cc.Outcome = PmCycleOutcomes.Consolidated;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleConsolidated, SchedulingEntityTypes.PmCycle, childId, null,
                new
                {
                    pm_schedule_id = child.Id, parent_pm_schedule_id = p.Id, instance_id = ci.Id, cycle_key = PmShared.Key(childDue), due, consolidated_into_cycle_id = id,
                    work_order_id = order.Id, nested = true,
                }, null, SiteId: ci.SiteId), ct);
            ci.State = PmInstanceStates.Generated;
            await db.SaveChangesAsync(ct);
        }

        // R6a (K105, K106; PLN-14 AC3, PLN-10 AC4): due inside a Frozen week of the site: the sweep's order is planned with the frozen flag (never a
        // break-in); a person's Generate now is a break-in (flag, event, the supervisors' notice)
        if (!order.Replayed) await planning.OnGeneratedAsync(i.SiteId, i.SiteTzId, id, order.Id, due, source == PmSources.Manual, ct);
        return new Generated(id, order, due);
    }

    /// <summary>The triggers that fire on the due (PMS-07: fired_by lists each one due that same day); hard_max when the latest allowed date won.</summary>
    private static (string Kind, Guid[] Fired) FiredBy(PmRuleSet rule, PmInstance i, Candidate t)
    {
        var state = new PmAnchorState(i.ActivatedLocalDate, t.Prev, i.LastCompletionLocalDate);
        var fired = new List<Guid>();
        for (var k = 0; k < rule.Rule.Triggers.Count; k++)
        {
            try
            {
                if (PmCalendar.Next(new PmDueRule([rule.Rule.Triggers[k]], null, rule.Rule.SeasonMonths), state).TargetDue == t.Due) fired.Add(rule.TriggerIds[k]);
            }
            catch (PmRuleException)
            {
                // an impossible trigger never fires
            }
        }

        if (fired.Count == 0 && i.HardMaxDueLocalDate == t.Due && rule.Rule.HardMax is not null) return (PmSources.HardMaxKind, []);
        return (PmTriggerKinds.Calendar, [.. fired]);
    }

    /// <summary>
    /// PLN-08 AC2/AC3 (K37): a due on a closed day of the site calendar (exceptions affecting generation): a non-regulated PM rolls per its
    /// exclusion_roll (forward, back; none keeps the day and flags it); a regulated PM is only pulled EARLIER, never past its hard maximum.
    /// </summary>
    private async Task<(DateOnly Due, DateOnly? Original, bool Moved, bool ClosedDay)> ExclusionAsync(PmSchedule p, PmInstance i, DateOnly anchor, CancellationToken ct)
    {
        var closed = await ClosedDaysAsync(i.SiteId, ct);
        bool Closed(DateOnly d) => closed.Dates.Contains(d) || closed.Yearly.Contains((d.Month, d.Day));
        if (!Closed(anchor)) return (anchor, null, false, false);
        var roll = p.Regulated ? "back" : p.ExclusionRoll;
        if (roll == "none") return (anchor, null, false, true);
        var step = roll == "back" ? -1 : 1;
        var d = anchor;
        for (var k = 0; k < WalkLimit && Closed(d); k++) d = d.AddDays(step);
        if (Closed(d)) return (anchor, null, false, true);
        if (p.Regulated && i.HardMaxDueLocalDate is { } max && d > max) return (anchor, null, false, true);
        return (d, anchor, true, false);
    }

    private async Task<(HashSet<DateOnly> Dates, HashSet<(int, int)> Yearly)> ClosedDaysAsync(Guid siteId, CancellationToken ct)
    {
        var rows = await (from e in db.Set<BusinessCalendarException>().AsNoTracking()
                          join cal in db.Set<BusinessCalendar>().AsNoTracking() on e.CalendarId equals cal.Id
                          where cal.SiteId == siteId && e.Kind == "closed" && e.RetiredAt == null && e.SupersededById == null && e.Affects == "generation_and_capacity"
                          select new { e.ExceptionDate, e.RepeatsYearly }).ToListAsync(ct);
        return (rows.Select(x => x.ExceptionDate).ToHashSet(), rows.Where(x => x.RepeatsYearly).Select(x => (x.ExceptionDate.Month, x.ExceptionDate.Day)).ToHashSet());
    }

    /// <summary>D3: the cycle row, INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING; true when this call inserted it.</summary>
    private async Task<bool> InsertCycleAsync(Guid id, PmSchedule p, PmInstance i, DateOnly anchor, DateOnly due, DateOnly? hardMax, bool moved, bool closedDay, string outcome,
        string source, Guid? consolidatedInto, Guid[] fired, string kind, Guid? workOrderId, DateOnly today, CancellationToken ct, DateOnly? original = null, bool generated = false,
        string? key = null)
    {
        key ??= PmShared.Key(anchor);
        DateTimeOffset? at = generated ? clock.UtcNow : null;
        DateOnly? atLocal = generated ? today : null;
        var rows = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, fired_by, due_local_date, hard_max_local_date, generated_at,
                                      generated_local_date, work_order_id, outcome, consolidated_into_cycle_id, regulated, planned_flag, break_in_flag, site_tz_id, source,
                                      original_due_local_date, exclusion_moved, falls_on_closed_day, created_by, updated_by)
            VALUES ({i.OrgId}, {id}, {i.Id}, {p.Id}, {key}, {kind}, {fired}, {due}, {hardMax}, {at}, {atLocal}, {workOrderId}, {outcome}, {consolidatedInto}, {p.Regulated},
                    true, false, {i.SiteTzId}, {source}, {original}, {moved}, {closedDay}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING
            """, ct);
        return rows == 1;
    }

    // ================================================================================================ generate now (spec 7.3)

    public async Task<GenerateNowResult> GenerateNowAsync(Guid instanceId, CancellationToken ct = default)
    {
        var (i, p) = await InstanceAsync(instanceId, Actions.Generate, ct);
        if (p.State != PmStates.Active || i.State is PmInstanceStates.Retired or PmInstanceStates.Suspended)
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "Only an active PM generates orders.");
        }

        if (p.Kind == PmKinds.InspectionPreuse) return await GeneratePreuseNowAsync(p, i, ct); // R5 (K88)

        var existing = await OpenCycleAsync(i.Id, ct);
        if (existing is not null) return await ExistingAsync(existing, ct);
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var rule = await PmShared.RuleOfAsync(db, p, ct);
        var keys = (await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id).Select(x => x.CycleKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var target = Walk(p, rule, i, keys, today, window: false).FirstOrDefault()
                     ?? throw new CodedException(409, SchedulingCodes.InvalidTransition, "This PM has no next due date to generate.");
        var active = await db.Set<PmSchedule>().AsNoTracking().Where(x => x.State == PmStates.Active).ToListAsync(ct);
        var made = await GenerateCycleAsync(p, i, rule, target, PmSources.Manual, today, active, ct);
        if (made is null)
        {
            // another worker or click inserted the same key first: open its order
            var same = await db.Set<PmCycle>().AsNoTracking().SingleAsync(x => x.InstanceId == i.Id && x.CycleKey == PmShared.Key(target.Due), ct);
            return await ExistingAsync(same, ct);
        }

        var r = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
        i.State = PmProgress.StateOf(i, p, today, r.GraceFor(p.Regulated), i.OpenOrderCount);
        await db.SaveChangesAsync(ct);
        return new GenerateNowResult(made.CycleId, made.Order.Id, made.Order.Number, false, made.Due);
    }

    private Task<PmCycle?> OpenCycleAsync(Guid instanceId, CancellationToken ct) =>
        db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == instanceId && x.Outcome == PmCycleOutcomes.Open && x.WorkOrderId != null)
            .OrderByDescending(x => x.DueLocalDate).FirstOrDefaultAsync(ct);

    private async Task<GenerateNowResult> ExistingAsync(PmCycle cycle, CancellationToken ct)
    {
        var number = cycle.WorkOrderId is { } wo ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wo).Select(w => w.Number).SingleOrDefaultAsync(ct) : null;
        return new GenerateNowResult(cycle.Id, cycle.WorkOrderId, number, true, cycle.DueLocalDate);
    }

    // ================================================================================================ skip (PMS-12 AC4/AC5, IN6, K36)

    private const int ReasonMax = 1000;

    public async Task<PmScheduleView> SkipAsync(Guid instanceId, SkipPmCycle request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (i, p) = await InstanceAsync(instanceId, Actions.View, ct);
        // non-regulated: scheduling.edit applies at once; regulated: scheduling.suspend records a request another person approves
        await EnsureAtSiteAsync(p.Regulated ? Actions.Suspend : Actions.Edit, i.SiteId,
            p.Regulated ? "Skipping a regulated PM cycle needs scheduling.suspend." : "You cannot skip PM cycles at this site.", ct);
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why this cycle is skipped.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var cycle = await db.Set<PmCycle>().Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Open).OrderBy(x => x.DueLocalDate).FirstOrDefaultAsync(ct)
                    ?? await NextCycleForSkipAsync(p, i, ct);
        if (cycle.SkipState == "requested") throw new CodedException(409, SchedulingCodes.SkipPending, "A skip of this cycle is already waiting for approval.");
        var now = clock.UtcNow;
        cycle.SkipReason = reason;
        cycle.SkipRequestedBy = Me;
        cycle.SkipRequestedAt = now;
        cycle.SkipDecidedBy = null;
        cycle.SkipDecidedAt = null;
        cycle.SkipDecisionReason = null;
        if (p.Regulated)
        {
            cycle.SkipState = "requested";
            await db.SaveChangesAsync(ct);
            await SkipStateAuditAsync(p, i, cycle, reason, ct); // G4-A3: the request is audited in the request's transaction
            log.LogInformation("Skip of regulated PM cycle {CycleId} requested", cycle.Id);
            return await schedules.GetAsync(p.Id, ct);
        }

        cycle.SkipState = null;
        await ApplySkipAsync(p, i, cycle, reason, ct);
        return await schedules.GetAsync(p.Id, ct);
    }

    public async Task<PmScheduleView> DecideSkipAsync(Guid instanceId, DecidePmSkip request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (i, p) = await InstanceAsync(instanceId, Actions.View, ct);
        await EnsureAtSiteAsync(Actions.Approve, i.SiteId, "Deciding a skip needs scheduling.approve.", ct);
        var cycle = await db.Set<PmCycle>().Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Open && x.SkipState == "requested")
                        .OrderBy(x => x.DueLocalDate).FirstOrDefaultAsync(ct)
                    ?? throw new CodedException(409, SchedulingCodes.InvalidTransition, "No skip of this PM is waiting for a decision.");
        if (cycle.SkipRequestedBy == Me) throw new CodedException(403, SchedulingCodes.SeparationOfDuties, "A different person must decide this skip: you asked for it.");
        if (request.Approve is not { } approve) throw new ValidationException("approve", "Choose approve or reject.");
        var reason = Clean(request.Reason);
        if (!approve && reason is null) throw new ValidationException("reason", "Say why the skip is rejected.");
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        cycle.SkipState = approve ? "approved" : "rejected";
        cycle.SkipDecidedBy = Me;
        cycle.SkipDecidedAt = clock.UtcNow;
        cycle.SkipDecisionReason = reason;
        if (!approve)
        {
            await db.SaveChangesAsync(ct);
            await SkipStateAuditAsync(p, i, cycle, reason!, ct); // G4-A3: the rejection is audited in the decision's transaction
            log.LogInformation("Skip of regulated PM cycle {CycleId} rejected", cycle.Id);
            return await schedules.GetAsync(p.Id, ct);
        }

        await ApplySkipAsync(p, i, cycle, cycle.SkipReason!, ct);
        return await schedules.GetAsync(p.Id, ct);
    }

    /// <summary>
    /// K46: no cycle is open yet (the next due is still outside the lead window). A NON-regulated PM records the cycle in force now (same key,
    /// INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING, no order) so the skip keeps its key and the sweep never generates it.
    /// A regulated PM is refused: a pending request on an ungenerated cycle would hold back the order of a legal hard stop (conservative, RS).
    /// </summary>
    private async Task<PmCycle> NextCycleForSkipAsync(PmSchedule p, PmInstance i, CancellationToken ct)
    {
        if (p.Regulated) throw new CodedException(409, SchedulingCodes.InvalidTransition, "A regulated PM cycle can be skipped once it is generated.");
        if (p.State != PmStates.Active || i.State is PmInstanceStates.Retired or PmInstanceStates.Suspended)
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "There is no open cycle of this PM to skip.");
        }

        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var rule = await PmShared.RuleOfAsync(db, p, ct);
        var keys = (await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id).Select(x => x.CycleKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var target = Walk(p, rule, i, keys, today, window: false).FirstOrDefault()
                     ?? throw new CodedException(409, SchedulingCodes.InvalidTransition, "There is no open cycle of this PM to skip.");
        await InsertCycleAsync(Ids.New(), p, i, target.Due, target.Due, i.HardMaxDueLocalDate, false, false, PmCycleOutcomes.Open, PmSources.Manual, null, [],
            PmTriggerKinds.Calendar, null, today, ct);
        var key = PmShared.Key(target.Due);
        var cycle = await db.Set<PmCycle>().SingleAsync(x => x.InstanceId == i.Id && x.CycleKey == key, ct);
        if (cycle.Outcome != PmCycleOutcomes.Open) throw new CodedException(409, SchedulingCodes.InvalidTransition, "There is no open cycle of this PM to skip.");
        return cycle;
    }

    /// <summary>
    /// G4-A3: a regulated skip request, and its rejection, are audited with skip_state requested or rejected; the cycle stays open and its order
    /// live (the applied skip writes scheduling.pminstance.skipped in ApplySkipAsync). Run 7 CO-R7-16 (CR-3, Run 4 ruling B4): each under its own
    /// name, skip_requested or skip_rejected, so a filter on the name alone never reads a request as a skip; the payload is unchanged.
    /// </summary>
    private Task SkipStateAuditAsync(PmSchedule p, PmInstance i, PmCycle cycle, string reason, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(cycle.SkipState == "rejected" ? SchedulingEvents.InstanceSkipRejected : SchedulingEvents.InstanceSkipRequested,
            SchedulingEntityTypes.PmInstance, i.Id,
            new { cycle_id = cycle.Id, skip_state = cycle.SkipState == "rejected" ? "requested" : (string?)null },
            new
            {
                pm_schedule_id = p.Id, cycle_id = cycle.Id, cycle_key = cycle.CycleKey, due = cycle.DueLocalDate, work_order_id = cycle.WorkOrderId, regulated = p.Regulated,
                skip_state = cycle.SkipState, requested_by = cycle.SkipRequestedBy, decided_by = cycle.SkipDecidedBy, decision_reason = cycle.SkipDecisionReason,
                cycle_outcome = cycle.Outcome,
            }, reason, SiteId: i.SiteId), ct);

    /// <summary>IN6 / CY3: the cycle is skipped (its key kept, never regenerated), its order cancelled with "PM skipped", the instance moved on.</summary>
    private async Task ApplySkipAsync(PmSchedule p, PmInstance i, PmCycle cycle, string reason, CancellationToken ct)
    {
        var before = PmProgress.Of(i);
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var versions = await PmKpi.EnsureAsync(db, rules, Me, ct);
        var k = PmKpi.At(versions, today);
        cycle.Outcome = PmCycleOutcomes.Skipped;
        cycle.GraceDaysApplied = cycle.Regulated ? k.GraceDaysRegulated : k.GraceDaysNonregulated;
        cycle.KpiDefinitionVersion = k.Version;
        var tracked = await db.Set<PmInstance>().SingleAsync(x => x.Id == i.Id, ct);
        PmProgress.Advance(tracked, p, await PmShared.RuleOfAsync(db, p, ct), PmShared.AnchorOf(cycle), null);
        await db.SaveChangesAsync(ct);
        if (cycle.WorkOrderId is { } wo)
        {
            await port.CancelForSkipAsync(p.Id, wo, reason, ct);
            await parts.OrderReleasedAsync(new PmOrderReleased(tracked.OrgId, p.Id, tracked.Id, cycle.Id, wo, "skipped"), ct); // K51: one release, cause skipped
        }

        if (cycle.TriggerKind == PmTriggerKinds.Meter) await PmMeters.RebaseAsync(db, tracked, completed: false, ct);
        var r = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        tracked = await db.Set<PmInstance>().SingleAsync(x => x.Id == i.Id, ct);
        tracked.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, tracked.Id, ct);
        tracked.State = PmProgress.StateOf(tracked, p, today, r.GraceFor(p.Regulated), tracked.OpenOrderCount);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceSkipped, SchedulingEntityTypes.PmInstance, tracked.Id,
            new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State },
            new
            {
                pm_schedule_id = p.Id, cycle_id = cycle.Id, cycle_key = cycle.CycleKey, due = cycle.DueLocalDate, work_order_id = cycle.WorkOrderId, regulated = p.Regulated,
                requested_by = cycle.SkipRequestedBy, decided_by = cycle.SkipDecidedBy, next_due = tracked.NextDueLocalDate, latest_allowed = tracked.HardMaxDueLocalDate,
                effective_due = tracked.EffectiveDueLocalDate, state = tracked.State,
            }, reason, SiteId: tracked.SiteId), ct);
    }

    // ================================================================================================ access (site-scoped; 404 outside every caller site)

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

    /// <summary>The instance and its schedule: 404 for another organization or outside the caller's scheduling.view sites; then 403 without <paramref name="action"/> at the site.</summary>
    private async Task<(PmInstance Instance, PmSchedule Schedule)> InstanceAsync(Guid instanceId, string action, CancellationToken ct)
    {
        var i = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.Id == instanceId, ct) ?? throw new NotFoundException("PM instance");
        if (!InScope(await SitesAsync(Actions.View, ct), i.SiteId)) throw new NotFoundException("PM instance");
        if (action != Actions.View) await EnsureAtSiteAsync(action, i.SiteId, "You cannot do this for PM schedules at this site.", ct);
        var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == i.PmScheduleId, ct);
        return (i, p);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>pm_cycle.source values.</summary>
internal static class PmSources
{
    public const string Sweep = "sweep";
    public const string Manual = "manual";
    public const string CatchUp = "catch_up";

    /// <summary>R4 (K54): the gap rows recorded on resume.</summary>
    public const string Resume = "resume";

    /// <summary>pm_cycle.trigger_kind when the hard maximum decided the due.</summary>
    public const string HardMaxKind = "hard_max";
}
