using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R3, migration M048 (Database Engineer; Functional Spec Preventive Maintenance v1 sections 4.2, 6.3, 7.2 to 7.5,
/// 7.9, 7.13, 7.14, 11 and 13; Functional Spec Inspections v1 sections 5.2 and 7.5; Planning v1 4.5 and 7.12; Addendum D3,
/// D10, D11, D13, D19, D25, A7). At the database floor, for the three new tables (reminder_log, pm_kpi_definition,
/// pm_worker_heartbeat): as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each refusal
/// paired with a negative control from the owning organization's context; foreign keys stay inside the organization; DELETE
/// refused for ww_app (42501) and by trigger for every role (WW002). Plus: the reminder claim (ON CONFLICT no-op, 23505
/// without), the reminder state moves, the append-only KPI definition, one heartbeat per organization, the new pm_cycle
/// columns (writable while open, frozen once final), pm_schedule.exclusion_roll, rule set scheduling.pm version 2 as the one
/// RuleLookup returns, the notification and record types, and the EF mapping. Synthetic data only; every write that is not
/// seed data is rolled back.
/// </summary>
public sealed class R3IsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["pm_kpi_definition", "pm_worker_heartbeat", "reminder_log"];

    private const string InsertSchedule = """
        INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
        VALUES (@o, @id, @num, @name, @state, @type, @prio, 14, 'reset_from_completion', @a, @a)
        """;

    private const string InsertInstance = """
        INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, next_due_local_date, effective_due_local_date, site_id, site_tz_id, activated_local_date, created_by, updated_by)
        VALUES (@o, @id, @p, @asset, DATE '2026-12-05', DATE '2026-12-05', @site, 'America/Chicago', DATE '2026-11-05', @a, @a)
        """;

    private const string InsertCycle = """
        INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, regulated, site_tz_id, created_by, updated_by)
        VALUES (@o, @id, @i, @p, @key, 'calendar', DATE '2026-12-05', false, 'America/Chicago', @a, @a)
        """;

    private const string InsertNotification = """
        INSERT INTO app.notification (org_id, id, recipient_user_id, notification_type_id, subject, body, created_by, updated_by)
        SELECT @o, @id, @u, t.id, 'PM probe', 'PM probe body', @a, @a FROM platform.notification_type t WHERE t.code = 'pm_due_digest'
        """;

    private const string InsertReminder = """
        INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, created_by, updated_by)
        VALUES (@o, @id, 'pm_instance', @item, @th, DATE '2026-12-05', @u, @site, DATE '2026-11-21', 'digest', @a, @a)
        """;

    private const string InsertKpi = """
        INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                           count_consolidated, effective_from, formula_text, created_by, updated_by)
        VALUES (@o, @id, @v, 0, 3, @cancelled, 'excluded', 'excluded', 'completed_if_survivor_on_time', DATE '2026-01-01', 'completed by due + grace / due', @a, @a)
        """;

    private const string InsertHeartbeat = """
        INSERT INTO app.pm_worker_heartbeat (org_id, id, last_sweep_result, worker_instance, created_by, updated_by)
        VALUES (@o, @id, '{"generated":0}'::jsonb, 'probe-worker', @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, Guid TypeId, Guid PriorityId, Guid Asset)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid Admin2Id => O.Admin2Id;
    }

    /// <summary>One organization's committed data: active schedule P, instance I, open cycle C, notification N, claimed reminder R (on I), KPI definition K (version 1), heartbeat H.</summary>
    private sealed record Seeded(Guid Schedule, Guid Instance, Guid Cycle, Guid Notification, Guid Reminder, Guid Kpi, Guid Heartbeat);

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
            var asset = await fx.AssetAsync(a.Org.OrgId, s.PumpClass, s.Room1, "PM3-A1-" + key);
            o = new Org(a, type, prio, asset);
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m048-iso-a"), await OrgAsync("m048-iso-b"));

    private static string Number() => "PM-" + Random.Shared.Next(100_000_000, 999_999_999).ToString(global::System.Globalization.CultureInfo.InvariantCulture);

    private static string Name() => "Probe PM " + Guid.NewGuid().ToString("N")[..12];

    private static string Key() => "2026-" + Guid.NewGuid().ToString("N")[..10];

    private static (string, object?)[] ScheduleArgs(Org o, Guid id, string state = "draft") =>
        [("o", o.OrgId), ("id", id), ("num", Number()), ("name", Name()), ("state", state), ("type", o.TypeId), ("prio", o.PriorityId), ("a", System)];

    private static (string, object?)[] CycleArgs(Guid org, Guid id, Guid instance, Guid schedule, string key) =>
        [("o", org), ("id", id), ("i", instance), ("p", schedule), ("key", key), ("a", System)];

    private static (string, object?)[] ReminderArgs(Guid org, Guid id, Guid item, Guid user, Guid site, string threshold = "due-14") =>
        [("o", org), ("id", id), ("item", item), ("th", threshold), ("u", user), ("site", site), ("a", System)];

    private static (string, object?)[] KpiArgs(Guid org, Guid id, int version, string cancelled = "not_completed") =>
        [("o", org), ("id", id), ("v", version), ("cancelled", cancelled), ("a", System)];

    private static (string, object?)[] HeartbeatArgs(Guid org, Guid id) => [("o", org), ("id", id), ("a", System)];

    private static (string, object?)[] NotificationArgs(Guid org, Guid id, Guid user) => [("o", org), ("id", id), ("u", user), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid p = Guid.CreateVersion7(), i = Guid.CreateVersion7(), c = Guid.CreateVersion7(), n = Guid.CreateVersion7(), r = Guid.CreateVersion7(),
                k = Guid.CreateVersion7(), h = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertSchedule, ScheduleArgs(o, p, "active"));
                await Sql.ExecAsync(conn, InsertInstance, [("o", o.OrgId), ("id", i), ("p", p), ("asset", o.Asset), ("site", o.SiteId), ("a", System)]);
                await Sql.ExecAsync(conn, InsertCycle, CycleArgs(o.OrgId, c, i, p, "2026-12-05"));
                await Sql.ExecAsync(conn, InsertNotification, NotificationArgs(o.OrgId, n, o.AdminId));
                await Sql.ExecAsync(conn, InsertReminder, ReminderArgs(o.OrgId, r, i, o.AdminId, o.SiteId));
                await Sql.ExecAsync(conn, InsertKpi, KpiArgs(o.OrgId, k, 1));
                return await Sql.ExecAsync(conn, InsertHeartbeat, HeartbeatArgs(o.OrgId, h));
            }, commit: true);
            s = new Seeded(p, i, c, n, r, k, h);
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
        "reminder_log" => s.Reminder,
        "pm_kpi_definition" => s.Kpi,
        "pm_worker_heartbeat" => s.Heartbeat,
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
        // the heartbeat is one row per organization and B has its row: the probe targets organization C, which has none
        var target = table == "pm_worker_heartbeat" ? await OrgAsync("m048-iso-c") : b;
        var (sql, args) = table switch
        {
            "reminder_log" => (InsertReminder, ReminderArgs(b.OrgId, Guid.CreateVersion7(), Guid.CreateVersion7(), b.AdminId, b.SiteId)),
            "pm_kpi_definition" => (InsertKpi, KpiArgs(b.OrgId, Guid.CreateVersion7(), Random.Shared.Next(100, 1_000_000))),
            "pm_worker_heartbeat" => (InsertHeartbeat, HeartbeatArgs(target.OrgId, Guid.CreateVersion7())),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };
        Assert.NotEqual(Guid.Empty, s.Reminder);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(target.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's reminder and heartbeat reach nothing (committed); A cannot UPDATE a KPI definition at all (42501); control: from B's context the reminder and heartbeat updates reach their rows (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var updates = new (string Sql, (string, object?)[] Args)[]
        {
            ("UPDATE app.reminder_log SET state = 'sent', sent_at = now(), row_version = row_version + 1 WHERE org_id = @t AND state = 'claimed'", [("t", b.OrgId)]),
            ("UPDATE app.pm_worker_heartbeat SET last_sweep_at = now(), worker_instance = 'hijack', row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
        };

        foreach (var (sql, args) in updates) Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, sql, args), commit: true));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.pm_kpi_definition SET formula_text = 'hijack', row_version = row_version + 1 WHERE org_id = @t", ("t", b.OrgId)))).SqlState);
        foreach (var (sql, args) in updates) Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args)) > 0, $"negative control: B reaches its rows ({sql})");
        Assert.Equal("claimed", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.reminder_log WHERE id = @id", ("id", s.Reminder))));
        Assert.NotEqual("hijack", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT worker_instance FROM app.pm_worker_heartbeat WHERE id = @id", ("id", s.Heartbeat))));
    }

    [Fact] // M048: references stay inside the organization (23503 naming the key): a reminder's recipient, site and notification; a cycle's skip requester and decider; control: A's own ids write
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsWrite()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var recipientOfB = await Isolated(c, InsertReminder, ReminderArgs(a.OrgId, NewId(), NewId(), b.AdminId, a.SiteId));
            var siteOfB = await Isolated(c, InsertReminder, ReminderArgs(a.OrgId, NewId(), NewId(), a.AdminId, b.SiteId));
            var notificationOfB = await Isolated(c, "UPDATE app.reminder_log SET notification_id = @n, row_version = row_version + 1 WHERE id = @id",
                ("n", sb.Notification), ("id", sa.Reminder));
            var requesterOfB = await Isolated(c, """
                UPDATE app.pm_cycle SET skip_state = 'requested', skip_reason = 'Probe', skip_requested_by = @u, skip_requested_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", sa.Cycle));
            var deciderOfB = await Isolated(c, """
                UPDATE app.pm_cycle SET skip_state = 'rejected', skip_reason = 'Probe', skip_requested_by = @u, skip_requested_at = now(),
                       skip_decided_by = @d, skip_decided_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("d", b.Admin2Id), ("id", sa.Cycle));

            // control: A's own ids
            var own = 0;
            own += await Sql.ExecAsync(c, InsertReminder, ReminderArgs(a.OrgId, NewId(), NewId(), a.AdminId, a.SiteId));
            own += await Sql.ExecAsync(c, "UPDATE app.reminder_log SET notification_id = @n, row_version = row_version + 1 WHERE id = @id", ("n", sa.Notification), ("id", sa.Reminder));
            own += await Sql.ExecAsync(c, """
                UPDATE app.pm_cycle SET skip_state = 'rejected', skip_reason = 'Probe', skip_requested_by = @u, skip_requested_at = now(),
                       skip_decided_by = @d, skip_decided_at = now(), row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("d", a.Admin2Id), ("id", sa.Cycle));
            return (recipientOfB, siteOfB, notificationOfB, requesterOfB, deciderOfB, own);
        });

        Assert.Equal("fk_reminder_log_recipient_user_id", r.recipientOfB.ConstraintName);
        Assert.Equal("fk_reminder_log_site_id", r.siteOfB.ConstraintName);
        Assert.Equal("fk_reminder_log_notification_id", r.notificationOfB.ConstraintName);
        Assert.Equal("fk_pm_cycle_skip_requested_by", r.requesterOfB.ConstraintName);
        Assert.Equal("fk_pm_cycle_skip_decided_by", r.deciderOfB.ConstraintName);
        Assert.Equal(3, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M048: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (+UPDATE except the append-only KPI definition), never DELETE or TRUNCATE; the triggers; PK (org_id, id); the claim and the one-per-org heartbeat are constraints; nothing for PUBLIC or ww_operator; reminder_log stores no address or message text
    public async Task GivenM048_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
        Assert.Equal(
        [
            $"pm_kpi_definition|{Rls}|False|False|False|tg_a_pm_kpi_definition_frozen,{Common}",
            $"pm_worker_heartbeat|{Rls}|True|False|False|{Common}",
            $"reminder_log|{Rls}|True|False|False|tg_a_reminder_log_state,{Common}",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        // ON CONFLICT ON CONSTRAINT needs constraints, not indexes
        Assert.Equal(
        [
            "pm_kpi_definition|uq_pm_kpi_definition_version|UNIQUE (org_id, version)",
            "pm_worker_heartbeat|uq_pm_worker_heartbeat_org|UNIQUE (org_id)",
            "reminder_log|uq_reminder_log_dedupe|UNIQUE (org_id, item_type, item_id, threshold, due_local_date, recipient_user_id)",
        ], await Sql.RowsAsync(owner, """
            SELECT c.relname, k.conname, pg_get_constraintdef(k.oid) FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE k.contype = 'u' AND n.nspname = 'app' AND c.relname = ANY(@t) ORDER BY k.conname COLLATE "C"
            """, ("t", AllTables)));

        // CSE-17: no recipient address or message text column
        var columns = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'reminder_log' ORDER BY ordinal_position");
        Assert.DoesNotContain(columns, n => n.Contains("email", StringComparison.Ordinal) || n.Contains("address", StringComparison.Ordinal)
                                            || n is "subject" or "body" or "message" or "text");
        Assert.Contains("notification_id", columns);

        // a UUIDv4 id is refused (the v7 check), shown on the KPI definition
        var (a, _) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, InsertKpi.Replace("@id", "gen_random_uuid()", StringComparison.Ordinal),
            ("o", a.OrgId), ("v", 77), ("cancelled", "excluded"), ("a", System)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Theory] // M048: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- reminder_log: the claim and the state moves

    [Fact] // D13 / CR-7: a second claim of the same (item, threshold, due date, recipient) is a no-op with ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe and 23505 without it; control: another threshold and another recipient claim
    public async Task GivenReminderClaim_WhenClaimedTwice_ThenOnConflictIsNoOp_And23505Without()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var item = Guid.CreateVersion7();
            const string Claim = InsertReminder + " ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING";
            var first = await Sql.ExecAsync(c, Claim, ReminderArgs(b.OrgId, Guid.CreateVersion7(), item, b.AdminId, b.SiteId, "hardmax-30"));
            var again = await Sql.ExecAsync(c, Claim, ReminderArgs(b.OrgId, Guid.CreateVersion7(), item, b.AdminId, b.SiteId, "hardmax-30"));
            var plain = await Isolated(c, InsertReminder, ReminderArgs(b.OrgId, Guid.CreateVersion7(), item, b.AdminId, b.SiteId, "hardmax-30"));
            var otherThreshold = await Sql.ExecAsync(c, Claim, ReminderArgs(b.OrgId, Guid.CreateVersion7(), item, b.AdminId, b.SiteId, "hardmax-14"));
            var otherRecipient = await Sql.ExecAsync(c, Claim, ReminderArgs(b.OrgId, Guid.CreateVersion7(), item, b.Admin2Id, b.SiteId, "hardmax-30"));
            var rows = await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.reminder_log WHERE item_id = @i AND threshold = 'hardmax-30' AND recipient_user_id = @u",
                ("i", item), ("u", b.AdminId));
            return (first, again, plain, otherThreshold, otherRecipient, rows);
        });
        Assert.NotEqual(Guid.Empty, s.Reminder);
        Assert.Equal(1, r.first);
        Assert.Equal(0, r.again);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.plain.SqlState);
        Assert.Equal("uq_reminder_log_dedupe", r.plain.ConstraintName);
        Assert.Equal(1, r.otherThreshold);
        Assert.Equal(1, r.otherRecipient);
        Assert.Equal(1L, r.rows);
    }

    [Fact] // Inspections 5.2: claimed -> sent (needs sent_at) is final; claimed -> failed (needs failure_code); failed -> claimed counts the attempt; failed -> sent and suppressed -> claimed refused (WW001); the claim key is immutable (WW003); control: the row-version-only update of a sent row passes
    public async Task GivenReminder_WhenMoved_ThenOnlyPermittedTransitions()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            Task<PostgresException> Fails(string set, Guid id) => Isolated(c, $"UPDATE app.reminder_log SET {set}, row_version = row_version + 1 WHERE id = @id", ("id", id));
            Task<int> Passes(string set, Guid id) => Sql.ExecAsync(c, $"UPDATE app.reminder_log SET {set}, row_version = row_version + 1 WHERE id = @id", ("id", id));

            var x = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertReminder, ReminderArgs(b.OrgId, x, Guid.CreateVersion7(), b.AdminId, b.SiteId));
            var sentNoTime = await Fails("state = 'sent'", x);
            var threshold = await Fails("threshold = 'due-7'", x);
            var sent = await Passes($"state = 'sent', sent_at = now(), notification_id = '{s.Notification}'", x);
            var sentToFailed = await Fails("state = 'failed', failure_code = 'smtp_down'", x);
            var sentTouched = await Fails("attempt = attempt + 1", x);
            var sentBump = await Sql.ExecAsync(c, "UPDATE app.reminder_log SET row_version = row_version + 1 WHERE id = @id", ("id", x));

            var y = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertReminder, ReminderArgs(b.OrgId, y, Guid.CreateVersion7(), b.AdminId, b.SiteId));
            var failedNoCode = await Fails("state = 'failed'", y);
            var failed = await Passes("state = 'failed', failure_code = 'smtp_down'", y);
            var failedToSent = await Fails("state = 'sent', sent_at = now()", y);
            var retrySameAttempt = await Fails("state = 'claimed', claimed_at = now()", y);
            var retry = await Passes("state = 'claimed', claimed_at = now(), attempt = attempt + 1", y);
            var attemptDown = await Fails("attempt = 1", y);
            var suppressed = await Passes("state = 'suppressed'", y);
            var suppressedBack = await Fails("state = 'claimed', attempt = attempt + 1", y);
            var finalState = await Sql.ScalarAsync<string>(c, "SELECT state || ':' || attempt FROM app.reminder_log WHERE id = @id", ("id", y));
            return (sentNoTime, threshold, sent, sentToFailed, sentTouched, sentBump, failedNoCode, failed, failedToSent, retrySameAttempt, retry, attemptDown,
                suppressed, suppressedBack, finalState);
        });
        Assert.Equal("ck_reminder_log_sent", r.sentNoTime.ConstraintName);
        Assert.Equal("WW003", r.threshold.SqlState);
        Assert.Equal(1, r.sent);
        Assert.Equal("WW001", r.sentToFailed.SqlState);
        Assert.Equal("WW001", r.sentTouched.SqlState);
        Assert.Equal(1, r.sentBump);
        Assert.Equal("ck_reminder_log_failed", r.failedNoCode.ConstraintName);
        Assert.Equal(1, r.failed);
        Assert.Equal("WW001", r.failedToSent.SqlState);
        Assert.Equal("WW001", r.retrySameAttempt.SqlState);
        Assert.Equal(1, r.retry);
        Assert.Equal("WW001", r.attemptDown.SqlState);
        Assert.Equal(1, r.suppressed);
        Assert.Equal("WW001", r.suppressedBack.SqlState);
        Assert.Equal("suppressed:2", r.finalState);
    }

    // ---------------------------------------------------------------- pm_kpi_definition, pm_worker_heartbeat

    [Fact] // spec 4.2 / D19: pm_kpi_definition refuses UPDATE for ww_app (no grant, 42501) and by trigger for a role that has it (WW001); one row per version; counting values and grace days are checked; control: the next version inserts
    public async Task GivenKpiDefinition_WhenUpdated_ThenRefused_AndNewVersionInserts()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Update = "UPDATE app.pm_kpi_definition SET formula_text = 'Rewritten', row_version = row_version + 1 WHERE id = @id";
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Update, ("id", s.Kpi)))).SqlState);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal("WW001", (await Sql.RaisesAsync(super, Update, ("id", s.Kpi))).SqlState);
        }

        var r = await fx.AsAppAsync(b.OrgId, async c => (
            sameVersion: await Isolated(c, InsertKpi, KpiArgs(b.OrgId, Guid.CreateVersion7(), 1)),
            badCount: await Isolated(c, InsertKpi, KpiArgs(b.OrgId, Guid.CreateVersion7(), 900_001, "ignored")),
            negativeGrace: await Isolated(c, InsertKpi.Replace("VALUES (@o, @id, @v, 0, 3", "VALUES (@o, @id, @v, -1, 3", StringComparison.Ordinal),
                KpiArgs(b.OrgId, Guid.CreateVersion7(), 900_002)),
            next: await Sql.ExecAsync(c, InsertKpi, KpiArgs(b.OrgId, Guid.CreateVersion7(), 900_003, "excluded"))));
        Assert.Equal("uq_pm_kpi_definition_version", r.sameVersion.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badCount.SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.negativeGrace.SqlState);
        Assert.Equal(1, r.next);
    }

    [Fact] // spec 7.2 item 5: one heartbeat per organization (23505 on a second row); the sweep's upsert updates the one row; last_sweep_result must be a jsonb object
    public async Task GivenHeartbeat_WhenWrittenTwice_ThenOneRowPerOrganization()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var second = await Isolated(c, InsertHeartbeat, HeartbeatArgs(b.OrgId, Guid.CreateVersion7()));
            var upsert = await Sql.ExecAsync(c, InsertHeartbeat + """
                 ON CONFLICT ON CONSTRAINT uq_pm_worker_heartbeat_org DO UPDATE
                 SET last_sweep_at = now(), last_sweep_result = EXCLUDED.last_sweep_result, worker_instance = 'worker-2', updated_by = EXCLUDED.updated_by,
                     row_version = app.pm_worker_heartbeat.row_version + 1
                """, HeartbeatArgs(b.OrgId, Guid.CreateVersion7()));
            var notObject = await Isolated(c, "UPDATE app.pm_worker_heartbeat SET last_sweep_result = '[1]'::jsonb, row_version = row_version + 1 WHERE id = @id", ("id", s.Heartbeat));
            var rows = await Sql.RowsAsync(c, "SELECT id::text, worker_instance FROM app.pm_worker_heartbeat");
            return (second, upsert, notObject, rows);
        });
        Assert.Equal("uq_pm_worker_heartbeat_org", r.second.ConstraintName);
        Assert.Equal(1, r.upsert);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.notObject.SqlState);
        Assert.Equal([$"{s.Heartbeat}|worker-2"], r.rows);
    }

    // ---------------------------------------------------------------- pm_cycle and pm_schedule columns

    [Fact] // PMS-12 AC4/AC5, PLN-08 AC2, PMS-16: the new pm_cycle columns change while the outcome is open (the skip decision also in the statement that sets skipped) and are frozen once final (WW001); the decider is never the requester; a pending request carries no decision; a moved cycle names its original due
    public async Task GivenCycle_WhenSkipExclusionAndFindingWritten_ThenWritableWhileOpen_AndFrozenOnceFinal()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            (string, object?)[] Args(string set, Guid id) =>
                [("id", id), .. set.Contains("@u", StringComparison.Ordinal) ? [("u", (object?)b.AdminId)] : Array.Empty<(string, object?)>(),
                 .. set.Contains("@d", StringComparison.Ordinal) ? [("d", (object?)b.Admin2Id)] : Array.Empty<(string, object?)>()];
            Task<PostgresException> Fails(string set, Guid id) => Isolated(c, $"UPDATE app.pm_cycle SET {set}, row_version = row_version + 1 WHERE id = @id", Args(set, id));
            Task<int> Passes(string set, Guid id) => Sql.ExecAsync(c, $"UPDATE app.pm_cycle SET {set}, row_version = row_version + 1 WHERE id = @id", Args(set, id));

            var x = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertCycle, CycleArgs(b.OrgId, x, s.Instance, s.Schedule, Key()));
            var defaults = await Sql.ScalarAsync<string>(c, "SELECT exclusion_moved || ':' || falls_on_closed_day || ':' || coalesce(skip_state, '-') FROM app.pm_cycle WHERE id = @id", ("id", x));
            var stateNoRequester = await Fails("skip_state = 'requested', skip_reason = 'Asset away'", x);
            var badState = await Fails("skip_state = 'maybe', skip_reason = 'Asset away', skip_requested_by = @u, skip_requested_at = now()", x);
            var requested = await Passes("skip_state = 'requested', skip_reason = 'Asset away for overhaul', skip_requested_by = @u, skip_requested_at = now()", x);
            var pendingWithDecision = await Fails("skip_decided_by = @d, skip_decided_at = now()", x);
            var byRequester = await Fails("skip_state = 'approved', skip_decided_by = @u, skip_decided_at = now(), outcome = 'skipped'", x);
            var deciderNoTime = await Fails("skip_state = 'approved', skip_decided_by = @d, outcome = 'skipped'", x);
            var approved = await Passes("skip_state = 'approved', skip_decided_by = @d, skip_decided_at = now(), skip_decision_reason = 'Agreed', outcome = 'skipped'", x);
            var afterFinal = await Fails("finding_note = 'Late note'", x);
            var skipAfterFinal = await Fails("skip_decision_reason = 'Edited'", x);

            var y = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertCycle, CycleArgs(b.OrgId, y, s.Instance, s.Schedule, Key()));
            var movedNoOriginal = await Fails("exclusion_moved = true", y);
            var longNote = await Fails($"finding_note = '{new string('n', 2001)}'", y);
            var moved = await Passes("exclusion_moved = true, original_due_local_date = DATE '2026-12-25', falls_on_closed_day = true", y);
            var completed = await Passes("""
                outcome = 'completed', completed_at = now(), completed_local_date = DATE '2026-12-24', finding_level = 'minor', finding_note = 'Belt worn, replace next cycle'
                """, y);
            var movedAfterFinal = await Fails("exclusion_moved = false, original_due_local_date = NULL", y);
            var bump = await Sql.ExecAsync(c, "UPDATE app.pm_cycle SET row_version = row_version + 1 WHERE id = @id", ("id", y));
            var read = await Sql.ScalarAsync<string>(c, """
                SELECT outcome || ':' || exclusion_moved || ':' || original_due_local_date || ':' || falls_on_closed_day || ':' || finding_note FROM app.pm_cycle WHERE id = @id
                """, ("id", y));
            return (defaults, stateNoRequester, badState, requested, pendingWithDecision, byRequester, deciderNoTime, approved, afterFinal, skipAfterFinal,
                movedNoOriginal, longNote, moved, completed, movedAfterFinal, bump, read);
        });
        Assert.Equal("false:false:-", r.defaults);
        Assert.Equal("ck_pm_cycle_skip_request", r.stateNoRequester.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badState.SqlState);
        Assert.Equal(1, r.requested);
        Assert.Equal("ck_pm_cycle_skip_request", r.pendingWithDecision.ConstraintName);
        Assert.Equal("ck_pm_cycle_skip_not_requester", r.byRequester.ConstraintName);
        Assert.Equal("ck_pm_cycle_skip_request", r.deciderNoTime.ConstraintName);
        Assert.Equal(1, r.approved);
        Assert.Equal("WW001", r.afterFinal.SqlState);
        Assert.Equal("WW001", r.skipAfterFinal.SqlState);
        Assert.Equal("ck_pm_cycle_exclusion_moved", r.movedNoOriginal.ConstraintName);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.longNote.SqlState);
        Assert.Equal(1, r.moved);
        Assert.Equal(1, r.completed);
        Assert.Equal("WW001", r.movedAfterFinal.SqlState);
        Assert.Equal(1, r.bump);
        Assert.Equal("completed:true:2026-12-25:true:Belt worn, replace next cycle", r.read);
    }

    [Fact] // PLN-08 AC2: pm_schedule.exclusion_roll defaults to forward, accepts back and none, refuses anything else (23514); a retired schedule refuses a change of it (WW001); control: an active schedule changes it
    public async Task GivenSchedule_WhenExclusionRollSet_ThenCheckedAndFrozenWhenRetired()
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var p = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertSchedule, ScheduleArgs(b, p, "active"));
            var initial = await Sql.ScalarAsync<string>(c, "SELECT exclusion_roll FROM app.pm_schedule WHERE id = @p", ("p", p));
            var sideways = await Isolated(c, "UPDATE app.pm_schedule SET exclusion_roll = 'sideways', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var nulled = await Isolated(c, "UPDATE app.pm_schedule SET exclusion_roll = NULL, row_version = row_version + 1 WHERE id = @p", ("p", p));
            var back = await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET exclusion_roll = 'back', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var none = await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET exclusion_roll = 'none', row_version = row_version + 1 WHERE id = @p", ("p", p));
            await Sql.ExecAsync(c, """
                UPDATE app.pm_schedule SET state = 'retired', retired_at = now(), retired_by = @u, retire_reason = 'Asset sold', row_version = row_version + 1 WHERE id = @p
                """, ("u", b.AdminId), ("p", p));
            var retiredChange = await Isolated(c, "UPDATE app.pm_schedule SET exclusion_roll = 'forward', row_version = row_version + 1 WHERE id = @p", ("p", p));
            var bump = await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET row_version = row_version + 1 WHERE id = @p", ("p", p));
            return (initial, sideways, nulled, back, none, retiredChange, bump);
        });
        Assert.Equal("forward", r.initial);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.sideways.SqlState);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, r.nulled.SqlState);
        Assert.Equal(1, r.back);
        Assert.Equal(1, r.none);
        Assert.Equal("WW001", r.retiredChange.SqlState);
        Assert.Equal(1, r.bump);
    }

    // ---------------------------------------------------------------- seed: rule data, notification and record types

    [Fact] // spec 11: rule set scheduling.pm version 2 (version 1 untouched) is the one RuleLookup returns today, for a new key and for a version-1 key; hard_max_warn_days is the json list 30, 14, 7; the citation says "to confirm"
    public async Task GivenRuleSetVersion2_WhenLookedUp_ThenVersion2Wins()
    {
        var (_, b) = await OrgsAsync();
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            // R4 disclosed edit: version 3 (K49) is now the highest
            Assert.Equal(["1|approved|3", "2|approved|11", "3|approved|17"], await Sql.RowsAsync(owner, """
                SELECT s.version, s.status, (SELECT count(*) FROM rules.rule_value v WHERE v.rule_set_id = s.id)
                FROM rules.rule_set s WHERE s.org_id IS NULL AND s.name = 'scheduling.pm' ORDER BY s.version
                """));
        }

        var r = await fx.RunAsync(b.OrgId, async sp =>
        {
            var rules = sp.GetRequiredService<RuleLookup>();
            return (
                sweep: await rules.GetAsync("scheduling.pm", "sweep_minutes"),
                lead: await rules.GetAsync("scheduling.pm", "lead_time_default_days"),
                warn: await rules.GetAsync("scheduling.pm", "hard_max_warn_days"),
                grace: (await rules.IntAsync("scheduling.pm", "grace_days_regulated"), await rules.IntAsync("scheduling.pm", "grace_days_nonregulated")),
                caps: (await rules.IntAsync("scheduling.pm", "heartbeat_stale_minutes"), await rules.IntAsync("scheduling.pm", "generation_cap_per_cycle"),
                    await rules.IntAsync("scheduling.pm", "max_open_per_instance"), await rules.IntAsync("scheduling.pm", "due_reminder_days")));
        });
        Assert.Equal((3, 60m), (r.sweep.SetVersion, r.sweep.Number!.Value)); // R4 disclosed edit: v3 keeps the v2 values
        Assert.Equal((3, 14m), (r.lead.SetVersion, r.lead.Number!.Value));
        Assert.Contains("to confirm", r.sweep.Citation, StringComparison.Ordinal);
        Assert.Equal(3, r.warn.SetVersion);
        Assert.Equal("[30,14,7]", r.warn.Json!.Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal((0, 3), r.grace);
        Assert.Equal((180, 200, 2, 14), r.caps);
    }

    [Fact] // D13 / D25: the four notification types (in-app and email; the regulated overdue escalation cannot be muted: emergency) and the two record types (never purged) are seeded
    public async Task GivenSystemSeed_WhenReading_ThenNotificationAndRecordTypesRegistered()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "clock_warning|{in_app,email}|false|clocks",
            "pm_change_notice|{in_app,email}|false|scheduling",
            "pm_due_digest|{in_app,email}|false|scheduling",
            "pm_overdue_regulated|{in_app,email}|true|scheduling",
        ], await Sql.RowsAsync(owner, """
            SELECT code || '|' || default_channels::text || '|' || emergency || '|' || owner_module FROM platform.notification_type
            WHERE code IN ('pm_due_digest','pm_overdue_regulated','pm_change_notice','clock_warning') ORDER BY code COLLATE "C"
            """));
        Assert.Equal(
        [
            "pm_kpi_definition|app.pm_kpi_definition|created|false|false",
            "reminder_log|app.reminder_log|created|false|false",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported
            FROM rules.record_type t WHERE t.code IN ('pm_kpi_definition','reminder_log') ORDER BY t.code COLLATE "C"
            """));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M048: the entities round-trip through the hand-written EF mapping (jsonb, date, the new pm_cycle and pm_schedule properties); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM048Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid reminder = Guid.CreateVersion7(), kpi = Guid.CreateVersion7(), cycle = Guid.CreateVersion7(), schedule = Guid.CreateVersion7();
        var version = Random.Shared.Next(1_000_000, 2_000_000);
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new ReminderLog
            {
                OrgId = b.OrgId, Id = reminder, ItemType = "pm_cycle", ItemId = s.Cycle, Threshold = "overdue", DueLocalDate = new DateOnly(2026, 12, 5),
                RecipientUserId = b.Admin2Id, SiteId = b.SiteId, LocalDay = new DateOnly(2026, 12, 6), Channel = "immediate", CreatedBy = System, UpdatedBy = System,
            });
            db.Add(new PmKpiDefinitionVersion
            {
                OrgId = b.OrgId, Id = kpi, Version = version, GraceDaysRegulated = 0, GraceDaysNonregulated = 5, CountCancelled = "not_completed", CountSkipped = "excluded",
                CountSuspended = "excluded", CountConsolidated = "completed_if_survivor_on_time", EffectiveFrom = new DateOnly(2026, 11, 5), FormulaText = "EF probe",
                Reason = "EF probe", CreatedBy = System, UpdatedBy = System,
            });
            db.Add(new PmSchedule
            {
                OrgId = b.OrgId, Id = schedule, Number = Number(), Name = Name(), WorkOrderTypeId = b.TypeId, PriorityId = b.PriorityId, LeadTimeDays = 7,
                EarlyCompletionRule = "reset_from_completion", ExclusionRoll = "back", CreatedBy = System, UpdatedBy = System,
            });
            db.Add(new PmCycle
            {
                OrgId = b.OrgId, Id = cycle, InstanceId = s.Instance, PmScheduleId = s.Schedule, CycleKey = Key(), TriggerKind = "manual", DueLocalDate = new DateOnly(2027, 1, 15),
                Regulated = false, SiteTzId = "America/Chicago", Source = "manual", SkipState = "requested", SkipReason = "EF probe", SkipRequestedBy = b.AdminId,
                SkipRequestedAt = DateTimeOffset.UtcNow, OriginalDueLocalDate = new DateOnly(2027, 1, 16), ExclusionMoved = true, FallsOnClosedDay = true,
                FindingNote = "EF probe note", CreatedBy = System, UpdatedBy = System,
            });
            await db.SaveChangesAsync();
            var hb = await db.Set<PmWorkerHeartbeat>().SingleAsync(x => x.Id == s.Heartbeat);
            hb.LastSweepResult = """{"generated":3}""";
            hb.WorkerInstance = "ef-probe";
            hb.LastSweepAt = DateTimeOffset.UtcNow;
            hb.RowVersion++;
            await db.SaveChangesAsync();
            return true;
        });

        var read = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var rl = await db.Set<ReminderLog>().AsNoTracking().SingleAsync(x => x.Id == reminder);
            var k = await db.Set<PmKpiDefinitionVersion>().AsNoTracking().SingleAsync(x => x.Id == kpi);
            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == schedule);
            var cy = await db.Set<PmCycle>().AsNoTracking().SingleAsync(x => x.Id == cycle);
            var hb = await db.Set<PmWorkerHeartbeat>().AsNoTracking().SingleAsync(x => x.Id == s.Heartbeat);
            return (rl, k, p, cy, hb, claimedRecently: rl.ClaimedAt > DateTimeOffset.UtcNow.AddMinutes(-10));
        });
        Assert.Equal(("claimed", 1, "immediate", new DateOnly(2026, 12, 6)), (read.rl.State, read.rl.Attempt, read.rl.Channel, read.rl.LocalDay));
        Assert.True(read.claimedRecently, "claimed_at takes the database default");
        Assert.Equal((version, 5, "completed_if_survivor_on_time"), (read.k.Version, read.k.GraceDaysNonregulated, read.k.CountConsolidated));
        Assert.Equal("back", read.p.ExclusionRoll);
        Assert.Equal(("requested", b.AdminId, new DateOnly(2027, 1, 16), true, true, "EF probe note"),
            (read.cy.SkipState, read.cy.SkipRequestedBy!.Value, read.cy.OriginalDueLocalDate!.Value, read.cy.ExclusionMoved, read.cy.FallsOnClosedDay, read.cy.FindingNote));
        Assert.Equal("ef-probe", read.hb.WorkerInstance);
        Assert.Contains("3", read.hb.LastSweepResult, StringComparison.Ordinal);

        Assert.Equal(0, await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<ReminderLog>().CountAsync(x => x.Id == reminder || x.Id == s.Reminder) + await db.Set<PmKpiDefinitionVersion>().CountAsync(x => x.Id == kpi || x.Id == s.Kpi)
                + await db.Set<PmWorkerHeartbeat>().CountAsync(x => x.Id == s.Heartbeat);
        }));
    }
}
