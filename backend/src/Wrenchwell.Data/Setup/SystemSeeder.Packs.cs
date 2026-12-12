using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Wrenchwell.Data.Setup;

public static partial class SystemSeeder
{
    private static readonly string[] PeriodUnits = ["day", "month", "year"];
    private static readonly string[] Bases = ["regulation", "contract", "company_policy"];
    private static readonly string[] AnchorKinds = ["own_event", "later_of", "linked_record_event"];
    private static readonly string[] FieldKinds = ["text", "decimal", "integer", "date", "bool", "choice"];
    private static readonly string[] Levels = ["simple", "part11"];

    /// <summary>
    /// Run 9 R2 (PEN-13, PEN-15, PEN-16, PEN-17, PEN-18, AM-12; Addendum D1, D30; fork K511): registers a pack content manifest as ww_owner on the
    /// caller's connection: the pack's record types through the shared registration call (with their fields, statuses, default signature level
    /// and pack_default retention policy carrying the source floor and the anchor), and the manifest itself on the pack's content version
    /// (platform.pack_content_version.content), from which an organization's switch-on materializes the transaction types and attribute
    /// definitions as tenant rows. The pack row and the content version must exist (installed by the platform). Idempotent.
    /// </summary>
    /// <returns>The number of record types newly registered.</returns>
    public static async Task<int> RegisterPackContentAsync(NpgsqlConnection conn, string manifestJson, Guid actor, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        var root = doc.RootElement;
        var pack = root.TryGetProperty("pack_code", out var pc) && pc.ValueKind == JsonValueKind.String ? pc.GetString()! : throw new InvalidOperationException("Pack content refused: no pack_code.");
        var version = root.TryGetProperty("version", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString()! : throw new InvalidOperationException("Pack content refused: no version.");
        var contentVersion = await ScalarAsync<Guid?>(conn, """
            SELECT v.id FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @p AND v.version = @v
            """, ct, ("p", pack), ("v", version));
        if (contentVersion is null) throw new InvalidOperationException($"Pack content refused: pack {pack} has no content version {version}.");
        // Run 9 R7 (PEN-48-AC2): every packet required item names a known item kind (the app.packet_required_item CHECK list); checked before anything is written
        if (root.TryGetProperty("packet_required_items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var kind = item.TryGetProperty("item_kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                if (kind is null || !Entities.R7Values.ItemKinds.Contains(kind))
                    throw new InvalidOperationException($"Pack content refused (packet_item_kind_unknown): a packet required item of pack {pack} names the unknown item kind '{kind}'.");
                foreach (var key in new[] { "record_type", "item_code" })
                {
                    if (!item.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(v.GetString()!))
                        throw new InvalidOperationException($"Pack content refused (packet_item_invalid): a packet required item of pack {pack} has no lower-case {key}.");
                }
            }
        }

        var registered = 0;
        if (root.TryGetProperty("record_types", out var types) && types.ValueKind == JsonValueKind.Array)
        {
            registered = await RegisterRecordTypesAsync(conn, types, actor, pack, contentVersion, ct);
        }

        await Exec(conn, "UPDATE platform.pack_content_version SET content = @c::jsonb, updated_by = @a, row_version = row_version + 1 WHERE id = @id AND content IS NULL", ct,
            ("c", root.GetRawText()), ("a", actor), ("id", contentVersion.Value));
        return registered;
    }

    /// <summary>The pack keys of one entry, checked before anything is written.</summary>
    private static IEnumerable<string> PackProblems(RecordTypeEntry e)
    {
        if (e.SignatureLevel is { } level && !Levels.Contains(level)) yield return $"record type '{e.Code}' names an unknown signature level '{level}'";
        if (e.PackCode is { } p && !CodePattern().IsMatch(p)) yield return $"record type '{e.Code}' names pack code '{p}', which is not a lower-case code";
        if (e.FieldsSchema is { } fs)
        {
            using var fields = JsonDocument.Parse(fs);
            foreach (var f in fields.RootElement.EnumerateArray())
            {
                var code = f.TryGetProperty("code", out var c) ? c.GetString() : null;
                var kind = f.TryGetProperty("kind", out var k) ? k.GetString() : null;
                if (code is null || !CodePattern().IsMatch(code)) yield return $"record type '{e.Code}' has a field without a lower-case code";
                if (kind is null || !FieldKinds.Contains(kind)) yield return $"record type '{e.Code}' field '{code}' has an unknown kind '{kind}'";
                if (kind == "decimal" && !f.TryGetProperty("scale", out _)) yield return $"record type '{e.Code}' decimal field '{code}' declares no scale (D3)";
            }
        }

        if (e.StatusList is { } sl)
        {
            using var statuses = JsonDocument.Parse(sl);
            var list = statuses.RootElement.EnumerateArray().ToList();
            if (list.Count == 0) yield return $"record type '{e.Code}' has an empty status list";
            if (list.Any(s => !s.TryGetProperty("code", out var c) || c.GetString() is not { } code || !CodePattern().IsMatch(code))) yield return $"record type '{e.Code}' has a status without a lower-case code";
            if (e.Regulated && !list.Any(s => s.TryGetProperty("closing", out var cl) && cl.ValueKind == JsonValueKind.True))
                yield return $"record type '{e.Code}' is regulated and names no closing status";
        }

        // Run 12 R3 (S23): a kept type (keep true) states no period, basis or floor; nothing else is checked here (the manifest validator did)
        if (e.Retention is { } r && !(r.TryGetProperty("keep", out var keep) && keep.ValueKind == JsonValueKind.True))
        {
            if (!r.TryGetProperty("period_value", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() < 1) yield return $"record type '{e.Code}' retention has no positive period_value";
            if (!r.TryGetProperty("period_unit", out var u) || !PeriodUnits.Contains(u.GetString())) yield return $"record type '{e.Code}' retention has no period_unit (day, month or year)";
            if (!r.TryGetProperty("basis", out var b) || !Bases.Contains(b.GetString())) yield return $"record type '{e.Code}' retention has no basis";
            if (!r.TryGetProperty("citation", out var cit) || string.IsNullOrWhiteSpace(cit.GetString())) yield return $"record type '{e.Code}' retention has no citation";
            if (r.TryGetProperty("anchor_kind", out var ak) && !AnchorKinds.Contains(ak.GetString())) yield return $"record type '{e.Code}' retention names an unknown anchor kind";
            var hasFloor = r.TryGetProperty("floor_value", out _);
            if (hasFloor != r.TryGetProperty("floor_unit", out _)) yield return $"record type '{e.Code}' retention names a floor value without its unit (or the reverse)";
        }
    }

    /// <summary>The pack_default policy of a pack record type (org_id null, version 1), written once (the policy table is append-only).</summary>
    private static async Task RegisterPackDefaultPolicyAsync(NpgsqlConnection conn, RecordTypeEntry e, JsonElement r, Guid? contentVersionId, Guid actor, CancellationToken ct)
    {
        static string? S(JsonElement r, string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static int? N(JsonElement r, string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
        // Run 12 R3 (S23): a kept record type (keep true, no period) has no pack_default policy: nothing becomes due for disposal
        if (r.TryGetProperty("keep", out var keep) && keep.ValueKind == JsonValueKind.True) return;
        var from = DateOnly.Parse(S(r, "effective_from") ?? "2000-01-01", CultureInfo.InvariantCulture);
        await Exec(conn, """
            INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version, effective_from, scope,
              pack_content_version_id, anchor_kind, anchor_event, anchor_event_b, anchor_link_relation, anchor_link_relation_b, source_floor_value, source_floor_unit,
              clock_slot, applies_to_class_code, created_by, updated_by)
            SELECT NULL, uuidv7(), t.id, @period::integer, @unit::text, t.trigger_event, @basis::text, @cite::text, 1, @from::date, 'pack_default', @cv::uuid, @kind::text, @event::text,
              @event_b::text, @rel::text, @rel_b::text, @floor::integer, @floor_unit::text, 1, NULL, @a, @a
            FROM rules.record_type t
            WHERE t.code = @code
              AND NOT EXISTS (SELECT 1 FROM rules.retention_policy p WHERE p.org_id IS NULL AND p.record_type_id = t.id AND p.scope = 'pack_default' AND p.version = 1
                              AND p.clock_slot = 1 AND p.applies_to_class_code IS NULL) -- Run 13 R3 (M217): the record type's own slot 1
            """, ct, ("period", N(r, "period_value")), ("unit", S(r, "period_unit")), ("basis", S(r, "basis")), ("cite", S(r, "citation")), ("from", from),
            ("cv", contentVersionId), ("kind", S(r, "anchor_kind") ?? "own_event"), ("event", S(r, "anchor_event")), ("event_b", S(r, "anchor_event_b")),
            ("rel", S(r, "anchor_link_relation")), ("rel_b", S(r, "anchor_link_relation_b")), ("floor", N(r, "floor_value")), ("floor_unit", S(r, "floor_unit")),
            ("code", e.Code), ("a", actor));
    }
}
