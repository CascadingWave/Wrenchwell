using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;
using ES = Wrenchwell.Modules.Work.Contracts.ClockExtensionStatuses;
using VS = Wrenchwell.Modules.Work.Contracts.ClockVersionChangeStates;

namespace Wrenchwell.Modules.Work;

/// <summary>The subject a deadline clock runs for (Run 9 R1b, D4): a work order, or another record with its site (K502).</summary>
internal sealed record ClockSubject(string Kind, Guid? WorkOrderId, Guid? SubjectId, Guid SiteId, string? Number)
{
    public static ClockSubject Order(WorkOrder w) => new(ClockSubjectKinds.WorkOrder, w.Id, null, w.SiteId, w.Number);
}

/// <summary>
/// Run 9 R1b clock engine hooks of <see cref="DeadlineClocks"/> (PEN-02 to PEN-05, PEN-07, PEN-09; Functional Spec Pack enablement R1
/// sections 3 and 4): hour clocks (due instant, K504), the minimum wait, pause and resume (the only writers of the paused status with the
/// event starter, AM-02), version changes decided by another administrator (D5), the clock instance reads (any subject, the clock's site
/// decides visibility: 404 outside it) and the internal start, pause, resume and correction paths of the event starter (K505, system job,
/// no user permission check). Every transition writes its audit event through <see cref="IAuditWriter"/> in the caller's transaction.
/// </summary>
public sealed partial class DeadlineClocks
{
    private const string VersionChangeEntity = "Clock version change";
    private const int InstanceListMax = 500;

    /// <summary>R-FIX2 CR-e: <paramref name="PausedDays"/> is the site-local days the clock's resumed pauses moved the due (DueWithPausesAsync; 0 otherwise).</summary>
    private sealed record DueResult(DateOnly DueLocalDate, DateOnly? Cap, DateTimeOffset? DueAt, DateOnly? CompleteBefore, bool CapWon, bool CalendarAssumed, List<string> Lines,
        int PausedDays = 0);

    private sealed record ExplanationDoc(IReadOnlyList<string> Lines, DateOnly? CompleteBefore, bool CapWon, bool CalendarAssumed);

    private static string Explain(DueResult due) => JsonSerializer.Serialize(new ExplanationDoc(due.Lines, due.CompleteBefore, due.CapWon, due.CalendarAssumed), Json);

    private static ExplanationDoc? ReadExplanation(string? text) => text is null ? null : JsonSerializer.Deserialize<ExplanationDoc>(text, Json);

    /// <summary>Adds one line to the stored explanation (pause shifts, version changes, a superseded source run).</summary>
    private static void AppendLine(WorkOrderClock c, string line)
    {
        var doc = ReadExplanation(c.Explanation) ?? new ExplanationDoc([], null, false, false);
        c.Explanation = JsonSerializer.Serialize(doc with { Lines = [.. doc.Lines, line] }, Json);
    }

    // ------------------------------------------------------------------------------------------------ the due of a version

    /// <summary>The due of a version for a start: an hour rule is an instant (PEN-02, its local date kept, K504); any other rule is ComputeDue.</summary>
    private async Task<DueResult> DueForAsync(ClockTemplateVersion v, DateTimeOffset startAt, DateOnly startLocal, string zone, Guid siteId, DateOnly? second, CancellationToken ct,
        string? variant = null)
    {
        var rule = ClockTemplateService.ToRule(v, variant); // Run 14 R4 (REF-40): the clock's variant length and cap
        if (v.Unit == ClockHourUnit.Hours)
        {
            var d = ClockInstantMath.ComputeDueInstant(rule, startAt, zone);
            return new DueResult(d.DueLocalDate, null, d.DueAt, null, false, false, [.. d.Explanation]);
        }

        var calendar = await calendars.ForSiteAsync(siteId, ct);
        var due = ClockTemplateService.Compute(rule, startLocal, calendar, second);
        var lines = due.Explanation.ToList();
        lines.AddRange(ClockInstantMath.RuleNotes(rule, startLocal, second)); // PEN-01-AC16
        return new DueResult(due.Due, due.Cap, null, due.CompleteBefore, due.CapWon, due.CalendarAssumed, lines);
    }

    /// <summary>
    /// R1-FIX CR4 / CR10 (one shared helper): the due of version <paramref name="v"/> recomputed from a start, keeping the clock's pauses. A day
    /// clock adds paused_total_days (the real due shifts, CR8) and re-applies the cap (moved by the paused days when the version's pause extends
    /// the cap); an hour clock re-applies each resumed pause span from the pause rows. Used by the start correction (a person's, and the event
    /// starter's earliest-wins), by the version-change approval and by the original due of a subject clock.
    /// </summary>
    private async Task<DueResult> DueWithPausesAsync(WorkOrderClock c, ClockTemplateVersion v, DateTimeOffset startAt, DateOnly startLocal, Guid siteId, CancellationToken ct)
    {
        var zone = c.SiteTzId!;
        var due = await DueForAsync(v, startAt, startLocal, zone, siteId, c.SecondInputLocalDate, ct, c.Variant);
        var pauses = await db.Set<WorkOrderClockPause>().AsNoTracking().Where(p => p.ClockId == c.Id && p.ResumedAt != null && p.EndKind == ClockPauseEnds.Resume)
            .OrderBy(p => p.PausedAt).ThenBy(p => p.Id).ToListAsync(ct);
        if (pauses.Count == 0) return due;
        if (due.DueAt is { } dueAt)
        {
            var shifted = dueAt;
            foreach (var p in pauses) shifted = ClockInstantMath.ShiftInstant(shifted, p.PausedAt, p.ResumedAt!.Value);
            if (shifted == dueAt) return due;
            due.Lines.Add($"Pauses kept: due moved from {ClockInstantMath.FormatLocal(dueAt, zone)} to {ClockInstantMath.FormatLocal(shifted, zone)}");
            var shiftedLocal = SiteDateMath.ToSiteLocalDate(shifted, zone);
            return due with { DueAt = shifted, DueLocalDate = shiftedLocal, PausedDays = shiftedLocal.DayNumber - due.DueLocalDate.DayNumber };
        }

        if (c.PausedTotalDays == 0) return due;
        var spans = pauses.Sum(p => SiteDateMath.ToSiteLocalDate(p.ResumedAt!.Value, zone).DayNumber - SiteDateMath.ToSiteLocalDate(p.PausedAt, zone).DayNumber);
        var cap = v.PauseExtendsCap && due.Cap is { } k ? k.AddDays(spans) : due.Cap;
        var moved = due.DueLocalDate.AddDays(c.PausedTotalDays);
        var capWon = cap is { } limit && moved > limit;
        var newDue = capWon ? cap!.Value : moved;
        due.Lines.Add($"Paused {c.PausedTotalDays} days kept: due moved from {Day(due.DueLocalDate)} to {Day(newDue)}" + (capWon ? $"; the cap {Day(cap!.Value)} wins" : string.Empty));
        return due with { DueLocalDate = newDue, Cap = cap, CapWon = due.CapWon || capWon, PausedDays = spans };
    }

    // ------------------------------------------------------------------------------------------------ create (DC1, any subject)

    // Run 14 R1 (RR14, F1302): the next clock this scoped instance creates is provisional (set by ProvisionalClockPort around one review task create)
    private bool _provisionalNext;

    internal void MarkNextClockProvisional() => _provisionalNext = true;

    /// <summary>Run 14 review fix R1-3: the mark never outlives the one create it was set for (cleared in the caller's finally).</summary>
    internal void ClearNextClockProvisional() => _provisionalNext = false;

    /// <summary>
    /// DC1 for any subject: the template version in force on the site-local start date, the due (instant for hours), the minimum wait, the
    /// late-entry flag (started more than clocks.engine late_entry_minutes before now) and the started audit in the same transaction.
    /// </summary>
    private async Task<WorkOrderClock> CreateClockAsync(ClockSubject s, Guid templateId, DateTimeOffset startAt, string reference, DateOnly? second, int link, Guid? parent,
        Guid? sourceRunId, short depth, CancellationToken ct, DateOnly? startLocalOverride = null, string? zoneOverride = null, string? variant = null, bool lateDiscovered = false)
    {
        // Run 14 review fix R1-3: the provisional mark is taken and cleared first, so a refused create (409 not effective) cannot leave it set
        var provisional = _provisionalNext;
        _provisionalNext = false;
        var template = await db.Set<ClockTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, ct) ?? throw new NotFoundException("Clock template");
        // Run 14 R3 (RR13, REF-32): a start that names its zone and local date (a posting's stamp) keeps them; otherwise the site's zone today
        var zone = zoneOverride ?? await db.Set<Site>().AsNoTracking().Where(x => x.Id == s.SiteId).Select(x => x.TimeZone).SingleAsync(ct);
        var startLocal = startLocalOverride ?? SiteDateMath.ToSiteLocalDate(startAt, zone);
        var version = await templates.VersionForStartAsync(template.Id, startLocal, ct); // 409 retired / not effective
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == version.Id, ct);
        // Run 14 R4 (REF-40, REF-46): a start names the chain's variant; a version without a variant length runs its own rule (no variant kept)
        if (v.VariantLength is null) variant = null;
        var due = await DueForAsync(v, startAt, startLocal, zone, s.SiteId, second, ct, variant);
        due.Lines.Insert(0, $"Template version {version.Version}, in force on the start date {Day(startLocal)}"); // PEN-05-AC1
        DateTimeOffset? earliest = null;
        string? mode = null;
        if (v.MinWaitLength is { } wait && v.MinWaitUnit is { } unit && v.EarlyClose is { } early)
        {
            earliest = ClockInstantMath.EarliestClose(startAt, wait, unit, zone);
            mode = early;
            due.Lines.Add($"Minimum wait {wait} {unit}: not closed before {ClockInstantMath.FormatLocal(earliest.Value, zone)} ({(early == ClockEarlyCloseModes.Block ? "blocked" : "only with a reason")})");
        }

        var now = clock.UtcNow;
        var lateAfter = TimeSpan.FromMinutes(await rules.IntAsync(ClockRun9RuleKeys.ClockRuleSet, ClockRun9RuleKeys.LateEntryMinutes, ct));
        var row = new WorkOrderClock
        {
            Id = Ids.New(), WorkOrderId = s.WorkOrderId, SubjectKind = s.Kind, SubjectId = s.SubjectId, SiteId = s.WorkOrderId is null ? s.SiteId : null, RuleType = Kind,
            Parameters = "{}", StartedAt = startAt, ClockTemplateId = template.Id, ClockTemplateVersion = version.Version, ClockTemplateVersionId = version.Id,
            StartEventRef = reference, StartLocalDate = startLocal, SiteTzId = zone, SecondInputLocalDate = second, DueLocalDate = due.DueLocalDate, DueAt = due.DueAt,
            CapLocalDate = due.Cap, Explanation = Explain(due), LinkIndex = link, ChainParentClockId = parent, Regulated = template.Regulated, DeadlineStatus = DS.Running,
            EarliestCloseAt = earliest, EarlyCloseMode = mode, SourceRunId = sourceRunId, LateEntry = now - startAt > lateAfter, ChainDepth = depth, CreatedAt = now,
            // Run 14 R1 (RR14, F1302): a provisional clock is marked at insert (the M225 guard never lets the mark change afterwards)
            Provisional = provisional, ProvisionalState = provisional ? ProvisionalClockValues.Provisional : null,
            Variant = variant, LateDiscovered = lateDiscovered, // Run 14 R4 (M237): written at insert (late_discovered never changes)
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStarted, WorkEntityTypes.Clock, row.Id, null,
            new
            {
                work_order_id = s.WorkOrderId, number = s.Number, kind = Kind, template_id = template.Id, template_code = template.Code, version = version.Version, version_id = version.Id,
                start_event_ref = reference, started_at = startAt, start_local_date = startLocal, site_tz_id = zone, due_local_date = due.DueLocalDate, due_at = due.DueAt,
                cap_local_date = due.Cap, link_index = link, chain_parent_clock_id = parent, regulated = template.Regulated, subject_kind = s.Kind, subject_id = s.SubjectId,
                site_id = s.SiteId, source_run_id = sourceRunId, chain_depth = depth, late_entry = row.LateEntry, earliest_close_at = earliest, early_close_mode = mode,
                variant, late_discovered = lateDiscovered, second_input_local_date = second,
            }, null, SiteId: s.SiteId), ct);
        return row;
    }

    // ------------------------------------------------------------------------------------------------ minimum wait (PEN-03)

    /// <summary>PEN-03: before earliest_close_at a block-mode clock is refused 409; a reason-mode clock needs a reason of early_close_reason_min_length. True = an early close.</summary>
    private async Task<bool> EnsureMinimumWaitAsync(WorkOrderClock c, string reason, CancellationToken ct)
    {
        if (c.EarliestCloseAt is not { } e || clock.UtcNow >= e) return false;
        var local = ClockInstantMath.FormatLocal(e, c.SiteTzId!);
        if (c.EarlyCloseMode == ClockEarlyCloseModes.Block) throw new CodedException(409, ClockRun9Codes.MinWaitNotElapsed, $"This clock cannot be closed before {local}.");
        var min = await rules.IntAsync(ClockRun9RuleKeys.ClockRuleSet, ClockRun9RuleKeys.EarlyCloseReasonMinLength, ct);
        if (reason.Length < min) throw new ValidationException("reasonText", $"Give a reason of at least {min} characters to close this clock before {local}.");
        return true;
    }

    /// <summary>PEN-03-AC3: an order cannot be cancelled or declined while one of its clocks is inside a block-mode minimum wait (409 naming the clock and the time).</summary>
    private void EnsureNoBlockedWait(IEnumerable<WorkOrderClock> open, string verb)
    {
        var now = clock.UtcNow;
        foreach (var c in open)
        {
            if (c.EarlyCloseMode == ClockEarlyCloseModes.Block && c.EarliestCloseAt is { } e && now < e)
            {
                throw new CodedException(409, ClockRun9Codes.MinWaitNotElapsed,
                    $"The work order cannot be {verb} yet: clock {c.Id} cannot be closed before {ClockInstantMath.FormatLocal(e, c.SiteTzId!)}.");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ pause and resume (PEN-04)

    /// <summary>PEN-04: pause by a person (work-order route: work_orders.approve at the order's site; instance route: clocks.administer at the clock's site).</summary>
    public async Task<DeadlineClockView> PauseAsync(Guid? workOrderId, Guid clockId, PauseClockRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site) = await ForPauseAsync(workOrderId, clockId, ct);
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended)) throw new CodedException(409, ClockCodes.InvalidTransition, "Only a running clock can be paused.");
        if (!v.PauseAllowed) throw new CodedException(409, ClockRun9Codes.PauseNotAllowed, "This clock's rule does not allow a pause.");
        var reason = Clean(req.Reason);
        if (reason is null && v.PauseReasonRequired) throw new ValidationException("reason", "A reason is required to pause this clock.");
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        await PauseCoreAsync(c, site, ClockPauseKinds.User, access.ActorId, ClockPauseKinds.User, clock.UtcNow, reason, null, ct);
        return await ViewOfAsync(c.Id, ct);
    }

    /// <summary>PEN-04: resume by a person (same permissions as the pause).</summary>
    public async Task<DeadlineClockView> ResumeAsync(Guid? workOrderId, Guid clockId, PauseClockRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site) = await ForPauseAsync(workOrderId, clockId, ct);
        if (c.DeadlineStatus != ClockPauseStatus.Paused) throw new CodedException(409, ClockCodes.InvalidTransition, "Only a paused clock can be resumed.");
        var reason = Clean(req.Reason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        await ResumeCoreAsync(c, site, access.ActorId, ClockPauseKinds.User, clock.UtcNow, reason, null, ct);
        return await ViewOfAsync(c.Id, ct);
    }

    /// <summary>PEN-04-AC6 (event starter): pause on a pack event, as the system job; false when the clock is not running (nothing changes).</summary>
    internal async Task<bool> PauseFromEventAsync(Guid clockId, DateTimeOffset occurredAt, string eventRef, string? reason, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended)) return false;
        var (site, _) = await SiteAndNumberAsync(c, ct);
        var at = c.StartedAt is { } started && occurredAt < started ? started : occurredAt;
        await PauseCoreAsync(c, site, ClockPauseKinds.Event, SystemActor.Id, ClockPauseKinds.SystemJob, at, Bounded(reason), eventRef, ct);
        return true;
    }

    /// <summary>PEN-04-AC6 (event starter): resume on a pack event, as the system job; false when the clock is not paused.</summary>
    internal async Task<bool> ResumeFromEventAsync(Guid clockId, DateTimeOffset occurredAt, string eventRef, string? reason, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == clockId, ct);
        if (c.DeadlineStatus != ClockPauseStatus.Paused) return false;
        var (site, _) = await SiteAndNumberAsync(c, ct);
        await ResumeCoreAsync(c, site, SystemActor.Id, ClockPauseKinds.SystemJob, occurredAt, Bounded(reason), eventRef, ct);
        return true;
    }

    private async Task PauseCoreAsync(WorkOrderClock c, Guid site, string kind, Guid by, string byKind, DateTimeOffset at, string? reason, string? eventRef, CancellationToken ct)
    {
        var p = new WorkOrderClockPause
        {
            Id = Ids.New(), ClockId = c.Id, PauseKind = kind, PauseEventRef = eventRef, Reason = reason, PausedBy = by, PausedByKind = byKind, PausedAt = at,
            DueBefore = c.DueLocalDate, DueAtBefore = c.DueAt,
        };
        var old = c.DeadlineStatus;
        c.DeadlineStatus = ClockPauseStatus.Paused;
        db.Add(p);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockPaused, ClockRun9EntityTypes.Pause, p.Id, new { status = old, due_local_date = c.DueLocalDate, due_at = c.DueAt },
            new
            {
                clock_id = c.Id, work_order_id = c.WorkOrderId, kind = Kind, status = ClockPauseStatus.Paused, pause_kind = kind, paused_at = at, paused_by_kind = byKind,
                pause_event_ref = eventRef, due_local_date = c.DueLocalDate, due_at = c.DueAt, regulated = c.Regulated,
            }, reason, SiteId: site), ct);
    }

    private async Task ResumeCoreAsync(WorkOrderClock c, Guid site, Guid by, string byKind, DateTimeOffset at, string? reason, string? eventRef, CancellationToken ct)
    {
        var p = await db.Set<WorkOrderClockPause>().SingleOrDefaultAsync(x => x.ClockId == c.Id && x.ResumedAt == null, ct)
                ?? throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has no open pause.");
        if (at < p.PausedAt) at = p.PausedAt;
        var zone = c.SiteTzId!;
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
        var pauseLocal = SiteDateMath.ToSiteLocalDate(p.PausedAt, zone);
        var resumeLocal = SiteDateMath.ToSiteLocalDate(at, zone);
        var span = resumeLocal.DayNumber - pauseLocal.DayNumber;
        var oldDue = c.DueLocalDate!.Value;
        var oldAt = c.DueAt;
        string line;
        if (c.DueAt is { } dueAt)
        {
            var newAt = ClockInstantMath.ShiftInstant(dueAt, p.PausedAt, at);
            c.DueAt = newAt;
            c.DueLocalDate = SiteDateMath.ToSiteLocalDate(newAt, zone);
            var paused = (at - p.PausedAt).TotalHours.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            line = $"Paused {paused} hours ({ClockInstantMath.FormatLocal(p.PausedAt, zone)} to {ClockInstantMath.FormatLocal(at, zone)}); due moved from "
                   + $"{ClockInstantMath.FormatLocal(dueAt, zone)} to {ClockInstantMath.FormatLocal(newAt, zone)}";
        }
        else
        {
            var cap = c.CapLocalDate;
            var newDue = ClockInstantMath.ShiftDays(oldDue, pauseLocal, resumeLocal, cap, v.PauseExtendsCap);
            var unbounded = ClockInstantMath.ShiftDays(oldDue, pauseLocal, resumeLocal, null, false);
            if (v.PauseExtendsCap && cap is { } moved) c.CapLocalDate = moved.AddDays(span);
            c.DueLocalDate = newDue;
            line = $"Paused {span} days ({Day(pauseLocal)} to {Day(resumeLocal)}); due moved from {Day(oldDue)} to {Day(newDue)}"
                   + (unbounded > newDue && c.CapLocalDate is { } capNow ? $"; the cap {Day(capNow)} wins (a pause does not extend the cap)" : string.Empty);
        }

        p.ResumedAt = at;
        p.ResumedBy = by;
        p.ResumedByKind = byKind;
        p.ResumeEventRef = eventRef;
        p.EndKind = ClockPauseEnds.Resume;
        p.DaysShifted = c.DueLocalDate!.Value.DayNumber - oldDue.DayNumber;
        p.DueAfter = c.DueLocalDate;
        p.DueAtAfter = c.DueAt;
        c.PausedTotalDays += c.DueAt is null ? p.DaysShifted.Value : span; // R1-FIX CR8: a day clock adds the real due shift (the cap may have limited it)
        c.DeadlineStatus = await db.Set<WorkOrderClockExtension>().AnyAsync(e => e.ClockId == c.Id && (e.Status == ES.Approved || e.Status == ES.Recorded), ct) ? DS.Extended : DS.Running; // Run 14 R4: a recorded extension too
        AppendLine(c, line);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockResumed, ClockRun9EntityTypes.Pause, p.Id,
            new { status = ClockPauseStatus.Paused, due_local_date = oldDue, due_at = oldAt },
            new
            {
                clock_id = c.Id, work_order_id = c.WorkOrderId, kind = Kind, status = c.DeadlineStatus, resumed_at = at, resumed_by_kind = byKind, resume_event_ref = eventRef,
                due_local_date = c.DueLocalDate, due_at = c.DueAt, cap_local_date = c.CapLocalDate, days_shifted = p.DaysShifted, paused_days = span,
            }, reason, SiteId: site), ct);
    }

    /// <summary>A close (by a person, the order's close, cancel or decline) of a paused clock ends its open pause "closed" (one update, PEN-04 state table).</summary>
    private async Task EndOpenPauseAsync(WorkOrderClock c, DateTimeOffset at, CancellationToken ct)
    {
        var p = await db.Set<WorkOrderClockPause>().SingleOrDefaultAsync(x => x.ClockId == c.Id && x.ResumedAt == null, ct);
        if (p is null) return;
        var end = at < p.PausedAt ? p.PausedAt : at;
        p.ResumedAt = end;
        p.ResumedBy = access.ActorId;
        p.ResumedByKind = access.IsSystem ? ClockPauseKinds.SystemJob : ClockPauseKinds.User;
        p.EndKind = ClockPauseEnds.Closed;
        c.PausedTotalDays += SiteDateMath.ToSiteLocalDate(end, c.SiteTzId!).DayNumber - SiteDateMath.ToSiteLocalDate(p.PausedAt, c.SiteTzId!).DayNumber;
    }

    private async Task<(WorkOrderClock C, Guid Site)> ForPauseAsync(Guid? workOrderId, Guid clockId, CancellationToken ct)
    {
        if (workOrderId is { } wo)
        {
            var (w, c) = await ClockAsync(wo, clockId, ct, track: true);
            await access.EnsureAsync(Areas.WorkOrders, Actions.Approve, w.SiteId, "You cannot pause or resume clocks at this site.", ct);
            return (c, w.SiteId);
        }

        var (row, site) = await InstanceRowAsync(clockId, true, ct);
        // R1X_D: a work-order clock is paused and resumed through its work order only; on the instance route it answers like an unknown clock id
        if (row.WorkOrderId is not null) throw new NotFoundException(ClockEntity);
        await access.EnsureAsync(Areas.Clocks, Actions.Administer, site, "You cannot pause or resume clocks at this site.", ct);
        return (row, site);
    }

    // ------------------------------------------------------------------------------------------------ version change (PEN-05, D5)

    public async Task<ClockVersionChangeView> ProposeVersionChangeAsync(Guid clockId, ProposeClockVersionChange req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site) = await InstanceRowAsync(clockId, false, ct);
        await access.EnsureAsync(Areas.Clocks, Actions.Administer, site, "You cannot change the version of clocks at this site.", ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        var reason = Clean(req.Reason);
        var errors = new Dictionary<string, string[]>();
        if (req.ToVersionId is null) errors["toVersionId"] = ["Choose the version to move the clock to."];
        if (reason is null) errors["reason"] = ["Say why the clock should move to another version."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var target = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == req.ToVersionId && v.TemplateId == c.ClockTemplateId, ct)
                     ?? throw new ValidationException("toVersionId", "Choose a version of this clock's template.");
        if (target.Id == c.ClockTemplateVersionId) throw new ValidationException("toVersionId", "The clock already runs under this version.");
        if (await db.Set<WorkOrderClockVersionChange>().AnyAsync(x => x.ClockId == c.Id && x.State == VS.Proposed, ct))
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock already has a version change waiting for a decision.");
        }

        // conservative (as CR-15 for corrections): a clock with an approved or pending extension keeps its version (the recompute would drop the decided due)
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct))
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has an approved or pending extension; it keeps its version.");
        }

        // R-FIX2 CR-d: the proposal states the due the approval would set (the same helper, keeping the clock's pauses)
        var due = await DueWithPausesAsync(c, target, c.StartedAt!.Value, c.StartLocalDate!.Value, site, ct);
        var shortens = due.DueAt is { } after && c.DueAt is { } before ? after < before : due.DueLocalDate < c.DueLocalDate!.Value;
        var row = new WorkOrderClockVersionChange
        {
            Id = Ids.New(), ClockId = c.Id, FromVersionId = c.ClockTemplateVersionId!.Value, ToVersionId = target.Id, ProposedBy = access.ActorId, ProposedAt = clock.UtcNow,
            Reason = reason!, DueBefore = c.DueLocalDate!.Value, DueAfter = due.DueLocalDate, DueAtBefore = c.DueAt, DueAtAfter = due.DueAt, Shortens = shortens, State = VS.Proposed,
        };
        db.Add(row);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.VersionChangeProposed, ClockRun9EntityTypes.VersionChange, row.Id, null,
            new
            {
                clock_id = c.Id, work_order_id = c.WorkOrderId, from_version = c.ClockTemplateVersion, from_version_id = row.FromVersionId, to_version = target.Version, to_version_id = target.Id,
                due_before = row.DueBefore, due_after = row.DueAfter, due_at_before = row.DueAtBefore, due_at_after = row.DueAtAfter, shortens,
            }, reason, SiteId: site), ct);
        return (await ChangeViewsAsync([row.Id], ct)).Single();
    }

    public async Task<ClockVersionChangeView> ApproveVersionChangeAsync(Guid changeId, DecideClockVersionChange req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var ch = await db.Set<WorkOrderClockVersionChange>().SingleOrDefaultAsync(x => x.Id == changeId, ct) ?? throw new NotFoundException(VersionChangeEntity);
        var (c, site) = await InstanceRowAsync(ch.ClockId, true, ct, VersionChangeEntity);
        await EnsureVersionDeciderAsync(c.Id, site, ct);
        if (ch.State != VS.Proposed) throw new CodedException(409, ClockCodes.InvalidTransition, "This version change was already decided.");
        if (ch.ProposedBy == access.ActorId) throw new CodedException(403, SeparationOfDuties.Code, "You proposed this change; another administrator must approve it.");
        var note = Clean(req.Note);
        if (note is { Length: > ReasonMax }) throw new ValidationException("note", $"Keep the note to {ReasonMax} characters.");
        // R1-FIX CR10: "shortens" is recomputed at the approval against the CURRENT due (the due may have moved since the proposal, by a pause)
        var target = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(v => v.Id == ch.ToVersionId, ct);
        var due = await DueWithPausesAsync(c, target, c.StartedAt!.Value, c.StartLocalDate!.Value, site, ct);
        var shortens = due.DueAt is { } after && c.DueAt is { } before ? after < before : due.DueLocalDate < c.DueLocalDate!.Value;
        if (shortens && req.AcceptShortening != true) throw new ValidationException("acceptShortening", "This change shortens the deadline; confirm with accept_shortening and a note.");
        if (shortens && note is null) throw new ValidationException("note", "This change shortens the deadline; give the note that confirms it.");
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        // R1-FIX CR10: the proposal's extension guard is repeated (an extension requested or approved after the proposal keeps the version)
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct))
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has an approved or pending extension; it keeps its version.");
        }

        var fromVersion = c.ClockTemplateVersion;
        due.Lines.Insert(0, $"Template version {target.Version} by an approved version change (was version {fromVersion}, started {Day(c.StartLocalDate!.Value)})");
        var old = new { version = fromVersion, version_id = c.ClockTemplateVersionId, due_local_date = c.DueLocalDate, due_at = c.DueAt, cap_local_date = c.CapLocalDate, status = c.DeadlineStatus };
        ch.State = VS.Approved;
        ch.DecidedBy = access.ActorId;
        ch.DecidedAt = clock.UtcNow;
        ch.DecisionNote = note;
        c.ClockTemplateVersionId = target.Id;
        c.ClockTemplateVersion = target.Version;
        c.DueLocalDate = due.DueLocalDate;
        c.DueAt = due.DueAt;
        c.CapLocalDate = due.Cap;
        c.Explanation = Explain(due);
        c.EarliestCloseAt = target.MinWaitLength is { } wait && target.MinWaitUnit is { } unit && target.EarlyClose is not null
            ? ClockInstantMath.EarliestClose(c.StartedAt!.Value, wait, unit, c.SiteTzId!) : null;
        c.EarlyCloseMode = c.EarliestCloseAt is null ? null : target.EarlyClose;
        c.LastWarnedThreshold = null;
        c.LastWarnedHours = null;
        // Run 9 Gate 4 L2 (K763, Orchestrator ruling): a breached clock stays breached through an approved version change, even one that
        // lengthens the due date; breached_at is kept (the breach is a recorded fact, still counted by cmp.clock_breaches)
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.VersionChangeApproved, ClockRun9EntityTypes.VersionChange, ch.Id, new { state = VS.Proposed },
            new { state = VS.Approved, clock_id = c.Id, proposed_by = ch.ProposedBy, accept_shortening = shortens, to_version = target.Version, due_after = c.DueLocalDate, due_at_after = c.DueAt },
            note, SiteId: site), ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.Clock, c.Id, old,
            new
            {
                action = "version_migrated", change_id = ch.Id, work_order_id = c.WorkOrderId, version = target.Version, version_id = target.Id, due_local_date = c.DueLocalDate,
                due_at = c.DueAt, cap_local_date = c.CapLocalDate, status = c.DeadlineStatus, shortens,
            }, note ?? ch.Reason, SiteId: site), ct);
        return (await ChangeViewsAsync([ch.Id], ct)).Single();
    }

    /// <summary>
    /// Run 14 R7 (REF-73, ruling F1465: additive, RS roles): who decides a version change (approve or reject): clocks.administer at the clock's
    /// site as built, or the governance migration_verb of a review-task clock (refrigerant.approve_migration, pack data). The proposer still
    /// never decides (separation of duties, below).
    /// </summary>
    private async Task EnsureVersionDeciderAsync(Guid clockId, Guid site, CancellationToken ct)
    {
        if (await GovernanceOfAsync(clockId, ct) is { MigrationVerb: { } verb } && verb.IndexOf('.', StringComparison.Ordinal) is var dot && dot > 0 && dot < verb.Length - 1
            && await access.HasForSiteAsync(verb[..dot], verb[(dot + 1)..], site, ct))
            return;
        await access.EnsureAsync(Areas.Clocks, Actions.Administer, site, "You cannot decide version changes of clocks at this site.", ct);
    }

    public async Task<ClockVersionChangeView> RejectVersionChangeAsync(Guid changeId, DecideClockVersionChange req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var ch = await db.Set<WorkOrderClockVersionChange>().SingleOrDefaultAsync(x => x.Id == changeId, ct) ?? throw new NotFoundException(VersionChangeEntity);
        var (c, site) = await InstanceRowAsync(ch.ClockId, false, ct, VersionChangeEntity);
        await EnsureVersionDeciderAsync(c.Id, site, ct);
        if (ch.State != VS.Proposed) throw new CodedException(409, ClockCodes.InvalidTransition, "This version change was already decided.");
        if (ch.ProposedBy == access.ActorId) throw new CodedException(403, SeparationOfDuties.Code, "You proposed this change; another administrator must decide it.");
        var note = Clean(req.Note);
        if (note is null) throw new ValidationException("note", "Say why the version change is rejected.");
        if (note.Length > ReasonMax) throw new ValidationException("note", $"Keep the note to {ReasonMax} characters.");
        ch.State = VS.Rejected;
        ch.DecidedBy = access.ActorId;
        ch.DecidedAt = clock.UtcNow;
        ch.DecisionNote = note;
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.VersionChangeRejected, ClockRun9EntityTypes.VersionChange, ch.Id, new { state = VS.Proposed },
            new { state = VS.Rejected, clock_id = c.Id, proposed_by = ch.ProposedBy, version = c.ClockTemplateVersion }, note, SiteId: site), ct);
        return (await ChangeViewsAsync([ch.Id], ct)).Single();
    }

    /// <summary>GET /clocks/version-changes: the changes of clocks at the caller's visible sites (newest first).</summary>
    public async Task<IReadOnlyList<ClockVersionChangeView>> ListVersionChangesAsync(string? state, CancellationToken ct = default)
    {
        var visible = await VisibleClockIdsAsync(ct);
        var q = db.Set<WorkOrderClockVersionChange>().AsNoTracking().Where(x => visible.Contains(x.ClockId));
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.State == state.Trim());
        var ids = await q.OrderByDescending(x => x.ProposedAt).ThenByDescending(x => x.Id).Take(InstanceListMax).Select(x => x.Id).ToListAsync(ct);
        return await ChangeViewsAsync(ids, ct);
    }

    private async Task<IReadOnlyList<ClockVersionChangeView>> ChangeViewsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderClockVersionChange>().AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
        var versionIds = rows.Select(r => r.FromVersionId).Concat(rows.Select(r => r.ToVersionId)).Distinct().ToList();
        var numbers = await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Version, ct);
        var clockIds = rows.Select(r => r.ClockId).Distinct().ToList();
        var orders = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => clockIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.WorkOrderId, ct);
        var userIds = rows.Select(r => r.ProposedBy).Concat(rows.Where(r => r.DecidedBy != null).Select(r => r.DecidedBy!.Value)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var byId = rows.ToDictionary(r => r.Id);
        return ids.Where(byId.ContainsKey).Select(id => byId[id]).Select(r => new ClockVersionChangeView(r.Id, r.ClockId, orders.GetValueOrDefault(r.ClockId), r.FromVersionId,
            numbers.GetValueOrDefault(r.FromVersionId), r.ToVersionId, numbers.GetValueOrDefault(r.ToVersionId), r.State, r.Shortens, r.DueBefore, r.DueAfter, r.DueAtBefore, r.DueAtAfter,
            r.Reason, r.ProposedBy, names.GetValueOrDefault(r.ProposedBy), r.ProposedAt, r.DecidedBy, r.DecidedBy is { } d ? names.GetValueOrDefault(d) : null, r.DecidedAt,
            r.DecisionNote)).ToList();
    }

    // ------------------------------------------------------------------------------------------------ clock instances (any subject)

    public async Task<DeadlineClockView> GetInstanceAsync(Guid clockId, CancellationToken ct = default)
    {
        var (c, _) = await InstanceRowAsync(clockId, false, ct);
        return (await ViewsOfAsync([c], ct)).Single();
    }

    /// <summary>GET /clocks/instances: deadline clocks at the caller's visible sites, filtered by source run, state and subject kind (newest first, bounded).</summary>
    public async Task<IReadOnlyList<DeadlineClockView>> ListInstancesAsync(Guid? sourceRunId, string? state, string? subjectKind, CancellationToken ct = default)
    {
        var visible = await VisibleClockIdsAsync(ct);
        var q = db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.RuleType == Kind && visible.Contains(c.Id));
        if (sourceRunId is { } run) q = q.Where(c => c.SourceRunId == run);
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(c => c.DeadlineStatus == state.Trim());
        if (!string.IsNullOrWhiteSpace(subjectKind)) q = q.Where(c => c.SubjectKind == subjectKind.Trim());
        var rows = await q.OrderByDescending(c => c.StartedAt).ThenByDescending(c => c.Id).Take(InstanceListMax).ToListAsync(ct);
        return await ViewsOfAsync(rows, ct);
    }

    /// <summary>The deadline clocks at the sites where the caller may view clocks (and work orders, for a work-order clock); null-free (an empty list for no site).</summary>
    private async Task<IQueryable<Guid>> VisibleClockIdsAsync(CancellationToken ct)
    {
        var clockSites = await access.SitesAsync(Areas.Clocks, Actions.View, ct);
        var orderSites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var q = from c in db.Set<WorkOrderClock>().AsNoTracking()
                where c.RuleType == Kind
                join w in db.Set<WorkOrder>().AsNoTracking() on c.WorkOrderId equals (Guid?)w.Id into g
                from w in g.DefaultIfEmpty()
                select new { c.Id, IsOrder = c.WorkOrderId != null, Site = c.WorkOrderId != null ? (Guid?)w.SiteId : c.SiteId };
        if (clockSites is not null)
        {
            var cs = clockSites.ToList();
            q = q.Where(x => x.Site != null && cs.Contains(x.Site.Value));
        }

        if (orderSites is not null)
        {
            var os = orderSites.ToList();
            q = q.Where(x => !x.IsOrder || (x.Site != null && os.Contains(x.Site.Value)));
        }

        return q.Select(x => x.Id);
    }

    /// <summary>A deadline clock by id with its site; 404 (the body of an unknown id) when the caller may not view clocks (and work orders) at that site.</summary>
    private async Task<(WorkOrderClock C, Guid Site)> InstanceRowAsync(Guid clockId, bool track, CancellationToken ct, string entity = ClockEntity)
    {
        var q = track ? db.Set<WorkOrderClock>() : db.Set<WorkOrderClock>().AsNoTracking();
        var c = await q.SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind, ct) ?? throw new NotFoundException(entity);
        var (site, _) = await SiteAndNumberAsync(c, ct);
        await access.EnsureVisibleAsync(Areas.Clocks, site, entity, ct);
        if (c.WorkOrderId is not null) await access.EnsureVisibleAsync(Areas.WorkOrders, site, entity, ct);
        return (c, site);
    }

    private async Task<(Guid Site, string? Number)> SiteAndNumberAsync(WorkOrderClock c, CancellationToken ct)
    {
        if (c.WorkOrderId is { } wo)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().Where(o => o.Id == wo).Select(o => new { o.SiteId, o.Number }).SingleAsync(ct);
            return (w.SiteId, w.Number);
        }

        return (c.SiteId ?? throw new InvalidOperationException("A clock without a work order names its site."), null);
    }

    // ------------------------------------------------------------------------------------------------ event starter paths (K505)

    /// <summary>
    /// K505: the event starter's start (system job, no user permission check, idempotent by the start key: a replay or a second worker finds
    /// the existing clock). Returns the clock and whether it was created now.
    /// </summary>
    internal async Task<(Guid ClockId, bool Created)> StartFromEventAsync(ClockSubject s, Guid templateId, DateTimeOffset startAt, string reference, Guid? sourceRunId, short depth,
        CancellationToken ct, DateOnly? startLocalDate = null, string? siteTzId = null, DateOnly? second = null, string? variant = null, bool lateDiscovered = false)
    {
        var q = db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.RuleType == Kind && c.ClockTemplateId == templateId && c.StartEventRef == reference && c.LinkIndex == 0);
        q = s.WorkOrderId is { } wo ? q.Where(c => c.WorkOrderId == wo) : q.Where(c => c.SubjectKind == s.Kind && c.SubjectId == s.SubjectId);
        var existing = await q.Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id) return (id, false);
        var row = await CreateClockAsync(s, templateId, startAt, reference, second, 0, null, sourceRunId, depth, ct, startLocalDate, siteTzId, variant, lateDiscovered);
        return (row.Id, true);
    }

    /// <summary>PEN-09-AC5 (earliest wins): an earlier event of an open work-order clock corrects its start through the correction path (system job). False when not applicable.</summary>
    internal async Task<bool> CorrectFromEventAsync(Guid clockId, DateTimeOffset earlierStart, string eventRef, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == clockId, ct);
        if (c.WorkOrderId is not { } wo || c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached) || c.StartedAt is not { } started || earlierStart >= started) return false;
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct)) return false;
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == wo, ct);
        await CorrectCoreAsync(w, c, earlierStart, $"An earlier start event was recorded late ({eventRef}); earliest event wins", SystemActor.Id, ct);
        return true;
    }

    /// <summary>PEN-09-AC4: the open clocks of a superseded source run that no longer crosses get one explanation line (never closed automatically), audited.</summary>
    internal async Task<bool> NoteSourceSupersededAsync(Guid clockId, Guid newRunId, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return false;
        var line = $"Source run superseded by {newRunId}; the result no longer exceeds the limit; review and close with a reason if not needed";
        if (ReadExplanation(c.Explanation)?.Lines.Contains(line) == true) return false;
        AppendLine(c, line);
        await SaveOrConflictAsync(ct);
        var (site, _) = await SiteAndNumberAsync(c, ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.Clock, c.Id, new { source_run_id = c.SourceRunId },
            new { action = "source_superseded", superseded_by_run_id = newRunId, work_order_id = c.WorkOrderId, status = c.DeadlineStatus, due_local_date = c.DueLocalDate, due_at = c.DueAt },
            null, SiteId: site), ct);
        return true;
    }

    // ------------------------------------------------------------------------------------------------ subject clock paths (PEN-10 review tasks)

    /// <summary>
    /// PEN-10: the due clock of a record that is not a work order (a review task), started through the K505 path (idempotent by the start key);
    /// the caller (ReviewTaskService) has checked the reviews permission. Returns the clock id.
    /// </summary>
    internal async Task<Guid> StartSubjectClockAsync(string subjectKind, Guid subjectId, Guid siteId, string clockTemplateCode, DateTimeOffset startAt, string reference,
        CancellationToken ct, SubjectClockStart? start = null)
    {
        var templateId = await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.Code == clockTemplateCode).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct)
                         ?? throw new ValidationException("clockTemplateCode", "The review's clock template was not found.");
        // Run 14 R3 (RR12, H4): a review-task clock started from an event carries the event's start key, source run and chain depth and the start's
        // local date and zone (the event starter's hosted start); otherwise the review's own key
        var (id, _) = await StartFromEventAsync(new ClockSubject(subjectKind, null, subjectId, siteId, null), templateId, startAt, start?.Reference ?? reference, start?.SourceRunId,
            start?.Depth ?? 0, ct, start?.StartLocalDate, start?.SiteTzId, start?.SecondInputLocalDate, start?.Variant, start?.LateDiscovered ?? false);
        return id;
    }

    /// <summary>
    /// Run 12 R2 (S17 d i, SAF-50, F670): the minimum-wait clock of a permit, created once when the permit's anchor field is recorded: subject
    /// permit, the permit's site, started at the anchor, earliest close = anchor + the version's minimum wait, early close mode of the version
    /// (PEN-03 data). No template, version or due (rule type minutes, M121): the response-clock state machine never runs on it (state stays
    /// not_started) and no breach sweep reads it. ux_work_order_clock_permit_wait keeps one per permit. Audited workorders.clock.started.
    /// Static (no DeadlineClocks instance): the permit core calls it in its own unit of work without taking the clock service's dependency graph.
    /// </summary>
    internal static async Task<Guid> StartPermitWaitClockAsync(AppDbContext db, IAuditWriter audit, Guid permitId, Guid siteId, DateTimeOffset anchorAt, DateTimeOffset earliestCloseAt, string earlyCloseMode,
        string reference, CancellationToken ct)
    {
        var zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == siteId).Select(x => x.TimeZone).SingleAsync(ct);
        var row = new WorkOrderClock
        {
            Id = Ids.New(), WorkOrderId = null, SubjectKind = ClockSubjectKinds.Permit, SubjectId = permitId, SiteId = siteId, RuleType = "minutes", Parameters = "{}",
            StartedAt = anchorAt, StartEventRef = reference, SiteTzId = zone, EarliestCloseAt = earliestCloseAt, EarlyCloseMode = earlyCloseMode,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStarted, WorkEntityTypes.Clock, row.Id, null,
            new
            {
                kind = "minimum_wait", subject_kind = ClockSubjectKinds.Permit, subject_id = permitId, site_id = siteId, started_at = anchorAt, start_event_ref = reference,
                site_tz_id = zone, earliest_close_at = earliestCloseAt, early_close_mode = earlyCloseMode,
            }, null, SiteId: siteId), ct);
        return row.Id;
    }

    /// <summary>A subject clock (no work order) by id, tracked; 404 when it is not one.</summary>
    private async Task<WorkOrderClock> SubjectClockAsync(Guid clockId, CancellationToken ct) =>
        await db.Set<WorkOrderClock>().SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind && x.WorkOrderId == null, ct) ?? throw new NotFoundException(ClockEntity);

    /// <summary>PEN-10-AC3: an extension request on a subject clock (the DC3 core; the cap counts from the original due).</summary>
    internal async Task<WorkOrderClockExtension> RequestSubjectExtensionAsync(Guid clockId, RequestClockExtension req, CancellationToken ct)
    {
        var c = await SubjectClockAsync(clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        return await RequestExtensionCoreAsync(c, null, c.SiteId!.Value, req, ct);
    }

    /// <summary>PEN-10-AC3: the decision on a subject clock's extension (the DC4 core; never the requester).</summary>
    internal async Task<WorkOrderClockExtension> DecideSubjectExtensionAsync(Guid clockId, Guid extensionId, DecideClockExtension req, CancellationToken ct)
    {
        var c = await SubjectClockAsync(clockId, ct);
        return await DecideExtensionCoreAsync(c, null, c.SiteId!.Value, extensionId, req, ct);
    }

    /// <summary>PEN-10-AC7: the subject clock is satisfied (the DC6 core); a clock already stopped is left as it is.</summary>
    internal async Task SatisfySubjectClockAsync(Guid clockId, DateTimeOffset at, CancellationToken ct)
    {
        var c = await SubjectClockAsync(clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return;
        await SatisfyCoreAsync(c, null, c.SiteId!.Value, at, ct);
    }

    /// <summary>
    /// Run 13 R1 (FL5, FLT-17 AC3): a disposal decision closes the clock (subject or order clock) with its reason, inside the dispose transaction
    /// (DC8 core: the minimum wait rule still applies). A clock already stopped is left as it is.
    /// </summary>
    internal async Task CloseForDecisionAsync(Guid clockId, Guid? workOrderId, string reason, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind, ct) ?? throw new NotFoundException(ClockEntity);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return;
        var siteId = c.SiteId ?? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == workOrderId).Select(w => w.SiteId).SingleAsync(ct);
        await CloseCoreAsync(c, workOrderId, siteId, reason, ct);
    }

    /// <summary>PEN-10-AC8: the subject clock is closed with the reason (the DC8 core); a clock already stopped is left as it is.</summary>
    internal async Task CloseSubjectClockAsync(Guid clockId, string reason, CancellationToken ct)
    {
        var c = await SubjectClockAsync(clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return;
        await CloseCoreAsync(c, null, c.SiteId!.Value, reason, ct);
    }

    /// <summary>The subject clocks' due and status for the review queue (late = breached, or past its due in its zone).</summary>
    internal async Task<Dictionary<Guid, (DateOnly? DueLocalDate, DateTimeOffset? DueAt, string? Status, bool Late)>> SubjectClockStatesAsync(IReadOnlyCollection<Guid> clockIds,
        CancellationToken ct)
    {
        var rows = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => clockIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DueLocalDate, c.DueAt, c.DeadlineStatus, c.SiteTzId }).ToListAsync(ct);
        var now = clock.UtcNow;
        return rows.ToDictionary(r => r.Id, r =>
        {
            var open = r.DeadlineStatus is DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused;
            var late = r.DeadlineStatus == DS.Breached
                       || (open && r.DeadlineStatus != ClockPauseStatus.Paused
                           && (r.DueAt is { } at ? now > at : r.DueLocalDate is { } d && r.SiteTzId is { } z && SiteDateMath.Today(clock, z) > d));
            return (r.DueLocalDate, r.DueAt, r.DeadlineStatus, late);
        });
    }

    // ------------------------------------------------------------------------------------------------ views

    private Task<List<DeadlineClockView>> ViewsAsync(Guid workOrderId, CancellationToken ct) =>
        ViewsQueryAsync(db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.WorkOrderId == workOrderId && c.RuleType == Kind), ct);

    private async Task<List<DeadlineClockView>> ViewsQueryAsync(IQueryable<WorkOrderClock> q, CancellationToken ct) =>
        await ViewsOfAsync(await q.OrderBy(c => c.StartedAt).ThenBy(c => c.LinkIndex).ToListAsync(ct), ct);

    private async Task<DeadlineClockView> ViewOfAsync(Guid clockId, CancellationToken ct) =>
        (await ViewsOfAsync([await db.Set<WorkOrderClock>().AsNoTracking().SingleAsync(c => c.Id == clockId, ct)], ct)).Single();

    private async Task<List<DeadlineClockView>> ViewsOfAsync(IReadOnlyList<WorkOrderClock> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var templateIds = rows.Select(r => r.ClockTemplateId!.Value).Distinct().ToList();
        var templatesById = await db.Set<ClockTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var versionIds = rows.Select(r => r.ClockTemplateVersionId!.Value).Distinct().ToList();
        var versionsById = await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var extensions = await db.Set<WorkOrderClockExtension>().AsNoTracking().Where(e => ids.Contains(e.ClockId)).OrderBy(e => e.RequestedAt).ToListAsync(ct);
        // Run 14 R4: projected (a subject clock's correction row has no work order, M085; the entity's work order id is never read here)
        var corrections = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(e => ids.Contains(e.ClockId)).OrderBy(e => e.RecordedAt)
            .Select(e => new CorrectionRow(e.Id, e.ClockId, e.OldStartedAt, e.OldStartLocalDate, e.OldDueLocalDate, e.NewStartedAt, e.NewStartLocalDate, e.NewDueLocalDate, e.Reason,
                e.CorrectedBy, e.RecordedAt, e.Kind, e.Cause, e.OldVariant, e.NewVariant)).ToListAsync(ct);
        var pauses = await db.Set<WorkOrderClockPause>().AsNoTracking().Where(p => ids.Contains(p.ClockId)).OrderBy(p => p.PausedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var orderIds = rows.Where(r => r.WorkOrderId != null).Select(r => r.WorkOrderId!.Value).Distinct().ToList();
        var orderSites = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.SiteId, ct);
        var userIds = extensions.Select(e => e.RequestedBy).Concat(extensions.Where(e => e.DecidedBy != null).Select(e => e.DecidedBy!.Value)).Concat(corrections.Select(c => c.CorrectedBy))
            .Concat(pauses.Select(p => p.PausedBy)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var now = clock.UtcNow;
        return rows.Select(r =>
        {
            var t = templatesById[r.ClockTemplateId!.Value];
            var v = versionsById[r.ClockTemplateVersionId!.Value];
            var doc = ReadExplanation(r.Explanation);
            var zone = r.SiteTzId!;
            var open = pauses.LastOrDefault(p => p.ClockId == r.Id && p.ResumedAt == null);
            var at = r.DeadlineStatus == ClockPauseStatus.Paused && open is not null ? open.PausedAt : now; // a paused clock's time stands still
            var today = SiteDateMath.ToSiteLocalDate(at, zone);
            var late = r.SatisfiedAt is { } s && (r.DueAt is { } dueAt ? s > dueAt : SiteDateMath.ToSiteLocalDate(s, zone) > r.DueLocalDate);
            long? remaining = r.DueAt is { } due ? (long)Math.Floor((due - at).TotalSeconds) : null;
            var dueLocal = r.DueAt is { } instant ? ClockInstantMath.FormatLocal(instant, zone) : $"{Day(r.DueLocalDate!.Value)} ({zone})";
            return new DeadlineClockView(r.Id, t.Id, t.Code, t.Name, r.ClockTemplateVersion!.Value, r.StartEventRef!, r.StartedAt!.Value, r.StartLocalDate!.Value, zone,
                r.DueLocalDate!.Value, r.CapLocalDate, r.DeadlineStatus == DS.Extended ? null : doc?.CompleteBefore, r.DeadlineStatus!, r.Regulated, r.LinkIndex, r.ChainParentClockId,
                doc?.Lines ?? [], r.SatisfiedAt, late, r.ClosedReasonText, SiteDateMath.DaysBetween(today, r.DueLocalDate!.Value), r.RowVersion,
                extensions.Where(e => e.ClockId == r.Id).Select(e => new ClockExtensionView(e.Id, e.Status, e.RequestedBy, names.GetValueOrDefault(e.RequestedBy), e.RequestedAt, e.RequestDate,
                    e.NewDueLocalDate, e.Reason, e.DecidedBy, e.DecidedBy is { } d ? names.GetValueOrDefault(d) : null, e.DecidedAt, e.DecisionReason, e.NewDueAt)).ToList(),
                corrections.Where(c => c.ClockId == r.Id).Select(c => new ClockCorrectionView(c.Id, c.OldStartedAt, c.OldStartLocalDate, c.OldDueLocalDate, c.NewStartedAt, c.NewStartLocalDate,
                    c.NewDueLocalDate, c.Reason, c.CorrectedBy, names.GetValueOrDefault(c.CorrectedBy), c.RecordedAt)).ToList(),
                v.Kind, v.Length, v.Unit, v.CapDays, v.FixedMonth, v.FixedDay, // R1c: the panel's Target column reads the clock's own version
                r.DueAt, dueLocal, remaining, r.EarliestCloseAt, r.EarlyCloseMode, r.SubjectKind, r.SubjectId ?? r.WorkOrderId,
                r.SiteId ?? (r.WorkOrderId is { } wo ? orderSites.GetValueOrDefault(wo) : null), r.SourceRunId, r.LateEntry, r.PausedTotalDays,
                pauses.Where(p => p.ClockId == r.Id).Select(p => new ClockPauseView(p.Id, p.PauseKind, p.PauseEventRef, p.Reason, p.PausedBy, names.GetValueOrDefault(p.PausedBy), p.PausedAt,
                    p.ResumedAt, p.EndKind, p.DaysShifted, p.DueBefore, p.DueAfter, p.DueAtBefore, p.DueAtAfter)).ToList(),
                r.WorkOrderId, r.CreatedAt, r.Variant, r.LateDiscovered, r.ClosedReasonKind, r.StartRecordReviewSince, r.SecondInputLocalDate);
        }).ToList();
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>A concurrent second transition (a second pause, resume racing close, a double approval) answers 409 clk_invalid_transition, never a 500.</summary>
    private async Task SaveOrConflictAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock was changed by someone else at the same moment; reload it.");
        }
        catch (DbUpdateException ex) when (Pg(ex) is { SqlState: "23505" or "WW001" or "WW003" })
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock was changed by someone else at the same moment; reload it.");
        }
    }

    internal static Npgsql.PostgresException? Pg(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException p) return p;
        }

        return null;
    }

    private static string? Bounded(string? s) => Clean(s) is { } t ? (t.Length > ReasonMax ? t[..ReasonMax] : t) : null;

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The pause kinds and actor kinds of app.work_order_clock_pause (M085 CHECKs).</summary>
public static class ClockPauseKinds
{
    public const string User = "user";
    public const string Event = "event";
    public const string SystemJob = "system_job";
}

/// <summary>How a pause ended (M085 end_kind).</summary>
public static class ClockPauseEnds
{
    public const string Resume = "resume";
    public const string Closed = "closed";
}

/// <summary>
/// Run 14 R3 (RR12, H4; spec 3.3): how the event starter starts the due clock of a review task it creates from an event: the start key of the
/// event (calc:&lt;root&gt;:&lt;event&gt; or event:...), the source calculation run and chain depth, and the start's site-local date and zone.
/// </summary>
internal sealed record SubjectClockStart(string Reference, Guid? SourceRunId, short Depth, DateOnly? StartLocalDate, string? SiteTzId, DateOnly? SecondInputLocalDate = null,
    string? Variant = null, bool LateDiscovered = false);
