using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>One open item read for a switch-off blocker (raw SQL row).</summary>
internal sealed class PackBlockRow
{
    public Guid Id { get; set; }
    public Guid? SiteId { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset? Since { get; set; }
}

/// <summary>
/// Run 9 R7 (PEN-52, T7; K6 A15): the open permits under a pack: status current or pending (Run 9 Gate 4 H2: a pending permit becomes current
/// at its last signature; cancelled permits never block), the template's pack_id (M037) names the pack. Reads only (no signature table is
/// touched). Run 12 R2 (S37, F526): an expired permit not yet cancelled is still open (past end, not cancelled) and blocks too.
/// </summary>
public sealed class PermitPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<PackBlockRow>($"""
            SELECT p.id AS "Id", coalesce(p.site_id, w.site_id) AS "SiteId", coalesce(p.permit_number, t.name) AS "Label", coalesce(p.issued_at, p.created_at) AS "Since"
            FROM app.work_order_permit p
            JOIN app.permit_template t ON t.org_id = p.org_id AND t.id = p.permit_template_id
            JOIN platform.pack k ON k.id = t.pack_id
            LEFT JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id
            WHERE k.code = {packCode} AND p.status IN ('current', 'pending', 'expired')
            """).ToListAsync(ct);
        return [.. rows.Where(r => r.SiteId is { } s && (siteId is null || s == siteId))
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.OpenPermit, "work_order_permit", r.Id, r.Label ?? "Permit", r.SiteId!.Value, r.Since))];
    }
}

/// <summary>
/// Run 9 R7 (PEN-52, T7; K6 A3): the open regulated clocks under a pack: a deadline clock running or extended whose template is regulated and
/// whose template pack_id (M110) names the pack. Reads only. Run 14 R3 (F1316, RS hard stop): a paused or breached clock is still open and
/// blocks too (never fewer than before).
/// </summary>
public sealed class ClockPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<PackBlockRow>($"""
            SELECT c.id AS "Id", coalesce(c.site_id, w.site_id) AS "SiteId", t.name || coalesce(' on ' || w.number, '') AS "Label", c.started_at AS "Since"
            FROM app.work_order_clock c
            JOIN app.clock_template t ON t.org_id = c.org_id AND t.id = c.clock_template_id
            JOIN platform.pack k ON k.id = t.pack_id
            LEFT JOIN app.work_order w ON w.org_id = c.org_id AND w.id = c.work_order_id
            WHERE k.code = {packCode} AND c.rule_type = 'deadline' AND c.deadline_status IN ('running', 'extended', 'paused', 'breached') AND t.regulated
            """).ToListAsync(ct);
        return [.. rows.Where(r => r.SiteId is { } s && (siteId is null || s == siteId))
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.OpenRegulatedClock, "work_order_clock", r.Id, r.Label ?? "Clock", r.SiteId!.Value, r.Since))];
    }
}

/// <summary>
/// Run 15 R8 (FDA-57, PD29; spec Pack D R8 4.9): the open review tasks under a pack: app.review_task in state open whose template's pack_code
/// names the pack (a task with no clock is listed too, the gap ClockPackBlocker leaves). Closing the task, or cancelling it with a reason, clears
/// it; reassigning is not a state. Reads only.
/// </summary>
/// <remarks>
/// Run 15 F1713 (found by the R8 regression, HCF-10-AC2): only the open tasks of review templates the pack's content marks
/// blocks_switch_off true count (a template-level opt-in carried by pack content, read from every content version of the pack so a marking is
/// never lost by a re-version; the OpenRegulatedRecordPackBlocker precedent). A pack whose review templates do not opt in is not blocked by its
/// review tasks (its regulated clocks still block through ClockPackBlocker). No pack or template literal in code.
/// </remarks>
public sealed class OpenReviewTaskPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    /// <summary>The content key of a review task template that opts its open tasks into blocking the pack's switch-off.</summary>
    public const string BlocksSwitchOffKey = "blocks_switch_off";

    private const string TemplatesKey = "review_task_templates";

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var codes = await BlockingTemplateCodesAsync(packCode, ct);
        if (codes.Length == 0) return [];
        var rows = await db.Database.SqlQuery<PackBlockRow>($"""
            SELECT k.id AS "Id", k.site_id AS "SiteId", t.name AS "Label", k.created_at AS "Since"
            FROM app.review_task k
            JOIN app.review_task_template t ON t.org_id = k.org_id AND t.id = k.template_id
            WHERE t.pack_code = {packCode} AND k.state = 'open' AND t.code = ANY({codes})
            """).ToListAsync(ct);
        return [.. rows.Where(r => r.SiteId is { } s && (siteId is null || s == siteId))
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.OpenReviewTask, "review_task", r.Id, r.Label ?? "Review task", r.SiteId!.Value, r.Since))];
    }

    /// <summary>F1713: the review task template codes any content version of the pack marks blocks_switch_off true.</summary>
    private async Task<string[]> BlockingTemplateCodesAsync(string packCode, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return [];
        var contents = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId && v.Content != null).Select(v => v.Content!).ToListAsync(ct);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in contents)
        {
            if (!text.Contains(BlocksSwitchOffKey, StringComparison.Ordinal)) continue;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                continue;
            }

            foreach (var t in (node?[TemplatesKey] as JsonArray ?? []).OfType<JsonObject>())
                if (t[BlocksSwitchOffKey] is JsonValue b && b.TryGetValue<bool>(out var on) && on && (string?)t["code"] is { } code) codes.Add(code);
        }

        return [.. codes];
    }
}
