using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R5, migration M051 (Database Engineer; Functional Spec Inspections v1 sections 4.1, 4.2, 5.1, 6.2, 6.3, 13; forks K79, K81,
/// K82, K86). At the database floor, for the three new tables (inspection_instance, inspection_addendum, inspection_preuse_check), following
/// the R4IsolationTests precedent (a NEW list, R4's untouched): as ww_app with organization A's context, B's rows cannot be read, inserted or
/// updated, each refusal paired with a negative control from the owning organization's context; foreign keys stay inside the organization
/// (23503 naming the key as M051 names it; control: A's own ids write), including the new pm_target stop location; DELETE refused for ww_app
/// (42501) and by trigger for every role (WW002); the catalog (RLS, grants: the addendum is SELECT/INSERT only, keys); and the floor rules
/// (sealed content freeze with expired_at set once, append-only addendum, frozen pre-use submission, one instance and one submission per
/// cycle, final states, the entered/PM-link CHECK). Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class R5IsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["inspection_addendum", "inspection_instance", "inspection_preuse_check"];

    private const string InsertSchedule = """
        INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
        VALUES (@o, @id, @num, @name, 'active', @type, @prio, 14, 'reset_from_completion', @a, @a)
        """;

    private const string InsertPmInstance = """
        INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, next_due_local_date, effective_due_local_date, site_id, site_tz_id, activated_local_date, created_by, updated_by)
        VALUES (@o, @id, @p, @asset, DATE '2026-12-05', DATE '2026-12-05', @site, 'America/Chicago', DATE '2026-11-05', @a, @a)
        """;

    private const string InsertCycle = """
        INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, regulated, site_tz_id, created_by, updated_by)
        VALUES (@o, @id, @i, @p, @key, 'calendar', DATE '2026-12-05', false, 'America/Chicago', @a, @a)
        """;

    private const string InsertInstance = """
        INSERT INTO app.inspection_instance (org_id, id, number, tier, source, state, pm_schedule_id, pm_instance_id, pm_cycle_id, asset_id, site_id,
                                             due_local_date, site_tz_id, created_by, updated_by)
        VALUES (@o, @id, @num, 'periodic', 'generated', 'due', @p, @pi, @cy, @asset, @site, DATE '2026-12-05', 'America/Chicago', @a, @a)
        """;

    private const string InsertAddendum = """
        INSERT INTO app.inspection_addendum (org_id, id, instance_id, kind, effective_local_date, reason, actor_id, created_by, updated_by)
        VALUES (@o, @id, @i, 'note', DATE '2026-12-05', 'Probe note (synthetic)', @u, @a, @a)
        """;

    private const string InsertPreuse = """
        INSERT INTO app.inspection_preuse_check (org_id, id, pm_schedule_id, pm_cycle_id, asset_id, site_id, site_tz_id, submitted_by, results, all_pass, created_by, updated_by)
        VALUES (@o, @id, @p, @cy, @asset, @site, 'America/Chicago', @u, '[{"label":"Horn works","result":"pass"}]'::jsonb, true, @a, @a)
        """;

    private const string InsertStop = """
        INSERT INTO app.pm_target (org_id, id, pm_schedule_id, target_type, stop_location_id, site_id, sequence, created_by, updated_by)
        VALUES (@o, @id, @p, 'stop', @loc, @site, 1, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, Guid TypeId, Guid PriorityId, Guid Asset, Guid Room)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
    }

    /// <summary>One organization's committed data: schedule P, PM instance PI, cycles C1 (instance I), C2 (submission S), C3 (instance I2, sealed by a probe), C4/C5 spare; addendum A on I.</summary>
    private sealed record Seeded(Guid Schedule, Guid PmInstance, Guid C1, Guid C2, Guid C3, Guid C4, Guid C5, Guid Instance, Guid Instance2, Guid Addendum, Guid Submission);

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
            var asset = await fx.AssetAsync(a.Org.OrgId, s.PumpClass, s.Room1, "INS5-A1-" + key);
            o = new Org(a, type, prio, asset, s.Room1);
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m051-iso-a"), await OrgAsync("m051-iso-b"));

    private static string Rnd() => Random.Shared.Next(100_000_000, 999_999_999).ToString(global::System.Globalization.CultureInfo.InvariantCulture);

    private static (string, object?)[] InstanceArgs(Org o, Guid id, Guid schedule, Guid pmInstance, Guid cycle, Guid? asset = null, Guid? site = null) =>
        [("o", o.OrgId), ("id", id), ("num", "INS-" + Rnd()), ("p", schedule), ("pi", pmInstance), ("cy", cycle), ("asset", asset ?? o.Asset), ("site", site ?? o.SiteId), ("a", System)];

    private static (string, object?)[] AddendumArgs(Guid org, Guid id, Guid instance, Guid actor) => [("o", org), ("id", id), ("i", instance), ("u", actor), ("a", System)];

    private static (string, object?)[] PreuseArgs(Org o, Guid id, Guid schedule, Guid cycle, Guid? asset = null, Guid? user = null) =>
        [("o", o.OrgId), ("id", id), ("p", schedule), ("cy", cycle), ("asset", asset ?? o.Asset), ("site", o.SiteId), ("u", user ?? o.AdminId), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid N() => Guid.CreateVersion7();
            Guid p = N(), pi = N(), c1 = N(), c2 = N(), c3 = N(), c4 = N(), c5 = N(), i = N(), i2 = N(), ad = N(), sub = N();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertSchedule, ("o", o.OrgId), ("id", p), ("num", "PM-" + Rnd()), ("name", "Probe inspection PM " + Guid.NewGuid().ToString("N")[..12]),
                    ("type", o.TypeId), ("prio", o.PriorityId), ("a", System));
                await Sql.ExecAsync(conn, InsertPmInstance, ("o", o.OrgId), ("id", pi), ("p", p), ("asset", o.Asset), ("site", o.SiteId), ("a", System));
                foreach (var c in new[] { c1, c2, c3, c4, c5 })
                    await Sql.ExecAsync(conn, InsertCycle, ("o", o.OrgId), ("id", c), ("i", pi), ("p", p), ("key", "probe-" + Guid.NewGuid().ToString("N")[..10]), ("a", System));
                await Sql.ExecAsync(conn, InsertInstance, InstanceArgs(o, i, p, pi, c1));
                await Sql.ExecAsync(conn, InsertInstance, InstanceArgs(o, i2, p, pi, c3));
                await Sql.ExecAsync(conn, InsertAddendum, AddendumArgs(o.OrgId, ad, i, o.AdminId));
                return await Sql.ExecAsync(conn, InsertPreuse, PreuseArgs(o, sub, p, c2));
            }, commit: true);
            s = new Seeded(p, pi, c1, c2, c3, c4, c5, i, i2, ad, sub);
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
        "inspection_instance" => s.Instance,
        "inspection_addendum" => s.Addendum,
        "inspection_preuse_check" => s.Submission,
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

    [Theory] // tenant isolation: a row for the other organization inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under the owner's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOtherOrg_ThenRaises42501_AndOwnerContextPasses(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var (sql, args) = table switch
        {
            "inspection_instance" => (InsertInstance, InstanceArgs(b, Guid.CreateVersion7(), s.Schedule, s.PmInstance, s.C4)),
            "inspection_addendum" => (InsertAddendum, AddendumArgs(b.OrgId, Guid.CreateVersion7(), s.Instance, b.AdminId)),
            "inspection_preuse_check" => (InsertPreuse, PreuseArgs(b, Guid.CreateVersion7(), s.Schedule, s.C5)),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's instance and submission rows reach nothing (committed); control: from B's context each reaches its row (rolled back). The addendum has no UPDATE grant at all (catalog test)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var updates = new (string Sql, (string, object?)[] Args)[]
        {
            ("UPDATE app.inspection_instance SET reminder_days = '{7}', row_version = row_version + 1 WHERE org_id = @t AND state = 'due'", [("t", b.OrgId)]),
            ("UPDATE app.inspection_preuse_check SET row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
        };

        foreach (var (sql, args) in updates) Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, sql, args), commit: true));
        foreach (var (sql, args) in updates) Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args)) > 0, $"negative control: B reaches its rows ({sql})");
    }

    [Fact] // M051: references stay inside the organization (23503 naming the M051 key): an instance's asset, site and cycle; an addendum's instance and actor; a submission's asset, cycle and submitter; a route stop's location; control: A's own ids write
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsWrite()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var assetOfB = await Isolated(c, InsertInstance, InstanceArgs(a, NewId(), sa.Schedule, sa.PmInstance, sa.C4, asset: b.Asset));
            var siteOfB = await Isolated(c, InsertInstance, InstanceArgs(a, NewId(), sa.Schedule, sa.PmInstance, sa.C4, site: b.SiteId));
            var cycleOfB = await Isolated(c, InsertInstance, InstanceArgs(a, NewId(), sa.Schedule, sa.PmInstance, sb.C4));
            var instanceOfB = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sb.Instance, a.AdminId));
            var actorOfB = await Isolated(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sa.Instance, b.AdminId));
            var preAssetOfB = await Isolated(c, InsertPreuse, PreuseArgs(a, NewId(), sa.Schedule, sa.C5, asset: b.Asset));
            var preCycleOfB = await Isolated(c, InsertPreuse, PreuseArgs(a, NewId(), sa.Schedule, sb.C5));
            var submitterOfB = await Isolated(c, InsertPreuse, PreuseArgs(a, NewId(), sa.Schedule, sa.C5, user: b.AdminId));
            var stopOfB = await Isolated(c, InsertStop, ("o", a.OrgId), ("id", NewId()), ("p", sa.Schedule), ("loc", b.Room), ("site", a.SiteId), ("a", System));

            var own = 0;
            own += await Sql.ExecAsync(c, InsertInstance, InstanceArgs(a, NewId(), sa.Schedule, sa.PmInstance, sa.C4));
            own += await Sql.ExecAsync(c, InsertAddendum, AddendumArgs(a.OrgId, NewId(), sa.Instance, a.AdminId));
            own += await Sql.ExecAsync(c, InsertPreuse, PreuseArgs(a, NewId(), sa.Schedule, sa.C5));
            own += await Sql.ExecAsync(c, InsertStop, ("o", a.OrgId), ("id", NewId()), ("p", sa.Schedule), ("loc", a.Room), ("site", a.SiteId), ("a", System));
            return (assetOfB, siteOfB, cycleOfB, instanceOfB, actorOfB, preAssetOfB, preCycleOfB, submitterOfB, stopOfB, own);
        });

        Assert.Equal("fk_inspection_instance_asset_id", r.assetOfB.ConstraintName);
        Assert.Equal("fk_inspection_instance_site_id", r.siteOfB.ConstraintName);
        Assert.Equal("fk_inspection_instance_pm_cycle_id", r.cycleOfB.ConstraintName);
        Assert.Equal("fk_inspection_addendum_instance_id", r.instanceOfB.ConstraintName);
        Assert.Equal("fk_inspection_addendum_actor_id", r.actorOfB.ConstraintName);
        Assert.Equal("fk_inspection_preuse_check_asset_id", r.preAssetOfB.ConstraintName);
        Assert.Equal("fk_inspection_preuse_check_pm_cycle_id", r.preCycleOfB.ConstraintName);
        Assert.Equal("fk_inspection_preuse_check_submitted_by", r.submitterOfB.ConstraintName);
        Assert.Equal("fk_pm_target_stop_location_id", r.stopOfB.ConstraintName);
        Assert.Equal(4, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M051: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app only; ww_app SELECT, INSERT (UPDATE except the append-only addendum), never DELETE or TRUNCATE; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM051_WhenReadingTheCatalog_ThenRlsGrantsAndKeysAreAsDesigned()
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
            "inspection_addendum|true|true|ww_tenant_isolation:ww_app|true|true|false|false|false",
            "inspection_instance|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "inspection_preuse_check|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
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

    [Theory] // M051: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- floor rules of the new tables

    [Fact] // spec 5.1 / K79 / K81: sealing in one statement passes; then a content change WW001, setting expired_at passes once and changing it again WW001, back to due WW001; an addendum update 42501 for ww_app and WW001 for the superuser; a submission's content change WW001; a second instance or submission on the same cycle 23505; an entered instance with a PM link 23514
    public async Task GivenNewTables_WhenRulesProbed_ThenFreezeFinalStatesAndOnePerCycle()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var seal = await Sql.ExecAsync(c, """
                UPDATE app.inspection_instance SET row_version = row_version + 1, state = 'sealed', performed_local_date = DATE '2026-11-05', performed_at = now(), performed_by_kind = 'internal',
                       inspector_name = 'Probe inspector', result = 'pass', result_recorded_by = @u, result_recorded_at = now(), sealed_at = now(), sealed_by = @u
                WHERE id = @id
                """, ("u", b.AdminId), ("id", s.Instance2));
            var content = await Isolated(c, "UPDATE app.inspection_instance SET certificate_number = 'TAMPERED', row_version = row_version + 1 WHERE id = @id", ("id", s.Instance2));
            var expire = await Sql.ExecAsync(c, "UPDATE app.inspection_instance SET expired_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Instance2));
            var reExpire = await Isolated(c, "UPDATE app.inspection_instance SET expired_at = now() + interval '1 day', row_version = row_version + 1 WHERE id = @id", ("id", s.Instance2));
            var back = await Isolated(c, "UPDATE app.inspection_instance SET state = 'due', sealed_at = NULL, sealed_by = NULL, row_version = row_version + 1 WHERE id = @id", ("id", s.Instance2));
            var addendumUpdate = await Isolated(c, "UPDATE app.inspection_addendum SET reason = 'rewritten' WHERE id = @id", ("id", s.Addendum));
            var submission = await Isolated(c, "UPDATE app.inspection_preuse_check SET all_pass = false WHERE id = @id", ("id", s.Submission));
            var secondInstance = await Isolated(c, InsertInstance, InstanceArgs(b, Guid.CreateVersion7(), s.Schedule, s.PmInstance, s.C1));
            var secondSubmission = await Isolated(c, InsertPreuse, PreuseArgs(b, Guid.CreateVersion7(), s.Schedule, s.C2));
            // G4-A4 (disclosed edit): M057 inserts an entered certificate Passed (a sealed insert is WW001 now), so the probe row is Passed
            var enteredLinked = await Isolated(c, """
                INSERT INTO app.inspection_instance (org_id, id, number, tier, source, state, pm_schedule_id, pm_instance_id, pm_cycle_id, asset_id, site_id, site_tz_id,
                                                     performed_local_date, inspector_name, result, result_recorded_by, result_recorded_at, created_by, updated_by)
                VALUES (@o, @id, @num, 'periodic', 'entered', 'passed', @p, @pi, @cy, @asset, @site, 'America/Chicago',
                        DATE '2026-10-01', 'Probe', 'pass', @u, now(), @a, @a)
                """, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("num", "INS-" + Rnd()), ("p", s.Schedule), ("pi", s.PmInstance), ("cy", s.C4), ("asset", b.Asset),
                ("site", b.SiteId), ("u", b.AdminId), ("a", System));
            return (seal, content, expire, reExpire, back, addendumUpdate, submission, secondInstance, secondSubmission, enteredLinked);
        });

        Assert.Equal(1, r.seal);
        Assert.Equal("WW001", r.content.SqlState);
        Assert.Equal(1, r.expire);
        Assert.Equal("WW001", r.reExpire.SqlState);
        Assert.Equal("WW001", r.back.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.addendumUpdate.SqlState);
        Assert.Equal("WW001", r.submission.SqlState);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.secondInstance.SqlState);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.secondSubmission.SqlState);
        Assert.Equal("uq_inspection_preuse_check_cycle", r.secondSubmission.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.enteredLinked.SqlState);
        Assert.Equal("ck_inspection_instance_link", r.enteredLinked.ConstraintName);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(super, "UPDATE app.inspection_addendum SET reason = 'rewritten', row_version = row_version + 1 WHERE id = @id", ("id", s.Addendum));
        Assert.Equal("WW001", trig.SqlState);
    }
}
