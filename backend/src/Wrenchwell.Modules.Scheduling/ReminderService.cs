using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// The one reminder and digest service (Run 4 R3; PMS-22, PLN-10, CO-4; Inspections spec 5.2 and 7.5; PM spec 7.14; Addendum D13, A7).
/// Sources: PM due notices (due_reminder_days before the effective due; to the PM's assignee team members, else the site's planners),
/// regulated overdue (past due + grace: immediate, an emergency type that preferences cannot mute; to approvers at the site), hard-maximum
/// warnings of regulated PMs (hard_max_warn_days; to approvers) and deadline-clock warnings (the clock template's warn_lead_days; to
/// holders of work_orders.view at the order's site). Only the MOST URGENT crossed threshold is claimed (catch-up after downtime sends one,
/// never one per missed threshold). Recipients are active users with view at the site. Claim-send-record (CR-7): each (item, threshold,
/// due, recipient) is claimed in reminder_log with INSERT ... ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING (a failed row is
/// re-claimed with attempt + 1); only rows this run claimed are sent: one pm_due_digest per recipient per site-local day, one immediate
/// notice per item otherwise, each in its own savepoint; then marked sent (or failed with a code only) and audited
/// scheduling.reminder.sent with the recipient id and the item count. Addresses and message text never reach a log or an audit payload.
/// </summary>
public sealed class ReminderService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, IClock clock, INotifier notifier, ILogger<ReminderService> log)
    : IReminderService
{
    private const string TypeDue = "pm_due_digest";
    private const string TypeOverdue = "pm_overdue_regulated";
    private const string TypeClock = "clock_warning";
    private const string ChannelDigest = "digest";
    private const string ChannelImmediate = "immediate";
    private const string ItemInstance = "pm_instance";
    private const string ItemClock = "clock";
    private const string ItemInspection = "inspection"; // R5 (K83): reminder_log.item_type of an inspection instance
    private const string FailureCode = "send_failed";
    private const string FailureMaxAttempts = "max_attempts";
    private const string ThresholdOverdue = "overdue";
    private const string Savepoint = "ww_reminder_send";
    private const string EntityType = "reminder";

    private sealed record Item(string ItemType, Guid ItemId, string Threshold, DateOnly Due, Guid SiteId, string Zone, string Channel, string TypeCode,
        IReadOnlyList<Guid> Recipients, string Line, string Link);

    private sealed record Claimed(Guid RowId, Item Item, Guid Recipient, DateOnly LocalDay);

    private readonly Dictionary<Guid, EffectiveAccess> _access = [];
    private List<Guid>? _activeUsers;

    /// <summary>Rule set scheduling.pm version 3 (K49): retries, the regulated overdue repeat, the digest hour; read once per run, never literals.</summary>
    private sealed record V3(int MaxAttempts, int RepeatHours, int DigestHour);

    private V3 _v3 = new(1, 1, 0);

    private Guid Me => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    public async Task<ReminderRunResult> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var r = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        _v3 = new V3(await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.ReminderMaxAttempts, ct), await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.EscalationRepeatHours, ct),
            await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.DigestHourLocal, ct));
        var items = new List<Item>();
        items.AddRange(await PmItemsAsync(r, ct));
        items.AddRange(await ClockItemsAsync(ct));
        items.AddRange(await InspectionItemsAsync(r, ct)); // R5 (K83, PMS-22 AC5)

        var claimed = new List<Claimed>();
        var duplicates = 0;
        foreach (var item in items)
        {
            DateOnly localDay;
            int localHour;
            try
            {
                localDay = SiteDateMath.Today(clock, item.Zone);
                localHour = TimeZoneInfo.ConvertTime(clock.UtcNow, SiteDateMath.ResolveZone(item.Zone)).Hour;
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) // G4 self-review (CR-7): zone errors only (a programming error still fails the run)
            {
                log.LogWarning("Reminder item {ItemType} {ItemId} at site {SiteId} skipped ({ErrorType})", item.ItemType, item.ItemId, item.SiteId, ex.GetType().Name); // G4-A6
                continue;
            }

            // K49: digest items are claimed from digest_hour_local (site time) on; immediate notices ignore it
            if (item.Channel == ChannelDigest && localHour < _v3.DigestHour) continue;
            foreach (var recipient in item.Recipients)
            {
                if (await ClaimAsync(org, item, recipient, localDay, r.StaleMinutes, ct) is { } rowId) claimed.Add(new Claimed(rowId, item, recipient, localDay));
                else duplicates++;
            }
        }

        var digests = 0;
        var immediate = 0;
        var groups = claimed.GroupBy(x => x.Item.Channel == ChannelDigest
            ? $"{x.Item.TypeCode}|{x.Recipient}|{x.Item.SiteId}|{x.LocalDay:yyyy-MM-dd}"
            : $"{x.Item.TypeCode}|{x.Recipient}|{x.Item.ItemType}|{x.Item.ItemId}|{x.Item.Threshold}|{x.Item.Due:yyyy-MM-dd}");
        foreach (var g in groups)
        {
            if (await SendAsync([.. g], ct))
            {
                if (g.First().Item.Channel == ChannelDigest) digests++;
                else immediate++;
            }
        }

        log.LogInformation("Reminder run for organization {OrgId}: {Items} items, {Claimed} claimed, {Digests} digests, {Immediate} immediate, {Duplicates} already claimed",
            org, items.Count, claimed.Count, digests, immediate, duplicates);
        return new ReminderRunResult(claimed.Count, digests, immediate, duplicates);
    }

    // ------------------------------------------------------------------------------------------------ sources

    private async Task<List<Item>> PmItemsAsync(PmEngineRules r, CancellationToken ct)
    {
        var result = new List<Item>();
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => (p.State == PmStates.Active || (p.State == PmStates.Suspended && p.Regulated))
            && p.Kind != PmKinds.InspectionPreuse).ToDictionaryAsync(p => p.Id, ct); // R5: a pre-use PM has daily check cycles, not due notices
        var ids = pms.Keys.ToList();
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => ids.Contains(i.PmScheduleId) && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        var assetIds = instances.Select(i => i.AssetId).Distinct().ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        foreach (var i in instances)
        {
            await IsolatedAsync(ItemInstance, i.Id, i.SiteId, () => PmItemAsync(r, pms[i.PmScheduleId], i, tags, result, ct));
        }

        return result;
    }

    /// <summary>
    /// G4-A6: one source item in isolation: a failure while building it (an unresolvable site zone, for example) is logged with the item id, the
    /// site id and the error type (no message text) and never stops the other items of the run. Item building only reads (no write to roll back).
    /// </summary>
    private async Task IsolatedAsync(string itemType, Guid itemId, Guid siteId, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            log.LogWarning("Reminder item {ItemType} {ItemId} at site {SiteId} skipped ({ErrorType})", itemType, itemId, siteId, ex.GetType().Name);
        }
    }

    private async Task PmItemAsync(PmEngineRules r, PmSchedule p, PmInstance i, Dictionary<Guid, string> tags, List<Item> result, CancellationToken ct)
    {
        {
            if (i.State == PmInstanceStates.Suspended && !p.Regulated) return; // a non-regulated suspended PM's items are suppressed
            var today = SiteDateMath.Today(clock, i.SiteTzId);
            var label = $"{p.Number} {p.Name} - {tags.GetValueOrDefault(i.AssetId)}";
            var link = $"/scheduling/pm/{p.Id}";
            if (i.EffectiveDueLocalDate is { } due)
            {
                if (today <= due && due.AddDays(-r.DueReminderDays) <= today)
                {
                    result.Add(new Item(ItemInstance, i.Id, $"due-{r.DueReminderDays}", due, i.SiteId, i.SiteTzId, ChannelDigest, TypeDue,
                        await DueRecipientsAsync(p, i.SiteId, ct), $"{label}: due {Day(due)} ({i.SiteTzId})", link));
                }

                if (p.Regulated && today > due.AddDays(r.GraceRegulated))
                {
                    result.Add(new Item(ItemInstance, i.Id, await OverdueThresholdAsync(i.Id, due, ct), due, i.SiteId, i.SiteTzId, ChannelImmediate, TypeOverdue,
                        await HoldersAsync(Areas.Scheduling, Actions.Approve, i.SiteId, ct), $"{label}: overdue since {Day(due)} ({i.SiteTzId}); regulated", link));
                }
            }

            if (p.Regulated && i.HardMaxDueLocalDate is { } max && today <= max)
            {
                var left = SiteDateMath.DaysBetween(today, max);
                var crossed = r.HardMaxWarnDays.Where(w => left <= w).ToList();
                if (crossed.Count > 0)
                {
                    var urgent = crossed.Min();
                    result.Add(new Item(ItemInstance, i.Id, $"hardmax-{urgent}", max, i.SiteId, i.SiteTzId, ChannelDigest, TypeDue,
                        await HoldersAsync(Areas.Scheduling, Actions.Approve, i.SiteId, ct), $"{label}: latest allowed date {Day(max)} ({i.SiteTzId})", link));
                }
            }
        }
    }

    private async Task<List<Item>> ClockItemsAsync(CancellationToken ct)
    {
        var result = new List<Item>();
        var open = new[] { "running", "extended" };
        var clocks = await (from c in db.Set<WorkOrderClock>().AsNoTracking()
                            join w in db.Set<WorkOrder>().AsNoTracking() on c.WorkOrderId equals (Guid?)w.Id
                            join v in db.Set<ClockTemplateVersion>().AsNoTracking() on c.ClockTemplateVersionId equals v.Id
                            where c.RuleType == "deadline" && c.DeadlineStatus != null && open.Contains(c.DeadlineStatus) && c.DueLocalDate != null
                                  && c.DueAt == null // Run 9 R1b: hour clocks are warned by the hour job (warn_lead_hours)
                            select new { ClockId = c.Id, Due = c.DueLocalDate!.Value, c.SiteTzId, w.SiteId, w.Number, OrderId = w.Id, v.WarnLeadDays }).ToListAsync(ct);
        foreach (var c in clocks)
        {
            await IsolatedAsync(ItemClock, c.ClockId, c.SiteId, async () =>
            {
                var zone = c.SiteTzId ?? await PmShared.ZoneAsync(db, c.SiteId, ct);
                var today = SiteDateMath.Today(clock, zone);
                if (today > c.Due) return;
                var left = SiteDateMath.DaysBetween(today, c.Due);
                var crossed = c.WarnLeadDays.Where(w => left <= w).ToList();
                if (crossed.Count == 0) return;
                var urgent = crossed.Min();
                result.Add(new Item(ItemClock, c.ClockId, $"clock-warn-{urgent}", c.Due, c.SiteId, zone, ChannelImmediate, TypeClock,
                    await HoldersAsync(Areas.WorkOrders, Actions.View, c.SiteId, ct), $"Deadline clock on {c.Number}: due {Day(c.Due)} ({zone})", $"/work-orders/{c.OrderId}"));
            });
        }

        // Run 14 R4 (REF-37-AC4; spec 4.7): the review-task clocks of records whose record type carries clock_governance get the same day warnings
        // (the version's warn leads) to the clocks.view holders at the clock's site; informational templates (content optional) are left out
        var governed = await (from c in db.Set<WorkOrderClock>().AsNoTracking()
                              join r in db.Set<ReviewTask>().AsNoTracking() on c.Id equals r.ClockId
                              join p in db.Set<PackRecord>().AsNoTracking() on r.SubjectId equals (Guid?)p.Id
                              join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                              join k in db.Set<ClockTemplate>().AsNoTracking() on c.ClockTemplateId equals k.Id
                              join v in db.Set<ClockTemplateVersion>().AsNoTracking() on c.ClockTemplateVersionId equals v.Id
                              where c.RuleType == "deadline" && c.WorkOrderId == null && c.SiteId != null && c.DeadlineStatus != null && open.Contains(c.DeadlineStatus)
                                    && c.DueLocalDate != null && c.DueAt == null && r.SubjectKind == "pack_record" && v.WarnLeadDays.Any()
                              select new { ClockId = c.Id, Due = c.DueLocalDate!.Value, c.SiteTzId, SiteId = c.SiteId!.Value, k.Code, k.Name, t.Layouts, p.LayoutVersion, v.WarnLeadDays })
            .ToListAsync(ct);
        if (governed.Count == 0) return result;
        var informational = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "clock_templates", ct))
            if (Wrenchwell.Modules.Work.Contracts.ClockR4Data.IsOptionalItem(item) && (string?)item["code"] is { } code) informational.Add(code);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "ruleSets", ct)) Wrenchwell.Modules.Work.Contracts.ClockR4Data.CollectOptional(item, informational);
        foreach (var c in governed)
        {
            if (informational.Contains(c.Code) || Wrenchwell.Modules.Work.Contracts.ClockR4Data.Governance(c.Layouts, c.LayoutVersion) is null) continue;
            await IsolatedAsync(ItemClock, c.ClockId, c.SiteId, async () =>
            {
                var zone = c.SiteTzId ?? await PmShared.ZoneAsync(db, c.SiteId, ct);
                var today = SiteDateMath.Today(clock, zone);
                if (today > c.Due) return;
                var left = SiteDateMath.DaysBetween(today, c.Due);
                var crossed = c.WarnLeadDays.Where(w => left <= w).ToList();
                if (crossed.Count == 0) return;
                var urgent = crossed.Min();
                result.Add(new Item(ItemClock, c.ClockId, $"clock-warn-{urgent}", c.Due, c.SiteId, zone, ChannelImmediate, TypeClock,
                    await HoldersAsync(Areas.Clocks, Actions.View, c.SiteId, ct), $"Deadline clock {c.Name}: due {Day(c.Due)} ({zone})", $"/clocks/{c.ClockId}"));
            });
        }

        return result;
    }

    /// <summary>
    /// K49 / PMS-22 AC5: the regulated overdue notice repeats every escalation_repeat_hours: threshold "overdue" first, then "overdue-r&lt;n&gt;" with
    /// n = whole repeat windows since the first overdue notice of this item and due date was claimed (each n claimed once per recipient).
    /// R5 (K83): the same repeat for inspection escalations ("ins-overdue", "ins-expired").
    /// </summary>
    private async Task<string> OverdueThresholdAsync(Guid instanceId, DateOnly due, CancellationToken ct, string itemType = ItemInstance, string threshold = ThresholdOverdue)
    {
        var first = await db.Set<ReminderLog>().AsNoTracking()
            .Where(x => x.ItemType == itemType && x.ItemId == instanceId && x.Threshold == threshold && x.DueLocalDate == due)
            .OrderBy(x => x.ClaimedAt).Select(x => (DateTimeOffset?)x.ClaimedAt).FirstOrDefaultAsync(ct);
        if (first is not { } at || _v3.RepeatHours <= 0) return threshold;
        var n = (int)Math.Floor((clock.UtcNow - at).TotalHours / _v3.RepeatHours);
        return n >= 1 ? $"{threshold}-r{n.ToString(CultureInfo.InvariantCulture)}" : threshold;
    }

    // ------------------------------------------------------------------------------------------------ R5 inspection sources (K83, PMS-22 AC5)

    private const string ThresholdInsDue = "ins-due-";
    private const string ThresholdInsExpiry = "ins-exp-";
    private const string ThresholdInsOverdue = "ins-overdue";
    private const string ThresholdInsExpired = "ins-expired";

    /// <summary>
    /// The inspection sources of the one service (K83): an OPEN instance (due, scheduled, performed) is reminded before its due date at the
    /// most urgent crossed threshold of its reminder days (K97: a Passed instance is open until it is sealed) ("ins-due-N"; copied from rule data scheduling.inspections at generation) to the PM's
    /// team (else the site's planners), and escalated once overdue (past due + the regulated grace, or past the latest allowed date) as an
    /// immediate notice to the approvers at the site, repeated per K49 ("ins-overdue"). A passed or sealed certificate (entered ones included,
    /// PMS-22 AC5) is reminded before its expiry at the most urgent crossed expiry_warn_days ("ins-exp-N") and escalated after it
    /// ("ins-expired"), to the approvers. Failed instances, and sealed ones for their due date, stop. Every number is rule data.
    /// </summary>
    private async Task<List<Item>> InspectionItemsAsync(PmEngineRules r, CancellationToken ct)
    {
        var result = new List<Item>();
        var rows = await db.Set<InspectionInstance>().AsNoTracking()
            .Where(x => InspectionValues.OpenUntilSealed.Contains(x.State) || (InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate != null)).ToListAsync(ct);
        if (rows.Count == 0) return result;
        var rules2 = await InspectionRules.LoadAsync(rules, ct);
        var pmIds = rows.Where(x => x.PmScheduleId != null).Select(x => x.PmScheduleId!.Value).Distinct().ToList();
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => pmIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var assetIds = rows.Where(x => x.AssetId != null).Select(x => x.AssetId!.Value).Distinct().ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        foreach (var x in rows)
        {
            await IsolatedAsync(ItemInspection, x.Id, x.SiteId, () => InspectionItemAsync(r, rules2, x, pms, tags, result, ct));
        }

        return result;
    }

    private async Task InspectionItemAsync(PmEngineRules r, InspectionRules rules2, InspectionInstance x, Dictionary<Guid, PmSchedule> pms, Dictionary<Guid, string> tags,
        List<Item> result, CancellationToken ct)
    {
        {
            var today = SiteDateMath.Today(clock, x.SiteTzId);
            var label = $"{x.Number} {x.RequirementName} - {(x.AssetId is { } a ? tags.GetValueOrDefault(a) : "location")}";
            var link = $"/scheduling/inspections/{x.Id}";
            var pm = x.PmScheduleId is { } pid ? pms.GetValueOrDefault(pid) : null;
            if (pm is { State: PmStates.Suspended, Regulated: false }) return; // a non-regulated suspended PM's items are suppressed
            if (InspectionValues.OpenUntilSealed.Contains(x.State) && x.DueLocalDate is { } due) // K97: Passed stays open until sealed
            {
                if (today <= due)
                {
                    var thresholds = x.ReminderDays.Any() ? x.ReminderDays : [.. rules2.ReminderDays];
                    var left = SiteDateMath.DaysBetween(today, due);
                    var crossed = thresholds.Where(t => left <= t).ToList();
                    if (crossed.Count > 0)
                    {
                        var urgent = crossed.Min();
                        var to = pm is null ? await HoldersAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct) : await DueRecipientsAsync(pm, x.SiteId, ct);
                        result.Add(new Item(ItemInspection, x.Id, ThresholdInsDue + urgent.ToString(CultureInfo.InvariantCulture), due, x.SiteId, x.SiteTzId, ChannelDigest, TypeDue,
                            to, $"{label}: inspection due {Day(due)} ({x.SiteTzId})", link));
                    }
                }

                if (today > due.AddDays(r.GraceRegulated) || (x.HardMaxLocalDate is { } max && today > max))
                {
                    result.Add(new Item(ItemInspection, x.Id, await OverdueThresholdAsync(x.Id, due, ct, ItemInspection, ThresholdInsOverdue), due, x.SiteId, x.SiteTzId,
                        ChannelImmediate, TypeOverdue, await HoldersAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct),
                        $"{label}: inspection overdue since {Day(due)} ({x.SiteTzId})", link));
                }
            }

            if (InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate is { } expiry)
            {
                if (today <= expiry)
                {
                    var left = SiteDateMath.DaysBetween(today, expiry);
                    var crossed = rules2.ExpiryWarnDays.Where(t => left <= t).ToList();
                    if (crossed.Count > 0)
                    {
                        var urgent = crossed.Min();
                        result.Add(new Item(ItemInspection, x.Id, ThresholdInsExpiry + urgent.ToString(CultureInfo.InvariantCulture), expiry, x.SiteId, x.SiteTzId, ChannelDigest,
                            TypeDue, await HoldersAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct), $"{label}: certificate expires {Day(expiry)} ({x.SiteTzId})", link));
                    }
                }
                else
                {
                    result.Add(new Item(ItemInspection, x.Id, await OverdueThresholdAsync(x.Id, expiry, ct, ItemInspection, ThresholdInsExpired), expiry, x.SiteId, x.SiteTzId,
                        ChannelImmediate, TypeOverdue, await HoldersAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct),
                        $"{label}: certificate expired on {Day(expiry)} ({x.SiteTzId})", link));
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ recipients (active users with view at the site)

    private async Task<IReadOnlyList<Guid>> DueRecipientsAsync(PmSchedule p, Guid site, CancellationToken ct)
    {
        if (p.AssigneeTeamId is not { } team) return await HoldersAsync(Areas.Scheduling, Actions.Generate, site, ct); // no team: the site's planners
        var members = await db.Set<TeamMember>().AsNoTracking().Where(m => m.TeamId == team && m.LeftOn == null).Select(m => m.UserId).Distinct().ToListAsync(ct);
        var active = await ActiveUsersAsync(ct);
        var result = new List<Guid>();
        foreach (var u in members.Where(active.Contains))
        {
            if ((await AccessOfAsync(u, ct)).HasForSite(Areas.Scheduling, Actions.View, site)) result.Add(u);
        }

        return result;
    }

    private async Task<IReadOnlyList<Guid>> HoldersAsync(string area, string action, Guid site, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var u in await ActiveUsersAsync(ct))
        {
            var a = await AccessOfAsync(u, ct);
            if (a.HasForSite(area, action, site) && a.HasForSite(area, Actions.View, site)) result.Add(u);
        }

        return result;
    }

    private async Task<List<Guid>> ActiveUsersAsync(CancellationToken ct) =>
        _activeUsers ??= await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);

    private async Task<EffectiveAccess> AccessOfAsync(Guid user, CancellationToken ct)
    {
        if (!_access.TryGetValue(user, out var a)) _access[user] = a = await access.ForUserAsync(user, null, ct);
        return a;
    }

    // ------------------------------------------------------------------------------------------------ claim, send, record

    /// <summary>
    /// RL1: the claim (insert wins once); a failed row of the same key is re-claimed for its retry (attempt + 1), and so is a row left 'claimed'
    /// for longer than heartbeat_stale_minutes (CO-4 AC2, K45: the worker that claimed it stopped between claim and record; the notifier's
    /// dedupe key, equal for both attempts, keeps the recipient at one notice). Claim instants come from the clock. Null when nothing was claimed.
    /// </summary>
    private async Task<Guid?> ClaimAsync(Guid org, Item item, Guid recipient, DateOnly localDay, int staleMinutes, CancellationToken ct)
    {
        var id = Ids.New();
        var now = clock.UtcNow;
        var abandonedBefore = now.AddMinutes(-staleMinutes);
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
            VALUES ({org}, {id}, {item.ItemType}, {item.ItemId}, {item.Threshold}, {item.Due}, {recipient}, {item.SiteId}, {localDay}, {item.Channel}, {now}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (inserted.Count > 0) return inserted[0];
        var retried = await db.Database.SqlQuery<Guid>($"""
            UPDATE app.reminder_log SET state = 'claimed', claimed_at = {now}, attempt = attempt + 1, failure_code = NULL, updated_by = {Me}, row_version = row_version + 1
            WHERE item_type = {item.ItemType} AND item_id = {item.ItemId} AND threshold = {item.Threshold} AND due_local_date = {item.Due}
              AND recipient_user_id = {recipient} AND attempt < {_v3.MaxAttempts} AND (state = 'failed' OR (state = 'claimed' AND claimed_at < {abandonedBefore}))
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        return retried.Count > 0 ? retried[0] : null;
    }

    /// <summary>RL2 to RL4 for one digest or immediate notice, in its own savepoint: sent with the notification id, failed with a code only, or suppressed.</summary>
    private async Task<bool> SendAsync(IReadOnlyList<Claimed> rows, CancellationToken ct)
    {
        var first = rows[0];
        var item = first.Item;
        var ids = rows.Select(x => x.RowId).ToList();
        var subject = item.TypeCode switch
        {
            TypeOverdue => "Regulated preventive maintenance overdue",
            TypeClock => "Deadline clock running out",
            _ => rows.Count == 1 ? "Preventive maintenance coming due" : $"{rows.Count} preventive maintenance items coming due",
        };
        var data = new Dictionary<string, string>
        {
            ["subject"] = subject, ["body"] = string.Join("\n", rows.Select(x => x.Item.Line)), ["link"] = rows.Count == 1 ? item.Link : "/scheduling/pm/lookahead",
            ["count"] = rows.Count.ToString(CultureInfo.InvariantCulture),
        };
        // G4-A5: a digest's key names the claimed rows (a hash of their ids), so a later same-day digest of NEWLY claimed rows is a new notification, and
        // a retry of the same rows (K45: same ids, re-claimed) still meets the notice it already made
        var dedupe = item.Channel == ChannelDigest
            ? $"{item.TypeCode}:{item.SiteId:N}:{first.LocalDay:yyyy-MM-dd}:{RowsKey(ids)}"
            : $"{item.TypeCode}:{item.ItemId:N}:{item.Threshold}:{item.Due:yyyy-MM-dd}";
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var result = await notifier.NotifyAsync(new NotifyRequest(item.TypeCode, [first.Recipient], data, rows.Count == 1 ? item.ItemType : null, rows.Count == 1 ? item.ItemId : null,
                dedupe), ct);
            await db.SaveChangesAsync(ct);
            var notice = result.Recipients.FirstOrDefault(x => x.UserId == first.Recipient);
            var logRows = await db.Set<ReminderLog>().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
            foreach (var row in logRows)
            {
                if (notice is null)
                {
                    row.State = "suppressed"; // RL4: the recipient is no longer reachable (deactivated)
                }
                else
                {
                    row.State = "sent";
                    row.SentAt = clock.UtcNow;
                    row.NotificationId = notice.NotificationId;
                }
            }

            await db.SaveChangesAsync(ct);
            if (notice is not null)
            {
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.ReminderSent, EntityType, notice.NotificationId, null,
                    new
                    {
                        recipient_user_id = first.Recipient, item_count = rows.Count, type_code = item.TypeCode, channel = item.Channel, local_day = first.LocalDay,
                        site_id = item.SiteId, thresholds = rows.Select(x => x.Item.Threshold).Distinct().ToArray(), reminder_ids = ids,
                    }, null, SiteId: item.SiteId), ct);
                // R5 (K80, K83, IS8): a notice that carries inspection items is also audited scheduling.inspection.reminded, once, with their count
                var inspections = rows.Where(x => x.Item.ItemType == ItemInspection).ToList();
                if (inspections.Count > 0)
                {
                    var one = inspections.Select(x => x.Item.ItemId).Distinct().Count() == 1;
                    await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionReminded, one ? InspectionValues.EntityType : EntityType,
                        one ? inspections.First().Item.ItemId : notice.NotificationId, null,
                        new
                        {
                            recipient_user_id = first.Recipient, item_count = inspections.Count, notification_id = notice.NotificationId, channel = item.Channel,
                            local_day = first.LocalDay, site_id = item.SiteId, thresholds = inspections.Select(x => x.Item.Threshold).Distinct().ToArray(),
                            inspection_ids = inspections.Select(x => x.Item.ItemId).Distinct().ToArray(),
                        }, null, SiteId: item.SiteId), ct);
                }
            }

            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            return notice is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // RL3: the claim stays (it was written before the savepoint); the row ends failed with a code only and is retried next run
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            var logRows = await db.Set<ReminderLog>().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
            foreach (var row in logRows)
            {
                row.State = "failed";
                // K49: after reminder_max_attempts the row stays failed for good (never re-claimed)
                row.FailureCode = row.Attempt >= _v3.MaxAttempts ? FailureMaxAttempts : FailureCode;
            }

            await db.SaveChangesAsync(ct);
            log.LogWarning("Reminder {ReminderId} for user {UserId} failed ({Code}, {ErrorType})", ids[0], first.Recipient, FailureCode, ex.GetType().Name);
            return false;
        }
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>G4-A5: 16 hex characters of the SHA-256 of the sorted claimed reminder row ids.</summary>
    private static string RowsKey(IEnumerable<Guid> ids) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(",", ids.Order().Select(i => i.ToString("N"))))))[..16];
}
