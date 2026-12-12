using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3, the seven M071 tables at the database floor (contract 7, Addendum D22; RPT-02-AC9, RPT-19-AC8, RPT-22-AC8, RPT-04-AC8), the
/// Run6IsolationR2Tests pattern per table: "saved_report", "report_share", "dashboard", "dashboard_tile", "kpi_alert_rule",
/// "kpi_alert_recipient", "kpi_alert_firing". As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row:
/// 42501 by the policy WITH CHECK) or updated (0 rows); DELETE is refused. Every positive check is paired with an owner-context negative control
/// NC1_ (read) or NC2_ (write) that must reach the rows. Rows are seeded through the API (saved report + share, a custom dashboard and the
/// seeded role defaults, an alert rule with a recipient) and the snapshot job (the firing). Synthetic data; probes rolled back. Red until R3.
/// </summary>
public sealed class Run6IsolationR3Tests(TestDatabase fx)
{
    public static TheoryData<string> Tables() =>
        new("saved_report", "report_share", "dashboard", "dashboard_tile", "kpi_alert_rule", "kpi_alert_recipient", "kpi_alert_firing");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Guid> Seeded = [];

    private async Task<Guid> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var f = await R2Fix.FixtureAsync(fx, key);
            await OpenOrdersAsync(fx, f, 2, siteB: false, new JsonObject { ["site_id"] = f.Site, ["location_id"] = f.Loc });
            var report = await SaveOkAsync(f.Admin, "Isolation seed (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number", "status"]));
            await Inv.OkAsync(await ShareAsync(f.Admin, $"{Saved}/{report}", [await RoleIdAsync(fx, f.Org, BaselineRoles.Supervisor)]), "seed a share");
            await DashboardOkAsync(f.Admin, "Isolation seed (QA) " + R2Fix.Hex(4), Tile("kpi", Backlog));
            await Inv.OkAsync(await CreateAlertAsync(f.Admin, AlertBody(Backlog, f.Site, "above", 0m, [f.C.AdminId])), "seed an alert rule");
            await RunSnapshotJobAsync(fx, f.Org);
            Seeded[key] = f.Org;
            return f.Org;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Guid A, Guid B)> OrgsAsync() => (await SeedAsync("iso-r3-a"), await SeedAsync("iso-r3-b"));

    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        return o.ToJsonString();
    }

    private async Task<string> InsertSqlAsync(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", table));
        Assert.NotEmpty(cols);
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.{table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{table}, @j::jsonb)";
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

    [Theory] // D22 (M071): A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task M071_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M071_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // D22: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M071_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);

        var ex = await fx.AsAppAsync(a, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M071_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);

        var control = await fx.AsAppAsync(b, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // D22: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [MemberData(nameof(Tables))]
    public async Task M071_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                Assert.Equal(0, await Sql.ExecAsync(c, $"UPDATE app.{table} SET org_id = org_id WHERE org_id = @b", ("b", b)));
                return (PostgresException?)null;
            }
            catch (PostgresException e)
            {
                await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
                return e;
            }
        });
        Assert.True(ex is null || ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: A's update reaches nothing ({ex?.SqlState} {ex?.MessageText})");
    }

    [Theory] // D22: ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE or TRUNCATE grant for ww_app; the primary key leads with org_id
    [MemberData(nameof(Tables))]
    public async Task M071_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        Assert.Equal("true|true|ww_tenant_isolation:ww_app|true|false|false", row.ToLowerInvariant());
        Assert.StartsWith("PRIMARY KEY (org_id, ", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Fact] // contract 5: kpi_alert_firing is append-only: ww_app holds SELECT and INSERT only (no UPDATE); a superuser UPDATE is stopped by a guard trigger
    public async Task M071_GivenFiringTable_WhenRead_ThenAppendOnly()
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.kpi_alert_firing', 'UPDATE')"));
        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, "UPDATE app.kpi_alert_firing SET org_id = org_id WHERE org_id = @o", ("o", b));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
    }

    [Theory] // D22: DELETE of own rows is refused for ww_app (42501, no grant); a superuser DELETE is stopped by tg_reject_delete; the rows remain
    [MemberData(nameof(Tables))]
    public async Task M071_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
        Assert.True(await fx.CountAsync(b, $"SELECT count(*) FROM app.{table}") > 0);
    }
}
