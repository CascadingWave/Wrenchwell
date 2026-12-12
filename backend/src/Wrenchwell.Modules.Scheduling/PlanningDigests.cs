using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using PV = Wrenchwell.Data.Entities.Run4PlanningValues;
using RV = Wrenchwell.Modules.Scheduling.Contracts.ReadinessValues;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b planning digests (PLN-10; Functional Spec Planning v1 sections 7.12, 11, 13 E19/E20; fork K124), run by the one reminder job
/// (ReminderJobs, after the reminder service): from digest_send_local_time (site-local) on, schedule_digest_planner per planner (holders of
/// scheduling.move and view at the site) listing the day's scheduled orders that are not ready (with the reasons; spec 7.8 "a scheduled order
/// turning not-ready sends the planner a digest line"), leave over booked work of the day and the break-ins recorded that day; and
/// schedule_digest_technician per technician listing today's and the overdue (overdue_lookback_days) orders assigned to the person or the
/// person's crew. One digest per recipient per site-local day: the claim is the notification's unique dedupe key (type, recipient, local day;
/// the existing notifier claim, uq_notification_dedupe), so a second run, a restart or a second worker sends nothing twice; only a new notice
/// is audited scheduling.reminder.sent (recipient id and item count). At most digest_max_items lines, then "and n more". Recipients are active
/// users with access at the site; addresses never reach a log or an audit payload (CSE-17). Each send in its own savepoint.
/// </summary>
public sealed partial class PlanningService
{
    private const string DigestSavepoint = "ww_planning_digest";
    private const string DigestEntity = "reminder";
    private const string DuplicateOutcome = "duplicate";

    private static readonly string[] DigestOpen = [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold];
    private static readonly string[] NotStarted = [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled];

    private readonly Dictionary<Guid, EffectiveAccess> _digestAccess = [];

    private sealed record DigestLine(DateTimeOffset? At, string Text);

    public async Task<int> RunDigestsAsync(CancellationToken ct = default)
    {
        var sendAt = TimeOnly.ParseExact(await TextRuleAsync(PlanningRuleKeys.Digest, PlanningRuleKeys.DigestSendLocalTime, ct), "HH:mm", CultureInfo.InvariantCulture);
        var maxItems = await rules.IntAsync(PlanningRuleKeys.Digest, PlanningRuleKeys.DigestMaxItems, ct);
        var lookback = await rules.IntAsync(PlanningRuleKeys.MyDay, PlanningRuleKeys.OverdueLookbackDays, ct);
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
        var planner = new Dictionary<Guid, (DateOnly Day, List<DigestLine> Lines)>();
        var technician = new Dictionary<Guid, (DateOnly Day, List<DigestLine> Lines)>();

        foreach (var site in await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct))
        {
            var zone = await ZoneOfAsync(site, ct);
            if (!SiteDateMath.IsKnownZone(zone))
            {
                // G4-A6: a site whose zone the server date class cannot resolve is skipped and logged; the rest of the run (and the reminders) go on
                log.LogWarning("Planning digest for site {SiteId} skipped ({ErrorType})", site, nameof(TimeZoneNotFoundException));
                continue;
            }

            var localNow = TimeZoneInfo.ConvertTime(clock.UtcNow, SiteDateMath.ResolveZone(zone));
            if (TimeOnly.FromDateTime(localNow.DateTime) < sendAt) continue; // K124: the digest goes at digest_send_local_time, site-local
            var today = DateOnly.FromDateTime(localNow.DateTime);
            var dayFrom = SiteDateMath.StartOfLocalDay(today, zone);
            var dayTo = SiteDateMath.StartOfLocalDay(today.AddDays(1), zone);

            // ---- the planner's lines of the site's day
            var lines = new List<DigestLine>();
            var todays = await db.Set<WorkOrder>().AsNoTracking()
                .Where(w => w.SiteId == site && w.ScheduledStart >= dayFrom && w.ScheduledStart < dayTo && NotStarted.Contains(w.Status)).OrderBy(w => w.ScheduledStart).ToListAsync(ct);
            var readiness = await EvaluateReadinessAsync(todays, null, ct);
            foreach (var w in todays.Where(w => readiness[w.Id].Overall != RV.Ready))
            {
                lines.Add(new DigestLine(w.ScheduledStart, $"{w.Number} {w.Title}: not ready at {Clock(w.ScheduledStart!.Value, zone)} {zone} ({string.Join("; ", readiness[w.Id].Reasons)})"));
            }

            var booked = await AssignedPeopleAsync(todays.Select(w => w.Id).ToList(), ct);
            var model = await CapacityModel.LoadAsync(db, site, [.. booked.Values.SelectMany(x => x).Distinct()], today.AddDays(-1), today.AddDays(1), ct);
            var names = await NamesAsync(booked.Values.SelectMany(x => x).Distinct(), ct);
            foreach (var w in todays)
            {
                var s = Local(w.ScheduledStart!.Value, zone);
                var e = w.ScheduledEnd is { } end && end > w.ScheduledStart ? Local(end, zone) : s.AddMinutes(1);
                foreach (var person in booked.GetValueOrDefault(w.Id) ?? [])
                {
                    if (model.LeaveOverlapping(person, s, e) is not null) lines.Add(new DigestLine(w.ScheduledStart, $"{w.Number} {w.Title}: {names.GetValueOrDefault(person) ?? "the assignee"} is on leave"));
                }
            }

            var breakIns = await (from c in db.Set<ScheduleChange>().AsNoTracking()
                                  join w in db.Set<WorkOrder>().AsNoTracking() on c.WorkOrderId equals w.Id
                                  where c.SiteId == site && c.BreakIn && c.Outcome == PV.OutcomeMoved && c.CreatedAt >= dayFrom && c.CreatedAt < dayTo
                                  orderby c.CreatedAt
                                  select new { w.Number, w.Title, c.ToStart, c.CreatedAt }).ToListAsync(ct);
            foreach (var b in breakIns)
            {
                lines.Add(new DigestLine(b.CreatedAt, $"{b.Number} {b.Title}: break-in into a frozen week" + (b.ToStart is { } to ? $" ({Day(SiteDateMath.ToSiteLocalDate(to, zone))} {zone})" : string.Empty)));
            }

            if (lines.Count > 0)
            {
                foreach (var u in users)
                {
                    var a = await DigestAccessAsync(u, ct);
                    if (!a.HasForSite(Areas.Scheduling, Actions.Move, site) || !a.HasForSite(Areas.Scheduling, Actions.View, site)) continue;
                    if (!planner.TryGetValue(u, out var bucket)) planner[u] = bucket = (today, []);
                    bucket.Lines.AddRange(lines);
                }
            }

            // ---- the technicians' lines: today's and overdue orders assigned to them (or their crew)
            var overdueFrom = SiteDateMath.StartOfLocalDay(today.AddDays(-lookback), zone);
            var assigned = await db.Set<WorkOrder>().AsNoTracking()
                .Where(w => w.SiteId == site && w.ScheduledStart >= overdueFrom && w.ScheduledStart < dayTo && DigestOpen.Contains(w.Status))
                .OrderBy(w => w.ScheduledStart).ThenBy(w => w.Number).ToListAsync(ct);
            var people = await AssignedPeopleAsync(assigned.Select(w => w.Id).ToList(), ct);
            foreach (var w in assigned)
            {
                var overdue = w.ScheduledStart < dayFrom;
                var text = overdue
                    ? $"{w.Number} {w.Title}: overdue since {Day(SiteDateMath.ToSiteLocalDate(w.ScheduledStart!.Value, zone))} {zone}"
                    : $"{w.Number} {w.Title}: today at {Clock(w.ScheduledStart!.Value, zone)} {zone}";
                foreach (var person in people.GetValueOrDefault(w.Id) ?? [])
                {
                    if (!users.Contains(person)) continue;
                    var a = await DigestAccessAsync(person, ct);
                    if (!a.HasForSite(Areas.WorkOrders, Actions.View, site)) continue; // a recipient who lost access is dropped
                    if (!technician.TryGetValue(person, out var bucket)) technician[person] = bucket = (today, []);
                    bucket.Lines.Add(new DigestLine(w.ScheduledStart, text));
                }
            }
        }

        var sent = 0;
        foreach (var (u, (day, lines)) in planner) sent += await SendDigestAsync(PlanningNotices.DigestPlanner, u, day, lines, maxItems, "Planning digest", "/scheduling/backlog", ct) ? 1 : 0;
        foreach (var (u, (day, lines)) in technician) sent += await SendDigestAsync(PlanningNotices.DigestTechnician, u, day, lines, maxItems, "Your work today", "/work/my", ct) ? 1 : 0;
        log.LogInformation("Planning digests: {Planners} planners, {Technicians} technicians, {Sent} sent", planner.Count, technician.Count, sent);
        return sent;
    }

    /// <summary>One digest to one recipient in its own savepoint; true when a new notice was created (the dedupe key claims it).</summary>
    private async Task<bool> SendDigestAsync(string type, Guid recipient, DateOnly day, List<DigestLine> lines, int maxItems, string title, string link, CancellationToken ct)
    {
        var shown = lines.Take(maxItems).Select(l => l.Text).ToList();
        if (lines.Count > shown.Count) shown.Add($"and {(lines.Count - shown.Count).ToString(CultureInfo.InvariantCulture)} more");
        var data = new Dictionary<string, string>
        {
            ["subject"] = $"{title}: {Count(lines.Count)} item{(lines.Count == 1 ? string.Empty : "s")} ({Day(day)})", ["body"] = string.Join("\n", shown), ["link"] = link,
            ["count"] = Count(lines.Count),
        };
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(DigestSavepoint, ct);
        try
        {
            var result = await notifier.NotifyAsync(new NotifyRequest(type, [recipient], data, null, null, $"{type}:{recipient:N}:{Day(day)}"), ct);
            await db.SaveChangesAsync(ct);
            var notice = result.Recipients.FirstOrDefault(x => x.UserId == recipient);
            var fresh = notice is not null && notice.EmailOutcome != DuplicateOutcome;
            if (fresh)
            {
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.ReminderSent, DigestEntity, notice!.NotificationId, null,
                    new { recipient_user_id = recipient, item_count = lines.Count, type_code = type, channel = "digest", local_day = day }, null), ct);
            }

            if (tx is not null) await tx.ReleaseSavepointAsync(DigestSavepoint, ct);
            return fresh;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(DigestSavepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            log.LogWarning("Planning digest {Type} for user {UserId} failed ({ErrorType})", type, recipient, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>The people live on each order: the person rows and the members (today) of the crew rows.</summary>
    private async Task<Dictionary<Guid, List<Guid>>> AssignedPeopleAsync(List<Guid> orders, CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderAssignment>().AsNoTracking()
            .Where(a => orders.Contains(a.WorkOrderId) && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null)
            .Select(a => new { a.WorkOrderId, a.AssigneeUserId, a.AssigneeTeamId }).ToListAsync(ct);
        var teams = rows.Where(r => r.AssigneeTeamId != null).Select(r => r.AssigneeTeamId!.Value).Distinct().ToList();
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var members = (await db.Set<TeamMember>().AsNoTracking().Where(m => teams.Contains(m.TeamId) && (m.LeftOn == null || m.LeftOn > today)).ToListAsync(ct))
            .GroupBy(m => m.TeamId).ToDictionary(g => g.Key, g => g.Select(m => m.UserId).ToList());
        return rows.GroupBy(r => r.WorkOrderId).ToDictionary(g => g.Key, g => g.SelectMany(r => r.AssigneeUserId is { } u ? [u]
            : r.AssigneeTeamId is { } t ? members.GetValueOrDefault(t) ?? [] : []).Distinct().ToList());
    }

    private async Task<EffectiveAccess> DigestAccessAsync(Guid user, CancellationToken ct)
    {
        if (!_digestAccess.TryGetValue(user, out var a)) _digestAccess[user] = a = await access.ForUserAsync(user, null, ct);
        return a;
    }

    private static string Clock(DateTimeOffset instant, string zone) =>
        TimeZoneInfo.ConvertTime(instant, SiteDateMath.ResolveZone(zone)).ToString("HH:mm", CultureInfo.InvariantCulture);
}
