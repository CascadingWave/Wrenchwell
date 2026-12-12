using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// KPI threshold alerts (RPT-04, D9, A5, C-07; r3_contract.md section 5; K312). A rule watches one KPI at one site or at every site the
/// owner may read (one firing per site), comparing the latest CURRENT snapshot of its period kind with a fixed threshold (below | above) or
/// the target in force (below_target | above_target). Rules need reports.edit plus the KPI's source verb at the site, and view_costs for a
/// cost KPI. Recipients are USERS of the organization only (422 recipient_invalid otherwise; no address is stored). Retire only.
/// Evaluation runs in the snapshot job after the snapshots (system actor, the job's unit of work): the dedupe key
/// kpi_alert:{rule}:{site}:{kind}:{period} is unique per organization, so a re-run or a second worker fires nothing twice; once per crossing:
/// a rule that stays breached fires again only after a period back in range since its last firing (re-arm derived from the firings and the
/// previous snapshots, no state table); a re-fire inside cooldown_hours of the last notified firing is recorded suppressed, nobody is
/// notified. Per recipient the job evaluates THAT person's access (IAccessEvaluator through the gate): a recipient without the source verb at
/// the site, or without view_costs there for a cost KPI, is skipped (no notice, no email, no figure) and counted in reporting.alert.fired.
/// Delivery is an in-app notification plus an ENQUEUED email through INotifier only.
/// </summary>
public sealed class KpiAlertService(AppDbContext db, ReportAccess gate, KpiStore store, KpiTargetService targets, IAccessEvaluator evaluator, INotifier notifier,
    IAuditWriter audit, IClock clock, RuleLookup rules, ILogger<KpiAlertService> log)
{
    private const int NameMin = 2;
    private const int NameMax = 80;
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int HistoryRows = 50;
    private const int HoursPerDay = 24;
    private const int DaysPerWeek = 7;
    private const int DaysPerMonth = 30;
    private const string Savepoint = "kpi_alerts";

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<KpiAlertView>> ListAsync(bool retired, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var q = db.Set<KpiAlertRule>().AsNoTracking();
        if (!retired) q = q.Where(r => r.State != Run6ReportingValues.StateRetired);
        var rows = await q.OrderBy(r => r.Name).ToListAsync(ct);
        var defs = await DefinitionsAsync(ct);
        var visible = new List<KpiAlertRule>();
        foreach (var r in rows)
        {
            if (defs.GetValueOrDefault(r.KpiDefinitionId) is not { } d || KpiComputeRegistry.Find(d.ComputeKey) is not { } f) continue;
            try
            {
                var scope = await gate.ScopeAsync(f.Sources, null, ct);
                if (r.SiteId is { } s && !scope.Covers(s)) continue;
                if (await NeedsCostAsync(d, ct) && !scope.CostAllowed && !(r.SiteId is { } one && await gate.CostAllowedAtAsync(one, ct))) continue;
                visible.Add(r);
            }
            catch (DomainException e) when (e.Status == 403)
            {
                // no source verb: the KPI's rules are not listed
            }
        }

        return await ViewsAsync(visible, defs, history: false, ct);
    }

    public async Task<KpiAlertView> GetAsync(Guid id, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var r = await db.Set<KpiAlertRule>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Alert rule");
        var defs = await DefinitionsAsync(ct);
        await EnsureRuleAccessAsync(r, defs, ct);
        return (await ViewsAsync([r], defs, history: true, ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ writes (AR1 to AR5)

    public async Task<KpiAlertView> CreateAsync(KpiAlertBody body, CancellationToken ct)
    {
        var code = KpiLibraryService.Clean(body.KpiCode)
                   ?? throw new CodedException(422, ReportingDashErrors.AlertKpiRequired, "Choose the KPI the alert watches.", KpiLibraryService.Errors("kpiCode", "Choose a KPI."));
        var (d, _) = await KpiForWriteAsync(code, body.SiteId, ct);
        var spec = await ValidateAsync(body, d, ct);
        await EnsureNameFreeAsync(spec.Name, null, ct);
        var recipients = await RecipientsAsync(body.Recipients, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var rule = new KpiAlertRule
        {
            OrgId = orgId, Id = Ids.New(), KpiDefinitionId = d.Id, SiteId = body.SiteId, Name = spec.Name, Comparison = spec.Comparison, Threshold = spec.Threshold,
            PeriodKind = spec.PeriodKind, CooldownHours = spec.CooldownHours, OwnerUserId = gate.ActorId, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
        };
        db.Add(rule);
        foreach (var u in recipients) db.Add(Recipient(orgId, rule.Id, u, now));
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.AlertSaved, ReportingEntityTypes.KpiAlertRule, rule.Id, null,
            new { kind = "created", name = rule.Name, kpi = d.Code, site_id = rule.SiteId, comparison = rule.Comparison, threshold = rule.Threshold, period_kind = rule.PeriodKind,
                  cooldown_hours = rule.CooldownHours, recipients }, null, rule.SiteId), ct);
        return await GetAfterWriteAsync(rule.Id, ct);
    }

    public async Task<KpiAlertView> UpdateAsync(Guid id, KpiAlertBody body, CancellationToken ct)
    {
        var rule = await db.Set<KpiAlertRule>().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Alert rule");
        var defs = await DefinitionsAsync(ct);
        var current = defs.GetValueOrDefault(rule.KpiDefinitionId) ?? throw new NotFoundException("Alert rule");
        await EnsureRuleAccessAsync(rule, defs, ct);
        if (rule.State == Run6ReportingValues.StateRetired) throw new CodedException(409, ReportingDashErrors.AlertRuleRetired, "This alert rule is retired and cannot change.");
        if (KpiLibraryService.Clean(body.KpiCode) is { } code && code != current.Code)
            throw new ValidationException("kpiCode", "A rule's KPI does not change; make a new rule for another KPI.");
        if (body.RowVersion is { } rv && rv != rule.RowVersion) throw new ConcurrencyException(new { rule.Id, rule.RowVersion });
        await KpiForWriteAsync(current.Code, body.SiteId, ct);
        var spec = await ValidateAsync(body, current, ct);
        if (!string.Equals(spec.Name, rule.Name, StringComparison.OrdinalIgnoreCase)) await EnsureNameFreeAsync(spec.Name, rule.Id, ct);
        var recipients = await RecipientsAsync(body.Recipients, ct);
        var before = new { name = rule.Name, site_id = rule.SiteId, comparison = rule.Comparison, threshold = rule.Threshold, period_kind = rule.PeriodKind, cooldown_hours = rule.CooldownHours };
        var now = clock.UtcNow;
        rule.Name = spec.Name;
        rule.SiteId = body.SiteId;
        rule.Comparison = spec.Comparison;
        rule.Threshold = spec.Threshold;
        rule.PeriodKind = spec.PeriodKind;
        rule.CooldownHours = spec.CooldownHours;
        rule.UpdatedAt = now;
        rule.UpdatedBy = gate.ActorId;
        var lines = await db.Set<KpiAlertRecipient>().Where(x => x.AlertRuleId == rule.Id && x.RemovedAt == null).ToListAsync(ct);
        foreach (var l in lines.Where(l => !recipients.Contains(l.UserId)))
        {
            l.RemovedAt = now;
            l.RemovedBy = gate.ActorId;
        }

        await SaveAsync(ct);
        foreach (var u in recipients.Where(u => lines.All(l => l.UserId != u))) db.Add(Recipient(rule.OrgId, rule.Id, u, now));
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.AlertSaved, ReportingEntityTypes.KpiAlertRule, rule.Id, before,
            new { kind = "edited", name = rule.Name, kpi = current.Code, site_id = rule.SiteId, comparison = rule.Comparison, threshold = rule.Threshold,
                  period_kind = rule.PeriodKind, cooldown_hours = rule.CooldownHours, recipients }, null, rule.SiteId), ct);
        return await GetAfterWriteAsync(rule.Id, ct);
    }

    public Task<KpiAlertView> PauseAsync(Guid id, KpiAlertReasonBody body, CancellationToken ct) => TransitionAsync(id, body, "paused", ct);

    public Task<KpiAlertView> ResumeAsync(Guid id, KpiAlertReasonBody body, CancellationToken ct) => TransitionAsync(id, body, "resumed", ct);

    public Task<KpiAlertView> RetireAsync(Guid id, KpiAlertReasonBody body, CancellationToken ct) => TransitionAsync(id, body, "retired", ct);

    private async Task<KpiAlertView> TransitionAsync(Guid id, KpiAlertReasonBody body, string kind, CancellationToken ct)
    {
        var rule = await db.Set<KpiAlertRule>().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Alert rule");
        var defs = await DefinitionsAsync(ct);
        await EnsureRuleAccessAsync(rule, defs, ct);
        if (rule.State == Run6ReportingValues.StateRetired) throw new CodedException(409, ReportingDashErrors.AlertRuleRetired, "This alert rule is already retired.");
        if (body.RowVersion is { } rv && rv != rule.RowVersion) throw new ConcurrencyException(new { rule.Id, rule.RowVersion });
        var reason = KpiLibraryService.Clean(body.Reason);
        if (kind != "resumed" && (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax))
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason ({ReasonMin} to {ReasonMax} characters).",
                KpiLibraryService.Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
        var stateBefore = rule.State;
        var now = clock.UtcNow;
        switch (kind)
        {
            case "paused":
                if (rule.State != Run6ReportingValues.StateActive) throw new ConflictException("Only an active rule is paused.");
                rule.State = Run6ReportingValues.StatePaused;
                rule.PausedReason = reason;
                break;
            case "resumed":
                if (rule.State != Run6ReportingValues.StatePaused) throw new ConflictException("Only a paused rule is resumed.");
                rule.State = Run6ReportingValues.StateActive;
                rule.PausedReason = null;
                break;
            default:
                rule.State = Run6ReportingValues.StateRetired;
                rule.PausedReason = null;
                rule.RetiredAt = now;
                rule.RetiredBy = gate.ActorId;
                rule.RetiredReason = reason;
                break;
        }

        rule.UpdatedAt = now;
        rule.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        var action = kind == "retired" ? ReportingEvents.AlertRetired : ReportingEvents.AlertSaved;
        await audit.WriteAsync(new AuditEntry(action, ReportingEntityTypes.KpiAlertRule, rule.Id, new { state = stateBefore },
            new { kind, state = rule.State, name = rule.Name }, reason, rule.SiteId), ct);
        return await GetAfterWriteAsync(rule.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ evaluation (AR6, the snapshot job)

    /// <summary>
    /// The snapshot job's pass, inside a savepoint of the job's unit of work: a failure here is logged (organization id and error type only)
    /// and rolled back to the savepoint, so the snapshots already written in the run are kept. Null when the pass failed.
    /// </summary>
    public async Task<KpiAlertRunResult?> EvaluateInJobAsync(CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is null) return await EvaluateAsync(ct);
        await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var result = await EvaluateAsync(ct);
            await tx.ReleaseSavepointAsync(Savepoint, ct);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await tx.RollbackToSavepointAsync(Savepoint, ct);
            db.ChangeTracker.Clear();
            log.LogError("KPI alert evaluation failed for organization {OrgId} ({ErrorType})", db.ScopeOrgId, ex.GetType().Name);
            return null;
        }
    }

    public async Task<KpiAlertRunResult> EvaluateAsync(CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var active = await db.Set<KpiAlertRule>().AsNoTracking().Where(r => r.State == Run6ReportingValues.StateActive).OrderBy(r => r.Id).ToListAsync(ct);
        if (active.Count == 0) return new KpiAlertRunResult(0, 0, 0);
        var defs = await DefinitionsAsync(ct);
        var sites = await store.SitesAsync(ct);
        var versions = new Dictionary<Guid, int>();
        var fired = 0;
        var suppressed = 0;
        foreach (var rule in active)
        {
            if (defs.GetValueOrDefault(rule.KpiDefinitionId) is not { } d || KpiComputeRegistry.Find(d.ComputeKey) is not { } f
                                                                         || !KpiComputeRegistry.IsComputed(d.ComputeKey) || KpiComputeRegistry.IsLiveOnly(d.ComputeKey))
                continue;
            List<Guid> ruleSites;
            if (rule.SiteId is { } only) ruleSites = [only];
            else
            {
                try
                {
                    var owner = await gate.ScopeAsync(f.Sources, new ReportPrincipal(rule.OwnerUserId), ct);
                    ruleSites = [.. sites.Keys.Where(owner.Covers).Order()];
                }
                catch (DomainException e) when (e.Status == 403)
                {
                    log.LogWarning("KPI alert rule {RuleId} skipped: its owner no longer reads the KPI", rule.Id);
                    continue;
                }
            }

            var recipients = await db.Set<KpiAlertRecipient>().AsNoTracking().Where(x => x.AlertRuleId == rule.Id && x.RemovedAt == null).Select(x => x.UserId)
                .OrderBy(x => x).ToListAsync(ct);
            foreach (var site in ruleSites)
            {
                var outcome = await EvaluateSiteAsync(orgId, rule, d, f, site, sites.GetValueOrDefault(site)?.Name, recipients, versions, ct);
                if (outcome == Outcome.Fired) fired++;
                else if (outcome == Outcome.Suppressed) suppressed++;
            }
        }

        if (fired > 0 || suppressed > 0) log.LogInformation("KPI alerts for organization {OrgId}: {Fired} fired, {Suppressed} suppressed by the cooldown", orgId, fired, suppressed);
        return new KpiAlertRunResult(active.Count, fired, suppressed);
    }

    private enum Outcome
    {
        None,
        Fired,
        Suppressed,
    }

    private async Task<Outcome> EvaluateSiteAsync(Guid orgId, KpiAlertRule rule, KpiDefinition d, KpiFormula f, Guid site, string? siteName, List<Guid> recipients,
        Dictionary<Guid, int> versions, CancellationToken ct)
    {
        var current = await Current(d.Id, site, rule.PeriodKind).OrderByDescending(s => s.PeriodStart).FirstOrDefaultAsync(ct);
        if (current?.Value is not { } value) return Outcome.None;
        var targetRows = rule.Threshold is not null ? new List<KpiTarget>() : await targets.ForTrendAsync(d.Id, site, includeOrgWide: true, ct);
        decimal? ThresholdAt(DateOnly end) => rule.Threshold ?? KpiTargetService.InForce(targetRows, site, end)?.Value;
        if (ThresholdAt(current.PeriodEnd) is not { } threshold || !Breached(rule.Comparison, value, threshold)) return Outcome.None;
        var key = string.Create(CultureInfo.InvariantCulture, $"kpi_alert:{rule.Id:N}:{site:N}:{rule.PeriodKind}:{current.PeriodStart:yyyy-MM-dd}");
        if (await db.Set<KpiAlertFiring>().AsNoTracking().AnyAsync(x => x.DedupeKey == key, ct)) return Outcome.None;

        var now = clock.UtcNow;
        var cooldown = false;
        var last = await db.Set<KpiAlertFiring>().AsNoTracking()
            .Where(x => x.AlertRuleId == rule.Id && x.SiteId == site && x.PeriodKind == rule.PeriodKind && x.PeriodStart < current.PeriodStart)
            .OrderByDescending(x => x.PeriodStart).FirstOrDefaultAsync(ct);
        if (last is not null)
        {
            // the same crossing unless a period between the last firing and this one was back in range (re-arm, K312)
            var between = await Current(d.Id, site, rule.PeriodKind).Where(s => s.PeriodStart > last.PeriodStart && s.PeriodStart < current.PeriodStart).ToListAsync(ct);
            var recovered = between.Any(b => b.Value is { } v && ThresholdAt(b.PeriodEnd) is { } t && !Breached(rule.Comparison, v, t));
            if (!recovered) return Outcome.None;
            var lastNotified = await db.Set<KpiAlertFiring>().AsNoTracking().Where(x => x.AlertRuleId == rule.Id && x.SiteId == site && !x.SuppressedByCooldown)
                .MaxAsync(x => (DateTimeOffset?)x.FiredAt, ct);
            cooldown = lastNotified is { } at && at.AddHours(rule.CooldownHours) > now;
        }

        var notify = new List<Guid>();
        var skipped = new List<Guid>();
        if (!cooldown)
        {
            foreach (var u in recipients)
            {
                if (await EntitledAsync(u, d, f, site, ct)) notify.Add(u);
                else skipped.Add(u);
            }
        }

        if (!versions.TryGetValue(current.KpiDefinitionVersionId, out var versionNo))
        {
            versionNo = await db.Set<KpiDefinitionVersion>().AsNoTracking().Where(v => v.Id == current.KpiDefinitionVersionId).Select(v => v.VersionNo).FirstOrDefaultAsync(ct);
            versions[current.KpiDefinitionVersionId] = versionNo;
        }

        var firingId = Ids.New();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.kpi_alert_firing (org_id, id, alert_rule_id, kpi_snapshot_id, kpi_definition_version_id, site_id, period_kind, period_start, period_end, comparison,
                value, threshold_applied, dedupe_key, fired_at, notification_count, skipped_count, suppressed_by_cooldown, created_at, created_by)
            VALUES ({orgId}, {firingId}, {rule.Id}, {current.Id}, {current.KpiDefinitionVersionId}, {site}, {rule.PeriodKind}, {current.PeriodStart}, {current.PeriodEnd},
                {rule.Comparison}, {value}, {threshold}, {key}, {now}, {notify.Count}, {skipped.Count}, {cooldown}, {now}, {SystemActor.Id})
            ON CONFLICT DO NOTHING
            """, ct);
        if (inserted == 0) return Outcome.None; // another worker fired it first

        if (notify.Count > 0)
        {
            var data = new Dictionary<string, string>
            {
                ["rule"] = rule.Name, ["kpi"] = d.Name, ["site"] = siteName ?? "the site", ["value"] = Number(value), ["threshold"] = Number(threshold), ["unit"] = d.Unit,
                ["comparison"] = rule.Comparison.Replace('_', ' '),
                ["period"] = current.PeriodStart == current.PeriodEnd ? Day(current.PeriodStart) : $"{Day(current.PeriodStart)} to {Day(current.PeriodEnd)}",
                ["link"] = $"/reports/kpi/{d.Code}/trend?siteId={site}",
            };
            await notifier.NotifyAsync(new NotifyRequest(ReportingDashNotificationTypes.KpiAlertFired, notify, data, ReportingEntityTypes.KpiAlertRule, rule.Id, key), ct);
        }

        if (skipped.Count > 0) log.LogInformation("KPI alert rule {RuleId}: {Skipped} recipient(s) skipped without access to the KPI at the site", rule.Id, skipped.Count);
        // CSE-R6-12: the audit never carries a cost figure (audit.view is not the cost right): a cost KPI's value and threshold are null
        var costHidden = await NeedsCostAsync(d, ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.AlertFired, ReportingEntityTypes.KpiAlertRule, rule.Id, null,
            new { firing_id = firingId, rule = rule.Name, kpi = d.Code, version_no = versionNo, site_id = site, period_kind = rule.PeriodKind, period_start = current.PeriodStart,
                  period_end = current.PeriodEnd, value = costHidden ? null : (decimal?)value, threshold = costHidden ? null : (decimal?)threshold, comparison = rule.Comparison, notified = notify.Count, skipped = skipped.Count, skipped_user_ids = skipped,
                  suppressed = cooldown }, null, site), ct);
        return cooldown ? Outcome.Suppressed : Outcome.Fired;
    }

    private static bool Breached(string comparison, decimal value, decimal threshold) => comparison switch
    {
        Run6ReportingValues.AlertBelow or Run6ReportingValues.AlertBelowTarget => value < threshold,
        _ => value > threshold,
    };

    /// <summary>The recipient's OWN access at fire time: reports.view and the KPI's source verbs at the site, and view_costs there for a cost KPI.</summary>
    private async Task<bool> EntitledAsync(Guid user, KpiDefinition d, KpiFormula f, Guid site, CancellationToken ct)
    {
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == user && u.Status == "active", ct)) return false;
        DatasetScope scope;
        try
        {
            scope = await gate.ScopeAsync(f.Sources, new ReportPrincipal(user), ct);
        }
        catch (DomainException e) when (e.Status == 403)
        {
            return false;
        }

        if (!scope.Covers(site)) return false;
        if (!await NeedsCostAsync(d, ct) || scope.CostAllowed) return true;
        return (await evaluator.ForUserAsync(user, null, ct)).HasForSite(Areas.WorkOrders, Actions.ViewCosts, site);
    }

    private IQueryable<KpiSnapshot> Current(Guid definitionId, Guid site, string kind) =>
        db.Set<KpiSnapshot>().AsNoTracking().Where(s => s.KpiDefinitionId == definitionId && s.ScopeKind == Run6ReportingValues.ScopeSite && s.SiteId == site && s.PeriodKind == kind
                                                        && !db.Set<KpiSnapshot>().Any(n => n.SupersedesId == s.Id));

    // ------------------------------------------------------------------------------------------------ validation

    private sealed record RuleSpec(string Name, string Comparison, decimal? Threshold, string PeriodKind, int CooldownHours);

    /// <summary>The KPI (404 unknown), computed (422 kpi_not_computed), the caller's source verb (403), the site in scope (404) and the cost right (403).</summary>
    private async Task<(KpiDefinition, KpiFormula)> KpiForWriteAsync(string code, Guid? siteId, CancellationToken ct)
    {
        var (d, f) = await store.DefinitionAsync(code, ct);
        if (!KpiComputeRegistry.IsComputed(d.ComputeKey) || KpiComputeRegistry.IsLiveOnly(d.ComputeKey))
            throw new CodedException(422, ReportingErrors.KpiNotComputed, "This KPI has no snapshots to watch (definition only, or a live list).");
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && !sites.ContainsKey(sid)) throw new NotFoundException("Site");
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        if (siteId is { } s && !scope.Covers(s)) throw new NotFoundException("Site");
        if (await NeedsCostAsync(d, ct) && !scope.CostAllowed && !(siteId is { } one && await gate.CostAllowedAtAsync(one, ct)))
            throw new ForbiddenException("An alert on a cost KPI needs work_orders.view_costs at the site.");
        return (d, f);
    }

    private async Task EnsureRuleAccessAsync(KpiAlertRule r, Dictionary<Guid, KpiDefinition> defs, CancellationToken ct)
    {
        var d = defs.GetValueOrDefault(r.KpiDefinitionId) ?? throw new NotFoundException("Alert rule");
        var f = KpiComputeRegistry.Find(d.ComputeKey) ?? throw new NotFoundException("Alert rule");
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        if (r.SiteId is { } s && !scope.Covers(s)) throw new NotFoundException("Alert rule");
        if (await NeedsCostAsync(d, ct) && !scope.CostAllowed && !(r.SiteId is { } one && await gate.CostAllowedAtAsync(one, ct)))
            throw new ForbiddenException("An alert on a cost KPI needs work_orders.view_costs at the site.");
    }

    private async Task<RuleSpec> ValidateAsync(KpiAlertBody body, KpiDefinition d, CancellationToken ct)
    {
        var name = KpiLibraryService.Clean(body.Name);
        if (name is null || name.Length < NameMin || name.Length > NameMax)
            throw new ValidationException("name", $"Enter a name of {NameMin} to {NameMax} characters.");
        var comparison = body.Comparison?.Trim().ToLowerInvariant();
        if (comparison is null || !Run6ReportingValues.AlertComparisons.Contains(comparison))
        {
            throw new CodedException(422, ReportingDashErrors.AlertComparisonInvalid, "Choose below, above, below target or above target.",
                KpiLibraryService.Errors("comparison", "Choose below, above, below_target or above_target."));
        }

        var fixedThreshold = comparison is Run6ReportingValues.AlertBelow or Run6ReportingValues.AlertAbove;
        if (fixedThreshold && body.Threshold is null)
            throw new CodedException(422, ReportingDashErrors.AlertThresholdRequired, "Enter the threshold.", KpiLibraryService.Errors("threshold", "Enter a number."));
        if (!fixedThreshold && d.Direction == Run6ReportingValues.DirectionNone)
            throw new CodedException(422, ReportingErrors.KpiNoDirection, "This KPI takes no target, so the alert needs a fixed threshold.");
        var kind = string.IsNullOrWhiteSpace(body.PeriodKind) ? Run6ReportingValues.PeriodDay : body.PeriodKind.Trim().ToLowerInvariant();
        if (!KpiPeriods.IsKind(kind)) throw new ValidationException("periodKind", "Choose day, week or month.");
        var min = await rules.IntAsync(ReportingDashRules.AlertSet, ReportingDashRules.CooldownMinHours, ct);
        var max = await rules.IntAsync(ReportingDashRules.AlertSet, ReportingDashRules.CooldownMaxHours, ct);
        var hours = body.CooldownHours
                    ?? (body.CooldownPeriods is { } p ? p * HoursPerDay * (kind == Run6ReportingValues.PeriodWeek ? DaysPerWeek : kind == Run6ReportingValues.PeriodMonth ? DaysPerMonth : 1) : (int?)null)
                    ?? await rules.IntAsync(ReportingDashRules.AlertSet, ReportingDashRules.CooldownDefaultHours, ct);
        if (hours < min || hours > max)
        {
            throw new CodedException(422, ReportingDashErrors.AlertCooldownOutOfRange, $"The cooldown is {min} to {max} hours.",
                KpiLibraryService.Errors("cooldownHours", $"Enter {min} to {max} hours."));
        }

        return new RuleSpec(name, comparison, fixedThreshold ? body.Threshold : null, kind, hours);
    }

    /// <summary>USER ids of the organization (active, never the system actor); anything else (an address, an unknown or another organization's id) is 422 recipient_invalid.</summary>
    private async Task<List<Guid>> RecipientsAsync(JsonArray? raw, CancellationToken ct)
    {
        var ids = new List<Guid>();
        foreach (var n in raw ?? [])
        {
            if (n is not JsonValue v || !v.TryGetValue<string>(out var s) || !Guid.TryParse(s, out var id)) throw RecipientInvalid("Recipients are people of the organization (no addresses).");
            if (!ids.Contains(id)) ids.Add(id);
        }

        if (ids.Count == 0) throw RecipientInvalid("Choose at least one person to tell.");
        var max = await rules.IntAsync(ReportingDashRules.AlertSet, ReportingDashRules.MaxRecipients, ct);
        if (ids.Count > max)
        {
            throw new CodedException(422, ReportingDashErrors.AlertRecipientsTooMany, $"A rule tells at most {max} people.",
                KpiLibraryService.Errors("recipients", $"Choose at most {max} people."));
        }

        var known = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).CountAsync(ct);
        if (known != ids.Count) throw RecipientInvalid("Every recipient must be an active person of this organization.");
        return ids;
    }

    private static CodedException RecipientInvalid(string message) =>
        new(422, ReportingDashErrors.RecipientInvalid, message, KpiLibraryService.Errors("recipients", message));

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        var key = name.ToLowerInvariant();
        if (await db.Set<KpiAlertRule>().AsNoTracking().AnyAsync(r => r.State != Run6ReportingValues.StateRetired && r.Id != except && r.Name.ToLower() == key, ct))
            throw NameTaken();
    }

    private static CodedException NameTaken() =>
        new(409, ReportingDashErrors.AlertRuleNameTaken, "An alert rule with this name exists; choose another name.", KpiLibraryService.Errors("name", "Choose another name."));

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } pg)
        {
            if (pg.ConstraintName == Run6ReportingValues.AlertRuleNameUnique) throw NameTaken();
            throw new ConflictException("Someone changed this alert rule at the same moment. Reload and try again.");
        }
    }

    // ------------------------------------------------------------------------------------------------ views

    private async Task<KpiAlertView> GetAfterWriteAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Set<KpiAlertRule>().AsNoTracking().FirstAsync(x => x.Id == id, ct);
        return (await ViewsAsync([r], await DefinitionsAsync(ct), history: true, ct))[0];
    }

    private readonly Dictionary<Guid, bool> _needsCost = [];

    /// <summary>
    /// R3_05: the version-aware cost rule (KpiCostRule.NeedsCost with the parameters of the version in force today). R4-8: resolved once per
    /// definition for the life of the (scoped) service, so a run over many rules, sites and recipients never re-queries it.
    /// </summary>
    private async Task<bool> NeedsCostAsync(KpiDefinition d, CancellationToken ct)
    {
        if (_needsCost.TryGetValue(d.Id, out var known)) return known;
        bool needs;
        if (KpiComputeRegistry.Find(d.ComputeKey) is not { } f) needs = KpiCostRule.NeedsCost(d, null);
        else
        {
            var v = KpiStore.InForce(await store.VersionsAsync(d.Id, ct), await store.OrgTodayAsync(ct));
            needs = KpiCostRule.NeedsCost(d, v is null ? null : store.StoredParameters(f, v));
        }

        _needsCost[d.Id] = needs;
        return needs;
    }

    private async Task<Dictionary<Guid, KpiDefinition>> DefinitionsAsync(CancellationToken ct) => (await store.DefinitionsAsync(ct)).ToDictionary(d => d.Id);

    private async Task<IReadOnlyList<KpiAlertView>> ViewsAsync(List<KpiAlertRule> rows, Dictionary<Guid, KpiDefinition> defs, bool history, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var recipients = await db.Set<KpiAlertRecipient>().AsNoTracking().Where(x => ids.Contains(x.AlertRuleId) && x.RemovedAt == null).ToListAsync(ct);
        var firings = await db.Set<KpiAlertFiring>().AsNoTracking().Where(x => ids.Contains(x.AlertRuleId)).OrderByDescending(x => x.FiredAt).ToListAsync(ct);
        var names = await store.NamesAsync(recipients.Select(x => (Guid?)x.UserId).Concat(rows.Select(r => (Guid?)r.OwnerUserId)), ct);
        var sites = await store.SitesAsync(ct);
        return
        [
            .. rows.Select(r =>
            {
                var d = defs.GetValueOrDefault(r.KpiDefinitionId);
                var own = firings.Where(x => x.AlertRuleId == r.Id).ToList();
                return new KpiAlertView(r.Id, r.Name, d?.Code ?? string.Empty, d?.Name ?? string.Empty, r.SiteId, r.SiteId is { } s && sites.TryGetValue(s, out var site) ? site.Name : null,
                    r.Comparison, r.Threshold, r.Threshold is null ? "target" : "fixed", r.PeriodKind, r.CooldownHours, r.State, r.PausedReason, r.OwnerUserId,
                    names.GetValueOrDefault(r.OwnerUserId), [.. recipients.Where(x => x.AlertRuleId == r.Id).Select(x => new KpiAlertRecipientView(x.UserId, names.GetValueOrDefault(x.UserId)))],
                    own.Where(x => !x.SuppressedByCooldown).Select(x => (DateTimeOffset?)x.FiredAt).FirstOrDefault(), r.RetiredAt, r.RetiredReason, r.RowVersion,
                    history
                        ? [.. own.Take(HistoryRows).Select(x => new KpiAlertFiringView(x.Id, x.SiteId, x.PeriodKind, x.PeriodStart, x.PeriodEnd, x.Value, x.ThresholdApplied, x.FiredAt, x.NotificationCount, x.SkippedCount, x.SuppressedByCooldown))]
                        : null);
            }),
        ];
    }

    private KpiAlertRecipient Recipient(Guid orgId, Guid rule, Guid user, DateTimeOffset now) => new()
    {
        OrgId = orgId, Id = Ids.New(), AlertRuleId = rule, UserId = user, AddedBy = gate.ActorId, AddedAt = now, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
    };

    private static string Number(decimal v) => decimal.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
