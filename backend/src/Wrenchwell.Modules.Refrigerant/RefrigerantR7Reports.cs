using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using R7 = Wrenchwell.Data.Entities.Run14RefrigerantR7Values;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>Run 14 R7 (REF-71): the exceedance record a post created in this request, so the post answer can link it (scoped, per request).</summary>
public sealed class RefrigerantPostOutcome
{
    private readonly Dictionary<Guid, Guid> _created = [];

    public void Created(Guid transactionId, Guid exceedanceId) => _created[transactionId] = exceedanceId;

    public Guid? ExceedanceFor(Guid transactionId) => _created.TryGetValue(transactionId, out var id) ? id : null;
}

/// <summary>Run 14 R7 shared bits of the report sources: links, owners, site names (no rate is computed here; every figure is a stored result).</summary>
internal static class R7Rows
{
    public const string ShadowLabel = "shadow, not the record";
    public const string Unassigned = "Unassigned";

    public static string ApplianceLink(Guid id) => "/refrigerant/appliances/" + id.ToString("D");

    public static string TransactionLink(Guid id) => "/refrigerant/transactions/" + id.ToString("D");

    public static string RecordLink(Guid id) => "/pack-records/" + id.ToString("D");

    public static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static async Task<Dictionary<Guid, string>> SiteNamesAsync(AppDbContext db, IEnumerable<Guid> sites, CancellationToken ct)
    {
        var ids = sites.Distinct().ToList();
        return await db.Set<LocationNode>().AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    public static async Task<Dictionary<Guid, string>> ZonesAsync(AppDbContext db, IEnumerable<Guid> sites, CancellationToken ct)
    {
        var ids = sites.Distinct().ToList();
        return await db.Set<Site>().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
    }

    /// <summary>The active people among <paramref name="users"/> by id with their name (a deactivated or unknown person is not an owner).</summary>
    public static async Task<Dictionary<Guid, string>> ActiveNamesAsync(AppDbContext db, IEnumerable<Guid> users, CancellationToken ct)
    {
        var ids = users.Distinct().ToList();
        return await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == "active").ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }
}

/// <summary>
/// Run 14 R7 (REF-67; spec R7 4.3): report source pack_appliance_rates: one row per current result of each live appliance of the sites asked (the
/// official leak-rate results, state, display rate, as of, latest marking the newest) and its current shadow results labelled "shadow, not the record".
/// An appliance with no result or an unknown full charge reads unknown, never a zero rate. No ranking, no score: rows are in tag order.
/// </summary>
public sealed class ApplianceRatesRows(AppDbContext db, ApplianceReads appliances) : IPackRowSource, IPackRowSourceTruncation
{
    public string Source => "pack_appliance_rates";

    /// <summary>Review B1: the last read bounded its appliances (the run answers Truncated).</summary>
    public bool Truncated { get; private set; }

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("appliance_label", "Appliance name", "text"), new("site", "Site", "text"), new("method_label", "Result", "text"),
        new("state", "State", "text"), new("rate", "Leak rate (display)", "text"), new("full_charge", "Full charge (lb)", "text"), new("as_of", "As of", "date"), new("latest", "Latest", "bool"),
        new("link", "Link", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var page = await appliances.ListAllAsync(sites, false, ct); // review finding 3 and B1: filtered by site first, bounded with Truncated
        Truncated = page.Truncated;
        var list = page.Rows.ToList();
        if (list.Count == 0) return [];
        var keys = list.Select(a => LeakRateObserver.SeriesKey(a.Id)).ToList();
        var names = LeakRateCalculations.Official.Concat(LeakRateCalculations.Shadows).ToList();
        var runs = await db.Set<CalcRun>().AsNoTracking().Where(r => r.SeriesKey != null && keys.Contains(r.SeriesKey) && names.Contains(r.CalculationName))
            .Select(r => new { r.Id, r.SeriesKey, r.CalculationName, r.Results, r.OccurredAt, r.CreatedAt, r.AsOfDate, r.SupersedesRunId }).ToListAsync(ct);
        var superseded = runs.Where(r => r.SupersedesRunId != null).Select(r => r.SupersedesRunId!.Value).ToHashSet();
        var current = runs.Where(r => !superseded.Contains(r.Id)).ToLookup(r => r.SeriesKey!);
        var siteNames = await R7Rows.SiteNamesAsync(db, list.Select(a => a.SiteId), ct);
        var rows = new List<JsonObject>();
        foreach (var a in list)
        {
            var mine = current[LeakRateObserver.SeriesKey(a.Id)].ToList();
            var charge = a.FullCharge.State == ApplianceValue.Set ? a.FullCharge.Value : "unknown";
            JsonObject Row(string label, string state, string? rate, DateOnly? asOf, bool latest) => new()
            {
                ["appliance"] = a.Id.ToString("D"), ["appliance_label"] = a.Tag + " " + a.Name, ["site"] = siteNames.GetValueOrDefault(a.SiteId), ["method_label"] = label,
                ["state"] = state, ["rate"] = rate ?? "unknown", ["full_charge"] = charge, ["as_of"] = asOf is { } d ? R7Rows.Ds(d) : null, ["latest"] = latest, ["link"] = R7Rows.ApplianceLink(a.Id),
            };

            // one row per current result of the series (newest first), the official ones and then the labelled shadow ones; latest marks the newest
            var official = mine.Where(r => LeakRateCalculations.IsOfficial(r.CalculationName)).OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.CreatedAt).ToList();
            if (official.Count == 0) rows.Add(Row("no result yet", LeakRateStates.Unknown, null, null, true));
            foreach (var (run, i) in official.Select((r, i) => (r, i)))
            {
                var res = LeakRateResultService.Map(run.Results);
                var state = res.GetValueOrDefault("state") ?? LeakRateStates.Unknown;
                rows.Add(Row(run.CalculationName == LeakRateObserver.CalcRolling ? "rolling average method" : "annualizing method", state,
                    state is LeakRateStates.Unknown or LeakRateStates.NotRequired ? null : res.GetValueOrDefault("rate_percent"), run.AsOfDate, i == 0));
            }

            var shadows = mine.Where(r => LeakRateCalculations.IsShadow(r.CalculationName)).OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.CreatedAt).ToList();
            foreach (var (run, i) in shadows.Select((r, i) => (r, i)))
            {
                var res = LeakRateResultService.Map(run.Results);
                var state = res.GetValueOrDefault("state") ?? LeakRateStates.Unknown;
                rows.Add(Row(R7Rows.ShadowLabel, state, state is LeakRateStates.Unknown or LeakRateStates.NotRequired ? null : res.GetValueOrDefault("rate_percent"), run.AsOfDate, i == 0));
            }
        }

        return rows;
    }
}

/// <summary>
/// Run 14 R7 (REF-67; spec R7 4.3): report source pack_inspections_due: the live leak inspection schedule instances of the appliances at the sites
/// asked whose next due date falls within 90 days of the site-local today, in buckets 30, 60 and 90 (an overdue one reads overdue); an appliance
/// without a schedule has no row.
/// </summary>
public sealed class InspectionsDueRows(AppDbContext db, ApplianceReads appliances, RefrigerantAccess access, IClock clock) : IPackRowSource, IPackRowSourceTruncation
{
    private const string InspectionType = "leak_inspection";
    /// <summary>The day buckets are pack data (report_definitions[].buckets_days of the definition whose source is this one), never a literal here.</summary>
    private async Task<int[]> BucketsAsync(CancellationToken ct) =>
        ((await PackSettingReads.ContentAsync(db, access.Pack.PackCode, null, ct))?["report_definitions"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(d => (string?)d["source"] == Source).Select(d => d["buckets_days"] as JsonArray).OfType<JsonArray>()
            .Select(a => a.Select(x => (int?)x).OfType<int>().Order().ToArray()).FirstOrDefault() ?? [];

    public string Source => "pack_inspections_due";

    /// <summary>Review B1: the last read bounded its appliances (the run answers Truncated).</summary>
    public bool Truncated { get; private set; }

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("appliance_label", "Appliance name", "text"), new("schedule", "Schedule", "text"), new("due", "Next due", "date"),
        new("days_left", "Days left", "number"), new("bucket", "Due within (days)", "text"), new("within_first", "Due within the first bucket", "bool"), new("link", "Link", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var page = await appliances.ListAllAsync(sites, true, ct); // review finding 3 and B1: filtered by site first, bounded with Truncated
        Truncated = page.Truncated;
        var list = page.Rows.ToList();
        if (list.Count == 0) return [];
        var ids = list.Select(a => a.Id).ToList();
        var instances = await (from i in db.Set<PmInstance>().AsNoTracking()
                               join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                               where ids.Contains(i.AssetId) && i.State != "retired" && p.CompletionSources != null
                               select new { i.AssetId, i.SiteId, p.Name, p.CompletionSources, Due = i.NextDueLocalDate ?? i.EffectiveDueLocalDate }).ToListAsync(ct);
        instances = [.. instances.Where(i => i.CompletionSources!.Contains(InspectionType, StringComparison.Ordinal))]; // jsonb text: filtered here
        var zones = await R7Rows.ZonesAsync(db, instances.Select(i => i.SiteId), ct);
        var buckets = await BucketsAsync(ct);
        var rows = new List<JsonObject>();
        foreach (var i in instances.Where(x => x.Due is not null).OrderBy(x => x.Due))
        {
            var a = list.First(x => x.Id == i.AssetId);
            var days = i.Due!.Value.DayNumber - SiteDateMath.ToSiteLocalDate(clock.UtcNow, zones.GetValueOrDefault(i.SiteId) ?? a.SiteId.ToString()).DayNumber;
            var bucket = days < 0 ? "overdue" : buckets.Where(b => days <= b).Select(b => b.ToString(CultureInfo.InvariantCulture)).FirstOrDefault();
            if (bucket is null) continue;
            rows.Add(new JsonObject
            {
                ["appliance"] = a.Id.ToString("D"), ["appliance_label"] = a.Tag + " " + a.Name, ["schedule"] = i.Name, ["due"] = R7Rows.Ds(i.Due.Value), ["days_left"] = days,
                ["bucket"] = bucket, ["within_first"] = bucket == "overdue" || (buckets.Length > 0 && bucket == buckets[0].ToString(CultureInfo.InvariantCulture)), ["link"] = R7Rows.ApplianceLink(a.Id),
            });
        }

        return rows;
    }
}

/// <summary>
/// Run 14 R7 (REF-67, REF-69; spec R7 4.3, PLT-22): report source pack_refrigerant_additions: the posted additions (reversed entries and reversals
/// excluded) by appliance and site-local month, and the staged imported lines, each listed with its state. The totals never include imported
/// rows (includes_imported false); a pending line reads "not yet accepted for calculation", an accepted one is listed apart (includes_imported
/// accepted), a rejected one is not listed.
/// </summary>
public sealed class RefrigerantAdditionsRows(AppDbContext db, ApplianceReads appliances) : IPackRowSource, IPackRowSourceTruncation
{
    public string Source => "pack_refrigerant_additions";

    /// <summary>Review B1: the last read bounded its appliances (the run answers Truncated).</summary>
    public bool Truncated { get; private set; }

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("appliance_label", "Appliance name", "text"), new("period", "Month", "text"), new("kind", "Kind", "text"),
        new("pounds", "Pounds", "text"), new("entries", "Entries", "number"), new("state", "State", "text"), new("includes_imported", "Includes imported", "text"),
        new("link", "Link", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var page = await appliances.ListAllAsync(sites, true, ct); // review finding 3 and B1: filtered by site first, bounded with Truncated
        Truncated = page.Truncated;
        var list = page.Rows.ToList();
        if (list.Count == 0) return [];
        var ids = list.Select(a => a.Id).ToList();
        var posted = await db.Set<RefrigerantTransaction>().AsNoTracking()
            .Where(t => ids.Contains(t.ApplianceAssetId) && t.Direction == RV.DirectionAdd && t.ReversesId == null && !db.Set<RefrigerantTransaction>().Any(r => r.ReversesId == t.Id))
            .Select(t => new { t.ApplianceAssetId, t.ServiceDate, t.QuantityLb }).ToListAsync(ct);
        var imported = await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => ids.Contains(r.ApplianceAssetId) && r.State != R7.Rejected)
            .Select(r => new { r.Id, r.ApplianceAssetId, r.OccurredOn, r.QuantityLb, r.State }).ToListAsync(ct);
        var rows = new List<JsonObject>();
        foreach (var a in list)
        {
            foreach (var g in posted.Where(t => t.ApplianceAssetId == a.Id && t.ServiceDate is not null).GroupBy(t => t.ServiceDate!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(g => g.Key))
            {
                rows.Add(new JsonObject
                {
                    ["appliance"] = a.Id.ToString("D"), ["appliance_label"] = a.Tag + " " + a.Name, ["period"] = g.Key, ["kind"] = "posted", ["pounds"] = RefrigerantText.Lb(g.Sum(t => t.QuantityLb)),
                    ["entries"] = g.Count(), ["state"] = "counted", ["includes_imported"] = "false", ["link"] = R7Rows.ApplianceLink(a.Id),
                });
            }

            foreach (var r in imported.Where(r => r.ApplianceAssetId == a.Id).OrderBy(r => r.OccurredOn))
            {
                rows.Add(new JsonObject
                {
                    ["appliance"] = a.Id.ToString("D"), ["appliance_label"] = a.Tag + " " + a.Name, ["period"] = r.OccurredOn.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    ["kind"] = "imported", ["pounds"] = RefrigerantText.Lb(r.QuantityLb), ["entries"] = 1, ["state"] = RefrigerantR7Codes.Label(r.State),
                    ["includes_imported"] = r.State == R7.Accepted ? R7.Accepted : "false", ["link"] = "/refrigerant/imported-history/" + r.Id.ToString("D"),
                });
            }
        }

        return rows;
    }
}

/// <summary>
/// Run 14 R7 (REF-68; spec R7 3.2, 4.3; RR25): report source pack_data_quality, DERIVED and live (no table, no status, no dismiss): an item exists
/// while its condition holds and is gone on the next read once the record is fixed. Kinds: missing_full_charge, missing_category,
/// missing_install_date, rule_set_undetermined (the appliance register's completeness), late_entry (a transaction or a pack record entered late),
/// addition_no_cylinder, unreconciled_cylinder (a count beyond the tolerance with no variance note), contractor_docs_overdue (the documentation days setting, from the order's close or else the service date),
/// certification_missing (a performer-bearing record without its stamp), import_pending_acceptance and exceedance_found_by_recompute (an open R3
/// candidate). Owner: the creator when still active, else "Unassigned" (owner_source none; never silently the site manager). Age: the database
/// clock's site-local today minus the basis date (the contractor item counts its days on the application clock, as its reminder does).
/// </summary>
public sealed class RefrigerantDataQualityRows(AppDbContext db, ApplianceReads appliances, RefrigerantAccess access, IClock clock) : IPackRowSource, IPackRowSourceTruncation
{
    public string Source => "pack_data_quality";

    /// <summary>Review B1: the last read bounded its appliances (the run answers Truncated).</summary>
    public bool Truncated { get; private set; }

    private static readonly Dictionary<string, string> MissingKinds = new(StringComparer.Ordinal)
    {
        ["full_charge"] = "missing_full_charge", ["category"] = "missing_category", ["install_date"] = "missing_install_date", ["rule_set"] = "rule_set_undetermined",
    };

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("id", "Item", "text"), new("kind", "Kind", "text"), new("subject_label", "About", "text"), new("site", "Site", "text"), new("owner", "Owner", "text"),
        new("owner_source", "Owner from", "text"), new("age_days", "Age (days)", "text"), new("basis_date", "Since", "date"), new("link", "Link", "text"),
        new("open", "Open", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    private sealed record Item(string Kind, Guid Subject, string Label, Guid SiteId, Guid? Creator, DateOnly Basis, string Link, int? Age = null);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var dbNow = await DbClock.NowAsync(db, ct);
        var items = new List<Item>();
        var visible = await access.SitesAsync(Actions.View, ct);
        bool In(Guid site) => (sites is null || sites.Contains(site)) && (visible is null || visible.Contains(site));
        var activeSites = (await access.ActiveSitesAsync(visible, ct)).Where(In).ToHashSet();
        if (activeSites.Count == 0) return [];
        var zones = await R7Rows.ZonesAsync(db, activeSites, ct);
        DateOnly Local(DateTimeOffset at, Guid site) => SiteDateMath.ToSiteLocalDate(at, zones.GetValueOrDefault(site) ?? "UTC");

        // ---- appliances: the register's missing items
        var page = await appliances.ListAllAsync(activeSites, false, ct); // review finding 3 and B1: filtered by site first, bounded with Truncated
        Truncated = page.Truncated;
        var list = page.Rows.ToList();
        var ids = list.Select(a => a.Id).ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => new { a.CreatedBy, a.CreatedAt }, ct);
        foreach (var a in list)
        {
            var meta = assets[a.Id];
            foreach (var m in a.Missing)
                if (MissingKinds.TryGetValue(m, out var kind)) items.Add(new Item(kind, a.Id, a.Tag + " " + a.Name, a.SiteId, meta.CreatedBy, Local(meta.CreatedAt, a.SiteId), R7Rows.ApplianceLink(a.Id)));
        }

        // ---- transactions: late entries and additions with no cylinder (a reversed entry and a reversal are not items)
        var txs = await db.Set<RefrigerantTransaction>().AsNoTracking()
            .Where(t => activeSites.Contains(t.SiteId) && t.ReversesId == null && !db.Set<RefrigerantTransaction>().Any(r => r.ReversesId == t.Id)
                        && (t.LateEntry || (t.Direction == RV.DirectionAdd && t.CylinderId == null) || t.Source == RV.SourceContractor))
            .Select(t => new { t.Id, t.SiteId, t.ApplianceAssetId, t.LateEntry, t.Direction, t.CylinderId, t.Source, t.CreatedBy, t.CreatedAt, t.RecordedAt, t.ServiceDate, t.WorkOrderId })
            .ToListAsync(ct);
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => txs.Select(t => t.ApplianceAssetId).Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        var documented = (await db.Set<RefrigerantTransactionAddendum>().AsNoTracking().Where(x => x.Kind == ContractorDocumentationService.KindDocumentation)
            .Select(x => x.TransactionId).ToListAsync(ct)).ToHashSet();
        var orders = txs.Where(t => t.WorkOrderId != null).Select(t => t.WorkOrderId!.Value).Distinct().ToList();
        var closed = await db.Set<WorkOrder>().AsNoTracking().Where(w => orders.Contains(w.Id) && w.LastClosedAt != null).ToDictionaryAsync(w => w.Id, w => w.LastClosedAt!.Value, ct);
        foreach (var t in txs)
        {
            var label = $"{tags.GetValueOrDefault(t.ApplianceAssetId)} entry of {(t.ServiceDate is { } sd ? R7Rows.Ds(sd) : "unknown date")}";
            var basis = Local(t.RecordedAt ?? t.CreatedAt, t.SiteId);
            if (t.LateEntry) items.Add(new Item("late_entry", t.Id, label, t.SiteId, t.CreatedBy, basis, R7Rows.TransactionLink(t.Id)));
            if (t.Direction == RV.DirectionAdd && t.CylinderId is null && t.Source != RV.SourceContractor)
                items.Add(new Item("addition_no_cylinder", t.Id, label, t.SiteId, t.CreatedBy, basis, R7Rows.TransactionLink(t.Id)));
            if (t.Source == RV.SourceContractor && !documented.Contains(t.Id))
            {
                var days = (await PackSettingReads.NowAsync(db, access.Pack.PackCode, t.SiteId, ContractorDocumentationReminders.DaysSetting, clock.UtcNow, ct)).Int ?? 0;
                DateOnly? from = t.WorkOrderId is { } w && closed.TryGetValue(w, out var at) ? Local(at, t.SiteId) : t.ServiceDate;
                var today = Local(clock.UtcNow, t.SiteId);
                if (days > 0 && from is { } f && today.DayNumber - f.DayNumber >= days)
                    items.Add(new Item("contractor_docs_overdue", t.Id, label, t.SiteId, t.CreatedBy, f.AddDays(days), R7Rows.TransactionLink(t.Id), today.DayNumber - f.AddDays(days).DayNumber));
            }
        }

        // ---- pack records of the pack's performer-bearing layouts without the performer stamp, and late pack records
        var content = await PackSettingReads.ContentAsync(db, access.Pack.PackCode, null, ct);
        var stampTypes = (content?["record_layouts"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(l => (l["fields"] as JsonArray ?? []).OfType<JsonObject>().Any(f => (string?)f["code"] == "performer_cert"))
            .Select(l => (string?)l["record_type_code"]).OfType<string>().Distinct().ToList();
        var packTypes = (content?["record_layouts"] as JsonArray ?? []).OfType<JsonObject>().Select(l => (string?)l["record_type_code"]).OfType<string>().Distinct().ToList();
        var records = await (from r in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                             where packTypes.Contains(t.Code) && activeSites.Contains(r.SiteId)
                             select new { r.Id, r.SiteId, r.Fields, r.CreatedBy, r.CreatedAt, r.LateEntry, t.Code, t.Name }).ToListAsync(ct);
        foreach (var r in records)
        {
            var label = $"{r.Name} {r.Id.ToString("D")[..8]}";
            if (stampTypes.Contains(r.Code) && string.IsNullOrWhiteSpace(ExceedanceService.PackFields(r.Fields).GetValueOrDefault("performer_cert")))
                items.Add(new Item("certification_missing", r.Id, label, r.SiteId, r.CreatedBy, Local(r.CreatedAt, r.SiteId), R7Rows.RecordLink(r.Id)));
            if (r.LateEntry) items.Add(new Item("late_entry", r.Id, label, r.SiteId, r.CreatedBy, Local(r.CreatedAt, r.SiteId), R7Rows.RecordLink(r.Id)));
        }

        // ---- a cylinder count flagged beyond the tolerance with no variance note explaining it (and not reversed)
        var counts = await db.Set<RefrigerantCylinderEvent>().AsNoTracking()
            .Where(e => activeSites.Contains(e.SiteId) && e.EventKind == Run14RefrigerantR2Values.EventCount && e.VarianceFlag == true && e.ReversesId == null
                        && !db.Set<RefrigerantCylinderEvent>().Any(r => r.ReversesId == e.Id)
                        && !db.Set<RefrigerantCylinderEvent>().Any(n => n.EventKind == Run14RefrigerantR2Values.EventVarianceNote && n.VarianceOfId == e.Id && n.ReversesId == null))
            .Select(e => new { e.Id, e.SiteId, e.CylinderId, e.CreatedBy, e.OccurredAt }).ToListAsync(ct);
        var cylinderCodes = await db.Set<RefrigerantCylinder>().AsNoTracking().Where(c => counts.Select(x => x.CylinderId).Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.CylinderCode, ct);
        foreach (var e in counts)
            items.Add(new Item("unreconciled_cylinder", e.Id, $"Cylinder {cylinderCodes.GetValueOrDefault(e.CylinderId)} count of {R7Rows.Ds(Local(e.OccurredAt, e.SiteId))}", e.SiteId, e.CreatedBy,
                Local(e.OccurredAt, e.SiteId), "/refrigerant/cylinders/" + e.CylinderId.ToString("D")));

        // ---- imported history waiting for a person
        var pending = await db.Set<ImportedHistoryRow>().AsNoTracking().Where(r => r.State == R7.Pending && activeSites.Contains(r.SiteId))
            .Select(r => new { r.Id, r.SiteId, r.ApplianceAssetId, r.ImportedBy, r.ImportedAt, r.OccurredOn }).ToListAsync(ct);
        var pendingTags = await db.Set<Asset>().AsNoTracking().Where(a => pending.Select(p => p.ApplianceAssetId).Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        foreach (var p in pending)
            items.Add(new Item("import_pending_acceptance", p.Id, $"{pendingTags.GetValueOrDefault(p.ApplianceAssetId)} imported line of {R7Rows.Ds(p.OccurredOn)}", p.SiteId, p.ImportedBy,
                Local(p.ImportedAt, p.SiteId), R7Rows.ApplianceLink(p.ApplianceAssetId) + "?importedRow=" + p.Id.ToString("D")));

        // ---- an exceedance a recalculation found (R3 candidate) that no person has confirmed into a record yet (RR11)
        var candidates = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == RefrigerantR3Events.CandidateFound)
            .Select(e => new { e.EntityId, e.SiteId, e.OccurredAt, e.NewValue }).ToListAsync(ct);
        var exceedanceType = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == RefrigerantR4Values.ExceedanceType).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
        foreach (var c in candidates)
        {
            if (c.SiteId is not { } site || !activeSites.Contains(site)) continue;
            var payload = string.IsNullOrEmpty(c.NewValue) ? [] : LeakRateResultService.Map(c.NewValue);
            if (!Guid.TryParse(payload.GetValueOrDefault("root_run_id"), out var root)) continue;
            var sourceRef = ExceedanceService.SourceRef(c.EntityId, root);
            if (exceedanceType is { } et && await db.Set<PackRecord>().AsNoTracking().AnyAsync(r => r.RecordTypeId == et && r.SourceRef == sourceRef, ct)) continue;
            var meta = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == c.EntityId).Select(a => new { a.Tag, a.CreatedBy }).SingleOrDefaultAsync(ct);
            if (meta is null) continue;
            items.Add(new Item("exceedance_found_by_recompute", c.EntityId, $"{meta.Tag} result of {payload.GetValueOrDefault("occurred_on") ?? "unknown date"}", site, meta.CreatedBy,
                Local(c.OccurredAt, site), R7Rows.ApplianceLink(c.EntityId) + "?run=" + payload.GetValueOrDefault("run_id")));
        }

        var names = await R7Rows.ActiveNamesAsync(db, items.Where(i => i.Creator is not null).Select(i => i.Creator!.Value), ct);
        var siteNames = await R7Rows.SiteNamesAsync(db, items.Select(i => i.SiteId), ct);
        return [.. items.Select(i =>
        {
            var owner = i.Creator is { } u && names.TryGetValue(u, out var n) ? n : null;
            var age = i.Age ?? Local(dbNow, i.SiteId).DayNumber - i.Basis.DayNumber;
            return new JsonObject
            {
                ["id"] = i.Kind + ":" + i.Subject.ToString("D"), ["kind"] = i.Kind, ["subject_label"] = i.Label, ["site"] = siteNames.GetValueOrDefault(i.SiteId),
                ["owner"] = owner ?? R7Rows.Unassigned, ["owner_source"] = owner is null ? "none" : "creator", ["age_days"] = age.ToString(CultureInfo.InvariantCulture),
                ["basis_date"] = R7Rows.Ds(i.Basis), ["link"] = i.Link, ["open"] = true,
            };
        })];
    }
}

/// <summary>REF-71 (spec R7 5.2): the context of the quick add for one appliance.</summary>
public sealed record QuickAddContext(Guid ApplianceId, string ApplianceName, string? Location, string? RefrigerantType, string FullCharge, string LastResultState,
    IReadOnlyList<QuickAddCylinder> OpenCylinders, IReadOnlyList<RefrigerantOption> Reasons, string Today, string TimeZone);

public sealed record QuickAddCylinder(Guid Id, string Code, string RefrigerantType);

/// <summary>
/// Run 14 R7 (REF-71; spec R7 5.2; RR28): GET /refrigerant/appliances/{id}/quick-add: refrigerant.create at the appliance's site (pack on): the
/// appliance name, its location, refrigerant type, full charge or "unknown", the state of its latest current result, the open cylinders of the
/// site, the addition reasons and the site-local today. An appliance of another organization, outside the caller's create sites or where the
/// pack is off answers the unknown-id 404. Read only, no audit row; the save is the one posting route (no second write path).
/// </summary>
public sealed class QuickAddReads(AppDbContext db, ApplianceReads appliances, RefrigerantAccess access)
{
    private const string ReasonList = "refrigerant_addition_reason";

    public async Task<QuickAddContext> GetAsync(Guid id, CancellationToken ct = default)
    {
        var a = await appliances.FindAsync(id, ct) ?? throw new NotFoundException(ApplianceReads.EntityName);
        if (!await access.HasAsync(Actions.Create, a.SiteId, ct) || !await access.HasAsync(Actions.View, a.SiteId, ct) || !await access.PackActiveAsync(a.SiteId, ct))
            throw new NotFoundException(ApplianceReads.EntityName);
        var today = appliances.LocalToday(a.SiteTimeZone);
        var values = await appliances.ValuesAsync(a.Id, today, ct);
        var charge = ApplianceReads.ValueOf(values, ApplianceReads.AttrFullCharge);
        var location = await (from x in db.Set<Asset>().AsNoTracking()
                              join n in db.Set<LocationNode>().AsNoTracking() on x.LocationId equals n.Id
                              where x.Id == a.Id
                              select n.Name).SingleOrDefaultAsync(ct);
        var series = LeakRateObserver.SeriesKey(a.Id);
        var runs = await db.Set<CalcRun>().AsNoTracking().Where(r => r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName))
            .Select(r => new { r.Id, r.Results, r.OccurredAt, r.CreatedAt, r.SupersedesRunId }).ToListAsync(ct);
        var superseded = runs.Where(r => r.SupersedesRunId != null).Select(r => r.SupersedesRunId!.Value).ToHashSet();
        var last = runs.Where(r => !superseded.Contains(r.Id)).OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.CreatedAt).FirstOrDefault();
        var cylinders = await db.Set<RefrigerantCylinder>().AsNoTracking().Where(c => c.SiteId == a.SiteId && c.Status == Run14RefrigerantR2Values.CylinderActive)
            .OrderBy(c => c.CylinderCode).Take(200).Select(c => new QuickAddCylinder(c.Id, c.CylinderCode, c.RefrigerantType)).ToListAsync(ct);
        var reasons = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                             join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                             where l.Code == ReasonList && v.Active
                             orderby v.SortOrder, v.Label
                             select new RefrigerantOption(v.Code, v.Label)).ToListAsync(ct);
        if (reasons.Count == 0) reasons = [.. Run14RefrigerantR2Values.AdditionReasons.Select(r => new RefrigerantOption(r, r.Replace('_', ' ')))];
        return new QuickAddContext(a.Id, a.Tag + " " + a.Name, location, ApplianceReads.Text(values, ApplianceReads.AttrType),
            charge.State == ApplianceValue.Set ? charge.Value! : "unknown", last is null ? "none" : LeakRateResultService.Map(last.Results).GetValueOrDefault("state") ?? LeakRateStates.Unknown,
            cylinders, reasons, R7Rows.Ds(today), a.SiteTimeZone);
    }
}
