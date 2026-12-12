using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R8 (FDA-55; spec Pack D R8 4.7): GET /api/v1/food/floor?siteId=: one read composition for the caller at one site, no inbox and no write:
/// (a) the open work orders assigned to the caller whose type is the Food sanitation type or whose asset carries a Food flag, (b) the open review
/// tasks of Food templates the caller claimed or that are queued to a role the caller holds at the site, (c) the calibration drafts the caller
/// recorded on an instrument of the site. Each item names its kind, title, due instant, state in words and the link of the existing screen that
/// completes it; overdue first, then by due. An unknown site, a site of another organization, a site the caller has no food.view at and a site
/// where Food is off answer the same unknown-site 404. Reads only (snapshot at the DB clock).
/// </summary>
public sealed class FoodFloorService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IPackSwitches switches, IClock clock)
{
    private const string Draft = "draft";
    private const string Open = "open";
    private const string Active = "active";

    public async Task<FoodFloorView> FloorAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !granted.HasForSite(Areas.Food, Actions.View, site)
            || !await switches.IsActiveAsync(FoodPack.Code, site, ct))
            throw new NotFoundException("Site");
        var now = clock.UtcNow;
        var me = actor.ActorId;
        var items = new List<FoodFloorItem>();
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return new FoodFloorView(site, items, now);

        // (c) the caller's calibration drafts on instruments of the site
        var drafts = await (from r in db.Set<CalibrationRecord>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on r.AssetId equals a.Id
                            join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                            where r.State == Draft && r.CreatedBy == me && c.AncestorId == site
                            select new { RecordId = r.Id, r.Number, AssetId = a.Id, a.Tag, r.CreatedAt }).ToListAsync(ct);
        items.AddRange(drafts.Select(d => new FoodFloorItem("calibration_draft", $"Calibration {d.Number} of {d.Tag}", d.RecordId, d.AssetId, d.Tag, null,
            "draft, waiting for approval", false, $"/inventory/calibration/{d.RecordId}")));

        // (b) open review tasks of Food templates the caller claimed or that are queued to a role the caller holds at the site
        var roles = await db.Set<RoleAssignment>().AsNoTracking().Where(r => r.UserId == me && r.EffectiveTo == null).Select(r => r.RoleId).ToListAsync(ct);
        var tasks = await (from k in db.Set<ReviewTask>().AsNoTracking()
                           join t in db.Set<ReviewTaskTemplate>().AsNoTracking() on k.TemplateId equals t.Id
                           where k.SiteId == site && k.State == Open && t.PackCode == FoodPack.Code
                                 && (k.ClaimedBy == me || (k.ClaimedBy == null && k.AssigneeRoleId != null && roles.Contains(k.AssigneeRoleId.Value)))
                           select new { k.Id, t.Name, k.ClockId, k.SubjectKind }).ToListAsync(ct);
        var clockIds = tasks.Where(t => t.ClockId != null).Select(t => t.ClockId!.Value).ToArray();
        var dues = clockIds.Length == 0 ? new Dictionary<Guid, DateTimeOffset?>()
            : (await db.Database.SqlQuery<ClockDue>($"""SELECT c.id AS "Id", c.due_at AS "DueAt" FROM app.work_order_clock c WHERE c.id = ANY({clockIds})""").ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.DueAt);
        items.AddRange(tasks.Select(t =>
        {
            var due = t.ClockId is { } cid ? dues.GetValueOrDefault(cid) : null;
            var late = due is { } d && d < now;
            return new FoodFloorItem("review_task", t.Name, t.Id, null, null, due, late ? "review overdue" : "review to do", late, $"/review-tasks/{t.Id}");
        }));

        // (a) the caller's open assigned work orders that are Food work (the sanitation type, or an asset carrying a Food flag)
        var orders = await (from s in db.Set<WorkOrderAssignment>().AsNoTracking()
                            join w in db.Set<WorkOrder>().AsNoTracking() on s.WorkOrderId equals w.Id
                            join v in db.Set<ConfigListValue>().AsNoTracking() on w.TypeId equals v.Id
                            where s.AssigneeUserId == me && s.State == Active && w.SiteId == site && FoodPack.OpenStates.Contains(w.Status)
                            select new { w.Id, w.Number, w.Title, w.DueDate, Type = v.Code }).Distinct().ToListAsync(ct);
        var flagged = (await FoodRows.FlaggedOrdersAsync(db, [site], [.. FoodPack.FoodFlags, FoodPack.ControlFlag], ct)).ToLookup(x => x.Order);
        foreach (var o in orders.Where(o => o.Type == FoodPack.SanitationType || flagged.Contains(o.Id)))
        {
            var asset = flagged[o.Id].FirstOrDefault();
            DateTimeOffset? due = o.DueDate is { } dd ? new DateTimeOffset(dd.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero) : null;
            var late = due is { } x && x < now;
            items.Add(new FoodFloorItem("work_order", $"{o.Number} {o.Title}", o.Id, asset.Asset == Guid.Empty ? null : asset.Asset, asset.Tag, due,
                late ? "work order overdue" : "work order to do", late, $"/work-orders/{o.Id}"));
        }

        return new FoodFloorView(site, [.. items.OrderByDescending(i => i.Overdue).ThenBy(i => i.DueAt ?? DateTimeOffset.MaxValue).ThenBy(i => i.Title, StringComparer.Ordinal)], now);
    }

    private sealed class ClockDue
    {
        public Guid Id { get; set; }

        public DateTimeOffset? DueAt { get; set; }
    }
}

/// <summary>
/// Run 15 R8 (FDA-54-AC2; spec Pack D R8 3.6 report 3, 3.6.1; F1611, F1612): pack_food_sanitation_vs_due: one row per sanitation work order (the
/// Food sanitation type) of the caller's sites: its due date, the date it was completed (site date) and how it counts: on_time, late (completed
/// after the due date), not_done (open past its due date), open, cancelled or consolidated. Cancelled and consolidated orders are listed in their
/// own state and never removed from the list; the report states the counting rule and never decides what a cancelled order means.
/// </summary>
public sealed class FoodSanitationVsDueRows(AppDbContext db, IActorContext actor, IClock clock) : IPackRowSource, IPackRowSourceTruncation
{
    private const string Cancelled = "cancelled";
    private const string Consolidated = "consolidated";

    public bool Truncated { get; private set; }

    public string Source => "pack_food_sanitation_vs_due";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("workOrder", "Work order", "text"), new("title", "Title", "text"), new("site", "Site", "text"), new("dueDate", "Due", "date"), new("completedOn", "Completed", "date"),
        new("counted", "Counted as", "text"), new("status", "Status", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.WorkOrders, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var rows = await (from w in db.Set<WorkOrder>().AsNoTracking()
                          join v in db.Set<ConfigListValue>().AsNoTracking() on w.TypeId equals v.Id
                          where v.Code == FoodPack.SanitationType && (siteList == null || siteList.Contains(w.SiteId))
                          orderby w.CreatedAt descending
                          select new { w.Id, w.Number, w.Title, w.SiteId, w.DueDate, w.FirstCompletedAt, w.Status }).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = rows.Count > FoodRows.Max;
        if (Truncated) rows = rows[..FoodRows.Max];
        var names = await FoodRows.NamesAsync(db, rows.Select(r => r.SiteId), ct);
        var zones = await db.Set<Site>().AsNoTracking().Where(s => rows.Select(r => r.SiteId).Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        return [.. rows.Select(r =>
        {
            var zone = zones.GetValueOrDefault(r.SiteId) ?? "UTC";
            var completed = r.FirstCompletedAt is { } at ? Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(at, zone) : (DateOnly?)null;
            var today = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
            var counted = r.Status switch
            {
                Cancelled => Cancelled,
                Consolidated => Consolidated,
                _ when completed is { } c => r.DueDate is { } due && c > due ? "late" : "on_time",
                _ when r.DueDate is { } due && due < today => "not_done",
                _ => "open",
            };
            return new JsonObject
            {
                ["workOrder"] = r.Number, ["title"] = r.Title, ["site"] = names.GetValueOrDefault(r.SiteId), ["dueDate"] = r.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["completedOn"] = completed?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["counted"] = counted, ["status"] = r.Status, ["workOrderId"] = r.Id.ToString("D"),
            };
        })];
    }
}

/// <summary>
/// Run 15 R8 (FDA-54-AC3; spec Pack D R8 3.6 report 4): pack_food_corrective_actions: one row per open corrective action or correction (a status
/// that is not closing) of the caller's sites: its age in days (DB clock), the age band (the band edges are the pack setting food.report_age_bands,
/// data), the type a person chose and the link to the record. Imported rows are never listed. Facts only.
/// </summary>
public sealed class FoodCorrectiveActionRows(AppDbContext db, IActorContext actor, IClock clock) : IPackRowSource, IPackRowSourceTruncation
{
    public const string BandsSetting = "food.report_age_bands";

    public bool Truncated { get; private set; }

    public string Source => "pack_food_corrective_actions";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("title", "Record", "text"), new("type", "Recorded as", "text"), new("site", "Site", "text"), new("status", "Status", "text"), new("ageDays", "Age in days", "number"),
        new("ageBand", "Age band", "text"), new("createdAt", "Opened", "date"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => FoodPack.ActionTypes.Contains(t.Code)).Select(t => new { t.Id, t.Code, t.Name, t.StatusList }).ToListAsync(ct);
        var closing = types.ToDictionary(t => t.Id, t => ClosingStatuses(t.StatusList));
        var ids = types.Select(t => t.Id).ToList();
        var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => ids.Contains(r.RecordTypeId) && (r.SourceRef == null || !r.SourceRef.StartsWith("batch:")))
            .Where(r => siteList == null || siteList.Contains(r.SiteId)).OrderBy(r => r.CreatedAt).Take(FoodRows.Max * 2).ToListAsync(ct);
        rows = [.. rows.Where(r => !closing[r.RecordTypeId].Contains(r.Status))];
        Truncated = rows.Count > FoodRows.Max;
        if (Truncated) rows = rows[..FoodRows.Max];
        var names = await FoodRows.NamesAsync(db, rows.Select(r => r.SiteId), ct);
        var now = clock.UtcNow;
        var result = new List<JsonObject>();
        foreach (var r in rows)
        {
            var bands = await BandsAsync(r.SiteId, now, ct);
            var age = (int)Math.Floor((now - r.CreatedAt).TotalDays);
            result.Add(new JsonObject
            {
                ["title"] = r.Title, ["type"] = types.First(t => t.Id == r.RecordTypeId).Name, ["site"] = names.GetValueOrDefault(r.SiteId), ["status"] = r.Status, ["ageDays"] = age,
                ["ageBand"] = Band(age, bands), ["createdAt"] = FoodRows.Iso(r.CreatedAt), ["recordId"] = r.Id.ToString("D"), ["link"] = $"/pack-records/{r.Id}",
            });
        }

        return result;
    }

    private async Task<IReadOnlyList<int>> BandsAsync(Guid site, DateTimeOffset now, CancellationToken ct) =>
        (await PackSettingReads.NowAsync(db, FoodPack.Code, site, BandsSetting, now, ct)).Value is JsonArray a
            ? [.. a.Select(x => x is JsonValue v && v.TryGetValue<int>(out var n) ? n : (int?)null).OfType<int>().Order()]
            : [];

    /// <summary>The band of an age: "0-7", "8-30", ... and "over N" past the last edge (edges from the setting; none: "not set").</summary>
    public static string Band(int age, IReadOnlyList<int> edges)
    {
        if (edges.Count == 0) return "not set";
        var low = 0;
        foreach (var edge in edges)
        {
            if (age <= edge) return $"{low}-{edge}";
            low = edge + 1;
        }

        return $"over {edges[^1]}";
    }

    internal static HashSet<string> ClosingStatuses(string? statusList) =>
        statusList is not null && JsonNode.Parse(statusList) is JsonArray a
            ? [.. a.OfType<JsonObject>().Where(s => s["closing"] is JsonValue v && v.TryGetValue<bool>(out var b) && b).Select(s => (string?)s["code"]).OfType<string>()]
            : [];
}

/// <summary>
/// Run 15 R8 (FDA-54; spec Pack D R8 3.6 report 5; PD27): pack_food_review_tasks: one row per open review task of a Food template at the caller's
/// sites: the subject, the due instant, the state computed from instants at read (due or late, never the stored status), the clock's name with
/// the counting labelled unverified, and the queue. Facts only.
/// </summary>
public sealed class FoodReviewTaskRows(AppDbContext db, IActorContext actor, IClock clock) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_food_review_tasks";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("task", "Review", "text"), new("subjectKind", "Subject", "text"), new("site", "Site", "text"), new("dueAt", "Due", "date"), new("state", "State", "text"),
        new("clock", "Clock", "text"), new("queue", "Queue", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Reviews, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var rows = await (from k in db.Set<ReviewTask>().AsNoTracking()
                          join t in db.Set<ReviewTaskTemplate>().AsNoTracking() on k.TemplateId equals t.Id
                          where k.State == "open" && t.PackCode == FoodPack.Code && (siteList == null || siteList.Contains(k.SiteId))
                          orderby k.CreatedAt
                          select new { k.Id, t.Name, k.SubjectKind, k.SubjectId, k.SiteId, k.ClockId, k.ClaimedBy, t.ClockTemplateCode }).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = rows.Count > FoodRows.Max;
        if (Truncated) rows = rows[..FoodRows.Max];
        var clockIds = rows.Where(r => r.ClockId != null).Select(r => r.ClockId!.Value).ToArray();
        var dues = clockIds.Length == 0 ? new Dictionary<Guid, ClockRow>() : (await db.Database.SqlQuery<ClockRow>($"""
            SELECT c.id AS "Id", c.due_at AS "DueAt", t.name AS "Name" FROM app.work_order_clock c LEFT JOIN app.clock_template t ON t.org_id = c.org_id AND t.id = c.clock_template_id
            WHERE c.id = ANY({clockIds})
            """).ToListAsync(ct)).ToDictionary(c => c.Id);
        var names = await FoodRows.NamesAsync(db, rows.Select(r => r.SiteId), ct);
        var people = await FoodRows.PeopleAsync(db, rows.Where(r => r.ClaimedBy != null).Select(r => r.ClaimedBy!.Value), ct);
        var now = clock.UtcNow;
        return [.. rows.Select(r =>
        {
            var c = r.ClockId is { } id ? dues.GetValueOrDefault(id) : null;
            return new JsonObject
            {
                ["task"] = r.Name, ["subjectKind"] = r.SubjectKind, ["subjectId"] = r.SubjectId?.ToString("D"), ["site"] = names.GetValueOrDefault(r.SiteId),
                ["dueAt"] = c?.DueAt is { } d ? FoodRows.Iso(d) : null, ["state"] = c?.DueAt is { } due ? (due < now ? "late" : "due") : "no due time",
                ["clock"] = (c?.Name ?? r.ClockTemplateCode) + " (counting unverified)", ["queue"] = r.ClaimedBy is { } p ? "claimed by " + people.GetValueOrDefault(p) : "role queue",
                ["taskId"] = r.Id.ToString("D"),
            };
        })];
    }

    private sealed class ClockRow
    {
        public Guid Id { get; set; }

        public DateTimeOffset? DueAt { get; set; }

        public string? Name { get; set; }
    }
}
