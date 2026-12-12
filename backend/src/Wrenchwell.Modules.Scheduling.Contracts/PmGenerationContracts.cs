namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 4 R3 (PMS-10, 11, 12, 16, 22, 08; PLN-14, PLN-10; Addendum D3, D10, D11, D13, D19): generation, completion, skip, look-ahead, facts, reminders.

/// <summary>One sweep of one organization (PmGenerationJobs): counts, and whether the per-org advisory lock was taken (a second worker skips).</summary>
public sealed record PmSweepResult(bool LockTaken, int InstancesSeen, int Generated, int Missed, int Suppressed, int Consolidated, int Failed, int InstancesCreated,
    int InstancesSuspended, bool CapReached);

/// <summary>Generate now (scheduling.generate): the cycle in force for the instance; an existing cycle opens its order instead of a duplicate.</summary>
public sealed record GenerateNowResult(Guid CycleId, Guid? WorkOrderId, string? WorkOrderNumber, bool Existing, DateOnly DueLocalDate);

/// <summary>Skip one cycle (PMS-12 AC4/AC5): reason required; non-regulated with scheduling.edit applies at once; regulated with scheduling.suspend is a REQUEST that another person with scheduling.approve approves.</summary>
public sealed record SkipPmCycle(string? Reason);

public sealed record DecidePmSkip(bool? Approve, string? Reason);

/// <summary>A cycle fact row (pm_cycle, read-only; PLN-14, PMS-11; the Run 6 KPI source).</summary>
public sealed record PmCycleFact(
    Guid Id, Guid PmScheduleId, string PmNumber, string PmName, Guid InstanceId, Guid AssetId, string? AssetLabel, Guid SiteId, string SiteTzId, string CycleKey,
    string TriggerKind, DateOnly DueLocalDate, DateOnly? HardMaxLocalDate, DateTimeOffset? GeneratedAt, DateOnly? GeneratedLocalDate, Guid? WorkOrderId,
    string? WorkOrderNumber, DateOnly? CompletedLocalDate, string Outcome, bool Regulated, bool OnTime, int? LateDays, int? GraceDaysApplied, string? FindingLevel,
    int? KpiDefinitionVersion, bool PlannedFlag, bool BreakInFlag, string Source, string? SkipState,
    DateOnly? OriginalDueLocalDate = null, bool ExclusionMoved = false, bool FallsOnClosedDay = false, string? FindingNote = null, Guid? FollowUpWorkOrderId = null,
    Guid? SkipRequestedBy = null, string? SkipRequestedByName = null,
    Guid? ConsolidatedIntoCycleId = null, bool ParentWorkOrderOpen = false, int ReopenCount = 0, DateOnly? CorrectedCompletedLocalDate = null, string? CancelCause = null, // R4 (K47, K48, K50, K53)
    DateTimeOffset? HardMaxBreachedAt = null, // R4c (K76, M050): when the sweep first found the cycle open past its hard maximum (set once)
    bool FrozenScheduleFlag = false, int RescheduleCount = 0, string? LastRescheduleReason = null); // R6a (K106, spec 7.11): pm_cycle.frozen_flag; moves of the scheduled order and the newest move's reason (from schedule_change)

/// <summary>A versioned KPI definition (pm_kpi_definition; a change is a new version, never an edit; scheduling.administer).</summary>
public sealed record PmKpiDefinition(int Version, int GraceDaysRegulated, int GraceDaysNonRegulated, string CountCancelled, string CountSkipped, string CountSuspended,
    string CountConsolidated, DateOnly EffectiveFrom, string FormulaText, Guid? CreatedBy, DateTimeOffset CreatedAt);

public sealed record SavePmKpiDefinition(int? GraceDaysRegulated, int? GraceDaysNonRegulated, string? CountCancelled, string? CountSkipped, string? CountSuspended,
    string? CountConsolidated, DateOnly? EffectiveFrom, string? Reason);

/// <summary>One upcoming cycle in the look-ahead (computed on the fly, never stored; PMS-10, PMS-17).</summary>
public sealed record PmLookaheadItem(Guid PmScheduleId, string PmNumber, string PmName, Guid InstanceId, Guid AssetId, string? AssetLabel, Guid SiteId, string SiteTzId,
    DateOnly Due, DateOnly? LatestAllowed, string TriggerKind, bool Regulated, bool Forecast, bool AlreadyGenerated);

/// <summary>G4-A9: the job kind of the PM generation worker (its system actor name is "Wrenchwell system (pm_generation)"; the PM loop guard matches it).</summary>
public static class PmJobKinds
{
    public const string Generation = "pm_generation";
}

/// <summary>
/// The worker heartbeat as the PM list banner reads it (stale = older than heartbeat_stale_minutes). G4-A6: the sites of the organization whose
/// time zone the server date class cannot resolve (their PM, reminder and inspection items are skipped and logged until the zone is fixed).
/// </summary>
public sealed record PmWorkerStatus(DateTimeOffset? LastSweepAt, bool Stale, int StaleAfterMinutes, IReadOnlyList<Guid>? UnresolvableZoneSiteIds = null);

public interface IPmGenerator
{
    /// <summary>One organization's sweep (the caller set the tenant scope and the system actor). <paramref name="force"/> ignores the sweep interval (Worker start).</summary>
    Task<PmSweepResult> SweepAsync(bool force, CancellationToken ct = default);

    Task<GenerateNowResult> GenerateNowAsync(Guid instanceId, CancellationToken ct = default);

    Task<PmScheduleView> SkipAsync(Guid instanceId, SkipPmCycle request, CancellationToken ct = default);

    Task<PmScheduleView> DecideSkipAsync(Guid instanceId, DecidePmSkip request, CancellationToken ct = default);

    Task<IReadOnlyList<PmLookaheadItem>> LookaheadAsync(int days, CancellationToken ct = default);

    Task<IReadOnlyList<PmCycleFact>> FactsAsync(Guid? pmScheduleId, DateOnly? from, DateOnly? to, string? outcome, CancellationToken ct = default);

    Task<IReadOnlyList<PmKpiDefinition>> KpiDefinitionsAsync(CancellationToken ct = default);

    Task<PmKpiDefinition> SaveKpiDefinitionAsync(SavePmKpiDefinition request, CancellationToken ct = default);

    Task<PmWorkerStatus> WorkerStatusAsync(CancellationToken ct = default);
}

/// <summary>
/// The one reminder and digest service (PMS-22, PLN-10, CO-4; Addendum D13): thresholds of PM due dates, regulated overdue escalation and
/// deadline-clock warnings, claimed in reminder_log by the dedupe key (item, threshold, due date, recipient) BEFORE sending (claim-send-record),
/// grouped into one digest per recipient per site-local day (overdue regulated items immediately), in-app and email through INotifier,
/// audited scheduling.reminder.sent per digest with the item count; recipient addresses never logged.
/// </summary>
public interface IReminderService
{
    Task<ReminderRunResult> RunAsync(CancellationToken ct = default);
}

public sealed record ReminderRunResult(int Claimed, int Digests, int Immediate, int SkippedDuplicates);

/// <summary>
/// The counting values of a PM KPI definition (pm_kpi_definition count_* columns) and the version-1 DEFAULTS that PmKpi.EnsureAsync creates and
/// IPmKpiText displays before a version exists. Run 6 K307: one shared source, so pm.compliance counts exactly as the definition it displays.
/// </summary>
public static class PmKpiCountRules
{
    public const string Excluded = "excluded";
    public const string NotCompleted = "not_completed";
    public const string CompletedIfSurvivorOnTime = "completed_if_survivor_on_time";

    public const string DefaultCancelled = NotCompleted;
    public const string DefaultSkipped = Excluded;
    public const string DefaultSuspended = Excluded;
    public const string DefaultConsolidated = CompletedIfSurvivorOnTime;
}

/// <summary>Run 6 R1 (C-12, CS 8): the saved text of a PM KPI definition version, for the reporting library's pm.compliance row.</summary>
public sealed record PmKpiText(int Version, DateOnly EffectiveFrom, string FormulaText);

/// <summary>
/// Run 6 R1 (RPT-08 item 4, C-12): a read-only view of the organization's PM KPI definitions (pm_kpi_definition) for the reporting module,
/// which may not reference Scheduling itself (ModuleReferenceTests). No Scheduling behaviour changes: the text is the saved FormulaText.
/// </summary>
public interface IPmKpiText
{
    /// <summary>The version in force on <paramref name="date"/> (the highest version effective on or before it; version 1 otherwise).</summary>
    Task<PmKpiText> InForceAsync(DateOnly date, CancellationToken ct = default);

    /// <summary>One version by number, or null when the organization has no such version.</summary>
    Task<PmKpiText?> VersionAsync(int version, CancellationToken ct = default);
}
