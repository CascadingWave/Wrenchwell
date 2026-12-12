using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R2, migration M047 (Database Engineer; Functional Spec Preventive Maintenance v1 sections 4, 4.1, 4.2, 4.3, 6.1
/// to 6.4 and 13; Addendum D1, D3, D5, D6, D10, D11, D12, D25). At the database floor, for the seven new tables (pm_schedule,
/// pm_schedule_version, pm_change_proposal, pm_trigger, pm_target, pm_instance, pm_cycle): as ww_app with organization A's
/// context, B's rows cannot be read, inserted or updated, each refusal paired with a negative control from B's own context;
/// foreign keys stay inside the organization (and the schedule); DELETE refused for ww_app (42501) and by trigger for every
/// role (WW002). Plus: the D3 cycle key (ON CONFLICT no-op, 23505 without it), the immutable work_order.pm_cycle_id that needs
/// its schedule, the spec 6.1 state moves and the frozen Retired schedule, the append-only version, the decided-once proposal,
/// the regulated shape, the frozen final cycle, the numbering sequence 'pm_schedule', record types and the EF mapping.
/// Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class R2IsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
        ["pm_change_proposal", "pm_cycle", "pm_instance", "pm_schedule", "pm_schedule_version", "pm_target", "pm_trigger"];

    private const string InsertSchedule = """
        INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule,
                                     parent_pm_schedule_id, created_by, updated_by)
        VALUES (@o, @id, @num, @name, @state, @type, @prio, 14, 'reset_from_completion', @parent, @a, @a)
        """;

    private const string InsertVersion = """
        INSERT INTO app.pm_schedule_version (org_id, id, pm_schedule_id, version, effective_date, snapshot, proposed_by, approved_by, approved_at, created_by, updated_by)
        VALUES (@o, @id, @p, @v, DATE '2026-11-05', '{"name":"probe"}'::jsonb, @u, @ap, @at, @a, @a)
        """;

    private const string InsertProposal = """
        INSERT INTO app.pm_change_proposal (org_id, id, pm_schedule_id, base_version, proposed_by, reason, current_snapshot, proposed_snapshot, changed_attributes, created_by, updated_by)
        VALUES (@o, @id, @p, 1, @u, 'Interval shortened after audit', '{"hard_max_value":12}'::jsonb, '{"hard_max_value":6}'::jsonb, ARRAY['hard_max_value'], @a, @a)
        """;

    private const string InsertTrigger = """
        INSERT INTO app.pm_trigger (org_id, id, pm_schedule_id, kind, sequence, params, created_by, updated_by)
        VALUES (@o, @id, @p, 'calendar', 0, '{"interval_n":1,"interval_unit":"months","mode":"fixed","anchor_date":"2026-11-05"}'::jsonb, @a, @a)
        """;

    private const string InsertTarget = """
        INSERT INTO app.pm_target (org_id, id, pm_schedule_id, target_type, asset_id, site_id, created_by, updated_by)
        VALUES (@o, @id, @p, 'asset', @asset, @site, @a, @a)
        """;

    private const string InsertInstance = """
        INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, next_due_local_date, effective_due_local_date, site_id, site_tz_id, activated_local_date, created_by, updated_by)
        VALUES (@o, @id, @p, @asset, DATE '2026-12-05', DATE '2026-12-05', @site, 'America/Chicago', DATE '2026-11-05', @a, @a)
        """;

    private const string InsertCycle = """
        INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, regulated, site_tz_id, created_by, updated_by)
        VALUES (@o, @id, @i, @p, @key, 'calendar', DATE '2026-12-05', false, 'America/Chicago', @a, @a)
        """;

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, source, generated, pm_schedule_id, pm_cycle_id, created_by, updated_by)
        VALUES (@o, @w, 'PMW-' || substr(md5(random()::text), 1, 10), 'PM probe', @site, @loc, @type, 'routine', @prio, substr(md5(random()::text), 1, 12), 'pm', true, @p, @c, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S, Guid TypeId, Guid PriorityId, Guid Asset, Guid Asset2)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid Admin2Id => O.Admin2Id;
    }

    /// <summary>One organization's committed data: active schedule P (version V1, open proposal Pr, trigger T, target G on asset 1, instance I, open cycle C) and generated order W of cycle C.</summary>
    private sealed record Seeded(Guid Schedule, Guid Version, Guid Proposal, Guid Trigger, Guid Target, Guid Instance, Guid Cycle, Guid Order);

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
            var (type, prio) = await fx.AsAppAsync(a.Org.OrgId, async c => (
                await Sql.ScalarAsync<Guid>(c, """
                    SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                    WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'
                    """),
                await Sql.ScalarAsync<Guid>(c, """
                    SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                    WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'
                    """)));
            var asset = await fx.AssetAsync(a.Org.OrgId, s.PumpClass, s.Room1, "PM-A1-" + key);
            var asset2 = await fx.AssetAsync(a.Org.OrgId, s.PumpClass, s.Room1, "PM-A2-" + key);
            o = new Org(a, s, type, prio, asset, asset2);
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m047-iso-a"), await OrgAsync("m047-iso-b"));

    private static string Number() => "PM-" + Random.Shared.Next(100_000_000, 999_999_999).ToString(global::System.Globalization.CultureInfo.InvariantCulture);

    private static string Name() => "Probe PM " + Guid.NewGuid().ToString("N")[..12];

    private static (string, object?)[] ScheduleArgs(Org o, Guid id, string state = "draft", Guid? parent = null, string? name = null, Guid? type = null) =>
        [("o", o.OrgId), ("id", id), ("num", Number()), ("name", name ?? Name()), ("state", state), ("type", type ?? o.TypeId), ("prio", o.PriorityId), ("parent", parent), ("a", System)];

    private static (string, object?)[] VersionArgs(Guid org, Guid id, Guid schedule, int version, Guid proposer, Guid? approver = null) =>
        [("o", org), ("id", id), ("p", schedule), ("v", version), ("u", proposer), ("ap", approver), ("at", approver is null ? null : DateTimeOffset.UtcNow), ("a", System)];

    private static (string, object?)[] ProposalArgs(Guid org, Guid id, Guid schedule, Guid proposer) =>
        [("o", org), ("id", id), ("p", schedule), ("u", proposer), ("a", System)];

    private static (string, object?)[] TriggerArgs(Guid org, Guid id, Guid schedule) => [("o", org), ("id", id), ("p", schedule), ("a", System)];

    private static (string, object?)[] TargetArgs(Guid org, Guid id, Guid schedule, Guid asset, Guid site) =>
        [("o", org), ("id", id), ("p", schedule), ("asset", asset), ("site", site), ("a", System)];

    private static (string, object?)[] InstanceArgs(Guid org, Guid id, Guid schedule, Guid asset, Guid site) =>
        [("o", org), ("id", id), ("p", schedule), ("asset", asset), ("site", site), ("a", System)];

    private static (string, object?)[] CycleArgs(Guid org, Guid id, Guid instance, Guid schedule, string key) =>
        [("o", org), ("id", id), ("i", instance), ("p", schedule), ("key", key), ("a", System)];

    private static (string, object?)[] OrderArgs(Org o, Guid w, Guid? schedule, Guid? cycle) =>
        [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("type", o.TypeId), ("prio", o.PriorityId), ("p", schedule), ("c", cycle), ("a", System)];

    private static string Key() => "2026-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid p = Guid.CreateVersion7(), v = Guid.CreateVersion7(), pr = Guid.CreateVersion7(), t = Guid.CreateVersion7(), g = Guid.CreateVersion7(),
                i = Guid.CreateVersion7(), c = Guid.CreateVersion7(), w = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertSchedule, ScheduleArgs(o, p, "active"));
                await Sql.ExecAsync(conn, InsertVersion, VersionArgs(o.OrgId, v, p, 1, o.AdminId));
                await Sql.ExecAsync(conn, InsertProposal, ProposalArgs(o.OrgId, pr, p, o.AdminId));
                await Sql.ExecAsync(conn, InsertTrigger, TriggerArgs(o.OrgId, t, p));
                await Sql.ExecAsync(conn, InsertTarget, TargetArgs(o.OrgId, g, p, o.Asset, o.SiteId));
                await Sql.ExecAsync(conn, InsertInstance, InstanceArgs(o.OrgId, i, p, o.Asset, o.SiteId));
                await Sql.ExecAsync(conn, InsertCycle, CycleArgs(o.OrgId, c, i, p, "2026-12-05"));
                return await Sql.ExecAsync(conn, InsertOrder, OrderArgs(o, w, p, c));
            }, commit: true);
            s = new Seeded(p, v, pr, t, g, i, c, w);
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
        "pm_schedule" => s.Schedule,
        "pm_schedule_version" => s.Version,
        "pm_change_proposal" => s.Proposal,
        "pm_trigger" => s.Trigger,
        "pm_target" => s.Target,
        "pm_instance" => s.Instance,
        "pm_cycle" => s.Cycle,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "pm_schedule" => (InsertSchedule, ScheduleArgs(o, Guid.CreateVersion7())),
        "pm_schedule_version" => (InsertVersion, VersionArgs(o.OrgId, Guid.CreateVersion7(), s.Schedule, Random.Shared.Next(100, 1_000_000), o.AdminId, o.Admin2Id)),
        "pm_change_proposal" => (InsertProposal, ProposalArgs(o.OrgId, Guid.CreateVersion7(), s.Schedule, o.AdminId)),
        "pm_trigger" => (InsertTrigger, TriggerArgs(o.OrgId, Guid.CreateVersion7(), s.Schedule)),
        "pm_target" => (InsertTarget, TargetArgs(o.OrgId, Guid.CreateVersion7(), s.Schedule, o.Asset2, o.SiteId)),
        "pm_instance" => (InsertInstance, InstanceArgs(o.OrgId, Guid.CreateVersion7(), s.Schedule, o.Asset2, o.SiteId)),
        "pm_cycle" => (InsertCycle, CycleArgs(o.OrgId, Guid.CreateVersion7(), s.Instance, s.Schedule, Key())),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    public static TheoryData<string> Tables => [.. AllTables];

    private static async Task<PostgresException> Isolated(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        var ex = await Sql.RaisesAsync(c, sql, args);
        await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
        return ex;
    }

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // tenant isolation: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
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

    [Theory] // tenant isolation: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var (sql, args) = table == "pm_change_proposal"
            ? (InsertProposal, ProposalArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, b.AdminId))
            : NewRow(table, b, s);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        if (table == "pm_change_proposal")
        {
            // B already has its one open proposal: the control decides it first (rolled back), then the new one inserts
            Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
            {
                await Sql.ExecAsync(c, "UPDATE app.pm_change_proposal SET state = 'withdrawn', decided_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Proposal));
                return await Sql.ExecAsync(c, sql, args);
            }));
        }
        else
        {
            Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
        }
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's schedule, trigger, target, instance, cycle and proposal reach nothing (committed); control: from B's context each reaches its row (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var updates = new (string Sql, (string, object?)[] Args)[]
        {
            ("UPDATE app.pm_schedule SET description = 'Hijack', row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
            ("UPDATE app.pm_trigger SET sequence = sequence + 1, row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
            ("UPDATE app.pm_target SET sequence = sequence + 1, row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
            ("UPDATE app.pm_instance SET cycle_counter = cycle_counter + 1, row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
            ("UPDATE app.pm_cycle SET reschedule_count = reschedule_count + 1, row_version = row_version + 1 WHERE org_id = @t AND outcome = 'open'", [("t", b.OrgId)]),
            ("""
             UPDATE app.pm_change_proposal SET state = 'approved', decided_by = @d, decided_at = now(), row_version = row_version + 1
             WHERE org_id = @t AND state = 'proposed'
             """, [("t", b.OrgId), ("d", b.Admin2Id)]),
        };

        foreach (var (sql, args) in updates) Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, sql, args), commit: true));
        foreach (var (sql, args) in updates) Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args)) > 0, $"negative control: B reaches its rows ({sql})");
        Assert.Equal("proposed", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.pm_change_proposal WHERE id = @id", ("id", s.Proposal))));
    }

    [Fact] // M047: references stay inside the organization (23503 naming the key) and a cycle names an instance of its own schedule; control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            // a second schedule of A with its own instance, for the "instance of another schedule" probe
            var other = NewId();
            await Sql.ExecAsync(c, InsertSchedule, ScheduleArgs(a, other));
            var otherInstance = NewId();
            await Sql.ExecAsync(c, InsertInstance, InstanceArgs(a.OrgId, otherInstance, other, a.Asset, a.SiteId));

            var parentOfB = await Isolated(c, InsertSchedule, ScheduleArgs(a, NewId(), parent: sb.Schedule));
            var typeOfB = await Isolated(c, InsertSchedule, ScheduleArgs(a, NewId(), type: b.TypeId));
            var versionScheduleOfB = await Isolated(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sb.Schedule, 7, a.AdminId));
            var proposerOfB = await Isolated(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sa.Schedule, 8, b.AdminId));
            var proposalScheduleOfB = await Isolated(c, InsertProposal, ProposalArgs(a.OrgId, NewId(), sb.Schedule, a.AdminId));
            var triggerScheduleOfB = await Isolated(c, InsertTrigger, TriggerArgs(a.OrgId, NewId(), sb.Schedule));
            var targetAssetOfB = await Isolated(c, InsertTarget, TargetArgs(a.OrgId, NewId(), sa.Schedule, b.Asset2, a.SiteId));
            var targetSiteOfB = await Isolated(c, InsertTarget, TargetArgs(a.OrgId, NewId(), sa.Schedule, a.Asset2, b.SiteId));
            var instanceAssetOfB = await Isolated(c, InsertInstance, InstanceArgs(a.OrgId, NewId(), sa.Schedule, b.Asset2, a.SiteId));
            var cycleInstanceOfB = await Isolated(c, InsertCycle, CycleArgs(a.OrgId, NewId(), sb.Instance, sa.Schedule, Key()));
            var cycleInstanceOfOtherSchedule = await Isolated(c, InsertCycle, CycleArgs(a.OrgId, NewId(), otherInstance, sa.Schedule, Key()));
            var orderScheduleOfB = await Isolated(c, InsertOrder, OrderArgs(a, NewId(), sb.Schedule, null));
            var orderCycleOfB = await Isolated(c, InsertOrder, OrderArgs(a, NewId(), sa.Schedule, sb.Cycle));

            // control: A's own ids
            var own = 0;
            own += await Sql.ExecAsync(c, InsertSchedule, ScheduleArgs(a, NewId(), parent: sa.Schedule));
            own += await Sql.ExecAsync(c, InsertVersion, VersionArgs(a.OrgId, NewId(), other, 1, a.AdminId, a.Admin2Id));
            own += await Sql.ExecAsync(c, InsertProposal, ProposalArgs(a.OrgId, NewId(), other, a.AdminId));
            own += await Sql.ExecAsync(c, InsertTrigger, TriggerArgs(a.OrgId, NewId(), other));
            own += await Sql.ExecAsync(c, InsertTarget, TargetArgs(a.OrgId, NewId(), other, a.Asset, a.SiteId));
            own += await Sql.ExecAsync(c, InsertCycle, CycleArgs(a.OrgId, NewId(), otherInstance, other, Key()));
            own += await Sql.ExecAsync(c, InsertOrder, OrderArgs(a, NewId(), sa.Schedule, null));
            return (parentOfB, typeOfB, versionScheduleOfB, proposerOfB, proposalScheduleOfB, triggerScheduleOfB, targetAssetOfB, targetSiteOfB, instanceAssetOfB,
                cycleInstanceOfB, cycleInstanceOfOtherSchedule, orderScheduleOfB, orderCycleOfB, own);
        });

        Assert.Equal("fk_pm_schedule_parent_pm_schedule_id", r.parentOfB.ConstraintName);
        Assert.Equal("fk_pm_schedule_work_order_type_id", r.typeOfB.ConstraintName);
        Assert.Equal("fk_pm_schedule_version_pm_schedule_id", r.versionScheduleOfB.ConstraintName);
        Assert.Equal("fk_pm_schedule_version_proposed_by", r.proposerOfB.ConstraintName);
        Assert.Equal("fk_pm_change_proposal_pm_schedule_id", r.proposalScheduleOfB.ConstraintName);
        Assert.Equal("fk_pm_trigger_pm_schedule_id", r.triggerScheduleOfB.ConstraintName);
        Assert.Equal("fk_pm_target_asset_id", r.targetAssetOfB.ConstraintName);
        Assert.Equal("fk_pm_target_site_id", r.targetSiteOfB.ConstraintName);
        Assert.Equal("fk_pm_instance_asset_id", r.instanceAssetOfB.ConstraintName);
        Assert.Equal("fk_pm_cycle_instance_id", r.cycleInstanceOfB.ConstraintName);
        Assert.Equal("fk_pm_cycle_instance_id", r.cycleInstanceOfOtherSchedule.ConstraintName);
        Assert.Equal("fk_work_order_pm_schedule_id", r.orderScheduleOfB.ConstraintName);
        Assert.Equal("fk_work_order_pm_cycle_id", r.orderCycleOfB.ConstraintName);
        Assert.Equal(7, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M047: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (+UPDATE except the append-only version), never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator; the D3 key is a constraint; work_order keys
    public async Task GivenM047_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, """
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT string_agg(tgname, ',' ORDER BY tgname COLLATE "C") FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY c.relname COLLATE "C"
            """, ("t", AllTables));
        const string Rls = "True|True|ww_tenant_isolation:ww_app|True|True";
        const string Common = "tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate";
        const string RlsBi = "True|True|ww_bi_read:ww_reporting;ww_tenant_isolation:ww_app|True|True"; // Run 6 K324: A1 BI read policies (amended on purpose)
        Assert.Equal(
        [
            $"pm_change_proposal|{Rls}|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_pm_change_proposal_frozen,tg_reject_delete,tg_reject_truncate",
            $"pm_cycle|{RlsBi}|True|False|False|tg_a_pm_cycle_frozen,{Common}",
            $"pm_instance|{RlsBi}|True|False|False|{Common}",
            $"pm_schedule|{Rls}|True|False|False|tg_a_pm_schedule_state,tg_bump_row_version,tg_immutable_keys,tg_pm_schedule_protected_editors,tg_reject_delete,tg_reject_truncate", // G4-A1 (disclosed edit): M057 trigger
            $"pm_schedule_version|{Rls}|False|False|False|tg_a_pm_schedule_version_frozen,{Common}",
            $"pm_target|{Rls}|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_immutable_pack_flag_code,tg_reject_delete,tg_reject_truncate", // Run 13 Gate 4 (disclosed DBE amendment, F1297): M218 (Run 13 R3) tg_immutable_pack_flag_code (a flag target keeps its flag code)
            $"pm_trigger|{Rls}|True|False|False|{Common}",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // D3: the cycle key is a UNIQUE constraint (ON CONFLICT ON CONSTRAINT needs a constraint, not an index)
        Assert.Equal("UNIQUE (org_id, instance_id, cycle_key)", await Sql.ScalarAsync<string>(owner, """
            SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.pm_cycle'::regclass AND conname = 'uq_pm_cycle_instance_key' AND contype = 'u'
            """));
        Assert.Equal(["fk_work_order_pm_cycle_id|true", "fk_work_order_pm_schedule_id|true"], await Sql.RowsAsync(owner, """
            SELECT conname || '|' || convalidated FROM pg_constraint WHERE conrelid = 'app.work_order'::regclass AND conname IN ('fk_work_order_pm_schedule_id','fk_work_order_pm_cycle_id') ORDER BY 1
            """));
        Assert.Contains("'pm_cycle_id'", await Sql.ScalarAsync<string>(owner, """
            SELECT pg_get_triggerdef(t.oid) FROM pg_trigger t WHERE t.tgrelid = 'app.work_order'::regclass AND t.tgname = 'tg_immutable_keys'
            """), StringComparison.Ordinal);
        // a UUIDv4 id is refused (the v7 check), shown on the schedule
        var (a, _) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.pm_schedule (org_id, id, number, name, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (current_setting('app.org_id')::uuid, gen_random_uuid(), 'PM-V4', 'v4 id probe', @type, @prio, 14, 'reset_from_completion', @a, @a)
            """, ("type", a.TypeId), ("prio", a.PriorityId), ("a", System)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Theory] // M047: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- D3 cycle key, work order link

    [Fact] // D3: a second insert of the same (instance, cycle_key) is a no-op with ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key and 23505 without it; control: another key inserts
    public async Task GivenCycleKey_WhenInsertedTwice_ThenOnConflictIsNoOp_And23505Without()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var key = Key();
            var first = await Sql.ExecAsync(c, InsertCycle + " ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING", CycleArgs(b.OrgId, Guid.CreateVersion7(), s.Instance, s.Schedule, key));
            var again = await Sql.ExecAsync(c, InsertCycle + " ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING", CycleArgs(b.OrgId, Guid.CreateVersion7(), s.Instance, s.Schedule, key));
            var plain = await Isolated(c, InsertCycle, CycleArgs(b.OrgId, Guid.CreateVersion7(), s.Instance, s.Schedule, key));
            var other = await Sql.ExecAsync(c, InsertCycle, CycleArgs(b.OrgId, Guid.CreateVersion7(), s.Instance, s.Schedule, Key()));
            var rows = await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pm_cycle WHERE instance_id = @i AND cycle_key = @k", ("i", s.Instance), ("k", key));
            return (first, again, plain, other, rows);
        });
        Assert.Equal(1, r.first);
        Assert.Equal(0, r.again);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.plain.SqlState);
        Assert.Equal("uq_pm_cycle_instance_key", r.plain.ConstraintName);
        Assert.Equal(1, r.other);
        Assert.Equal(1L, r.rows);
    }

    [Fact] // D3: work_order.pm_cycle_id needs pm_schedule_id (ck_work_order_pm_cycle), is set at INSERT only and never changes (WW003, null -> value included); control: other columns of the order still update
    public async Task GivenWorkOrderPmCycle_WhenChanged_ThenRefused_AndNeedsSchedule()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var cycle2 = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertCycle, CycleArgs(b.OrgId, cycle2, s.Instance, s.Schedule, Key()));
            var noSchedule = await Isolated(c, InsertOrder, OrderArgs(b, Guid.CreateVersion7(), null, cycle2));
            var moved = await Isolated(c, "UPDATE app.work_order SET pm_cycle_id = @c, row_version = row_version + 1 WHERE id = @w", ("c", cycle2), ("w", s.Order));
            var cleared = await Isolated(c, "UPDATE app.work_order SET pm_cycle_id = NULL, row_version = row_version + 1 WHERE id = @w", ("w", s.Order));
            var plain = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, plain, s.Schedule, null));
            var setLater = await Isolated(c, "UPDATE app.work_order SET pm_cycle_id = @c, row_version = row_version + 1 WHERE id = @w", ("c", cycle2), ("w", plain));
            var linked = await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, Guid.CreateVersion7(), s.Schedule, cycle2));
            var title = await Sql.ExecAsync(c, "UPDATE app.work_order SET title = 'PM probe edited', row_version = row_version + 1 WHERE id = @w", ("w", s.Order));
            return (noSchedule, moved, cleared, setLater, linked, title);
        });
        Assert.Equal("ck_work_order_pm_cycle", r.noSchedule.ConstraintName);
        Assert.Equal("WW003", r.moved.SqlState);
        Assert.Equal("WW003", r.cleared.SqlState);
        Assert.Equal("WW003", r.setLater.SqlState);
        Assert.Equal(1, r.linked);
        Assert.Equal(1, r.title);
    }

    // ---------------------------------------------------------------- schedule state, version, proposal, regulated shape

    [Fact] // spec 6.1: moves only along the state table (draft -> suspended refused, WW001); a retired schedule refuses an UPDATE of name (WW001) and any way back; control: the row-version-only update passes and the name is free again
    public async Task GivenSchedule_WhenMovedOrRetired_ThenStateTableEnforced_AndRetiredFrozen()
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var p = Guid.CreateVersion7();
            var name = Name();
            await Sql.ExecAsync(c, InsertSchedule, ScheduleArgs(b, p, name: name));
            var draftToSuspended = await Isolated(c, "UPDATE app.pm_schedule SET state = 'suspended', suspend_cause = 'manual', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var sameNameUpper = await Isolated(c, InsertSchedule, ScheduleArgs(b, Guid.CreateVersion7(), name: name.ToUpperInvariant()));
            var activated = await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET state = 'active', activated_at = now(), row_version = row_version + 1 WHERE id = @p", ("p", p));
            var suspendNoCause = await Isolated(c, "UPDATE app.pm_schedule SET state = 'suspended', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var versionDown = await Isolated(c, "UPDATE app.pm_schedule SET version = 0, row_version = row_version + 1 WHERE id = @p", ("p", p));
            var retireNoReason = await Isolated(c, "UPDATE app.pm_schedule SET state = 'retired', retired_at = now(), retired_by = @u, row_version = row_version + 1 WHERE id = @p",
                ("u", b.AdminId), ("p", p));
            var retired = await Sql.ExecAsync(c, """
                UPDATE app.pm_schedule SET state = 'retired', retired_at = now(), retired_by = @u, retire_reason = 'Asset sold', row_version = row_version + 1 WHERE id = @p
                """, ("u", b.AdminId), ("p", p));
            var rename = await Isolated(c, "UPDATE app.pm_schedule SET name = 'Renamed after retirement', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var back = await Isolated(c, """
                UPDATE app.pm_schedule SET state = 'active', retired_at = NULL, retired_by = NULL, retire_reason = NULL, row_version = row_version + 1 WHERE id = @p
                """, ("p", p));
            var bump = await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET row_version = row_version + 1 WHERE id = @p", ("p", p));
            var nameFree = await Sql.ExecAsync(c, InsertSchedule, ScheduleArgs(b, Guid.CreateVersion7(), name: name));
            return (draftToSuspended, sameNameUpper, activated, suspendNoCause, versionDown, retireNoReason, retired, rename, back, bump, nameFree);
        });
        Assert.Equal("WW001", r.draftToSuspended.SqlState);
        Assert.Equal("ux_pm_schedule_name_live", r.sameNameUpper.ConstraintName);
        Assert.Equal(1, r.activated);
        Assert.Equal("ck_pm_schedule_suspend", r.suspendNoCause.ConstraintName);
        Assert.Equal("WW001", r.versionDown.SqlState);
        Assert.Equal("ck_pm_schedule_retired", r.retireNoReason.ConstraintName);
        Assert.Equal(1, r.retired);
        Assert.Equal("WW001", r.rename.SqlState);
        Assert.Equal("WW001", r.back.SqlState);
        Assert.Equal(1, r.bump);
        Assert.Equal(1, r.nameFree); // unique among non-retired only
    }

    [Fact] // PMS-13: pm_schedule_version refuses UPDATE for ww_app (no grant, 42501) and by trigger for a role that has it (WW001); the approver is never the proposer; one row per version; control: the row is visible to B
    public async Task GivenScheduleVersion_WhenUpdated_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Update = "UPDATE app.pm_schedule_version SET reason = 'Rewritten', row_version = row_version + 1 WHERE id = @id";
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pm_schedule_version WHERE id = @id", ("id", s.Version))));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Update, ("id", s.Version)))).SqlState);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, Update, ("id", s.Version))).SqlState);
        }

        var r = await fx.AsAppAsync(b.OrgId, async c => (
            await Isolated(c, InsertVersion, VersionArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, 50, b.AdminId, b.AdminId)),
            await Isolated(c, InsertVersion, VersionArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, 1, b.AdminId))));
        Assert.Equal("ck_pm_schedule_version_approval", r.Item1.ConstraintName);
        Assert.Equal("uq_pm_schedule_version_version", r.Item2.ConstraintName);
    }

    [Fact] // spec 6.4: a proposal is decided once, never by the proposer; a rejection needs a reason; only the decision columns change (WW003); a decided proposal refuses any UPDATE (WW001); one open proposal per schedule
    public async Task GivenProposal_WhenDecided_ThenOnce()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Decide = """
            UPDATE app.pm_change_proposal SET state = @st, decided_by = @d, decided_at = now(), decision_reason = @why, row_version = row_version + 1 WHERE id = @id
            """;
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var byProposer = await Isolated(c, Decide, ("st", "approved"), ("d", b.AdminId), ("why", "Fine"), ("id", s.Proposal));
            var rejectNoReason = await Isolated(c, Decide, ("st", "rejected"), ("d", b.Admin2Id), ("why", null), ("id", s.Proposal));
            var otherColumn = await Isolated(c, """
                UPDATE app.pm_change_proposal SET state = 'approved', decided_by = @d, decided_at = now(), reason = 'Changed', row_version = row_version + 1 WHERE id = @id
                """, ("d", b.Admin2Id), ("id", s.Proposal));
            var secondOpen = await Isolated(c, InsertProposal, ProposalArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, b.Admin2Id));
            var approved = await Sql.ExecAsync(c, Decide, ("st", "approved"), ("d", b.Admin2Id), ("why", "Matches the audit letter"), ("id", s.Proposal));
            var again = await Isolated(c, Decide, ("st", "rejected"), ("d", b.Admin2Id), ("why", "Changed my mind"), ("id", s.Proposal));
            var touched = await Isolated(c, "UPDATE app.pm_change_proposal SET decision_reason = 'Edited', row_version = row_version + 1 WHERE id = @id", ("id", s.Proposal));
            var nextOpen = await Sql.ExecAsync(c, InsertProposal, ProposalArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, b.Admin2Id));
            return (byProposer, rejectNoReason, otherColumn, secondOpen, approved, again, touched, nextOpen);
        });
        Assert.Equal("ck_pm_change_proposal_not_proposer", r.byProposer.ConstraintName);
        Assert.Equal("ck_pm_change_proposal_decision", r.rejectNoReason.ConstraintName);
        Assert.Equal("WW003", r.otherColumn.SqlState);
        Assert.Equal("ux_pm_change_proposal_open", r.secondOpen.ConstraintName);
        Assert.Equal(1, r.approved);
        Assert.Equal("WW001", r.again.SqlState);
        Assert.Equal("WW001", r.touched.SqlState);
        Assert.Equal(1, r.nextOpen);
    }

    [Fact] // PMS-03 / D10: regulated without a hard maximum is refused by CHECK (ck_pm_schedule_regulated); regulatory implies regulated; a regulated PM never consolidates and misses immediately overdue; hard max value and unit together; control: a complete regulated PM inserts
    public async Task GivenRegulatedSchedule_WhenShapeIncomplete_ThenRefusedByCheck()
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        const string Insert = """
            INSERT INTO app.pm_schedule (org_id, id, number, name, work_order_type_id, priority_id, lead_time_days, early_completion_rule, regulated, regulatory,
                                         hard_max_value, hard_max_unit, source_citation, interval_effective_date, open_order_policy, missed_cycle_policy, created_by, updated_by)
            VALUES (@o, @id, @num, @name, @type, @prio, 14, 'from_previous_due', @reg, @regy, @hmv, @hmu, @cite, @eff, @policy, @missed, @a, @a)
            """;
        (string, object?)[] Args(bool reg, bool regulatory, int? hmv, string? hmu, string? cite, DateOnly? eff, string policy = "create_new", string missed = "immediate_overdue") =>
            [("o", b.OrgId), ("id", Guid.CreateVersion7()), ("num", Number()), ("name", Name()), ("type", b.TypeId), ("prio", b.PriorityId), ("reg", reg), ("regy", regulatory),
             ("hmv", hmv), ("hmu", hmu), ("cite", cite), ("eff", eff), ("policy", policy), ("missed", missed), ("a", System)];
        var eff = new DateOnly(2026, 1, 1);
        var r = await fx.AsAppAsync(b.OrgId, async c => (
            noHardMax: await Isolated(c, Insert, Args(true, false, null, null, "Customer rule 12.3", eff)),
            noCitation: await Isolated(c, Insert, Args(true, false, 12, "months", null, eff)),
            noEffective: await Isolated(c, Insert, Args(true, false, 12, "months", "Customer rule 12.3", null)),
            halfHardMax: await Isolated(c, Insert, Args(false, false, 12, null, null, null, missed: "latest_only")),
            regulatoryOnly: await Isolated(c, Insert, Args(false, true, null, null, null, null, missed: "latest_only")),
            consolidate: await Isolated(c, Insert, Args(true, false, 12, "months", "Customer rule 12.3", eff, policy: "consolidate")),
            latestOnly: await Isolated(c, Insert, Args(true, false, 12, "months", "Customer rule 12.3", eff, missed: "latest_only")),
            ok: await Sql.ExecAsync(c, Insert, Args(true, true, 12, "months", "Customer rule 12.3", eff))));
        Assert.Equal("ck_pm_schedule_regulated", r.noHardMax.ConstraintName);
        Assert.Equal("ck_pm_schedule_regulated", r.noCitation.ConstraintName);
        Assert.Equal("ck_pm_schedule_regulated", r.noEffective.ConstraintName);
        Assert.Equal("ck_pm_schedule_hard_max", r.halfHardMax.ConstraintName);
        Assert.Equal("ck_pm_schedule_regulatory", r.regulatoryOnly.ConstraintName);
        Assert.Equal("ck_pm_schedule_regulated_policy", r.consolidate.ConstraintName);
        Assert.Equal("ck_pm_schedule_regulated_missed", r.latestOnly.ConstraintName);
        Assert.Equal(1, r.ok);
    }

    [Fact] // spec 4.2 / 6.3: a target carries exactly the reference of its type, one live per reference; a final cycle outcome freezes the row (WW001) and the cycle key is immutable (WW003); a trigger removal needs who and inactive; control: the open cycle updates
    public async Task GivenChildRows_WhenOutsideTheRules_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var classWithAsset = await Isolated(c, """
                INSERT INTO app.pm_target (org_id, id, pm_schedule_id, target_type, asset_id, asset_class_id, site_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @p, 'asset_class', @asset, @cls, @site, @a, @a)
                """, ("o", b.OrgId), ("p", s.Schedule), ("asset", b.Asset), ("cls", b.S.PumpClass), ("site", b.SiteId), ("a", System));
            var duplicateTarget = await Isolated(c, InsertTarget, TargetArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, b.Asset, b.SiteId));
            var duplicateInstance = await Isolated(c, InsertInstance, InstanceArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, b.Asset, b.SiteId));
            var removedActive = await Isolated(c, "UPDATE app.pm_trigger SET removed_at = now(), removed_by = @u, row_version = row_version + 1 WHERE id = @t",
                ("u", b.AdminId), ("t", s.Trigger));
            var key = await Isolated(c, "UPDATE app.pm_cycle SET cycle_key = 'rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.Cycle));
            var completedNoTime = await Isolated(c, "UPDATE app.pm_cycle SET outcome = 'completed', row_version = row_version + 1 WHERE id = @id", ("id", s.Cycle));
            var cycle = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertCycle, CycleArgs(b.OrgId, cycle, s.Instance, s.Schedule, Key()));
            var rescheduled = await Sql.ExecAsync(c, "UPDATE app.pm_cycle SET reschedule_count = 1, row_version = row_version + 1 WHERE id = @id", ("id", cycle));
            var completed = await Sql.ExecAsync(c, """
                UPDATE app.pm_cycle SET outcome = 'completed', completed_at = now(), completed_local_date = DATE '2026-12-04', finding_level = 'nothing', row_version = row_version + 1 WHERE id = @id
                """, ("id", cycle));
            var afterFinal = await Isolated(c, "UPDATE app.pm_cycle SET late_days = 3, row_version = row_version + 1 WHERE id = @id", ("id", cycle));
            var reopen = await Isolated(c, "UPDATE app.pm_cycle SET outcome = 'open', completed_at = NULL, completed_local_date = NULL, row_version = row_version + 1 WHERE id = @id", ("id", cycle));
            return (classWithAsset, duplicateTarget, duplicateInstance, removedActive, key, completedNoTime, rescheduled, completed, afterFinal, reopen);
        });
        Assert.Equal("ck_pm_target_reference", r.classWithAsset.ConstraintName);
        Assert.Equal("ux_pm_target_live", r.duplicateTarget.ConstraintName);
        Assert.Equal("uq_pm_instance_asset", r.duplicateInstance.ConstraintName);
        Assert.Equal("ck_pm_trigger_removed", r.removedActive.ConstraintName);
        Assert.Equal("WW003", r.key.SqlState);
        Assert.Equal("ck_pm_cycle_completed", r.completedNoTime.ConstraintName);
        Assert.Equal(1, r.rescheduled);
        Assert.Equal(1, r.completed);
        Assert.Equal("WW001", r.afterFinal.SqlState);
        Assert.Equal("WW001", r.reopen.SqlState);
    }

    // ---------------------------------------------------------------- numbering, record types, EF mapping

    [Fact] // M047 item 1: numbering_sequence_applies_to_check accepts 'pm_schedule' and keeps every earlier value; control: an unknown value is refused by the same constraint
    public async Task GivenNumberingAppliesToCheck_WhenEvaluated_ThenPmScheduleAccepted_AndUnknownRefused()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var def = await Sql.ScalarAsync<string>(super, """
            SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.numbering_sequence'::regclass AND conname = 'numbering_sequence_applies_to_check'
            """);
        foreach (var value in new[] { "asset_short_code", "import_batch", "work_order", "work_request", "pm_schedule" })
        {
            Assert.Contains($"'{value}'", def, StringComparison.Ordinal);
        }

        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, $"CREATE TEMP TABLE m047_numbering_probe (applies_to text, CONSTRAINT m047_numbering_probe_check {def}) ON COMMIT DROP");
        Assert.Equal(1, await Sql.ExecAsync(super, "INSERT INTO m047_numbering_probe VALUES ('pm_schedule')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Sql.RaisesAsync(super, "INSERT INTO m047_numbering_probe VALUES ('pm_route')")).SqlState);
        await tx.RollbackAsync();
    }

    [Fact] // D25 / spec 13: the seven record types are registered, never purged; proposals and cycles regulated; children follow pm_schedule
    public async Task GivenSystemSeed_WhenReading_ThenRecordTypesRegistered()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "pm_change_proposal|app.pm_change_proposal|created|true|false|pm_schedule|pm_schedule_id",
            "pm_cycle|app.pm_cycle|created|true|false|-|-",
            "pm_instance|app.pm_instance|created|false|false|pm_schedule|pm_schedule_id",
            "pm_schedule|app.pm_schedule|retired|false|false|-|-",
            "pm_schedule_version|app.pm_schedule_version|created|false|false|pm_schedule|pm_schedule_id",
            "pm_target|app.pm_target|created|false|false|pm_schedule|pm_schedule_id",
            "pm_trigger|app.pm_trigger|created|false|false|pm_schedule|pm_schedule_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code = ANY(@c) ORDER BY t.code COLLATE "C"
            """, ("c", AllTables)));
    }

    [Fact] // M047: the entities round-trip through the hand-written EF mapping (smallint[], uuid[], text[], jsonb, numeric, date, work_order.pm_cycle_id); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM047Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid schedule = Guid.CreateVersion7(), proposal = Guid.CreateVersion7(), cycle = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new PmSchedule
            {
                OrgId = b.OrgId, Id = schedule, Number = Number(), Name = Name(), WorkOrderTypeId = b.TypeId, PriorityId = b.PriorityId, LeadTimeDays = 21,
                EarlyCompletionRule = "reset_from_completion", SeasonMonths = [11, 12, 1, 2], EstimatedHours = 2.5m, CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            db.Add(new PmChangeProposal
            {
                OrgId = b.OrgId, Id = proposal, PmScheduleId = schedule, BaseVersion = 1, ProposedBy = b.AdminId, Reason = "EF probe",
                CurrentSnapshot = """{"lead_time_days":21}""", ProposedSnapshot = """{"lead_time_days":7}""", ChangedAttributes = ["lead_time_days"], CreatedBy = System, UpdatedBy = System,
            });
            db.Add(new PmCycle
            {
                OrgId = b.OrgId, Id = cycle, InstanceId = s.Instance, PmScheduleId = s.Schedule, CycleKey = Key(), TriggerKind = "manual", FiredBy = [s.Trigger],
                DueLocalDate = new DateOnly(2027, 1, 15), Regulated = false, SiteTzId = "America/Chicago", Source = "manual", CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });

        var read = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == schedule);
            var pr = await db.Set<PmChangeProposal>().AsNoTracking().SingleAsync(x => x.Id == proposal);
            var cy = await db.Set<PmCycle>().AsNoTracking().SingleAsync(x => x.Id == cycle);
            var tr = await db.Set<PmTrigger>().AsNoTracking().SingleAsync(x => x.Id == s.Trigger);
            var ins = await db.Set<PmInstance>().AsNoTracking().SingleAsync(x => x.Id == s.Instance);
            var wo = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == s.Order);
            return (p, pr, cy, tr, ins, wo, proposedRecently: pr.ProposedAt > DateTimeOffset.UtcNow.AddMinutes(-10));
        });
        Assert.Equal(new short[] { 11, 12, 1, 2 }, read.p.SeasonMonths);
        Assert.Equal(("draft", 21, 2.5m, "block", "create_new", "latest_only", 1), (read.p.State, read.p.LeadTimeDays, read.p.EstimatedHours!.Value, read.p.HardMaxAction, read.p.OpenOrderPolicy, read.p.MissedCyclePolicy, read.p.Version));
        Assert.Equal(new[] { "lead_time_days" }, read.pr.ChangedAttributes);
        Assert.Contains("7", read.pr.ProposedSnapshot, StringComparison.Ordinal);
        Assert.True(read.proposedRecently, "proposed_at takes the database default");
        Assert.Equal(new[] { s.Trigger }, read.cy.FiredBy);
        Assert.Equal(("open", true, false), (read.cy.Outcome, read.cy.PlannedFlag, read.cy.BreakInFlag));
        Assert.Contains("months", read.tr.Params, StringComparison.Ordinal);
        Assert.Equal(("waiting", new DateOnly(2026, 12, 5), "America/Chicago"), (read.ins.State, read.ins.NextDueLocalDate!.Value, read.ins.SiteTzId));
        Assert.Equal((s.Schedule, s.Cycle), (read.wo.PmScheduleId!.Value, read.wo.PmCycleId!.Value));

        Assert.Equal(0, await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<PmSchedule>().CountAsync(x => x.Id == schedule || x.Id == s.Schedule) + await db.Set<PmChangeProposal>().CountAsync(x => x.Id == proposal)
                + await db.Set<PmCycle>().CountAsync(x => x.Id == cycle) + await db.Set<PmInstance>().CountAsync(x => x.Id == s.Instance)
                + await db.Set<PmTarget>().CountAsync(x => x.Id == s.Target) + await db.Set<PmTrigger>().CountAsync(x => x.Id == s.Trigger)
                + await db.Set<PmScheduleVersion>().CountAsync(x => x.Id == s.Version);
        }));
    }
}
