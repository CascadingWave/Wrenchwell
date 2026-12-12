using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.SharedKernel;
using C = Wrenchwell.Modules.Automation.AutomationCatalogData;
using E = Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// The dry run (K139, PLT-58 AC3), the run log and its CSV (PLT-57; spec 4.3, 9 scr-aut-run-log; E24, E25), the recent events of the test page
/// (K144) and the tenant kill switch (PLT-61; spec 6.8; K136). The run log is read with automation.view and lists only runs at the caller's
/// sites (a run with no site needs the all-sites grant); a run outside answers 404. The CSV goes through the one server writer (formula
/// neutralisation) and is audited automation.runlog.exported with the filters and the row count, never the rows.
/// </summary>
public sealed partial class AutomationService
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const int DefaultRecentEvents = 20;
    private const int MaxRecentEvents = 100;
    private const string RunEntity = "Automation run";

    // ------------------------------------------------------------------------------------------------ RU3 / RN7 dry run (K139)

    public async Task<DryRunResult> DryRunAsync(Guid id, DryRunRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var rule = await VisibleAsync(id, Actions.Edit, ct);
        var version = await VersionAsync(rule.Id, rule.CurrentVersion, ct);
        var cfg = await EngineConfig.LoadAsync(rules, ct);
        var edit = await access.SitesAsync(Actions.Edit, ct);

        string code = version.TriggerEvent;
        Guid? auditId = null;
        long? auditSeq = null;
        var imported = false;
        SubjectFacts facts;
        if (req.EventAuditId is { } eventId)
        {
            var row = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Id == eventId)
                .Select(e => new { e.Id, e.Seq, e.Action, e.EntityType, e.EntityId, e.SiteId, e.Source }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Event");
            if (!AutomationAccess.CoversSite(edit, row.SiteId)) throw new NotFoundException("Event");
            (code, auditId, auditSeq, imported) = (row.Action, row.Id, row.Seq, row.Source == "import_batch");
            facts = await evaluator.FactsAsync(E.SubjectTypeOf(row.EntityType), row.EntityId, row.SiteId, ct); // G4-B10: the one entity type mapping
        }
        else if (req.Sample is { SubjectId: { } subject } sample)
        {
            var type = string.IsNullOrWhiteSpace(sample.SubjectType) ? E.SubjectWorkOrder : sample.SubjectType;
            facts = await evaluator.FactsAsync(type, subject, null, ct);
            if (!facts.Exists || !AutomationAccess.CoversSite(edit, facts.SiteId)) throw new NotFoundException("Record");
        }
        else
        {
            throw new ValidationException("eventAuditId", "Choose a past event or a record to test the rule against.");
        }

        var decision = await evaluator.GuardsAsync(rule, version, facts, imported, [], 0, cfg, checkPermission: false, ct);
        var outcome = decision.Outcome;
        var reason = decision.Reason;
        if (code != version.TriggerEvent && outcome is null) (outcome, reason) = (V.OutcomeSkipped, V.ReasonConditionsFalse);
        var actions = new List<DryRunAction>();
        foreach (var a in AutomationJson.Actions(version.Actions)) actions.Add(new DryRunAction(a.Index, a.Kind, await DescribeAsync(a, ct), outcome is null ? null : reason));
        var wouldFire = outcome is null;

        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var run = new AutomationRun
        {
            OrgId = org, Id = Ids.New(), RuleId = rule.Id, RuleVersion = version.Version, RuleCode = rule.Code, TriggerEvent = code, EventAuditId = auditId, EventAuditSeq = auditSeq,
            SubjectType = facts.SubjectType, SubjectId = facts.SubjectId, SiteId = facts.SiteId, Outcome = V.OutcomeDryRun, ReasonCode = reason, StartedAt = now, FinishedAt = now,
            Result = AutomationJson.Serialize(new
            {
                would_fire = wouldFire, reason_code = reason, conditions = decision.Conditions.Select(c => new { field = c.Field, label = c.Label, matched = c.Matched }),
                actions = actions.Select(a => new { index = a.Index, kind = a.Kind, description = a.Description, state = "would_do" }),
            }),
        };
        db.Add(run);
        await db.SaveChangesAsync(ct);
        // RN7: a dry run writes only its dry_run row and these two events (the person tested; no rule acted, no notice, no order, no change)
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleTested, AutomationEntityTypes.Rule, rule.Id, null,
            new { code = rule.Code, version = version.Version, run_id = run.Id, would_fire = wouldFire, reason_code = reason }), ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RunDryRun, AutomationEntityTypes.Run, run.Id, null,
            new { rule_id = rule.Id, rule_code = rule.Code, rule_version = version.Version, trigger_event = code, event_audit_id = auditId, subject_type = facts.SubjectType,
                subject_id = facts.SubjectId, would_fire = wouldFire, reason_code = reason }, null, run.SiteId), ct);
        await executor.StampAsync(run, false, ct);
        return new DryRunResult(run.Id, V.OutcomeDryRun, wouldFire, reason, code, facts.SubjectType, facts.SubjectId, decision.Conditions, actions);
    }

    // ------------------------------------------------------------------------------------------------ run log (PLT-57)

    private async Task<IQueryable<AutomationRun>> VisibleRunsAsync(RunQuery q, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var query = db.Set<AutomationRun>().AsNoTracking();
        if (sites is not null)
        {
            var ids = sites.SiteIds.ToList();
            query = query.Where(r => r.SiteId != null && ids.Contains(r.SiteId.Value));
        }

        if (q.RuleId is { } rule) query = query.Where(r => r.RuleId == rule);
        if (!string.IsNullOrWhiteSpace(q.Outcome)) query = query.Where(r => r.Outcome == q.Outcome);
        if (q.SiteId is { } site) query = query.Where(r => r.SiteId == site);
        if (q.SubjectId is { } subject) query = query.Where(r => r.SubjectId == subject);
        if (!string.IsNullOrWhiteSpace(q.TriggerEvent)) query = query.Where(r => r.TriggerEvent == q.TriggerEvent);
        if (q.From is { } from)
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(r => r.CreatedAt >= start);
        }

        if (q.To is { } to)
        {
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(r => r.CreatedAt < end);
        }

        return query;
    }

    public async Task<RunPage> RunsAsync(RunQuery q, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(q);
        var size = Math.Clamp(q.PageSize ?? DefaultPageSize, 1, MaxPageSize);
        var page = Math.Max(q.Page ?? 1, 1);
        var query = await VisibleRunsAsync(q, ct);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new RunPage(await ItemsAsync(rows, ct), total, page, size);
    }

    public async Task<RunDetailView> RunAsync(Guid id, CancellationToken ct = default)
    {
        var run = await db.Set<AutomationRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(RunEntity);
        if (!AutomationAccess.CoversSite(await access.SitesAsync(Actions.View, ct), run.SiteId)) throw new NotFoundException(RunEntity);
        var item = (await ItemsAsync([run], ct))[0];
        var actions = await db.Set<AutomationRunAction>().AsNoTracking().Where(a => a.RunId == run.Id).OrderBy(a => a.ActionIndex).ToListAsync(ct);
        var definitions = run.RuleId is { } ruleId && run.RuleVersion is { } version
            ? AutomationJson.Actions(await db.Set<AutomationRuleVersion>().AsNoTracking().Where(v => v.RuleId == ruleId && v.Version == version).Select(v => v.Actions).SingleOrDefaultAsync(ct))
            : [];
        var views = new List<RunActionView>();
        foreach (var a in actions)
        {
            var label = definitions.FirstOrDefault(d => d.Index == a.ActionIndex) is { } d ? await DescribeAsync(d, ct) : a.Kind;
            views.Add(new RunActionView(a.ActionIndex, a.Kind, a.State, label, a.Attempts, a.Result is null ? null : JsonNode.Parse(a.Result), a.ErrorText, a.FinishedAt));
        }

        return new RunDetailView(item, views, run.Result is null ? null : JsonNode.Parse(run.Result), run.ChainRuleIds);
    }

    private async Task<IReadOnlyList<RunListItem>> ItemsAsync(IReadOnlyList<AutomationRun> rows, CancellationToken ct)
    {
        var ruleIds = rows.Where(r => r.RuleId is not null).Select(r => r.RuleId!.Value).Distinct().ToList();
        var names = await db.Set<AutomationRule>().AsNoTracking().Where(r => ruleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var siteIds = rows.Where(r => r.SiteId is not null).Select(r => r.SiteId!.Value).Distinct().ToList();
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => siteIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var zones = await db.Set<Site>().AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        const string orgZone = "UTC"; // a run with no site (the engine note) shows UTC times
        var orderIds = rows.Where(r => r.SubjectType == E.SubjectWorkOrder && r.SubjectId is not null).Select(r => r.SubjectId!.Value).Distinct().ToList();
        var numbers = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        var assetIds = rows.Where(r => r.SubjectType == E.SubjectAsset && r.SubjectId is not null).Select(r => r.SubjectId!.Value).Distinct().ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        return [.. rows.Select(r =>
        {
            var label = r.SubjectId is { } s ? numbers.TryGetValue(s, out var n) ? n : tags.TryGetValue(s, out var t) ? t : null : null;
            var eventRef = r.EventAuditId?.ToString() ?? r.SyntheticEventId;
            return new RunListItem(r.Id, r.RuleId, r.RuleCode, r.RuleId is { } rid ? names.GetValueOrDefault(rid) : null, r.RuleVersion, r.TriggerEvent,
                r.TriggerEvent is null ? null : C.EventLabel(r.TriggerEvent), r.TriggerEvent, eventRef, r.SubjectType, r.SubjectId, label, label, r.SiteId,
                r.SiteId is { } site ? siteNames.GetValueOrDefault(site) : null, r.SiteId is { } z ? zones.GetValueOrDefault(z, orgZone) : orgZone, r.Outcome, r.ReasonCode,
                r.Attempts, r.CausedByRunId, r.Depth, r.StartedAt, r.FinishedAt, r.CreatedAt, r.ErrorText);
        })];
    }

    /// <summary>E25 (RS audit): the run log as CSV through the server writer (formula-neutralised), audited with the filters and the row count only.</summary>
    public async Task<RunLogCsv> RunsCsvAsync(RunQuery q, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(q);
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        await ExportPlan.EnsureSiteExistsAsync(db, q.SiteId, ct); // K314 (amended): unknown or other-organization site = 404
        var query = await VisibleRunsAsync(q, ct);
        // Run 6 R3a (CO-R6-6, K313): no silent 10000-row cut any more: counted and capped (rule exports max_rows) before the first byte, the
        // event committed before streaming, the runs read newest first in bounded batches while the response streams
        var count = await query.CountAsync(ct);
        var max = await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction, the read adopts the snapshot
        string[] header = ["Run", "Rule code", "Rule name", "Version", "Event", "Record type", "Record", "Site", "Time zone", "Outcome", "Reason", "Attempts", "Started (UTC)", "Finished (UTC)"];
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RunLogExported, AutomationEntityTypes.Run, Guid.Empty, null,
            new
            {
                filters = new { ruleId = q.RuleId, outcome = q.Outcome, from = q.From, to = q.To, siteId = q.SiteId, subjectId = q.SubjectId, triggerEvent = q.TriggerEvent },
                rows = count,
            }, "Automation run log exported to CSV"), ct);
        return new RunLogCsv(await ExportPlan.StreamAsync(db, $"automation-runs-{clock.UtcNow:yyyyMMdd}.csv", header, RunCsvRowsAsync(query.OrderByDescending(r => r.Id), max, ct), ct, rules: rules),
            count);
    }

    /// <summary>Run 7 CO-R7-2 (R4-2): the runs read as ONE ordered statement with LIMIT (ExportPlan.OneStatement), the lookups per slice.</summary>
    private async IAsyncEnumerable<IReadOnlyList<object?>> RunCsvRowsAsync(IQueryable<AutomationRun> ordered, int maxRows,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var batch in ExportPlan.OneStatement(ordered, maxRows, ct))
        {
            foreach (var i in await ItemsAsync([.. batch], ct))
            {
                yield return
                [
                    i.Id, i.RuleCode, i.RuleName, i.RuleVersion, i.TriggerEventLabel, i.SubjectType, i.SubjectNumber ?? i.SubjectId?.ToString(), i.SiteName, i.SiteTzId, i.Outcome,
                    i.ReasonCode, i.Attempts, i.StartedAt, i.FinishedAt,
                ];
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ recent events (K144)

    public async Task<IReadOnlyList<RecentEventView>> RecentEventsAsync(Guid? ruleId, int? limit, CancellationToken ct = default)
    {
        var take = Math.Clamp(limit ?? DefaultRecentEvents, 1, MaxRecentEvents);
        var codes = E.AuditCodes.ToList();
        if (ruleId is { } id)
        {
            var rule = await VisibleAsync(id, Actions.View, ct);
            codes = [(await VersionAsync(rule.Id, rule.CurrentVersion, ct)).TriggerEvent];
        }

        var sites = await access.SitesAsync(Actions.View, ct);
        var query = db.Set<AuditEvent>().AsNoTracking().Where(e => codes.Contains(e.Action));
        if (sites is not null)
        {
            var ids = sites.SiteIds.ToList();
            query = query.Where(e => e.SiteId != null && ids.Contains(e.SiteId.Value));
        }

        var rows = await query.OrderByDescending(e => e.Seq).Take(take).Select(e => new { e.Id, e.Action, e.EntityType, e.EntityId, e.SiteId, e.OccurredAt }).ToListAsync(ct);
        var orderIds = rows.Where(r => r.EntityType == E.SubjectWorkOrder).Select(r => r.EntityId).ToList();
        var numbers = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        return [.. rows.Select(r => new RecentEventView(r.Id, r.Action, C.EventLabel(r.Action), r.EntityType, r.EntityId, numbers.GetValueOrDefault(r.EntityId), r.SiteId, r.OccurredAt))];
    }

    // ------------------------------------------------------------------------------------------------ kill switch (PLT-61, spec 6.8)

    public async Task<EngineStateView> EngineAsync(CancellationToken ct = default)
    {
        var s = await db.Set<AutomationEngineState>().AsNoTracking().SingleOrDefaultAsync(ct);
        return s is null ? new EngineStateView(false, null, null, null, null, null, 0) : await EngineViewAsync(s, ct);
    }

    private async Task<EngineStateView> EngineViewAsync(AutomationEngineState s, CancellationToken ct) =>
        new(s.Paused, s.PausedAt, s.PausedBy is null ? null : await NameOfAsync(s.PausedBy, ct), s.Paused ? s.PauseReason : s.ResumeReason, s.ResumedAt,
            s.ResumedBy is null ? null : await NameOfAsync(s.ResumedBy, ct), s.RowVersion);

    /// <summary>
    /// K136: pause (true) stops every rule from the next cycle (one note row per pause period, events dropped and never replayed); resume
    /// (false). Each is audited automation.engine.paused / resumed with who and why, and the administrators are told (automation_engine_paused).
    /// </summary>
    public async Task<EngineStateView> SetEngineAsync(EngineCommand cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var pause = cmd.Paused ?? cmd.Action?.Trim().ToLowerInvariant() switch
        {
            "pause" => true,
            "resume" => false,
            _ => throw new ValidationException("paused", "Choose pause or resume."),
        };
        var reason = cmd.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw new ValidationException("reason", "Give the reason.");
        if (reason.Length > C.ReasonMax) throw new ValidationException("reason", $"Keep the reason to {C.ReasonMax} characters.");
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var s = await db.Set<AutomationEngineState>().SingleOrDefaultAsync(ct);
        if (pause)
        {
            if (s is { Paused: true }) throw new CodedException(409, AutomationCodes.EngineAlreadyPaused, "Automation is already paused.");
            if (s is null)
            {
                s = new AutomationEngineState { OrgId = org, Id = Ids.New(), Paused = true, PausedAt = now, PausedBy = actor.ActorId, PauseReason = reason };
                db.Add(s);
            }
            else
            {
                s.Paused = true;
                s.PausedAt = now;
                s.PausedBy = actor.ActorId;
                s.PauseReason = reason;
            }
        }
        else
        {
            if (s is not { Paused: true }) throw new CodedException(409, AutomationCodes.EngineNotPaused, "Automation is not paused.");
            s.Paused = false;
            s.ResumedAt = now;
            s.ResumedBy = actor.ActorId;
            s.ResumeReason = reason;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(pause ? AutomationEvents.EnginePaused : AutomationEvents.EngineResumed, AutomationEntityTypes.Engine, s.Id,
            new { paused = !pause }, new { paused = pause, at = now }, reason), ct);
        var word = pause ? "paused" : "resumed";
        await executor.NoticeAsync(AutomationNotificationTypes.EnginePaused, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subject"] = $"Automation {word}",
            ["body"] = pause
                ? "All automation rules of the organization are paused. Events during the pause are dropped and not replayed. Open Automation to resume."
                : "Automation rules run again from the next cycle. Events during the pause were dropped and are not replayed.",
        }, AutomationEntityTypes.Engine, s.Id, $"{AutomationNotificationTypes.EnginePaused}:{word}:{now.UtcTicks}", ct);
        var saved = await db.Set<AutomationEngineState>().AsNoTracking().SingleAsync(x => x.Id == s.Id, ct);
        return await EngineViewAsync(saved, ct);
    }
}
