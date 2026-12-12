using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 13 R5 FLT-58 / FL31 (R4 contract item 9): the one rule of a pack record's effective vehicle. A signed record's asset_id never changes; a
/// vehicle mistake is a dated field_change addendum on the layout field "vehicle" (the reason kept). The effective vehicle is the value of the
/// latest such addendum that names a uuid, else asset_id. Every vehicle read (the effective view, the derived validity, the vehicle packet and
/// the fleet board) resolves through here; Retention's PackRecordVehicle carries the same rule for the unit tests and calls <see cref="Pick"/>.
/// </summary>
public static class PackRecordVehicles
{
    /// <summary>The layout field that names a record's vehicle.</summary>
    public const string Field = "vehicle";

    public const string FieldChange = "field_change";

    /// <summary>The latest field_change on <see cref="Field"/> naming a uuid (by time, then by order), else <paramref name="assetId"/>.</summary>
    public static Guid? Pick(Guid? assetId, IEnumerable<(string Kind, string? FieldCode, string? NewValue, DateTimeOffset CreatedAt)> addenda)
    {
        Guid? best = null;
        var bestAt = DateTimeOffset.MinValue;
        foreach (var a in addenda)
        {
            if (!string.Equals(a.Kind, FieldChange, StringComparison.Ordinal) || !string.Equals(a.FieldCode, Field, StringComparison.Ordinal)) continue;
            if (!Guid.TryParse(Unquote(a.NewValue), out var id)) continue;
            if (best is null || a.CreatedAt >= bestAt)
            {
                best = id;
                bestAt = a.CreatedAt;
            }
        }

        return best ?? assetId;
    }

    /// <summary>The effective vehicle of each record (asset_id when it has no vehicle correction).</summary>
    public static async Task<Dictionary<Guid, Guid?>> EffectiveAsync(AppDbContext db, IReadOnlyCollection<(Guid Id, Guid? AssetId)> records, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(records);
        var ids = records.Select(r => r.Id).Distinct().ToList();
        var rows = ids.Count == 0
            ? []
            : await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => ids.Contains(a.PackRecordId) && a.Kind == FieldChange && a.FieldCode == Field)
                .Select(a => new { a.PackRecordId, a.Kind, a.FieldCode, a.NewValue, a.CreatedAt, a.Seq }).ToListAsync(ct);
        var byRecord = rows.GroupBy(r => r.PackRecordId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Seq).Select(r => (r.Kind, r.FieldCode, r.NewValue, r.CreatedAt)).ToList());
        var result = new Dictionary<Guid, Guid?>();
        foreach (var (id, asset) in records) result[id] = Pick(asset, byRecord.GetValueOrDefault(id) ?? []);
        return result;
    }

    public static async Task<Guid?> EffectiveAsync(AppDbContext db, Guid recordId, Guid? assetId, CancellationToken ct) =>
        (await EffectiveAsync(db, [(recordId, assetId)], ct)).GetValueOrDefault(recordId) ?? assetId;

    /// <summary>The records whose effective vehicle is <paramref name="assetId"/> among those corrected to it (an addendum naming it).</summary>
    public static async Task<List<Guid>> CorrectedToAsync(AppDbContext db, Guid assetId, CancellationToken ct)
    {
        // Run 13 Gate 4 (relay nit 7; code review round 1, CR1-4): the vehicle is filtered in SQL, never by loading every correction of the
        // organization: the stored jsonb text, lower-cased with the uuid punctuation a client may send stripped (hyphens, braces, parentheses),
        // is compared with the vehicle id's 32 hex digits (any letter case or uuid form Guid.TryParse accepts in the "D", "N", "B" and "P" forms;
        // the tenant is the scope's row-level security, as every raw read of an app table)
        var hex = assetId.ToString("N");
        var candidates = await db.Database.SqlQuery<Guid>($$"""
            SELECT DISTINCT a.pack_record_id AS "Value" FROM app.pack_record_addendum a
            WHERE a.kind = {{FieldChange}} AND a.field_code = {{Field}} AND a.new_value IS NOT NULL
              AND lower(translate(a.new_value #>> '{}', '-{}()', '')) = {{hex}}
            """).ToListAsync(ct);
        if (candidates.Count == 0) return [];
        var recs = await db.Set<PackRecord>().AsNoTracking().Where(r => candidates.Contains(r.Id)).Select(r => new { r.Id, r.AssetId }).ToListAsync(ct);
        var eff = await EffectiveAsync(db, [.. recs.Select(r => (r.Id, r.AssetId))], ct);
        return [.. eff.Where(kv => kv.Value == assetId).Select(kv => kv.Key)];
    }

    /// <summary>Run 13 Gate 4 (CS13-7): the ids of every record whose effective vehicle is <paramref name="vehicle"/> (asset_id or a correction to it).</summary>
    public static async Task<HashSet<Guid>> OnVehicleAsync(AppDbContext db, Guid vehicle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var corrected = await CorrectedToAsync(db, vehicle, ct);
        var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => r.AssetId == vehicle || corrected.Contains(r.Id)).Select(r => new { r.Id, r.AssetId }).ToListAsync(ct);
        var effective = await EffectiveAsync(db, [.. rows.Select(r => (r.Id, r.AssetId))], ct);
        return [.. effective.Where(kv => kv.Value == vehicle).Select(kv => kv.Key)];
    }

    /// <summary>Run 13 Gate 4 (CS13-7): a record's fields with its field_change addenda applied in order (the effective record).</summary>
    public static async Task<Dictionary<string, string?>> EffectiveFieldsAsync(AppDbContext db, Guid recordId, string json, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(json))
        {
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) result[p.Name] = p.Value.GetString();
        }

        var changes = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => a.PackRecordId == recordId && a.Kind == FieldChange && a.FieldCode != null)
            .OrderBy(a => a.Seq).Select(a => new { a.FieldCode, a.NewValue }).ToListAsync(ct);
        foreach (var a in changes) result[a.FieldCode!] = a.NewValue is null ? null : JsonSerializer.Deserialize<string?>(a.NewValue);
        return result;
    }

    private static string? Unquote(string? v) => v is { Length: >= 2 } && v[0] == '"' && v[^1] == '"' ? v[1..^1] : v;
}
