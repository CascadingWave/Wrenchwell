using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Per-asset outcomes and the asset lines of an open order (Run 3 R5a: WOM-12, WOM-19 AC3, WOM-08 AC3; spec 4.2; contract F72,
/// F74). The outcome (done, not_done, failed, not_applicable), the failure time (or the unknown flag, never a blank time when
/// failed) and the notes live on the asset line, with the line's own row version (412 with the current line when stale). The
/// outcome is technician-owned (F74): once recorded by someone else it is changed only by a holder of work_orders.execute (an
/// office edit is refused with 409 technician_owned). Lines are added and removed on an open order by work_orders.edit: removal
/// marks the line removed with who, when and why (never deleted), and is refused (409 asset_line_has_work) when the line has
/// recorded steps, part lines or downtime; adding the same asset back restores its line (the asset is unique per order). The
/// derived safety flag is recomputed and audited on both; an overridden flag is never cleared silently.
/// </summary>
public sealed partial class WorkOrderService
{
    private const string LineEntity = "Asset line";
    private const int OutcomeNotesMax = 2000;
    private const int RemovalReasonMax = 500;

    public async Task<WorkOrderAssetLine> RecordOutcomeAsync(Guid id, Guid lineId, AssetOutcomeRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        var line = await db.Set<WorkOrderAsset>().SingleOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == w.Id && l.RemovedAt == null, ct) ?? throw new NotFoundException(LineEntity);
        await EnsureExecuteOrEditAsync(w, "You cannot record outcomes on work orders at this site.", ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != line.RowVersion) throw new ConcurrencyException(await LineViewAsync(line, ct));
        EnsureTakesExecutionData(w);

        var errors = new Dictionary<string, string[]>();
        var outcome = req.Outcome?.Trim();
        if (outcome is null || !AssetOutcomes.All.Contains(outcome, StringComparer.Ordinal)) errors["outcome"] = ["Choose done, not done, failed or not applicable."];
        var unknown = req.FailureTimeUnknown ?? false;
        DateTimeOffset? failedAt = null;
        if (outcome == AssetOutcomes.Failed)
        {
            if (unknown) failedAt = null;
            else if (req.FailureOccurredAt is not { } f) errors["failureOccurredAt"] = ["Enter when it failed, or mark the time unknown."];
            else if (f.ToUniversalTime() > clock.UtcNow + FutureTolerance) errors["failureOccurredAt"] = ["The failure time cannot be in the future."];
            else failedAt = f.ToUniversalTime();
        }

        var notes = Clean(req.Notes);
        if (notes is { Length: > OutcomeNotesMax }) errors["notes"] = [$"Keep the notes to {OutcomeNotesMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // F74: a technician-owned value recorded by someone else is not overwritten by an office edit
        if (line.Outcome is not null && line.UpdatedBy != Me && !access.IsSystem && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct))
        {
            throw new CodedException(409, ExecutionCodes.TechnicianOwned, "The technician recorded this outcome. Ask them to change it, or file a correction.");
        }

        var old = new { outcome = line.Outcome, failure_occurred_at = line.FailureOccurredAt, failure_time_unknown = line.FailureTimeUnknown, notes = line.Notes };
        line.Outcome = outcome;
        line.FailureOccurredAt = outcome == AssetOutcomes.Failed ? failedAt : null;
        line.FailureTimeUnknown = outcome == AssetOutcomes.Failed && unknown;
        line.Notes = notes;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.OutcomeRecorded, ExecutionEntityTypes.AssetLine, line.Id, old,
            new
            {
                work_order_id = w.Id, number = w.Number, work_order_asset_id = line.Id, asset_id = line.AssetId, outcome = line.Outcome,
                failure_occurred_at = line.FailureOccurredAt, failure_time_unknown = line.FailureTimeUnknown, notes = line.Notes,
            }, SiteId: w.SiteId), ct);
        return await LineViewAsync(line, ct);
    }

    private const int SkipReasonMax = 500;

    /// <summary>
    /// Run 4 R5 (PMS-24 AC2, K82, K88): skip a route stop with a reason (work_orders.execute at the order's site). The line becomes
    /// not_applicable with skip_reason in one UPDATE (M051 ck_work_order_asset_skip; tg_work_order_asset_skip writes the reason once, while
    /// the order is open). Allowed while the order is open (any status before completed, closed, cancelled or declined), 409 otherwise and
    /// 409 when the stop is already skipped. Audited as the outcome event (no new audit name). The steps of a skipped stop no longer count
    /// for completion (LiveStepsAsync), so the order closes with skipped stops.
    /// </summary>
    public async Task<WorkOrderAssetLine> SkipAssetLineAsync(Guid id, Guid lineId, SkipAssetLineRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        var line = await db.Set<WorkOrderAsset>().SingleOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == w.Id && l.RemovedAt == null, ct) ?? throw new NotFoundException(LineEntity);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, "You cannot skip stops on work orders at this site.", ct);
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Say why this stop is skipped.");
        if (reason.Length > SkipReasonMax) throw new ValidationException("reason", $"Keep the reason to {SkipReasonMax} characters.");
        if (w.Status is S.Completed or S.Closed or S.Cancelled or S.Declined) throw new CodedException(409, ExecutionCodes.NotOpen, "A stop is skipped only while the order is open.");
        if (line.SkipReason is not null) throw new ConflictException("This stop is already skipped.");

        var old = new { outcome = line.Outcome, skip_reason = line.SkipReason };
        line.Outcome = AssetOutcomes.NotApplicable;
        line.FailureOccurredAt = null;
        line.FailureTimeUnknown = false;
        line.SkipReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.OutcomeRecorded, ExecutionEntityTypes.AssetLine, line.Id, old,
            new { work_order_id = w.Id, number = w.Number, work_order_asset_id = line.Id, asset_id = line.AssetId, outcome = line.Outcome, skipped = true, skip_reason = reason },
            reason, SiteId: w.SiteId), ct);
        return await LineViewAsync(line, ct);
    }

    /// <summary>F72: adds an asset to an open order (work_orders.edit); the same asset removed earlier gets its line back.</summary>
    public async Task<(WorkOrderView View, bool Created)> AddAssetLineAsync(Guid id, AddAssetLineRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot change the assets of work orders at this site.", ct);
        if (req.AssetId is not { } assetId) throw new ValidationException("assetId", "Choose the asset.");
        EnsureOpenForLines(w);
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var site = (await SitesOfLocationsAsync([asset.LocationId], ct)).GetValueOrDefault(asset.LocationId);
        if (site == Guid.Empty || !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, site, ct)) throw new NotFoundException("Asset");
        if (site != w.SiteId) throw new ValidationException("assetId", "The asset must be at the work order's site.");
        if (!AssetStatuses.IsLive(asset.Status)) throw new ValidationException("assetId", "A retired or disposed asset cannot be put on a work order.");

        var line = await db.Set<WorkOrderAsset>().SingleOrDefaultAsync(l => l.WorkOrderId == w.Id && l.AssetId == asset.Id, ct);
        var created = line is null;
        if (line is { RemovedAt: null }) throw new ConflictException("This asset is already on the work order.");
        if (line is not null)
        {
            line.RemovedAt = null;
            line.RemovedBy = null;
            line.RemovalReason = null;
            line.AssetSafetySnapshot = asset.SafetyCritical;
            line.EquipmentIdentifier ??= asset.Tag;
        }
        else
        {
            var sequence = await db.Set<WorkOrderAsset>().Where(l => l.WorkOrderId == w.Id).MaxAsync(l => (int?)l.Sequence, ct) ?? 0;
            line = new WorkOrderAsset
            {
                Id = Ids.New(), WorkOrderId = w.Id, AssetId = asset.Id, Sequence = sequence + 1, EquipmentIdentifier = asset.Tag, AssetSafetySnapshot = asset.SafetyCritical,
            };
            db.Add(line);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.AssetLineAdded, ExecutionEntityTypes.AssetLine, line.Id, null,
            new { work_order_id = w.Id, number = w.Number, asset_id = asset.Id, sequence = line.Sequence, restored = !created, safety_critical = asset.SafetyCritical },
            SiteId: w.SiteId), ct);
        await RederiveSafetyFlagAsync(w, "Derived again after an asset was added", ct);
        return (await ViewAsync(w, ct), created);
    }

    /// <summary>F72 / WOM-08 AC3: marks a line removed with a reason (never deleted); refused when the line has work recorded on it.</summary>
    public async Task<WorkOrderView> RemoveAssetLineAsync(Guid id, Guid lineId, RemoveAssetLineRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        var line = await db.Set<WorkOrderAsset>().SingleOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == w.Id && l.RemovedAt == null, ct) ?? throw new NotFoundException(LineEntity);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot change the assets of work orders at this site.", ct);
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Say why the asset is removed from the order.");
        if (reason.Length > RemovalReasonMax) throw new ValidationException("reason", $"Keep the reason to {RemovalReasonMax} characters.");
        EnsureOpenForLines(w);

        var steps = await db.Set<WorkOrderStep>().AnyAsync(s => s.WorkOrderAssetId == line.Id && s.Result != StepResults.Pending, ct);
        var downtime = await db.Set<AssetStatusEvent>().AnyAsync(e => e.WorkOrderId == w.Id && e.AssetId == line.AssetId, ct);
        var parts = await db.Set<WorkOrderPartLine>().AnyAsync(p => p.WorkOrderAssetId == line.Id, ct);
        if (steps || downtime || parts || line.Outcome is not null)
        {
            throw new CodedException(409, ExecutionCodes.LineHasWork, "Work is already recorded on this asset (steps, downtime, parts or an outcome), so it stays on the order.",
                new Dictionary<string, object?> { ["steps"] = steps, ["downtime"] = downtime, ["parts"] = parts, ["outcome"] = line.Outcome is not null });
        }

        line.RemovedAt = clock.UtcNow;
        line.RemovedBy = Me;
        line.RemovalReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.AssetLineRemoved, ExecutionEntityTypes.AssetLine, line.Id, new { removed = false },
            new { work_order_id = w.Id, number = w.Number, asset_id = line.AssetId, removed = true, removed_at = line.RemovedAt, removed_by = line.RemovedBy }, reason,
            SiteId: w.SiteId), ct);
        await RederiveSafetyFlagAsync(w, "Derived again after an asset was removed", ct);
        return await ViewAsync(w, ct);
    }

    /// <summary>Asset lines change only on an open order: a Closed order takes an addendum, a completed, cancelled or declined one nothing.</summary>
    private static void EnsureOpenForLines(WorkOrder w)
    {
        EnsureTakesExecutionData(w);
        if (w.Status == S.Completed) throw new CodedException(409, ExecutionCodes.NotOpen, "The work is completed; its assets no longer change.");
    }

    private async Task<WorkOrderAssetLine> LineViewAsync(WorkOrderAsset l, CancellationToken ct)
    {
        var a = await db.Set<Asset>().AsNoTracking().SingleAsync(x => x.Id == l.AssetId, ct);
        return new WorkOrderAssetLine(l.Id, a.Id, a.Name, a.Tag, a.ShortCode, l.AssetSafetySnapshot, l.Outcome, l.FailureOccurredAt, l.FailureTimeUnknown, l.Notes, l.RowVersion,
            l.SkipReason);
    }
}
