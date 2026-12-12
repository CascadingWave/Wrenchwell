using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// The signed-in user's own inbox (scr-ntf-inbox-list, PLT-27 AC1): only notifications addressed to them; another
/// user's or another organization's id answers not found. Emergencies not yet acknowledged are pinned first. A
/// notification deferred by quiet hours appears once its in-app delivery is due.
/// </summary>
public sealed class InboxService(AppDbContext db, IActorContext actor, IAuditWriter audit, IClock clock)
{
    /// <summary>
    /// Server sort (UX1 contract E): received and read times. Unacknowledged emergencies stay on top whatever the sort
    /// (the inbox's safety pin); default newest first.
    /// </summary>
    private static readonly SortMap<Notification> ListSorts = SortMap<Notification>.By(n => n.Id).Key("createdAt", n => n.CreatedAt).Key("readAt", n => n.ReadAt);

    public Task<InboxPage> ListAsync(bool unreadOnly, string? typeCode, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(unreadOnly, typeCode, page, pageSize, SortRequest.None, ct);

    public async Task<InboxPage> ListAsync(bool unreadOnly, string? typeCode, int page, int pageSize, SortRequest? sort, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = Visible();
        if (unreadOnly) q = q.Where(n => n.ReadAt == null);
        if (!string.IsNullOrWhiteSpace(typeCode))
        {
            var typeId = await db.Set<NotificationType>().Where(t => t.Code == typeCode).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
            q = q.Where(n => n.NotificationTypeId == typeId);
        }

        var total = await q.CountAsync(ct);
        var pinned = q.OrderByDescending(n => n.Emergency && n.AcknowledgedAt == null);
        var ordered = ListSorts.ApplyAfter(pinned, sort) ?? pinned.ThenByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id);
        var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new InboxPage(await ViewsAsync(rows, ct), total, page, pageSize, await UnreadCountAsync(ct));
    }

    public async Task<int> UnreadCountAsync(CancellationToken ct = default) => await Visible().CountAsync(n => n.ReadAt == null, ct);

    public async Task<InboxItem> GetAsync(Guid id, CancellationToken ct = default) => (await ViewsAsync([await OwnAsync(id, ct)], ct))[0];

    public async Task<InboxItem> MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var n = await OwnAsync(id, ct);
        if (n.ReadAt is null)
        {
            n.ReadAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return await GetAsync(id, ct);
    }

    public async Task<int> MarkAllReadAsync(CancellationToken ct = default) => (await MarkAllReadWithIdsAsync(ct)).Count;

    /// <summary>Marks every unread notification of the caller read and returns the ids it marked (UX1: the bell's Undo restores exactly these).</summary>
    public async Task<IReadOnlyList<Guid>> MarkAllReadWithIdsAsync(CancellationToken ct = default)
    {
        var unread = await Visible().Where(n => n.ReadAt == null).ToListAsync(ct);
        var now = clock.UtcNow;
        foreach (var n in unread) n.ReadAt = now;
        await db.SaveChangesAsync(ct);
        return unread.Select(n => n.Id).ToList();
    }

    /// <summary>
    /// Undo of Mark all read (UX1, rule 9.10): the caller's own notifications among the ids become unread again; ids of
    /// other people's notifications are ignored. Acknowledged notifications stay read (an acknowledgement is a record).
    /// </summary>
    public async Task<int> MarkUnreadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return 0;
        var list = ids.Distinct().Take(500).ToList();
        var mine = await Visible().Where(n => list.Contains(n.Id) && n.ReadAt != null && n.AcknowledgedAt == null).ToListAsync(ct);
        foreach (var n in mine) n.ReadAt = null;
        await db.SaveChangesAsync(ct);
        return mine.Count;
    }

    /// <summary>Acknowledge records who (the audit event) and when, and stops the escalation of this notification (PLT-27 AC3).</summary>
    public async Task<InboxItem> AcknowledgeAsync(Guid id, CancellationToken ct = default)
    {
        var n = await OwnAsync(id, ct);
        if (n.AcknowledgedAt is null)
        {
            var now = clock.UtcNow;
            n.AcknowledgedAt = now;
            n.ReadAt ??= now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("notification.acknowledged", "notification", n.Id, new { acknowledged_at = (DateTimeOffset?)null }, new { acknowledged_at = now }), ct);
        }

        return await GetAsync(id, ct);
    }

    private IQueryable<Notification> Visible()
    {
        var me = actor.ActorId;
        return db.Set<Notification>().Where(n => n.RecipientUserId == me
            && !db.Set<OutboxMessage>().Any(o => o.NotificationId == n.Id && o.Channel == Channels.InApp && o.Status != "sent"));
    }

    private async Task<Notification> OwnAsync(Guid id, CancellationToken ct) =>
        await Visible().SingleOrDefaultAsync(n => n.Id == id, ct) ?? throw new NotFoundException("Notification");

    private async Task<List<InboxItem>> ViewsAsync(List<Notification> rows, CancellationToken ct)
    {
        var typeIds = rows.Select(r => r.NotificationTypeId).Distinct().ToList();
        var types = await db.Set<NotificationType>().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var escalated = await db.Set<EscalationRule>().Where(r => r.Active && typeIds.Contains(r.NotificationTypeId)).Select(r => r.NotificationTypeId).Distinct().ToListAsync(ct);
        var name = await db.Set<AppUser>().Where(u => u.Id == actor.ActorId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return rows.Select(n => new InboxItem(n.Id, types[n.NotificationTypeId].Code, types[n.NotificationTypeId].Name, n.Subject, ProtectedBody.ForInbox(n.Body), n.SubjectRecordType, n.SubjectRecordId,
            n.CreatedAt, n.ReadAt, n.AcknowledgedAt, n.AcknowledgedAt is null ? null : name, n.Emergency, n.Emergency || escalated.Contains(n.NotificationTypeId))).ToList();
    }
}

/// <summary>
/// The signed-in user's own notification preferences (scr-ntf-preferences): in-app and email per type, one quiet-hours
/// window, digest. Emergency types are shown as always on and cannot be switched off; there is no SMS channel (PLT-28 AC6).
/// Run 8 WOM-33-R8 (R8-46): push is a per-type choice (defaults from the type: on for assignment and emergency); the
/// "not available" statement stays only while the organization has push disabled. Stored on the server, so they follow
/// the user to any device.
/// </summary>
public sealed class PreferenceService(AppDbContext db, IActorContext actor, IAuditWriter audit)
{
    public const string PushNote = "Push notifications are not available in this version.";
    public const string PushNoteEnabled = "Push notifications go to the phones you have signed in on with the app.";
    private static readonly string[] Digests = ["none", "daily"];

    public async Task<PreferencesView> GetAsync(CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().Where(u => u.Id == actor.ActorId).Select(u => new { u.Status, u.TimeZone }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Preferences");
        var types = await db.Set<NotificationType>().OrderBy(t => t.Name).ToListAsync(ct);
        var prefs = await db.Set<NotificationPreference>().Where(p => p.UserId == actor.ActorId).ToListAsync(ct);
        var rows = types.Select(t =>
        {
            var p = prefs.FirstOrDefault(x => x.NotificationTypeId == t.Id);
            var ch = t.Emergency ? t.DefaultChannels.Union([Channels.InApp]).ToArray() : p?.Channels ?? t.DefaultChannels;
            return new PreferenceRow(t.Code, t.Name, t.Emergency, ch.Contains(Channels.InApp), ch.Contains(Channels.Email), PushTypes.Offered(t.Code) && ch.Contains(Channels.Push), t.DefaultChannels);
        }).ToList();
        var w = prefs.FirstOrDefault(p => p.QuietStart is not null);
        var zone = user.TimeZone ?? await NotificationData.OrgZoneAsync(db, ct);
        var pushOn = await PushState.EnabledAsync(db, ct);
        return new PreferencesView(rows, new QuietHoursView(w?.QuietStart?.ToString("HH:mm"), w?.QuietEnd?.ToString("HH:mm"), w?.QuietDays?.Select(d => (int)d).Order().ToList() ?? []),
            prefs.FirstOrDefault()?.Digest ?? "none", zone, prefs.Sum(p => p.RowVersion), user.Status != "active",
            pushOn ? PushNoteEnabled : PushNote, pushOn);
    }

    public async Task<PreferencesView> SaveAsync(SavePreferencesRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var status = await db.Set<AppUser>().Where(u => u.Id == actor.ActorId).Select(u => u.Status).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Preferences");
        if (status != "active") throw new ConflictException("Preferences cannot be changed while your account is not active.");
        var prefs = await db.Set<NotificationPreference>().Where(p => p.UserId == actor.ActorId).ToListAsync(ct);
        if (prefs.Sum(p => p.RowVersion) != req.Version) throw new ConcurrencyException();

        var errors = new Dictionary<string, string[]>();
        TimeOnly? start = null, end = null;
        var hasStart = !string.IsNullOrWhiteSpace(req.QuietStart);
        var hasEnd = !string.IsNullOrWhiteSpace(req.QuietEnd);
        if (hasStart != hasEnd) errors["quietHours"] = ["Give both the start and the end of quiet hours, or neither."];
        else if (hasStart)
        {
            if (!TimeOnly.TryParseExact(req.QuietStart!.Trim(), "HH:mm", out var s)) errors["quietStart"] = ["Enter the start as HH:mm."];
            else start = s;
            if (!TimeOnly.TryParseExact(req.QuietEnd!.Trim(), "HH:mm", out var e)) errors["quietEnd"] = ["Enter the end as HH:mm."];
            else end = e;
            if (start is not null && start == end) errors["quietEnd"] = ["The end must differ from the start."];
        }

        var days = (req.QuietDays ?? []).Distinct().Order().ToList();
        if (days.Any(d => d is < 0 or > 6)) errors["quietDays"] = ["Choose days from Sunday to Saturday."];
        var digest = string.IsNullOrWhiteSpace(req.Digest) ? "none" : req.Digest;
        if (!Digests.Contains(digest)) errors["digest"] = ["Choose immediate or daily digest."];
        var types = await db.Set<NotificationType>().ToDictionaryAsync(t => t.Code, ct);
        var unknown = (req.Types ?? []).Where(t => !types.ContainsKey(t.TypeCode)).Select(t => t.TypeCode).ToList();
        if (unknown.Count > 0) errors["types"] = [$"Unknown notification type: {string.Join(", ", unknown)}."];
        // K8-61 (6)+S5: push only on the five WOM-33-R8 work order types; (8) and never while the organization has push off
        var pushOn = (req.Types ?? []).Where(t => t.Push == true).Select(t => t.TypeCode).ToList();
        if (pushOn.Any(c => !PushTypes.Offered(c)))
        {
            errors["push"] = [$"Push is offered only for work order notices: {string.Join(", ", pushOn.Where(c => !PushTypes.Offered(c)))}."];
        }
        else if (pushOn.Count > 0 && !await PushState.EnabledAsync(db, ct))
        {
            errors["push"] = ["Push notifications are not enabled for your organization."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        var before = prefs.Select(p => new { type = p.NotificationTypeId, channels = p.Channels, p.QuietStart, p.QuietEnd, p.Digest }).ToList();
        var inputs = (req.Types ?? []).ToDictionary(t => t.TypeCode);
        foreach (var t in types.Values)
        {
            // emergency types keep their default channels: they cannot be switched off
            var stored = prefs.FirstOrDefault(p => p.NotificationTypeId == t.Id)?.Channels ?? t.DefaultChannels;
            // Run 8 WOM-33-R8: push absent from the input keeps the current push choice (a 1a client never sends it)
            var channels = t.Emergency || !inputs.TryGetValue(t.Code, out var input)
                ? stored
                : [.. Channels.All.Where(c => c switch
                {
                    Channels.InApp => input.InApp,
                    Channels.Email => input.Email,
                    Channels.Push => PushTypes.Offered(t.Code) && (input.Push ?? stored.Contains(Channels.Push)),
                    _ => false,
                })];
            if (t.Emergency) channels = t.DefaultChannels;
            var p = prefs.FirstOrDefault(x => x.NotificationTypeId == t.Id);
            if (p is null)
            {
                p = new NotificationPreference { OrgId = orgId, Id = Ids.New(), UserId = actor.ActorId, NotificationTypeId = t.Id };
                db.Add(p);
            }

            p.Channels = channels;
            p.QuietStart = start;
            p.QuietEnd = end;
            p.QuietDays = start is null ? null : days.Select(d => (short)d).ToArray();
            p.Digest = digest;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("notification.preferences_saved", "app_user", actor.ActorId, before,
            new { types = inputs.Values.Select(i => new { i.TypeCode, i.InApp, i.Email, i.Push }), quiet_start = start, quiet_end = end, quiet_days = days, digest }), ct);
        return await GetAsync(ct);
    }
}
