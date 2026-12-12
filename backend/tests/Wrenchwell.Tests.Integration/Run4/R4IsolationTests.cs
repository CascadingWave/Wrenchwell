using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R4, migration M049 (Database Engineer; Functional Spec Preventive Maintenance v1 sections 4.2, 5.2, 5.3, 7.10, 7.12;
/// forks K57, K60, K61). At the database floor, for the four new tables (pm_import_batch, pm_instance_meter, pm_part_line,
/// pm_source_cursor), following the R3IsolationTests precedent (a NEW list, R3's is untouched): as ww_app with organization A's context,
/// B's rows cannot be read, inserted or updated, each refusal paired with a negative control from the owning organization's context;
/// foreign keys stay inside the organization (23503 naming the key, control: A's own ids write); DELETE refused for ww_app (42501) and by
/// trigger for every role (WW002); the catalog (RLS, grants, keys); and three floor rules of the new tables (cursor never goes back,
/// a committed batch is final, a retired part line is final). Synthetic data only; every write that is not seed data is rolled back.
/// Not covered here (stated): fk_pm_change_proposal_import_batch_id and fk_work_order_part_line_pm_part_line_id (a proposal or a work
/// order row needs the full R2/R3 set-up; both are exercised through the API in PmPartsAndImportTests).
/// </summary>
public sealed class R4IsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables = ["pm_import_batch", "pm_instance_meter", "pm_part_line", "pm_source_cursor"];

    private const string InsertSchedule = """
        INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
        VALUES (@o, @id, @num, @name, 'active', @type, @prio, 14, 'reset_from_completion', @a, @a)
        """;

    private const string InsertInstance = """
        INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, next_due_local_date, effective_due_local_date, site_id, site_tz_id, activated_local_date, created_by, updated_by)
        VALUES (@o, @id, @p, @asset, DATE '2026-12-05', DATE '2026-12-05', @site, 'America/Chicago', DATE '2026-11-05', @a, @a)
        """;

    private const string InsertTrigger = """
        INSERT INTO app.pm_trigger (org_id, id, pm_schedule_id, kind, params, created_by, updated_by)
        VALUES (@o, @id, @p, 'meter', '{"intervalValue": 100}'::jsonb, @a, @a)
        """;

    private const string InsertInstanceMeter = """
        INSERT INTO app.pm_instance_meter (org_id, id, pm_schedule_id, instance_id, trigger_id, meter_id, epoch_no, baseline_value, next_due_value,
                                           last_reading_value, last_reading_at, last_reading_id, created_by, updated_by)
        VALUES (@o, @id, @p, @i, @t, @m, 1, 1000, 1100, @rv, @rat, @r, @a, @a)
        """;

    private const string InsertPartLine = """
        INSERT INTO app.pm_part_line (org_id, id, pm_schedule_id, line_no, item_code, description, quantity, unit, created_by, updated_by)
        VALUES (@o, @id, @p, @n, 'BLT-88', 'Drive belt (probe)', 2, 'each', @a, @a)
        """;

    private const string InsertBatch = """
        INSERT INTO app.pm_import_batch (org_id, id, file_name, row_count, report, created_by, updated_by)
        VALUES (@o, @id, 'probe.csv', 0, '{"rows": 0}'::jsonb, @a, @a)
        """;

    private const string InsertCursor = """
        INSERT INTO app.pm_source_cursor (org_id, id, source, created_by, updated_by) VALUES (@o, @id, @s, @a, @a)
        """;

    private sealed record Org(ApprovalOrg O, Guid TypeId, Guid PriorityId, Guid Asset, Guid Meter, Guid Reading)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
    }

    /// <summary>One organization's committed data: schedule P, instance I, meter triggers T1 and T2, meter state M (on T1), part line L, batch B, meter cursor C.</summary>
    private sealed record Seeded(Guid Schedule, Guid Instance, Guid Trigger1, Guid Trigger2, Guid InstanceMeter, Guid PartLine, Guid Batch, Guid Cursor);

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
            var asset = await fx.AssetAsync(a.Org.OrgId, s.PumpClass, s.Room1, "PM4-A1-" + key);
            var admin = await fx.AdminAsync(a);
            var meter = await R5Meters.CreateMeterAsync(admin, asset, R5Meters.Meter("Probe hours", await fx.ListValueAsync(a.Org.OrgId, "Meter unit", "hours")));
            var reading = Guid.Parse((string)(await R5Meters.ReadAsync(admin, meter, 1000m, DateTimeOffset.UtcNow.AddHours(-1)))["readingId"]!);
            o = new Org(a, type, prio, asset, meter, reading);
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m049-iso-a"), await OrgAsync("m049-iso-b"));

    private static string Number() => "PM-" + Random.Shared.Next(100_000_000, 999_999_999).ToString(global::System.Globalization.CultureInfo.InvariantCulture);

    private static (string, object?)[] MeterArgs(Guid org, Guid id, Guid schedule, Guid instance, Guid trigger, Guid meter, Guid? reading = null) =>
        [("o", org), ("id", id), ("p", schedule), ("i", instance), ("t", trigger), ("m", meter), ("rv", reading is null ? null : 1000m),
         ("rat", reading is null ? null : DateTimeOffset.UtcNow.AddHours(-1)), ("r", reading), ("a", System)];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid p = Guid.CreateVersion7(), i = Guid.CreateVersion7(), t1 = Guid.CreateVersion7(), t2 = Guid.CreateVersion7(), m = Guid.CreateVersion7(),
                l = Guid.CreateVersion7(), b = Guid.CreateVersion7(), cur = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertSchedule, ("o", o.OrgId), ("id", p), ("num", Number()), ("name", "Probe PM " + Guid.NewGuid().ToString("N")[..12]),
                    ("type", o.TypeId), ("prio", o.PriorityId), ("a", System));
                await Sql.ExecAsync(conn, InsertInstance, ("o", o.OrgId), ("id", i), ("p", p), ("asset", o.Asset), ("site", o.SiteId), ("a", System));
                await Sql.ExecAsync(conn, InsertTrigger, ("o", o.OrgId), ("id", t1), ("p", p), ("a", System));
                await Sql.ExecAsync(conn, InsertTrigger, ("o", o.OrgId), ("id", t2), ("p", p), ("a", System));
                await Sql.ExecAsync(conn, InsertInstanceMeter, MeterArgs(o.OrgId, m, p, i, t1, o.Meter, o.Reading));
                await Sql.ExecAsync(conn, InsertPartLine, ("o", o.OrgId), ("id", l), ("p", p), ("n", 1), ("a", System));
                await Sql.ExecAsync(conn, InsertBatch, ("o", o.OrgId), ("id", b), ("a", System));
                return await Sql.ExecAsync(conn, InsertCursor, ("o", o.OrgId), ("id", cur), ("s", "meter"), ("a", System));
            }, commit: true);
            s = new Seeded(p, i, t1, t2, m, l, b, cur);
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
        "pm_import_batch" => s.Batch,
        "pm_instance_meter" => s.InstanceMeter,
        "pm_part_line" => s.PartLine,
        "pm_source_cursor" => s.Cursor,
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
            "pm_import_batch" => (InsertBatch, new (string, object?)[] { ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("a", System) }),
            "pm_instance_meter" => (InsertInstanceMeter, MeterArgs(b.OrgId, Guid.CreateVersion7(), s.Schedule, s.Instance, s.Trigger2, b.Meter)),
            "pm_part_line" => (InsertPartLine, new (string, object?)[] { ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("p", s.Schedule), ("n", 2), ("a", System) }),
            "pm_source_cursor" => (InsertCursor, new (string, object?)[] { ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("s", "event"), ("a", System) }),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's rows of the four tables reach nothing (committed); control: from B's context each update reaches its row (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var updates = new (string Sql, (string, object?)[] Args)[]
        {
            ("UPDATE app.pm_import_batch SET state = 'failed', row_version = row_version + 1 WHERE org_id = @t AND state = 'previewed'", [("t", b.OrgId)]),
            ("UPDATE app.pm_instance_meter SET next_due_value = next_due_value + 1, row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
            ("UPDATE app.pm_part_line SET quantity = quantity + 1, row_version = row_version + 1 WHERE org_id = @t AND retired_at IS NULL", [("t", b.OrgId)]),
            ("UPDATE app.pm_source_cursor SET last_position_at = now(), last_position_id = uuidv7(), row_version = row_version + 1 WHERE org_id = @t", [("t", b.OrgId)]),
        };

        foreach (var (sql, args) in updates) Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, sql, args), commit: true));
        foreach (var (sql, args) in updates) Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args)) > 0, $"negative control: B reaches its rows ({sql})");
    }

    [Fact] // M049: references stay inside the organization (23503 naming the key): a meter state's instance, trigger, meter and last reading; a part line's PM; a PM's import batch; a batch's committer; control: A's own ids write
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsWrite()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var instanceOfB = await Isolated(c, InsertInstanceMeter, MeterArgs(a.OrgId, NewId(), sa.Schedule, sb.Instance, sa.Trigger2, a.Meter));
            var triggerOfB = await Isolated(c, InsertInstanceMeter, MeterArgs(a.OrgId, NewId(), sa.Schedule, sa.Instance, sb.Trigger2, a.Meter));
            var meterOfB = await Isolated(c, InsertInstanceMeter, MeterArgs(a.OrgId, NewId(), sa.Schedule, sa.Instance, sa.Trigger2, b.Meter));
            var readingOfB = await Isolated(c, InsertInstanceMeter, MeterArgs(a.OrgId, NewId(), sa.Schedule, sa.Instance, sa.Trigger2, a.Meter, b.Reading));
            var partOfB = await Isolated(c, InsertPartLine, ("o", a.OrgId), ("id", NewId()), ("p", sb.Schedule), ("n", 7), ("a", System));
            var batchOfB = await Isolated(c, "UPDATE app.pm_schedule SET import_batch_id = @b, row_version = row_version + 1 WHERE id = @p", ("b", sb.Batch), ("p", sa.Schedule));
            var committerOfB = await Isolated(c, """
                UPDATE app.pm_import_batch SET state = 'committed', committed_at = now(), committed_by = @u, row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", sa.Batch));

            // control: A's own ids
            var own = 0;
            own += await Sql.ExecAsync(c, InsertInstanceMeter, MeterArgs(a.OrgId, NewId(), sa.Schedule, sa.Instance, sa.Trigger2, a.Meter, a.Reading));
            own += await Sql.ExecAsync(c, InsertPartLine, ("o", a.OrgId), ("id", NewId()), ("p", sa.Schedule), ("n", 7), ("a", System));
            own += await Sql.ExecAsync(c, "UPDATE app.pm_schedule SET import_batch_id = @b, row_version = row_version + 1 WHERE id = @p", ("b", sa.Batch), ("p", sa.Schedule));
            own += await Sql.ExecAsync(c, """
                UPDATE app.pm_import_batch SET state = 'committed', committed_at = now(), committed_by = @u, row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("id", sa.Batch));
            return (instanceOfB, triggerOfB, meterOfB, readingOfB, partOfB, batchOfB, committerOfB, own);
        });

        Assert.Equal("fk_pm_instance_meter_instance_id", r.instanceOfB.ConstraintName);
        Assert.Equal("fk_pm_instance_meter_trigger_id", r.triggerOfB.ConstraintName);
        Assert.Equal("fk_pm_instance_meter_meter_id", r.meterOfB.ConstraintName);
        Assert.Equal("fk_pm_instance_meter_last_reading_id", r.readingOfB.ConstraintName);
        Assert.Equal("fk_pm_part_line_pm_schedule_id", r.partOfB.ConstraintName);
        Assert.Equal("fk_pm_schedule_import_batch_id", r.batchOfB.ConstraintName);
        Assert.Equal("fk_pm_import_batch_committed_by", r.committerOfB.ConstraintName);
        Assert.Equal(4, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M049: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app only; ww_app SELECT, INSERT, UPDATE, never DELETE or TRUNCATE; PK (org_id, id); nothing for PUBLIC or ww_operator; pm_import_batch stores no file content
    public async Task GivenM049_WhenReadingTheCatalog_ThenRlsGrantsAndKeysAreAsDesigned()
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
        Assert.Equal(AllTables.Select(t => $"{t}|true|true|ww_tenant_isolation:ww_app|true|true|true|false|false"), rows.Select(x => x.Trim('"').ToLowerInvariant()));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Select(x => x.Trim('"')).Order(StringComparer.Ordinal));
        var columns = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'pm_import_batch'");
        Assert.DoesNotContain(columns.Select(x => x.Trim('"')), n => n is "content" or "file_content" or "body" or "bytes" or "data" or "csv");
    }

    [Theory] // M049: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    [Fact] // K57 / K61 / K60: the cursor position never goes back or is cleared (WW001; control: forward passes); a committed batch is final (a second commit or any change WW001); a retired part line is final (WW001); a second meter cursor for the org is 23505
    public async Task GivenNewTables_WhenRulesProbed_ThenCursorForwardBatchFinalRetiredLineFinal()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var later = DateTimeOffset.UtcNow;
            var forward = await Sql.ExecAsync(c, "UPDATE app.pm_source_cursor SET last_position_at = @t, last_position_id = uuidv7(), row_version = row_version + 1 WHERE id = @id",
                ("t", later), ("id", s.Cursor));
            var back = await Isolated(c, "UPDATE app.pm_source_cursor SET last_position_at = @t, last_position_id = uuidv7(), row_version = row_version + 1 WHERE id = @id",
                ("t", later.AddDays(-1)), ("id", s.Cursor));
            var cleared = await Isolated(c, "UPDATE app.pm_source_cursor SET last_position_at = NULL, last_position_id = NULL, row_version = row_version + 1 WHERE id = @id", ("id", s.Cursor));
            var second = await Isolated(c, InsertCursor, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("s", "meter"), ("a", System));

            var commit = await Sql.ExecAsync(c, "UPDATE app.pm_import_batch SET state = 'committed', committed_at = now(), committed_by = @u, row_version = row_version + 1 WHERE id = @id",
                ("u", b.AdminId), ("id", s.Batch));
            var recommit = await Isolated(c, "UPDATE app.pm_import_batch SET state = 'failed', committed_at = NULL, committed_by = NULL, row_version = row_version + 1 WHERE id = @id", ("id", s.Batch));
            var touched = await Isolated(c, "UPDATE app.pm_import_batch SET report = '{\"rows\": 9}'::jsonb, row_version = row_version + 1 WHERE id = @id", ("id", s.Batch));

            var retire = await Sql.ExecAsync(c, "UPDATE app.pm_part_line SET retired_at = now(), retired_by = @u, row_version = row_version + 1 WHERE id = @id", ("u", b.AdminId), ("id", s.PartLine));
            var retiredEdit = await Isolated(c, "UPDATE app.pm_part_line SET quantity = 9, row_version = row_version + 1 WHERE id = @id", ("id", s.PartLine));
            return (forward, back, cleared, second, commit, recommit, touched, retire, retiredEdit);
        });

        Assert.Equal(1, r.forward);
        Assert.Equal("WW001", r.back.SqlState);
        Assert.True(r.cleared.SqlState is "WW001" or PostgresErrorCodes.CheckViolation, $"clearing the cursor: {r.cleared.SqlState} {r.cleared.MessageText}");
        Assert.Equal(PostgresErrorCodes.UniqueViolation, r.second.SqlState);
        Assert.Equal("uq_pm_source_cursor_source", r.second.ConstraintName);
        Assert.Equal(1, r.commit);
        Assert.Equal("WW001", r.recommit.SqlState);
        Assert.Equal("WW001", r.touched.SqlState);
        Assert.Equal(1, r.retire);
        Assert.Equal("WW001", r.retiredEdit.SqlState);
    }
}
