using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DowntimeInterval = Wrenchwell.Modules.Work.Contracts.DowntimeInterval;
using V = Wrenchwell.Data.Entities.ExecutionDataValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Downtime from the work order (Run 3 R5a: WOM-19, WOM-12 AC3; Functional Spec Work Orders v1 section 7.5; D14; contract F69).
/// "Asset down" and "back up" are app.asset_status_event rows written through the asset module's status path
/// (<see cref="IWorkOrderDowntime"/>) with source work_order and the order id; there is no second downtime table. Permission
/// choice (F69, RS roles): the person needs work_orders.execute or work_orders.edit at the order's site and the asset must be a
/// live line of the order; the work order permission authorizes the status change of that asset only through this path (the
/// Technician role still has no asset status permission on the asset screen). The order's view merges the intervals per asset
/// (<see cref="DowntimeMerge"/>), so an hour is never counted twice; no combined total is stored on the order.
/// </summary>
public sealed class WorkOrderDowntimeService(
    AppDbContext db,
    IAuditWriter audit,
    WorkOrderService orders,
    IWorkOrderDowntime assets,
    IClock clock,
    ILogger<WorkOrderDowntimeService> log)
{
    private const string ManualSource = V.SourceManual;

    public async Task<(DowntimeRecordedView View, bool Replayed)> RecordAsync(Guid workOrderId, RecordDowntimeRequest req, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.EnsureExecuteOrEditAsync(w, "You cannot record downtime on work orders at this site.", ct);
        if (req.AssetId is not { } assetId) throw new ValidationException("assetId", "Choose the asset.");
        var line = await db.Set<WorkOrderAsset>().AsNoTracking().SingleOrDefaultAsync(l => l.WorkOrderId == w.Id && l.AssetId == assetId && l.RemovedAt == null, ct)
            ?? throw new NotFoundException("Asset");
        if (req.Down is not { } down) throw new ValidationException("down", "Say whether the asset is down or back up.");
        WorkOrderService.EnsureTakesExecutionData(w);
        if (down && req.ReasonId is null) throw new ValidationException("reasonId", "Choose why the asset is down.");
        var lateReason = WorkOrderService.Clean(req.LateReason);
        if (lateReason is { Length: > WorkOrderService.LateReasonMax }) throw new ValidationException("lateReason", $"Keep the reason to {WorkOrderService.LateReasonMax} characters.");

        // Run 8 MR8-10: the same id with the same payload replays the original status event; anything else is 422 (spec 2.5)
        if (req.Id is { } clientId && await db.Set<AssetStatusEvent>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == clientId, ct) is { } prior)
        {
            var priorDown = prior.ToStatus == AssetStatuses.OutOfService;
            var same = prior.AssetId == line.AssetId && prior.WorkOrderId == w.Id && priorDown == down
                       && (!down || prior.ReasonValueId == req.ReasonId)
                       && (req.OccurredAt is not { } occurred || ClientIds.SameInstant(prior.EffectiveAt, occurred));
            if (!same) throw ClientIds.Conflict("downtime record");
            var priorIntervals = (await IntervalsAsync(w.Id, [line.AssetId], ct)).GetValueOrDefault(line.AssetId) ?? [];
            return (new DowntimeRecordedView(prior.Id, line.AssetId, prior.ToStatus, priorIntervals), true);
        }

        WorkOrderStatusResult result;
        try
        {
            result = await assets.RecordAsync(new WorkOrderStatusChange(line.AssetId, w.Id, down, down ? req.ReasonId : null, req.OccurredAt?.ToUniversalTime(), lateReason,
                Id: req.Id, OverdueRegulatedReason: down ? null : req.OverdueRegulatedReason), ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("downtime record"); // the same client id arrived twice at once
        }
        catch (ValidationException ex)
        {
            // the asset module names its own fields; the order's form names them reasonId, occurredAt and lateReason
            throw new ValidationException(ex.Errors.ToDictionary(e => e.Key switch
            {
                "reasonValueId" => "reasonId",
                "effectiveAt" => "occurredAt",
                "backdateReason" => "lateReason",
                "status" => "down",
                _ => e.Key,
            }, e => e.Value), ex.Message);
        }

        await audit.WriteAsync(new AuditEntry(ExecutionEvents.DowntimeRecorded, WorkEntityTypes.WorkOrder, w.Id, null,
            new
            {
                number = w.Number, asset_id = line.AssetId, work_order_asset_id = line.Id, status_event_id = result.EventId, down, status = result.Status,
                reason_id = down ? req.ReasonId : null, occurred_at = req.OccurredAt, source = V.SourceWorkOrder,
            }, lateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Downtime {Down} recorded on asset {AssetId} from work order {WorkOrderId}", down ? "down" : "up", line.AssetId, w.Id);
        var intervals = (await IntervalsAsync(w.Id, [line.AssetId], ct)).GetValueOrDefault(line.AssetId) ?? [];
        return (new DowntimeRecordedView(result.EventId, line.AssetId, result.Status, intervals), false);
    }

    public async Task<WorkOrderDowntimeView> ViewAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == w.Id && l.RemovedAt == null
                           orderby l.Sequence
                           select new { l.Id, l.AssetId, a.Name, a.Status }).ToListAsync(ct);
        var intervals = await IntervalsAsync(w.Id, [.. lines.Select(l => l.AssetId)], ct);
        return new WorkOrderDowntimeView(w.Id, [.. lines.Select(l => new DowntimeAssetView(l.AssetId, l.Id, l.Name, l.Status, intervals.GetValueOrDefault(l.AssetId) ?? []))]);
    }

    /// <summary>
    /// The merged downtime intervals of each asset that this order took part in: the asset's out-of-service intervals derived
    /// from all its status events (any source), kept when one of the interval's events was written by this order, one span per
    /// source, then merged (D14: an hour never counts twice).
    /// </summary>
    private async Task<Dictionary<Guid, List<DowntimeIntervalView>>> IntervalsAsync(Guid workOrderId, IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => assetIds.Contains(e.AssetId))
            .OrderBy(e => e.EffectiveAt).ThenBy(e => e.Id)
            .Select(e => new { e.AssetId, e.FromStatus, e.ToStatus, e.EffectiveAt, e.Source, e.WorkOrderId }).ToListAsync(ct);
        var now = clock.UtcNow;
        var result = new Dictionary<Guid, List<DowntimeIntervalView>>();
        foreach (var group in events.GroupBy(e => e.AssetId))
        {
            var spans = new List<DowntimeSpan>();
            DateTimeOffset? start = null;
            var sources = new List<string>();
            var touched = false;
            foreach (var e in group)
            {
                var source = e.Source ?? ManualSource;
                var mine = e.WorkOrderId == workOrderId;
                if (e.ToStatus == AssetStatuses.OutOfService && e.FromStatus != AssetStatuses.OutOfService)
                {
                    start = e.EffectiveAt;
                    sources = [source];
                    touched = mine;
                }
                else if (start is { } s && e.FromStatus == AssetStatuses.OutOfService)
                {
                    if (!sources.Contains(source)) sources.Add(source);
                    touched |= mine;
                    if (e.ToStatus == AssetStatuses.OutOfService) continue; // a reason change inside the interval
                    if (touched) spans.AddRange(sources.Select(src => new DowntimeSpan(s, e.EffectiveAt, src)));
                    start = null;
                }
            }

            if (start is { } open && touched) spans.AddRange(sources.Select(src => new DowntimeSpan(open, null, src)));
            result[group.Key] = [.. DowntimeMerge.Merge(spans).Select(i => View(i, now))];
        }

        return result;
    }

    private static DowntimeIntervalView View(DowntimeInterval i, DateTimeOffset now) =>
        new(i.Start, i.End, i.Sources, decimal.Round(DowntimeMerge.Hours([i], now), 2, MidpointRounding.AwayFromZero));
}
