using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R4 in the PM sweep and its reads: meter triggers (PMS-04, PMS-20, K57) and event triggers (PMS-05, K59) evaluated inside the sweep
/// with the per-organization cursors (pm_source_cursor), the meter forecast (K58), the parts demand forecast (K60) and the skipped task group
/// (K53). A meter or event cycle has its own stable key ("m:..." / "e:&lt;audit row id&gt;"), so a second sweep, a second worker or a restart
/// inserts nothing (INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING). Every meter state is re-evaluated each sweep
/// from the meter's current counted reading (robust to a reading committed after a cursor moved); the cursors record how far the sweep read.
/// </summary>
public sealed partial class PmGenerator
{
    private const string AssetEntity = "asset";
    private const string PmActorSuffix = "(" + PmJobKinds.Generation + ")"; // G4-A9: the actor name suffix PmGenerationJobs writes
    // G4 self-review (CR-1): person-initiated generation and PM follow-ups run as WorkOrderGeneration.AsSystemAsync ("Wrenchwell system (pm)")
    private const string PmWorkSuffix = Wrenchwell.Modules.Work.Contracts.PmWorkActor.Suffix;

    // ================================================================================================ meters (K57)

    private async Task MetersAsync(IReadOnlyList<PmSchedule> active, PmEngineRules r, Counters c, CancellationToken ct)
    {
        var byId = active.ToDictionary(p => p.Id);
        var ids = byId.Keys.ToList();
        var states = await db.Set<PmInstanceMeter>().AsNoTracking().Where(m => ids.Contains(m.PmScheduleId)).OrderBy(m => m.Id).Select(m => m.Id).ToListAsync(ct);
        if (states.Count > 0)
        {
            var window = await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.UsageRateReadings, ct);
            foreach (var sid in states)
            {
                if (c.Generated >= r.GenerationCap)
                {
                    c.CapReached = true;
                    break;
                }

                await InSavepointAsync(() => MeterStateAsync(byId, sid, window, r, c, active, ct), $"meter state {sid}", c, ct);
            }
        }

        var last = await db.Set<MeterReading>().AsNoTracking().OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.ReceivedAt, x.Id }).FirstOrDefaultAsync(ct);
        if (last is not null) await AdvanceCursorAsync(Run4PmR4Values.CursorMeter, last.ReceivedAt, last.Id, ct);
    }

    private async Task MeterStateAsync(IReadOnlyDictionary<Guid, PmSchedule> byId, Guid stateId, int window, PmEngineRules r, Counters c, IReadOnlyList<PmSchedule> active,
        CancellationToken ct)
    {
        var s = await db.Set<PmInstanceMeter>().SingleAsync(x => x.Id == stateId, ct);
        var p = byId[s.PmScheduleId];
        var trigger = await db.Set<PmTrigger>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == s.TriggerId, ct);
        if (trigger is null || !trigger.Active || trigger.RemovedAt is not null) return;
        var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == s.InstanceId, ct);
        if (i.State is PmInstanceStates.Retired or PmInstanceStates.Suspended) return;
        var prm = PmMeters.Parse(trigger.Params);
        var latest = await PmMeters.LatestAsync(db, s.MeterId, ct);
        if (latest is null) return;
        var offsets = await PmMeters.OffsetsAsync(db, s.MeterId, ct);
        PmMeters.Carry(s, latest, offsets); // a new epoch (replacement, rollover): baseline and due carried, never from 0
        s.LastReadingValue = latest.Value;
        s.LastReadingAt = latest.ObservedAt;
        s.LastReadingId = latest.Id;
        s.RatePerDay = PmMeters.Rate(await PmMeters.RecentAsync(db, s.MeterId, s.EpochNo, window, ct));
        await db.SaveChangesAsync(ct);
        if (latest.Life < PmMeters.DueLife(s, offsets) - (prm.Lead ?? decimal.Zero)) return;
        var open = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
        if (prm.SuppressWhileOpen && open > 0) return; // PMS-07 AC3: while the instance has an open order a reached meter makes nothing
        var key = PmMeters.Key(s.MeterId, s.EpochNo, s.NextDueValue);
        var detail = new { meter_id = s.MeterId, epoch_no = s.EpochNo, due_value = s.NextDueValue, reading_id = latest.Id, reading_value = latest.Value, reading_observed_at = latest.ObservedAt };
        await GenerateKeyedAsync(p, i, new CycleSpec(key, PmTriggerKinds.Meter, [trigger.Id], detail), r, c, active, ct);
    }

    /// <summary>A meter or event cycle due today under the PM's open-order policy (consolidate, the per-instance limit, else generate).</summary>
    private async Task GenerateKeyedAsync(PmSchedule p, PmInstance i, CycleSpec spec, PmEngineRules r, Counters c, IReadOnlyList<PmSchedule> active, CancellationToken ct)
    {
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        var rule = await PmShared.RuleOfAsync(db, p, ct);
        var open = await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Open && x.WorkOrderId != null)
            .OrderBy(x => x.DueLocalDate).ToListAsync(ct);
        var t = new Candidate(today, i.LastDueLocalDate);
        if (!p.Regulated && p.OpenOrderPolicy == PmOpenOrderPolicies.Consolidate && open.Count > 0)
        {
            await ConsolidateAsync(p, i, rule, t, open[^1], today, ct, spec);
            c.Consolidated++;
        }
        else if (!p.Regulated && open.Count >= r.MaxOpen)
        {
            await SuppressAsync(p, i, rule, t, open.Count, today, ct, spec);
            c.Suppressed++;
        }
        else if (await GenerateCycleAsync(p, i, rule, t, PmSources.Sweep, today, active, ct, spec) is not null)
        {
            c.Generated++;
        }

        i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
        i.State = PmProgress.StateOf(i, p, today, r.GraceFor(p.Regulated), i.OpenOrderCount);
        await db.SaveChangesAsync(ct);
    }

    // ================================================================================================ events (K59)

    private async Task EventsAsync(IReadOnlyList<PmSchedule> active, PmEngineRules r, Counters c, CancellationToken ct)
    {
        var byId = active.ToDictionary(p => p.Id);
        var ids = byId.Keys.ToList();
        var names = PmEventCodes.AuditEventOf.Values.ToList();
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => ids.Contains(t.PmScheduleId) && t.Active && t.Kind == PmTriggerKinds.Event).ToListAsync(ct);
        var listening = triggers.Select(t => (Trigger: t, Code: (string?)JsonNode.Parse(t.Params)?[PmEventParams.EventCode]))
            .Where(x => x.Code is not null && PmEventCodes.AuditEventOf.ContainsKey(x.Code)).ToList();
        if (listening.Count > 0)
        {
            var cursor = await db.Set<PmSourceCursor>().AsNoTracking().SingleOrDefaultAsync(x => x.Source == Run4PmR4Values.CursorEvent, ct);
            var activated = listening.Select(x => byId[x.Trigger.PmScheduleId].ActivatedAt ?? DateTimeOffset.MinValue).Min();
            // a window of one sweep interval behind the cursor is read again (a row committed late is still seen; the cycle key keeps it once)
            var lower = cursor?.LastPositionAt is { } at && at.AddMinutes(-r.SweepMinutes) > activated ? at.AddMinutes(-r.SweepMinutes) : activated;
            var rows = await db.Set<AuditEvent>().AsNoTracking().Where(a => names.Contains(a.Action) && a.OccurredAt >= lower)
                .OrderBy(a => a.OccurredAt).ThenBy(a => a.Id).ToListAsync(ct);
            foreach (var row in rows)
            {
                if (c.Generated >= r.GenerationCap)
                {
                    c.CapReached = true;
                    break;
                }

                var matching = listening.Where(x => PmEventCodes.AuditEventOf[x.Code!] == row.Action && (byId[x.Trigger.PmScheduleId].ActivatedAt ?? DateTimeOffset.MaxValue) <= row.OccurredAt)
                    .Select(x => x.Trigger).ToList();
                if (matching.Count == 0) continue;
                await InSavepointAsync(() => EventRowAsync(row, matching, byId, r, c, active, ct), $"event {row.Id}", c, ct);
            }
        }

        var last = await db.Set<AuditEvent>().AsNoTracking().Where(a => names.Contains(a.Action)).OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
            .Select(a => new { a.OccurredAt, a.Id }).FirstOrDefaultAsync(ct);
        if (last is not null) await AdvanceCursorAsync(Run4PmR4Values.CursorEvent, last.OccurredAt, last.Id, ct);
    }

    private async Task EventRowAsync(AuditEvent row, IReadOnlyList<PmTrigger> triggers, IReadOnlyDictionary<Guid, PmSchedule> byId, PmEngineRules r, Counters c,
        IReadOnlyList<PmSchedule> active, CancellationToken ct)
    {
        // loop guard (K59): a row written by the PM worker, or about an order the PM engine generated, never triggers a PM
        if (row.ActorKind == ActorKinds.ToDb(ActorKind.SystemJob) && (row.ActorName.EndsWith(PmActorSuffix, StringComparison.Ordinal) || row.ActorName.EndsWith(PmWorkSuffix, StringComparison.Ordinal))) return;
        // R5 (K84): an inspection row names its asset through the instance (or the pre-use submission); the PM that made it is never re-triggered
        var inspection = row.EntityType == InspectionValues.EntityType ? await InspectionEventAsync(row.EntityId, ct) : null;
        if (row.Action == PmEventCodes.AuditEventOf[PmEventCodes.CalculationEvent])
        {
            // Run 9 R1b (AM-03-AC2/AC3): a calculation event starts only the triggers naming its event (or none), and never past the event chain
            // limit (calculations.engine event_chain_max_depth, the loop guard the clock starter applies too; the starter writes clocks.event.refused)
            var payload = row.NewValue is { } pj ? JsonNode.Parse(pj) as JsonObject : null;
            var eventName = payload?["event_name"] is JsonValue en && en.TryGetValue<string>(out var ens) ? ens : null;
            var depth = payload?["chain_depth"] is JsonValue dv && dv.TryGetValue<int>(out var di) ? di : 0;
            var maxDepth = await rules.IntAsync(ClockRun9RuleKeys.CalculationRuleSet, ClockRun9RuleKeys.EventChainMaxDepth, ct);
            if (depth > maxDepth)
            {
                log.LogWarning("PM sweep refused calculation event {AuditEventId}: chain depth {Depth} is over the limit {MaxDepth}", row.Id, depth, maxDepth);
                return;
            }

            triggers = [.. triggers.Where(t => JsonNode.Parse(t.Params)?[PmEventParams.EventName] is not JsonValue tn || (tn.TryGetValue<string>(out var tns) && tns == eventName))];
            if (triggers.Count == 0) return;
        }

        var assets = inspection is { } ins ? ins.Assets : await EventAssetsAsync(row, ct);
        if (assets is null) return;
        var key = "e:" + row.Id;
        foreach (var t in triggers)
        {
            var p = byId[t.PmScheduleId];
            if (inspection?.PmScheduleId == p.Id) continue; // loop guard (K84)
            foreach (var assetId in assets)
            {
                var i = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.PmScheduleId == p.Id && x.AssetId == assetId, ct);
                if (i is null || i.State == PmInstanceStates.Suspended) continue;
                var status = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.Status).SingleOrDefaultAsync(ct);
                var spec = new CycleSpec(key, PmTriggerKinds.Event, [t.Id], new { audit_event_id = row.Id, action = row.Action, entity_type = row.EntityType, entity_id = row.EntityId });
                if (i.State == PmInstanceStates.Retired || status is "retired" or "disposed")
                {
                    // PMS-05 AC3: the asset is retired: the cycle is recorded suppressed, no order (a warning with ids only)
                    var today = SiteDateMath.Today(clock, i.SiteTzId);
                    var rule = await PmShared.RuleOfAsync(db, p, ct);
                    await SuppressAsync(p, i, rule, new Candidate(today, i.LastDueLocalDate), 0, today, ct, spec, "The asset is retired: the event makes no order");
                    log.LogWarning("PM {PmScheduleId} event {AuditEventId} on retired asset {AssetId}: cycle suppressed", p.Id, row.Id, assetId);
                    c.Suppressed++;
                    continue;
                }

                await GenerateKeyedAsync(p, i, spec, r, c, active, ct);
            }
        }
    }

    /// <summary>The assets an audit row is about (the asset itself, or the order's asset lines); null for an order generated by the PM engine (no PM-on-PM loops).</summary>
    private async Task<List<Guid>?> EventAssetsAsync(AuditEvent row, CancellationToken ct)
    {
        if (row.EntityType == AssetEntity) return [row.EntityId];
        Guid? orderId = await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == row.EntityId, ct) ? row.EntityId : null;
        Guid? assetId = null;
        if (orderId is null && row.NewValue is { } json && JsonNode.Parse(json) is JsonObject payload)
        {
            if (payload["work_order_id"] is JsonValue wv && wv.TryGetValue<string>(out var ws) && Guid.TryParse(ws, out var w)) orderId = w;
            if (payload["asset_id"] is JsonValue av && av.TryGetValue<string>(out var a) && Guid.TryParse(a, out var aid)) assetId = aid;
            // Run 9 R1b (AM-03): a calculation run names its asset as its subject (subject_kind asset)
            else if (payload["subject_kind"] is JsonValue sk && sk.TryGetValue<string>(out var kind) && kind == AssetEntity
                     && payload["subject_id"] is JsonValue sv && sv.TryGetValue<string>(out var sid) && Guid.TryParse(sid, out var subjectAsset)) assetId = subjectAsset;
        }

        if (orderId is { } o)
        {
            var source = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == o).Select(x => x.Source).SingleOrDefaultAsync(ct);
            if (source == WorkOrderSources.Pm) return null;
            return await db.Set<WorkOrderAsset>().AsNoTracking().Where(x => x.WorkOrderId == o).OrderBy(x => x.Sequence).Select(x => x.AssetId).Distinct().ToListAsync(ct);
        }

        return assetId is { } only ? [only] : [];
    }

    /// <summary>The cursor of a source moves forward only (the (at, id) position never goes back, tg_a_pm_source_cursor_forward); one row per organization and source.</summary>
    private async Task AdvanceCursorAsync(string source, DateTimeOffset at, Guid id, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_source_cursor (org_id, id, source, last_position_at, last_position_id, created_by, updated_by)
            VALUES ({org}, {Ids.New()}, {source}, {at}, {id}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_pm_source_cursor_source DO UPDATE
            SET last_position_at = EXCLUDED.last_position_at, last_position_id = EXCLUDED.last_position_id, updated_by = EXCLUDED.updated_by,
                row_version = app.pm_source_cursor.row_version + 1
            WHERE app.pm_source_cursor.last_position_at IS NULL
               OR (EXCLUDED.last_position_at, EXCLUDED.last_position_id) > (app.pm_source_cursor.last_position_at, app.pm_source_cursor.last_position_id)
            """, ct);
    }

    // ================================================================================================ meter forecast (K58, spec 7.11)

    public async Task<IReadOnlyList<PmMeterForecast>> MeterForecastAsync(Guid pmScheduleId, CancellationToken ct = default)
    {
        await schedules.GetAsync(pmScheduleId, ct); // 404 for another organization or outside every caller site
        var sites = await SitesAsync(Actions.View, ct);
        var states = await db.Set<PmInstanceMeter>().AsNoTracking().Where(m => m.PmScheduleId == pmScheduleId).ToListAsync(ct);
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == pmScheduleId && t.Kind == PmTriggerKinds.Meter && t.Active).ToDictionaryAsync(t => t.Id, ct);
        var instanceIds = states.Select(s => s.InstanceId).Distinct().ToList();
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => instanceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var window = await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.UsageRateReadings, ct);
        var result = new List<PmMeterForecast>();
        foreach (var s in states.OrderBy(s => s.CreatedAt))
        {
            if (!triggers.TryGetValue(s.TriggerId, out var t) || !instances.TryGetValue(s.InstanceId, out var i) || !InScope(sites, i.SiteId)) continue;
            var prm = PmMeters.Parse(t.Params);
            var meter = await db.Set<Meter>().AsNoTracking().SingleAsync(m => m.Id == s.MeterId, ct);
            var unit = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == meter.UnitValueId).Select(v => v.Label).SingleOrDefaultAsync(ct) ?? string.Empty;
            var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == i.AssetId).Select(a => a.Tag + " " + a.Name).SingleOrDefaultAsync(ct);
            var latest = await PmMeters.LatestAsync(db, s.MeterId, ct);
            var offsets = await PmMeters.OffsetsAsync(db, s.MeterId, ct);
            var epoch = Math.Max(s.EpochNo, latest?.EpochNo ?? s.EpochNo);
            var nextDue = PmMeters.DueLife(s, offsets) - offsets.GetValueOrDefault(epoch);
            decimal? current = latest is null ? null : latest.Life - offsets.GetValueOrDefault(epoch);
            var rate = PmMeters.Rate(await PmMeters.RecentAsync(db, s.MeterId, epoch, window, ct));
            var enough = rate is not null && current is not null;
            DateOnly? forecast = null;
            if (enough)
            {
                var today = SiteDateMath.Today(clock, i.SiteTzId);
                var left = nextDue - current!.Value;
                forecast = left <= decimal.Zero ? today : today.AddDays((int)Math.Ceiling(left / rate!.Value));
            }

            var lastCompletion = instances[s.InstanceId].LastCompletionReading;
            result.Add(new PmMeterForecast(t.Id, s.MeterId, meter.Name, unit, i.Id, asset, lastCompletion ?? s.BaselineValue, prm.Interval, nextDue, current, latest?.ObservedAt,
                rate, forecast, i.SiteTzId, enough, await PmMeters.FlaggedAsync(db, s.MeterId, ct), epoch, i.AssetId));
        }

        return result;
    }

    // ================================================================================================ parts demand forecast (K60, spec 7.10)

    public async Task<PmPartsForecast> PartsForecastAsync(int days, CancellationToken ct = default)
    {
        var cycles = await LookaheadAsync(days, ct); // 30, 60 or 90 (422 otherwise); active PMs, class expansion, suspended excluded, season respected
        var pmIds = cycles.Select(x => x.PmScheduleId).Distinct().ToList();
        var lines = await db.Set<PmPartLine>().AsNoTracking().Where(l => pmIds.Contains(l.PmScheduleId) && l.RetiredAt == null).ToListAsync(ct);
        // Zones: every zone among the item's cycles; the zone is shown only when they all share one (else null)
        var items = new Dictionary<string, (string? Code, string Description, string Unit, decimal Quantity, int Cycles, DateOnly First, HashSet<string> Zones, Guid? PartId, HashSet<Guid> Sites)>(StringComparer.Ordinal);
        foreach (var cycle in cycles)
        {
            foreach (var l in lines.Where(l => l.PmScheduleId == cycle.PmScheduleId))
            {
                // Run 5 R3: a catalogue line is keyed by its part (kits on PM templates, INV-19); text lines keep the Run 4 keys
                var key = l.PartId is { } pk ? "p|" + pk : l.ItemCode is { } code ? "c|" + code + "|" + l.Unit : "d|" + l.Description.ToLowerInvariant() + "|" + l.Unit;
                if (items.TryGetValue(key, out var x))
                {
                    x.Zones.Add(cycle.SiteTzId);
                    x.Sites.Add(cycle.SiteId);
                    items[key] = (x.Code, x.Description, x.Unit, x.Quantity + l.Quantity, x.Cycles + 1, cycle.Due < x.First ? cycle.Due : x.First, x.Zones, x.PartId, x.Sites);
                }
                else
                {
                    items[key] = (l.ItemCode, l.Description, l.Unit, l.Quantity, 1, cycle.Due, new HashSet<string>(StringComparer.Ordinal) { cycle.SiteTzId }, l.PartId, [cycle.SiteId]);
                }
            }
        }

        // Run 5 R3 (PMS-17 stock side): available now and on order per part over the sites of its cycles
        var stock = new Dictionary<Guid, (decimal Available, decimal OnOrder)>();
        foreach (var site in items.Values.Where(x => x.PartId is not null).SelectMany(x => x.Sites).Distinct())
        {
            var ids = items.Values.Where(x => x.PartId is not null && x.Sites.Contains(site)).Select(x => x.PartId!.Value).Distinct().ToList();
            foreach (var a in await partsAvailability.ForPartsAsync(site, ids, ct))
            {
                var cur = stock.GetValueOrDefault(a.PartId);
                stock[a.PartId] = (cur.Available + Math.Max(0m, a.Available), cur.OnOrder + a.OnOrder);
            }
        }

        PmPartsForecastItem Item((string? Code, string Description, string Unit, decimal Quantity, int Cycles, DateOnly First, HashSet<string> Zones, Guid? PartId, HashSet<Guid> Sites) x)
        {
            var zone = x.Zones.Count == 1 ? x.Zones.First() : null;
            if (x.PartId is not { } pid) return new PmPartsForecastItem(x.Code, x.Description, x.Unit, x.Quantity, x.Cycles, x.First, zone);
            var (avail, ordered) = stock.GetValueOrDefault(pid);
            var shortage = Math.Max(0m, x.Quantity - avail - ordered);
            var state = x.Quantity <= avail ? "enough" : x.Quantity <= avail + ordered ? "covered_by_order" : "short";
            return new PmPartsForecastItem(x.Code, x.Description, x.Unit, x.Quantity, x.Cycles, x.First, zone, pid, avail, ordered, shortage, state);
        }

        var label = items.Values.Any(x => x.PartId is not null) ? "tracked" : "not_tracked";
        return new PmPartsForecast([.. items.Values.OrderBy(x => x.First).ThenBy(x => x.Code ?? x.Description, StringComparer.Ordinal).Select(Item)], label, days);
    }

    // ================================================================================================ skipped task group (K53, PMS-08 AC3)

    public async Task<PmScheduleView> SkipGroupAsync(Guid cycleId, SkipPmCycle request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var cycle = await db.Set<PmCycle>().SingleOrDefaultAsync(x => x.Id == cycleId, ct) ?? throw new NotFoundException("PM cycle");
        var (i, p) = await InstanceAsync(cycle.InstanceId, Actions.View, ct);
        await EnsureAtSiteAsync(Actions.Edit, i.SiteId, "You cannot skip PM task groups at this site.", ct);
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why this task group is skipped.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var parentOpen = cycle.ConsolidatedIntoCycleId is { } parentCycle
                         && await db.Set<PmCycle>().AsNoTracking().AnyAsync(x => x.Id == parentCycle && x.Outcome == PmCycleOutcomes.Open, ct);
        if (cycle.Outcome != PmCycleOutcomes.Consolidated || cycle.Regulated || p.ParentPmScheduleId is null || !parentOpen)
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "Only the task group of a child PM riding on an open parent order can be skipped.");
        }

        var now = clock.UtcNow;
        cycle.Outcome = PmCycleOutcomes.Skipped;
        cycle.CancelCause = PmCancelCauses.SkippedGroup;
        cycle.SkipReason = reason;
        cycle.SkipRequestedBy = Me;
        cycle.SkipRequestedAt = now;
        await db.SaveChangesAsync(ct);
        // PMS-08 AC3: the child's next due is unchanged; the parent order keeps the group's steps (a record)
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceSkipped, SchedulingEntityTypes.PmInstance, i.Id, new { cycle_outcome = PmCycleOutcomes.Consolidated },
            new
            {
                pm_schedule_id = p.Id, cycle_id = cycle.Id, cycle_key = cycle.CycleKey, due = cycle.DueLocalDate, work_order_id = cycle.WorkOrderId,
                consolidated_into_cycle_id = cycle.ConsolidatedIntoCycleId, group = true, cancel_cause = cycle.CancelCause, next_due = i.NextDueLocalDate, advanced = false,
            }, reason, SiteId: i.SiteId), ct);
        return await schedules.GetAsync(p.Id, ct);
    }
}
