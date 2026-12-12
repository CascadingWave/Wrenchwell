using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// The notification service (PLT-27, fn-ntf-event-dispatch). Per recipient: one in-app notification, the channels from
/// the user's preference (or the type's defaults), quiet hours deferring normal types, emergencies always delivered and
/// pinned, email queued on the outbox only when the organization has a mail server. Everything is written in the
/// caller's tenant transaction.
/// </summary>
public sealed class Notifier(AppDbContext db, MailSettingsService mail, IClock clock, IConfiguration cfg, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection) : INotifier
{
    /// <summary>Pre-rendered text for one notification (escalation copies reuse the dispatch path with their own text).</summary>
    /// <remarks>PushNumber (Run 8 PLT-27-R8-AC2): the work order number the caller gave, carried to a push in payload mode wo_number only.</remarks>
    internal sealed record Content(string Subject, string Body, string? SubjectRecordType, Guid? SubjectRecordId, string? PushNumber = null);

    /// <summary>K8-61 (10)+S7: the organization's push setting in force and its sandbox flag, read once per notify call.</summary>
    internal sealed record PushContext(PushProviderSetting? Setting, bool Sandbox);

    internal async Task<PushContext> PushContextAsync(CancellationToken ct) =>
        new(await PushState.InForceAsync(db, ct), await OrgEnvironment.IsSandboxAsync(db, ct));

    public async Task<NotifyResult> NotifyAsync(NotifyRequest request, CancellationToken ct = default)
    {
        var type = await TypeAsync(request.TypeCode, ct);
        var (subjectTemplate, bodyTemplate) = await TemplateAsync(type.Id, ct);
        var data = WithAbsoluteLink(request.Data);
        var body = Bounded(TemplateSafety.Render(bodyTemplate, data), 8000);
        if (request.SecretKeys is { Count: > 0 }) body = ProtectedBody.Wrap(protection, body);
        // K8-61 (6) D17: a push carries a number only when the notice's subject IS a work order (never a requisition number)
        var pushNumber = request.SubjectRecordType == PushTypes.WorkOrderSubject && request.Data is not null && request.Data.TryGetValue("number", out var number)
            ? number
            : null;
        var content = new Content(Bounded(TemplateSafety.Render(subjectTemplate, data), 300), body, request.SubjectRecordType, request.SubjectRecordId, pushNumber);
        var push = PushTypes.Offered(type.Code) ? await PushContextAsync(ct) : null;
        var results = new List<NotifiedRecipient>();
        foreach (var userId in request.RecipientUserIds.Distinct())
        {
            if (await DispatchAsync(type, userId, content, request.DedupeKey, ct, push) is { } r) results.Add(r);
        }

        return new NotifyResult(results);
    }

    public async Task<NotifyResult> NotifyAdministratorsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupePrefix, CancellationToken ct = default) =>
        await NotifyAsync(new NotifyRequest(typeCode, await RecipientsAsync(typeCode, ct), data, subjectRecordType, subjectRecordId, dedupePrefix), ct);

    public async Task<NotifyResult> NotifySecurityContactsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupePrefix, CancellationToken ct = default, IReadOnlyCollection<Guid>? exclude = null)
    {
        var to = (await NotificationData.SecurityContactsAsync(db, clock, ct)).Where(u => exclude is null || !exclude.Contains(u)).ToList();
        return await NotifyAsync(new NotifyRequest(typeCode, to, data, subjectRecordType, subjectRecordId, dedupePrefix), ct);
    }

    /// <summary>The administrators, plus (Run 9 R3, PEN-23-AC4) the security contact role's holders for the security alert types.</summary>
    private async Task<List<Guid>> RecipientsAsync(string typeCode, CancellationToken ct)
    {
        var to = await NotificationData.AdministratorsAsync(db, clock, ct);
        if (NotificationData.SecurityContactTypes.Contains(typeCode)) to = [.. to.Union(await NotificationData.SecurityContactsAsync(db, clock, ct))];
        return to;
    }

    public Task<bool> MailConfiguredAsync(CancellationToken ct = default) => mail.ConfiguredAsync(ct);

    internal async Task<NotificationType> TypeAsync(string code, CancellationToken ct) =>
        await db.Set<NotificationType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code, ct)
        ?? throw new ValidationException("typeCode", $"Unknown notification type '{code}'.");

    /// <summary>The organization's active override (highest version) or the platform default; one text serves both channels.</summary>
    internal async Task<(string Subject, string Body)> TemplateAsync(Guid typeId, CancellationToken ct)
    {
        var t = await db.Set<NotificationTemplate>().AsNoTracking()
            .Where(x => x.NotificationTypeId == typeId && x.Active && x.Language == "en")
            .OrderBy(x => x.OrgId == null).ThenBy(x => x.Channel == Channels.InApp ? 0 : 1).ThenByDescending(x => x.Version)
            .FirstOrDefaultAsync(ct);
        return t is null ? ("{{subject}}", "{{body}}") : (t.SubjectTemplate, t.BodyTemplate);
    }

    /// <summary>Creates the in-app notification and queues or defers its channels for one recipient. Null when skipped.</summary>
    internal async Task<NotifiedRecipient?> DispatchAsync(NotificationType type, Guid userId, Content content, string? dedupeKey, CancellationToken ct, PushContext? push = null)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId && u.Status != "deactivated")
            .Select(u => new { u.Id, u.FullName, u.Email, u.TimeZone }).SingleOrDefaultAsync(ct);
        if (user is null) return null; // unknown here, other organization or deactivated: nothing is created and nothing is revealed

        var dedupe = dedupeKey is null ? null : NotificationData.Trim($"{dedupeKey}:{userId:N}", 200);
        if (dedupe is not null)
        {
            var existing = await db.Set<Notification>().AsNoTracking().Where(n => n.NotificationTypeId == type.Id && n.DedupeKey == dedupe).Select(n => n.Id).FirstOrDefaultAsync(ct);
            if (existing != Guid.Empty) return new NotifiedRecipient(userId, existing, false, "duplicate");
        }

        var prefs = await db.Set<NotificationPreference>().AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        var pref = prefs.FirstOrDefault(p => p.NotificationTypeId == type.Id);
        // emergency types are always on and pinned; preferences and quiet hours do not apply to them
        var channels = type.Emergency ? type.DefaultChannels.Union([Channels.InApp]).ToArray() : pref?.Channels ?? type.DefaultChannels;
        var now = clock.UtcNow;

        DateTimeOffset? quietUntil = null;
        string? quietText = null;
        var window = prefs.FirstOrDefault(p => p.QuietStart is not null && p.QuietEnd is not null);
        if (!type.Emergency && window is not null)
        {
            var zone = user.TimeZone ?? await NotificationData.OrgZoneAsync(db, ct);
            var localNow = await NotificationData.LocalNowAsync(db, zone, now, ct);
            if (QuietHours.QuietUntil(localNow, window.QuietStart!.Value, window.QuietEnd!.Value, window.QuietDays?.Select(d => (int)d).ToList() ?? []) is { } localEnd)
            {
                quietUntil = await NotificationData.InstantAsync(db, zone, localEnd, ct);
                quietText = $"Quiet hours until {localEnd:yyyy-MM-dd HH:mm} ({zone})";
            }
        }

        var inApp = channels.Contains(Channels.InApp);
        var n = new Notification
        {
            OrgId = orgId, Id = Ids.New(), RecipientUserId = userId, NotificationTypeId = type.Id, Subject = content.Subject, Body = content.Body,
            SubjectRecordType = content.SubjectRecordType, SubjectRecordId = content.SubjectRecordId, Emergency = type.Emergency, DedupeKey = dedupe,
            // a type the user receives by email only is kept as already read: it never raises the bell
            ReadAt = inApp ? null : now,
        };
        db.Add(n);
        var inAppAddress = NotificationData.Trim($"{user.FullName} (in-app)", 320);
        if (inApp)
        {
            if (quietUntil is { } until)
            {
                db.Add(Outbox(n, Channels.InApp, until));
                db.Add(Log(n, null, Channels.InApp, "deferred", quietText, inAppAddress, now));
            }
            else
            {
                db.Add(Log(n, null, Channels.InApp, "sent", null, inAppAddress, now));
            }
        }

        var emailOutcome = "none";
        if (channels.Contains(Channels.Email))
        {
            if (!await mail.ConfiguredAsync(ct))
            {
                // no mail server: no network call is made; the log says why (PLT-27 AC5)
                emailOutcome = "not_configured";
                db.Add(Log(n, null, Channels.Email, "failed", "Mail is not configured for this organization.", user.Email, now));
            }
            else
            {
                var o = Outbox(n, Channels.Email, quietUntil ?? now);
                db.Add(o);
                if (await OrgEnvironment.IsSandboxAsync(db, ct))
                {
                    // Run 6 R4a (PLT-32, A8): a sandbox sends nothing; the row is written suppressed and OutboxDelivery never claims it
                    o.Status = Run6ReportingValues.OutboxSuppressed;
                    emailOutcome = Run6ReportingValues.OutboxSuppressed;
                }
                else
                {
                    emailOutcome = quietUntil is null ? "queued" : "deferred";
                    if (quietUntil is not null) db.Add(Log(n, o.Id, Channels.Email, "deferred", quietText, user.Email, now));
                }
            }
        }

        // K8-61 (6)+S5: push only for the five WOM-33-R8 types, whatever a stored preference says
        if (channels.Contains(Channels.Push) && PushTypes.Offered(type.Code))
        {
            await QueuePushAsync(n, userId, user.FullName, content.PushNumber, quietUntil, quietText, now, push ?? await PushContextAsync(ct), ct);
        }

        await db.SaveChangesAsync(ct);
        return new NotifiedRecipient(userId, n.Id, inApp && quietUntil is not null, emailOutcome);
    }

    /// <summary>
    /// Run 8 PLT-27-R8 / WOM-33-R8 (R8-46, K8-45, K8-46, K8-53): a push is queued only when the organization has push enabled
    /// AND the person has a live registration on an active device. It follows quiet hours exactly like the other channels
    /// (deferred to the window end; emergencies never consult quiet hours) and the email sandbox rule (a sandbox writes the
    /// row suppressed and nothing is sent). PushDispatchJob alone sends it (claim, send, record; never re-sent once accepted).
    /// </summary>
    private async Task QueuePushAsync(Notification n, Guid userId, string fullName, string? number, DateTimeOffset? quietUntil, string? quietText, DateTimeOffset now,
        PushContext push, CancellationToken ct)
    {
        var setting = push.Setting;
        if (setting is not { Enabled: true }) return;
        if (!await PushState.Live(db, userId, setting.Provider).AnyAsync(ct)) return;
        var o = Outbox(n, Channels.Push, quietUntil ?? now);
        // PLT-27-R8-AC2: the work order number of the notice's own data, used only in payload mode wo_number (bounded by the column CHECK)
        o.PushNumber = string.IsNullOrWhiteSpace(number) || number.Trim().Length > 40 ? null : number.Trim();
        db.Add(o);
        if (push.Sandbox)
        {
            o.Status = Run6ReportingValues.OutboxSuppressed;
        }
        else if (quietUntil is not null)
        {
            db.Add(Log(n, o.Id, Channels.Push, "deferred", quietText, PushDispatchJob.Address(fullName), now));
        }
    }

    private static OutboxMessage Outbox(Notification n, string channel, DateTimeOffset due) =>
        new() { OrgId = n.OrgId, Id = Ids.New(), NotificationId = n.Id, Channel = channel, Status = "pending", NextAttemptAt = due };

    internal static DeliveryLogEntry Log(Notification n, Guid? outboxId, string channel, string outcome, string? reason, string address, DateTimeOffset at) => new()
    {
        OrgId = n.OrgId, Id = Ids.New(), NotificationId = n.Id, OutboxMessageId = outboxId, Channel = channel, AttemptedAt = at, Outcome = outcome,
        FailureReason = reason is null ? null : NotificationData.Trim(reason, 500), RecipientAddress = NotificationData.Trim(address, 320),
    };

    /// <summary>
    /// A single-use link given as a path (for example an invitation) becomes absolute when the installation names its
    /// public address (Notifications:PublicBaseUrl, the licensee's own host); otherwise the path is kept.
    /// </summary>
    private IReadOnlyDictionary<string, string>? WithAbsoluteLink(IReadOnlyDictionary<string, string>? data)
    {
        var baseUrl = cfg["Notifications:PublicBaseUrl"];
        if (data is null || string.IsNullOrWhiteSpace(baseUrl) || !data.TryGetValue("link", out var link) || !link.StartsWith('/')) return data;
        var copy = new Dictionary<string, string>(data, StringComparer.Ordinal) { ["link"] = baseUrl.TrimEnd('/') + link };
        return copy;
    }

    private static string Bounded(string text, int max)
    {
        var t = string.IsNullOrWhiteSpace(text) ? "(no text)" : text;
        return t.Length <= max ? t : t[..max];
    }
}

/// <summary>
/// A notification body that carries a secret (D44) is stored encrypted with Data Protection; only email delivery
/// unwraps it, and the inbox shows a fixed notice instead. The stored form stays within the column bound.
/// </summary>
public static class ProtectedBody
{
    private const string Prefix = "ww-protected:";
    private const string Purpose = "ww.notification.body";

    public static string Wrap(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider p, string body)
    {
        var wrapped = Prefix + p.CreateProtector(Purpose).Protect(body);
        if (wrapped.Length > 8000) throw new InvalidOperationException("A protected notification body is too long.");
        return wrapped;
    }

    public static bool IsProtected(string body) => body.StartsWith(Prefix, StringComparison.Ordinal);

    public static string ForMail(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider p, string body) =>
        IsProtected(body) ? p.CreateProtector(Purpose).Unprotect(body[Prefix.Length..]) : body;

    public const string InboxNotice = "This message contained a one-time link. It was sent by email and is not shown here.";

    public static string ForInbox(string body) => IsProtected(body) ? InboxNotice : body;
}
