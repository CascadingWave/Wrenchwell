using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13 R4 (FLT-48-AC1, AC6; FL21; spec 3, 4): the out-of-service episode an official order record sets, through the out-of-service path, in
/// the order's transaction: the asset row is locked; a vehicle already out of service keeps its open episode (no second one: episode_reused
/// true); otherwise one status event with source official_order, the reason value the layout names (in the core "Out-of-service reason" list)
/// and the reason text; asset.status_changed and assets.outofservice.set_by_order (the order record, episode_reused). Generic: the source, the
/// reason value code and the text are the layout's data.
/// </summary>
public sealed class OfficialOrderOutOfService(AppDbContext db, IAuditWriter audit, IClock clock, IAssetStructureReader structure, IOutOfServiceService outOfService)
    : IOfficialOrderOutOfService
{
    public async Task<OfficialOrderResult> SetAsync(Guid assetId, Guid orderRecordId, string reasonText, string? reasonValueCode, CancellationToken ct = default)
    {
        var status = await outOfService.LockStatusAsync(assetId, ct) ?? throw new NotFoundException("Asset");
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == assetId, ct);
        var loc = await structure.LocationAsync(asset.LocationId, ct);
        var reused = status == AssetStatuses.OutOfService;
        Guid? eventId = null;
        if (!reused)
        {
            if (!AssetStatuses.IsLive(status)) throw new CodedException(409, "asset_not_live", "Only a vehicle in use can be put out of service by an order.");
            Guid? reasonValue = null;
            if (reasonValueCode is not null)
            {
                reasonValue = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                                     join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                                     where l.NameNormalized == AssetService.OutOfServiceReasons && v.Code == reasonValueCode
                                     select (Guid?)v.Id).FirstOrDefaultAsync(ct);
            }

            var now = clock.UtcNow;
            var at = now;
            var last = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == asset.Id).MaxAsync(e => (DateTimeOffset?)e.EffectiveAt, ct);
            if (last is { } l0 && at < l0) at = l0;
            var id = Ids.New();
            db.Add(new AssetStatusEvent
            {
                OrgId = asset.OrgId, Id = id, AssetId = asset.Id, FromStatus = status, ToStatus = AssetStatuses.OutOfService, ReasonText = reasonText, ReasonValueId = reasonValue,
                EffectiveAt = at, LocationIdAtTime = asset.LocationId, Source = OutOfServiceSources.OfficialOrder,
            });
            await db.SaveChangesAsync(ct);
            asset.Status = AssetStatuses.OutOfService;
            await db.SaveChangesAsync(ct);
            eventId = id;
            await audit.WriteAsync(new AuditEntry("asset.status_changed", AssetService.RecordType, asset.Id, new { status },
                new { status = AssetStatuses.OutOfService, reason = reasonText, effective_at = at, recorded_at = now, source = OutOfServiceSources.OfficialOrder }, reasonText,
                SiteId: loc?.SiteId, FieldName: "status"), ct);
        }

        await audit.WriteAsync(new AuditEntry(AssetsFleetR4Events.SetByOrder, AssetService.RecordType, asset.Id, null,
            new
            {
                asset_id = asset.Id, source = OutOfServiceSources.OfficialOrder, order_record_id = orderRecordId, reason = reasonText, status_event_id = eventId, from_status = status,
                episode_reused = reused,
            }, reasonText, SiteId: loc?.SiteId), ct);
        return new OfficialOrderResult(!reused, eventId, reused);
    }
}

/// <summary>
/// Run 13 R4 (FLT-48-AC2; FL21; D4a): no return to service while an order record of a type the asset's class lists in
/// return_blocking_record_types is open, and no override: 409 official_order_open naming the open repairs, with
/// assets.outofservice.return_refused_order written in its own unit (the refusal stands).
/// </summary>
public static class OfficialOrderReturn
{
    public static async Task EnsureNoOpenOrderAsync(AppDbContext db, IRefusalAudit refusals, IOpenOrderRecords orders, Guid assetId, Guid? siteId, CancellationToken ct)
    {
        var cfg = await (from a in db.Set<Asset>().AsNoTracking()
                         join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                         where a.Id == assetId
                         select c.PackConfig).SingleOrDefaultAsync(ct);
        var types = ClassPackConfig.Parse(cfg)?.ReturnBlockingRecordTypes ?? [];
        if (types.Count == 0) return;
        var open = await orders.OpenAsync(assetId, types, ct);
        if (open.Count == 0) return;
        var repairs = open.SelectMany(o => o.OpenRepairs).ToList();
        await refusals.WriteAsync(new AuditEntry(AssetsFleetR4Events.ReturnRefusedOrder, AssetService.RecordType, assetId, null,
            new { asset_id = assetId, orders = open.Select(o => new { record_id = o.RecordId, title = o.Title, open_repairs = o.OpenRepairs }).ToList() }, null, SiteId: siteId), ct);
        var text = repairs.Count > 0
            ? $"This vehicle is under an out-of-service order ({string.Join(", ", open.Select(o => o.Title))}). Open repairs: {string.Join("; ", repairs)}. It returns to service only after the order is cleared."
            : $"This vehicle is under an out-of-service order ({string.Join(", ", open.Select(o => o.Title))}). It returns to service only after the order is cleared.";
        throw new CodedException(409, AssetsFleetR4Codes.OfficialOrderOpen, text,
            new Dictionary<string, object?> { ["orders"] = open.Select(o => o.RecordId).ToList(), ["openRepairs"] = repairs });
    }
}

/// <summary>
/// Run 13 R4 (F1224, FLT-48; contract 7): the disposal guard open_official_order: an open order record of a type the class lists in
/// return_blocking_record_types blocks the disposal (blocker kind out_of_service_order, the record id); the order is cleared first.
/// </summary>
public sealed class OpenOfficialOrderDisposalGuard(AppDbContext db, IOpenOrderRecords orders) : IDisposalGuard
{
    public string Code => AssetsFleetR4Codes.GuardOpenOfficialOrder;

    public async Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        var cfg = await (from a in db.Set<Asset>().AsNoTracking()
                         join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                         where a.Id == assetId
                         select c.PackConfig).SingleOrDefaultAsync(ct);
        var types = ClassPackConfig.Parse(cfg)?.ReturnBlockingRecordTypes ?? [];
        if (types.Count == 0) return [];
        return [.. (await orders.OpenAsync(assetId, types, ct)).Select(o => new DisposalBlocker(AssetsFleetR4Codes.BlockerOutOfServiceOrder, o.RecordId, $"Out-of-service order {o.Title} is open", false))];
    }

    public Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default) => Task.CompletedTask;
}
