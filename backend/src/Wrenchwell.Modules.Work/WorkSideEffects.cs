using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R4b: records that must stay although the request itself is refused - a blocked start (workorders.workorder.start_blocked)
/// and a failed signing attempt (workorders.signature.attempt_failed and the signature.failures notice). The request's own
/// transaction rolls back with the refusal (decision D14), so these are written in a separate unit of work of the same
/// organization and actor (the pipeline's denied-access record follows the same pattern), committed before the refusal is
/// answered. Nothing of the refused change itself is ever written here.
/// </summary>
public sealed class WorkSideEffects(IServiceScopeFactory scopes, IActorContext actor)
{
    public Task RunAsync(Func<IServiceProvider, Task> work, CancellationToken ct = default) => RunAsync(work, false, ct);

    /// <summary>
    /// Run 15 R1 (REC-13): a refusal row of an actor whose request source is not an audit source (a rule, a sync or an AI path under a person's
    /// id) is recorded with the job source; the payload names the refused source (the RecordsSideEffects rule).
    /// </summary>
    public Task RunAuditedAsync(Func<IServiceProvider, Task> work, CancellationToken ct = default) => RunAsync(work, true, ct);

    private async Task RunAsync(Func<IServiceProvider, Task> work, bool auditSource, CancellationToken ct)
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
        a.Source = auditSource ? Wrenchwell.Modules.Audit.Contracts.AuditSources.Of(actor.Source) : actor.Source; // R1+R2 review fix (item 7): the one allow-list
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
