using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Work.Contracts;

// Run 4 R1a (PEN-01, PMS-21; Addendum D20, amendment A8; Functional Spec Clocks v1 sections 4 to 6). Clock templates are data:
// no clock length, cap, fixed date or counting flag is ever a literal in code (NoLiteralClockLengthTests).

public static class ClockKinds
{
    public const string Duration = "duration";
    public const string FixedDate = "fixed_date";
    public const string Capped = "capped";
    public const string WorkingDays = "working_days";
    public static readonly string[] All = [Duration, FixedDate, Capped, WorkingDays];
}

public static class ClockUnits
{
    public const string Days = "days";
    public const string Months = "months";
    public const string WorkingDays = "working_days";
    /// <summary>Run 13 R4 (FLT-49, F1225): the hour unit of a duration clock (the same text as ClockHourUnit.Hours; absolute real time).</summary>
    public const string Hours = "hours";

    public static readonly string[] All = [Days, Months, WorkingDays, Hours];
}

public static class ClockRolls
{
    public const string Forward = "forward";
    public const string Back = "back";
    public const string None = "none";
    public static readonly string[] All = [Forward, Back, None];
}

/// <summary>
/// Spec-accuracy finding F27 (PEN-01 AC7, amendment A8): the cap is ALWAYS counted from the start date. <c>second_input</c> means the
/// BASE (the length) counts from the second input date (for example a delivery date), so "30 days after delivery, but not more than
/// 180 days from the start" is length 30, cap 180, anchor second_input. <c>start</c>: base and cap both count from the start.
/// </summary>
public static class ClockCapAnchors
{
    public const string Start = "start";
    public const string SecondInput = "second_input";
    public static readonly string[] All = [Start, SecondInput];
}

public static class ClockTemplateStates
{
    public const string Active = "active";
    public const string Retired = "retired";
}

/// <summary>The rule of one template version that <see cref="ClockComputation.ComputeDue"/> reads (all template data).</summary>
public sealed record ClockRule(
    string Kind, string Unit, int Length, int? CapDays, string CapAnchor, int? FixedMonth, int? FixedDay, int FixedYearOffset,
    bool StartDayCounts, bool EndInclusive, string Roll, int? CapMonths = null, string? LengthAnchor = null);

// Run 14 R3 (RC5, F1332, M232): ClockRule.CapMonths is a cap counted in calendar months (a capped rule carries exactly one of CapDays and
// CapMonths); ClockRule.LengthAnchor (start | second_input) names what the LENGTH counts from, and when it is set CapAnchor names what the CAP
// counts from (extension_cap_components: length from the second input, cap from the start). Null keeps the as-built reading (CapAnchor is
// the length anchor and the cap always counts from the start).

/// <summary>
/// The result: <see cref="Due"/> is the latest valid completion date (for end_inclusive false the day before the computed date,
/// shown "complete before" <see cref="CompleteBefore"/>), <see cref="Cap"/> the cap date when the template is capped,
/// <see cref="CapWon"/> whether the cap decided, <see cref="CalendarAssumed"/> true when the site had no calendar (Monday to
/// Friday assumed), and the explanation lines (stored on the clock and shown in the panel and the calculator).
/// </summary>
public sealed record ClockDue(DateOnly Due, DateOnly? Cap, bool CapWon, DateOnly? CompleteBefore, bool CalendarAssumed, IReadOnlyList<string> Explanation);

/// <summary>Refusal of a computation that cannot run (for example a second-input anchor with no second date): field and message.</summary>
public sealed class ClockRuleException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

/// <summary>
/// ComputeDue (Clocks spec 5): a pure function of the template rule, the site-local start date, the site calendar and the optional
/// second input. No clock, no database, no model (domain rule 8).
/// </summary>
public static class ClockComputation
{
    public static ClockDue ComputeDue(ClockRule rule, DateOnly startLocalDate, CalendarView? calendar, DateOnly? secondInputLocalDate = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Length <= 0) throw new ClockRuleException("length", "The length must be greater than 0.");
        var lines = new List<string>();
        var assumed = SiteDateMath.AssumesMondayToFriday(calendar);
        if (assumed) lines.Add("No site calendar; Monday to Friday assumed");

        var baseStart = startLocalDate;
        var lengthFromSecond = rule.LengthAnchor is { } anchor ? anchor == ClockCapAnchors.SecondInput : rule.CapAnchor == ClockCapAnchors.SecondInput;
        if (lengthFromSecond)
        {
            baseStart = secondInputLocalDate ?? throw new ClockRuleException("secondInputLocalDate", "This template counts from a second date; enter it.");
            lines.Add($"Start {Fmt(startLocalDate)}; length counted from the second date {Fmt(baseStart)}");
        }

        DateOnly raw;
        switch (rule.Kind)
        {
            case ClockKinds.FixedDate:
                raw = NextFixed(rule, startLocalDate);
                lines.Add($"Start {Fmt(startLocalDate)}; next {rule.FixedDay} {MonthName(rule.FixedMonth!.Value)} strictly after the start"
                          + (rule.FixedYearOffset > 0 ? $", plus {rule.FixedYearOffset} year(s)" : string.Empty) + $" = {Fmt(raw)}");
                break;
            case ClockKinds.Duration:
            case ClockKinds.Capped:
            case ClockKinds.WorkingDays:
                raw = Length(rule, baseStart, calendar, lines);
                break;
            default:
                throw new ClockRuleException("kind", "Choose the kind of clock from the list.");
        }

        var computed = raw;
        if (!SiteDateMath.IsWorkingDay(raw, calendar))
        {
            computed = rule.Roll switch
            {
                ClockRolls.Forward => SiteDateMath.NextWorkingDay(raw, calendar),
                ClockRolls.Back => SiteDateMath.PreviousWorkingDay(raw, calendar),
                _ => raw,
            };
            lines.Add(rule.Roll == ClockRolls.None
                ? $"{raw.DayOfWeek}, not a working day; no roll"
                : $"{raw.DayOfWeek}, not a working day; rolled {rule.Roll} to {Fmt(computed)}");
        }
        else
        {
            lines.Add($"{raw.DayOfWeek}, working day; no roll needed");
        }

        DateOnly? cap = null;
        var capWon = false;
        if (rule.Kind == ClockKinds.Capped)
        {
            // Run 14 R3 (F1332, RC5): with a length anchor the cap counts from the cap anchor; a cap in months counts calendar months
            var capFromSecond = rule.LengthAnchor is not null && rule.CapAnchor == ClockCapAnchors.SecondInput;
            var capBase = capFromSecond
                ? secondInputLocalDate ?? throw new ClockRuleException("secondInputLocalDate", "This template counts its cap from a second date; enter it.")
                : startLocalDate;
            var capFrom = capFromSecond ? "the second date" : "the start";
            string capText;
            if (rule.CapMonths is { } capMonths)
            {
                cap = SiteDateMath.AddMonths(capBase, capMonths);
                capText = $"Cap {capMonths} months from {capFrom}";
            }
            else
            {
                var capDays = rule.CapDays ?? throw new ClockRuleException("capDays", "A capped clock needs the cap in days.");
                cap = capBase.AddDays(capDays);
                capText = $"Cap {capDays} days from {capFrom}";
            }

            if (cap.Value < computed)
            {
                capWon = true;
                lines.Add($"{capText} = {Fmt(cap.Value)}; the cap is earlier and wins (never rolled)");
                computed = cap.Value;
            }
            else
            {
                lines.Add($"{capText} = {Fmt(cap.Value)}; not reached, the base is earlier");
            }
        }

        DateOnly? completeBefore = null;
        var due = computed;
        if (!rule.EndInclusive)
        {
            completeBefore = computed;
            due = computed.AddDays(-1);
            lines.Add($"End date not inclusive: complete before {Fmt(computed)} (last day {Fmt(due)})");
        }

        lines.Add($"Due {Fmt(due)}");
        return new ClockDue(due, cap, capWon, completeBefore, assumed, lines);
    }

    private static DateOnly Length(ClockRule rule, DateOnly from, CalendarView? calendar, List<string> lines)
    {
        var counted = rule.StartDayCounts ? "counted" : "not counted";
        switch (rule.Unit)
        {
            case ClockUnits.Days:
            {
                var raw = from.AddDays(rule.Length);
                if (rule.StartDayCounts) raw = raw.AddDays(-1);
                lines.Add($"Start {Fmt(from)} {counted}; + {rule.Length} days = {Fmt(raw)}");
                return raw;
            }
            case ClockUnits.Months:
            {
                var raw = SiteDateMath.AddMonths(from, rule.Length);
                if (rule.StartDayCounts) raw = raw.AddDays(-1);
                lines.Add($"Start {Fmt(from)} {counted}; + {rule.Length} months (month-end clamp) = {Fmt(raw)}");
                return raw;
            }
            case ClockUnits.WorkingDays:
            {
                var raw = SiteDateMath.AddBusinessDays(from, rule.Length, calendar, rule.StartDayCounts);
                lines.Add($"Start {Fmt(from)} {counted}; + {rule.Length} working days = {Fmt(raw)}");
                return raw;
            }
            default:
                throw new ClockRuleException("unit", "Choose the unit from the list.");
        }
    }

    private static DateOnly NextFixed(ClockRule rule, DateOnly start)
    {
        var month = rule.FixedMonth ?? throw new ClockRuleException("fixedMonth", "Enter the month of the fixed date.");
        var day = rule.FixedDay ?? throw new ClockRuleException("fixedDay", "Enter the day of the fixed date.");
        var year = start.Year;
        if (Occurrence(year, month, day) <= start) year++;
        return Occurrence(year + rule.FixedYearOffset, month, day);
    }

    private static DateOnly Occurrence(int year, int month, int day) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    public static IReadOnlyDictionary<string, string> Validate(ClockRule rule, int maxLength, bool regulated, string? citation)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!ClockKinds.All.Contains(rule.Kind)) e["kind"] = "Choose the kind of clock from the list.";
        if (!ClockUnits.All.Contains(rule.Unit)) e["unit"] = "Choose the unit from the list.";
        if (!ClockRolls.All.Contains(rule.Roll)) e["roll"] = "Choose forward, back or none.";
        if (!ClockCapAnchors.All.Contains(rule.CapAnchor)) e["capAnchor"] = "Choose what the length counts from.";
        if (rule.Length <= 0) e["length"] = "The length must be greater than 0.";
        else if (rule.Length > maxLength) e["length"] = $"The length can be at most {maxLength}.";
        if (rule.FixedYearOffset < 0) e["fixedYearOffset"] = "The year offset cannot be negative.";
        if (!e.ContainsKey("kind") && !e.ContainsKey("unit"))
        {
            var unitOk = rule.Kind switch
            {
                ClockKinds.WorkingDays => rule.Unit == ClockUnits.WorkingDays,
                ClockKinds.Duration => rule.Unit is ClockUnits.Days or ClockUnits.Months,
                _ => true,
            };
            if (!unitOk) e["unit"] = rule.Kind == ClockKinds.WorkingDays ? "A working-day clock counts working days." : "A duration counts days or months.";
        }

        if (rule.Kind == ClockKinds.FixedDate)
        {
            if (rule.FixedMonth is not (>= 1 and <= 12)) e["fixedMonth"] = "The month is 1 to 12.";
            else if (rule.FixedDay is not { } d || d < 1 || d > (rule.FixedMonth == 2 ? 29 : DateTime.DaysInMonth(2001, rule.FixedMonth.Value)))
                e["fixedDay"] = "That day does not exist in the month.";
        }

        // Run 14 R3 (RC5, M232): a capped clock carries exactly one cap, in days or in months
        if (rule.Kind == ClockKinds.Capped && rule.CapDays is not > 0 && rule.CapMonths is not > 0) e["capDays"] = "A capped clock needs the cap in days (greater than 0).";
        if (rule.CapDays is not null && rule.CapMonths is not null) e["capMonths"] = "Give the cap in days or in months, not both.";
        if (rule.CapMonths is <= 0) e["capMonths"] = "The cap must be greater than 0.";
        if (rule.CapMonths is not null && rule.Kind != ClockKinds.Capped) e["capMonths"] = "Only a capped clock has a cap in months.";
        if (rule.LengthAnchor is { } la && !ClockCapAnchors.All.Contains(la)) e["lengthAnchor"] = "Choose what the length counts from.";
        if (rule.CapDays is <= 0) e["capDays"] = "The cap must be greater than 0.";
        if (regulated && string.IsNullOrWhiteSpace(citation)) e["citation"] = "A regulated clock needs the citation of its rule.";
        return e;
    }

    private static string Fmt(DateOnly d) => d.ToString("ddd d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    private static string MonthName(int m) => System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m);
}

public static class ClockEvents
{
    public const string TemplateCreated = "clocks.template.created";
    public const string TemplateVersioned = "clocks.template.versioned";
    public const string TemplateRetired = "clocks.template.retired";
    public static readonly string[] All = [TemplateCreated, TemplateVersioned, TemplateRetired];
}

public static class ClockCodes
{
    public const string InvalidTransition = "clk_invalid_transition";
    public const string PackOwnedTemplate = "pack_owned_template"; // Run 13b R2 (F1510): a regulated pack-owned template is changed by pack content only
    public const string CodeTaken = "clk_code_taken";
    public const string NotEffective = "clk_not_effective";
}

public static class ClockEntityTypes
{
    public const string Template = "clock_template";
    public const string TemplateVersion = "clock_template_version";
}

// ---------- template service (scr-clk-template-list, scr-clk-template-form) ----------

public sealed record ClockTemplateVersionInput(
    string Kind, string Unit, int Length, int? CapDays, string? CapAnchor, int? FixedMonth, int? FixedDay, int? FixedYearOffset,
    bool? StartDayCounts, bool? EndInclusive, string? Roll, string? Citation, DateOnly? EffectiveFrom, IReadOnlyList<int>? WarnLeadDays,
    Guid? EscalationRoleId, int? ExtensionMaxCount, int? ExtensionCapDays,
    IReadOnlyList<int>? WarnLeadHours = null, IReadOnlyList<int>? EscalationHours = null, bool? PauseAllowed = null, bool? PauseReasonRequired = null,
    string? PauseEventCode = null, string? ResumeEventCode = null, bool? PauseExtendsCap = null, int? MinWaitLength = null, string? MinWaitUnit = null,
    string? EarlyClose = null); // Run 9 R1b (PEN-02 to PEN-04): hour leads and escalations, the pause rule, the minimum wait

public sealed record CreateClockTemplate(Guid Id, string Code, string Name, bool Regulated, string? StartEventCode, Guid? NextTemplateId, ClockTemplateVersionInput Version, string? Reason,
    System.Text.Json.JsonElement? StartEventFilter = null, string? RepeatEventPolicy = null); // Run 9 R1b (PEN-07)

public sealed record PublishClockVersion(ClockTemplateVersionInput Version, string Reason, int RowVersion);

public sealed record RetireClockTemplate(string Reason, int RowVersion);

/// <summary>"Try it" (PEN-01 AC12): runs ComputeDue on the server with the site's calendar and zone; saves nothing.</summary>
public sealed record TryClockRequest(ClockTemplateVersionInput Version, Guid SiteId, DateOnly StartLocalDate, DateOnly? SecondInputLocalDate, DateTimeOffset? StartAt = null);

public sealed record TryClockResult(DateOnly Due, DateOnly? Cap, bool CapWon, DateOnly? CompleteBefore, string SiteTimeZone, bool CalendarAssumed, IReadOnlyList<string> Explanation, string Notice,
    DateTimeOffset? DueAt = null, string? DueLocal = null); // Run 9 R1b (PEN-02): an hour rule answers the due instant in the site zone

public sealed record ClockTemplateVersionView(
    Guid Id, int Version, string Kind, string Unit, int Length, int? CapDays, string CapAnchor, int? FixedMonth, int? FixedDay, int FixedYearOffset,
    bool StartDayCounts, bool EndInclusive, string Roll, string? Citation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, IReadOnlyList<int> WarnLeadDays,
    Guid? EscalationRoleId, int ExtensionMaxCount, int? ExtensionCapDays, Guid PublishedBy, string? PublishedByName, DateTimeOffset PublishedAt, string? Reason,
    IReadOnlyList<int>? WarnLeadHours = null, IReadOnlyList<int>? EscalationHours = null, bool PauseAllowed = false, bool PauseReasonRequired = true,
    string? PauseEventCode = null, string? ResumeEventCode = null, bool PauseExtendsCap = false, int? MinWaitLength = null, string? MinWaitUnit = null,
    string? EarlyClose = null);

public sealed record ClockTemplateView(
    Guid Id, string Code, string Name, string State, bool Regulated, string? StartEventCode, Guid? NextTemplateId, int RowVersion,
    ClockTemplateVersionView Current, IReadOnlyList<ClockTemplateVersionView> Versions, string RepeatEventPolicy = ClockRepeatPolicies.EarliestWins,
    System.Text.Json.JsonElement? StartEventFilter = null);

public sealed record ClockTemplateSummary(Guid Id, string Code, string Name, string State, bool Regulated, int CurrentVersion, string Kind, int Length, string Unit, DateOnly EffectiveFrom,
    int? CapDays = null, int? FixedMonth = null, int? FixedDay = null); // R1c: the list's Rule and Cap columns read the server's rule, never a client guess

public interface IClockTemplateService
{
    Task<IReadOnlyList<ClockTemplateSummary>> ListAsync(bool includeRetired, CancellationToken ct = default);

    Task<ClockTemplateView> GetAsync(Guid id, CancellationToken ct = default);

    Task<ClockTemplateView> CreateAsync(CreateClockTemplate request, CancellationToken ct = default);

    Task<ClockTemplateView> PublishVersionAsync(Guid id, PublishClockVersion request, CancellationToken ct = default);

    Task<ClockTemplateView> RetireAsync(Guid id, RetireClockTemplate request, CancellationToken ct = default);

    Task<TryClockResult> TryAsync(TryClockRequest request, CancellationToken ct = default);

    /// <summary>The version in force for a clock started on <paramref name="startLocalDate"/> (for deadline clocks); refused when retired or not effective.</summary>
    Task<ClockTemplateVersionView> VersionForStartAsync(Guid templateId, DateOnly startLocalDate, CancellationToken ct = default);
}

// ---------- deadline clocks on a work order (Run 4 R1b; PMS-21; Clocks spec 4.2, 6.2, 6.3, 7.2) ----------

public static class DeadlineStatuses
{
    public const string Running = "running";
    public const string Extended = "extended";
    public const string Satisfied = "satisfied";
    public const string Breached = "breached";
    public const string Closed = "closed";
    public const string Transferred = "transferred";
    public static readonly string[] Open = [Running, Extended, Breached];
}

public static class ClockExtensionStatuses
{
    public const string Requested = "requested";
    public const string Approved = "approved";
    public const string Refused = "refused";
    public const string Withdrawn = "withdrawn";

    /// <summary>Run 14 R4 (M239, RR16): a due moved by a recorded submission (no approver; final at insert).</summary>
    public const string Recorded = "recorded";
}

public sealed record ClockExtensionView(Guid Id, string Status, Guid RequestedBy, string? RequestedByName, DateTimeOffset RequestedAt, DateOnly RequestDate, DateOnly NewDueLocalDate,
    string Reason, Guid? DecidedBy, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionReason, DateTimeOffset? NewDueAt = null);

public sealed record ClockCorrectionView(Guid Id, DateTimeOffset OldStartedAt, DateOnly OldStartLocalDate, DateOnly OldDueLocalDate, DateTimeOffset NewStartedAt, DateOnly NewStartLocalDate,
    DateOnly NewDueLocalDate, string Reason, Guid CorrectedBy, string? CorrectedByName, DateTimeOffset RecordedAt);

/// <summary>One deadline clock: dates are site-local in <see cref="SiteTzId"/> (the zone in force at start, kept for the clock's life).</summary>
public sealed record DeadlineClockView(
    Guid Id, Guid TemplateId, string TemplateCode, string TemplateName, int Version, string StartEventRef, DateTimeOffset StartedAt, DateOnly StartLocalDate, string SiteTzId,
    DateOnly DueLocalDate, DateOnly? CapLocalDate, DateOnly? CompleteBefore, string Status, bool Regulated, int LinkIndex, Guid? ChainParentClockId, IReadOnlyList<string> Explanation,
    DateTimeOffset? SatisfiedAt, bool Late, string? ClosedReasonText, int DaysRemaining, int RowVersion, IReadOnlyList<ClockExtensionView> Extensions,
    IReadOnlyList<ClockCorrectionView> Corrections, string? Kind = null, int? Length = null, string? Unit = null, int? CapDays = null, int? FixedMonth = null, int? FixedDay = null,
    DateTimeOffset? DueAt = null, string? DueLocal = null, long? RemainingSeconds = null, DateTimeOffset? EarliestCloseAt = null, string? EarlyCloseMode = null,
    string SubjectKind = ClockSubjectKinds.WorkOrder, Guid? SubjectId = null, Guid? SiteId = null, Guid? SourceRunId = null, bool LateEntry = false, int PausedTotalDays = 0,
    IReadOnlyList<ClockPauseView>? Pauses = null, Guid? WorkOrderId = null, DateTimeOffset? CreatedAt = null, // Run 9 R1b read model (K3)
    string? Variant = null, bool LateDiscovered = false, string? ClosedReasonKind = null, DateTimeOffset? StartRecordReviewSince = null, DateOnly? SecondInputLocalDate = null); // Run 14 R4 (REF-39)

public sealed record WorkOrderClocksView(WorkOrderClockView? Response, IReadOnlyList<DeadlineClockView> Deadlines);

public sealed record StartDeadlineClock(Guid? TemplateId, DateTimeOffset? StartAt, string? StartEventRef, DateOnly? SecondInputLocalDate);

public sealed record RequestClockExtension(DateOnly? NewDueLocalDate, string? Reason, DateTimeOffset? NewDueAt = null); // Run 9 R1b: an hour clock asks for a new due instant

public sealed record DecideClockExtension(bool? Approve, string? Reason);

public sealed record CorrectClockStart(DateTimeOffset? NewStartAt, string? Reason);

public sealed record CloseDeadlineClock(string? ReasonText);
