using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 12 R6 (S33, F908; SAF-11 design, K-INC2): the config_lists handler. Items {code, name, kind, owning_area?, values [{code, label}]}: a
/// list a pack ships for its list fields (a field of kind list names the list by code). Content-held: the switch-on writes the organization's
/// list and its values (<see cref="PackConfigListProvisioner"/>). Kinds are those of app.config_list (no widening).
/// </summary>
public sealed partial class ConfigListsPackHandler : IPackContentHandler
{
    /// <summary>The kinds of app.config_list (M006 config_list_kind_check).</summary>
    public static readonly IReadOnlyList<string> Kinds = ["status", "priority", "type", "reason", "category", "unit_of_measure"];

    [GeneratedRegex("^[a-z][a-z0-9_]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    public string Key => "config_lists";

    public int Order => 15;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list"));
            return problems;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            var code = Str(item, "code");
            if (code is null || !CodePattern().IsMatch(code)) problems.Add(new PackProblem(fileName, at + ".code", "must be a lower-case code"));
            else if (!codes.Add(code)) problems.Add(new PackProblem(fileName, at + ".code", $"{code} is given twice"));
            if (Str(item, "name") is not { Length: > 0 and <= 120 } name || string.IsNullOrWhiteSpace(name)) problems.Add(new PackProblem(fileName, at + ".name", "is required (1 to 120 characters)"));
            if (Str(item, "kind") is not { } kind || !Kinds.Contains(kind)) problems.Add(new PackProblem(fileName, at + ".kind", "must be " + string.Join(", ", Kinds)));
            if (item.TryGetProperty("extends_list_name", out var el) && (el.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(el.GetString())))
                problems.Add(new PackProblem(fileName, at + ".extends_list_name", "must name the list it extends"));
            if (item.TryGetProperty("owning_area", out var oa) && (oa.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(oa.GetString()!)))
                problems.Add(new PackProblem(fileName, at + ".owning_area", "must be a lower-case area code"));
            if (!item.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0)
            {
                problems.Add(new PackProblem(fileName, at + ".values", "must list at least one {code, label}"));
                continue;
            }

            var valueCodes = new HashSet<string>(StringComparer.Ordinal);
            var j = 0;
            foreach (var v in values.EnumerateArray())
            {
                var vp = $"{at}.values[{j++}]";
                var vc = v.ValueKind == JsonValueKind.Object ? Str(v, "code") : null;
                if (vc is null || !CodePattern().IsMatch(vc)) problems.Add(new PackProblem(fileName, vp + ".code", "must be a lower-case code"));
                else if (!valueCodes.Add(vc)) problems.Add(new PackProblem(fileName, vp + ".code", $"{vc} is given twice"));
                if (v.ValueKind != JsonValueKind.Object || Str(v, "label") is not { Length: > 0 and <= 120 }) problems.Add(new PackProblem(fileName, vp + ".label", "is required (1 to 120 characters)"));
            }
        }

        return problems;
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Run 12 R6 (S33, F908; K-INC2): at switch-on each config_lists item of the pack's latest content version becomes the organization's
/// app.config_list (found by its code; created once with the code, name, kind and owning area) and its values (by code: a missing value is
/// added; an existing one is kept as it is, so a value an administrator deactivated stays deactivated and an added value stays). In the
/// switch's unit of work; idempotent (switching on at another site or again changes nothing). No audit row of its own (the switch is audited,
/// as for the materialized signature meaning values).
/// </summary>
public sealed class PackConfigListProvisioner(AppDbContext db) : IPackSwitchObserver
{
    private const string DefaultArea = "pack_records";

    /// <summary>Run 14 R1 (RR4, F6): an adopted newer content version adds what it has, as a switch-on does (append only).</summary>
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["config_lists"] is not JsonArray lists) return;
        foreach (var item in lists.OfType<JsonObject>())
        {
            if ((string?)item["code"] is not { } code) continue;
            // two switch-ons at once create the list once (the second waits, then finds it by code)
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('wrenchwell.config_list:' || {code}, 0))", ct);
            var list = await db.Set<ConfigList>().SingleOrDefaultAsync(l => l.Code == code, ct);
            // Run 13 R4 (FLT-48, FL21): an item that extends an existing list (extends_list_name, e.g. the core out-of-service reasons) adds its
            // values to that list, found by its name; the list keeps its own name, kind and area
            if (list is null && (string?)item["extends_list_name"] is { Length: > 0 } extends)
            {
                var normalized = extends.Trim().ToLowerInvariant();
                list = await db.Set<ConfigList>().FirstOrDefaultAsync(l => l.NameNormalized == normalized, ct);
                if (list is null) continue; // nothing to extend in this organization
            }

            if (list is null)
            {
                list = new ConfigList
                {
                    Id = Ids.New(), Code = code, Name = (string?)item["name"] ?? code, Kind = (string?)item["kind"] ?? "type", OwningArea = (string?)item["owning_area"] ?? DefaultArea,
                };
                db.Add(list);
                await db.SaveChangesAsync(ct);
            }

            var codes = await db.Set<ConfigListValue>().Where(v => v.ListId == list.Id).Select(v => v.Code).ToListAsync(ct);
            var order = codes.Count * 10;
            foreach (var v in (item["values"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var vc = (string?)v["code"];
                if (string.IsNullOrWhiteSpace(vc) || codes.Contains(vc)) continue;
                order += 10;
                db.Add(new ConfigListValue { Id = Ids.New(), ListId = list.Id, Code = vc, Label = (string?)v["label"] ?? vc, SortOrder = order });
                codes.Add(vc);
            }

            await db.SaveChangesAsync(ct);
        }
    }
}
