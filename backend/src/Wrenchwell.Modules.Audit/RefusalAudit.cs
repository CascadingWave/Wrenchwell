using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Audit;

/// <summary>
/// Run 9 R4 (<see cref="IRefusalAudit"/>): the refusal row of a protected change (a pack flag set by a machine, a blocked signing) in its own
/// tenant unit, as the caller's actor, so it survives the caller's rollback. The RecordsSideEffects pattern of Run 9 R3: a machine actor whose
/// source is not an audit source is recorded with the job source (the actor kind and the payload say who it was).
/// </summary>
public sealed class RefusalAudit(IServiceScopeFactory scopes, IActorContext actor) : IRefusalAudit
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        try
        {
            await WriteRequiredAsync(entry, ct);
        }
        catch (Exception e) when (e is PostgresException or DbUpdateException or InvalidOperationException)
        {
            // the refusal stands; a refused audit row is never half-written (its own transaction rolled back)
        }
    }

    /// <summary>
    /// Run 13 R5 (FLT-54-AC6): the same unit, and a failed insert propagates (the caller's call fails; nothing half-written). Run 14 R7 (FX14-7-AC3,
    /// K13): an actor with no organization context is NOT silent: there is no platform audit stream on disk to receive the row, so it throws
    /// <see cref="InvalidOperationException"/> (as documented) and the caller cannot proceed as if the refusal were recorded.
    /// <see cref="WriteAsync"/> (best effort) keeps swallowing it, as it does a failed insert.
    /// </summary>
    public async Task WriteRequiredAsync(AuditEntry entry, CancellationToken ct = default)
    {
        if (actor.OrgId is not { } org) throw new InvalidOperationException("A required refusal audit row needs an organization context; none is set for this actor.");
        await using var scope = scopes.CreateAsyncScope();
        var a = scope.ServiceProvider.GetRequiredService<ActorContext>();
        a.OrgId = org;
        a.ActorId = actor.ActorId;
        a.ActorKind = actor.ActorKind;
        a.ActorName = actor.ActorName;
        a.SessionId = actor.SessionId;
        a.RequestId = actor.RequestId;
        a.SourceAddress = actor.SourceAddress;
        a.Source = AuditSources.Of(actor.Source); // R1+R2 review fix (item 7): the one allow-list
        a.ClientOperationKey = actor.ClientOperationKey;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org, ct);
        try
        {
            await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(entry, ct);
            await db.CommitTenantScopeAsync(ct);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}
