using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Wrenchwell.Data.Setup;

public static partial class SystemSeeder
{
    /// <summary>The platform log kind written once per newly registered record type (PEN-13-AC2, R1b contract 5).</summary>
    public const string RecordTypeRegisteredKind = "records.recordtype.registered";

    // the trigger events of rules.record_type (record_type_trigger_event_check, M006); M035 widens only the policy column
    // (retention_policy.trigger_event gains spam_marked), so a record type still names one of these
    private static readonly HashSet<string> TriggerEvents = ["created", "closed", "cancelled", "retired", "left_control", "deactivated", "superseded"];

    /// <summary>
    /// The shared record type registration call (Run 3 R1b, PEN-13; Addendum D17): the system seed's record_types and any
    /// pack register retention record types through this one method, so a registered type gets retention, legal hold, purge
    /// guard and export from the core with no type-specific code. Each entry uses the system-seed.json keys: code, name,
    /// module, table, event, purge, optional regulated (default false), optional follows and follows_column (a child whose
    /// retention follows its parent record).
    /// <para>Every entry is checked before anything is written: a table that does not exist, a follower column that the
    /// table does not have, an unknown parent or trigger event refuses the whole call with a message naming the problem,
    /// and nothing is registered (PEN-13-AC4). Idempotent: an existing code is left unchanged (ON CONFLICT DO NOTHING).</para>
    /// <para>The catalog is platform data without an organization, so a registration is not a tenant audit event: each
    /// newly inserted type writes one platform.platform_job_record row (job_kind records.recordtype.registered, status
    /// succeeded, related_ref record_type:&lt;code&gt;), the platform's record of system work done without an operator.</para>
    /// Runs on the caller's connection (and its transaction when one is open; the system seed opens one) as ww_owner.
    /// </summary>
    /// <returns>The number of record types newly registered.</returns>
    public static Task<int> RegisterRecordTypesAsync(NpgsqlConnection conn, JsonElement recordTypes, Guid actor, CancellationToken ct = default) =>
        RegisterRecordTypesAsync(conn, recordTypes, actor, null, null, ct);

    /// <summary>
    /// Run 9 R2 (PEN-13, PEN-15, PEN-16, AM-12; fork K511): the same call for a pack's record types. An entry may also carry pack_code, fields_schema
    /// (array), status_list (array of {code, label, closing}), signature_level (simple or part11) and a retention object; the retention object
    /// writes the type's pack_default policy (org_id null, version 1: period, basis, citation, effective date, the source floor and the anchor
    /// columns) once. Everything is checked before anything is written.
    /// </summary>
    private static async Task<int> RegisterRecordTypesAsync(NpgsqlConnection conn, JsonElement recordTypes, Guid actor, string? defaultPack, Guid? contentVersionId,
        CancellationToken ct)
    {
        if (recordTypes.ValueKind != JsonValueKind.Array) throw new ArgumentException("record types must be a JSON array", nameof(recordTypes));
        var entries = recordTypes.EnumerateArray().Select(Parse).ToList();

        // ---- validate everything first: nothing is written when any entry is refused
        var problems = new List<string>();
        var inCall = entries.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (!CodePattern().IsMatch(e.Code)) problems.Add($"record type code '{e.Code}' is not a lower-case code of at most 60 characters");
            if (!TriggerEvents.Contains(e.Event)) problems.Add($"record type '{e.Code}' names an unknown trigger event '{e.Event}'");
            if (!TablePattern().IsMatch(e.Table))
            {
                problems.Add($"record type '{e.Code}' names table {e.Table}, which is not a schema-qualified table name");
                continue;
            }

            if (!await ScalarAsync<bool>(conn, "SELECT to_regclass(@t) IS NOT NULL", ct, ("t", e.Table)))
            {
                problems.Add($"record type '{e.Code}' names table {e.Table}, which does not exist");
                continue;
            }

            if (e.Follows is null) continue;
            if (!inCall.Contains(e.Follows) && !await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM rules.record_type WHERE code = @c)", ct, ("c", e.Follows)))
            {
                problems.Add($"record type '{e.Code}' ({e.Table}) follows '{e.Follows}', which is not a registered record type");
            }

            if (e.FollowsColumn is null)
            {
                problems.Add($"record type '{e.Code}' ({e.Table}) follows '{e.Follows}' but names no follows_column");
            }
            else if (!await ScalarAsync<bool>(conn, """
                SELECT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass(@t) AND attname = @c AND attnum > 0 AND NOT attisdropped)
                """, ct, ("t", e.Table), ("c", e.FollowsColumn)))
            {
                problems.Add($"record type '{e.Code}' names follows_column {e.FollowsColumn}, which table {e.Table} does not have");
            }
        }

        foreach (var e in entries) problems.AddRange(PackProblems(e));
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Record type registration refused, nothing was registered: " + string.Join("; ", problems) + ".");
        }

        // ---- register: parents first, then the children that follow them
        var registered = 0;
        foreach (var e in entries.OrderBy(e => e.Follows is null ? 0 : 1))
        {
            var pack = e.PackCode ?? (e.FieldsSchema is null && e.StatusList is null ? null : defaultPack);
            var id = await ScalarAsync<Guid?>(conn, """
                INSERT INTO rules.record_type (id, code, name, owning_module, table_name, trigger_event, follows_record_type_id, follows_column,
                  retention_governed, purge_supported, regulated, description, fields_schema, status_list, signature_level, pack_code, audit_reads, created_by, updated_by)
                VALUES (uuidv7(), @code, @name, @mod, @tbl, @ev, (SELECT id FROM rules.record_type WHERE code = @follows), @fcol,
                  true, @purge, @reg, @desc, @fields::jsonb, @statuses::jsonb, @level, @pack, @reads, @a, @a) ON CONFLICT (code) DO NOTHING
                RETURNING id
                """, ct, ("code", e.Code), ("name", e.Name), ("mod", e.Module), ("tbl", e.Table), ("ev", e.Event),
                ("follows", (object?)e.Follows ?? DBNull.Value), ("fcol", (object?)e.FollowsColumn ?? DBNull.Value),
                ("purge", e.Purge), ("reg", e.Regulated), ("desc", $"{e.Name} records ({e.Table})"),
                ("fields", (object?)e.FieldsSchema ?? DBNull.Value), ("statuses", (object?)e.StatusList ?? DBNull.Value), ("level", (object?)e.SignatureLevel ?? DBNull.Value),
                ("pack", (object?)pack ?? DBNull.Value), ("reads", e.AuditReads), ("a", actor));
            if (e.Retention is { } retention) await RegisterPackDefaultPolicyAsync(conn, e, retention, contentVersionId, actor, ct);
            if (id is null) continue; // already registered: unchanged

            registered++;
            await Exec(conn, """
                INSERT INTO platform.platform_job_record (id, job_kind, status, queued_at, started_at, finished_at, attempts, related_ref, created_by, updated_by)
                VALUES (uuidv7(), @kind, 'succeeded', now(), now(), now(), 1, @ref, @a, @a)
                """, ct, ("kind", RecordTypeRegisteredKind), ("ref", $"record_type:{e.Code}"), ("a", actor));
        }

        return registered;
    }

    /// <summary>
    /// Run 12 R1b (F523): the pack loader's record_types handler registers a pack's record types through this same call, on the loader's
    /// connection and transaction, naming the pack and the content version (the pack_default policy version 1 of a new type carries it).
    /// </summary>
    public static Task<int> RegisterPackRecordTypesAsync(NpgsqlConnection conn, JsonElement recordTypes, Guid actor, string packCode, Guid contentVersionId,
        CancellationToken ct = default) =>
        RegisterRecordTypesAsync(conn, recordTypes, actor, packCode, contentVersionId, ct);

    /// <summary>The same call with the record types as JSON text (a pack manifest fragment).</summary>
    public static async Task<int> RegisterRecordTypesAsync(NpgsqlConnection conn, string recordTypesJson, Guid actor, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(recordTypesJson);
        return await RegisterRecordTypesAsync(conn, doc.RootElement, actor, ct);
    }

    private sealed record RecordTypeEntry(string Code, string Name, string Module, string Table, string Event, bool Purge, bool Regulated, string? Follows, string? FollowsColumn,
        string? PackCode = null, string? FieldsSchema = null, string? StatusList = null, string? SignatureLevel = null, JsonElement? Retention = null,
        bool AuditReads = false);

    private static RecordTypeEntry Parse(JsonElement t)
    {
        static string Req(JsonElement t, string key) =>
            t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!
                : throw new InvalidOperationException($"Record type registration refused, nothing was registered: an entry has no '{key}' ({t.GetRawText()}).");
        static string? Opt(JsonElement t, string key) => t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Flag(JsonElement t, string key) => t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
        static string? Raw(JsonElement t, string key) => t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetRawText() : null;
        return new RecordTypeEntry(Req(t, "code"), Req(t, "name"), Req(t, "module"), Req(t, "table"), Req(t, "event"), Flag(t, "purge"), Flag(t, "regulated"),
            Opt(t, "follows"), Opt(t, "follows_column"), Opt(t, "pack_code"), Raw(t, "fields_schema"), Raw(t, "status_list"), Opt(t, "signature_level"),
            t.TryGetProperty("retention", out var r) && r.ValueKind == JsonValueKind.Object ? r.Clone() : null,
            Flag(t, "audit_reads")); // Run 12 R6 (M130, SAF-65 AC3): the type's detail reads by anyone but the creator are audited
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is null or DBNull ? default! : (T)result;
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,59}$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z_][a-z0-9_]*\\.[a-z_][a-z0-9_]*$")]
    private static partial Regex TablePattern();
}
