using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R3 (HR19, HCF-32): the door exceptions source (pack_door_exceptions): one row per door of the pack's door class at the caller's
/// sites with every exception kind it carries: prohibited_hardware (a value check finding, derived now, F1517), no_check_in_interval (no
/// door round recorded within the licensee's hcf.door.check_interval_days, or none at all), failed_check_open_order (a failed door round
/// item whose follow-up order is still open). Without the interval setting no interval kind is derived and one interval_not_set row says so
/// (no row hidden). Facts only: the report never judges compliance. The site set is part of the query before the bound (FX1-1).
/// </summary>
public sealed class DoorExceptionRows(AppDbContext db, HealthcarePackIdentity pack, RuleLookup rules, IClock clock, HealthcareTypeScope scope) : IPackRowSource, IPackRowSourceTruncation
{
    public const string DoorClass = "hcf_door";
    public const string DoorRound = "hcf.door_round";
    public const string IntervalKey = "hcf.door.check_interval_days";
    public const string KindProhibited = "prohibited_hardware";
    public const string KindNoCheck = "no_check_in_interval";
    public const string KindFailedOpen = "failed_check_open_order";
    public const string KindIntervalNotSet = "interval_not_set";
    private static readonly string[] ClosedStatuses = ["closed", "cancelled"];
    private const string HcfNotice = "(see applicability notice)";

    public bool Truncated { get; private set; }

    public string Source => "pack_door_exceptions";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("notice", "Read with the applicability notice", "text"), // HCF-32-AC4: the export header line carries the notice
        new("assetId", "Asset id", "text"), new("assetNumber", "Door", "text"), new("name", "Name", "text"), new("site", "Site", "text"),
        new("exceptionKinds", "Exceptions", "text"), new("lastCheckOn", "Last door round", "date"), new("intervalDays", "Your interval (days)", "number"),
        new("openFollowupWorkOrderId", "Open follow-up", "text"), new("exception", "Exception", "number"),
    ];

    public (string Area, string Action) Permission => (Areas.Assets, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await scope.IsExternalAsync(ct) || await scope.HidesAsync(DoorRound, ct)) return []; // Gate 4 fix (CSE-1): external account, or door rounds hidden
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == pack.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return [];
        var siteList = sites?.ToList();
        var doors = await (from a in db.Set<Asset>().AsNoTracking()
                           join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                           join lc in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals lc.DescendantId
                           join s in db.Set<Site>().AsNoTracking() on lc.AncestorId equals s.Id
                           where c.PackId == packId && c.PackItemCode == DoorClass && a.Status != "retired" && a.Status != "disposed"
                                 && (siteList == null || siteList.Contains(s.Id))
                           orderby a.Tag
                           select new { a.Id, a.Tag, a.Name, c.PackConfig, SiteId = s.Id, s.TimeZone }).Take(HealthcareReads.MaxRecords + 1).ToListAsync(ct);
        Truncated = doors.Count > HealthcareReads.MaxRecords;
        if (Truncated) doors = doors[..HealthcareReads.MaxRecords];
        if (doors.Count == 0) return [];
        var ids = doors.Select(d => d.Id).ToList();
        var now = clock.UtcNow;

        // the door round steps recorded on an order of each door (the last one, and the failed ones with their follow-up orders)
        var steps = await (from st in db.Set<WorkOrderStep>().AsNoTracking()
                           join t in db.Set<ChecklistTemplate>().AsNoTracking() on st.SourceTemplateId equals t.Id
                           join wa in db.Set<WorkOrderAsset>().AsNoTracking() on st.WorkOrderId equals wa.WorkOrderId
                           where t.PackItemCode == DoorRound && ids.Contains(wa.AssetId) && st.Result != "pending" && st.OccurredAt != null
                           select new { wa.AssetId, st.Id, st.Result, st.OccurredAt }).ToListAsync(ct);
        var failedIds = steps.Where(s => s.Result == "failed").Select(s => s.Id).ToList();
        var followUps = failedIds.Count == 0 ? [] : await (from o in db.Set<WorkOrderOriginStep>().AsNoTracking()
                                                            join w in db.Set<WorkOrder>().AsNoTracking() on o.WorkOrderId equals w.Id
                                                            where failedIds.Contains(o.ParentStepId) && !ClosedStatuses.Contains(w.Status)
                                                            select new { o.ParentStepId, w.Id, w.CreatedAt }).ToListAsync(ct);
        var direct = failedIds.Count == 0 ? [] : await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.ParentStepId != null && failedIds.Contains(w.ParentStepId.Value) && !ClosedStatuses.Contains(w.Status))
            .Select(w => new { ParentStepId = w.ParentStepId!.Value, w.Id, w.CreatedAt }).ToListAsync(ct);
        var openFollowUp = followUps.Concat(direct).GroupBy(f => f.ParentStepId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreatedAt).First().Id);

        var flags = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                           join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                           where ids.Contains(f.AssetId) && f.ClearedAt == null
                           select new { f.AssetId, d.Code }).ToListAsync(ct);
        var history = await db.Set<AttributeValueHistory>().AsNoTracking().Where(h => h.SubjectKind == "asset" && ids.Contains(h.SubjectId)).ToListAsync(ct);
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => doors.Select(d => d.SiteId).Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);

        var rows = new List<JsonObject>();
        var notSetSites = new HashSet<Guid>();
        var setCache = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        var intervals = new Dictionary<(Guid Site, DateOnly Day), int?>();
        foreach (var d in doors)
        {
            var today = SiteDateMath.ToSiteLocalDate(now, d.TimeZone);
            var kinds = new List<string>();
            // (a) the value check findings of the door, derived now (the rule set in force at the site today)
            var attrs = history.Where(h => h.SubjectId == d.Id).GroupBy(h => h.AttributeCode)
                .Select(g => (g.Key, Head: g.Where(h => h.EffectiveFrom <= today).OrderByDescending(h => h.EffectiveFrom).ThenByDescending(h => h.RecordedAt).FirstOrDefault()))
                .Where(x => x.Head is not null).ToDictionary(x => x.Key, x => Text(x.Head!.Value), StringComparer.Ordinal);
            var sets = await SetsAsync(d.PackConfig, today, setCache, ct);
            if (ClassPackConfigRules.EvaluateValueChecks(d.PackConfig, attrs, [.. flags.Where(f => f.AssetId == d.Id).Select(f => f.Code)], sets).Count > 0) kinds.Add(KindProhibited);

            // (b) the licensee's interval (no default; unset = no interval kind, one interval_not_set row for the site)
            // review nit (FX3-7): the interval is resolved once per site and day, not once per door
            if (!intervals.TryGetValue((d.SiteId, today), out var interval))
                intervals[(d.SiteId, today)] = interval = (await PackSettingReads.ResolveAsync(db, pack.PackCode, d.SiteId, IntervalKey, today, ct)).Int;
            var mine = steps.Where(s => s.AssetId == d.Id).ToList();
            var last = mine.Count == 0 ? (DateOnly?)null : SiteDateMath.ToSiteLocalDate(mine.Max(s => s.OccurredAt!.Value), d.TimeZone);
            if (interval is not { } days) notSetSites.Add(d.SiteId);
            else if (last is null || last.Value.AddDays(days) < today) kinds.Add(KindNoCheck);

            // (c) a failed door round item whose follow-up order is still open
            var open = mine.Where(s => s.Result == "failed" && openFollowUp.ContainsKey(s.Id)).Select(s => openFollowUp[s.Id]).FirstOrDefault();
            if (open != Guid.Empty) kinds.Add(KindFailedOpen);
            if (kinds.Count == 0) continue;
            rows.Add(new JsonObject
            {
                ["notice"] = HcfNotice, ["assetId"] = d.Id.ToString("D"), ["assetNumber"] = d.Tag, ["name"] = d.Name, ["site"] = siteNames.GetValueOrDefault(d.SiteId),
                ["exceptionKinds"] = new JsonArray([.. kinds.Select(k => (JsonNode)JsonValue.Create(k)!)]),
                ["lastCheckOn"] = last?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["intervalDays"] = interval,
                ["openFollowupWorkOrderId"] = open == Guid.Empty ? null : open.ToString("D"), ["exception"] = 1,
            });
        }

        foreach (var site in notSetSites)
        {
            rows.Add(new JsonObject
            {
                ["notice"] = HcfNotice, ["assetId"] = null, ["assetNumber"] = null, ["name"] = "Your door check interval is not set: no interval exception is derived.",
                ["site"] = siteNames.GetValueOrDefault(site), ["exceptionKinds"] = new JsonArray(JsonValue.Create(KindIntervalNotSet)), ["lastCheckOn"] = null,
                ["intervalDays"] = null, ["openFollowupWorkOrderId"] = null, ["exception"] = 0,
            });
        }

        return rows;
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyCollection<string>>> SetsAsync(string? packConfig, DateOnly today, Dictionary<string, IReadOnlyCollection<string>> cache,
        CancellationToken ct)
    {
        var result = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(packConfig) || !packConfig.Contains("rule_set", StringComparison.Ordinal)) return result;
        JsonArray? checks;
        try
        {
            checks = JsonNode.Parse(packConfig)?["value_checks"] as JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return result;
        }

        foreach (var name in (checks ?? []).OfType<JsonObject>().Select(c => (string?)c["rule_set"]).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            var key = name + "@" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!cache.TryGetValue(key, out var values))
            {
                values = [];
                if (await rules.TryGetAsync(name, "values", today, ct) is { Json: { } json })
                {
                    try
                    {
                        if (JsonNode.Parse(json) is JsonArray a) values = [.. a.Select(v => v is JsonValue jv && jv.TryGetValue<string>(out var t) ? t : null).OfType<string>()];
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        values = [];
                    }
                }

                cache[key] = values;
            }

            result[name] = values;
        }

        return result;
    }

    private static string? Text(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonValue v && v.TryGetValue<string>(out var s) ? s : json;
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }
}
