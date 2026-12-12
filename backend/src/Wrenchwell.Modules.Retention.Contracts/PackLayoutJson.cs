using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 12 R1f (F629, F630; LV3, LV4): a stored record layout (an element of rules.record_type.layouts) as the API answers it: keys in camelCase,
/// the keys that hold DATA (field codes under not_required_when and warning_rules[].match, slot numbers under slot_signers) verbatim, the
/// loader's bookkeeping keys left out. Shared by the pack record reads and the procedure print answer (one shape, one place).
/// </summary>
public static class PackLayoutJson
{
    private static readonly HashSet<string> DataKeys = new(["not_required_when", "match", "slot_signers"], StringComparer.Ordinal);

    private static readonly HashSet<string> Bookkeeping = new(["record_type_code", "content_version", "pack_content_version_id"], StringComparer.Ordinal);

    /// <summary>The answered copy of <paramref name="stored"/> (the stored node is not changed).</summary>
    public static JsonObject Answer(JsonObject stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var view = new JsonObject();
        foreach (var (k, value) in stored)
        {
            if (Bookkeeping.Contains(k)) continue;
            // Run 14 R5 (REF-49-AC2, H25): a scope-self warning rule is the server's own check; the record answers the warning it raised, and the rule
            // (its code) stays out of the answered layout so a record without the warning never names it
            if (k == "warning_rules" && value is JsonArray rules)
            {
                view[Camel(k)] = CamelNode(new JsonArray([.. rules.Where(r => (string?)r?["scope"] != "self").Select(r => r?.DeepClone())]));
                continue;
            }

            view[Camel(k)] = DataKeys.Contains(k) ? value?.DeepClone() : CamelNode(value);
        }

        return view;
    }

    /// <summary>A copy of an answered layout without the fields named in <paramref name="hidden"/> (PEN-32); the same layout when none is hidden.</summary>
    public static JsonObject? WithoutFields(JsonObject? layout, IReadOnlySet<string> hidden)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        if (layout is null || hidden.Count == 0 || layout["fields"] is not JsonArray) return layout;
        var copy = (JsonObject)layout.DeepClone();
        var fields = (JsonArray)copy["fields"]!;
        for (var i = fields.Count - 1; i >= 0; i--)
        {
            if (fields[i] is JsonObject f && (string?)f["code"] is { } code && hidden.Contains(code)) fields.RemoveAt(i);
        }

        return copy;
    }

    /// <summary>
    /// Run 12 R1f (PEN-32-AC2): a copy of an answered layout without the warning rules that name a record type hidden from the caller (a rule
    /// names another type and its match values; a caller who cannot see that type learns nothing of it); the same layout when none applies.
    /// </summary>
    public static JsonObject? WithoutRulesOf(JsonObject? layout, IReadOnlySet<string> hiddenTypes)
    {
        ArgumentNullException.ThrowIfNull(hiddenTypes);
        if (layout is null || hiddenTypes.Count == 0 || layout["warningRules"] is not JsonArray rules) return layout;
        if (!rules.OfType<JsonObject>().Any(r => (string?)r["recordType"] is { } t && hiddenTypes.Contains(t))) return layout;
        var copy = (JsonObject)layout.DeepClone();
        var kept = (JsonArray)copy["warningRules"]!;
        for (var i = kept.Count - 1; i >= 0; i--)
        {
            if (kept[i] is JsonObject r && (string?)r["recordType"] is { } t && hiddenTypes.Contains(t)) kept.RemoveAt(i);
        }

        return copy;
    }

    private static JsonNode? CamelNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                var result = new JsonObject();
                foreach (var (k, v) in o) result[Camel(k)] = DataKeys.Contains(k) ? v?.DeepClone() : CamelNode(v);
                return result;
            case JsonArray a:
                return new JsonArray([.. a.Select(CamelNode)]);
            default:
                return node?.DeepClone();
        }
    }

    private static string Camel(string key)
    {
        if (!key.Contains('_', StringComparison.Ordinal)) return key;
        var parts = key.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select((p, i) => i == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }
}
