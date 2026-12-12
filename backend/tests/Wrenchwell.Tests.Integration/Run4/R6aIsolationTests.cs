using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R6a, migration M053 (Functional Spec Planning v1 sections 2.1, 2.3, 4.1-4.3, 6.1, 6.2, 13 E13; fork K100). At the database floor,
/// for the new tables (schedule_change, schedule_freeze, schedule_freeze_item, person_availability and the per-site freeze rule table), following
/// the R5IsolationTests precedent (a NEW list, R5's untouched): as ww_app with organization A's context, B's rows cannot be read, inserted or
/// updated, each refusal paired with a negative control from the owning organization's context; foreign keys stay inside the organization
/// (23503 naming the key fk_&lt;table&gt;_&lt;column&gt;, the M051 naming; control: A's own ids write); DELETE refused for ww_app (42501) and by trigger
/// for every role (WW002); the catalog (RLS, grants: schedule_change and schedule_freeze_item are SELECT/INSERT only, keys); and the floor rules
/// (append-only decision log, one freeze per site and week, Elapsed final, no overlapping working hours).
/// Table, column and key names per M053_Planning.sql and the Developer's ruling K109 (app.site_freeze_rule, one row per site;
/// schedule_change actor_kind human|system|rule|import; schedule_freeze_item only into a Frozen week; the overlap trigger answers 23P01). Synthetic data only; every write that is not seed data is rolled back.
/// </summary>
public sealed class R6aIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["person_availability", "schedule_change", "schedule_freeze", "schedule_freeze_item", "site_freeze_rule"];

    private const string InsertChange = """
        INSERT INTO app.schedule_change (org_id, id, work_order_id, site_id, outcome, from_start, to_start, from_end, to_end, site_tz_id, move_kind, later_than_original,
                                         guards, guard_result, break_in, actor_user_id, actor_kind, override, created_by, updated_by)
        VALUES (@o, @id, @w, @s, 'moved', NULL, TIMESTAMPTZ '2030-01-08 14:00:00+00', NULL, TIMESTAMPTZ '2030-01-08 16:00:00+00', 'America/Chicago', 'dialog', false,
                '{}'::text[], 'none', false, @u, 'human', false, @a, @a)
        """;

    private const string InsertFreeze = """
        INSERT INTO app.schedule_freeze (org_id, id, site_id, week_start, freeze_at, state, frozen_at, frozen_by_kind, site_tz_id, rule_snapshot, created_by, updated_by)
        VALUES (@o, @id, @s, @wk, (@wk - 4)::timestamp AT TIME ZONE 'America/Chicago' + interval '15 hours', @st,
                CASE WHEN @st = 'frozen' THEN now() END, CASE WHEN @st = 'frozen' THEN 'system' END, 'America/Chicago',
                '{"weekday":"thursday","local_time":"15:00"}'::jsonb, @a, @a)
        """;

    private const string InsertItem = """
        INSERT INTO app.schedule_freeze_item (org_id, id, freeze_id, work_order_id, in_snapshot, created_by, updated_by)
        VALUES (@o, @id, @f, @w, true, @a, @a)
        """;

    private const string InsertAvailability = """
        INSERT INTO app.person_availability (org_id, id, user_id, kind, site_id, effective_from, effective_to, weekly_pattern, leave_type, starts_local, ends_local,
                                             reason_text, state, created_by, updated_by)
        VALUES (@o, @id, @u, @k, @s, @d, @d2, @p::jsonb, @lt, @sl, @el, @r, 'active', @a, @a)
        """;

    private const string InsertRule = """
        INSERT INTO app.site_freeze_rule (org_id, id, site_id, enabled, freeze_weekday, freeze_local_time, lead_weeks, week_start_day, effective_from, created_by, updated_by)
        VALUES (@o, @id, @s, true, 'thursday', TIME '15:00', 1, 'monday', @d, @a, @a)
        """;

    private const string Pattern = """{"monday":[{"start":"08:00","end":"16:00"}]}""";

    private sealed record Org(R2Pm.Ctx C, Guid Wo, Guid Wo2)
    {
        public Guid OrgId => C.Org;
        public Guid SiteId => C.Site;
        public Guid Site2 => C.Site2;
        public Guid AdminId => C.X.O.Org.AdminId;
        public Guid Admin2Id => C.X.O.Admin2Id;
    }

    /// <summary>One organization's committed rows: change Ch, freeze F (frozen, holds item I) and F2 (open, for the state probe), leave L, working hours H, rule R.</summary>
    private sealed record Seeded(Guid Change, Guid Freeze, Guid Freeze2, Guid Item, Guid Leave, Guid Hours, Guid Rule);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<Guid, Seeded> Seeds = [];

    private async Task<Org> OrgAsync(string key)
    {
        if (Orgs.TryGetValue(key, out var hit)) return hit;
        var c = await R6a.CtxAsync(fx, key);
        var o = new Org(c, await R6a.OrderAsync(c, 1m), await R6a.OrderAsync(c, 1m));
        await Gate.WaitAsync();
        try
        {
            Orgs.TryAdd(key, o);
            return Orgs[key];
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m053-iso-a"), await OrgAsync("m053-iso-b"));

    private static DateOnly RandomMonday() => new DateOnly(2031, 1, 6).AddDays(7 * Random.Shared.Next(0, 2000));

    private static DateOnly RandomDay() => new DateOnly(2031, 1, 1).AddDays(Random.Shared.Next(0, 10000));

    private static (string, object?)[] ChangeArgs(Org o, Guid id, Guid? wo = null, Guid? site = null, Guid? user = null) =>
        [("o", o.OrgId), ("id", id), ("w", wo ?? o.Wo), ("s", site ?? o.SiteId), ("u", user ?? o.AdminId), ("a", System)];

    private static (string, object?)[] FreezeArgs(Org o, Guid id, Guid? site = null, DateOnly? week = null, string state = "open") =>
        [("o", o.OrgId), ("id", id), ("s", site ?? o.SiteId), ("wk", week ?? RandomMonday()), ("st", state), ("a", System)];

    private static (string, object?)[] ItemArgs(Guid org, Guid id, Guid freeze, Guid wo) => [("o", org), ("id", id), ("f", freeze), ("w", wo), ("a", System)];

    private static (string, object?)[] LeaveArgs(Org o, Guid id, Guid? user = null, Guid? site = null)
    {
        var d = RandomDay();
        return [("o", o.OrgId), ("id", id), ("u", user ?? o.AdminId), ("k", "leave"), ("s", site ?? o.SiteId), ("d", null), ("d2", null), ("p", null), ("lt", "vacation"),
            ("sl", d.ToDateTime(TimeOnly.MinValue)), ("el", d.AddDays(1).ToDateTime(TimeOnly.MinValue)), ("r", "Probe leave (synthetic)"), ("a", System)];
    }

    private static (string, object?)[] HoursArgs(Org o, Guid id, DateOnly from, DateOnly? to, Guid? user = null) =>
        [("o", o.OrgId), ("id", id), ("u", user ?? o.Admin2Id), ("k", "working_hours"), ("s", o.SiteId), ("d", from), ("d2", to), ("p", Pattern), ("lt", null),
            ("sl", null), ("el", null), ("r", null), ("a", System)];

    private static (string, object?)[] RuleArgs(Org o, Guid id, Guid? site = null) => [("o", o.OrgId), ("id", id), ("s", site ?? o.SiteId), ("d", RandomDay()), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.OrgId, out var s)) return s;
            Guid N() => Guid.CreateVersion7();
            Guid ch = N(), f = N(), f2 = N(), it = N(), lv = N(), hr = N(), ru = N();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertChange, ChangeArgs(o, ch));
                await Sql.ExecAsync(conn, InsertFreeze, FreezeArgs(o, f, state: "frozen"));
                await Sql.ExecAsync(conn, InsertFreeze, FreezeArgs(o, f2));
                await Sql.ExecAsync(conn, InsertItem, ItemArgs(o.OrgId, it, f, o.Wo));
                await Sql.ExecAsync(conn, InsertAvailability, LeaveArgs(o, lv));
                await Sql.ExecAsync(conn, InsertAvailability, HoursArgs(o, hr, new DateOnly(2031, 1, 1), new DateOnly(2031, 12, 31)));
                return await Sql.ExecAsync(conn, InsertRule, RuleArgs(o, ru));
            }, commit: true);
            s = new Seeded(ch, f, f2, it, lv, hr, ru);
            Seeds[o.OrgId] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Guid ProbeId(Seeded s, string table) => table switch
    {
        "schedule_change" => s.Change,
        "schedule_freeze" => s.Freeze,
        "schedule_freeze_item" => s.Item,
        "person_availability" => s.Leave,
        "site_freeze_rule" => s.Rule,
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
            "schedule_change" => (InsertChange, ChangeArgs(b, Guid.CreateVersion7())),
            "schedule_freeze" => (InsertFreeze, FreezeArgs(b, Guid.CreateVersion7())),
            "schedule_freeze_item" => (InsertItem, ItemArgs(b.OrgId, Guid.CreateVersion7(), s.Freeze, b.Wo2)),
            "person_availability" => (InsertAvailability, LeaveArgs(b, Guid.CreateVersion7())),
            "site_freeze_rule" => (InsertRule, RuleArgs(b, Guid.CreateVersion7(), b.Site2)),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's freeze, availability and rule rows reach nothing (committed); control: from B's context each reaches its row (rolled back). schedule_change and schedule_freeze_item have no UPDATE grant at all (catalog test)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var updates = new (string Sql, (string, object?)[] Args)[]
        {
            ("UPDATE app.schedule_freeze SET row_version = row_version + 1 WHERE org_id = @t AND id = @id", [("t", b.OrgId), ("id", s.Freeze2)]),
            ("UPDATE app.person_availability SET reason_text = 'Probe edit (synthetic)', row_version = row_version + 1 WHERE org_id = @t AND id = @id", [("t", b.OrgId), ("id", s.Leave)]),
            ("UPDATE app.site_freeze_rule SET row_version = row_version + 1 WHERE org_id = @t AND id = @id", [("t", b.OrgId), ("id", s.Rule)]),
        };

        foreach (var (sql, args) in updates) Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, sql, args), commit: true));
        foreach (var (sql, args) in updates) Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args)) > 0, $"negative control: B reaches its rows ({sql})");
    }

    [Fact] // M053: references stay inside the organization (23503 naming the key): a decision row's order, site, actor and assignee; a freeze's freezer; a freeze's site; an item's freeze and order; an availability entry's person and site; a freeze rule's site; control: A's own ids write
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsWrite()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var orderOfB = await Isolated(c, InsertChange, ChangeArgs(a, NewId(), wo: b.Wo));
            var siteOfB = await Isolated(c, InsertChange, ChangeArgs(a, NewId(), site: b.SiteId));
            var actorOfB = await Isolated(c, InsertChange, ChangeArgs(a, NewId(), user: b.AdminId));
            var assigneeOfB = await Isolated(c, InsertChange.Replace("actor_user_id, actor_kind", "to_assignee_user_id, actor_user_id, actor_kind", StringComparison.Ordinal)
                .Replace("@u, 'human'", "@b, @u, 'human'", StringComparison.Ordinal), [.. ChangeArgs(a, NewId()), ("b", b.AdminId)]);
            var frozenByOfB = await Isolated(c, InsertFreeze.Replace("frozen_by_kind, site_tz_id", "frozen_by_kind, frozen_by_user_id, site_tz_id", StringComparison.Ordinal).Replace("THEN 'system' END, 'America/Chicago'", "THEN 'human' END, @b, 'America/Chicago'", StringComparison.Ordinal), [.. FreezeArgs(a, NewId(), state: "frozen"), ("b", b.AdminId)]);
            var freezeSiteOfB = await Isolated(c, InsertFreeze, FreezeArgs(a, NewId(), site: b.SiteId));
            var itemFreezeOfB = await Isolated(c, InsertItem, ItemArgs(a.OrgId, NewId(), sb.Freeze, a.Wo2));
            var itemOrderOfB = await Isolated(c, InsertItem, ItemArgs(a.OrgId, NewId(), sa.Freeze, b.Wo2));
            var personOfB = await Isolated(c, InsertAvailability, LeaveArgs(a, NewId(), user: b.AdminId));
            var availSiteOfB = await Isolated(c, InsertAvailability, LeaveArgs(a, NewId(), site: b.SiteId));
            var ruleSiteOfB = await Isolated(c, InsertRule, RuleArgs(a, NewId(), b.Site2));

            var own = 0;
            own += await Sql.ExecAsync(c, InsertChange, ChangeArgs(a, NewId()));
            own += await Sql.ExecAsync(c, InsertFreeze, FreezeArgs(a, NewId()));
            own += await Sql.ExecAsync(c, InsertItem, ItemArgs(a.OrgId, NewId(), sa.Freeze, a.Wo2));
            own += await Sql.ExecAsync(c, InsertAvailability, LeaveArgs(a, NewId()));
            own += await Sql.ExecAsync(c, InsertRule, RuleArgs(a, NewId(), a.Site2));
            return (orderOfB, siteOfB, actorOfB, assigneeOfB, frozenByOfB, freezeSiteOfB, itemFreezeOfB, itemOrderOfB, personOfB, availSiteOfB, ruleSiteOfB, own);
        });

        Assert.Equal("fk_schedule_change_work_order_id", r.orderOfB.ConstraintName);
        Assert.Equal("fk_schedule_change_site_id", r.siteOfB.ConstraintName);
        Assert.Equal("fk_schedule_change_actor_user_id", r.actorOfB.ConstraintName);
        Assert.Equal("fk_schedule_change_to_assignee_user_id", r.assigneeOfB.ConstraintName);
        Assert.Equal("fk_schedule_freeze_frozen_by_user_id", r.frozenByOfB.ConstraintName);
        Assert.Equal("fk_schedule_freeze_site_id", r.freezeSiteOfB.ConstraintName);
        Assert.Equal("fk_schedule_freeze_item_freeze_id", r.itemFreezeOfB.ConstraintName);
        Assert.Equal("fk_schedule_freeze_item_work_order_id", r.itemOrderOfB.ConstraintName);
        Assert.Equal("fk_person_availability_user_id", r.personOfB.ConstraintName);
        Assert.Equal("fk_person_availability_site_id", r.availSiteOfB.ConstraintName);
        Assert.Equal("fk_site_freeze_rule_site_id", r.ruleSiteOfB.ConstraintName);
        Assert.Equal(5, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M053: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app only; ww_app SELECT, INSERT (UPDATE except the append-only schedule_change and the write-once schedule_freeze_item), never DELETE or TRUNCATE; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM053_WhenReadingTheCatalog_ThenRlsGrantsAndKeysAreAsDesigned()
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
            "person_availability|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "schedule_change|true|true|ww_tenant_isolation:ww_app|true|true|false|false|false",
            "schedule_freeze|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
            "schedule_freeze_item|true|true|ww_tenant_isolation:ww_app|true|true|false|false|false",
            "site_freeze_rule|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false",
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

    [Theory] // M053 / spec 2.3: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    [Fact] // spec 4.1 / 4.2 / 4.3 / 6.1 / K100: the decision log and the snapshot items cannot be updated by ww_app (42501); a second freeze for the same site and week 23505; Open -> Frozen -> Elapsed passes and Elapsed -> Open is refused (final state); an overlapping active working-hours entry for the same person and site is refused (exclusion 23P01 or a WW trigger); control: a non-overlapping one writes
    public async Task GivenNewTables_WhenRulesProbed_ThenAppendOnlyOnePerWeekElapsedFinalAndNoOverlap()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var changeUpdate = await Isolated(c, "UPDATE app.schedule_change SET reason_text = 'rewritten' WHERE id = @id", ("id", s.Change));
            var itemUpdate = await Isolated(c, "UPDATE app.schedule_freeze_item SET in_snapshot = false WHERE id = @id", ("id", s.Item));
            var itemIntoOpen = await Isolated(c, InsertItem, ItemArgs(b.OrgId, Guid.CreateVersion7(), s.Freeze2, b.Wo2));
            var week = await Sql.ScalarAsync<string>(c, "SELECT week_start::text FROM app.schedule_freeze WHERE id = @id", ("id", s.Freeze));
            var duplicate = await Isolated(c, InsertFreeze, FreezeArgs(b, Guid.CreateVersion7(), week: DateOnly.Parse(week, global::System.Globalization.CultureInfo.InvariantCulture)));
            var frozen = await Sql.ExecAsync(c, "UPDATE app.schedule_freeze SET state = 'frozen', frozen_at = now(), frozen_by_kind = 'system', row_version = row_version + 1 WHERE id = @id", ("id", s.Freeze2));
            var elapsed = await Sql.ExecAsync(c, "UPDATE app.schedule_freeze SET state = 'elapsed', row_version = row_version + 1 WHERE id = @id", ("id", s.Freeze2));
            var reopen = await Isolated(c, "UPDATE app.schedule_freeze SET state = 'open', row_version = row_version + 1 WHERE id = @id", ("id", s.Freeze2));
            var overlap = await Isolated(c, InsertAvailability, HoursArgs(b, Guid.CreateVersion7(), new DateOnly(2031, 6, 1), new DateOnly(2032, 6, 1)));
            var apart = await Sql.ExecAsync(c, InsertAvailability, HoursArgs(b, Guid.CreateVersion7(), new DateOnly(2033, 1, 1), null));
            return (changeUpdate, itemUpdate, itemIntoOpen, duplicate, frozen, elapsed, reopen, overlap, apart);
        });

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.changeUpdate.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, r.itemUpdate.SqlState);
        Assert.Equal("WW001", r.itemIntoOpen.SqlState); // members only into a Frozen week
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.duplicate.SqlState);
        Assert.Equal(1, r.frozen);
        Assert.Equal(1, r.elapsed);
        Assert.Equal("WW001", r.reopen.SqlState); // Elapsed is final
        Assert.True(r.overlap.SqlState == PostgresErrorCodes.ExclusionViolation, $"overlapping working hours: expected 23P01, got {r.overlap.SqlState} {r.overlap.MessageText}");
        Assert.Equal(1, r.apart);
    }
}
