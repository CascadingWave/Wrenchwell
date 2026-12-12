using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run4.R8;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 round R8, migration M056_Projects.sql (Functional Spec Projects v1 sections 3.1, 5, 13 E1; fork K147), at the database floor, following
/// the R7IsolationTests precedent (a NEW list; earlier lists untouched), for app.project and the new app.work_order.project_id key: as ww_app with
/// organization A's context, B's projects cannot be read, inserted or updated, each refusal paired with a negative control from the owner's
/// context; fk_work_order_project_id keeps membership inside the organization (23503; control: A's own project passes the key); every key of
/// app.project and fk_work_order_project_id leads with org_id; DELETE is refused (ww_app 42501, no DELETE grant; tg_reject_delete WW002 for a role
/// that bypasses RLS); the catalog (FORCE RLS, grants, primary key); and the floor rules M056 states (Closed is terminal, K147 parent rule,
/// a Closed project takes no new member). Names are the ones on disk in M056. Probe rows are COPIES of a seeded Draft project (new id, code and
/// name). Synthetic data only; every probe write is rolled back.
/// </summary>
public sealed class R8IsolationTests(TestDatabase fx)
{
    private sealed record Seeded(R2Pm.Ctx C, Guid Draft, Guid Active, Guid Closed, Guid Member, Guid Free)
    {
        public Guid Org => C.Org;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seeded> Seeds = [];

    private async Task<Seeded> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeds.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            var draft = await ProjectAsync(c, activate: false);
            var active = await ProjectAsync(c);
            var member = await ApprovedAsync(c);
            await LinkOkAsync(c.Admin, active, member);
            var closed = await ProjectAsync(c);
            await TransitionOkAsync(c.Admin, closed, "closed");
            var s = new Seeded(c, draft, active, closed, member, await ApprovedAsync(c));
            Seeds[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seeded A, Seeded B)> OrgsAsync() => (await SeedAsync("m056-iso-a"), await SeedAsync("m056-iso-b"));

    private async Task<JsonObject> RowAsync(Guid id)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return (JsonNode.Parse(await Sql.ScalarAsync<string>(super, "SELECT to_jsonb(t)::text FROM app.project t WHERE id = @id", ("id", id))) as JsonObject)!;
    }

    private async Task<string> InsertSqlAsync()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'project' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """);
        Assert.NotEmpty(cols); // detector control: the table exists
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.project ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.project, @j::jsonb)";
    }

    /// <summary>A probe copy of a Draft project: new id, code and name (the live-name index and the code key never collide).</summary>
    private static string Copy(JsonObject row)
    {
        var o = (JsonNode.Parse(row.ToJsonString()) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        o["code"] = $"PRJ-{Random.Shared.Next(5000, 9999)}";
        o["name"] = $"Probe {Guid.NewGuid():N}"[..20];
        return o.ToJsonString();
    }

    private static async Task<PostgresException?> TryAsync(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        try
        {
            await Sql.ExecAsync(c, sql, args);
            await Sql.ExecAsync(c, "RELEASE SAVEPOINT probe");
            return null;
        }
        catch (PostgresException ex)
        {
            await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
            return ex;
        }
    }

    // ---------------------------------------------------------------- cross-organization read, insert, update

    [Fact] // tenant isolation (E1): A's context reads none of B's projects (by org, by id), no context reads nothing; control: B's own context reads them
    public async Task GivenContextA_WhenReadingOrgBProjects_ThenNone_AndContextBSeesThem()
    {
        var (a, b) = await OrgsAsync();
        const string byOrg = "SELECT count(*) FROM app.project WHERE org_id = @b";
        const string byId = "SELECT count(*) FROM app.project WHERE id = @id";

        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, byId, ("id", b.Active))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.project")));
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE project_id = @p", ("p", b.Active))));

        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, byOrg, ("b", b.Org))) >= 3, "B sees its own projects");
        Assert.Equal(1L, await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, byId, ("id", b.Active))));
        Assert.Equal(1L, await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE project_id = @p", ("p", b.Active))));
    }

    [Fact] // tenant isolation: a copy of B's Draft project inserted under A's context raises 42501 (policy WITH CHECK); control: the identical insert under B's context is not refused by the policy
    public async Task GivenContextA_WhenInsertingProjectForOrgB_ThenRaises42501_AndOwnerContextIsNotRefusedByPolicy()
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync();
        var json = Copy(await RowAsync(b.Draft));

        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");

        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json))); // rolled back
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Fact] // tenant isolation: A's UPDATE aimed at B's project reaches nothing (committed, 0 rows); control: from B's context the same statement reaches it (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBProject_ThenZeroRows_AndContextBReachesIt()
    {
        var (a, b) = await OrgsAsync();
        const string sql = "UPDATE app.project SET description = 'Probe edit (synthetic)', row_version = row_version + 1 WHERE org_id = @t AND id = @id";
        (string, object?)[] args = [("t", b.Org), ("id", b.Draft)];

        Assert.Equal(0, await fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, args), commit: true));
        Assert.Equal(1, await fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, args)));
    }

    // ---------------------------------------------------------------- membership key (negative control)

    [Fact] // M056 fk_work_order_project_id: an A order pointed at B's project is refused 23503 naming the key, and nothing is linked; control: the same order pointed at A's own Active project passes (rolled back)
    public async Task GivenOrgBProject_WhenOrgAOrderLinked_ThenFkRefused_AndOwnProjectPasses()
    {
        var (a, b) = await OrgsAsync();
        const string sql = "UPDATE app.work_order SET project_id = @p, row_version = row_version + 1 WHERE id = @w";

        var r = await fx.AsAppAsync(a.Org, async c =>
        {
            var foreign = await TryAsync(c, sql, ("p", b.Active), ("w", a.Free));
            var own = await TryAsync(c, sql, ("p", a.Active), ("w", a.Free));
            return (foreign, own);
        });

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, r.foreign?.SqlState);
        Assert.Equal("fk_work_order_project_id", r.foreign?.ConstraintName);
        Assert.Null(r.own);
        Assert.Null(await ProjectOfAsync(fx, a.Org, a.Free));
    }

    [Fact] // M056 / K147: every key of app.project and fk_work_order_project_id leads with org_id, so no reference leaves the organization; the membership key references app.project
    public async Task GivenM056_WhenReadingForeignKeys_ThenEveryKeyLeadsWithOrgId()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var keys = await Sql.RowsAsync(owner, """
            SELECT conname || '|' || conrelid::regclass::text || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE contype = 'f' AND (conrelid = 'app.project'::regclass OR conname = 'fk_work_order_project_id') ORDER BY 1
            """);

        Assert.True(keys.Count >= 4, $"the M056 keys exist: {string.Join("; ", keys)}");
        Assert.Contains(keys, k => k.StartsWith("fk_work_order_project_id|app.work_order|FOREIGN KEY (org_id, project_id) REFERENCES app.project(org_id, id)", StringComparison.Ordinal));
        Assert.All(keys, k => Assert.StartsWith("FOREIGN KEY (org_id", k.Split('|')[2], StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- catalog and no delete

    [Fact] // M056: ENABLE + FORCE RLS with ww_tenant_isolation for ww_app only; ww_app SELECT, INSERT, UPDATE, never DELETE or TRUNCATE; PK (org_id, id); nothing for PUBLIC or ww_operator
    public async Task GivenM056_WhenReadingTheCatalog_ThenRlsGrantsAndKeyAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'INSERT') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'UPDATE') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = 'app.project'::regclass
            """);
        Assert.Equal("true|true|ww_tenant_isolation:ww_app|true|true|true|false|false", row.ToLowerInvariant());
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('PUBLIC','ww_operator') AND table_schema = 'app' AND table_name = 'project'
            """));
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = 'app.project'::regclass"));
    }

    [Fact] // spec 3.3 / R-J1: no user delete: ww_app 42501 (no DELETE grant); a role that bypasses RLS is stopped by tg_reject_delete WW002; control: the rows are there before and after
    public async Task GivenOwnProjects_WhenDeleted_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, b) = await OrgsAsync();
        const string count = "SELECT count(*) FROM app.project WHERE org_id = @o";
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, count, ("o", b.Org))) > 0);

        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.project WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var before = await Sql.ScalarAsync<long>(super, count, ("o", b.Org));
        var trig = await Sql.RaisesAsync(super, "DELETE FROM app.project WHERE org_id = @o", ("o", b.Org));
        Assert.Equal("WW002", trig.SqlState);
        Assert.Equal(before, await Sql.ScalarAsync<long>(super, count, ("o", b.Org)));
    }

    // ---------------------------------------------------------------- floor rules (M056 tg_a_project_state, tg_work_order_project)

    [Fact] // M056 / spec 6.1, R-J4, E11: a Closed project cannot change (WW001); Draft to Closed is refused (WW001); a Closed project takes no new member (ck_work_order_project_state); the code is immutable (WW003 or WW001)
    public async Task GivenProjects_WhenFloorRulesProbed_ThenTerminalClosedNoDraftCloseNoNewMemberImmutableCode()
    {
        var (_, b) = await OrgsAsync();
        var r = await fx.AsAppAsync(b.Org, async c =>
        {
            var reopen = await TryAsync(c, "UPDATE app.project SET state = 'active', row_version = row_version + 1 WHERE id = @id", ("id", b.Closed));
            var draftClose = await TryAsync(c, "UPDATE app.project SET state = 'closed', closed_at = now(), closed_by = created_by, open_orders_at_close = 0, row_version = row_version + 1 WHERE id = @id",
                ("id", b.Draft));
            var joinClosed = await TryAsync(c, "UPDATE app.work_order SET project_id = @p, row_version = row_version + 1 WHERE id = @w", ("p", b.Closed), ("w", b.Free));
            var recode = await TryAsync(c, "UPDATE app.project SET code = 'PRJ-9999', row_version = row_version + 1 WHERE id = @id", ("id", b.Draft));
            return (reopen, draftClose, joinClosed, recode);
        });

        Assert.Equal("WW001", r.reopen?.SqlState);
        Assert.Equal("WW001", r.draftClose?.SqlState);
        Assert.Equal("WW001", r.joinClosed?.SqlState);
        Assert.Equal("ck_work_order_project_state", r.joinClosed?.ConstraintName);
        Assert.True(r.recode?.SqlState is "WW003" or "WW001", $"code change: {r.recode?.SqlState} {r.recode?.MessageText}");
    }

    [Fact] // M056 / K147 floor: an order whose parent is in another project cannot join (WW001 ck_work_order_project_parent); control: it joins its parent's project (rolled back)
    public async Task GivenParentInOtherProject_WhenChildJoinsAtFloor_ThenRefused_AndParentProjectAccepts()
    {
        var c = await CtxAsync(fx, "m056-parent");
        var p1 = await ProjectAsync(c);
        var p2 = await ProjectAsync(c);
        var parent = await ApprovedAsync(c);
        var child = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p1, parent);
        await ParentAsync(fx, child, parent);
        const string sql = "UPDATE app.work_order SET project_id = @p, row_version = row_version + 1 WHERE id = @w";

        var r = await fx.AsAppAsync(c.Org, async conn =>
        {
            var other = await TryAsync(conn, sql, ("p", p2), ("w", child));
            var same = await TryAsync(conn, sql, ("p", p1), ("w", child));
            return (other, same);
        });

        Assert.Equal("WW001", r.other?.SqlState);
        Assert.Equal("ck_work_order_project_parent", r.other?.ConstraintName);
        Assert.Null(r.same);
    }

    [Fact] // M056 / D23, K148: app.project stores no roll-up: no column named for totals, actuals, sums, counts or progress (the planned fields are the only figures)
    public async Task GivenM056_WhenReadingProjectColumns_ThenNoStoredTotals()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'project'");

        Assert.Contains(cols, x => x.Trim('"') == "planned_budget_cost"); // detector control
        Assert.DoesNotContain(cols, x => System.Text.RegularExpressions.Regex.IsMatch(x.Trim('"'),
            "total|actual|sum|rollup|roll_up|progress|percent|labor|labour|downtime|other_cost|parts_cost|member_count|order_count"));
    }
}
