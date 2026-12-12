using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Wrenchwell.Data.Setup;

public static partial class SystemSeeder
{
    /// <summary>
    /// Installed CSV import templates (R5a, AST-08): platform.import_template, one row per kind and version. Idempotent
    /// through uq_import_template (target_kind, version); an installed version is never changed here (a new column set
    /// is a new version).
    /// </summary>
    private static async Task SeedImportTemplatesAsync(NpgsqlConnection conn, JsonElement root, Guid actor, CancellationToken ct)
    {
        if (!root.TryGetProperty("import_templates", out var templates)) return;
        foreach (var t in templates.EnumerateArray())
        {
            var kind = t.GetProperty("kind").GetString()!;
            var columns = t.GetProperty("columns").EnumerateArray()
                .Select(c => new { name = c[0].GetString()!, required = c[1].GetBoolean() }).ToList();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO platform.import_template (id, target_kind, version, columns_def, import_order, template_file_ref, created_by, updated_by)
                VALUES (uuidv7(), @kind, @v, @cols, @order, @ref, @a, @a) ON CONFLICT (target_kind, version) DO NOTHING
                """, conn);
            cmd.Parameters.AddWithValue("kind", kind);
            cmd.Parameters.AddWithValue("v", t.GetProperty("version").GetInt32());
            cmd.Parameters.Add(new NpgsqlParameter("cols", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(columns) });
            cmd.Parameters.AddWithValue("order", (short)t.GetProperty("order").GetInt32());
            cmd.Parameters.AddWithValue("ref", $"/api/v1/imports/templates/{kind}/csv");
            cmd.Parameters.AddWithValue("a", actor);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
