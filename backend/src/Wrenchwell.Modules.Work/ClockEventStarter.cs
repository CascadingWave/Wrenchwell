using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R1b ClockEventStarter (PEN-07, PEN-04-AC6, PEN-09 clock half, PEN-01-AC17; Functional Spec Pack enablement R1 section 4; K505): one
/// organization per call, in its tenant scope as the system job. It reads the organization's audit rows after its cursor
/// (app.clock_event_cursor, chain order) whose action a template listens to, and for each row, in its own savepoint:
/// <list type="bullet">
/// <item>a calculation event (calculations.event.emitted, "calc.&lt;event&gt;", resolved through Calculations.Contracts only) or an allow-listed
/// event (<see cref="ClockEventCodes"/>) starts the listening templates' clocks through <see cref="DeadlineClocks.StartFromEventAsync"/>
/// (idempotent start key; the start is the event's business time, payload occurred_at); under earliest_wins an earlier late event corrects
/// the open work-order clock's start (PEN-09-AC5); an event deeper than calculations.engine event_chain_max_depth is refused once
/// (clocks.event.refused) and starts nothing (PEN-07-AC5);</item>
/// <item>a pause or resume event code of a version pauses or resumes its open clocks on the event's subject (once per event);</item>
/// <item>a superseded calculation run that no longer crosses notes its open clocks (never closes them, PEN-09-AC4).</item>
/// </list>
/// A row that fails (for example its audit row cannot be written) stops the batch before it, so the cursor stays and the next cycle retries
/// it; a unique-key conflict (another worker started the same clock) counts as done. A template reacts only to events recorded after it was
/// created (no retroactive start from history).
/// Run 14 R3 (RR12, RR13, F1330, F1335; Functional Spec Refrigerant R3 3.3, 4, 9 H4/H6):
/// <list type="bullet">
/// <item>filters (start, pause, resume) are dotted-path equality on the event payload ("new." and "old." also read the row's new and old values);
/// a filter value that is a list means any of;</item>
/// <item>a clock template hosted by an active pack review template (review_task_templates.clock_template_code, no create_on_event_code) starts as
/// that template's REVIEW TASK: the hooks (<see cref="IReviewEventSubjects"/>) name the subject (else the event's own subject when the template
/// lists its kind), the task's due clock carries the event's start key, source run, chain depth and the hook's start local date and zone;
/// an entry or record event starts it only when a person wrote it (a rule, an import or an AI never starts a regulated pack clock);</item>
/// <item>a start that finds no subject, or no version in force on the start date, writes clocks.clock.start_refused once (reason no_record or
/// not_effective) and the content's start_refused_notice to its audience, never an exception (the job goes on);</item>
/// <item>the pause resolver reaches the clocks of the event's asset (the row's entity, or the payload key of
/// <see cref="ClockEventCodes.SubjectPayloadKeyOf"/>) and the review-task clocks whose subject is that asset or a pack record of it; a resume
/// event older than the open pause resumes nothing.</item>
/// </list>
/// </summary>
public sealed class ClockEventStarter(AppDbContext db, DeadlineClocks clocks, ReviewTaskService reviews, IAuditWriter audit, RuleLookup rules, ILogger<ClockEventStarter> log,
    IEnumerable<IReviewEventSubjects> subjectHooks, IAudienceNotifier audience)
{
    /// <summary>Run 14 R3 (spec 3.3): the refusal reasons of clocks.clock.start_refused.</summary>
    public const string NoRecord = "no_record";
    public const string NotEffective = "not_effective";

    private static readonly string PersonActor = ActorKinds.ToDb(ActorKind.User);
    private const string StartRefusedNoticeKey = "start_refused_notice";

    private const string Savepoint = "clock_event_starter";
    private const string PartSavepoint = "clock_event_starter_part";
    private const int BatchMax = 1000;
    private const string SubjectWorkOrder = "work_order";
    private static readonly string[] OtherSubjects = [ClockSubjectKinds.Asset, ClockSubjectKinds.Location, ClockSubjectKinds.ReviewTask];

    public sealed record Result(int Read, int Started, int Paused, int Resumed, int Corrected, int Noted, int Refused, int Failed);

    private sealed class Counters
    {
        public int Started, Paused, Resumed, Corrected, Noted, Refused, Tasks;
    }

    /// <summary>PEN-10-AC5: the active review templates that create a task per matching event (ReviewTaskEventCreator, inside this job).</summary>
    private List<ReviewTaskTemplate> _reviewTemplates = [];

    private sealed record Listener(Guid TemplateId, string Code, string Policy, JsonObject? Filter, DateTimeOffset CreatedAt, string TemplateCode = "");

    private sealed record PauseRule(Guid VersionId, string? PauseAction, string? ResumeAction, JsonObject? PauseFilter = null, JsonObject? ResumeFilter = null,
        string? PauseCode = null, string? ResumeCode = null);

    /// <summary>Run 14 R3 (RR12): the active pack review templates (no create_on_event_code) by the clock template code they host.</summary>
    private Dictionary<string, List<ReviewTaskTemplate>> _hosted = new(StringComparer.Ordinal);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.clock_event_cursor (org_id, id, source, created_by, updated_by) VALUES ({org}, {Ids.New()}, {Run9ClockValues.CursorAudit}, {SystemActor.Id}, {SystemActor.Id})
            ON CONFLICT ON CONSTRAINT uq_clock_event_cursor_source DO NOTHING
            """, ct);
        var cursor = await db.Set<ClockEventCursor>().AsNoTracking().SingleAsync(x => x.Source == Run9ClockValues.CursorAudit, ct);
        long after = 0;
        if (cursor.LastAuditId is { } lastId) after = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.Id == lastId).Select(a => (long?)a.Seq).FirstOrDefaultAsync(ct) ?? 0;

        var listeners = (await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.State == ClockTemplateStates.Active && t.StartEventCode != null)
                .Select(t => new { t.Id, t.StartEventCode, t.RepeatEventPolicy, t.StartEventFilter, t.CreatedAt, t.Code }).ToListAsync(ct))
            .Select(t => new Listener(t.Id, t.StartEventCode!, t.RepeatEventPolicy, t.StartEventFilter is null ? null : JsonNode.Parse(t.StartEventFilter) as JsonObject, t.CreatedAt, t.Code)).ToList();
        var pauseRules = (await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => v.PauseEventCode != null || v.ResumeEventCode != null)
                .Select(v => new { v.Id, v.PauseEventCode, v.ResumeEventCode, v.PauseEventFilter, v.ResumeEventFilter }).ToListAsync(ct))
            .Select(v => new PauseRule(v.Id, ClockEventCodes.PauseActionOf(v.PauseEventCode), ClockEventCodes.PauseActionOf(v.ResumeEventCode), ParseFilter(v.PauseEventFilter),
                ParseFilter(v.ResumeEventFilter), v.PauseEventCode, v.ResumeEventCode)).ToList();
        _hosted = (await db.Set<ReviewTaskTemplate>().AsNoTracking()
                .Where(t => t.Status == ReviewTemplateStates.Active && t.CreateOnEventCode == null && t.PackCode != null).ToListAsync(ct))
            .GroupBy(t => t.ClockTemplateCode, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Code, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        _reviewTemplates = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => t.Status == ReviewTemplateStates.Active && t.CreateOnEventCode != null).ToListAsync(ct);
        var actions = new HashSet<string>(StringComparer.Ordinal) { ClockEventCodes.CalculationSuperseded };
        foreach (var t in _reviewTemplates)
        {
            if (ClockEventCodes.IsCalc(t.CreateOnEventCode)) actions.Add(ClockEventCodes.CalculationEmitted);
            else if (ClockEventCodes.AuditEventOf.TryGetValue(t.CreateOnEventCode!, out var a)) actions.Add(a);
        }

        foreach (var l in listeners)
        {
            if (ClockEventCodes.IsCalc(l.Code)) actions.Add(ClockEventCodes.CalculationEmitted);
            else if (ClockEventCodes.AuditEventOf.TryGetValue(l.Code, out var a)) actions.Add(a);
        }

        foreach (var p in pauseRules)
        {
            if (p.PauseAction is { } pa) actions.Add(pa);
            if (p.ResumeAction is { } ra) actions.Add(ra);
        }

        var names = actions.ToList();
        var rows = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.Seq > after && names.Contains(a.Action)).OrderBy(a => a.Seq).Take(BatchMax).ToListAsync(ct);
        if (rows.Count == 0) return new Result(0, 0, 0, 0, 0, 0, 0, 0);
        var maxDepth = await rules.IntAsync(ClockRun9RuleKeys.CalculationRuleSet, ClockRun9RuleKeys.EventChainMaxDepth, ct);
        var counters = new Counters();
        AuditEvent? done = null;
        var failed = 0;
        foreach (var row in rows)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                await HandleAsync(row, listeners, pauseRules, maxDepth, counters, ct);
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
                done = row;
            }
            catch (DbUpdateException ex) when (DeadlineClocks.Pg(ex) is { SqlState: "23505" })
            {
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                done = row; // another worker did it (the start key or the one open pause)
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                failed++;
                log.LogWarning(ex, "Clock event starter stopped at audit event {AuditId}; it is read again next cycle", row.Id);
                break;
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        if (done is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE app.clock_event_cursor SET last_occurred_at = {done.OccurredAt}, last_audit_id = {done.Id}, updated_by = {SystemActor.Id}, row_version = row_version + 1
                WHERE source = {Run9ClockValues.CursorAudit}
                """, ct);
        }

        var result = new Result(rows.Count, counters.Started, counters.Paused, counters.Resumed, counters.Corrected, counters.Noted, counters.Refused, failed);
        if (counters.Started + counters.Paused + counters.Resumed + counters.Corrected + counters.Noted + counters.Refused + counters.Tasks + failed > 0)
        {
            log.LogInformation("Clock event starter: {Read} event(s) read, {Started} started, {Paused} paused, {Resumed} resumed, {Corrected} corrected, {Noted} noted, {Refused} refused, {Tasks} review task(s), {Failed} failed",
                result.Read, result.Started, result.Paused, result.Resumed, result.Corrected, result.Noted, result.Refused, counters.Tasks, failed);
        }

        return result;
    }

    private async Task HandleAsync(AuditEvent row, IReadOnlyList<Listener> listeners, IReadOnlyList<PauseRule> pauseRules, int maxDepth, Counters n, CancellationToken ct)
    {
        var payload = row.NewValue is null ? null : JsonNode.Parse(row.NewValue) as JsonObject;
        var occurred = Instant(payload?["occurred_at"]) ?? row.OccurredAt;
        if (row.Action == ClockEventCodes.CalculationSuperseded)
        {
            await SupersededAsync(row, payload, n, ct);
            return;
        }

        // R1-FIX CR2: each effect of the row runs in its own nested savepoint, so a unique-key conflict in one (another worker did it) keeps the others
        await PartAsync(row, "pause", () => PauseEventsAsync(row, payload, occurred, pauseRules, n, ct), ct);
        await PartAsync(row, "review", () => ReviewTasksAsync(row, payload, maxDepth, n, ct), ct);
        if (row.Action == ClockEventCodes.CalculationEmitted)
        {
            await PartAsync(row, "calculation", () => CalculationEventAsync(row, payload, occurred, listeners, maxDepth, n, ct), ct);
            return;
        }

        await PartAsync(row, "start", () => ListenersAsync(row, payload, occurred, listeners, n, ct), ct);
    }

    /// <summary>
    /// R1-FIX CR2: one sub-handler of an audit row in a nested savepoint: a 23505 (another worker created the same task, clock or pause) rolls back
    /// that sub-handler only and counts as done; any other failure propagates, so the row's savepoint rolls back and the cursor stays before it.
    /// </summary>
    private async Task PartAsync(AuditEvent row, string part, Func<Task> handler, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(PartSavepoint, ct);
        try
        {
            await handler();
            if (tx is not null) await tx.ReleaseSavepointAsync(PartSavepoint, ct);
        }
        catch (DbUpdateException ex) when (DeadlineClocks.Pg(ex) is { SqlState: "23505" } && tx is not null)
        {
            await tx.RollbackToSavepointAsync(PartSavepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            log.LogInformation("Clock event starter: the {Part} effect of audit event {AuditId} was already done by another worker", part, row.Id);
        }
    }

    private async Task ListenersAsync(AuditEvent row, JsonObject? payload, DateTimeOffset occurred, IReadOnlyList<Listener> listeners, Counters n, CancellationToken ct)
    {
        var codes = ClockEventCodes.AuditEventOf.Where(kv => kv.Value == row.Action).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var l in listeners.Where(l => codes.Contains(l.Code) && l.CreatedAt <= row.OccurredAt && Matches(l.Filter, payload, row)))
        {
            if (_hosted.TryGetValue(l.TemplateCode, out var hosts))
            {
                // Run 14 R3 (RR12, H6): a hosted pack clock starts as its review task, from a person's event only
                if (row.ActorKind != PersonActor) continue;
                var key = l.Policy == ClockRepeatPolicies.EachEvent ? $"event:{l.Code}:{row.Id:N}" : $"event:{l.Code}";
                await HostedStartAsync(l, hosts, row, occurred, key, null, 0, row.EntityType, row.EntityId, n, ct);
                continue;
            }

            var subject = await SubjectOfAsync(row.EntityType == SubjectWorkOrder ? SubjectWorkOrder : row.EntityType, row.EntityId, row.SiteId, ct);
            if (subject is null) continue;
            var reference = l.Policy == ClockRepeatPolicies.EachEvent ? $"event:{l.Code}:{row.Id:N}" : $"event:{l.Code}";
            await StartAsync(l, subject, occurred, reference, null, 0, n, ct);
        }
    }

    private async Task CalculationEventAsync(AuditEvent row, JsonObject? payload, DateTimeOffset occurred, IReadOnlyList<Listener> listeners, int maxDepth, Counters n, CancellationToken ct)
    {
        var eventName = Text(payload?["event_name"]);
        if (eventName is null) return;
        var code = CalcEventCodes.Code(eventName);
        var listening = listeners.Where(l => (l.Code == code || l.Code == ClockEventCodes.CalculationEvent) && l.CreatedAt <= row.OccurredAt && Matches(l.Filter, payload, row)).ToList();
        if (listening.Count == 0) return;
        var runId = Guid.TryParse(Text(payload?["run_id"]), out var r) ? r : row.EntityId;
        var root = Guid.TryParse(Text(payload?["root_run_id"]), out var rr) ? rr : runId;
        var depth = Int(payload?["chain_depth"]) ?? 0;
        if (depth > maxDepth)
        {
            // PEN-07-AC5 (SAF-K1-36): the loop guard; written once per refused event (security-relevant, RS audit)
            if (!await db.Set<AuditEvent>().AsNoTracking().AnyAsync(a => a.Action == ClockLifecycleEvents.EventRefused && a.EntityId == runId, ct))
            {
                await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.EventRefused, CalculationEntityTypes.Run, runId, null,
                    new { event_audit_id = row.Id, event_code = code, chain_depth = depth, max_depth = maxDepth, run_id = runId, root_run_id = root, templates = listening.Select(l => l.TemplateId).ToArray() },
                    $"The event is deeper than the event chain limit ({maxDepth}); no clock was started", SiteId: row.SiteId), ct);
                n.Refused++;
            }

            return;
        }

        foreach (var l in listening)
        {
            var kind = Text(payload?["subject_kind"]);
            var subjectId = Guid.TryParse(Text(payload?["subject_id"]), out var sid) ? sid : (Guid?)null;
            if (_hosted.TryGetValue(l.TemplateCode, out var hosts))
            {
                // Run 14 R3 (RR12, H4): a hosted pack clock starts as its review task on the subject the hooks name (the start key of the root)
                var key = l.Policy == ClockRepeatPolicies.EachEvent ? $"event:{row.Id:N}" : CalcEventCodes.StartRef(root, eventName);
                await HostedStartAsync(l, hosts, row, occurred, key, runId, (short)depth, kind ?? ReviewSubjectKinds.CalcRun, subjectId ?? root, n, ct);
                continue;
            }

            ClockSubject? subject = null;
            if (kind is not null && subjectId is { } id && (kind == SubjectWorkOrder || OtherSubjects.Contains(kind))) subject = await SubjectOfAsync(kind, id, row.SiteId, ct);
            else if (row.SiteId is { } site) subject = new ClockSubject(ClockSubjectKinds.CalcRun, null, root, site, null);
            if (subject is null) continue;
            var reference = l.Policy == ClockRepeatPolicies.EachEvent ? $"event:{row.Id:N}" : CalcEventCodes.StartRef(root, eventName);
            await StartAsync(l, subject, occurred, reference, runId, (short)depth, n, ct);
        }
    }

    private async Task StartAsync(Listener l, ClockSubject subject, DateTimeOffset occurred, string reference, Guid? sourceRunId, short depth, Counters n, CancellationToken ct)
    {
        try
        {
            var q = db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.RuleType == DeadlineClocks.Kind && c.ClockTemplateId == l.TemplateId && c.StartEventRef == reference && c.LinkIndex == 0);
            q = subject.WorkOrderId is { } wo ? q.Where(c => c.WorkOrderId == wo) : q.Where(c => c.SubjectKind == subject.Kind && c.SubjectId == subject.SubjectId);
            var existing = await q.Select(c => new { c.Id, c.StartedAt }).FirstOrDefaultAsync(ct);
            if (existing is not null)
            {
                // PEN-09-AC5: earliest wins: an earlier event recorded late corrects the open clock's start (never a second clock)
                if (l.Policy == ClockRepeatPolicies.EarliestWins && existing.StartedAt is { } started && occurred < started
                    && await clocks.CorrectFromEventAsync(existing.Id, occurred, reference, ct)) n.Corrected++;
                return;
            }

            var (_, created) = await clocks.StartFromEventAsync(subject, l.TemplateId, occurred, reference, sourceRunId, depth, ct);
            if (created) n.Started++;
        }
        catch (DomainException ex)
        {
            // a template retired or without a version for the event's date, or a correction past its bound: the event is consumed for this template
            log.LogWarning("Clock template {TemplateId} not started from an event: {Reason}", l.TemplateId, ex.Message);
        }
    }

    private async Task PauseEventsAsync(AuditEvent row, JsonObject? payload, DateTimeOffset occurred, IReadOnlyList<PauseRule> rules2, Counters n, CancellationToken ct)
    {
        // Run 14 R3 (F1335): a version's pause or resume filter narrows its event code (null: every event of the code)
        var pauseVersions = rules2.Where(p => p.PauseAction == row.Action && Matches(p.PauseFilter, payload, row)).Select(p => p.VersionId).ToList();
        var resumeVersions = rules2.Where(p => p.ResumeAction == row.Action && Matches(p.ResumeFilter, payload, row)).Select(p => p.VersionId).ToList();
        if (pauseVersions.Count == 0 && resumeVersions.Count == 0) return;
        var reference = row.Id.ToString("D");
        var reason = Text(payload?["reason"]);
        var onSubject = db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.RuleType == DeadlineClocks.Kind);
        if (row.EntityType == SubjectWorkOrder) onSubject = onSubject.Where(c => c.WorkOrderId == row.EntityId);
        else
        {
            // Run 14 R3 (F1335, spec 4): the event's asset (a payload key names it when the row is another record) and the review-task clocks whose
            // subject is that asset or a pack record of it
            var subjectId = SubjectOfEvent(row, payload, rules2);
            var taskClocks = db.Set<ReviewTask>().AsNoTracking()
                .Where(r => r.ClockId != null && r.SubjectId != null && ((r.SubjectKind == ReviewSubjectKinds.Asset && r.SubjectId == subjectId)
                    || (r.SubjectKind == ReviewSubjectKinds.PackRecord && db.Set<PackRecord>().Any(p => p.Id == r.SubjectId && p.AssetId == subjectId))))
                .Select(r => r.ClockId!.Value);
            // Run 14 R5 (REF-53-AC5): a review task's clock is reached by the task whatever subject kind the clock row carries (a clock started
            // inline by the review-clock port for a plan record of the asset); the task is the link, so nothing of another asset is reached
            // and (Developer item, REF-53-AC5) a clock whose own subject is a pack record of that asset (pause and resume alike)
            onSubject = onSubject.Where(c => c.SubjectId == subjectId || taskClocks.Contains(c.Id)
                || (c.SubjectKind == ReviewSubjectKinds.PackRecord && db.Set<PackRecord>().Any(p => p.Id == c.SubjectId && p.AssetId == subjectId)));
        }

        if (pauseVersions.Count > 0)
        {
            var ids = await onSubject.Where(c => pauseVersions.Contains(c.ClockTemplateVersionId!.Value) && (c.DeadlineStatus == DS.Running || c.DeadlineStatus == DS.Extended))
                .Select(c => c.Id).ToListAsync(ct);
            foreach (var id in ids)
            {
                if (await db.Set<WorkOrderClockPause>().AnyAsync(p => p.ClockId == id && p.PauseEventRef == reference, ct)) continue; // this event already paused it
                if (await clocks.PauseFromEventAsync(id, occurred, reference, reason, ct)) n.Paused++;
            }
        }

        if (resumeVersions.Count > 0)
        {
            var ids = await onSubject.Where(c => resumeVersions.Contains(c.ClockTemplateVersionId!.Value) && c.DeadlineStatus == ClockPauseStatus.Paused).Select(c => c.Id).ToListAsync(ct);
            foreach (var id in ids)
            {
                if (await db.Set<WorkOrderClockPause>().AnyAsync(p => p.ClockId == id && p.ResumeEventRef == reference, ct)) continue;
                // Run 14 R3 (REF-34-AC7): an event that happened before the open pause began (entered late) resumes nothing
                var openSince = await db.Set<WorkOrderClockPause>().AsNoTracking().Where(p => p.ClockId == id && p.ResumedAt == null).Select(p => (DateTimeOffset?)p.PausedAt)
                    .FirstOrDefaultAsync(ct);
                if (openSince is { } since && occurred < since) continue;
                if (await clocks.ResumeFromEventAsync(id, occurred, reference, reason, ct)) n.Resumed++;
            }
        }
    }

    /// <summary>
    /// PEN-10-AC5 (ReviewTaskEventCreator): each active template whose create_on_event_code matches the row (an allow-listed code, or the
    /// calculation event "calc.&lt;name&gt;" within the event chain limit) creates one task on the event's subject, idempotent by "ev:&lt;audit id&gt;"
    /// and by the one open task per subject. Only events recorded after the template was created count.
    /// </summary>
    private async Task ReviewTasksAsync(AuditEvent row, JsonObject? payload, int maxDepth, Counters n, CancellationToken ct)
    {
        if (_reviewTemplates.Count == 0) return;
        HashSet<string> codes;
        string kind;
        Guid subjectId;
        Guid? site = row.SiteId;
        if (row.Action == ClockEventCodes.CalculationEmitted)
        {
            if (Text(payload?["event_name"]) is not { } eventName || (Int(payload?["chain_depth"]) ?? 0) > maxDepth) return;
            codes = [CalcEventCodes.Code(eventName), ClockEventCodes.CalculationEvent]; // R1-FIX CR3: calc.<event> and the any-calculation-event code
            var subjectKind = Text(payload?["subject_kind"]);
            if (subjectKind is not null && Guid.TryParse(Text(payload?["subject_id"]), out var sid))
            {
                kind = subjectKind;
                subjectId = sid;
            }
            else
            {
                kind = ReviewSubjectKinds.CalcRun;
                subjectId = Guid.TryParse(Text(payload?["run_id"]), out var run) ? run : row.EntityId;
            }
        }
        else
        {
            codes = ClockEventCodes.AuditEventOf.Where(kv => kv.Value == row.Action).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
            kind = row.EntityType;
            subjectId = row.EntityId;
        }

        var listening = _reviewTemplates.Where(t => codes.Contains(t.CreateOnEventCode!) && t.CreatedAt <= row.OccurredAt).ToList();
        if (listening.Count == 0) return;
        var reference = "ev:" + row.Id.ToString("D");
        var defaults = new List<ReviewTaskTemplate>();
        foreach (var t in listening)
        {
            // Run 12 R3 (S11, F739): a registered hook decides the subject, the clock start and the event written with the task for a template
            // it knows (a procedure approval names its header record; a use names the procedure's open clock); null leaves the PEN-10 rule
            var subjects = await HookSubjectsAsync(t, row, ct);
            if (subjects is null)
            {
                if (t.SubjectKinds.Contains(kind)) defaults.Add(t);
                continue;
            }

            foreach (var s in subjects)
            {
                try
                {
                    if (await reviews.CreateFromEventAsync(t, s.SubjectKind, s.SubjectId, s.SiteId, reference, ct, s.StartAt, s.TriggeredByEvent, s.TriggeredByRef) is not { } taskId)
                        continue;
                    n.Tasks++;
                    // Run 13 R4 (FLT-49-AC1; F1283): a hook may ask for its event only when the task's clock was already past its due at the
                    // start (a record keyed late): the clock is then breached from the start and the event is written on the SUBJECT
                    if (s.CreatedEvent is { } lateEvent && s.CreatedPayload?.TryGetValue(LateOnlyKey, out var lateOnly) == true && lateOnly is true)
                    {
                        if (await BreachedAtStartAsync(taskId, ct))
                        {
                            await audit.WriteAsync(new AuditEntry(lateEvent, s.SubjectKind, s.SubjectId, null, new Dictionary<string, object?>
                            {
                                ["review_task_id"] = taskId, ["template_code"] = t.Code, ["subject_kind"] = s.SubjectKind, ["subject_id"] = s.SubjectId, ["event_audit_id"] = row.Id,
                                ["started_at"] = s.StartAt,
                            }, null, SiteId: s.SiteId), ct);
                        }

                        continue;
                    }

                    if (s.CreatedEvent is { } created)
                    {
                        var p = new Dictionary<string, object?>(s.CreatedPayload ?? new Dictionary<string, object?>())
                        {
                            ["review_task_id"] = taskId, ["template_code"] = t.Code, ["subject_kind"] = s.SubjectKind, ["subject_id"] = s.SubjectId, ["event_audit_id"] = row.Id,
                            ["triggered_by_event"] = s.TriggeredByEvent, ["triggered_by_ref"] = s.TriggeredByRef,
                        };
                        await audit.WriteAsync(new AuditEntry(created, ReviewEntityTypes.Task, taskId, null, p, null, SiteId: s.SiteId), ct);
                    }
                }
                catch (DomainException ex)
                {
                    log.LogWarning("Review template {TemplateId} made no task from an event: {Reason}", t.Id, ex.Message);
                }
            }
        }

        if (defaults.Count == 0) return;
        if (kind == SubjectWorkOrder)
        {
            site = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == subjectId).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct);
        }

        if (site is not { } siteId) return;
        foreach (var t in defaults)
        {
            try
            {
                if (await reviews.CreateFromEventAsync(t, kind, subjectId, siteId, reference, ct) is not null) n.Tasks++;
            }
            catch (DomainException ex)
            {
                // the template's clock template is retired or not in force for the event's date: the event is consumed for this template
                log.LogWarning("Review template {TemplateId} made no task from an event: {Reason}", t.Id, ex.Message);
            }
        }
    }

    /// <summary>Run 13 R4 (FLT-49-AC1): the created-payload key of a hook's "write the event only when started late" request.</summary>
    public const string LateOnlyKey = "when_started_late";

    /// <summary>
    /// Run 13 R4 (FLT-49-AC1): true when the task's due clock was already past its due at the start (its due instant, else its due date before
    /// the site's today); the clock is then breached from the start (deadline_status breached, breached_at now).
    /// </summary>
    private async Task<bool> BreachedAtStartAsync(Guid taskId, CancellationToken ct)
    {
        var clockId = await db.Set<ReviewTask>().AsNoTracking().Where(r => r.Id == taskId).Select(r => r.ClockId).SingleOrDefaultAsync(ct);
        if (clockId is not { } id) return false;
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == id, ct);
        var passed = c.DueAt is { } dueAt ? dueAt <= c.CreatedAt : c.SiteTzId is { } zone && c.DueLocalDate < Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(c.CreatedAt, zone);
        // Run 13 R4 (FLT-49-AC1, seam G8): on such a clock late_entry means started past its due (keyed after the deadline), not the
        // generic late-entry minutes of a clock entered after its start
        if (c.LateEntry != passed) c.LateEntry = passed;
        if (passed && c.DeadlineStatus == DS.Running)
        {
            c.DeadlineStatus = DS.Breached;
            c.BreachedAt = c.CreatedAt;
        }

        await db.SaveChangesAsync(ct);
        return passed;
    }

    /// <summary>Run 12 R3 (S11): the subjects the first hook that decides this template gives (null: no hook decides; the PEN-10 rule applies).</summary>
    private async Task<IReadOnlyList<ReviewEventSubject>?> HookSubjectsAsync(ReviewTaskTemplate t, AuditEvent row, CancellationToken ct)
    {
        var template = new ReviewEventTemplate(t.Id, t.Code, t.PackCode, t.CreateOnEventCode!, t.SubjectKinds, t.ClockTemplateCode, t.RenewsOnComplete);
        var info = new ReviewEventRow(row.Id, row.Action, row.EntityType, row.EntityId, row.SiteId, row.OccurredAt, row.NewValue);
        foreach (var hook in subjectHooks)
        {
            if (await hook.SubjectsAsync(template, info, ct) is { } subjects) return subjects;
        }

        return null;
    }

    /// <summary>PEN-09-AC4: a recompute or correction that no longer crosses leaves its open clocks for a person (one explanation line, audited).</summary>
    private async Task SupersededAsync(AuditEvent row, JsonObject? payload, Counters n, CancellationToken ct)
    {
        if (!Guid.TryParse(Text(payload?["supersedes_run_id"]), out var old)) return;
        var newRun = row.EntityId;
        var root = Guid.TryParse(Text(payload?["root_run_id"]), out var r) ? r : old;
        var open = new[] { DS.Running, DS.Extended, DS.Breached, ClockPauseStatus.Paused };
        var affected = await (from c in db.Set<WorkOrderClock>().AsNoTracking()
                              join t in db.Set<ClockTemplate>().AsNoTracking() on c.ClockTemplateId equals t.Id
                              where c.RuleType == DeadlineClocks.Kind && c.DeadlineStatus != null && open.Contains(c.DeadlineStatus) && c.SourceRunId != newRun
                                    && (c.SourceRunId == old || (c.SubjectKind == ClockSubjectKinds.CalcRun && c.SubjectId == root))
                              select new { c.Id, t.StartEventCode }).ToListAsync(ct);
        if (affected.Count == 0) return;
        var emitted = await db.Set<CalcRun>().AsNoTracking().Where(x => x.Id == newRun).Select(x => x.EmittedEvents).SingleOrDefaultAsync(ct) ?? [];
        foreach (var c in affected)
        {
            var crosses = c.StartEventCode == ClockEventCodes.CalculationEvent ? emitted.Length > 0 : c.StartEventCode is { } code && emitted.Contains(code);
            if (!crosses && await clocks.NoteSourceSupersededAsync(c.Id, newRun, ct)) n.Noted++;
        }
    }

    private async Task<ClockSubject?> SubjectOfAsync(string kind, Guid id, Guid? site, CancellationToken ct)
    {
        if (kind == SubjectWorkOrder)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            // R1-FIX S1: an event audited at one site never starts a clock on another site's order (the event is dropped for that subject)
            return w is null || (site is { } at && at != w.SiteId) ? null : ClockSubject.Order(w);
        }

        return OtherSubjects.Contains(kind) && site is { } s ? new ClockSubject(kind, null, id, s, null) : null;
    }

    /// <summary>
    /// A filter (start, pause or resume): every key of the filter equals the payload value (as text). Run 14 R3 (F1330, F1335): a key is a
    /// dotted path into the payload ("new." and "old." also read the row's new and old values); a filter value that is a list means any of.
    /// </summary>
    private static bool Matches(JsonObject? filter, JsonObject? payload, AuditEvent? row = null)
    {
        if (filter is null || filter.Count == 0) return true;
        JsonObject? old = null;
        var oldRead = false;
        foreach (var (key, value) in filter)
        {
            var actual = Lookup(payload, key);
            if (actual is null && row is not null)
            {
                var dot = key.IndexOf('.', StringComparison.Ordinal);
                if (dot > 0 && key[..dot] == "new") actual = Lookup(payload, key[(dot + 1)..]);
                else if (dot > 0 && key[..dot] == "old")
                {
                    if (!oldRead)
                    {
                        old = row.OldValue is null ? null : JsonNode.Parse(row.OldValue) as JsonObject;
                        oldRead = true;
                    }

                    actual = Lookup(old, key[(dot + 1)..]);
                }
            }

            if (actual is null) return false;
            var text = Text(actual);
            var ok = value is JsonArray anyOf
                ? anyOf.Any(v => string.Equals(text, Text(v), StringComparison.Ordinal))
                : string.Equals(text, Text(value), StringComparison.Ordinal);
            if (!ok) return false;
        }

        return true;
    }

    /// <summary>The node at a key of the object: the key itself, else its dotted path.</summary>
    private static JsonNode? Lookup(JsonObject? o, string key)
    {
        if (o is null) return null;
        if (o.TryGetPropertyValue(key, out var direct)) return direct;
        JsonNode? at = o;
        foreach (var part in key.Split('.'))
        {
            if (at is not JsonObject obj || !obj.TryGetPropertyValue(part, out at)) return null;
        }

        return at;
    }

    private static JsonObject? ParseFilter(string? json) => json is null ? null : JsonNode.Parse(json) as JsonObject;

    /// <summary>The asset (or other subject) a pause or resume event is about: the payload key a listening code names, else the row's own entity.</summary>
    private static Guid SubjectOfEvent(AuditEvent row, JsonObject? payload, IReadOnlyList<PauseRule> rules2)
    {
        var listening = rules2.Where(r => r.PauseAction == row.Action).Select(r => r.PauseCode).Concat(rules2.Where(r => r.ResumeAction == row.Action).Select(r => r.ResumeCode));
        foreach (var code in listening)
        {
            if (code is not null && ClockEventCodes.SubjectPayloadKeyOf.TryGetValue(code, out var key) && Guid.TryParse(Text(Lookup(payload, key)), out var id)) return id;
        }

        return row.EntityId;
    }

    // ------------------------------------------------------------------------------------------------ Run 14 R3: hosted review-task starts

    /// <summary>
    /// Run 14 R3 (RR12, spec 3.3, H4, H6): a hosted clock template starts as the review task of each hosting template: the first hook that decides
    /// names the subjects (else the event's own subject when the template lists its kind); no subject writes start_refused no_record; a start
    /// date before the first version in force writes start_refused not_effective. A task already made from this start key, or open on the subject,
    /// makes nothing (idempotent; a second worker's unique conflict counts as done).
    /// </summary>
    private async Task HostedStartAsync(Listener l, IReadOnlyList<ReviewTaskTemplate> hosts, AuditEvent row, DateTimeOffset occurred, string reference, Guid? sourceRunId,
        short depth, string defaultKind, Guid defaultSubject, Counters n, CancellationToken ct)
    {
        if (sourceRunId is { } newRun)
        {
            // REF-30-AC4: a restated run of a root already started (the same start key) still crosses: its open clocks record the new run, nothing starts
            var started = await db.Set<WorkOrderClock>().AsNoTracking()
                .Where(c => c.RuleType == DeadlineClocks.Kind && c.ClockTemplateId == l.TemplateId && c.StartEventRef == reference && c.SourceRunId != newRun)
                .Select(c => c.Id).ToListAsync(ct);
            foreach (var id in started)
                if (await clocks.NoteSourceRestatedAsync(id, newRun, ct)) n.Noted++;
            if (started.Count > 0) return;
        }

        foreach (var t in hosts.Where(t => t.CreatedAt <= row.OccurredAt))
        {
            var template = new ReviewEventTemplate(t.Id, t.Code, t.PackCode, l.Code, t.SubjectKinds, t.ClockTemplateCode, t.RenewsOnComplete);
            var info = new ReviewEventRow(row.Id, row.Action, row.EntityType, row.EntityId, row.SiteId, row.OccurredAt, row.NewValue);
            IReadOnlyList<ReviewEventSubject>? subjects = null;
            foreach (var hook in subjectHooks)
            {
                if (await hook.SubjectsAsync(template, info, ct) is { } decided)
                {
                    subjects = decided;
                    break;
                }
            }

            subjects ??= t.SubjectKinds.Contains(defaultKind) && row.SiteId is { } site ? [new ReviewEventSubject(defaultKind, defaultSubject, site, occurred)] : [];
            if (subjects.Count == 0)
            {
                await RefuseAsync(l, t, row, reference, NoRecord, $"No subject was found for the {l.Code} start event; no clock was started.", occurred, null, n, ct);
                continue;
            }

            foreach (var s in subjects)
            {
                var taskRef = l.Policy == ClockRepeatPolicies.EachEvent || reference.StartsWith("calc:", StringComparison.Ordinal) ? reference : $"{reference}:{s.SubjectId:N}";
                try
                {
                    var taskId = await reviews.CreateFromEventAsync(t, s.SubjectKind, s.SubjectId, s.SiteId, taskRef, ct, s.StartAt, s.TriggeredByEvent, s.TriggeredByRef,
                        new SubjectClockStart(reference, sourceRunId, depth, s.StartLocalDate, s.SiteTzId));
                    if (taskId is not null)
                    {
                        n.Started++;
                        n.Tasks++;
                    }
                }
                catch (CodedException ex) when (ex.Code == ClockCodes.NotEffective)
                {
                    db.ChangeTracker.Clear();
                    await RefuseAsync(l, t, row, reference, NotEffective, ex.Message, s.StartAt, s.SubjectId, n, ct);
                }
                catch (DomainException ex)
                {
                    db.ChangeTracker.Clear();
                    log.LogWarning("Review template {TemplateId} made no task from a clock start event: {Reason}", t.Id, ex.Message);
                }
            }
        }
    }

    /// <summary>
    /// Run 14 R3 (spec 3.3, H4): clocks.clock.start_refused once per template, start key and reason (a cursor reset or a second worker writes no
    /// second row) and the content's start_refused_notice to its audience at the event's site. Run 14 review fix R3-1: and per subject (a shared
    /// start key such as event:&lt;code&gt; refused for two subjects is two rows and two notices; no subject (no_record) is keyed by none).
    /// </summary>
    private async Task RefuseAsync(Listener l, ReviewTaskTemplate host, AuditEvent row, string reference, string reason, string message, DateTimeOffset startAt, Guid? subjectId,
        Counters n, CancellationToken ct)
    {
        var subjectKey = subjectId?.ToString("D") ?? string.Empty;
        var done = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM audit.audit_event
            WHERE action = {ClockLifecycleEvents.StartRefused} AND entity_id = {l.TemplateId} AND new_value ->> 'start_event_ref' = {reference} AND new_value ->> 'reason' = {reason}
              AND coalesce(new_value ->> 'subject_id', '') = {subjectKey}
            """).SingleAsync(ct);
        if (done > 0) return;
        await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.StartRefused, ClockEntityTypes.Template, l.TemplateId, null,
            new Dictionary<string, object?>
            {
                ["reason"] = reason, ["template_code"] = l.TemplateCode, ["start_event_code"] = l.Code, ["review_template_code"] = host.Code, ["start_event_ref"] = reference, ["event_audit_id"] = row.Id,
                ["event_action"] = row.Action, ["event_entity_type"] = row.EntityType, ["event_entity_id"] = row.EntityId, ["start_at"] = startAt,
                ["subject_id"] = subjectId,
            }, message, SiteId: row.SiteId), ct);
        n.Refused++;
        if (row.SiteId is not { } site || await NoticeTypeAsync(l.TemplateId, l.TemplateCode, site, ct) is not { } type) return;
        await audience.NotifyAudienceAsync(type, site, new Dictionary<string, string>
        {
            ["template_code"] = l.TemplateCode, ["reason"] = reason, ["start_date"] = startAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        }, ClockEntityTypes.Template, l.TemplateId, $"clocks.start_refused:{l.TemplateId:N}:{reason}:{reference}" + (subjectId is { } sid ? $":{sid:N}" : string.Empty), null, ct);
    }

    /// <summary>The notification type the template's content names for a refused start (clock item key start_refused_notice), or null.</summary>
    private async Task<string?> NoticeTypeAsync(Guid templateId, string code, Guid siteId, CancellationToken ct)
    {
        var packId = await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.Id == templateId).Select(t => t.PackId).SingleOrDefaultAsync(ct);
        if (packId is not { } pack) return null;
        var content = await PackContentPins.SwitchedOn(db, pack, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct)
                      ?? await PackContentPins.SwitchedOn(db, pack, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject root) return null;
        var item = (root["clock_templates"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(i => Text(i["code"]) == code);
        return item is null ? null : Text(item[StartRefusedNoticeKey]);
    }

    private static string? Text(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => n.ToJsonString(),
    };

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : int.TryParse(Text(n), NumberStyles.Integer, CultureInfo.InvariantCulture, out var j) ? j : null;

    private static DateTimeOffset? Instant(JsonNode? n) =>
        Text(n) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
