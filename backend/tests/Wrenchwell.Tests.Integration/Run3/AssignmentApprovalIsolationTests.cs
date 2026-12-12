using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R3b, migration M036 (Database Engineer; R3b contract forks F47, F48, F49 and the R3a carry-in "RS tenant
/// isolation"; Functional Spec Work Orders v1 sections 5, 6.2 and 6.3). At the database floor: the two new tables
/// (app.work_order_assignment, app.work_order_approval): as ww_app with organization A's context, B's rows cannot be read,
/// inserted or updated, each refusal paired with a negative control from B's own context; foreign keys stay inside the
/// organization; RLS, grants and triggers as designed; DELETE refused for ww_app (42501) and by tg_reject_delete for every
/// role (WW002). The pick race (AS2): ux_work_order_assignment_pick refuses a second active picked row of an order (23505),
/// and a released or inactive-flagged pick no longer counts. A released or superseded assignment never changes (WW001).
/// An approval round is immutable once decided and moves only along AP2, AP3, AP5, AP6 (WW001); one open round per order.
/// work_order_type_setting.required_qualification_type_ids (F48). platform.resolve_request_resend (R3a carry-in): a row
/// only when the reference code AND the verified contact email belong to the same non-spam request; nothing for a wrong
/// email, another tenant's pair, a spam request or an unverified contact; SECURITY DEFINER, EXECUTE for ww_app only. The
/// rule set workorders.approval is seeded with no value (none until set). Synthetic data only; every write that is not
/// seed data is rolled back. Every UPDATE bumps row_version by one.
/// </summary>
public sealed class AssignmentApprovalIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["work_order_approval", "work_order_assignment"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'ASG-' || substr(md5(random()::text), 1, 10), 'Assignment probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertTeam = """
        INSERT INTO app.team (org_id, id, name, site_id, created_by, updated_by)
        VALUES (@o, @t, 'Assignment crew ' || substr(md5(random()::text), 1, 8), @site, @a, @a)
        """;

    private const string InsertPerson = """
        INSERT INTO app.work_order_assignment (org_id, id, work_order_id, assignee_user_id, origin, assigned_by, created_by, updated_by)
        VALUES (@o, @id, @w, @u, @origin, @by, @a, @a)
        """;

    private const string InsertTeamAssignment = """
        INSERT INTO app.work_order_assignment (org_id, id, work_order_id, assignee_team_id, assigned_by, created_by, updated_by)
        VALUES (@o, @id, @w, @t, @by, @a, @a)
        """;

    private const string InsertApproval = """
        INSERT INTO app.work_order_approval (org_id, id, work_order_id, round, state, type_required, threshold_snapshot, estimate_snapshot, created_by, updated_by)
        VALUES (@o, @id, @w, @round, 'pending', true, NULL, 1200.00, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>One committed work order of the organization with a team, a person assignment, a team assignment and a pending approval.</summary>
    private sealed record Seeded(Guid OrderId, Guid TeamId, Guid PersonAssignmentId, Guid TeamAssignmentId, Guid ApprovalId);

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
            o = new Org(a, await fx.StructureAsync(a));
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m036-iso-a"), await OrgAsync("m036-iso-b"));

    private static (string, object?)[] OrderArgs(Org o, Guid id) => [("o", o.OrgId), ("w", id), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    private static (string, object?)[] PersonArgs(Org o, Guid order, Guid user, string origin = "assign") =>
        [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", order), ("u", user), ("origin", origin), ("by", o.AdminId), ("a", System)];

    private static (string, object?)[] ApprovalArgs(Org o, Guid order, int round = 1) =>
        [("o", o.OrgId), ("id", Guid.CreateVersion7()), ("w", order), ("round", round), ("a", System)];

    private Task<Guid> NewOrderAsync(Org o)
    {
        var id = Guid.CreateVersion7();
        return fx.AsAppAsync(o.OrgId, async c => { await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, id)); return id; }, commit: true);
    }

    /// <summary>The organization's committed order with one row in each new table (once per organization).</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid w = Guid.CreateVersion7(), t = Guid.CreateVersion7(), pa = Guid.CreateVersion7(), ta = Guid.CreateVersion7(), ap = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async c =>
            {
                await Sql.ExecAsync(c, InsertOrder, OrderArgs(o, w));
                await Sql.ExecAsync(c, InsertTeam, ("o", o.OrgId), ("t", t), ("site", o.SiteId), ("a", System));
                await Sql.ExecAsync(c, InsertPerson, ("o", o.OrgId), ("id", pa), ("w", w), ("u", o.TechId), ("origin", "assign"), ("by", o.AdminId), ("a", System));
                await Sql.ExecAsync(c, InsertTeamAssignment, ("o", o.OrgId), ("id", ta), ("w", w), ("t", t), ("by", o.AdminId), ("a", System));
                return await Sql.ExecAsync(c, InsertApproval, ("o", o.OrgId), ("id", ap), ("w", w), ("round", 1), ("a", System));
            }, commit: true);
            s = new Seeded(w, t, pa, ta, ap);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "work_order_assignment", "UPDATE app.work_order_assignment SET device_id = 'probe', row_version = row_version + 1 WHERE org_id = @t" },
        { "work_order_approval", "UPDATE app.work_order_approval SET device_id = 'probe', row_version = row_version + 1 WHERE org_id = @t" },
    };

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = ANY(@ids)";
        Guid[] ids = [s.PersonAssignmentId, s.TeamAssignmentId, s.ApprovalId];

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probes find B's rows from B's own context
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))) > 0, $"B must find its {table} rows by id");
    }

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var order = await NewOrderAsync(b);
        var (sql, args) = table == "work_order_assignment" ? (InsertPerson, PersonArgs(b, order, b.TechId)) : (InsertApproval, ApprovalArgs(b, order));

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Theory] // PLT-10 AC1: A's UPDATE aimed at B's rows changes nothing; control: the same UPDATE from B's context reaches them (rolled back)
    [MemberData(nameof(Updates))]
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBUpdatesThem(string table, string statement)
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId)), commit: true));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, statement, ("t", b.OrgId))) > 0, $"negative control: B's context must reach its {table} rows");
    }

    [Fact] // M036: references stay inside the organization: A's assignment to B's order, person or team and A's approval of B's order or by B's person are refused (23503); control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);
        var aOrder = await NewOrderAsync(a);

        async Task<string?> Refused(string sql, (string, object?)[] args) => (await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args))).ConstraintName;

        Assert.Equal("fk_work_order_assignment_work_order_id", await Refused(InsertPerson, PersonArgs(a, sb.OrderId, a.TechId)));
        Assert.Equal("fk_work_order_assignment_assignee_user_id", await Refused(InsertPerson, PersonArgs(a, aOrder, b.TechId)));
        Assert.Equal("fk_work_order_assignment_assigned_by", await Refused(InsertPerson,
            [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", aOrder), ("u", a.TechId), ("origin", "assign"), ("by", b.AdminId), ("a", System)]));
        Assert.Equal("fk_work_order_assignment_assignee_team_id", await Refused(InsertTeamAssignment,
            [("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", aOrder), ("t", sb.TeamId), ("by", a.AdminId), ("a", System)]));
        Assert.Equal("fk_work_order_approval_work_order_id", await Refused(InsertApproval, ApprovalArgs(a, sb.OrderId)));
        Assert.Equal("fk_work_order_approval_decided_by", (await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, """
            UPDATE app.work_order_approval SET state = 'approved', decided_by = @u, decided_at = now(), row_version = row_version + 1 WHERE id = @id
            """, ("u", b.AdminId), ("id", sa.ApprovalId)))).ConstraintName);

        // control: A's own ids insert and decide (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertPerson, PersonArgs(a, aOrder, a.TechId));
            await Sql.ExecAsync(c, InsertTeamAssignment, ("o", a.OrgId), ("id", Guid.CreateVersion7()), ("w", aOrder), ("t", sa.TeamId), ("by", a.AdminId), ("a", System));
            await Sql.ExecAsync(c, InsertApproval, ApprovalArgs(a, aOrder));
            return await Sql.ExecAsync(c, """
                UPDATE app.work_order_approval SET state = 'approved', decided_by = @u, decided_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("id", sa.ApprovalId));
        }));
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M036: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT/UPDATE, never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM036_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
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
        Assert.Equal(
        [
            "work_order_approval|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate,tg_work_order_approval_decided",
            "work_order_assignment|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|tg_bump_row_version,tg_immutable_keys,tg_reject_delete,tg_reject_truncate,tg_work_order_assignment_history,tg_work_order_child_sealed",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)"), pks);
    }

    [Theory] // M036: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- assignment rules (F47, spec 6.2)

    [Fact] // AS2: a second active picked row of the same order is refused by ux_work_order_assignment_pick (23505), also for another person; control: assigned persons may be several, and after the first pick is released or flagged inactive a new pick is accepted
    public async Task GivenPickedOrder_WhenSecondPickInserted_ThenRefusedByPickIndex_AndReleasedOrInactivePickNoLongerCounts()
    {
        var (_, b) = await OrgsAsync();
        var order = await NewOrderAsync(b);

        var race = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.TechId, "pick"));
            return await Sql.RaisesAsync(c, InsertPerson, PersonArgs(b, order, b.AdminId, "pick"));
        });
        Assert.Equal(PostgresErrorCodes.UniqueViolation, race.SqlState);
        Assert.Equal(WorkOrderAssignmentValues.PickIndex, race.ConstraintName);

        // the same person twice is refused as well (one active row per order and person)
        var twice = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.TechId, "assign"));
            return await Sql.RaisesAsync(c, InsertPerson, PersonArgs(b, order, b.TechId, "assign"));
        });
        Assert.Equal("ux_work_order_assignment_active_user", twice.ConstraintName);

        // control: several assigned persons; a released pick and an inactive-flagged pick no longer count
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.TechId, "assign"));
            await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.AdminId, "assign"));
            return 1;
        }));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            var first = PersonArgs(b, order, b.TechId, "pick");
            await Sql.ExecAsync(c, InsertPerson, first);
            await Sql.ExecAsync(c, """
                UPDATE app.work_order_assignment SET state = 'released', released_at = now(), released_by = @u, row_version = row_version + 1 WHERE id = @id
                """, ("u", b.TechId), ("id", first[1].Item2));
            return await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.AdminId, "pick"));
        }));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            var first = PersonArgs(b, order, b.TechId, "pick");
            await Sql.ExecAsync(c, InsertPerson, first);
            await Sql.ExecAsync(c, "UPDATE app.work_order_assignment SET assignee_inactive_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", first[1].Item2));
            return await Sql.ExecAsync(c, InsertPerson, PersonArgs(b, order, b.AdminId, "pick"));
        }));
    }

    [Fact] // spec 6.2: exactly one of person and team; pick is a person; a released or superseded row never changes again (WW001); released needs its time and actor; control: an active row is released and superseded
    public async Task GivenAssignmentRules_WhenViolated_ThenRefused_AndAllowedChangesPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var order = await NewOrderAsync(b);

        var both = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.work_order_assignment (org_id, id, work_order_id, assignee_user_id, assignee_team_id, assigned_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @u, @t, @by, @a, @a)
            """, ("o", b.OrgId), ("w", order), ("u", b.TechId), ("t", s.TeamId), ("by", b.AdminId), ("a", System)));
        Assert.Equal("ck_work_order_assignment_assignee", both.ConstraintName);
        var teamPick = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.work_order_assignment (org_id, id, work_order_id, assignee_team_id, origin, assigned_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @t, 'pick', @by, @a, @a)
            """, ("o", b.OrgId), ("w", order), ("t", s.TeamId), ("by", b.AdminId), ("a", System)));
        Assert.Equal("ck_work_order_assignment_person_origin", teamPick.ConstraintName);
        var noActor = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.work_order_assignment SET state = 'released', released_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.PersonAssignmentId)));
        Assert.Equal("ck_work_order_assignment_released", noActor.ConstraintName);

        var frozen = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.work_order_assignment SET state = 'released', released_at = now(), released_by = @u, row_version = row_version + 1 WHERE id = @id",
                ("u", b.AdminId), ("id", s.PersonAssignmentId));
            return await Sql.RaisesAsync(c, "UPDATE app.work_order_assignment SET state = 'active', released_at = NULL, released_by = NULL, row_version = row_version + 1 WHERE id = @id",
                ("id", s.PersonAssignmentId));
        });
        Assert.Equal("WW001", frozen.SqlState);
        var warnings = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.work_order_assignment SET warning_codes = ARRAY['qualification.missing'], row_version = row_version + 1 WHERE id = @id", ("id", s.PersonAssignmentId)));
        Assert.Equal("WW003", warnings.SqlState); // the warnings shown at assign are immutable

        // control: an active row is superseded (reassign keeps the old row)
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_order_assignment SET state = 'superseded', superseded_at = now(), superseded_by = @u, row_version = row_version + 1 WHERE id = @id",
            ("u", b.AdminId), ("id", s.TeamAssignmentId))));
    }

    // ---------------------------------------------------------------- approval rules (F49, spec 6.3)

    [Fact] // spec 6.3: a decided approval never changes (WW001); a state outside AP2-AP6 is refused (WW001); a decline needs a reason; one open round per order (23505); snapshots immutable (WW003); control: pending -> approved, a declined round with a reason, round 2 after the decision
    public async Task GivenApprovalRounds_WhenDecidedOrViolated_ThenImmutableAndGuarded()
    {
        var (_, b) = await OrgsAsync();
        var order = await NewOrderAsync(b);
        var round1 = ApprovalArgs(b, order);
        var id1 = (Guid)round1[1].Item2!;

        const string InsertRound2 = """
            INSERT INTO app.work_order_approval (org_id, id, work_order_id, round, state, previous_approval_id, threshold_snapshot, estimate_snapshot, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, 2, 'pending', @p, 1000.00, 2500.00, @a, @a)
            """;
        const string Decide = "UPDATE app.work_order_approval SET state = @st, decided_by = @u, decided_at = now(), row_version = row_version + 1 WHERE id = @id";

        var result = await fx.AsAppAsync(b.OrgId, async c =>
        {
            async Task<PostgresException> Isolated(string sql, params (string, object?)[] args)
            {
                await Sql.ExecAsync(c, "SAVEPOINT probe");
                var ex = await Sql.RaisesAsync(c, sql, args);
                await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
                return ex;
            }

            await Sql.ExecAsync(c, InsertApproval, round1);
            var second = await Isolated(InsertRound2, ("o", b.OrgId), ("w", order), ("p", id1), ("a", System));
            var jump = await Isolated(Decide, ("st", "exempt_approved"), ("u", b.AdminId), ("id", id1));
            var snapshot = await Isolated("UPDATE app.work_order_approval SET estimate_snapshot = 1.00, row_version = row_version + 1 WHERE id = @id", ("id", id1));
            var noReason = await Isolated(Decide, ("st", "declined"), ("u", b.AdminId), ("id", id1));

            // control: AP2 approve, then the decided row is frozen; AP7 opens round 2 naming round 1, declined with a reason
            var approved = await Sql.ExecAsync(c, Decide, ("st", "approved"), ("u", b.AdminId), ("id", id1));
            var frozen = await Isolated("UPDATE app.work_order_approval SET reason = 'changed later', row_version = row_version + 1 WHERE id = @id", ("id", id1));
            var round2 = await Sql.ExecAsync(c, InsertRound2, ("o", b.OrgId), ("w", order), ("p", id1), ("a", System));
            var declined = await Sql.ExecAsync(c, """
                UPDATE app.work_order_approval SET state = 'declined', decided_by = @u, decided_at = now(), reason = 'Over budget', row_version = row_version + 1
                WHERE work_order_id = @w AND round = 2
                """, ("u", b.AdminId), ("w", order));
            return (second, jump, snapshot, noReason, approved, frozen, round2, declined);
        });

        Assert.Equal("ux_work_order_approval_open", result.second.ConstraintName);
        Assert.Equal("WW001", result.jump.SqlState);
        Assert.Equal("WW003", result.snapshot.SqlState);
        Assert.Equal("ck_work_order_approval_decline_reason", result.noReason.ConstraintName);
        Assert.Equal(1, result.approved);
        Assert.Equal("WW001", result.frozen.SqlState);
        Assert.Equal(1, result.round2);
        Assert.Equal(1, result.declined);
    }

    [Fact] // AP4-AP6: an exempt round carries its window; exempt_pending -> exempt_lapsed -> exempt_approved; the approved exemption is frozen (WW001); a non-exempt round with a window is refused
    public async Task GivenExemptRound_WhenLapsedThenApproved_ThenAllowedAndFrozen()
    {
        var (_, b) = await OrgsAsync();
        var order = await NewOrderAsync(b);
        var id = Guid.CreateVersion7();
        var result = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            var noWindow = await Sql.RaisesAsync(c, """
                INSERT INTO app.work_order_approval (org_id, id, work_order_id, state, created_by, updated_by) VALUES (@o, uuidv7(), @w, 'exempt_pending', @a, @a)
                """, ("o", b.OrgId), ("w", order), ("a", System));
            await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_approval (org_id, id, work_order_id, state, due_by, created_by, updated_by) VALUES (@o, @id, @w, 'exempt_pending', now() + interval '24 hours', @a, @a)
                """, ("o", b.OrgId), ("id", id), ("w", order), ("a", System));
            await Sql.ExecAsync(c, "UPDATE app.work_order_approval SET state = 'exempt_lapsed', lapsed_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", id));
            await Sql.ExecAsync(c, "UPDATE app.work_order_approval SET state = 'exempt_approved', decided_by = @u, decided_at = now(), row_version = row_version + 1 WHERE id = @id",
                ("u", b.AdminId), ("id", id));
            var frozen = await Sql.RaisesAsync(c, "UPDATE app.work_order_approval SET state = 'superseded', superseded_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", id));
            return (noWindow, frozen);
        });
        Assert.Equal("ck_work_order_approval_exempt", result.noWindow.ConstraintName);
        Assert.Equal("WW001", result.frozen.SqlState);
    }

    // ---------------------------------------------------------------- type setting qualifications (F48)

    [Fact] // F48: required_qualification_type_ids defaults to empty, refuses a null element; control: a list of type ids is stored
    public async Task GivenTypeSetting_WhenQualificationIdsWritten_ThenDefaultEmptyAndNullElementRefused()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<int>(c,
            "SELECT count(*)::int FROM app.work_order_type_setting WHERE cardinality(required_qualification_type_ids) <> 0")));
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.work_order_type_setting SET required_qualification_type_ids = ARRAY[NULL]::uuid[], row_version = row_version + 1 WHERE org_id = @o", ("o", b.OrgId)));
        Assert.Equal("ck_work_order_type_setting_qualifications", ex.ConstraintName);
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.work_order_type_setting SET required_qualification_type_ids = ARRAY[uuidv7()], row_version = row_version + 1 WHERE org_id = @o", ("o", b.OrgId))) > 0);
    }

    // ---------------------------------------------------------------- platform.resolve_request_resend (R3a carry-in)

    private static byte[] NewHash() => SHA256.HashData(RandomNumberGenerator.GetBytes(24));

    /// <summary>A committed anonymous request of the organization with its contact (code returned).</summary>
    private async Task<(Guid Request, string Code)> NewAnonymousAsync(Org o, string email, string status = "new", bool verified = true)
    {
        Guid r = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        await fx.AsAppAsync(o.OrgId, async cn =>
        {
            var link = await Sql.ScalarAsync<Guid>(cn, """
                INSERT INTO app.intake_link (org_id, id, site_id, label, token_hash, status, scope_location_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @site, 'Resend poster', @h, 'enabled', @loc, @a, @a) RETURNING id
                """, ("o", o.OrgId), ("site", o.SiteId), ("h", NewHash()), ("loc", o.S.Room1), ("a", System));
            await Sql.ExecAsync(cn, """
                INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                              requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
                VALUES (@o, @r, @code, @st, 'link', @site, @loc, 'Dripping tap', 'Dripping tap', 'contact', @c, @l, now(), @a, @a)
                """, ("o", o.OrgId), ("r", r), ("code", code), ("st", status), ("site", o.SiteId), ("loc", o.S.Room1), ("c", c), ("l", link), ("a", System));
            return await Sql.ExecAsync(cn, """
                INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, email_verified_at, created_by, updated_by)
                VALUES (@o, @c, @r, 'Sam Caller', @e, CASE WHEN @v THEN now() END, @a, @a)
                """, ("o", o.OrgId), ("c", c), ("r", r), ("e", email), ("v", verified), ("a", System));
        }, commit: true);
        return (r, code);
    }

    [Fact] // R3a carry-in: the resend resolver answers (org_id, request_id) only when the code AND the verified contact email belong to the same non-spam request (hyphen, case and outer spaces ignored); wrong email, another request's email, the other tenant's pair, spam, unverified, null -> no row; same answer under no context or another org's context
    public async Task GivenResendLookups_WhenResolved_ThenOnlyMatchingCodeAndEmailAnswer()
    {
        var (a, b) = await OrgsAsync();
        var (req, code) = await NewAnonymousAsync(b, "sam.caller@example.test");
        var (_, otherCode) = await NewAnonymousAsync(b, "other.caller@example.test");
        var (_, spamCode) = await NewAnonymousAsync(b, "spam.caller@example.test", "spam");
        var (_, unverifiedCode) = await NewAnonymousAsync(b, "new.caller@example.test", "awaiting_confirmation", verified: false);
        var (aReq, aCode) = await NewAnonymousAsync(a, "alpha.caller@example.test");

        Task<List<string>> Resolve(Guid? ctx, string? c, string? e) =>
            fx.AsAppAsync(ctx, cn => Sql.RowsAsync(cn, "SELECT org_id::text || '|' || request_id::text FROM platform.resolve_request_resend(@c, @e)", ("c", (object?)c), ("e", (object?)e)));
        var display = code[..4] + "-" + code[4..];
        foreach (Guid? ctx in new Guid?[] { null, a.OrgId })
        {
            Assert.Equal([$"{b.OrgId}|{req}"], await Resolve(ctx, code, "sam.caller@example.test"));
            Assert.Equal([$"{b.OrgId}|{req}"], await Resolve(ctx, " " + display.ToLowerInvariant(), "  Sam.Caller@Example.TEST "));
            Assert.Empty(await Resolve(ctx, code, "someone.else@example.test"));         // wrong email
            Assert.Empty(await Resolve(ctx, code, "other.caller@example.test"));         // another request's email
            Assert.Empty(await Resolve(ctx, otherCode, "sam.caller@example.test"));      // another request's code
            Assert.Empty(await Resolve(ctx, spamCode, "spam.caller@example.test"));      // spam
            Assert.Empty(await Resolve(ctx, unverifiedCode, "new.caller@example.test")); // contact not verified
            Assert.Empty(await Resolve(ctx, code, "alpha.caller@example.test"));         // the other tenant's email with B's code
            Assert.Empty(await Resolve(ctx, aCode, "sam.caller@example.test"));          // the other tenant's code with B's email
        }

        Assert.Equal([$"{a.OrgId}|{aReq}"], await Resolve(null, aCode, "alpha.caller@example.test")); // control: A's own pair resolves to A
        Assert.Empty(await Resolve(null, null, "sam.caller@example.test"));
        Assert.Empty(await Resolve(null, code, null));

        // the contact cannot be read directly by ww_app outside B's context; control: B's context finds it
        const string ByEmail = "SELECT count(*) FROM app.request_contact WHERE contact_email = 'sam.caller@example.test'";
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, ByEmail)));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, ByEmail)));
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, ByEmail)) >= 1);
    }

    [Fact] // R3a carry-in: the resend resolver is SECURITY DEFINER owned by ww_owner, search_path pinned, EXECUTE for ww_app only, discloses only org_id and request_id; ww_operator's call is refused (42501)
    public async Task GivenResendResolver_WhenReadingDefinitionAndPrivileges_ThenOnlyWwAppMayCallIt()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        const string Fn = "platform.resolve_request_resend(text,text)";
        // Run 7 CO-R7-15 I-2 (disclosed amendment): definer search_path ends with pg_temp (M077)
        Assert.Equal("True|ww_owner|search_path=pg_catalog, app, pg_temp|True|False|False", (await Sql.RowsAsync(owner, """
            SELECT p.prosecdef, pg_get_userbyid(p.proowner), array_to_string(p.proconfig, ';'),
                   has_function_privilege('ww_app', p.oid, 'EXECUTE'), has_function_privilege('ww_operator', p.oid, 'EXECUTE'),
                   p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) x WHERE x.grantee = 0)
            FROM pg_proc p WHERE p.oid = @f::regprocedure
            """, ("f", Fn))).Single());
        Assert.Equal("org_id:uuid,request_id:uuid", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.name || ':' || format_type(a.type, NULL), ',' ORDER BY a.ord)
            FROM pg_proc p, unnest(p.proargnames, p.proallargtypes::oid[], p.proargmodes) WITH ORDINALITY AS a(name, type, mode, ord)
            WHERE p.oid = @f::regprocedure AND a.mode = 't'
            """, ("f", Fn)));

        await using var op = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Sql.RaisesAsync(op, "SELECT * FROM platform.resolve_request_resend('ABCD1234', 'x@example.test')")).SqlState);
    }

    // ---------------------------------------------------------------- seeds and EF mapping

    [Fact] // F49 / spec 5 "none until set": rule set workorders.approval is seeded approved with NO value for threshold_default_usd and after_fact_approval_hours; the lookup answers null for both
    public async Task GivenApprovalRuleSet_WhenLookedUp_ThenSeededWithoutValues_AndLookupAnswersNone()
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("approved|0", (await Sql.RowsAsync(owner, """
            SELECT s.status || '|' || (SELECT count(*) FROM rules.rule_value v WHERE v.rule_set_id = s.id)
            FROM rules.rule_set s WHERE s.org_id IS NULL AND s.name = 'workorders.approval'
            """)).Single());
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var rules = sp.GetRequiredService<RuleLookup>();
            Assert.Null(await rules.TryGetAsync(RuleSets.WorkOrderApproval, RuleSets.WorkOrderApprovalThresholdUsd));
            Assert.Null(await rules.TryGetAsync(RuleSets.WorkOrderApproval, RuleSets.WorkOrderAfterFactApprovalHours));
            return true;
        });
    }

    [Fact] // M036: both entities round-trip through the hand-written EF mapping (arrays included); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingAssignmentsAndApprovals_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var order = await NewOrderAsync(b);
        Guid assignmentId = Guid.CreateVersion7(), approvalId = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<WorkOrderAssignment>().Add(new WorkOrderAssignment
            {
                OrgId = b.OrgId, Id = assignmentId, WorkOrderId = order, AssigneeUserId = b.TechId, Origin = WorkOrderAssignmentValues.OriginAssign,
                AssignedBy = b.AdminId, AssignedAt = DateTimeOffset.UtcNow, WarningCodes = ["qualification.missing"], WarningOverrideReason = "Supervised by the lead",
                CreatedBy = System, UpdatedBy = System,
            });
            db.Set<WorkOrderApproval>().Add(new WorkOrderApproval
            {
                OrgId = b.OrgId, Id = approvalId, WorkOrderId = order, TypeRequired = true, EstimateSnapshot = 1200m, RequestedAt = DateTimeOffset.UtcNow,
                CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            return true;
        });
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var asg = await db.Set<WorkOrderAssignment>().SingleAsync(x => x.Id == assignmentId);
            Assert.Equal(["qualification.missing"], asg.WarningCodes);
            Assert.Equal(WorkOrderAssignmentValues.Active, asg.State);
            var apr = await db.Set<WorkOrderApproval>().SingleAsync(x => x.Id == approvalId);
            Assert.Equal(WorkOrderApprovalValues.Pending, apr.State);
            Assert.Equal(1200m, apr.EstimateSnapshot);
            Assert.NotNull(await db.Set<WorkOrderTypeSetting>().Select(t => t.RequiredQualificationTypeIds).FirstAsync());
            return true;
        });
        await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            Assert.False(await db.Set<WorkOrderAssignment>().AnyAsync(x => x.Id == assignmentId));
            Assert.False(await db.Set<WorkOrderApproval>().AnyAsync(x => x.Id == approvalId));
            return true;
        });
    }
}
