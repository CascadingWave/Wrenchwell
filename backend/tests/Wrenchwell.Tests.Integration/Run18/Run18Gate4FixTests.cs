using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 Gate 4 fix loop (Compliance/Security findings), integration layer. QA, red first; the Developer fixes afterwards.
/// G4-C1  files-restore never writes the content of a file whose row says retention cleared it (content_cleared_at set).
/// G4-C2  files-restore accepts the Local backup.sh tar form (tar -C dir -cf - .): entries "./{org}/..." are written under "{org}/...".
/// G4-C6  backup-get refuses a SHA256SUMS with an unparsable line, a copied file SHA256SUMS does not list, and a listed name with "../".
/// G4-B1  bootstrap-verify fails when a role other than ww_owner holds ww_owner with INHERIT or SET (an ADMIN-only grant, the managed
///        bootstrap administrator's state, stays a pass).
/// G4-B5  bootstrap-verify reads PUBLIC table grants from the catalog (pg_class.relacl), so a PUBLIC grant made by a grantor ww_owner does
///        not hold (invisible to information_schema.role_table_grants) is found.
/// G4-B4  (regression guard, green before and after) after bootstrap-managed each product role still signs in with its plain password and
///        PostgreSQL holds a SCRAM-SHA-256 verifier whose keys are those of the password (the same math as the unit test's helper check).
/// G4-A2  with Web:TrustedProxies a CIDR network, a loopback peer is NOT trusted (the obsolete KnownNetworks default 127.0.0.0/8 is cleared
///        too): its X-Forwarded-For is ignored (observed as the PLT-19 audit address, as in Run18RoundR3ForwardedTests).
/// Safety (F1959): the real ww_* roles are never altered by hand. Throwaway roles are ww_r18nc_&lt;stamp&gt; / ww_r18_mgd_&lt;stamp&gt;; throwaway
/// databases are wrenchwell_20261208_run18_test_g4*; all dropped in finally. Bootstrap re-states the ww_* roles with the SAME password files
/// (as every fixture start does). Data and credentials are synthetic; nothing is printed.
/// </summary>
public sealed class Run18Gate4FixTests(TestDatabase fx)
{
    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    private static string Lines(DatabaseVerifyReport r) =>
        string.Join("; ", r.Lines.Select(l => $"{(l.Pass ? "PASS" : "FAIL")} {l.Check} {l.Subject} {l.Detail}"));

    private static bool Names(VerifyLine l, string what) =>
        (l.Check + " " + l.Subject + " " + l.Detail).Contains(what, StringComparison.OrdinalIgnoreCase);

    // =========================================================================================== G4-C1 / G4-C2 files-restore

    [Fact] // G4-C1: a tar entry whose file row has content_cleared_at set (retention cleared it) is never written back; a refusal names the key and "cleared"; the other entry is written
    public async Task G4_C1_GivenEntryOfRetentionClearedFile_WhenRestored_ThenNotWrittenAndNamedCleared()
    {
        var source = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(source);
        var clearedBytes = Text($"R18 G4 C1 cleared {Guid.NewGuid()} (synthetic)");
        var keptBytes = Text($"R18 G4 C1 kept {Guid.NewGuid()} (synthetic)");
        var (_, clearedKey) = await R18R2.StoreFileAsync(fx, root, fx.Alpha.OrgId, "r18g4-c1-cleared.txt", clearedBytes);
        var (_, keptKey) = await R18R2.StoreFileAsync(fx, root, fx.Alpha.OrgId, "r18g4-c1-kept.txt", keptBytes);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal(1, await Sql.ExecAsync(super,
                "UPDATE app.file_object SET content_cleared_at = now(), row_version = row_version + 1 WHERE storage_key = @k", ("k", clearedKey)));
        }

        // a tar that still holds the cleared file's bytes (an archive taken before retention cleared it)
        var tar = Path.Combine(R18R2.Scratch("g4-c1"), "files.tar");
        await R18R2.WriteTarAsync(tar, new Dictionary<string, byte[]>(StringComparer.Ordinal) { [clearedKey] = clearedBytes, [keptKey] = keptBytes });

        var target = StoreCase.Create(StoreCase.Memory);
        await using var targetRoot = R18R2.Services(target);
        (int Written, int Skipped)? result = null;
        Exception? refused = null;
        try
        {
            result = await StorageMaintenance.RestoreFilesAsync(targetRoot, tar);
        }
        catch (Exception ex) when (ex is not NotImplementedException)
        {
            refused = ex;
        }

        Assert.True(target.ReadFile(clearedKey) is null, "the content of a retention-cleared file is never written back by files-restore");
        Assert.Equal(keptBytes, target.ReadFile(keptKey));
        if (refused is not null)
        {
            Assert.True(refused.Message.Contains(clearedKey, StringComparison.Ordinal) && refused.Message.Contains("cleared", StringComparison.OrdinalIgnoreCase),
                $"the refusal names the key and says it was cleared: {refused.Message}");
        }
        else
        {
            Assert.Equal(1, result!.Value.Written); // only the kept entry
        }
    }

    [Fact] // G4-C2: the Local backup.sh tar form (tar -C files -cf - .) names entries "./{org}/2026/12/{id}" with "./" directory entries; files-restore writes them under "{org}/2026/12/{id}"
    public async Task G4_C2_GivenDotSlashTarEntries_WhenRestored_ThenWrittenUnderTheKey()
    {
        var source = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(source);
        var bytes = Text($"R18 G4 C2 {Guid.NewGuid()} (synthetic)");
        var (_, key) = await R18R2.StoreFileAsync(fx, root, fx.Alpha.OrgId, "r18g4-c2.txt", bytes);
        var tar = Path.Combine(R18R2.Scratch("g4-c2"), "files.tar");
        await using (var fs = File.Create(tar))
        await using (var writer = new TarWriter(fs, TarEntryFormat.Pax))
        {
            var parts = key.Split('/');
            var dir = ".";
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "./"));
            foreach (var p in parts[..^1])
            {
                dir += "/" + p;
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, dir + "/"));
            }

            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "./" + key) { DataStream = new MemoryStream(bytes) });
        }

        var target = StoreCase.Create(StoreCase.Memory);
        await using var targetRoot = R18R2.Services(target);
        (int Written, int Skipped) result;
        try
        {
            result = await StorageMaintenance.RestoreFilesAsync(targetRoot, tar);
        }
        catch (InvalidDataException ex)
        {
            Assert.Fail($"a \"./\"-prefixed entry of the Local backup tar is restored, not refused: {ex.Message}");
            return;
        }

        Assert.Equal((1, 0), (result.Written, result.Skipped));
        Assert.Equal(new[] { key }, target.FileKeys);
        Assert.Equal(bytes, target.ReadFile(key));
    }

    // =========================================================================================== G4-C6 backup-get

    public static TheoryData<string> BadSums => new() { "unparsable line", "file not listed", "listed name with ../" };

    [Theory] // G4-C6: backup-get refuses (InvalidDataException naming the problem) a SHA256SUMS with an unparsable line, a copied file SHA256SUMS does not list, and a listed "../" name
    [MemberData(nameof(BadSums))]
    public async Task G4_C6_GivenBadSums_WhenBackupGet_ThenRefusedNamingProblem(string problem)
    {
        var target = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(target);
        var name = $"wrenchwell-backup-g4r18-{Guid.NewGuid():N}";
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["database.dump"] = RandomNumberGenerator.GetBytes(2048),
            ["files.tar"] = Text("a synthetic files archive " + Guid.NewGuid()),
        };
        var sums = new StringBuilder();
        foreach (var (f, b) in files.OrderBy(f => f.Key, StringComparer.Ordinal)) sums.Append($"{R18R2.Sha(b)}  {f}\n");
        var parent = R18R2.Scratch("g4-c6");
        string expect;
        switch (problem)
        {
            case "unparsable line":
                sums.Append("this line is not a checksum line\n");
                expect = "SHA256SUMS";
                break;
            case "file not listed":
                files["extra.bin"] = Text("an object in the backup folder that SHA256SUMS does not list");
                expect = "extra.bin";
                break;
            default:
                // a file OUTSIDE the backup folder (beside it, under the parent) whose hash the sums name through "../"
                var outside = Text("a file outside the backup folder " + Guid.NewGuid());
                await File.WriteAllBytesAsync(Path.Combine(parent, "escape.bin"), outside);
                sums.Append($"{R18R2.Sha(outside)}  ../escape.bin\n");
                expect = "escape.bin";
                break;
        }

        foreach (var (f, b) in files) target.PlantBackup($"{name}/{f}", b);
        target.PlantBackup($"{name}/SHA256SUMS", Text(sums.ToString()));

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.GetBackupAsync(root, name, parent), $"backup-get with {problem}");
        Assert.True(ex is InvalidDataException, $"{problem}: an InvalidDataException, got {ex.GetType().Name}: {ex.Message}");
        Assert.Contains(expect, ex.Message, StringComparison.Ordinal);
    }

    // =========================================================================================== throwaway databases (B1, B4, B5)

    private DatabaseOptions Copy(string name) => new()
    {
        Host = fx.Db.Host, Port = fx.Db.Port, Name = name, MaxPoolSize = 5,
        AppUser = fx.Db.AppUser, AppPasswordFile = fx.Db.AppPasswordFile,
        OperatorUser = fx.Db.OperatorUser, OperatorPasswordFile = fx.Db.OperatorPasswordFile,
        OwnerUser = fx.Db.OwnerUser, OwnerPasswordFile = fx.Db.OwnerPasswordFile,
        SuperUser = fx.Db.SuperUser, SuperPasswordFile = fx.Db.SuperPasswordFile,
        SslMode = fx.Db.SslMode, RootCertificateFile = fx.Db.RootCertificateFile,
    };

    /// <summary>A throwaway database installed the normal way: superuser bootstrap, migrate, seed (the roles keep their password files).</summary>
    private async Task<DatabaseOptions> InstalledThrowawayAsync(string name)
    {
        var db = Copy(R18.ThrowawayDatabase(name));
        await DatabaseSetup.BootstrapAsync(db, createDatabase: true);
        await DatabaseSetup.MigrateAsync(db);
        await SystemSeeder.SeedAsync(db);
        return db;
    }

    private async Task<NpgsqlConnection> SuperInAsync(string database)
    {
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fx.Db.SuperConnectionString(database, "wrenchwell-tests-r18g4")) { Pooling = false }.ConnectionString);
        await c.OpenAsync();
        return c;
    }

    private static async Task DropAsync(NpgsqlConnection super, string? dbName, params string[] roles)
    {
        NpgsqlConnection.ClearAllPools();
        if (dbName is not null) await Sql.ExecAsync(super, $"DROP DATABASE IF EXISTS {R18.ThrowawayDatabase(dbName)} WITH (FORCE)");
        foreach (var r in roles) await Sql.ExecAsync(super, $"DROP ROLE IF EXISTS {R18.ThrowawayRole(r)}");
    }

    private static async Task SafetyNetAsync(NpgsqlConnection super)
    {
        string[] real = ["ww_owner", "ww_app", "ww_operator", "ww_reporting"];
        var bad = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_roles WHERE rolname = ANY(@r) AND (rolsuper OR rolbypassrls)", ("r", real));
        Assert.True(bad == 0, "a ww_* role is superuser or BYPASSRLS after the test - restore it by hand and investigate");
    }

    // =========================================================================================== G4-B1 ww_owner membership

    [Fact] // G4-B1: a throwaway login role granted ww_owner WITH INHERIT (and, separately, WITH SET) makes bootstrap-verify FAIL on a line naming the role and ww_owner; an ADMIN-only grant (no INHERIT, no SET) stays a pass
    public async Task G4_B1_GivenRoleHoldingOwnerWithInheritOrSet_WhenVerified_ThenFailedNamingRoleAndOwner()
    {
        var stamp = R18.Stamp();
        var dbName = "wrenchwell_20261208_run18_test_g4b1" + stamp;
        var member = R18.ThrowawayRole("ww_r18nc_" + stamp);
        var adminOnly = R18.ThrowawayRole("ww_r18nc_" + stamp + "_adm");
        await using var super = await R18.SuperPostgresAsync(fx);
        try
        {
            var db = await InstalledThrowawayAsync(dbName);
            var clean = await DatabaseVerify.VerifyAsync(db, null, CancellationToken.None);
            Assert.True(clean.Passed, "control: the freshly installed throwaway database passes verify: " + Lines(clean));

            await Sql.ExecAsync(super, $"CREATE ROLE {member} LOGIN");
            await Sql.ExecAsync(super, $"CREATE ROLE {adminOnly} NOLOGIN");

            // control: the managed bootstrap administrator's state (ADMIN, no INHERIT, no SET) is not a finding
            await Sql.ExecAsync(super, $"GRANT ww_owner TO {adminOnly} WITH ADMIN TRUE, INHERIT FALSE, SET FALSE");
            var admin = await DatabaseVerify.VerifyAsync(db, null, CancellationToken.None);
            Assert.True(admin.Passed, "control: an ADMIN-only membership in ww_owner (no INHERIT, no SET) passes: " + Lines(admin));

            foreach (var (how, grant) in new[] { ("INHERIT", "INHERIT TRUE, SET FALSE"), ("SET", "INHERIT FALSE, SET TRUE") })
            {
                await Sql.ExecAsync(super, $"GRANT ww_owner TO {member} WITH {grant}");
                try
                {
                    var report = await DatabaseVerify.VerifyAsync(db, null, CancellationToken.None);
                    Assert.False(report.Passed, $"a role holding ww_owner WITH {how} fails verify: " + Lines(report));
                    Assert.True(report.Lines.Any(l => !l.Pass && Names(l, member) && Names(l, "ww_owner")),
                        $"a failing line names {member} and ww_owner (WITH {how}): " + Lines(report));
                }
                finally
                {
                    await Sql.ExecAsync(super, $"REVOKE ww_owner FROM {member}");
                }
            }
        }
        finally
        {
            if (await Sql.ScalarAsync<bool>(super, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @a)", ("a", adminOnly)))
            {
                await Sql.ExecAsync(super, $"REVOKE ww_owner FROM {adminOnly}");
            }

            await DropAsync(super, dbName, member, adminOnly);
            await SafetyNetAsync(super);
        }
    }

    // =========================================================================================== G4-B5 PUBLIC grants from the catalog

    [Fact] // G4-B5: SELECT on an app table granted TO PUBLIC by a grantor ww_owner does not hold (a throwaway role WITH GRANT OPTION) is found by verify (catalog relacl, grantee 0), naming the table
    public async Task G4_B5_GivenPublicGrantByOtherGrantor_WhenVerified_ThenFailedNamingTable()
    {
        var stamp = R18.Stamp();
        var dbName = "wrenchwell_20261208_run18_test_g4b5" + stamp;
        var grantor = R18.ThrowawayRole("ww_r18nc_" + stamp + "_g");
        await using var super = await R18.SuperPostgresAsync(fx);
        try
        {
            var db = await InstalledThrowawayAsync(dbName);
            var clean = await DatabaseVerify.VerifyAsync(db, null, CancellationToken.None);
            Assert.True(clean.Passed, "control: the freshly installed throwaway database passes verify: " + Lines(clean));

            await Sql.ExecAsync(super, $"CREATE ROLE {grantor} NOLOGIN");
            await using (var inDb = await SuperInAsync(dbName))
            {
                await Sql.ExecAsync(inDb, $"GRANT USAGE ON SCHEMA app TO {grantor}");
                await Sql.ExecAsync(inDb, $"GRANT SELECT ON app.file_object TO {grantor} WITH GRANT OPTION");
                await Sql.ExecAsync(inDb, $"SET ROLE {grantor}");
                await Sql.ExecAsync(inDb, "GRANT SELECT ON app.file_object TO PUBLIC");
                await Sql.ExecAsync(inDb, "RESET ROLE");
                Assert.True(await Sql.ScalarAsync<bool>(inDb,
                    "SELECT EXISTS (SELECT 1 FROM pg_class c, aclexplode(c.relacl) a WHERE c.oid = 'app.file_object'::regclass AND a.grantee = 0 AND a.privilege_type = 'SELECT')"),
                    "setup: the catalog holds the PUBLIC grant");
            }

            var report = await DatabaseVerify.VerifyAsync(db, null, CancellationToken.None);
            Assert.False(report.Passed, "a PUBLIC table grant fails verify, whoever granted it: " + Lines(report));
            Assert.True(report.Lines.Any(l => !l.Pass && Names(l, "file_object")), "a failing line names app.file_object: " + Lines(report));
        }
        finally
        {
            await DropAsync(super, dbName, grantor);
            await SafetyNetAsync(super);
        }
    }

    // =========================================================================================== G4-B4 SCRAM verifier (regression guard)

    private static (byte[] Stored, byte[] Server) ScramKeys(string password, byte[] salt, int iterations)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return (SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8.ToArray())), HMACSHA256.HashData(salted, "Server Key"u8.ToArray()));
    }

    private static bool VerifierMatches(string? v, string password)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v ?? string.Empty, @"^SCRAM-SHA-256\$(\d+):([A-Za-z0-9+/=]+)\$([A-Za-z0-9+/=]+):([A-Za-z0-9+/=]+)$");
        if (!m.Success) return false;
        var (stored, server) = ScramKeys(password, Convert.FromBase64String(m.Groups[2].Value), int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        return Convert.ToBase64String(stored) == m.Groups[3].Value && Convert.ToBase64String(server) == m.Groups[4].Value;
    }

    [Fact] // G4-B4 (guard): after bootstrap-managed by a restricted admin, ww_owner, ww_app and ww_operator sign in with their plain passwords and PostgreSQL stores a SCRAM-SHA-256 verifier of exactly that password
    public async Task G4_B4_GivenBootstrapManaged_WhenRolesSignIn_ThenPlainPasswordsWorkAndScramVerifiersStored()
    {
        var stamp = R18.Stamp();
        var admin = R18.ThrowawayRole("ww_r18_mgd_" + stamp + "_g4");
        var dbName = R18.ThrowawayDatabase("wrenchwell_20261208_run18_test_g4b4" + stamp);
        var adminPassword = R18.RandomPassword();
        var folder = Path.Combine(TestEnvironment.QaScratch, "r18-mgd");
        Directory.CreateDirectory(folder);
        var passwordFile = Path.Combine(folder, stamp + "-g4.pw");
        await File.WriteAllTextAsync(passwordFile, adminPassword);
        var roles = new Dictionary<string, string>
        {
            ["ww_owner"] = DatabaseOptions.ReadSecretFile(fx.Db.OwnerPasswordFile!),
            ["ww_app"] = DatabaseOptions.ReadSecretFile(fx.Db.AppPasswordFile!),
            ["ww_operator"] = DatabaseOptions.ReadSecretFile(fx.Db.OperatorPasswordFile!),
        };
        var signInFailed = false;
        await using var super = await R18.SuperPostgresAsync(fx);
        try
        {
            await Sql.ExecAsync(super, $"CREATE ROLE {admin} LOGIN CREATEROLE CREATEDB NOSUPERUSER NOBYPASSRLS PASSWORD '{adminPassword}'");
            await Sql.ExecAsync(super, $"GRANT ww_owner, ww_app, ww_operator, ww_reporting TO {admin} WITH ADMIN TRUE, INHERIT FALSE, SET FALSE");
            var mgd = Copy(dbName);
            mgd.SuperUser = "ww_r18_no_superuser";
            mgd.SuperPasswordFile = null; // never used: a fallback to the superuser fails loudly
            mgd.AdminUser = admin;
            mgd.AdminPasswordFile = passwordFile;

            await DatabaseSetup.BootstrapManagedAsync(mgd, createDatabase: true, CancellationToken.None);

            foreach (var (role, password) in roles)
            {
                try
                {
                    await using var c = await R18.LoginAsync(fx, role, password, dbName);
                    Assert.Equal(role, await Sql.ScalarAsync<string>(c, "SELECT current_user::text"));
                }
                catch (Exception ex) when (ex is NpgsqlException)
                {
                    signInFailed = true;
                    Assert.Fail($"{role} signs in with its plain password after bootstrap-managed ({ex.GetType().Name})");
                }

                var stored = await Sql.ScalarAsync<string?>(super, "SELECT rolpassword FROM pg_authid WHERE rolname = @r", ("r", role));
                Assert.True(VerifierMatches(stored, password), $"{role}: PostgreSQL holds a SCRAM-SHA-256 verifier of its password file's value");
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            if (signInFailed)
            {
                // safety net: put the real roles' passwords back (same values as their files) so no other test or run is locked out
                foreach (var (role, password) in roles) await Sql.ExecAsync(super, $"ALTER ROLE {role} PASSWORD '{password}'");
            }

            await Sql.ExecAsync(super, $"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)");
            if (await Sql.ScalarAsync<bool>(super, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @a)", ("a", admin)))
            {
                foreach (var row in await Sql.RowsAsync(super, """
                    SELECT quote_ident(r.rolname) || '|' || quote_ident(m.rolname) FROM pg_auth_members a
                    JOIN pg_roles r ON r.oid = a.roleid JOIN pg_roles m ON m.oid = a.member
                    WHERE a.grantor = @a::regrole AND a.member <> @a::regrole
                    """, ("a", admin)))
                {
                    var p = row.Split('|');
                    await Sql.ExecAsync(super, $"REVOKE {p[0]} FROM {p[1]} GRANTED BY {admin} CASCADE");
                }

                await Sql.ExecAsync(super, $"DROP ROLE IF EXISTS {admin}");
            }

            File.Delete(passwordFile);
            await SafetyNetAsync(super);
        }
    }

    // =========================================================================================== G4-A2 loopback peer not trusted

    private sealed class RemoteIpFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    [Fact] // G4-A2: Web:TrustedProxies = 10.20.0.0/23 only; a request from the loopback peer 127.0.0.1 with X-Forwarded-For 203.0.113.9 -> the header is ignored (the audited address is 127.0.0.1)
    public async Task G4_A2_GivenCidrTrustedOnly_WhenLoopbackPeerSendsForwardedFor_ThenHeaderIgnored()
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WW_Web__TrustedProxies")), "WW_Web__TrustedProxies is not set in the test process");
        _ = fx.Api;
        await using var host = fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:TrustedProxies", "10.20.0.0/23");
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, RemoteIpFilter>());
        });

        var o = await R2.OrgAsync(fx, "r18g4-a2");
        var adminClient = await fx.AdminAsync(o);
        var email = $"fwd.g4a2.{Guid.NewGuid():N}"[..30] + $"@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Fwd Tester", email, BaselineRoles.Technician);
        await R2.OkJsonAsync(await adminClient.PostAsync($"/api/v1/users/{user}/ip-ranges", new { range = "192.0.2.0/24", description = "R18 G4 A2" }));

        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = "127.0.0.1";
        c.Headers["X-Forwarded-For"] = "203.0.113.9";
        var res = await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode); // outside the allow-list either way: the generic refusal
        var seen = await fx.AsAppAsync(o.Org.OrgId, conn => Sql.RowsAsync(conn,
            "SELECT coalesce(new_value->>'address', 'null') FROM audit.audit_event WHERE action = 'security.sign_in_ip_denied' AND entity_id = @u", ("u", user)));
        Assert.True(seen.Count == 1, $"exactly one ip-denied audit row (found {seen.Count}: {string.Join(", ", seen)})");
        Assert.True(seen[0] != "203.0.113.9", "a loopback peer outside Web:TrustedProxies is not trusted: its X-Forwarded-For is ignored (the obsolete KnownNetworks default 127.0.0.0/8 must be cleared too)");
        Assert.Equal("127.0.0.1", seen[0]);
    }
}
