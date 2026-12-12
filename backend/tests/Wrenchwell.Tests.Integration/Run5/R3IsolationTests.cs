using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, migrations M062_Vendors.sql and M063_Purchasing.sql at the database floor (CO-1-AC8 for the R3 tables; r3_design.md section 1), the
/// R2IsolationTests pattern: for every new table, as ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row
/// -> 42501 by the policy WITH CHECK) or updated (0 rows); DELETE is refused (42501; tg_reject_delete for a role that bypasses the grant). Every
/// positive check is paired with an owner-context negative control named NC1_ (read) or NC2_ (write). The append-only tables (part_price,
/// requisition_decision, purchase_order_revision, purchase_order_send_record, po_receipt) refuse UPDATE even in the owner's context. NC2 updates
/// bump row_version where the table has one. Seed rows are made through the API in both organizations (a vendor with a contact, a certificate,
/// a part link and a manual price; a requisition approved, ordered, sent, revised and partly received). Synthetic data; probe writes rolled back.
/// </summary>
public sealed class R3IsolationTests(TestDatabase fx)
{
    private static readonly string[] AppendOnly = ["part_price", "requisition_decision", "purchase_order_revision", "purchase_order_send_record", "po_receipt"];

    private static readonly string[] Tables =
    [
        "vendor", "vendor_contact", "vendor_insurance_certificate", "part_vendor", "part_price",
        "requisition", "requisition_line", "requisition_decision", "purchase_order", "purchase_order_line", "purchase_order_revision",
        "purchase_order_send_record", "po_receipt", "po_receipt_line",
        "reorder_heartbeat", // Run 5 R4 disclosed edit (K245): the R3 job heartbeat table joins its isolation class
    ];

    private static readonly string[] Updatable = [.. Tables.Where(t => !AppendOnly.Contains(t))];

    public static TheoryData<string> AllTables() => new(Tables);

    public static TheoryData<string> UpdatableTables() => new(Updatable);

    public static TheoryData<string> AppendOnlyTables() => new(AppendOnly);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Seeded = [];

    private async Task<Ctx> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, key);
            var chain = await PoChainAsync(fx, x, 10m, 5m);
            await OkAsync(await AddContactAsync(x.Admin, chain.Vendor, "Isolation probe contact (synthetic)", $"probe.{Guid.NewGuid().ToString("N")[..6]}@vendor-qa.test"), "contact");
            await OkAsync(await LinkPartAsync(x.Admin, chain.Vendor, chain.Part), "part link");
            await OkAsync(await RecordPriceAsync(x.Admin, chain.Vendor, chain.Part, 5m, Today), "manual price");
            await RevisePoAsync(x.Admin, chain.Po, chain.PoLine, 9m); // not asserted here: a missing revision row fails only the purchase_order_revision rows (detector control)
            var receiver = await ReceiverAsync(fx, x);
            await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main)), "receive 4");
            // Run 5 R4 (K245): one heartbeat row per organization, as the reorder job's upsert leaves it (seed data for the probes)
            await fx.SuperExecAsync("""
                INSERT INTO app.reorder_heartbeat (org_id, id, last_result, drafts_created, created_by, updated_by)
                VALUES (@o, @i, 'ok', 0, @u, @u) ON CONFLICT DO NOTHING
                """, ("o", x.Org), ("i", Guid.CreateVersion7()), ("u", Wrenchwell.SharedKernel.SystemActor.Id));
            Seeded[key] = x;
            return x;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Ctx A, Ctx B)> OrgsAsync() => (await SeedAsync("m063-iso-a"), await SeedAsync("m063-iso-b"));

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

    private async Task<string> TouchSqlAsync(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var hasRv = await Sql.ScalarAsync<long>(owner,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND column_name = 'row_version'", ("t", table)) > 0;
        return hasRv ? "row_version = row_version + 1" : "org_id = org_id";
    }

    /// <summary>A probe copy: a new id, a new number and a new idempotency key (other unique keys may collide with 23505, which is not a policy refusal).</summary>
    private static string Copy(JsonObject row)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("number")) o["number"] = "PROBE-" + tag;
        if (o.ContainsKey("idempotency_key")) o["idempotency_key"] = "probe-" + tag;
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

    [Theory] // CO-1-AC8 (M062/M063): A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M063_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(AllTables))]
    public async Task NC1_M063_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))) > 0, $"B sees its own app.{table} rows");
    }

    // ---------------------------------------------------------------- insert

    [Theory] // CO-1-AC8 (M062/M063): a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M063_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (a unique-key collision is allowed; rolled back)
    [MemberData(nameof(AllTables))]
    public async Task NC2_M063_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    // ---------------------------------------------------------------- update

    [Theory] // CO-1-AC8 (M062/M063): A's UPDATE aimed at B's rows reaches nothing (committed, 0 rows)
    [MemberData(nameof(UpdatableTables))]
    public async Task CO1_AC8_M063_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var set = await TouchSqlAsync(table);
        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET {set} WHERE org_id = @b", ("b", b.Org)), commit: true));
    }

    [Theory] // NC2 negative control: from B's own context the same UPDATE reaches B's rows (rolled back)
    [MemberData(nameof(UpdatableTables))]
    public async Task NC2_M063_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReached(string table)
    {
        var (_, b) = await OrgsAsync();
        var set = await TouchSqlAsync(table);
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET {set} WHERE org_id = @b", ("b", b.Org))) > 0, $"B reaches its own app.{table} rows");
    }

    [Theory] // section 1 (APPEND-ONLY): ww_app UPDATE of an append-only table is refused even in the owner's context (42501 or WW...); the row is unchanged
    [MemberData(nameof(AppendOnlyTables))]
    public async Task Section1_GivenAppendOnlyTable_WhenUpdatedInOwnContext_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var before = (await AnyRowAsync(table, b.Org)).ToJsonString();

        var ex = await fx.AsAppAsync(b.Org, c => TryAsync(c, $"UPDATE app.{table} SET org_id = org_id WHERE org_id = @b", ("b", b.Org)));

        Assert.True(ex?.SqlState is "42501" || (ex?.SqlState?.StartsWith("WW", StringComparison.Ordinal) ?? false), $"app.{table} UPDATE refused: {ex?.SqlState} {ex?.MessageText}");
        Assert.Equal(before, (await AnyRowAsync(table, b.Org)).ToJsonString());
    }

    // ---------------------------------------------------------------- delete and catalog

    [Theory] // CO-1-AC8 (M062/M063): DELETE is refused for ww_app (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW...); the rows remain
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M063_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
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

    [Theory] // CO-1-AC8 (M062/M063): ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE/TRUNCATE for ww_app; nothing for PUBLIC or ww_operator; the primary key leads with org_id
    [MemberData(nameof(AllTables))]
    public async Task CO1_AC8_M063_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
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

    [Theory] // section 1 (APPEND-ONLY): the append-only tables grant ww_app SELECT and INSERT only
    [MemberData(nameof(AppendOnlyTables))]
    public async Task Section1_GivenAppendOnlyTable_WhenGrantsRead_ThenSelectInsertOnly(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("INSERT,SELECT", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants
            WHERE grantee = 'ww_app' AND table_schema = 'app' AND table_name = @t
            """, ("t", table)));
    }

    [Fact] // CO-1-AC8 (M062/M063): every foreign key of the R3 tables (and part_supplier_number's new vendor key) leads with org_id
    public async Task CO1_AC8_M063_GivenForeignKeys_WhenRead_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND conrelid::regclass::text = ANY(@t) ORDER BY 1
            """, ("t", Tables.Append("part_supplier_number").Select(t => "app." + t).ToArray()));
        Assert.True(keys.Count >= 25, $"the M062/M063 keys exist: {string.Join("; ", keys)}");
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[1], StringComparison.Ordinal));
        Assert.Contains(keys, k => k.StartsWith("app.part_supplier_number|", StringComparison.Ordinal) && k.Contains("app.vendor", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- API floor

    [Fact] // INV-22-AC9 / INV-23-AC10: organization B reads A's vendor and requisition as 404 and never lists them; A lists its own (control)
    public async Task CO1_AC9_M063_GivenOrgB_WhenReadingOrListing_ThenNoOrgARows()
    {
        var (a, b) = await OrgsAsync();
        var vendor = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.vendor LIMIT 1"));
        var req = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.requisition LIMIT 1"));

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Vendors}/{vendor}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Requisitions}/{req}")).StatusCode);
        Assert.DoesNotContain(await ListAsync(b.Admin, Vendors), r => Id(r) == vendor);
        Assert.DoesNotContain(await ListAsync(b.Admin, Requisitions), r => Id(r) == req);
        Assert.Contains(await ListAsync(a.Admin, Vendors), r => Id(r) == vendor); // control
    }
}
