using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 12 R1d (SAF-16, SAF-17, SAF-19 to SAF-22, SAF-34, SAF-35): the procedure library and its headers, the no-procedure list, retraining
/// tasks, the authorized-employee warning and its report, and the supervisor notice sweep of a newer approved revision.
/// </summary>
public static class SafetyR1dRegistration
{
    public static IServiceCollection AddWrenchwellSafetyR1d(this IServiceCollection services)
    {
        services.AddScoped<ProcedureHeaders>();
        services.AddScoped<IProcedureHeaders>(sp => sp.GetRequiredService<ProcedureHeaders>());
        services.AddScoped<ProcedureService>();
        services.AddScoped<NoProcedureService>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.INoProcedureCounts>(sp => sp.GetRequiredService<NoProcedureService>()); // Run 12 R6 (SAF-70, D12)
        services.AddScoped<ProcedureRetrainingService>();
        services.AddScoped<IProcedureRetraining>(sp => sp.GetRequiredService<ProcedureRetrainingService>());
        services.AddScoped<ProcedureQualificationCheck>();
        services.AddScoped<IProcedureQualificationCheck>(sp => sp.GetRequiredService<ProcedureQualificationCheck>());
        services.AddScoped<QualificationWarningReport>();
        services.AddScoped<ProcedureRevisionNotices>();
        services.AddScoped<ProcedureRevisionNoticeJob>();
        services.AddScoped<DocumentEffectiveRevisionJob>(); // Run 13b Gate 4 (CSE-5)
        return services;
    }
}

/// <summary>
/// Run 12 R1d ProcedureRevisionNoticeJob (SAF-20-AC2, F519) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the
/// system actor; the reminder log claim (item type procedure_pin) makes repeated runs and two workers tell each supervisor once per started
/// order and newer revision.
/// </summary>
public sealed class ProcedureRevisionNoticeJob(IUnitOfWork uow, ILogger<ProcedureRevisionNoticeJob> log)
{
    public const string Kind = "procedure_revision_notice";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProcedureRevisionNoticeJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ProcedureRevisionNotices>().SweepAsync(ct), ct);
}

/// <summary>
/// Run 13b Gate 4 DocumentEffectiveRevisionJob (CSE-5) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the system
/// actor; an approved procedure revision whose effective date has come at its site becomes current (DocumentService.SwitchDueRevisionsAsync).
/// Idempotent by the stored number: a switched document is not a candidate again; the document row lock makes two workers switch once.
/// </summary>
public sealed class DocumentEffectiveRevisionJob(IUnitOfWork uow, ILogger<DocumentEffectiveRevisionJob> log)
{
    public const string Kind = "document_effective_revision";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DocumentEffectiveRevisionJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<DocumentService>().SwitchDueRevisionsAsync(ct), ct);
}
