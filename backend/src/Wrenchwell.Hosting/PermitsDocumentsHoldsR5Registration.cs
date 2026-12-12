using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R5 (PEN-34 to PEN-38, PEN-31-AC8/AC9; D15 to D17): the permit engine and its signature port (the R3 record signature path), document
/// pins on work orders, the controlled register, holds, and the two reminder sweeps (PermitReminderJobs, ControlledDocumentReminderJobs).
/// </summary>
public static class PermitsDocumentsHoldsR5Registration
{
    public static IServiceCollection AddWrenchwellPermitsDocumentsHoldsR5(this IServiceCollection services)
    {
        services.AddScoped<IPermitSignaturePort, PermitSignaturePort>();
        services.AddScoped<PermitService>();
        services.AddScoped<PermitReminders>();
        services.AddScoped<WorkOrderDocumentPins>();
        services.AddScoped<ControlledDocumentService>();
        services.AddScoped<ControlledDocumentReminders>();
        services.AddScoped<HoldService>();
        services.AddScoped<PermitReminderJobs>();
        // Run 12 R2c (SAF-49, SAF-53): the permit board and review list, the program review sweep and its job
        services.AddScoped<PermitBoardService>();
        services.AddScoped<PermitProgramReviews>();
        services.AddScoped<PermitProgramReviewJobs>();
        services.AddScoped<ControlledDocumentReminderJobs>();
        return services;
    }
}

/// <summary>
/// Run 9 R5 PermitReminderJobs (PEN-34-AC4, T4) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the system
/// actor; the reminder log claim makes repeated runs and two workers send each lead time once.
/// </summary>
public sealed class PermitReminderJobs(IUnitOfWork uow, ILogger<PermitReminderJobs> log)
{
    public const string Kind = "work_order_permit_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PermitReminderJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<PermitReminders>().SweepAsync(ct), ct);
}

/// <summary>
/// Run 9 R5 ControlledDocumentReminderJobs (PEN-36-AC2, K536, T4) on the R3bJob pattern: every Worker cycle, per organization, as the system
/// actor; one claim per register row, lead day and owner.
/// </summary>
public sealed class ControlledDocumentReminderJobs(IUnitOfWork uow, ILogger<ControlledDocumentReminderJobs> log)
{
    public const string Kind = "controlled_document_review_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ControlledDocumentReminderJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ControlledDocumentReminders>().SweepAsync(ct), ct);
}

/// <summary>
/// Run 12 R2c PermitProgramReviewJobs (SAF-49 AC4, S18) on the R3bJob pattern: every Worker cycle, per organization, as the system actor; the
/// reminder log claim per permit makes repeated runs and two workers send one notice per site per day.
/// </summary>
public sealed class PermitProgramReviewJobs(IUnitOfWork uow, ILogger<PermitProgramReviewJobs> log)
{
    public const string Kind = "permit_program_review_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PermitProgramReviewJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<PermitProgramReviews>().SweepAsync(ct), ct);
}
