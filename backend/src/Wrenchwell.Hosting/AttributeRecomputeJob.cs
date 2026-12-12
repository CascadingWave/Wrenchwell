using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R2 the attribute.recompute queued job kind (PEN-17-AC1, AC4; fork K518), run by <see cref="OrganizationJobs"/> as the system job in the
/// organization's unit of work, once per correction (the job record's own status keeps it idempotent, and so does the run supersession key).
/// An attribute correction: every current calculation run whose input came from the corrected value (calc_run.input_sources, as-of date in the
/// corrected row's period) gets a new run superseding it with the corrected value (the old run is never edited), its pack record subject gets a
/// calc_recompute addendum, and each new run is audited records.attribute.recomputed (old and new run). A site time zone correction: each open
/// deadline clock of the site gets a correction request (a clock correction row naming the zone correction; its dates are not rewritten, D4),
/// audited like every clock correction. The correction row's recompute status becomes done.
/// </summary>
public sealed class AttributeRecomputeJob(AppDbContext db, ICalculationRunner runs, IAttributeValues values, IPackRecordAddenda addenda, IAuditWriter audit, IClock clock)
{
    private static readonly string[] OpenClock = ["running", "extended", "breached", "paused"];

    public async Task RunAsync(string? relatedType, Guid? relatedId, CancellationToken ct)
    {
        if (relatedId is not { } id) return;
        if (relatedType == Run9RecordValues.RelatedAttribute) await AttributeAsync(id, ct);
        else if (relatedType == Run9RecordValues.RelatedZone) await ZoneAsync(id, ct);
        else throw new InvalidOperationException($"unknown recompute subject {relatedType}");
    }

    private async Task AttributeAsync(Guid correctionId, CancellationToken ct)
    {
        var c = await db.Set<AttributeValueHistory>().SingleOrDefaultAsync(h => h.Id == correctionId, ct);
        if (c is null || c.RecomputeStatus == "done") return;
        var nextFrom = await db.Set<AttributeValueHistory>().AsNoTracking()
            .Where(h => h.SubjectKind == c.SubjectKind && h.SubjectId == c.SubjectId && h.AttributeCode == c.AttributeCode && h.EditKind == "changed" && h.EffectiveFrom > c.EffectiveFrom)
            .MinAsync(h => (DateOnly?)h.EffectiveFrom, ct);
        var subject = c.SubjectId.ToString("D");
        var candidates = await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.calc_run r
            WHERE r.input_sources IS NOT NULL AND position({subject} in r.input_sources::text) > 0
              AND NOT EXISTS (SELECT 1 FROM app.calc_run n WHERE n.org_id = r.org_id AND n.supersedes_run_id = r.id)
            ORDER BY r.occurred_at, r.id
            """).ToListAsync(ct);
        // Run 9 R3-FIX X1: only a run of the asset's own site takes its value (a run of another site is never recomputed from it)
        // Run 9 R3-FIX2 R3d-5: the site-ancestor query runs only for an asset subject (no other subject kind is looked up as an asset id)
        var assetSites = c.SubjectKind == "asset"
            ? await (from a in db.Set<Asset>().AsNoTracking()
                     join l in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals l.DescendantId
                     where a.Id == c.SubjectId
                     select l.AncestorId).ToListAsync(ct)
            : [];
        foreach (var runId in candidates)
        {
            var run = await db.Set<CalcRun>().AsNoTracking().SingleAsync(r => r.Id == runId, ct);
            if (c.SubjectKind == "asset" && (run.SiteId is not { } runSite || !assetSites.Contains(runSite))) continue;
            if (JsonNode.Parse(run.InputSources!) is not JsonObject sources) continue;
            var replaced = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (input, node) in sources)
            {
                if (node is not JsonObject s || (string?)s["kind"] != CalcInputSources.KindAttribute || (string?)s["subjectId"] != subject
                    || (string?)s["attributeCode"] != c.AttributeCode || !DateOnly.TryParse((string?)s["asOf"], System.Globalization.CultureInfo.InvariantCulture, out var asOf)) continue;
                if (asOf < c.EffectiveFrom || (nextFrom is { } next && asOf >= next)) continue;
                if (await values.ValueAtAsync(c.SubjectKind, c.SubjectId, c.AttributeCode, asOf, ct) is { } value) replaced[input] = value;
            }

            if (replaced.Count == 0) continue;
            var reason = $"Recomputed after the correction of {c.AttributeCode} effective {c.EffectiveFrom:yyyy-MM-dd} ({c.Id})";
            var created = await runs.RecomputeWithInputsAsync(run.Id, replaced, reason, ct);
            if (created is null) continue;
            if (run.SubjectKind == PackRecordEntityTypes.Record && run.SubjectId is { } record) await addenda.AddRecomputeAddendumAsync(record, run.Id, created.Id, reason, ct);
            await audit.WriteAsync(new AuditEntry(AttributeEvents.Recomputed, "calc_run", created.Id, new { run_id = run.Id },
                new
                {
                    old_run_id = run.Id, new_run_id = created.Id, correction_id = c.Id, subject_kind = c.SubjectKind, subject_id = c.SubjectId, attribute_code = c.AttributeCode,
                    inputs = replaced, pack_record_id = run.SubjectKind == PackRecordEntityTypes.Record ? run.SubjectId : null,
                }, reason, SiteId: run.SiteId), ct);
        }

        c.RecomputeStatus = "done";
        await db.SaveChangesAsync(ct);
    }

    private async Task ZoneAsync(Guid historyId, CancellationToken ct)
    {
        var h = await db.Set<SiteTimeZoneHistory>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == historyId, ct);
        if (h?.ChangedBy is not { } by) return;
        var clocks = await (from c in db.Set<WorkOrderClock>()
                            join w in db.Set<WorkOrder>() on c.WorkOrderId equals w.Id
                            where c.RuleType == "deadline" && c.DeadlineStatus != null && OpenClock.Contains(c.DeadlineStatus) && w.SiteId == h.SiteId
                                  && c.StartedAt != null && c.StartLocalDate != null && c.DueLocalDate != null
                            select new { c, w.Id }).AsNoTracking().ToListAsync(ct);
        var reason = $"Site time zone corrected to {h.TzId} from {h.EffectiveFrom:yyyy-MM-dd HH:mm} UTC: review this clock ({h.Id})";
        foreach (var x in clocks)
        {
            var c = x.c;
            var explanation = JsonSerializer.Serialize(new[] { new { kind = "site_timezone_correction", history_id = h.Id, corrected_zone = h.TzId, previous_zone = h.PreviousTzId, dates_rewritten = false } });
            var row = new WorkOrderClockCorrection
            {
                Id = Ids.New(), ClockId = c.Id, WorkOrderId = x.Id, OldStartedAt = c.StartedAt!.Value, OldStartLocalDate = c.StartLocalDate!.Value, OldDueLocalDate = c.DueLocalDate!.Value,
                NewStartedAt = c.StartedAt.Value, NewStartLocalDate = c.StartLocalDate.Value, NewDueLocalDate = c.DueLocalDate.Value, Reason = reason, Explanation = explanation,
                CorrectedBy = by, RecordedAt = clock.UtcNow, OldDueAt = c.DueAt, NewDueAt = c.DueAt,
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.ClockCorrection, row.Id,
                new { due_local_date = c.DueLocalDate, due_at = c.DueAt },
                new { work_order_id = x.Id, clock_id = c.Id, correction = true, correction_request = true, site_timezone_history_id = h.Id, due_local_date = c.DueLocalDate, due_at = c.DueAt },
                reason, SiteId: h.SiteId), ct);
        }
    }
}
