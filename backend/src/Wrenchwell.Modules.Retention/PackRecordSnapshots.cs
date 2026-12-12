using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R1 (FL4, FLT-16; RS records): the identification snapshot of a pack record. Each layout field with prefill_from copies its source AS
/// OF the record's occurred-at (the layout's occurrence.field when the record carries it, else the creation time): the tag in force at that
/// instant (asset_tag_history), the asset's serial number, make and model, or an attribute in force on the site-local date of that instant.
/// The value is written once into the record's own fields; later changes of the asset never touch it (an addendum corrects). A source with no
/// value at that instant leaves the field empty and is reported in snapshotGaps. All sources are read in one statement snapshot.
/// </summary>
internal sealed class PackRecordSnapshots(AppDbContext db)
{
    internal sealed record Result(List<string> Gaps, List<object> Audit, DateTimeOffset AsOf);

    /// <summary>The subject kind of an asset's attribute values (app.attribute_value_history, M092).</summary>
    internal static readonly string AttributeSubjectAsset = nameof(Asset).ToLowerInvariant();

    /// <summary>Run 13 fix round 1 (2d): the basis of a snapshot row: the value in force at the record's occurred-at, or the asset's value at entry.</summary>
    internal const string SourceBasisAsOf = "as_of";

    internal const string SourceBasisCurrentAtEntry = "current_at_entry";

    /// <summary>The instant the record describes: the layout's occurrence.field (a datetime field of the record), else <paramref name="fallback"/>.</summary>
    public static DateTimeOffset AsOf(PackLayout? layout, IReadOnlyDictionary<string, string?> fields, DateTimeOffset fallback)
    {
        // the layout's occurrence.field (R2, F1215); a layout without it but with a datetime field coded occurred_at uses that field
        var code = (string?)layout?.Json["occurrence"]?["field"]
                   ?? (layout?.Json["fields"] is JsonArray fa && fa.OfType<JsonObject>().Any(f => (string?)f["code"] == "occurred_at" && (string?)f["kind"] == "datetime") ? "occurred_at" : null);
        return code is not null && fields.GetValueOrDefault(code) is { Length: > 0 } raw
               && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : fallback;
    }

    public async Task<Result> FillAsync(PackLayout layout, Guid assetId, Guid siteId, Dictionary<string, string?> fields, DateTimeOffset asOf, CancellationToken ct)
    {
        var gaps = new List<string>();
        var log = new List<object>();
        // Run 14 R6: a certification stamp source (performer.qualification:*) is the stamper's (PackRecordStamps), never an asset snapshot
        var todo = layout.PrefillFields.Where(p => string.IsNullOrWhiteSpace(fields.GetValueOrDefault(p.Code)) && !p.Source.StartsWith(PackRecordStamps.Prefix, StringComparison.Ordinal))
            .ToList();
        if (todo.Count == 0) return new Result(gaps, log, asOf);
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Tag, a.SerialNumber, a.Manufacturer, a.Model }).SingleAsync(ct);
        var tag = await db.Set<AssetTagHistory>().AsNoTracking().Where(h => h.AssetId == assetId && h.ValidFrom <= asOf && (h.ValidTo == null || h.ValidTo > asOf))
            .OrderByDescending(h => h.ValidFrom).Select(h => h.Tag).FirstOrDefaultAsync(ct);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var localDate = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(asOf, zone); // IANA zones through the one resolver
        var codes = todo.Where(t => t.Source.StartsWith("attribute:", StringComparison.Ordinal)).Select(t => t.Source["attribute:".Length..]).Distinct().ToList();
        var rows = codes.Count == 0 ? [] : await db.Set<AttributeValueHistory>().AsNoTracking()
            .Where(r => r.SubjectKind == AttributeSubjectAsset && r.SubjectId == assetId && codes.Contains(r.AttributeCode)).ToListAsync(ct);
        foreach (var (code, source) in todo)
        {
            string? value = source switch
            {
                "asset.tag" => tag ?? asset.Tag,
                "asset.serial_number" => asset.SerialNumber,
                "asset.manufacturer" => asset.Manufacturer,
                "asset.model" => asset.Model,
                _ when source.StartsWith("attribute:", StringComparison.Ordinal) => AttributeAt(rows.Where(r => r.AttributeCode == source["attribute:".Length..]).ToList(), localDate),
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(value)) gaps.Add(code);
            else fields[code] = value.Trim();
            // Run 13 fix round 1 (2d, F1274): make, model and serial number have no history table, so they are the asset's values at entry and
            // say so (source_basis current_at_entry); the tag (asset_tag_history) and attributes are as of the record's occurred-at
            var basis = source is "asset.serial_number" or "asset.manufacturer" or "asset.model" ? SourceBasisCurrentAtEntry : SourceBasisAsOf;
            log.Add(new { field = code, source, asOf, value = string.IsNullOrWhiteSpace(value) ? null : value.Trim(), source_basis = basis });
        }

        return new Result(gaps, log, asOf);
    }

    /// <summary>The value in force on a date: the latest changed row on or before it, followed through its correction chain.</summary>
    internal static string? AttributeAt(List<AttributeValueHistory> rows, DateOnly asOf)
    {
        var head = rows.Where(r => r.EditKind == "changed" && r.EffectiveFrom <= asOf).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        for (var guard = 0; head is not null && guard < rows.Count; guard++)
        {
            var next = rows.FirstOrDefault(r => r.SupersedesId == head.Id);
            if (next is null) break;
            head = next;
        }

        return head is null ? null : JsonSerializer.Deserialize<string?>(head.Value);
    }

    /// <summary>The layout fields that write a reading to a class meter (meter_code).</summary>
    public static IReadOnlyList<(string Code, string MeterCode)> MeterFields(PackLayout layout) =>
        layout.Json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Where(f => f["code"] is JsonValue && f["meter_code"] is JsonValue).Select(f => ((string)f["code"]!, (string)f["meter_code"]!))]
            : [];

    /// <summary>Run 13 (FL31, FLT-16): the layout fields that never change after create (immutable; corrected by addendum only).</summary>
    public static IReadOnlySet<string> ImmutableFields(PackLayout? layout) =>
        layout?.Json["fields"] is JsonArray fa
            ? fa.OfType<JsonObject>().Where(f => f["code"] is JsonValue && (f["immutable"] is JsonValue i && i.TryGetValue<bool>(out var b) && b))
                .Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
}
