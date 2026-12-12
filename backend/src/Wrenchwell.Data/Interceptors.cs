using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>
/// Fail-closed guard (PDM Decision 2, NC-8): any command on <see cref="AppDbContext"/> outside a tenant scope throws
/// TenantContextRequired before SQL is sent, except explicit pre-authentication registry reads.
/// </summary>
public sealed class TenantGuardInterceptor : DbCommandInterceptor
{
    private static void Guard(CommandEventData eventData)
    {
        if (eventData.Context is AppDbContext ctx && !ctx.InTenantScope && !ctx.AllowUnscoped && !IsScopeStatement(eventData.Command))
        {
            throw new TenantContextRequiredException();
        }
    }

    // BEGIN is not a command; set_config is issued by BeginTenantScopeAsync after ScopeOrgId is set.
    private static bool IsScopeStatement(DbCommand command) =>
        command.CommandText.StartsWith("SELECT set_config('app.org_id'", StringComparison.Ordinal);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Guard(eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Guard(eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Guard(eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Guard(eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Guard(eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Guard(eventData);
        return ValueTask.FromResult(result);
    }
}

/// <summary>Stamps created_by/updated_by and advances row_version on every save (PDM section 2).</summary>
public sealed class AuditColumnsInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null) return;
        var actorId = (context as AppDbContext)?.Actor?.ActorId ?? SystemActor.Id;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity is IAuditColumns a)
                {
                    if (a.CreatedBy == Guid.Empty) a.CreatedBy = actorId;
                    if (a.UpdatedBy == Guid.Empty) a.UpdatedBy = actorId;
                }

                if (entry.Entity is ITenantOwned t && t.OrgId == Guid.Empty && context is AppDbContext app && app.ScopeOrgId is { } org)
                {
                    t.OrgId = org;
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                if (entry.Entity is IAuditColumns a) a.UpdatedBy = actorId;
                if (entry.Entity is IVersioned v)
                {
                    var prop = entry.Property(nameof(IVersioned.RowVersion));
                    v.RowVersion = (int)prop.OriginalValue! + 1;
                }
            }
        }
    }
}
