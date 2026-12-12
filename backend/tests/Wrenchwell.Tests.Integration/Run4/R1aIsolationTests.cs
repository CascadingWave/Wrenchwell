using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Data.Migrations;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R1a, migration M046 (Database Engineer; Functional Spec Clocks v1 sections 4, 4.1, 4.2, 6, 7.3, 7.5 and 13;
/// Planning v1 4.4 and 4.5; Addendum D4, D20, D24, D25, A1, A8). At the database floor, for the five new tables
/// (clock_template, clock_template_version, site_timezone_history, work_order_clock_extension, work_order_clock_correction):
/// as ww_app with organization A's context, B's rows cannot be read, inserted or updated, each refusal paired with a negative
/// control from B's own context; foreign keys stay inside the organization (and the order, and the template); DELETE refused
/// for ww_app (42501) and by trigger for every role (WW002). Plus: the M046 site zone seed (one row per site, idempotent), the
/// audit actor kind 'rule', the six new permission verbs, the frozen template version (only effective_to, once), the
/// append-only history and corrections, the deadline-clock shape and its co-existence with the response clock, the decided-once
/// extension, the retired-terminal template, the calendar exclusion columns, record types and the EF mapping. Synthetic data
/// only; every write that is not seed data is rolled back.
/// </summary>
public sealed class R1aIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
        ["clock_template", "clock_template_version", "site_timezone_history", "work_order_clock_extension", "work_order_clock_correction"];

    private const string InsertOrder = """
        INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
        SELECT @o, @w, 'CLK-' || substr(md5(random()::text), 1, 10), 'Clock probe', @site, @loc,
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'),
               'breakdown',
               (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'),
               substr(md5(random()::text), 1, 12), @a, @a
        """;

    private const string InsertTemplate = """
        INSERT INTO app.clock_template (org_id, id, code, name, regulated, next_template_id, created_by, updated_by)
        VALUES (@o, @id, @code, 'Leak repair deadline', false, @next, @a, @a)
        """;

    private const string InsertVersion = """
        INSERT INTO app.clock_template_version (org_id, id, template_id, version, kind, unit, length, cap_days, start_day_counts, end_inclusive, roll,
                                                effective_from, effective_to, warn_lead_days, escalation_role_id, published_by, created_by, updated_by)
        VALUES (@o, @id, @t, @v, 'duration', 'days', @len, NULL, false, true, 'none', @vfrom, @to, ARRAY[14,7], @role, @u, @a, @a)
        """;

    private const string InsertDeadline = """
        INSERT INTO app.work_order_clock (org_id, id, work_order_id, rule_type, clock_template_id, clock_template_version, clock_template_version_id, start_event_ref,
                                          started_at, start_local_date, site_tz_id, due_local_date, deadline_status, link_index, created_by, updated_by)
        VALUES (@o, @id, @w, 'deadline', @t, @vn, @v, @ref, now(), @start, 'America/Chicago', @due, 'running', 0, @a, @a)
        """;

    private const string InsertResponse = "INSERT INTO app.work_order_clock (org_id, id, work_order_id, created_by, updated_by) VALUES (@o, @id, @w, @a, @a)";

    private const string InsertExtension = """
        INSERT INTO app.work_order_clock_extension (org_id, id, clock_id, work_order_id, requested_by, request_date, new_due_local_date, reason, created_by, updated_by)
        VALUES (@o, @id, @c, @w, @u, @req, @newdue, 'Parts on back order', @a, @a)
        """;

    private const string InsertCorrection = """
        INSERT INTO app.work_order_clock_correction (org_id, id, clock_id, work_order_id, old_started_at, old_start_local_date, old_due_local_date,
                                                     new_started_at, new_start_local_date, new_due_local_date, reason, explanation, corrected_by, created_by, updated_by)
        VALUES (@o, @id, @c, @w, now() - interval '1 day', @os, @od, now(), @start, @due,
                'Wrong start recorded', '["Start day not counted"]'::jsonb, @u, @a, @a)
        """;

    private const string InsertHistory = """
        INSERT INTO app.site_timezone_history (org_id, id, site_id, tz_id, previous_tz_id, effective_from, reason, changed_by, created_by, updated_by)
        VALUES (@o, @id, @s, @tz, 'America/Chicago', @from, 'Site moved to the east coast', @u, @a, @a)
        """;

    private const string Close = "UPDATE app.work_order SET status = 'closed', sealed_regulated = false, row_version = row_version + 1 WHERE id = @w";

    private const int Length = 30; // a test fixture value, not product code

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
        public Guid AdminId => O.Org.AdminId;
        public Guid TechId => O.Org.TechId;
    }

    /// <summary>
    /// One organization's committed data: open order W with a deadline clock C (template T, version V1 open) carrying an open
    /// extension E and a correction K, a second deadline clock C2 (no extension) and a zone change H on the second site.
    /// </summary>
    private sealed record Seeded(Guid Order, Guid Template, Guid Version, Guid Clock, Guid Clock2, Guid Extension, Guid Correction, Guid History);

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m046-iso-a"), await OrgAsync("m046-iso-b"));

    private static (string, object?)[] OrderArgs(Org o, Guid w) => [("o", o.OrgId), ("w", w), ("site", o.SiteId), ("loc", o.S.Room1), ("a", System)];

    private static (string, object?)[] TemplateArgs(Guid org, Guid id, string code, Guid? next = null) => [("o", org), ("id", id), ("code", code), ("next", next), ("a", System)];

    private static (string, object?)[] VersionArgs(Guid org, Guid id, Guid template, int version, Guid publisher, DateOnly? to = null, Guid? role = null) =>
        [("o", org), ("id", id), ("t", template), ("v", version), ("len", Length), ("vfrom", Anchor), ("to", to), ("role", role), ("u", publisher), ("a", System)];

    private static (string, object?)[] DeadlineArgs(Guid org, Guid id, Guid order, Guid template, int versionNo, Guid version, string startRef, DateOnly? due) =>
        [("o", org), ("id", id), ("w", order), ("t", template), ("vn", versionNo), ("v", version), ("ref", startRef), ("start", Start), ("due", due), ("a", System)];

    private static (string, object?)[] ExtensionArgs(Guid org, Guid id, Guid clock, Guid order, Guid requester) =>
        [("o", org), ("id", id), ("c", clock), ("w", order), ("u", requester), ("req", Anchor.AddDays(323)), ("newdue", NewDue), ("a", System)];

    private static (string, object?)[] CorrectionArgs(Guid org, Guid id, Guid clock, Guid order, Guid by) =>
        [("o", org), ("id", id), ("c", clock), ("w", order), ("u", by), ("os", Start.AddDays(-1)), ("od", Due.AddDays(-1)), ("start", Start), ("due", Due), ("a", System)];

    private static (string, object?)[] HistoryArgs(Guid org, Guid id, Guid site, Guid? by, string tz = "America/New_York") =>
        [("o", org), ("id", id), ("s", site), ("tz", tz), ("from", NextInstant()), ("u", by), ("a", System)];

    // Run 7 CO-R7-5 (disclosed test fix): every date is fixed relative to one anchor owned by the class (reproducible rows, unique keys that do
    // not depend on the calendar of the run); zone-history instants come from a process-wide counter, never Random
    private static readonly DateOnly Anchor = new(2030, 1, 1);

    private static readonly DateOnly Start = Anchor.AddDays(308);

    private static readonly DateOnly Due = Anchor.AddDays(338);

    private static readonly DateOnly NewDue = Anchor.AddDays(353);

    private static readonly DateOnly VersionTo = Anchor.AddDays(180);

    private static long _instants;

    private static DateTimeOffset NextInstant() => new DateTimeOffset(Anchor.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddMinutes(Interlocked.Increment(ref _instants));

    private static string Code() => "probe_" + Guid.NewGuid().ToString("N")[..12];

    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            Guid w = Guid.CreateVersion7(), t = Guid.CreateVersion7(), v = Guid.CreateVersion7(), c = Guid.CreateVersion7(), c2 = Guid.CreateVersion7(),
                e = Guid.CreateVersion7(), k = Guid.CreateVersion7(), h = Guid.CreateVersion7();
            await fx.AsAppAsync(o.OrgId, async conn =>
            {
                await Sql.ExecAsync(conn, InsertOrder, OrderArgs(o, w));
                await Sql.ExecAsync(conn, InsertTemplate, TemplateArgs(o.OrgId, t, "leak_repair_30"));
                await Sql.ExecAsync(conn, InsertVersion, VersionArgs(o.OrgId, v, t, 1, o.AdminId));
                await Sql.ExecAsync(conn, InsertDeadline, DeadlineArgs(o.OrgId, c, w, t, 1, v, "manual:probe-1", Due));
                await Sql.ExecAsync(conn, InsertDeadline, DeadlineArgs(o.OrgId, c2, w, t, 1, v, "manual:probe-2", Due));
                await Sql.ExecAsync(conn, InsertExtension, ExtensionArgs(o.OrgId, e, c, w, o.TechId));
                await Sql.ExecAsync(conn, InsertCorrection, CorrectionArgs(o.OrgId, k, c, w, o.AdminId));
                return await Sql.ExecAsync(conn, InsertHistory, HistoryArgs(o.OrgId, h, o.S.Site2, o.AdminId));
            }, commit: true);
            s = new Seeded(w, t, v, c, c2, e, k, h);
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
        "clock_template" => s.Template,
        "clock_template_version" => s.Version,
        "site_timezone_history" => s.History,
        "work_order_clock_extension" => s.Extension,
        "work_order_clock_correction" => s.Correction,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
    };

    /// <summary>A valid new row of the table for organization o, as (sql, args).</summary>
    private static (string Sql, (string, object?)[] Args) NewRow(string table, Org o, Seeded s) => table switch
    {
        "clock_template" => (InsertTemplate, TemplateArgs(o.OrgId, Guid.CreateVersion7(), Code())),
        "clock_template_version" => (InsertVersion, VersionArgs(o.OrgId, Guid.CreateVersion7(), s.Template, Random.Shared.Next(100, 1_000_000), o.AdminId, VersionTo)),
        "site_timezone_history" => (InsertHistory, HistoryArgs(o.OrgId, Guid.CreateVersion7(), o.S.Site2, o.AdminId)),
        "work_order_clock_extension" => (InsertExtension, ExtensionArgs(o.OrgId, Guid.CreateVersion7(), s.Clock2, s.Order, o.TechId)),
        "work_order_clock_correction" => (InsertCorrection, CorrectionArgs(o.OrgId, Guid.CreateVersion7(), s.Clock, s.Order, o.AdminId)),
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
        var (sql, args) = NewRow(table, b, s);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
    }

    [Fact] // tenant isolation: A's UPDATEs aimed at B's template, version and extension reach nothing (committed); control: from B's context each reaches its row (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string TemplateUpdate = "UPDATE app.clock_template SET name = name || '.', row_version = row_version + 1 WHERE org_id = @t";
        const string VersionClose = "UPDATE app.clock_template_version SET effective_to = effective_from, row_version = row_version + 1 WHERE org_id = @t AND template_id = @tpl AND effective_to IS NULL";
        const string ExtensionDecision = """
            UPDATE app.work_order_clock_extension SET status = 'refused', decided_by = @d, decided_at = now(), decision_reason = 'Hijack', row_version = row_version + 1
            WHERE org_id = @t AND status = 'requested'
            """;

        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, TemplateUpdate, ("t", b.OrgId)), commit: true));
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, VersionClose, ("t", b.OrgId), ("tpl", s.Template)), commit: true));
        Assert.Equal(0, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, ExtensionDecision, ("t", b.OrgId), ("d", b.AdminId)), commit: true));

        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, TemplateUpdate, ("t", b.OrgId))) > 0, "negative control: B reaches its templates");
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, VersionClose, ("t", b.OrgId), ("tpl", s.Template))) > 0, "negative control: B reaches its open version");
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, ExtensionDecision, ("t", b.OrgId), ("d", b.AdminId))) > 0, "negative control: B reaches its extension");
        Assert.Equal("requested", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order_clock_extension WHERE id = @e", ("e", s.Extension))));
    }

    [Fact] // M046: references stay inside the organization (23503 naming the key), a clock row of the same order, a version of the named template; control: A's own ids insert
    public async Task GivenOrgBIds_WhenReferencedFromOrgA_ThenRefused_AndOwnIdsInsert()
    {
        var (a, b) = await OrgsAsync();
        var sa = await SeedAsync(a);
        var sb = await SeedAsync(b);
        var roleOfB = await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role ORDER BY id LIMIT 1"));
        var roleOfA = await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role ORDER BY id LIMIT 1"));

        var r = await fx.AsAppAsync(a.OrgId, async c =>
        {
            Guid NewId() => Guid.CreateVersion7();
            var other = NewId();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(a, other));
            var otherClock = NewId();
            await Sql.ExecAsync(c, InsertDeadline, DeadlineArgs(a.OrgId, otherClock, other, sa.Template, 1, sa.Version, "manual:other", Due));
            var otherTemplate = NewId();
            await Sql.ExecAsync(c, InsertTemplate, TemplateArgs(a.OrgId, otherTemplate, Code()));
            var otherVersion = NewId();
            await Sql.ExecAsync(c, InsertVersion, VersionArgs(a.OrgId, otherVersion, otherTemplate, 1, a.AdminId));

            var nextOfB = await Isolated(c, InsertTemplate, TemplateArgs(a.OrgId, NewId(), Code(), sb.Template));
            var versionTemplateOfB = await Isolated(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sb.Template, 7, a.AdminId, VersionTo));
            var publisherOfB = await Isolated(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sa.Template, 8, b.AdminId, VersionTo));
            var roleOfBRef = await Isolated(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sa.Template, 9, a.AdminId, VersionTo, roleOfB));
            var siteOfB = await Isolated(c, InsertHistory, HistoryArgs(a.OrgId, NewId(), b.S.Site2, a.AdminId));
            var changerOfB = await Isolated(c, InsertHistory, HistoryArgs(a.OrgId, NewId(), a.S.Site2, b.AdminId));
            var clockTemplateOfB = await Isolated(c, InsertDeadline, DeadlineArgs(a.OrgId, NewId(), sa.Order, sb.Template, 1, sb.Version, "manual:x1", Due));
            // A's own template with a version of A's OTHER template (or the right version id with a wrong number)
            var versionOfOtherTemplate = await Isolated(c, InsertDeadline, DeadlineArgs(a.OrgId, NewId(), sa.Order, sa.Template, 1, otherVersion, "manual:x2", Due));
            var wrongVersionNumber = await Isolated(c, InsertDeadline, DeadlineArgs(a.OrgId, NewId(), sa.Order, sa.Template, 2, sa.Version, "manual:x3", Due));
            var extensionClockOfB = await Isolated(c, InsertExtension, ExtensionArgs(a.OrgId, NewId(), sb.Clock2, sa.Order, a.TechId));
            var extensionClockOfOtherOrder = await Isolated(c, InsertExtension, ExtensionArgs(a.OrgId, NewId(), otherClock, sa.Order, a.TechId));
            var extensionRequesterOfB = await Isolated(c, InsertExtension, ExtensionArgs(a.OrgId, NewId(), sa.Clock2, sa.Order, b.TechId));
            var correctionOrderOfB = await Isolated(c, InsertCorrection, CorrectionArgs(a.OrgId, NewId(), sb.Clock, sb.Order, a.AdminId));
            var correctionClockOfOtherOrder = await Isolated(c, InsertCorrection, CorrectionArgs(a.OrgId, NewId(), otherClock, sa.Order, a.AdminId));
            var correctorOfB = await Isolated(c, InsertCorrection, CorrectionArgs(a.OrgId, NewId(), sa.Clock, sa.Order, b.AdminId));

            // control: A's own ids
            var own = 0;
            own += await Sql.ExecAsync(c, InsertTemplate, TemplateArgs(a.OrgId, NewId(), Code(), sa.Template));
            own += await Sql.ExecAsync(c, InsertVersion, VersionArgs(a.OrgId, NewId(), sa.Template, 9, a.AdminId, VersionTo, roleOfA));
            own += await Sql.ExecAsync(c, InsertHistory, HistoryArgs(a.OrgId, NewId(), a.S.Site2, a.AdminId));
            own += await Sql.ExecAsync(c, InsertDeadline, DeadlineArgs(a.OrgId, NewId(), sa.Order, otherTemplate, 1, otherVersion, "manual:own", Due));
            own += await Sql.ExecAsync(c, InsertExtension, ExtensionArgs(a.OrgId, NewId(), otherClock, other, a.TechId));
            own += await Sql.ExecAsync(c, InsertCorrection, CorrectionArgs(a.OrgId, NewId(), otherClock, other, a.AdminId));
            return (nextOfB, versionTemplateOfB, publisherOfB, roleOfBRef, siteOfB, changerOfB, clockTemplateOfB, versionOfOtherTemplate, wrongVersionNumber,
                extensionClockOfB, extensionClockOfOtherOrder, extensionRequesterOfB, correctionOrderOfB, correctionClockOfOtherOrder, correctorOfB, own);
        });

        Assert.Equal("fk_clock_template_next_template_id", r.nextOfB.ConstraintName);
        Assert.Equal("fk_clock_template_version_template_id", r.versionTemplateOfB.ConstraintName);
        Assert.Equal("fk_clock_template_version_published_by", r.publisherOfB.ConstraintName);
        Assert.Equal("fk_clock_template_version_escalation_role_id", r.roleOfBRef.ConstraintName);
        Assert.Equal("fk_site_timezone_history_site_id", r.siteOfB.ConstraintName);
        Assert.Equal("fk_site_timezone_history_changed_by", r.changerOfB.ConstraintName);
        Assert.Equal("fk_work_order_clock_clock_template_id", r.clockTemplateOfB.ConstraintName);
        Assert.Equal("fk_work_order_clock_clock_template_version_id", r.versionOfOtherTemplate.ConstraintName);
        Assert.Equal("fk_work_order_clock_clock_template_version_id", r.wrongVersionNumber.ConstraintName);
        Assert.Equal("fk_work_order_clock_extension_clock_id", r.extensionClockOfB.ConstraintName);
        Assert.Equal("fk_work_order_clock_extension_clock_id", r.extensionClockOfOtherOrder.ConstraintName);
        Assert.Equal("fk_work_order_clock_extension_requested_by", r.extensionRequesterOfB.ConstraintName);
        Assert.Equal("fk_work_order_clock_correction_work_order_id", r.correctionOrderOfB.ConstraintName);
        Assert.Equal("fk_work_order_clock_correction_clock_id", r.correctionClockOfOtherOrder.ConstraintName);
        Assert.Equal("fk_work_order_clock_correction_corrected_by", r.correctorOfB.ConstraintName);
        Assert.Equal(6, r.own);
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M046: ENABLE + FORCE RLS with ww_tenant_isolation only; ww_app SELECT/INSERT (+UPDATE except the append-only tables), never DELETE or TRUNCATE; the triggers; PK (org_id, id); nothing for PUBLIC or ww_operator; the seed policies are gone; one response clock per order is now a partial index
    public async Task GivenM046_WhenReadingTheCatalog_ThenRlsGrantsTriggersAndKeysAreAsDesigned()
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
            $"clock_template|{Rls}|True|False|False|tg_a_clock_template_state,{Common}",
            $"clock_template_version|{Rls}|True|False|False|tg_a_clock_template_version_frozen,{Common}",
            $"site_timezone_history|{Rls}|False|False|False|tg_a_site_timezone_history_frozen,{Common},tg_valid_time_zone",
            $"work_order_clock_correction|{Rls}|False|False|False|tg_a_work_order_child_sealed,tg_a_work_order_clock_correction_frozen,{Common}",
            // Run 14 M239 (disclosed alignment, H31): tg_work_order_clock_extension_recorded_stamp (BEFORE INSERT, the recorded extension stamp)
            $"work_order_clock_extension|{Rls}|True|False|False|tg_a_work_order_child_sealed,{Common},tg_work_order_clock_extension_frozen,tg_work_order_clock_extension_recorded_stamp",
        ], rows);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Select(t => $"app.{t}:PRIMARY KEY (org_id, id)").Order(StringComparer.Ordinal), pks.Order(StringComparer.Ordinal));

        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policy WHERE polname = 'ww_m046_seed'"));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_constraint WHERE conname = 'uq_work_order_clock_order'"));
        Assert.Contains("WHERE (rule_type = 'minutes'::text)", await Sql.ScalarAsync<string>(owner, "SELECT pg_get_indexdef('app.ux_work_order_clock_response'::regclass)"), StringComparison.Ordinal);
        Assert.Contains("'rule_type'", await Sql.ScalarAsync<string>(owner, """
            SELECT pg_get_triggerdef(t.oid) FROM pg_trigger t WHERE t.tgrelid = 'app.work_order_clock'::regclass AND t.tgname = 'tg_immutable_keys'
            """), StringComparison.Ordinal);
        // a UUIDv4 id is refused on every new table (the v7 check), shown on the template
        var (a, _) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.clock_template (org_id, id, code, name, created_by, updated_by) VALUES (current_setting('app.org_id')::uuid, gen_random_uuid(), 'v4_probe', 'v4 id', @a, @a)
            """, ("a", System)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Theory] // M046: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- the seed, the audit actor kind, the verbs

    [Fact] // M046 item 3: the seed statement gives every site without a row exactly one (zone = site.time_zone, previous null, from = site creation, the install reason, changed_by a user or null) and is idempotent; control: before it runs, sites without a row exist (the fixture's sites were created after the migration)
    public async Task GivenSitesWithoutHistory_WhenTheM046SeedRuns_ThenOneRowPerSite_AndASecondRunAddsNothing()
    {
        await OrgsAsync();
        var sql = MigrationSql.Read("Wrenchwell.Data.Migrations.Sql.M046_ClocksTimeZonesPermissions.sql");
        var start = sql.IndexOf("INSERT INTO app.site_timezone_history", StringComparison.Ordinal);
        Assert.True(start >= 0, "the M046 seed statement");
        var seed = sql[start..(sql.IndexOf(';', start) + 1)];
        Assert.Contains("WHERE NOT EXISTS", seed, StringComparison.Ordinal);

        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        const string Missing = "SELECT count(*) FROM app.site s WHERE NOT EXISTS (SELECT 1 FROM app.site_timezone_history h WHERE h.org_id = s.org_id AND h.site_id = s.id)";
        // R1b (disclosed edit): new sites now get their first history row from the site service (DBE finding S2), so the control removes
        // every row of the suite's sites inside this rolled-back transaction (triggers off for the super user only) to recreate "no row yet"
        await Sql.ExecAsync(super, "ALTER TABLE app.site_timezone_history DISABLE TRIGGER USER");
        await Sql.ExecAsync(super, "DELETE FROM app.site_timezone_history");
        await Sql.ExecAsync(super, "ALTER TABLE app.site_timezone_history ENABLE TRIGGER USER");
        var missing = await Sql.ScalarAsync<long>(super, Missing);
        Assert.True(missing > 0, "control: sites without a history row exist before the seed runs");

        Assert.Equal((int)missing, await Sql.ExecAsync(super, seed));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, Missing));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM app.site_timezone_history h JOIN app.site s ON s.org_id = h.org_id AND s.id = h.site_id
            WHERE h.reason = 'Zone in force when Run 4 was installed'
              AND (h.tz_id <> s.time_zone OR h.previous_tz_id IS NOT NULL OR h.effective_from <> s.created_at OR h.created_by <> s.created_by
                   OR (h.changed_by IS NOT NULL AND h.changed_by <> s.created_by) OR uuid_extract_version(h.id) <> 7)
            """));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM (SELECT org_id, site_id FROM app.site_timezone_history WHERE reason = 'Zone in force when Run 4 was installed' GROUP BY 1, 2 HAVING count(*) > 1) d
            """));
        Assert.Equal(0, await Sql.ExecAsync(super, seed)); // idempotent
        await tx.RollbackAsync();
    }

    [Fact] // M046 item 1: audit_event_actor_kind_check accepts 'rule' and keeps every earlier kind; control: an unknown kind is refused by the same constraint
    public async Task GivenAuditActorKindCheck_WhenEvaluated_ThenRuleAccepted_AndUnknownRefused()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var def = await Sql.ScalarAsync<string>(super, """
            SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'audit.audit_event'::regclass AND conname = 'audit_event_actor_kind_check'
            """);
        foreach (var kind in new[] { "user", "service_account", "system_job", "operator", "ai", "contact", "rule" })
        {
            Assert.Contains($"'{kind}'", def, StringComparison.Ordinal);
        }

        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, $"CREATE TEMP TABLE m046_actor_probe (actor_kind text, CONSTRAINT m046_actor_probe_check {def}) ON COMMIT DROP");
        Assert.Equal(1, await Sql.ExecAsync(super, "INSERT INTO m046_actor_probe VALUES ('rule')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Sql.RaisesAsync(super, "INSERT INTO m046_actor_probe VALUES ('robot')")).SqlState);
        await tx.RollbackAsync();
    }

    [Fact] // M046 item 2: platform.permission accepts the six new verbs (D24, A1); control: an unknown verb is refused (23514)
    public async Task GivenPermissionActionCheck_WhenNewVerbsInserted_ThenAccepted_AndUnknownRefused()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        await using var tx = await owner.BeginTransactionAsync();
        const string Insert = """
            INSERT INTO platform.permission (id, area, action, description, created_by, updated_by) VALUES (uuidv7(), 'm046_probe', @v, 'M046 probe', @a, @a)
            """;
        var n = 0;
        foreach (var verb in new[] { "suspend", "move", "freeze", "availability", "generate", "enable" }) n += await Sql.ExecAsync(owner, Insert, ("v", verb), ("a", System));
        Assert.Equal(6, n);
        var ex = await Sql.RaisesAsync(owner, Insert, ("v", "teleport"), ("a", System));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("permission_action_check", ex.ConstraintName);
        await tx.RollbackAsync();
    }

    // ---------------------------------------------------------------- frozen and append-only rows

    [Fact] // Clocks 4.1: a published version refuses any change of its rule (WW001, for the superuser too) but accepts effective_to null -> a date, once; a second open version is 23505; control: a closed version then a new open one insert
    public async Task GivenPublishedVersion_WhenUpdated_ThenRuleFrozen_AndEffectiveToSetOnce()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var length = await Isolated(c, "UPDATE app.clock_template_version SET length = length + 1, row_version = row_version + 1 WHERE id = @v", ("v", s.Version));
            var citation = await Isolated(c, "UPDATE app.clock_template_version SET citation = 'Rewritten', row_version = row_version + 1 WHERE id = @v", ("v", s.Version));
            var secondOpen = await Isolated(c, InsertVersion, VersionArgs(b.OrgId, Guid.CreateVersion7(), s.Template, 2, b.AdminId));
            var closed = await Sql.ExecAsync(c, "UPDATE app.clock_template_version SET effective_to = effective_from + 30, row_version = row_version + 1 WHERE id = @v", ("v", s.Version));
            var again = await Isolated(c, "UPDATE app.clock_template_version SET effective_to = effective_from + 60, row_version = row_version + 1 WHERE id = @v", ("v", s.Version));
            var next = await Sql.ExecAsync(c, InsertVersion, VersionArgs(b.OrgId, Guid.CreateVersion7(), s.Template, 2, b.AdminId));
            var before = await Isolated(c, "UPDATE app.clock_template_version SET effective_to = effective_from - 1, row_version = row_version + 1 WHERE template_id = @t AND version = 2", ("t", s.Template));
            return (length, citation, secondOpen, closed, again, next, before);
        });
        Assert.Equal("WW001", r.length.SqlState);
        Assert.Equal("WW001", r.citation.SqlState);
        Assert.Equal("ux_clock_template_version_open", r.secondOpen.ConstraintName);
        Assert.Equal(1, r.closed);
        Assert.Equal("WW001", r.again.SqlState);
        Assert.Equal(1, r.next);
        Assert.Equal("ck_clock_template_version_effective", r.before.ConstraintName);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, "UPDATE app.clock_template_version SET length = length + 1, row_version = row_version + 1 WHERE id = @v", ("v", s.Version))).SqlState);
    }

    [Theory] // append-only: site_timezone_history and work_order_clock_correction refuse UPDATE for ww_app (no grant, 42501) and by trigger for a role that has it (WW001); control: the row is visible to B
    [InlineData("site_timezone_history", "reason = 'Rewritten'")]
    [InlineData("work_order_clock_correction", "reason = 'Rewritten'")]
    public async Task GivenAppendOnlyRow_WhenUpdated_ThenRefused(string table, string set)
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var id = ProbeId(s, table);
        var update = $"UPDATE app.{table} SET {set}, row_version = row_version + 1 WHERE id = @id";
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE id = @id", ("id", id))));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, update, ("id", id)))).SqlState);
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, update, ("id", id))).SqlState);
    }

    [Fact] // PLN-09: a zone must be a known IANA id (23514); a real change names its author and moves to another zone (ck_site_timezone_history_changed_by); one row per site and instant; control: a valid change inserts
    public async Task GivenZoneHistoryShapes_WhenOutsideTheRules_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var unknown = await Isolated(c, InsertHistory, HistoryArgs(b.OrgId, Guid.CreateVersion7(), b.S.Site2, b.AdminId, "Mars/Olympus_Mons"));
            var noAuthor = await Isolated(c, InsertHistory, HistoryArgs(b.OrgId, Guid.CreateVersion7(), b.S.Site2, null));
            var sameZone = await Isolated(c, InsertHistory, HistoryArgs(b.OrgId, Guid.CreateVersion7(), b.S.Site2, b.AdminId, "America/Chicago"));
            var at = NextInstant();
            const string Fixed = """
                INSERT INTO app.site_timezone_history (org_id, id, site_id, tz_id, previous_tz_id, effective_from, reason, changed_by, created_by, updated_by)
                VALUES (@o, @id, @s, 'Asia/Kolkata', 'America/Chicago', @from, 'Probe', @u, @a, @a)
                """;
            (string, object?)[] Args() => [("o", b.OrgId), ("id", Guid.CreateVersion7()), ("s", b.S.Site2), ("from", at), ("u", b.AdminId), ("a", System)];
            var ok = await Sql.ExecAsync(c, Fixed, Args());
            var duplicate = await Isolated(c, Fixed, Args());
            return (unknown, noAuthor, sameZone, ok, duplicate);
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.unknown.SqlState);
        Assert.Equal("ck_site_timezone_history_changed_by", r.noAuthor.ConstraintName);
        Assert.Equal("ck_site_timezone_history_changed_by", r.sameZone.ConstraintName);
        Assert.Equal(1, r.ok);
        Assert.Equal("uq_site_timezone_history_from", r.duplicate.ConstraintName);
    }

    // ---------------------------------------------------------------- deadline clocks, extensions, templates

    [Fact] // Clocks 4.2: a deadline clock without due_local_date (or deadline_status) is refused (ck_work_order_clock_deadline), a response clock cannot carry a deadline status; one response clock per order, deadline clocks beside it; a start is idempotent; control: valid rows insert
    public async Task GivenDeadlineClockShapes_WhenWritten_ThenShapeEnforced_AndCoexistsWithResponseClock()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var noDue = await Isolated(c, InsertDeadline, DeadlineArgs(b.OrgId, Guid.CreateVersion7(), s.Order, s.Template, 1, s.Version, "manual:nodue", null));
            var noStatus = await Isolated(c, """
                INSERT INTO app.work_order_clock (org_id, id, work_order_id, rule_type, clock_template_id, clock_template_version, clock_template_version_id, start_event_ref,
                                                  started_at, start_local_date, site_tz_id, due_local_date, created_by, updated_by)
                VALUES (@o, @id, @w, 'deadline', @t, 1, @v, 'manual:nostatus', now(), @start, 'America/Chicago', @due, @a, @a)
                """, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("t", s.Template), ("v", s.Version), ("start", Start), ("due", Due), ("a", System));
            var responseWithStatus = await Isolated(c, """
                INSERT INTO app.work_order_clock (org_id, id, work_order_id, deadline_status, created_by, updated_by) VALUES (@o, @id, @w, 'running', @a, @a)
                """, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("a", System));
            var badKind = await Isolated(c, "INSERT INTO app.work_order_clock (org_id, id, work_order_id, rule_type, created_by, updated_by) VALUES (@o, @id, @w, 'hours', @a, @a)",
                ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("a", System));
            var response = await Sql.ExecAsync(c, InsertResponse, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("a", System));
            var secondResponse = await Isolated(c, InsertResponse, ("o", b.OrgId), ("id", Guid.CreateVersion7()), ("w", s.Order), ("a", System));
            var sameStart = await Isolated(c, InsertDeadline, DeadlineArgs(b.OrgId, Guid.CreateVersion7(), s.Order, s.Template, 1, s.Version, "manual:probe-1", Due));
            var deadline = await Sql.ExecAsync(c, InsertDeadline, DeadlineArgs(b.OrgId, Guid.CreateVersion7(), s.Order, s.Template, 1, s.Version, "manual:probe-3", Due));
            var satisfiedNoTime = await Isolated(c, "UPDATE app.work_order_clock SET deadline_status = 'satisfied', row_version = row_version + 1 WHERE id = @id", ("id", s.Clock2));
            var toMinutes = await Isolated(c, """
                UPDATE app.work_order_clock SET rule_type = 'minutes', deadline_status = NULL, clock_template_id = NULL, clock_template_version_id = NULL,
                       clock_template_version = NULL, due_local_date = NULL, row_version = row_version + 1 WHERE id = @id
                """, ("id", s.Clock2));
            var satisfied = await Sql.ExecAsync(c, "UPDATE app.work_order_clock SET deadline_status = 'satisfied', satisfied_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", s.Clock2));
            var clocks = await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order_clock WHERE work_order_id = @w", ("w", s.Order));
            return (noDue, noStatus, responseWithStatus, badKind, response, secondResponse, sameStart, deadline, satisfiedNoTime, toMinutes, satisfied, clocks);
        });
        Assert.Equal("ck_work_order_clock_deadline", r.noDue.ConstraintName);
        Assert.Equal("ck_work_order_clock_deadline", r.noStatus.ConstraintName);
        Assert.Equal("ck_work_order_clock_deadline", r.responseWithStatus.ConstraintName);
        Assert.Equal("work_order_clock_rule_type_check", r.badKind.ConstraintName);
        Assert.Equal(1, r.response);
        Assert.Equal("ux_work_order_clock_response", r.secondResponse.ConstraintName);
        Assert.Equal("ux_work_order_clock_deadline_start", r.sameStart.ConstraintName);
        Assert.Equal(1, r.deadline);
        Assert.Equal("ck_work_order_clock_deadline", r.satisfiedNoTime.ConstraintName);
        Assert.Equal("WW003", r.toMinutes.SqlState); // rule_type is immutable
        Assert.Equal(1, r.satisfied);
        Assert.Equal(4L, r.clocks); // C, C2, the new deadline clock and the response clock
    }

    [Fact] // Clocks 6.3: an extension is decided once (approve / refuse with decider and reason, withdraw), never by the requester; only the decision columns change; one open request per clock; no new request or correction on a Closed order (WW001); control: on the open order they insert
    public async Task GivenExtension_WhenDecided_ThenOnce_AndSealedWithTheOrder()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Decide = """
            UPDATE app.work_order_clock_extension SET status = @st, decided_by = @d, decided_at = now(), decision_reason = @why, row_version = row_version + 1 WHERE id = @e
            """;
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var byRequester = await Isolated(c, Decide, ("st", "approved"), ("d", b.TechId), ("why", "Fine"), ("e", s.Extension));
            var noReason = await Isolated(c, Decide, ("st", "approved"), ("d", b.AdminId), ("why", null), ("e", s.Extension));
            var otherColumn = await Isolated(c, """
                UPDATE app.work_order_clock_extension SET status = 'approved', decided_by = @d, decided_at = now(), decision_reason = 'Fine', reason = 'Changed',
                       row_version = row_version + 1 WHERE id = @e
                """, ("d", b.AdminId), ("e", s.Extension));
            var secondOpen = await Isolated(c, InsertExtension, ExtensionArgs(b.OrgId, Guid.CreateVersion7(), s.Clock, s.Order, b.TechId));
            var approved = await Sql.ExecAsync(c, Decide, ("st", "approved"), ("d", b.AdminId), ("why", "Supplier letter on file"), ("e", s.Extension));
            var again = await Isolated(c, Decide, ("st", "refused"), ("d", b.AdminId), ("why", "Changed my mind"), ("e", s.Extension));

            var w = Guid.CreateVersion7();
            var clock = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertOrder, OrderArgs(b, w));
            await Sql.ExecAsync(c, InsertDeadline, DeadlineArgs(b.OrgId, clock, w, s.Template, 1, s.Version, "manual:seal", Due));
            var openExt = await Sql.ExecAsync(c, InsertExtension, ExtensionArgs(b.OrgId, Guid.CreateVersion7(), clock, w, b.TechId));
            var openCorr = await Sql.ExecAsync(c, InsertCorrection, CorrectionArgs(b.OrgId, Guid.CreateVersion7(), clock, w, b.AdminId));
            await Sql.ExecAsync(c, Close, ("w", w));
            var sealedExt = await Isolated(c, InsertExtension, ExtensionArgs(b.OrgId, Guid.CreateVersion7(), clock, w, b.O.Admin2Id));
            var sealedCorr = await Isolated(c, InsertCorrection, CorrectionArgs(b.OrgId, Guid.CreateVersion7(), clock, w, b.AdminId));
            var withdrawAfterClose = await Sql.ExecAsync(c, """
                UPDATE app.work_order_clock_extension SET status = 'withdrawn', decided_at = now(), row_version = row_version + 1 WHERE clock_id = @c AND status = 'requested'
                """, ("c", clock));
            return (byRequester, noReason, otherColumn, secondOpen, approved, again, openExt, openCorr, sealedExt, sealedCorr, withdrawAfterClose);
        });
        Assert.Equal("ck_work_order_clock_extension_not_requester", r.byRequester.ConstraintName);
        Assert.Equal("ck_work_order_clock_extension_decision", r.noReason.ConstraintName);
        Assert.Equal("WW003", r.otherColumn.SqlState);
        Assert.Equal("ux_work_order_clock_extension_open", r.secondOpen.ConstraintName);
        Assert.Equal(1, r.approved);
        Assert.Equal("WW001", r.again.SqlState);
        Assert.Equal(1, r.openExt);
        Assert.Equal(1, r.openCorr);
        Assert.Equal("WW001", r.sealedExt.SqlState);
        Assert.Equal("WW001", r.sealedCorr.SqlState);
        Assert.Equal(1, r.withdrawAfterClose); // a pending request is still withdrawn after the close
    }

    [Fact] // Clocks 6.1: code is a lowercase slug, unique per org and immutable (WW003); retired needs who, when and why; retired is terminal (WW001, no Retired -> Active); the current version never goes down; a chain never points at itself; control: A may reuse B's code
    public async Task GivenTemplate_WhenChanged_ThenCodeImmutable_AndRetiredTerminal()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        await SeedAsync(a);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var badCode = await Isolated(c, InsertTemplate, TemplateArgs(b.OrgId, Guid.CreateVersion7(), "Leak-Repair"));
            var taken = await Isolated(c, InsertTemplate, TemplateArgs(b.OrgId, Guid.CreateVersion7(), "leak_repair_30"));
            var self = Guid.CreateVersion7();
            var selfChain = await Isolated(c, InsertTemplate, TemplateArgs(b.OrgId, self, Code(), self));
            var codeChange = await Isolated(c, "UPDATE app.clock_template SET code = 'leak_repair_31', row_version = row_version + 1 WHERE id = @t", ("t", s.Template));
            var down = await Isolated(c, "UPDATE app.clock_template SET current_version = 0, row_version = row_version + 1 WHERE id = @t", ("t", s.Template));
            var retireNoReason = await Isolated(c, "UPDATE app.clock_template SET state = 'retired', retired_at = now(), retired_by = @u, row_version = row_version + 1 WHERE id = @t",
                ("u", b.AdminId), ("t", s.Template));
            var retired = await Sql.ExecAsync(c, """
                UPDATE app.clock_template SET state = 'retired', retired_at = now(), retired_by = @u, retire_reason = 'Superseded by the 2027 rule', row_version = row_version + 1 WHERE id = @t
                """, ("u", b.AdminId), ("t", s.Template));
            var reactivate = await Isolated(c, """
                UPDATE app.clock_template SET state = 'active', retired_at = NULL, retired_by = NULL, retire_reason = NULL, row_version = row_version + 1 WHERE id = @t
                """, ("t", s.Template));
            var rename = await Isolated(c, "UPDATE app.clock_template SET name = 'Renamed', row_version = row_version + 1 WHERE id = @t", ("t", s.Template));
            return (badCode, taken, selfChain, codeChange, down, retireNoReason, retired, reactivate, rename);
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badCode.SqlState);
        Assert.Equal("uq_clock_template_code", r.taken.ConstraintName);
        Assert.Equal("ck_clock_template_next", r.selfChain.ConstraintName);
        Assert.Equal("WW003", r.codeChange.SqlState);
        Assert.Equal("WW001", r.down.SqlState); // the current version never goes down (the trigger answers before the column check)
        Assert.Equal("ck_clock_template_retired", r.retireNoReason.ConstraintName);
        Assert.Equal(1, r.retired);
        Assert.Equal("WW001", r.reactivate.SqlState);
        Assert.Equal("WW001", r.rename.SqlState);
        // A holds the same code in its own organization (seeded), so codes are unique per organization only
        Assert.Equal(1L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.clock_template WHERE code = 'leak_repair_30'")));
    }

    [Fact] // PLN-08: exclusion_kind only on a closed row; affects defaults to generation_and_capacity and is one of two; a retired row names who and is withdrawn (superseded_by_id = id); retired_by stays in the organization; control: a valid holiday inserts and retires
    public async Task GivenCalendarExclusionColumns_WhenWritten_ThenShapesEnforced()
    {
        var (a, b) = await OrgsAsync();
        await SeedAsync(b);
        var r = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var cal = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.business_calendar WHERE site_id = @s", ("s", b.S.Site2));
            if (cal == Guid.Empty)
            {
                cal = Guid.CreateVersion7();
                await Sql.ExecAsync(c, "INSERT INTO app.business_calendar (org_id, id, site_id, effective_from, created_by, updated_by) VALUES (@o, @id, @s, @from, @a, @a)",
                    ("o", b.OrgId), ("id", cal), ("s", b.S.Site2), ("from", Anchor), ("a", System));
            }

            const string Insert = """
                INSERT INTO app.business_calendar_exception (org_id, id, calendar_id, exception_date, kind, start_local, end_local, name, exclusion_kind, created_by, updated_by)
                VALUES (@o, @id, @cal, @d, @k, @st, @en, 'Founders day', @ek, @a, @a)
                """;
            (string, object?)[] Args(Guid id, string kind, string? ek, DateOnly d) =>
                [("o", b.OrgId), ("id", id), ("cal", cal), ("d", d), ("k", kind), ("st", kind == "extra_working_day" ? new TimeOnly(8, 0) : null),
                 ("en", kind == "extra_working_day" ? new TimeOnly(12, 0) : null), ("ek", ek), ("a", System)];
            var day = Anchor.AddDays(560);
            var holidayOnExtra = await Isolated(c, Insert, Args(Guid.CreateVersion7(), "extra_working_day", "holiday", day));
            var holiday = Guid.CreateVersion7();
            var ok = await Sql.ExecAsync(c, Insert, Args(holiday, "closed", "holiday", day));
            var affects = await Sql.ScalarAsync<string>(c, "SELECT affects FROM app.business_calendar_exception WHERE id = @id", ("id", holiday));
            var badAffects = await Isolated(c, "UPDATE app.business_calendar_exception SET affects = 'everything', row_version = row_version + 1 WHERE id = @id", ("id", holiday));
            var retiredNotWithdrawn = await Isolated(c, "UPDATE app.business_calendar_exception SET retired_at = now(), retired_by = @u, row_version = row_version + 1 WHERE id = @id",
                ("u", b.AdminId), ("id", holiday));
            var retiredByOfA = await Isolated(c, """
                UPDATE app.business_calendar_exception SET retired_at = now(), retired_by = @u, superseded_by_id = id, row_version = row_version + 1 WHERE id = @id
                """, ("u", a.AdminId), ("id", holiday));
            var retired = await Sql.ExecAsync(c, """
                UPDATE app.business_calendar_exception SET retired_at = now(), retired_by = @u, superseded_by_id = id, affects = 'capacity_only', row_version = row_version + 1 WHERE id = @id
                """, ("u", b.AdminId), ("id", holiday));
            var reentered = await Sql.ExecAsync(c, Insert, Args(Guid.CreateVersion7(), "closed", "shutdown", day)); // the retired row is no longer live
            return (holidayOnExtra, ok, affects, badAffects, retiredNotWithdrawn, retiredByOfA, retired, reentered);
        });
        Assert.Equal("ck_business_calendar_exception_exclusion_kind", r.holidayOnExtra.ConstraintName);
        Assert.Equal(1, r.ok);
        Assert.Equal("generation_and_capacity", r.affects);
        Assert.Equal(PostgresErrorCodes.CheckViolation, r.badAffects.SqlState);
        Assert.Equal("ck_business_calendar_exception_retired", r.retiredNotWithdrawn.ConstraintName);
        Assert.Equal("fk_business_calendar_exception_retired_by", r.retiredByOfA.ConstraintName);
        Assert.Equal(1, r.retired);
        Assert.Equal(1, r.reentered);
    }

    // ---------------------------------------------------------------- seed and EF mapping

    [Fact] // D25 / Clocks 13: the five record types are registered, never purged; extensions and corrections regulated, following work_order; versions follow clock_template; zone history follows site
    public async Task GivenSystemSeed_WhenReading_ThenRecordTypesRegistered()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "clock_template|app.clock_template|retired|false|false|-|-",
            "clock_template_version|app.clock_template_version|created|false|false|clock_template|template_id",
            "site_timezone_history|app.site_timezone_history|created|false|false|site|site_id",
            "work_order_clock_correction|app.work_order_clock_correction|created|true|false|work_order|work_order_id",
            "work_order_clock_extension|app.work_order_clock_extension|created|true|false|work_order|work_order_id",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.trigger_event || '|' || t.regulated || '|' || t.purge_supported || '|' || coalesce(p.code, '-') || '|' || coalesce(t.follows_column, '-')
            FROM rules.record_type t LEFT JOIN rules.record_type p ON p.id = t.follows_record_type_id
            WHERE t.code = ANY(@c) ORDER BY t.code COLLATE "C"
            """, ("c", AllTables)));
    }

    [Fact] // M046: the entities round-trip through the hand-written EF mapping (integer[], jsonb, date, the new work_order_clock and calendar columns); A's scope sees none of B's rows
    public async Task GivenEfScope_WhenReadingAndWritingM046Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        Guid template = Guid.CreateVersion7(), version = Guid.CreateVersion7(), history = Guid.CreateVersion7();
        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new ClockTemplate { OrgId = b.OrgId, Id = template, Code = Code(), Name = "EF probe template" });
            await db.SaveChangesAsync();
            db.Add(new ClockTemplateVersion
            {
                OrgId = b.OrgId, Id = version, TemplateId = template, Version = 1, Kind = "capped", Unit = "working_days", Length = Length, CapDays = 180,
                CapAnchor = "second_input", StartDayCounts = true, EndInclusive = false, Roll = "forward", EffectiveFrom = Anchor.AddDays(365),
                WarnLeadDays = [14, 7, 3, 1], PublishedBy = b.AdminId, Citation = "Customer rule 4.2",
            });
            db.Add(new SiteTimeZoneHistory
            {
                OrgId = b.OrgId, Id = history, SiteId = b.S.Site2, TzId = "Pacific/Chatham", PreviousTzId = "America/New_York",
                EffectiveFrom = NextInstant(), Reason = "EF probe", ChangedBy = b.AdminId, OpenClockCount = 2,
            });
            await db.SaveChangesAsync();
            return true;
        });

        var read = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var v = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleAsync(x => x.Id == version);
            var h = await db.Set<SiteTimeZoneHistory>().AsNoTracking().SingleAsync(x => x.Id == history);
            var clock = await db.Set<WorkOrderClock>().AsNoTracking().SingleAsync(x => x.Id == s.Clock);
            var ext = await db.Set<WorkOrderClockExtension>().AsNoTracking().SingleAsync(x => x.Id == s.Extension);
            var corr = await db.Set<WorkOrderClockCorrection>().AsNoTracking().SingleAsync(x => x.Id == s.Correction);
            var exclusions = await db.Set<BusinessCalendarException>().AsNoTracking().CountAsync(x => x.Affects == "generation_and_capacity" || x.Affects == "capacity_only");
            var published = v.PublishedAt > DateTimeOffset.UtcNow.AddMinutes(-10);
            return (v, h, clock, ext, corr, exclusions, published);
        });
        Assert.Equal(new[] { 14, 7, 3, 1 }, read.v.WarnLeadDays);
        Assert.Equal((180, "second_input", true, false, "forward"), (read.v.CapDays!.Value, read.v.CapAnchor, read.v.StartDayCounts, read.v.EndInclusive, read.v.Roll));
        Assert.Equal(Anchor.AddDays(365), read.v.EffectiveFrom);
        Assert.Null(read.v.EffectiveTo);
        Assert.True(read.published, "published_at takes the database default");
        Assert.Equal(("Pacific/Chatham", 2), (read.h.TzId, read.h.OpenClockCount!.Value));
        Assert.Equal(("deadline", "running", Due, "America/Chicago", 0, false), (read.clock.RuleType, read.clock.DeadlineStatus, read.clock.DueLocalDate!.Value, read.clock.SiteTzId, read.clock.LinkIndex, read.clock.Regulated));
        Assert.Equal((s.Template, 1, s.Version), (read.clock.ClockTemplateId!.Value, read.clock.ClockTemplateVersion!.Value, read.clock.ClockTemplateVersionId!.Value));
        Assert.Equal((s.Clock, b.TechId, NewDue), (read.ext.ClockId, read.ext.RequestedBy, read.ext.NewDueLocalDate));
        Assert.Contains("not counted", read.corr.Explanation, StringComparison.Ordinal);
        Assert.True(read.exclusions >= 0);

        Assert.Equal(0, await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<ClockTemplate>().CountAsync(x => x.Id == template) + await db.Set<ClockTemplateVersion>().CountAsync(x => x.Id == version)
                + await db.Set<SiteTimeZoneHistory>().CountAsync(x => x.Id == history) + await db.Set<WorkOrderClockExtension>().CountAsync(x => x.Id == s.Extension)
                + await db.Set<WorkOrderClockCorrection>().CountAsync(x => x.Id == s.Correction);
        }));
    }
}
