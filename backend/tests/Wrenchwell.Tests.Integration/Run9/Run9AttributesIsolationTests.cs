using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2, PEN-17-AC5 and PEN-18-AC4 (RS isolation): the new tenant tables "attribute_definition", "attribute_value_history" and
/// "pack_transaction_type" at the database floor and through the API (the Run9CalculationsIsolationTests pattern). As ww_app with organization
/// A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or changed (0 rows, or no grant);
/// DELETE is refused (no grant); the catalog facts hold (FORCE RLS, primary key (org_id, id), UUIDv7 CHECK, policy ww_tenant_isolation,
/// no DELETE privilege for ww_app). Through the API, an administrator of B and an administrator of A limited to Main Plant (RTU-3 is at South)
/// get the same 404 body as an unknown asset id on the attribute history and value list; an organization with test_pack off lists no pack
/// transaction type and its typed post answers 404 with the body of an unknown type code; the out-of-site user's typed post at South answers
/// the same. Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_ (write). Seeded through the API on the
/// mutable-clock host; synthetic data; probes rolled back. Red until R2.
/// </summary>
public sealed class Run9AttributesIsolationTests(TestDatabase fx)
{
    private sealed record Seed(R2TransactionTypeTests.Stock S, Guid Posting);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key, bool packOn = true)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var s = await R2TransactionTypeTests.StockAsync(fx, key, packOn);
            var posting = Guid.Empty;
            if (packOn)
            {
                R9Clk.Now = R9Clk.Utc(2027, 3, 2, 16);
                await R9Calc.OkAsync(await PostAttributeAsync(s.X.AdminA, s.Appliance, FullCharge, "25.00", "2027-01-01", "changed"), "full_charge 25.00");
                R9Clk.Now = R9Clk.Utc(2027, 3, 3, 16);
                await R9Calc.OkAsync(await PostAttributeAsync(s.X.AdminA, s.Appliance, FullCharge, "22.50", "2027-01-01", "correction", "Nameplate misread; photo attached"), "full_charge correction");
                R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
                posting = Inv.TxId(await R9Calc.OkAsync(await R2TransactionTypeTests.IssueAsync(s.Keeper,
                    R2TransactionTypeTests.MoveBody(s, -4.2500m, AddToAppliance, s.Appliance)), "typed issue"));
            }

            var seed = new Seed(s, posting);
            Seeded[key] = seed;
            return seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("attr-iso-a"), await SeedAsync("attr-iso-b"));

    /// <summary>A copy of one of <paramref name="org"/>'s rows made insertable apart from the policy (fresh code, fresh date, no supersession).</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "attribute_definition" => RowCopyAsync(fx, org, "app", table, o => o["code"] = "qa_copy_" + R9Clk.Hex(8)),
        "attribute_value_history" => RowCopyAsync(fx, org, "app", table, o =>
        {
            o["effective_from"] = "2030-0" + Random.Shared.Next(1, 9) + "-1" + Random.Shared.Next(0, 9);
            o["edit_kind"] = "changed";
            o["supersedes_id"] = null;
            o["reason"] = null;
        }, "edit_kind = 'changed'"),
        "pack_transaction_type" => RowCopyAsync(fx, org, "app", table, o => o["code"] = "qa_copy_" + R9Clk.Hex(8)),
        _ => throw new ArgumentOutOfRangeException(nameof(table)),
    };

    // ================================================================================================ database floor

    [Theory] // PEN-17-AC5 / PEN-18-AC4: A's context reads none of B's rows; no context reads nothing
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task PEN17_AC5_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.S.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.S.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task NC1_PEN17_AC5_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.S.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.S.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // PEN-17-AC5: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task PEN17_AC5_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.S.X.Org);
        var ex = await fx.AsAppAsync(a.S.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task NC2_PEN17_AC5_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.S.X.Org);
        var control = await fx.AsAppAsync(b.S.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // PEN-17-AC5: A's UPDATE aimed at B's rows changes nothing (0 rows, or 42501 where ww_app holds no UPDATE on the column)
    [InlineData("attribute_definition", "label = label")]
    [InlineData("attribute_value_history", "recompute_status = recompute_status")]
    [InlineData("pack_transaction_type", "label = label")]
    public async Task PEN17_AC5_GivenContextA_WhenUpdatingOrgBRows_ThenNothingChanged(string table, string set)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.S.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET {set} WHERE org_id = @b", ("b", b.S.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });
        Assert.True((ex is null && rows == 0) || ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: 0 rows or 42501, got {rows} {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // PEN-17-AC5: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task PEN17_AC5_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.S.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.S.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // spec 2.4 / 2.5 catalog facts: FORCE ROW LEVEL SECURITY, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, policy ww_tenant_isolation, no DELETE privilege for ww_app
    [InlineData("attribute_definition")]
    [InlineData("attribute_value_history")]
    [InlineData("pack_transaction_type")]
    public async Task PEN17_AC5_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT to_regclass('app.{table}') IS NOT NULL"), $"app.{table} exists");
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'app.{table}'::regclass"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = 'app.{table}'::regclass AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
    }

    // ================================================================================================ API (PEN-17-AC5)

    private static async Task<string> UnknownHistoryBodyAsync(ApiClient c)
    {
        var body = await Inv.NotFoundBodyAsync(await c.GetAsync(AttributePath(Guid.CreateVersion7(), FullCharge) + "/history"), "unknown asset history");
        Assert.Contains(Problem404, body, StringComparison.Ordinal);
        return body;
    }

    [Fact] // PEN-17-AC5: an administrator of B and A's Main-Plant-only administrator read RTU-3's full_charge history and value list: 404 with the unknown-id body, no row; nothing written by a stranger's correction
    public async Task PEN17_AC5_GivenStrangers_WhenReadingHistory_Then404UnknownBody()
    {
        var (a, b) = await OrgsAsync();
        var rows = await fx.CountAsync(a.S.X.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s", ("s", a.S.Appliance));
        foreach (var (who, c) in new[] { ("org B", b.S.X.AdminA), ("out of site", a.S.X.OutOfSite) })
        {
            var unknown = await UnknownHistoryBodyAsync(c);
            Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync(AttributePath(a.S.Appliance, FullCharge) + "/history"), $"{who} reads the history"));
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{V1}/assets/{a.S.Appliance}/attributes?asOf=2027-03-10")).StatusCode);
            R9Clk.Now = R9Clk.Utc(2027, 3, 20, 16);
            Assert.Equal(HttpStatusCode.NotFound, (await PostAttributeAsync(c, a.S.Appliance, FullCharge, "20.00", "2027-01-01", "correction", "Stranger correction attempt")).StatusCode);
        }

        Assert.Equal(rows, await fx.CountAsync(a.S.X.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s", ("s", a.S.Appliance)));
    }

    [Fact] // NC1 negative control (PEN-17-AC5): A's administrator reads the history (200, the 2 rows "25.00" and "22.50") and the value in force "22.50"
    public async Task NC1_PEN17_AC5_GivenOwnerAdministrator_WhenReadingHistory_ThenTwoRows()
    {
        var (a, _) = await OrgsAsync();
        var history = await HistoryAsync(a.S.X.AdminA, a.S.Appliance, FullCharge);
        // Run 9 R2 (QA test fix, run-order isolation): the shared seed may also hold NC2's own later changed row (2027-04..08), so the check is
        // scoped to the seed's rows effective 2027-01-01 (the changed "25.00" and its correction "22.50")
        Assert.Equal(["22.50", "25.00"], history.Where(h => R9Calc.S(h, "effectiveFrom") == "2027-01-01").Select(h => R9Calc.S(h, "value")!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("22.50", await ValueAtAsync(a.S.X.AdminA, a.S.Appliance, FullCharge, "2027-03-10"));
    }

    [Fact] // NC2 negative control (PEN-17-AC5): A's administrator writes a changed row (2xx), so the stranger 404 is the guard and not a broken route
    public async Task NC2_PEN17_AC5_GivenOwnerAdministrator_WhenWriting_ThenStored()
    {
        var (a, _) = await OrgsAsync();
        R9Clk.Now = R9Clk.Utc(2027, 3, 21, 16);
        var date = "2027-0" + Random.Shared.Next(4, 9) + "-0" + Random.Shared.Next(1, 9);
        await R9Calc.OkAsync(await PostAttributeAsync(a.S.X.AdminA, a.S.Appliance, FullCharge, "23.00", date, "changed"), "owner writes a changed row");
        Assert.Equal(1L, await fx.CountAsync(a.S.X.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND effective_from = @d::date", ("s", a.S.Appliance), ("d", date)));
    }

    // ================================================================================================ API (PEN-18-AC4)

    [Fact] // PEN-18-AC4: an organization without test_pack lists no pack transaction type; its typed post answers 404 with the same body as an unknown type code; no ledger row
    public async Task PEN18_AC4_GivenPackOff_WhenListingAndPosting_ThenNoTypesAnd404Parity()
    {
        var off = await SeedAsync("attr-iso-off", packOn: false);
        var types = await R9Calc.ListAsync(off.S.X.AdminA, TransactionTypes);
        Assert.DoesNotContain(types, t => ((string?)t["code"])?.StartsWith("test_pack", StringComparison.Ordinal) == true);

        var rows = await Inv.LedgerRowsAsync(fx, off.S.X.Org, off.S.Part);
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        var unknown = await Inv.NotFoundBodyAsync(await R2TransactionTypeTests.IssueAsync(off.S.Keeper, R2TransactionTypeTests.MoveBody(off.S, -1.0000m, "test_pack_no_such_type", off.S.Appliance)), "unknown type");
        var packOff = await Inv.NotFoundBodyAsync(await R2TransactionTypeTests.IssueAsync(off.S.Keeper, R2TransactionTypeTests.MoveBody(off.S, -1.0000m, AddToAppliance, off.S.Appliance)), "pack-off typed post");
        Assert.Equal(unknown, packOff);
        Assert.Equal(rows, await Inv.LedgerRowsAsync(fx, off.S.X.Org, off.S.Part));
    }

    [Fact] // PEN-18-AC4: A's administrator limited to Main Plant posts the typed issue at South's CYL-22: 404 with the body of an unknown type code (from the same user), no row
    public async Task PEN18_AC4_GivenOutOfSiteUser_WhenTypedPosting_Then404Parity()
    {
        var (a, _) = await OrgsAsync();
        var rows = await Inv.LedgerRowsAsync(fx, a.S.X.Org, a.S.Part);
        R9Clk.Now = R9Clk.Utc(2027, 3, 22, 16);
        var c = a.S.X.OutOfSite;
        var unknown = await Inv.NotFoundBodyAsync(await R2TransactionTypeTests.IssueAsync(c, R2TransactionTypeTests.MoveBody(a.S, -1.0000m, "test_pack_no_such_type", a.S.Appliance)), "unknown type");
        var outOfSite = await Inv.NotFoundBodyAsync(await R2TransactionTypeTests.IssueAsync(c, R2TransactionTypeTests.MoveBody(a.S, -1.0000m, AddToAppliance, a.S.Appliance)), "out-of-site typed post");
        Assert.Equal(unknown, outOfSite);
        Assert.Equal(rows, await Inv.LedgerRowsAsync(fx, a.S.X.Org, a.S.Part));
    }

    [Fact] // NC1/NC2 negative controls (PEN-18-AC4): A's administrator lists the three test_pack types; A's South storekeeper posts the typed issue (2xx) and B's list holds none of A's type ids
    public async Task NC1_PEN18_AC4_GivenOwner_WhenListingAndPosting_ThenTypesAndRow()
    {
        var (a, b) = await OrgsAsync();
        var types = await R9Calc.ListAsync(a.S.X.AdminA, TransactionTypes);
        foreach (var code in new[] { AddToAppliance, RecoverFromAppliance, ChargeCorrection }) Assert.Contains(types, t => (string?)t["code"] == code);
        var aIds = types.Select(t => R9Calc.S(t, "id")).ToHashSet();
        Assert.DoesNotContain(await R9Calc.ListAsync(b.S.X.AdminA, TransactionTypes), t => aIds.Contains(R9Calc.S(t, "id")));
        Assert.Equal(1L, await fx.CountAsync(a.S.X.Org, "SELECT count(*) FROM app.stock_transaction WHERE id = @t AND pack_transaction_type_id IS NOT NULL", ("t", a.Posting)));

        R9Clk.Now = R9Clk.Utc(2027, 3, 23, 16);
        var res = await R2TransactionTypeTests.IssueAsync(a.S.Keeper, R2TransactionTypeTests.MoveBody(a.S, -0.5000m, AddToAppliance, a.S.Appliance));
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"owner-site typed post: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var stranger = await b.S.X.AdminA.GetAsync($"{Inv.Transactions}?partId={a.S.Part}");
        Assert.True(stranger.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.OK, $"B's ledger query: {(int)stranger.StatusCode}");
        Assert.DoesNotContain(a.Posting.ToString(), await stranger.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
