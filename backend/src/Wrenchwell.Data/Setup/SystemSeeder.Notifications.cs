using System.Text.Json;
using Npgsql;

namespace Wrenchwell.Data.Setup;

public static partial class SystemSeeder
{
    /// <summary>
    /// Platform default notification templates (org_id NULL, version 1) for every seeded notification type and channel
    /// (PLT-27, ref-ntf-templates). Organizations add their own override versions; the defaults are never changed here.
    /// Idempotent through uq_notification_template (NULLS NOT DISTINCT).
    /// </summary>
    private static async Task SeedNotificationTemplatesAsync(NpgsqlConnection conn, JsonElement root, Guid actor, CancellationToken ct)
    {
        if (!root.TryGetProperty("notification_templates", out var templates)) return;
        foreach (var t in templates.EnumerateArray())
        {
            foreach (var channel in t.GetProperty("channels").EnumerateArray().Select(c => c.GetString()!))
            {
                await Exec(conn, """
                    INSERT INTO app.notification_template (org_id, id, notification_type_id, channel, language, subject_template, body_template, version, active, created_by, updated_by)
                    SELECT NULL, uuidv7(), nt.id, @ch, 'en', @subject, @body, 1, true, @a, @a FROM platform.notification_type nt WHERE nt.code = @code
                    ON CONFLICT DO NOTHING
                    """, ct, ("ch", channel), ("subject", t.GetProperty("subject").GetString()!), ("body", t.GetProperty("body").GetString()!),
                    ("code", t.GetProperty("type").GetString()!), ("a", actor));
            }
        }
    }
}
