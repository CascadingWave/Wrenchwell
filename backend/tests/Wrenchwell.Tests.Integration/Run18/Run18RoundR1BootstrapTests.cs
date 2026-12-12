using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R1 FX18-8, FX18-9, FX18-10 (F1958, F1959, F1960): bootstrap-managed and bootstrap-verify. QA, red first.
/// Roles are cluster-wide on the shared container (F1959): these tests NEVER alter ww_owner, ww_app, ww_operator or ww_reporting. They create
/// throwaway roles ww_r18nc_&lt;stamp&gt; and ww_r18_mgd_&lt;stamp&gt; and a throwaway database wrenchwell_20261208_run18_test_mgd&lt;stamp&gt;, all dropped
/// in finally. The managed admin's password is random, written to a file under the QA scratch folder, never printed, and the file is deleted.
/// The managed run uses a copy of the fixture's settings WITHOUT a superuser password file, so any step that silently falls back to the
/// superuser fails loudly. No unforced table is ever created in the shared fixture database (the unforced-table control lives in the
/// throwaway database).
/// Red reason today: DatabaseSetup.BootstrapManagedAsync and DatabaseVerify.VerifyAsync throw NotImplementedException.
/// </summary>
public sealed class Run18RoundR1BootstrapTests(TestDatabase fx)
{
    private static readonly string[] AppRoles = ["ww_owner", "ww_app", "ww_operator", "ww_reporting"];

    private static string Lines(DatabaseVerifyReport r) =>
        string.Join("; ", r.Lines.Select(l => $"{(l.Pass ? "PASS" : "FAIL")} {l.Check} {l.Subject} {l.Detail}"));

    private static bool Names(VerifyLine l, string what) =>
        (l.Check + " " + l.Subject + " " + l.Detail).Contains(what, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------------------------------- FX18-9 on the fixture database

    [Fact] // FX18-9 AC1: bootstrap-verify on the fixture database (installed by the superuser bootstrap) passes, with a line for each of the four roles and a table-class line
    public async Task FX18_9_AC1_GivenFixtureDatabase_WhenVerified_ThenPassedWithRoleAndTableLines()
    {
        var report = await DatabaseVerify.VerifyAsync(fx.Db, null, CancellationToken.None);
        Assert.True(report.Passed, "verify passes on the fixture database: " + Lines(report));
        foreach (var role in AppRoles) Assert.True(report.Lines.Any(l => Names(l, role)), $"a line for {role}: " + Lines(report));
        Assert.True(report.Lines.Any(l => Names(l, "table")), "a table-class line: " + Lines(report));
    }

    [Fact] // FX18-9 NC (F1959): a throwaway role created BYPASSRLS by the superuser and passed as an extra role makes verify FAIL on a line naming that role
    public async Task FX18_9_NC_GivenBypassRlsRole_WhenVerifiedAsExtraRole_ThenFailedNamingRole()
    {
        var role = R18.ThrowawayRole("ww_r18nc_" + R18.Stamp());
        await using var super = await R18.SuperPostgresAsync(fx);
        try
        {
            await Sql.ExecAsync(super, $"CREATE ROLE {role} NOLOGIN BYPASSRLS");
            var report = await DatabaseVerify.VerifyAsync(fx.Db, [role], CancellationToken.None);
            Assert.False(report.Passed, "a BYPASSRLS role fails verify: " + Lines(report));
            Assert.True(report.Lines.Any(l => !l.Pass && Names(l, role)), "the failing line names the role: " + Lines(report));
        }
        finally
        {
            await Sql.ExecAsync(super, $"DROP ROLE IF EXISTS {role}");
        }
    }

    // ------------------------------------------------------------------------------------------- FX18-8 / FX18-10 restricted admin

    [Fact] // FX18-8 / FX18-10 (F1958, F1960): a restricted admin (CREATEROLE CREATEDB, not superuser, not BYPASSRLS) is refused SUPERUSER and BYPASSRLS; holding ADMIN on the ww_* roles it runs bootstrap-managed, migrate, seed and verify (PASS) on a throwaway database; the roles stay non-superuser and non-bypass, the database belongs to ww_owner and the admin keeps no SET membership in ww_owner. FX18-9 NC: an organization-style table with RLS enabled but not forced (created in that throwaway database) makes verify FAIL naming it
    public async Task FX18_10_AC1_GivenRestrictedAdmin_WhenBootstrapManagedMigrateSeedVerify_ThenPassedAndUnforcedTableFails()
    {
        var stamp = R18.Stamp();
        var admin = R18.ThrowawayRole("ww_r18_mgd_" + stamp);
        var probeSuper = R18.ThrowawayRole("ww_r18_mgd_" + stamp + "_su");
        var probeBypass = R18.ThrowawayRole("ww_r18_mgd_" + stamp + "_br");
        var dbName = R18.ThrowawayDatabase("wrenchwell_20261208_run18_test_mgd" + stamp);
        var ncTable = "r18_nc_" + stamp;
        var password = R18.RandomPassword();
        var folder = Path.Combine(TestEnvironment.QaScratch, "r18-mgd");
        Directory.CreateDirectory(folder);
        var passwordFile = Path.Combine(folder, stamp + ".pw");
        await File.WriteAllTextAsync(passwordFile, password);

        await using var super = await R18.SuperPostgresAsync(fx);
        try
        {
            await Sql.ExecAsync(super, $"CREATE ROLE {admin} LOGIN CREATEROLE CREATEDB NOSUPERUSER NOBYPASSRLS PASSWORD '{password}'");

            // the restricted admin is refused the dangerous attributes (42501), before it holds anything on the ww_* roles
            await using (var asAdmin = await R18.LoginAsync(fx, admin, password, "postgres"))
            {
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(asAdmin, $"CREATE ROLE {probeSuper} SUPERUSER")).SqlState);
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(asAdmin, $"CREATE ROLE {probeBypass} BYPASSRLS")).SqlState);
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(asAdmin, "ALTER ROLE ww_app BYPASSRLS")).SqlState);
            }

            // the state a managed admin is in after creating the roles itself (PostgreSQL 16+: ADMIN, no INHERIT, no SET)
            await Sql.ExecAsync(super, $"GRANT ww_owner, ww_app, ww_operator, ww_reporting TO {admin} WITH ADMIN TRUE, INHERIT FALSE, SET FALSE");

            var mgd = new DatabaseOptions
            {
                Host = fx.Db.Host, Port = fx.Db.Port, Name = dbName, MaxPoolSize = 5,
                AppUser = fx.Db.AppUser, AppPasswordFile = fx.Db.AppPasswordFile,
                OperatorUser = fx.Db.OperatorUser, OperatorPasswordFile = fx.Db.OperatorPasswordFile,
                OwnerUser = fx.Db.OwnerUser, OwnerPasswordFile = fx.Db.OwnerPasswordFile,
                SuperUser = "ww_r18_no_superuser", SuperPasswordFile = null, // never used: a fallback to the superuser fails loudly
                AdminUser = admin, AdminPasswordFile = passwordFile,
            };

            await DatabaseSetup.BootstrapManagedAsync(mgd, createDatabase: true, CancellationToken.None);
            await DatabaseSetup.MigrateAsync(mgd);
            await SystemSeeder.SeedAsync(mgd);
            var report = await DatabaseVerify.VerifyAsync(mgd, null, CancellationToken.None);
            Assert.True(report.Passed, "verify passes after bootstrap-managed, migrate and seed: " + Lines(report));

            var attrs = await Sql.RowsAsync(super, "SELECT rolname || '|' || rolsuper::text || '|' || rolbypassrls::text FROM pg_roles WHERE rolname = ANY(@r) ORDER BY rolname", ("r", AppRoles));
            Assert.Equal(AppRoles.Order(StringComparer.Ordinal).Select(r => $"{r}|false|false"), attrs);
            Assert.Equal("ww_owner", await Sql.ScalarAsync<string>(super, "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = @d", ("d", dbName)));
            Assert.Equal(0L, await Sql.ScalarAsync<long>(super,
                "SELECT count(*) FROM pg_auth_members m WHERE m.roleid = 'ww_owner'::regrole AND m.member = @a::regrole AND m.set_option", ("a", admin)));

            // FX18-9 NC: a table with RLS enabled but NOT forced, in the throwaway database only
            await using (var owner = await R18.LoginAsync(fx, "ww_owner", DatabaseOptions.ReadSecretFile(fx.Db.OwnerPasswordFile!), dbName))
            {
                await Sql.ExecAsync(owner, $"CREATE TABLE app.{ncTable} (org_id uuid NOT NULL, id uuid NOT NULL)");
                await Sql.ExecAsync(owner, $"ALTER TABLE app.{ncTable} ENABLE ROW LEVEL SECURITY");
            }

            var nc = await DatabaseVerify.VerifyAsync(mgd, null, CancellationToken.None);
            Assert.False(nc.Passed, "an unforced organization table fails verify: " + Lines(nc));
            Assert.True(nc.Lines.Any(l => !l.Pass && Names(l, ncTable)), "the failing line names the table: " + Lines(nc));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await Sql.ExecAsync(super, $"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)");
            await Sql.ExecAsync(super, $"DROP ROLE IF EXISTS {probeSuper}");
            await Sql.ExecAsync(super, $"DROP ROLE IF EXISTS {probeBypass}");
            // memberships the throwaway admin granted to OTHER roles (none expected) are revoked so the admin can be dropped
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
            // F1959 safety net: the real roles must be exactly as before (this test never alters them; a change is reported loudly)
            var bypass = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_roles WHERE rolname = ANY(@r) AND (rolsuper OR rolbypassrls)", ("r", AppRoles));
            Assert.True(bypass == 0, "a ww_* role is superuser or BYPASSRLS after the test - restore it by hand and investigate");
        }
    }
}
