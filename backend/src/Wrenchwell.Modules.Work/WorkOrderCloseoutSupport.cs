using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R6a: the parts of the work order core the closeout service (<see cref="CloseoutService"/>) builds on - the status step with
/// its status event, audit, clock and notices (WO9 implicit start, WO12, WO13, WO14), the step and gate checks, the type change
/// that lowers the closeout level (WOM-03 AC3, spec 5: work_orders.override and a reason, audited level_overridden) and the
/// out-of-service guard of the cancel (F101).
/// </summary>
public sealed partial class WorkOrderService
{
    // ------------------------------------------------------------------------------------------------ WOM-03 AC3 type change

    internal sealed record LevelChange(string From, string To, bool Lowered, string? Reason, Guid OldType, Guid NewType);

    private static int LevelRank(string level) => Array.IndexOf(CloseoutLevels.All, level);

    /// <summary>
    /// PATCH typeId (spec 5): the closeout level follows the new type; lowering it needs work_orders.override at the site (403) and a
    /// reason (422 on overrideReason); raising needs work_orders.edit only.
    /// </summary>
    private async Task<LevelChange?> TypeChangeAsync(WorkOrder w, Guid? typeId, string? reason, Dictionary<string, string[]> errors,
        List<(string Field, object? Old, object? New)> changes, CancellationToken ct)
    {
        if (typeId is not { } t)
        {
            errors["typeId"] = ["Choose a type from the list."];
            return null;
        }

        if (t == w.TypeId) return null;
        var value = await ListValueAsync(t, WorkOrderLists.Type, ct);
        var setting = await db.Set<WorkOrderTypeSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.TypeValueId == t, ct);
        if (value is not { Active: true } || setting is null)
        {
            errors["typeId"] = ["Choose an active type from the list."];
            return null;
        }

        var lowered = LevelRank(setting.CloseoutLevel) < LevelRank(w.CloseoutLevel);
        var clean = Clean(reason);
        if (lowered)
        {
            await access.EnsureAsync(Areas.WorkOrders, Actions.Override, w.SiteId, "Lowering the closeout level needs the override permission.", ct);
            if (clean is null) errors["overrideReason"] = ["Give the reason for lowering the closeout level."];
            else if (clean.Length > LongTextMax) errors["overrideReason"] = [$"Keep the reason to {LongTextMax} characters."];
        }

        changes.Add(("typeId", w.TypeId, t));
        if (setting.CloseoutLevel != w.CloseoutLevel) changes.Add(("closeoutLevel", w.CloseoutLevel, setting.CloseoutLevel));
        return new LevelChange(w.CloseoutLevel, setting.CloseoutLevel, lowered, clean, w.TypeId, t);
    }

    private async Task LevelOverriddenAsync(WorkOrder w, LevelChange c, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.LevelOverridden, WorkEntityTypes.WorkOrder, w.Id,
            new { closeout_level = c.From, type_id = c.OldType },
            new { number = w.Number, closeout_level = c.To, type_id = c.NewType, overridden_by = actor.ActorId, reason = c.Reason }, c.Reason, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} closeout level lowered {From} -> {To} by override", w.Id, c.From, c.To);
    }

    // ------------------------------------------------------------------------------------------------ F101 cancel guard

    /// <summary>WO16 (F101): an order whose out-of-service episode is still open is not cancelled (409 wo_out_of_service_open).</summary>
    internal async Task EnsureNoOpenEpisodeAsync(WorkOrder w, CancellationToken ct)
    {
        var assets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                            where l.WorkOrderId == w.Id
                            select new { a.Id, a.Name }).ToListAsync(ct);
        foreach (var a in assets.DistinctBy(x => x.Id))
        {
            if (await OutOfServiceEpisodes.OpenOrderAsync(db, a.Id, ct) == w.Id)
            {
                throw new CodedException(409, CloseoutCodes.OutOfServiceOpen,
                    $"{a.Name} is out of service under this work order. Return it to service with a sign-off before cancelling.",
                    new Dictionary<string, object?> { ["assetId"] = a.Id });
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ for the closeout service

    /// <summary>WO12 "who may do it" (MOB-24 AC4): work_orders.execute at the site and holding the order, or a supervisor (work_orders.assign).</summary>
    internal async Task<bool> MayCompleteAsync(WorkOrder w, CancellationToken ct)
    {
        if (access.IsSystem) return true;
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)) return false;
        return await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct) || await HoldsAsync(w, ct);
    }

    /// <summary>The required steps still without a result (C10), and whether one belongs to a template that produces an inspection record.</summary>
    internal async Task<(IReadOnlyList<StepSnapshot> Missing, bool Inspection)> PendingRequiredStepsAsync(Guid workOrderId, CancellationToken ct)
    {
        var steps = await LiveStepsAsync(workOrderId, ct);
        var missing = StepResultRules.MissingForCompletion([.. steps.Select(Snapshot)]);
        if (missing.Count == 0) return ([], false);
        var templateIds = steps.Where(s => missing.Any(m => m.Id == s.Id)).Select(s => s.SourceTemplateId).Distinct().ToList();
        var inspection = await db.Set<ChecklistTemplate>().AnyAsync(t => templateIds.Contains(t.Id) && t.ProducesInspectionRecord, ct);
        return (missing, inspection);
    }

    /// <summary>The R4a refusal of a completion with a pending inspection step (409 inspection_incomplete naming the steps).</summary>
    internal Task EnsureStepsCompleteForCloseoutAsync(WorkOrder w, CancellationToken ct) => EnsureStepsCompleteAsync(w, ct);

    /// <summary>Spec 11: a required number, photo or signature step is still empty.</summary>
    internal async Task<bool> RequiredValueStepEmptyAsync(Guid workOrderId, CancellationToken ct) =>
        StepResultRules.NothingFoundMissing([.. (await LiveStepsAsync(workOrderId, ct)).Select(Snapshot)]).Count > 0;

    /// <summary>Whether the start gate has anything to acknowledge (fails closed: an unreadable gate needs acknowledging).</summary>
    internal async Task<bool> GateNeedsAcknowledgementAsync(WorkOrder w, CancellationToken ct)
    {
        try
        {
            return !StartGate.Evaluate(GateInputOf(await SafetyDataAsync(w, ct), await PermitNowAsync(ct), false)).Ready; // Run 9 Gate 4 H4: the database clock
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DomainException)
        {
            log.LogError(ex, "Start gate of work order {WorkOrderId} could not be evaluated for the implicit start", w.Id);
            return true;
        }
    }

    /// <summary>F99 / spec 11: why the first result or Mark complete cannot start the order implicitly (null = it can).</summary>
    internal async Task<string?> ImplicitStartRefusalAsync(WorkOrder w, CancellationToken ct)
    {
        if (w.Status is not (S.Approved or S.Planned or S.Scheduled)) return "Start the work order before completing it.";
        if (!ThreeTap.ImplicitStart(w.Status, await GateNeedsAcknowledgementAsync(w, ct))) return "Start the work order first: its safety checks need acknowledging.";
        if (!access.IsSystem && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)) return "You cannot start work orders at this site.";
        if (await StartBlockedAsync(w.Id, ct)) return "A re-approval is pending; the work cannot start yet.";
        // Developer fork (R6a): only a person already holding the order starts it implicitly; nobody takes an order by a result tap
        if (!access.IsSystem && !await HoldsAsync(w, ct)) return "Start the work order before recording on it.";
        if (!(await StartAssigneeAsync(w, ct)).Allowed) return "This work order is assigned to someone else.";
        var missing = await customFields.MissingAsync(w.TypeId, w.Id, [], [CustomFieldRequiredAt.Create, CustomFieldRequiredAt.Start], ct);
        return missing.Count > 0 ? "Fill in " + string.Join(", ", missing.Select(m => m.Label)) + " and start the work first." : null;
    }

    /// <summary>F99: WO9 performed implicitly (the started status event flagged implicit_start; the starter takes an unassigned order).</summary>
    internal async Task ImplicitStartAsync(WorkOrder w, CancellationToken ct)
    {
        var (_, take) = await StartAssigneeAsync(w, ct);
        var rulesNow = await RulesOfAsync(w, ct);
        var now = clock.UtcNow;
        await CommitTransitionAsync(w, T.Start, S.InProgress, new Timing(now, false, null), now, null, null, rulesNow.ApprovalApplies, false, ct, implicitStart: true);
        if (take) await TakeOnStartAsync(w, ct);
        log.LogInformation("Work order {WorkOrderId} started implicitly", w.Id);
    }

    /// <summary>The step service's implicit start (the first result or "Nothing found" on a ready order); false when it does not apply.</summary>
    internal async Task<bool> TryImplicitStartAsync(Guid workOrderId, CancellationToken ct)
    {
        var w = await VisibleAsync(workOrderId, ct, track: true);
        if (await ImplicitStartRefusalAsync(w, ct) is not null) return false;
        await ImplicitStartAsync(w, ct);
        return true;
    }

    /// <summary>One status step of the closeout (WO12 complete, WO13 return, WO14 close): status event, audit, clock and notices.</summary>
    internal async Task CommitCloseoutStepAsync(WorkOrder w, string code, string to, DateTimeOffset occurred, bool late, string? lateReason, string? reasonText,
        IReadOnlyDictionary<string, object?>? extra, CancellationToken ct, string? pmFinding = null, string? pmFindingNote = null)
    {
        var rulesNow = await RulesOfAsync(w, ct);
        await CommitTransitionAsync(w, code, to, new Timing(occurred, late, lateReason), clock.UtcNow, null, reasonText, rulesNow.ApprovalApplies, false, ct, extra: extra,
            pmFinding: pmFinding, pmFindingNote: pmFindingNote);
    }

    /// <summary>R4a IN1/IN2 at completion (the order's inspection records, in the same transaction).</summary>
    internal Task RecordInspectionsAtAsync(WorkOrder w, DateTimeOffset occurred, bool late, string? lateReason, CancellationToken ct) =>
        RecordInspectionsAsync(w, new Timing(occurred, late, lateReason), clock.UtcNow, ct);

    internal Task<IReadOnlyList<Guid>> RequiredQualificationIdsAsync(WorkOrder w, CancellationToken ct) => OrderTypeQualificationsAsync(w, ct); // K527: the verifier block stays as built

    internal Task<WorkOrderTypeSetting?> TypeSettingAsync(Guid typeId, CancellationToken ct) =>
        db.Set<WorkOrderTypeSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.TypeValueId == typeId, ct);
}
