using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R5c registrations: the asset record's documents (AST-19), warranties and the expiry alert (AST-21), parts
/// list (AST-20), cost of ownership (AST-23) and class fields (AST-09 S2), with their timeline sources (AST-25).
/// </summary>
public static class AssetRecordsRegistration
{
    public static IServiceCollection AddWrenchwellAssetRecords(this IServiceCollection services)
    {
        services.AddScoped<AssetRecordGuard>();
        services.AddScoped<ClassFieldValues>();
        services.AddScoped<ClassFieldService>();
        services.AddScoped<DocumentService>();
        services.AddScoped<RestrictedDocuments>(); // Run 15 R3 (REC-46)
        services.AddScoped<IRestrictedDocumentTypes>(sp => sp.GetRequiredService<RestrictedDocuments>()); // Run 15 G4 (CR1-2): the same scoped answer for the mobile path
        services.AddScoped<IDocumentRevisionVisibility, DocumentRevisionVisibility>(); // Run 16 R5 (FX16-44)
        services.AddScoped<WarrantyService>();
        services.AddScoped<WarrantyAlerts>();
        services.AddScoped<BomService>();
        services.AddScoped<CostOfOwnershipService>();
        services.AddScoped<WarrantyAlertJobs>();
        services.AddScoped<ITimelineSource, DocumentTimelineSource>();
        services.AddScoped<ITimelineSource, WarrantyTimelineSource>();
        return services;
    }
}

/// <summary>
/// The Worker's warranty expiry alert per organization (fn-ast-warranty-alert), following the R3 nightly pattern: at
/// most once per business day (or now when forced), recorded as a background job so the job monitor shows it and a
/// failure raises the job-failure alert. One call from <see cref="OrganizationJobs.RunCycleAsync"/>.
/// </summary>
public sealed class WarrantyAlertJobs(IUnitOfWork uow, IClock clock, ILogger<WarrantyAlertJobs> log)
{
    public const string Kind = "warranty_expiry_alerts";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WarrantyAlertJobs>().RunIfDueAsync(org, force: false, ct);
    }

    /// <summary>Returns the job record id when the alert ran, or null when it already ran this business day.</summary>
    public async Task<Guid?> RunIfDueAsync(Guid org, bool force, CancellationToken ct)
    {
        var jobId = await uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
            var last = await db.Set<BackgroundJobRecord>().Where(j => j.JobKind == Kind).OrderByDescending(j => j.QueuedAt).FirstOrDefaultAsync(ct);
            if (!force && last is not null && await BusinessDate.DateOfAsync(db, last.QueuedAt, ct) == today) return (Guid?)null;
            var now = clock.UtcNow;
            var job = new BackgroundJobRecord { OrgId = org, Id = Ids.New(), JobKind = Kind, Status = "running", QueuedAt = now, StartedAt = now, Attempts = 1 };
            db.Add(job);
            await db.SaveChangesAsync(ct);
            return job.Id;
        }, ct);
        if (jobId is null) return null;
        string status = "succeeded";
        string? detail = null;
        try
        {
            await uow.RunAsync(org, sp =>
            {
                var actor = sp.GetRequiredService<ActorContext>();
                actor.ActorId = SystemActor.Id;
                actor.ActorKind = ActorKind.SystemJob;
                actor.ActorName = $"{SystemActor.Name} ({Kind})";
                actor.Source = "job";
                return ActivatorUtilities.CreateInstance<WarrantyAlerts>(sp, clock).RunAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Warranty expiry alert failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19): the type, never the exception text
            status = "failed";
            detail = ex.GetType().Name; // Run 17 final review (FR-3): the stored job-run detail carries the type only, as the log does (S17-19)
        }

        await uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.Id == jobId, ct);
            job.Status = status;
            job.FinishedAt = clock.UtcNow;
            job.FailureDetail = detail;
            await db.SaveChangesAsync(ct);
            return 0;
        }, ct);
        return jobId;
    }
}
