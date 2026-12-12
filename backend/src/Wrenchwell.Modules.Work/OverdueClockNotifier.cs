using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (REF-37; Functional Spec Refrigerant R4 section 4.7; U9): the repeating overdue notice of regulated review-task clocks. For every
/// open clock (running, extended or breached; never paused or closed) whose task subject's record type carries clock_governance, whose
/// template is not informational (content optional) and whose due day has ended in its stored zone, slot n = floor(hours since the end of
/// the due day / repeat hours) is claimed once per recipient in app.reminder_log (item_type clock, item_id the clock, threshold overdue:&lt;n&gt;)
/// and the notice notify_type_prefix + clock_overdue goes to the claimed recipients (the notice type's audience role at the clock's site, else
/// the site's Administrators). The repeat hours are the pack setting the governance names (overdue_repeat_setting), else the pack's
/// *.overdue_repeat_hours setting. Notify only: it never closes, extends or moves a clock. Nothing here names a pack.
/// </summary>
public sealed class OverdueClockNotifier(AppDbContext db, INotifier notifier, IClock clock, WorkAccess access, ILogger<OverdueClockNotifier> log)
{
    private const string ItemType = "clock";
    private const string ThresholdPrefix = "overdue:";
    private const string NoticeSuffix = "clock_overdue";
    private const string RepeatSuffix = ".overdue_repeat_hours";
    private const string Channel = "immediate";
    private const string FallbackRole = "Administrator";
    private const int ScanMax = 2000;

    public sealed record Result(int Clocks, int Sent);

    /// <summary>The slot of <paramref name="now"/>: whole repeat periods since the end of the due day in the zone; null before then (V4).</summary>
    public static long? Slot(DateOnly dueLocalDate, string siteTzId, DateTimeOffset now, int repeatHours)
    {
        if (repeatHours <= 0) return null;
        var end = SiteDateMath.StartOfLocalDay(dueLocalDate.AddDays(1), siteTzId);
        if (now < end) return null;
        return (now - end).Ticks / TimeSpan.FromHours(repeatHours).Ticks;
    }

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var rows = await (from k in db.Set<WorkOrderClock>().AsNoTracking()
                          join r in db.Set<ReviewTask>().AsNoTracking() on k.Id equals r.ClockId
                          join t in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals t.Id
                          where k.RuleType == DeadlineClocks.Kind && k.Regulated && k.WorkOrderId == null && k.DueAt == null
                                && (k.DeadlineStatus == DS.Running || k.DeadlineStatus == DS.Extended || k.DeadlineStatus == DS.Breached)
                                && r.SubjectKind == ReviewSubjectKinds.PackRecord && r.SubjectId != null
                          orderby k.DueLocalDate, k.Id
                          select new { k.Id, k.SiteId, k.SiteTzId, k.DueLocalDate, RecordId = r.SubjectId!.Value, t.Code, t.PackId }).Take(ScanMax).ToListAsync(ct);
        if (rows.Count == 0) return new Result(0, 0);
        var informational = await InformationalClocks.CodesAsync(db, ct);
        var packCodes = await db.Set<Pack>().AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Code, ct);
        int clocks = 0, sent = 0;
        Dictionary<string, string>? overdueNotices = null;
        foreach (var x in rows)
        {
            if (x.SiteId is not { } site || x.SiteTzId is null || x.DueLocalDate is not { } due || informational.Contains(x.Code)) continue;
            if (SiteDateMath.StartOfLocalDay(due.AddDays(1), x.SiteTzId) > now) continue;
            var gov = await ClockGovernanceReader.OfRecordAsync(db, x.RecordId, ct);
            // Developer decision F1423 (REF-52-AC5): a clock template whose content names its overdue notice (overdue_notice) sends that type;
            // the governance prefix + clock_overdue stays the fallback (no pack literal here)
            overdueNotices ??= await OverdueNoticesAsync(ct);
            var named = overdueNotices.GetValueOrDefault(x.Code);
            if (named is null && gov?.NotifyTypePrefix is null) continue;
            var hours = await RepeatHoursAsync(x.PackId is { } p ? packCodes.GetValueOrDefault(p) : null, site, now, ct);
            if (hours is not { } h || Slot(due, x.SiteTzId, now, h) is not { } n) continue;
            clocks++;
            var type = named ?? gov!.NotifyTypePrefix + NoticeSuffix;
            var recipients = await RecipientsAsync(type, site, gov?.DecisionVerb, ct);
            var threshold = ThresholdPrefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var today = SiteDateMath.ToSiteLocalDate(now, x.SiteTzId);
            var claimed = new List<Guid>();
            foreach (var u in recipients)
            {
                var inserted = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                    VALUES ({org}, {Ids.New()}, {ItemType}, {x.Id}, {threshold}, {due}, {u}, {site}, {today}, {Channel}, {now}, {SystemActor.Id}, {SystemActor.Id})
                    ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (inserted.Count > 0) claimed.Add(u);
            }

            if (claimed.Count == 0) continue;
            var data = new Dictionary<string, string>
            {
                ["subject"] = "A regulated clock is overdue", ["body"] = $"Clock {x.Id} was due {due:yyyy-MM-dd} ({x.SiteTzId}); reminder {threshold}.",
                ["link"] = $"/clocks/{x.Id}", ["count"] = "1", ["due"] = due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            };
            await notifier.NotifyAsync(new NotifyRequest(type, claimed, data, WorkEntityTypes.Clock, x.Id, $"{ThresholdPrefix}{x.Id:N}:{n}"), ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE app.reminder_log SET state = 'sent', sent_at = {now}, updated_by = {SystemActor.Id}, row_version = row_version + 1
                WHERE item_type = {ItemType} AND item_id = {x.Id} AND threshold = {threshold} AND due_local_date = {due} AND recipient_user_id = ANY({claimed.ToArray()}) AND state = 'claimed'
                """, ct);
            sent += claimed.Count;
        }

        if (sent > 0) log.LogInformation("Overdue clock notices: {Sent} sent for {Clocks} clock(s)", sent, clocks);
        return new Result(clocks, sent);
    }

    /// <summary>F1423: the overdue notice type each clock template of the switched-on packs' content names (clock_templates[].overdue_notice).</summary>
    private async Task<Dictionary<string, string>> OverdueNoticesAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "clock_templates", ct))
            if ((string?)item["code"] is { } code && item["overdue_notice"] is JsonValue v && v.TryGetValue<string>(out var type) && type.Length > 0) map.TryAdd(code, type);
        return map;
    }

    /// <summary>The repeat hours in force at the site: the pack's *.overdue_repeat_hours setting (the site's value, else the default); null when the pack has none.</summary>
    private async Task<int?> RepeatHoursAsync(string? packCode, Guid site, DateTimeOffset now, CancellationToken ct)
    {
        if (packCode is null) return null;
        var content = await PackSettingReads.ContentAsync(db, packCode, site, ct);
        var key = (content?["pack_settings"] as JsonArray)?.OfType<JsonObject>().Select(i => (string?)i["key"])
            .FirstOrDefault(k => k is not null && k.EndsWith(RepeatSuffix, StringComparison.Ordinal));
        if (key is null) return null;
        return (await PackSettingReads.NowAsync(db, packCode, site, key, now, ct, content)).Int;
    }

    /// <summary>The audience of the notice type at the site (its role templates or role names), else the site's Administrators.</summary>
    /// <remarks>
    /// RS (conservative audience, REF-37-AC6): a regulated deadline's overdue notice goes to the union of the notice type's audience role holders
    /// at the site AND the people who hold the governance decision verb at that site (those who can act on the chain), so a coordinator who holds
    /// the verbs through a custom role is never left out; the site's Administrators only when both are empty. Never a person of another site.
    /// </remarks>
    private async Task<List<Guid>> RecipientsAsync(string type, Guid site, string? decisionVerb, CancellationToken ct)
    {
        var audience = await db.Set<NotificationType>().AsNoTracking().Where(t => t.Code == type).Select(t => t.AudienceRole).SingleOrDefaultAsync(ct);
        var names = (audience ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var holders = names.Count == 0 ? [] : await HoldersAsync(names, site, ct);
        var dot = decisionVerb?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (decisionVerb is not null && dot > 0 && dot < decisionVerb.Length - 1)
        {
            var area = decisionVerb[..dot];
            var action = decisionVerb[(dot + 1)..];
            var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
            foreach (var u in users)
                if (!holders.Contains(u) && (await access.OfUserAsync(u, ct)).HasForSite(area, action, site)) holders.Add(u);
        }

        return holders.Count > 0 ? [.. holders.Order()] : await HoldersAsync([FallbackRole], site, ct);
    }

    private async Task<List<Guid>> HoldersAsync(IReadOnlyCollection<string> names, Guid siteId, CancellationToken ct)
    {
        var lowered = names.Select(n => n.ToLowerInvariant()).ToList();
        var now = clock.UtcNow;
        return await (from a in db.Set<RoleAssignment>().AsNoTracking()
                      join r in db.Set<Role>().AsNoTracking() on a.RoleId equals r.Id
                      join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                      join s in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals s.Id
                      where r.Status == "active" && u.Status == "active" && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                            && ((r.TemplateCode != null && names.Contains(r.TemplateCode)) || lowered.Contains(r.NameNormalized))
                            && (s.AppliesToAll || db.Set<SiteScopeSite>().Any(z => z.SiteScopeId == s.Id && z.SiteId == siteId))
                      select u.Id).Distinct().OrderBy(id => id).ToListAsync(ct);
    }
}
