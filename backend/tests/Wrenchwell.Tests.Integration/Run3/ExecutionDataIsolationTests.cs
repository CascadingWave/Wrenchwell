using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R5a, migration M039 (Database Engineer; R5a contract forks F68, F69, F70, F72; Functional Spec Work Orders v1
/// sections 4.2, 5, 6.4 and 7.5; D14, D15). At the database floor, for the five new tables (labor_rate, time_entry,
/// time_entry_correction, work_order_part_line, work_order_other_cost): as ww_app with organization A's context, B's rows
/// cannot be read, inserted or updated, each refusal paired with a negative control from B's own context; foreign keys stay
/// inside the organization; RLS, grants and triggers as designed; DELETE refused for ww_app (42501) and by tg_reject_delete
/// for every role (WW002). A time entry never changes after stop (WW001), its identity never changes (WW003), one running
/// timer per user; corrections are append-only; the order's children are sealed with a closed order (labor_rate is
/// configuration, not a child). app.asset_status_event gains source and work_order_id (rows without them stay valid and read
/// null; a work order row names its order and an asset line of it); app.work_order_asset gains the removal columns. Every
/// UPDATE must bump row_version by one (40001 otherwise). Seeds: rule set workorders.time, the four record types following
/// work_order, the config list "Other cost category". Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class ExecutionDataIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["labor_rate", "time_entry", "time_entry_correction", "work_order_other_cost", "work_order_part_line"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'EXE-' || substr(md5(random()::text), 1, 10), 'Execution probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertLine = """
        INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by)
        VALUES (@o, @id, @w, @asset, @seq, @a, @a)
        """;

    private const string InsertRate = """
        INSERT INTO app.labor_rate (org_id, id, role_id, rate_per_hour_usd, effective_from, created_by, updated_by)
        VALUES (@o, @id, @role, 45.50, DATE '2026-01-01' + @n::int, @a, @a)
        """;

    private const string InsertTimer = """
        INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, role_id, entry_kind, state, started_at, occurred_at, labor_rate_id, rate_snapshot_usd,
                                    entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, @u, @role, 'timer', 'running', now() - interval '1 hour', now() - interval '1 hour', @rate, 45.50, @u, @a, @a)
        """;

    private const string InsertManual = """
        INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, role_id, entry_kind, state, duration_minutes, occurred_at, entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, @u, @role, 'manual', 'stopped', 90, now() - interval '3 hours', @u, @a, @a)
        """;

    private const string InsertRequest = """
        INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, actor_user_id, created_by, updated_by)
        VALUES (@o, @id, @w, @e, 'request', 'Forgot to stop the timer', @u, @a, @a)
        """;

    private const string InsertCorrection = """
        INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, original_values, new_values, actor_user_id, created_by, updated_by)
        VALUES (@o, @id, @w, @e, 'correction', 'Lunch break was included', '{"durationMinutes":90}'::jsonb, '{"durationMinutes":60}'::jsonb, @u, @a, @a)
        """;

    private const string InsertPart = """
        INSERT INTO app.work_order_part_line (org_id, id, work_order_id, work_order_asset_id, description, quantity, unit, non_catalogue, review_flag, entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, @line, 'Mechanical seal 35 mm', 1, 'each', true, true, @u, @a, @a)
        """;

    private const string InsertCost = """
        INSERT INTO app.work_order_other_cost (org_id, id, work_order_id, description, category_id, amount_usd, occurred_at, entered_by, created_by, updated_by)
        VALUES (@o, @id, @w, 'Crane hire', @cat, 250.00, now(), @u, @a, @a)
        """;

    private const string InsertStatusEvent = """
        INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, source, work_order_id, created_by, updated_by)
        VALUES (@o, @id, @asset, 'in_service', 'out_of_service', 'Seal leak', now(), @loc, @src, @w, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S, Guid TechRole)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: work order W with asset line L (asset A1; asset A2 is on no line), labor rate R of
    /// the technician role, the technician's running timer TR (rate snapshot), the administrator's stopped manual entry TS
    /// ("Rate missing") with a fix request C1, part line P on L, other cost OC (category travel) and a downtime event E
    /// (source work_order, order W, asset A1).
    /// </summary>
    private sealed record Seeded(Guid Order, Guid Line, Guid Asset, Guid Asset2, Guid Rate, Guid Running, Guid Stopped, Guid Request, Guid Part, Guid Cost,
        Guid Category, Guid Event);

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
            o = new Org(a, await fx.StructureAsync(a), await fx.RoleIdAsync(a.Org.OrgId, BaselineRoles.Technician));
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m039-iso-a"), await OrgAsync("m039-iso-b"));

    private static async Task<Guid> CategoryAsync(NpgsqlConnection c, string code = "travel") => await Sql.ScalarAsync<Guid>(c, """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'other cost category' AND v.code = @c
        """, ("c", code));

    private static int RateDay() => Random.Shared.Next(1, 3000);

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var asset = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "EXE-" + Guid.NewGuid().ToString("N")[..8]);
            var asset2 = await fx.AssetAsync(o.OrgId, o.S.PumpClass, o.S.Room1, "EXE-" + Guid.NewGuid().ToString("N")[..8]);
            Guid w = Guid.CreateVersion7(), line = Guid.CreateVersion7(), rate = Guid.CreateVersion7(), tr = Guid.CreateVersion7(), ts = Guid.CreateVersion7(),
                c1 = Guid.CreateVersion7(), p = Guid.CreateVersion7(), oc = Guid.CreateVersion7(), ev = Guid.CreateVersion7();
            var category = Guid.Empty;
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                category = await CategoryAsync(c);
                (string, object?) O = ("o", o.OrgId), A = ("a", System), W = ("w", w);
                await Sql.ExecAsync(c, InsertOrder, O, W, ("site", o.SiteId), ("loc", o.S.Room1), A);
                await Sql.ExecAsync(c, InsertLine, O, ("id", line), W, ("asset", asset), ("seq", 1), A);
                await Sql.ExecAsync(c, InsertRate, O, ("id", rate), ("role", o.TechRole), ("n", 0), A);
                await Sql.ExecAsync(c, InsertTimer, O, ("id", tr), W, ("u", o.TechId), ("role", o.TechRole), ("rate", rate), A);
                await Sql.ExecAsync(c, InsertManual, O, ("id", ts), W, ("u", o.AdminId), ("role", o.TechRole), A);
                await Sql.ExecAsync(c, InsertRequest, O, ("id", c1), W, ("e", ts), ("u", o.AdminId), A);
                await Sql.ExecAsync(c, InsertPart, O, ("id", p), W, ("line", line), ("u", o.TechId), A);
                await Sql.ExecAsync(c, InsertCost, O, ("id", oc), W, ("cat", category), ("u", o.TechId), A);
                return await Sql.ExecAsync(c, InsertStatusEvent, O, ("id", ev), ("asset", asset), ("loc", o.S.Room1), ("src", "work_order"), W, A);
            }, commit: true);
            s = new Seeded(w, line, asset, asset2, rate, tr, ts, c1, p, oc, category, ev);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Guid ProbeId(Seeded s, string table) => table switch
    {
        "labor_rate" => s.Rate,
        "time_entry" => s.Running,
        "time_entry_correction" => s.Request,
        "work_order_part_line" => s.Part,
        "work_order_other_cost" => s.Cost,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "labor_rate" => (InsertRate, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("role", o.TechRole), ("n", RateDay()), ("a", System)]),
        "time_entry" => (InsertManual, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("u", o.TechId), ("role", o.TechRole), ("a", System)]),
        "time_entry_correction" => (InsertCorrection, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("e", s.Stopped), ("u", o.AdminId), ("a", System)]),
        "work_order_part_line" => (InsertPart, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("line", s.Line), ("u", o.AdminId), ("a", System)]),
        "work_order_other_cost" => (InsertCost, [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("cat", s.Category), ("u", o.AdminId), ("a", System)]),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    /// <summary>One statement per table reaching the organization's rows (an UPDATE bumping row_version, or a read for the append-only table).</summary>
    public static TheoryData<string, string> Updates => new()
    {
        { "labor_rate", "UPDATE app.labor_rate SET note = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "time_entry", "UPDATE app.time_entry SET row_version = row_version + 1 WHERE org_id = @t AND state = 'running'" },
        { "time_entry_correction", "SELECT count(*) FROM app.time_entry_correction WHERE org_id = @t" },
        { "work_order_part_line", "UPDATE app.work_order_part_line SET state = 'used', row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_other_cost", "UPDATE app.work_order_other_cost SET description = description, row_version = row_version + 1 WHERE org_id = @t" },
    };

    public static TheoryData<string> UpdatableTables => ["labor_rate", "time_entry", "work_order_part_line", "work_order_other_cost"];

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = @id";
        var id = ProbeId(s, table);

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("id", id))));
    }

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var (sql, args) = NewRow(table, b, s);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Theory] // PLT-10 AC1: A's statement aimed at B's rows reaches nothing; control: the same statement from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var isRead = statement.StartsWith("SELECT", StringComparison.Ordinal);
        async Task<long> Run(Guid ctx, bool commit) => await fx.AsAppAsync(ctx, async c =>
            isRead ? await Sql.ScalarAsync<long>(c, statement, ("t", b.OrgId)) : await Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit);

        Assert.Equal(0L, await Run(a.OrgId, commit: true));
        Assert.True(await Run(b.OrgId, commit: false) > 0, $"negative control: B's context must reach its {table} rows");
    }

    [Fact] // M039: references stay inside the organization (23503 naming the key); a correction names an entry of its own order; a work order downtime row names an asset line of its order; control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            (string, object?) O = ("o", a.OrgId), A = ("a", System), W = ("w", sa.Order);
            Guid NewId() => Guid.CreateVersion7();
            var entryOrderOfB = await Isolated(c, InsertManual, O, ("id", NewId()), ("w", sb.Order), ("u", a.AdminId), ("role", a.TechRole), A);
            var entryUserOfB = await Isolated(c, InsertManual, O, ("id", NewId()), W, ("u", b.TechId), ("role", a.TechRole), A);
            var entryRoleOfB = await Isolated(c, InsertManual, O, ("id", NewId()), W, ("u", a.AdminId), ("role", b.TechRole), A);
            var entryRateOfB = await Isolated(c, InsertTimer, O, ("id", NewId()), W, ("u", a.AdminId), ("role", a.TechRole), ("rate", sb.Rate), A);
            var correctionEntryOfB = await Isolated(c, InsertCorrection, O, ("id", NewId()), W, ("e", sb.Stopped), ("u", a.AdminId), A);
            var rateRoleOfB = await Isolated(c, InsertRate, O, ("id", NewId()), ("role", b.TechRole), ("n", RateDay()), A);
            var partOrderOfB = await Isolated(c, InsertPart, O, ("id", NewId()), ("w", sb.Order), ("line", sa.Line), ("u", a.AdminId), A);
            var partLineOfB = await Isolated(c, InsertPart, O, ("id", NewId()), W, ("line", sb.Line), ("u", a.AdminId), A);
            var costCategoryOfB = await Isolated(c, InsertCost, O, ("id", NewId()), W, ("cat", sb.Category), ("u", a.AdminId), A);
            var costOrderOfB = await Isolated(c, InsertCost, O, ("id", NewId()), ("w", sb.Order), ("cat", sa.Category), ("u", a.AdminId), A);
            var eventOrderOfB = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), ("asset", sa.Asset), ("loc", a.S.Room1), ("src", "work_order"), ("w", sb.Order), A);
            // A's own order, but an asset that is not a line of it
            var eventAssetNotOnOrder = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), ("asset", sa.Asset2), ("loc", a.S.Room1), ("src", "work_order"), W, A);

            // control: A's own ids insert
            var own = await Sql.ExecAsync(c, InsertManual, O, ("id", NewId()), W, ("u", a.AdminId), ("role", a.TechRole), A);
            own += await Sql.ExecAsync(c, InsertCorrection, O, ("id", NewId()), W, ("e", sa.Stopped), ("u", a.AdminId), A);
            own += await Sql.ExecAsync(c, InsertRate, O, ("id", NewId()), ("role", a.TechRole), ("n", RateDay()), A);
            own += await Sql.ExecAsync(c, InsertPart, O, ("id", NewId()), W, ("line", sa.Line), ("u", a.AdminId), A);
            own += await Sql.ExecAsync(c, InsertCost, O, ("id", NewId()), W, ("cat", sa.Category), ("u", a.AdminId), A);
            own += await Sql.ExecAsync(c, InsertStatusEvent, O, ("id", NewId()), ("asset", sa.Asset), ("loc", a.S.Room1), ("src", "work_order"), W, A);
            return (entryOrderOfB, entryUserOfB, entryRoleOfB, entryRateOfB, correctionEntryOfB, rateRoleOfB, partOrderOfB, partLineOfB, costCategoryOfB,
                costOrderOfB, eventOrderOfB, eventAssetNotOnOrder, own);
        });

        Assert.Equal("fk_time_entry_work_order_id", r.entryOrderOfB.ConstraintName);
        Assert.Equal("fk_time_entry_user_id", r.entryUserOfB.ConstraintName);
        Assert.Equal("fk_time_entry_role_id", r.entryRoleOfB.ConstraintName);
        Assert.Equal("fk_time_entry_labor_rate_id", r.entryRateOfB.ConstraintName);
        Assert.Equal("fk_time_entry_correction_time_entry_id", r.correctionEntryOfB.ConstraintName);
        Assert.Equal("fk_labor_rate_role_id", r.rateRoleOfB.ConstraintName);
        // B's order: either key of the part line may report first (both name B's order)
        Assert.StartsWith("fk_work_order_part_line_work_order", r.partOrderOfB.ConstraintName, StringComparison.Ordinal);
        Assert.Equal("fk_work_order_part_line_work_order_asset_id", r.partLineOfB.ConstraintName);
        Assert.Equal("fk_work_order_other_cost_category_id", r.costCategoryOfB.ConstraintName);
        Assert.Equal("fk_work_order_other_cost_work_order_id", r.costOrderOfB.ConstraintName);
        Assert.StartsWith("fk_asset_status_event_work_order", r.eventOrderOfB.ConstraintName, StringComparison.Ordinal);
        Assert.Equal("fk_asset_status_event_work_order_asset", r.eventAssetNotOnOrder.ConstraintName);
        Assert.Equal(6, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M039: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (UPDATE except the corrections), never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator; the running-timer index; the validated asset_status_event keys
    public async Task GivenM039_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname COLLATE "C"
            """, ("t", AllTables));
        const string Std = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True";
        Assert.Equal(
        [
            $"labor_rate|{Rls}|True|False|False|{Std}",
            $"time_entry|{Rls}|True|False|False|{Std},tg_time_entry_frozen,tg_work_order_child_sealed",
            $"time_entry_correction|{Rls}|False|False|False|{Std},tg_reject_update,tg_work_order_child_sealed",
            $"work_order_other_cost|{Rls}|True|False|False|{Std},tg_work_order_child_sealed",
            $"work_order_part_line|{Rls}|True|False|False|{Std},tg_work_order_child_sealed",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // TE1: one running timer per user (partial unique index)
        var running = (await Sql.RowsAsync(owner, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'app' AND indexname = 'ux_time_entry_running'")).Single();
        Assert.Contains("UNIQUE INDEX", running, StringComparison.Ordinal);
        Assert.Contains("(org_id, user_id) WHERE (state = 'running'::text)", running, StringComparison.Ordinal);

        // F69: the asset_status_event keys and check are validated; the new columns are nullable
        Assert.Equal(
        [
            "ck_asset_status_event_work_order|true",
            "fk_asset_status_event_work_order_asset|true",
            "fk_asset_status_event_work_order_id|true",
        ], await Sql.RowsAsync(owner, """
            SELECT conname || '|' || convalidated FROM pg_constraint
            WHERE conrelid = 'app.asset_status_event'::regclass AND conname LIKE '%work_order%' ORDER BY conname COLLATE "C"
            """));
        Assert.Equal(
        [
            "asset_status_event|source|text|YES",
            "asset_status_event|work_order_id|uuid|YES",
            "work_order_asset|removal_reason|text|YES",
            "work_order_asset|removed_at|timestamp with time zone|YES",
            "work_order_asset|removed_by|uuid|YES",
        ], await Sql.RowsAsync(owner, """
            SELECT table_name || '|' || column_name || '|' || data_type || '|' || is_nullable FROM information_schema.columns
            WHERE table_schema = 'app' AND ((table_name = 'asset_status_event' AND column_name IN ('source', 'work_order_id'))
               OR (table_name = 'work_order_asset' AND column_name IN ('removed_at', 'removed_by', 'removal_reason')))
            ORDER BY (table_name || '|' || column_name) COLLATE "C"
            """));
    }

    [Theory] // M039: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- every UPDATE bumps row_version

    [Theory] // M039: an UPDATE that does not write row_version + 1 is refused (40001); with the bump the row's version moves by exactly one (time_entry: the running timer)
    [MemberData(nameof(UpdatableTables))]
    public async Task GivenUpdatableRow_WhenUpdatedWithoutBump_ThenRefused_AndBumpMovesVersionByOne(string table)
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var id = ProbeId(s, table);
        var result = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var before = await Sql.ScalarAsync<int>(c, $"SELECT row_version FROM app.{table} WHERE id = @id", ("id", id));
            var stale = await Isolated(c, $"UPDATE app.{table} SET updated_by = updated_by WHERE id = @id", ("id", id));
            var after = await Sql.ScalarAsync<int>(c, $"UPDATE app.{table} SET updated_by = updated_by, row_version = row_version + 1 WHERE id = @id RETURNING row_version", ("id", id));
            return (before, stale, after);
        });
        Assert.Equal("40001", result.stale.SqlState);
        Assert.Equal(result.before + 1, result.after);
    }

    // ---------------------------------------------------------------- time entries (spec 6.4)

    [Fact] // spec 6.4: a stopped entry never changes (WW001, every role); the person, kind and rate never change even while running (WW003); the shape checks; control: the running timer stops once, then is frozen
    public async Task GivenTimeEntry_WhenChangedAfterStop_ThenFrozen_AndRunningTimerStopsOnce()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System), W = ("w", s.Order);
            // the stopped manual entry: no change of any column
            var note = await Isolated(c, "UPDATE app.time_entry SET note = 'Edited', row_version = row_version + 1 WHERE id = @id", ("id", s.Stopped));
            var duration = await Isolated(c, "UPDATE app.time_entry SET duration_minutes = 30, row_version = row_version + 1 WHERE id = @id", ("id", s.Stopped));
            var restart = await Isolated(c, """
                UPDATE app.time_entry SET state = 'running', duration_minutes = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Stopped));
            // the running timer: whose time, which kind and which rate never change (the start stays correctable until the stop)
            var kind = await Isolated(c, "UPDATE app.time_entry SET entry_kind = 'manual', row_version = row_version + 1 WHERE id = @id", ("id", s.Running));
            var rate = await Isolated(c, "UPDATE app.time_entry SET rate_snapshot_usd = 99, row_version = row_version + 1 WHERE id = @id", ("id", s.Running));
            var user = await Isolated(c, "UPDATE app.time_entry SET user_id = @u, row_version = row_version + 1 WHERE id = @id", ("u", b.AdminId), ("id", s.Running));

            // shape checks on insert
            Guid NewId() => Guid.CreateVersion7();
            var manualRunning = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'running', now(), @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);
            var stoppedNoDuration = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', now(), @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);
            var zeroDuration = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', 0, now(), @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);
            var backwards = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, started_at, ended_at, duration_minutes, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', now(), now() - interval '1 hour', 60, now(), @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);
            var lateNoReason = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, late_entry, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', 30, now() - interval '2 days', true, @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);
            var rateNoRow = await Isolated(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, rate_snapshot_usd, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @u, 'manual', 'stopped', 30, now(), 0, @u, @a, @a)
                """, O, W, ("u", b.AdminId), A);

            // control: the timer stops (with a late reason), then never changes again; a late manual entry with its reason inserts
            var stop = await Sql.ExecAsync(c, """
                UPDATE app.time_entry SET state = 'stopped', ended_at = now(), stop_recorded_at = now(), duration_minutes = 60, late_entry = true,
                  late_reason = 'Stopped from the office', row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Running));
            var afterStop = await Isolated(c, "UPDATE app.time_entry SET note = 'After stop', row_version = row_version + 1 WHERE id = @id", ("id", s.Running));
            var late = await Sql.ExecAsync(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, late_entry, late_reason, entered_by, created_by, updated_by)
                VALUES (@o, @id, @w, @u, 'manual', 'stopped', 30, now() - interval '2 days', true, 'Entered after the shift', @u, @a, @a)
                """, O, ("id", NewId()), W, ("u", b.AdminId), A);
            return (note, duration, restart, kind, rate, user, manualRunning, stoppedNoDuration, zeroDuration, backwards, lateNoReason, rateNoRow, stop, afterStop, late);
        });
        foreach (var ex in new[] { r.note, r.duration, r.restart, r.afterStop })
        {
            Assert.Equal("WW001", ex.SqlState);
        }

        foreach (var ex in new[] { r.kind, r.rate, r.user })
        {
            Assert.Equal("WW003", ex.SqlState);
        }

        Assert.Equal("ck_time_entry_running", r.manualRunning.ConstraintName);
        Assert.Equal("ck_time_entry_stopped", r.stoppedNoDuration.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.zeroDuration.SqlState);
        Assert.Equal("ck_time_entry_span", r.backwards.ConstraintName);
        Assert.Equal("ck_time_entry_late", r.lateNoReason.ConstraintName);
        Assert.Equal("ck_time_entry_rate", r.rateNoRow.ConstraintName);
        Assert.Equal(1, r.stop);
        Assert.Equal(1, r.late);

        // no role may change a stopped entry, the owner included
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.time_entry SET note = 'Owner', row_version = row_version + 1 WHERE id = @id", ("id", s.Stopped))).SqlState);
    }

    [Fact] // TE1: one running timer per user (23505 ux_time_entry_running); control: another person starts a timer, and the same person starts one after stopping the first
    public async Task GivenRunningTimer_WhenSamePersonStartsAnother_ThenRefused_AndOthersMayStart()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System), W = ("w", s.Order), Role = ("role", b.TechRole), Rate = ("rate", s.Rate);
            var second = await Isolated(c, InsertTimer, O, ("id", Guid.CreateVersion7()), W, ("u", b.TechId), Role, Rate, A);
            var other = await Sql.ExecAsync(c, InsertTimer, O, ("id", Guid.CreateVersion7()), W, ("u", b.AdminId), Role, Rate, A);
            await Sql.ExecAsync(c, """
                UPDATE app.time_entry SET state = 'stopped', ended_at = now(), stop_recorded_at = now(), duration_minutes = 60, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Running));
            var again = await Sql.ExecAsync(c, InsertTimer, O, ("id", Guid.CreateVersion7()), W, ("u", b.TechId), Role, Rate, A);
            return (second, other, again);
        });
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.second.SqlState);
        Assert.Equal(ExecutionDataValues.RunningIndex, r.second.ConstraintName);
        Assert.Equal(1, r.other);
        Assert.Equal(1, r.again);
    }

    [Fact] // TE4/TE5, MOB-09: corrections are append-only (42501 for ww_app, WW001 for every role); a request carries no values, a correction both values as objects; control: a request and a correction insert
    public async Task GivenCorrection_WhenChanged_ThenRefused_AndAppendOnly()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System), W = ("w", s.Order), E = ("e", s.Stopped), U = ("u", b.AdminId);
            var update = await Isolated(c, "UPDATE app.time_entry_correction SET reason = 'Edited', row_version = row_version + 1 WHERE id = @id", ("id", s.Request));
            var requestWithValues = await Isolated(c, """
                INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, new_values, actor_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @e, 'request', 'Wrong', '{"durationMinutes":1}'::jsonb, @u, @a, @a)
                """, O, W, E, U, A);
            var correctionNoValues = await Isolated(c, """
                INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, actor_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @e, 'correction', 'Wrong', @u, @a, @a)
                """, O, W, E, U, A);
            var correctionArray = await Isolated(c, """
                INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, original_values, new_values, actor_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @e, 'correction', 'Wrong', '[]'::jsonb, '{}'::jsonb, @u, @a, @a)
                """, O, W, E, U, A);
            var noReason = await Isolated(c, """
                INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, actor_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @e, 'request', '  ', @u, @a, @a)
                """, O, W, E, U, A);
            var request = await Sql.ExecAsync(c, InsertRequest, O, ("id", Guid.CreateVersion7()), W, E, U, A);
            var correction = await Sql.ExecAsync(c, InsertCorrection, O, ("id", Guid.CreateVersion7()), W, E, U, A);
            var entryUnchanged = await Sql.ScalarAsync<int>(c, "SELECT duration_minutes FROM app.time_entry WHERE id = @id", ("id", s.Stopped));
            return (update, requestWithValues, correctionNoValues, correctionArray, noReason, request, correction, entryUnchanged);
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.update.SqlState);
        Assert.Equal("ck_time_entry_correction_values", r.requestWithValues.ConstraintName);
        Assert.Equal("ck_time_entry_correction_values", r.correctionNoValues.ConstraintName);
        Assert.Equal("ck_time_entry_correction_values", r.correctionArray.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.noReason.SqlState);
        Assert.Equal(1, r.request);
        Assert.Equal(1, r.correction);
        Assert.Equal(90, r.entryUnchanged); // the correction is a record; the entry keeps its original value

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.time_entry_correction SET reason = 'Owner', row_version = row_version + 1 WHERE id = @id", ("id", s.Request))).SqlState);
    }

    // ---------------------------------------------------------------- the seal of a closed order

    [Fact] // child seal: a closed order takes no new time entry, correction, part line or other cost, and none of them changes (WW001); labor_rate is not a child; control: before the close all four are written
    public async Task GivenClosedOrder_WhenWritingExecutionRows_ThenSealed()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System);
            Guid w = Guid.CreateVersion7(), timer = Guid.CreateVersion7(), manual = Guid.CreateVersion7(), part = Guid.CreateVersion7(), cost = Guid.CreateVersion7();
            (string, object?) W = ("w", w), U = ("u", b.AdminId), Role = ("role", b.TechRole);
            await Sql.ExecAsync(c, InsertOrder, O, W, ("site", b.SiteId), ("loc", b.S.Room1), A);
            var before = await Sql.ExecAsync(c, InsertTimer, O, ("id", timer), W, U, Role, ("rate", s.Rate), A);
            before += await Sql.ExecAsync(c, InsertManual, O, ("id", manual), W, U, Role, A);
            before += await Sql.ExecAsync(c, InsertRequest, O, ("id", Guid.CreateVersion7()), W, ("e", manual), U, A);
            before += await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, entered_by, created_by, updated_by)
                VALUES (@o, @id, @w, 'Grease', 1, @u, @a, @a)
                """, O, ("id", part), W, U, A);
            before += await Sql.ExecAsync(c, InsertCost, O, ("id", cost), W, ("cat", s.Category), U, A);
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', row_version = row_version + 1 WHERE id = @w", W);

            var newEntry = await Isolated(c, InsertManual, O, ("id", Guid.CreateVersion7()), W, ("u", b.TechId), Role, A);
            var newCorrection = await Isolated(c, InsertCorrection, O, ("id", Guid.CreateVersion7()), W, ("e", manual), U, A);
            var newPart = await Isolated(c, """
                INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'Grease', 1, @u, @a, @a)
                """, O, W, U, A);
            var newCost = await Isolated(c, InsertCost, O, ("id", Guid.CreateVersion7()), W, ("cat", s.Category), U, A);
            var stopTimer = await Isolated(c, """
                UPDATE app.time_entry SET state = 'stopped', ended_at = now(), stop_recorded_at = now(), duration_minutes = 60, row_version = row_version + 1 WHERE id = @id
                """, ("id", timer));
            var usePart = await Isolated(c, "UPDATE app.work_order_part_line SET state = 'used', row_version = row_version + 1 WHERE id = @id", ("id", part));
            var editCost = await Isolated(c, "UPDATE app.work_order_other_cost SET amount_usd = 1, row_version = row_version + 1 WHERE id = @id", ("id", cost));
            // labor_rate is configuration: a rate is still entered while an order is closed
            var rate = await Sql.ExecAsync(c, InsertRate, O, ("id", Guid.CreateVersion7()), Role, ("n", RateDay()), A);
            return (before, newEntry, newCorrection, newPart, newCost, stopTimer, usePart, editCost, rate);
        });
        Assert.Equal(5, r.before);
        foreach (var ex in new[] { r.newEntry, r.newCorrection, r.newPart, r.newCost, r.stopTimer, r.usePart, r.editCost })
        {
            Assert.Equal("WW001", ex.SqlState);
        }

        Assert.Equal(1, r.rate);
    }

    // ---------------------------------------------------------------- part lines, other costs, labor rates (spec 4.2, 5)

    [Fact] // D15/WOM-22: a non-catalogue part is always flagged for review; quantity above zero; unit cost null stays null (never 0); the entered columns are immutable; labor rate identity immutable and one active rate per role and date; other cost late entry carries a reason
    public async Task GivenPartLinesCostsAndRates_WhenShapedWrongly_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System), W = ("w", s.Order), U = ("u", b.TechId);
            var unflagged = await Isolated(c, """
                INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, non_catalogue, review_flag, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'Odd bolt', 1, true, false, @u, @a, @a)
                """, O, W, U, A);
            var zeroQty = await Isolated(c, """
                INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'Odd bolt', 0, @u, @a, @a)
                """, O, W, U, A);
            var source = await Isolated(c, "UPDATE app.work_order_part_line SET source = 'issued', row_version = row_version + 1 WHERE id = @id", ("id", s.Part));
            var costNull = await Sql.ScalarAsync<bool>(c, "SELECT unit_cost_usd IS NULL FROM app.work_order_part_line WHERE id = @id", ("id", s.Part));
            var rateChange = await Isolated(c, "UPDATE app.labor_rate SET rate_per_hour_usd = 1, row_version = row_version + 1 WHERE id = @id", ("id", s.Rate));
            var rateTwice = await Isolated(c, InsertRate, O, ("id", Guid.CreateVersion7()), ("role", b.TechRole), ("n", 0), A);
            var lateCost = await Isolated(c, """
                INSERT INTO app.work_order_other_cost (org_id, id, work_order_id, description, category_id, amount_usd, occurred_at, late_entry, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'Taxi', @cat, 20, now() - interval '3 days', true, @u, @a, @a)
                """, O, W, ("cat", s.Category), U, A);
            // control: the rate is deactivated, then the same role and date take a new rate
            var deactivate = await Sql.ExecAsync(c, "UPDATE app.labor_rate SET active = false, row_version = row_version + 1 WHERE id = @id", ("id", s.Rate));
            var reenter = await Sql.ExecAsync(c, InsertRate, O, ("id", Guid.CreateVersion7()), ("role", b.TechRole), ("n", 0), A);
            return (unflagged, zeroQty, source, costNull, rateChange, rateTwice, lateCost, deactivate, reenter);
        });
        Assert.Equal("ck_work_order_part_line_review", r.unflagged.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.zeroQty.SqlState);
        Assert.Equal("WW003", r.source.SqlState);
        Assert.True(r.costNull);
        Assert.Equal("WW003", r.rateChange.SqlState);
        Assert.Equal(ExecutionDataValues.LaborRateIndex, r.rateTwice.ConstraintName);
        Assert.Equal("ck_work_order_other_cost_late", r.lateCost.ConstraintName);
        Assert.Equal(1, r.deactivate);
        Assert.Equal(1, r.reenter);
    }

    // ---------------------------------------------------------------- asset_status_event and work_order_asset (additive)

    [Fact] // F69/D14: a row written without the new columns stays valid and reads null (manual); a work order row names its order and an asset line of it; the source is one of four; control: work order and import rows insert
    public async Task GivenAssetStatusEvent_WhenWrittenWithAndWithoutWorkOrder_ThenNewColumnsAreAdditive()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?) O = ("o", b.OrgId), A = ("a", System), Loc = ("loc", b.S.Room1), Asset = ("asset", s.Asset);
            // as every writer before M039 wrote it: neither column named
            var legacyId = Guid.CreateVersion7();
            var legacy = await Sql.ExecAsync(c, """
                INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, created_by, updated_by)
                VALUES (@o, @id, @asset, 'in_service', 'out_of_service', 'Seal leak', now(), @loc, @a, @a)
                """, O, ("id", legacyId), Asset, Loc, A);
            var legacyRead = (await Sql.RowsAsync(c, "SELECT source, work_order_id FROM app.asset_status_event WHERE id = @id", ("id", legacyId))).Single();

            Guid NewId() => Guid.CreateVersion7();
            var sourceNoOrder = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "work_order"), ("w", DBNull.Value), A);
            var orderNoSource = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", DBNull.Value), ("w", s.Order), A);
            var manualWithOrder = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "manual"), ("w", s.Order), A);
            var unknownSource = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "sensor"), ("w", DBNull.Value), A);

            var workOrderRow = await Sql.ExecAsync(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "work_order"), ("w", s.Order), A);
            var importRow = await Sql.ExecAsync(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "import"), ("w", DBNull.Value), A);
            var appendOnly = await Isolated(c, "UPDATE app.asset_status_event SET source = 'manual', row_version = row_version + 1 WHERE id = @id", ("id", legacyId));
            // M041 (Run 3 R6a F101; disclosed Database Engineer edit): ck_asset_status_event_work_order widened, an out-of-service
            // episode taken on an order names that order (and only then); signoff_ref is written on the insert (append-only table)
            var outOfServiceNoOrder = await Isolated(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "out_of_service"), ("w", DBNull.Value), A);
            var outOfServiceRow = await Sql.ExecAsync(c, InsertStatusEvent, O, ("id", NewId()), Asset, Loc, ("src", "out_of_service"), ("w", s.Order), A);
            var signoffRow = await Sql.ExecAsync(c, """
                INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, effective_at, location_id_at_time, source, work_order_id, signoff_ref, created_by, updated_by)
                VALUES (@o, uuidv7(), @asset, 'out_of_service', 'in_service', now(), @loc, 'out_of_service', @w, uuidv7(), @a, @a)
                """, O, Asset, Loc, ("w", s.Order), A);
            return (legacy, legacyRead, sourceNoOrder, orderNoSource, manualWithOrder, unknownSource, workOrderRow, importRow, appendOnly, outOfServiceNoOrder, outOfServiceRow, signoffRow);
        });
        Assert.Equal("ck_asset_status_event_work_order", r.outOfServiceNoOrder.ConstraintName);
        Assert.Equal(1, r.outOfServiceRow);
        Assert.Equal(1, r.signoffRow);
        Assert.Equal(1, r.legacy);
        Assert.Equal("null|null", r.legacyRead);
        Assert.Equal("ck_asset_status_event_work_order", r.sourceNoOrder.ConstraintName);
        Assert.Equal("ck_asset_status_event_work_order", r.orderNoSource.ConstraintName);
        Assert.Equal("ck_asset_status_event_work_order", r.manualWithOrder.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.unknownSource.SqlState);
        Assert.Equal(1, r.workOrderRow);
        Assert.Equal(1, r.importRow);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.appendOnly.SqlState); // still append-only (M008: no UPDATE grant, tg_reject_update)

        // the seeded work order downtime row reads back with its source and order
        Assert.Equal($"work_order|{s.Order}", (await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c,
            "SELECT source, work_order_id FROM app.asset_status_event WHERE id = @id", ("id", s.Event)))).Single());
    }

    [Fact] // F72/WOM-08 AC3: a removal carries who, when and why (all three or none); the remover is of the organization; control: a line is removed and restored (the asset stays unique per order)
    public async Task GivenAssetLine_WhenRemoved_ThenAllThreeColumns_AndRestorable()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var partial = await Isolated(c, "UPDATE app.work_order_asset SET removed_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Line));
            var removerOfA = await Isolated(c, """
                UPDATE app.work_order_asset SET removed_at = now(), removed_by = @u, removal_reason = 'Wrong asset', row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("id", s.Line));
            var remove = await Sql.ExecAsync(c, """
                UPDATE app.work_order_asset SET removed_at = now(), removed_by = @u, removal_reason = 'Wrong asset', row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", s.Line));
            var secondLine = await Isolated(c, InsertLine, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("asset", s.Asset), ("seq", 2), ("a", System));
            var restore = await Sql.ExecAsync(c, """
                UPDATE app.work_order_asset SET removed_at = NULL, removed_by = NULL, removal_reason = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Line));
            return (partial, removerOfA, remove, secondLine, restore);
        });
        Assert.Equal("ck_work_order_asset_removed", r.partial.ConstraintName);
        Assert.Equal("fk_work_order_asset_removed_by", r.removerOfA.ConstraintName);
        Assert.Equal(1, r.remove);
        Assert.Equal("uq_work_order_asset_asset", r.secondLine.ConstraintName);
        Assert.Equal(1, r.restore);
    }

    // ---------------------------------------------------------------- seeds (rule, record types, config list)

    [Fact] // F68/F70: rule set workorders.time is seeded approved with timer_max_hours and a citation; the four record types follow work_order (not regulated, not purged); the organization has the "Other cost category" list with its five values
    public async Task GivenSystemSeed_WhenReadingTimeRuleRecordTypesAndCostList_ThenSeeded()
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var values = await Sql.RowsAsync(owner, """
            SELECT v.rule_key || '|' || v.value_kind || '|' || coalesce(v.unit, '-')
            FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.name = 'workorders.time' AND s.status = 'approved' ORDER BY v.rule_key COLLATE "C"
            """);
        Assert.Equal(["workorders.timer_max_hours|number|hours"], values);
        var citation = (await Sql.RowsAsync(owner, "SELECT source_citation FROM rules.rule_set WHERE org_id IS NULL AND name = 'workorders.time'")).Single();
        Assert.InRange(citation.Length, 1, 499);

        Assert.Equal(
        [
            "time_entry|app.time_entry|created|false|false|work_order|work_order_id",
            "time_entry_correction|app.time_entry_correction|created|false|false|work_order|work_order_id",
            "work_order_other_cost|app.work_order_other_cost|created|false|false|work_order|work_order_id",
            "work_order_part_line|app.work_order_part_line|created|false|false|work_order|work_order_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code IN ('time_entry', 'time_entry_correction', 'work_order_part_line', 'work_order_other_cost') ORDER BY t.code COLLATE "C"
            """));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM rules.record_type WHERE code = 'labor_rate'"));

        var list = await fx.AsAppAsync(b.OrgId, c => Sql.RowsAsync(c, """
            SELECT l.kind || '|' || v.code || '|' || v.system_defined FROM app.config_list l JOIN app.config_list_value v ON v.list_id = l.id
            WHERE l.owning_area = 'work_orders' AND l.name = 'Other cost category' ORDER BY v.sort_order
            """));
        Assert.Equal(
        [
            "category|contractor|false", "category|rental|false", "category|consumable_not_in_parts|false", "category|travel|false", "category|other|true",
        ], list);
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M039: the entities round-trip through the hand-written EF mapping (numeric, jsonb, the asset_status_event and work_order_asset columns); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM039Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var part = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new WorkOrderPartLine
            {
                OrgId = b.OrgId, Id = part, WorkOrderId = s.Order, Description = "V-belt A42", Quantity = 2.5m, Unit = "each", EnteredBy = b.AdminId,
                CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var timer = await db.Set<TimeEntry>().SingleAsync(x => x.Id == s.Running);
            Assert.Equal(ExecutionDataValues.KindTimer, timer.EntryKind);
            Assert.Equal(45.50m, timer.RateSnapshotUsd);
            Assert.Equal(s.Rate, timer.LaborRateId);
            var manual = await db.Set<TimeEntry>().SingleAsync(x => x.Id == s.Stopped);
            Assert.Null(manual.RateSnapshotUsd); // "Rate missing", never 0
            Assert.Equal(90, manual.DurationMinutes);
            var request = await db.Set<TimeEntryCorrection>().SingleAsync(x => x.Id == s.Request);
            Assert.Equal(ExecutionDataValues.CorrectionRequest, request.Kind);
            Assert.Null(request.NewValues);
            var rate = await db.Set<LaborRate>().SingleAsync(x => x.Id == s.Rate);
            Assert.Equal(new DateOnly(2026, 1, 1), rate.EffectiveFrom);
            var line = await db.Set<WorkOrderPartLine>().SingleAsync(x => x.Id == part);
            Assert.Equal(2.5m, line.Quantity);
            Assert.Null(line.UnitCostUsd);
            Assert.Equal(ExecutionDataValues.PartPlanned, line.State);
            var cost = await db.Set<WorkOrderOtherCost>().SingleAsync(x => x.Id == s.Cost);
            Assert.Equal(250.00m, cost.AmountUsd);
            var ev = await db.Set<AssetStatusEvent>().SingleAsync(x => x.Id == s.Event);
            Assert.Equal(ExecutionDataValues.SourceWorkOrder, ev.Source);
            Assert.Equal(s.Order, ev.WorkOrderId);
            var assetLine = await db.Set<WorkOrderAsset>().SingleAsync(x => x.Id == s.Line);
            Assert.Null(assetLine.RemovedAt);
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<TimeEntry>().AnyAsync(x => x.Id == s.Running));
            Assert.False(await db.Set<TimeEntryCorrection>().AnyAsync(x => x.Id == s.Request));
            Assert.False(await db.Set<LaborRate>().AnyAsync(x => x.Id == s.Rate));
            Assert.False(await db.Set<WorkOrderPartLine>().AnyAsync(x => x.Id == part));
            Assert.False(await db.Set<WorkOrderOtherCost>().AnyAsync(x => x.Id == s.Cost));
            return true;
        });
    }
}
