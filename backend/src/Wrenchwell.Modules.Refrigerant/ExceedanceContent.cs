using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (spec 2.1; PLT-37): the pack content the exceedance services read: the version pinned at the site (else the organization), the
/// ruleSets of a rule set (outcome anchor and presumed months, the clock template codes and the informational list) and the pack settings.
/// No length, cap or month is held in code: every number is read from content here.
/// </summary>
public sealed class ExceedanceContent(AppDbContext db, RefrigerantAccess access, Wrenchwell.SharedKernel.IClock clock)
{
    private const string RulePrefix = "rule_";
    private readonly Dictionary<Guid, JsonObject?> _cache = [];

    public async Task<JsonObject?> ContentAsync(Guid siteId, CancellationToken ct)
    {
        if (_cache.TryGetValue(siteId, out var hit)) return hit;
        var packId = await access.PackIdAsync(ct);
        var text = await PackContentPins.InForceContentAsync(db, packId, siteId, ct, clock.UtcNow, earliestWhenNoneEffective: true); // the in-force cascade (FX4-1); fails closed when none is effective (final-head review D4)
        var root = text is null ? null : JsonNode.Parse(text) as JsonObject;
        _cache[siteId] = root;
        return root;
    }

    /// <summary>The bare rule set code of a record value (rule_84_106 to 84_106).</summary>
    public static string Bare(string ruleSet) => ruleSet.StartsWith(RulePrefix, StringComparison.Ordinal) ? ruleSet[RulePrefix.Length..] : ruleSet;

    public static string Prefixed(string ruleSet) => ruleSet.StartsWith(RulePrefix, StringComparison.Ordinal) ? ruleSet : RulePrefix + ruleSet;

    /// <summary>The value of <paramref name="key"/> in the ruleSets item named refrigerant.rule.&lt;set&gt;.&lt;part&gt;, or null.</summary>
    public static JsonNode? RuleValue(JsonObject? content, string ruleSet, string part, string key)
    {
        var name = $"{LeakRateObserver.SetPrefix}rule.{Bare(ruleSet)}.{part}";
        var set = (content?["ruleSets"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == name);
        return (set?["values"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(v => (string?)v["key"] == key)?["value"];
    }

    /// <summary>The clock template code of <paramref name="role"/> (repair, followup, extension_request, estimate_notice, extension_cap, plan) of the rule set.</summary>
    public static string? ClockCode(JsonObject? content, string ruleSet, string role) =>
        RuleValue(content, ruleSet, "clocks", "clock_templates") is JsonObject m && m[role] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>The informational clock codes (content "optional").</summary>
    public static IReadOnlySet<string> Optional(JsonObject? content)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in (content?["ruleSets"] as JsonArray ?? []).OfType<JsonObject>())
        foreach (var v in (r["values"] as JsonArray ?? []).OfType<JsonObject>())
            if (v["value"] is JsonObject o && o["optional"] is JsonArray a)
                foreach (var x in a.OfType<JsonValue>()) if (x.TryGetValue<string>(out var s)) set.Add(s);
        foreach (var c in (content?["clock_templates"] as JsonArray ?? []).OfType<JsonObject>())
            if (c["optional"] is JsonValue ov && ov.TryGetValue<bool>(out var b) && b && (string?)c["code"] is { } code) set.Add(code);
        return set;
    }

    /// <summary>The outcome rule of the rule set: the anchor kind and the presumed months (content), or null when the content has none.</summary>
    public static (string Anchor, int Months)? Outcome(JsonObject? content, string ruleSet)
    {
        var anchor = RuleValue(content, ruleSet, "outcome", "anchor") is JsonValue a && a.TryGetValue<string>(out var s) ? s : null;
        var months = RuleValue(content, ruleSet, "outcome", "presumed_months") is JsonValue m && m.TryGetValue<int>(out var n) ? n : (int?)null;
        return anchor is null || months is null ? null : (anchor, months.Value);
    }

    /// <summary>A clock template item of the content by code.</summary>
    public static JsonObject? ClockItem(JsonObject? content, string code) =>
        (content?["clock_templates"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == code);

    /// <summary>An int pack setting in force now at the site (the content default when none is approved).</summary>
    public async Task<int?> IntSettingAsync(Guid siteId, string key, DateTimeOffset now, CancellationToken ct) =>
        (await PackSettingReads.NowAsync(db, access.Pack.PackCode, siteId, key, now, ct)).Int;

    /// <summary>The source key of an exceedance (H3).</summary>
    public static string Key(Guid applianceId, Guid rootRunId) => ExceedanceSourceRefs.Of(applianceId, rootRunId);
}
