using System.Text.Json;
using Npgsql;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// Run 12 R1b (S26; spec R1 section 2.1; F533): the notification_types handler. A notification type is a platform row (platform.notification_type,
/// no org_id), registered by the owner-role loader at load time like a record type, never by a tenant switch: in-app by default, never an
/// emergency, owned by the pack. An existing code keeps its name, channels and owner. Run 13 R2 (M214, F1220, F1223): the audience role (a role
/// template code or a baseline role name; several separated by commas) and the template key are written on the type row (a later load sets them
/// on an existing row: ON CONFLICT DO UPDATE of those two columns only), so the role-holder resolver can address the notice.
/// </summary>
public sealed class NotificationTypesPackHandler : IPackContentHandler
{
    public string Key => "notification_types";

    public int Order => 70;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        foreach (var t in value.EnumerateArray())
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO platform.notification_type (id, code, name, default_channels, emergency, owner_module, audience_role, template_key, created_by, updated_by)
                VALUES (uuidv7(), @code, @name, ARRAY['in_app']::text[], false, @owner, @aud, @tpl, @a, @a)
                ON CONFLICT (code) DO UPDATE SET audience_role = coalesce(EXCLUDED.audience_role, platform.notification_type.audience_role),
                  template_key = coalesce(EXCLUDED.template_key, platform.notification_type.template_key),
                  row_version = platform.notification_type.row_version + 1
                WHERE (coalesce(EXCLUDED.audience_role, platform.notification_type.audience_role), coalesce(EXCLUDED.template_key, platform.notification_type.template_key))
                      IS DISTINCT FROM (platform.notification_type.audience_role, platform.notification_type.template_key)
                """, conn); // Run 13b R2 (found by HCF-07-AC2 on a cumulative file): a later content version re-states its types; an unchanged row is not
                            // rewritten, a changed one bumps its row_version (tg_bump_row_version refused the update before: registration_failed)
            cmd.Parameters.AddWithValue("code", t.GetProperty("code").GetString()!);
            cmd.Parameters.AddWithValue("name", t.GetProperty("label").GetString()!);
            cmd.Parameters.AddWithValue("owner", context.PackCode);
            cmd.Parameters.Add(new NpgsqlParameter("aud", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)Text(t, "audience_role")?.Trim() ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("tpl", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)Text(t, "template_key") ?? DBNull.Value });
            cmd.Parameters.AddWithValue("a", context.Actor);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
