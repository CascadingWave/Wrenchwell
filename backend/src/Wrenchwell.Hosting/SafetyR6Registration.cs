using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 12 R6 part A (PPE SAF-07 and SAF-62, SDS SAF-64, retention SAF-68): the pack record interval follow-ups (a lifecycle hook told at the
/// lock), their lead reminders (a source of ReminderJobs), the completion gate of a pack review template (complete_requires) and the safety
/// data sheet access service. Every rule is pack data; nothing here names a record type, template or rule key.
/// </summary>
public static class SafetyR6Registration
{
    public static IServiceCollection AddWrenchwellSafetyR6(this IServiceCollection services)
    {
        services.AddScoped<PackFollowUpService>();
        services.AddScoped<IPackRecordLifecycle>(sp => sp.GetRequiredService<PackFollowUpService>());
        services.AddScoped<PackFollowUpReminders>();
        services.AddScoped<PackPmDueNotices>(); // Run 13 R5 (FLT-59-AC7): the due notice of a pack PM (pm_definitions due_notice)
        services.AddScoped<IReviewTaskCompletedHook, PackReviewCompletionRules>();
        services.AddScoped<SdsService>();
        services.AddScoped<PackRecordPrivacy>(); // Run 12 R6 part B (SAF-11, SAF-65): detail_only, list values, read audit, created and assigned notices
        services.AddScoped<PackWhenFollowUps>(); // Run 12 R6 part B (SAF-66 AC3, D9): the layout follow-ups with "when" at create, link add and status change
        services.AddScoped<IIncidentIntake, IncidentIntake>(); // Run 12 R6 part B (SAF-67, D10): the request conversion's incident create (Work calls it through Retention.Contracts)
        return services;
    }
}
