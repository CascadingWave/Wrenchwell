using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2 (RS isolation; spec 2.3 to 2.5, 9; the Run 6 isolation-coverage scan reads the Run14 folder, F1311): the three new tenant tables
/// app.refrigerant_transaction_addendum, app.refrigerant_cylinder and app.refrigerant_cylinder_event at the database floor. Rows are made
/// through the product API in each organization (a contractor row and its documentation, a cylinder and its receive), then probed as ww_app:
/// A's context reads none of B's rows, an insert of a copy of B's row under A's context raises 42501 (policy WITH CHECK), and each check is
/// paired with a negative control NC1_ (read) or NC2_ (insert of the same copy in B's own context succeeds, rolled back). Copies change the
/// id and the unique keys only (operation_key, cylinder_code), so the probes do not depend on the column list. Synthetic data; probes rolled back.
/// </summary>
public sealed class RefrigerantR2IsolationTests(TestDatabase fx)
{
    private sealed record Seed(LW L, Guid Tx, Guid Addendum, Guid Cylinder, Guid Event);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var l = await LeakWorldAsync(fx, "iso" + key);
            var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, Contractor(AddBody(l.A, l.Type, "2.0000", T(D(20))))), "the contractor row"));
            var doc = await DocumentAsync(fx, l.W, l.A);
            var add = R9Calc.Id(await R12Rec.CreatedAsync(await DocAsync(l.Dana, tx, DocBody(doc, Ds(D(21)))), "the documentation"));
            var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "ISO-" + Hex(6).ToUpperInvariant(), l.Type);
            var ev = await EventOkAsync(l.Dana, cyl, EventBody("receive", T(D(22)), quantity: "30.0000"), "the receive");
            var s = new Seed(l, tx, add, cyl, ev);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private static Guid RowOf(Seed s, string table) => table switch
    {
        "refrigerant_transaction_addendum" => s.Addendum,
        "refrigerant_cylinder" => s.Cylinder,
        _ => s.Event,
    };

    private async Task<string> CopyAsync(Seed b, string table) =>
        await R9Calc.RowCopyAsync(fx, b.L.Org, table, o =>
        {
            if (o.ContainsKey("operation_key")) o["operation_key"] = Guid.NewGuid().ToString();
            if (o.ContainsKey("cylinder_code")) o["cylinder_code"] = "ISO-" + Hex(8).ToUpperInvariant();
            if (o.ContainsKey("supersedes_id")) o["supersedes_id"] = null;
        }, "id = @r", ("r", RowOf(b, table)));

    private async Task<long> CountOfAsync(Guid? context, string table, Guid org) =>
        await fx.AsAppAsync(context, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @o", ("o", org)));

    private async Task<PostgresException?> InsertAsync(Guid context, string table, string copy)
    {
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        return await fx.AsAppAsync(context, c => R9Calc.TryAsync(c, sql, ("j", copy)));
    }

    public static TheoryData<string> Tables() => new() { "refrigerant_transaction_addendum", "refrigerant_cylinder", "refrigerant_cylinder_event" };

    // ================================================================================================ refrigerant_transaction_addendum

    [Fact] // RS isolation: A's context reads none of B's addendum rows; no context reads nothing
    public async Task ISO_RefrigerantTransactionAddendum_GivenContextA_WhenReadingOrgB_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await CountOfAsync(a.L.Org, "refrigerant_transaction_addendum", b.L.Org));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.refrigerant_transaction_addendum")));
    }

    [Fact] // NC1 negative control: B's own context reads B's addendum row
    public async Task NC1_RefrigerantTransactionAddendum_GivenOwnerContextB_WhenReadingOwn_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await CountOfAsync(b.L.Org, "refrigerant_transaction_addendum", b.L.Org) >= 1, "B reads its addendum row");
    }

    [Fact] // RS isolation: a copy of B's addendum inserted under A's context raises 42501
    public async Task ISO_RefrigerantTransactionAddendum_GivenContextA_WhenInsertingOrgBRow_Then42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await InsertAsync(a.L.Org, "refrigerant_transaction_addendum", await CopyAsync(b, "refrigerant_transaction_addendum"));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the same copy under B's own context inserts (rolled back)
    public async Task NC2_RefrigerantTransactionAddendum_GivenOwnerContextB_WhenInsertingOwn_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await InsertAsync(b.L.Org, "refrigerant_transaction_addendum", await CopyAsync(b, "refrigerant_transaction_addendum"));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ refrigerant_cylinder

    [Fact] // RS isolation: A's context reads none of B's cylinders; no context reads nothing
    public async Task ISO_RefrigerantCylinder_GivenContextA_WhenReadingOrgB_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await CountOfAsync(a.L.Org, "refrigerant_cylinder", b.L.Org));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.refrigerant_cylinder")));
    }

    [Fact] // NC1 negative control: B's own context reads B's cylinder
    public async Task NC1_RefrigerantCylinder_GivenOwnerContextB_WhenReadingOwn_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await CountOfAsync(b.L.Org, "refrigerant_cylinder", b.L.Org) >= 1, "B reads its cylinder");
    }

    [Fact] // RS isolation: a copy of B's cylinder under A's context raises 42501; an UPDATE of B's cylinder from A's context reaches no row
    public async Task ISO_RefrigerantCylinder_GivenContextA_WhenInsertingOrUpdatingOrgB_ThenRefused()
    {
        var (a, b) = await OrgsAsync();
        var ex = await InsertAsync(a.L.Org, "refrigerant_cylinder", await CopyAsync(b, "refrigerant_cylinder"));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
        var n = await fx.AsAppAsync(a.L.Org, c => Sql.ExecAsync(c, "UPDATE app.refrigerant_cylinder SET notes = 'probe' WHERE id = @c", ("c", b.Cylinder)));
        Assert.Equal(0, n);
    }

    [Fact] // NC2 negative control: the same copy under B's own context inserts (rolled back)
    public async Task NC2_RefrigerantCylinder_GivenOwnerContextB_WhenInsertingOwn_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await InsertAsync(b.L.Org, "refrigerant_cylinder", await CopyAsync(b, "refrigerant_cylinder"));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ refrigerant_cylinder_event

    [Fact] // RS isolation: A's context reads none of B's cylinder events; no context reads nothing
    public async Task ISO_RefrigerantCylinderEvent_GivenContextA_WhenReadingOrgB_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await CountOfAsync(a.L.Org, "refrigerant_cylinder_event", b.L.Org));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.refrigerant_cylinder_event")));
    }

    [Fact] // NC1 negative control: B's own context reads B's event
    public async Task NC1_RefrigerantCylinderEvent_GivenOwnerContextB_WhenReadingOwn_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await CountOfAsync(b.L.Org, "refrigerant_cylinder_event", b.L.Org) >= 1, "B reads its event");
    }

    [Fact] // RS isolation: a copy of B's event under A's context raises 42501
    public async Task ISO_RefrigerantCylinderEvent_GivenContextA_WhenInsertingOrgBRow_Then42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await InsertAsync(a.L.Org, "refrigerant_cylinder_event", await CopyAsync(b, "refrigerant_cylinder_event"));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the same copy under B's own context inserts (rolled back)
    public async Task NC2_RefrigerantCylinderEvent_GivenOwnerContextB_WhenInsertingOwn_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await InsertAsync(b.L.Org, "refrigerant_cylinder_event", await CopyAsync(b, "refrigerant_cylinder_event"));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ append-only, catalog, calc_run

    [Theory] // RS retention and audit (spec 2.3, 2.5): the addendum and event rows refuse UPDATE and DELETE even in the owner's context (WW001 / WW002 or no privilege); a cylinder refuses DELETE and an update of an immutable key
    [MemberData(nameof(Tables))]
    public async Task ISO_R2Table_GivenOwnerContext_WhenUpdatingOrDeleting_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var row = RowOf(b, table);
        var update = table == "refrigerant_cylinder" ? "UPDATE app.refrigerant_cylinder SET cylinder_code = 'CHANGED-1' WHERE id = @r" : $"UPDATE app.{table} SET operation_key = 'changed' WHERE id = @r";
        Assert.NotNull(await fx.AsAppAsync(b.L.Org, c => R9Calc.TryAsync(c, update, ("r", row))));
        Assert.NotNull(await fx.AsAppAsync(b.L.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE id = @r", ("r", row))));
        Assert.Equal(1L, await fx.AsAppAsync(b.L.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE id = @r", ("r", row))));
    }

    [Theory] // spec 2.9: FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK on id, INSERT for ww_app and no DELETE or TRUNCATE
    [MemberData(nameof(Tables))]
    public async Task ISO_R2Table_GivenCatalog_WhenRead_ThenForceRlsKeysAndGrants(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'app.{table}'::regclass"), "FORCE RLS");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", table)));
        Assert.Equal("org_id,id", await Sql.ScalarAsync<string>(owner, $"""
            SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum WHERE c.conrelid = 'app.{table}'::regclass AND c.contype = 'p'
            """));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%uuid_extract_version(id)%'") >= 1, "a UUIDv7 CHECK on id");
        foreach (var verb in new[] { "DELETE", "TRUNCATE" })
            Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', '{verb}')"), $"no {verb} for ww_app");
        if (table != "refrigerant_cylinder") Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'UPDATE')"), "no UPDATE for ww_app (append-only)");
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'INSERT')"), "INSERT for ww_app");
    }

    [Fact] // spec 9: the leak-rate runs of B are invisible from A's context (calc_run stays under RLS); NC1 B sees its own runs
    public async Task ISO_CalcRun_GivenContextA_WhenReadingOrgBRuns_ThenNoneAndOwnerSees()
    {
        var (a, b) = await OrgsAsync();
        await AddOkAsync(b.L, D(23), "1.0000");
        Assert.Equal(0L, await fx.AsAppAsync(a.L.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.calc_run WHERE org_id = @o", ("o", b.L.Org))));
        Assert.True(await fx.AsAppAsync(b.L.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.calc_run WHERE series_key = @k", ("k", "appliance:" + b.L.A))) >= 1, "B reads its run");
    }
}
