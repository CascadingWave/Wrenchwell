using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 13 R3 (FL19, FLT-42 AC1, AC3, AC4; seam P9): the overdue regulated items of an asset, evaluated now in the asset's site zone: each live
/// instance of an active regulated PM whose effective due date is before today (kind pm; the instance keeps running while the asset is out of
/// service, PD1), and each running regulated clock on the asset that has breached (kind clock). The tracker instance mirrors its PM instance and
/// is not listed twice. Read only; no permission of its own (the caller decided it: return-readiness, the closeout view, the return gate).
/// </summary>
public sealed class OverdueRegulatedReader(AppDbContext db, IClock clock) : IOverdueRegulatedReader
{
    public async Task<IReadOnlyList<OverdueRegulatedItem>> ForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var result = new List<OverdueRegulatedItem>();
        var rows = await (from i in db.Set<PmInstance>().AsNoTracking()
                          join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                          where i.AssetId == assetId && p.Regulated && p.State == PmStates.Active && i.State != PmInstanceStates.Retired && i.EffectiveDueLocalDate != null
                          select new { i.Id, p.Name, i.EffectiveDueLocalDate, i.HardMaxDueLocalDate, i.SiteTzId }).ToListAsync(ct);
        foreach (var r in rows)
        {
            var today = SiteDateMath.Today(clock, r.SiteTzId);
            var due = r.EffectiveDueLocalDate!.Value;
            if (due >= today) continue;
            result.Add(new OverdueRegulatedItem(OverdueRegulatedKinds.Pm, r.Name, due, r.HardMaxDueLocalDate, SiteDateMath.DaysBetween(due, today), r.Id,
                r.HardMaxDueLocalDate is { } hm && hm < today));
        }

        var clocks = await db.Set<WorkOrderClock>().AsNoTracking()
            .Where(c => c.SubjectKind == "asset" && c.SubjectId == assetId && c.Regulated && c.BreachedAt != null && c.StoppedAt == null)
            .Select(c => new { c.Id, c.DueLocalDate, c.DueAt, c.CapLocalDate, c.SiteTzId, c.BreachedAt }).ToListAsync(ct);
        foreach (var c in clocks)
        {
            var zone = c.SiteTzId ?? "Etc/UTC";
            var today = SiteDateMath.Today(clock, zone);
            var due = c.DueLocalDate ?? (c.DueAt is { } at ? SiteDateMath.ToSiteLocalDate(at, zone) : SiteDateMath.ToSiteLocalDate(c.BreachedAt!.Value, zone));
            result.Add(new OverdueRegulatedItem(OverdueRegulatedKinds.Clock, "Regulated deadline", due, c.CapLocalDate, Math.Max(0, SiteDateMath.DaysBetween(due, today)), c.Id,
                c.CapLocalDate is { } cap && cap < today));
        }

        await ReviewTaskClocksAsync(assetId, result, ct);
        return [.. result.OrderBy(i => i.DueLocalDate).ThenBy(i => i.Kind, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Run 14 R4 (REF-37; spec 4.7): the union of breached regulated review-task clocks whose task subject is a pack record whose record type's
    /// clock_governance asset_field names the asset; a paused, closed or satisfied clock and an informational template (content optional) are
    /// left out. Pack-neutral: the field name is the record type's data. Asset-subject rows above are unchanged.
    /// </summary>
    private async Task ReviewTaskClocksAsync(Guid assetId, List<OverdueRegulatedItem> result, CancellationToken ct)
    {
        var needle = assetId.ToString("D");
        var rows = await db.Database.SqlQuery<ReviewClockRow>($"""
            SELECT k.id AS "Id", k.due_local_date AS "DueLocalDate", k.cap_local_date AS "CapLocalDate", k.site_tz_id AS "SiteTzId", ct.code AS "Code", ct.name AS "Name",
                   p.fields::text AS "Fields", t.layouts::text AS "Layouts", p.layout_version AS "LayoutVersion", p.asset_id AS "RecordAssetId",
                   k.deadline_status AS "DeadlineStatus"
            FROM app.work_order_clock k
            JOIN app.review_task r ON r.org_id = k.org_id AND r.clock_id = k.id
            JOIN app.pack_record p ON p.org_id = r.org_id AND p.id = r.subject_id
            JOIN rules.record_type t ON t.id = p.record_type_id
            JOIN app.clock_template ct ON ct.org_id = k.org_id AND ct.id = k.clock_template_id
            WHERE r.subject_kind = 'pack_record' AND k.rule_type = 'deadline' AND k.regulated AND k.stopped_at IS NULL
              AND (k.deadline_status = 'breached' OR (k.deadline_status IN ('running', 'extended') AND strpos(t.layouts::text, 'list_open') > 0))
              AND (strpos(p.fields::text, {needle}) > 0 OR p.asset_id = {assetId})
            """).ToListAsync(ct);
        if (rows.Count == 0) return;
        var informational = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "clock_templates", ct))
            if (ClockR4Data.IsOptionalItem(item) && (string?)item["code"] is { } code) informational.Add(code);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "ruleSets", ct)) ClockR4Data.CollectOptional(item, informational);
        foreach (var c in rows)
        {
            if (informational.Contains(c.Code) || result.Any(x => x.RefId == c.Id)) continue;
            if (ClockR4Data.Governance(c.Layouts, c.LayoutVersion) is not { } governance) continue;
            var open = c.DeadlineStatus != "breached";
            if (open && !governance.ListOpen) continue; // Run 13b R3 (HCF-50): a running clock only where the governance says list_open
            if (governance.AssetField is { } field)
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(c.Fields ?? "{}")?[field] is not System.Text.Json.Nodes.JsonValue v || !v.TryGetValue<string>(out var named)
                    || !Guid.TryParse(named, out var named2) || named2 != assetId) continue;
            }
            else if (!governance.ListOpen || c.RecordAssetId != assetId) continue; // no asset_field: the record's own asset (list_open governance only)
            var zone = c.SiteTzId ?? "Etc/UTC";
            var today = SiteDateMath.Today(clock, zone);
            var due = c.DueLocalDate ?? today;
            result.Add(new OverdueRegulatedItem(OverdueRegulatedKinds.Clock, c.Name, due, c.CapLocalDate, Math.Max(0, SiteDateMath.DaysBetween(due, today)), c.Id,
                c.CapLocalDate is { } cap && cap < today) { State = open ? "open" : "overdue" });
        }
    }

    private sealed class ReviewClockRow
    {
        public Guid Id { get; set; }
        public DateOnly? DueLocalDate { get; set; }
        public DateOnly? CapLocalDate { get; set; }
        public string? SiteTzId { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Fields { get; set; }
        public string? Layouts { get; set; }
        public int? LayoutVersion { get; set; }

        public Guid? RecordAssetId { get; set; }

        public string? DeadlineStatus { get; set; }
    }
}
