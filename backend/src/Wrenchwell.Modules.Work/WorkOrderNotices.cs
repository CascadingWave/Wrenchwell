using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Work order notices by email and in-app (Run 3 R3b, WOM-33a; Functional Spec Work Orders v1 section 7.7; contract F50).
/// REUSE <see cref="INotifier"/> in the caller's transaction; the recipients are resolved here, by the caller. Payloads carry
/// the number, title, site, priority and status words only: never a description or comment text (R-8). An order of an
/// emergency priority (priority setting emergency) is told with work_order_emergency, which the notification service delivers
/// through quiet hours (the emergency bypass). Push is not built (33b).
/// </summary>
public sealed class WorkOrderNotices(AppDbContext db, INotifier notifier, IAccessEvaluator evaluator, IActorContext actor, IClock clock)
{
    public const string Assigned = "work_order_assigned";
    public const string StatusChanged = "work_order_status_changed";
    public const string ApprovalNeeded = "work_order_approval_needed";
    public const string Overdue = "work_order_overdue";
    public const string Emergency = "work_order_emergency";
    public const string AfterFactDue = "work_order_after_fact_due";

    /// <summary>The R1b breach type keeps its code (spec 7.7 calls it work_order_response_breach; mapped in the docs).</summary>
    public const string ResponseBreach = NotificationTypes.WorkOrderClockBreached;

    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _supervisors = [];

    // ------------------------------------------------------------------------------------------------ notices

    /// <summary>AS1, AS2, AS4: the people now holding the order are told (work_order_emergency for an emergency priority).</summary>
    public async Task AssignedAsync(WorkOrder w, IReadOnlyCollection<Guid> recipients, string change, Guid assignmentId, CancellationToken ct)
    {
        var to = recipients.Where(u => u != Me).Distinct().ToList();
        if (to.Count == 0) return;
        var emergency = await IsEmergencyAsync(w.PriorityId, ct);
        var type = emergency ? Emergency : Assigned;
        await SendAsync(type, to, w, await DataAsync(w, ct, ("change", change)), $"{type}:{assignmentId:N}", ct);
    }

    /// <summary>AS2 / AS5: the order's creator (the planner) is told of a pick or a deactivated assignee.</summary>
    public Task CreatorAsync(WorkOrder w, string change, string dedupe, CancellationToken ct) =>
        AssignedToAsync(w, [w.CreatedBy], change, dedupe, ct);

    private async Task AssignedToAsync(WorkOrder w, IReadOnlyCollection<Guid> users, string change, string dedupe, CancellationToken ct)
    {
        var to = users.Where(u => u != Me && u != SystemActor.Id).Distinct().ToList();
        if (to.Count == 0) return;
        await SendAsync(Assigned, to, w, await DataAsync(w, ct, ("change", change)), $"{Assigned}:{dedupe}", ct);
    }

    /// <summary>Spec 7.7 / F52: the requester (of the linked request) and the creator are told of a status change, in status words only.</summary>
    public async Task StatusChangedAsync(WorkOrder w, string from, string to, Guid statusEventId, CancellationToken ct)
    {
        var recipients = new[] { w.CreatedBy, w.RequesterUserId ?? Guid.Empty }.Where(u => u != Guid.Empty && u != Me && u != SystemActor.Id).Distinct().ToList();
        if (recipients.Count == 0) return;
        var labels = await db.Set<WorkOrderStatusSetting>().AsNoTracking().ToDictionaryAsync(s => s.Status, s => s.Label, ct);
        var site = await SiteNameAsync(w.SiteId, ct);
        var data = new Dictionary<string, string>
        {
            ["number"] = w.Number, ["site"] = site, ["from"] = labels.GetValueOrDefault(from, from), ["status"] = labels.GetValueOrDefault(to, to), ["link"] = Link(w),
        };
        await SendAsync(StatusChanged, recipients, w, data, $"{StatusChanged}:{statusEventId:N}", ct);
    }

    /// <summary>AP1, AP4, AP7: the approvers at the order's site, never the creator or the requester (they cannot approve it).</summary>
    public async Task ApprovalNeededAsync(WorkOrder w, Guid approvalId, bool afterTheFact, CancellationToken ct)
    {
        var to = (await UsersWithAsync(Areas.WorkOrders, Actions.Approve, w.SiteId, ct))
            .Where(u => u != w.CreatedBy && u != w.RequesterUserId && u != Me).ToList();
        if (to.Count == 0) return;
        var data = await DataAsync(w, ct, ("kind", afterTheFact ? "after the fact (emergency work already started)" : "before work starts"));
        data["link"] = "/work-orders/approvals";
        await SendAsync(ApprovalNeeded, to, w, data, $"{ApprovalNeeded}:{approvalId:N}", ct);
    }

    /// <summary>AP6: the supervisors of the site are told once that an after-the-fact approval lapsed.</summary>
    public async Task AfterFactDueAsync(WorkOrder w, Guid approvalId, DateTimeOffset dueBy, CancellationToken ct)
    {
        var to = await SupervisorsAsync(w.SiteId, ct);
        if (to.Count == 0) return;
        var data = await DataAsync(w, ct, ("due", await LocalTextAsync(w.SiteId, dueBy, ct)));
        data["link"] = "/work-orders/approvals?tab=lapsed";
        await SendAsync(AfterFactDue, to, w, data, $"{AfterFactDue}:{approvalId:N}", ct);
    }

    /// <summary>R4b (spec 8, F65): a start past a soft safety check - the site's supervisors are told what was missing and the reason.</summary>
    public async Task GateOverrideAsync(WorkOrder w, string person, string missing, string reason, CancellationToken ct)
    {
        var to = (await SupervisorsAsync(w.SiteId, ct)).Where(u => u != Me).ToList();
        if (to.Count == 0) return;
        var data = await DataAsync(w, ct, ("person", person), ("missing", missing), ("reason", reason));
        await SendAsync(WorkOrderGateOverride, to, w, data, $"{WorkOrderGateOverride}:{w.Id:N}:{Ids.New():N}", ct);
    }

    /// <summary>R4b PermitExpiryJobs (spec 8): a permit expired while the work is in progress - the site's supervisors, once per permit.</summary>
    public async Task PermitExpiredAsync(WorkOrder w, Guid permitId, string permit, DateTimeOffset expiresAt, CancellationToken ct)
    {
        var to = await SupervisorsAsync(w.SiteId, ct);
        if (to.Count == 0) return;
        var data = await DataAsync(w, ct, ("permit", permit), ("expires", await LocalTextAsync(w.SiteId, expiresAt, ct)));
        await SendAsync(WorkOrderPermitExpired, to, w, data, $"{WorkOrderPermitExpired}:{permitId:N}", ct);
    }

    /// <summary>
    /// Run 12 R2c (SAF-52, SAF-53, SAF-49): a notice ABOUT a permit (subject_record_id = the permit) to the given people, of a notification type
    /// the Safety pack's manifest registers (S26); a type that is not registered (the pack content not loaded) sends nothing. Counts and links
    /// only, never free text (spec R2 section 8).
    /// </summary>
    public Task<NotifyResult?> PermitNoticeAsync(string type, IReadOnlyCollection<Guid> to, Dictionary<string, string> data, Guid permitId, string dedupe, CancellationToken ct) =>
        RegisteredNoticeAsync(type, to, data, SignatureEntityTypes.Permit, permitId, dedupe, ct);

    /// <summary>The same for any subject (the program review reminder is about a site).</summary>
    public async Task<NotifyResult?> RegisteredNoticeAsync(string type, IReadOnlyCollection<Guid> to, Dictionary<string, string> data, string? subjectType, Guid? subjectId,
        string dedupe, CancellationToken ct)
    {
        var recipients = to.Where(u => u != Guid.Empty && u != SystemActor.Id).Distinct().ToList();
        if (recipients.Count == 0) return null;
        if (!await db.Set<NotificationType>().AsNoTracking().AnyAsync(t => t.Code == type, ct)) return null;
        return await notifier.NotifyAsync(new NotifyRequest(type, recipients, data, subjectType, subjectId, dedupe), ct);
    }

    public const string WorkOrderGateOverride = "work_order_gate_override";
    public const string WorkOrderPermitExpired = "work_order_permit_expired";

    /// <summary>fn-wom-jobs: past its due date, the assignees and the site's supervisors, once per order per site business date.</summary>
    public async Task<int> OverdueAsync(WorkOrder w, DateOnly siteDate, CancellationToken ct)
    {
        var to = (await HoldersAsync(w.Id, ct)).Concat(await SupervisorsAsync(w.SiteId, ct)).Distinct().ToList();
        if (to.Count == 0) return 0;
        var data = await DataAsync(w, ct, ("due", w.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty));
        var result = await notifier.NotifyAsync(new NotifyRequest(Overdue, to, data, WorkEntityTypes.WorkOrder, w.Id,
            $"{Overdue}:{w.Id:N}:{siteDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}"), ct);
        return result.Recipients.Count(r => r.EmailOutcome != "duplicate");
    }

    // ------------------------------------------------------------------------------------------------ recipients

    /// <summary>The people holding an order now: live person assignees and the live members of live team assignees.</summary>
    public async Task<List<Guid>> HoldersAsync(Guid workOrderId, CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderAssignment>().AsNoTracking()
            .Where(a => a.WorkOrderId == workOrderId && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null)
            .Select(a => new { a.AssigneeUserId, a.AssigneeTeamId }).ToListAsync(ct);
        var people = rows.Where(r => r.AssigneeUserId != null).Select(r => r.AssigneeUserId!.Value).ToList();
        var teams = rows.Where(r => r.AssigneeTeamId != null).Select(r => r.AssigneeTeamId!.Value).ToList();
        if (teams.Count > 0) people.AddRange(await TeamMembersAsync(teams, ct));
        return people.Distinct().ToList();
    }

    /// <summary>The active, current members of teams.</summary>
    public async Task<List<Guid>> TeamMembersAsync(IReadOnlyCollection<Guid> teamIds, CancellationToken ct) =>
        await (from m in db.Set<TeamMember>().AsNoTracking()
               join u in db.Set<AppUser>().AsNoTracking() on m.UserId equals u.Id
               where teamIds.Contains(m.TeamId) && m.LeftOn == null && u.Status == "active"
               select m.UserId).Distinct().ToListAsync(ct);

    /// <summary>Active users holding area.action at the site now (own role grants; the TransferService approvers pattern).</summary>
    public async Task<List<Guid>> UsersWithAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where p.Area == area && p.Action == action && u.Status == "active" && u.Id != SystemActor.Id
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                      && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var user in candidates)
        {
            if ((await evaluator.ForUserAsync(user, null, ct)).OwnGrants.TryGetValue($"{area}.{action}", out var sites) && (sites.AllSites || sites.SiteIds.Contains(siteId)))
            {
                result.Add(user);
            }
        }

        return result;
    }

    /// <summary>Active users holding the Supervisor/Approver baseline role who may see work orders at the site (the R1b breach recipients).</summary>
    public async Task<IReadOnlyList<Guid>> SupervisorsAsync(Guid siteId, CancellationToken ct)
    {
        if (_supervisors.TryGetValue(siteId, out var cached)) return cached;
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join r in db.Set<Role>() on ra.RoleId equals r.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where r.Baseline && r.Name == BaselineRoles.Supervisor && r.Status == "active" && u.Status == "active" && u.Id != SystemActor.Id
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var userId in candidates)
        {
            if ((await evaluator.ForUserAsync(userId, null, ct)).HasForSite(Areas.WorkOrders, Actions.View, siteId)) result.Add(userId);
        }

        _supervisors[siteId] = result;
        return result;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : Guid.Empty;

    private Task SendAsync(string type, IReadOnlyList<Guid> to, WorkOrder w, Dictionary<string, string> data, string dedupe, CancellationToken ct) =>
        notifier.NotifyAsync(new NotifyRequest(type, to, data, WorkEntityTypes.WorkOrder, w.Id, dedupe), ct);

    public async Task<bool> IsEmergencyAsync(Guid priorityId, CancellationToken ct) =>
        await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(s => s.PriorityValueId == priorityId).Select(s => s.Emergency).SingleOrDefaultAsync(ct);

    /// <summary>
    /// Run 3 R5a (F68, TE4, TE5): a time entry notice (timer limit, correction filed, fix asked) to the given people (the actor only
    /// when <paramref name="includeActor"/>: the timer limit tells the owner who opened the order), once per <paramref name="dedupe"/>. The subject is the order; the payload carries status words and times only.
    /// </summary>
    public async Task TimeEntryNoticeAsync(WorkOrder w, string type, IReadOnlyCollection<Guid> recipients, string dedupe, bool includeActor, CancellationToken ct,
        params (string Key, string Value)[] extra)
    {
        var to = recipients.Where(u => (includeActor || u != Me) && u != SystemActor.Id && u != Guid.Empty).Distinct().ToList();
        if (to.Count == 0) return;
        await SendAsync(type, to, w, await DataAsync(w, ct, extra), $"{type}:{dedupe}", ct);
    }

    private static string Link(WorkOrder w) => $"/work-orders/{w.Id}";

    private async Task<string> SiteNameAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == siteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;

    /// <summary>Number, title, site, priority and link (no description or comment text, R-8) plus the extra values.</summary>
    private async Task<Dictionary<string, string>> DataAsync(WorkOrder w, CancellationToken ct, params (string Key, string Value)[] extra)
    {
        var priority = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == w.PriorityId).Select(v => v.Label).SingleOrDefaultAsync(ct) ?? string.Empty;
        var data = new Dictionary<string, string>
        {
            ["number"] = w.Number, ["title"] = w.Title, ["site"] = await SiteNameAsync(w.SiteId, ct), ["priority"] = priority, ["link"] = Link(w),
        };
        foreach (var (k, v) in extra) data[k] = v;
        return data;
    }

    /// <summary>The site's date at an instant (the site's own zone; the database converts with the same IANA data the triggers use).</summary>
    public async Task<DateOnly> SiteDateAsync(Guid siteId, DateTimeOffset instant, CancellationToken ct)
    {
        var zone = await ZoneAsync(siteId, ct);
        var utc = instant.ToUniversalTime();
        return await db.Database.SqlQuery<DateOnly>($"SELECT ({utc} AT TIME ZONE {zone})::date AS \"Value\"").SingleAsync(ct);
    }

    private async Task<string> LocalTextAsync(Guid siteId, DateTimeOffset instant, CancellationToken ct)
    {
        var zone = await ZoneAsync(siteId, ct);
        var utc = instant.ToUniversalTime();
        var local = await db.Database.SqlQuery<DateTime>($"SELECT ({utc} AT TIME ZONE {zone}) AS \"Value\"").SingleAsync(ct);
        return $"{local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} ({zone})";
    }

    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) is { Length: > 0 } z ? z : "UTC";
}
