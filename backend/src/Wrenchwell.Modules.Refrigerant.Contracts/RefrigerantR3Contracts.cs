namespace Wrenchwell.Modules.Refrigerant.Contracts;

/// <summary>
/// Run 14 R3 (Functional Spec Refrigerant R3 section 6; F1345 earliest precedent): the two new audit events of the round. The deferred and
/// caught-up results reuse R2's refrigerant.rate.not_run and refrigerant.rate.refreshed (<see cref="RefrigerantR2Events"/>).
/// </summary>
public static class RefrigerantR3Events
{
    /// <summary>A recompute restated an appliance's result with a state change (appliance, old and new state and rate, trigger, pair ids).</summary>
    public const string StatusRestated = "refrigerant.status.restated";

    /// <summary>A run produced by a recompute or a catch-up exceeds and no exceedance record exists: a candidate only, nothing is created (RR11, H5).</summary>
    public const string CandidateFound = "refrigerant.exceedance.candidate_found";

    public static readonly string[] All = [StatusRestated, CandidateFound];
}

/// <summary>Run 14 R3 (spec 2.1): the notification types of the round (pack content; the codes are data the module names).</summary>
public static class RefrigerantR3Notices
{
    public const string StatusRestated = "ref_status_restated";
    public const string ExceedanceCandidate = "ref_exceedance_candidate";
}

/// <summary>Run 14 R3 (spec 3.1; F1324 R2 vocabulary; F1326): the result states and the derived reasons.</summary>
public static class LeakRateStates
{
    public const string Exceeds = "exceeds";
    public const string DoesNotExceed = "does_not_exceed";
    public const string Unknown = "unknown";
    public const string NeedsReview = "needs_review";
    public const string NotRequired = "not_required";
    public const string ProvisionalExceeds = "provisional_exceeds";
    public const string NotRun = "not_run";
}

/// <summary>Run 14 R3 (RR9, REF-25): the shadow section of a result read (gray, "not the record").</summary>
public sealed record ShadowResultView(string? Calculation, bool Available, string? State, string? StateReason, string? RatePercent, string? RatePercentExact, Guid? RunId,
    string Label, string? Reason);

/// <summary>Run 14 R3 (spec 3.2): one supersession of the transaction's run chain (old and new state, who and why).</summary>
public sealed record RestatedItemView(Guid OldRunId, Guid NewRunId, string OldState, string NewState, string? OldRatePercent, string? NewRatePercent, string ActorKind,
    string? Reason, DateTimeOffset RecordedAt);

/// <summary>Run 14 R3 (RC6, F1326): the presumed-rule-set result of an undetermined appliance that is likely covered (never the record, no event).</summary>
public sealed record ProvisionalResultView(string State, string PresumedRuleSet, string? RatePercent, string? RatePercentExact, string Label);

/// <summary>
/// Run 14 R3 (spec 3.1, 4, 9 H2; F1346 the one result read GET /refrigerant/transactions/{id}/calculation): the official result interpreted, the
/// R2 fields kept (calculation, state, stateReason, results, inputs, parameterSetCode, parameterSetVersion, runId, chain). A transaction with no
/// run answers its derived state with a null runId. Display and exact rates are text; a missing number is null, never zero.
/// </summary>
public sealed record LeakRateResultView(
    Guid TransactionId, Guid ApplianceId, Guid SiteId, string? Calculation, string State, string? StateReason, string? RatePercent, string? RatePercentExact,
    string? ThresholdExact, string? RuleSet, string? Category, string? ParameterSetCode, int? ParameterSetVersion, Guid? RunId, Guid? RootRunId, bool IsCurrent,
    DateTimeOffset OccurredAt, DateOnly? SiteLocalDate, string SiteTzId, IReadOnlyDictionary<string, string> Steps, IReadOnlyDictionary<string, string> Results,
    IReadOnlyDictionary<string, string> Inputs, IReadOnlyList<CalculationChainItem> Chain, IReadOnlyList<RestatedItemView> Restated, ShadowResultView? Shadow,
    ProvisionalResultView? Provisional, string StateLabel);

/// <summary>Run 14 R3 (spec 5, T4): one run of an appliance's official series, "as calculated" and "restated" side by side.</summary>
public sealed record ApplianceResultItem(Guid TransactionId, Guid RunId, DateOnly OccurredOn, DateTimeOffset OccurredAt, string Calculation, string State, string? StateReason,
    string? RatePercent, string? RatePercentExact, bool Superseded, Guid? SupersededByRunId, Guid? SupersedesRunId, string ActorKind, string? Reason, DateTimeOffset RecordedAt,
    string CalculatedByActorKind);

/// <summary>Run 14 R3 (spec 5, 8 screen 3, T8): one clock of the appliance (its exceedance records' review-task clocks and its own clocks).</summary>
public sealed record ApplianceClockPause(DateTimeOffset PausedAt, DateTimeOffset? ResumedAt, int? DaysShifted, DateOnly? DueBefore, DateOnly? DueAfter);

public sealed record ApplianceClockItem(Guid ClockId, string TemplateCode, string TemplateName, int? TemplateVersion, DateOnly? VersionEffectiveFrom, DateOnly? StartLocalDate,
    DateOnly? DueLocalDate, string? SiteTzId, string Status, int? DaysLeft, bool PauseAllowed, string SubjectKind, Guid? SubjectId, IReadOnlyList<ApplianceClockPause> Pauses,
    string? Citation = null, string? CountingStatus = null, IReadOnlyList<string>? Lines = null); // Run 14 R5 (REF-53-AC2, AC3): the content citation, unverified, the length and cap lines

public sealed record ApplianceClocksView(Guid ApplianceId, IReadOnlyList<ApplianceClockItem> Items, IReadOnlyList<string> NotPaused);

/// <summary>Run 14 R3 (spec 8 screen 7): one restated appliance result of the admin list (state changed pairs; newest first).</summary>
public sealed record RestatementRow(Guid Id, Guid ApplianceId, string ApplianceTag, string ApplianceName, Guid SiteId, string OldState, string NewState, string? OldRateExact,
    string? NewRateExact, string TriggerKind, Guid OldRunId, Guid NewRunId, DateTimeOffset RecordedAt);
