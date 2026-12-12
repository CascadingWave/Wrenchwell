using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R5a: the order-level guards the execution services share (time, downtime, parts, other costs, files, asset lines):
/// who may record on the order, which statuses take a write (a Closed order answers 409 use_addendum until the addendum ships
/// in R6; Cancelled and Declined are sealed), the late-entry timing as field errors, and the derived safety flag.
/// </summary>
public sealed partial class WorkOrderService
{
    /// <summary>The caller as a person (the system actor when a job or seed acts).</summary>
    internal Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    internal WorkAccess Access => access;

    /// <summary>A write to the order's execution data: 409 use_addendum on Closed (R6 builds the addendum), 409 wo_sealed on Cancelled or Declined.</summary>
    internal static void EnsureTakesExecutionData(WorkOrder w)
    {
        if (w.Status == S.Closed)
        {
            throw new CodedException(409, ExecutionCodes.UseAddendum, "This work order is closed. A change to a closed order is a dated addendum.");
        }

        if (S.IsSealed(w.Status)) throw new CodedException(409, WorkOrderCodes.Sealed, "This work order is cancelled or declined and takes no more changes.");
    }

    /// <summary>F69, F70, F71, F72 (RS roles): work_orders.execute or work_orders.edit at the order's site, else 403.</summary>
    internal async Task EnsureExecuteOrEditAsync(WorkOrder w, string message, CancellationToken ct)
    {
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)) return;
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, ct)) return;
        throw new ForbiddenException(message);
    }

    /// <summary>Whether the caller holds the order now (a live person assignee or a member of a live team assignee).</summary>
    internal async Task<bool> HoldsAsync(WorkOrder w, CancellationToken ct) => access.IsSystem || (await notices.HoldersAsync(w.Id, ct)).Contains(access.ActorId);

    /// <summary>The late-entry margin in minutes (rule data workorders.timestamps, key workorders.late_margin_minutes).</summary>
    internal async Task<decimal> LateMarginAsync(CancellationToken ct) => await rules.IntAsync(RuleSets.WorkOrderTimestamps, RuleSets.WorkOrderLateMarginMinutes, ct);

    /// <summary>
    /// A user-entered time against the server clock (spec 2.4) as field errors: in the future beyond the clock-skew tolerance is an
    /// error on <paramref name="field"/>; earlier than now by more than the margin is a late entry that needs a reason
    /// (an error on "lateReason"). Null means now.
    /// </summary>
    internal async Task<(DateTimeOffset At, bool Late, string? LateReason)> EntryTimingAsync(DateTimeOffset? at, string? lateReason, string field, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var reason = Clean(lateReason);
        if (reason is { Length: > LateReasonMax }) throw new ValidationException("lateReason", $"Keep the reason to {LateReasonMax} characters.");
        if (at is not { } t) return (now, false, null);
        if (t > now + FutureTolerance) throw new ValidationException(field, "The time cannot be in the future.");
        var margin = await LateMarginAsync(ct);
        var late = TimeEntryRules.IsLate(t, now, margin);
        if (late && reason is null) throw new ValidationException("lateReason", $"This time is more than {margin} minutes ago. Say why it is entered late.");
        return (t, late, late ? reason : null);
    }

    /// <summary>The cap of a late reason on the M039 tables (late_reason 1 to 500 characters).</summary>
    internal const int LateReasonMax = 500;

    /// <summary>
    /// WOM-08 AC3 (F72): the derived safety flag after an asset line is added or removed: a live line of a safety-critical asset,
    /// a safety-critical type or closeout level, or a safety-flagged originating request. An overridden flag is never changed
    /// here (it stays as the person set it). A change is audited (safety_flagged or safety_unflagged) in the same transaction.
    /// </summary>
    internal async Task RederiveSafetyFlagAsync(WorkOrder w, string why, CancellationToken ct)
    {
        if (w.SafetyFlagOverriddenBy is not null) return;
        var flaggedAssets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                                   join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                                   where l.WorkOrderId == w.Id && l.RemovedAt == null && (l.AssetSafetySnapshot || a.SafetyCritical)
                                   select a.Id).ToListAsync(ct);
        var typeCode = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == w.TypeId).Select(v => v.Code).SingleOrDefaultAsync(ct);
        var typeFlag = typeCode == CloseoutLevels.SafetyCritical || w.CloseoutLevel == CloseoutLevels.SafetyCritical;
        var requestFlag = w.RequestId is { } rid && await db.Set<WorkRequest>().AsNoTracking().AnyAsync(r => r.Id == rid && r.SafetyFlag, ct);
        var derived = flaggedAssets.Count > 0 || typeFlag || requestFlag;
        if (derived == w.SafetyFlag) return;
        // Run 4 R1b CO-2 (I-6 ruling): the stricter mode set at start stays; once work has started a removed line never lowers it
        if (!derived && ModeSetAtStart(w.Status)) return;
        var old = w.SafetyFlag;
        w.SafetyFlag = derived;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(derived ? WorkOrderEvents.SafetyFlagged : ExecutionEvents.SafetyUnflagged, WorkEntityTypes.WorkOrder, w.Id,
            new { safety_flag = old }, new { number = w.Number, safety_flag = derived, source_asset_ids = flaggedAssets, source_type = typeFlag ? typeCode : null },
            why, SiteId: w.SiteId), ct);
    }

    /// <summary>Run 4 R1b CO-2 (I-6): from the start of work the verification mode (the safety flag) is set and can no longer be lowered.</summary>
    internal static bool ModeSetAtStart(string status) => status is S.InProgress or S.OnHold or S.Completed;

    /// <summary>A person's display name (null when unknown).</summary>
    internal async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }
}
