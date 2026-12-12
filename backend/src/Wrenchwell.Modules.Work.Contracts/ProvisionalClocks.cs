namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 14 R1 (REF-03, RR14, RC6; spec R1 2.3, 3.3, 4.3): the provisional clock port. A provisional clock is a REAL review-task clock (subject
/// kind review_task) from a pack-owned clock template, opened in the CALLER's transaction for an appliance whose rule set is undetermined and
/// whose advisory says one rule set looks likely. It never creates a regulated record. The customer's decision converts it (the clock keeps
/// running, its due date does not move) or voids it with a reason (the clock and the review task are closed with the reason). A provisional
/// clock can never be deleted (no DELETE grant, tg_reject_delete). Pack-neutral: the template codes are passed by the caller (pack content).
/// </summary>
public interface IProvisionalClockPort
{
    /// <summary>Opens (once) the review task of <c>ReviewTemplateCode</c> on the appliance and its provisional clock. Idempotent by the source reference
    /// and the one-open-task rule: five calls give one task and one clock (Created false after the first).</summary>
    Task<ProvisionalClockStart> StartAsync(ProvisionalClockStartRequest req, CancellationToken ct = default);

    /// <summary>The person's decision (convert or void) with a reason of 10 to 500 characters; 409 provisional_already_decided after a decision.</summary>
    Task<ProvisionalClockView> DecideAsync(Guid clockId, ProvisionalDecisionRequest req, CancellationToken ct = default);

    /// <summary>The open provisional clocks at the given sites (the daily admin list), oldest first.</summary>
    Task<IReadOnlyList<ProvisionalClockView>> ListOpenAsync(IReadOnlyCollection<Guid>? siteIds, CancellationToken ct = default);

    /// <summary>One provisional clock (any state) or null when the id is unknown or not provisional.</summary>
    Task<ProvisionalClockView?> GetAsync(Guid clockId, CancellationToken ct = default);
}

/// <summary>The start of a provisional clock for an appliance (an asset id), on the given site-local date, for the likely rule set.</summary>
public sealed record ProvisionalClockStartRequest(Guid ApplianceId, DateOnly StartedOn, string LikelyRuleSet, string SourceRef)
{
    /// <summary>The review task template (pack content); the clock is the template's clock template.</summary>
    public string ReviewTemplateCode { get; init; } = "ref.provisional_review";

    /// <summary>The subject kind of the review task: asset (the appliance) or pack_record (the caller's record).</summary>
    public string SubjectKind { get; init; } = "asset";

    /// <summary>The subject when it is a pack record; null uses the appliance.</summary>
    public Guid? SubjectId { get; init; }
}

public sealed record ProvisionalClockStart(Guid ClockId, Guid ReviewTaskId, bool Created);

public sealed record ProvisionalDecisionRequest(string? Decision, string? Reason);

public sealed record ProvisionalClockView(Guid ClockId, Guid? ReviewTaskId, Guid SiteId, string SubjectKind, Guid? SubjectId, string State, string TemplateCode,
    DateOnly? StartedOn, DateOnly? DueLocalDate, string DeadlineStatus, string? StartEventRef, Guid? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionReason);

/// <summary>Run 14 R1 (RR14): the provisional states (app.work_order_clock.provisional_state) and the decision codes.</summary>
public static class ProvisionalClockValues
{
    public const string Provisional = "provisional";
    public const string Converted = "converted";
    public const string Voided = "voided";
    public const string Convert = "convert";
    public const string Void = "void";
    public const int ReasonMin = 10;
    public const int ReasonMax = 500;

    /// <summary>The refusal codes of the port.</summary>
    public const string AlreadyDecided = "provisional_already_decided";
    public const string DecisionInvalid = "decision_invalid";
}

/// <summary>Run 14 R1 (spec R1 section 7): the audit events of provisional clocks (Work owns the writer).</summary>
public static class ProvisionalClockEvents
{
    public const string Started = "workorders.clock.provisional_started";
    public const string Decided = "workorders.clock.provisional_decided";
}
