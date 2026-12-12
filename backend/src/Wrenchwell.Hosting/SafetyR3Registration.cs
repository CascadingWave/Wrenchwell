using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 12 R3 (periodic inspection, SAF-25 to SAF-33): the inspection services and hooks. The type rules and the lifecycle hooks of the
/// lockout_inspection record and the marker run inside PackRecordService and the slot signing; the review event subjects inside the event
/// starter; the deviation retraining completion inside the review task completion (Identity); the early warning is a Worker job.
/// </summary>
public static class SafetyR3Registration
{
    public static IServiceCollection AddWrenchwellSafetyR3(this IServiceCollection services)
    {
        services.AddScoped<InspectionEligibilityService>();
        services.AddScoped<IEligibleInspectorsRead>(sp => sp.GetRequiredService<InspectionEligibilityService>()); // review fix cluster F (fixitems_r3b 3)
        services.AddScoped<InspectionRecordRules>();
        services.AddScoped<IPackRecordTypeRules>(sp => sp.GetRequiredService<InspectionRecordRules>());
        services.AddScoped<IPackRecordLifecycle>(sp => sp.GetRequiredService<InspectionRecordRules>());
        services.AddScoped<InspectionCertificationService>();
        services.AddScoped<IPackRecordLifecycle>(sp => sp.GetRequiredService<InspectionCertificationService>());
        services.AddScoped<IReviewEventSubjects, InspectionReviewTriggers>();
        services.AddScoped<IReviewTaskCompletedHook, Wrenchwell.Modules.Identity.DeviationRetrainingCompletion>();
        // Run 12 R4 (SAF-36-AC4): the pack review template rules (record_type filter, on_complete_qualification)
        services.AddScoped<Wrenchwell.Modules.Identity.PackReviewTemplateRules>();
        services.AddScoped<IReviewEventSubjects>(sp => sp.GetRequiredService<Wrenchwell.Modules.Identity.PackReviewTemplateRules>());
        services.AddScoped<IReviewTaskCompletedHook>(sp => sp.GetRequiredService<Wrenchwell.Modules.Identity.PackReviewTemplateRules>());
        services.AddScoped<DeviationService>();
        services.AddScoped<InspectionEarlyWarnings>();
        services.AddScoped<InspectionEarlyWarningJob>();
        return services;
    }
}

/// <summary>
/// Run 12 R3 InspectionEarlyWarningJob (SAF-25-AC2, SAF-27-AC4; spec 4; QA A15, A23) on the R3bJob pattern: every Worker cycle, per
/// organization, as the system job: the inspection clock reminders (due at a warn lead, overdue) and the no-eligible-inspector warning, each
/// once (the reminder_log claim).
/// </summary>
public sealed class InspectionEarlyWarningJob(IUnitOfWork uow, ILogger<InspectionEarlyWarningJob> log)
{
    public const string Kind = "inspection_early_warning";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InspectionEarlyWarningJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<InspectionEarlyWarnings.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<InspectionEarlyWarnings>().RunAsync(ct), ct);
}
