using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Rules;

/// <summary>
/// Run 12 Gate 4 (CSE-21, Developer ruling F1063; domain rule 4, legal hard stops): the settings of a pack's previous content version that a later
/// version may not weaken, compared item by item (by code) on the items present in both versions:
/// <list type="bullet">
/// <item>a legally required permit template (legally_required true before): version.min_wait_minutes not lowered or dropped,
/// version.max_duration_minutes not raised or dropped, version.early_close never turned from block into reason, version.cancel_signer_role
/// never dropped, legally_required never turned off; (CR2-1) version.min_wait_condition never added, moved or narrowed, version.anchor_field
/// never changed, version.offline_start_allowed never turned on, version.duration_required never turned off;</item>
/// <item>a regulated clock template (regulated true before): hard_max_months not raised or dropped, hard_max_action never moved off block,
/// regulated never turned off.</item>
/// </list>
/// Run 12 Gate 4 self-close review (CR1-2, F1063 extended): a legally required permit template or a regulated clock template of the previous
/// version must still be present by its code; a version that drops one, or renames its code (a rename is a drop plus a new item), is refused
/// naming the missing code.
/// Tightening (a longer wait, a shorter duration, a smaller maximum) and new items are allowed. Pure: no database, no clock.
/// </summary>
internal static class PackLegalStops
{
    public const string Code = "pack_legal_stop_weakened";

    public static List<PackProblem> Weakened(string file, string previousContent, JsonElement next)
    {
        var problems = new List<PackProblem>();
        if (JsonNode.Parse(previousContent) is not JsonObject prev) return problems;
        var nextNode = JsonNode.Parse(next.GetRawText()) as JsonObject;
        if (nextNode is null) return problems;
        Permits(file, prev, nextNode, problems);
        Clocks(file, prev, nextNode, problems);
        return problems;
    }

    private static void Permits(string file, JsonObject prev, JsonObject next, List<PackProblem> problems)
    {
        var before = Items(prev, "permit_templates");
        Missing(file, before, Items(next, "permit_templates"), "legally_required", "permit_templates", "legally required permit template", problems);
        var i = -1;
        foreach (var t in (next["permit_templates"] as JsonArray ?? []).OfType<JsonObject>())
        {
            i++;
            if ((string?)t["code"] is not { } code || !before.TryGetValue(code, out var old) || !Bool(old["legally_required"])) continue;
            var path = $"content.permit_templates[{i}]";
            if (!Bool(t["legally_required"])) Add(problems, file, path + ".legally_required", "turns off a legally required permit");
            var ov = old["version"] as JsonObject ?? new JsonObject();
            var nv = t["version"] as JsonObject ?? new JsonObject();
            if (Int(ov["min_wait_minutes"]) is { } wait && (Int(nv["min_wait_minutes"]) is not { } w || w < wait))
                Add(problems, file, path + ".version.min_wait_minutes", $"lowers or drops the minimum wait of {wait} minutes");
            if (Int(ov["max_duration_minutes"]) is { } max && (Int(nv["max_duration_minutes"]) is not { } m || m > max))
                Add(problems, file, path + ".version.max_duration_minutes", $"raises or drops the duration limit of {max} minutes");
            if (Str(ov["early_close"]) != "reason" && Str(nv["early_close"]) == "reason")
                Add(problems, file, path + ".version.early_close", "turns the blocked early close into an override with a reason");
            if (Str(ov["cancel_signer_role"]) is { } role && Str(nv["cancel_signer_role"]) is null)
                Add(problems, file, path + ".version.cancel_signer_role", $"drops the cancel signer role {role}");
            Settings(file, path, ov, nv, problems);
        }
    }

    /// <summary>
    /// CR2-1 (F1063 extended, F1106): the Run 12 version settings of a legally required permit. The minimum wait must still apply at least
    /// wherever it applied before: a min_wait_condition added where none was, moved to another field, or whose values no longer hold every
    /// previous value is a weakening (dropping it, or adding values, is a tightening). Any change of anchor_field moves when the wait starts.
    /// offline_start_allowed turned on and duration_required turned off are weakenings.
    /// </summary>
    private static void Settings(string file, string path, JsonObject ov, JsonObject nv, List<PackProblem> problems)
    {
        if (Int(ov["min_wait_minutes"]) is not null && nv["min_wait_condition"] is JsonObject nc)
        {
            var before = Condition(ov["min_wait_condition"] as JsonObject);
            var after = Condition(nc);
            if (before is null || after is null || before.Value.Key != after.Value.Key || !before.Value.Values.IsSubsetOf(after.Value.Values))
                Add(problems, file, path + ".version.min_wait_condition", "adds, moves or narrows the condition of the minimum wait");
        }

        var anchor = Str(ov["anchor_field"]);
        if (!string.Equals(anchor, Str(nv["anchor_field"]), StringComparison.Ordinal))
            Add(problems, file, path + ".version.anchor_field", anchor is null ? "adds an anchor that moves when the minimum wait starts" : $"moves or drops the anchor {anchor} of the minimum wait");
        if (!Bool(ov["offline_start_allowed"]) && Bool(nv["offline_start_allowed"]))
            Add(problems, file, path + ".version.offline_start_allowed", "turns on an offline start");
        if (Bool(ov["duration_required"]) && !Bool(nv["duration_required"]))
            Add(problems, file, path + ".version.duration_required", "turns off the required duration");
    }

    /// <summary>A {field_key, equals | in[]} condition as its key and value set (equals first, as PermitR12Rules.ConditionHolds reads it); null when absent or malformed.</summary>
    private static (string Key, HashSet<string> Values)? Condition(JsonObject? c)
    {
        if (c is null || Text(c["field_key"]) is not { } key) return null;
        if (c["equals"] is { } eq) return Text(eq) is { } one ? (key, new HashSet<string>(StringComparer.Ordinal) { one }) : (key, new HashSet<string>(StringComparer.Ordinal));
        if (c["in"] is JsonArray list) return (key, new HashSet<string>(list.Select(Text).OfType<string>(), StringComparer.Ordinal));
        return (key, new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>The trimmed text of a JSON value (a string's own text, any other value its JSON), null when empty - as PermitR12Rules.Text.</summary>
    private static string? Text(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var text = node.ToJsonString();
        return string.IsNullOrWhiteSpace(text) || text == "null" ? null : text.Trim();
    }

    private static void Clocks(string file, JsonObject prev, JsonObject next, List<PackProblem> problems)
    {
        var before = Items(prev, "clock_templates");
        Missing(file, before, Items(next, "clock_templates"), "regulated", "clock_templates", "regulated clock template", problems);
        var i = -1;
        foreach (var t in (next["clock_templates"] as JsonArray ?? []).OfType<JsonObject>())
        {
            i++;
            if ((string?)t["code"] is not { } code || !before.TryGetValue(code, out var old) || !Bool(old["regulated"])) continue;
            var path = $"content.clock_templates[{i}]";
            if (!Bool(t["regulated"])) Add(problems, file, path + ".regulated", "turns off a regulated clock");
            if (Int(old["hard_max_months"]) is { } max && (Int(t["hard_max_months"]) is not { } m || m > max))
                Add(problems, file, path + ".hard_max_months", $"raises or drops the hard maximum interval of {max} months");
            if (Str(old["hard_max_action"]) == "block" && Str(t["hard_max_action"]) != "block")
                Add(problems, file, path + ".hard_max_action", "moves the hard maximum off block");
        }
    }

    /// <summary>CR1-2: each previous item marked <paramref name="flag"/> whose code the next version no longer carries (dropped or renamed).</summary>
    private static void Missing(string file, Dictionary<string, JsonObject> before, Dictionary<string, JsonObject> after, string flag, string key, string what,
        List<PackProblem> problems)
    {
        foreach (var (code, old) in before)
        {
            if (Bool(old[flag]) && !after.ContainsKey(code))
                Add(problems, file, $"content.{key}[code={code}]", $"drops or renames the {what} {code}");
        }
    }

    private static Dictionary<string, JsonObject> Items(JsonObject content, string key)
    {
        var items = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var o in (content[key] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)o["code"] is { } code) items.TryAdd(code, o);
        }

        return items;
    }

    private static void Add(List<PackProblem> problems, string file, string path, string message) => problems.Add(new PackProblem(file, path, message));

    private static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
