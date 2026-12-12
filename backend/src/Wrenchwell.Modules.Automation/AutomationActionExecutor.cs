using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using C = Wrenchwell.Modules.Automation.AutomationCatalogData;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// Runs the actions of a pending run (Automation spec 6.1 step 4, 6.2, 6.6, 6.8; K135, K137; PLT-61 AC2/AC3), in index order, each as the
/// system actor with ActorKind.Rule, named "Rule R-0007 &lt;name&gt;", the run id as provenance (request_id and client_operation_key), never
/// as the person who saved or enabled the rule. Each action has its own savepoint and its idempotency key (run, index): a done action is
/// never repeated, a restart resumes at the first pending one. A failing action is retried after the backoff until the retry limit (rule
/// data), then the run is failed and audited; the error text is bounded and never carries an address or a message body (CSE-17). Writes go
/// only through the Contracts ports (IWorkOrderRulePort, INotifier); no outside call is made.
/// </summary>
public sealed class AutomationActionExecutor(
    AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, INotifier notifier, IAccessEvaluator evaluator, IWorkOrderRulePort orders,
    IRetentionStamper stamper, AutomationEvaluator facts, ILogger<AutomationActionExecutor> log)
{
    private const string Savepoint = "ww_automation_action";
    private const string NoticeSavepoint = "ww_automation_notice";

    /// <summary>Sets the rule actor for the run (K137): the system actor id, kind rule, the rule's code and name, the run id as provenance.</summary>
    public void UseRuleActor(string code, string name, Guid runId)
    {
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.Rule;
        actor.ActorName = AutomationJson.Bounded($"Rule {code} {name}", 200);
        actor.RequestId = runId;
        actor.ClientOperationKey = V.AuditOperationKeyPrefix + runId.ToString("D");
        actor.Source = "job";
    }

    /// <summary>Back to the system job between runs.</summary>
    public void UseSystemActor()
    {
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} (automation)";
        actor.RequestId = Ids.New();
        actor.ClientOperationKey = null;
        actor.Source = "job";
    }

    /// <summary>The run-outcome audit event (actor kind rule, entity run; K140). Written in the run's transaction.</summary>
    public async Task AuditRunAsync(AutomationRun run, string action, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(action, AutomationEntityTypes.Run, run.Id, null,
            new
            {
                rule_id = run.RuleId, rule_code = run.RuleCode, rule_version = run.RuleVersion, trigger_event = run.TriggerEvent, event_audit_id = run.EventAuditId,
                synthetic_event_id = run.SyntheticEventId, subject_type = run.SubjectType, subject_id = run.SubjectId, outcome = run.Outcome, reason_code = run.ReasonCode,
                caused_by_run_id = run.CausedByRunId, depth = run.Depth, attempts = run.Attempts,
            }, null, run.SiteId), ct);

    /// <summary>Stamps a final run for the retention engine (K132), except a run whose action created a work order: it is kept with the order.</summary>
    public async Task StampAsync(AutomationRun run, bool madeOrder, CancellationToken ct)
    {
        if (madeOrder) return;
        await stamper.StampAsync(AutomationRecordTypes.Run, run.Id, run.StartedAt ?? clock.UtcNow, ct);
    }

    /// <summary>
    /// One attempt of a pending run: every pending action in order. Returns the run's outcome after the attempt (pending when it will be retried).
    /// The run and its action rows are read again here (a rolled-back savepoint clears the change tracker).
    /// </summary>
    public async Task<string> AttemptAsync(Guid runId, EngineConfig cfg, CancellationToken ct)
    {
        var run = await db.Set<AutomationRun>().SingleAsync(r => r.Id == runId, ct);
        var rule = await db.Set<AutomationRule>().AsNoTracking().SingleAsync(r => r.Id == run.RuleId, ct);
        var version = await db.Set<AutomationRuleVersion>().AsNoTracking().SingleAsync(v => v.RuleId == rule.Id && v.Version == run.RuleVersion, ct);
        var definitions = AutomationJson.Actions(version.Actions);
        var subject = await facts.FactsAsync(run.SubjectType ?? string.Empty, run.SubjectId ?? Guid.Empty, run.SiteId, ct);
        UseRuleActor(rule.Code, rule.Name, run.Id);
        try
        {
            var now = clock.UtcNow;
            var madeOrder = await db.Set<AutomationRunAction>().AsNoTracking()
                .AnyAsync(a => a.RunId == run.Id && a.Kind == V.ActionCreateWorkOrder && a.State == V.ActionDone, ct);
            // G4-B3 (CSE-B3): before EVERY attempt (the first and each retry) the rule must still be enabled on the version that ran, and the
            // record (read again) still inside that version's sites; otherwise the run ends skipped with the reason and nothing more is done
            var before = RunRefusal(rule, version, run, subject);
            if (before is not null) return await RefuseAsync(run.Id, null, before, madeOrder, ct);

            run.Attempts++;
            run.NextAttemptAt = null;
            await db.SaveChangesAsync(ct);
            var pending = await db.Set<AutomationRunAction>().AsNoTracking().Where(a => a.RunId == run.Id && a.State == V.ActionPending)
                .OrderBy(a => a.ActionIndex).Select(a => new { a.Id, a.ActionIndex }).ToListAsync(ct);
            foreach (var p in pending)
            {
                var definition = definitions.FirstOrDefault(d => d.Index == p.ActionIndex);
                if (definition is not null && definition.Kind != V.ActionNotify)
                {
                    // G4-B3: before each non-notify action the facts are read again (an earlier action or rule, or a person, may have changed the
                    // record) and the K138 refusals, the scope and the enabler's verbs are re-run on them: a set_field priority is compared with
                    // the CURRENT rank, so a safety order's priority is never lowered
                    subject = await facts.FactsAsync(run.SubjectType ?? string.Empty, run.SubjectId ?? Guid.Empty, run.SiteId, ct);
                    var why = RunRefusal(rule, version, run, subject)
                              ?? await facts.ActionRefusalAsync([definition], subject, cfg, ct)
                              ?? AutomationEvaluator.PermissionRefusal([definition], rule.EnabledSnapshot, subject.SiteId);
                    if (why is not null)
                    {
                        log.LogWarning("Automation run {RunId} action {Index} refused at execution ({Reason})", run.Id, p.ActionIndex, why);
                        return await RefuseAsync(run.Id, (p.Id, $"{definition.Kind} refused: {why}"), why, madeOrder, ct);
                    }
                }

                var (ok, result, code, error) = await OneAsync(run, rule, definition, subject, ct);
                var row = await db.Set<AutomationRunAction>().SingleAsync(a => a.Id == p.Id, ct);
                run = await db.Set<AutomationRun>().SingleAsync(r => r.Id == runId, ct);
                row.Attempts++;
                row.StartedAt ??= now;
                if (ok)
                {
                    row.State = V.ActionDone;
                    row.Result = result is null ? null : AutomationJson.Serialize(result);
                    row.FinishedAt = clock.UtcNow;
                    if (definition?.Kind == V.ActionCreateWorkOrder) madeOrder = true;
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                row.ErrorText = AutomationJson.Bounded(error ?? code ?? V.ReasonActionError, V.ErrorTextMax);
                // a safeguard refusal reported by the action itself ends the run skipped with its reason (G4-B3; the failed CHECK takes no denied_safeguard)
                if (code is not null && SkipReasons.Contains(code))
                {
                    await db.SaveChangesAsync(ct);
                    return await RefuseAsync(run.Id, null, code, madeOrder, ct); // the refused row already carries its error text
                }

                // a refusal of the target (retired team, unknown template) is final; an error is retried until the limit (rule data)
                var final = code is not null || run.Attempts >= cfg.RetryLimit;
                if (!final)
                {
                    run.NextAttemptAt = now.AddSeconds(cfg.RetryBackoffSeconds);
                    run.ErrorText = row.ErrorText;
                    await db.SaveChangesAsync(ct);
                    log.LogWarning("Automation run {RunId} action {Index} failed (attempt {Attempt}); retried later", run.Id, p.ActionIndex, run.Attempts);
                    return V.OutcomePending;
                }

                row.State = V.ActionFailed;
                row.FinishedAt = clock.UtcNow;
                foreach (var rest in await db.Set<AutomationRunAction>().Where(a => a.RunId == run.Id && a.State == V.ActionPending && a.Id != row.Id).ToListAsync(ct))
                {
                    rest.State = V.ActionSkipped;
                    rest.FinishedAt = clock.UtcNow;
                }

                await db.SaveChangesAsync(ct);
                run.Outcome = V.OutcomeFailed;
                run.ReasonCode = code ?? V.ReasonRetryExhausted;
                run.ErrorText = row.ErrorText;
                run.FinishedAt = clock.UtcNow;
                await db.SaveChangesAsync(ct);
                await AuditRunAsync(run, AutomationEvents.RunFailed, ct);
                await StampAsync(run, madeOrder, ct);
                await FailedNoticeAsync(run, rule, ct);
                log.LogWarning("Automation run {RunId} failed after {Attempts} attempt(s) ({Reason})", run.Id, run.Attempts, run.ReasonCode);
                return V.OutcomeFailed;
            }

            run = await db.Set<AutomationRun>().SingleAsync(r => r.Id == runId, ct);
            run.Outcome = V.OutcomeExecuted;
            run.ReasonCode = null;
            run.ErrorText = null;
            run.FinishedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await AuditRunAsync(run, AutomationEvents.RunExecuted, ct);
            await StampAsync(run, madeOrder, ct);
            return V.OutcomeExecuted;
        }
        finally
        {
            UseSystemActor();
        }
    }

    /// <summary>The refusals found at execution time that end a pending run SKIPPED (M057 lets a pending run become skipped; the reason is exposed as is).</summary>
    private static readonly HashSet<string> SkipReasons = new(StringComparer.Ordinal)
    {
        V.ReasonRuleDisabled, V.ReasonDeniedRegulated, V.ReasonDeniedSafeguard, V.ReasonDeniedScope, V.ReasonDeniedPermission,
    };

    /// <summary>G4-B3: the run-level checks of an attempt: the rule is still enabled on the run's version (rule_disabled), the record is inside that version's sites (denied_scope, G4-B2).</summary>
    private static string? RunRefusal(AutomationRule rule, AutomationRuleVersion version, AutomationRun run, SubjectFacts subject)
    {
        if (rule.State != V.RuleEnabled || rule.EnabledVersion != run.RuleVersion) return V.ReasonRuleDisabled;
        if (version.SiteIds is { } sites && (subject.SiteId is not { } s || !sites.Contains(s))) return V.ReasonDeniedScope;
        return null;
    }

    /// <summary>
    /// Ends a pending run SKIPPED with <paramref name="reason"/> (G4-B3): the refused action (when one is named) and every other pending action are
    /// skipped (the refused one carries the refusal in its error text), done actions stay done; the run is audited automation.run.skipped and stamped.
    /// </summary>
    private async Task<string> RefuseAsync(Guid runId, (Guid Id, string? Error)? refused, string reason, bool madeOrder, CancellationToken ct)
    {
        var at = clock.UtcNow;
        foreach (var rest in await db.Set<AutomationRunAction>().Where(a => a.RunId == runId && a.State == V.ActionPending).ToListAsync(ct))
        {
            rest.State = V.ActionSkipped;
            rest.StartedAt ??= at;
            rest.FinishedAt = at;
            if (refused is { } r && rest.Id == r.Id)
            {
                rest.Attempts++;
                rest.ErrorText = AutomationJson.Bounded(r.Error ?? reason, V.ErrorTextMax);
            }
        }

        await db.SaveChangesAsync(ct);
        var run = await db.Set<AutomationRun>().SingleAsync(r => r.Id == runId, ct);
        run.Outcome = V.OutcomeSkipped;
        run.ReasonCode = reason;
        run.NextAttemptAt = null;
        run.FinishedAt = at;
        await db.SaveChangesAsync(ct);
        await AuditRunAsync(run, AutomationEvents.RunSkipped, ct);
        await StampAsync(run, madeOrder, ct);
        return V.OutcomeSkipped;
    }

    /// <summary>One action in its own savepoint: (done, result) or (refusal code) or (error text). Never throws for an action failure.</summary>
    private async Task<(bool Ok, object? Result, string? Code, string? Error)> OneAsync(AutomationRun run, AutomationRule rule, RuleAction? a, SubjectFacts subject, CancellationToken ct)
    {
        if (a is null) return (false, null, V.ReasonTargetInvalid, "The action is not in the version that ran.");
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var (ok, result, code) = await ExecuteAsync(run, rule, a, subject, ct);
            if (tx is not null)
            {
                if (ok) await tx.ReleaseSavepointAsync(Savepoint, ct);
                else await tx.RollbackToSavepointAsync(Savepoint, ct);
            }

            if (!ok) db.ChangeTracker.Clear();
            return (ok, result, code, ok ? null : $"{a.Kind} refused: {code}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            // CSE-17: the reason is the error's kind and our own code, never the exception text (a transport error can carry an address)
            var kind = ex is DomainException d ? d.Code ?? d.GetType().Name : ex.GetType().Name;
            var code = ex is ValidationException or NotFoundException ? V.ReasonTargetInvalid : null;
            return (false, null, code, $"{a.Kind} failed: {kind}");
        }
    }

    private async Task<(bool Ok, object? Result, string? Code)> ExecuteAsync(AutomationRun run, AutomationRule rule, RuleAction a, SubjectFacts subject, CancellationToken ct)
    {
        switch (a.Kind)
        {
            case V.ActionNotify:
                return await NotifyAsync(run, rule, a, subject, ct);
            case V.ActionAssign:
                if (a.Id("teamId") is not { } team) return (true, new { queue = true }, null); // left in the site queue
                var assigned = await orders.AssignTeamAsync(subject.SubjectId, team, ct);
                return (assigned.Done, assigned.Result, assigned.Done ? null : V.ReasonTargetInvalid);
            case V.ActionSetField:
                if (a.Text("field") != "priority" || a.Text("value") is not { } code || !(await facts.PrioritiesAsync(ct)).TryGetValue(code, out var p) || !p.Active)
                {
                    return (false, null, V.ReasonTargetInvalid);
                }

                var set = await orders.SetPriorityAsync(subject.SubjectId, p.Id, ct);
                return (set.Done, set.Result, set.Done ? null : V.ReasonTargetInvalid);
            case V.ActionCreateWorkOrder:
                if (a.Id("templateId") is not { } template) return (false, null, V.ReasonTargetInvalid);
                var made = await orders.CreateFromTemplateAsync(new RuleWorkOrderRequest(Ids.New(), template, run.Id, subject.IsWorkOrder ? subject.SubjectId : null,
                    subject.IsWorkOrder ? null : subject.AssetId), ct);
                log.LogInformation("Automation run {RunId} created work order {WorkOrderId}", run.Id, made.Id);
                return (true, new { work_order_id = made.Id, number = made.Number }, null);
            default:
                return (false, null, V.ReasonDeniedSafeguard);
        }
    }

    // ------------------------------------------------------------------------------------------------ notify (K135, spec 11)

    private async Task<(bool Ok, object? Result, string? Code)> NotifyAsync(AutomationRun run, AutomationRule rule, RuleAction a, SubjectFacts subject, CancellationToken ct)
    {
        var recipients = await RecipientsAsync(a, subject, ct);
        var message = Render(a.Text("message") ?? string.Empty, rule, subject, run.TriggerEvent);
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subject"] = AutomationJson.Bounded($"{rule.Code} {rule.Name}: {subject.Label ?? C.EventLabel(run.TriggerEvent ?? string.Empty)}", 300),
            ["body"] = message.Length > 0 ? message : $"{C.EventLabel(run.TriggerEvent ?? string.Empty)}: {subject.Label}",
        };
        if (recipients.Count == 0) return (true, new { recipients = 0 }, null);
        var result = await notifier.NotifyAsync(new NotifyRequest(AutomationNotificationTypes.RuleNotify, recipients, data, subject.SubjectType, subject.SubjectId,
            $"{AutomationNotificationTypes.RuleNotify}:{rule.Id:N}:{subject.SubjectId:N}:{run.Id:N}"), ct);
        return (true, new { recipients = result.Recipients.Count }, null);
    }

    /// <summary>The recipients of a notify action: active people of the kind, then only those who may view the record at its site (spec 6.2).</summary>
    private async Task<List<Guid>> RecipientsAsync(RuleAction a, SubjectFacts subject, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var kind = a.Text("recipients") ?? a.Text("recipientKind");
        List<Guid> candidates = kind switch
        {
            C.RecipientRole when a.Id("roleId") is { } role => await db.Set<RoleAssignment>().AsNoTracking()
                .Where(r => r.RoleId == role && r.EffectiveFrom <= now && (r.EffectiveTo == null || r.EffectiveTo > now)).Select(r => r.UserId).Distinct().ToListAsync(ct),
            C.RecipientTeam when a.Id("teamId") is { } team => await TeamMembersAsync([team], ct),
            C.RecipientAssignee => await AssigneesAsync(subject, ct),
            C.RecipientSupervisors => await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active").Select(u => u.Id).ToListAsync(ct),
            _ => [],
        };
        var active = await db.Set<AppUser>().AsNoTracking().Where(u => candidates.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        // G4-B8 (CSE-B8): the area that decides who may see the record: assets, scheduling (an inspection instance or a PM cycle), else work orders
        var area = subject.SubjectType switch
        {
            AutomationTriggerEvents.SubjectAsset => Areas.Assets,
            AutomationTriggerEvents.SubjectInspection or AutomationTriggerEvents.SubjectPmCycle => Areas.Scheduling,
            AutomationTriggerEvents.SubjectClock => Areas.Clocks, // Run 14 R7 (REF-70, F1466): who may see the clock at its site
            _ => Areas.WorkOrders,
        };
        var result = new List<Guid>();
        foreach (var user in active)
        {
            var access = await evaluator.ForUserAsync(user, null, ct);
            if (kind == C.RecipientSupervisors && !(subject.SiteId is { } ss ? access.HasForSite(Areas.WorkOrders, Actions.Approve, ss) : access.Has(Areas.WorkOrders, Actions.Approve))) continue;
            var sees = subject.SiteId is { } site ? access.HasForSite(area, Actions.View, site) : access.Has(area, Actions.View);
            if (sees) result.Add(user);
        }

        return result;
    }

    private async Task<List<Guid>> TeamMembersAsync(IReadOnlyCollection<Guid> teams, CancellationToken ct) =>
        await db.Set<TeamMember>().AsNoTracking().Where(m => teams.Contains(m.TeamId) && m.LeftOn == null).Select(m => m.UserId).Distinct().ToListAsync(ct);

    private async Task<List<Guid>> AssigneesAsync(SubjectFacts subject, CancellationToken ct)
    {
        if (!subject.IsWorkOrder) return [];
        var rows = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(x => x.WorkOrderId == subject.SubjectId && x.State == WorkOrderAssignmentValues.Active)
            .Select(x => new { x.AssigneeUserId, x.AssigneeTeamId }).ToListAsync(ct);
        var people = rows.Where(r => r.AssigneeUserId is not null).Select(r => r.AssigneeUserId!.Value).ToList();
        var teams = rows.Where(r => r.AssigneeTeamId is not null).Select(r => r.AssigneeTeamId!.Value).ToList();
        if (teams.Count > 0) people.AddRange(await TeamMembersAsync(teams, ct));
        return [.. people.Distinct()];
    }

    /// <summary>The message with its allow-listed placeholders filled (spec 6.2: no cost or internal comment text is offered).</summary>
    public static string Render(string template, AutomationRule rule, SubjectFacts subject, string? trigger) =>
        C.Placeholder.Replace(template, m =>
        {
            var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return key switch
            {
                "number" => subject.Label ?? string.Empty,
                "title" => subject.Title ?? string.Empty,
                "site" => subject.Values.TryGetValue("site", out var s) ? AutomationJson.Invariant(s) : string.Empty,
                "priority" => subject.PriorityLabel ?? string.Empty,
                "status" => subject.Status ?? string.Empty,
                "type" => subject.TypeLabel ?? string.Empty,
                "rule" => $"{rule.Code} {rule.Name}",
                "event" => C.EventLabel(trigger ?? string.Empty),
                _ => m.Value,
            };
        });

    /// <summary>automation_run_failed to the administrators (spec 11; a failing notifier never undoes the recorded failure).</summary>
    private async Task FailedNoticeAsync(AutomationRun run, AutomationRule rule, CancellationToken ct) =>
        await NoticeAsync(AutomationNotificationTypes.RunFailed, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subject"] = AutomationJson.Bounded($"Automation run failed: {rule.Code} {rule.Name}", 300),
            ["body"] = $"The run of rule {rule.Code} on {run.SubjectType} failed after {run.Attempts} attempt(s) ({run.ReasonCode}). Open the run log to review it.",
        }, AutomationEntityTypes.Run, run.Id, $"{AutomationNotificationTypes.RunFailed}:{run.Id:N}", ct);

    /// <summary>A notice to the organization's administrators in its own savepoint: a failure is logged (type only) and never rolls back the caller.</summary>
    public async Task NoticeAsync(string type, IReadOnlyDictionary<string, string> data, string? subjectType, Guid? subjectId, string dedupe, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(NoticeSavepoint, ct);
        try
        {
            await notifier.NotifyAdministratorsAsync(type, data, subjectType, subjectId, dedupe, ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(NoticeSavepoint, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(NoticeSavepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            log.LogWarning("Automation notice {Type} was not sent ({ErrorType})", type, ex.GetType().Name);
        }
    }

    public static JsonObject? Parse(string? json) => json is null ? null : JsonNode.Parse(json) as JsonObject;
}
