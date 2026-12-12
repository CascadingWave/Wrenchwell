using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// Push delivery (PLT-27-R8-AC4, K8-46, K8-61 (5)+S1+S2+S7): PREPARE-AND-CLAIM, SEND, RECORD.
/// 1. Interrupted rows: a push row still 'sending' past its lease (a worker stopped between claim and record) is marked DEAD
///    "outcome unknown after an interruption", logged failed|push and alerted to the administrators (the same delivery_dead
///    alert as a dead email) - it is NEVER sent again, because an Accepted push may already have gone (CR-7).
/// 2. Prepare and claim, ONE transaction: the setting in force, the sandbox flag and the retry rules are read once per batch;
///    for every due row ('pending' or 'retrying') the notice, its type, the recipient and the live registrations (tokens
///    decrypted) are read BEFORE the claim commits. Any failure or a stop there rolls the whole claim back, so the rows stay
///    due. Rows that cannot be sent (recipient deactivated, push off, no live registration) end dead with the reason; a
///    sandbox organization's rows end suppressed; the rest become 'sending'.
/// 3. Send outside any transaction, then record each answer in its own transaction (K8-56 mapping): Accepted -> sent;
///    InvalidToken -> registration invalidated, dead; RetryLater -> retrying (dead + alert when the retry rules are spent);
///    Rejected -> dead + alert. A stop before a row's provider call returns that row to 'pending' (never stranded); a failure
///    after the call leaves it 'sending' for step 1. No token or credential is ever logged.
/// W6-F (K8-109 B1, ruling K8-110): FAIL CLOSED - a setting in force for a provider with no sender wired here (IPushSenders) sends
/// nothing: each due row ends dead, logged failed with <see cref="NoSenderReason"/> (provider_not_configured), never "sent"; the
/// notice still goes by its other channels (their own outbox rows).
/// Runs for the organization of the caller's unit of work (the Worker's notification step, <c>NotificationJobs</c>).
/// </summary>
public sealed class PushDispatchJob(AppDbContext db, IServiceScopeFactory scopes, IPushProvider provider, IPushSenders senders, IClock clock, ILogger<PushDispatchJob> log)
{
    public const string NoSenderReason = "provider_not_configured: no sender is set up on this server for the organization's push provider, so nothing was sent.";

    public const string InterruptedReason = "Outcome unknown after an interruption: the push may already have been delivered, so it is not sent again.";

    private sealed record Target(Guid RegistrationId, string Provider, string Platform, string Token) { public override string ToString() => "Target { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

    private sealed record Plan(Guid MessageId, Guid OrgId, Guid NotificationId, string TypeName, string Address, IReadOnlyDictionary<string, string> Payload,
        IReadOnlyList<Target> Targets, int Attempts);

    private sealed record Batch(List<Plan> Plans, RetrySettings Retry);

    /// <summary>The delivery-log address of a push (the person, never the token).</summary>
    public static string Address(string fullName) => NotificationData.Trim($"{fullName} (push)", 320);

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await InOwnTransactionAsync(orgId, (sp, tx) => DeadLetterInterruptedAsync(sp, tx, ct), ct);
        var batch = await InOwnTransactionAsync(orgId, (sp, tx) => PrepareAndClaimAsync(sp, tx, orgId, ct), ct);
        var sent = 0;
        for (var i = 0; i < batch.Plans.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                // S1: a stop returns every claimed row whose provider call did not happen to 'pending' (never stranded 'sending')
                var unsent = batch.Plans.Skip(i).Select(p => p.MessageId).ToList();
                await InOwnTransactionAsync(orgId, (_, tx) => ReleaseAsync(tx, unsent), CancellationToken.None);
                ct.ThrowIfCancellationRequested();
            }

            var plan = batch.Plans[i];
            var results = await SendAsync(plan); // never throws; from here on the row is never returned to 'pending'
            try
            {
                if (await InOwnTransactionAsync(orgId, (sp, tx) => RecordAsync(sp, tx, plan, results, batch.Retry, CancellationToken.None), CancellationToken.None)) sent++;
            }
            catch (Exception ex)
            {
                // the row stays 'sending'; the next run dead-letters it as an unknown outcome (never re-sent)
                log.LogError("Push message {MessageId} of organization {OrgId} could not be recorded ({ErrorType})", plan.MessageId, orgId, ex.GetType().Name);
            }
        }

        if (batch.Plans.Count > 0) log.LogInformation("Push dispatch for organization {OrgId}: {Claimed} claimed, {Sent} sent", orgId, batch.Plans.Count, sent);
        return batch.Plans.Count;
    }

    /// <summary>Step 1 (K8-61 S2): 'sending' rows past their lease become dead with the delivery_dead alert; never re-sent.</summary>
    private async Task<int> DeadLetterInterruptedAsync(IServiceProvider sp, AppDbContext tx, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var orgId = tx.ScopeOrgId!.Value;
        var stale = await tx.Set<OutboxMessage>().FromSqlInterpolated($"""
            SELECT * FROM app.outbox_message
            WHERE org_id = {orgId} AND channel = 'push' AND status = 'sending' AND (locked_until IS NULL OR locked_until < {now})
            ORDER BY id
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (stale.Count == 0) return 0;
        var notifier = sp.GetRequiredService<INotifier>();
        foreach (var m in stale)
        {
            var n = await tx.Set<Notification>().AsNoTracking().SingleAsync(x => x.Id == m.NotificationId, ct);
            var typeName = await tx.Set<NotificationType>().AsNoTracking().Where(t => t.Id == n.NotificationTypeId).Select(t => t.Name).SingleAsync(ct);
            var name = await tx.Set<AppUser>().AsNoTracking().Where(u => u.Id == n.RecipientUserId).Select(u => u.FullName).SingleAsync(ct);
            m.Status = "dead";
            m.NextAttemptAt = null;
            m.LockedBy = null;
            m.LockedUntil = null;
            m.LastError = InterruptedReason;
            tx.Add(Notifier.Log(n, m.Id, Channels.Push, "failed", InterruptedReason, Address(name), now));
            await tx.SaveChangesAsync(ct);
            log.LogWarning("Push message {MessageId} of organization {OrgId} is dead: outcome unknown after an interruption", m.Id, orgId);
            await DeadLetterAlert.RaiseAsync(notifier, m.Id, m.Attempts, typeName, Channels.Push, Address(name), InterruptedReason, ct);
        }

        return stale.Count;
    }

    /// <summary>Step 2: every read the send needs happens here, before the claim commits (K8-61 (5)); per-batch reads once (S7).</summary>
    private async Task<Batch> PrepareAndClaimAsync(IServiceProvider sp, AppDbContext tx, Guid orgId, CancellationToken ct)
    {
        var rules = sp.GetRequiredService<RuleLookup>();
        var protection = sp.GetRequiredService<IDataProtectionProvider>();
        var now = clock.UtcNow;
        var batchSize = await rules.IntAsync(NotificationRuleSets.Defaults, "notifications.delivery_batch_size", ct);
        var lockSeconds = await rules.IntAsync(NotificationRuleSets.Defaults, "notifications.claim_lock_seconds", ct);
        var retry = await NotificationRuleSets.RetryAsync(rules, ct);
        var rows = await tx.Set<OutboxMessage>().FromSqlInterpolated($"""
            SELECT * FROM app.outbox_message
            WHERE org_id = {orgId}
              AND channel = 'push'
              AND status IN ('pending','retrying')
              AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
            ORDER BY next_attempt_at NULLS FIRST, id
            LIMIT {batchSize}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (rows.Count == 0) return new Batch([], retry);

        var setting = await PushState.InForceAsync(tx, ct);
        var sandbox = await OrgEnvironment.IsSandboxAsync(tx, ct);
        var worker = NotificationData.Trim($"{Environment.MachineName}:{Environment.ProcessId}", 100);
        var plans = new List<Plan>(rows.Count);
        foreach (var m in rows)
        {
            if (sandbox)
            {
                // K8-53: the organization became a sandbox after the push was queued; nothing is sent
                m.Status = Run6ReportingValues.OutboxSuppressed;
                m.NextAttemptAt = null;
                continue;
            }

            var n = await tx.Set<Notification>().AsNoTracking().SingleAsync(x => x.Id == m.NotificationId, ct);
            var type = await tx.Set<NotificationType>().AsNoTracking().Where(t => t.Id == n.NotificationTypeId).Select(t => new { t.Code, t.Name }).SingleAsync(ct);
            var user = await tx.Set<AppUser>().AsNoTracking().Where(u => u.Id == n.RecipientUserId).Select(u => new { u.FullName, u.Status }).SingleAsync(ct);
            var address = Address(user.FullName);
            var registrations = setting is { Enabled: true } ? await PushState.Live(tx, n.RecipientUserId, setting.Provider).ToListAsync(ct) : [];
            var targets = new List<Target>();
            foreach (var r in registrations)
            {
                try
                {
                    targets.Add(new Target(r.Id, r.Provider, r.Platform, PushProtection.UnprotectToken(protection, r.TokenEnc)));
                }
                catch (CryptographicException)
                {
                    r.InvalidAt = now; // unreadable with the current key ring: the registration is unusable
                }
            }

            // Run 6 lesson PH-4: the recipient is evaluated at send time
            var stop = user.Status == "deactivated" ? "The recipient is deactivated."
                : setting is not { Enabled: true } ? "Push is not enabled for this organization."
                : !senders.HasSender(setting.Provider) ? NoSenderReason
                : !PushTypes.Offered(type.Code) ? "Push is not offered for this notice type."
                : targets.Count == 0 ? "The recipient has no live push registration."
                : null;
            if (stop is not null)
            {
                m.Status = "dead";
                m.NextAttemptAt = null;
                m.LastError = NotificationData.Trim(stop, 1000);
                tx.Add(Notifier.Log(n, m.Id, Channels.Push, "failed", stop, address, now));
                continue;
            }

            m.Status = "sending";
            m.Attempts++;
            m.LockedBy = worker;
            m.LockedUntil = now.AddSeconds(lockSeconds);
            plans.Add(new Plan(m.Id, m.OrgId, n.Id, type.Name, address, PushPayload.Build(n.Id, type.Code, setting!.PayloadMode, m.PushNumber), targets, m.Attempts));
        }

        await tx.SaveChangesAsync(ct);
        return new Batch(plans, retry);
    }

    /// <summary>Step 3a: the provider calls, outside any transaction (no database read).</summary>
    private async Task<List<(Guid RegistrationId, PushSendResult Result)>> SendAsync(Plan plan)
    {
        var results = new List<(Guid, PushSendResult)>(plan.Targets.Count);
        foreach (var t in plan.Targets)
        {
            PushSendResult result;
            try
            {
                result = await provider.SendAsync(new PushMessage(plan.MessageId, t.Provider, t.Platform, t.Token, plan.Payload), CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogWarning("Push provider call failed for message {MessageId} of organization {OrgId} ({ErrorType})", plan.MessageId, plan.OrgId, ex.GetType().Name);
                result = new PushSendResult(PushOutcome.RetryLater, "The push provider could not be reached.");
            }

            results.Add((t.RegistrationId, result));
        }

        return results;
    }

    /// <summary>Step 3b: the answer recorded in its own transaction.</summary>
    private async Task<bool> RecordAsync(IServiceProvider sp, AppDbContext tx, Plan plan, List<(Guid RegistrationId, PushSendResult Result)> results, RetrySettings retry,
        CancellationToken ct)
    {
        var m = await tx.Set<OutboxMessage>().SingleOrDefaultAsync(x => x.Id == plan.MessageId && x.Status == "sending", ct);
        if (m is null) return false;
        var at = clock.UtcNow;
        var n = new Notification { OrgId = plan.OrgId, Id = plan.NotificationId }; // the log entry needs only the ids
        m.LockedBy = null;
        m.LockedUntil = null;
        var ids = results.Select(r => r.RegistrationId).ToList();
        var registrations = await tx.Set<PushRegistration>().Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var invalidated = new List<PushRegistration>();
        foreach (var (id, result) in results)
        {
            if (!registrations.TryGetValue(id, out var r)) continue;
            if (result.Outcome == PushOutcome.Accepted)
            {
                r.LastOkAt = at;
            }
            else if (result.Outcome == PushOutcome.InvalidToken && r.InvalidAt is null)
            {
                r.InvalidAt = at;
                invalidated.Add(r);
            }
        }

        string? alert = null;
        var outcomes = results.Select(r => r.Result).ToList();
        if (outcomes.Any(o => o.Outcome == PushOutcome.Accepted))
        {
            m.Status = "sent";
            m.NextAttemptAt = null;
            m.LastError = null;
            tx.Add(Notifier.Log(n, m.Id, Channels.Push, "sent", null, plan.Address, at));
        }
        else if (outcomes.FirstOrDefault(o => o.Outcome == PushOutcome.RetryLater) is { } later)
        {
            var reason = later.Reason ?? "The push provider asked to try again later.";
            m.LastError = NotificationData.Trim(reason, 1000);
            tx.Add(Notifier.Log(n, m.Id, Channels.Push, "failed", reason, plan.Address, at));
            var (isDead, delay) = RetryPolicy.AfterFailure(m.Attempts, retry);
            if (isDead)
            {
                m.Status = "dead";
                m.NextAttemptAt = null;
                alert = reason;
            }
            else
            {
                m.Status = "retrying";
                m.NextAttemptAt = at + delay;
            }
        }
        else
        {
            var reason = outcomes.Select(o => o.Reason).FirstOrDefault(r => r is not null) ?? "The push provider rejected the message.";
            m.Status = "dead";
            m.NextAttemptAt = null;
            m.LastError = NotificationData.Trim(reason, 1000);
            tx.Add(Notifier.Log(n, m.Id, Channels.Push, "failed", reason, plan.Address, at));
            if (outcomes.Any(o => o.Outcome == PushOutcome.Rejected)) alert = reason; // an invalid token is routine (app removed): no alert
        }

        await tx.SaveChangesAsync(ct);
        var audit = sp.GetRequiredService<IAuditWriter>();
        foreach (var r in invalidated)
        {
            await audit.WriteAsync(new AuditEntry(PushAudit.Unregistered, "push_registration", r.Id, new { invalid_at = (DateTimeOffset?)null },
                new { invalid_at = at, device_id = r.DeviceId, provider = r.Provider, cause = "provider_invalid_token" }), ct);
        }

        if (alert is not null)
        {
            log.LogWarning("Push message {MessageId} of organization {OrgId} is dead after {Attempts} attempts", m.Id, plan.OrgId, m.Attempts);
            await DeadLetterAlert.RaiseAsync(sp.GetRequiredService<INotifier>(), m.Id, m.Attempts, plan.TypeName, Channels.Push, plan.Address, alert, ct);
        }

        return m.Status == "sent";
    }

    /// <summary>S1: claimed rows whose provider call never happened go back to 'pending', due now, attempt not counted.</summary>
    private static async Task<int> ReleaseAsync(AppDbContext tx, List<Guid> ids)
    {
        var rows = await tx.Set<OutboxMessage>().Where(m => ids.Contains(m.Id) && m.Status == "sending").ToListAsync(CancellationToken.None);
        foreach (var m in rows)
        {
            m.Status = "pending";
            if (m.Attempts > 0) m.Attempts--;
            m.LockedBy = null;
            m.LockedUntil = null;
        }

        await tx.SaveChangesAsync(CancellationToken.None);
        return rows.Count;
    }

    /// <summary>
    /// One committed tenant transaction in a fresh scope (the unit-of-work shape of Wrenchwell.Hosting, which this module
    /// cannot reference): the claim must be durable BEFORE the provider is called, so it cannot share the caller's transaction.
    /// </summary>
    private async Task<T> InOwnTransactionAsync<T>(Guid orgId, Func<IServiceProvider, AppDbContext, Task<T>> work, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actor = sp.GetRequiredService<ActorContext>();
        actor.OrgId = orgId;
        actor.ActorName = $"{SystemActor.Name} (push_dispatch)";
        var tx = sp.GetRequiredService<AppDbContext>();
        await tx.BeginTenantScopeAsync(orgId, ct);
        try
        {
            var result = await work(sp, tx);
            await tx.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (tx.InTenantScope) await tx.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}
