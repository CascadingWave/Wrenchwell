using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>Run 2 Round E registrations: custody of portable assets and tools (AST-30, INV-29; decision D12).</summary>
public static class CustodyRegistration
{
    public static IServiceCollection AddWrenchwellCustody(this IServiceCollection services)
    {
        services.AddScoped<CustodyService>();
        services.AddScoped<CustodyOverdue>();
        services.AddScoped<CustodyOverdueJobs>();
        services.AddScoped<ITimelineSource, CustodyTimelineSource>();
        return services;
    }
}

/// <summary>
/// fn-ast-custody-overdue on the OrganizationJobs pattern (spec section 7): every Worker cycle, per organization, in its
/// tenant scope as the system actor, with the injected clock. Idempotency lives in the record's bookkeeping columns, so
/// it runs each cycle (not once per business day like the warranty alert); a failure is logged with the organization id.
/// </summary>
public sealed class CustodyOverdueJobs(IUnitOfWork uow, IClock clock, ILogger<CustodyOverdueJobs> log)
{
    public const string Kind = "custody_overdue";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CustodyOverdueJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<CustodyOverdue.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, sp =>
            {
                var actor = sp.GetRequiredService<ActorContext>();
                actor.ActorId = SystemActor.Id;
                actor.ActorKind = ActorKind.SystemJob;
                actor.ActorName = $"{SystemActor.Name} ({Kind})";
                actor.Source = "job";
                return ActivatorUtilities.CreateInstance<CustodyOverdue>(sp, clock).RunAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Custody overdue job failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19)
            return null;
        }
    }
}
