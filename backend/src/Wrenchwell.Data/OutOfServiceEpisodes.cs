using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 3 R6a (F101; Closeout spec 10.1; WOM-47): the open out-of-service episode of an asset, read from app.asset_status_event (no
/// second table). An episode is open when, after the asset's last status event that left out of service, an event with source
/// out_of_service put it out of service; the episode belongs to that event's work order. Shared by the asset status path (the
/// return-to-service gate) and the work order closeout (verification, return to service, cancel guard).
/// </summary>
public static class OutOfServiceEpisodes
{
    public const string Source = "out_of_service";
    private const string OutOfServiceStatus = "out_of_service";

    /// <summary>Run 12 R4 (F528, M125): the sources of an episode started by a check (pre-use item, inspection finding, step limit); its order is the defect or follow-up order.</summary>
    public static readonly IReadOnlyList<string> CheckSources = ["preuse", "inspection", "step_limit"];

    // Run 13 R4 (FLT-48, M219): an official order record opens an episode too (no work order on its event)
    private static bool Opens(string? source) => source == Source || source == Run13FleetR4Values.SourceOfficialOrder || (source is not null && CheckSources.Contains(source));

    /// <summary>
    /// Run 13 R4 (FLT-48-AC3): true when the asset's open episode was set by an official order record and <paramref name="workOrderId"/> is one
    /// of that asset's order records' repair work orders (an open link of kind work_order from a pack record of the asset): its return-to-service
    /// sign-off is recorded on that work order.
    /// </summary>
    public static async Task<bool> OpenByOrderOfAsync(AppDbContext db, Guid assetId, Guid workOrderId, CancellationToken ct)
    {
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId)
            .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Select(e => new { e.ToStatus, e.Source }).ToListAsync(ct);
        var opening = events.TakeWhile(e => e.ToStatus == OutOfServiceStatus).FirstOrDefault(e => Opens(e.Source));
        if (opening?.Source != Run13FleetR4Values.SourceOfficialOrder) return false;
        // Run 13 Gate 4 code review round 1 (ruling F1295; follows CS13-11): the order record is matched on its EFFECTIVE vehicle (FLT-58: the
        // latest vehicle correction, else asset_id; the PackRecordVehicles rule), so after a correction from V1 to V2 the order's repair work
        // order signs V2's return; the vehicle first named is no longer this order's (it keeps its WOM-47 sign-off and fails safe)
        var linked = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                            join r in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals r.Id
                            where l.LinkKind == "work_order" && l.TargetId == workOrderId && l.EndedAt == null
                            select new { r.Id, r.AssetId }).Distinct().ToListAsync(ct);
        if (linked.Count == 0) return false;
        var effective = await PackRecordVehicles.EffectiveAsync(db, [.. linked.Select(x => (x.Id, x.AssetId))], ct);
        return effective.Values.Any(v => v == assetId);
    }

    /// <summary>The work order whose out-of-service episode of the asset is open (null when none is open). Guid.Empty for an episode without an order.</summary>
    public static async Task<Guid?> OpenOrderAsync(AppDbContext db, Guid assetId, CancellationToken ct)
    {
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId)
            .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Select(e => new { e.ToStatus, e.Source, e.WorkOrderId }).ToListAsync(ct);
        foreach (var e in events)
        {
            if (e.ToStatus != OutOfServiceStatus) return null;
            if (Opens(e.Source)) return e.WorkOrderId ?? Guid.Empty;
        }

        return null;
    }

    /// <summary>
    /// Run 14 R7 (FX14-1, K2): the opening status event of the asset's open out-of-service episode (null when none is open): the same reading as
    /// <see cref="OpenOrderAsync"/> (latest events first, the run of out-of-service rows, the first that opens an episode), its event id.
    /// </summary>
    public static async Task<Guid?> OpenEpisodeEventAsync(AppDbContext db, Guid assetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId)
            .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Select(e => new { e.Id, e.ToStatus, e.Source }).ToListAsync(ct);
        foreach (var e in events)
        {
            if (e.ToStatus != OutOfServiceStatus) return null;
            if (Opens(e.Source)) return e.Id;
        }

        return null;
    }

    /// <summary>Whether the order ever took the asset (any asset when null) out of service (an open or closed episode; spec 6.2 rows 2-3).</summary>
    public static Task<bool> AnyForOrderAsync(AppDbContext db, Guid workOrderId, CancellationToken ct) =>
        db.Set<AssetStatusEvent>().AsNoTracking().AnyAsync(e => e.WorkOrderId == workOrderId && e.Source == Source && e.ToStatus == OutOfServiceStatus, ct);
}
