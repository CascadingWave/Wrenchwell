using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Reporting.Col;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 13 R3 (FLT-18, FLT-40; spec 4, 5): the pack report definitions served by SOURCE (the code and the title are the pack's data, never a
/// literal here): pack_pm_coverage (the schedule completeness of the declaring pack's classes) and pack_outside_copies (the signed outside
/// reports with no copy on file, layouts with an outside_copy block). A declared code is listed and run like a compliance report while its pack
/// is on for the organization or one of its sites; a site where the pack is off, another organization and an unknown code answer the
/// unknown-report 404 alike. Live reads, nothing stored.
/// </summary>
public sealed partial class PackSourceReports(AppDbContext db, IDeclaredReports declared, ReportRunner runner, IClock clock, IEnumerable<IPackRowSource> rowSources)
{
    private static readonly ReportSource AssetsView = new(Areas.Assets, Actions.View);
    private static readonly ReportSource PackRecordsView = new(Areas.PackRecords, Actions.View);

    private static readonly ReportColumn[] CoverageColumns =
        [T("assetNumber", "Asset"), T("class", "Class"), T("site", "Site"), T("status", "Status"), T("finding", "Finding"), T("pms", "PMs"), D("earliestDue", "Earliest due")];

    private static readonly ReportColumn[] OutsideColumns =
        [T("assetNumber", "Asset"), T("entityName", "Inspected by"), D("reportDate", "Report date"), N("daysSince", "Days since"), T("site", "Site")];

    /// <summary>The definition of a declared code whose source is served here, or null.</summary>
    public async Task<(ReportDefinition Definition, DeclaredReport Declared)?> DefinitionAsync(string code, CancellationToken ct)
    {
        var d = (await declared.DefinitionsAsync(ct)).FirstOrDefault(x => x.Code == code && (x.Source == PackReportSources.PackPmCoverage || x.Source == PackReportSources.PackOutsideCopies
                                                                                     || x.Source == PackReportSources.PackFleetBoard || x.Source == PackReportSources.PackFilesInRetention
                                                                                     || rowSources.Any(r => r.Source == x.Source)));
        if (d is null) return null;
        // Run 14 R1 (REF-07, RC12): a source whose rows a pack module computes (IPackRowSource)
        // Run 15 final review (S1): an organization-level source (IPackRowSourceOrgWide) needs its verb at every site, as the other org-wide sources
        if (rowSources.FirstOrDefault(r => r.Source == d.Source) is { } rs)
            return (new ReportDefinition(d.Code, d.Name, ComplianceReports.Family, [.. rs.Columns.Select(c => new ReportColumn(c.Key, c.Label, c.Kind))],
                new ReportSource(rs.Permission.Area, rs.Permission.Action), "q.\"" + rs.Columns[0].Key + "\"", Module: d.PackCode,
                AllSites: rs is IPackRowSourceOrgWide, OrgWide: rs is IPackRowSourceOrgWide), d);
        if (FleetR4DefinitionOf(d) is { } r4) return (r4, d); // Run 13 R4 (FLT-51, FLT-52): the board and the files in retention
        var def = d.Source == PackReportSources.PackPmCoverage
            ? new ReportDefinition(d.Code, d.Name, ComplianceReports.Family, CoverageColumns, AssetsView, "q.\"finding\", q.\"assetNumber\", q.\"id\"", Module: d.PackCode)
            : new ReportDefinition(d.Code, d.Name, ComplianceReports.Family, OutsideColumns, PackRecordsView, "q.\"daysSince\" DESC, q.\"assetNumber\"", Module: d.PackCode);
        return (def, d);
    }

    /// <summary>
    /// Run 13b R2 (HCF-28-AC3): the export of a pack row source that names its own export verb needs that verb (at the site, or at the caller's
    /// sites); refused 403 otherwise. Other sources and definitions are unchanged.
    /// </summary>
    public async Task EnsureExportAsync(string code, Guid? siteId, CancellationToken ct)
    {
        if (await DefinitionAsync(code, ct) is not { } hit) return;
        if (rowSources.FirstOrDefault(r => r.Source == hit.Declared.Source) is not IPackRowSourceExport export) return;
        var def = hit.Definition with { Source = new ReportSource(export.ExportPermission.Area, export.ExportPermission.Action) };
        await runner.AuthorizeAsync(def, siteId, ct, catalogRule: false);
    }

    public async Task<IReadOnlyList<ReportDefinition>> DefinitionsAsync(CancellationToken ct)
    {
        var list = new List<ReportDefinition>();
        foreach (var d in await declared.DefinitionsAsync(ct))
            if (await DefinitionAsync(d.Code, ct) is { } hit) list.Add(hit.Definition);
        return list;
    }

    /// <summary>
    /// OR40: an outside_copy block decides the outside-report list only when it names kind_field, kind_value and copy_field as non-empty text;
    /// a malformed block is skipped (its layout lists nothing) instead of listing every signed record of the layout.
    /// </summary>
    private static bool WellFormedOutsideCopy(JsonObject block) =>
        new[] { "kind_field", "kind_value", "copy_field" }.All(k => Wrenchwell.Data.JsonText.StringOrNull(block, k) is { Length: > 0 });

    /// <summary>Run 14 R7 (REF-67): the formula_text and rules_text the declaring pack states for the definition (pack data; null when absent).</summary>
    public static (string? Formula, string? Rules) TextsOf(DeclaredReport d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var item = ((JsonNode.Parse(d.Content) as JsonObject)?["report_definitions"] as JsonArray ?? []) /* OR29: a non-object root states nothing */.OfType<JsonObject>().FirstOrDefault(r => Wrenchwell.Data.JsonText.StringOrNull(r, "code") == d.Code); // FX16-38
        return (Wrenchwell.Data.JsonText.StringOrNull(item, "formula_text"), Wrenchwell.Data.JsonText.StringOrNull(item, "rules_text"));
    }

    /// <summary>Run 15 R8 (FDA-54, spec 3.6): the definition_version the declaring pack states for the definition (text or number; null when absent).</summary>
    public static string? VersionOf(DeclaredReport d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var item = ((JsonNode.Parse(d.Content) as JsonObject)?["report_definitions"] as JsonArray ?? []) /* OR29: a non-object root states nothing */.OfType<JsonObject>().FirstOrDefault(r => Wrenchwell.Data.JsonText.StringOrNull(r, "code") == d.Code); // FX16-38
        return item?["definition_version"] switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonNode n => n.ToJsonString(),
            _ => null,
        };
    }

    /// <summary>Run 14 R7 (REF-67): the declared definitions served here with their declaration (the list carries the formula and rules).</summary>
    public async Task<IReadOnlyList<(ReportDefinition Definition, DeclaredReport Declared)>> DefinitionPairsAsync(CancellationToken ct)
    {
        var list = new List<(ReportDefinition, DeclaredReport)>();
        foreach (var d in await declared.DefinitionsAsync(ct))
            if (await DefinitionAsync(d.Code, ct) is { } hit) list.Add(hit);
        return list;
    }

    public async Task<ReportRunResult> RunAsync(ReportDefinition def, DeclaredReport source, ReportQuery q, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (formula, rules) = TextsOf(source);
        var result = await RunCoreAsync(def, source, q, ct);
        var version = VersionOf(source); // Run 15 R8 (FDA-54): shown beside the result
        return formula is null && rules is null && version is null ? result : result with { FormulaText = formula, RulesText = rules, DefinitionVersion = version };
    }

    private async Task<ReportRunResult> RunCoreAsync(ReportDefinition def, DeclaredReport source, ReportQuery q, CancellationToken ct)
    {
        // a site where the declaring pack is off is the unknown report (RS isolation, FLT-18 AC4)
        if (q.SiteId is { } site && source.Sites is { } on && !on.Contains(site)) throw new NotFoundException("Report");
        var scope = await runner.AuthorizeAsync(def, q.SiteId, ct, catalogRule: false);
        // Run 13 fix round 2 (B3, RS): without a siteId the run covers only the caller's sites where the declaring pack is on (a site where it is
        // off lists no row); source.Sites null means the pack is on for the whole organization
        if (source.Sites is { } packOn)
            scope = scope with { Sites = scope.Sites is null ? packOn.ToHashSet() : scope.Sites.Where(packOn.Contains).ToHashSet(), AllSitesVisible = false };
        if (rowSources.FirstOrDefault(r => r.Source == source.Source) is { } rowSource)
        {
            var sites = q.SiteId is { } one ? new HashSet<Guid> { one } : scope.Sites;
            // Run 13b R1 (F1509): a filtered source reads the as-of date and the run's filters
            var rows = rowSource is IPackRowSourceFiltered filtered
                ? await filtered.RowsAsync(sites, new PackRowFilter(q.AsOf, q.From, q.To, q.Filters ?? new Dictionary<string, string>()), ct)
                : await rowSource.RowsAsync(sites, ct);
            // Run 14 R7 (REF-67-AC5, RS isolation): one subject (an asset) of the run: an id of another organization (RLS), outside the caller's
            // sites or unknown answers the same 404; the rows kept are those that name the subject
            if (q.SubjectId is { } subject)
            {
                var subjectSite = await SubjectSiteAsync(subject, ct);
                if (subjectSite is not { } s || !scope.Covers(s) || (q.SiteId is { } only && only != s)) throw new NotFoundException("Report");
                var key = subject.ToString("D");
                rows = [.. rows.Where(r => r.ToJsonString().Contains(key, StringComparison.OrdinalIgnoreCase))];
            }

            var run = await runner.RunRowsAsync(def, q, scope, [.. rows], null, ct);
            // Run 14 R7 review B1: a source that bounded its subjects answers Truncated (never a silent drop)
            return rowSource is IPackRowSourceTruncation { Truncated: true } ? run with { Truncated = true } : run;
        }

        if (source.Source == PackReportSources.PackFleetBoard) return await runner.RunRowsAsync(def, q, scope, await BoardRowsAsync(source, scope, q, ct), null, ct);
        if (source.Source == PackReportSources.PackFilesInRetention) return await runner.RunRowsAsync(def, q, scope, await FilesRowsAsync(source, scope, q, ct), null, ct);
        if (source.Source == PackReportSources.PackPmCoverage)
        {
            var classes = (JsonNode.Parse(source.Content) as JsonObject)?["asset_classes"] is JsonArray a ? /* OR43: a non-object root lists no class */ a.OfType<JsonObject>().Select(c => Wrenchwell.Data.JsonText.StringOrNull(c, "code")).OfType<string>() /* OR29 */.ToArray() : [];
            return await runner.RunSqlAsync(def, new ReportSql(CoverageSql), q, scope, new Dictionary<string, object?> { ["classes"] = classes }, ct);
        }

        return await runner.RunRowsAsync(def, q, scope, await OutsideRowsAsync(scope, q, ct), null, ct);
    }

    /// <summary>Run 14 R7: the site of an asset visible under RLS (the site root above its location), or null.</summary>
    private async Task<Guid?> SubjectSiteAsync(Guid assetId, CancellationToken ct) =>
        (await db.Database.SqlQuery<Guid>($"""
            SELECT s.id AS "Value" FROM app.asset a
            JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
            JOIN app.site s ON s.org_id = lc.org_id AND s.id = lc.ancestor_id
            WHERE a.id = {assetId}
            """).ToListAsync(ct)).Cast<Guid?>().FirstOrDefault();

    /// <summary>The signed reports of layouts with an outside_copy block whose effective fields (addenda applied) say outside and no copy on file.</summary>
    private async Task<List<JsonObject>> OutsideRowsAsync(DatasetScope scope, ReportQuery q, CancellationToken ct)
    {
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => t.Layouts != null).Select(t => new { t.Id, t.Layouts }).ToListAsync(ct);
        var rows = new List<JsonObject>();
        foreach (var t in types)
        {
            if (JsonNode.Parse(t.Layouts!) is not JsonArray layouts) continue;
            // OR29: a layout without a numeric layout_version (malformed content) is skipped, never a 500; the first of a repeated version wins
            var blocks = new Dictionary<int, JsonObject>();
            foreach (var l in layouts.OfType<JsonObject>())
                if (l["outside_copy"] is JsonObject oc && l["layout_version"] is JsonValue lv && lv.TryGetValue<int>(out var ver) && WellFormedOutsideCopy(oc)) blocks.TryAdd(ver, oc); // OR40
            if (blocks.Count == 0) continue;
            var records = await (from r in db.Set<PackRecord>().AsNoTracking()
                                 join a in db.Set<Asset>().AsNoTracking() on r.AssetId equals a.Id
                                 where r.RecordTypeId == t.Id && r.LockedAt != null
                                 select new { r.Id, r.SiteId, r.Fields, r.LayoutVersion, a.Tag }).ToListAsync(ct);
            foreach (var r in records)
            {
                if (r.LayoutVersion is not { } v || !blocks.TryGetValue(v, out var b) || !scope.Covers(r.SiteId) || (q.SiteId is { } only && only != r.SiteId)) continue;
                var fields = await EffectiveAsync(r.Id, r.Fields, ct);
                if (fields.GetValueOrDefault((Wrenchwell.Data.JsonText.StringOrNull(b, "kind_field") ?? string.Empty)) != Wrenchwell.Data.JsonText.StringOrNull(b, "kind_value")) continue;
                if (fields.GetValueOrDefault((Wrenchwell.Data.JsonText.StringOrNull(b, "copy_field") ?? string.Empty)) == "true") continue;
                var date = fields.GetValueOrDefault((Wrenchwell.Data.JsonText.StringOrNull(b, "date_field") ?? string.Empty)) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d : (DateOnly?)null;
                var zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == r.SiteId).Select(x => x.TimeZone).SingleAsync(ct);
                var today = SiteDateMath.Today(clock, zone);
                rows.Add(new JsonObject
                {
                    ["id"] = r.Id, ["siteId"] = r.SiteId, ["assetNumber"] = r.Tag, ["entityName"] = fields.GetValueOrDefault((Wrenchwell.Data.JsonText.StringOrNull(b, "entity_field") ?? string.Empty)),
                    ["reportDate"] = date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["daysSince"] = date is { } dd ? SiteDateMath.DaysBetween(dd, today) : null,
                });
            }
        }

        return [.. rows.OrderByDescending(r => (int?)r["daysSince"] ?? 0).ThenBy(r => (string?)r["assetNumber"], StringComparer.Ordinal)];
    }

    private async Task<Dictionary<string, string?>> EffectiveAsync(Guid recordId, string json, CancellationToken ct)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(json))
        {
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) result[p.Name] = p.Value.GetString();
        }

        foreach (var a in await db.Set<PackRecordAddendum>().AsNoTracking().Where(x => x.PackRecordId == recordId && x.FieldCode != null).OrderBy(x => x.Seq).ToListAsync(ct))
        {
            if (a.NewValue is null) result.Remove(a.FieldCode!);
            else if (JsonNode.Parse(a.NewValue) is JsonValue v && v.TryGetValue<string>(out var s)) result[a.FieldCode!] = s;
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ the schedule completeness query (FLT-18-AC3: PM and asset tables only)

    private const string CmpPmCoverage = "cmp_pm_coverage";

    /// <summary>
    /// The live assets of the pack's classes with a gap: no live instance of an active PM (no_operation) or live instances with no due date
    /// (no_due_date); the PMs and their kinds; the earliest due. A live read of app.asset, app.asset_class, app.pm_instance and app.pm_schedule.
    /// </summary>
    private static readonly string CoverageSql = CmpPmCoverage.Length > 0 ? """
        SELECT a.id AS "id", s.id AS "siteId", sn.name AS "site", a.tag AS "assetNumber", ac.name AS "class", a.status AS "status",
               CASE WHEN NOT EXISTS (SELECT 1 FROM app.pm_instance i JOIN app.pm_schedule ps ON ps.org_id = i.org_id AND ps.id = i.pm_schedule_id
                                     WHERE i.org_id = a.org_id AND i.asset_id = a.id AND i.state <> 'retired' AND ps.state = 'active')
                    THEN 'no_operation' ELSE 'no_due_date' END AS "finding",
               (SELECT string_agg(ps.name || ' (' || ps.kind || ')', '; ' ORDER BY ps.name) FROM app.pm_instance i
                  JOIN app.pm_schedule ps ON ps.org_id = i.org_id AND ps.id = i.pm_schedule_id
                WHERE i.org_id = a.org_id AND i.asset_id = a.id AND ps.state = 'active') AS "pms",
               (SELECT min(coalesce(i.effective_due_local_date, i.next_due_local_date)) FROM app.pm_instance i
                  JOIN app.pm_schedule ps ON ps.org_id = i.org_id AND ps.id = i.pm_schedule_id
                WHERE i.org_id = a.org_id AND i.asset_id = a.id AND i.state <> 'retired' AND ps.state = 'active') AS "earliestDue"
        FROM app.asset a
        JOIN app.asset_class ac ON ac.org_id = a.org_id AND ac.id = a.asset_class_id
        JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
        JOIN app.site s ON s.org_id = lc.org_id AND s.id = lc.ancestor_id
        LEFT JOIN app.location_node sn ON sn.org_id = s.org_id AND sn.id = s.id
        WHERE ac.pack_item_code = ANY(@classes) AND a.status NOT IN ('retired', 'disposed')
          AND NOT EXISTS (SELECT 1 FROM app.pm_instance i JOIN app.pm_schedule ps ON ps.org_id = i.org_id AND ps.id = i.pm_schedule_id
                          WHERE i.org_id = a.org_id AND i.asset_id = a.id AND i.state <> 'retired' AND ps.state = 'active'
                            AND coalesce(i.effective_due_local_date, i.next_due_local_date) IS NOT NULL)
        """ : string.Empty;
}
