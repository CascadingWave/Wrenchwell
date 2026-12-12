using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wrenchwell.Modules.Refrigerant;
using Wrenchwell.Modules.Refrigerant.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 14 R1 (Pack C HVAC and refrigerant; spec R1 4.1): the refrigerant module. The pack it serves is named once here, as content data of the
/// pack (the pack code and the appliance class item code): the module's code never carries a pack literal (W6 analog).
/// </summary>
public static class RefrigerantRegistration
{
    public static IServiceCollection AddWrenchwellRefrigerant(this IServiceCollection services)
    {
        services.AddSingleton(new RefrigerantPackIdentity("hvac_refrigerant", "refrigerant_appliance"));
        services.AddScoped<RefrigerantAccess>();
        services.AddScoped<ApplianceReads>();
        services.AddScoped<RefrigerantTransactionService>();
        services.AddScoped<RefrigerantProvisionalService>();
        services.AddScoped<RefrigerantProvisionalDigest>();
        services.AddScoped<RefrigerantProvisionalDigestJobs>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IAppliancePacketSections, RefrigerantAppliancePacket>(); // Run 14 R6 (REF-66): the pack-own packet sections
        services.AddScoped<RefrigerantStamps>(); // Run 14 R6 (RC10, F1317): the adapter over the one certification stamper (Identity ICertificationStamper); the R1 stub is gone
        // Run 14 R2 (REF-11 to 16, 18 to 21): the leak-rate runner (first post observer), reversal and correction, documentation, cylinders, refresh
        services.AddScoped<LeakRateObserver>();
        services.AddScoped<IRefrigerantTransactionObserver>(sp => sp.GetRequiredService<LeakRateObserver>());
        services.AddScoped<RefrigerantReversalService>();
        services.AddScoped<TransactionCalculationReads>();
        services.AddScoped<ContractorDocumentationService>();
        services.AddScoped<CylinderService>();
        services.AddScoped<RefrigerantCalculationRefresher>();
        services.AddScoped<ContractorDocumentationReminders>();
        services.AddScoped<ContractorDocumentationReminderJobs>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, ApplianceRegisterRows>(); // REF-07: pack_refrigerant_appliances
        services.AddScoped<Wrenchwell.Modules.Retention.IPackRecordTypeRules, Wrenchwell.Modules.Retention.AttributeApplyRecordRules>(); // REF-06: layout applies_attributes (generic)
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, ProvisionalClockRows>(); // REF-03: pack_provisional_clocks
        // Run 14 R3 (REF-23 to 26, 29 to 35): the result read, the series and clocks reads, the restatement notices, candidates, catch-up, review subjects
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IExceedanceRecordLocator, Wrenchwell.Modules.Retention.ExceedanceRecordLocator>(); // Run 14 R4 (C4): the real reader of pack_record.source_ref
        services.AddScoped<LeakRateResultService>();
        services.AddScoped<ApplianceResultReads>();
        services.AddScoped<ApplianceClockReads>();
        services.AddScoped<ExceedanceCandidates>();
        services.AddScoped<RestatementNotices>();
        services.AddScoped<RestatementNoticeJob>();
        services.AddScoped<LeakRateCatchUpService>();
        services.AddScoped<RestatementReads>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IReviewEventSubjects, RefrigerantReviewSubjects>(); // F1351: the generic port, registered from the module
        // Run 14 R4 (REF-36 to REF-47): the exceedance record and its chain, the entry hook, the observers (after the leak-rate runner: warning, then creation),
        // the restatement and candidate sweeps, the extension requests, the reads and report sources; the keyed records and pack work orders (generic ports)
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IKeyedPackRecords, Wrenchwell.Modules.Retention.KeyedPackRecords>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IPackWorkOrders>(sp => sp.GetRequiredService<Wrenchwell.Modules.Work.WorkOrderService>());
        services.AddScoped<ExceedanceContent>();
        services.AddScoped<ExceedanceService>();
        services.AddScoped<ExceedanceOutcomeReads>();
        services.AddScoped<ExceedanceRestatements>();
        services.AddScoped<ExceedanceWarningObserver>();
        services.AddScoped<IRefrigerantTransactionObserver>(sp => sp.GetRequiredService<ExceedanceWarningObserver>());
        services.AddScoped<ExceedanceCreationObserver>();
        services.AddScoped<IRefrigerantTransactionObserver>(sp => sp.GetRequiredService<ExceedanceCreationObserver>());
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackEntryHook, ExceedanceEntryHook>();
        services.AddScoped<IFollowUpTestDateSource, ExceedanceFollowUpDates>();
        services.AddScoped<ExceedanceRestatementJob>();
        services.AddScoped<ExceedanceCandidateJob>();
        services.AddScoped<ExtensionRequestService>();
        services.AddScoped<ExceedanceReads>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, ExceedanceRegisterRows>(); // REF-41, REF-43: pack_refrigerant_exceedances
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, ExceedanceClockBoardRows>(); // REF-37: pack_clock_board
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, OriginalPeriodRows>(); // REF-47: pack_original_period_exceptions
        // Run 14 R5 (REF-48 to REF-58): the record hook of the R5 types (generic IPackRecordTypeHook), the entry hook of their kinds and of the exceedance's
        // plan trigger, the schedule read, the ALD alert resolve, the chronic-leaker batch and reads, the two report sources
        services.AddScoped<RefrigerantR5Support>();
        services.AddScoped<RefrigerantR5RecordHook>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackRecordTypeHook>(sp => sp.GetRequiredService<RefrigerantR5RecordHook>());
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackEntryHook, RefrigerantR5EntryHook>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackRecordLifecycle, RefrigerantR5SignedEvents>(); // the round's events after the lock
        services.AddScoped<InspectionScheduleReads>();
        services.AddScoped<AldAlertService>();
        services.AddScoped<ChronicLeakerBatchService>();
        services.AddScoped<ChronicLeakerReads>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, AldAdvisoryRows>(); // REF-50: pack_ald_advisory
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, ChronicLeakerRows>(); // REF-55: pack_chronic_leakers
        services.AddWrenchwellRefrigerantR7(); // Run 14 R7 (REF-67 to REF-69, REF-71)
        return services;
    }
}

/// <summary>
/// Run 14 R3 (REF-24; spec 4, T5): the restatement notice, every Worker cycle per organization as the system job, after the recompute (one
/// transaction per cycle; idempotent by the unique run pair).
/// </summary>
public sealed class RestatementNoticeJob(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<RestatementNoticeJob> log)
{
    public const string Kind = "refrigerant_restatement_notice";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RestatementNoticeJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<RestatementNotices>().SweepAsync(ct), ct);
}

/// <summary>Run 14 R4 (REF-36 cases a and c; spec 4.2; F1398): the restatement sweep per organization as the system job (one unit; never moves a clock).</summary>
public sealed class ExceedanceRestatementJob(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<ExceedanceRestatementJob> log)
{
    public const string Kind = "refrigerant_exceedance_restatement";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExceedanceRestatementJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ExceedanceRestatements>().SweepRestatementsAsync(ct), ct);
}

/// <summary>Run 14 R4 (REF-36 case b; spec 4.2; R3 H5): the candidate sweep per organization as the system job (one confirm task per candidate root).</summary>
public sealed class ExceedanceCandidateJob(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<ExceedanceCandidateJob> log)
{
    public const string Kind = "refrigerant_exceedance_candidate";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExceedanceCandidateJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ExceedanceRestatements>().SweepCandidatesAsync(ct), ct);
}

/// <summary>Run 14 R1 (REF-03): the daily provisional clock notice, every Worker cycle per organization as the system job (idempotent by the dedupe key).</summary>
public sealed class RefrigerantProvisionalDigestJobs(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<RefrigerantProvisionalDigestJobs> log)
{
    public const string Kind = "refrigerant_provisional_digest";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RefrigerantProvisionalDigestJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<RefrigerantProvisionalDigest>().SweepAsync(ct), ct);
}

/// <summary>Run 14 R2 (REF-11): the daily contractor documentation reminder, every Worker cycle per organization as the system job (once per transaction).</summary>
public sealed class ContractorDocumentationReminderJobs(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<ContractorDocumentationReminderJobs> log)
{
    public const string Kind = "refrigerant_contractor_documentation_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ContractorDocumentationReminderJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ContractorDocumentationReminders>().SweepAsync(ct), ct);
}
