using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 8 MR8-07 (D35): purges mobile refresh tokens whose expiry or revocation is older than the retention window
/// (default 400 days, rule mobile.sync/token_retention_days) through the SECURITY DEFINER function
/// app.purge_mobile_refresh_tokens — ww_app holds no DELETE on the table, so this is the only path a row leaves by.
/// Every cycle, idempotent (the SamlReplayPurgeJobs pattern). Devices, quarantine items, conflicts and marks are
/// retained and have no purge (D35).
/// </summary>
public sealed class MobileTokenPurgeJob(IUnitOfWork uow, ILogger<MobileTokenPurgeJob> log)
{
    private const int MinRetentionDays = 30, MaxRetentionDays = 3650; // clamp bounds; the value itself is rule data

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MobileTokenPurgeJob>().RunForOrganizationAsync(org, ct);
    }

    public async Task<int> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                var rules = sp.GetRequiredService<RuleLookup>();
                var days = (await rules.TryGetAsync(RuleSets.MobileSync, "token_retention_days", null, ct))?.Number is { } n
                    ? (int)Math.Clamp(n, MinRetentionDays, MaxRetentionDays)
                    : 400;
                var db = sp.GetRequiredService<AppDbContext>();
                var purged = await db.Database.SqlQuery<int>($"SELECT app.purge_mobile_refresh_tokens({days}) AS \"Value\"").SingleAsync(ct);
                if (purged > 0) log.LogInformation("Purged {Count} mobile refresh tokens past {Days} days for organization {OrgId}", purged, days, org);
                return purged;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Mobile token purge failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return 0;
        }
    }
}

/// <summary>
/// Run 8 R8-47 (D35, MR8-20): purges push registrations invalidated longer ago than the retention window (default 90 days,
/// rule mobile.sync/push_registration_retention_days) through the SECURITY DEFINER function app.purge_push_registrations
/// (M203) in the organization's own tenant transaction; ww_app holds no DELETE on the table and a live registration is never
/// purgeable. Provider settings are retained (no purge). Every notification cycle, idempotent.
/// </summary>
public sealed class PushRegistrationPurgeJob(IUnitOfWork uow, ILogger<PushRegistrationPurgeJob> log)
{
    private const int MinRetentionDays = 1, MaxRetentionDays = 3650; // clamp bounds; the value itself is rule data

    public async Task<int> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                var rules = sp.GetRequiredService<RuleLookup>();
                var days = (await rules.TryGetAsync(RuleSets.MobileSync, "push_registration_retention_days", null, ct))?.Number is { } n
                    ? (int)Math.Clamp(n, MinRetentionDays, MaxRetentionDays)
                    : 90;
                var db = sp.GetRequiredService<AppDbContext>();
                var purged = await db.Database.SqlQuery<int>($"SELECT app.purge_push_registrations({days}) AS \"Value\"").SingleAsync(ct);
                if (purged > 0) log.LogInformation("Purged {Count} push registrations invalidated more than {Days} days ago for organization {OrgId}", purged, days, org);
                return purged;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Push registration purge failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return 0;
        }
    }
}

/// <summary>
/// Run 8 K8-75 (D35, MR8-12): applies the sync retention that was rule data with no caller. Purges, in the organization's
/// own tenant transaction, finished sync runs started longer ago than mobile.sync/sync_run_retention_days (default 400)
/// through app.purge_mobile_sync_runs, and the sync state of devices revoked or wiped longer ago than
/// mobile.sync/sync_state_retirement_days (default 30) through app.purge_mobile_sync_state. Both SECURITY DEFINER purges
/// filter the calling organization in their body and under the M206 owner policies (K8-74). An unfinished run and the state
/// of an active device are never purgeable. Every cycle, idempotent; a failure is logged and the next cycle retries.
/// </summary>
public sealed class MobileSyncPurgeJob(IUnitOfWork uow, ILogger<MobileSyncPurgeJob> log)
{
    // clamp bounds; the values are rule data. K8-82 b5 (all three jobs): the decimal rule value is clamped BEFORE the int cast, so a
    // value outside the int range (numeric(24,8) allows it) no longer throws OverflowException and stops the purge
    private const int MinRunRetentionDays = 30, MinStateRetirementDays = 1, MaxDays = 3650;

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MobileSyncPurgeJob>().RunForOrganizationAsync(org, ct);
    }

    public async Task<int> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                var rules = sp.GetRequiredService<RuleLookup>();
                var runDays = (await rules.TryGetAsync(RuleSets.MobileSync, "sync_run_retention_days", null, ct))?.Number is { } r
                    ? (int)Math.Clamp(r, MinRunRetentionDays, MaxDays)
                    : 400;
                var stateDays = (await rules.TryGetAsync(RuleSets.MobileSync, "sync_state_retirement_days", null, ct))?.Number is { } d
                    ? (int)Math.Clamp(d, MinStateRetirementDays, MaxDays)
                    : 30;
                var db = sp.GetRequiredService<AppDbContext>();
                var runs = await db.Database.SqlQuery<int>($"SELECT app.purge_mobile_sync_runs({runDays}) AS \"Value\"").SingleAsync(ct);
                var states = await db.Database.SqlQuery<int>($"SELECT app.purge_mobile_sync_state({stateDays}) AS \"Value\"").SingleAsync(ct);
                if (runs + states > 0)
                {
                    log.LogInformation("Purged {Runs} sync runs past {RunDays} days and {States} retired-device sync states past {StateDays} days for organization {OrgId}",
                        runs, runDays, states, stateDays, org);
                }

                return runs + states;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Mobile sync purge failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return 0;
        }
    }
}
