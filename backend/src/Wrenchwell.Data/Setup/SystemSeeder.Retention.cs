using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Wrenchwell.Data.Setup;

public static partial class SystemSeeder
{
    /// <summary>
    /// Run 3 R3a (M035, fork F44; Functional Spec Requests v1 sections 8.4 and 12, ruling R-10): the platform default
    /// retention policies of system-seed.json retention_defaults (org_id null, scope platform_default, version 1), so every
    /// organization, new or existing, has them without a per-organization step. The period is the number of the named rule
    /// (period_rule) of the seed's rule_sets, so the policy and the rule cannot disagree at seed time. Idempotent: a record
    /// type that already has a platform default version 1 is left unchanged (the policy table is append-only; a change is a
    /// new version). Runs after the record types and as ww_owner (policy ww_owner_system: org_id null rows only).
    /// </summary>
    private static async Task SeedRetentionDefaultsAsync(NpgsqlConnection conn, JsonElement root, Guid actor, CancellationToken ct)
    {
        if (!root.TryGetProperty("retention_defaults", out var defaults)) return;
        var rules = root.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray())
            .Where(v => v.TryGetProperty("number", out _))
            .GroupBy(v => v.GetProperty("key").GetString()!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().GetProperty("number").GetDecimal(), StringComparer.Ordinal);
        foreach (var d in defaults.EnumerateArray())
        {
            var rule = d.GetProperty("period_rule").GetString()!;
            if (!rules.TryGetValue(rule, out var period) || period < 1 || period != decimal.Truncate(period))
            {
                throw new InvalidOperationException($"retention default for {d.GetProperty("record_type").GetString()} names rule {rule}, which is not a whole positive number in rule_sets");
            }

            await Exec(conn, """
                INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version,
                  effective_from, scope, anchor_kind, anchor_event, created_by, updated_by)
                SELECT NULL, uuidv7(), t.id, @period, @unit, @ev, @basis, @cite, 1, @from, 'platform_default', 'own_event', @anchor, @a, @a
                FROM rules.record_type t
                WHERE t.code = @type
                  AND NOT EXISTS (SELECT 1 FROM rules.retention_policy p WHERE p.org_id IS NULL AND p.record_type_id = t.id AND p.scope = 'platform_default' AND p.version = 1)
                """, ct, ("period", (int)period), ("unit", d.GetProperty("period_unit").GetString()!), ("ev", d.GetProperty("trigger_event").GetString()!),
                ("basis", d.GetProperty("basis").GetString()!), ("cite", d.GetProperty("citation").GetString()!),
                ("from", DateOnly.Parse("2026-01-01", CultureInfo.InvariantCulture)),
                ("anchor", d.TryGetProperty("anchor_event", out var an) ? an.GetString() : null), ("type", d.GetProperty("record_type").GetString()!), ("a", actor));
        }
    }
}
