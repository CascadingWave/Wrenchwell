using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, migration M059_InventoryCore.sql at the database floor (CO-1-AC8, INV-09-AC8, INV-10-AC8, INV-12-AC10), following the Run 4
/// R8IsolationTests precedent: for every new M059 table, as ww_app with organization A's context, B's rows cannot be read, inserted (copy of a
/// B row -> 42501 by the policy WITH CHECK) or updated (0 rows); DELETE is refused (42501, no DELETE grant). Every positive check is paired with
/// an owner-context negative control whose method name starts NC1_ (read) or NC2_ (write), as scripts/ci/check-negative-controls.sh NC1 NC2
/// expects; an NC2 copy of app.part without RLS must leak B's rows (the detector is not blind). The ledger (stock_transaction) and the
/// projection (stock_balance) refuse UPDATE for ww_app altogether. Seed rows are made through the API (stock_reservation, whose logic is R2,
/// by a direct insert under B's own context). Synthetic data only; every probe write is rolled back.
/// </summary>
public sealed class R1IsolationTests(TestDatabase fx)
{
    private static readonly string[] Tables =
    [
        "unit_of_measure", "part", "part_uom_conversion", "part_supplier_number", "stock_location", "part_storeroom_setting", "part_cost",
        "stock_transaction", "stock_balance", "stock_reservation",
    ];

    /// <summary>Tables ww_app may UPDATE (the ledger is append-only, the balance is written by the trigger only).</summary>
    private static readonly string[] Updatable = [.. Tables.Where(t => t is not ("stock_transaction" or "stock_balance"))];

    /// <summary>Tables ww_app may INSERT into (the balance is written by the definer trigger only).</summary>
    private static readonly string[] Insertable = [.. Tables.Where(t => t != "stock_balance")];

    public static TheoryData<string> AllTables() => new(Tables);

    public static TheoryData<string> UpdatableTables() => new(Updatable);

    public static TheoryData<string> InsertableTables() => new(Insertable);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Seeded = [];

    private async Task<Ctx> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, key);
            var part = await PartAsync(x);
            await StatusAsync(await ConversionAsync(x.Admin, part, x.Case, 12m), HttpStatusCode.Created, "conversion");
            await OkAsync(await x.Admin.PostAsync($"{Parts}/{part}/supplier-numbers", new { supplierName = "Acme Bearings", supplierPartNumber = "AC-1", note = (string?)null }), "supplier");
            var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
            await OkAsync(await x.Admin.PutAsync($"{Parts}/{part}/storerooms/{room}",
                new { minQuantity = 1m, maxQuantity = 10m, leadTimeDays = 3, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null }), "setting");
            await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.5m);
            await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
                INSERT INTO app.stock_reservation (org_id, id, part_id, storeroom_id, quantity, state, state_changed_at, created_by, updated_by)
                VALUES (@o, uuidv7(), @p, @r, 2, 'active', now(), @a, @a)
                """, ("o", x.Org), ("p", part), ("r", room), ("a", x.O.Org.AdminId)), commit: true);
            Seeded[key] = x;
            return x;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Ctx A, Ctx B)> OrgsAsync() => (await SeedAsync("m059-iso-a"), await SeedAsync("m059-iso-b"));

    private async Task<JsonObject> AnyRowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        return (JsonNode.Parse(text) as JsonObject)!;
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

    /// <summary>A probe copy: a new id and new unique text keys where the table has them (the copy never collides on a key).</summary>
    private static string Copy(JsonObject row)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("idempotency_key")) o["idempotency_key"] = $"probe-{tag}:1";
        if (o.ContainsKey("part_number")) o["part_number"] = "PROBE-" + tag;
        if (o.ContainsKey("short_code") && o["short_code"] is not null) o["short_code"] = "X-" + tag;
        if (o.ContainsKey("code")) o["code"] = "PR" + tag;
        if (o.ContainsKey("supplier_part_number")) o["supplier_part_number"] = "PR-" + tag;
        return o.ToJsonString();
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

    // ---------------------------------------------------------------- read

    [Theory] // CO-1-AC8 / INV-09-AC8 / INV-10-AC8: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows (the read test above is not blind)
    [MemberData(nameof(AllTables))]
    public async Task NC1_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))) > 0, $"B sees its own app.{table} rows");
    }

    // ---------------------------------------------------------------- insert

    [Theory] // CO-1-AC8: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(InsertableTables))]
    public async Task CO1_AC8_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(InsertableTables))]
    public async Task NC2_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    // ---------------------------------------------------------------- update

    [Theory] // CO-1-AC8: A's UPDATE aimed at B's rows reaches nothing (committed, 0 rows)
    [MemberData(nameof(UpdatableTables))]
    public async Task CO1_AC8_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET org_id = org_id WHERE org_id = @b", ("b", b.Org)), commit: true));
    }

    [Theory] // NC2 negative control: from B's own context the same UPDATE reaches B's rows (rolled back)
    [MemberData(nameof(UpdatableTables))]
    public async Task NC2_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReached(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.Org))) > 0, $"B reaches its own app.{table} rows"); // the row-version trigger needs the +1
    }

    [Theory] // INV-11-AC4 / CO-1-AC8: the ledger and the balance projection refuse UPDATE for ww_app even in the owner's own context (42501 or WW001)
    [InlineData("stock_transaction")]
    [InlineData("stock_balance")]
    public async Task INV11_AC4_GivenOwnContext_WhenLedgerOrBalanceUpdated_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.Org, c => TryAsync(c, $"UPDATE app.{table} SET org_id = org_id WHERE org_id = @b", ("b", b.Org)));
        Assert.True(ex?.SqlState is "42501" or "WW001", $"app.{table} UPDATE refused: {ex?.SqlState} {ex?.MessageText}");
    }

    // ---------------------------------------------------------------- delete and catalog

    [Theory] // INV-01-AC7 / CO-1-AC8: DELETE is refused for ww_app (42501, no DELETE grant); a role that bypasses RLS is stopped by tg_reject_delete (WW...); the rows remain
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org)));
        // Gate 4 K252 (CSE-R5-08): stock_reservation is purge-supported, so ww_app holds DELETE and every delete outside an approved purge
        // is refused by rules.tg_guard_retention_delete (WW002); every other table keeps no DELETE grant (42501)
        if (table == "stock_reservation") Assert.Equal("WW002", ex.SqlState);
        else Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.Org));
        Assert.True(before > 0);
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org));
        Assert.StartsWith("WW", trig.SqlState, StringComparison.Ordinal);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.Org)));
    }

    [Theory] // CO-1-AC8: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app; no DELETE/TRUNCATE for ww_app; nothing for PUBLIC or ww_operator; the primary key leads with org_id
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_GivenM059_WhenReadingTheCatalog_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        // stock_balance also carries ww_owner_balance (FOR ALL TO ww_owner, same org predicate): the SECURITY DEFINER ledger trigger runs as ww_owner
        // and FORCE RLS would otherwise refuse its upsert (Database Engineer, M059); ww_app still has only ww_tenant_isolation
        var policies = table == "stock_balance" ? "ww_owner_balance:ww_owner;ww_tenant_isolation:ww_app" : "ww_tenant_isolation:ww_app";
        var delete = table == "stock_reservation" ? "true" : "false"; // Gate 4 K252: the one purge-supported Run 5 table (guarded by tg_guard_retention_delete)
        Assert.Equal($"true|true|{policies}|true|{delete}|false", row.ToLowerInvariant());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = @t
            """, ("t", table)));
        Assert.StartsWith("PRIMARY KEY (org_id, ", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Fact] // CO-1-AC8: the ledger grants are SELECT and INSERT only, the balance SELECT only (INV-11-AC4)
    public async Task INV11_AC4_GivenCatalog_WhenLedgerAndBalanceGrantsRead_ThenSelectInsertAndSelectOnly()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        const string grants = """
            SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants
            WHERE grantee = 'ww_app' AND table_schema = 'app' AND table_name = @t
            """;
        Assert.Equal("INSERT,SELECT", await Sql.ScalarAsync<string>(owner, grants, ("t", "stock_transaction")));
        Assert.Equal("SELECT", await Sql.ScalarAsync<string>(owner, grants, ("t", "stock_balance")));
    }

    [Fact] // CO-1-AC8: every foreign key of the M059 tables leads with org_id, so no reference leaves the organization
    public async Task CO1_AC8_GivenM059_WhenReadingForeignKeys_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND conrelid::regclass::text = ANY(@t) ORDER BY 1
            """, ("t", Tables.Select(t => "app." + t).ToArray()));
        Assert.True(keys.Count >= 10, $"the M059 keys exist: {string.Join("; ", keys)}");
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[1], StringComparison.Ordinal));
    }

    [Fact] // NC2 (CO-1-AC8 "the detector is not blind"): a copy of app.part without RLS leaks B's rows to A's context, while the real table shows none
    public async Task NC2_GivenPartCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksB_ButRealTableDoesNot()
    {
        var (a, b) = await OrgsAsync();
        const string copy = "test_support.part_copy_r5";
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await Sql.ExecAsync(owner, "CREATE SCHEMA IF NOT EXISTS test_support");
            await Sql.ExecAsync(owner, "GRANT USAGE ON SCHEMA test_support TO ww_app");
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {copy}");
            await Sql.ExecAsync(owner, $"CREATE TABLE {copy} AS SELECT * FROM app.part WITH NO DATA");
            await Sql.ExecAsync(owner, $"GRANT SELECT, INSERT ON {copy} TO ww_app");
        }

        try
        {
            foreach (var org in new[] { a.Org, b.Org })
            {
                await fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"INSERT INTO {copy} SELECT * FROM app.part"), commit: true);
            }

            var (copyB, realB) = await fx.AsAppAsync(a.Org, async c => (
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {copy} WHERE org_id = @b", ("b", b.Org)),
                await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.part WHERE org_id = @b", ("b", b.Org))));
            Assert.True(copyB > 0, "the copy without RLS must leak B's rows; if it does not, the suite proves nothing");
            Assert.Equal(0L, realB);
        }
        finally
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {copy}");
        }
    }

    // ---------------------------------------------------------------- API floor (INV-09-AC8, INV-12-AC10, CO-1-AC9)

    [Fact] // INV-09-AC8 / CO-1-AC9: a B user requesting A's storeroom (bin create, setting) or A's part answers 404 with the body of a missing record; B's lists never contain A's rows
    public async Task INV09_AC8_GivenOrgBUser_WhenTouchingOrgARecords_Then404SameBodyAndListsOmit()
    {
        var (a, b) = await OrgsAsync();
        var aRoom = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.stock_location WHERE kind = 'storeroom' LIMIT 1"));
        var aPart = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part LIMIT 1"));
        var bPart = await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part LIMIT 1"));
        var missing = Guid.CreateVersion7();

        Assert.Equal(await NotFoundBodyAsync(await CreateBinAsync(b.Admin, missing), "bin under missing"), await NotFoundBodyAsync(await CreateBinAsync(b.Admin, aRoom), "bin under A storeroom"));
        Assert.Equal(await NotFoundBodyAsync(await b.Admin.GetAsync($"{Parts}/{missing}"), "missing part"), await NotFoundBodyAsync(await b.Admin.GetAsync($"{Parts}/{aPart}"), "A part"));
        var setting = new { minQuantity = 1m, maxQuantity = 2m, leadTimeDays = 1, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null };
        Assert.Equal(await NotFoundBodyAsync(await b.Admin.PutAsync($"{Parts}/{bPart}/storerooms/{missing}", setting), "setting missing storeroom"),
            await NotFoundBodyAsync(await b.Admin.PutAsync($"{Parts}/{bPart}/storerooms/{aRoom}", setting), "setting A storeroom"));

        Assert.DoesNotContain(await ListAsync(b.Admin, Inv.Locations), l => Id(l) == aRoom);
        Assert.DoesNotContain(await ListAsync(b.Admin, Parts), p => Id(p) == aPart);
        Assert.Contains(await ListAsync(a.Admin, Inv.Locations), l => Id(l) == aRoom); // control
    }
}
