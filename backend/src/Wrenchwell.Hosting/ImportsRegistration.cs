using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Catalog;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Locations;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R5a registrations: the CSV import framework (Wrenchwell.Modules.Imports) and the AST-08 templates, each in the
/// module that owns its records. Later modules add a template by registering another IImportTemplate (for example meter
/// readings); the framework finds every registered template.
/// </summary>
public static class ImportsRegistration
{
    public static IServiceCollection AddWrenchwellImports(this IServiceCollection services)
    {
        services.AddScoped<ImportKeyMap>();
        services.AddScoped<IImportKeyMap>(sp => sp.GetRequiredService<ImportKeyMap>());
        services.AddScoped<ImportService>();
        services.AddScoped<OnboardingService>(); // Run 6 R4a (PLT-54, A10): the one-row onboarding sequence over the import wizard
        services.AddScoped<FirstStepsService>(); // Run 7 R3 ONB-R7-4: the first-steps facts (a read model, nothing stored)
        services.AddScoped<ImportDraftExpiryJobs>();
        services.AddScoped<IImportTemplate, AssetClassImportTemplate>();
        services.AddScoped<IImportTemplate, LocationImportTemplate>();
        services.AddScoped<IImportTemplate, AssetImportTemplate>();
        services.AddScoped<IImportTemplate, AssetHierarchyImportTemplate>();
        services.AddScoped<IImportTemplate, Wrenchwell.Modules.Identity.UserImportTemplate>(); // Run 7 ONB-R7-1: users import (pending invitations only)
        services.AddScoped<ITimelineSource, ImportTimelineSource>();
        return services;
    }
}

/// <summary>
/// The draft lifetime (UI Standard v2 rule 10.4, UX1 contract A): the Worker's daily job that discards every unfinished
/// import (status validated or dry_run_done) older than the organization's import_draft_days (1 to 365, default 30, set on
/// the organization settings page). Discarded by the system actor and audited import.discarded with the reason "Draft
/// lifetime passed". Follows the WarrantyAlertJobs pattern: at most once per business day (or now when forced), recorded
/// as a background job so the job monitor shows it and a failure raises the job-failure alert.
/// </summary>
public sealed class ImportDraftExpiryJobs(IUnitOfWork uow, IClock clock, ILogger<ImportDraftExpiryJobs> log)
{
    public const string Kind = "imports.discard_expired";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ImportDraftExpiryJobs>().RunIfDueAsync(org, force: false, ct);
    }

    /// <summary>Returns the job record id when the job ran, or null when it already ran this business day.</summary>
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
                return sp.GetRequiredService<ImportService>().DiscardExpiredAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Import draft expiry failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // G4 CSE-R5-48 (sibling): error type only
            status = "failed";
            detail = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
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
