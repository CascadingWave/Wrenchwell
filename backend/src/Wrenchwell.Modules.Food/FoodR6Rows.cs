using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R6 (FDA-14-AC1; spec Pack D R6 4.1; F1612): pack_food_release_skips: every skipped step of a clean-and-release prompt list (a checklist
/// copy whose pack template item says release_gate true) on an order of the caller's sites, with the order, the assets, the step, the reason, who
/// skipped it and when, whether the skip notice went out (and how many rows), and the second-person state of the order's closeout. The R5
/// lubricant list is not a release list, so its skips are not listed. Facts only: nothing here says a release was adequate.
/// </summary>
public sealed class FoodReleaseSkipRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    private const string Skipped = "skipped";

    public bool Truncated { get; private set; }

    public string Source => "pack_food_release_skips";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("workOrder", "Work order", "text"), new("assets", "Assets", "text"), new("site", "Site", "text"), new("step", "Step", "text"), new("reason", "Reason", "text"),
        new("skippedBy", "Skipped by", "text"), new("when", "When", "date"), new("noticeSent", "Notice sent", "bool"), new("noticeCount", "Notices", "number"),
        new("verificationState", "Second person", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.WorkOrders, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var steps = await (from s in db.Set<WorkOrderStep>().AsNoTracking()
                           join w in db.Set<WorkOrder>().AsNoTracking() on s.WorkOrderId equals w.Id
                           where s.Result == Skipped && (siteList == null || siteList.Contains(w.SiteId))
                           orderby s.UpdatedAt descending
                           select new { s.Id, s.SourceTemplateId, s.Label, s.SkipReason, s.CompletedBy, s.UpdatedBy, s.RecordedAt, s.UpdatedAt, Order = w.Id, w.Number, w.SiteId })
            .Take(FoodRows.Max * 4).ToListAsync(ct);
        var gated = await ReleaseGateTemplates.OfAsync(db, steps.Select(s => s.SourceTemplateId), ct);
        steps = [.. steps.Where(s => gated.Contains(s.SourceTemplateId))];
        Truncated = steps.Count > FoodRows.Max;
        if (Truncated) steps = steps[..FoodRows.Max];
        if (steps.Count == 0) return [];

        var stepIds = steps.Select(s => s.Id).ToArray();
        var notices = (await db.Database.SqlQuery<Guid>($"""
            SELECT entity_id AS "Value" FROM audit.audit_event WHERE action = {WorkR15Events.SkipNoticed} AND entity_id = ANY({stepIds})
            """).ToListAsync(ct)).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var orderIds = steps.Select(s => s.Order).Distinct().ToList();
        var tags = (await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.RemovedAt == null && orderIds.Contains(l.WorkOrderId)
                           select new { l.WorkOrderId, a.Tag }).ToListAsync(ct)).ToLookup(x => x.WorkOrderId, x => x.Tag);
        var rounds = (await db.Set<WorkOrderCloseout>().AsNoTracking().Where(c => orderIds.Contains(c.WorkOrderId)).ToListAsync(ct))
            .GroupBy(c => c.WorkOrderId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.RoundNo).First());
        var people = await FoodRows.PeopleAsync(db, steps.Select(s => s.CompletedBy ?? s.UpdatedBy).Concat(rounds.Values.Where(r => r.VerifierUserId != null).Select(r => r.VerifierUserId!.Value)), ct);
        var names = await FoodRows.NamesAsync(db, steps.Select(s => s.SiteId), ct);
        return [.. steps.Select(s =>
        {
            var count = notices.GetValueOrDefault(s.Id);
            return new JsonObject
            {
                ["workOrder"] = s.Number, ["assets"] = string.Join(", ", tags[s.Order].Order(StringComparer.Ordinal)), ["site"] = names.GetValueOrDefault(s.SiteId), ["step"] = s.Label,
                ["reason"] = s.SkipReason, ["skippedBy"] = people.GetValueOrDefault(s.CompletedBy ?? s.UpdatedBy), ["when"] = FoodRows.Iso(s.RecordedAt ?? s.UpdatedAt),
                ["noticeSent"] = count > 0, ["noticeCount"] = count, ["verificationState"] = Verification(rounds.GetValueOrDefault(s.Order), people),
                ["workOrderId"] = s.Order.ToString("D"), ["stepId"] = s.Id.ToString("D"),
            };
        })];
    }

    /// <summary>not_required (no second person asked, or not completed yet), pending (awaiting the verifier), or "verified by &lt;person&gt;".</summary>
    private static string Verification(WorkOrderCloseout? round, IReadOnlyDictionary<Guid, string> people) => round switch
    {
        null => "not_required",
        { State: CloseoutValues.StateAwaitingVerification } => "pending",
        { VerifierUserId: { } v } => "verified by " + people.GetValueOrDefault(v, "a second person"),
        _ => "not_required",
    };
}

/// <summary>
/// Run 15 R6 (FDA-21-AC1; spec Pack D R6 4.5; F1612): pack_food_facility_repairs: every work order of the caller's sites whose food-safety relevance
/// field (the pack's custom field, found by its pack item code) is filled, with the area from its location, the date, the value and the status.
/// </summary>
public sealed class FoodFacilityRepairRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_food_facility_repairs";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("workOrder", "Work order", "text"), new("title", "Title", "text"), new("site", "Site", "text"), new("area", "Area", "text"), new("date", "Date", "date"),
        new("relevance", "Food-safety relevance", "text"), new("status", "Status", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.WorkOrders, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var fields = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => d.PackItemCode == FoodPack.RelevanceField).Select(d => d.Id).ToListAsync(ct);
        if (fields.Count == 0) return [];
        var siteList = sites?.ToList();
        var rows = await (from v in db.Set<CustomFieldValue>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on v.RecordId equals w.Id
                          where fields.Contains(v.DefinitionId) && v.ValueText != null && v.ValueText != "" && (siteList == null || siteList.Contains(w.SiteId))
                          orderby w.CreatedAt descending
                          select new { w.Id, w.Number, w.Title, w.SiteId, w.LocationId, w.CreatedAt, w.Status, v.ValueText }).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = rows.Count > FoodRows.Max;
        if (Truncated) rows = rows[..FoodRows.Max];
        var names = await FoodRows.NamesAsync(db, rows.Select(r => r.SiteId).Concat(rows.Select(r => r.LocationId)), ct);
        return [.. rows.Select(r => new JsonObject
        {
            ["workOrder"] = r.Number, ["title"] = r.Title, ["site"] = names.GetValueOrDefault(r.SiteId), ["area"] = names.GetValueOrDefault(r.LocationId),
            ["date"] = FoodRows.Iso(r.CreatedAt), ["relevance"] = r.ValueText, ["status"] = r.Status, ["workOrderId"] = r.Id.ToString("D"),
        })];
    }
}

/// <summary>
/// Run 15 R6 (FDA-24-AC2; spec Pack D R6 4.6, 4.7 item 5; RC6; F1612): pack_food_instruments_no_schedule: the measuring instruments of the caller's
/// sites with no active PM that completes from a calibration record and no approved calibration record; and every instrument whose latest
/// approved calibration's next due differs from its calibration PM's due (the two clocks shown side by side, never reconciled here).
/// </summary>
public sealed class FoodInstrumentNoScheduleRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    private const string ActivePm = "active";
    private const string Approved = "approved";
    private const string TargetAsset = "asset";
    private const string Retired = "retired";
    private const string Disposed = "disposed";

    public bool Truncated { get; private set; }

    public string Source => "pack_food_instruments_no_schedule";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("assetNumber", "Instrument", "text"), new("name", "Name", "text"), new("site", "Site", "text"), new("kind", "Finding", "text"), new("recordNextDue", "Record next due", "date"),
        new("scheduleDue", "Schedule due", "date"), new("nextDueDiffers", "Next due differs from schedule", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Inventory, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var instruments = await (from a in db.Set<Asset>().AsNoTracking()
                                 join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                                 join s in db.Set<Site>().AsNoTracking() on c.AncestorId equals s.Id
                                 where a.MeasuringInstrument && a.Status != Retired && a.Status != Disposed && (siteList == null || siteList.Contains(s.Id))
                                 orderby a.Tag
                                 select new { a.Id, a.Tag, a.Name, SiteId = s.Id }).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = instruments.Count > FoodRows.Max;
        if (Truncated) instruments = instruments[..FoodRows.Max];
        if (instruments.Count == 0) return [];
        var ids = instruments.Select(i => i.Id).ToList();
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == ActivePm && p.CompletesCalibrationKind != null).Select(p => p.Id).ToListAsync(ct);
        var targeted = await db.Set<PmTarget>().AsNoTracking().Where(t => pms.Contains(t.PmScheduleId) && t.RemovedAt == null && t.TargetType == TargetAsset && t.AssetId != null && ids.Contains(t.AssetId.Value))
            .Select(t => t.AssetId!.Value).ToListAsync(ct);
        var dues = (await db.Set<PmInstance>().AsNoTracking().Where(i => pms.Contains(i.PmScheduleId) && ids.Contains(i.AssetId))
            .Select(i => new { i.AssetId, Due = i.EffectiveDueLocalDate ?? i.NextDueLocalDate }).ToListAsync(ct)).GroupBy(i => i.AssetId).ToDictionary(g => g.Key, g => g.Min(x => x.Due));
        var scheduled = targeted.Concat(dues.Keys).ToHashSet();
        var records = (await db.Set<CalibrationRecord>().AsNoTracking().Where(r => ids.Contains(r.AssetId) && r.State == Approved)
            .Select(r => new { r.AssetId, r.RecordKind, r.PerformedOn, r.ApprovedAt, r.NextDue }).ToListAsync(ct))
            .GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.RecordKind == Run15R6Values.KindCalibration).ThenByDescending(r => r.PerformedOn)
                .ThenByDescending(r => r.ApprovedAt).First());
        var names = await FoodRows.NamesAsync(db, instruments.Select(i => i.SiteId), ct);
        var rows = new List<JsonObject>();
        foreach (var i in instruments)
        {
            var hasSchedule = scheduled.Contains(i.Id);
            var latest = records.GetValueOrDefault(i.Id);
            var due = dues.GetValueOrDefault(i.Id);
            var differs = latest?.NextDue is { } nd && due is { } pd && nd != pd;
            if (hasSchedule && !differs) continue;
            if (!hasSchedule && latest is not null) continue; // a recorded calibration with no schedule is not "no schedule and no record"
            rows.Add(new JsonObject
            {
                ["assetNumber"] = i.Tag, ["name"] = i.Name, ["site"] = names.GetValueOrDefault(i.SiteId), ["kind"] = hasSchedule ? "next_due_differs" : "no_schedule",
                ["recordNextDue"] = latest?.NextDue?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["scheduleDue"] = due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["nextDueDiffers"] = differs, ["assetId"] = i.Id.ToString("D"),
            });
        }

        return rows;
    }
}
