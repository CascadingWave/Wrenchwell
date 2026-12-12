using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Wrenchwell.Data.Migrations;

namespace Wrenchwell.Data.Setup;

/// <summary>
/// Install and upgrade steps run by Wrenchwell.Tools (and by the integration test fixture):
/// bootstrap (superuser, idempotent: roles, database owner, connect grants, search paths) -> migrate (ww_owner, EF
/// migrations M001-M011) -> system seed (ww_owner, idempotent, decision D19).
/// </summary>
public static class DatabaseSetup
{
    private static readonly string[] Roles = ["ww_owner", "ww_app", "ww_operator"];

    /// <summary>The NOLOGIN read role of the BI views (M072, RPT-24, A1).</summary>
    public const string ReportingRole = "ww_reporting";

    /// <summary>Creates the three roles if missing (PDM 3.1 attributes), makes ww_owner the database owner.</summary>
    public static async Task BootstrapAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
    {
        var name = db.RequireName();
        var passwords = new Dictionary<string, string>
        {
            ["ww_owner"] = DatabaseOptions.ReadSecretFile(db.OwnerPasswordFile ?? throw new InvalidOperationException("Db:OwnerPasswordFile is required for bootstrap.")),
            ["ww_app"] = DatabaseOptions.ReadSecretFile(db.AppPasswordFile ?? throw new InvalidOperationException("Db:AppPasswordFile is required for bootstrap.")),
            ["ww_operator"] = DatabaseOptions.ReadSecretFile(db.OperatorPasswordFile ?? throw new InvalidOperationException("Db:OperatorPasswordFile is required for bootstrap.")),
        };

        await using (var conn = new NpgsqlConnection(db.SuperConnectionString("postgres", "wrenchwell-bootstrap")))
        {
            await conn.OpenAsync(ct);
            foreach (var role in Roles)
            {
                var pw = passwords[role];
                if (pw.Length < 16 || pw.Any(c => !char.IsAsciiLetterOrDigit(c)))
                {
                    throw new InvalidOperationException($"The password file for {role} must hold at least 16 ASCII letters or digits.");
                }

                var exists = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", ct, ("r", role));
                var verb = exists ? "ALTER" : "CREATE";
                await ExecAsync(conn, $"{verb} ROLE {role} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{pw}'", ct);
            }

            // M072 (RPT-24, A1): the NOLOGIN BI read role; ww_owner cannot create roles, so the superuser step makes it. It holds
            // no password and never logs in; installed-mode BI login roles are made members of it by an administrator
            // (docs/runbooks/bi-readonly.md) and registered with reporting.register_bi_login.
            var biVerb = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", ct, ("r", ReportingRole)) ? "ALTER" : "CREATE";
            await ExecAsync(conn, $"{biVerb} ROLE {ReportingRole} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS", ct);

            var dbExists = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @d)", ct, ("d", name));
            if (!dbExists)
            {
                if (!createDatabase) throw new InvalidOperationException($"Database {name} does not exist.");
                await ExecAsync(conn, $"CREATE DATABASE {Ident(name)} OWNER ww_owner", ct);
            }

            await ExecAsync(conn, $"ALTER DATABASE {Ident(name)} OWNER TO ww_owner", ct);
            await ExecAsync(conn, $"REVOKE ALL ON DATABASE {Ident(name)} FROM PUBLIC", ct);
            await ExecAsync(conn, $"GRANT CONNECT ON DATABASE {Ident(name)} TO ww_app, ww_operator", ct);
            await ExecAsync(conn, $"ALTER ROLE ww_app IN DATABASE {Ident(name)} SET search_path = app, platform, rules, audit, reporting", ct);
            await ExecAsync(conn, $"ALTER ROLE ww_operator IN DATABASE {Ident(name)} SET search_path = platform", ct);
        }

        // public schema belongs to pg_database_owner, i.e. ww_owner once the owner is changed
        await using var dbConn = new NpgsqlConnection(db.SuperConnectionString(name, "wrenchwell-bootstrap"));
        await dbConn.OpenAsync(ct);
        await ExecAsync(dbConn, "REVOKE ALL ON SCHEMA public FROM PUBLIC", ct);
    }

    /// <summary>
    /// Run 18 E1a B1 (F1958): the bootstrap for managed PostgreSQL, where the administrator has CREATEROLE and CREATEDB but is not a
    /// superuser (Azure Database for PostgreSQL flexible server, Amazon RDS). Same roles and attributes as <see cref="BootstrapAsync"/>
    /// (which is unchanged). PostgreSQL 16+ lets a CREATEROLE administrator alter only roles it holds ADMIN on (it does for the roles it
    /// created) and make a database owned by ww_owner only while it may SET ROLE ww_owner, so the administrator holds ww_owner WITH SET TRUE,
    /// INHERIT FALSE for the ownership steps and gives it up at the end (also when a step fails). Nothing asks for SUPERUSER, BYPASSRLS or
    /// REPLICATION. The passwords are read from the same files as the superuser bootstrap and never logged.
    /// </summary>
    public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
    {
        var name = db.RequireName();
        var passwords = ReadRolePasswords(db);
        await using (var conn = new NpgsqlConnection(db.AdminConnectionString("postgres", "wrenchwell-bootstrap-managed")))
        {
            await conn.OpenAsync(ct);
            var self = await ScalarAsync<string>(conn, "SELECT current_user::text", ct);
            var (isSuper, canCreateRole, canCreateDb) = await AttributesAsync(conn, self, ct);
            if (!canCreateRole && !isSuper) throw new InvalidOperationException($"The administrator {self} needs CREATEROLE for bootstrap-managed.");
            if (createDatabase && !canCreateDb && !isSuper) throw new InvalidOperationException($"The administrator {self} needs CREATEDB to create the database.");

            foreach (var role in Roles)
            {
                var exists = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", ct, ("r", role));
                if (exists)
                {
                    // PostgreSQL refuses a non-superuser that even names the SUPERUSER, REPLICATION or BYPASSRLS attribute in ALTER ROLE (also
                    // the NO forms), so an existing role keeps those three as they are and they are checked below instead
                    await RequireAdminOptionAsync(conn, self, role, isSuper, ct);
                    await ExecAsync(conn, $"ALTER ROLE {role} LOGIN NOCREATEDB NOCREATEROLE PASSWORD '{ScramVerifier(passwords[role])}'", ct);
                }
                else
                {
                    await ExecAsync(conn, $"CREATE ROLE {role} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{ScramVerifier(passwords[role])}'", ct);
                }

                await RequireSafeRoleAsync(conn, role, ct);
            }

            var biExists = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", ct, ("r", ReportingRole));
            if (biExists)
            {
                await RequireAdminOptionAsync(conn, self, ReportingRole, isSuper, ct);
                await ExecAsync(conn, $"ALTER ROLE {ReportingRole} NOLOGIN NOCREATEDB NOCREATEROLE", ct);
            }
            else
            {
                await ExecAsync(conn, $"CREATE ROLE {ReportingRole} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS", ct);
            }

            await RequireSafeRoleAsync(conn, ReportingRole, ct);

            await ExecAsync(conn, $"GRANT ww_owner TO {Ident(self)} WITH SET TRUE, INHERIT FALSE", ct);
            Exception? failure = null;
            try
            {
                var dbExists = await ScalarAsync<bool>(conn, "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @d)", ct, ("d", name));
                if (!dbExists)
                {
                    if (!createDatabase) throw new InvalidOperationException($"Database {name} does not exist.");
                    await ExecAsync(conn, $"CREATE DATABASE {Ident(name)} OWNER ww_owner", ct);
                }

                await ExecAsync(conn, $"ALTER DATABASE {Ident(name)} OWNER TO ww_owner", ct);
                // the grants on the database are the owner's to give: act as ww_owner for them (SET ROLE, the membership above)
                await ExecAsync(conn, "SET ROLE ww_owner", ct);
                await ExecAsync(conn, $"REVOKE ALL ON DATABASE {Ident(name)} FROM PUBLIC", ct);
                await ExecAsync(conn, $"GRANT CONNECT ON DATABASE {Ident(name)} TO ww_app, ww_operator", ct);
                await ExecAsync(conn, "RESET ROLE", ct);
                await ExecAsync(conn, $"ALTER ROLE ww_app IN DATABASE {Ident(name)} SET search_path = app, platform, rules, audit, reporting", ct);
                await ExecAsync(conn, $"ALTER ROLE ww_operator IN DATABASE {Ident(name)} SET search_path = platform", ct);
            }
            catch (Exception ex)
            {
                // code review (CR1-2): kept so a failed revoke below reports it together with the revoke error
                failure = ex;
                throw;
            }
            finally
            {
                // the administrator gives up ww_owner again (conservative, RS-4): it never keeps the owner's rights. Gate 4 (CSE-B-3): a failed
                // revoke never hides the error that ended the bootstrap; both are reported, with what to do
                try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); }
                catch (Exception resetError) when (resetError is NpgsqlException or InvalidOperationException) { /* connection broken (CR2-3): the revoke below reports it */ }
                try
                {
                    await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                }
                catch (Exception revokeError) when (revokeError is NpgsqlException or InvalidOperationException)
                {
                    var message = $"The administrator's ww_owner membership may remain (the revoke failed); run bootstrap-managed again or REVOKE ww_owner FROM {self}.";
                    throw failure is null
                        ? new AggregateException(message, revokeError)
                        : new AggregateException(message, failure, revokeError);
                }
            }
        }

        // public schema belongs to pg_database_owner (ww_owner): ww_owner itself revokes it in the database (PUBLIC no longer has CONNECT
        // there, and the administrator holds no inherited membership, so it connects as the owner, whose password bootstrap just set)
        await using var dbConn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-bootstrap-managed"));
        await dbConn.OpenAsync(ct);
        await ExecAsync(dbConn, "REVOKE ALL ON SCHEMA public FROM PUBLIC", ct);
    }

    /// <summary>
    /// Gate 4 (CSE-B-4): the SCRAM-SHA-256 verifier of a password (RFC 5802 / RFC 7677, PostgreSQL's stored form), computed here so the
    /// managed bootstrap never sends a plain password in SQL text (a managed service may log a statement). Fresh 16-byte salt each call.
    /// </summary>
    public static string ScramVerifier(string password)
    {
        const int iterations = 4096;
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var salted = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(System.Text.Encoding.UTF8.GetBytes(password), salt, iterations,
            System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        var clientKey = System.Security.Cryptography.HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = System.Security.Cryptography.SHA256.HashData(clientKey);
        var serverKey = System.Security.Cryptography.HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    private static Dictionary<string, string> ReadRolePasswords(DatabaseOptions db)
    {
        var passwords = new Dictionary<string, string>
        {
            ["ww_owner"] = DatabaseOptions.ReadSecretFile(db.OwnerPasswordFile ?? throw new InvalidOperationException("Db:OwnerPasswordFile is required for bootstrap.")),
            ["ww_app"] = DatabaseOptions.ReadSecretFile(db.AppPasswordFile ?? throw new InvalidOperationException("Db:AppPasswordFile is required for bootstrap.")),
            ["ww_operator"] = DatabaseOptions.ReadSecretFile(db.OperatorPasswordFile ?? throw new InvalidOperationException("Db:OperatorPasswordFile is required for bootstrap.")),
        };
        foreach (var (role, pw) in passwords)
        {
            if (pw.Length < 16 || pw.Any(c => !char.IsAsciiLetterOrDigit(c)))
            {
                throw new InvalidOperationException($"The password file for {role} must hold at least 16 ASCII letters or digits.");
            }
        }

        return passwords;
    }

    private static async Task<(bool Super, bool CreateRole, bool CreateDb)> AttributesAsync(NpgsqlConnection conn, string role, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT rolsuper, rolcreaterole, rolcreatedb FROM pg_roles WHERE rolname = @r", conn);
        cmd.Parameters.AddWithValue("r", role);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetBoolean(0), r.GetBoolean(1), r.GetBoolean(2)) : (false, false, false);
    }

    /// <summary>Run 18 (F1958): an existing role the managed bootstrap cannot re-state must already be safe: stop when it is a superuser, BYPASSRLS or REPLICATION role.</summary>
    private static async Task RequireSafeRoleAsync(NpgsqlConnection conn, string role, CancellationToken ct)
    {
        var unsafeRole = await ScalarAsync<bool>(conn, "SELECT rolsuper OR rolbypassrls OR rolreplication FROM pg_roles WHERE rolname = @r", ct, ("r", role));
        if (unsafeRole)
        {
            throw new InvalidOperationException($"Role {role} is a superuser, BYPASSRLS or REPLICATION role; the product roles must be neither. Remove the attribute (a superuser step) or drop the role.");
        }
    }

    private static async Task RequireAdminOptionAsync(NpgsqlConnection conn, string self, string role, bool isSuper, CancellationToken ct)
    {
        if (isSuper) return;
        var admin = await ScalarAsync<bool>(conn, "SELECT pg_has_role(@s, @r, 'MEMBER WITH ADMIN OPTION')", ct, ("s", self), ("r", role));
        if (!admin)
        {
            throw new InvalidOperationException(
                $"Role {role} exists and the administrator {self} cannot alter it (no ADMIN option). It was made by another administrator; grant {self} ADMIN on it or drop it.");
        }
    }

    /// <summary>Local reset only (Standards Guide #7): drops and creates the named database, owned by ww_owner.</summary>
    public static async Task RecreateDatabaseAsync(DatabaseOptions db, CancellationToken ct = default)
    {
        var name = Ident(db.RequireName());
        await using var conn = new NpgsqlConnection(db.SuperConnectionString("postgres", "wrenchwell-reset"));
        await conn.OpenAsync(ct);
        await ExecAsync(conn, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)", ct);
        await ExecAsync(conn, $"CREATE DATABASE {name} OWNER ww_owner", ct);
    }

    public static async Task<IReadOnlyList<string>> MigrateAsync(DatabaseOptions db, CancellationToken ct = default)
    {
        await using var ctx = CreateMigrationContext(db);
        var pending = (await ctx.Database.GetPendingMigrationsAsync(ct)).ToList();
        await ctx.Database.MigrateAsync(ct);
        return pending;
    }

    public static MigrationDbContext CreateMigrationContext(DatabaseOptions db)
    {
        var options = new DbContextOptionsBuilder<MigrationDbContext>()
            .UseNpgsql(db.OwnerConnectionString("wrenchwell-migrate"), o => o.MigrationsHistoryTable(MigrationDbContext.HistoryTable, MigrationDbContext.HistorySchema))
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;
        return new MigrationDbContext(options);
    }

    /// <summary>
    /// Creates the next months of audit partitions (PDM section 6); run at every upgrade and on a schedule. Run 16 R4 (FX16-14, C7): the result
    /// also names every month whose audit rows sit in audit_event_default (its partition was skipped, M282), all tenants, so the command prints
    /// it instead of the database WARNING alone; rows are never moved (append-only; the F1704 follow-on stays open).
    /// </summary>
    public static async Task<AuditPartitionResult> EnsureAuditPartitionsAsync(DatabaseOptions db, int monthsAhead, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-partitions"));
        await conn.OpenAsync(ct);
        var created = await ScalarAsync<int>(conn, "SELECT audit.ensure_partitions(@m)", ct, ("m", monthsAhead));
        // the owner reads audit rows only within an organization's context (M013 ww_owner_guard): count per organization, then sum per month
        var orgs = new List<Guid>();
        await using (var cmd = new NpgsqlCommand("SELECT id FROM platform.organization", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) orgs.Add(r.GetGuid(0));
        }

        var byMonth = new SortedDictionary<string, long>(StringComparer.Ordinal);
        try
        {
            foreach (var org in orgs)
            {
                await ExecAsync(conn, "SELECT set_config('app.org_id', @o, false)", ct, ("o", org.ToString()));
                await using var cmd = new NpgsqlCommand(
                    "SELECT to_char(date_trunc('month', occurred_at AT TIME ZONE 'UTC'), 'YYYY-MM'), count(*) FROM audit.audit_event_default GROUP BY 1", conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) byMonth[r.GetString(0)] = byMonth.GetValueOrDefault(r.GetString(0)) + r.GetInt64(1);
            }
        }
        finally
        {
            // OR23: the reset never masks the original failure (a broken connection cannot be reset; it is disposed with the context anyway).
            // One query per organization stays deliberate: the owner reads audit rows only inside one organization's context (M013).
            try { await ExecAsync(conn, "SELECT set_config('app.org_id', '', false)", CancellationToken.None); }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException) { /* the connection is closed with the using */ }
        }

        return new AuditPartitionResult(created, [.. byMonth.Select(m => new AuditDefaultMonth(m.Key, m.Value))]);
    }

    internal static string Ident(string name)
    {
        if (name.Length is 0 or > 63 || !name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            throw new InvalidOperationException("Database names are limited to lower-case letters, digits and underscores.");
        }

        return name;
    }

    internal static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }

    internal static JsonDocument ReadSeed(string file)
    {
        var asm = typeof(DatabaseSetup).Assembly;
        using var stream = asm.GetManifestResourceStream($"Wrenchwell.Data.Seed.{file}") ?? throw new InvalidOperationException($"missing seed {file}");
        return JsonDocument.Parse(stream);
    }
}

/// <summary>Run 16 R4 (FX16-14): one month of audit rows held in audit_event_default.</summary>
public sealed record AuditDefaultMonth(string Month, long Rows);

/// <summary>Run 16 R4 (FX16-14): the partitions created and the months whose rows sit in the default partition (all tenants).</summary>
public sealed record AuditPartitionResult(int Created, IReadOnlyList<AuditDefaultMonth> DefaultMonths)
{
    public IEnumerable<string> WarningLines() =>
        DefaultMonths.Select(m => $"partitions WARNING: audit_event_default holds {m.Rows} rows of {m.Month} (partition skipped; rows stay, append-only)");
}
