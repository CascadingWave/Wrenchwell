using Npgsql;
using NpgsqlTypes;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data.Setup;

/// <summary>
/// Idempotent system seed written as ww_owner (PDM section 12 M012; decision D19). Every insert is
/// INSERT ... ON CONFLICT DO NOTHING on a natural key, so re-running changes nothing. Ids come from uuidv7().
/// </summary>
public static partial class SystemSeeder
{
    public static async Task SeedAsync(DatabaseOptions db, CancellationToken ct = default)
    {
        using var seed = DatabaseSetup.ReadSeed("system-seed.json");
        var root = seed.RootElement;
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-seed"));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var actor = SystemActor.Id;

        var pack = root.GetProperty("pack");
        await Exec(conn, """
            INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
            VALUES (uuidv7(), @code, @name, @ver, 'installed', @a, @a) ON CONFLICT (code) DO NOTHING
            """, ct, ("code", pack.GetProperty("code").GetString()!), ("name", pack.GetProperty("name").GetString()!),
            ("ver", pack.GetProperty("installed_version").GetString()!), ("a", actor));

        // R3 (PLT-12): the switchable industry packs as catalog rows (no content is installed with them)
        if (root.TryGetProperty("switchable_packs", out var packs))
        {
            // Run 12 R1b (S3, SAF-13): a family pack names its umbrella (umbrella_code, M117); the umbrella row comes first in the list (FK). An
            // existing row without an umbrella gets the seed's umbrella once; an umbrella already set is never changed here.
            foreach (var p in packs.EnumerateArray())
            {
                var umbrella = p.TryGetProperty("umbrella_code", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.String ? u.GetString() : null;
                await Exec(conn, """
                    INSERT INTO platform.pack (id, code, name, installed_version, status, umbrella_code, created_by, updated_by)
                    VALUES (uuidv7(), @code, @name, @ver, 'installed', @umbrella, @a, @a)
                    ON CONFLICT (code) DO UPDATE SET umbrella_code = EXCLUDED.umbrella_code, updated_by = EXCLUDED.updated_by, row_version = platform.pack.row_version + 1
                      WHERE platform.pack.umbrella_code IS NULL AND EXCLUDED.umbrella_code IS NOT NULL
                    """, ct, ("code", p.GetProperty("code").GetString()!), ("name", p.GetProperty("name").GetString()!),
                    ("ver", p.GetProperty("installed_version").GetString()!), ("umbrella", (object?)umbrella ?? DBNull.Value), ("a", actor));
            }
        }

        var sensitive = root.GetProperty("sensitive_actions").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        string[] classic = ["view", "create", "edit", "approve", "sign", "close", "export", "administer"];
        // Run 3 R1a (M031): an area with its own verb list (area_actions) gets exactly those actions; the others the classic eight
        var areaActions = root.TryGetProperty("area_actions", out var aa)
            ? aa.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(e => e.GetString()!).ToArray())
            : new Dictionary<string, string[]>();
        foreach (var area in root.GetProperty("permission_areas").EnumerateArray().Select(e => e.GetString()!))
        {
            foreach (var action in areaActions.GetValueOrDefault(area) ?? classic)
            {
                await Exec(conn, """
                    INSERT INTO platform.permission (id, area, action, description, sensitive, created_by, updated_by)
                    VALUES (uuidv7(), @area, @action, @d, @s, @a, @a) ON CONFLICT (area, action) DO NOTHING
                    """, ct, ("area", area), ("action", action), ("d", $"{action.Replace('_', ' ')} {area.Replace('_', ' ')}"), ("s", sensitive.Contains(action)), ("a", actor));
            }
        }

        foreach (var t in root.GetProperty("notification_types").EnumerateArray())
        {
            await Exec(conn, """
                INSERT INTO platform.notification_type (id, code, name, default_channels, emergency, owner_module, created_by, updated_by)
                VALUES (uuidv7(), @code, @name, @ch, @em, @mod, @a, @a) ON CONFLICT (code) DO NOTHING
                """, ct, ("code", t.GetProperty("code").GetString()!), ("name", t.GetProperty("name").GetString()!),
                ("ch", t.GetProperty("channels").EnumerateArray().Select(e => e.GetString()!).ToArray()),
                ("em", t.GetProperty("emergency").GetBoolean()), ("mod", t.GetProperty("module").GetString()!), ("a", actor));
        }

        // Run 3 R1b (PEN-13): the shared registration call a pack uses; refuses a table that does not exist, registers nothing then
        await RegisterRecordTypesAsync(conn, root.GetProperty("record_types"), actor, ct);

        foreach (var set in root.GetProperty("rule_sets").EnumerateArray())
        {
            var name = set.GetProperty("name").GetString()!;
            var version = set.GetProperty("version").GetInt32();
            var from = DateOnly.Parse(set.GetProperty("effective_from").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            var citation = set.GetProperty("citation").GetString()!;
            await Exec(conn, """
                INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, created_by, updated_by)
                VALUES (NULL, uuidv7(), @name, @v, @c, @from, 'approved', @a, @a) ON CONFLICT (org_id, name, version) DO NOTHING
                """, ct, ("name", name), ("v", version), ("c", citation), ("from", from), ("a", actor));
            foreach (var v in set.GetProperty("values").EnumerateArray())
            {
                string kind;
                object num = DBNull.Value, b = DBNull.Value, json = DBNull.Value, text = DBNull.Value;
                if (v.TryGetProperty("number", out var n)) { kind = "number"; num = n.GetDecimal(); }
                else if (v.TryGetProperty("bool", out var bo)) { kind = "bool"; b = bo.GetBoolean(); }
                else if (v.TryGetProperty("text", out var tv)) { kind = "text"; text = tv.GetString()!; } // Run 9 R7 (PEN-51): clock.provider
                else { kind = "json"; json = v.GetProperty("json").GetRawText(); }
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, value_bool, value_json, value_text, unit, citation,
                      effective_from, created_by, updated_by)
                    SELECT NULL, uuidv7(), s.id, @key, @kind, @num, @b, @json, @text, @unit, @c, @from, @a, @a
                    FROM rules.rule_set s WHERE s.org_id IS NULL AND s.name = @name AND s.version = @v
                    ON CONFLICT (rule_set_id, rule_key, effective_from) DO NOTHING
                    """, conn);
                cmd.Parameters.AddWithValue("key", v.GetProperty("key").GetString()!);
                cmd.Parameters.AddWithValue("kind", kind);
                cmd.Parameters.Add(new NpgsqlParameter("num", NpgsqlDbType.Numeric) { Value = num });
                cmd.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Boolean) { Value = b });
                cmd.Parameters.Add(new NpgsqlParameter("json", NpgsqlDbType.Jsonb) { Value = json });
                cmd.Parameters.Add(new NpgsqlParameter("text", NpgsqlDbType.Text) { Value = text });
                cmd.Parameters.Add(new NpgsqlParameter("unit", NpgsqlDbType.Text) { Value = v.TryGetProperty("unit", out var u) ? u.GetString()! : DBNull.Value });
                cmd.Parameters.AddWithValue("c", citation);
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("a", actor);
                cmd.Parameters.AddWithValue("name", name);
                cmd.Parameters.AddWithValue("v", version);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await SeedRetentionDefaultsAsync(conn, root, actor, ct); // Run 3 R3a (M035, F44): platform default retention policies
        await SeedNotificationTemplatesAsync(conn, root, actor, ct);
        await SeedImportTemplatesAsync(conn, root, actor, ct); // R5a
        await tx.CommitAsync(ct);
    }

    private static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
