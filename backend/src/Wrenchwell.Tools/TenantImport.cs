using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// tenant-import --org &lt;code&gt; --from &lt;folder&gt; [--admin-email &lt;e&gt; --admin-password-file &lt;path&gt;] (PLT-41 AC2, PLT-46 AC5):
/// loads one organization's complete export (written by tenant-export) into a CLEAN database of the same release,
/// keeping the organization's ids so its audit chain verifies unchanged.
/// Order: SHA256SUMS of the folder, then every entry of the zip against the export manifest (any mismatch: nothing is
/// applied); kind, schema version, chain result at export and the source's applied migrations must equal the target's
/// (otherwise refused with a version message); the organization must not exist in the target. Then, in ONE database
/// transaction as the superuser with replication-role triggers off (rows go in exactly as exported, foreign keys checked
/// afterwards by a full orphan query): the registry row, every table's rows of that organization (installation-wide
/// reference ids are mapped by natural key through globals.json), and the stored files written under the file root
/// with their SHA-256 checked against the file rows. Any failure rolls the transaction back and removes the files this
/// run wrote, so an interrupted import leaves nothing half applied. After the commit the import is written to the
/// organization's own audit trail (organization.imported) and the chain is verified.
/// Authentication material is never in an export (A7), so: sessions, second factors, recovery codes and reset requests
/// are not imported; every password is replaced by a value that matches nothing and must_change is set (users use
/// password reset); token hashes of invitations, API keys and badges are replaced by random values (re-issue them);
/// the mail server secret is cleared. --admin-email with --admin-password-file sets a password for one active
/// administrator so the organization can be entered; the change is audited.
/// </summary>
public static class TenantImport
{
    public const string Format = "wrenchwell-tenant-export/1";
    public const string Redacted = "[redacted]";
    private const string NeverMatches = "AA=="; // decodes to one zero byte: ASP.NET Core's verifier answers "failed", never throws

    /// <summary>Tables whose rows carry live authentication material that an export does not contain.</summary>
    public static readonly string[] SkippedTables = ["app.session", "app.mfa_factor", "app.recovery_code", "app.password_reset_request"];

    public sealed record GlobalKey(string Table, string KeySql, string? Where);

    /// <summary>Installation-wide rows referenced by organization rows; their ids differ per installation, their natural keys do not.</summary>
    public static readonly GlobalKey[] GlobalKeys =
    [
        new("rules.record_type", "t.code", null),
        new("platform.permission", "t.area || '.' || t.action", null),
        new("platform.notification_type", "t.code", null),
        new("platform.pack", "t.code", null),
        new("platform.pack_content_version", "(SELECT p.code FROM platform.pack p WHERE p.id = t.pack_id) || '@' || t.version", null),
        new("platform.pack_flag_definition", "t.code", null),
        new("platform.import_template", "t.target_kind || '@' || t.version", null),
        new("rules.rule_set", "t.name || '@' || t.version", "t.org_id IS NULL"),
        // Run 13 R3 (M217): a platform policy is keyed by its clock slot and class filter too (each slot numbers its own versions)
        new("rules.retention_policy", "(SELECT r.code FROM rules.record_type r WHERE r.id = t.record_type_id) || '@' || t.scope || '@' || t.clock_slot || '@' || coalesce(t.applies_to_class_code, '') || '@' || t.version",
            "t.org_id IS NULL"),
        new("app.notification_template",
            "(SELECT n.code FROM platform.notification_type n WHERE n.id = t.notification_type_id) || '@' || t.channel || '@' || t.language || '@' || t.version", "t.org_id IS NULL"),
    ];

    /// <summary>id -> key (byId) or key -> id for one global table.</summary>
    public static async Task<Dictionary<string, string>> GlobalMapAsync(NpgsqlConnection conn, GlobalKey g, bool byId, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var sql = $"SELECT t.id::text, {g.KeySql} FROM {g.Table} t" + (g.Where is null ? string.Empty : " WHERE " + g.Where);
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r.IsDBNull(1)) continue;
            if (byId) map[r.GetString(0)] = r.GetString(1);
            else map[r.GetString(1)] = r.GetString(0);
        }

        return map;
    }

    public static async Task<int> RunAsync(IServiceProvider root, IConfiguration config, DatabaseOptions dbo, string[] args, CancellationToken ct = default)
    {
        const string cmd = "tenant-import";
        var code = Cli.Req(args, "--org", cmd).Trim().ToLowerInvariant();
        var from = Path.GetFullPath(Cli.Req(args, "--from", cmd));
        var adminEmail = Cli.Opt(args, "--admin-email")?.Trim().ToLowerInvariant();
        var adminPwFile = Cli.Opt(args, "--admin-password-file");
        if ((adminEmail is null) != (adminPwFile is null)) throw new InvalidOperationException("--admin-email and --admin-password-file go together.");
        // Run 18 R2 (E1b, F1965): stored files go through the configured store (Local, AzureBlob or S3), same key and hash checks
        var store = root.GetRequiredService<IFileStore>();
        var started = DateTimeOffset.UtcNow;

        // 1. folder checksums, then every zip entry against the export manifest
        var sumsPath = Path.Combine(from, "SHA256SUMS");
        if (!File.Exists(sumsPath)) throw new InvalidOperationException("The export folder has no SHA256SUMS file.");
        foreach (var line in (await File.ReadAllLinesAsync(sumsPath, ct)).Where(l => l.Trim().Length > 0))
        {
            var parts = line.Split("  ", 2);
            if (parts.Length != 2) throw new InvalidOperationException("SHA256SUMS has an unreadable line.");
            var file = Path.GetFullPath(Path.Combine(from, parts[1].Trim()));
            if (Path.GetDirectoryName(file) != from.TrimEnd(Path.DirectorySeparatorChar)) throw new InvalidOperationException("SHA256SUMS names a file outside the export folder.");
            if (!File.Exists(file) || await Cli.Sha256FileAsync(file, ct) != parts[0]) throw new InvalidOperationException($"Checksum mismatch: {parts[1].Trim()}. Nothing was applied.");
        }

        var org = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(from, "organization.json"), ct))!.AsObject();
        var globals = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(await File.ReadAllTextAsync(Path.Combine(from, "globals.json"), ct))!;
        if ((string?)org["format"] != Format) throw new InvalidOperationException("organization.json is not a Wrenchwell tenant export of a known format.");
        if ((string?)org["code"] != code) throw new InvalidOperationException($"The export is of organization {(string?)org["code"]}, not {code}.");
        var orgId = Guid.Parse((string)org["id"]!);
        using var zip = ZipFile.OpenRead(Path.Combine(from, (string)org["zip"]!));
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            await using var s = e.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct);
            entries[e.FullName] = ms.ToArray();
        }

        var manifest = JsonNode.Parse(entries.TryGetValue("manifest.json", out var mb) ? mb : throw new InvalidOperationException("The zip has no manifest.json."))!.AsObject();
        var expected = manifest["files"]!.AsObject();
        var mismatches = expected.Where(kv => !entries.TryGetValue(kv.Key, out var b) || Cli.Sha256Hex(b) != (string?)kv.Value).Select(kv => kv.Key).ToList();
        mismatches.AddRange(entries.Keys.Where(k => k != "manifest.json" && !expected.ContainsKey(k)));
        if (mismatches.Count > 0) throw new InvalidOperationException($"The export does not match its manifest ({mismatches.Count} entries, first {mismatches[0]}). Nothing was applied.");
        if ((string?)manifest["kind"] != ExportKinds.TenantFull) throw new InvalidOperationException("Only a complete organization export can be imported.");
        if ((string?)manifest["schema_version"] != ExportService.SchemaVersion) throw new InvalidOperationException($"Export schema version {(string?)manifest["schema_version"]} is not {ExportService.SchemaVersion}; use the release that produced it.");
        if (Guid.Parse((string)manifest["organization_id"]!) != orgId) throw new InvalidOperationException("organization.json and the export manifest name different organizations.");
        var chainAtExport = (string?)manifest["audit_chain"]?["result"];
        if (chainAtExport != "intact") throw new InvalidOperationException($"The audit chain was {chainAtExport ?? "not verified"} at export; an export with a broken chain is not imported.");
        Console.WriteLine($"tenant-import: checksums ok ({expected.Count} zip entries, SHA256SUMS), manifest {(string?)manifest["manifest_id"]}, chain intact at export");

        await using var conn = new NpgsqlConnection(dbo.SuperConnectionString(dbo.RequireName(), "wrenchwell-tenant-import"));
        await conn.OpenAsync(ct);

        // 2. version: the target's applied migrations must equal the source's
        var sourceMigrations = org["migrations"]!.AsArray().Select(n => (string)n!).ToList();
        var targetMigrations = new List<string>();
        await using (var c = new NpgsqlCommand("SELECT \"MigrationId\" FROM platform.__ef_migrations_history ORDER BY \"MigrationId\"", conn))
        await using (var r = await c.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) targetMigrations.Add(r.GetString(0));
        }

        if (!sourceMigrations.SequenceEqual(targetMigrations))
        {
            throw new InvalidOperationException($"Version mismatch: the export was taken at migration {sourceMigrations.LastOrDefault() ?? "none"}, this database is at {targetMigrations.LastOrDefault() ?? "none"}. Nothing was applied.");
        }

        var written = new List<string>();
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            if (await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM platform.organization WHERE id = @id OR code = @code", ct, ("id", orgId), ("code", code)) > 0)
            {
                throw new InvalidOperationException("The organization already exists in this database; the import only goes into a database without it.");
            }

            await ExecAsync(conn, tx, "SET LOCAL session_replication_role = replica", ct);
            await ExecAsync(conn, tx, """
                INSERT INTO platform.organization (id, code, name, status, deployment_mode, default_time_zone, default_language, default_currency, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @code, @name, 'active', @mode, @zone, @lang, @cur, @created, @sys, now(), @sys)
                """, ct, ("id", orgId), ("code", code), ("name", (string)org["name"]!), ("mode", (string)org["deployment_mode"]!), ("zone", (string)org["default_time_zone"]!),
                ("lang", (string)org["default_language"]!), ("cur", (string)org["default_currency"]!), ("created", DateTimeOffset.Parse((string)org["created_at"]!, System.Globalization.CultureInfo.InvariantCulture)),
                ("sys", SystemActor.Id));

            // global id maps: source id -> natural key -> target id
            var remap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var g in GlobalKeys)
            {
                var target = await GlobalMapAsync(conn, g, byId: false, ct, tx);
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (id, key) in globals.GetValueOrDefault(g.Table) ?? [])
                {
                    if (target.TryGetValue(key, out var tid)) map[id] = tid;
                }

                remap[g.Table] = map;
            }

            var fks = await ForeignKeysAsync(conn, tx, ct);
            var columns = await ColumnsAsync(conn, tx, ct);
            var manifestId = (string)manifest["manifest_id"]!;
            var counts = new List<(string Table, int InFile, int Imported)>();
            var credentialsReset = 0;
            foreach (var (name, bytes) in entries.Where(e => e.Key.StartsWith("data/", StringComparison.Ordinal) && e.Key.EndsWith(".jsonl", StringComparison.Ordinal)).OrderBy(e => e.Key))
            {
                var table = name["data/".Length..^".jsonl".Length];
                var lines = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (SkippedTables.Contains(table)) { counts.Add((table, lines.Length, 0)); continue; }
                if (!columns.TryGetValue(table, out var cols)) throw new InvalidOperationException($"The export has table {table}, which this release does not have.");
                var refs = fks.Where(f => f.Table == table && f.Columns.Length == 1 && remap.ContainsKey(f.RefTable)).ToList();
                var rows = new JsonArray();
                foreach (var line in lines)
                {
                    var o = JsonNode.Parse(line)!.AsObject();
                    if ((string?)o["org_id"] != orgId.ToString()) continue; // installation-wide rows the application could read are not the organization's
                    foreach (var (key, value) in o.ToList())
                    {
                        if (!cols.TryGetValue(key, out var col)) throw new InvalidOperationException($"Column {table}.{key} is not in this release.");
                        if (value is JsonValue v && v.TryGetValue<string>(out var s) && s == Redacted)
                        {
                            o[key] = col.Nullable ? null : col.Type == "bytea" ? "\\x" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)) : col.Type == "ARRAY" ? new JsonArray() : NeverMatches;
                        }
                    }

                    foreach (var f in refs)
                    {
                        if ((string?)o[f.Columns[0]] is { } src && remap[f.RefTable].TryGetValue(src, out var mapped)) o[f.Columns[0]] = mapped;
                    }

                    if (table == "app.credential")
                    {
                        o["password_verifier"] = NeverMatches;
                        o["previous_verifiers"] = new JsonArray();
                        o["must_change"] = true;
                        o["failed_attempts"] = 0;
                        o["locked_until"] = null;
                        credentialsReset++;
                    }

                    // Run 4 R7 (K143, PLT-61 AC4, spec 6.8): automation rules arrive DISABLED (an enabled rule becomes disabled; its versions and
                    // audit history, the change log, are imported as they are), so nothing runs in the target until a person enables it again
                    if (table == "app.automation_rule" && (string?)o["state"] == "enabled") o["state"] = "disabled";

                    // Run 17 R4 (S17-14 follow-on, F1937): the export leaves out token hashes and protected secrets, so the rows that held them are
                    // made consistent here: a webhook subscription without its signing secret arrives REVOKED (a person registers it again; the
                    // secret never leaves the source), and a request contact's confirm or status link without its hash loses its expiry (the
                    // requester asks for a new link); nothing else of the row changes
                    if (table == "app.webhook_subscription" && o["secret_protected"] is null && (string?)o["state"] != "revoked")
                    {
                        o["state"] = "revoked";
                        o["paused_reason"] = null;
                        o["revoked_at"] = manifest["completed_at"]?.DeepClone();
                        o["revoked_by"] = Wrenchwell.SharedKernel.SystemActor.Id.ToString(); // Run 17 Gate 4 (G4-4): the import revoked it, not the subscription's creator
                        o["revoke_reason"] = "Tenant import: the signing secret is not exported; register the subscription again.";
                    }

                    if (table == "app.request_contact")
                    {
                        if (o["confirm_token_hash"] is null) o["confirm_token_expires_at"] = null;
                        if (o["status_token_hash"] is null) o["status_token_expires_at"] = null;
                    }

                    // the export's own job and manifest were still running when the data was read: record their final state
                    if (table == "app.background_job_record" && (string?)o["related_id"] == manifestId) { o["status"] = "succeeded"; o["finished_at"] = manifest["completed_at"]?.DeepClone(); }
                    if (table == "audit.export_manifest" && (string?)o["id"] == manifestId)
                    {
                        o["completed_at"] = manifest["completed_at"]?.DeepClone();
                        o["row_count"] = manifest["row_count"]?.DeepClone();
                        o["file_count"] = expected.Count; // entries hashed in the manifest, as the export service counts them
                    }

                    rows.Add(o);
                }

                if (rows.Count > 0)
                {
                    var insertCols = string.Join(", ", cols.Values.Where(c => !c.Generated).Select(c => Quote(c.Name)));
                    await using var ins = new NpgsqlCommand($"INSERT INTO {table} ({insertCols}) SELECT {insertCols} FROM jsonb_populate_recordset(NULL::{table}, @rows)", conn, tx);
                    ins.Parameters.Add(new NpgsqlParameter("rows", NpgsqlDbType.Jsonb) { Value = rows.ToJsonString() });
                    var n = await ins.ExecuteNonQueryAsync(ct);
                    counts.Add((table, lines.Length, n));
                }
                else
                {
                    counts.Add((table, lines.Length, 0));
                }
            }

            // 3. foreign keys of every imported row resolve (the triggers were off while loading)
            var orphans = new List<string>();
            foreach (var f in fks.Where(f => columns.TryGetValue(f.Table, out var tc) && tc.ContainsKey("org_id") && !SkippedTables.Contains(f.Table)))
            {
                var notNull = string.Join(" AND ", f.Columns.Select(c => $"s.{Quote(c)} IS NOT NULL"));
                var match = string.Join(" AND ", f.Columns.Zip(f.RefColumns).Select(p => $"d.{Quote(p.Second)} = s.{Quote(p.First)}"));
                var n = await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM {f.Table} s WHERE s.org_id = @org AND {notNull} AND NOT EXISTS (SELECT 1 FROM {f.RefTable} d WHERE {match})", ct, ("org", orgId));
                if (n > 0) orphans.Add($"{f.Name} ({n})");
            }

            if (orphans.Count > 0) throw new InvalidOperationException($"{orphans.Count} reference(s) do not resolve after loading: {string.Join(", ", orphans.Take(10))}. Nothing was applied.");

            // 4. stored files, checked against their rows
            var fileRows = new List<(string Id, string Key, string Sha, string Name)>();
            await using (var c = new NpgsqlCommand("SELECT id::text, storage_key, sha256, original_name FROM app.file_object WHERE org_id = @org AND status = 'stored'", conn, tx))
            {
                c.Parameters.AddWithValue("org", orgId);
                await using var r = await c.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) fileRows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            }

            var missing = 0;
            foreach (var f in fileRows)
            {
                var entry = entries.Keys.FirstOrDefault(k => k.StartsWith($"files/{f.Id}_", StringComparison.Ordinal));
                if (entry is null) { missing++; continue; }
                var content = entries[entry];
                if (Cli.Sha256Hex(content) != f.Sha) throw new InvalidOperationException($"File {f.Id} does not match its recorded SHA-256. Nothing was applied.");
                StorageKey.Validate(f.Key);
                if (!f.Key.StartsWith(orgId.ToString("D") + "/", StringComparison.Ordinal)) throw new InvalidOperationException("A storage key does not belong to this organization.");
                if (await store.ExistsAsync(f.Key, ct)) throw new InvalidOperationException("A file already exists at a storage key of this organization; the file store is not clean for it.");
                await store.PutAsync(f.Key, content, ct);
                written.Add(f.Key);
            }

            if (adminEmail is not null)
            {
                var password = DatabaseOptions.ReadSecretFile(adminPwFile!);
                if (password.Length < 12) throw new InvalidOperationException("The administrator password file must hold at least 12 characters.");
                var verifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(new object(), password);
                var n = await ExecAsync(conn, tx, """
                    UPDATE app.credential c SET password_verifier = @v, password_set_at = now(), must_change = true
                    FROM app.app_user u
                    WHERE c.org_id = @org AND u.org_id = c.org_id AND u.id = c.user_id AND u.email_normalized = @e AND u.status = 'active'
                      AND EXISTS (SELECT 1 FROM app.role_assignment ra JOIN app.role_permission rp ON rp.org_id = ra.org_id AND rp.role_id = ra.role_id
                                  JOIN platform.permission p ON p.id = rp.permission_id
                                  WHERE ra.org_id = u.org_id AND ra.user_id = u.id AND ra.effective_to IS NULL AND rp.effective_to IS NULL AND p.area = 'users' AND p.action = 'administer')
                    """, ct, ("v", verifier), ("org", orgId), ("e", adminEmail));
                if (n != 1) throw new InvalidOperationException("--admin-email does not name one active administrator with a password in the export. Nothing was applied.");
            }

            await tx.CommitAsync(ct);
            var total = counts.Sum(c => c.Imported);
            foreach (var (t, inFile, imported) in counts) Console.WriteLine($"tenant-import: {t} {imported} of {inFile} row(s){(SkippedTables.Contains(t) ? " (not imported: authentication material)" : inFile != imported ? " (others are installation-wide rows)" : string.Empty)}");
            Console.WriteLine($"tenant-import: {total} rows, {written.Count} files written, {missing} file rows without content in the export, {credentialsReset} passwords replaced (must change)");

            // 5. the import is an event of the organization's own chain, then the chain is verified
            var uow = root.GetRequiredService<IUnitOfWork>();
            await uow.RunAsync(orgId, async sp =>
            {
                Cli.SystemJob(sp, cmd);
                var audit = sp.GetRequiredService<IAuditWriter>();
                await audit.WriteAsync(new AuditEntry("organization.imported", "organization", orgId, null, new
                {
                    source_manifest = manifestId, rows = total, files = written.Count, chain_at_export = chainAtExport, skipped_tables = SkippedTables,
                    passwords_replaced_count = credentialsReset, started_at = started,
                }, "Imported from a complete organization export (Wrenchwell.Tools tenant-import)"), ct);
                if (adminEmail is not null)
                {
                    var userId = await sp.GetRequiredService<AppDbContext>().Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.app_user WHERE email_normalized = {adminEmail}").SingleAsync(ct);
                    await audit.WriteAsync(new AuditEntry("security.import_admin_password_set", "app_user", userId, null, new { must_change = true },
                        "Password set from a file by tenant-import so the imported organization can be entered"), ct);
                }

                return 0;
            }, ct);
            return await AuditVerify.RunAsync(root, ["--org", code], ct);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            // compensate the stored files this failed import wrote (the only other caller of IFileStore.DeleteAsync, F1965); Gate 4 (CSE-C-10):
            // a failed delete never stops the others and never replaces the import's own error (it is reported beside it)
            var left = new List<string>();
            foreach (var key in written)
            {
                try { await store.DeleteAsync(key, CancellationToken.None); }
                catch (Exception) { left.Add(key); }
            }

            if (left.Count > 0) Console.Error.WriteLine($"tenant-import: {left.Count} stored file(s) of this failed import could not be removed: {string.Join(", ", left.Take(20))}");
            throw;
        }
    }

    private sealed record Fk(string Name, string Table, string[] Columns, string RefTable, string[] RefColumns);

    private sealed record Col(string Name, string Type, bool Nullable, bool Generated);

    private static async Task<List<Fk>> ForeignKeysAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        const string sql = """
            SELECT c.conname, c.conrelid::regclass::text, c.confrelid::regclass::text,
                   ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.n ORDER BY k.o),
                   ARRAY(SELECT a.attname::text FROM unnest(c.confkey) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = k.n ORDER BY k.o)
            FROM pg_constraint c JOIN pg_namespace s ON s.oid = c.connamespace
            WHERE c.contype = 'f' AND c.conparentid = 0 AND s.nspname IN ('app', 'platform', 'rules', 'audit')
            """;
        var list = new List<Fk>();
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(new Fk(r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(3), r.GetString(2), r.GetFieldValue<string[]>(4)));
        return list;
    }

    private static async Task<Dictionary<string, Dictionary<string, Col>>> ColumnsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        const string sql = """
            SELECT table_schema || '.' || table_name, column_name, data_type, is_nullable = 'YES', is_generated = 'ALWAYS'
            FROM information_schema.columns WHERE table_schema IN ('app', 'platform', 'rules', 'audit') ORDER BY table_schema, table_name, ordinal_position
            """;
        var map = new Dictionary<string, Dictionary<string, Col>>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (!map.TryGetValue(r.GetString(0), out var cols)) map[r.GetString(0)] = cols = new Dictionary<string, Col>(StringComparer.Ordinal);
            cols[r.GetString(1)] = new Col(r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4));
        }

        return map;
    }

    private static string Quote(string ident) => "\"" + ident.Replace("\"", "\"\"") + "\"";

    private static async Task<int> ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
