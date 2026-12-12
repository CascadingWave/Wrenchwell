using System.Text.Json;
using Npgsql;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 12 R1b (S7; spec R1 section 2.1; F513, F521): the flag_definitions handler. Each item becomes a platform.pack_flag_definition of the pack
/// (code globally unique, prefixed safety. by the Safety content; family_code; applies_to), written once (assets.packflag.provisioned job
/// record per new code). A code owned by another pack refuses the file pack_flag_code_taken. Every pack flag stays person-only through
/// ProtectedAttributeGuard (never by import, rule or AI).
/// </summary>
public sealed class FlagDefinitionsPackHandler : IPackContentHandler
{
    public string Key => "flag_definitions";

    public int Order => 20;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        var i = 0;
        foreach (var f in value.EnumerateArray())
        {
            var path = $"flag_definitions[{i++}]";
            var code = f.GetProperty("code").GetString()!;
            await using (var owner = new NpgsqlCommand("SELECT pack_id FROM platform.pack_flag_definition WHERE code = @c", conn))
            {
                owner.Parameters.AddWithValue("c", code);
                if (await owner.ExecuteScalarAsync(ct) is Guid other)
                {
                    if (other == context.PackId) continue; // already provisioned by this pack (an earlier content version): kept as it is
                    throw new PackContentRefusedException(PackFlagCodes.CodeTaken, $"Flag code {code} belongs to another pack.",
                        [new PackProblem(context.FileName, path + ".code", $"flag code {code} belongs to another pack")]);
                }
            }

            var label = f.GetProperty("label").GetString()!;
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO platform.pack_flag_definition (id, pack_id, code, name, meaning, source_citation, active, applies_to, family_code, created_by, updated_by)
                VALUES (uuidv7(), @p, @c, @n, @m, @cite, true, @applies, @family, @a, @a)
                """, conn))
            {
                insert.Parameters.AddWithValue("p", context.PackId);
                insert.Parameters.AddWithValue("c", code);
                insert.Parameters.AddWithValue("n", label);
                insert.Parameters.AddWithValue("m", f.TryGetProperty("meaning", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : label);
                insert.Parameters.AddWithValue("cite", (object?)(f.TryGetProperty("citation", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null) ?? DBNull.Value);
                insert.Parameters.AddWithValue("applies", f.GetProperty("applies_to").GetString()!);
                insert.Parameters.AddWithValue("family", (object?)(f.TryGetProperty("family", out var fam) && fam.ValueKind == JsonValueKind.String ? fam.GetString() : null) ?? DBNull.Value);
                insert.Parameters.AddWithValue("a", context.Actor);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await using var job = new NpgsqlCommand("""
                INSERT INTO platform.platform_job_record (id, job_kind, status, queued_at, started_at, finished_at, attempts, related_ref, created_by, updated_by)
                VALUES (uuidv7(), @kind, 'succeeded', now(), now(), now(), 1, @ref, @a, @a)
                """, conn);
            job.Parameters.AddWithValue("kind", PackFlagEvents.Provisioned);
            job.Parameters.AddWithValue("ref", $"pack_flag:{code} pack:{context.PackCode} version:{context.Version}");
            job.Parameters.AddWithValue("a", context.Actor);
            await job.ExecuteNonQueryAsync(ct);
        }
    }
}

/// <summary>
/// Run 14 R6 (REF-62, RR23): the flag_exclusive_groups handler. A group is content data of the pack version: a flag item names it with
/// exclusive_group, and the asset flag service refuses a second live flag of the same group on one asset (409 flag_family_conflict). Nothing
/// is written here (the group list may be empty: the shipped pressure classes, RR23).
/// </summary>
public sealed class FlagExclusiveGroupsPackHandler : IPackContentHandler
{
    public string Key => "flag_exclusive_groups";

    public int Order => 19;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 12 R1b (S6; spec R1 section 2.1; F517): the document_kinds handler. The kinds are content data of the pack version (read by the
/// procedure library from the content version in force: approval_required, regulated, signature meaning, retraining); the document type
/// config list value of an organization is materialized by the procedure slice when the pack is switched on. Nothing else is written here.
/// </summary>
public sealed class DocumentKindsPackHandler : IPackContentHandler
{
    public string Key => "document_kinds";

    public int Order => 30;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
