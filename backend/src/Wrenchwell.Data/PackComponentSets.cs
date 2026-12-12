using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>The component_set block of a layout (layout data): the entry kind, its key, label and result fields, the pass value, the record's date field and the follow-up link role.</summary>
public sealed record PackComponentSetConfig(string EntryKind, string KeyField, string LabelField, string ResultField, string Pass, string DateField, string FollowUpRole);

/// <summary>The latest result of one component across a set, with the date of the record that carries it.</summary>
public sealed record PackComponentResult(string Key, string Label, string Result, DateOnly? Date, Guid RecordId);

/// <summary>A component set: the original (root) and its signed follow-ups, the latest result per component, all-pass and the earliest passing date.</summary>
public sealed record PackComponentSet(Guid RootId, IReadOnlyList<Guid> RecordIds, IReadOnlyList<PackComponentResult> Latest, bool AllPass, DateOnly? EarliestPassDate,
    DateOnly? RootDate, IReadOnlyList<DateOnly> FollowUpDates)
{
    // Run 13 fix round 2 (B5): an undated latest result is listed too (it does not pass the set; see AllPass)
    public IReadOnlyList<string> Failing => [.. Latest.Where(c => !c.Result.Equals(Pass, StringComparison.Ordinal) || c.Date is null).Select(c => c.Label)];

    internal string Pass { get; init; } = "pass";
}

/// <summary>
/// Run 13 R3 (FL16, FLT-39; contract 9): the component set of a pack record whose layout carries a component_set block (data; no record type
/// is named here). A follow-up is a record linked to its original with the layout's follow-up role; the set of an original is the original
/// and every follow-up below it (signed records only: locked by their final signature). The latest result of each component key is taken by
/// the record date (then the entry order); the set passes when every component's latest result is the pass value, and its earliest passing date
/// is the earliest date among those latest results (FL16: valid through counts from it). Shared by the Retention module (failure orders, print)
/// and the Scheduling module (PM completion, derived validity), so both read the same facts.
/// </summary>
public static class PackComponentSets
{
    /// <summary>The component_set block of the record type's layout, or null (every other layout).</summary>
    public static PackComponentSetConfig? ConfigOf(RecordType type, int? layoutVersion)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (layoutVersion is not { } v || type.Layouts is not { } l || JsonNode.Parse(l) is not JsonArray a) return null;
        var layout = a.OfType<JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == v);
        if (layout?["component_set"] is not JsonObject c) return null;
        return new PackComponentSetConfig((string?)c["entry_kind"] ?? "component", (string?)c["key_field"] ?? "component_key", (string?)c["label_field"] ?? "component_label",
            (string?)c["result_field"] ?? "result", (string?)c["pass"] ?? "pass", (string?)c["date_field"] ?? "inspection_date", (string?)c["follow_up_role"] ?? "follow_up_of");
    }

    /// <summary>The original of a record (following the follow-up links up; the record itself when it follows nothing).</summary>
    public static async Task<Guid> RootOfAsync(AppDbContext db, Guid recordId, PackComponentSetConfig cfg, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cfg);
        var current = recordId;
        for (var guard = 0; guard < 64; guard++)
        {
            var parent = await db.Set<PackRecordLink>().AsNoTracking()
                .Where(l => l.PackRecordId == current && l.LinkKind == Run12SafetyValues.LinkPackRecord && l.Role == cfg.FollowUpRole && l.EndedAt == null)
                .OrderBy(l => l.CreatedAt).Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
            if (parent is not { } p || p == current) return current;
            current = p;
        }

        return current;
    }

    /// <summary>The follow-ups directly below a record (open follow-up links to it).</summary>
    public static async Task<List<Guid>> FollowUpsOfAsync(AppDbContext db, Guid recordId, PackComponentSetConfig cfg, CancellationToken ct) =>
        await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.TargetId == recordId && l.LinkKind == Run12SafetyValues.LinkPackRecord && l.Role == cfg.FollowUpRole && l.EndedAt == null)
            .Select(l => l.PackRecordId).Distinct().ToListAsync(ct);

    /// <summary>The component keys of a record's own entries.</summary>
    public static async Task<HashSet<string>> KeysOfAsync(AppDbContext db, Guid recordId, PackComponentSetConfig cfg, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var rows = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId && e.EntryKind == cfg.EntryKind).Select(e => e.Fields).ToListAsync(ct);
        return rows.Select(f => Text(f, cfg.KeyField)).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The set of an original (signed records only; <paramref name="include"/> is counted even before its lock, for the record being signed).
    /// Two signings of one set are serialized on the original (advisory lock), so the second reads the first's committed signature.
    /// </summary>
    public static async Task<PackComponentSet> SetAsync(AppDbContext db, Guid rootId, PackComponentSetConfig cfg, CancellationToken ct, Guid? include = null, bool serialize = true)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cfg);
        if (serialize) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"component_set:" + rootId.ToString("D")}, 0))", ct);
        var ids = new List<Guid> { rootId };
        for (var k = 0; k < ids.Count && ids.Count < 500; k++)
        {
            foreach (var f in await FollowUpsOfAsync(db, ids[k], cfg, ct))
                if (!ids.Contains(f)) ids.Add(f);
        }

        var records = await db.Set<PackRecord>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Fields, r.LockedAt, r.CreatedAt }).ToListAsync(ct);
        var signed = records.Where(r => r.LockedAt is not null || r.Id == include || r.Id == rootId).ToList();
        var dateOf = signed.ToDictionary(r => r.Id, r => DateField(r.Fields, cfg.DateField));
        var signedIds = signed.Select(r => r.Id).ToList();
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => signedIds.Contains(e.PackRecordId) && e.EntryKind == cfg.EntryKind)
            .Select(e => new { e.PackRecordId, e.Seq, e.Fields }).ToListAsync(ct);
        var created = signed.ToDictionary(r => r.Id, r => r.CreatedAt);
        var latest = entries
            .Select(e => new { e.PackRecordId, e.Seq, Key = Text(e.Fields, cfg.KeyField), Label = Text(e.Fields, cfg.LabelField), Result = Text(e.Fields, cfg.ResultField) ?? string.Empty })
            .Where(e => e.Key is not null)
            .GroupBy(e => e.Key!, StringComparer.Ordinal)
            // Run 13 fix round 2 (B5): a record with no date sorts FIRST (it never outranks a dated result; it used to sort as DateOnly.MaxValue)
            .Select(g => g.OrderBy(e => dateOf[e.PackRecordId] ?? DateOnly.MinValue).ThenBy(e => created[e.PackRecordId]).ThenBy(e => e.Seq).Last())
            .Select(e => new PackComponentResult(e.Key!, e.Label ?? e.Key!, e.Result, dateOf[e.PackRecordId], e.PackRecordId))
            .ToList();
        // Run 13 fix round 2 (B5): the set passes only when every latest result is dated (an undated pass gives no earliest date to count from)
        var allPass = latest.Count > 0 && latest.All(c => c.Result.Equals(cfg.Pass, StringComparison.Ordinal) && c.Date is not null);
        var earliest = allPass ? latest.Select(c => c.Date).Where(d => d is not null).Min() : null;
        var followUpDates = signed.Where(r => r.Id != rootId).Select(r => dateOf[r.Id]).OfType<DateOnly>().Distinct().Order().ToList();
        return new PackComponentSet(rootId, signedIds, latest, allPass, earliest, dateOf.GetValueOrDefault(rootId), followUpDates) { Pass = cfg.Pass };
    }

    private static DateOnly? DateField(string json, string field) =>
        Text(json, field) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string? Text(string json, string field)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
               && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()
            : null;
    }
}
