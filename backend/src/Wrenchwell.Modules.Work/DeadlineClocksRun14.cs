using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;
using ES = Wrenchwell.Modules.Work.Contracts.ClockExtensionStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>A correction row as the views read it (projected: a subject clock's row has no work order, M085).</summary>
internal sealed record CorrectionRow(Guid Id, Guid ClockId, DateTimeOffset OldStartedAt, DateOnly OldStartLocalDate, DateOnly OldDueLocalDate, DateTimeOffset NewStartedAt,
    DateOnly NewStartLocalDate, DateOnly NewDueLocalDate, string Reason, Guid CorrectedBy, DateTimeOffset RecordedAt, string Kind, string? Cause, string? OldVariant, string? NewVariant);

/// <summary>
/// Run 14 R4 clock engine hooks of <see cref="DeadlineClocks"/> (Functional Spec Refrigerant R4 sections 3.3, 4.3, 4.8; REF-36, REF-40, REF-46;
/// F1398, F1402): the cores of a person's correction of a subject clock (kinds start, start_record and second_input, idempotent by cause), the
/// variant change (due recomputed with the variant length and the pauses kept, both dues and variants in a correction row), the recorded
/// extension (no approver; on time and within the cap), the start-record review flag, and the not-applicable close. The callers
/// (<see cref="ClockCorrectionService"/>, <see cref="ClockVariantService"/>, <see cref="RecordedClockExtensionService"/>,
/// <see cref="SubjectClockPorts"/>) check the person, the governance verb and visibility first. A correction is always a person's act
/// (corrected_by NOT NULL, F1398). Every change writes its audit row in the caller's transaction.
/// </summary>
public sealed partial class DeadlineClocks
{
    private static readonly ClockGovernanceReader GovernanceReader = new();

    /// <summary>A subject clock (no work order) by id without a visibility check (the caller checks the person first, then visibility); 404 otherwise.</summary>
    internal async Task<WorkOrderClock?> FindSubjectClockAsync(Guid clockId, CancellationToken ct, bool allowOrderClock = false) =>
        await db.Set<WorkOrderClock>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind && (allowOrderClock || x.WorkOrderId == null), ct);

    /// <summary>A visible subject clock, tracked, with its site (404 with the unknown-id body when not visible or a work-order clock).</summary>
    internal async Task<(WorkOrderClock C, Guid Site)> VisibleSubjectClockAsync(Guid clockId, CancellationToken ct, bool allowOrderClock = false)
    {
        var (c, site) = await InstanceRowAsync(clockId, true, ct);
        if (c.WorkOrderId is not null && !allowOrderClock) throw new NotFoundException(ClockEntity);
        return (c, site);
    }

    /// <summary>Run 14 R4 (spec 2.7): the clock_governance of the record type its review task's subject has (null when none).</summary>
    internal Task<ClockGovernance?> GovernanceOfAsync(Guid clockId, CancellationToken ct) => GovernanceReader.OfClockAsync(db, clockId, ct);

    /// <summary>Whether the clock's template version allows no extension (extension_max_count 0).</summary>
    internal async Task<bool> AllowsNoExtensionsAsync(Guid clockId, CancellationToken ct) =>
        await (from c in db.Set<WorkOrderClock>().AsNoTracking()
               join v in db.Set<ClockTemplateVersion>().AsNoTracking() on c.ClockTemplateVersionId equals v.Id
               where c.Id == clockId
               select v.ExtensionMaxCount).FirstOrDefaultAsync(ct) <= 0 && await db.Set<WorkOrderClock>().AsNoTracking().AnyAsync(c => c.Id == clockId, ct);

    // ------------------------------------------------------------------------------------------------ correction (spec 4.3)

    internal async Task<ClockCorrectionResult> CorrectSubjectCoreAsync(WorkOrderClock c, Guid site, CorrectSubjectClock req, string reason, CancellationToken ct)
    {
        var kind = req.Kind;
        if (!ClockCorrectionKinds.Subject.Contains(kind)) throw new ValidationException("kind", "Choose start, start_record or second_input.");
        var cause = string.IsNullOrWhiteSpace(req.Cause) ? null : req.Cause.Trim();
        if (cause is not null)
        {
            var done = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(x => x.ClockId == c.Id && x.Cause == cause)
                .Select(x => new { x.Id, x.OldStartLocalDate, x.OldDueLocalDate, x.NewStartLocalDate, x.NewDueLocalDate }).FirstOrDefaultAsync(ct);
            if (done is not null) return new ClockCorrectionResult(c.Id, done.Id, done.OldStartLocalDate, done.OldDueLocalDate, done.NewStartLocalDate, done.NewDueLocalDate,
                done.NewDueLocalDate < done.OldDueLocalDate, true);
        }

        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "Only an open, running clock can be corrected.");
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct))
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has an extension; its start cannot be corrected.");

        var zone = c.SiteTzId!;
        var oldStartAt = c.StartedAt!.Value;
        var oldStart = c.StartLocalDate!.Value;
        var oldDue = c.DueLocalDate!.Value;
        var oldSecond = c.SecondInputLocalDate;
        DateOnly newLocal;
        DateTimeOffset newStart;
        if (kind == ClockCorrectionKinds.SecondInput)
        {
            if (req.NewSecondInputLocalDate is not { } second) throw new ValidationException("newSecondInputLocalDate", "Enter the second date.");
            if (second == oldSecond) throw new CodedException(409, ClockCodes.InvalidTransition, "The clock already has this second date.");
            c.SecondInputLocalDate = second;
            newLocal = oldStart;
            newStart = oldStartAt;
        }
        else
        {
            newLocal = req.NewStartLocalDate;
            if (newLocal == oldStart) throw new CodedException(409, ClockCodes.InvalidTransition, "The clock already starts on this date.");
            newStart = req.NewStartAt ?? oldStartAt.AddDays(newLocal.DayNumber - oldStart.DayNumber);
            if (SiteDateMath.ToSiteLocalDate(newStart, zone) != newLocal) newStart = SiteDateMath.StartOfLocalDay(newLocal, zone);
            if (newStart > await LatestAllowedAsync(ct)) throw new ValidationException("newStartLocalDate", "The corrected start cannot be in the future.");
        }

        var version = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(v => v.Id == c.ClockTemplateVersionId, ct);
        var due = await DueWithPausesAsync(c, version, newStart, newLocal, site, ct);
        if (kind == ClockCorrectionKinds.Start)
        {
            // as built (G4-A8, CR-17): a generic start correction never moves the due past the original due (no extension allowed) or the cap
            var first = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(x => x.ClockId == c.Id).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .Select(x => new { x.OldStartLocalDate, x.OldDueLocalDate }).FirstOrDefaultAsync(ct);
            var original = first?.OldStartLocalDate ?? oldStart;
            var originalStart = newLocal < original ? newLocal : original;
            var bound = version.ExtensionMaxCount > 0 && (version.ExtensionCapDays ?? version.CapDays) is { } capDays
                ? originalStart.AddDays(capDays + (version.PauseExtendsCap ? due.PausedDays : 0)) : first?.OldDueLocalDate ?? oldDue;
            if (due.DueLocalDate > bound)
                throw new ValidationException("newStartLocalDate", $"This corrected start moves the deadline to {Day(due.DueLocalDate)}, past {Day(bound)}, the latest the template allows ({zone}).");
        }

        due.Lines.Insert(0, $"Corrected by a person ({kind}): start {Day(oldStart)} -> {Day(newLocal)}, due {Day(oldDue)} -> {Day(due.DueLocalDate)}");
        var id = await InsertCorrectionAsync(c, kind, cause, oldStartAt, oldStart, oldDue, newStart, newLocal, due.DueLocalDate, reason, Explain(due), null, null,
            kind == ClockCorrectionKinds.SecondInput ? oldSecond : null, kind == ClockCorrectionKinds.SecondInput ? c.SecondInputLocalDate : null, ct);
        var oldStatus = c.DeadlineStatus;
        c.StartedAt = newStart;
        c.StartLocalDate = newLocal;
        c.DueLocalDate = due.DueLocalDate;
        c.DueAt = due.DueAt;
        c.CapLocalDate = due.Cap;
        c.Explanation = Explain(due);
        c.LastWarnedThreshold = null;
        c.LastWarnedHours = null;
        // as built (G4-A8): a breached clock whose corrected due is today or later runs again; the recorded breach is kept
        if (c.DeadlineStatus == DS.Breached && due.DueLocalDate >= SiteDateMath.Today(clock, zone)) c.DeadlineStatus = DS.Running;
        await SaveOrConflictAsync(ct);
        var shortens = due.DueLocalDate < oldDue;
        await audit.WriteAsync(new AuditEntry(ClockR4Events.StartCorrected, WorkEntityTypes.Clock, c.Id,
            new { start_local_date = oldStart, started_at = oldStartAt, due_local_date = oldDue, second_input_local_date = oldSecond, status = oldStatus },
            new
            {
                correction_id = id, kind, cause, start_local_date = newLocal, started_at = newStart, due_local_date = due.DueLocalDate, second_input_local_date = c.SecondInputLocalDate,
                status = c.DeadlineStatus, shortens, actor_kind = "user", corrected_by = access.ActorId,
            }, reason, SiteId: site), ct);
        return new ClockCorrectionResult(c.Id, id, oldStart, oldDue, newLocal, due.DueLocalDate, shortens, false);
    }

    /// <summary>The correction row (raw insert: a subject clock's row has no work order, M085, which the entity does not express).</summary>
    private async Task<Guid> InsertCorrectionAsync(WorkOrderClock c, string kind, string? cause, DateTimeOffset oldStartAt, DateOnly oldStart, DateOnly oldDue, DateTimeOffset newStartAt,
        DateOnly newStart, DateOnly newDue, string reason, string explanation, string? oldVariant, string? newVariant, DateOnly? oldSecond, DateOnly? newSecond, CancellationToken ct)
    {
        var id = Ids.New();
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var by = access.ActorId;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO app.work_order_clock_correction (org_id, id, clock_id, work_order_id, old_started_at, old_start_local_date, old_due_local_date, new_started_at,
                    new_start_local_date, new_due_local_date, reason, explanation, corrected_by, created_by, updated_by, old_due_at, new_due_at, kind, cause, old_variant,
                    new_variant, old_second_input_local_date, new_second_input_local_date)
                VALUES ({org}, {id}, {c.Id}, {c.WorkOrderId}, {oldStartAt}, {oldStart}, {oldDue}, {newStartAt}, {newStart}, {newDue}, {reason}, CAST({explanation} AS jsonb), {by}, {by}, {by},
                    {c.DueAt}, NULL, {kind}, {cause}, {oldVariant}, {newVariant}, {oldSecond}, {newSecond})
                """, ct);
        }
        catch (Exception ex) when (Pg(ex) is { SqlState: "23505" })
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This correction was already applied to the clock.");
        }

        return id;
    }

    // ------------------------------------------------------------------------------------------------ variant (REF-40)

    internal async Task<ClockVariantResult> ChangeVariantCoreAsync(WorkOrderClock c, Guid site, string? variant, string reason, CancellationToken ct)
    {
        var version = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(v => v.Id == c.ClockTemplateVersionId, ct);
        if (version.VariantLength is null) throw new CodedException(422, ClockR4Codes.NoVariantOnVersion, "This clock's template version has no variant.");
        if (variant is not null && !Run14RefrigerantR4Values.Variants.Contains(variant)) throw new ValidationException("variant", "Choose a variant of this clock, or none.");
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "Only an open, running clock can change its variant.");
        if (c.Variant == variant) throw new CodedException(409, ClockCodes.InvalidTransition, "The clock already runs this variant.");
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct))
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has an extension; its variant cannot change.");
        var old = c.Variant;
        var oldDue = c.DueLocalDate!.Value;
        var oldStatus = c.DeadlineStatus;
        c.Variant = variant;
        var due = await DueWithPausesAsync(c, version, c.StartedAt!.Value, c.StartLocalDate!.Value, site, ct);
        due.Lines.Insert(0, $"Variant {variant ?? "none"} (was {old ?? "none"}) decided by a person; due {Day(oldDue)} -> {Day(due.DueLocalDate)}");
        var id = await InsertCorrectionAsync(c, ClockCorrectionKinds.Variant, null, c.StartedAt!.Value, c.StartLocalDate!.Value, oldDue, c.StartedAt!.Value, c.StartLocalDate!.Value,
            due.DueLocalDate, reason, Explain(due), old, variant, null, null, ct);
        c.DueLocalDate = due.DueLocalDate;
        c.DueAt = due.DueAt;
        c.CapLocalDate = due.Cap;
        c.Explanation = Explain(due);
        c.LastWarnedThreshold = null;
        c.LastWarnedHours = null;
        if (c.DeadlineStatus == DS.Breached && due.DueLocalDate >= SiteDateMath.Today(clock, c.SiteTzId!)) c.DeadlineStatus = DS.Running;
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockR4Events.VariantChanged, WorkEntityTypes.Clock, c.Id, new { variant = old, due_local_date = oldDue, status = oldStatus },
            new { correction_id = id, variant, due_local_date = due.DueLocalDate, status = c.DeadlineStatus, paused_total_days = c.PausedTotalDays, changed_by = access.ActorId, actor_kind = "user" },
            reason, SiteId: site), ct);
        return new ClockVariantResult(c.Id, old, variant, oldDue, due.DueLocalDate, id);
    }

    // ------------------------------------------------------------------------------------------------ recorded extension (spec 4.8, RR16)

    internal async Task<Guid> ApplyRecordedCoreAsync(WorkOrderClock c, Guid site, RecordedExtension r, string reason, CancellationToken ct)
    {
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM app.work_order_clock WHERE id = {c.Id} FOR UPDATE").ToListAsync(ct);
        await db.Entry(c).ReloadAsync(ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        // RS2 (service-enforced, F1399): one recorded row per clock, source record and request window
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && x.Status == ES.Recorded && x.SourcePackRecordId == r.SourceRecordId && x.RequestClockId == r.RequestClockId, ct))
            throw new CodedException(409, ClockR4Codes.DuplicateSubmission, "This submission was already recorded on the clock.");
        if (r.NewDueLocalDate <= c.DueLocalDate) throw new ValidationException("newDueLocalDate", $"The new due date must be after the current one ({Day(c.DueLocalDate!.Value)}).");
        if (r.CapLocalDate is { } cap && r.NewDueLocalDate > cap)
            throw new CodedException(422, ClockR4Codes.BeyondCap, $"The new due date is after the cap {Day(cap)} ({c.SiteTzId}).");
        if (r.RequestClockId is { } requestClock)
        {
            var window = await db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.Id == requestClock).Select(x => new { x.DueLocalDate }).SingleOrDefaultAsync(ct)
                         ?? throw new ValidationException("requestClockId", "The request window clock was not found.");
            if (window.DueLocalDate is { } windowDue && r.SubmittedOn > windowDue)
                throw new CodedException(422, ClockR4Codes.SubmissionLate, $"The submission on {Day(r.SubmittedOn)} is after the request window ({Day(windowDue)}); it moves nothing.");
        }

        var now = clock.UtcNow;
        var oldDue = c.DueLocalDate!.Value;
        var oldStatus = c.DeadlineStatus;
        var e = new WorkOrderClockExtension
        {
            Id = Ids.New(), ClockId = c.Id, WorkOrderId = null, Status = ES.Recorded, RequestedBy = access.ActorId, RequestedAt = now, RequestDate = SiteDateMath.Today(clock, c.SiteTzId!),
            NewDueLocalDate = r.NewDueLocalDate, Reason = reason, DecidedAt = now, SourcePackRecordId = r.SourceRecordId, SubmittedOn = r.SubmittedOn, RequestClockId = r.RequestClockId,
            CapLocalDate = r.CapLocalDate,
        };
        db.Add(e);
        c.DueLocalDate = r.NewDueLocalDate;
        c.DeadlineStatus = DS.Extended;
        c.LastWarnedThreshold = null;
        c.LastWarnedHours = null;
        AppendLine(c, $"Due moved from {Day(oldDue)} to {Day(r.NewDueLocalDate)} by a recorded submission of {Day(r.SubmittedOn)}" + (r.CapLocalDate is { } k ? $" (cap {Day(k)})" : string.Empty));
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockR4Events.ExtensionRecorded, WorkEntityTypes.ClockExtension, e.Id, new { due_local_date = oldDue, status = oldStatus },
            new
            {
                clock_id = c.Id, status = ES.Recorded, due_local_date = r.NewDueLocalDate, cap_local_date = r.CapLocalDate, source_pack_record_id = r.SourceRecordId, submitted_on = r.SubmittedOn,
                request_clock_id = r.RequestClockId, recorded_by = access.ActorId, approver = (Guid?)null,
            }, reason, SiteId: site), ct);
        return e.Id;
    }

    // ------------------------------------------------------------------------------------------------ start record review, not applicable, satisfy, close

    internal async Task<bool> FlagStartReviewCoreAsync(Guid clockId, string cause, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind, ct) ?? throw new NotFoundException(ClockEntity);
        if (c.StartRecordReviewSince is not null || c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return false;
        c.StartRecordReviewSince = clock.UtcNow; // the guard stamps the database clock
        await SaveOrConflictAsync(ct);
        await db.Entry(c).ReloadAsync(ct);
        var (site, _) = await SiteAndNumberAsync(c, ct);
        await audit.WriteAsync(new AuditEntry(ClockR4Events.StartUnderReview, WorkEntityTypes.Clock, c.Id, new { start_record_review_since = (DateTimeOffset?)null },
            new { start_record_review_since = c.StartRecordReviewSince, cause, status = c.DeadlineStatus, due_local_date = c.DueLocalDate }, null, SiteId: site), ct);
        return true;
    }

    internal async Task<bool> ClearStartReviewCoreAsync(WorkOrderClock c, Guid site, string reason, CancellationToken ct)
    {
        if (c.StartRecordReviewSince is not { } since) return false;
        if (c.DeadlineStatus is DS.Satisfied or DS.Closed or DS.Transferred) return false;
        c.StartRecordReviewSince = null;
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockR4Events.StartReviewCleared, WorkEntityTypes.Clock, c.Id, new { start_record_review_since = since },
            new { start_record_review_since = (DateTimeOffset?)null, cleared_by = access.ActorId, actor_kind = "user" }, reason, SiteId: site), ct);
        return true;
    }

    /// <summary>A flag cleared silently inside a correction of the same chain (the correction's own audit row names it).</summary>
    internal async Task ClearFlagForCorrectionAsync(WorkOrderClock c, CancellationToken ct)
    {
        if (c.StartRecordReviewSince is null) return;
        c.StartRecordReviewSince = null;
        await SaveOrConflictAsync(ct);
    }

    internal async Task CloseNotApplicableCoreAsync(WorkOrderClock c, Guid site, string reason, CancellationToken ct)
    {
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is already closed.");
        var old = c.DeadlineStatus;
        var now = clock.UtcNow;
        c.DeadlineStatus = DS.Closed;
        c.ClosedReasonText = reason;
        c.ClosedReasonKind = Run14RefrigerantR4Values.ClosedNotApplicableStartCorrected;
        c.StoppedAt = now;
        await EndOpenPauseAsync(c, now, ct);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockR4Events.NotApplicable, WorkEntityTypes.Clock, c.Id, new { status = old },
            new { status = DS.Closed, closed_reason_kind = c.ClosedReasonKind, decided_by = access.ActorId, actor_kind = "user", due_local_date = c.DueLocalDate }, reason, SiteId: site), ct);
    }

    /// <summary>Satisfied (true) or closed with closed_reason_kind manual (false) by a record's hook; false when already terminal.</summary>
    internal async Task<bool> StopSubjectClockAsync(Guid clockId, bool satisfy, string reason, CancellationToken ct, DateTimeOffset? satisfiedAt = null)
    {
        var c = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(x => x.Id == clockId && x.RuleType == Kind, ct) ?? throw new NotFoundException(ClockEntity);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) return false;
        var (site, _) = await SiteAndNumberAsync(c, ct);
        if (satisfy)
        {
            // Run 13b R2 (HCF-29-AC3): the entered instant of the act when given, never after now and never before the clock started
            var nowAt = clock.UtcNow;
            var at = satisfiedAt is { } given ? (given > nowAt ? nowAt : given) : nowAt;
            if (c.StartedAt is { } started && at < started) at = started;
            await SatisfyCoreAsync(c, c.WorkOrderId, site, at, ct);
            return true;
        }

        var old = c.DeadlineStatus;
        var now = clock.UtcNow;
        c.DeadlineStatus = DS.Closed;
        c.ClosedReasonText = reason;
        c.ClosedReasonKind = Run14RefrigerantR4Values.ClosedManual;
        c.StoppedAt = now;
        await EndOpenPauseAsync(c, now, ct);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStopped, WorkEntityTypes.Clock, c.Id, new { status = old },
            new { work_order_id = c.WorkOrderId, kind = Kind, status = DS.Closed, closed_reason_kind = c.ClosedReasonKind, closed_with_reason = true }, reason, SiteId: site), ct);
        return true;
    }

    /// <summary>The due of a clock when it started (its started audit row), for the views' change history; null when not found.</summary>
    internal async Task<Dictionary<Guid, DateOnly>> StartedDuesAsync(IReadOnlyCollection<Guid> clockIds, CancellationToken ct)
    {
        var rows = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.Action == WorkOrderEvents.ClockStarted && clockIds.Contains(a.EntityId))
            .Select(a => new { a.EntityId, a.NewValue }).ToListAsync(ct);
        var map = new Dictionary<Guid, DateOnly>();
        foreach (var r in rows)
        {
            if (r.NewValue is null || JsonNode.Parse(r.NewValue)?["due_local_date"] is not JsonValue v || !v.TryGetValue<string>(out var s)) continue;
            if (DateOnly.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) map[r.EntityId] = d;
        }

        return map;
    }
}
