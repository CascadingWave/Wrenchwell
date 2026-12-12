using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Isolation;

/// <summary>Tenant isolation at the database floor (PLT-09, PLT-10, obligations O1/O2; PDM Decision 2 NC-2..NC-8).</summary>
public sealed class RowLevelSecurityTests(TestDatabase fx)
{
    private Guid A => fx.Alpha.OrgId;

    private Guid B => fx.Bravo.OrgId;

    // ---------------------------------------------------------------- NC-2 cross-tenant read/write can fail

    /// <summary>
    /// NC-2: copies of app.app_user and app.location_node without RLS hold rows of A and B. As ww_app with context A
    /// the copies LEAK B's rows (the suite requires that leak to be seen), while the real tables show none of B's rows
    /// and an UPDATE aimed at B's rows changes nothing.
    /// </summary>
    // PLT-10 AC1/AC2: real tables refuse A's cross-tenant read and update; the un-isolated copy must leak (the test fails if it does not)
    [Theory]
    [InlineData("app_user")]
    [InlineData("location_node")]
    public async Task NC2_GivenCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksB_ButRealTableDoesNot(string table)
    {
        var copy = $"test_support.{table}_copy";
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await Sql.ExecAsync(owner, "CREATE SCHEMA IF NOT EXISTS test_support");
            await Sql.ExecAsync(owner, "GRANT USAGE ON SCHEMA test_support TO ww_app");
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {copy}");
            await Sql.ExecAsync(owner, $"CREATE TABLE {copy} AS SELECT * FROM app.{table} WITH NO DATA");
            await Sql.ExecAsync(owner, $"GRANT SELECT, INSERT, UPDATE ON {copy} TO ww_app");
        }

        try
        {
            // fill the copy from each organization's own context (the real table only shows each org its own rows)
            foreach (var org in new[] { A, B })
            {
                await fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"INSERT INTO {copy} SELECT * FROM app.{table}"), commit: true);
            }

            var (copyB, copyUpdate, realB, realUpdate, realOwn) = await fx.AsAppAsync(A, async c => (
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {copy} WHERE org_id = @b", ("b", B)),
                await Sql.ExecAsync(c, $"UPDATE {copy} SET org_id = org_id WHERE org_id = @b", ("b", B)),
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", B)),
                await Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", B)),
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

            Assert.True(copyB > 0, "NC-2 control: the copy without RLS must leak B's rows; if it does not, the suite proves nothing.");
            Assert.True(copyUpdate > 0, "NC-2 control: an UPDATE on the copy must reach B's rows.");
            Assert.Equal(0, realB);
            Assert.Equal(0, realUpdate);
            Assert.True(realOwn > 0, "context A must see A's own rows in the real table");
        }
        finally
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {copy}");
        }
    }

    // ---------------------------------------------------------------- NC-4 fail closed

    /// <summary>NC-4: ww_app with no app.org_id sees zero tenant rows in every table carrying org_id (catalog iterated).</summary>
    [Fact]
    public async Task NC4_GivenNoContext_WhenEveryOrgTableIsCounted_ThenAllAreZero_AndWithContextTenantRowsAppear()
    {
        List<string> tables;
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            tables = await Sql.RowsAsync(owner, """
                SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r','p') AND n.nspname IN ('platform','app','audit','rules') AND NOT c.relispartition
                  AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
                  AND has_table_privilege('ww_app', c.oid, 'SELECT')
                ORDER BY 1
                """);
        }

        Assert.True(tables.Count >= 80, $"expected the tenant tables readable by ww_app, found {tables.Count}");
        var withRows = await fx.AsAppAsync(null, async c =>
        {
            var leaking = new List<string>();
            foreach (var t in tables)
            {
                // dual-scope tables legitimately show platform rows (org_id NULL); no tenant row may appear
                if (await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {t} WHERE org_id IS NOT NULL") != 0) leaking.Add(t);
            }

            return leaking;
        });
        Assert.Empty(withRows);

        // the same counts with a context are non-zero (otherwise the zero above proves nothing)
        var withContext = await fx.AsAppAsync(A, async c => (
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user"),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event"),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.role")));
        Assert.True(withContext.Item1 > 0 && withContext.Item2 > 0 && withContext.Item3 > 0);
    }

    [Fact] // NC-4: an empty-string context (a pooled connection after its transaction ended) behaves as unset
    public async Task NC4_GivenEmptyStringContext_WhenCounting_ThenNoRowsAndNoCastError()
    {
        await using var conn = await fx.OpenAsync(DbRole.App);
        await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', '', false)");
        Assert.Equal(0, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM app.app_user"));
    }

    private const string InsertSiteScope = "INSERT INTO app.site_scope (org_id, id, applies_to_all, created_by, updated_by) VALUES (@o, uuidv7(), false, @a, @a)";

    /// <summary>NC-4: INSERT with no context raises 42501; the identical INSERT with context A succeeds (control).</summary>
    [Fact]
    public async Task NC4_GivenNoContext_WhenInserting_ThenRaises42501_AndWithContextTheSameInsertSucceeds()
    {
        var ex = await fx.AsAppAsync(null, c => Sql.RaisesAsync(c, InsertSiteScope, ("o", A), ("a", SystemActor.Id)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        var inserted = await fx.AsAppAsync(A, c => Sql.ExecAsync(c, InsertSiteScope, ("o", A), ("a", SystemActor.Id)));
        Assert.Equal(1, inserted);
    }

    // ---------------------------------------------------------------- NC-5 cross-org write

    private Task<Guid> SiteScopeIdAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.site_scope WHERE applies_to_all ORDER BY id LIMIT 1"));

    // PLT-10 AC1: cross-tenant write refused
    [Fact] // NC-5: moving A's row to B is refused (tg_immutable_keys WW003, or RLS WITH CHECK 42501) and the row is unchanged
    public async Task NC5_GivenContextA_WhenUpdatingOwnRowToOrgB_ThenRefused()
    {
        var id = await SiteScopeIdAsync(A);
        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c,
            "UPDATE app.site_scope SET org_id = @b, row_version = row_version + 1 WHERE id = @id", ("b", B), ("id", id)));
        Assert.Contains(ex.SqlState, new[] { "WW003", PostgresErrorCodes.InsufficientPrivilege });
        Assert.Equal(1L, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.site_scope WHERE id = @id", ("id", id))));
    }

    // PLT-10 AC1: cross-tenant insert refused
    [Fact] // NC-5: inserting a row for org B under context A raises 42501
    public async Task NC5_GivenContextA_WhenInsertingForOrgB_ThenRaises42501()
    {
        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c, InsertSiteScope, ("o", B), ("a", SystemActor.Id)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    // PLT-10 AC1: cross-tenant update and delete reach nothing
    [Fact] // NC-5: UPDATE and DELETE of B's id under context A affect zero rows; B's row still exists for B
    public async Task NC5_GivenContextA_WhenUpdatingOrDeletingOrgBRow_ThenZeroRowsAffected()
    {
        var bId = await SiteScopeIdAsync(B);
        var (updated, deleted) = await fx.AsAppAsync(A, async c => (
            await Sql.ExecAsync(c, "UPDATE app.site_scope SET applies_to_all = false, row_version = row_version + 1 WHERE id = @id", ("id", bId)),
            await Sql.ExecAsync(c, "DELETE FROM app.site_scope WHERE id = @id", ("id", bId))));
        Assert.Equal(0, updated);
        Assert.Equal(0, deleted);
        Assert.True(await fx.AsAppAsync(B, c => Sql.ScalarAsync<bool>(c, "SELECT applies_to_all FROM app.site_scope WHERE id = @id", ("id", bId))));
    }

    // ---------------------------------------------------------------- NC-6 audit immutability (O2)

    [Theory] // NC-6: ww_app cannot UPDATE, DELETE or TRUNCATE audit.audit_event, nor touch a partition directly
    [InlineData("UPDATE audit.audit_event SET reason = 'tampered'")]
    [InlineData("DELETE FROM audit.audit_event")]
    [InlineData("TRUNCATE audit.audit_event")]
    [InlineData("SELECT count(*) FROM audit.audit_event_default")]
    [InlineData("UPDATE audit.audit_event_default SET reason = 'tampered'")]
    [InlineData("DROP TABLE audit.audit_event_default")]
    public async Task NC6_GivenWwAppWithContext_WhenModifyingAuditEvents_ThenRaises42501(string sql)
    {
        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c, sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    /// <summary>
    /// NC-6 owner as the PDM states it: ww_owner with context UPDATE/DELETE on audit.audit_event raises the trigger
    /// exception WW001 (fixed forward by M013_AuditOwnerGuard, decision D29: a context-scoped owner policy lets the
    /// statement reach tg_reject_update_delete).
    /// </summary>
    [Theory]
    [InlineData("UPDATE audit.audit_event SET reason = 'tampered'")]
    [InlineData("DELETE FROM audit.audit_event")]
    public async Task NC6_GivenWwOwnerWithContext_WhenModifyingAuditEvents_ThenTriggerRaisesWW001(string sql)
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", A.ToString()));
        var ex = await Sql.RaisesAsync(conn, sql);
        Assert.Equal("WW001", ex.SqlState);
    }

    /// <summary>NC-6 owner: after the refused statement, organization A's audit rows are all still there and unchanged.</summary>
    [Theory]
    [InlineData("UPDATE audit.audit_event SET reason = 'tampered'")]
    [InlineData("DELETE FROM audit.audit_event")]
    public async Task NC6_GivenWwOwnerWithContext_WhenModifyingAuditEvents_ThenNoRowChanges(string sql)
    {
        var before = await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE reason IS DISTINCT FROM 'tampered'"));
        Assert.True(before > 0);
        await using (var conn = await fx.OpenAsync(DbRole.Owner))
        {
            await using var tx = await conn.BeginTransactionAsync();
            await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", A.ToString()));
            var ex = await Sql.RaisesAsync(conn, sql);
            Assert.Equal("WW001", ex.SqlState);
        }

        Assert.Equal(before, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE reason IS DISTINCT FROM 'tampered'")));
    }

    [Theory] // NC-6 owner, defense in depth: with FORCE RLS lifted by the owner, UPDATE and DELETE still meet the WW001 trigger
    [InlineData("UPDATE audit.audit_event SET reason = 'tampered'")]
    [InlineData("DELETE FROM audit.audit_event")]
    public async Task NC6_GivenWwOwnerWithoutForcedRls_WhenModifyingAuditEvents_ThenTriggerRaisesWW001(string sql)
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, "ALTER TABLE audit.audit_event NO FORCE ROW LEVEL SECURITY");
        Assert.True(await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM audit.audit_event") > 0, "control: the owner now sees rows");
        var ex = await Sql.RaisesAsync(conn, sql);
        Assert.Equal("WW001", ex.SqlState);
        await tx.RollbackAsync();
    }

    [Fact] // NC-6 owner: TRUNCATE of the ledger meets the statement trigger WW001
    public async Task NC6_GivenWwOwner_WhenTruncatingAuditEvents_ThenTriggerRaisesWW001()
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        await using var tx = await conn.BeginTransactionAsync();
        var ex = await Sql.RaisesAsync(conn, "TRUNCATE audit.audit_event");
        Assert.Equal("WW001", ex.SqlState);
    }

    // ---------------------------------------------------------------- NC-7 operator isolation (PLT-43)

    [Theory]
    [InlineData("SELECT count(*) FROM app.asset")]
    [InlineData("SELECT count(*) FROM audit.audit_event")]
    [InlineData("SELECT count(*) FROM rules.retention_stamp")]
    [InlineData("SELECT count(*) FROM app.app_user")]
    public async Task NC7_GivenWwOperator_WhenReadingTenantData_ThenRaises42501(string sql)
    {
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        var ex = await Sql.RaisesAsync(conn, sql);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact] // NC-7 control: the operator can read the registry
    public async Task NC7_GivenWwOperator_WhenReadingOrganizationRegistry_ThenSucceeds()
    {
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        Assert.True(await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM platform.organization WHERE id = ANY(@ids)", ("ids", new[] { A, B })) == 2);
    }

    // ---------------------------------------------------------------- NC-8 no organization in the unit of work

    [Fact]
    public async Task NC8_GivenUnitOfWorkWithoutOrganization_WhenRun_ThenTenantContextRequired()
    {
        var called = false;
        await Assert.ThrowsAsync<TenantContextRequiredException>(() => fx.Services.GetRequiredService<IUnitOfWork>().RunAsync(Guid.Empty, _ =>
        {
            called = true;
            return Task.FromResult(0);
        }));
        Assert.False(called);
    }

    [Fact]
    public async Task NC8_GivenAppDbContextOutsideScope_WhenQuerying_ThenTenantContextRequiredBeforeSql()
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await Assert.ThrowsAsync<TenantContextRequiredException>(() => db.Set<AppUser>().CountAsync());
        await Assert.ThrowsAsync<TenantContextRequiredException>(() => db.Database.ExecuteSqlRawAsync("SELECT 1"));
        // control: the same query inside a scope works
        await db.BeginTenantScopeAsync(A);
        Assert.True(await db.Set<AppUser>().CountAsync() > 0);
        await db.RollbackTenantScopeAsync();
    }

    // ---------------------------------------------------------------- PLT-09 AC3 pooled connections

    /// <summary>
    /// PLT-09 AC3: one physical pooled connection serves org A then org B. The second scope sees app.org_id = B and
    /// none of A's rows; after the scope ends the connection carries no organization.
    /// </summary>
    [Fact]
    public async Task PLT09_AC3_GivenPooledConnection_WhenScopeAThenScopeB_ThenNoContextOrRowsOfALeak()
    {
        var cs = new NpgsqlConnectionStringBuilder(fx.Db.AppConnectionString("wrenchwell-tests-pool")) { Pooling = true, MaxPoolSize = 1 }.ConnectionString;
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).AddInterceptors(new TenantGuardInterceptor()).Options;

        int pidA;
        await using (var ctx = new AppDbContext(options))
        {
            await ctx.BeginTenantScopeAsync(A);
            pidA = await ctx.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            Assert.True(await ctx.Set<AppUser>().IgnoreQueryFilters().CountAsync() > 0);
            await ctx.CommitTenantScopeAsync();
        }

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.BeginTenantScopeAsync(B);
            var pidB = await ctx.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            Assert.Equal(pidA, pidB); // control: the same physical connection was reused
            var setting = await ctx.Database.SqlQueryRaw<string>("SELECT coalesce(current_setting('app.org_id', true), '') AS \"Value\"").SingleAsync();
            Assert.Equal(B.ToString(), setting);
            var orgs = await ctx.Set<AppUser>().IgnoreQueryFilters().Select(u => u.OrgId).Distinct().ToListAsync();
            Assert.Equal([B], orgs);
            await ctx.CommitTenantScopeAsync();
        }

        await using (var ctx = new AppDbContext(options))
        {
            using var _ = ctx.UnscopedRegistryRead();
            var pid = await ctx.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            Assert.Equal(pidA, pid);
            var setting = await ctx.Database.SqlQueryRaw<string>("SELECT coalesce(current_setting('app.org_id', true), '') AS \"Value\"").SingleAsync();
            Assert.Equal(string.Empty, setting);
            Assert.Equal(0, await ctx.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM app.app_user").SingleAsync());
        }
    }
}
