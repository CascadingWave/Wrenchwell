using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, migration M061_InventoryContext.sql at the database floor (CO-1-AC8 for the R2 tables; r2_design.md section 1), the R1IsolationTests
/// pattern: for every new M061 table, as ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row -> 42501 by
/// the policy WITH CHECK) or updated (0 rows); DELETE is refused (42501, no DELETE grant; tg_reject_delete for a role that bypasses the grant).
/// Every positive check is paired with an owner-context negative control named NC1_ (read) or NC2_ (write). part_line_review is append-only
/// (SELECT, INSERT): its UPDATE is refused even in the owner's context. NC2 updates bump row_version (the row-version trigger needs the +1).
/// Seed rows are made through the API in both organizations. Synthetic data only; every probe write is rolled back. Red until R2a exists.
/// </summary>
public sealed class R2IsolationTests(TestDatabase fx)
{
    private static readonly string[] Tables =
    [
        "part_alternate", "part_class_suitability", "part_attachment", "stock_transfer", "stock_transfer_line", "part_line_review",
    ];

    private static readonly string[] Updatable = [.. Tables.Where(t => t != "part_line_review")];

    public static TheoryData<string> AllTables() => new(Tables);

    public static TheoryData<string> UpdatableTables() => new(Updatable);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Wo> Seeded = [];

    private async Task<Wo> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var w = await WoAsync(fx, key);
            var (p, room1, main1) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
            var q = await PartAsync(w.I);
            var (room2, main2) = await StoreroomAsync(fx, w.I, w.I.SiteA);
            await OkAsync(await AddAlternateAsync(w.Admin, p, q), "alternate");
            await OkAsync(await SetSuitabilityAsync(w.Admin, p, w.X.S.PumpClass, true), "suitability");
            await SdsAsync(w.Admin, p, "isolation sheet");
            await CreateTransferOkAsync(w.Admin, room1, room2, TransferLine(p, main1, main2, 1m));
            Guid line = default;
            await ClosedOrderAsync(fx, w, async o => line = await TextLineAsync(w.Admin, o, "Isolation probe text line (synthetic)"));
            await OkAsync(await ReviewLinkAsync(w.Admin, line, q), "review decision on a sealed line");
            Seeded[key] = w;
            return w;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Wo A, Wo B)> OrgsAsync() => (await SeedAsync("m061-iso-a"), await SeedAsync("m061-iso-b"));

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

    /// <summary>A probe copy: a new id and a new transfer number (other unique keys may collide with 23505, which is not a policy refusal).</summary>
    private static string Copy(JsonObject row)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("number")) o["number"] = "TRF-PROBE-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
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

    [Theory] // CO-1-AC8 (M061): A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M061_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(AllTables))]
    public async Task NC1_M061_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))) > 0, $"B sees its own app.{table} rows");
    }

    // ---------------------------------------------------------------- insert

    [Theory] // CO-1-AC8 (M061): a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M061_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (a unique-key collision is allowed; rolled back)
    [MemberData(nameof(AllTables))]
    public async Task NC2_M061_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    // ---------------------------------------------------------------- update

    [Theory] // CO-1-AC8 (M061): A's UPDATE aimed at B's rows reaches nothing (committed, 0 rows)
    [MemberData(nameof(UpdatableTables))]
    public async Task CO1_AC8_M061_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET org_id = org_id WHERE org_id = @b", ("b", b.Org)), commit: true));
    }

    [Theory] // NC2 negative control: from B's own context the same UPDATE (row_version + 1) reaches B's rows (rolled back)
    [MemberData(nameof(UpdatableTables))]
    public async Task NC2_M061_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReached(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.Org))) > 0, $"B reaches its own app.{table} rows");
    }

    [Fact] // A1 / section 1: part_line_review is append-only: ww_app UPDATE is refused even in the owner's context (42501 or WW...); the row is unchanged
    public async Task A1_GivenPartLineReview_WhenUpdatedInOwnContext_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var before = (await AnyRowAsync("part_line_review", b.Org)).ToJsonString();

        var ex = await fx.AsAppAsync(b.Org, c => TryAsync(c, "UPDATE app.part_line_review SET reason = 'tamper' WHERE org_id = @b", ("b", b.Org)));

        Assert.True(ex?.SqlState is "42501" || (ex?.SqlState?.StartsWith("WW", StringComparison.Ordinal) ?? false), $"part_line_review UPDATE refused: {ex?.SqlState} {ex?.MessageText}");
        Assert.Equal(before, (await AnyRowAsync("part_line_review", b.Org)).ToJsonString());
    }

    // ---------------------------------------------------------------- delete and catalog

    [Theory] // CO-1-AC8 / INV-01-AC7 (M061): DELETE is refused for ww_app (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW...); the rows remain
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M061_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.Org));
        Assert.True(before > 0);
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org));
        Assert.StartsWith("WW", trig.SqlState, StringComparison.Ordinal);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.Org)));
    }

    [Theory] // CO-1-AC8 (M061): ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE/TRUNCATE for ww_app; nothing for PUBLIC or ww_operator; the primary key leads with org_id
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M061_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        Assert.Equal("true|true|ww_tenant_isolation:ww_app|true|false|false", row.ToLowerInvariant());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = @t
            """, ("t", table)));
        Assert.StartsWith("PRIMARY KEY (org_id, ", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Fact] // A1 / section 1: part_line_review grants ww_app SELECT and INSERT only
    public async Task A1_GivenCatalog_WhenPartLineReviewGrantsRead_ThenSelectInsertOnly()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("INSERT,SELECT", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants
            WHERE grantee = 'ww_app' AND table_schema = 'app' AND table_name = 'part_line_review'
            """));
    }

    [Fact] // CO-1-AC8 (M061): every foreign key of the M061 tables leads with org_id, so no reference leaves the organization
    public async Task CO1_AC8_M061_GivenForeignKeys_WhenRead_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND conrelid::regclass::text = ANY(@t) ORDER BY 1
            """, ("t", Tables.Select(t => "app." + t).ToArray()));
        Assert.True(keys.Count >= 12, $"the M061 keys exist: {string.Join("; ", keys)}");
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[1], StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- API floor

    [Fact] // INV-02-AC10 / INV-04-AC8 / INV-13-AC11: organization B's part view of A's part and B's transfer list never carry A's alternates, attachments or transfers
    public async Task CO1_AC9_M061_GivenOrgB_WhenListing_ThenNoOrgARows()
    {
        var (a, b) = await OrgsAsync();
        var aPart = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT part_id FROM app.part_alternate LIMIT 1"));
        var aTransfer = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.stock_transfer LIMIT 1"));

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Parts}/{aPart}")).StatusCode);
        Assert.DoesNotContain(await ListAsync(b.Admin, Transfers), t => Id(t) == aTransfer);
        Assert.Contains(await ListAsync(a.Admin, Transfers), t => Id(t) == aTransfer); // control
    }
}
