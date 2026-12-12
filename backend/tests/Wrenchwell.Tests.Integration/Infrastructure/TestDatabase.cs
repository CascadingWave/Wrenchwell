using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

[assembly: AssemblyFixture(typeof(Wrenchwell.Tests.Integration.Infrastructure.TestDatabase))]
// Parallelization is off for this assembly (xunit.runner.json): tests share one test database and some change its state.

namespace Wrenchwell.Tests.Integration.Infrastructure;

public enum DbRole
{
    Super,
    Owner,
    App,
    Operator,
}

/// <summary>An organization provisioned for the suite: baseline, one site, an administrator and a technician.</summary>
public sealed record SeededOrg(Guid OrgId, string Code, string Name, Guid SiteId, Guid AdminId, string AdminEmail, Guid TechId, string TechEmail);

/// <summary>
/// Assembly fixture: drops and recreates the run-scoped test database (WW_Db__Name + "_test"), bootstraps roles,
/// migrates (M001-M012), creates audit partitions, applies the system seed and provisions two organizations
/// (Alpha, Bravo) with identical-looking data. Synthetic data only; the users' password is random per run and
/// never printed.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _api;

    public DatabaseOptions Db { get; private set; } = null!;

    public ServiceProvider Services { get; private set; } = null!;

    /// <summary>Password of every user the suite creates (random per run, held in memory only).</summary>
    public string Password { get; } = "Qa" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "x!";

    public SeededOrg Alpha { get; private set; } = null!;

    public SeededOrg Bravo { get; private set; } = null!;

    /// <summary>The API host in process (no ports), pointed at the test database through the environment.</summary>
    /// Run 9 R6-FIX (R7-2, G3): the test host's configuration enables the fake time source (Clock:Fake:Enabled); production defaults stay off.
    public WebApplicationFactory<Program> Api => _api ??= new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Clock:Fake:Enabled", "true"));

    private sealed class CachedSession(ApiClient client, byte[] secret, long step)
    {
        public ApiClient Client { get; set; } = client;
        public byte[] Secret { get; } = secret;
        public long Step { get; set; } = step;
        public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.UtcNow;
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    private readonly Dictionary<(string Org, string Email), CachedSession> _sessions = [];

    /// <summary>
    /// A signed-in API client per user, cached: a user enrols their authenticator once, and a TOTP code is accepted
    /// once per time step, so each user signs in through the full enrolment flow exactly once per run.
    /// K8-124 (disclosed harness fix): the cache outlived the session. The sliding idle window is 30 minutes
    /// (session.idle_minutes), and with Run 8's classes the full suite runs long enough for a cached user to sit unused
    /// past it, so a later test got 401 "Not signed in" (CO-R7-18-AC3 and PLT-26-AC5 in the Gate 4 regression). A cached
    /// session not checked for 5 minutes is now probed with GET /auth/me; on 401 the user signs in again with the
    /// authenticator secret kept at enrolment.
    /// </summary>
    public async Task<ApiClient> SessionAsync(string orgCode, string email)
    {
        if (_sessions.TryGetValue((orgCode, email), out var cached))
        {
            if (DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromMinutes(5)) return cached.Client;
            using var probe = await cached.Client.GetAsync("/api/v1/auth/me");
            // K8-124 (merge with the run branch's version): sign in again ONLY when the session lapsed by idle time (the API ends it
            // "timed_out" on the probe); a session a test ended on purpose (suspension, MFA reset, revoke) is handed back as before.
            // K8-132: the probe's own 401 already went through the client's Reviver (same guarded rule, revived in place)
            cached.CheckedAt = DateTimeOffset.UtcNow;
            return cached.Client;
        }

        byte[] secret = [];
        long enrolledStep = 0;
        var c = await ApiClient.SignInWithEnrolmentAsync(Api, orgCode, email, Password, onEnrolled: (s, st) => { secret = s; enrolledStep = st; });
        var entry = new CachedSession(c, secret, enrolledStep);
        _sessions[(orgCode, email)] = entry;
        c.Reviver = (client, idleFor) => ReviveAsync(entry, orgCode, email, client, idleFor);
        return c;
    }

    /// <summary>K8-132: re-sign in a cached staff user in place, only when its session lapsed by idle time (guarded rule).</summary>
    private async Task<bool> ReviveAsync(CachedSession entry, string orgCode, string email, ApiClient client, TimeSpan idleFor)
    {
        await entry.Gate.WaitAsync();
        try
        {
            if (!await TimedOutAsync(orgCode, email, idleFor)) return false;
            var (fresh, step) = await ApiClient.SignInWithTotpAsync(Api, orgCode, email, Password, entry.Secret, entry.Step);
            client.AdoptSessionFrom(fresh);
            entry.Step = step;
            return true;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>The user's latest staff session (in THIS organization) ended "timed_out" and none is live. verify_57b6692 F1/F2
    /// (disclosed): scoped to the org code as the cache is, and a session ended "timed_out" BEFORE its own recorded expiry, or
    /// (K8-133: the 10-minute window floor was dropped - tests configure short idle rules on purpose) fails loudly - an early timeout is a product
    /// defect the fixture must never hide.</summary>
    private async Task<bool> TimedOutAsync(string orgCode, string email, TimeSpan idleFor)
    {
        await using var conn = await OpenAsync(DbRole.Super);
        const string Of = "FROM app.session s JOIN app.app_user u ON u.org_id = s.org_id AND u.id = s.user_id JOIN platform.organization o ON o.id = s.org_id"
            + " WHERE u.email_normalized = lower(btrim(@e)) AND o.code = @c AND s.kind = 'staff'";
        var latest = await Sql.RowsAsync(conn,
            $"SELECT coalesce(s.ended_reason, 'live') || '|' || (s.ended_at IS NOT NULL AND s.ended_at < least(s.idle_expires_at, s.absolute_expires_at))::text"
            + $" || '|' || extract(epoch FROM s.idle_expires_at - s.last_activity_at)::bigint::text {Of} ORDER BY s.created_at DESC LIMIT 1", ("e", email), ("c", orgCode));
        var live = await Sql.ScalarAsync<long>(conn, $"SELECT count(*) {Of} AND s.ended_at IS NULL AND s.idle_expires_at > now() AND s.absolute_expires_at > now()", ("e", email), ("c", orgCode));
        if (latest.Count == 0 || live > 0) return false;
        var parts = latest[0].Split('|');
        if (parts[0] != "timed_out") return false;
        if (parts[1] == "true")
            throw new Xunit.Sdk.XunitException($"{orgCode} staff session timed out EARLY (ended before its own recorded expiry) - product defect, not a fixture lapse");
        // K8-133: an organic lapse only - this client really sent nothing for the session's own idle window (30 s slack)
        return idleFor.TotalSeconds >= long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) - 30;
    }

    public async ValueTask InitializeAsync()
    {
        Db = TestEnvironment.Database();
        await RecreateDatabaseAsync();
        await DatabaseSetup.BootstrapAsync(Db, createDatabase: true);
        await DatabaseSetup.MigrateAsync(Db);
        await DatabaseSetup.EnsureAuditPartitionsAsync(Db, 3);
        await SystemSeeder.SeedAsync(Db);

        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings for the test suite: " + string.Join(", ", problems));
        Services = services.BuildServiceProvider();

        Alpha = await SeedOrgAsync("qa-alpha", "Alpha Test Facilities");
        Bravo = await SeedOrgAsync("qa-bravo", "Bravo Test Facilities");
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null) await _api.DisposeAsync();
        if (Services is not null) await Services.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
    }

    private async Task RecreateDatabaseAsync()
    {
        var name = TestEnvironment.TestDatabaseName;
        TestEnvironment.AssertDisposableTestDatabase(TestEnvironment.RunDatabaseName, name);
        await using var conn = new NpgsqlConnection(Db.SuperConnectionString("postgres", "wrenchwell-tests-reset") + ";Pooling=false");
        await conn.OpenAsync();
        // name validated above (lower-case letters, digits, underscore; *_test; never the run database)
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<SeededOrg> SeedOrgAsync(string code, string name, string? userDomain = null)
    {
        var orgId = await CreateOrganizationAsync(code, name);
        await ProvisionAsync(orgId, name);
        var siteId = await CreateSiteAsync(orgId, "Main Plant", "MP");
        var domain = userDomain ?? code + ".test";
        var adminEmail = $"admin@{domain}";
        var techEmail = $"tech@{domain}";
        var adminId = await CreateUserAsync(orgId, "Ada Admin", adminEmail, BaselineRoles.Administrator);
        var techId = await CreateUserAsync(orgId, "Theo Tech", techEmail, BaselineRoles.Technician);
        return new SeededOrg(orgId, code, name, siteId, adminId, adminEmail, techId, techEmail);
    }

    public async Task<Guid> CreateOrganizationAsync(string code, string name)
    {
        await using var scope = Services.CreateAsyncScope();
        var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var id = Ids.New();
        platform.Add(new Organization
        {
            Id = id, Code = code, Name = name, Status = "active", DeploymentMode = "installed", DefaultTimeZone = "America/Chicago",
            CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
        });
        await platform.SaveChangesAsync();
        return id;
    }

    public Task ProvisionAsync(Guid orgId, string name) =>
        RunAsync(orgId, async sp =>
        {
            await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync(name);
            return true;
        });

    public Task<Guid> CreateSiteAsync(Guid orgId, string name, string code) =>
        RunAsync(orgId, sp => sp.GetRequiredService<ISiteService>()
            .CreateAsync(new SiteInput(name, code, "1 Test Street", null, "Springfield", "IL", null, "US", "America/Chicago", null, null)));

    public Task<Guid> RoleIdAsync(Guid orgId, string baselineRole) =>
        RunAsync(orgId, sp => sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(baselineRole));

    /// <summary>Invites a user through UserService (as the system actor) and activates them with a password credential.</summary>
    public async Task<Guid> CreateUserAsync(Guid orgId, string fullName, string email, string baselineRole, IReadOnlyList<Guid>? siteIds = null)
    {
        var roleId = await RoleIdAsync(orgId, baselineRole);
        return await CreateUserWithRoleAsync(orgId, fullName, email, roleId, siteIds);
    }

    public Task<Guid> CreateUserWithRoleAsync(Guid orgId, string fullName, string email, Guid roleId, IReadOnlyList<Guid>? siteIds = null) =>
        RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var invited = await sp.GetRequiredService<UserService>()
                .InviteAsync(new InviteUserRequest(fullName, email, null, roleId, siteIds is null, siteIds, "Test fixture", null));
            var user = await db.Set<AppUser>().SingleAsync(x => x.Id == invited.UserId);
            user.Status = "active";
            var inv = await db.Set<Invitation>().SingleAsync(x => x.Id == invited.InvitationId);
            inv.Status = "accepted";
            db.Add(new Credential
            {
                OrgId = orgId, Id = Ids.New(), UserId = user.Id, PasswordSetAt = DateTimeOffset.UtcNow,
                PasswordVerifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(user, Password),
            });
            await db.SaveChangesAsync();
            return user.Id;
        });

    public Task<T> RunAsync<T>(Guid orgId, Func<IServiceProvider, Task<T>> work) =>
        Services.GetRequiredService<IUnitOfWork>().RunAsync(orgId, work);

    /// <summary>A raw connection as one of the database roles (no pooling, so no session state survives a test).</summary>
    public async Task<NpgsqlConnection> OpenAsync(DbRole role)
    {
        var cs = role switch
        {
            DbRole.Super => Db.SuperConnectionString(Db.RequireName(), "wrenchwell-tests-super"),
            DbRole.Owner => Db.OwnerConnectionString("wrenchwell-tests-owner"),
            DbRole.App => Db.AppConnectionString("wrenchwell-tests-app"),
            DbRole.Operator => Db.OperatorConnectionString("wrenchwell-tests-operator"),
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(cs) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>Runs work as ww_app in one transaction with app.org_id set (or not set when org is null); rolled back unless commit.</summary>
    public async Task<T> AsAppAsync<T>(Guid? org, Func<NpgsqlConnection, Task<T>> work, bool commit = false)
    {
        await using var conn = await OpenAsync(DbRole.App);
        await using var tx = await conn.BeginTransactionAsync();
        if (org is { } o) await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", o.ToString()));
        var result = await work(conn);
        if (commit) await tx.CommitAsync();
        else await tx.RollbackAsync();
        return result;
    }
}

public static class Sql
{
    public static async Task<int> ExecAsync(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        var r = await cmd.ExecuteScalarAsync();
        return r is null or DBNull ? default! : (T)Convert.ChangeType(r, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<List<string>> RowsAsync(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "null" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    /// <summary>Runs the statement and returns the Postgres error it raised; fails the test if it succeeded. The caller's transaction is aborted afterwards.</summary>
    public static async Task<PostgresException> RaisesAsync(NpgsqlConnection conn, string sql, params (string Name, object? Value)[] p)
    {
        try
        {
            await ExecAsync(conn, sql, p);
        }
        catch (PostgresException ex)
        {
            return ex;
        }

        throw new Xunit.Sdk.XunitException($"Expected a database error, but the statement succeeded: {sql}");
    }
}
