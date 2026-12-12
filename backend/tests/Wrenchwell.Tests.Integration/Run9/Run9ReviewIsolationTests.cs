using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b, RS isolation of the review tables "review_task_template" and "review_task" (PEN-10-AC6) at the database floor and through the
/// API (the Run9CalculationsIsolationTests pattern). As ww_app with organization A's context, B's rows cannot be read, inserted (42501) or
/// updated (0 rows); DELETE is refused (no grant); FORCE RLS, key (org_id, id), UUIDv7 CHECK, no DELETE privilege. Every positive check is
/// paired with an owner-context negative control NC1_ (read) or NC2_ (write). Through the API B's administrator gets the unknown-id 404 for
/// A's task and template. Rows are seeded through the API (ReviewTaskTests V1 bodies). Synthetic data; probes rolled back. Red until R1b.
/// </summary>
public sealed class Run9ReviewIsolationTests(TestDatabase fx)
{
    private sealed record Seed(R9Calc.Ctx X, Guid Template, Guid Task);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, key, Utc(2027, 3, 1));
            var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Quality reviewer", "reviews.view", "reviews.approve");
            var clockCode = Code();
            await TemplateAsync(x.AdminA, Version(3), code: clockCode);
            var tpl = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, new Dictionary<string, object?>
            {
                ["code"] = Code(), ["name"] = "Batch review " + Hex(4), ["assigneeRoleId"] = role, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = new[] { "location" },
                ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = null,
            }), "review template"));
            var subject = await fx.LocationAsync(x.Org, x.South, "Batch record bay " + Hex(4));
            var task = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ReviewTasks, new Dictionary<string, object?>
            {
                ["templateId"] = tpl, ["siteId"] = x.South, ["subjectKind"] = "location", ["subjectId"] = subject, ["batchRef"] = null, ["batchItems"] = null,
            }), "review task"));
            var s = new Seed(x, tpl, task);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("iso-rv-a"), await SeedAsync("iso-rv-b"));

    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "review_task_template" => R9Calc.RowCopyAsync(fx, org, table, o => o["code"] = Code()),
        _ => R9Calc.RowCopyAsync(fx, org, table, o => o["state"] = "cancelled"),
    };

    [Theory] // PEN-10-AC6: A's context reads none of B's rows; no context reads nothing
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task R1b_Reviews_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: B's own context reads B's rows
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task NC1_R1b_Reviews_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task R1b_Reviews_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task NC2_R1b_Reviews_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing (0 rows); DELETE refused 42501 (no grant)
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task R1b_Reviews_GivenContextA_WhenUpdatingOrDeleting_ThenZeroRowsAndNoDelete(string table)
    {
        var (a, b) = await OrgsAsync();
        var rows = await fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET created_at = created_at WHERE org_id = @b", ("b", b.X.Org)));
        Assert.Equal(0, rows);
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, key (org_id, id), UUIDv7 CHECK, ww_tenant_isolation, no DELETE; review_task has one open task per (template, subject)
    [InlineData("review_task_template")]
    [InlineData("review_task")]
    public async Task R1b_Reviews_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'app.{table}'::regclass"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'") == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = 'app.{table}'::regclass AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        if (table == "review_task")
            Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_indexes WHERE schemaname = 'app' AND tablename = 'review_task' AND indexdef ILIKE '%UNIQUE%' AND indexdef ILIKE '%state = ''open''%'") == 1, "one open task per subject");
    }

    [Fact] // PEN-10-AC6 (API): B's administrator gets the unknown-id 404 for A's task and sees neither A's task nor A's template in its lists; nothing changes in A
    public async Task R1b_PEN10_AC6_GivenOtherOrganization_WhenOpeningTaskAndTemplate_Then404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        var unknown = await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{ReviewTasks}/{Guid.CreateVersion7()}"), "unknown task");
        Assert.Contains("urn:wrenchwell:problem:not-found", unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{ReviewTasks}/{a.Task}"), "B opens A's task"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, $"{ReviewTasks}?state=open"), t => R9Calc.G(t, "id") == a.Task);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, ReviewTemplates), t => R9Calc.G(t, "id") == a.Template);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(c, $"{ReviewTasks}/{a.Task}/cancel", new { reason = "Stranger cancels the task" })).StatusCode);
        Assert.Equal(["open"], await fx.AsAppAsync(a.X.Org, conn => Sql.RowsAsync(conn, "SELECT state FROM app.review_task WHERE id = @t", ("t", a.Task))));
    }

    [Fact] // NC1 negative control (API): A's administrator reads A's task and template
    public async Task NC1_R1b_PEN10_AC6_GivenOwnerAdministrator_WhenReading_ThenVisible()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(a.Task, R9Calc.Id(await R9Calc.OkAsync(await a.X.AdminA.GetAsync($"{ReviewTasks}/{a.Task}"), "owner reads the task")));
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminA, ReviewTemplates), t => R9Calc.G(t, "id") == a.Template);
    }
}
