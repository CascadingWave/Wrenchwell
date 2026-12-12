using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 9 R7 (PEN-52-AC5): a record that must stay although the request itself is refused (config.pack_switch.blocked): written in a separate
/// unit of work of the same organization and actor and committed before the refusal is answered (the Run 3 R4b WorkSideEffects pattern).
/// Nothing of the refused change itself is ever written here.
/// </summary>
public sealed class ConfigSideEffects(IServiceScopeFactory scopes, IActorContext actor)
{
    public async Task RunAsync(Func<IServiceProvider, Task> work, CancellationToken ct = default)
    {
        if (actor.OrgId is not { } org) return;
        await using var scope = scopes.CreateAsyncScope();
        var a = scope.ServiceProvider.GetRequiredService<ActorContext>();
        a.OrgId = org;
        a.ActorId = actor.ActorId;
        a.ActorKind = actor.ActorKind;
        a.ActorName = actor.ActorName;
        a.SessionId = actor.SessionId;
        a.RequestId = actor.RequestId;
        a.SourceAddress = actor.SourceAddress;
        a.Source = actor.Source;
        a.ClientOperationKey = actor.ClientOperationKey;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org, ct);
        try
        {
            await work(scope.ServiceProvider);
            await db.CommitTenantScopeAsync(ct);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}

/// <summary>
/// Run 9 R7 (PEN-52-AC7, spec 8.9): pack-owned creation reads the open switch rows of the pack for the organization and the site FOR SHARE, so
/// it waits while a switch-off holds them FOR UPDATE and then sees the outcome; the pack must be in force at the site (the site override wins,
/// no row is off), otherwise 409 pack_not_active. The core pack is always in force.
/// </summary>
public sealed class PackActivityGuard(AppDbContext db) : IPackActivityGuard
{
    private sealed class Row
    {
        public Guid? SiteId { get; set; }
        public string State { get; set; } = "";
    }

    public async Task EnsureActiveAsync(Guid packId, Guid siteId, CancellationToken ct = default)
    {
        var code = await db.Set<Wrenchwell.Data.Entities.Pack>().AsNoTracking().Where(p => p.Id == packId).Select(p => p.Code).SingleOrDefaultAsync(ct);
        if (code == PackSwitchService.CorePack) return;
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT site_id AS "SiteId", state AS "State" FROM app.pack_switch
            WHERE pack_id = {packId} AND effective_to IS NULL AND (site_id IS NULL OR site_id = {siteId}) FOR SHARE
            """).ToListAsync(ct);
        if (!PackSwitchService.Effective(rows.FirstOrDefault(r => r.SiteId == null)?.State, rows.FirstOrDefault(r => r.SiteId == siteId)?.State))
            throw new CodedException(409, PackSwitchCodes.PackNotActive, "This pack is switched off here, so nothing can be created under it.");
    }
}
