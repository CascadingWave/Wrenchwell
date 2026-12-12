using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R1a, migrations M029 and M030 (Database Engineer). The seven work order tables at the database floor: as
/// ww_app with organization A's context, organization B's rows cannot be read, inserted or updated (PLT-10, Stack Rules
/// section 2), each refusal paired with a negative control proving the same probe reaches B's rows from B's own context.
/// Also: RLS ENABLE + FORCE, the ww_tenant_isolation policy, grants without DELETE (and without UPDATE on the status
/// events), the platform triggers; DELETE refused for ww_app (42501) and by tg_reject_delete for every role (WW002); the
/// status events append-only (tg_reject_update WW001); the seal of a closed work order (tg_work_order_closed_freeze) and
/// of its asset lines (tg_work_order_child_sealed), WW001, with the reopen as the only permitted change and none on a
/// regulated record; the EF mapping; the M029 CHECK widening; and the seeds of a new organization (lists, numbering,
/// settings, rule data). Each test uses organizations of its own (synthetic data only).
/// </summary>
public sealed class WorkOrderIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
    [
        "work_order", "work_order_asset", "work_order_status_event", "work_order_type_setting", "work_order_priority_setting",
        "work_order_status_setting", "work_order_clock",
    ];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        VALUES (@o, uuidv7(), 'ISO-' || substr(md5(random()::text), 1, 10), 'Isolation probe', @site, @loc, @type, @level, @prio,
                substr(md5(random()::text), 1, 12), @a, @a)
        """;

    private const string InsertLine = """
        INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, equipment_identifier, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, @asset, @seq, 'TAG-1', @a, @a)
        """;

    private const string InsertEvent = """
        INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, NULL, 'draft', 'create', now(), @actor, @a, @a)
        """;

    private const string InsertClock = """
        INSERT INTO app.work_order_clock (org_id, id, work_order_id, priority_value_id, parameters, created_by, updated_by)
        VALUES (@o, uuidv7(), @w, @prio, '{"basis":"wall","target_minutes":2880}'::jsonb, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S, Guid TypeId, Guid PriorityId)
    {
        public Guid OrgId => O.Org.OrgId;
    }

    /// <summary>One committed order of the organization with an asset line, a status event and a clock.</summary>
    private sealed record Seeded(Guid OrderId, Guid AssetId, Guid LineId, Guid EventId, Guid ClockId);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private async Task<Org> OrgAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Orgs.TryGetValue(key, out var o)) return o;
            var a = await R2.OrgAsync(fx, key);
            var s = await fx.StructureAsync(a);
            o = new Org(a, s, await ValueIdAsync(a.Org.OrgId, WorkOrderLists.Type, "corrective"), await ValueIdAsync(a.Org.OrgId, WorkOrderLists.Priority, "routine"));
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private Task<Guid> ValueIdAsync(Guid org, string list, string code) => fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'work_orders' AND l.name_normalized = lower(@n) AND v.code = @c
        """, ("n", list), ("c", code)));

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m030-iso-a"), await OrgAsync("m030-iso-b"));

    private static (string, object?)[] OrderArgs(Org o, string level = "breakdown") =>
        [("o", o.OrgId), ("site", o.O.Org.SiteId), ("loc", o.S.Room1), ("type", o.TypeId), ("level", level), ("prio", o.PriorityId), ("a", System)];

    private Task<Guid> NewOrderAsync(Org o, string level = "breakdown") =>
        fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, InsertOrder + " RETURNING id", OrderArgs(o, level)), commit: true);

    private Task<Guid> NewAssetAsync(Org o) => fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "WOI-" + Guid.CreateVersion7().ToString("N")[^8..]);

    /// <summary>The organization's committed order with one row in every child table (once per organization).</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var order = await NewOrderAsync(o);
            var asset = await NewAssetAsync(o);
            var (line, ev, clock) = await fx.AsAppAsync(o.OrgId, async c => (
                await Sql.ScalarAsync<Guid>(c, InsertLine + " RETURNING id", ("o", o.OrgId), ("w", order), ("asset", asset), ("seq", 1), ("a", System)),
                await Sql.ScalarAsync<Guid>(c, InsertEvent + " RETURNING id", ("o", o.OrgId), ("w", order), ("actor", o.O.Org.AdminId), ("a", System)),
                await Sql.ScalarAsync<Guid>(c, InsertClock + " RETURNING id", ("o", o.OrgId), ("w", order), ("prio", o.PriorityId), ("a", System))), commit: true);
            s = new Seeded(order, asset, line, ev, clock);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>A new committed value of one of the organization's work order lists (so a settings row for it can be inserted).</summary>
    private Task<Guid> NewListValueAsync(Org o, string list) => fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, """
        INSERT INTO app.config_list_value (org_id, id, list_id, code, label, created_by, updated_by)
        SELECT @o, uuidv7(), l.id, @code, @code, @a, @a FROM app.config_list l WHERE l.owning_area = 'work_orders' AND l.name_normalized = lower(@n)
        RETURNING id
        """, ("o", o.OrgId), ("n", list), ("code", "iso_" + Guid.CreateVersion7().ToString("N")[^10..]), ("a", System)), commit: true);

    /// <summary>The insert of one row of the table for organization <paramref name="o"/> (fresh keys, so B's own context can insert it).</summary>
    private async Task<(string Sql, (string, object?)[] Args)> InsertForAsync(string table, Org o)
    {
        var seeded = await SeedAsync(o);
        return table switch
        {
            "work_order" => (InsertOrder, OrderArgs(o)),
            "work_order_asset" => (InsertLine, [("o", o.OrgId), ("w", seeded.OrderId), ("asset", await NewAssetAsync(o)), ("seq", 2), ("a", System)]),
            "work_order_status_event" => (InsertEvent, [("o", o.OrgId), ("w", seeded.OrderId), ("actor", o.O.Org.AdminId), ("a", System)]),
            "work_order_clock" => (InsertClock, [("o", o.OrgId), ("w", await NewOrderAsync(o)), ("prio", o.PriorityId), ("a", System)]),
            "work_order_type_setting" => ("""
                INSERT INTO app.work_order_type_setting (org_id, id, type_value_id, closeout_level, created_by, updated_by)
                VALUES (@o, uuidv7(), @v, 'routine', @a, @a)
                """, [("o", o.OrgId), ("v", await NewListValueAsync(o, WorkOrderLists.Type)), ("a", System)]),
            "work_order_priority_setting" => ("""
                INSERT INTO app.work_order_priority_setting (org_id, id, priority_value_id, rank, created_by, updated_by)
                VALUES (@o, uuidv7(), @v, 9, @a, @a)
                """, [("o", o.OrgId), ("v", await NewListValueAsync(o, WorkOrderLists.Priority)), ("a", System)]),
            "work_order_status_setting" => ("""
                INSERT INTO app.work_order_status_setting (org_id, id, status, label, created_by, updated_by)
                VALUES (@o, uuidv7(), 'draft', 'Draft copy', @a, @a)
                """, [("o", o.OrgId), ("a", System)]),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
    }

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "work_order", "UPDATE app.work_order SET description = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_asset", "UPDATE app.work_order_asset SET notes = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_type_setting", "UPDATE app.work_order_type_setting SET planned_default = NOT planned_default, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_priority_setting", "UPDATE app.work_order_priority_setting SET rank = rank, row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_status_setting", "UPDATE app.work_order_status_setting SET label = label || '.', row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_clock", "UPDATE app.work_order_clock SET counted_minutes = counted_minutes + 1, row_version = row_version + 1 WHERE org_id = @t" },
    };

    // ---------------------------------------------------------------- read

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var seeded = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = ANY(@ids)";
        Guid[] ids = [seeded.OrderId, seeded.LineId, seeded.EventId, seeded.ClockId];

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probe finds B's rows from B's own context (the zeros above are RLS, not a bad probe)
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
    }

    // ---------------------------------------------------------------- insert

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPassesThePolicy(string table)
    {
        var (a, b) = await OrgsAsync();
        var (sql, args) = await InsertForAsync(table, b);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");

        if (table == "work_order_status_setting")
        {
            // every status already has its row for B, so B's own insert of a second 'draft' row passes the policy and stops
            // at the unique key - proof that the 42501 above is the policy and not a malformed statement
            var dup = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, sql, args));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, dup.SqlState);
            Assert.Equal("uq_work_order_status_setting_status", dup.ConstraintName);
        }
        else
        {
            Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
        }
    }

    [Fact] // M030: foreign keys stay within the organization: A's order cannot point at B's location, type, priority or user, nor A's line at B's asset (23503); control: A's own ids insert
    public async Task GivenContextA_WhenRowReferencesOrgBIds_ThenForeignKeyRefuses()
    {
        var (a, b) = await OrgsAsync();
        var bSeeded = await SeedAsync(b);
        foreach (var (name, value) in new (string, object?)[] { ("loc", b.S.Room1), ("type", b.TypeId), ("prio", b.PriorityId), ("site", b.O.Org.SiteId) })
        {
            (string, object?)[] args = [.. OrderArgs(a).Select(p => p.Item1 == name ? (name, value) : p)];
            var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertOrder, args));
            Assert.True(ex.SqlState == PostgresErrorCodes.ForeignKeyViolation, $"{name}: expected 23503, got {ex.SqlState}");
        }

        var aSeeded = await SeedAsync(a);
        var line = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertLine, ("o", a.OrgId), ("w", aSeeded.OrderId), ("asset", bSeeded.AssetId), ("seq", 3), ("a", System)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, line.SqlState);
        var actor = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertEvent, ("o", a.OrgId), ("w", aSeeded.OrderId), ("actor", b.O.Org.AdminId), ("a", System)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, actor.SqlState);

        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertOrder, OrderArgs(a)))); // control (rolled back)
    }

    // ---------------------------------------------------------------- update

    [Theory] // PLT-10 AC1: A's UPDATE aimed at B's rows changes nothing; control: the same UPDATE from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit: true));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId))) > 0, $"negative control: B's context must reach its {table} rows");
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M030: every table ENABLE + FORCE RLS with only ww_tenant_isolation; ww_app SELECT/INSERT/UPDATE (status events SELECT/INSERT), never DELETE or TRUNCATE; the triggers
    public async Task GivenM030_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, """
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT string_agg(tgname, ',' ORDER BY tgname) FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname
            """, ("t", AllTables));
        const string Base = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        Assert.Equal(
        [
            $"work_order|True|True|ww_bi_read:ww_reporting;ww_tenant_isolation:ww_app|True|True|True|False|False|{Base},tg_work_order_closed_freeze,tg_work_order_insert_guard,tg_work_order_project", // Run 6 K324: A1 BI read policies (amended on purpose); M043 (R7a, disclosed DBE edit): the insert guard (a Closed order only by the import); Run 4 R8 disclosed DBE edit: M056 membership trigger (K147)
            $"work_order_asset|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base},tg_work_order_asset_failure_kind,tg_work_order_asset_skip,tg_work_order_child_sealed", // M041 (R6a, disclosed DBE edit): the failure-kind trigger; Run 4 R5 disclosed edit: M051 stop skip trigger (K82)
            $"work_order_clock|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|tg_a_work_order_clock_provisional_guard,tg_a_work_order_clock_r4_guard,tg_bump_row_version,tg_immutable_content_stamp,tg_immutable_keys,tg_reject_delete,tg_reject_truncate", // Run 13 R3 disclosed DBE edit (Developer, found by the R4 sibling run): M218 tg_immutable_content_stamp (a clock content stamp never changes after insert)
            $"work_order_priority_setting|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            $"work_order_status_event|True|True|ww_tenant_isolation:ww_app|True|True|False|False|False|tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate,tg_reject_update",
            $"work_order_status_setting|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            // Run 14 R1 M225 / R4 M241 additive triggers (disclosed amendment, QA H27): M241 tg_immutable_pack_item on work_order_type_setting; M225 tg_a_work_order_clock_provisional_guard and Run 14 R4 M237 tg_a_work_order_clock_r4_guard on work_order_clock (above)
            $"work_order_type_setting|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_immutable_pack_item,tg_reject_delete,tg_reject_truncate",
        ], rows);

        // PUBLIC holds nothing on the new tables; the primary key is (org_id, id) and id must be a UUIDv7
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = 'PUBLIC' AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Order(StringComparer.Ordinal).Select(t => $"app.{t}:PRIMARY KEY (org_id, id)"), pks.Order(StringComparer.Ordinal));
        var (a, _) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c,
            "INSERT INTO app.work_order_status_setting (org_id, id, status, label, created_by, updated_by) VALUES (current_setting('app.org_id')::uuid, gen_random_uuid(), 'draft', 'v4 id', @a, @a)", ("a", System)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    // ---------------------------------------------------------------- no delete

    [Theory] // M030: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
    [MemberData(nameof(Tables))]
    public async Task GivenOwnRows_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var count = $"SELECT count(*) FROM app.{table} WHERE org_id = @o";
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, count, ("o", b.OrgId))) > 0);

        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId));
        var trig = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.OrgId)));
    }

    // ---------------------------------------------------------------- status events append-only

    [Fact] // spec 4.2: status events are append-only: ww_app has no UPDATE even on its own rows (42501), and tg_reject_update stops every role (WW001); control: an insert succeeds
    public async Task GivenOwnStatusEvent_WhenUpdated_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, b) = await OrgsAsync();
        var seeded = await SeedAsync(b);
        const string Update = "UPDATE app.work_order_status_event SET reason_text = 'rewritten', row_version = row_version + 1 WHERE id = @id";

        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order_status_event WHERE id = @id", ("id", seeded.EventId))));
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Update, ("id", seeded.EventId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(super, Update, ("id", seeded.EventId));
        Assert.Equal("WW001", trig.SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.work_order_status_event WHERE id = @id AND reason_text IS NULL", ("id", seeded.EventId)));

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertEvent, ("o", b.OrgId), ("w", seeded.OrderId), ("actor", b.O.Org.AdminId), ("a", System))));
    }

    // ---------------------------------------------------------------- seal of a closed order

    private const string Close = "UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w";
    private const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

    [Fact] // spec 6.1 / Closeout 6.3: a closed order refuses any change but the reopen (WW001), for ww_app and for a role that bypasses RLS; its asset lines refuse insert and update (WW001)
    public async Task GivenClosedOrder_WhenChangedOrChildWritten_ThenSealRefuses_AndReopenIsAllowed()
    {
        var o = await OrgAsync("m030-seal");
        var order = await NewOrderAsync(o);
        var asset = await NewAssetAsync(o);
        var other = await NewAssetAsync(o);

        // controls before the close: a line inserts and updates, the order changes (the updates rolled back)
        var line = await fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, InsertLine + " RETURNING id", ("o", o.OrgId), ("w", order), ("asset", asset), ("seq", 1), ("a", System)), commit: true);
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, "UPDATE app.work_order_asset SET outcome = 'done', row_version = row_version + 1 WHERE id = @id", ("id", line))));
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, "UPDATE app.work_order SET title = 'Before close', row_version = row_version + 1 WHERE id = @w", ("w", order))));

        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, Close, ("w", order)), commit: true));

        foreach (var set in new[]
        {
            "title = 'Edited after close'", "description = 'late note'", "status = 'cancelled'", "status = 'completed'", "estimated_cost = 1",
            "total_cost = 5", "safety_flag = NOT safety_flag", "reopen_count = reopen_count + 1", "status = 'in_progress', reopen_count = reopen_count + 1, title = 'x and reopen'",
            "status = 'in_progress'", "updated_at = now()",
        })
        {
            var ex = await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.work_order SET {set}, row_version = row_version + 1 WHERE id = @w", ("w", order)));
            Assert.True(ex.SqlState == "WW001", $"{set}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        var lineUpdate = await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.work_order_asset SET notes = 'late', row_version = row_version + 1 WHERE id = @id", ("id", line)));
        Assert.Equal("WW001", lineUpdate.SqlState);
        var lineInsert = await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c, InsertLine, ("o", o.OrgId), ("w", order), ("asset", other), ("seq", 2), ("a", System)));
        Assert.Equal("WW001", lineInsert.SqlState);

        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.work_order SET title = 'Owner edit', row_version = row_version + 1 WHERE id = @w", ("w", order))).SqlState);
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, InsertLine, ("o", o.OrgId), ("w", order), ("asset", other), ("seq", 2), ("a", System))).SqlState);
        }

        // a status event is still appended (the reopen and later transitions record events on the order)
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, """
            INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, 'closed', 'in_progress', 'reopen', now(), @actor, @a, @a)
            """, ("o", o.OrgId), ("w", order), ("actor", o.O.Org.AdminId), ("a", System))));

        // the reopen is the one permitted change; after it the order and its lines change again (all rolled back)
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, async c =>
        {
            var n = await Sql.ExecAsync(c, Reopen, ("w", order));
            await Sql.ExecAsync(c, InsertLine, ("o", o.OrgId), ("w", order), ("asset", other), ("seq", 2), ("a", System));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET title = 'After reopen', row_version = row_version + 1 WHERE id = @w", ("w", order));
            return n;
        }));
        Assert.Equal("closed|0|Isolation probe", (await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c, "SELECT status, reopen_count, title FROM app.work_order WHERE id = @w", ("w", order)))).Single());
    }

    [Fact] // Closeout 6.3 SL5: a closed regulated record takes addenda only: no reopen when the closeout level is regulated_inspection or the type is regulated (WW001); control: a routine order reopens
    public async Task GivenClosedRegulatedOrder_WhenReopened_ThenSealRefuses()
    {
        var o = await OrgAsync("m030-seal");
        var regulatedLevel = await NewOrderAsync(o, "regulated_inspection");
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, Close, ("w", regulatedLevel)), commit: true));
        Assert.Equal("WW001", (await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c, Reopen, ("w", regulatedLevel)))).SqlState);

        // a type marked regulated (inside one rolled-back transaction: the flag, a closed routine-level order of the type, the reopen)
        var routine = await NewOrderAsync(o, "routine");
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, Close, ("w", routine)), commit: true));
        var ex = await fx.AsAppAsync(o.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.work_order_type_setting SET regulated = true, row_version = row_version + 1 WHERE type_value_id = @t", ("t", o.TypeId));
            return await Sql.RaisesAsync(c, Reopen, ("w", routine));
        });
        Assert.Equal("WW001", ex.SqlState);

        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, Reopen, ("w", routine)))); // control: the type is not regulated (rolled back)
    }

    // ---------------------------------------------------------------- checks

    [Fact] // M030 CHECKs: status and closeout level in their codes; prior status required while on hold; an override needs its reason; a late entry needs its reason (23514)
    public async Task GivenInvalidRows_WhenWritten_ThenCheckRefuses()
    {
        var (_, b) = await OrgsAsync();
        var seeded = await SeedAsync(b);
        var cases = new (string Name, string Sql, string Constraint)[]
        {
            ("unknown status", "UPDATE app.work_order SET status = 'rejected', row_version = row_version + 1 WHERE id = @w", "work_order_status_check"),
            ("unknown level", "UPDATE app.work_order SET closeout_level = 'critical', row_version = row_version + 1 WHERE id = @w", "work_order_closeout_level_check"),
            ("hold without prior", "UPDATE app.work_order SET status = 'on_hold', row_version = row_version + 1 WHERE id = @w", "ck_work_order_hold_prior"),
            ("override without reason", "UPDATE app.work_order SET safety_flag_overridden_by = created_by, row_version = row_version + 1 WHERE id = @w", "ck_work_order_safety_override"),
            ("title too short", "UPDATE app.work_order SET title = 'ab', row_version = row_version + 1 WHERE id = @w", "work_order_title_check"),
            ("late without reason", """
                INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, late_entry, actor_user_id, created_by, updated_by)
                SELECT org_id, uuidv7(), id, 'draft', 'approved', 'approve', now() - interval '1 day', true, created_by, created_by, created_by FROM app.work_order WHERE id = @w
                """, "ck_work_order_status_event_late_reason"),
            ("unknown transition", """
                INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_kind, created_by, updated_by)
                SELECT org_id, uuidv7(), id, 'draft', 'approved', 'resume', now(), 'system', created_by, created_by FROM app.work_order WHERE id = @w
                """, "work_order_status_event_transition_check"),
        };
        foreach (var (name, sql, constraint) in cases)
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, sql, ("w", seeded.OrderId)));
            Assert.True(ex.SqlState == PostgresErrorCodes.CheckViolation && ex.ConstraintName == constraint, $"{name}: got {ex.SqlState} {ex.ConstraintName}");
        }

        // number and qr code are unique per organization and immutable
        var dup = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
            SELECT org_id, uuidv7(), number, title, site_id, location_id, type_id, closeout_level, priority_id, 'ZZZZZZZZZZZZ', created_by, updated_by FROM app.work_order WHERE id = @w
            """, ("w", seeded.OrderId)));
        Assert.Equal("uq_work_order_number", dup.ConstraintName);
        foreach (var set in new[] { "number = number || 'X'", "qr_code = 'YYYYYYYYYYYY'" })
        {
            var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"UPDATE app.work_order SET {set}, row_version = row_version + 1 WHERE id = @w", ("w", seeded.OrderId)));
            Assert.True(ex.SqlState == "WW003", $"{set}: expected WW003, got {ex.SqlState}");
        }

        // control: a hold with its prior status, a reasoned override (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, """
            UPDATE app.work_order SET status = 'on_hold', prior_status = 'approved', safety_flag = true, safety_flag_overridden_by = @u,
                   safety_flag_override_reason = 'Checked on site', row_version = row_version + 1 WHERE id = @w
            """, ("w", seeded.OrderId), ("u", b.O.Org.AdminId))));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M030: the seven entities round-trip through the hand-written EF mapping; A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingWorkOrders_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var asset = await NewAssetAsync(b);
        var id = Guid.CreateVersion7();
        var qr = Guid.CreateVersion7().ToString("N")[^12..];
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<WorkOrder>().Add(new WorkOrder
            {
                OrgId = b.OrgId, Id = id, Number = "EF-" + qr[..8], Title = "Replace pump seal", Description = "Leaking at the gland", SiteId = b.O.Org.SiteId,
                LocationId = b.S.Room1, TypeId = b.TypeId, CloseoutLevel = "breakdown", PriorityId = b.PriorityId, QrCode = qr, SafetyFlag = true,
                DueDate = new DateOnly(2026, 11, 30), EstimatedHours = 2.5m, EstimatedCost = 120.75m, RequesterUserId = b.O.Org.TechId, DeviceId = "tablet-2",
            });
            db.Set<WorkOrderAsset>().Add(new WorkOrderAsset { OrgId = b.OrgId, Id = Guid.CreateVersion7(), WorkOrderId = id, AssetId = asset, Sequence = 1, EquipmentIdentifier = "P-101", AssetSafetySnapshot = true });
            db.Set<WorkOrderStatusEvent>().Add(new WorkOrderStatusEvent
            {
                OrgId = b.OrgId, Id = Guid.CreateVersion7(), WorkOrderId = id, ToStatus = "draft", Transition = "create", OccurredAt = DateTimeOffset.UtcNow, ActorUserId = b.O.Org.AdminId,
            });
            db.Set<WorkOrderClock>().Add(new WorkOrderClock { OrgId = b.OrgId, Id = Guid.CreateVersion7(), WorkOrderId = id, PriorityValueId = b.PriorityId, Parameters = """{"basis":"wall","target_minutes":2880}""" });
            await db.SaveChangesAsync();
            return true;
        });

        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var wo = await db.Set<WorkOrder>().SingleAsync(x => x.Id == id);
            wo.Status = "on_hold";
            wo.PriorStatus = "approved";
            await db.SaveChangesAsync();
            return true;
        });

        var (order, lines, events, clock, types, priorities, statuses) = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == id),
                await db.Set<WorkOrderAsset>().AsNoTracking().CountAsync(x => x.WorkOrderId == id),
                await db.Set<WorkOrderStatusEvent>().AsNoTracking().CountAsync(x => x.WorkOrderId == id),
                await db.Set<WorkOrderClock>().AsNoTracking().SingleAsync(x => x.WorkOrderId == id),
                await db.Set<WorkOrderTypeSetting>().AsNoTracking().CountAsync(),
                await db.Set<WorkOrderPrioritySetting>().AsNoTracking().CountAsync(),
                await db.Set<WorkOrderStatusSetting>().AsNoTracking().CountAsync());
        });
        Assert.Equal("on_hold", order.Status);
        Assert.Equal("approved", order.PriorStatus);
        Assert.Equal(2, order.RowVersion);
        Assert.Equal(120.75m, order.EstimatedCost);
        Assert.Equal(new DateOnly(2026, 11, 30), order.DueDate);
        Assert.Equal("manual", order.Source);
        Assert.Equal("tablet-2", order.DeviceId);
        Assert.Equal(1, lines);
        Assert.Equal(1, events);
        Assert.Equal("not_started", clock.State);
        Assert.Contains("target_minutes", clock.Parameters, StringComparison.Ordinal);
        Assert.True(types >= 5 && priorities >= 4 && statuses == 11, $"settings {types}/{priorities}/{statuses}");

        var fromA = await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<WorkOrder>().AsNoTracking().CountAsync(x => x.Id == id) + await db.Set<WorkOrderAsset>().AsNoTracking().CountAsync(x => x.WorkOrderId == id)
                + await db.Set<WorkOrderStatusEvent>().AsNoTracking().CountAsync(x => x.WorkOrderId == id) + await db.Set<WorkOrderClock>().AsNoTracking().CountAsync(x => x.WorkOrderId == id);
        });
        Assert.Equal(0, fromA);
    }

    // ---------------------------------------------------------------- seeds and M029

    [Fact] // contract section 2: a new organization holds the five work order lists, the work_order numbering sequence, the type, priority and status settings; the rule data is seeded; M029 widened the CHECKs
    public async Task GivenNewOrganization_WhenProvisioned_ThenWorkOrderSeedsExist_AndM029AcceptsWorkOrderValues()
    {
        var o = await OrgAsync("m030-seed");
        Assert.Equal(
        [
            "corrective:breakdown:false:false:false:false", "inspection:regulated_inspection:true:false:true:false", "project:routine:false:false:true:false",
            "routine_pm:routine:false:false:true:false", "safety_critical:safety_critical:true:false:false:false",
        ], await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c, """
            SELECT v.code || ':' || s.closeout_level || ':' || s.verification_required || ':' || s.approval_required || ':' || s.planned_default || ':' || s.regulated
            FROM app.work_order_type_setting s JOIN app.config_list_value v ON v.id = s.type_value_id ORDER BY v.code
            """)));
        Assert.Equal(["emergency:1:true:60", "urgent:2:false:240", "routine:3:false:2880", "low:4:false:"], await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c, """
            SELECT v.code || ':' || s.rank || ':' || s.emergency || ':' || coalesce(s.response_target_minutes::text, '')
            FROM app.work_order_priority_setting s JOIN app.config_list_value v ON v.id = s.priority_value_id ORDER BY s.rank
            """)));
        Assert.Equal(11L, await fx.CountAsync(o.OrgId, "SELECT count(*) FROM app.work_order_status_setting WHERE NOT hidden"));
        Assert.Equal("On hold", await fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT label FROM app.work_order_status_setting WHERE status = 'on_hold'")));
        Assert.Equal(["Cancel reason:other", "Decline reason:other", "Hold reason:other", "Other cost category:other"], await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c, """
            SELECT l.name || ':' || v.code FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'work_orders' AND v.system_defined ORDER BY 1
            """)));
        Assert.Equal("WO-|6|never|1", (await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c,
            "SELECT prefix, digits, restart_rule, next_number FROM app.numbering_sequence WHERE applies_to = 'work_order' AND site_id IS NULL"))).Single());

        // rule data (platform rows; citation pending confirmation)
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            Assert.Equal(["workorders.list:workorders.bulk_max_selection:100:orders", "workorders.timestamps:workorders.late_margin_minutes:15:minutes"], await Sql.RowsAsync(owner, """
                SELECT s.name || ':' || v.rule_key || ':' || v.value_number::int || ':' || v.unit FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
                WHERE s.org_id IS NULL AND s.name IN ('workorders.list', 'workorders.timestamps') ORDER BY 1 -- R1 rule sets only (disclosed test edit R2b: later rounds add workorders.* sets)
                """));
            Assert.Equal(2L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM rules.rule_set WHERE org_id IS NULL AND name IN ('workorders.list', 'workorders.timestamps') AND source_citation LIKE 'orchestrator default 2026-11-02, to confirm%'"));
        }

        // M029: custom fields and their values accept work_order and work_request; an unknown value is still refused (all rolled back)
        Assert.Equal(1, await fx.AsAppAsync(o.OrgId, async c =>
        {
            var def = await Sql.ScalarAsync<Guid>(c, """
                INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by)
                VALUES (@o, uuidv7(), 'work_order', 'Permit number', 'text', @a, @a) RETURNING id
                """, ("o", o.OrgId), ("a", System));
            await Sql.ExecAsync(c, "INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by) VALUES (@o, uuidv7(), 'work_request', 'Room phone', 'text', @a, @a)",
                ("o", o.OrgId), ("a", System));
            return await Sql.ExecAsync(c, """
                INSERT INTO app.custom_field_value (org_id, id, definition_id, record_type, record_id, value_text, created_by, updated_by)
                VALUES (@o, uuidv7(), @d, 'work_order', uuidv7(), 'PTW-7', @a, @a)
                """, ("o", o.OrgId), ("d", def), ("a", System));
        }));
        var bad = await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c,
            "INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by) VALUES (@o, uuidv7(), 'purchase_order', 'X', 'text', @a, @a)",
            ("o", o.OrgId), ("a", System)));
        Assert.Equal("custom_field_definition_applies_to_check", bad.ConstraintName);
        var badSeq = await fx.AsAppAsync(o.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.numbering_sequence (org_id, id, name, applies_to, next_number, digits, restart_rule, scope_kind, created_by, updated_by)
            VALUES (@o, uuidv7(), 'Bad', 'invoice', 1, 6, 'never', 'organization', @a, @a)
            """, ("o", o.OrgId), ("a", System)));
        Assert.Equal("numbering_sequence_applies_to_check", badSeq.ConstraintName); // Run 5 R1 disclosed edit (K204): M059 makes purchase_order a valid numbering kind; 'invoice' is the unknown example
    }
}
