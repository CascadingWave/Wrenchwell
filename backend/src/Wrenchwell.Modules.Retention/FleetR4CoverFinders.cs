using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R4 (FLT-50; Functional Spec Fleet R4 section 4; Addendum FL22; M220): the cover item kinds of the vehicle file packet. Each reads only,
/// with the requester's visibility (a record type hidden from the requester finds nothing), over the asset the packet is about (record type
/// vehicle: the query's record id is the asset). Generic: the record type codes and the counts are the item's source_ref pack data.
/// </summary>
internal static class FleetR4CoverItems
{
    public static JsonObject? Source(PacketItemQuery q) => JsonNode.Parse(q.SourceRef) as JsonObject;

    /// <summary>
    /// The live PM instance of the asset whose schedule a record of the type completes (pm_schedule.completion_sources, R3): its last completion
    /// and its due date (the next due a passing record is valid through), or null. A bus test is tracked so (its interval is the PM's).
    /// </summary>
    public static async Task<(DateOnly? Last, DateOnly? Due)?> PmDueAsync(Wrenchwell.Data.AppDbContext db, Guid assetId, string recordType, CancellationToken ct)
    {
        // Run 13 fix round 2 (A4): the record type is matched as an element of completion_sources (jsonb_path_exists), never as a LIKE pattern
        // of its text, where _ is a wildcard (bus_exit_test matched busXexitXtest)
        var rows = await db.Database.SqlQuery<PmDue>($"""
            SELECT i.last_completion_local_date AS "Last", coalesce(i.effective_due_local_date, i.next_due_local_date) AS "Due"
            FROM app.pm_instance i JOIN app.pm_schedule s ON s.org_id = i.org_id AND s.id = i.pm_schedule_id
            WHERE i.asset_id = {assetId} AND i.state <> 'retired' AND s.state = 'active' AND s.completion_sources IS NOT NULL AND jsonb_path_exists(s.completion_sources, '$[*] ? (@.record_type == $t)', jsonb_build_object('t', {recordType}::text))
            ORDER BY 2 NULLS LAST LIMIT 1
            """).ToListAsync(ct);
        if (rows.Count > 0 && rows[0].Last is not null) return (rows[0].Last, rows[0].Due);
        // no live instance yet (the PM sweep has not run for the asset): the latest record of the type plus the PM's hard maximum interval
        var schedule = await db.Database.SqlQuery<PmMax>($"""
            SELECT s.hard_max_value AS "Value", s.hard_max_unit AS "Unit",
                   (SELECT e ->> 'performed_field' FROM jsonb_array_elements(s.completion_sources) e WHERE e ->> 'record_type' = {recordType} LIMIT 1) AS "Field"
            FROM app.pm_schedule s
            WHERE s.state = 'active' AND s.hard_max_value IS NOT NULL AND s.completion_sources IS NOT NULL AND jsonb_path_exists(s.completion_sources, '$[*] ? (@.record_type == $t)', jsonb_build_object('t', {recordType}::text))
            ORDER BY s.created_at LIMIT 1
            """).ToListAsync(ct);
        if (schedule.Count == 0) return null;
        var last = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          join s in db.Set<Site>().AsNoTracking() on r.SiteId equals s.Id
                          where t.Code == recordType && r.AssetId == assetId && r.LockedAt != null
                          orderby r.OccurredAt descending
                          select new { r.OccurredAt, r.CreatedAt, r.Fields, s.TimeZone }).FirstOrDefaultAsync(ct);
        if (last is null) return null;
        // the performed date is the record field the PM's completion source names (performed_field), else the occurred-at, else the creation
        var performed = schedule[0].Field is { } pf && PackRecordFields.Read(last.Fields).GetValueOrDefault(pf) is { Length: > 0 } raw
                        && DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at : last.OccurredAt ?? last.CreatedAt;
        var day = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(performed, last.TimeZone);
        var due = schedule[0].Unit == "months" ? day.AddMonths(schedule[0].Value) : day.AddDays(schedule[0].Value);
        return (day, due);
    }

    public sealed class PmMax
    {
        public int Value { get; set; }
        public string Unit { get; set; } = "days";

        public string? Field { get; set; }
    }

    public sealed class PmDue
    {
        public DateOnly? Last { get; set; }
        public DateOnly? Due { get; set; }
    }

    public static async Task<bool> HiddenAsync(IRecordVisibility visibility, PacketItemQuery q, string? type, CancellationToken ct) =>
        q.RequesterId == Guid.Empty || (type is not null && (await visibility.HiddenTypesForAsync(q.RequesterId, ct)).Contains(type));
}

/// <summary>latest_passing: the current derived valid-through of the record type on the asset (the latest passing record): found on its performed date, valid through its date.</summary>
public sealed class LatestPassingItemFinder(AppDbContext db, IRecordVisibility visibility) : IPacketItemFinder
{
    public string ItemKind => "latest_passing";

    public async Task<PacketItemFinding?> FindAsync(PacketItemQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var type = (string?)FleetR4CoverItems.Source(query)?["record_type"];
        if (type is null || await FleetR4CoverItems.HiddenAsync(visibility, query, type, ct)) return null;
        var v = await db.Set<DerivedValidity>().AsNoTracking().Where(x => x.AssetId == query.RecordId && x.RecordType == type && x.State == R6Values.ValidityCurrent)
            .OrderByDescending(x => x.ValidThrough).FirstOrDefaultAsync(ct);
        if (v is not null) return new PacketItemFinding($"pack_record:{v.RecordId}", v.PerformedOn, v.ValidThrough);
        // a type tracked by a PM it completes (a bus test): the last completion and the PM's due date
        return await FleetR4CoverItems.PmDueAsync(db, query.RecordId, type, ct) is { } pm ? new PacketItemFinding($"pm:{type}", pm.Last, pm.Due) : null;
    }
}

/// <summary>count: a count over the asset's records (late_entries: the late-entry records of a type; files_on_hold: the retention stamps on legal hold); always found, the count in the reference.</summary>
/// <remarks>
/// Run 13 Gate 4 (CS13-7): counted as the vehicle packet's facts and sections count: the records whose effective vehicle is the asset (FLT-58),
/// of a type not hidden from the requester and at a site where the requester holds pack_records.view; work orders where they hold work_orders.view.
/// </remarks>
public sealed class CountItemFinder(AppDbContext db, IRecordVisibility visibility, IAccessEvaluator access) : IPacketItemFinder
{
    public string ItemKind => "count";

    public async Task<PacketItemFinding?> FindAsync(PacketItemQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var src = FleetR4CoverItems.Source(query);
        var type = (string?)src?["record_type"];
        if (await FleetR4CoverItems.HiddenAsync(visibility, query, type, ct)) return null;
        long n;
        var granted = await access.ForUserAsync(query.RequesterId, null, ct);
        var hidden = await visibility.HiddenTypesForAsync(query.RequesterId, ct);
        var onVehicle = await PackRecordVehicles.OnVehicleAsync(db, query.RecordId, ct);
        var visible = (await (from r in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                              where onVehicle.Contains(r.Id)
                              select new { r.Id, r.SiteId, t.Code, r.LateEntry }).ToListAsync(ct))
            .Where(r => !hidden.Contains(r.Code) && granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)).ToList();
        switch ((string?)src?["count"])
        {
            case "late_entries":
                n = visible.LongCount(r => r.Code == type && r.LateEntry);
                break;
            case "files_on_hold":
                var orders = (await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                                     join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                                     where l.AssetId == query.RecordId && l.RemovedAt == null
                                     select new { w.Id, w.SiteId }).ToListAsync(ct))
                    .Where(w => granted.HasForSite(Areas.WorkOrders, Actions.View, w.SiteId)).Select(w => w.Id);
                var records = visible.Select(r => r.Id).Concat(orders).Distinct().ToList();
                n = await db.Set<RetentionStamp>().AsNoTracking().LongCountAsync(s => records.Contains(s.RecordId) && s.Status == "held", ct); // as the facts count them
                break;
            default:
                return null;
        }

        return new PacketItemFinding("count:" + n.ToString(CultureInfo.InvariantCulture), null, null);
    }
}

/// <summary>flag: outside_copy_on_file: the latest signed record of the type on the asset, read through its layout's outside_copy block: found unless it is outside with no copy on file.</summary>
public sealed class FlagItemFinder(AppDbContext db, IRecordVisibility visibility) : IPacketItemFinder
{
    public string ItemKind => "flag";

    public async Task<PacketItemFinding?> FindAsync(PacketItemQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var src = FleetR4CoverItems.Source(query);
        var type = (string?)src?["record_type"];
        if (type is null || (string?)src?["flag"] != "outside_copy_on_file" || await FleetR4CoverItems.HiddenAsync(visibility, query, type, ct)) return null;
        var t = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == type, ct);
        if (t is null) return null;
        // Run 13 Gate 4 (CS13-7): as the board reads it: the latest signed record whose effective vehicle is the asset, its fields with addenda applied
        var onVehicle = await PackRecordVehicles.OnVehicleAsync(db, query.RecordId, ct);
        var r = await db.Set<PackRecord>().AsNoTracking().Where(x => x.RecordTypeId == t.Id && onVehicle.Contains(x.Id) && x.LockedAt != null)
            .OrderByDescending(x => x.LockedAt).FirstOrDefaultAsync(ct);
        if (r is null) return null;
        var block = PackLayout.Of(t, r.LayoutVersion)?.Json["outside_copy"] as JsonObject;
        if (block is null) return new PacketItemFinding($"pack_record:{r.Id}", null, null);
        var fields = await PackRecordVehicles.EffectiveFieldsAsync(db, r.Id, r.Fields, ct);
        var outside = fields.GetValueOrDefault((string)block["kind_field"]!) == (string?)block["kind_value"];
        var copy = fields.GetValueOrDefault((string)block["copy_field"]!) == "true";
        return outside && !copy ? null : new PacketItemFinding($"pack_record:{r.Id}", null, null);
    }
}
