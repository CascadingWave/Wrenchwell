using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3 (RS isolation; spec 2.6; the Run 6 isolation-coverage scan reads the Run14 folder, F1311): the two new tenant tables
/// app.calc_selftest_run and app.refrigerant_restatement at the database floor. Rows are made through the product (a self-test by the
/// administrator; a late entry, the recompute and the restatement notice job), then probed as ww_app: A's context reads none of B's rows and
/// no context reads nothing; a copy of B's row inserted under A's context raises 42501 (policy WITH CHECK); each check is paired with a negative
/// control NC1_ (B reads its own row) or NC2_ (the same copy under B's own context inserts, rolled back). Copies change the id and the unique
/// keys only (operation_id, the run pair). Synthetic data; probes rolled back.
/// </summary>
public sealed class RefrigerantR3IsolationTests(TestDatabase fx)
{
    private sealed record Seed(LW L, Guid SelfTest, Guid Restatement);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var l = await LeakWorldAsync(fx, "3iso" + key);
            var self = R9Calc.Id(await R12Rec.CreatedAsync(await SelfTestAsync(l.Dana), "the self-test"));
            await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "8.0000", T(Date(6, 5)))), "5 Jun");
            Now = T(Date(10, 14), 9);
            await PostAsync(l.Dana, AddBody(l.A, l.Type, "12.0000", T(Date(4, 10)), lateReason: "Missed sheet"));
            await RecomputeJobAsync(l.Org);
            await NoticeJobAsync(l.Org);
            var rest = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.refrigerant_restatement ORDER BY created_at LIMIT 1"));
            var s = new Seed(l, self, rest);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private static Guid RowOf(Seed s, string table) => table == "calc_selftest_run" ? s.SelfTest : s.Restatement;

    private async Task<string> CopyAsync(Seed b, string table) =>
        await R9Calc.RowCopyAsync(fx, b.L.Org, table, o =>
        {
            if (o.ContainsKey("operation_id")) o["operation_id"] = Guid.NewGuid().ToString(); // the run pair of a restatement copy stays (NC2 accepts its 23505)
        },"id = @r", ("r", RowOf(b, table)));

    private async Task<long> CountOfAsync(Guid? context, string table, Guid org) =>
        await fx.AsAppAsync(context, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @o", ("o", org)));

    private async Task<PostgresException?> InsertAsync(Guid context, string table, string copy)
    {
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        return await fx.AsAppAsync(context, c => R9Calc.TryAsync(c, sql, ("j", copy)));
    }

    // ================================================================================================ calc_selftest_run

    [Fact] // RS isolation: A's context reads none of B's self-test runs; no context reads nothing
    public async Task ISO_CalcSelftestRun_GivenContextA_WhenReadingOrgB_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await CountOfAsync(a.L.Org, "calc_selftest_run", b.L.Org));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.calc_selftest_run")));
    }

    [Fact] // NC1 negative control: B's own context reads B's self-test run
    public async Task NC1_CalcSelftestRun_GivenOwnerContextB_WhenReadingOwn_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await CountOfAsync(b.L.Org, "calc_selftest_run", b.L.Org) >= 1, "B reads its self-test run");
    }

    [Fact] // RS isolation: a copy of B's self-test run inserted under A's context raises 42501
    public async Task ISO_CalcSelftestRun_GivenContextA_WhenInsertingOrgBRow_Then42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await InsertAsync(a.L.Org, "calc_selftest_run", await CopyAsync(b, "calc_selftest_run"));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the same copy under B's own context inserts (rolled back)
    public async Task NC2_CalcSelftestRun_GivenOwnerContextB_WhenInsertingOwn_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await InsertAsync(b.L.Org, "calc_selftest_run", await CopyAsync(b, "calc_selftest_run"));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ refrigerant_restatement

    [Fact] // RS isolation: A's context reads none of B's restatement rows; no context reads nothing
    public async Task ISO_RefrigerantRestatement_GivenContextA_WhenReadingOrgB_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await CountOfAsync(a.L.Org, "refrigerant_restatement", b.L.Org));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.refrigerant_restatement")));
    }

    [Fact] // NC1 negative control: B's own context reads B's restatement row
    public async Task NC1_RefrigerantRestatement_GivenOwnerContextB_WhenReadingOwn_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await CountOfAsync(b.L.Org, "refrigerant_restatement", b.L.Org) >= 1, "B reads its restatement row");
    }

    [Fact] // RS isolation: a copy of B's restatement row inserted under A's context raises 42501
    public async Task ISO_RefrigerantRestatement_GivenContextA_WhenInsertingOrgBRow_Then42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await InsertAsync(a.L.Org, "refrigerant_restatement", await CopyAsync(b, "refrigerant_restatement"));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: B's own context inserting a copy reaches the table (the pair key refuses the duplicate 23505, not 42501), rolled back
    public async Task NC2_RefrigerantRestatement_GivenOwnerContextB_WhenInsertingOwn_ThenPastThePolicy()
    {
        var (_, b) = await OrgsAsync();
        var ex = await InsertAsync(b.L.Org, "refrigerant_restatement", await CopyAsync(b, "refrigerant_restatement"));
        Assert.True(ex is null || ex.SqlState == PostgresErrorCodes.UniqueViolation, $"the owner's insert passes the policy: {ex?.SqlState} {ex?.MessageText}");
    }
}
