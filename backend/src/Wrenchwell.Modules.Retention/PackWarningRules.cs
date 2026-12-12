using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R5 (G3; spec 2.4, 3.2; REF-49-AC2): the layout warning_rules of scope self, kind entries_all_in: the record warns (never blocks) when it
/// has at least one entry of entry_kind and every entry's field value is an item of the content list whose in_list_attribute equals
/// in_list_value (the non-matching set). Read on every record read, so the stored warning is visible before and after the signature. Generic:
/// the entry kind, list and attribute are the layout's data.
/// </summary>
public static class PackWarningRules
{
    public const string ScopeSelf = "self";
    public const string EntriesAllInKind = "entries_all_in";

    /// <summary>True only when there is at least one value and every value is in <paramref name="matching"/>.</summary>
    public static bool EntriesAllIn(IReadOnlyCollection<string> values, IReadOnlyCollection<string> matching)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(matching);
        return values.Count > 0 && values.All(v => matching.Contains(v, StringComparer.Ordinal));
    }

    /// <summary>The codes of the content list items whose <paramref name="attribute"/> equals <paramref name="expected"/> (any pack in force).</summary>
    internal static async Task<IReadOnlyCollection<string>> MatchingAsync(IPackContentInForce content, string list, string attribute, JsonNode? expected, CancellationToken ct)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in await content.ContentsAsync(ct))
        {
            if (JsonNode.Parse(c.Content) is not JsonObject root) continue;
            var lists = (root["config_lists"] ?? root["content"]?["config_lists"]) as JsonArray;
            var found = lists?.OfType<JsonObject>().FirstOrDefault(l => (string?)l["code"] == list);
            if (found is null) continue;
            foreach (var i in (found["values"] as JsonArray ?? found["items"] as JsonArray ?? []).OfType<JsonObject>())
                if ((string?)i["code"] is { } code && JsonNode.DeepEquals(i[attribute], expected)) codes.Add(code);
        }

        return codes;
    }

    /// <summary>The self-scope warnings of the record (code and the fixed message of the rule; never free text of the record).</summary>
    internal static async Task<IReadOnlyList<PackRecordWarningView>> SelfAsync(AppDbContext db, IPackContentInForce content, IEnumerable<JsonObject> rules, PackRecord row, string today,
        CancellationToken ct)
    {
        var result = new List<PackRecordWarningView>();
        foreach (var rule in rules.Where(r => (string?)r["scope"] == ScopeSelf && (string?)r["kind"] == EntriesAllInKind))
        {
            if ((string?)rule["code"] is not { } code || (string?)rule["entry_kind"] is not { } kind || (string?)rule["field"] is not { } field) continue;
            if ((string?)rule["list"] is not { } list || (string?)rule["in_list_attribute"] is not { } attribute) continue;
            var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == kind).Select(e => e.Fields).ToListAsync(ct);
            var values = entries.Select(f => PackRecordFields.Read(f).GetValueOrDefault(field)?.Trim()).OfType<string>().Where(v => v.Length > 0).ToList();
            if (values.Count == 0) continue;
            var matching = await MatchingAsync(content, list, attribute, rule["in_list_value"]?.DeepClone() ?? JsonValue.Create(false), ct);
            if (!EntriesAllIn(values, matching)) continue;
            result.Add(new PackRecordWarningView(code, today, (string?)rule["message"] ?? "None of the methods recorded locates a leak. Record a method that locates leaks, or say why not."));
        }

        return result;
    }
}
