using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, the reporting tables (kpi_definition, kpi_definition_version, kpi_target, kpi_snapshot; contract 4, Addendum D22) at the
/// database floor (RPT-05-AC8, RPT-07-AC8, RPT-08-AC8, RPT-14-AC10), the Run 5 R4IsolationTests pattern: as ww_app with organization A's
/// context, B's rows cannot be read, inserted (a copy of a B row -> 42501 by the policy WITH CHECK) or updated (0 rows); DELETE is refused
/// (42501; tg_reject_delete for a role that bypasses the grant); kpi_snapshot has no UPDATE grant at all (A3). Every positive check is paired
/// with an owner-context negative control named NC1_ (read) or NC2_ (write) that must see / reach the rows, proving the check can fail. Seed
/// rows: the provisioned library (definitions, version 1) in both organizations, one target through the API and one planted snapshot row
/// (RQ7). The UPDATE probes touch only columns the guard triggers allow to stay equal (no value changes). Synthetic data; probes rolled back.
/// Red until R1 exists.
/// </summary>
public sealed class Run6IsolationR1Tests(TestDatabase fx)
{
    private static readonly string[] Tables = ["kpi_definition", "kpi_definition_version", "kpi_target", "kpi_snapshot"];

    /// <summary>The no-op SET of each table that ww_app may UPDATE (kpi_snapshot has no UPDATE grant: its own test).</summary>
    private static readonly Dictionary<string, string> Touch = new(StringComparer.Ordinal)
    {
        ["kpi_definition"] = "row_version = row_version + 1",
        ["kpi_definition_version"] = "status = status, row_version = row_version + 1",
        ["kpi_target"] = "effective_to = effective_to, row_version = row_version + 1",
    };

    public static TheoryData<string> AllTables() => new(Tables);

    public static TheoryData<string> UpdatableTables() => new(Touch.Keys.ToArray());

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Seeded = [];

    private async Task<Ctx> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            var today = await TodayAsync(fx, c.Org);
            await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, today.AddDays(1)), "seed a target");
            await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-2), 3m);
            Seeded[key] = c;
            return c;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Ctx A, Ctx B)> OrgsAsync() => (await SeedAsync("iso-r1-a"), await SeedAsync("iso-r1-b"));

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

    /// <summary>A probe copy: a new id and, where the table has one, a new code, version number or period (unique keys may still collide with 23505, which is not a policy refusal).</summary>
    private static string Copy(JsonObject row)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("code")) o["code"] = "qa.probe_" + Guid.NewGuid().ToString("N")[..8];
        if (o.ContainsKey("version_no"))
        {
            // a version copy is saved as a fresh draft, so a BEFORE INSERT guard (a new version starts as a draft) passes and the policy
            // WITH CHECK is what refuses it in the other organization's context (the R4 K245 lesson)
            o["version_no"] = 900 + Random.Shared.Next(99);
            o["status"] = "draft";
            foreach (var k in new[] { "approved_by", "approved_at", "superseded_at", "superseded_reason", "superseded_note", "superseded_by_version_id", "effective_to" })
                if (o.ContainsKey(k)) o[k] = null;
        }

        if (o.ContainsKey("effective_from")) o["effective_from"] = "2099-01-01";
        if (o.ContainsKey("effective_to") && o.ContainsKey("set_by")) o["effective_to"] = null;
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

    [Theory] // RPT-05-AC8 / D22 (M069): A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(AllTables))]
    public async Task RPT05_AC8_M069_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(AllTables))]
    public async Task NC1_M069_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))) > 0, $"B sees its own app.{table} rows");
    }

    // ---------------------------------------------------------------- insert

    [Theory] // RPT-05-AC8 / D22: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(AllTables))]
    public async Task RPT05_AC8_M069_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (a unique-key or guard refusal is allowed; rolled back)
    [MemberData(nameof(AllTables))]
    public async Task NC2_M069_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = Copy(await AnyRowAsync(table, b.Org));

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"app.{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    // ---------------------------------------------------------------- update

    [Theory] // RPT-05-AC8 / D22: A's UPDATE aimed at B's rows reaches nothing (committed, 0 rows)
    [MemberData(nameof(UpdatableTables))]
    public async Task RPT05_AC8_M069_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET {Touch[table]} WHERE org_id = @b", ("b", b.Org)), commit: true));
    }

    [Theory] // NC2 negative control: from B's own context the same UPDATE reaches B's rows (rolled back)
    [MemberData(nameof(UpdatableTables))]
    public async Task NC2_M069_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReached(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET {Touch[table]} WHERE org_id = @b", ("b", b.Org))) > 0, $"B reaches its own app.{table} rows");
    }

    [Fact] // RPT-07-AC8 / A3: kpi_snapshot has no UPDATE grant: an UPDATE aimed at B's rows from A's context, and at its own rows from B's context (NC2 control: the refusal is the grant, not the policy), is 42501
    public async Task RPT07_AC8_M069_GivenSnapshot_WhenUpdatedFromEitherContext_ThenNoGrant()
    {
        var (a, b) = await OrgsAsync();
        var cross = await fx.AsAppAsync(a.Org, c => Sql.RaisesAsync(c, "UPDATE app.kpi_snapshot SET value = value WHERE org_id = @b", ("b", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, cross.SqlState);
        var own = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, "UPDATE app.kpi_snapshot SET value = value WHERE org_id = @b", ("b", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, own.SqlState);
    }

    // ---------------------------------------------------------------- delete and catalog

    [Theory] // RPT-08-AC5 / RPT-14-AC10 / D22: DELETE is refused for ww_app (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW...); the rows remain
    [MemberData(nameof(AllTables))]
    public async Task RPT05_AC8_M069_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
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

    [Theory] // D22: ENABLE + FORCE RLS with only ww_tenant_isolation for ww_app; no DELETE/TRUNCATE for ww_app; nothing for PUBLIC or ww_operator; the primary key leads with org_id; UPDATE granted except on kpi_snapshot
    [MemberData(nameof(AllTables))]
    public async Task RPT05_AC8_M069_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        var policies = table switch // Run 6 K324: A1 BI read policies (amended on purpose)
        {
            "kpi_definition" => "ww_bi_read:ww_reporting;ww_owner_bi_lookup:ww_owner;ww_tenant_isolation:ww_app",
            "kpi_definition_version" or "kpi_snapshot" => "ww_bi_read:ww_reporting;ww_tenant_isolation:ww_app",
            _ => "ww_tenant_isolation:ww_app",
        };
        Assert.Equal($"true|true|{policies}|true|false|false", row.ToLowerInvariant());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = @t
            """, ("t", table)));
        Assert.StartsWith("PRIMARY KEY (org_id, ", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
        var anyUpdate = await Sql.ScalarAsync<bool>(owner, "SELECT has_any_column_privilege('ww_app', ('app.' || @t)::regclass, 'UPDATE')", ("t", table));
        Assert.Equal(table != "kpi_snapshot", anyUpdate);
    }

    [Fact] // D22: every foreign key of the reporting tables leads with org_id, so no reference leaves the organization
    public async Task RPT05_AC8_M069_GivenForeignKeys_WhenRead_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND conrelid::regclass::text = ANY(@t) ORDER BY 1
            """, ("t", Tables.Select(t => "app." + t).ToArray()));
        Assert.True(keys.Count >= 5, $"the reporting keys exist (version->definition, target->definition, snapshot->definition, version, supersedes): {string.Join("; ", keys)}");
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[1], StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- API floor

    [Fact] // RPT-08-AC8 / RPT-14-AC10: organization B's definition of the same code carries only B's version ids; B's target list never holds A's target; A's own list does (control)
    public async Task RPT05_AC8_M069_GivenOrgB_WhenReadingOrListing_ThenNoOrgARows()
    {
        var (a, b) = await OrgsAsync();
        var aVersion = await VersionIdAsync(fx, a.Org, Backlog, 1);
        var aTarget = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.kpi_target LIMIT 1"));

        Assert.DoesNotContain(aVersion.ToString(), await (await KpiAsync(b.Admin, Backlog)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await Inv.ListAsync(b.Admin, $"{Targets}?kpi={Backlog}&history=true"), t => S(t, "id") == aTarget.ToString());
        Assert.Contains(await Inv.ListAsync(a.Admin, $"{Targets}?kpi={Backlog}&history=true"), t => S(t, "id") == aTarget.ToString()); // control
        Assert.Equal(HttpStatusCode.NotFound, (await TrendAsync(b.Admin, Backlog, a.SiteA)).StatusCode);
    }
}
