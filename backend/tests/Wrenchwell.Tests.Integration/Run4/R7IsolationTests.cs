using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R7, migration M055_Automation.sql (Functional Spec Automation v1 sections 2.1-2.3, 4, 13 E6; fork K132), at the database floor,
/// following the R6aIsolationTests precedent (a NEW list; earlier lists untouched), for the six new tables automation_rule,
/// automation_rule_version, automation_run, automation_run_action, automation_cursor and automation_engine_state: as ww_app with organization
/// A's context, B's rows cannot be read, inserted or updated, each refusal paired with a negative control from the owner's context; foreign
/// keys stay inside the organization (23503 naming fk_&lt;table&gt;_&lt;column&gt;; control: own ids pass the key) and every foreign key of the new
/// tables and work_order.created_by_rule_run_id leads with org_id; DELETE is refused for every role (ww_app 42501 where it holds no DELETE
/// grant; the purge-supported run log WW002 from rules.tg_guard_retention_delete for ww_app too); the catalog (FORCE RLS, grants, keys); and the
/// floor rules (immutable versions, final run outcomes, final Retired, one action row per run and index, a cursor that never moves back,
/// work_order.source 'rule' with its provenance check).
/// Rows are seeded through the API and the engine (R7 helpers); probe rows are COPIES of seeded rows (jsonb_populate_record over the table's
/// own non-generated columns) with the fields the M055 insert triggers check reset (a copied rule is a never-enabled organization-wide draft, a
/// copied switch has no resume), so each probe reaches the row-level policy. Synthetic data only; every probe write is rolled back.
/// </summary>
public sealed class R7IsolationTests(TestDatabase fx)
{
    public static readonly string[] AllTables =
        ["automation_cursor", "automation_engine_state", "automation_rule", "automation_rule_version", "automation_run", "automation_run_action"];

    /// <summary>M055: the run log is purge-supported (ww_app holds DELETE, guarded by rules.tg_guard_retention_delete); the other four hold no DELETE grant.</summary>
    private static readonly string[] PurgeSupported = ["automation_run", "automation_run_action"];

    private sealed record Seeded(R2Pm.Ctx C, Guid Rule, Guid Retired, Guid Version, Guid Run, Guid Action, Guid Cursor, Guid Engine)
    {
        public Guid Org => C.Org;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private async Task<Guid> OneIdAsync(Guid org, string table)
    {
        var id = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, $"SELECT id FROM app.{table} LIMIT 1"));
        Assert.True(id is not null, $"the seed wrote a {table} row");
        return id!.Value;
    }

    private async Task<Seeded> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            await UserAsync(fx, c, "SUP", "r7isosup", c.Site);
            var team = await TeamAsync(c);
            var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [AssignTeam(team), NotifyRole(await SupervisorRoleAsync(fx, c))])));
            var retired = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [AssignTeam(team)], name: Unique("Retired probe"))));
            await TransitionOkAsync(c.Admin, retired, "retire");
            var wo = await DraftAsync(c);
            await CyclesAsync(c.Org, 2);
            var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
            var version = Id((await VersionRowsAsync(fx, c.Org, rule))[0]);
            var action = Id((await ActionRowsAsync(fx, c.Org, Id(run)))[0]);
            await SetEngineOkAsync(c.Admin, true); // the switch row exists (and has a pause and a resume)
            await SetEngineOkAsync(c.Admin, false);
            var s = new Seeded(c, rule, retired, version, Id(run), action, await OneIdAsync(c.Org, "automation_cursor"), await OneIdAsync(c.Org, "automation_engine_state"));
            Seeds[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seeded A, Seeded B)> OrgsAsync() => (await SeedAsync("m055-iso-a"), await SeedAsync("m055-iso-b"));

    private static Guid ProbeId(Seeded s, string table) => table switch
    {
        "automation_rule" => s.Rule,
        "automation_rule_version" => s.Version,
        "automation_run" => s.Run,
        "automation_run_action" => s.Action,
        "automation_cursor" => s.Cursor,
        "automation_engine_state" => s.Engine,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    /// <summary>A seeded row as JSON (read as the superuser, so another organization's row can be copied).</summary>
    private async Task<JsonObject> RowAsync(string table, Guid id)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE id = @id", ("id", id));
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    /// <summary>The table's insertable (non-generated) columns.</summary>
    private async Task<string> ColumnsAsync(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", table));
        Assert.NotEmpty(cols); // detector control: the table exists
        return string.Join(", ", cols.Select(c => c.Trim('"')));
    }

    /// <summary>
    /// A probe copy of a <paramref name="table"/> row: a new id; fresh unique values (code, name, event ids); the fields the M055 insert
    /// triggers check reset (a rule: never-enabled draft, organization-wide, not retired; a switch: no resume); then <paramref name="set"/>.
    /// </summary>
    private static JsonObject Copy(string table, JsonObject row, params (string Key, object? Value)[] set)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        if (table == "automation_rule")
        {
            o["code"] = $"R-{Random.Shared.Next(1000, 9999)}";
            o["name"] = $"Probe {Guid.NewGuid():N}"[..20];
            o["state"] = "draft";
            foreach (var k in new[] { "enabled_version", "enabled_at", "enabled_by", "enabled_snapshot", "site_ids", "retired_at", "retired_by", "needs_attention_reason" }) o[k] = null;
            o["needs_attention"] = false;
        }

        if (table == "automation_run" && o["event_audit_id"] is JsonValue) o["event_audit_id"] = Guid.CreateVersion7().ToString();
        if (table == "automation_run" && o["synthetic_event_id"] is JsonValue) o["synthetic_event_id"] = Guid.NewGuid().ToString("N");
        if (table == "automation_engine_state")
            foreach (var k in new[] { "resumed_at", "resumed_by", "resume_reason" }) o[k] = null;
        foreach (var (k, v) in set)
        {
            o[k] = v switch
            {
                null => null,
                int i => JsonValue.Create(i),
                _ => JsonValue.Create(v.ToString()),
            };
        }

        return o;
    }

    private async Task<string> InsertSqlAsync(string table)
    {
        var cols = await ColumnsAsync(table);
        return $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, @j::jsonb)";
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

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // tenant isolation (E6): A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var id = ProbeId(b, table);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = @id";

        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.Org))) > 0, $"B must see its own {table} rows");
        Assert.Equal(1L, await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
    }

    [Theory] // tenant isolation: a copy of B's row inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context is not refused by the policy (it passes, or stops on a key or rule of its own - never 42501)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOtherOrg_ThenRaises42501_AndOwnerContextIsNotRefusedByPolicy(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        (string Key, object? Value)[] extra = table == "automation_rule_version" ? [("version", 2)] : [];
        var json = Copy(table, await RowAsync(table, ProbeId(b, table)), extra).ToJsonString();

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json))); // rolled back
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // tenant isolation: A's UPDATE aimed at B's rows reaches nothing (committed, 0 rows); control: from B's context the same statement reaches its row (rows > 0, or a WW trigger refusal that proves it got there; rolled back). The version table has no UPDATE grant (catalog test)
    [InlineData("automation_rule")]
    [InlineData("automation_run")]
    [InlineData("automation_run_action")]
    [InlineData("automation_cursor")]
    [InlineData("automation_engine_state")]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        // Developer fix (R7 build): the statement bumps row_version as every update must (platform.tg_bump_row_version, 40001 otherwise; the R6aIsolationTests precedent)
        var sql = $"UPDATE app.{table} SET updated_at = updated_at, row_version = row_version + 1 WHERE org_id = @t AND id = @id";
        (string, object?)[] args = [("t", b.Org), ("id", ProbeId(b, table))];

        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, args), commit: true));

        var reached = await fx.AsAppAsync(b.Org, async c =>
        {
            try
            {
                return await Sql.ExecAsync(c, sql, args) > 0;
            }
            catch (PostgresException ex) when (ex.SqlState.StartsWith("WW", StringComparison.Ordinal))
            {
                return true;
            }
        });
        Assert.True(reached, $"negative control: B reaches its {table} row");
    }

    [Fact] // M055: references stay inside the organization (23503 naming the key): a version's rule, a run's rule, an action's run; control: the same copies with A's own ids pass the keys
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsPass()
    {
        var (a, b) = await OrgsAsync();
        var versionSql = await InsertSqlAsync("automation_rule_version");
        var runSql = await InsertSqlAsync("automation_run");
        var actionSql = await InsertSqlAsync("automation_run_action");
        var version = await RowAsync("automation_rule_version", a.Version);
        var run = await RowAsync("automation_run", a.Run);
        var action = await RowAsync("automation_run_action", a.Action);

        var r = await fx.AsAppAsync(a.Org, async c =>
        {
            var versionRuleOfB = await TryAsync(c, versionSql, ("j", Copy("automation_rule_version", version, ("rule_id", b.Rule), ("version", 1)).ToJsonString()));
            var runRuleOfB = await TryAsync(c, runSql, ("j", Copy("automation_run", run, ("rule_id", b.Rule)).ToJsonString()));
            var actionRunOfB = await TryAsync(c, actionSql, ("j", Copy("automation_run_action", action, ("run_id", b.Run)).ToJsonString()));
            var ownVersion = await TryAsync(c, versionSql, ("j", Copy("automation_rule_version", version, ("version", 2)).ToJsonString()));
            var ownRun = await TryAsync(c, runSql, ("j", Copy("automation_run", run).ToJsonString()));
            return (versionRuleOfB, runRuleOfB, actionRunOfB, ownVersion, ownRun);
        });

        Assert.Equal("fk_automation_rule_version_rule_id", r.versionRuleOfB?.ConstraintName);
        Assert.True(r.runRuleOfB?.ConstraintName is "fk_automation_run_rule_id" or "fk_automation_run_rule_version", $"a run of B's rule: {r.runRuleOfB?.ConstraintName} {r.runRuleOfB?.MessageText}");
        Assert.Equal("fk_automation_run_action_run_id", r.actionRunOfB?.ConstraintName);
        Assert.Null(r.ownVersion);
        Assert.Null(r.ownRun);
    }

    [Fact] // M055 / K132: every foreign key of the six tables and app.work_order's fk_work_order_created_by_rule_run_id (to automation_run) leads with org_id, so no reference can leave the organization
    public async Task GivenM055_WhenReadingForeignKeys_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conname || '|' || conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND (conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) OR conname = 'fk_work_order_created_by_rule_run_id')
            ORDER BY 1
            """, ("t", AllTables));

        Assert.True(keys.Count >= 10, $"the M055 keys exist: {string.Join("; ", keys)}");
        Assert.Contains(keys, k => k.StartsWith("fk_work_order_created_by_rule_run_id|app.work_order|", StringComparison.Ordinal) && k.Contains("automation_run", StringComparison.Ordinal));
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[2], StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M055: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app only; ww_app SELECT and INSERT everywhere; UPDATE everywhere but the immutable version; DELETE only on the purge-supported run log; never TRUNCATE; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM055_WhenReadingTheCatalog_ThenRlsGrantsAndKeysAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, """
            SELECT c.relname || '|' || c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'INSERT') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'UPDATE') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname COLLATE "C"
            """, ("t", AllTables));
        Assert.Equal(
        [
            "automation_cursor|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "automation_engine_state|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "automation_rule|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "automation_rule_version|true|true|ww_tenant_isolation:ww_app|true|true|false|false|false",
            "automation_run|true|true|ww_tenant_isolation:ww_app|true|true|true|true|false",
            "automation_run_action|true|true|ww_tenant_isolation:ww_app|true|true|true|true|false",
        ], rows.Select(x => x.Trim('"').ToLowerInvariant()));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Select(x => x.Trim('"')).Order(StringComparer.Ordinal));
    }

    [Theory] // spec 2.3 / K132: no user deletes: ww_app is refused 42501 on the four tables without a DELETE grant and WW002 (rules.tg_guard_retention_delete: no approved purge in the session) on the run log; a role that bypasses RLS is stopped with WW002; control: the rows are there
    [MemberData(nameof(Tables))]
    public async Task GivenOwnRows_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, count, ("o", b.Org))) > 0);

        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PurgeSupported.Contains(table) ? "WW002" : PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.Org));
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.Org)));
    }

    // ---------------------------------------------------------------- floor rules

    [Fact] // spec 4.2-4.4 / 7.1 / K132: a version cannot be updated by ww_app (no grant, 42501); an executed run's outcome never changes and an action of an executed run is never written (WW001); Retired is final (WW001); the cursor never moves back (WW001); one action row per run and index (23505, probed with triggers off); work_order.source accepts 'rule' and ck_work_order_rule_provenance ties it to created_by_rule_run_id
    public async Task GivenM055Tables_WhenFloorRulesProbed_ThenImmutableVersionFinalOutcomeFinalRetiredForwardCursorUniqueAction()
    {
        var (_, b) = await OrgsAsync();
        var actionSql = await InsertSqlAsync("automation_run_action");
        var action = Copy("automation_run_action", await RowAsync("automation_run_action", b.Action)).ToJsonString();

        var r = await fx.AsAppAsync(b.Org, async c =>
        {
            var versionUpdate = await TryAsync(c, "UPDATE app.automation_rule_version SET conditions = '[]'::jsonb WHERE id = @id", ("id", b.Version));
            var outcomeChange = await TryAsync(c, "UPDATE app.automation_run SET outcome = 'failed' WHERE id = @id", ("id", b.Run));
            var actionOfFinalRun = await TryAsync(c, actionSql, ("j", action));
            var unretire = await TryAsync(c, "UPDATE app.automation_rule SET state = 'enabled' WHERE id = @id", ("id", b.Retired));
            var cursorBack = await TryAsync(c, "UPDATE app.automation_cursor SET last_audit_seq = 0 WHERE id = @id", ("id", b.Cursor));
            return (versionUpdate, outcomeChange, actionOfFinalRun, unretire, cursorBack);
        });

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.versionUpdate?.SqlState);
        Assert.Equal("WW001", r.outcomeChange?.SqlState);
        Assert.Equal("WW001", r.actionOfFinalRun?.SqlState);
        Assert.Equal("WW001", r.unretire?.SqlState);
        Assert.Equal("WW001", r.cursorBack?.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
        var duplicate = await TryAsync(super, actionSql, ("j", action));
        await tx.RollbackAsync();
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate?.SqlState);
        Assert.Equal("uq_automation_run_action_index", duplicate?.ConstraintName);

        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Contains("'rule'", await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'work_order_source_check'") ?? string.Empty,
            StringComparison.Ordinal);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_constraint WHERE conname = 'ck_work_order_rule_provenance'"));
    }
}
