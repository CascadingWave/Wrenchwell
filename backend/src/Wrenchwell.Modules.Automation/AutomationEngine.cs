using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using E = Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// The automation engine (Run 4 R7; Functional Spec Automation v1 section 6.1-6.8, Addendum D14; forks K132-K138, K145), one cycle of one
/// organization inside its tenant scope (the job host's unit of work; the feed is per organization, so a rule of one tenant never sees
/// another tenant's events). The cycle: the kill switch (paused: one note row per pause period, events dropped by moving the cursor); the
/// retries that are due; the audit stream since the cursor (registry events only, up to the committed chain head: seq order is commit
/// order); the synthetic events in site-local time; for each event the enabled rules naming it in (priority, created_at, id) order, each on
/// the ORIGINAL state of the record (facts read once per event). An event that happened before the rule's enable is not evaluated (the
/// version enabled at event time runs, K136); one run per (rule, event). Guards are evaluated before any pending run is written; skipped,
/// throttled and loop-blocked rows are written final with their audit event (actor kind rule). Each evaluation has its own savepoint, so
/// one failure never stops the cycle. Every number comes from rule data (automation.engine); no outside call is made.
/// </summary>
public sealed class AutomationEngine(
    AppDbContext db, RuleLookup rules, IClock clock, AutomationEvaluator evaluator, AutomationActionExecutor executor, ILogger<AutomationEngine> log) : IAutomationEngine
{
    private const string Savepoint = "ww_automation_eval";
    private const string ImportSource = "import_batch";

    private static readonly string[] Counted = [V.OutcomePending, V.OutcomeExecuted, V.OutcomeFailed];

    private static readonly string[] OpenStatuses =
    [
        WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold,
    ];

    /// <summary>One event of the feed: an audit row (id and seq) or a synthetic event (deterministic id), about one record.</summary>
    private sealed record FeedEvent(string Code, Guid? AuditId, long? AuditSeq, string? SyntheticId, string SubjectType, Guid SubjectId, Guid? SiteId,
        DateTimeOffset OccurredAt, bool Imported, Guid? CausedByRunId);

    private sealed record Enabled(AutomationRule Rule, AutomationRuleVersion Version);

    private sealed class Counters
    {
        public int Events;
        public int Runs;
        public int Executed;
        public int Pending;
        public int Failed;
        public int Skipped;
        public int Throttled;
        public int LoopBlocked;
        public int Errors;
    }

    public async Task<AutomationCycleResult> RunCycleAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var head = await db.Set<AuditChainHead>().AsNoTracking().Select(h => (long?)h.LastSeq).FirstOrDefaultAsync(ct) ?? 0;
        var state = await EngineStateAsync(org, now, ct);
        var cursor = await db.Set<AutomationCursor>().AsNoTracking().SingleOrDefaultAsync(ct);
        if (cursor is null)
        {
            // created lazily at the head on the organization's first cycle: what happened before automation existed is not replayed
            db.Add(new AutomationCursor { OrgId = org, Id = Ids.New(), LastAuditSeq = head, LastCycleAt = now });
            await db.SaveChangesAsync(ct);
            return new AutomationCycleResult(state.Paused, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        if (state.Paused)
        {
            await PauseNoteAsync(org, state, now, ct);
            await AdvanceAsync(cursor.Id, head, null, now, ct); // K136 / R-A4: events during a pause are dropped, never replayed
            return new AutomationCycleResult(true, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        var cfg = await EngineConfig.LoadAsync(rules, ct);
        var c = new Counters();
        await RetriesAsync(cfg, now, c, ct);

        var enabled = await EnabledAsync(ct);
        var codes = enabled.Select(x => x.Version.TriggerEvent).Where(E.IsAuditEvent).Distinct().ToList();
        var rows = codes.Count == 0
            ? []
            : await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Seq > cursor.LastAuditSeq && e.Seq <= head && codes.Contains(e.Action)).OrderBy(e => e.Seq)
                .Select(e => new { e.Id, e.Seq, e.Action, e.EntityType, e.EntityId, e.SiteId, e.OccurredAt, e.Source, e.ClientOperationKey, e.ActorKind, e.ActorId }).ToListAsync(ct);
        foreach (var r in rows)
        {
            // G4-B10: the audit entity type is mapped to the evaluator's subject type in ONE place (AutomationTriggerEvents.SubjectTypeOf)
            var ev = new FeedEvent(r.Action, r.Id, r.Seq, null, E.SubjectTypeOf(r.EntityType), r.EntityId, r.SiteId, r.OccurredAt, r.Source == ImportSource,
                CausedBy(r.ActorKind, r.ActorId, r.ClientOperationKey));
            await DispatchAsync(ev, enabled.Where(x => x.Version.TriggerEvent == ev.Code).ToList(), cfg, now, c, ct);
        }

        foreach (var (ev, targets) in await SyntheticAsync(enabled, cfg, now, ct)) await DispatchAsync(ev, targets, cfg, now, c, ct);

        if (c.Throttled > 0) await ThrottleAlertAsync(now, c.Throttled, ct);
        var last = rows.Count > 0 ? rows[^1] : null;
        await AdvanceAsync(cursor.Id, head, last is null ? null : (last.Id, last.OccurredAt), now, ct);
        if (c.Runs > 0 || c.Errors > 0)
        {
            log.LogInformation("Automation cycle: {Events} events, {Runs} runs ({Executed} executed, {Pending} pending, {Failed} failed, {Skipped} skipped, {Throttled} throttled, {LoopBlocked} loop blocked, {Errors} errors)",
                c.Events, c.Runs, c.Executed, c.Pending, c.Failed, c.Skipped, c.Throttled, c.LoopBlocked, c.Errors);
        }

        return new AutomationCycleResult(false, c.Events, c.Runs, c.Executed, c.Pending, c.Failed, c.Skipped, c.Throttled, c.LoopBlocked);
    }

    /// <summary>
    /// G4-B1 (CSE-B1): an audit row is rule-caused only when it was written by a rule (actor kind rule AND the system actor); the operation key
    /// alone is never trusted (a person's row whose key looks like a run id is evaluated as a person's event).
    /// </summary>
    private static Guid? CausedBy(string actorKind, Guid? actorId, string? key) =>
        actorKind == ActorKinds.ToDb(ActorKind.Rule) && actorId == SystemActor.Id && key is not null &&key.StartsWith(V.AuditOperationKeyPrefix, StringComparison.Ordinal) && Guid.TryParse(key[V.AuditOperationKeyPrefix.Length..], out var id) ? id : null;

    // ------------------------------------------------------------------------------------------------ state, cursor, kill switch

    private async Task<AutomationEngineState> EngineStateAsync(Guid org, DateTimeOffset now, CancellationToken ct)
    {
        var state = await db.Set<AutomationEngineState>().AsNoTracking().SingleOrDefaultAsync(ct);
        if (state is not null) return state;
        state = new AutomationEngineState { OrgId = org, Id = Ids.New(), Paused = false };
        db.Add(state);
        await db.SaveChangesAsync(ct);
        db.Entry(state).State = EntityState.Detached;
        return state;
    }

    private async Task AdvanceAsync(Guid cursorId, long head, (Guid Id, DateTimeOffset At)? last, DateTimeOffset now, CancellationToken ct)
    {
        var cursor = await db.Set<AutomationCursor>().SingleAsync(x => x.Id == cursorId, ct);
        if (head > cursor.LastAuditSeq) cursor.LastAuditSeq = head;
        if (last is { } l)
        {
            cursor.LastAuditId = l.Id;
            cursor.LastAuditOccurredAt = l.At;
        }

        cursor.LastCycleAt = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>K136 / spec 6.8: ONE note row per pause period (skipped, engine_paused, the period's paused_at), however many cycles run while paused.</summary>
    private async Task PauseNoteAsync(Guid org, AutomationEngineState state, DateTimeOffset now, CancellationToken ct)
    {
        if (state.PausedAt is not { } period || await db.Set<AutomationRun>().AsNoTracking().AnyAsync(r => r.RuleId == null && r.PausePeriodAt == period, ct)) return;
        var note = new AutomationRun
        {
            OrgId = org, Id = Ids.New(), Outcome = V.OutcomeSkipped, ReasonCode = V.ReasonEnginePaused, PausePeriodAt = period, StartedAt = now, FinishedAt = now,
            Result = AutomationJson.Serialize(new { note = "Automation is paused; events during the pause are dropped and not replayed." }),
        };
        db.Add(note);
        await db.SaveChangesAsync(ct);
        await executor.AuditRunAsync(note, AutomationEvents.RunSkipped, ct);
        await executor.StampAsync(note, false, ct);
    }

    // ------------------------------------------------------------------------------------------------ rules and retries

    private async Task<List<Enabled>> EnabledAsync(CancellationToken ct)
    {
        var list = await (from r in db.Set<AutomationRule>().AsNoTracking()
                          join v in db.Set<AutomationRuleVersion>().AsNoTracking() on new { Rule = r.Id, Version = r.EnabledVersion ?? 0 } equals new { Rule = v.RuleId, v.Version }
                          where r.State == V.RuleEnabled
                          orderby r.Priority, r.CreatedAt, r.Id
                          select new { r, v }).ToListAsync(ct);
        return [.. list.Select(x => new Enabled(x.r, x.v))];
    }

    /// <summary>Spec 2.6 / 6.8: pending runs whose backoff passed resume at their first pending action (never repeating a done one).</summary>
    private async Task RetriesAsync(EngineConfig cfg, DateTimeOffset now, Counters c, CancellationToken ct)
    {
        var due = await db.Set<AutomationRun>().AsNoTracking()
            .Where(r => r.Outcome == V.OutcomePending && r.RuleId != null && (r.NextAttemptAt == null || r.NextAttemptAt <= now)).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            await InSavepointAsync(async () => Count(c, await executor.AttemptAsync(id, cfg, ct)), c, ct);
        }
    }

    private static void Count(Counters c, string outcome)
    {
        switch (outcome)
        {
            case V.OutcomeExecuted: c.Executed++; break;
            case V.OutcomePending: c.Pending++; break;
            case V.OutcomeFailed: c.Failed++; break;
            case V.OutcomeThrottled: c.Throttled++; break;
            case V.OutcomeLoopBlocked: c.LoopBlocked++; break;
            default: c.Skipped++; break;
        }
    }

    private async Task InSavepointAsync(Func<Task> work, Counters c, CancellationToken ct)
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
            c.Errors++;
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            executor.UseSystemActor();
            log.LogWarning("Automation evaluation failed ({ErrorType})", ex.GetType().Name);
        }
    }

    // ------------------------------------------------------------------------------------------------ one event, its rules

    private async Task DispatchAsync(FeedEvent ev, List<Enabled> targets, EngineConfig cfg, DateTimeOffset now, Counters c, CancellationToken ct)
    {
        if (targets.Count == 0) return;
        c.Events++;
        // spec 6.1 step 2: every rule sees the ORIGINAL state of the record (read once, before the first rule acts)
        var facts = await evaluator.FactsAsync(ev.SubjectType, ev.SubjectId, ev.SiteId, ct);
        foreach (var target in targets) await InSavepointAsync(() => EvaluateAsync(ev, target, facts, cfg, now, c, ct), c, ct);
    }

    private async Task EvaluateAsync(FeedEvent ev, Enabled target, SubjectFacts facts, EngineConfig cfg, DateTimeOffset now, Counters c, CancellationToken ct)
    {
        var (rule, version) = (target.Rule, target.Version);
        if (rule.EnabledAt is { } enabledAt && enabledAt > ev.OccurredAt) return; // no version of this rule was enabled at event time (K136, Q9)
        if (await RunExistsAsync(rule.Id, ev, ct)) return; // one run per (rule, event): a restart or a repeat cycle adds nothing

        var parent = ev.CausedByRunId is { } p
            ? await db.Set<AutomationRun>().AsNoTracking().Where(r => r.Id == p && r.RuleId != null).Select(r => new { r.Id, RuleId = r.RuleId!.Value, r.ChainRuleIds, r.Depth }).SingleOrDefaultAsync(ct)
            : null;
        Guid[] chain = parent is null ? [] : [.. parent.ChainRuleIds, parent.RuleId];
        var depth = parent is null ? 0 : parent.Depth + 1;

        var decision = await evaluator.GuardsAsync(rule, version, facts, ev.Imported, chain, depth, cfg, checkPermission: true, ct);
        var (outcome, reason) = (decision.Outcome, decision.Reason);
        if (reason == V.ReasonNeedsAttention && !rule.NeedsAttention) await FlagAttentionAsync(rule.Id, version, ct);
        if (outcome is null) (outcome, reason) = await LimitsAsync(rule, version, facts, cfg, now, ct);

        var run = new AutomationRun
        {
            OrgId = rule.OrgId, Id = Ids.New(), RuleId = rule.Id, RuleVersion = version.Version, RuleCode = rule.Code, TriggerEvent = ev.Code, EventAuditId = ev.AuditId,
            EventAuditSeq = ev.AuditSeq, SyntheticEventId = ev.SyntheticId, SubjectType = facts.SubjectType, SubjectId = facts.SubjectId, SiteId = facts.SiteId ?? ev.SiteId,
            CausedByRunId = parent?.Id, ChainRuleIds = chain, Depth = depth, StartedAt = now,
            Result = AutomationJson.Serialize(new { conditions = decision.Conditions.Select(x => new { x.Field, x.Label, x.Matched }) }),
        };
        c.Runs++;
        if (outcome is not null)
        {
            run.Outcome = outcome;
            run.ReasonCode = reason;
            run.FinishedAt = now;
            db.Add(run);
            await db.SaveChangesAsync(ct);
            // R7 orchestrator instruction (overrides spec 7.2 RN4): EVERY run row, conditions_false included, writes its automation.run.* audit event
            {
                executor.UseRuleActor(rule.Code, rule.Name, run.Id);
                try
                {
                    await executor.AuditRunAsync(run, outcome switch
                    {
                        V.OutcomeThrottled => AutomationEvents.RunThrottled,
                        V.OutcomeLoopBlocked => AutomationEvents.RunLoopBlocked,
                        _ => AutomationEvents.RunSkipped,
                    }, ct);
                }
                finally
                {
                    executor.UseSystemActor();
                }
            }

            await executor.StampAsync(run, false, ct);
            Count(c, outcome);
            return;
        }

        run.Outcome = V.OutcomePending;
        db.Add(run);
        foreach (var a in AutomationJson.Actions(version.Actions))
        {
            db.Add(new AutomationRunAction { OrgId = rule.OrgId, Id = Ids.New(), RunId = run.Id, ActionIndex = (short)a.Index, Kind = a.Kind, State = V.ActionPending });
        }

        await db.SaveChangesAsync(ct);
        Count(c, await executor.AttemptAsync(run.Id, cfg, ct));
    }

    private async Task<bool> RunExistsAsync(Guid ruleId, FeedEvent ev, CancellationToken ct)
    {
        var runs = db.Set<AutomationRun>().AsNoTracking().Where(r => r.RuleId == ruleId && r.Outcome != V.OutcomeDryRun);
        return ev.AuditId is { } a
            ? await runs.AnyAsync(r => r.EventAuditId == a, ct)
            : await runs.AnyAsync(r => r.SyntheticEventId == ev.SyntheticId, ct);
    }

    private async Task FlagAttentionAsync(Guid ruleId, AutomationRuleVersion version, CancellationToken ct)
    {
        var why = await evaluator.ReferenceProblemAsync(AutomationJson.Clauses(version.Conditions), AutomationJson.Actions(version.Actions), ct);
        if (why is null) return;
        var row = await db.Set<AutomationRule>().SingleAsync(r => r.Id == ruleId, ct);
        row.NeedsAttention = true;
        row.NeedsAttentionReason = AutomationJson.Bounded(why, 300);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The guards that read the run log: cooldown per (rule, record), the create_work_order duplicate (E17), the tenant and rule caps per minute (rule data).</summary>
    private async Task<(string? Outcome, string? Reason)> LimitsAsync(AutomationRule rule, AutomationRuleVersion version, SubjectFacts facts, EngineConfig cfg, DateTimeOffset now,
        CancellationToken ct)
    {
        if (version.CooldownMinutes > 0)
        {
            var since = now.AddMinutes(-version.CooldownMinutes);
            if (await db.Set<AutomationRun>().AsNoTracking().AnyAsync(r => r.RuleId == rule.Id && r.SubjectId == facts.SubjectId && Counted.Contains(r.Outcome) && r.StartedAt > since, ct))
            {
                return (V.OutcomeSkipped, V.ReasonCooldown);
            }
        }

        foreach (var template in AutomationJson.Actions(version.Actions).Where(a => a.Kind == V.ActionCreateWorkOrder).Select(a => a.Id("templateId")).OfType<Guid>())
        {
            var made = await (from w in db.Set<WorkOrder>().AsNoTracking()
                              join r in db.Set<AutomationRun>().AsNoTracking() on w.CreatedByRuleRunId equals r.Id
                              where w.Source == WorkOrderSources.Rule && w.WorkOrderTemplateId == template && r.RuleId == rule.Id && r.RuleVersion == version.Version
                                    && r.SubjectId == facts.SubjectId
                              select w.Id).AnyAsync(ct);
            if (made) return (V.OutcomeSkipped, V.ReasonDuplicate);
        }

        var window = now.AddMinutes(-1);
        var recent = db.Set<AutomationRun>().AsNoTracking().Where(r => r.RuleId != null && Counted.Contains(r.Outcome) && r.StartedAt > window);
        if (await recent.CountAsync(ct) >= cfg.TenantRatePerMinute) return (V.OutcomeThrottled, V.ReasonTenantCap);
        if (await recent.CountAsync(r => r.RuleId == rule.Id, ct) >= cfg.RuleRatePerMinute) return (V.OutcomeThrottled, V.ReasonRuleCap);
        return (null, null);
    }

    /// <summary>Spec 6.5: one automation_throttle_alert per minute window to the administrators; throttled events are not replayed.</summary>
    private async Task ThrottleAlertAsync(DateTimeOffset now, int throttled, CancellationToken ct)
    {
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        await executor.NoticeAsync(AutomationNotificationTypes.ThrottleAlert, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subject"] = "Automation runs were throttled",
            ["body"] = $"{throttled} automation run(s) were throttled by the per-minute cap at {window:yyyy-MM-dd HH:mm} UTC. Throttled events are not replayed. Open the run log to review them.",
        }, AutomationEntityTypes.Run, null, $"{AutomationNotificationTypes.ThrottleAlert}:{window:yyyyMMddHHmm}", ct);
    }

    // ------------------------------------------------------------------------------------------------ synthetic events (K133, spec 6.3)

    /// <summary>
    /// The synthetic events of this cycle, once per (record, threshold, site-local date) with a deterministic id: overdue (site-local today minus
    /// the due date reaches the rule's threshold: its overdue_days condition, else rule data), on hold too long, a repeat failure on the same
    /// asset, an asset down longer than the threshold (rule data). Only records inside a site-scoped rule's sites are offered to it.
    /// </summary>
    private async Task<List<(FeedEvent Event, List<Enabled> Targets)>> SyntheticAsync(List<Enabled> enabled, EngineConfig cfg, DateTimeOffset now, CancellationToken ct)
    {
        var result = new List<(FeedEvent, List<Enabled>)>();
        var synthetic = enabled.Where(x => E.Find(x.Version.TriggerEvent)?.Synthetic == true).ToList();
        if (synthetic.Count == 0) return result;
        var zones = await db.Set<Site>().AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        DateOnly Today(Guid site) => SiteDateMath.ToSiteLocalDate(now, zones.GetValueOrDefault(site, "UTC"));
        bool InScope(Enabled x, Guid? site) => x.Version.SiteIds is not { } s || (site is { } id && s.Contains(id)); // G4-B2: the enabled version's sites

        foreach (var x in synthetic.Where(x => x.Version.TriggerEvent == E.SyntheticOverdue))
        {
            var threshold = OverdueThreshold(x.Version, cfg);
            var orders = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.DueDate != null && OpenStatuses.Contains(w.Status)).Select(w => new { w.Id, w.SiteId, w.DueDate }).ToListAsync(ct);
            foreach (var w in orders.Where(w => InScope(x, w.SiteId)))
            {
                var today = Today(w.SiteId);
                if (today.DayNumber - w.DueDate!.Value.DayNumber < threshold) continue;
                result.Add((Synthetic(E.SyntheticOverdue, $"{w.Id:N}:{threshold}:{today:yyyyMMdd}", E.SubjectWorkOrder, w.Id, w.SiteId, now), [x]));
            }
        }

        foreach (var x in synthetic.Where(x => x.Version.TriggerEvent == E.SyntheticOnHoldAge))
        {
            var held = await (from w in db.Set<WorkOrder>().AsNoTracking()
                              where w.Status == WorkOrderStatuses.OnHold
                              select new
                              {
                                  w.Id, w.SiteId,
                                  Since = db.Set<WorkOrderStatusEvent>().Where(e => e.WorkOrderId == w.Id && e.ToStatus == WorkOrderStatuses.OnHold).Max(e => (DateTimeOffset?)e.OccurredAt),
                              }).ToListAsync(ct);
            foreach (var w in held.Where(w => w.Since is not null && InScope(x, w.SiteId)))
            {
                var today = Today(w.SiteId);
                var since = SiteDateMath.ToSiteLocalDate(w.Since!.Value, zones.GetValueOrDefault(w.SiteId, "UTC"));
                if (today.DayNumber - since.DayNumber < cfg.OnHoldAgeDays) continue;
                result.Add((Synthetic(E.SyntheticOnHoldAge, $"{w.Id:N}:{cfg.OnHoldAgeDays}:{today:yyyyMMdd}", E.SubjectWorkOrder, w.Id, w.SiteId, now), [x]));
            }
        }

        foreach (var x in synthetic.Where(x => x.Version.TriggerEvent == E.SyntheticRepeatFailure))
        {
            var windowStart = now.AddDays(-cfg.RepeatFailureDays);
            var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                               join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                               where l.RemovedAt == null && w.CreatedAt >= windowStart
                               select new { w.Id, w.SiteId, l.AssetId, w.CreatedAt }).ToListAsync(ct);
            foreach (var w in lines.Where(w => InScope(x, w.SiteId)))
            {
                var repeat = lines.Any(o => o.AssetId == w.AssetId && o.Id != w.Id && o.CreatedAt <= w.CreatedAt);
                if (!repeat) continue;
                result.Add((Synthetic(E.SyntheticRepeatFailure, $"{w.Id:N}:{cfg.RepeatFailureDays}", E.SubjectWorkOrder, w.Id, w.SiteId, now), [x]));
            }
        }

        foreach (var x in synthetic.Where(x => x.Version.TriggerEvent == E.SyntheticDowntime))
        {
            var down = await (from a in db.Set<Asset>().AsNoTracking()
                              where a.Status == AssetStatuses.OutOfService
                              select new
                              {
                                  a.Id, a.LocationId,
                                  Since = db.Set<AuditEvent>().Where(e => e.EntityId == a.Id && e.Action == E.AssetStatusChanged).Max(e => (DateTimeOffset?)e.OccurredAt),
                              }).ToListAsync(ct);
            foreach (var a in down.Where(a => a.Since is not null && (now - a.Since!.Value).TotalHours >= cfg.DowntimeThresholdHours))
            {
                var site = await evaluator.SiteOfLocationAsync(a.LocationId, ct);
                if (!InScope(x, site)) continue;
                var today = site is { } s ? Today(s) : DateOnly.FromDateTime(now.UtcDateTime);
                result.Add((Synthetic(E.SyntheticDowntime, $"{a.Id:N}:{cfg.DowntimeThresholdHours}:{today:yyyyMMdd}", E.SubjectAsset, a.Id, site, now), [x]));
            }
        }

        // Run 14 R7 (REF-70-AC1, ruling F1466): an open regulated review-task clock of a pack record whose record type carries clock_governance, past
        // its due day in its site's zone: once per clock and site-local day, about the clock (subject clock: regulated at evaluation, notify only).
        // Read only: nothing here (or in a notify run) creates, moves, extends or closes a clock or changes the record.
        foreach (var x in synthetic.Where(x => x.Version.TriggerEvent == E.RegulatedClockOverdue))
        {
            var open = await (from k in db.Set<WorkOrderClock>().AsNoTracking()
                              join r in db.Set<ReviewTask>().AsNoTracking() on (Guid?)k.Id equals r.ClockId
                              join p in db.Set<PackRecord>().AsNoTracking() on r.SubjectId equals (Guid?)p.Id
                              join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                              where k.Regulated && k.WorkOrderId == null && k.DueLocalDate != null && k.SiteId != null && r.SubjectKind == ReviewSubjectKinds.PackRecord
                                    && (k.DeadlineStatus == DeadlineStatuses.Running || k.DeadlineStatus == DeadlineStatuses.Extended || k.DeadlineStatus == DeadlineStatuses.Breached)
                              select new { k.Id, k.SiteId, k.DueLocalDate, t.Layouts, p.LayoutVersion }).ToListAsync(ct);
            foreach (var k in open.Where(k => InScope(x, k.SiteId) && ClockR4Data.Governance(k.Layouts, k.LayoutVersion) is not null).DistinctBy(k => k.Id))
            {
                var today = Today(k.SiteId!.Value);
                if (today <= k.DueLocalDate!.Value) continue;
                result.Add((Synthetic(E.RegulatedClockOverdue, $"{k.Id:N}:{today:yyyyMMdd}", E.SubjectClock, k.Id, k.SiteId, now), [x]));
            }
        }

        return result;
    }

    private static FeedEvent Synthetic(string code, string key, string subjectType, Guid subjectId, Guid? site, DateTimeOffset now) =>
        new(code, null, null, $"{code}:{key}", subjectType, subjectId, site, now, false, null);

    /// <summary>The overdue threshold of a rule: the lower bound of its overdue_days condition (gte n, gt n, eq n), else rule data overdue_days.</summary>
    private static int OverdueThreshold(AutomationRuleVersion version, EngineConfig cfg)
    {
        foreach (var c in AutomationJson.Clauses(version.Conditions).Where(c => c.Field == "overdue_days"))
        {
            if (AutomationEvaluator.NumberOf(c.Value) is not { } n) continue;
            var bound = (int)Math.Ceiling(n);
            return c.Op switch
            {
                "gte" or "eq" => bound,
                "gt" => bound + 1,
                _ => cfg.OverdueDays,
            };
        }

        return cfg.OverdueDays;
    }
}
