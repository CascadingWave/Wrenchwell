using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using static Wrenchwell.Modules.Reporting.Col;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 13 R4 (FLT-51, FLT-52; Functional Spec Fleet R4 sections 4, 5; Addendum FL22; contract 8): two report sources served by SOURCE (the
/// definition codes and the columns are the pack's data, never literals here):
/// <list type="bullet">
/// <item>pack_fleet_board: one row per live asset of the definition's asset class within the caller's sites (assets.view), the vehicle tag and
/// its maintained site, then one value per board_columns item computed live by its kind (an unknown kind reads null: "not set up", never a
/// throw). Derived data only, read only; a status text never claims a requirement is met ("valid through", "past valid-through", "no report").</item>
/// <item>pack_files_in_retention: one row per disposed asset of the class and record type (the definition's record_types, and work orders):
/// the count of records, the earliest review date of the stamped ones not on hold, the count on legal hold, and the state in words ("on legal
/// hold", "waiting" for records with no stamp yet, else "kept until review"). No purge action is offered.</item>
/// </list>
/// </summary>
public sealed partial class PackSourceReports
{
    private static readonly ReportSource AssetsViewSource = new(Areas.Assets, Actions.View);

    private static ReportDefinition? FleetR4DefinitionOf(DeclaredReport d)
    {
        if (d.Source == PackReportSources.PackFleetBoard)
        {
            var cols = new List<ReportColumn> { T("vehicle", "Vehicle"), T("maintained_site", "Maintained at") };
            foreach (var c in BoardColumns(d)) cols.Add(T((string?)c["code"] ?? "column", (string?)c["label"] ?? (string?)c["code"] ?? "Column"));
            return new ReportDefinition(d.Code, d.Name, ComplianceReports.Family, [.. cols], AssetsViewSource, "q.\"vehicle\"", Module: d.PackCode);
        }

        if (d.Source == PackReportSources.PackFilesInRetention)
        {
            return new ReportDefinition(d.Code, d.Name, ComplianceReports.Family,
                [T("vehicle", "Vehicle"), T("record_type", "Record type"), T("record_type_name", "Records"), N("count", "Count"), D("earliest_review_date", "Earliest review date"),
                 N("on_hold", "On legal hold"), T("state", "State"), D("disposal_date", "Disposed on")],
                AssetsViewSource, "q.\"vehicle\"", Module: d.PackCode);
        }

        return null;
    }

    private static JsonObject? ItemOf(DeclaredReport d) =>
        (JsonNode.Parse(d.Content)?["report_definitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(r => (string?)r["code"] == d.Code);

    private static List<JsonObject> BoardColumns(DeclaredReport d) => [.. (ItemOf(d)?["board_columns"] as JsonArray ?? []).OfType<JsonObject>()];

    private sealed record VehicleRow(Guid Id, string Tag, Guid SiteId, string? SiteName, string Status, DateOnly? DisposalDate);

    /// <summary>The assets of the definition's class (pack_item_code) within the caller's sites: live ones, or the disposed ones.</summary>
    private async Task<List<VehicleRow>> VehiclesAsync(DeclaredReport d, DatasetScope scope, ReportQuery q, bool disposed, CancellationToken ct)
    {
        var classCode = (string?)ItemOf(d)?["asset_class"];
        if (classCode is null) return [];
        var rows = await db.Database.SqlQuery<VehicleSql>($"""
            SELECT a.id AS "Id", a.tag AS "Tag", s.id AS "SiteId", sn.name AS "SiteName", a.status AS "Status", a.disposal_date AS "DisposalDate"
            FROM app.asset a
            JOIN app.asset_class ac ON ac.org_id = a.org_id AND ac.id = a.asset_class_id
            JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
            JOIN app.site s ON s.org_id = lc.org_id AND s.id = lc.ancestor_id
            LEFT JOIN app.location_node sn ON sn.org_id = s.org_id AND sn.id = s.id
            WHERE ac.pack_item_code = {classCode}
            """).ToListAsync(ct);
        return [.. rows.Where(r => (disposed ? r.Status == "disposed" : r.Status is not ("disposed" or "retired")) && scope.Covers(r.SiteId) && (q.SiteId is not { } only || only == r.SiteId))
            .Select(r => new VehicleRow(r.Id, r.Tag, r.SiteId, r.SiteName, r.Status, r.DisposalDate)).OrderBy(r => r.Tag, StringComparer.Ordinal)];
    }

    private sealed class VehicleSql
    {
        public Guid Id { get; set; }
        public string Tag { get; set; } = "";
        public Guid SiteId { get; set; }
        public string? SiteName { get; set; }
        public string Status { get; set; } = "";
        public DateOnly? DisposalDate { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ the board (FLT-52)

    private async Task<List<JsonObject>> BoardRowsAsync(DeclaredReport d, DatasetScope scope, ReportQuery q, CancellationToken ct)
    {
        var columns = BoardColumns(d);
        var rows = new List<JsonObject>();
        // Run 13 fix round 2 (board N+1 note): the site zone is read once per site; the column values stay one query per vehicle and column
        // (each kind reads its own tables; batching them per column is not a local change and is left as noted debt)
        var zones = new Dictionary<Guid, string>();
        foreach (var v in await VehiclesAsync(d, scope, q, disposed: false, ct))
        {
            if (!zones.TryGetValue(v.SiteId, out var zone))
                zones[v.SiteId] = zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == v.SiteId).Select(x => x.TimeZone).SingleAsync(ct);
            var today = SiteDateMath.Today(clock, zone);
            var row = new JsonObject { ["id"] = v.Id, ["siteId"] = v.SiteId, ["assetNumber"] = v.Tag, ["vehicle"] = v.Tag, ["maintained_site"] = v.SiteName ?? v.SiteId.ToString() };
            foreach (var c in columns)
            {
                if ((string?)c["code"] is not { } code) continue;
                row[code] = await BoardValueAsync(c, v, zone, today, ct);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string[] TypesOf(JsonObject c) =>
        c["record_types"] is JsonArray a ? [.. a.Select(x => (string?)x).OfType<string>()] : (string?)c["record_type"] is { } one ? [one] : [];

    private async Task<DerivedValidity?> ValidityAsync(Guid asset, string[] types, CancellationToken ct) =>
        await db.Set<DerivedValidity>().AsNoTracking().Where(x => x.AssetId == asset && types.Contains(x.RecordType) && x.State == R6Values.ValidityCurrent)
            .OrderByDescending(x => x.ValidThrough).FirstOrDefaultAsync(ct);

    /// <summary>The valid-through of the types on the asset: the derived validity, else the due date of the PM a record of the type completes (a bus test).</summary>
    private async Task<DateOnly?> ThroughAsync(Guid asset, string[] types, CancellationToken ct)
    {
        if ((await ValidityAsync(asset, types, ct))?.ValidThrough is { } vt) return vt;
        foreach (var type in types)
        {
            // Run 13 fix round 2 (A4, same defect class as FleetR4CoverFinders): the type is an element of completion_sources, never a LIKE pattern
            var due = await db.Database.SqlQuery<DateOnly?>($"""
                SELECT coalesce(i.effective_due_local_date, i.next_due_local_date) AS "Value"
                FROM app.pm_instance i JOIN app.pm_schedule s ON s.org_id = i.org_id AND s.id = i.pm_schedule_id
                WHERE i.asset_id = {asset} AND i.state <> 'retired' AND s.state = 'active' AND i.last_completion_local_date IS NOT NULL
                  AND s.completion_sources IS NOT NULL AND jsonb_path_exists(s.completion_sources, '$[*] ? (@.record_type == $t)', jsonb_build_object('t', {type}::text))
                """).ToListAsync(ct);
            if (due.FirstOrDefault(d => d is not null) is { } d0) return d0;
        }

        return null;
    }

    /// <summary>Whether the asset carries the column's asset flag now (a data attribute of the vehicle, such as carrying passengers; not a switch).</summary>
    private async Task<bool> HasFlagAsync(Guid asset, string? flag, CancellationToken ct) =>
        flag is null || (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM app.asset_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id
            WHERE f.asset_id = {asset} AND f.cleared_at IS NULL AND d.code = {flag}
            """).ToListAsync(ct)).Count > 0;

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string StatusText(DateOnly? through, DateOnly today) =>
        through is not { } t ? "no report" : t >= today ? $"valid through {Day(t)}" : "past valid-through";

    /// <summary>One board cell by its column kind (pack data); an unknown kind is null (the column reads "not set up").</summary>
    private async Task<JsonNode?> BoardValueAsync(JsonObject c, VehicleRow v, string zone, DateOnly today, CancellationToken ct)
    {
        var types = TypesOf(c);
        switch ((string?)c["kind"])
        {
            case "validity_through":
                return (await ValidityAsync(v.Id, types, ct))?.ValidThrough is { } vt ? Day(vt) : null;
            case "validity_status":
                return StatusText((await ValidityAsync(v.Id, types, ct))?.ValidThrough, today);
            case "flag_validity_through":
                if (!await HasFlagAsync(v.Id, (string?)c["flag"], ct)) return null;
                return await ThroughAsync(v.Id, types, ct) is { } ft ? Day(ft) : null;
            case "flag_validity_status":
                if (!await HasFlagAsync(v.Id, (string?)c["flag"], ct)) return null;
                return StatusText(await ThroughAsync(v.Id, types, ct), today);
            case "open_hold_count":
                return await db.Set<Hold>().AsNoTracking().LongCountAsync(h => h.TargetKind == "asset" && h.TargetId == v.Id && h.State != "cleared", ct);
            case "open_record_count":
            {
                var onV = await OnVehicleAsync(v.Id, types, ct); // Run 13 Gate 4 (CS13-6): the effective vehicle (FLT-58), not asset_id
                return await (from r in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                              where onV.Contains(r.Id) && r.ClosedAt == null && types.Contains(t.Code)
                              select r.Id).LongCountAsync(ct);
            }

            case "open_review_due":
            {
                var onV = await OnVehicleAsync(v.Id, types, ct); // Run 13 Gate 4 (CS13-6): the effective vehicle (FLT-58), not asset_id
                var due = await (from r in db.Set<PackRecord>().AsNoTracking()
                                 join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                 join task in db.Set<ReviewTask>().AsNoTracking() on r.Id equals task.SubjectId
                                 join k in db.Set<WorkOrderClock>().AsNoTracking() on task.ClockId equals k.Id
                                 where onV.Contains(r.Id) && types.Contains(t.Code) && task.State == "open"
                                 select (DateOnly?)k.DueLocalDate).MinAsync(ct);
                return due is { } dd ? Day(dd) : null;
            }

            case "outside_copy_missing":
            {
                var type = await db.Set<RecordType>().AsNoTracking().FirstOrDefaultAsync(t => types.Contains(t.Code), ct);
                if (type is null) return null;
                var onV = await OnVehicleAsync(v.Id, [type.Code], ct); // Run 13 Gate 4 (CS13-6): the effective vehicle (FLT-58), not asset_id
                var latest = await db.Set<PackRecord>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && onV.Contains(r.Id) && r.LockedAt != null)
                    .OrderByDescending(r => r.LockedAt).FirstOrDefaultAsync(ct);
                if (latest is null || latest.LayoutVersion is not { } lv) return false;
                var block = (JsonNode.Parse(type.Layouts ?? "[]") as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(l => (int?)l["layout_version"] == lv)?["outside_copy"] as JsonObject;
                if (block is null) return false;
                var fields = await EffectiveAsync(latest.Id, latest.Fields, ct);
                return fields.GetValueOrDefault((string)block["kind_field"]!) == (string?)block["kind_value"] && fields.GetValueOrDefault((string)block["copy_field"]!) != "true";
            }

            case "no_scheduled_operation":
                return !await (from i in db.Set<PmInstance>().AsNoTracking()
                               join s in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals s.Id
                               where i.AssetId == v.Id && i.State != "retired" && s.State == "active"
                               select i.Id).AnyAsync(ct);
            case "late_entry_count_month":
            {
                var month = new DateOnly(today.Year, today.Month, 1);
                var onV = await OnVehicleAsync(v.Id, types, ct); // Run 13 Gate 4 (CS13-6): the effective vehicle (FLT-58), not asset_id
                var occurred = await (from r in db.Set<PackRecord>().AsNoTracking()
                                      join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                      where onV.Contains(r.Id) && r.LateEntry && types.Contains(t.Code) && r.OccurredAt != null
                                      select r.OccurredAt!.Value).ToListAsync(ct);
                return occurred.LongCount(o => SiteDateMath.ToSiteLocalDate(o, zone) is var d && d >= month && d <= today);
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// Run 13 Gate 4 (CS13-6; Tier 1 candidate: a compliance figure): the records of the types whose effective vehicle is <paramref name="vehicle"/>
    /// (Data/PackRecordVehicles: the latest vehicle correction, else asset_id), as the vehicle packet reads them (PacketSafetyKinds).
    /// </summary>
    private async Task<List<Guid>> OnVehicleAsync(Guid vehicle, IReadOnlyCollection<string> types, CancellationToken ct)
    {
        var corrected = await PackRecordVehicles.CorrectedToAsync(db, vehicle, ct);
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where (r.AssetId == vehicle || corrected.Contains(r.Id)) && types.Contains(t.Code)
                          select new { r.Id, r.AssetId }).ToListAsync(ct);
        var effective = await PackRecordVehicles.EffectiveAsync(db, [.. rows.Select(r => (r.Id, r.AssetId))], ct);
        return [.. effective.Where(kv => kv.Value == vehicle).Select(kv => kv.Key)];
    }

    // ------------------------------------------------------------------------------------------------ files in retention (FLT-51)

    private async Task<List<JsonObject>> FilesRowsAsync(DeclaredReport d, DatasetScope scope, ReportQuery q, CancellationToken ct)
    {
        var types = (ItemOf(d)?["record_types"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        var rows = new List<JsonObject>();
        foreach (var v in await VehiclesAsync(d, scope, q, disposed: true, ct))
        {
            var groups = new List<(string Code, string Name, List<Guid> Ids)>();
            foreach (var t in await db.Set<RecordType>().AsNoTracking().Where(x => types.Contains(x.Code)).ToListAsync(ct))
            {
                var ids = await db.Set<PackRecord>().AsNoTracking().Where(r => r.RecordTypeId == t.Id && r.AssetId == v.Id).Select(r => r.Id).ToListAsync(ct);
                if (ids.Count > 0) groups.Add((t.Code, t.Name, ids));
            }

            var orders = await db.Set<WorkOrderAsset>().AsNoTracking().Where(w => w.AssetId == v.Id && w.RemovedAt == null).Select(w => w.WorkOrderId).Distinct().ToListAsync(ct);
            if (orders.Count > 0) groups.Add(("work_order", "Work orders", orders));
            foreach (var (code, name, ids) in groups)
            {
                var stamps = await db.Set<RetentionStamp>().AsNoTracking().Where(s => ids.Contains(s.RecordId)).Select(s => new { s.RecordId, s.Status, s.RetainUntil }).ToListAsync(ct);
                var held = stamps.Where(s => s.Status == "held").Select(s => s.RecordId).Distinct().Count();
                var earliest = stamps.Where(s => s.Status != "held").Select(s => (DateOnly?)s.RetainUntil).Min();
                var waiting = ids.Count(i => stamps.All(s => s.RecordId != i));
                var state = held > 0 ? $"{held} on legal hold" : waiting > 0 ? $"{waiting} waiting for a review date" : "kept until review";
                rows.Add(new JsonObject
                {
                    ["id"] = v.Id, ["siteId"] = v.SiteId, ["assetNumber"] = v.Tag, ["vehicle"] = v.Tag, ["record_type"] = code, ["record_type_name"] = name, ["count"] = ids.Count,
                    ["earliest_review_date"] = held == ids.Count || earliest is null ? null : Day(earliest.Value), ["on_hold"] = held, ["state"] = state,
                    ["disposal_date"] = v.DisposalDate is { } dd ? Day(dd) : null,
                });
            }
        }

        return rows;
    }
}
