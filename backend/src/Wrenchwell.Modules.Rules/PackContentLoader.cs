using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Rules.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Rules;

/// <summary>
/// Run 12 R1b (SAF-14, SAF-15; spec R1 section 2.3; Addendum S1, S2, S33; forks F523, F542, F546, F552): THE production pack loader. Both
/// entry points (a folder of shipped files; one signed import, installed mode only) go through the same steps for each file: verify (import
/// only), parse and validate everything (all problems at once, nothing written), then ONE transaction as ww_owner: an advisory lock on the pack
/// code, the idempotency check by (pack, version, SHA-256 of the exact bytes), the pack row, the content version (content and content_sha256),
/// the rule sets, the key handlers in their fixed order (notices, flag_definitions, document_kinds, record_types, record_layouts,
/// qualification_requirements, notification_types, role_templates, then later-round keys), and the legacy keys through
/// <see cref="SystemSeeder.RegisterPackContentAsync"/>. Any failure rolls back everything; the refusal is a platform job record written in its
/// own transaction (F555). The same version and the same bytes again are a no-op (no row, no event); the same version with other bytes is
/// refused pack_content_changed_in_place. No network access (S2).
/// </summary>
public sealed class PackContentLoader(DatabaseOptions db, IEnumerable<IPackContentHandler> handlers, IEnumerable<IPackManifestKeyDeclaration> declarations,
    ILogger<PackContentLoader> log) : IPackContentLoader
{
    private const int RefMax = 200;
    private const int DetailMax = 2000;

    private readonly IReadOnlyList<IPackContentHandler> _handlers = [.. handlers.OrderBy(h => h.Order).ThenBy(h => h.Key, StringComparer.Ordinal)];

    public PackManifestSchema Schema
    {
        get
        {
            var keys = new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal);
            foreach (var h in _handlers) keys.Add(h.Key);
            foreach (var d in declarations) keys.Add(d.Key);
            var handled = new HashSet<string>(PackManifestKeys.Existing, StringComparer.Ordinal);
            foreach (var h in _handlers) handled.Add(h.Key);
            return new PackManifestSchema(keys, handled);
        }
    }

    public async Task<PackLoadReport> LoadFolderAsync(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return new PackLoadReport([]);
        var outcomes = new List<PackFileOutcome>();
        foreach (var file in Directory.GetFiles(folder, "*.pack.json").Order(StringComparer.Ordinal))
        {
            outcomes.Add(await LoadAsync(Path.GetFileName(file), await File.ReadAllBytesAsync(file, ct), PackSource.Folder, null, ct));
        }

        return new PackLoadReport(outcomes);
    }

    public async Task<PackFileOutcome> ImportSignedAsync(PackImportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = Path.GetFileName(request.FilePath);
        var bytes = await File.ReadAllBytesAsync(request.FilePath, ct);
        var (code, version) = Identity(bytes);
        if (!File.Exists(request.SignatureFilePath))
        {
            var missing = new PackProblem(name, "signature", "No signature file was given with the pack file.");
            await RecordAsync(PackContentEvents.ImportRefused, "failed", name, code, version, $"{PackContentCodes.SignatureMissing}: {missing.Message}", ct);
            return new PackFileOutcome(name, code, version, PackFileOutcome.Refused, PackContentCodes.SignatureMissing, [missing], null);
        }

        var verdict = SignedPackVerifier.Verify(bytes, await File.ReadAllTextAsync(request.SignatureFilePath, ct), request.Keys, request.DeploymentMode);
        if (!verdict.Accepted)
        {
            var problem = new PackProblem(name, "signature", verdict.Message ?? verdict.Code ?? SignedPackVerifier.SignatureInvalid);
            await RecordAsync(PackContentEvents.ImportRefused, "failed", name, code, version, $"{verdict.Code}: {problem.Message}", ct);
            log.LogWarning("Signed pack import refused: {File} {Code}", name, verdict.Code);
            return new PackFileOutcome(name, code, version, PackFileOutcome.Refused, verdict.Code, [problem], null);
        }

        return await LoadAsync(name, bytes, PackSource.SignedImport, verdict.KeyId, ct);
    }

    // ------------------------------------------------------------------------------------------- one file

    private async Task<PackFileOutcome> LoadAsync(string name, byte[] bytes, PackSource source, string? keyId, CancellationToken ct)
    {
        var schema = Schema;
        var result = PackManifestValidator.Validate(name, bytes, schema, source);
        var problems = result.Problems.ToList();
        JsonDocument? doc = null;
        try
        {
            if (problems.Count == 0)
            {
                doc = JsonDocument.Parse(bytes);
                var content = doc.RootElement.GetProperty("content");
                foreach (var h in _handlers)
                {
                    if (content.TryGetProperty(h.Key, out var value)) problems.AddRange(h.Validate(name, h.Key, value));
                }
            }

            if (problems.Count > 0)
            {
                await RefuseAsync(name, result.PackCode, result.Version, PackContentCodes.Invalid, problems, ct);
                return new PackFileOutcome(name, result.PackCode, result.Version, PackFileOutcome.Refused, PackContentCodes.Invalid, problems, result.Sha256);
            }

            try
            {
                return await WriteAsync(name, doc!.RootElement, Encoding.UTF8.GetString(bytes), result, keyId, ct);
            }
            catch (PackContentRefusedException e)
            {
                var named = e.Problems.Count > 0 ? e.Problems : [new PackProblem(name, "file", e.Message)];
                await RefuseAsync(name, result.PackCode, result.Version, e.Code, named, ct);
                return new PackFileOutcome(name, result.PackCode, result.Version, PackFileOutcome.Refused, e.Code, named, result.Sha256);
            }
            catch (Exception e) when (e is InvalidOperationException or PostgresException or NpgsqlException or JsonException or FormatException or KeyNotFoundException
                                          or ArgumentException)
            {
                // the registration step failed after the content row insert (SAF-14 AC8): the whole load rolled back; only the refusal is recorded.
                // Run 12 Gate 4 (CSE-34, the F1035 sanitized-line standard): the file, the pack, the exception type and the SqlState only - never
                // the exception object or its message (a PostgresException Detail can carry key values). A duplicate content key (an
                // ArgumentException of the JSON object model) is refused like any other registration failure, never escaping the loader.
                log.LogWarning("Pack file {File} (pack {Pack}) refused at registration: {ExceptionType} {SqlState}", name, result.PackCode, e.GetType().Name,
                    (e as PostgresException)?.SqlState ?? "-");
                var named = new List<PackProblem> { new(name, "file", Sanitize(e)) };
                await RefuseAsync(name, result.PackCode, result.Version, PackContentCodes.RegistrationFailed, named, ct);
                return new PackFileOutcome(name, result.PackCode, result.Version, PackFileOutcome.Refused, PackContentCodes.RegistrationFailed, named, result.Sha256);
            }
        }
        finally
        {
            doc?.Dispose();
        }
    }

    private async Task<PackFileOutcome> WriteAsync(string name, JsonElement root, string text, PackManifestResult result, string? keyId, CancellationToken ct)
    {
        var pack = root.GetProperty("pack");
        var content = root.GetProperty("content");
        var code = result.PackCode!;
        var version = result.Version!;
        var sha = result.Sha256!;
        var actor = SystemActor.Id;
        var effectiveFrom = DateOnly.Parse(content.GetProperty("effectiveFrom").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-packs"));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // A1 concurrency: two loads of one pack wait for each other; the second then sees the first one's version (unchanged, never a crash)
        await ExecAsync(conn, "SELECT pg_advisory_xact_lock(hashtextextended('wrenchwell.pack:' || @c, 0))", ct, ("c", code));
        await using (var check = new NpgsqlCommand("""
            SELECT v.content_sha256 FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v
            """, conn))
        {
            check.Parameters.AddWithValue("c", code);
            check.Parameters.AddWithValue("v", version);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var stored = await reader.IsDBNullAsync(0, ct) ? null : reader.GetString(0);
                await reader.CloseAsync();
                // L4: the same bytes again (or a version loaded before hashes were taken) are a no-op; other bytes under the same version are refused
                if (stored is null || stored == sha)
                {
                    await tx.CommitAsync(ct);
                    return new PackFileOutcome(name, code, version, PackFileOutcome.Unchanged, null, [], sha);
                }

                throw new PackContentRefusedException(PackContentCodes.ChangedInPlace,
                    $"Pack {code} version {version} is already loaded with other content (SHA-256 {stored[..12]}); a change needs a new content version.",
                    [new PackProblem(name, "content.version", $"version {version} is already loaded with other content; give the change a new version")]);
            }
        }

        // Run 12 Gate 4 (CSE-21, Developer ruling F1063; legal hard stops): a later content version never weakens a legal-stop setting of the
        // pack's previous version (a legally required permit template's minimum wait, duration limit, early close and cancel signer; a
        // regulated clock's hard maximum and its action); the refusal names each setting and nothing of the file is stored
        await using (var prev = new NpgsqlCommand("""
            SELECT v.content::text FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id
            WHERE p.code = @c AND v.content IS NOT NULL ORDER BY v.effective_from DESC, v.created_at DESC LIMIT 1
            """, conn))
        {
            prev.Parameters.AddWithValue("c", code);
            if (await prev.ExecuteScalarAsync(ct) is string previous && PackLegalStops.Weakened(name, previous, content) is { Count: > 0 } weakened)
            {
                throw new PackContentRefusedException(PackLegalStops.Code,
                    $"Pack {code} version {version} weakens a legal stop of its previous version: {string.Join(", ", weakened.Select(w => w.Path))}.", weakened);
            }
        }

        var umbrella = pack.TryGetProperty("umbrella", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var packId = (Guid)(await ScalarAsync(conn, """
            INSERT INTO platform.pack (id, code, name, installed_version, status, umbrella_code, created_by, updated_by)
            VALUES (uuidv7(), @code, @name, @ver, 'installed', @umbrella, @a, @a)
            ON CONFLICT (code) DO UPDATE SET installed_version = EXCLUDED.installed_version, name = EXCLUDED.name,
              umbrella_code = coalesce(platform.pack.umbrella_code, EXCLUDED.umbrella_code), updated_by = EXCLUDED.updated_by, row_version = platform.pack.row_version + 1
            RETURNING id
            """, ct, ("code", code), ("name", pack.GetProperty("name").GetString()), ("ver", pack.GetProperty("version").GetString()), ("umbrella", umbrella), ("a", actor)))!;

        // the stored manifest keeps the flat shape the switch-on materializers read (content keys plus pack_code), F523
        var stored2 = (JsonNode.Parse(content.GetRawText()) as JsonObject)!;
        stored2["pack_code"] = code;
        if (keyId is not null) stored2["signed_key_id"] = keyId;
        var manifest = stored2.ToJsonString();
        var contentVersionId = (Guid)(await ScalarAsync(conn, """
            INSERT INTO platform.pack_content_version (id, pack_id, version, source_citation, effective_from, effective_to, released_on, status, contents_summary, content,
              content_sha256, created_by, updated_by)
            VALUES (uuidv7(), @p, @v, @c, @f, @t, @r, 'active', @s, @content::jsonb, @sha, @a, @a)
            RETURNING id
            """, ct, ("p", packId), ("v", version), ("c", content.GetProperty("citation").GetString()), ("f", effectiveFrom),
            ("t", content.TryGetProperty("effectiveTo", out var et) && et.ValueKind == JsonValueKind.String
                ? DateOnly.Parse(et.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : null),
            ("r", DateOnly.Parse(content.GetProperty("releasedOn").GetString()!, System.Globalization.CultureInfo.InvariantCulture)),
            ("s", content.GetProperty("summary").GetString()), ("content", manifest), ("sha", sha), ("a", actor)))!;

        if (content.TryGetProperty("ruleSets", out _)) await PackLoader.WriteRuleSetsAsync(conn, packId, PackLoader.ParseText(name, text).Content.RuleSets, actor, ct);

        var context = new PackApplyContext(conn, tx, name, code, packId, contentVersionId, version, effectiveFrom, actor);
        foreach (var h in _handlers)
        {
            if (content.TryGetProperty(h.Key, out var value)) await h.ApplyAsync(context, value, ct);
        }

        // the legacy keys (packet_required_items, attribute_definitions, transaction_types, the R3 signing keys): the same registration call as before,
        // now with a production caller; it finds the record types already registered and the content already stored (both no-ops)
        await SystemSeeder.RegisterPackContentAsync(conn, manifest, actor, ct);

        // Run 13 R1 (FL26, FLT-09 AC4): the loaded event names the content status the file states
        var contentStatus = content.TryGetProperty("contentStatus", out var cs) && cs.ValueKind == JsonValueKind.String ? cs.GetString() : null;
        var reference = Ref(name, code, version) + $" sha:{sha[..12]}" + (contentStatus is null ? string.Empty : $" content_status:{contentStatus}");
        await JobAsync(conn, PackContentEvents.ContentLoaded, "succeeded", reference, null, ct);
        if (keyId is not null) await JobAsync(conn, PackContentEvents.ImportImported, "succeeded", reference + $" key:{keyId}", null, ct);
        await tx.CommitAsync(ct);
        log.LogInformation("Pack content loaded: {Pack} version {Version}", code, version);
        return new PackFileOutcome(name, code, version, PackFileOutcome.Loaded, null, [], sha);
    }

    // ------------------------------------------------------------------------------------------- refusals and job records (L3)

    private Task RefuseAsync(string name, string? code, string? version, string refusal, IReadOnlyList<PackProblem> problems, CancellationToken ct)
    {
        log.LogWarning("Pack file {File} refused: {Code} ({Count} problem(s))", name, refusal, problems.Count);
        return RecordAsync(PackContentEvents.ContentRefused, "failed", name, code, version,
            refusal + ": " + string.Join(" | ", problems.Select(p => $"{p.Path} {p.Message}")), ct);
    }

    /// <summary>One platform job record in its own transaction (a refusal is kept although the load rolled back).</summary>
    private async Task RecordAsync(string kind, string status, string name, string? code, string? version, string detail, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-packs"));
        await conn.OpenAsync(ct);
        await JobAsync(conn, kind, status, Ref(name, code, version), detail, ct);
    }

    private static string Ref(string name, string? code, string? version) => $"pack:{code ?? "?"} version:{version ?? "?"} file:{name}";

    private static async Task JobAsync(NpgsqlConnection conn, string kind, string status, string reference, string? detail, CancellationToken ct) =>
        await ExecAsync(conn, """
            INSERT INTO platform.platform_job_record (id, job_kind, status, queued_at, started_at, finished_at, attempts, failure_detail, related_ref, created_by, updated_by)
            VALUES (uuidv7(), @kind, @status, now(), now(), now(), 1, @detail, @ref, @a, @a)
            """, ct, ("kind", kind), ("status", status), ("detail", detail is null ? null : Cut(detail, DetailMax)), ("ref", Cut(reference, RefMax)), ("a", SystemActor.Id));

    /// <summary>The pack code and content version of a file read leniently (to name a refused import), or nulls.</summary>
    private static (string? Code, string? Version) Identity(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var r = doc.RootElement;
            string? S(JsonElement o, string p, string n) => o.TryGetProperty(p, out var x) && x.ValueKind == JsonValueKind.Object && x.TryGetProperty(n, out var y)
                                                            && y.ValueKind == JsonValueKind.String ? y.GetString() : null;
            return (S(r, "pack", "code"), S(r, "content", "version"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";

    /// <summary>The refusal text of a failed registration: the message only (Npgsql messages carry no passwords; no stack, no connection string).</summary>
    private static string Sanitize(Exception e) => Cut(e is PostgresException pg ? $"{pg.SqlState} {pg.MessageText}" : e.Message, 1000);

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return await cmd.ExecuteScalarAsync(ct);
    }
}
