using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R1b HourClockJobs work (PEN-02-AC3, AC8; Functional Spec Pack enablement R1 section 4; K506): one organization per call, in its
/// tenant scope as the system job, with the injected clock. For each open HOUR clock (a due instant): the warning of the most urgent
/// crossed warn_lead_hours is claimed once per recipient in app.reminder_log (item type clock_hours_warning, item id = the clock; the
/// ReminderService claim pattern: INSERT ... ON CONFLICT DO NOTHING), a clock past its due instant is set breached once (row_version
/// conflict, so two workers write one workorders.clock.breached), and from escalation_hours after the due the escalation notice goes once
/// per recipient to the version's escalation role (clock_escalation). Paused clocks are skipped. Every hour value is template data; one
/// savepoint per clock, so a failing clock does not stop the others. No literal hour value here (the PEN-01 literal ban).
/// </summary>
public sealed class HourClockSweep(AppDbContext db, IAuditWriter audit, INotifier notifier, IAccessEvaluator evaluator, IClock clock, ILogger<HourClockSweep> log)
{
    public const string ItemWarning = "clock_hours_warning";
    public const string ItemEscalation = "clock_escalation";
    private const string NoticeType = "clock_warning";
    private const string Channel = "immediate";
    private const string Savepoint = "hour_clock_sweep";
    private const string ReminderEntity = "reminder";

    public sealed record Result(int Warned, int Breached, int Escalated, int Failed);

    private readonly Dictionary<Guid, EffectiveAccess> _access = [];
    private List<Guid>? _active;

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var open = new[] { DS.Running, DS.Extended, DS.Breached };
        var ids = await db.Set<WorkOrderClock>().AsNoTracking()
            .Where(c => c.RuleType == DeadlineClocks.Kind && c.DueAt != null && c.DeadlineStatus != null && open.Contains(c.DeadlineStatus))
            .OrderBy(c => c.DueAt).ThenBy(c => c.Id).Select(c => c.Id).ToListAsync(ct);
        int warned = 0, breached = 0, escalated = 0, failed = 0;
        foreach (var id in ids)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                var (w, b, e) = await OneAsync(id, ct);
                warned += w;
                breached += b;
                escalated += e;
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                log.LogWarning(ex, "Hour clock check failed for clock {ClockId}", id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        if (warned + breached + escalated + failed > 0)
            log.LogInformation("Hour clock job: {Warned} warning(s), {Breached} breach(es), {Escalated} escalation(s); {Failed} failed", warned, breached, escalated, failed);
        return new Result(warned, breached, escalated, failed);
    }

    private async Task<(int Warned, int Breached, int Escalated)> OneAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == id, ct);
        if (c.DueAt is not { } due || c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) return (0, 0, 0);
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
        var (site, number) = await SiteAsync(c, ct);
        var area = c.WorkOrderId is null ? Areas.Clocks : Areas.WorkOrders;
        var now = clock.UtcNow;
        int warned = 0, breachedNow = 0, escalated = 0;

        if (c.DeadlineStatus is DS.Running or DS.Extended)
        {
            // Run 13b R2 (HR6, RC5, HCF-20): a breach_strict version breaches only strictly after its due (exact instants); the others keep now >= due
            if (v.BreachStrict ? now > due : now >= due)
            {
                var old = c.DeadlineStatus;
                c.DeadlineStatus = DS.Breached;
                c.BreachedAt = now;
                try
                {
                    await db.SaveChangesAsync(ct); // row_version: a second worker's write conflicts, so a clock breaches once (PEN-02-AC8)
                }
                catch (DbUpdateConcurrencyException)
                {
                    return (0, 0, 0);
                }

                await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockBreached, WorkEntityTypes.Clock, c.Id, new { status = old },
                    new
                    {
                        work_order_id = c.WorkOrderId, number, kind = DeadlineClocks.Kind, status = DS.Breached, due_at = due, due_local_date = c.DueLocalDate, site_tz_id = c.SiteTzId,
                        regulated = c.Regulated, subject_kind = c.SubjectKind, subject_id = c.SubjectId,
                    }, null, SiteId: site), ct);
                breachedNow = 1;
            }
            else
            {
                var left = due - now;
                // Run 13b R2 (HR6, HR9, HCF-21): the leads come from the pack setting the version names (empty or unset = no early warning,
                // never a default), else the version's own list
                var leads = v.WarnLeadSetting is { } leadKey ? await SettingHoursAsync(v, leadKey, site, c.SiteTzId!, now, ct) : v.WarnLeadHours.ToList();
                var crossed = leads.Where(h => left <= TimeSpan.FromHours(h)).ToList();
                if (crossed.Count > 0)
                {
                    var urgent = crossed.Min();
                    var to = v.RecipientSetting is { } roleKey ? await NamedRoleHoldersAsync(v, roleKey, area, site, c.SiteTzId!, now, ct) : await HoldersAsync(area, Actions.View, site, ct);
                    warned = await ClaimAndSendAsync(c, site, ItemWarning, $"hours-warn-{urgent}@{DueKey(due)}", to,
                        $"Deadline clock {(number is null ? string.Empty : "on " + number + " ")}due {ClockInstantMath.FormatLocal(due, c.SiteTzId!)}", ct);
                    if (warned > 0)
                    {
                        await db.Set<WorkOrderClock>().Where(x => x.Id == c.Id && (x.LastWarnedHours == null || x.LastWarnedHours > urgent))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastWarnedHours, urgent).SetProperty(x => x.RowVersion, x => x.RowVersion + 1), ct);
                    }
                }
            }
        }

        if (breachedNow == 1 || c.DeadlineStatus == DS.Breached)
        {
            var over = now - due;
            // Run 13b R2 (HR6, RC5): a strict version crosses an escalation step only strictly after it (a zero step = the first instant past the due)
            var crossed = v.EscalationHours.Where(h => v.BreachStrict ? over > TimeSpan.FromHours(h) : over >= TimeSpan.FromHours(h)).ToList();
            if (crossed.Count > 0)
            {
                var step = crossed.Max();
                var to = v.EscalationRecipientSetting is { } escKey ? await NamedRoleHoldersAsync(v, escKey, area, site, c.SiteTzId!, now, ct)
                    : v.EscalationRoleId is { } role ? await RoleHoldersAsync(role, area, site, ct) : await HoldersAsync(area, Actions.Approve, site, ct);
                // Gate 4 fix (CSE-12, orchestrator ruling (b)): a named-role escalation whose setting names nobody falls back to the version's role,
                // else the area's approvers at the site, so a breach always reaches someone; the fallback is written to the audit row
                string? fallback = null;
                if (to.Count == 0 && v.EscalationRecipientSetting is not null)
                {
                    to = v.EscalationRoleId is { } fallbackRole ? await RoleHoldersAsync(fallbackRole, area, site, ct) : await HoldersAsync(area, Actions.Approve, site, ct);
                    fallback = v.EscalationRoleId is not null ? "version_role" : "approvers";
                    if (to.Count == 0)
                    {
                        to = await HoldersAsync(area, Actions.View, site, ct); // the last step: the area's viewers at the site (the warning's default)
                        fallback = "viewers";
                    }
                }

                escalated = await ClaimAndSendAsync(c, site, ItemEscalation, $"hours-esc-{step}@{DueKey(due)}", to,
                    $"Deadline clock {(number is null ? string.Empty : "on " + number + " ")}breached at {ClockInstantMath.FormatLocal(due, c.SiteTzId!)}: escalated", ct);
                if (escalated > 0 && fallback is not null)
                    await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockEscalationFallback, WorkEntityTypes.Clock, c.Id, null,
                        new { recipient_setting = v.EscalationRecipientSetting, recipient_fallback = fallback, step_hours = step, recipients = escalated }, null, SiteId: site), ct);
                if (escalated > 0)
                {
                    await db.Set<WorkOrderClock>().Where(x => x.Id == c.Id && (x.LastEscalatedHours == null || x.LastEscalatedHours < step))
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastEscalatedHours, step).SetProperty(x => x.RowVersion, x => x.RowVersion + 1), ct);
                }
            }
        }

        return (warned, breachedNow, escalated);
    }

    /// <summary>
    /// R1-FIX CR9: the due INSTANT (UTC, minute) is part of the threshold string of an hour-clock claim, so an extension that moves the due
    /// within the same local date is warned (and escalated) again; at most 30 characters, inside reminder_log.threshold's 40 (M048).
    /// </summary>
    private static string DueKey(DateTimeOffset due) => due.UtcDateTime.ToString("yyyyMMdd'T'HHmm'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One claim per (clock, threshold, due date, recipient); a claimed row is sent once (a replay finds the claim and sends nothing).</summary>
    private async Task<int> ClaimAndSendAsync(WorkOrderClock c, Guid site, string itemType, string threshold, IReadOnlyList<Guid> recipients, string line, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var localDay = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(now, c.SiteTzId!);
        var due = c.DueLocalDate!.Value;
        var sent = 0;
        foreach (var user in recipients)
        {
            var rowId = Ids.New();
            var inserted = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                VALUES ({org}, {rowId}, {itemType}, {c.Id}, {threshold}, {due}, {user}, {site}, {localDay}, {Channel}, {now}, {SystemActor.Id}, {SystemActor.Id})
                ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (inserted.Count == 0) continue; // already claimed (a replay or another worker)
            var data = new Dictionary<string, string>
            {
                ["subject"] = itemType == ItemWarning ? "Deadline clock running out" : "Deadline clock breached", ["body"] = line,
                ["link"] = c.WorkOrderId is { } wo ? $"/work-orders/{wo}" : $"/clocks/instances/{c.Id}", ["count"] = "1",
            };
            var result = await notifier.NotifyAsync(new NotifyRequest(NoticeType, [user], data, WorkEntityTypes.Clock, c.Id, $"{itemType}:{c.Id:N}:{threshold}:{due:yyyy-MM-dd}"), ct);
            var notice = result.Recipients.FirstOrDefault(x => x.UserId == user);
            var entry = await db.Set<ReminderLog>().SingleAsync(x => x.Id == inserted[0], ct);
            if (notice is null)
            {
                entry.State = "suppressed";
            }
            else
            {
                entry.State = "sent";
                entry.SentAt = now;
                entry.NotificationId = notice.NotificationId;
            }

            await db.SaveChangesAsync(ct);
            if (notice is not null)
            {
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.ReminderSent, ReminderEntity, notice.NotificationId, null,
                    new { recipient_user_id = user, item_count = 1, type_code = NoticeType, channel = Channel, local_day = localDay, site_id = site, thresholds = new[] { threshold }, reminder_ids = new[] { entry.Id }, clock_id = c.Id },
                    null, SiteId: site), ct);
            }

            sent++;
        }

        return sent;
    }

    private async Task<(Guid Site, string? Number)> SiteAsync(WorkOrderClock c, CancellationToken ct)
    {
        if (c.WorkOrderId is { } wo)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().Where(o => o.Id == wo).Select(o => new { o.SiteId, o.Number }).SingleAsync(ct);
            return (w.SiteId, w.Number);
        }

        return (c.SiteId!.Value, null);
    }

    /// <summary>
    /// Run 13b R2 (HR6, HCF-21): the whole hours of the pack setting <paramref name="key"/> in force at the site today (a JSON list of positive
    /// whole numbers; anything else, or no setting, is no lead at all). The pack is the clock template's own pack.
    /// </summary>
    private async Task<List<int>> SettingHoursAsync(ClockTemplateVersion v, string key, Guid site, string zone, DateTimeOffset now, CancellationToken ct)
    {
        return [.. Items(await SettingAsync(v, key, site, zone, now, ct)).Select(t => int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Where(n => n > 0)];
    }

    /// <summary>The items of a list setting: a JSON list, or a text of comma-separated items (pack settings are bool, int, choice or text); trimmed, no blanks.</summary>
    private static List<string> Items(System.Text.Json.Nodes.JsonNode? value) => value switch
    {
        System.Text.Json.Nodes.JsonArray a => [.. a.Select(x => x?.ToString().Trim()).OfType<string>().Where(t => t.Length > 0)],
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var text) => [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)],
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<int>(out var n) => [n.ToString(System.Globalization.CultureInfo.InvariantCulture)],
        _ => [],
    };

    /// <summary>
    /// Run 13b R2 (HR9, HCF-21): the active holders of the roles the pack setting <paramref name="key"/> names (role template codes or role
    /// names, a JSON list) who may view the clock's area at the site; an unset setting names nobody (a fact the board shows), never all holders.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> NamedRoleHoldersAsync(ClockTemplateVersion v, string key, string area, Guid site, string zone, DateTimeOffset now, CancellationToken ct)
    {
        var names = Items(await SettingAsync(v, key, site, zone, now, ct)).Select(t => t.ToLowerInvariant()).ToList();
        if (names.Count == 0) return [];
        var roles = await db.Set<Role>().AsNoTracking().Where(r => r.Status == "active" && (names.Contains(r.NameNormalized) || (r.TemplateCode != null && names.Contains(r.TemplateCode))))
            .Select(r => r.Id).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var role in roles)
            foreach (var u in await RoleHoldersAsync(role, area, site, ct, alsoRecordViewers: true)) // the named-role path only (F1548)
                if (!result.Contains(u)) result.Add(u);
        return result;
    }

    private async Task<System.Text.Json.Nodes.JsonNode?> SettingAsync(ClockTemplateVersion v, string key, Guid site, string zone, DateTimeOffset now, CancellationToken ct)
    {
        var packCode = await (from t in db.Set<ClockTemplate>().AsNoTracking()
                              join p in db.Set<Pack>().AsNoTracking() on t.PackId equals p.Id
                              where t.Id == v.TemplateId
                              select p.Code).SingleOrDefaultAsync(ct);
        if (packCode is null) return null;
        var day = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(now, zone);
        return (await PackSettingReads.ResolveAsync(db, packCode, site, key, day, ct)).Value;
    }

    /// <summary>Active people who hold area.action and area.view at the site.</summary>
    private async Task<IReadOnlyList<Guid>> HoldersAsync(string area, string action, Guid site, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var u in await ActiveAsync(ct))
        {
            var a = await AccessOfAsync(u, ct);
            if (a.HasForSite(area, action, site) && a.HasForSite(area, Actions.View, site)) result.Add(u);
        }

        return result;
    }

    /// <summary>Active holders of the escalation role (assignment in force now) who may view the clock's area at the site.</summary>
    private async Task<IReadOnlyList<Guid>> RoleHoldersAsync(Guid role, string area, Guid site, CancellationToken ct, bool alsoRecordViewers = false)
    {
        var now = clock.UtcNow;
        var users = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                           join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                           where ra.RoleId == role && u.Status == "active" && u.Id != SystemActor.Id && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select u.Id).Distinct().OrderBy(x => x).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var u in users)
        {
            var access = await AccessOfAsync(u, ct);
            // Run 13b R2 (F1548, RS): a subject clock (no work order) also tells a holder who can view the record it belongs to (pack_records.view)
            if (access.HasForSite(area, Actions.View, site) || (alsoRecordViewers && area == Areas.Clocks && access.HasForSite(Areas.PackRecords, Actions.View, site))) result.Add(u);
        }

        return result;
    }

    private async Task<List<Guid>> ActiveAsync(CancellationToken ct) =>
        _active ??= await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);

    private async Task<EffectiveAccess> AccessOfAsync(Guid user, CancellationToken ct)
    {
        if (!_access.TryGetValue(user, out var a)) _access[user] = a = await evaluator.ForUserAsync(user, null, ct);
        return a;
    }
}
