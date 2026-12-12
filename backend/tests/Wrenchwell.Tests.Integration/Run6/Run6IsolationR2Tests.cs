using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, the new table "report_budget" (M070, contract 2, Addendum D22; RPT-27-AC7) at the database floor, the Run6IsolationR1Tests pattern:
/// as ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or updated
/// (0 rows); DELETE is refused (42501, and tg_reject_delete for a role that bypasses the grant). Every positive check is paired with an
/// owner-context negative control NC1_ (read) or NC2_ (write) that must reach the rows. Seed rows through the API (POST /reports/budgets).
/// Synthetic data; probes rolled back. Red until R2 exists.
/// </summary>
public sealed class Run6IsolationR2Tests(TestDatabase fx)
{
    private const string Table = "report_budget";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Seeded = [];

    private async Task<Ctx> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            await Inv.OkAsync(await WriteAsync(c.Admin, Budgets, new Dictionary<string, object?>
            {
                ["siteId"] = c.SiteA, ["periodStart"] = "2026-03-01", ["category"] = "labor", ["amountUsd"] = 1000.00m, ["note"] = "Isolation seed (QA)", ["reason"] = null,
            }), "seed a budget");
            Seeded[key] = c;
            return c;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Ctx A, Ctx B)> OrgsAsync() => (await SeedAsync("iso-r2-a"), await SeedAsync("iso-r2-b"));

    private async Task<string> RowAsync(Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{Table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{Table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        o["category"] = "parts";
        o["period_start"] = "2099-01-01";
        return o.ToJsonString();
    }

    private async Task<string> InsertSqlAsync()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", Table));
        Assert.NotEmpty(cols);
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.{Table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{Table}, @j::jsonb)";
    }

    private static async Task<PostgresException?> TryAsync(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        try
        {
            await Sql.ExecAsync(c, sql, args);
            await Sql.ExecAsync(c, "RELEASE SAVEPOINT probe");
            return null;
        }
        catch (PostgresException ex)
        {
            await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
            return ex;
        }
    }

    [Fact] // RPT-27-AC7 / D22 (M070): A's context reads none of B's budget rows; no context reads nothing
    public async Task RPT27_AC7_M070_GivenContextA_WhenReadingOrgBBudgets_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's budget rows
    public async Task NC1_M070_GivenOwnerContextB_WhenReadingOwnBudgets_ThenRowsVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.Org))) > 0);
    }

    [Fact] // RPT-27-AC7 / D22: a copy of a B budget row inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task RPT27_AC7_M070_GivenContextA_WhenInsertingBudgetForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync();
        var json = await RowAsync(b.Org);

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    public async Task NC2_M070_GivenOwnerContextB_WhenInsertingOwnBudget_ThenNotRefusedByPolicy()
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync();
        var json = await RowAsync(b.Org);

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Fact] // RPT-27-AC7 / D22: A's UPDATE aimed at B's budget rows reaches nothing (committed, 0 rows)
    public async Task RPT27_AC7_M070_GivenContextA_WhenUpdatingOrgBBudgets_ThenZeroRows()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, $"UPDATE app.{Table} SET note = note WHERE org_id = @b", ("b", b.Org)), commit: true));
    }

    [Fact] // NC2 negative control: from B's own context the same UPDATE reaches B's rows (rolled back)
    public async Task NC2_M070_GivenOwnerContextB_WhenUpdatingOwnBudgets_ThenRowsReached()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, $"UPDATE app.{Table} SET note = note, row_version = row_version + 1 WHERE org_id = @b", ("b", b.Org))) > 0);
    }

    [Fact] // D22: ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE or TRUNCATE grant for ww_app; the primary key leads with org_id
    public async Task RPT27_D22_M070_GivenCatalog_WhenRead_ThenRlsGrantsAndKey()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", Table));
        Assert.Equal("true|true|ww_tenant_isolation:ww_app|true|false|false", row.ToLowerInvariant());
        Assert.StartsWith("PRIMARY KEY (org_id, ", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", Table)), StringComparison.Ordinal);
    }

    [Fact] // RPT-27-AC4 / D22: DELETE is refused for ww_app (42501, no grant); a superuser DELETE is stopped by tg_reject_delete; the rows remain
    public async Task RPT27_AC4_M070_GivenOwnBudgets_WhenDeleted_ThenRefusedForWwAppAndByTrigger()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, $"DELETE FROM app.{Table} WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{Table} WHERE org_id = @o", ("o", b.Org));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
        Assert.True(await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table}") > 0);
    }
}
