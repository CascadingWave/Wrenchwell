using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 13 R4 (FLT-50, FLT-51; Functional Spec Fleet R4 sections 3, 4; Addendum FL22): the facts the vehicle file cover adds to the cover
/// sheet (<see cref="CoverSheetBuilder"/>): the DVIR date range and count, the disposal date and method of a disposed vehicle, the files in
/// retention with the count on legal hold, and, when the request asked for it, the tamper line: the LATEST administrator-run audit chain
/// check of the organization (its date and result, organization-wide), or "no check on record". The packet never runs or seals the check;
/// quoting it writes reporting.packet.tamper_result_included in the job's transaction. Facts only (the cover's footer); no claim word.
/// Generic: the record type codes come from the class's vehicle_file pack data.
/// </summary>
public sealed class FleetR4VehicleCover(AppDbContext db, PacketSafetyKinds safety, IAuditWriter audit)
{
    public const string NoCheckOnRecord = "no check on record";

    public async Task AddAsync(JsonObject cover, BackgroundJobRecord job, Guid assetId, Guid? site, DateTimeOffset asOf, EffectiveAccess granted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cover);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(granted);
        // Run 13 fix round 2 (A3): the cover counts only what the requester may see, as the sections do (PacketSafetyKinds.VisiblePackRowsAsync: a
        // pack record of a type hidden from them or at a site without pack_records.view is left out; a work order needs work_orders.view at its site)
        var hidden = await safety.HiddenTypesForAsync(job.CreatedBy, ct);
        var onVehicle = await PackRecordVehicles.OnVehicleAsync(db, assetId, ct); // Run 13 Gate 4 (CS13-7): the effective vehicle (FLT-58), as the sections
        var vf = await safety.VehicleFileAsync(assetId, ct);
        var zone = (string?)cover["time_zone"] ?? "UTC";
        var dvirType = (string?)vf?["dvir_record_type"];
        var dvirs = dvirType is null || hidden.Contains(dvirType) ? [] : (await (from r in db.Set<PackRecord>().AsNoTracking()
                                                                              join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                                                              where t.Code == dvirType && onVehicle.Contains(r.Id)
                                                                              select new { r.SiteId, At = r.OccurredAt ?? r.CreatedAt }).ToListAsync(ct))
            .Where(r => granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)).Select(r => r.At).ToList();
        cover["dvir_range"] = new JsonObject
        {
            ["from"] = dvirs.Count == 0 ? null : Day(SiteDateMath.ToSiteLocalDate(dvirs.Min(), zone)),
            ["to"] = dvirs.Count == 0 ? null : Day(SiteDateMath.ToSiteLocalDate(dvirs.Max(), zone)),
            ["count"] = dvirs.Count,
        };

        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Status, a.DisposalDate, a.DisposalMethod }).SingleAsync(ct);
        if (asset.DisposalDate is { } disposed)
            cover["disposal"] = new JsonObject { ["disposal_date"] = Day(disposed), ["disposal_method"] = asset.DisposalMethod, ["text"] = $"Disposed on {Day(disposed)}: {asset.DisposalMethod}" };

        var packRecords = (await (from r in db.Set<PackRecord>().AsNoTracking()
                                  join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                  where onVehicle.Contains(r.Id)
                                  select new { r.Id, r.SiteId, t.Code }).ToListAsync(ct))
            .Where(r => !hidden.Contains(r.Code) && granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)).Select(r => r.Id);
        var orders = (await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                             join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                             where l.AssetId == assetId && l.RemovedAt == null
                             select new { w.Id, w.SiteId }).ToListAsync(ct))
            .Where(w => granted.HasForSite(Areas.WorkOrders, Actions.View, w.SiteId)).Select(w => w.Id);
        var records = packRecords.Concat(orders).Distinct().ToList();
        var stamps = await db.Set<RetentionStamp>().AsNoTracking().Where(s => records.Contains(s.RecordId)).Select(s => s.Status).ToListAsync(ct);
        var onHold = stamps.Count(s => s == "held");
        cover["files_in_retention"] = new JsonObject
        {
            ["count"] = stamps.Count, ["on_hold"] = onHold,
            ["text"] = $"Files in retention: {stamps.Count}; {onHold} files on legal hold",
        };

        if (job.PacketIncludeTamperCheck == true)
        {
            var latest = await db.Set<AuditChainVerification>().AsNoTracking().OrderByDescending(v => v.VerifiedAt).Select(v => new { v.Id, v.VerifiedAt, v.Result }).FirstOrDefaultAsync(ct);
            var text = latest is null
                ? $"Audit chain check: {NoCheckOnRecord}."
                : $"Audit chain check of {Day(SiteDateMath.ToSiteLocalDate(latest.VerifiedAt, zone))}, organization-wide, run by an administrator: {latest.Result}.";
            cover["tamper_check"] = new JsonObject
            {
                ["checked_on"] = latest is null ? null : Day(SiteDateMath.ToSiteLocalDate(latest.VerifiedAt, zone)), ["result"] = latest?.Result, ["scope"] = "organization-wide", ["text"] = text,
            };
            await audit.WriteAsync(new AuditEntry(ReportingEvents.TamperResultIncluded, ReportingEntityTypes.Export, job.Id, null,
                new { record_type = job.RelatedType, record_id = assetId, verification_id = latest?.Id, verified_at = latest?.VerifiedAt, result = latest?.Result ?? NoCheckOnRecord, scope = "organization-wide" },
                null, site), ct);
        }
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
