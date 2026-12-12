using System.Globalization;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Work.Contracts;

// Run 9 R1 (PEN-02 to PEN-05, PEN-07, PEN-10; Addendum D4, D5; Functional Spec Pack enablement R1 sections 2.2, 3, 4).
// Hour clocks (absolute instant, DST-safe), a minimum wait before close, pause and resume by pack rule, version change by an
// approved action, clocks with a subject other than a work order, the event starter and review tasks. No clock length is a
// literal in code (the PEN-01 literal ban covers hours too).

public static class ClockHourUnit
{
    /// <summary>The hours unit of a duration clock (PEN-02): absolute real time, never site-local arithmetic.</summary>
    public const string Hours = "hours";
}

public static class ClockSubjectKinds
{
    public const string WorkOrder = "work_order";
    public const string CalcRun = "calc_run";
    public const string ReviewTask = "review_task";
    public const string Asset = "asset";
    public const string Location = "location";

    /// <summary>Run 12 R2 (S17i, M120, M121): the minimum-wait clock of a permit (created by the permit's anchor, never by an event start).</summary>
    public const string Permit = "permit";

    public static readonly string[] All = [WorkOrder, CalcRun, ReviewTask, Asset, Location];
}

public static class ClockPauseStatus
{
    /// <summary>The paused deadline status (PEN-04): skipped by breach and warnings; resume shifts the due.</summary>
    public const string Paused = "paused";

    /// <summary>R1X_B: the deadline statuses of a clock that is still open for a decision (the open set plus paused): a paused clock is an open item of a PM retire.</summary>
    public static readonly string[] OpenOrPaused = [.. DeadlineStatuses.Open, Paused];
}

public static class ClockEarlyCloseModes
{
    public const string Block = "block";
    public const string Reason = "reason";
    public static readonly string[] All = [Block, Reason];
}

public static class ClockRepeatPolicies
{
    public const string EarliestWins = "earliest_wins";
    public const string EachEvent = "each_event";
    public static readonly string[] All = [EarliestWins, EachEvent];
}

public static class ClockVersionChangeStates
{
    public const string Proposed = "proposed";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

/// <summary>The due of an hour clock: the instant, its site-local date (kept in due_local_date) and the explanation lines.</summary>
public sealed record ClockDueInstant(DateTimeOffset DueAt, DateOnly DueLocalDate, IReadOnlyList<string> Explanation);

/// <summary>Pure arithmetic of hour clocks, minimum waits and pauses (no clock, no database, no model; domain rule 8).</summary>
public static class ClockInstantMath
{
    /// <summary>PEN-02: start instant plus the rule's length in real hours, with the site-local date of the due in <paramref name="siteTzId"/>.</summary>
    public static ClockDueInstant ComputeDueInstant(ClockRule rule, DateTimeOffset startAt, string siteTzId)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!string.Equals(rule.Unit, ClockHourUnit.Hours, StringComparison.Ordinal)) throw new ArgumentException("An hour clock counts hours.", nameof(rule));
        if (rule.Length <= 0) throw new ArgumentException("The length must be greater than 0.", nameof(rule));
        var due = startAt + TimeSpan.FromHours(rule.Length);
        var lines = new List<string>
        {
            $"Started {FormatLocal(startAt, siteTzId)}, plus {rule.Length.ToString(CultureInfo.InvariantCulture)} hours of real time, due {FormatLocal(due, siteTzId)}",
        };
        var zone = SiteDateMath.ResolveZone(siteTzId);
        if (zone.GetUtcOffset(startAt) != zone.GetUtcOffset(due))
        {
            lines.Add($"The site clock changes in between ({Abbreviation(zone, startAt)} to {Abbreviation(zone, due)}); the due counts real hours, not clock time");
        }

        return new ClockDueInstant(due, SiteDateMath.ToSiteLocalDate(due, siteTzId), lines);
    }

    /// <summary>PEN-03: the earliest close instant: hours are absolute; days are n site-local calendar days at the local start time.</summary>
    public static DateTimeOffset EarliestClose(DateTimeOffset startAt, int length, string unit, string siteTzId)
    {
        if (length <= 0) throw new ArgumentException("The minimum wait must be greater than 0.", nameof(length));
        switch (unit)
        {
            case ClockHourUnit.Hours:
                return startAt + TimeSpan.FromHours(length);
            case ClockUnits.Days:
            {
                var local = TimeZoneInfo.ConvertTime(startAt, SiteDateMath.ResolveZone(siteTzId));
                var date = DateOnly.FromDateTime(local.DateTime).AddDays(length);
                return SiteDateMath.ResolveLocalTime(date, TimeOnly.FromDateTime(local.DateTime), siteTzId);
            }
            default:
                throw new ArgumentException("The minimum wait counts hours or days.", nameof(unit));
        }
    }

    /// <summary>PEN-04: the day-clock due after a pause: resume date plus the days that were left at the pause; never past an unshifted cap.</summary>
    public static DateOnly ShiftDays(DateOnly dueAtPause, DateOnly pauseLocalDate, DateOnly resumeLocalDate, DateOnly? cap, bool pauseExtendsCap)
    {
        if (resumeLocalDate < pauseLocalDate) throw new ArgumentException("A clock cannot resume before it was paused.", nameof(resumeLocalDate));
        var shifted = resumeLocalDate.AddDays(dueAtPause.DayNumber - pauseLocalDate.DayNumber);
        if (cap is not { } c) return shifted;
        var limit = pauseExtendsCap ? c.AddDays(resumeLocalDate.DayNumber - pauseLocalDate.DayNumber) : c;
        return shifted > limit ? limit : shifted;
    }

    /// <summary>PEN-04: the hour-clock due after a pause: due plus the paused span (absolute).</summary>
    public static DateTimeOffset ShiftInstant(DateTimeOffset dueAt, DateTimeOffset pausedAt, DateTimeOffset resumedAt)
    {
        if (resumedAt < pausedAt) throw new ArgumentException("A clock cannot resume before it was paused.", nameof(resumedAt));
        return dueAt + (resumedAt - pausedAt);
    }

    /// <summary>An instant in the site zone as "yyyy-MM-dd HH:mm ABBR" (the zone abbreviation in force at that instant).</summary>
    public static string FormatLocal(DateTimeOffset instant, string siteTzId)
    {
        var zone = SiteDateMath.ResolveZone(siteTzId);
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " " + Abbreviation(zone, instant);
    }

    /// <summary>
    /// The abbreviation of the zone at an instant: the initials of the zone's standard or daylight name ("Central Daylight Time" is CDT),
    /// the name itself where the platform already gives an abbreviation, "UTC" for a zone without offset or daylight time, else the offset.
    /// </summary>
    public static string Abbreviation(TimeZoneInfo zone, DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var offset = zone.GetUtcOffset(instant);
        if (offset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime) return "UTC";
        var name = zone.IsDaylightSavingTime(instant) ? zone.DaylightName : zone.StandardName;
        if (!string.IsNullOrWhiteSpace(name))
        {
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1 && name.All(char.IsAsciiLetterUpper)) return name;
            if (words.Length > 1 && words.All(w => char.IsAsciiLetter(w[0]))) return string.Concat(words.Select(w => char.ToUpperInvariant(w[0])));
        }

        return "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>PEN-01-AC16: the lines Try it and a start add to the ComputeDue explanation (the strictly-after rule, the cap anchor).</summary>
    public static IReadOnlyList<string> RuleNotes(ClockRule rule, DateOnly startLocalDate, DateOnly? secondInputLocalDate)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var lines = new List<string>();
        if (rule.Kind == ClockKinds.FixedDate && rule.FixedMonth is { } m and >= 1 and <= 12 && rule.FixedDay is { } d and >= 1)
        {
            DateOnly On(int y) => new(y, m, Math.Min(d, DateTime.DaysInMonth(y, m)));
            var year = startLocalDate.Year;
            if (On(year) <= startLocalDate) year++;
            var monthName = CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m);
            lines.Add($"the next {d.ToString(CultureInfo.InvariantCulture)} {monthName} strictly after the start date: {Day(On(year))}"
                      + (rule.FixedYearOffset > 0 ? $", plus {rule.FixedYearOffset.ToString(CultureInfo.InvariantCulture)} year(s)" : string.Empty));
        }

        if (rule.CapAnchor == ClockCapAnchors.SecondInput && secondInputLocalDate is { } second)
        {
            lines.Add($"the cap is counted from the start ({Day(startLocalDate)}), the length from the second input ({Day(second)})");
        }

        return lines;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// PEN-07 (Design): the event codes a clock template may name as its start event (and pause or resume event), mapped to the audit
/// action the event starter reads. The codes shared with the PM allow-list map to the same action (one owner per fact, structural test).
/// A calculation event is "calc.&lt;event name&gt;" of a registered calculation that declares it (audit action calculations.event.emitted).
/// </summary>
public static class ClockEventCodes
{
    public const string AssetStatusChanged = "asset_status_changed";
    public const string WorkOrderCompleted = "work_order_completed";
    public const string ChecklistStepFailed = "checklist_step_failed";
    public const string RequestConverted = "request_converted";
    public const string InspectionFailed = "inspection_failed";
    public const string AssetCheckedOut = "asset_checked_out";
    public const string CalculationEvent = "calculation_event";

    // Run 12 R3 (SAF-25, SAF-26; spec 4; F509): the procedure inspection clock codes, snake_case keys mapped to the audit actions (both
    // dictionaries, PEN07): the approval of a procedure revision, a lockout record opened (records.packrecord.created of a lockout record
    // until R5 names its own event; the use trigger reads the record type) and the procedure pinned to a work order at acknowledgment
    public const string DocumentRevisionApproved = "document_revision_approved";
    public const string LockoutRecordOpened = "lockout_record_opened";
    public const string WorkOrderPinned = "work_order_pinned";

    // Run 12 R4 (SAF-59-AC3, SAF-36-AC4; spec 2): a new asset, an asset alteration recorded by a person, any pack record created (a template
    // naming it filters by record type); the same actions as the PM allow-list (PEN07)
    public const string AssetCreated = "asset_created";
    public const string AssetAltered = "asset_altered";
    public const string PackRecordCreated = "pack_record_created";
    public const string PackRecordSigned = "pack_record_signed"; // Run 13 R3 (FLT-35, spec 4): the same action as the PM allow-list (PEN07)
    // Run 14 R3 (RR12, F1335; Functional Spec Refrigerant R3 2.2, 2.3; H6): the entry-start, pause and resume codes a pack clock names, each
    // mapped to the audit action it listens to. What narrows a code is content (the item's filter). Data only: the engine never branches on a code.
    public const string PackEntryAdded = "pack_entry_added";
    public const string ApplianceMothballed = "appliance_mothballed";
    public const string RefrigerantAdded = "refrigerant_added";

    /// <summary>Run 15 R7 (FDA-36, O4, RC17): a calibration record approved (the same action as the PM allow-list, PEN07).</summary>
    public const string CalibrationApproved = "calibration_approved";

    public const string CalcPrefix = "calc.";
    public const string CalculationEmitted = "calculations.event.emitted";
    public const string CalculationSuperseded = "calculations.run.superseded";

    public static readonly IReadOnlyDictionary<string, string> AuditEventOf = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AssetStatusChanged] = "asset.status_changed",
        [WorkOrderCompleted] = "workorders.workorder.completed",
        [ChecklistStepFailed] = "checklists.step.failed",
        [RequestConverted] = "requests.request.converted",
        [InspectionFailed] = Wrenchwell.Modules.Scheduling.Contracts.SchedulingEvents.InspectionFailed, // the registry literal lives only in SchedulingEvents (Run 4 R2 scan)
        [AssetCheckedOut] = "assets.custody.checked_out",
        [CalculationEvent] = CalculationEmitted,
        [DocumentRevisionApproved] = "assets.documentrevision.approved",
        [LockoutRecordOpened] = "records.packrecord.created",
        [WorkOrderPinned] = "assets.documentpin.moved",
        [AssetCreated] = "asset.created",
        [AssetAltered] = "assets.asset.altered_recorded",
        [PackRecordCreated] = "records.packrecord.created",
        [PackRecordSigned] = "records.packsignature.signed", // Run 13 R3 (FLT-35, PEN07)
        [PackEntryAdded] = "records.packentry.added", // Run 14 R3 (H6): an entry added to a pack record (its kind and status are payload keys)
        [ApplianceMothballed] = "asset.status_changed", // Run 14 R3 (F1335): narrowed by the content filter {"new.status": "mothballed"}
        [RefrigerantAdded] = "refrigerant.transaction.posted", // Run 14 R3 (F1335): narrowed by the content filter {"direction": "add"}
        [CalibrationApproved] = Wrenchwell.Modules.Scheduling.Contracts.PmEventCodes.AuditEventOf[Wrenchwell.Modules.Scheduling.Contracts.PmEventCodes.CalibrationApproved], // Run 15 R7 (O4, PEN07): one owner
    };

    /// <summary>
    /// Run 14 R3 (F1335): the payload key naming the asset an event is about when the audit row is another record (absent: the row's own
    /// entity). The pause and resume resolver matches the clocks of that asset and the review-task clocks whose subject record has that asset.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> SubjectPayloadKeyOf = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [RefrigerantAdded] = "appliance_id",
    };

    /// <summary>
    /// Fork K551 (QA R1b P1, PEN-04-AC6): the FIXTURE pause and resume codes. They name audit actions in the reserved "qa." namespace that
    /// no product code writes, so a template naming them never pauses anything outside a test that writes such a row itself. They are
    /// accepted only as pause or resume codes (never as a start event) and are not part of <see cref="AuditEventOf"/>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> FixturePauseEventOf = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["test_pause"] = "qa.clock.test_pause",
        ["test_resume"] = "qa.clock.test_resume",
    };

    public static bool IsCalc(string? code) => code is not null && code.StartsWith(CalcPrefix, StringComparison.Ordinal) && code.Length > CalcPrefix.Length;

    /// <summary>The audit action of a pause or resume code (allow-list or fixture), or null.</summary>
    public static string? PauseActionOf(string? code) =>
        code is null ? null : AuditEventOf.TryGetValue(code, out var a) ? a : FixturePauseEventOf.TryGetValue(code, out var f) ? f : null;
}

// ---------- Run 9 R1b views and requests (K2, K3 of the QA R1b assumptions) ----------

/// <summary>One pause of a deadline clock (PEN-04): who, why, both times and the shift.</summary>
public sealed record ClockPauseView(Guid Id, string PauseKind, string? PauseEventRef, string? Reason, Guid PausedBy, string? PausedByName, DateTimeOffset PausedAt,
    DateTimeOffset? ResumedAt, string? EndKind, int? DaysShifted, DateOnly? DueBefore, DateOnly? DueAfter, DateTimeOffset? DueAtBefore, DateTimeOffset? DueAtAfter);

/// <summary>PEN-04: pause or resume with a reason (X-Client-Operation-Id required by the route).</summary>
public sealed record PauseClockRequest(string? Reason);

/// <summary>PEN-05: propose moving an open clock to another version of its template.</summary>
public sealed record ProposeClockVersionChange(Guid? ToVersionId, string? Reason);

/// <summary>PEN-05: approve (accept_shortening and a note when the change shortens the deadline) or reject (a note).</summary>
public sealed record DecideClockVersionChange(string? Note, bool? AcceptShortening);

public sealed record ClockVersionChangeView(
    Guid Id, Guid ClockId, Guid? WorkOrderId, Guid FromVersionId, int FromVersion, Guid ToVersionId, int ToVersion, string State, bool Shortens, DateOnly DueBefore,
    DateOnly DueAfter, DateTimeOffset? DueAtBefore, DateTimeOffset? DueAtAfter, string Reason, Guid ProposedBy, string? ProposedByName, DateTimeOffset ProposedAt,
    Guid? DecidedBy, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionNote);

/// <summary>Fork K500: the Run 9 clock lifecycle events (kept apart from <see cref="ClockEvents"/>, which the Run 4 registry test pins).</summary>
public static class ClockLifecycleEvents
{
    public const string VersionChangeProposed = "clocks.versionchange.proposed";
    public const string VersionChangeApproved = "clocks.versionchange.approved";
    public const string VersionChangeRejected = "clocks.versionchange.rejected";
    public const string EventRefused = "clocks.event.refused";

    /// <summary>Run 14 R3 (spec 3.3, H4; F1345): a start event matched a template but no clock was made (reason no_record or not_effective); no instance exists, so clocks.*.</summary>
    public const string StartRefused = "clocks.clock.start_refused";

    /// <summary>Run 14 review fix R3-4: an adopt changed a pack template's start rule (start event code, filter, repeat policy); old and new values.</summary>
    public const string StartRuleChanged = "clocks.template.start_changed";

    public static readonly string[] All = [VersionChangeProposed, VersionChangeApproved, VersionChangeRejected, EventRefused, StartRefused, StartRuleChanged];
}

public static class ClockRun9Codes
{
    public const string PauseNotAllowed = "clk_pause_not_allowed";
    public const string MinWaitNotElapsed = "clk_minwait_not_elapsed";
}

public static class ReviewTaskStates
{
    public const string Open = "open";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
}

public static class ReviewEvents
{
    public const string TaskCreated = "reviews.task.created";
    public const string TaskClaimed = "reviews.task.claimed";
    public const string TaskCompleted = "reviews.task.completed";
    public const string TaskCancelled = "reviews.task.cancelled";
    public const string TaskExtended = "reviews.task.extended";
    public const string TemplateCreated = "reviews.template.created";
    public const string TemplateRetired = "reviews.template.retired";
    public static readonly string[] All = [TaskCreated, TaskClaimed, TaskCompleted, TaskCancelled, TaskExtended, TemplateCreated, TemplateRetired];
}

public static class ReviewCodes
{
    public const string InvalidTransition = "rvw_invalid_transition";

    /// <summary>Run 15 R7 (FDA-36, PD27, RC13): 409: the generic complete of a task whose template completes by its signed review record.</summary>
    public const string CompletedByRecord = "review_completed_by_record";

    public const string CompletedByRecordText = "This review is completed by its signed review record, not by hand.";
}

/// <summary>Audit entity types of the Run 9 clock rows (the clock itself keeps <see cref="WorkEntityTypes.Clock"/>).</summary>
public static class ClockRun9EntityTypes
{
    public const string Pause = "work_order_clock_pause";
    public const string VersionChange = "work_order_clock_version_change";
}

/// <summary>The rule data keys the Run 9 clock engine reads (system-seed clocks.engine version 2 and calculations.engine; no value in code).</summary>
public static class ClockRun9RuleKeys
{
    public const string ClockRuleSet = "clocks.engine";
    public const string MaxLengthHours = "max_length_hours";
    public const string HourCheckMinutes = "hour_check_minutes";
    public const string EarlyCloseReasonMinLength = "early_close_reason_min_length";
    public const string LateEntryMinutes = "late_entry_minutes";
    public const string CalculationRuleSet = "calculations.engine";
    public const string EventChainMaxDepth = "event_chain_max_depth";
}

// ---------- Run 14 R3 (REF-35, F1341, F1354; Functional Spec Refrigerant R3 section 5): the impact of a template version on open clocks ----------

/// <summary>One open clock a version could move: its due now and under the target version (from the same start, pauses kept); shortens when earlier.</summary>
public sealed record ClockImpactLine(Guid ClockId, int FromVersion, string Status, Guid SiteId, string? WorkOrderNumber, string SubjectKind, Guid? SubjectId, string? SiteTzId,
    DateOnly StartLocalDate, DateOnly? DueBefore, DateOnly? DueAfter, bool Shortens);

/// <summary>GET /clocks/templates/{code}/impact?toVersion=: read only; nothing moves (a move is the version-change flow).</summary>
public sealed record ClockTemplateImpactView(string TemplateCode, int ToVersion, DateOnly ToEffectiveFrom, IReadOnlyList<ClockImpactLine> Items);
