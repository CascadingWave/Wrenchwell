using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>Outcome of one delivery run of one organization.</summary>
public sealed record DeliveryRunResult(int Claimed, int Sent, int Retrying, int Dead, string? LastError);

/// <summary>
/// Outbox delivery with retry and dead letter (fn-ntf-outbox-delivery, PLT-27 AC4, PLT-28). Runs inside the
/// organization's unit of work: due messages are claimed with FOR UPDATE SKIP LOCKED (two workers never send the same
/// message), sent only through the organization's own mail server, retried with a growing delay from rule data and
/// marked dead after the limit, when an in-app delivery_dead alert goes to the administrators. Every attempt writes a
/// delivery log entry. A run that sent anything is recorded as a background job (PLT-06). Run 8 K8-46: the claim takes
/// in-app and email rows only; a push row is PushDispatchJob's alone (its lease reclaim is at-least-once, which push cannot carry).
/// </summary>
public sealed class OutboxDelivery(AppDbContext db, MailSettingsService mail, IMailTransport transport, INotifier notifier, RuleLookup rules, IClock clock,
    ILogger<OutboxDelivery> log, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection)
{
    public async Task<DeliveryRunResult> RunAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var batch = await rules.IntAsync(NotificationRuleSets.Defaults, "notifications.delivery_batch_size", ct);
        var lockSeconds = await rules.IntAsync(NotificationRuleSets.Defaults, "notifications.claim_lock_seconds", ct);
        var retry = await NotificationRuleSets.RetryAsync(rules, ct);

        var claimed = await db.Set<OutboxMessage>().FromSqlInterpolated($"""
            SELECT * FROM app.outbox_message
            WHERE org_id = {orgId}
              AND channel IN ('in_app','email')
              AND ((status IN ('pending','retrying') AND (next_attempt_at IS NULL OR next_attempt_at <= {now}))
                   OR (status = 'sending' AND locked_until < {now}))
            ORDER BY next_attempt_at NULLS FIRST, id
            LIMIT {batch}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (claimed.Count == 0) return new DeliveryRunResult(0, 0, 0, 0, null);

        var worker = NotificationData.Trim($"{Environment.MachineName}:{Environment.ProcessId}", 100);
        foreach (var m in claimed)
        {
            m.Status = "sending";
            m.LockedBy = worker;
            m.LockedUntil = now.AddSeconds(lockSeconds);
        }

        await db.SaveChangesAsync(ct);

        var server = claimed.Any(m => m.Channel == Channels.Email) ? await mail.ServerAsync(ct) : null;
        int sent = 0, retrying = 0, dead = 0;
        string? lastError = null;
        foreach (var m in claimed)
        {
            var n = await db.Set<Notification>().SingleAsync(x => x.Id == m.NotificationId, ct);
            var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == n.RecipientUserId).Select(u => new { u.FullName, u.Email, u.Status }).SingleAsync(ct);
            var at = clock.UtcNow;
            m.Attempts++;
            m.LockedBy = null;
            m.LockedUntil = null;
            if (m.Channel == Channels.InApp)
            {
                // a deferred in-app notification becomes visible when its quiet hours end
                m.Status = "sent";
                m.NextAttemptAt = null;
                db.Add(Notifier.Log(n, m.Id, Channels.InApp, "sent", null, $"{user.FullName} (in-app)", at));
                sent++;
                continue;
            }

            string? error = null;
            var permanent = false;
            if (user.Status == "deactivated")
            {
                error = "The recipient is deactivated.";
                permanent = true;
            }
            else if (server is null)
            {
                error = "Mail is not configured for this organization.";
            }
            else
            {
                try
                {
                    await transport.SendAsync(server, new OutgoingMail(user.Email, user.FullName, n.Subject, ProtectedBody.ForMail(protection, n.Body)), ct);
                }
                catch (MailDeliveryException e)
                {
                    error = e.Reason;
                }
            }

            if (error is null)
            {
                m.Status = "sent";
                m.NextAttemptAt = null;
                m.LastError = null;
                db.Add(Notifier.Log(n, m.Id, Channels.Email, "sent", null, user.Email, at));
                sent++;
                continue;
            }

            lastError = error;
            m.LastError = NotificationData.Trim(error, 1000);
            db.Add(Notifier.Log(n, m.Id, Channels.Email, "failed", error, user.Email, at));
            var (isDead, delay) = permanent ? (true, TimeSpan.Zero) : RetryPolicy.AfterFailure(m.Attempts, retry);
            if (isDead)
            {
                m.Status = "dead";
                m.NextAttemptAt = null;
                dead++;
                log.LogWarning("Outbox message {MessageId} of organization {OrgId} is dead after {Attempts} attempts", m.Id, orgId, m.Attempts);
                await db.SaveChangesAsync(ct);
                var type = await db.Set<NotificationType>().AsNoTracking().Where(t => t.Id == n.NotificationTypeId).Select(t => t.Name).SingleAsync(ct);
                await DeadLetterAlert.RaiseAsync(notifier, m.Id, m.Attempts, type, Channels.Email, user.Email, error, ct);
            }
            else
            {
                m.Status = "retrying";
                m.NextAttemptAt = at + delay;
                retrying++;
            }
        }

        await db.SaveChangesAsync(ct);
        var result = new DeliveryRunResult(claimed.Count, sent, retrying, dead, lastError);
        db.Add(new BackgroundJobRecord
        {
            OrgId = orgId, Id = Ids.New(), JobKind = JobKinds.NotificationDelivery, Status = dead > 0 ? "failed" : "succeeded", QueuedAt = now, StartedAt = now,
            FinishedAt = clock.UtcNow, Attempts = 1,
            FailureDetail = dead > 0 ? NotificationData.Trim($"{dead} of {claimed.Count} message(s) could not be delivered and are dead. Last error: {lastError}", 2000) : null,
        });
        await db.SaveChangesAsync(ct);
        return result;
    }
}

/// <summary>
/// The delivery_dead administrator alert (PLT-27 AC4): one in-app notice to the administrators naming the type, channel,
/// recipient, attempts and error, keyed to the dead outbox message (subject_record_id) and deduplicated per message and attempt.
/// Shared by the outbox (email) and the push job (K8-61 S2). The error text never carries a token or secret.
/// </summary>
internal static class DeadLetterAlert
{
    public static Task RaiseAsync(INotifier notifier, Guid outboxMessageId, int attempts, string typeName, string channel, string recipient, string error,
        CancellationToken ct) =>
        notifier.NotifyAdministratorsAsync(NotificationTypes.DeliveryDead, new Dictionary<string, string>
        {
            ["type"] = typeName, ["channel"] = channel, ["recipient"] = recipient, ["attempts"] = attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["error"] = NotificationData.Trim(error, 300),
        }, "outbox_message", outboxMessageId, $"dead:{outboxMessageId:N}:{attempts}", ct);
}
