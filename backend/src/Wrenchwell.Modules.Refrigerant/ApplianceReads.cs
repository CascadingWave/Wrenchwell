using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-03, REF-04, REF-05, REF-07; spec R1 4.6, 4.7): the reads of a refrigerant appliance: the values in force on a date (each set or
/// unknown: a blank value is unknown, never zero), the advisory (a read, never a decision) and the completeness and late rule. Every number
/// (thresholds, dates) comes from the rule sets of the pack content as of the date asked (rules.rule_value, the version in force on that date).
/// </summary>
public sealed class ApplianceReads(AppDbContext db, RefrigerantAccess access, IAttributeHistoryReader attributes, IClock clock)
{
    public const string EntityName = "Appliance";

    // attribute codes of the pack's appliance class (content data; spec R1 2.4)
    public const string AttrRuleSet = "ref_rule_set";
    public const string AttrCategory = "ref_category";
    public const string AttrType = "ref_refrigerant_type";
    public const string AttrSubstanceClass = "ref_substance_class";
    public const string AttrGwp = "ref_gwp";
    public const string AttrGwpSource = "ref_gwp_source";
    public const string AttrExcludedSubsector = "ref_excluded_subsector";
    public const string AttrFullCharge = "ref_full_charge";
    public const string AttrChargeMethod = "ref_charge_method";
    public const string AttrRangeLow = "ref_charge_range_low";
    public const string AttrRangeHigh = "ref_charge_range_high";

    public static readonly string[] AllAttributes =
        [AttrRuleSet, AttrCategory, AttrType, AttrSubstanceClass, AttrGwp, AttrGwpSource, AttrExcludedSubsector, AttrFullCharge, AttrChargeMethod, AttrRangeLow, AttrRangeHigh];

    // rule sets of the pack content (names only; the values are data)
    public const string RuleSetPrefix = "refrigerant.rule.";
    public const string ApplicabilitySuffix = ".applicability";
    public const string CommonReference = "refrigerant.common.reference";

    // attribute values of ref_rule_set (content choices)
    public const string RuleSetUndetermined = "undetermined";
    public const string RuleSetNone = "none";
    public const string RuleSetPrefixValue = "rule_";

    public sealed record ApplianceFacts(Guid Id, string Tag, string Name, Guid? ParentAssetId, string? ParentTag, Guid SiteId, string SiteTimeZone, string Status,
        DateOnly? InstallDate, bool NeedsCompletion, Guid ClassId);

    /// <summary>The appliance (an asset of the pack's appliance class) under RLS, or null.</summary>
    public async Task<ApplianceFacts?> FindAsync(Guid id, CancellationToken ct)
    {
        var row = await (from a in db.Set<Asset>().AsNoTracking()
                         join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                         where a.Id == id && c.PackItemCode == access.Pack.ApplianceClassItemCode
                         select new { a.Id, a.Tag, a.Name, a.ParentAssetId, a.Status, a.InstallDate, a.NeedsCompletion, ClassId = c.Id }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var site = await R5Reads.SiteOfAssetAsync(db, row.Id, ct);
        if (site is not { } siteId) return null;
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var parentTag = row.ParentAssetId is { } p ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == p).Select(a => a.Tag).SingleOrDefaultAsync(ct) : null;
        return new ApplianceFacts(row.Id, row.Tag, row.Name, row.ParentAssetId, parentTag, siteId, zone, row.Status, row.InstallDate, row.NeedsCompletion, row.ClassId);
    }

    /// <summary>The appliance visible to the caller (refrigerant.view at its site, pack on), else the unknown-id 404.</summary>
    public async Task<ApplianceFacts> VisibleAsync(Guid id, CancellationToken ct)
    {
        var a = await FindAsync(id, ct) ?? throw new NotFoundException(EntityName);
        await access.EnsureVisibleAsync(a.SiteId, EntityName, ct);
        return a;
    }

    public DateOnly LocalToday(string zone) => SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);

    /// <summary>Every appliance attribute in force on <paramref name="on"/> (absent = unknown).</summary>
    public Task<IReadOnlyDictionary<string, AttributeInForce>> ValuesAsync(Guid applianceId, DateOnly on, CancellationToken ct) =>
        attributes.InForceAsync("asset", applianceId, AllAttributes, on, ct);

    public static ApplianceValue ValueOf(IReadOnlyDictionary<string, AttributeInForce> values, string code) =>
        values.TryGetValue(code, out var v) && !string.IsNullOrWhiteSpace(v.Value) ? new ApplianceValue(ApplianceValue.Set, v.Value, v.EffectiveFrom, v.EditKind) : ApplianceValue.None;

    public static decimal? Decimal(IReadOnlyDictionary<string, AttributeInForce> values, string code) =>
        values.TryGetValue(code, out var v) && decimal.TryParse(v.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static string? Text(IReadOnlyDictionary<string, AttributeInForce> values, string code) =>
        values.TryGetValue(code, out var v) && !string.IsNullOrWhiteSpace(v.Value) ? v.Value : null;

    public static string RuleSetOf(IReadOnlyDictionary<string, AttributeInForce> values) => Text(values, AttrRuleSet) ?? RuleSetUndetermined;

    /// <summary>The set code of a rule-set attribute value (rule_84_106 to 84_106), or null for none and undetermined.</summary>
    public static string? SetCode(string ruleSet) => ruleSet.StartsWith(RuleSetPrefixValue, StringComparison.Ordinal) ? ruleSet[RuleSetPrefixValue.Length..] : null;

    // ------------------------------------------------------------------------------------------- summary (REF-05)

    public async Task<ApplianceSummary> SummaryAsync(Guid id, DateOnly? on, CancellationToken ct)
    {
        var a = await VisibleAsync(id, ct);
        var date = on ?? LocalToday(a.SiteTimeZone);
        var values = await ValuesAsync(a.Id, date, ct);
        var completeness = await CompletenessAsync(a, values, date, ct);
        return new ApplianceSummary(a.Id, a.Tag, a.Name, a.ParentAssetId, a.SiteId, date, RuleSetOf(values),
            AllAttributes.ToDictionary(c => c, c => ValueOf(values, c)), a.NeedsCompletion, completeness.Missing, completeness.Late);
    }

    // ------------------------------------------------------------------------------------------- list (REF-04, REF-07)

    public async Task<IReadOnlyList<ApplianceRow>> ListAsync(Guid? siteId, string? ruleSet, bool? incomplete, bool? late, int? take, CancellationToken ct, bool includeNone = false)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        // a site filter outside the caller's refrigerant.view sites (or of another organization, or where the pack is off) is the unknown-site 404
        if (siteId is { } want && ((sites is not null && !sites.Contains(want)) || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == want, ct)
                                   || !await access.PackActiveAsync(want, ct)))
            throw new NotFoundException("Site");
        var assets = await (from a in db.Set<Asset>().AsNoTracking()
                            join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                            where c.PackItemCode == access.Pack.ApplianceClassItemCode && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed
                            orderby a.Tag, a.Id
                            select a.Id).Take(2000).ToListAsync(ct);
        var rows = new List<ApplianceRow>();
        var limit = Math.Clamp(take ?? 200, 1, 500);
        foreach (var id in assets)
        {
            var a = await FindAsync(id, ct);
            if (a is null || (sites is not null && !sites.Contains(a.SiteId)) || (siteId is { } s && a.SiteId != s)) continue;
            if (!await access.PackActiveAsync(a.SiteId, ct)) continue;
            var today = LocalToday(a.SiteTimeZone);
            var values = await ValuesAsync(a.Id, today, ct);
            var rs = RuleSetOf(values);
            if (ruleSet is not null && rs != ruleSet) continue;
            if (rs == RuleSetNone && !includeNone && ruleSet != RuleSetNone) continue; // REF-07-AC4: rule set none is on no list unless asked
            var cmp = await CompletenessAsync(a, values, today, ct);
            var needs = a.NeedsCompletion || cmp.Missing.Count > 0;
            if (incomplete == true && !needs && !(includeNone && rs == RuleSetNone)) continue; // REF-07-AC4: includeNone lists rule set none rows too
            if (late == true && cmp.Late != true) continue;
            var adv = rs == RuleSetUndetermined ? await AdvisoryCoreAsync(values, today, ct) : null;
            var verdict = adv is null ? null : adv.LikelyRuleSet is not null ? ApplianceAdvisoryRules.LikelyCovered
                : adv.Sets.Count > 0 && adv.Sets.All(x => x.Verdict == ApplianceAdvisoryRules.LikelyNotCovered) ? ApplianceAdvisoryRules.LikelyNotCovered : ApplianceAdvisoryRules.InsufficientData;
            var lateText = cmp.Late is { } l ? (l ? "late" : "not late") : rs == RuleSetUndetermined ? "rule set not chosen" : "no content date";
            rows.Add(new ApplianceRow(a.Id, a.Tag, a.Name, a.ParentAssetId, a.ParentTag, a.SiteId, rs, Text(values, AttrCategory), ValueOf(values, AttrFullCharge), needs,
                cmp.Missing, cmp.Late, verdict, lateText));
            if (rows.Count >= limit) break;
        }

        return rows;
    }

    /// <summary>Run 14 R7 review B1: the most appliances one ListAllAsync reads (technical bound; Truncated beyond it).</summary>
    public const int ListAllMax = 5000;

    /// <summary>
    /// Run 14 R7 (review finding 3, additive): every live appliance at <paramref name="sites"/> (null = every site) that the caller sees
    /// (refrigerant.view, pack on), filtered by site BEFORE anything is read per row; review B1: bounded at <see cref="ListAllMax"/> with
    /// Truncated beyond it, which the report source hands to the run (never a silent drop). Rule set none rows only with <paramref name="includeNone"/>.
    /// </summary>
    public async Task<ApplianceRowsPage> ListAllAsync(IReadOnlySet<Guid>? sites, bool includeNone, CancellationToken ct)
    {
        var visible = await access.SitesAsync(Actions.View, ct);
        var candidates = await (from a in db.Set<Asset>().AsNoTracking()
                                join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                                join lc in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals lc.DescendantId
                                join s in db.Set<Site>().AsNoTracking() on lc.AncestorId equals s.Id
                                where c.PackItemCode == access.Pack.ApplianceClassItemCode && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed
                                orderby a.Tag, a.Id
                                select new { a.Id, SiteId = s.Id }).ToListAsync(ct);
        var all = candidates.Where(x => (sites is null || sites.Contains(x.SiteId)) && (visible is null || visible.Contains(x.SiteId))).Select(x => x.Id).Distinct().ToList();
        // Run 14 R7 review B1: at most ListAllMax appliances are read (a technical bound of the per-row reads); the page says Truncated beyond it
        var inScope = all.Take(ListAllMax).ToList();
        var active = new Dictionary<Guid, bool>();
        var rows = new List<ApplianceRow>();
        foreach (var id in inScope)
        {
            var a = await FindAsync(id, ct);
            if (a is null) continue;
            if (!active.TryGetValue(a.SiteId, out var on)) active[a.SiteId] = on = await access.PackActiveAsync(a.SiteId, ct);
            if (!on) continue;
            var today = LocalToday(a.SiteTimeZone);
            var values = await ValuesAsync(a.Id, today, ct);
            var rs = RuleSetOf(values);
            if (rs == RuleSetNone && !includeNone) continue;
            var cmp = await CompletenessAsync(a, values, today, ct);
            rows.Add(new ApplianceRow(a.Id, a.Tag, a.Name, a.ParentAssetId, a.ParentTag, a.SiteId, rs, Text(values, AttrCategory), ValueOf(values, AttrFullCharge),
                a.NeedsCompletion || cmp.Missing.Count > 0, cmp.Missing, cmp.Late));
        }

        return new ApplianceRowsPage(rows, all.Count > inScope.Count);
    }

    // ------------------------------------------------------------------------------------------- completeness (REF-07)

    /// <summary>The completeness of an appliance on a date (missing items and the late rule from the content date of the chosen or likely set).</summary>
    public async Task<CompletenessOutcome> CompletenessAsync(ApplianceFacts a, IReadOnlyDictionary<string, AttributeInForce> values, DateOnly today, CancellationToken ct)
    {
        var rs = RuleSetOf(values);
        var set = SetCode(rs) ?? (rs == RuleSetUndetermined ? (await AdvisoryCoreAsync(values, today, ct)).LikelyRuleSet : null);
        DateOnly? determination = set is null ? null : await RuleDateAsync(RuleSetPrefix + set + ApplicabilitySuffix, "full_charge_determination_date", today, ct);
        return ApplianceCompletenessRules.Evaluate(new CompletenessFacts(rs, ValueOf(values, AttrFullCharge).State == ApplianceValue.Set,
            ValueOf(values, AttrChargeMethod).State == ApplianceValue.Set, ValueOf(values, AttrCategory).State == ApplianceValue.Set, a.InstallDate, today, determination));
    }

    // ------------------------------------------------------------------------------------------- advisory (REF-03)

    public async Task<AdvisoryView> AdvisoryAsync(Guid id, DateOnly? on, CancellationToken ct)
    {
        var a = await VisibleAsync(id, ct);
        var date = on ?? LocalToday(a.SiteTimeZone);
        var values = await ValuesAsync(a.Id, date, ct);
        var outcome = await AdvisoryCoreAsync(values, date, ct);
        var sets = new List<AdvisorySetView>();
        foreach (var s in outcome.Sets)
        {
            var name = RuleSetPrefix + s.Set + ApplicabilitySuffix;
            var checks = new List<AdvisoryCheckView>();
            foreach (var c in s.Checks)
            {
                var (value, threshold) = c.Code switch
                {
                    "weight" => (Text(values, AttrFullCharge), (await RuleAsync(name, "weight_threshold_lb", date, ct))?.Number?.ToString(CultureInfo.InvariantCulture)),
                    "gwp" => (await GwpAsync(values, date, ct) is { } g ? g.ToString(CultureInfo.InvariantCulture) : null,
                        (await RuleAsync(name, "gwp_threshold", date, ct))?.Number?.ToString(CultureInfo.InvariantCulture)),
                    "substance" => (await SubstanceAsync(values, date, ct), (string?)null),
                    "subsector" => (Text(values, AttrExcludedSubsector), null),
                    "date" => (date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), (await RuleDateAsync(name, "applicability_date", date, ct))?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    _ => ((string?)null, (string?)null),
                };
                var src = await RuleAsync(name, "weight_threshold_lb", date, ct);
                var source = src is null ? name : $"{name} version {src.Version} from {src.EffectiveFrom:yyyy-MM-dd} ({src.Citation})";
                checks.Add(new AdvisoryCheckView(c.Code, c.State, value, threshold, source));
            }

            sets.Add(new AdvisorySetView(s.Set, s.Verdict, checks));
        }

        return new AdvisoryView(date, RuleSetOf(values), sets, outcome.LikelyRuleSet, outcome.TextCode, AdvisoryText(outcome.TextCode));
    }

    /// <summary>The screen text of the advisory (it says "likely", never "applies").</summary>
    public static string AdvisoryText(string textCode) => textCode switch
    {
        ApplianceAdvisoryRules.TextOneLikely => "Likely covered, rule set not chosen. Your counsel decides.",
        ApplianceAdvisoryRules.TextBothLikely => "Both sets look likely; your counsel decides.",
        ApplianceAdvisoryRules.TextNotCovered => "Likely not covered.",
        _ => "Not enough data.",
    };

    public async Task<AdvisoryOutcome> AdvisoryCoreAsync(IReadOnlyDictionary<string, AttributeInForce> values, DateOnly date, CancellationToken ct)
    {
        var facts = new AdvisoryFacts(date, Decimal(values, AttrFullCharge), await GwpAsync(values, date, ct), await SubstanceAsync(values, date, ct),
            Text(values, AttrExcludedSubsector) is { } x ? x == "true" : null);
        var sets = new List<AdvisoryRuleSetValues>();
        foreach (var set in new[] { ApplianceAdvisoryRules.Set84, ApplianceAdvisoryRules.Set82 })
        {
            var name = RuleSetPrefix + set + ApplicabilitySuffix;
            if (await RuleAsync(name, "weight_threshold_lb", date, ct) is not { } weight) continue; // the set is not in content on this date
            sets.Add(new AdvisoryRuleSetValues(set, weight.Number, (await RuleAsync(name, "weight_basis", date, ct))?.Text,
                (await RuleAsync(name, "gwp_threshold", date, ct))?.Number, (await RuleAsync(name, "gwp_basis", date, ct))?.Text, await RuleDateAsync(name, "applicability_date", date, ct)));
        }

        return ApplianceAdvisoryRules.Evaluate(facts, sets);
    }

    /// <summary>The GWP: the appliance's value, else the content map gwp_by_type[type] when present; blank is unknown, never zero.</summary>
    private async Task<decimal?> GwpAsync(IReadOnlyDictionary<string, AttributeInForce> values, DateOnly date, CancellationToken ct)
    {
        if (Decimal(values, AttrGwp) is { } g) return g;
        if (Text(values, AttrType) is not { } type || (await RuleAsync(CommonReference, "gwp_by_type", date, ct))?.Json is not { } json) return null;
        return JsonNode.Parse(json) is JsonObject o && o[type] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;
    }

    private async Task<string?> SubstanceAsync(IReadOnlyDictionary<string, AttributeInForce> values, DateOnly date, CancellationToken ct)
    {
        if (Text(values, AttrSubstanceClass) is { } s) return s;
        if (Text(values, AttrType) is not { } type || (await RuleAsync(CommonReference, "type_classes", date, ct))?.Json is not { } json) return null;
        return JsonNode.Parse(json) is JsonObject o && o[type] is JsonValue v && v.TryGetValue<string>(out var c) ? c : null;
    }

    // ------------------------------------------------------------------------------------------- content rule values

    public sealed record RuleRead(decimal? Number, string? Text, DateOnly? Date, string? Json, string? Citation, int Version = 0, DateOnly? EffectiveFrom = null);

    /// <summary>A value of a pack rule set in force on <paramref name="on"/> (the version in force on that date; superseded versions answer for their own dates).</summary>
    public async Task<RuleRead?> RuleAsync(string setName, string key, DateOnly asOf, CancellationToken ct) =>
        await (from s in db.Set<RuleSet>().AsNoTracking()
               join v in db.Set<RuleValue>().AsNoTracking() on s.Id equals v.RuleSetId
               where s.Name == setName && (s.Status == "approved" || s.Status == "superseded") && s.EffectiveFrom <= asOf && (s.EffectiveTo == null || s.EffectiveTo > asOf)
                     && v.RuleKey == key && v.EffectiveFrom <= asOf && (v.EffectiveTo == null || v.EffectiveTo > asOf)
               orderby s.OrgId == null, s.Version descending, v.EffectiveFrom descending
               select new RuleRead(v.ValueNumber, v.ValueText, v.ValueDate, v.ValueJson, v.Citation ?? s.SourceCitation, s.Version,
                   v.EffectiveFrom > s.EffectiveFrom ? v.EffectiveFrom : s.EffectiveFrom)).FirstOrDefaultAsync(ct);

    public async Task<DateOnly?> RuleDateAsync(string setName, string key, DateOnly on, CancellationToken ct) => (await RuleAsync(setName, key, on, ct))?.Date;

    // ------------------------------------------------------------------------------------------- form options (F1366)

    public async Task<RefrigerantFormOptions> FormOptionsAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        if (sites is { Count: 0 }) throw new NotFoundException("Pack");
        async Task<IReadOnlyList<RefrigerantOption>> ListAsync(string code) =>
            await (from v in db.Set<ConfigListValue>().AsNoTracking()
                   join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                   where l.Code == code && v.Active
                   orderby v.SortOrder, v.Label
                   select new RefrigerantOption(v.Code, v.Label)).ToListAsync(ct);
        var defs = await db.Set<AttributeDefinition>().AsNoTracking().Where(d => d.SubjectKind == "asset" && AllAttributes.Contains(d.Code) && d.Active).ToListAsync(ct);
        var choices = defs.Where(d => d.Choices != null).ToDictionary(d => d.Code,
            d => (IReadOnlyList<string>)(JsonNode.Parse(d.Choices!) is JsonArray a ? a.Select(x => (string?)x).OfType<string>().ToList() : []));
        return new RefrigerantFormOptions(await ListAsync(RefrigerantTransactionService.PartsList), await ListAsync(RefrigerantTransactionService.ServiceTypesList), choices,
            defs.ToDictionary(d => d.Code, d => d.Label));
    }

    // ------------------------------------------------------------------------------------------- content summary (REF-01, REF-02)

    public async Task<ContentSummaryView> ContentSummaryAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var packId = await access.PackIdAsync(ct);
        var activeSites = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.PackId == packId && s.State == "on" && s.EffectiveTo == null).Select(s => s.SiteId).ToListAsync(ct);
        var anyActive = activeSites.Any(s => s is null || sites is null || sites.Contains(s.Value));
        if (!anyActive) throw new NotFoundException("Pack");
        var versions = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId).OrderBy(v => v.EffectiveFrom).ThenBy(v => v.Version)
            .Select(v => new { v.Version, v.EffectiveFrom, v.Content }).ToListAsync(ct);
        var contentVersions = new List<ContentVersionView>();
        var notRead = new List<string>();
        foreach (var v in versions)
        {
            var content = v.Content is null ? null : JsonNode.Parse(v.Content) as JsonObject;
            contentVersions.Add(new ContentVersionView(v.Version, v.EffectiveFrom, (string?)content?["contentStatus"] ?? "verified", (string?)content?["unverifiedReason"]));
            if (v == versions[^1] && content?["notices"] is JsonArray notices)
                foreach (var n in notices.OfType<JsonObject>())
                    if (n["statements"] is JsonArray st)
                        notRead.AddRange(st.OfType<JsonObject>().Where(s => (string?)s["group"] == "not_read").Select(s => (string?)s["text"] ?? string.Empty));
        }

        var status = contentVersions.LastOrDefault()?.Status ?? "unverified";
        var ruleSets = await db.Set<RuleSet>().AsNoTracking().Where(s => s.OwnerPackId == packId && s.OrgId == null).OrderBy(s => s.Name).ThenBy(s => s.Version)
            .Select(s => new RuleSetView(s.Name, s.Version, s.EffectiveFrom, s.EffectiveTo, s.SourceCitation ?? string.Empty, status)).ToListAsync(ct);
        return new ContentSummaryView(contentVersions, ruleSets, notRead);
    }
}
