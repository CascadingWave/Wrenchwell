using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 3 R5a (F69, D14; WOM-19): downtime recorded from a work order goes through the asset's own status rules (the reason list,
/// the effective time never before the latest status event and never in the future, a back-date needs a reason) and writes the
/// same app.asset_status_event row and audit event as <see cref="ChangeStatusAsync"/>, with source work_order and the order id.
/// The person was authorized through the order by the caller (work_orders.execute or work_orders.edit at the order's site, the
/// asset on the order), so the asset edit permission is not asked here; nothing but the status changes.
/// </summary>
public sealed partial class AssetService : IWorkOrderDowntime
{
    private const string WorkOrderSource = "work_order";

    public async Task<WorkOrderStatusResult> RecordAsync(WorkOrderStatusChange change, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == change.AssetId, ct) ?? throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!AssetStatuses.IsLive(asset.Status)) throw new ConflictException("A retired or disposed asset takes no downtime.");
        if (!change.Down && asset.Status != AssetStatuses.OutOfService)
        {
            throw new CodedException(409, "asset_not_down", "The asset is not out of service, so it cannot be marked back up.");
        }

        // R6a F101: while an out-of-service episode is open, the asset returns to service only with the sign-off (WOM-47)
        var source = change.Source ?? WorkOrderSource;
        // Run 13 Gate 4 (CS13-1 P1, CS13-2; Tier 1 candidates): a back up without a sign-off is a return to service like the status route's: an
        // open official order blocks it with no override (FLT-48-AC2), then the FLT-42 overdue regulated decision (block, or the warn-mode reason),
        // decided before anything is written. A back up with a sign-off comes from CloseoutService, which ran the same gates first.
        Wrenchwell.Modules.Assets.Contracts.OverdueReturnDecision? overdueDecision = null;
        if (!change.Down && change.SignoffRef is null) await returnGate.EnsureNoOpenOrderAsync(asset.Id, loc.SiteId, ct);
        if (!change.Down && change.SignoffRef is null) await returnGate.EnsureCalibrationPassedAsync(asset.Id, loc.SiteId, ct); // Run 15 R6 (FDA-28, F1616)
        if (!change.Down && change.SignoffRef is null) await EnsureNoOpenEpisodeAsync(asset.Id, ct);
        if (!change.Down && change.SignoffRef is null)
        {
            overdueDecision = await returnGate.DecideOverdueAsync(asset.Id, loc.SiteId, change.OverdueRegulatedReason, "downtime", change.WorkOrderId, ct);
        }

        var errors = new Dictionary<string, string[]>();
        var to = change.Down ? AssetStatuses.OutOfService : AssetStatuses.InService;
        Guid? reasonValueId = null;
        string? reasonLabel = null;
        if (change.Down)
        {
            (reasonValueId, reasonLabel) = await ReasonAsync(OutOfServiceReasons, change.ReasonValueId, null, "reasonValueId", errors, ct);
            if (reasonLabel is null && !errors.ContainsKey("reasonValueId")) errors["reasonValueId"] = ["Choose a reason: out of service needs one."];
            if (source != Wrenchwell.Data.OutOfServiceEpisodes.Source && asset.Status == AssetStatuses.OutOfService && reasonLabel is not null
                && await CurrentOutOfServiceReasonAsync(asset.Id, ct) == reasonLabel)
            {
                errors["reasonValueId"] = ["The asset is already out of service for this reason."];
            }
        }

        var (effectiveAt, backdate) = await EffectiveAsync(asset.Id, change.EffectiveAt, change.BackdateReason, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        var from = asset.Status;
        var eventId = await AddStatusEventAsync(asset, from, to, reasonValueId, null, effectiveAt, backdate, ct, source, change.WorkOrderId, change.SignoffRef, change.Id);
        asset.Status = to;
        await db.SaveChangesAsync(ct);
        var reasonChange = from == AssetStatuses.OutOfService && to == AssetStatuses.OutOfService;
        await audit.WriteAsync(new AuditEntry(reasonChange ? "asset.out_of_service_reason_changed" : "asset.status_changed", RecordType, asset.Id,
            new { status = from },
            new { status = to, reason = reasonLabel, effective_at = effectiveAt, recorded_at = clock.UtcNow, backdate_reason = backdate, source, work_order_id = change.WorkOrderId, signoff_ref = change.SignoffRef },
            reasonLabel, SiteId: loc.SiteId, FieldName: "status"), ct);
        await returnGate.AnswerOverdueAsync(overdueDecision, ct); // Run 13 Gate 4 (CS13-2): the warned return's event and notice, same unit
        return new WorkOrderStatusResult(eventId, to);
    }

    /// <summary>
    /// R6a F101 (WOM-47): an asset with an open out-of-service episode is not put back in use without the return-to-service sign-off;
    /// the refusal (409 signoff_required) names the order whose episode is open.
    /// </summary>
    private async Task EnsureNoOpenEpisodeAsync(Guid assetId, CancellationToken ct)
    {
        if (await Wrenchwell.Data.OutOfServiceEpisodes.OpenOrderAsync(db, assetId, ct) is not { } order) return;
        var number = order == Guid.Empty ? null
            : await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == order).Select(w => w.Number).SingleOrDefaultAsync(ct);
        throw new CodedException(409, SignoffRequired,
            number is null
                ? "This asset is out of service; it returns to service only with a recorded sign-off."
                : $"This asset is out of service under work order {number}; it returns to service only with the sign-off on that order.",
            new Dictionary<string, object?> { ["workOrderId"] = order == Guid.Empty ? null : order, ["workOrderNumber"] = number });
    }

    private const string SignoffRequired = "signoff_required";

    /// <summary>Run 14 R7 (FX14-1): the blocker kind of an open out-of-service episode in a retire refusal.</summary>
    private const string EpisodeBlockerKind = "out_of_service_episode";

    /// <summary>
    /// Run 14 R7 (FX14-1-AC1, AC4): the assets.retire.blocked row of a retire an open episode stops, in its own unit (the refusal survives the 409).
    /// The client-operation middleware keeps no refused answer, so a replay under the same X-Client-Operation-Id runs again: it answers the same
    /// 409 and writes no second row for that id.
    /// </summary>
    private async Task EpisodeRetireBlockedAsync(Guid assetId, Guid heldAssetId, Guid episodeId, CancellationToken ct)
    {
        if (actor.ClientOperationKey is { Length: > 0 } key && await db.Set<AuditEvent>().AsNoTracking()
                .AnyAsync(e => e.EntityId == assetId && e.Action == AssetRetireEvents.RetireBlocked && e.ClientOperationKey == key, ct))
            return;
        await refusals.WriteAsync(new AuditEntry(AssetRetireEvents.RetireBlocked, RecordType, assetId, null,
            new { asset_id = assetId, blockers = new[] { new { kind = EpisodeBlockerKind, id = episodeId, asset_id = heldAssetId } } }, null), ct);
    }
}
