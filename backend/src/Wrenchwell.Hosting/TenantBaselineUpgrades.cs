using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Release upgrade of existing organizations' baselines (Run 2 fork F16, M028 custody). Provisioning skips a baseline role
/// that already exists, so an organization provisioned before a new permission area (custody) or a new configuration
/// baseline list (Custody condition) would never receive them. The Worker runs this once at start, before its first job
/// cycle: one unit of work per organization (ww_app, the organization's scope, the system actor), every organization that
/// is active or suspended (provisioning organizations get the current baseline from provisioning itself; offboarding and
/// offboarded ones are left alone). Each organization is independent: a failure is logged and the others continue.
/// Idempotent (<see cref="ITenantProvisioning.EnsureBaselineUpgradesAsync"/>), so a restart changes nothing.
/// </summary>
public static class TenantBaselineUpgrades
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TenantBaselineUpgrades));
        List<Guid> orgs;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var _ = db.UnscopedRegistryRead();
            orgs = await db.Set<Organization>().Where(o => o.Status == "active" || o.Status == "suspended").OrderBy(o => o.Id).Select(o => o.Id).ToListAsync(ct);
        }

        var uow = services.GetRequiredService<IUnitOfWork>();
        var total = 0;
        foreach (var org in orgs)
        {
            try
            {
                var added = await uow.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(ct), ct);
                if (added > 0) log.LogInformation("Baseline upgrade added {Grants} role grant(s) for organization {OrgId}", added, org);
                total += added;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Baseline upgrade failed for organization {OrgId}", org);
            }
        }

        return total;
    }
}
