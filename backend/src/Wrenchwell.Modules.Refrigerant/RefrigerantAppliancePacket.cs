using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R6 (REF-66; spec 4.5, 8.1; F1340): the refrigerant module's sections of the appliance packet, from its own tables: the transactions
/// (with reversals and corrections as stored), the official leak-rate runs with their parameter set code (superseded runs stay listed with their
/// successor), the restatement rows, the deadline clocks of the appliance and of its pack records, and the certification stamps of the
/// transactions (the stamp as stored, never the live qualification). Read as stored (database truth, in the job's organization); the core decides
/// the rights before this runs (records.export, reports.export and this contributor's <see cref="RequiredPermission"/>, F1340/F1453). Every
/// figure is copied as stored text; nothing is recomputed (the packet is a list of facts, not a filing).
/// </summary>
public sealed class RefrigerantAppliancePacket(AppDbContext db, RefrigerantPackIdentity pack) : IAppliancePacketSections
{
    public const string ExportPermission = "refrigerant.export";

    public IReadOnlyCollection<string> ClassCodes => [pack.ApplianceClassItemCode];

    public string? RequiredPermission => ExportPermission;

    private static string? Dec(decimal? d) => d?.ToString(CultureInfo.InvariantCulture);

    private static string Iso(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);

    private static string? Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<PacketSectionRows>> GatherAsync(AppliancePacketRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var a = request.AssetId;
        var sections = new List<PacketSectionRows>();

        // ---- transactions and their stamps
        var txs = await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.ApplianceAssetId == a && t.CreatedAt <= request.AsOf)
            .OrderBy(t => t.OccurredAt).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        sections.Add(new PacketSectionRows("transactions", "Refrigerant transactions", [.. txs.Select(t => new JsonObject
        {
            ["transaction_id"] = t.Id.ToString("D"), ["occurred_at"] = Iso(t.OccurredAt), ["service_date"] = Day(t.ServiceDate), ["site_time_zone"] = t.SiteTimeZone,
            ["recorded_at"] = t.RecordedAt is { } r ? Iso(r) : null, ["direction"] = t.Direction, ["quantity_lb"] = Dec(t.QuantityLb), ["refrigerant_type"] = t.RefrigerantType,
            ["full_charge_lb"] = Dec(t.FullChargeLb), ["reason_code"] = t.ReasonCode, ["source"] = t.Source, ["contractor_company"] = t.ContractorCompany,
            ["performer_name"] = t.PerformerName, ["late_entry"] = t.LateEntry, ["late_reason"] = t.LateReason, ["reverses_id"] = t.ReversesId?.ToString("D"),
            ["corrects_id"] = t.CorrectsId?.ToString("D"), ["stamp_flags"] = new JsonArray([.. t.StampFlags.Select(f => (JsonNode?)JsonValue.Create(f))]),
        })], ["occurred_at", "direction", "quantity_lb", "refrigerant_type", "performer_name", "late_entry", "reverses_id", "corrects_id"], [.. txs.Select(t => t.Id)]));

        var stamps = new List<JsonObject>();
        foreach (var t in txs.Where(t => !string.IsNullOrWhiteSpace(t.PerformerCert)))
        {
            JsonObject? s;
            try { s = JsonNode.Parse(t.PerformerCert!) as JsonObject; }
            catch (JsonException) { s = null; }
            stamps.Add(new JsonObject
            {
                ["record_kind"] = RefrigerantStamps.KindTransaction, ["record_id"] = t.Id.ToString("D"), ["occurred_at"] = Iso(t.OccurredAt),
                ["as_of"] = s?["as_of"]?.DeepClone(), ["basis"] = s?["basis"]?.DeepClone(), ["role"] = s?["role"]?.DeepClone(), ["performer_name"] = t.PerformerName,
                ["certs"] = s?["performer"]?["certs"]?.DeepClone() ?? new JsonArray(), ["supervisor"] = t.SupervisorCert is { Length: > 0 } sc ? SafeParse(sc) : null,
                ["flags"] = new JsonArray([.. t.StampFlags.Select(f => (JsonNode?)JsonValue.Create(f))]),
            });
        }

        sections.Add(new PacketSectionRows("certification_stamps", "Certification stamps of the transactions (as stored)", stamps,
            ["record_kind", "occurred_at", "as_of", "basis", "role", "performer_name", "certs", "flags"], [.. txs.Where(t => t.PerformerCert is not null).Select(t => t.Id)]));

        // ---- the official leak-rate runs with their parameter set code (superseded runs stay listed, restated by their successor)
        var series = LeakRateObserver.SeriesKey(a);
        var runs = await (from r in db.Set<CalcRun>().AsNoTracking()
                          join p in db.Set<CalcParameterSet>().AsNoTracking() on r.ParameterSetId equals p.Id into ps
                          from p in ps.DefaultIfEmpty()
                          where r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName) && r.CreatedAt <= request.AsOf
                          orderby r.OccurredAt, r.CreatedAt, r.Id
                          select new { r, Code = p == null ? null : p.Code, SetVersion = p == null ? (int?)null : p.SetVersion }).ToListAsync(ct);
        var restatedBy = runs.Where(x => x.r.SupersedesRunId is not null).GroupBy(x => x.r.SupersedesRunId!.Value).ToDictionary(g => g.Key, g => g.First().r.Id);
        sections.Add(new PacketSectionRows("rate_results", "Leak-rate results", [.. runs.Select(x =>
        {
            var results = SafeParse(x.r.Results) as JsonObject;
            return new JsonObject
            {
                ["run_id"] = x.r.Id.ToString("D"), ["calculation"] = x.r.CalculationName, ["calculation_version"] = x.r.CalculationVersion, ["parameter_set"] = x.Code,
                ["parameter_set_version"] = x.SetVersion, ["as_of"] = Day(x.r.AsOfDate), ["occurred_at"] = Iso(x.r.OccurredAt), ["recorded_at"] = Iso(x.r.CreatedAt),
                ["state"] = results?["state"]?.DeepClone(), ["rate_percent"] = results?["rate_percent"]?.DeepClone(), ["rate_percent_exact"] = results?["rate_percent_exact"]?.DeepClone(),
                ["inputs"] = SafeParse(x.r.Inputs), ["supersedes_run_id"] = x.r.SupersedesRunId?.ToString("D"),
                ["restated_by_run_id"] = restatedBy.TryGetValue(x.r.Id, out var by) ? by.ToString("D") : null, ["correction_reason"] = x.r.CorrectionReason, ["actor_kind"] = x.r.ActorKind,
            };
        })], ["as_of", "calculation", "parameter_set", "state", "rate_percent", "restated_by_run_id"], [.. runs.Select(x => x.r.Id)]));

        // ---- restatements (as stored)
        var snake = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var restatements = await db.Set<RefrigerantRestatement>().AsNoTracking().Where(r => r.ApplianceAssetId == a && r.CreatedAt <= request.AsOf).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        sections.Add(new PacketSectionRows("restatements", "Restatements", [.. restatements.Select(r =>
        {
            var o = (JsonSerializer.SerializeToNode(r, snake) as JsonObject)!;
            o.Remove("org_id");
            return o;
        })], ["created_at", "old_run_id", "new_run_id"], [.. restatements.Select(r => r.Id)]));

        // ---- the deadline clocks of the appliance and of its pack records (and their review tasks), with the template version and the zone
        var clocks = await db.Database.SqlQuery<ClockRow>($"""
            SELECT k.id AS "Id", t.code AS "Code", t.name AS "Name", k.clock_template_version AS "Version", k.start_local_date AS "StartLocalDate", k.due_local_date AS "DueLocalDate",
                   k.site_tz_id AS "Zone", coalesce(k.deadline_status, k.state) AS "Status", k.subject_kind AS "SubjectKind", k.subject_id AS "SubjectId"
            FROM app.work_order_clock k
            JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            WHERE (k.subject_kind = 'asset' AND k.subject_id = {a})
               OR (k.subject_kind = 'pack_record' AND EXISTS (SELECT 1 FROM app.pack_record p WHERE p.org_id = k.org_id AND p.id = k.subject_id AND p.asset_id = {a}))
               OR (k.subject_kind = 'review_task' AND EXISTS (SELECT 1 FROM app.review_task r JOIN app.pack_record p ON p.org_id = r.org_id AND p.id = r.subject_id
                   WHERE r.org_id = k.org_id AND r.clock_id = k.id AND r.subject_kind = 'pack_record' AND p.asset_id = {a}))
            ORDER BY k.start_local_date, t.code, k.id
            """).ToListAsync(ct);
        sections.Add(new PacketSectionRows("clocks", "Deadline clocks", [.. clocks.Select(k => new JsonObject
        {
            ["clock_id"] = k.Id.ToString("D"), ["template"] = k.Code, ["name"] = k.Name, ["template_version"] = k.Version, ["start"] = Day(k.StartLocalDate), ["due"] = Day(k.DueLocalDate),
            ["time_zone"] = k.Zone, ["status"] = k.Status, ["subject_kind"] = k.SubjectKind, ["subject_id"] = k.SubjectId?.ToString("D"),
        })], ["template", "start", "due", "status", "time_zone"], [.. clocks.Select(k => k.Id)]));
        return sections;
    }

    private static JsonNode? SafeParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private sealed class ClockRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public int? Version { get; set; }
        public DateOnly? StartLocalDate { get; set; }
        public DateOnly? DueLocalDate { get; set; }
        public string? Zone { get; set; }
        public string? Status { get; set; }
        public string? SubjectKind { get; set; }
        public Guid? SubjectId { get; set; }
    }
}
