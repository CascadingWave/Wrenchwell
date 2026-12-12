using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>Due dates that may have no calendar due (a meter or event PM): <see cref="Effective"/> is the earlier of the next due and the latest allowed.</summary>
internal sealed record DueDates(DateOnly? Next, DateOnly? Latest, DateOnly? Effective);

/// <summary>The due-date rules of a PM with the ids of its active calendar triggers in the same order (FiredBy indexes map to these ids).</summary>
internal sealed record PmRuleSet(PmDueRule Rule, IReadOnlyList<Guid> TriggerIds);

/// <summary>
/// The PM model helpers shared by the schedule service (R2) and the generator, completion listener and reminders (R3): target membership,
/// the due rule of a schedule, sites and zones, instance creation. One copy, so the sweep and the screens compute the same instances.
/// </summary>
internal static class PmShared
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<PmRuleSet> RuleOfAsync(AppDbContext db, PmSchedule p, CancellationToken ct)
    {
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.Active && t.Kind == PmTriggerKinds.Calendar)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        var cal = triggers.Select(t => JsonSerializer.Deserialize<CalendarTrigger>(t.Params, Json)!).ToList();
        var hard = p.HardMaxValue is { } v && p.HardMaxUnit is { } u ? new HardMaximum(v, u) : null;
        return new PmRuleSet(new PmDueRule(cal, hard, p.SeasonMonths?.Select(m => (int)m).ToList()), triggers.Select(t => t.Id).ToList());
    }

    /// <summary>The live target assets of a PM and their sites (class: the class and its subclasses at the site; location: that location and below).</summary>
    internal static async Task<List<(Guid AssetId, Guid SiteId)>> TargetAssetsAsync(AppDbContext db, Guid pmId, CancellationToken ct)
    {
        var all = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null).ToListAsync(ct);
        var targets = all.Where(t => t.TargetType != PmStopValues.TargetType).ToList();
        var result = new Dictionary<Guid, Guid>();
        var live = db.Set<Asset>().AsNoTracking().Where(a => a.Status != "retired" && a.Status != "disposed");
        // R5 (K82): a route runs as ONE instance anchored on its first live asset stop (one order per cycle carries every stop as a line)
        foreach (var stop in all.Where(t => t.TargetType == PmStopValues.TargetType && t.AssetId != null).OrderBy(t => t.Sequence))
        {
            var a = await live.Where(x => x.Id == stop.AssetId).Select(x => new { x.Id, x.LocationId }).SingleOrDefaultAsync(ct);
            if (a is null || await SiteOfLocationAsync(db, a.LocationId, ct) is not { } stopSite) continue;
            result[a.Id] = stopSite;
            break;
        }

        foreach (var t in targets)
        {
            IQueryable<Asset> q = t.TargetType switch
            {
                PmTargetTypes.Asset => live.Where(a => a.Id == t.AssetId),
                PmTargetTypes.AssetClass => live.Where(a => ClassTree(db, t.AssetClassId!.Value).Contains(a.AssetClassId)),
                // Run 13 R3 (FLT-20, M218): the live assets carrying the flag now (an uncleared flag of the definition with that code)
                PmTargetTypes.PackFlag => from a in live
                                          join f in db.Set<AssetPackFlag>().AsNoTracking() on a.Id equals f.AssetId
                                          join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                                          where f.ClearedAt == null && d.Code == t.PackFlagCode
                                          select a,
                _ => from a in live join c in db.Set<LocationClosure>() on a.LocationId equals c.DescendantId where c.AncestorId == t.LocationId select a,
            };
            foreach (var a in await q.Select(a => new { a.Id, a.LocationId }).Distinct().ToListAsync(ct))
            {
                if (result.ContainsKey(a.Id)) continue;
                var site = await SiteOfLocationAsync(db, a.LocationId, ct);
                if (site is { } s && (t.TargetType is not (PmTargetTypes.AssetClass or PmTargetTypes.PackFlag) || s == t.SiteId)) result[a.Id] = s;
            }
        }

        return result.Select(r => (r.Key, r.Value)).ToList();
    }

    /// <summary>The class and every subclass (asset_class.parent_class_id).</summary>
    internal static IQueryable<Guid> ClassTree(AppDbContext db, Guid classId)
    {
        var all = db.Set<AssetClass>().AsNoTracking().Select(c => new { c.Id, c.ParentClassId }).ToList();
        var set = new HashSet<Guid> { classId };
        bool grew;
        do
        {
            grew = false;
            foreach (var c in all.Where(c => c.ParentClassId is { } parent && set.Contains(parent) && !set.Contains(c.Id))) grew |= set.Add(c.Id);
        }
        while (grew);
        return set.AsQueryable();
    }

    internal static async Task<Guid?> SiteOfLocationAsync(AppDbContext db, Guid locationId, CancellationToken ct) =>
        await (from c in db.Set<LocationClosure>().AsNoTracking()
               join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
               where c.DescendantId == locationId && n.IsRoot
               select (Guid?)n.Id).FirstOrDefaultAsync(ct);

    internal static async Task<string> ZoneAsync(AppDbContext db, Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);

    /// <summary>IN1: one instance per live target asset that has none yet; returns how many were created (each audited pminstance.created).</summary>
    internal static async Task<int> SyncInstancesAsync(AppDbContext db, IClock clock, IAuditWriter audit, PmSchedule p, CancellationToken ct)
    {
        var assets = await TargetAssetsAsync(db, p.Id, ct);
        var existing = await db.Set<PmInstance>().AsNoTracking().Where(i => i.PmScheduleId == p.Id).Select(i => i.AssetId).ToListAsync(ct);
        var rule = (await RuleOfAsync(db, p, ct)).Rule;
        // Run 13 R3 (FLT-20 AC4): the assets matched by a pack_flag target get their instance audited flag_target_applied (once: at creation)
        var flagged = await FlagMatchedAsync(db, p.Id, ct);
        // Run 14 R5 (G10, spec 4; REF-50-AC3): a pack PM definition may name activation_date_source {attribute}: an instance of a class-target PM
        // activates on that attribute's date of the asset (the install date) when it holds one, else today as before (old callers unchanged)
        var activationAttribute = await ActivationAttributeAsync(db, p, ct);
        var created = 0;
        foreach (var (assetId, siteId) in assets.Where(a => !existing.Contains(a.AssetId)))
        {
            var zone = await ZoneAsync(db, siteId, ct);
            var today = SiteDateMath.Today(clock, zone);
            var start = p.ActiveFrom is { } from && from > today ? from : today;
            if (activationAttribute is not null && await AttributeDateAsync(db, assetId, activationAttribute, today, ct) is { } attributeDate) start = attributeDate;
            var due = Dates(rule, new PmAnchorState(start, null, null));
            var i = new PmInstance
            {
                Id = Ids.New(), PmScheduleId = p.Id, AssetId = assetId, SiteId = siteId, SiteTzId = zone, State = PmInstanceStates.Waiting, ActivatedLocalDate = start,
                NextDueLocalDate = due.Next, HardMaxDueLocalDate = due.Latest, EffectiveDueLocalDate = due.Effective,
            };
            db.Add(i);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceCreated, SchedulingEntityTypes.PmInstance, i.Id, null,
                new { pm_schedule_id = p.Id, asset_id = assetId, site_id = siteId, site_tz_id = zone, next_due = due.Next, latest_allowed = due.Latest, effective_due = due.Effective },
                SiteId: siteId), ct);
            if (flagged.TryGetValue(assetId, out var flagCode))
            {
                await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.FlagTargetApplied, SchedulingEntityTypes.PmInstance, i.Id, null,
                    new { pm_schedule_id = p.Id, asset_id = assetId, site_id = siteId, pack_flag_code = flagCode, activated = start, latest_allowed = due.Latest }, SiteId: siteId), ct);
            }

            created++;
        }

        // R4 (K57): every meter trigger of the PM gets its meter state per instance (baseline = the meter's current reading at activation)
        await PmMeters.EnsureStatesAsync(db, p, ct);
        return created;
    }

    /// <summary>Run 14 R5 (G10): the attribute code of the PM's pack definition activation_date_source (matched by the definition name), or null.</summary>
    internal static async Task<string?> ActivationAttributeAsync(AppDbContext db, PmSchedule p, CancellationToken ct)
    {
        var item = await PackItems.ByNameAsync(db, "pm_definitions", p.Name, ct);
        return item?["activation_date_source"] is System.Text.Json.Nodes.JsonObject src && (string?)src["attribute"] is { Length: > 0 } code ? code : null;
    }

    /// <summary>Run 14 R5 (G10): the date value of an asset attribute in force on <paramref name="asOf"/> (the head of its correction chain), or null.</summary>
    internal static async Task<DateOnly?> AttributeDateAsync(AppDbContext db, Guid assetId, string code, DateOnly asOf, CancellationToken ct)
    {
        var rows = await db.Set<AttributeValueHistory>().AsNoTracking().Where(h => h.SubjectKind == "asset" && h.SubjectId == assetId && h.AttributeCode == code).ToListAsync(ct);
        var head = rows.Where(r => r.EditKind == "changed" && r.EffectiveFrom <= asOf).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        for (var guard = 0; head is not null && guard < rows.Count; guard++)
        {
            var next = rows.FirstOrDefault(r => r.SupersedesId == head.Id);
            if (next is null) break;
            head = next;
        }

        if (head?.Value is not { Length: > 0 } json) return null;
        string? text;
        try
        {
            text = JsonSerializer.Deserialize<string>(json);
        }
        catch (JsonException)
        {
            text = json;
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>Run 13 R3 (FLT-20): the assets a live pack_flag target of the PM matches, with the flag code.</summary>
    private static async Task<Dictionary<Guid, string>> FlagMatchedAsync(AppDbContext db, Guid pmId, CancellationToken ct)
    {
        var codes = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null && t.TargetType == PmTargetTypes.PackFlag && t.PackFlagCode != null)
            .Select(t => t.PackFlagCode!).Distinct().ToListAsync(ct);
        if (codes.Count == 0) return [];
        var rows = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                          join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                          where f.ClearedAt == null && codes.Contains(d.Code)
                          select new { f.AssetId, d.Code }).ToListAsync(ct);
        return rows.GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.First().Code);
    }

    /// <summary>
    /// The due dates of a rule (R4): with calendar triggers the calendar's next due; a PM with meter or event triggers only has no calendar
    /// due, and its latest allowed date (the hard maximum, PMS-03 AC2 / spec 5.2 "in parallel") is its effective due.
    /// </summary>
    internal static DueDates Dates(PmDueRule rule, PmAnchorState state)
    {
        if (rule.Triggers is { Count: > 0 })
        {
            var d = PmCalendar.Next(rule, state);
            return new DueDates(d.TargetDue, d.LatestAllowed, d.EffectiveDue);
        }

        var latest = PmCalendar.LatestAllowed(rule.HardMax, state);
        return new DueDates(null, latest, latest);
    }

    /// <summary>The asset set of target inputs (K52 subset check): the same membership rules as <see cref="TargetAssetsAsync"/>.</summary>
    internal static async Task<HashSet<Guid>> AssetsOfAsync(AppDbContext db, IEnumerable<(string Type, Guid? AssetId, Guid? ClassId, Guid? LocationId, Guid SiteId)> targets,
        CancellationToken ct)
    {
        var result = new HashSet<Guid>();
        var live = db.Set<Asset>().AsNoTracking().Where(a => a.Status != "retired" && a.Status != "disposed");
        foreach (var t in targets)
        {
            IQueryable<Asset> q = t.Type switch
            {
                PmTargetTypes.Asset => live.Where(a => a.Id == t.AssetId),
                PmTargetTypes.AssetClass => live.Where(a => ClassTree(db, t.ClassId!.Value).Contains(a.AssetClassId)),
                _ => from a in live join c in db.Set<LocationClosure>() on a.LocationId equals c.DescendantId where c.AncestorId == t.LocationId select a,
            };
            foreach (var a in await q.Select(a => new { a.Id, a.LocationId }).ToListAsync(ct))
            {
                if (result.Contains(a.Id)) continue;
                if (t.Type == PmTargetTypes.AssetClass && await SiteOfLocationAsync(db, a.LocationId, ct) != t.SiteId) continue;
                result.Add(a.Id);
            }
        }

        return result;
    }

    /// <summary>The cycle key of a calendar due (the site-local due date as text, spec 4.2).</summary>
    internal static string Key(DateOnly due) => due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The due a cycle was keyed on (before an exclusion moved it): the anchor the next cycle counts from.</summary>
    internal static DateOnly AnchorOf(PmCycle c) => c.OriginalDueLocalDate ?? c.DueLocalDate;

    internal static readonly string[] SealedOrderStatuses = ["closed", "cancelled", "declined"];
}
