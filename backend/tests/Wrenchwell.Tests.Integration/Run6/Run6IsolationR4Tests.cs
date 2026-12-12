using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4, the M072 tenant tables at the database floor (contract section 1, D22; RPT-03-AC9, PLT-30-AC5, PLT-54-AC9), the
/// Run6IsolationR3Tests pattern per table: "report_schedule", "report_schedule_recipient", "report_schedule_run", "report_delivery",
/// "webhook_subscription", "webhook_event", "webhook_delivery_log", "webhook_cursor", "onboarding_progress". As ww_app with organization A's context,
/// B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or updated (0 rows, or 42501 where no UPDATE grant
/// exists); DELETE is refused. Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_ (write: the insert is
/// not refused by the policy; a raw UPDATE bumps row_version where the column exists, since the row-version trigger answers 40001 otherwise).
/// Rows are seeded through the API and the jobs (a schedule run, a webhook emit and pull, an onboarding start). Synthetic data; probes rolled
/// back. Red until R4.
/// </summary>
public sealed class Run6IsolationR4Tests(TestDatabase fx)
{
    public static TheoryData<string> Tables() =>
        new("report_schedule", "report_schedule_recipient", "report_schedule_run", "report_delivery", "webhook_subscription", "webhook_event", "webhook_delivery_log",
            "webhook_cursor", "onboarding_progress");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Guid> Seeded = [];

    private async Task<Guid> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            var report = await SaveOkAsync(c.Admin, "Isolation seed (QA R4) " + Hex(4), Spec("ds_work_orders", ["number", "status"]));
            var schedule = await ScheduleOkAsync(c.Admin, ScheduleBody("Isolation seed (QA) " + Hex(6), report, [c.Admin2Id]));
            await MakeDueAsync(fx, c.Org, schedule);
            await RunScheduleJobAsync(fx, c.Org);

            var (account, key2, _) = await KeyAsync(c.Admin, c.AdminId, "Isolation feed", "reports.view", "work_orders.view");
            var type = await EventTypeAsync(c.Admin, "workordercreated");
            await Ok2xxAsync(await SubscribeAsync(c.Admin, SubscriptionBody("Isolation hook " + Hex(6), account, [type])), "seed a subscription");
            await OrderAtAsync(fx, c, siteB: false);
            await RunWebhookJobAsync(fx, c.Org);
            using (var http = R6.Machine(fx, key2)) await PullAsync(http, 0);

            await Ok2xxAsync(await WriteAsync(c.Admin, Onboarding, new Dictionary<string, object?> { ["kinds"] = null }), "seed onboarding");
            Seeded[key] = c.Org;
            return c.Org;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Guid A, Guid B)> OrgsAsync() => (await SeedAsync("iso-r4-a"), await SeedAsync("iso-r4-b"));

    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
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

    private async Task<bool> HasColumnAsync(string table, string column)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND column_name = @c",
            ("t", table), ("c", column)) > 0;
    }

    [Theory] // D22 (M072): A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task M072_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M072_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // D22: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M072_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);
        var ex = await fx.AsAppAsync(a, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M072_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);
        var control = await fx.AsAppAsync(b, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // D22: A's UPDATE aimed at B's rows reaches nothing (0 rows), or is refused 42501 where ww_app holds no UPDATE (append-only tables)
    [MemberData(nameof(Tables))]
    public async Task M072_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var set = await HasColumnAsync(table, "row_version") ? "row_version = row_version + 1" : "org_id = org_id";
        var result = await fx.AsAppAsync(a, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                return ((int?)await Sql.ExecAsync(c, $"UPDATE app.{table} SET {set} WHERE org_id = @b", ("b", b)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
                return ((int?)null, e);
            }
        });
        Assert.True(result.Item1 == 0 || result.Item2?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: A's update reaches nothing ({result.Item1} {result.Item2?.SqlState} {result.Item2?.MessageText})");
    }

    [Theory] // NC2 negative control: B's own UPDATE (row_version bumped) reaches its rows where ww_app holds UPDATE; append-only tables hold no UPDATE grant
    [MemberData(nameof(Tables))]
    public async Task NC2_M072_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReachedOrNoGrant(string table)
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var canUpdate = await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'UPDATE')");
        if (!canUpdate)
        {
            Assert.Contains(table, new[] { "webhook_event", "webhook_delivery_log", "report_schedule_run", "report_delivery" });
            return;
        }

        var set = await HasColumnAsync(table, "row_version") ? "row_version = row_version + 1" : "org_id = org_id";
        var ex = await fx.AsAppAsync(b, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                Assert.True(await Sql.ExecAsync(c, $"UPDATE app.{table} SET {set} WHERE org_id = @b", ("b", b)) > 0, $"{table}: B's own update reaches its rows");
                return (PostgresException?)null;
            }
            catch (PostgresException e)
            {
                await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
                return e;
            }
        });
        Assert.True(ex is null || ex.SqlState.StartsWith("WW", StringComparison.Ordinal), $"{table}: the owner's update is not refused by the policy ({ex?.SqlState} {ex?.MessageText})");
    }

    [Theory] // D22: ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE or TRUNCATE grant for ww_app; the primary key leads with org_id
    [MemberData(nameof(Tables))]
    public async Task M072_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        Assert.Equal("true|true|ww_tenant_isolation:ww_app|true|false|false", row.ToLowerInvariant());
        Assert.StartsWith("PRIMARY KEY (org_id", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Theory] // D22: DELETE of own rows is refused for ww_app (42501, no grant); a superuser DELETE is stopped by a guard trigger; the rows remain
    [MemberData(nameof(Tables))]
    public async Task M072_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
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
