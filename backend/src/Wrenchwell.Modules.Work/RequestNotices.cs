using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Who may see a request (spec 13), shared by the R3a request services: site scope with requests.view, and every request
/// in scope only with requests.triage or audit.view; anyone else sees their own requests. Outside that: 404.
/// </summary>
public sealed class RequestGate(AppDbContext db, WorkAccess access, IActorContext actor)
{
    public Guid Me => actor.ActorId;

    public bool IsPerson => actor.ActorKind == ActorKind.User;

    /// <summary>
    /// CSE-4 (F146): true when the caller sees every request at <paramref name="siteId"/> (requests.triage or audit.view AT that
    /// site); otherwise they see only their own requests there.
    /// </summary>
    public async Task<bool> SeesAllAsync(Guid siteId, CancellationToken ct) =>
        await access.HasForSiteAsync(Areas.Requests, Actions.Triage, siteId, ct) || await access.HasForSiteAsync(Areas.Audit, Actions.View, siteId, ct);

    /// <summary>CSE-4 (F146): the sites where the caller sees every request (requests.triage or audit.view there); null means every site.</summary>
    public async Task<IReadOnlyCollection<Guid>?> SeesAllSitesAsync(CancellationToken ct)
    {
        var triage = await access.SitesAsync(Areas.Requests, Actions.Triage, ct);
        var audit = await access.SitesAsync(Areas.Audit, Actions.View, ct);
        if (triage is null || audit is null) return null;
        return triage.Union(audit).ToList();
    }
    public bool IsOwner(WorkRequest r) => IsPerson && r.RequesterUserId == actor.ActorId;

    /// <summary>"area.action" at the site.</summary>
    public Task<bool> HasAsync(string permission, Guid siteId, CancellationToken ct)
    {
        var dot = permission.IndexOf('.', StringComparison.Ordinal);
        return access.HasForSiteAsync(permission[..dot], permission[(dot + 1)..], siteId, ct);
    }

    public async Task<bool> HasAllAsync(IEnumerable<string> permissions, Guid siteId, CancellationToken ct)
    {
        foreach (var p in permissions)
        {
            if (!await HasAsync(p, siteId, ct)) return false;
        }

        return true;
    }

    public async Task<WorkRequest> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<WorkRequest>() : db.Set<WorkRequest>().AsNoTracking();
        var r = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Request");
        if (!await access.HasForSiteAsync(Areas.Requests, Actions.View, r.SiteId, ct)) throw new NotFoundException("Request");
        if (!IsOwner(r) && !await SeesAllAsync(r.SiteId, ct)) throw new NotFoundException("Request");
        return r;
    }
}

/// <summary>
/// Notices of the requests module (Functional Spec Requests v1 section 10; contract F40, F43): the requester email outbox
/// (app.contact_mail_outbox: enqueued in the request's transaction, sent by the Worker; daily cap collapses into one digest
/// row per request and day, never dropped; every queued status notice audited requests.request.status_notified) and the
/// in-app and email notices to people (INotifier). Payloads hold ids and codes only (R-8): never the description, an
/// internal comment or an address.
/// </summary>
public sealed class RequestNotices(AppDbContext db, IAuditWriter audit, INotifier notifier, RuleLookup rules, IClock clock, IAccessEvaluator evaluator,
    ILogger<RequestNotices> log, IEnumerable<ISafetyAlertRecipients>? extraRecipients = null) // Run 13b R3 (HCF-46): pack-named recipients
{
    public const string InfoNeeded = "request_info_needed";
    public const string InfoReply = "request_info_reply";
    public const string Declined = "request_declined";
    public const string ConvertedNotice = "request_converted";
    public const string Progress = "request_progress";
    public const string DuplicateNotice = "request_duplicate";
    public const string SafetyAlert = "request_safety_alert";
    public const string SafetyWithdrawn = "request_safety_withdrawn"; // Run 7 CO-R7-15 CSE-24
    public const string SafetyDeclineReview = "request_safety_decline_review";
    public const string NewForTriage = "request_new_for_triage"; // R3b carry-in (spec 10)
    public const string HeldNotice = "request_held"; // R3b carry-in (spec 10)

    private static readonly string[] CountedKinds = [ContactMailKinds.Notice, ContactMailKinds.InfoRequested];

    /// <summary>
    /// Queues one email to the request's contact. confirm, status_link and resend are plain rows; notice and info_requested
    /// count against intake.notices_per_request_per_day and beyond it collapse into the day's digest row; each of those is
    /// audited requests.request.status_notified. Nothing when the request has no contact or the contact unsubscribed.
    /// </summary>
    public async Task QueueContactAsync(WorkRequest r, string kind, IDictionary<string, object?>? payload, CancellationToken ct)
    {
        if (r.ContactId is not { } contactId) return;
        var contact = await db.Set<RequestContact>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == contactId, ct);
        if (contact is null || contact.UnsubscribedAt is not null) return;
        var now = clock.UtcNow;
        var data = new Dictionary<string, object?>(payload ?? new Dictionary<string, object?>()) { ["request_id"] = r.Id, ["reference_code"] = r.ReferenceCode };
        var status = kind is ContactMailKinds.Notice or ContactMailKinds.InfoRequested;
        var digest = false;
        if (status)
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var dayStart = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var queued = await db.Set<ContactMailOutbox>().CountAsync(m => m.RequestId == r.Id && CountedKinds.Contains(m.Kind) && m.CreatedAt >= dayStart, ct);
            var cap = await rules.IntAsync(RuleSets.RequestsIntake, "intake.notices_per_request_per_day", ct);
            if (ContactMailBackoff.CollapseToDigest(queued, cap))
            {
                digest = true;
                var row = await db.Set<ContactMailOutbox>().SingleOrDefaultAsync(m => m.RequestId == r.Id && m.Kind == ContactMailKinds.Digest && m.DigestDate == today, ct);
                var count = 1;
                if (row is not null && JsonDocument.Parse(row.Payload).RootElement.TryGetProperty("count", out var c) && c.TryGetInt32(out var n)) count = n + 1;
                data["digest"] = true;
                data["count"] = count;
                var json = JsonSerializer.Serialize(data);
                if (row is null)
                {
                    db.Add(new ContactMailOutbox
                    {
                        Id = Ids.New(), RequestId = r.Id, ContactId = contactId, Kind = ContactMailKinds.Digest, DigestDate = today, Payload = json, NextAttemptAt = now,
                    });
                }
                else
                {
                    row.Payload = json;
                    if (row.SentAt is not null || row.FailedAt is not null)
                    {
                        row.SentAt = null;
                        row.FailedAt = null;
                        row.Attempts = 0;
                        row.LastErrorClass = null;
                    }
                    else if (row.LastErrorClass == ContactMailSender.HandoffMade)
                    {
                        row.LastErrorClass = null; // F163: the marker was for the earlier content; the new content still goes out
                    }

                    row.NextAttemptAt = now;
                }
            }
        }

        if (!digest)
        {
            db.Add(new ContactMailOutbox { Id = Ids.New(), RequestId = r.Id, ContactId = contactId, Kind = kind, Payload = JsonSerializer.Serialize(data), NextAttemptAt = now });
        }

        await db.SaveChangesAsync(ct);
        if (status)
        {
            await audit.WriteAsync(new AuditEntry(RequestEvents.StatusNotified, RequestEntityTypes.Request, r.Id, null,
                new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, kind, @event = data.GetValueOrDefault("event"), digest }, SiteId: r.SiteId), ct);
        }
    }

    /// <summary>
    /// A change the requester is told about (spec 10): the signed-in requester gets <paramref name="type"/> (in-app and email
    /// by their preferences); the contact gets a queued <paramref name="kind"/> email. <paramref name="eventCode"/> names the
    /// change in the payload (declined, converted, progress, duplicate, reopened, info_requested).
    /// </summary>
    public async Task RequesterAsync(WorkRequest r, string type, string kind, string eventCode, IDictionary<string, object?>? payload, CancellationToken ct,
        Guid? exceptUser = null)
    {
        if (r.RequesterUserId is { } user && user != exceptUser)
        {
            await NotifyAsync(type, [user], r, ct);
        }

        var data = new Dictionary<string, object?>(payload ?? new Dictionary<string, object?>()) { ["event"] = eventCode };
        await QueueContactAsync(r, kind, data, ct);
    }

    /// <summary>A staff notice: reference, site and a link only (no description: disclosure rule of spec 10).</summary>
    public async Task NotifyAsync(string type, IReadOnlyCollection<Guid> users, WorkRequest r, CancellationToken ct, string? dedupeSuffix = null)
    {
        var to = users.Distinct().ToList();
        if (to.Count == 0) return;
        var site = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == r.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
        var data = new Dictionary<string, string>
        {
            ["reference"] = RequestReferenceCodes.Display(r.ReferenceCode), ["site"] = site, ["link"] = $"/requests/{r.Id}",
            ["status"] = RequestStatusLabels.Staff(r.Status), ["safety"] = r.SafetyFlag ? "Safety concern" : string.Empty,
        };
        await notifier.NotifyAsync(new NotifyRequest(type, to, data, RequestEntityTypes.Request, r.Id, $"{type}:{r.Id}:{dedupeSuffix ?? Ids.New().ToString("N")}"), ct);
    }

    /// <summary>
    /// Spec 10 request_progress / 11: a converted request's order moved from <paramref name="from"/> to <paramref name="to"/>;
    /// the requester is told only when the label they see changes (one notice per change; digest past the daily cap).
    /// </summary>
    public async Task OrderProgressedAsync(Guid requestId, string from, string to, CancellationToken ct)
    {
        var r = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null || r.Status != RequestStatuses.Converted) return;
        var before = RequestStatusLabels.Requester(r.Status, from);
        var after = RequestStatusLabels.Requester(r.Status, to);
        if (before == after) return;
        await RequesterAsync(r, Progress, ContactMailKinds.Notice, "progress", new Dictionary<string, object?> { ["work_order_status"] = to }, ct);
    }

    // ------------------------------------------------------------------------------------------------ recipients

    /// <summary>Active reviewers of a kind (designated, fallback) of the request's link, or of every link of its site.</summary>
    public async Task<List<Guid>> ReviewersAsync(WorkRequest r, string kind, CancellationToken ct)
    {
        var q = from rv in db.Set<IntakeReviewer>().AsNoTracking()
                join l in db.Set<IntakeLink>().AsNoTracking() on rv.LinkId equals l.Id
                join u in db.Set<AppUser>().AsNoTracking() on rv.UserId equals u.Id
                where rv.Active && rv.Kind == kind && u.Status == "active"
                select new { rv.UserId, l.Id, l.SiteId };
        q = r.IntakeLinkId is { } link ? q.Where(x => x.Id == link) : q.Where(x => x.SiteId == r.SiteId);
        return await q.Select(x => x.UserId).Distinct().ToListAsync(ct);
    }

    /// <summary>Active users who hold area.action at the site now.</summary>
    public async Task<List<Guid>> UsersWithAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where p.Area == area && p.Action == action && u.Status == "active"
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                      && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var user in candidates)
        {
            if ((await evaluator.ForUserAsync(user, null, ct)).HasForSite(area, action, siteId)) result.Add(user);
        }

        return result;
    }

    /// <summary>
    /// R3b carry-in (spec 10 request_new_for_triage): a request that reached New is announced to the members of its routed team
    /// who hold requests.triage at its site; an unrouted one to the site's reviewers (designated and fallback), else to the
    /// holders of requests.triage at the site. The requester is never told here.
    /// </summary>
    public async Task NewForTriageAsync(WorkRequest r, CancellationToken ct)
    {
        List<Guid> to;
        if (r.RoutedTeamId is { } team)
        {
            var members = await (from m in db.Set<TeamMember>().AsNoTracking()
                                 join u in db.Set<AppUser>().AsNoTracking() on m.UserId equals u.Id
                                 where m.TeamId == team && m.LeftOn == null && u.Status == "active"
                                 select m.UserId).Distinct().ToListAsync(ct);
            to = [];
            foreach (var user in members)
            {
                if ((await evaluator.ForUserAsync(user, null, ct)).HasForSite(Areas.Requests, Actions.Triage, r.SiteId)) to.Add(user);
            }
        }
        else
        {
            to = [.. (await ReviewersAsync(r, "designated", ct)).Concat(await ReviewersAsync(r, "fallback", ct)).Distinct()];
            if (to.Count == 0) to = await UsersWithAsync(Areas.Requests, Actions.Triage, r.SiteId, ct);
        }

        if (r.RequesterUserId is { } requester) to.Remove(requester);
        await NotifyAsync(NewForTriage, to, r, ct, "new");
    }

    /// <summary>R3b carry-in (spec 10 request_held): a held request is announced to the link's fallback reviewers (else its designated ones).</summary>
    public async Task HeldAsync(WorkRequest r, CancellationToken ct)
    {
        var to = await ReviewersAsync(r, "fallback", ct);
        if (to.Count == 0) to = await ReviewersAsync(r, "designated", ct);
        if (to.Count == 0) to = await UsersWithAsync(Areas.Requests, Actions.Triage, r.SiteId, ct);
        await NotifyAsync(HeldNotice, to, r, ct, "held");
    }

    /// <summary>
    /// T1, T2, T3 with the safety flag (WRQ-09-AC1, R-13): audited requests.request.safety_flagged and the designated
    /// reviewers alerted at once (else the fallback reviewers, else the reviewers of the site).
    /// </summary>
    public async Task SafetyFlaggedAsync(WorkRequest r, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(RequestEvents.SafetyFlagged, RequestEntityTypes.Request, r.Id, new { safety_flag = false },
            new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status = r.Status, safety_flag = true }, SiteId: r.SiteId), ct);
        var to = await ReviewersAsync(r, "designated", ct);
        if (to.Count == 0) to = await ReviewersAsync(r, "fallback", ct);
        if (to.Count == 0) to = await UsersWithAsync(Areas.Requests, Actions.Triage, r.SiteId, ct);
        // Run 13b R3 (HR21, HCF-46-AC1): the extra recipients a pack names for the category (the named roles); never the requester
        var extra = new List<Guid>();
        if (extraRecipients is not null)
        {
            var packItem = r.CategoryId is { } cid ? await db.Set<RequestCategory>().AsNoTracking().Where(x => x.Id == cid).Select(x => x.PackItemCode).SingleOrDefaultAsync(ct) : null;
            foreach (var port in extraRecipients) extra.AddRange(await port.RecipientsAsync(r.SiteId, r.CategoryId, packItem, ct));
        }

        if (extra.Count > 0) to = [.. to.Concat(extra).Distinct().Where(u => u != r.RequesterUserId)];
        await NotifyAsync(SafetyAlert, to, r, ct, "flagged");
        log.LogInformation("Safety-flagged request {RequestId}: {Count} reviewer(s) alerted", r.Id, to.Count);
    }

    /// <summary>
    /// Run 7 CO-R7-15 CSE-24 (Run 3 ruling 2): a safety-flagged request withdrawn before anyone acknowledged it tells the same
    /// reviewers as <see cref="SafetyFlaggedAsync"/> (designated, else fallback, else the triage holders at the site) with
    /// request_safety_withdrawn (reference, site and link only). The requester is never told. An acknowledged concern, or a
    /// request that was never flagged, needs no notice. Answers the number of reviewers notified (for the withdraw audit).
    /// </summary>
    public async Task<int> SafetyWithdrawnAsync(WorkRequest r, CancellationToken ct)
    {
        if (!r.SafetyFlag || r.SafetyAckAt is not null) return 0;
        var to = await ReviewersAsync(r, "designated", ct);
        if (to.Count == 0) to = await ReviewersAsync(r, "fallback", ct);
        if (to.Count == 0) to = await UsersWithAsync(Areas.Requests, Actions.Triage, r.SiteId, ct);
        if (r.RequesterUserId is { } requester) to.Remove(requester);
        to = [.. to.Distinct()];
        await NotifyAsync(SafetyWithdrawn, to, r, ct, "withdrawn");
        log.LogInformation("Unacknowledged safety request {RequestId} withdrawn: {Count} reviewer(s) notified", r.Id, to.Count);
        return to.Count;
    }
}
