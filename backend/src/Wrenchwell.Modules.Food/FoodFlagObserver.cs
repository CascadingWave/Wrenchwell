using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R5 (FDA-06-AC3, AC4; spec Pack D R5 4.2; RS 4): a person set the food-contact surface value on an asset that has open work: the food
/// safety audience at the site (the notice type's audience role, else the site's Administrators) is told once per flag assignment (the dedupe
/// key), with one food.flag.change_noticed row. Any other value, a clear, or an asset with no open work sends nothing; a refused attempt never
/// reaches here. The notice states the fact only: the flag and the number of open work orders.
/// </summary>
public sealed class FoodFlagObserver(AppDbContext db, IAudienceNotifier audience, IAuditWriter audit, Wrenchwell.SharedKernel.IActorContext actor) : IAssetFlagObserver
{
    public async Task OnFlagChangedAsync(Guid assetId, Guid siteId, string flagCode, bool set, Guid flagAssignmentId, CancellationToken ct = default)
    {
        if (!set || flagCode != FoodPack.FlagContact) return;
        var open = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                          where l.AssetId == assetId && l.RemovedAt == null && FoodPack.OpenStates.Contains(w.Status)
                          select w.Id).Distinct().CountAsync(ct);
        if (open == 0) return;
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Tag, a.Name }).SingleOrDefaultAsync(ct);
        var data = new Dictionary<string, string>
        {
            ["asset"] = asset is null ? string.Empty : $"{asset.Tag} {asset.Name}", ["flag"] = flagCode, ["open_work_orders"] = open.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["link"] = $"/assets/{assetId}",
        };
        var sent = await audience.SendAsync(FoodPack.FlagChangedNotice, siteId, data, "asset", assetId, $"foodflag:{flagAssignmentId:N}", [actor.ActorId], ct); // the person who set it is not told of their own act
        if (sent.Count == 0) return;
        await audit.WriteAsync(new AuditEntry(FoodEvents.FlagChangeNoticed, "asset", assetId, null,
            new { asset_id = assetId, flag = flagCode, flag_assignment_id = flagAssignmentId, open_work_orders = open, audience_count = sent.Count, fallback = sent.Fallback },
            null, SiteId: siteId), ct);
    }
}
