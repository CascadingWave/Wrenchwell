using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 14 R5 (REF-56; spec 3.7, 4 RecordPacketService; RR21, RR16; F1412): the data package of one pack record, built from its layout's package
/// key (PacketSectionRules.PackageLayoutKey: field lists by rule set, each item {order, label, source_field, citation}, the default channel, the
/// footer, the unsigned banner and the missing-value words, all layout data). Three files only: index.html (a printable list with the footer and,
/// for a record that is not signed, the banner), package.json ({fields:[{order, label, value, citation}], channel, ruleSet, ...}) and package.csv
/// (formula-looking cells neutralised by CsvText). A field hidden from the requester by a visibility rule never appears: its value reads as
/// hidden in every file (F1412). The rule set is the record's rule_set field, else that of the record its layout's package names through
/// <see cref="RuleSetLinkKey"/> (FXR5 nit b, RS: only that named link field, never any GUID-looking field, and only a linked record the
/// requester may see: pack_records.view at its site and its type not hidden), else none (fail closed, 422 package_rule_set_unresolved).
/// Nothing here names a pack, a record type or a rule set; nothing is sent anywhere (the package is a file the person downloads).
/// </summary>
public sealed class DataPackageBuilder(AppDbContext db, IRecordVisibility visibility, IAccessEvaluator access)
{
    /// <summary>Run 14 R6 (FXR5 nit b): the package key naming the link field(s) whose record lends its rule set (layout data, a string or an array).</summary>
    public const string RuleSetLinkKey = "rule_set_link_field";

    public const string NoLayoutCode = PacketSectionRules.NoPackageLayoutCode;
    private const string Hidden = "hidden";
    private const string RuleSetField = "rule_set";
    private const string RulePrefix = "rule_";
    private const string DefaultMissing = "not recorded";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The package layout block of the record's layout version (422 no_epa_package_layout), checked at the request with its rule set (422 package_rule_set_unresolved).</summary>
    public async Task<JsonObject> LayoutAsync(Guid recordId, Guid requester, CancellationToken ct)
    {
        var (row, layout, _) = await LoadAsync(recordId, ct);
        var package = layout?[PacketSectionRules.PackageLayoutKey] as JsonObject
                      ?? throw new CodedException(422, NoLayoutCode, "This record type has no data package layout.");
        var ruleSet = await RuleSetAsync(Fields(row.Fields), package, requester, ct);
        if (ruleSet is null || (package["by_rule_set"] as JsonObject)?[ruleSet] is not JsonObject) throw Unresolved(ruleSet);
        return package;
    }

    public const string RuleSetUnresolvedCode = "package_rule_set_unresolved";

    private static CodedException Unresolved(string? ruleSet) =>
        new(422, RuleSetUnresolvedCode, ruleSet is null ? "The rule set of this record is not recorded, so no package field list applies."
            : $"The package lists no fields for the rule set {ruleSet} of this record.", new Dictionary<string, object?> { ["ruleSet"] = ruleSet });

    /// <summary>The three entries of the ZIP for <paramref name="requester"/> (names to bytes).</summary>
    public async Task<SortedDictionary<string, byte[]>> BuildAsync(Guid recordId, Guid requester, DateTimeOffset asOf, CancellationToken ct)
    {
        var (row, layout, typeCode) = await LoadAsync(recordId, ct);
        var package = layout?[PacketSectionRules.PackageLayoutKey] as JsonObject ?? throw new CodedException(422, NoLayoutCode, "This record type has no data package layout.");
        var fields = Fields(row.Fields);
        var hidden = await visibility.HiddenFieldsForAsync(requester, typeCode, ct);
        var sets = package["by_rule_set"] as JsonObject ?? [];
        var ruleSet = await RuleSetAsync(fields, package, requester, ct);
        // R5-5 (RS, fail closed): a rule set that cannot be resolved, or one the package lists no fields for, refuses the package (never another set's list)
        var chosen = ruleSet is not null && sets[ruleSet] is JsonObject hit ? hit : throw Unresolved(ruleSet);
        var chosenKey = sets.FirstOrDefault(p => ReferenceEquals(p.Value, chosen)).Key;
        var missing = (string?)package["missing_value"] ?? DefaultMissing;
        var signed = row.LockedAt is not null; // R5-6: signed means locked by its final signature; a partly signed record keeps the unsigned banner
        var items = (chosen["fields"] as JsonArray ?? []).OfType<JsonObject>().OrderBy(f => (int?)f["order"] ?? 0).Select(f =>
        {
            var source = (string?)f["source_field"];
            var value = source is null ? null : hidden.Contains(source) ? Hidden : fields.GetValueOrDefault(source);
            return new JsonObject
            {
                ["order"] = (int?)f["order"] ?? 0, ["label"] = (string?)f["label"] ?? source, ["value"] = string.IsNullOrWhiteSpace(value) ? missing : value,
                ["citation"] = (string?)f["citation"],
            };
        }).ToList();
        var channel = (string?)chosen["channel_default"];
        var footer = (string?)package["footer"] ?? string.Empty;
        var banner = signed ? null : (string?)package["unsigned_banner"];
        var json = new JsonObject
        {
            ["recordId"] = row.Id.ToString("D"), ["recordType"] = typeCode, ["ruleSet"] = chosenKey, ["channel"] = channel, ["signed"] = signed, ["banner"] = banner,
            ["asOf"] = asOf.ToString("O", CultureInfo.InvariantCulture), ["fields"] = new JsonArray([.. items.Select(i => (JsonNode)i.DeepClone())]), ["footer"] = footer,
        };
        var csv = CsvText.Write(["order", "label", "value", "citation"],
            items.Select(i => (IReadOnlyList<object?>)[((int?)i["order"] ?? 0).ToString(CultureInfo.InvariantCulture), (string?)i["label"], (string?)i["value"], (string?)i["citation"]]));
        return new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["index.html"] = Html(row.Title, typeCode, chosenKey, channel, items, banner, footer, asOf),
            ["package.json"] = Encoding.UTF8.GetBytes(json.ToJsonString(Indented)),
            ["package.csv"] = csv,
        };
    }

    private async Task<(PackRecord Row, JsonObject? Layout, string TypeCode)> LoadAsync(Guid recordId, CancellationToken ct)
    {
        var hit = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == recordId
                         select new { r, t.Code, t.Layouts }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Record");
        var layouts = hit.Layouts is null ? null : JsonNode.Parse(hit.Layouts) as JsonArray;
        var layout = layouts?.OfType<JsonObject>().FirstOrDefault(l => (int?)l["layout_version"] == hit.r.LayoutVersion);
        return (hit.r, layout, hit.Code);
    }

    /// <summary>
    /// The bare rule set (rule_ prefix removed) of the record, else of the record a link field named by the package (<see cref="RuleSetLinkKey"/>)
    /// points to, when <paramref name="requester"/> may see that record; null when none (the caller fails closed).
    /// </summary>
    private async Task<string?> RuleSetAsync(Dictionary<string, string?> fields, JsonObject package, Guid requester, CancellationToken ct)
    {
        if (fields.GetValueOrDefault(RuleSetField) is { Length: > 0 } own) return Bare(own);
        var links = package[RuleSetLinkKey] switch
        {
            JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList(),
            JsonValue v when v.TryGetValue<string>(out var one) => [one],
            _ => [],
        };
        if (links.Count == 0) return null;
        var granted = await access.ForUserAsync(requester, null, ct);
        var hiddenTypes = await visibility.HiddenTypesForAsync(requester, ct);
        foreach (var link in links)
        {
            if (!Guid.TryParse(fields.GetValueOrDefault(link), out var id)) continue;
            var other = await (from r in db.Set<PackRecord>().AsNoTracking()
                               join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                               where r.Id == id
                               select new { r.Fields, r.SiteId, t.Code }).SingleOrDefaultAsync(ct);
            if (other is null || !granted.HasForSite(Areas.PackRecords, Actions.View, other.SiteId) || hiddenTypes.Contains(other.Code)) continue; // unseen: not read
            if (Fields(other.Fields).GetValueOrDefault(RuleSetField) is { Length: > 0 } linked) return Bare(linked);
        }

        return null;
    }

    private static string Bare(string s) => s.StartsWith(RulePrefix, StringComparison.Ordinal) ? s[RulePrefix.Length..] : s;

    private static Dictionary<string, string?> Fields(string json)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (JsonNode.Parse(json) is not JsonObject o) return d;
        foreach (var (k, v) in o) d[k] = v is JsonValue jv ? (jv.TryGetValue<string>(out var s) ? s : jv.ToJsonString()) : v?.ToJsonString();
        return d;
    }

    private static byte[] Html(string title, string type, string? ruleSet, string? channel, IReadOnlyList<JsonObject> items, string? banner, string footer, DateTimeOffset asOf)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title>")
            .Append("<style>body{font-family:sans-serif;margin:2rem}table{border-collapse:collapse}td,th{border:1px solid #444;padding:4px 8px;text-align:left}.banner{font-weight:bold;border:2px solid #000;padding:8px}</style></head><body>");
        sb.Append("<h1>").Append(E(title)).Append("</h1>");
        if (banner is not null) sb.Append("<p class=\"banner\">").Append(E(banner)).Append("</p>");
        sb.Append("<p>Record type ").Append(E(type)).Append("; rule set ").Append(E(ruleSet)).Append("; channel ").Append(E(channel)).Append("; as of ")
            .Append(E(asOf.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))).Append("</p>");
        sb.Append("<table><thead><tr><th>#</th><th>Item</th><th>Value</th><th>Reference</th></tr></thead><tbody>");
        foreach (var i in items)
            sb.Append("<tr><td>").Append(E(((int?)i["order"] ?? 0).ToString(CultureInfo.InvariantCulture))).Append("</td><td>").Append(E((string?)i["label"])).Append("</td><td>")
                .Append(E((string?)i["value"])).Append("</td><td>").Append(E((string?)i["citation"])).Append("</td></tr>");
        sb.Append("</tbody></table><footer><p>").Append(E(footer)).Append("</p></footer></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
