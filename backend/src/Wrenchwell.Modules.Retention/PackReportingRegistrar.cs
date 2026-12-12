using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R6 (SAF-70 AC6, K-RPT9; S25, F508; design D12): a pack switched on registers its dashboard tiles and report definitions for the
/// organization: one reporting.dashboardtile.registered per dashboard_tiles code and one reporting.reportdefinition.registered per
/// report_definitions code of the pack's latest content version, once per code, organization and content version (a later switch-on of the
/// same version, at another site, writes none). Written in the switch's unit of work through the audit writer, so a refused row fails the
/// switch and nothing is registered. The registry itself stays content-held (the tiles and reports are read from the content in force);
/// these rows are the organization's record of when each item became available. Entity: the content version.
/// </summary>
public sealed class PackReportingRegistrar(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public const string EntityType = "pack_content_version";

    /// <summary>Run 14 R1 (RR4, F6): an adopted newer content version adds what it has, as a switch-on does (append only).</summary>
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => new { v.Id, v.Version, v.Content }).FirstOrDefaultAsync(ct);
        if (content?.Content is null || JsonNode.Parse(content.Content) is not JsonObject manifest) return;
        var tiles = Codes(manifest, "dashboard_tiles", "label");
        var reports = Codes(manifest, "report_definitions", "name");
        if (tiles.Count == 0 && reports.Count == 0) return;

        // two switch-ons of the organization at once register once (the second waits for the first, then finds its rows)
        var key = content.Id.ToString();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('wrenchwell.pack_reporting_registration:' || {key}, 0))", ct);
        await RegisterAsync(ReportingEvents.DashboardTileRegistered, tiles, content.Id, content.Version, packCode, ct);
        await RegisterAsync(ReportingEvents.ReportDefinitionRegistered, reports, content.Id, content.Version, packCode, ct);
    }

    private async Task RegisterAsync(string action, IReadOnlyList<(string Code, string? Label, string? Source)> items, Guid versionId, string version, string packCode,
        CancellationToken ct)
    {
        if (items.Count == 0) return;
        var done = (await db.Database.SqlQuery<string>($"""
            SELECT coalesce(new_value ->> 'code', '') AS "Value" FROM audit.audit_event WHERE action = {action} AND entity_type = {EntityType} AND entity_id = {versionId}
            """).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var (code, label, source) in items)
        {
            if (done.Contains(code)) continue;
            await audit.WriteAsync(new AuditEntry(action, EntityType, versionId, null,
                new { code, label, source, pack = packCode, content_version = version, content_version_id = versionId }), ct);
        }
    }

    private static List<(string Code, string? Label, string? Source)> Codes(JsonObject manifest, string key, string labelKey)
    {
        var result = new List<(string, string?, string?)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in (manifest[key] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)item["code"] is { Length: > 0 } code && seen.Add(code)) result.Add((code, (string?)item[labelKey], (string?)item["source"]));
        }

        return result;
    }
}
