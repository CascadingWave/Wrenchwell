using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;
using ES = Wrenchwell.Modules.Work.Contracts.ClockExtensionStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Deadline clocks on a work order (Run 4 R1b; PMS-21; Clocks spec 4.2, 6.2 state table DC1-DC10, 6.3 extension requests, 7.2;
/// Addendum D20). Rows of app.work_order_clock with rule_type deadline (the Run 3 response clock, rule_type minutes, is untouched).
/// The due date is ComputeDue over the template version in force for the start's SITE-LOCAL date, in the site zone at start, which
/// the clock keeps (a later zone change never recomputes it). Clock actions use the existing work_orders verbs at the order's site
/// (CK-C3, RS): view, edit (start, request an extension), approve (decide; never the requester), correct (start correction), close.
/// Out-of-site or other-organization orders answer 404. Every transition writes its workorders.clock.* audit event in the same
/// transaction; extensions and corrections are append-only history. Run 9 R1b (PEN-02 to PEN-05, PEN-07, PEN-09; DeadlineClocksRun9.cs):
/// hour clocks (an instant due, K504), the minimum wait before close, pause and resume, version changes, clocks with a subject other
/// than a work order (K502) and the internal event start path (K505).
/// </summary>
public sealed partial class DeadlineClocks(
    AppDbContext db, IAuditWriter audit, WorkAccess access, ClockTemplateService templates, ISiteCalendarReader calendars, IClock clock, RuleLookup rules, ILogger<DeadlineClocks> log)
{
    private const string OrderEntity = "Work order";
    private const string ClockEntity = "Clock";
    private const string ExtensionEntity = "Clock extension";
    private const int ReasonMax = 1000;
    private const int EventRefMax = 200;
    public const string Kind = "deadline";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------------------------------------ read

    public async Task<IReadOnlyList<DeadlineClockView>> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await VisibleAsync(workOrderId, ct);
        return await ViewsAsync(w.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ DC1 start

    public async Task<(DeadlineClockView View, bool Created)> StartAsync(Guid workOrderId, StartDeadlineClock req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await VisibleAsync(workOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot start clocks on work orders at this site.", ct);
        if (req.TemplateId is not { } templateId) throw new ValidationException("templateId", "Choose the clock template.");
        var startAt = req.StartAt ?? clock.UtcNow;
        var reference = Clean(req.StartEventRef) ?? "manual:" + startAt.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        if (reference.Length > EventRefMax) throw new ValidationException("startEventRef", $"Keep the start event reference to {EventRefMax} characters.");
        if (startAt > await LatestAllowedAsync(ct)) throw new ValidationException("startAt", "The start event cannot be in the future.");
        if (startAt < w.CreatedAt) throw new ValidationException("startAt", "The start event cannot be before the work order was created.");

        var existing = await db.Set<WorkOrderClock>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.WorkOrderId == w.Id && c.RuleType == Kind && c.ClockTemplateId == templateId && c.StartEventRef == reference && c.LinkIndex == 0, ct);
        if (existing is not null) return ((await ViewsAsync(w.Id, ct)).Single(v => v.Id == existing.Id), false); // E15: idempotent replay

        var row = await NewClockAsync(w, templateId, startAt, reference, req.SecondInputLocalDate, 0, null, ct);
        return ((await ViewsAsync(w.Id, ct)).Single(v => v.Id == row.Id), true);
    }

    private Task<WorkOrderClock> NewClockAsync(WorkOrder w, Guid templateId, DateTimeOffset startAt, string reference, DateOnly? second, int link, Guid? parent, CancellationToken ct) =>
        CreateClockAsync(ClockSubject.Order(w), templateId, startAt, reference, second, link, parent, null, 0, ct);

    // ------------------------------------------------------------------------------------------------ DC3 / DC4 extensions (6.3)

    public async Task<DeadlineClockView> RequestExtensionAsync(Guid workOrderId, Guid clockId, RequestClockExtension req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (w, c) = await ClockAsync(workOrderId, clockId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot request clock extensions at this site.", ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        EnsureOrderOpen(w); // review fix round 3 (H2)
        await RequestExtensionCoreAsync(c, w.Id, w.SiteId, req, ct);
        return (await ViewsAsync(w.Id, ct)).Single(v => v.Id == c.Id);
    }

    /// <summary>
    /// DC3 for any subject (the caller checked the permission and that the clock is open). Run 9 R1b (PEN-10-AC3): a clock without a work order
    /// (a review task's due clock) counts its extension cap from its ORIGINAL due date ("past the original") and asks only for a date after the
    /// original due; its approval still needs a date after the current due (re-checked at decision), so a decision never shortens a deadline.
    /// </summary>
    private async Task<WorkOrderClockExtension> RequestExtensionCoreAsync(WorkOrderClock c, Guid? workOrderId, Guid siteId, RequestClockExtension req, CancellationToken ct)
    {
        var reason = Clean(req.Reason);
        var hours = c.DueAt is not null; // Run 9 R1b (PEN-02-AC7): an hour clock moves to a new due instant
        var errors = new Dictionary<string, string[]>();
        if (reason is null) errors["reason"] = ["Say why the deadline should move."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (hours && req.NewDueAt is null) errors["newDueAt"] = ["Enter the new due time."];
        if (!hours && req.NewDueLocalDate is null) errors["newDueLocalDate"] = ["Enter the new deadline."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var version = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(v => v.Id == c.ClockTemplateVersionId, ct);
        var field = hours ? "newDueAt" : "newDueLocalDate";
        if (version.ExtensionMaxCount <= 0) throw new ValidationException(field, "This clock's template allows no extensions.");
        var approved = await db.Set<WorkOrderClockExtension>().CountAsync(e => e.ClockId == c.Id && e.Status == ES.Approved, ct);
        if (approved >= version.ExtensionMaxCount) throw new ValidationException(field, $"This clock already had the {version.ExtensionMaxCount} extension(s) its template allows.");
        var capDays = version.ExtensionCapDays ?? version.CapDays;
        DateOnly newDue;
        DateTimeOffset? newDueAt = null;
        if (hours)
        {
            newDueAt = req.NewDueAt!.Value;
            if (newDueAt <= c.DueAt) throw new ValidationException(field, $"The new due time must be after the current one ({ClockInstantMath.FormatLocal(c.DueAt!.Value, c.SiteTzId!)}).");
            var original = await OriginalDueAtAsync(c, ct);
            if (capDays is { } capH)
            {
                var limit = TimeSpan.FromDays(capH);
                if (newDueAt.Value - original > limit)
                {
                    var asked = (long)Math.Ceiling((newDueAt.Value - original).TotalHours);
                    throw new ValidationException(field,
                        $"The new due time is more than {(long)limit.TotalHours} hours after the original due ({ClockInstantMath.FormatLocal(original, c.SiteTzId!)}); this request is {asked} hours after the original due.");
                }
            }

            newDue = SiteDateMath.ToSiteLocalDate(newDueAt.Value, c.SiteTzId!);
        }
        else if (workOrderId is null)
        {
            // Run 9 R1b (PEN-10-AC3): a subject clock's cap counts from its original due date
            newDue = req.NewDueLocalDate!.Value;
            var original = await OriginalDueLocalDateAsync(c, siteId, ct);
            if (newDue <= original) throw new ValidationException("newDueLocalDate", $"The new due date must be after the original one ({original:yyyy-MM-dd}).");
            if (capDays is { } cap && newDue > original.AddDays(cap))
            {
                throw new ValidationException("newDueLocalDate", $"The new due date is more than {cap} days past the original ({original:yyyy-MM-dd}, {c.SiteTzId}).");
            }
        }
        else
        {
            newDue = req.NewDueLocalDate!.Value;
            if (newDue <= c.DueLocalDate) throw new ValidationException("newDueLocalDate", $"The new deadline must be after the current one ({c.DueLocalDate:yyyy-MM-dd}).");
            // G4 delta review (CR-11, K157): the cap counts from the EARLIEST recorded start (current, or any start a correction replaced or set)
            var capFrom = await EarliestStartAsync(c.Id, c.StartLocalDate!.Value, ct);
            if (capDays is { } cap && newDue > capFrom.AddDays(cap))
            {
                throw new ValidationException("newDueLocalDate", $"The deadline cannot move past {capFrom.AddDays(cap):yyyy-MM-dd} ({cap} days from the first recorded start, {c.SiteTzId}).");
            }
        }

        if (await db.Set<WorkOrderClockExtension>().AnyAsync(e => e.ClockId == c.Id && e.Status == ES.Requested, ct))
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock already has an extension request waiting for a decision.");
        }

        var e = new WorkOrderClockExtension
        {
            Id = Ids.New(), ClockId = c.Id, WorkOrderId = workOrderId, Status = ES.Requested, RequestedBy = access.ActorId, RequestedAt = clock.UtcNow,
            RequestDate = SiteDateMath.Today(clock, c.SiteTzId!), NewDueLocalDate = newDue, Reason = reason!, PreviousDueAt = c.DueAt, NewDueAt = newDueAt,
        };
        db.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockExtension, e.Id, new { due_local_date = c.DueLocalDate, due_at = c.DueAt },
            new { work_order_id = workOrderId, clock_id = c.Id, extension = "requested", new_due_local_date = newDue, new_due_at = newDueAt, request_date = e.RequestDate }, reason, SiteId: siteId), ct);
        return e;
    }

    /// <summary>Run 9 R1b (PEN-10-AC3): the due date of a subject (day) clock before any extension: its version's due for its start, shifted by its pauses.</summary>
    private async Task<DateOnly> OriginalDueLocalDateAsync(WorkOrderClock c, Guid siteId, CancellationToken ct)
    {
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
        return (await DueWithPausesAsync(c, v, c.StartedAt!.Value, c.StartLocalDate!.Value, siteId, ct)).DueLocalDate; // R1-FIX CR4: the shared helper
    }

    public async Task<DeadlineClockView> DecideExtensionAsync(Guid workOrderId, Guid clockId, Guid extensionId, DecideClockExtension req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (w, c) = await ClockAsync(workOrderId, clockId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Approve, w.SiteId, "You cannot decide clock extensions at this site.", ct);
        await DecideExtensionCoreAsync(c, w, w.SiteId, extensionId, req, ct);
        return (await ViewsAsync(w.Id, ct)).Single(v => v.Id == c.Id);
    }

    /// <summary>DC4 for any subject (the caller checked the permission): never the requester (403), once, bounds re-checked at approval (Run 9 R1b: a subject clock's cap from its original due).</summary>
    private async Task<WorkOrderClockExtension> DecideExtensionCoreAsync(WorkOrderClock c, WorkOrder? w, Guid siteId, Guid extensionId, DecideClockExtension req, CancellationToken ct)
    {
        var e = await db.Set<WorkOrderClockExtension>().SingleOrDefaultAsync(x => x.Id == extensionId && x.ClockId == c.Id, ct) ?? throw new NotFoundException(ExtensionEntity);
        if (e.RequestedBy == access.ActorId) throw new CodedException(403, SeparationOfDuties.Code, "The person who asked for an extension cannot decide it.");
        if (e.Status != ES.Requested) throw new CodedException(409, ClockCodes.InvalidTransition, "This extension request was already decided or withdrawn.");
        if (req.Approve is not { } approve) throw new ValidationException("approve", "Choose approve or refuse.");
        var reason = Clean(req.Reason);
        if (reason is null) throw new ValidationException("reason", "Give the reason for the decision.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (approve && c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is no longer open.");
        if (approve && w is not null) EnsureOrderOpen(w); // review fix round 3 (H2): a cancelled or declined order's (breached) clock is never revived by an extension
        if (approve && c.DueAt is { } dueAt)
        {
            // Run 9 R1b (PEN-02-AC7): an hour clock's bounds are re-checked on the instant (the cap counts from the original due)
            if (e.NewDueAt is not { } asked || asked <= dueAt)
            {
                throw new CodedException(409, ClockCodes.InvalidTransition, "The requested due time is no longer after the current one; refuse it and ask again.");
            }

            var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
            if ((v.ExtensionCapDays ?? v.CapDays) is { } capNow && asked - await OriginalDueAtAsync(c, ct) > TimeSpan.FromDays(capNow))
            {
                throw new CodedException(409, ClockCodes.InvalidTransition, "The requested due time is past the template's extension limit; refuse it and ask again.");
            }
        }
        else if (approve)
        {
            // G4 delta review (CR-14): the bounds are re-checked at approval (a correction may have moved the start or the due since the request)
            if (e.NewDueLocalDate <= c.DueLocalDate)
            {
                throw new CodedException(409, ClockCodes.InvalidTransition, $"The requested deadline {e.NewDueLocalDate:yyyy-MM-dd} is no longer after the current one ({c.DueLocalDate:yyyy-MM-dd}); refuse it and ask again.");
            }

            var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == c.ClockTemplateVersionId, ct);
            if (w is null)
            {
                var original = await OriginalDueLocalDateAsync(c, siteId, ct);
                if ((v.ExtensionCapDays ?? v.CapDays) is { } capSubject && e.NewDueLocalDate > original.AddDays(capSubject))
                {
                    throw new CodedException(409, ClockCodes.InvalidTransition, $"The requested due date is more than {capSubject} days past the original ({original:yyyy-MM-dd}); refuse it and ask again.");
                }
            }
            else
            {
                var from = await EarliestStartAsync(c.Id, c.StartLocalDate!.Value, ct);
                if ((v.ExtensionCapDays ?? v.CapDays) is { } capNow && e.NewDueLocalDate > from.AddDays(capNow))
                {
                    throw new CodedException(409, ClockCodes.InvalidTransition, $"The requested deadline is past {from.AddDays(capNow):yyyy-MM-dd} ({capNow} days from the first recorded start, {c.SiteTzId}); refuse it and ask again.");
                }
            }
        }

        e.Status = approve ? ES.Approved : ES.Refused;
        e.DecidedBy = access.ActorId;
        e.DecidedAt = clock.UtcNow;
        e.DecisionReason = reason;
        await db.SaveChangesAsync(ct);
        var oldDue = c.DueLocalDate;
        var oldDueAt = c.DueAt;
        var oldStatus = c.DeadlineStatus;
        if (approve)
        {
            c.DueLocalDate = e.NewDueLocalDate;
            if (c.DueAt is not null) c.DueAt = e.NewDueAt;
            c.DeadlineStatus = DS.Extended;
            c.LastWarnedThreshold = null; // DC4: an approved extension resets the warnings
            c.LastWarnedHours = null;
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockExtension, e.Id, new { due_local_date = oldDue, due_at = oldDueAt, status = oldStatus },
            new { work_order_id = w?.Id, clock_id = c.Id, extension = e.Status, due_local_date = c.DueLocalDate, due_at = c.DueAt, status = c.DeadlineStatus, requested_by = e.RequestedBy }, reason, SiteId: siteId), ct);
        return e;
    }

    public async Task<DeadlineClockView> WithdrawExtensionAsync(Guid workOrderId, Guid clockId, Guid extensionId, CancellationToken ct = default)
    {
        var (w, c) = await ClockAsync(workOrderId, clockId, ct);
        var e = await db.Set<WorkOrderClockExtension>().SingleOrDefaultAsync(x => x.Id == extensionId && x.ClockId == c.Id, ct) ?? throw new NotFoundException(ExtensionEntity);
        if (e.RequestedBy != access.ActorId) throw new ForbiddenException("Only the person who asked for the extension can withdraw it.");
        if (e.Status != ES.Requested) throw new CodedException(409, ClockCodes.InvalidTransition, "This extension request was already decided or withdrawn.");
        e.Status = ES.Withdrawn;
        e.DecidedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockExtension, e.Id, new { extension = ES.Requested },
            new { work_order_id = w.Id, clock_id = c.Id, extension = ES.Withdrawn }, null, SiteId: w.SiteId), ct);
        return (await ViewsAsync(w.Id, ct)).Single(v => v.Id == c.Id);
    }

    /// <summary>
    /// G4 delta reviews (CR-11, CR-17; K157): the cap baseline is the earlier of the ORIGINAL start (the first correction's old start, else the
    /// current one) and the current start; intermediate corrected starts are superseded records, so a mistaken correction can still be reverted.
    /// </summary>
    private async Task<DateOnly> EarliestStartAsync(Guid clockId, DateOnly current, CancellationToken ct)
    {
        var original = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(x => x.ClockId == clockId).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => (DateOnly?)x.OldStartLocalDate).FirstOrDefaultAsync(ct);
        return original is { } o && o < current ? o : current;
    }

    /// <summary>Run 9 R1b (PEN-02-AC7): the due instant of an hour clock before any extension (the first request's previous due, else the current due).</summary>
    private async Task<DateTimeOffset> OriginalDueAtAsync(WorkOrderClock c, CancellationToken ct)
    {
        var first = await db.Set<WorkOrderClockExtension>().AsNoTracking().Where(x => x.ClockId == c.Id && x.PreviousDueAt != null).OrderBy(x => x.RequestedAt).ThenBy(x => x.Id)
            .Select(x => x.PreviousDueAt).FirstOrDefaultAsync(ct);
        return first ?? c.DueAt!.Value;
    }

    /// <summary>Review fix round 3 (H2): no extension is requested or approved for an order that was cancelled or declined (409, no longer open).</summary>
    private static void EnsureOrderOpen(WorkOrder w)
    {
        if (w.Status is WorkOrderStatuses.Cancelled or WorkOrderStatuses.Declined)
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This work order was cancelled or declined; its clocks are no longer open.");
        }
    }

    // ------------------------------------------------------------------------------------------------ DC10 correction

    public async Task<DeadlineClockView> CorrectAsync(Guid workOrderId, Guid clockId, CorrectClockStart req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (w, c) = await ClockAsync(workOrderId, clockId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, "You cannot correct clocks at this site.", ct);
        var reason = Clean(req.Reason);
        var errors = new Dictionary<string, string[]>();
        if (reason is null) errors["reason"] = ["Say why the start is corrected."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (req.NewStartAt is null) errors["newStartAt"] = ["Enter the corrected start."];
        else if (req.NewStartAt > await LatestAllowedAsync(ct)) errors["newStartAt"] = ["The start event cannot be in the future."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached)) throw new CodedException(409, ClockCodes.InvalidTransition, "A closed clock cannot be corrected.");
        // G4 delta review (CR-15, conservative): a clock with an approved or pending extension is not corrected (the recompute would drop the decided due)
        if (await db.Set<WorkOrderClockExtension>().AnyAsync(x => x.ClockId == c.Id && (x.Status == ES.Approved || x.Status == ES.Requested || x.Status == ES.Recorded), ct))
        {
            throw new CodedException(409, ClockCodes.InvalidTransition, "This clock has an approved or pending extension; its start cannot be corrected.");
        }

        if (req.NewStartAt!.Value < w.CreatedAt) throw new ValidationException("newStartAt", "The corrected start cannot be before the work order was created.");
        await CorrectCoreAsync(w, c, req.NewStartAt.Value, reason!, access.ActorId, ct);
        return (await ViewsAsync(w.Id, ct)).Single(v => v.Id == c.Id);
    }

    /// <summary>
    /// The correction itself (DC10), shared by the person's correction and the event starter's earliest-wins correction (PEN-09-AC5): the
    /// due is recomputed from the new start in the clock's start zone, bounded as before (G4-A8, CR-17), the old and new start and due are
    /// kept in an append-only correction row and the change is audited workorders.clock.retargeted on the correction row.
    /// </summary>
    private async Task CorrectCoreAsync(WorkOrder w, WorkOrderClock c, DateTimeOffset newStart, string reason, Guid correctedBy, CancellationToken ct)
    {
        var version = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(v => v.Id == c.ClockTemplateVersionId, ct);
        var newLocal = SiteDateMath.ToSiteLocalDate(newStart, c.SiteTzId!); // the clock keeps its start zone
        var due = await DueWithPausesAsync(c, version, newStart, newLocal, w.SiteId, ct); // R1-FIX CR4: the corrected due keeps the clock's pauses
        // G4-A8 (conservative): a corrected start never moves the due past the original start plus the template's extension cap (the bound an
        // approved extension has, DC3); without a cap a correction never moves the due past the original due
        var first = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(x => x.ClockId == c.Id).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new { x.OldStartLocalDate, x.OldDueLocalDate }).FirstOrDefaultAsync(ct);
        // CR-17 (K157): the bound's baseline is the earlier of the ORIGINAL start and the corrected start being set (never later than the original;
        // a revert of a mistaken earlier correction back to the original start stays possible)
        var original = first?.OldStartLocalDate ?? c.StartLocalDate!.Value;
        var originalStart = newLocal < original ? newLocal : original;
        // G4 self-review (CR-5): the extension cap bounds a correction only where the template allows extensions; with none allowed the original due is the bound
        var originalDue = first?.OldDueLocalDate ?? c.DueLocalDate!.Value;
        // R-FIX2 CR-e: where the version's pause extends the cap, the cap bound moves by the paused days too (the original due already carries them)
        var bound = version.ExtensionMaxCount > 0 && (version.ExtensionCapDays ?? version.CapDays) is { } capDays
            ? originalStart.AddDays(capDays + (version.PauseExtendsCap ? due.PausedDays : 0))
            : originalDue;
        if (due.DueLocalDate > bound)
        {
            throw new ValidationException("newStartAt", $"This corrected start moves the deadline to {due.DueLocalDate:yyyy-MM-dd}, past {bound:yyyy-MM-dd}, the latest the template allows ({c.SiteTzId}).");
        }

        var correction = new WorkOrderClockCorrection
        {
            Id = Ids.New(), ClockId = c.Id, WorkOrderId = w.Id, OldStartedAt = c.StartedAt!.Value, OldStartLocalDate = c.StartLocalDate!.Value, OldDueLocalDate = c.DueLocalDate!.Value,
            NewStartedAt = newStart, NewStartLocalDate = newLocal, NewDueLocalDate = due.DueLocalDate, Reason = reason, Explanation = Explain(due), CorrectedBy = correctedBy,
            OldDueAt = c.DueAt, NewDueAt = due.DueAt,
        };
        db.Add(correction);
        await db.SaveChangesAsync(ct);
        c.StartedAt = newStart;
        c.StartLocalDate = newLocal;
        c.DueLocalDate = due.DueLocalDate;
        c.DueAt = due.DueAt;
        c.CapLocalDate = due.Cap;
        c.Explanation = Explain(due);
        if (version.MinWaitLength is { } wait && version.MinWaitUnit is { } unit) c.EarliestCloseAt = ClockInstantMath.EarliestClose(newStart, wait, unit, c.SiteTzId!);
        // G4-A8 ruling: the status is re-derived from the new due vs today (a breached clock whose corrected due is today or later runs again);
        // the recorded breach (workorders.clock.breached) is never cleared; a running clock whose new due already passed breaches at the next clock job
        var oldStatus = c.DeadlineStatus;
        // review fix round 1 (F10): a clock with an approved or pending extension is never corrected (CR-15 above), so it runs again (never extended)
        if (c.DeadlineStatus == DS.Breached && (c.DueAt is { } at ? at > clock.UtcNow : due.DueLocalDate >= SiteDateMath.Today(clock, c.SiteTzId!))) c.DeadlineStatus = DS.Running;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockCorrection, correction.Id,
            new { started_at = correction.OldStartedAt, start_local_date = correction.OldStartLocalDate, due_local_date = correction.OldDueLocalDate, due_at = correction.OldDueAt, status = oldStatus },
            new
            {
                work_order_id = w.Id, clock_id = c.Id, correction = true, started_at = newStart, start_local_date = newLocal, due_local_date = due.DueLocalDate, due_at = due.DueAt,
                status = c.DeadlineStatus, actor_kind = ActorKindOf(),
            },
            reason, SiteId: w.SiteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ DC8 close with reason

    public async Task<DeadlineClockView> CloseAsync(Guid workOrderId, Guid clockId, CloseDeadlineClock req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (w, c) = await ClockAsync(workOrderId, clockId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Close, w.SiteId, "You cannot close clocks at this site.", ct);
        var reason = Clean(req.ReasonText);
        if (reason is null) throw new ValidationException("reasonText", "Give the reason for closing the clock.");
        if (reason.Length > 500) throw new ValidationException("reasonText", "Keep the reason to 500 characters.");
        await CloseCoreAsync(c, w.Id, w.SiteId, reason, ct);
        return (await ViewsAsync(w.Id, ct)).Single(v => v.Id == c.Id);
    }

    /// <summary>DC8 for any subject (the caller checked the permission and the reason): closed with the reason, the minimum wait applies, an open pause ends "closed".</summary>
    private async Task CloseCoreAsync(WorkOrderClock c, Guid? workOrderId, Guid siteId, string reason, CancellationToken ct)
    {
        // Run 9 R1b (PEN-04): a paused clock can be closed too (its open pause ends "closed")
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused)) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock is already closed.");
        var early = await EnsureMinimumWaitAsync(c, reason, ct); // Run 9 R1b (PEN-03): block refuses, reason needs a reason of the rule's length
        var old = c.DeadlineStatus;
        var now = clock.UtcNow;
        c.DeadlineStatus = DS.Closed;
        c.ClosedReasonText = reason;
        c.StoppedAt = now;
        await EndOpenPauseAsync(c, now, ct);
        await SaveOrConflictAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStopped, WorkEntityTypes.Clock, c.Id, new { status = old },
            new { work_order_id = workOrderId, kind = Kind, status = DS.Closed, closed_with_reason = true, early_close = early }, reason, SiteId: siteId), ct);
    }

    /// <summary>DC6 for one clock: satisfied at <paramref name="at"/> (late when after its due; early_close before its earliest close), an open pause ends "closed".</summary>
    private async Task SatisfyCoreAsync(WorkOrderClock c, Guid? workOrderId, Guid siteId, DateTimeOffset at, CancellationToken ct)
    {
        var old = c.DeadlineStatus;
        c.DeadlineStatus = DS.Satisfied;
        c.SatisfiedAt = at;
        c.StoppedAt = at;
        await EndOpenPauseAsync(c, at, ct);
        await db.SaveChangesAsync(ct);
        var late = c.DueAt is { } dueAt ? at > dueAt : SiteDateMath.ToSiteLocalDate(at, c.SiteTzId!) > c.DueLocalDate;
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStopped, WorkEntityTypes.Clock, c.Id, new { status = old },
            new { work_order_id = workOrderId, kind = Kind, status = DS.Satisfied, satisfied_at = at, late, early_close = c.EarliestCloseAt is { } ec && at < ec }, null, SiteId: siteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ DC6 / DC7 order closed

    /// <summary>DC6: closing the order satisfies its open deadline clocks (late when the close's site-local date is after the due date); DC7: a template with a next template starts the next clock from the close.</summary>
    internal async Task OnOrderClosedAsync(WorkOrder w, DateTimeOffset at, CancellationToken ct)
    {
        var open = await db.Set<WorkOrderClock>().Where(c => c.WorkOrderId == w.Id && c.RuleType == Kind && c.DeadlineStatus != null
            && (DS.Open.Contains(c.DeadlineStatus) || c.DeadlineStatus == ClockPauseStatus.Paused)).OrderBy(c => c.LinkIndex).ToListAsync(ct);
        // Run 9 R1b (PEN-03, fork K552, domain rule 5): a minimum wait never blocks closing finished work; a clock satisfied before its
        // earliest close instant is recorded with early_close true (the order close is the person's decision, visible in the audit)
        foreach (var c in open)
        {
            await SatisfyCoreAsync(c, w.Id, w.SiteId, at, ct);

            var next = await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.Id == c.ClockTemplateId).Select(t => t.NextTemplateId).SingleOrDefaultAsync(ct);
            if (next is { } nextId)
            {
                try
                {
                    await NewClockAsync(w, nextId, at, "chain:" + c.Id, null, c.LinkIndex + 1, c.Id, ct);
                }
                catch (DomainException ex)
                {
                    // the chained template is retired or not in force: the first clock is still satisfied; logged without personal data
                    log.LogWarning("Chained clock template {TemplateId} not started for work order {WorkOrderId}: {Reason}", nextId, w.Id, ex.Message);
                }
            }
        }

        // Run 6 CO-R6-4 O3: closing the order also ends its pending extension requests (they could no longer be approved: DecideExtension
        // refuses a clock that is no longer open), the sibling of the cancel path
        await WithdrawPendingExtensionsAsync(w, "order closed", "close", ct);
    }

    // ------------------------------------------------------------------------------------------------ order cancelled or declined

    /// <summary>
    /// Review fix round 1 (F3): cancelling or declining the order closes its RUNNING and EXTENDED deadline clocks in the same transaction
    /// (status closed, closed_reason_text "order cancelled" / "order declined", stopped_at), each audited workorders.clock.stopped on the clock
    /// (the DC8 close event). RULING: a breached clock stays breached (its breach is a recorded fact; it is not closed). The breach job only
    /// reads running and extended clocks, so a closed clock never breaches afterwards. Review fix round 2 (G6): a pending extension request of a
    /// clock closed here is withdrawn with the same reason (audited as <see cref="WithdrawExtensionAsync"/> audits a withdrawal). Run 9 R1b:
    /// a PAUSED clock closes too (its pause ends "closed"); a block-mode minimum wait that has not elapsed refuses the cancel (409, PEN-03-AC3).
    /// </summary>
    internal async Task OnOrderCancelledAsync(WorkOrder w, string transition, DateTimeOffset at, CancellationToken ct)
    {
        var why = transition == WorkOrderTransitions.Decline ? "order declined" : "order cancelled";
        var open = await db.Set<WorkOrderClock>().Where(c => c.WorkOrderId == w.Id && c.RuleType == Kind
                && (c.DeadlineStatus == DS.Running || c.DeadlineStatus == DS.Extended || c.DeadlineStatus == ClockPauseStatus.Paused))
            .OrderBy(c => c.LinkIndex).ToListAsync(ct);
        EnsureNoBlockedWait(open, transition == WorkOrderTransitions.Decline ? "declined" : "cancelled");
        foreach (var c in open)
        {
            var old = c.DeadlineStatus;
            var early = c.EarliestCloseAt is { } e && clock.UtcNow < e;
            c.DeadlineStatus = DS.Closed;
            c.ClosedReasonText = why;
            c.StoppedAt = at;
            await EndOpenPauseAsync(c, clock.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStopped, WorkEntityTypes.Clock, c.Id, new { status = old },
                new { work_order_id = w.Id, kind = Kind, status = DS.Closed, closed_reason_text = why, cause = transition, regulated = c.Regulated, early_close = early }, why, SiteId: w.SiteId), ct);
        }

        // review fix round 2 (G6) and round 3 (H2): EVERY pending (requested) extension of the order's deadline clocks ends with the order, whatever
        // the clock's status (a breached clock stays breached but its request is withdrawn): withdrawn (nobody decided), decided_at now, no decider,
        // the reason in decision_reason; audited as the withdraw path writes it (clock.retargeted)
        await WithdrawPendingExtensionsAsync(w, why, transition, ct);

        if (open.Count > 0) log.LogInformation("Work order {WorkOrderId}: {Count} deadline clock(s) closed by the {Transition}", w.Id, open.Count, transition);
    }

    /// <summary>
    /// Review fix rounds 2-3 (G6, H2), shared since Run 6 CO-R6-4 O3: EVERY pending (requested) extension of the order's deadline clocks ends
    /// with the order (cancel, decline or close), whatever the clock's status: withdrawn (nobody decided), decided_at now, no decider, the reason
    /// in decision_reason; audited as the withdraw path writes it (workorders.clock.retargeted) in the caller's unit of work.
    /// </summary>
    private async Task WithdrawPendingExtensionsAsync(WorkOrder w, string why, string cause, CancellationToken ct)
    {
        var clockIds = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.WorkOrderId == w.Id && c.RuleType == Kind).Select(c => c.Id).ToListAsync(ct);
        var pending = await db.Set<WorkOrderClockExtension>().Where(e => clockIds.Contains(e.ClockId) && e.Status == ES.Requested).ToListAsync(ct);
        foreach (var e in pending)
        {
            e.Status = ES.Withdrawn;
            e.DecidedAt = clock.UtcNow;
            e.DecisionReason = why;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockExtension, e.Id, new { extension = ES.Requested },
                new { work_order_id = w.Id, clock_id = e.ClockId, extension = ES.Withdrawn, cause }, why, SiteId: w.SiteId), ct);
        }
    }

    // ------------------------------------------------------------------------------------------------ DC5 breach (the clock job)

    /// <summary>
    /// DC5: open deadline clocks whose due date has passed in their site zone are set breached exactly once (conditional on the open status).
    /// Review fix round 1: the audit's old status is the clock's real status before the breach (running or extended, F6); each clock is
    /// isolated by a savepoint (as the response clocks in <see cref="WorkOrderClockBreach"/>), so a zone that cannot be resolved or any other
    /// failure of one clock rolls back that clock only and the job carries on (F8). Logged with counts and clock ids only. Run 9 R1b: hour
    /// clocks (a due instant) are left to the hour job (HourClockJobs) and paused clocks are not open, so neither is breached here.
    /// </summary>
    internal async Task<(int Breached, int Failed)> BreachDueAsync(CancellationToken ct)
    {
        // review fix round 2 (G5): the open clocks are read as a projection (no tracking) and the due test runs in memory, as before F8; only the
        // due clocks are loaded and updated, one savepoint each, and the change tracker is cleared after every clock
        var open = await db.Set<WorkOrderClock>().AsNoTracking()
            .Where(c => c.RuleType == Kind && c.DueAt == null && (c.DeadlineStatus == DS.Running || c.DeadlineStatus == DS.Extended)).OrderBy(c => c.DueLocalDate).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.SiteTzId, c.DueLocalDate }).ToListAsync(ct);
        int breached = 0, failed = 0;
        var due = new List<Guid>();
        foreach (var x in open)
        {
            if (x.SiteTzId is null || x.DueLocalDate is null) continue;
            try
            {
                if (SiteDateMath.Today(clock, x.SiteTzId) > x.DueLocalDate) due.Add(x.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++; // a zone that cannot be resolved fails this clock only (F8)
                log.LogWarning(ex, "Deadline clock breach check failed for clock {ClockId}", x.Id);
            }
        }

        foreach (var id in due)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(BreachSavepoint, ct);
            try
            {
                if (await BreachIfDueAsync(id, ct)) breached++;
                if (tx is not null) await tx.ReleaseSavepointAsync(BreachSavepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(BreachSavepoint, CancellationToken.None);
                log.LogWarning(ex, "Deadline clock breach check failed for clock {ClockId}", id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        if (breached > 0 || failed > 0) log.LogInformation("Deadline clock job breached {Count} clock(s); {Failed} failed", breached, failed);
        return (breached, failed);
    }

    private const string BreachSavepoint = "deadline_clock_breach";

    private async Task<bool> BreachIfDueAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().SingleAsync(c => c.Id == id, ct);
        if (row.DeadlineStatus is not (DS.Running or DS.Extended) || row.SiteTzId is null || row.DueLocalDate is null || row.DueAt is not null) return false;
        if (SiteDateMath.Today(clock, row.SiteTzId) <= row.DueLocalDate) return false;
        var old = row.DeadlineStatus; // F6: captured before the update (running or extended)
        row.DeadlineStatus = DS.Breached;
        row.BreachedAt = clock.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct); // row_version is the concurrency token: a second worker's write conflicts, so a clock breaches once
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(row).State = EntityState.Detached;
            return false;
        }

        var (siteId, number) = await SiteAndNumberAsync(row, ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockBreached, WorkEntityTypes.Clock, row.Id, new { status = old },
            new
            {
                work_order_id = row.WorkOrderId, number, kind = Kind, status = DS.Breached, due_local_date = row.DueLocalDate, site_tz_id = row.SiteTzId, regulated = row.Regulated,
                subject_kind = row.SubjectKind, subject_id = row.SubjectId,
            },
            null, SiteId: siteId), ct);
        return true;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<WorkOrder> VisibleAsync(Guid workOrderId, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == workOrderId, ct) ?? throw new NotFoundException(OrderEntity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, OrderEntity, ct);
        return w;
    }

    private async Task<(WorkOrder W, WorkOrderClock C)> ClockAsync(Guid workOrderId, Guid clockId, CancellationToken ct, bool track = false)
    {
        var w = await VisibleAsync(workOrderId, ct);
        var q = track ? db.Set<WorkOrderClock>() : db.Set<WorkOrderClock>().AsNoTracking();
        var c = await q.SingleOrDefaultAsync(x => x.Id == clockId && x.WorkOrderId == w.Id && x.RuleType == Kind, ct) ?? throw new NotFoundException(ClockEntity);
        return (w, c);
    }

    /// <summary>Now plus the platform clock-skew tolerance (rule data platform.security_defaults / clock.skew_tolerance_seconds).</summary>
    private async Task<DateTimeOffset> LatestAllowedAsync(CancellationToken ct) =>
        clock.UtcNow.AddSeconds(await rules.IntAsync(RuleSets.Security, SkewKey, ct));

    private const string SkewKey = "clock.skew_tolerance_seconds";

    private string ActorKindOf() => access.IsSystem ? "system" : "human";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
