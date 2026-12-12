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
/// Run 3 round R2b, migration M034 (Database Engineer; R2b contract forks F33, F34, F37, F38; Functional Spec Requests v1
/// sections 4.1 and 14, Work Orders v1 sections 7.1 and 7.6). The five new tables at the database floor: as ww_app with
/// organization A's context, organization B's rows cannot be read, inserted or updated (PLT-10, Stack Rules section 2), each
/// refusal paired with a negative control proving the same probe reaches B's rows from B's own context. Also: RLS ENABLE +
/// FORCE, grants without DELETE (and without UPDATE on the category versions), the triggers; DELETE refused for ww_app (42501)
/// and by tg_reject_delete for every role (WW002); category versions append-only (WW001); foreign keys within one
/// organization (including the work request's new category keys); the deferred current-version pointer; the locked "Other";
/// the routing rule and requirement constraints; the work order source immutable (WW003); the starter category seeds
/// (provisioning and the release upgrade, idempotent); the EF mapping. Synthetic data only.
/// </summary>
public sealed class RequestCategoryIsolationTests(TestDatabase fx)
{
    private static readonly Guid System = SystemActor.Id;

    public static readonly string[] AllTables =
    [
        "request_category", "request_category_version", "request_routing_rule", "request_site_queue", "custom_field_type_requirement",
    ];

    private const string Fields = """[{"key":"q","label":"Question","type":"text","required":false,"options":[],"visibleToAnonymous":false}]""";

    private const string InsertTeam = "INSERT INTO app.team (org_id, id, name, site_id, created_by, updated_by) VALUES (@o, uuidv7(), @n, @site, @a, @a) RETURNING id";

    /// <summary>A category and its version 1 in one statement (the deferred pointer is satisfied at commit).</summary>
    private const string InsertCategoryWithVersion = """
        WITH c AS (
          INSERT INTO app.request_category (org_id, id, name, sort_order, created_by, updated_by) VALUES (@o, @c, @n, 5, @a, @a) RETURNING id)
        INSERT INTO app.request_category_version (org_id, id, category_id, version, fields, note, created_by, updated_by)
        SELECT @o, uuidv7(), c.id, 1, @f::jsonb, 'Isolation', @a, @a FROM c
        """;

    private const string InsertRule = """
        INSERT INTO app.request_routing_rule (org_id, id, site_id, category_id, location_id, team_id, created_by, updated_by)
        VALUES (@o, uuidv7(), @site, @cat, @loc, @team, @a, @a)
        """;

    private const string InsertQueue = "INSERT INTO app.request_site_queue (org_id, id, site_id, team_id, created_by, updated_by) VALUES (@o, uuidv7(), @site, @team, @a, @a)";

    private const string InsertRequirement = """
        INSERT INTO app.custom_field_type_requirement (org_id, id, definition_id, type_value_id, required_at, active, created_by, updated_by)
        VALUES (@o, uuidv7(), @d, @t, @at, @act, @a, @a)
        """;

    private const string InsertSignedIn = """
        INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, category_id, category_form_version, description,
                                      submitted_description, requester_kind, requester_user_id, submitted_at, created_by, updated_by)
        VALUES (@o, uuidv7(), upper(substr(md5(random()::text), 1, 8)), 'new', 'signed_in', @site, @loc, @cat, @ver, 'Door sticks', 'Door sticks',
                'user', @u, now(), @a, @a)
        """;

    private const string TypeValue = """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'
        """;

    private const string PriorityValue = """
        SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
        WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine'
        """;

    private sealed record Org(ApprovalOrg O, R4Assets.Structure S)
    {
        public Guid OrgId => O.Org.OrgId;
        public Guid SiteId => O.Org.SiteId;
    }

    /// <summary>One committed row in every M034 table of the organization (and the team, field and type value they need).</summary>
    private sealed record Seeded(Guid Team, Guid Category, Guid VersionId, Guid Rule, Guid Queue, Guid Definition, Guid TypeValue, Guid Requirement);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Org> Orgs = [];
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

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

    private async Task<(Org A, Org B)> OrgsAsync() => (await OrgAsync("m034-iso-a"), await OrgAsync("m034-iso-b"));

    private Task<Guid> NewTeamAsync(Org o, Guid? site = null) =>
        fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, InsertTeam, ("o", o.OrgId), ("n", "Iso crew " + Suffix()), ("site", site ?? o.SiteId), ("a", System)), commit: true);

    private async Task<Guid> NewCategoryAsync(Org o, string? name = null)
    {
        var id = Guid.CreateVersion7();
        await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, InsertCategoryWithVersion, ("o", o.OrgId), ("c", id), ("n", name ?? "Iso category " + Suffix()), ("f", Fields), ("a", System)), commit: true);
        return id;
    }

    private Task<Guid> NewDefinitionAsync(Org o) => fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, """
        INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by)
        VALUES (@o, uuidv7(), 'work_order', @l, 'text', @a, @a) RETURNING id
        """, ("o", o.OrgId), ("l", "Iso field " + Suffix()), ("a", System)), commit: true);

    /// <summary>The organization's committed rows in every M034 table (once per organization).</summary>
    private async Task<Seeded> SeedAsync(Org o)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(o.O.Org.Code, out var s)) return s;
            var team = await NewTeamAsync(o);
            var category = await NewCategoryAsync(o);
            var version = await fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.request_category_version WHERE category_id = @c AND version = 1", ("c", category)));
            var definition = await NewDefinitionAsync(o);
            var type = await fx.AsAppAsync(o.OrgId, c => Sql.ScalarAsync<Guid>(c, TypeValue));
            var (rule, queue, requirement) = await fx.AsAppAsync(o.OrgId, async c =>
            {
                var r = await Sql.ScalarAsync<Guid>(c, InsertRule + " RETURNING id", ("o", o.OrgId), ("site", o.SiteId), ("cat", category), ("loc", o.S.Room1), ("team", team), ("a", System));
                var q = await Sql.ScalarAsync<Guid>(c, InsertQueue + " RETURNING id", ("o", o.OrgId), ("site", o.SiteId), ("team", team), ("a", System));
                var req = await Sql.ScalarAsync<Guid>(c, InsertRequirement + " RETURNING id", ("o", o.OrgId), ("d", definition), ("t", type), ("at", "create"), ("act", true), ("a", System));
                return (r, q, req);
            }, commit: true);
            s = new Seeded(team, category, version, rule, queue, definition, type, requirement);
            Seeds[o.O.Org.Code] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The insert of one fresh row of the table for organization <paramref name="o"/> that its own context accepts (never committed).</summary>
    private async Task<(string Sql, (string, object?)[] Args)> InsertForAsync(string table, Org o)
    {
        var s = await SeedAsync(o);
        return table switch
        {
            // the deferred current-version pointer is never checked: the probe is rolled back
            "request_category" => ("INSERT INTO app.request_category (org_id, id, name, created_by, updated_by) VALUES (@o, uuidv7(), @n, @a, @a)",
                [("o", o.OrgId), ("n", "Probe " + Suffix()), ("a", System)]),
            "request_category_version" => ("""
                INSERT INTO app.request_category_version (org_id, id, category_id, version, fields, created_by, updated_by)
                VALUES (@o, uuidv7(), @c, 2, '[]'::jsonb, @a, @a)
                """, [("o", o.OrgId), ("c", s.Category), ("a", System)]),
            "request_routing_rule" => (InsertRule, [("o", o.OrgId), ("site", o.SiteId), ("cat", s.Category), ("loc", o.S.Room2), ("team", s.Team), ("a", System)]),
            "request_site_queue" => (InsertQueue, [("o", o.OrgId), ("site", o.S.Site2), ("team", s.Team), ("a", System)]),
            "custom_field_type_requirement" => (InsertRequirement, [("o", o.OrgId), ("d", s.Definition), ("t", s.TypeValue), ("at", "start"), ("act", false), ("a", System)]),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
    }

    public static TheoryData<string> Tables => [.. AllTables];

    public static TheoryData<string, string> Updates => new()
    {
        { "request_category", "UPDATE app.request_category SET sort_order = sort_order + 1, row_version = row_version + 1 WHERE org_id = @t" },
        { "request_routing_rule", "UPDATE app.request_routing_rule SET team_id = team_id, row_version = row_version + 1 WHERE org_id = @t" },
        { "request_site_queue", "UPDATE app.request_site_queue SET team_id = team_id, row_version = row_version + 1 WHERE org_id = @t" },
        { "custom_field_type_requirement", "UPDATE app.custom_field_type_requirement SET required_at = 'closeout', row_version = row_version + 1 WHERE org_id = @t" },
    };

    // ---------------------------------------------------------------- read

    [Theory] // PLT-10 AC1: A's context reads none of B's rows (by org and by id), no context reads nothing; control: B's own context reads them
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenReadingOrgBRows_ThenNone_AndContextBSeesThem(string table)
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var byOrg = $"SELECT count(*) FROM app.{table} WHERE org_id = @b";
        var byId = $"SELECT count(*) FROM app.{table} WHERE id = ANY(@ids)";
        Guid[] ids = [s.Category, s.VersionId, s.Rule, s.Queue, s.Requirement];

        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));

        // negative control: the identical probes find B's rows from B's own context (the zeros above are RLS, not a bad probe)
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.OrgId))) > 0, $"B must see its own {table} rows");
        Assert.Equal(1L, await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, byId, ("ids", ids))));
    }

    // ---------------------------------------------------------------- insert

    [Theory] // PLT-10 AC1: a row for B inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context passes (rolled back)
    [MemberData(nameof(Tables))]
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBPassesThePolicy(string table)
    {
        var (a, b) = await OrgsAsync();
        var (sql, args) = await InsertForAsync(table, b);

        var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, sql, args))); // rolled back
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

    // ---------------------------------------------------------------- versions append-only

    [Fact] // F33 / WRQ-11 AC4: a stored form version is never changed: ww_app has no UPDATE even on its own rows (42501) and tg_reject_update stops every role (WW001); control: the next version inserts
    public async Task GivenOwnCategoryVersion_WhenUpdated_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        const string Update = "UPDATE app.request_category_version SET fields = '[]'::jsonb, row_version = row_version + 1 WHERE id = @id";

        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, Update, ("id", s.VersionId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("WW001", (await Sql.RaisesAsync(super, Update, ("id", s.VersionId))).SqlState);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.request_category_version WHERE id = @id AND jsonb_array_length(fields) = 1", ("id", s.VersionId)));

        // control (rolled back): the next version and the pointer move together
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "INSERT INTO app.request_category_version (org_id, id, category_id, version, fields, created_by, updated_by) VALUES (@o, uuidv7(), @c, 2, '[]'::jsonb, @a, @a)",
                ("o", b.OrgId), ("c", s.Category), ("a", System));
            var moved = await Sql.ExecAsync(c, "UPDATE app.request_category SET current_version = 2, row_version = row_version + 1 WHERE id = @c", ("c", s.Category));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return moved;
        }));
    }

    // ---------------------------------------------------------------- foreign keys within one organization

    [Fact] // M034: every foreign key carries org_id: A's rows cannot point at B's team, category, site, location, field or type value, nor A's request at B's category (23503); controls: A's own ids insert
    public async Task GivenContextA_WhenRowReferencesOrgBIds_ThenForeignKeyRefuses()
    {
        var (a, b) = await OrgsAsync();
        var bs = await SeedAsync(b);
        var aSeed = await SeedAsync(a);

        async Task Refused(string constraint, string sql, params (string, object?)[] args)
        {
            var ex = await fx.AsAppAsync(a.OrgId, c => Sql.RaisesAsync(c, sql, args));
            Assert.True(ex.SqlState == PostgresErrorCodes.ForeignKeyViolation && ex.ConstraintName == constraint,
                $"{constraint}: expected 23503, got {ex.SqlState} {ex.ConstraintName} {ex.MessageText}");
        }

        await Refused("fk_request_category_default_team_id",
            "INSERT INTO app.request_category (org_id, id, name, default_team_id, created_by, updated_by) VALUES (@o, uuidv7(), @n, @t, @a, @a)",
            ("o", a.OrgId), ("n", "B team " + Suffix()), ("t", bs.Team), ("a", System));
        await Refused("fk_request_category_version_category_id",
            "INSERT INTO app.request_category_version (org_id, id, category_id, version, created_by, updated_by) VALUES (@o, uuidv7(), @c, 9, @a, @a)",
            ("o", a.OrgId), ("c", bs.Category), ("a", System));

        (string, object?)[] Rule(Guid site, Guid? cat, Guid? loc, Guid team) => [("o", a.OrgId), ("site", site), ("cat", cat), ("loc", loc), ("team", team), ("a", System)];
        await Refused("fk_request_routing_rule_site_id", InsertRule, Rule(b.SiteId, aSeed.Category, null, aSeed.Team));
        await Refused("fk_request_routing_rule_category_id", InsertRule, Rule(a.SiteId, bs.Category, null, aSeed.Team));
        await Refused("fk_request_routing_rule_location_id", InsertRule, Rule(a.SiteId, null, b.S.Room1, aSeed.Team));
        await Refused("fk_request_routing_rule_team_id", InsertRule, Rule(a.SiteId, null, a.S.Room2, bs.Team));

        await Refused("fk_request_site_queue_site_id", InsertQueue, ("o", a.OrgId), ("site", b.S.Site2), ("team", aSeed.Team), ("a", System));
        await Refused("fk_request_site_queue_team_id", InsertQueue, ("o", a.OrgId), ("site", a.S.Site2), ("team", bs.Team), ("a", System));

        await Refused("fk_custom_field_type_requirement_definition_id", InsertRequirement,
            ("o", a.OrgId), ("d", bs.Definition), ("t", aSeed.TypeValue), ("at", "start"), ("act", false), ("a", System));
        await Refused("fk_custom_field_type_requirement_type_value_id", InsertRequirement,
            ("o", a.OrgId), ("d", aSeed.Definition), ("t", bs.TypeValue), ("at", "start"), ("act", false), ("a", System));

        (string, object?)[] Request(Guid? cat, int? ver) => [("o", a.OrgId), ("site", a.SiteId), ("loc", a.S.Room1), ("cat", cat), ("ver", ver), ("u", a.O.Org.AdminId), ("a", System)];
        await Refused("fk_work_request_category_id", InsertSignedIn, Request(bs.Category, 1));

        // controls (rolled back): A's own ids insert
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertRule, Rule(a.SiteId, aSeed.Category, a.S.Room2, aSeed.Team))));
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertQueue, ("o", a.OrgId), ("site", a.S.Site2), ("team", aSeed.Team), ("a", System))));
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertRequirement,
            ("o", a.OrgId), ("d", aSeed.Definition), ("t", aSeed.TypeValue), ("at", "start"), ("act", false), ("a", System))));
        Assert.Equal(1, await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, InsertSignedIn, Request(aSeed.Category, 1))));
    }

    // ---------------------------------------------------------------- category version keys of a request

    [Fact] // F33 / WRQ-11 AC4: a request names a category together with a version of that category (ck_work_request_category_version, fk_work_request_category_version); control: both null or a real pair insert
    public async Task GivenRequest_WhenCategoryAndVersionDisagree_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var other = await NewCategoryAsync(b);
        (string, object?)[] Args(Guid? cat, int? ver) => [("o", b.OrgId), ("site", b.SiteId), ("loc", b.S.Room1), ("cat", cat), ("ver", ver), ("u", b.O.Org.AdminId), ("a", System)];

        var noVersion = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn, Args(s.Category, null)));
        Assert.Equal("ck_work_request_category_version", noVersion.ConstraintName);
        var noCategory = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, InsertSignedIn, Args(null, 1)));
        Assert.Equal("ck_work_request_category_version", noCategory.ConstraintName);
        var unknownVersion = await fx.AsAppAsync(b.OrgId, async c => // the version key is deferred: checked at commit
        {
            await Sql.ExecAsync(c, InsertSignedIn, Args(s.Category, 7));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_work_request_category_version", unknownVersion.ConstraintName);
        var otherVersion = await fx.AsAppAsync(b.OrgId, async c => // version 2 of another category does not make version 2 of this one
        {
            await Sql.ExecAsync(c, "INSERT INTO app.request_category_version (org_id, id, category_id, version, created_by, updated_by) VALUES (@o, uuidv7(), @c, 2, @a, @a)",
                ("o", b.OrgId), ("c", other), ("a", System));
            await Sql.ExecAsync(c, InsertSignedIn, Args(s.Category, 2));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_work_request_category_version", otherVersion.ConstraintName);

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c, InsertSignedIn, Args(null, null))));
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            var n = await Sql.ExecAsync(c, InsertSignedIn, Args(other, 1));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return n;
        }));
    }

    // ---------------------------------------------------------------- deferred current-version pointer

    [Fact] // F33: a category's current_version names one of its own versions, checked at commit: a category without that version cannot commit; control: category and version 1 in one transaction commit
    public async Task GivenCategory_WhenCommittedWithoutItsVersion_ThenPointerKeyRefuses()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);

        var alone = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "INSERT INTO app.request_category (org_id, id, name, created_by, updated_by) VALUES (@o, uuidv7(), @n, @a, @a)", ("o", b.OrgId), ("n", "Alone " + Suffix()), ("a", System));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_request_category_current_version", alone.ConstraintName);

        // the pointer cannot name a version the category does not have (another category's version 1 does not count)
        var ahead = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.request_category SET current_version = 3, row_version = row_version + 1 WHERE id = @c", ("c", s.Category));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("fk_request_category_current_version", ahead.ConstraintName);

        var id = await NewCategoryAsync(b); // committed
        Assert.Equal(1L, await fx.CountAsync(b.OrgId, "SELECT count(*) FROM app.request_category c JOIN app.request_category_version v ON v.category_id = c.id AND v.version = c.current_version WHERE c.id = @c", ("c", id)));
    }

    // ---------------------------------------------------------------- table rules

    [Fact] // F33, F34, F38 constraints: the locked "Other" stays active and keeps its code; active names unique; a rule needs a category or a location, one active rule per match, retired_at with inactive; one queue per site; requiredAt create|start|closeout
    public async Task GivenM034Rules_WhenViolated_ThenRefused_AndControlsPass()
    {
        var (_, b) = await OrgsAsync();
        var s = await SeedAsync(b);

        async Task<PostgresException> Raises(string sql, params (string, object?)[] args) => await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, sql, args));

        // the starter "Other" (provisioning): cannot be made inactive, its system code cannot change
        var other = await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.request_category WHERE system_code = 'other'"));
        Assert.Equal("ck_request_category_system_active",
            (await Raises("UPDATE app.request_category SET active = false, row_version = row_version + 1 WHERE id = @c", ("c", other))).ConstraintName);
        Assert.Equal("WW003", (await Raises("UPDATE app.request_category SET system_code = NULL, row_version = row_version + 1 WHERE id = @c", ("c", other))).SqlState);
        Assert.Equal("ux_request_category_system_code", (await Raises(
            "INSERT INTO app.request_category (org_id, id, name, system_code, created_by, updated_by) VALUES (@o, uuidv7(), @n, 'other', @a, @a)",
            ("o", b.OrgId), ("n", "Second other " + Suffix()), ("a", System))).ConstraintName);

        // active names unique, case and outer spaces ignored; a retired one frees the name (control)
        var name = await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.request_category WHERE id = @c", ("c", s.Category)));
        Assert.Equal("ux_request_category_name_active", (await Raises(
            "INSERT INTO app.request_category (org_id, id, name, created_by, updated_by) VALUES (@o, uuidv7(), @n, @a, @a)",
            ("o", b.OrgId), ("n", "  " + name.ToUpperInvariant() + " "), ("a", System))).ConstraintName);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, c => Sql.ExecAsync(c,
            "INSERT INTO app.request_category (org_id, id, name, active, created_by, updated_by) VALUES (@o, uuidv7(), @n, false, @a, @a)",
            ("o", b.OrgId), ("n", name), ("a", System))));

        // routing rules
        Assert.Equal("ck_request_routing_rule_match", (await Raises(InsertRule, ("o", b.OrgId), ("site", b.SiteId), ("cat", null), ("loc", null), ("team", s.Team), ("a", System))).ConstraintName);
        Assert.Equal("ux_request_routing_rule_active", (await Raises(InsertRule, ("o", b.OrgId), ("site", b.SiteId), ("cat", s.Category), ("loc", b.S.Room1), ("team", s.Team), ("a", System))).ConstraintName);
        var locOnly = await fx.AsAppAsync(b.OrgId, async c =>
        {
            await Sql.ExecAsync(c, InsertRule, ("o", b.OrgId), ("site", b.SiteId), ("cat", null), ("loc", b.S.Room2), ("team", s.Team), ("a", System));
            return await Sql.RaisesAsync(c, InsertRule, ("o", b.OrgId), ("site", b.SiteId), ("cat", null), ("loc", b.S.Room2), ("team", s.Team), ("a", System));
        });
        Assert.Equal("ux_request_routing_rule_active", locOnly.ConstraintName); // NULLS NOT DISTINCT
        Assert.Equal("ck_request_routing_rule_retired", (await Raises("UPDATE app.request_routing_rule SET active = false, row_version = row_version + 1 WHERE id = @r", ("r", s.Rule))).ConstraintName);
        Assert.Equal("WW003", (await Raises("UPDATE app.request_routing_rule SET site_id = @s, row_version = row_version + 1 WHERE id = @r", ("s", b.S.Site2), ("r", s.Rule))).SqlState);
        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c => // control (rolled back): retire, then the same match may be added again
        {
            await Sql.ExecAsync(c, "UPDATE app.request_routing_rule SET active = false, retired_at = now(), row_version = row_version + 1 WHERE id = @r", ("r", s.Rule));
            return await Sql.ExecAsync(c, InsertRule, ("o", b.OrgId), ("site", b.SiteId), ("cat", s.Category), ("loc", b.S.Room1), ("team", s.Team), ("a", System));
        }));

        // site queue: one per site
        Assert.Equal("uq_request_site_queue_site", (await Raises(InsertQueue, ("o", b.OrgId), ("site", b.SiteId), ("team", s.Team), ("a", System))).ConstraintName);

        // custom field requirement: one active per (field, type); requiredAt create|start|closeout, default closeout
        Assert.Equal("ux_custom_field_type_requirement_active", (await Raises(InsertRequirement,
            ("o", b.OrgId), ("d", s.Definition), ("t", s.TypeValue), ("at", "start"), ("act", true), ("a", System))).ConstraintName);
        Assert.Equal("custom_field_type_requirement_required_at_check", (await Raises(InsertRequirement,
            ("o", b.OrgId), ("d", s.Definition), ("t", s.TypeValue), ("at", "assign"), ("act", false), ("a", System))).ConstraintName);
        Assert.Equal("closeout", await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<string>(c, """
            INSERT INTO app.custom_field_type_requirement (org_id, id, definition_id, type_value_id, active, created_by, updated_by)
            VALUES (@o, uuidv7(), @d, @t, false, @a, @a) RETURNING required_at
            """, ("o", b.OrgId), ("d", s.Definition), ("t", s.TypeValue), ("a", System))));
    }

    // ---------------------------------------------------------------- work order source (F37)

    [Fact] // F37 / WOM-01 AC3: the work order's source is immutable (tg_immutable_keys re-created by M034 with source; WW003); control: another column of the same order changes
    public async Task GivenWorkOrder_WhenSourceChanged_ThenImmutableKeyRefuses()
    {
        var (_, b) = await OrgsAsync();
        const string Order = """
            INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, source, created_by, updated_by)
            VALUES (@o, @w, 'SRC-' || substr(md5(random()::text), 1, 10), 'Source probe', @site, @loc, (TYPE), 'breakdown', (PRIO),
                    substr(md5(random()::text), 1, 12), 'manual', @a, @a)
            """;
        var sql = Order.Replace("(TYPE)", "(" + TypeValue + ")", StringComparison.Ordinal).Replace("(PRIO)", "(" + PriorityValue + ")", StringComparison.Ordinal);
        (string, object?)[] Args(Guid w) => [("o", b.OrgId), ("w", w), ("site", b.SiteId), ("loc", b.S.Room1), ("a", System)];

        var ex = await fx.AsAppAsync(b.OrgId, async c =>
        {
            var w = Guid.CreateVersion7();
            await Sql.ExecAsync(c, sql, Args(w));
            return await Sql.RaisesAsync(c, "UPDATE app.work_order SET source = 'request', row_version = row_version + 1 WHERE id = @w", ("w", w));
        });
        Assert.True(ex.SqlState == "WW003" && ex.MessageText.Contains("source", StringComparison.Ordinal), $"expected WW003 on source, got {ex.SqlState} {ex.MessageText}");

        Assert.Equal(1, await fx.AsAppAsync(b.OrgId, async c =>
        {
            var w = Guid.CreateVersion7();
            await Sql.ExecAsync(c, sql, Args(w));
            return await Sql.ExecAsync(c, "UPDATE app.work_order SET title = 'Renamed probe', row_version = row_version + 1 WHERE id = @w", ("w", w));
        }));

        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var args = await Sql.ScalarAsync<string>(owner, "SELECT encode(tgargs, 'escape') FROM pg_trigger WHERE tgrelid = 'app.work_order'::regclass AND tgname = 'tg_immutable_keys'");
        // disclosed Database Engineer edit (Run 3 R4a, M037 adds work_order_template_id to the list): the immutable keys include
        // source and the earlier keys; later migrations may add more
        var keys = args.Split("\\000", StringSplitOptions.RemoveEmptyEntries);
        foreach (var k in new[] { "number", "qr_code", "source", "created_at", "created_by" }) Assert.Contains(k, keys);
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M034: every table ENABLE + FORCE RLS with ww_tenant_isolation; ww_app SELECT/INSERT/UPDATE (versions SELECT/INSERT), never DELETE or TRUNCATE; the triggers; PK (org_id, id); UUIDv7 ids; nothing for PUBLIC or ww_operator
    public async Task GivenM034_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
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
            $"custom_field_type_requirement|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            $"request_category|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            $"request_category_version|True|True|ww_tenant_isolation:ww_app|True|True|False|False|False|{Base},tg_reject_update",
            $"request_routing_rule|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
            $"request_site_queue|True|True|ww_tenant_isolation:ww_app|True|True|True|False|False|{Base}",
        ], rows);

        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = ANY(@t)
            """, ("t", AllTables)));
        var pks = await Sql.RowsAsync(owner, """
            SELECT conrelid::regclass::text || ':' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'p' AND conrelid = ANY(SELECT ('app.' || t)::regclass FROM unnest(@t::text[]) t) ORDER BY 1
            """, ("t", AllTables));
        Assert.Equal(AllTables.Order(StringComparer.Ordinal).Select(t => $"app.{t}:PRIMARY KEY (org_id, id)"), pks.Order(StringComparer.Ordinal));

        // the request's routing_reason is additive and nullable
        Assert.Equal("text|YES", (await Sql.RowsAsync(owner,
            "SELECT data_type || '|' || is_nullable FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'work_request' AND column_name = 'routing_reason'")).Single());

        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c,
            "INSERT INTO app.request_category (org_id, id, name, created_by, updated_by) VALUES (@o, gen_random_uuid(), @n, @a, @a)", ("o", b.OrgId), ("n", "V4 " + Suffix()), ("a", System)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    // ---------------------------------------------------------------- no delete

    [Theory] // M034: ww_app cannot DELETE even its own rows (42501); a role that bypasses RLS is stopped by tg_reject_delete (WW002); control: the rows are there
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

    // ---------------------------------------------------------------- starter seeds (F33)

    [Fact] // F33: provisioning gives the six starters once, each active with version 1 and "Other" locked; the release upgrade adds nothing more and never re-adds a renamed starter
    public async Task GivenOrganization_WhenProvisionedAndUpgraded_ThenSixStartersOnce()
    {
        var o = await OrgAsync("m034-seed");
        string[] starters = ["Electrical", "Plumbing or leak", "Heating and cooling", "Equipment fault", "Building or structure", "Other"];
        const string Starters = """
            SELECT c.name || '|' || coalesce(c.system_code, '-') || '|' || c.active || '|' || c.current_version || '|' || v.version || '|' || jsonb_array_length(v.fields)
            FROM app.request_category c JOIN app.request_category_version v ON v.category_id = c.id
            WHERE c.name = ANY(@n) ORDER BY c.sort_order
            """;
        Assert.Equal(
        [
            "Electrical|-|true|1|1|0", "Plumbing or leak|-|true|1|1|0", "Heating and cooling|-|true|1|1|0", "Equipment fault|-|true|1|1|0",
            "Building or structure|-|true|1|1|0", "Other|other|true|1|1|0",
        ], await fx.AsAppAsync(o.OrgId, c => Sql.RowsAsync(c, Starters, ("n", starters))));

        // the organization renames a starter; the release upgrade (existing organizations) adds nothing and does not re-add it
        await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, "UPDATE app.request_category SET name = 'Electric power', row_version = row_version + 1 WHERE name = 'Electrical'"), commit: true);
        var before = await fx.CountAsync(o.OrgId, "SELECT count(*) FROM app.request_category");
        await fx.RunAsync(o.OrgId, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());
        Assert.Equal(before, await fx.CountAsync(o.OrgId, "SELECT count(*) FROM app.request_category"));
        Assert.Equal(0L, await fx.CountAsync(o.OrgId, "SELECT count(*) FROM app.request_category WHERE name = 'Electrical'"));
        Assert.Equal(1L, await fx.CountAsync(o.OrgId, "SELECT count(*) FROM app.request_category WHERE system_code = 'other'"));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M034: the five entities round-trip through the hand-written EF mapping (category and version 1 in one SaveChanges, the deferred pointer checked at commit) and a request keeps its category, version and routing reason; A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingM034Rows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, b) = await OrgsAsync();
        var s = await SeedAsync(b);
        var definition = await NewDefinitionAsync(b);
        Guid categoryId = Guid.CreateVersion7(), ruleId = Guid.CreateVersion7(), requirementId = Guid.CreateVersion7(), requestId = Guid.CreateVersion7();
        var name = "EF category " + Suffix();

        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<RequestCategory>().Add(new RequestCategory { OrgId = b.OrgId, Id = categoryId, Name = name, DefaultTeamId = s.Team, SortOrder = 70 });
            db.Set<RequestCategoryVersion>().Add(new RequestCategoryVersion { OrgId = b.OrgId, Id = Guid.CreateVersion7(), CategoryId = categoryId, Version = 1, Fields = Fields, Note = "First form" });
            db.Set<RequestRoutingRule>().Add(new RequestRoutingRule { OrgId = b.OrgId, Id = ruleId, SiteId = b.S.Site2, CategoryId = categoryId, TeamId = s.Team });
            db.Set<CustomFieldTypeRequirement>().Add(new CustomFieldTypeRequirement { OrgId = b.OrgId, Id = requirementId, DefinitionId = definition, TypeValueId = s.TypeValue });
            await db.SaveChangesAsync();
            return true;
        });

        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<WorkRequest>().Add(new WorkRequest
            {
                OrgId = b.OrgId, Id = requestId, ReferenceCode = "EF" + Suffix()[..6].ToUpperInvariant(), Status = "new", Source = "signed_in", SiteId = b.SiteId,
                LocationId = b.S.Room1, CategoryId = categoryId, CategoryFormVersion = 1, CustomValues = """{"q":"yes"}""", Description = "Fan noise",
                SubmittedDescription = "Fan noise", RequesterKind = "user", RequesterUserId = b.O.Org.AdminId, SubmittedAt = DateTimeOffset.UtcNow,
                RoutedTeamId = s.Team, RoutingReason = "rule: category",
            });
            await db.SaveChangesAsync();
            return true;
        });

        await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var q = await db.Set<RequestSiteQueue>().SingleAsync(x => x.Id == s.Queue);
            q.TeamId = s.Team;
            var r = await db.Set<RequestRoutingRule>().SingleAsync(x => x.Id == ruleId);
            r.Active = false;
            r.RetiredAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return true;
        });

        var (category, version, rule, requirement, request, queue) = await fx.RunAsync(b.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<RequestCategory>().AsNoTracking().SingleAsync(x => x.Id == categoryId),
                await db.Set<RequestCategoryVersion>().AsNoTracking().SingleAsync(x => x.CategoryId == categoryId),
                await db.Set<RequestRoutingRule>().AsNoTracking().SingleAsync(x => x.Id == ruleId),
                await db.Set<CustomFieldTypeRequirement>().AsNoTracking().SingleAsync(x => x.Id == requirementId),
                await db.Set<WorkRequest>().AsNoTracking().SingleAsync(x => x.Id == requestId),
                await db.Set<RequestSiteQueue>().AsNoTracking().SingleAsync(x => x.Id == s.Queue));
        });
        Assert.Equal(name, category.Name);
        Assert.True(category.Active);
        Assert.Null(category.SystemCode);
        Assert.Equal(1, category.CurrentVersion);
        Assert.Equal(s.Team, category.DefaultTeamId);
        Assert.Equal(70, category.SortOrder);
        Assert.Equal(1, version.Version);
        Assert.Contains("\"visibleToAnonymous\"", version.Fields, StringComparison.Ordinal);
        Assert.Equal("First form", version.Note);
        Assert.False(rule.Active);
        Assert.NotNull(rule.RetiredAt);
        Assert.Null(rule.LocationId);
        Assert.Equal(2, rule.RowVersion);
        Assert.Equal("closeout", requirement.RequiredAt);
        Assert.True(requirement.Active);
        Assert.Equal(categoryId, request.CategoryId);
        Assert.Equal(1, request.CategoryFormVersion);
        Assert.Equal("rule: category", request.RoutingReason);
        Assert.Equal(s.Team, request.RoutedTeamId);
        Assert.Equal(s.Team, queue.TeamId);

        var fromA = await fx.RunAsync(a.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Set<RequestCategory>().AsNoTracking().CountAsync(x => x.Id == categoryId || x.Id == s.Category)
                + await db.Set<RequestCategoryVersion>().AsNoTracking().CountAsync(x => x.CategoryId == categoryId)
                + await db.Set<RequestRoutingRule>().AsNoTracking().CountAsync(x => x.Id == ruleId || x.Id == s.Rule)
                + await db.Set<RequestSiteQueue>().AsNoTracking().CountAsync(x => x.Id == s.Queue)
                + await db.Set<CustomFieldTypeRequirement>().AsNoTracking().CountAsync(x => x.Id == requirementId || x.Id == s.Requirement);
        });
        Assert.Equal(0, fromA);
    }
}
