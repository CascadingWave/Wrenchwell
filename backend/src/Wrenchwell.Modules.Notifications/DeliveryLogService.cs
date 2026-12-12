using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// The administrator's delivery log (scr-ntf-delivery-list, PLT-27 AC4/AC5/AC8, PLT-28 AC1): every attempt with time,
/// channel, recipient address, outcome and reason; dead messages can be re-queued. No message body, secret or token is
/// returned. Another organization's entry or message id answers not found (RLS and the tenant filter).
/// </summary>
public sealed class DeliveryLogService(AppDbContext db, MailSettingsService mail, IAuditWriter audit, IClock clock)
{
    private static readonly string[] Outcomes = ["sent", "deferred", "failed", "bounced", "dead"];

    /// <summary>Server sort (UX1 contract E): attempt time, channel, recipient and outcome; default newest first.</summary>
    private static readonly SortMap<DeliveryLogEntry> ListSorts = SortMap<DeliveryLogEntry>.By(e => e.Id)
        .Key("attemptedAt", e => e.AttemptedAt).Key("channel", e => e.Channel).Key("recipientAddress", e => e.RecipientAddress).Key("outcome", e => e.Outcome);

    public Task<DeliveryPage> ListAsync(string? status, string? channel, string? typeCode, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(status, channel, typeCode, from, to, page, pageSize, SortRequest.None, ct);

    public async Task<DeliveryPage> ListAsync(string? status, string? channel, string? typeCode, DateOnly? from, DateOnly? to, int page, int pageSize, SortRequest? sort,
        CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 200);
        IQueryable<DeliveryLogEntry> q;
        try
        {
            q = db.Set<DeliveryLogEntry>().AsNoTracking();
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Outcomes.Contains(status)) throw new ValidationException("status", "Choose a status from the list.");
                q = status == "dead"
                    ? q.Where(e => db.Set<OutboxMessage>().Any(o => o.Id == e.OutboxMessageId && o.Status == "dead"))
                    : q.Where(e => e.Outcome == status);
            }

            if (!string.IsNullOrWhiteSpace(channel)) q = q.Where(e => e.Channel == channel);
            if (!string.IsNullOrWhiteSpace(typeCode))
            {
                var typeId = await db.Set<NotificationType>().Where(t => t.Code == typeCode).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
                q = q.Where(e => db.Set<Notification>().Any(n => n.Id == e.NotificationId && n.NotificationTypeId == typeId));
            }

            if (from is { } f)
            {
                var start = await NotificationData.StartOfDayAsync(db, f, ct);
                q = q.Where(e => e.AttemptedAt >= start);
            }

            if (to is { } t)
            {
                var end = await NotificationData.StartOfDayAsync(db, t.AddDays(1), ct);
                q = q.Where(e => e.AttemptedAt < end);
            }

            var total = await q.CountAsync(ct);
            var ordered = ListSorts.Apply(q, sort) ?? q.OrderByDescending(e => e.AttemptedAt).ThenByDescending(e => e.Id);
            var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            return new DeliveryPage(await ViewsAsync(rows, ct), total, page, pageSize, await mail.ConfiguredAsync(ct));
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException { InnerException: Npgsql.NpgsqlException })
        {
            throw new SourceUnavailableException("The delivery log");
        }
    }

    public async Task<DeliveryDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var e = await db.Set<DeliveryLogEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Delivery entry");
        var view = (await ViewsAsync([e], ct))[0];
        OutboxMessage? m = e.OutboxMessageId is { } mid ? await db.Set<OutboxMessage>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == mid, ct) : null;
        List<DeliveryLogEntry> attempts = m is null ? [] : await db.Set<DeliveryLogEntry>().AsNoTracking().Where(x => x.OutboxMessageId == m.Id).OrderBy(x => x.AttemptedAt).ToListAsync(ct);
        return new DeliveryDetail(view, m?.NextAttemptAt, m?.LastError, await ViewsAsync(attempts, ct));
    }

    /// <summary>Retry dead message: re-queues it now with a fresh attempt count; the earlier attempts stay in the log.</summary>
    public async Task<DeliveryRow> RetryDeadAsync(Guid outboxMessageId, CancellationToken ct = default)
    {
        var m = await db.Set<OutboxMessage>().SingleOrDefaultAsync(o => o.Id == outboxMessageId, ct) ?? throw new NotFoundException("Message");
        if (m.Status != "dead") throw new ConflictException("Only a dead message can be retried; this one is still being delivered or was sent.");
        var before = new { m.Status, m.Attempts, m.LastError };
        m.Status = "pending";
        m.Attempts = 0;
        m.NextAttemptAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("notification.retry_dead", "outbox_message", m.Id, before, new { m.Status, m.Attempts }), ct);
        var last = await db.Set<DeliveryLogEntry>().AsNoTracking().Where(x => x.OutboxMessageId == m.Id).OrderByDescending(x => x.AttemptedAt).FirstAsync(ct);
        return (await ViewsAsync([last], ct))[0];
    }

    private async Task<List<DeliveryRow>> ViewsAsync(List<DeliveryLogEntry> rows, CancellationToken ct)
    {
        var nIds = rows.Where(r => r.NotificationId is not null).Select(r => r.NotificationId!.Value).Distinct().ToList();
        var types = await (from n in db.Set<Notification>() join t in db.Set<NotificationType>() on n.NotificationTypeId equals t.Id
                           where nIds.Contains(n.Id) select new { n.Id, t.Code, t.Name }).ToDictionaryAsync(x => x.Id, ct);
        var mIds = rows.Where(r => r.OutboxMessageId is not null).Select(r => r.OutboxMessageId!.Value).Distinct().ToList();
        var messages = await db.Set<OutboxMessage>().AsNoTracking().Where(o => mIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
        var latest = await db.Set<DeliveryLogEntry>().AsNoTracking().Where(x => x.OutboxMessageId != null && mIds.Contains(x.OutboxMessageId.Value))
            .GroupBy(x => x.OutboxMessageId!.Value).Select(g => new { g.Key, Last = g.Max(x => x.AttemptedAt) }).ToDictionaryAsync(x => x.Key, x => x.Last, ct);
        return rows.Select(e =>
        {
            var type = e.NotificationId is { } nid && types.TryGetValue(nid, out var tt) ? tt : null;
            var m = e.OutboxMessageId is { } mid && messages.TryGetValue(mid, out var mm) ? mm : null;
            var isLatest = m is not null && latest.TryGetValue(m.Id, out var last) && last == e.AttemptedAt;
            var attempts = m?.Attempts ?? 1;
            return new DeliveryRow(e.Id, e.AttemptedAt, e.Channel, e.RecipientAddress, type?.Code, type?.Name, isLatest && m!.Status == "dead" ? "dead" : e.Outcome, e.FailureReason,
                attempts, e.OutboxMessageId, m?.Status, e.IsTestSend, isLatest && m!.Status == "dead");
        }).ToList();
    }
}
