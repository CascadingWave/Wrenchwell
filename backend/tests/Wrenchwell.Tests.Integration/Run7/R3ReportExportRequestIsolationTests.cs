using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-8-AC7 / BR-37 / RB-8: the new tenant table "report_export_request" at the database floor and through the API, the
/// Run6IsolationR4Tests pattern. As ww_app with organization A's context B's rows cannot be read, inserted (a copy of a B row: 42501 by the
/// policy WITH CHECK) or updated (0 rows); DELETE is refused (no grant); the catalog facts hold (FORCE RLS, composite primary key
/// (org_id, id), a UUIDv7 CHECK on id, no DELETE privilege for ww_app). Through the API B gets 404 on view, file and cancel of A's id and
/// its own list holds no A row. Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_ (write).
/// Rows are seeded through the API (a queued export over queue_rows). Synthetic data; probes rolled back. Red until R3.
/// </summary>
public sealed class R3ReportExportRequestIsolationTests(TestDatabase fx)
{
    private const string Table = "report_export_request";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (Ctx C, Guid Id)> Seeded = [];

    private async Task<(Ctx C, Guid Id)> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 1m + i);
            var report = await SaveOkAsync(c.Admin, "Isolation queue (QA R3) " + Onb.Hex(6), Spec("ds_stock", ["part", "site", "on_hand"]));
            await RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 1), ("export_retention_days", 30));
            var res = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Accepted, $"seed a queued export: 202, got {(int)res.StatusCode}: {text}");
            var id = Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["id"]!);
            Seeded[key] = (c, id);
            return (c, id);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<((Ctx C, Guid Id) A, (Ctx C, Guid Id) B)> OrgsAsync() => (await SeedAsync("r7r3-iso-a"), await SeedAsync("r7r3-iso-b"));

    private async Task<string> RowAsync(Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{Table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{Table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        return o.ToJsonString();
    }

    private async Task<string> InsertSqlAsync()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", Table));
        Assert.NotEmpty(cols);
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.{Table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{Table}, @j::jsonb)";
    }

    // ================================================================================================ database floor

    [Fact] // ONB-R7-8-AC7 / BR-37: A's context reads none of B's rows; no context reads nothing
    public async Task ONB_R7_8_AC7_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.C.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.C.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's rows
    public async Task NC1_ONB_R7_8_AC7_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.C.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.C.Org))) > 0, $"B sees its own {Table} rows");
    }

    [Fact] // ONB-R7-8-AC7: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ONB_R7_8_AC7_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync();
        var json = await RowAsync(b.C.Org);
        var ex = await fx.AsAppAsync(a.C.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{Table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    public async Task NC2_ONB_R7_8_AC7_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync();
        var json = await RowAsync(b.C.Org);
        var control = await fx.AsAppAsync(b.C.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{Table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Fact] // ONB-R7-8-AC7: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    public async Task ONB_R7_8_AC7_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows()
    {
        var (a, b) = await OrgsAsync();
        var n = await fx.AsAppAsync(a.C.Org, c => Sql.ExecAsync(c, $"UPDATE app.{Table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.C.Org)));
        Assert.Equal(0, n);
    }

    [Fact] // ONB-R7-8-AC7 / Gate 3: ww_app holds no DELETE on the table: a DELETE of the owner's own rows is refused 42501
    public async Task ONB_R7_8_AC7_GivenOwnerContext_WhenDeleting_ThenRefused42501()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.C.Org, c => TryAsync(c, $"DELETE FROM app.{Table} WHERE org_id = @b", ("b", b.C.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{Table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // ONB-R7-8-AC7 / Gate 3 catalog facts: FORCE ROW LEVEL SECURITY, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, no DELETE privilege for ww_app
    public async Task ONB_R7_8_AC7_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'app.{Table}'::regclass"), "RLS enabled and forced");
        var pk = await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.{Table}'::regclass AND contype = 'p'");
        Assert.Equal("PRIMARY KEY (org_id, id)", pk);
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{Table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{Table}', 'DELETE')"), "no DELETE grant for ww_app");
    }

    // ================================================================================================ API

    [Fact] // ONB-R7-8-AC7: B lists, views, downloads and cancels A's id: 404 on each, and B's list holds no A row
    public async Task ONB_R7_8_AC7_GivenOtherOrganization_WhenUsingAId_Then404()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await b.C.Admin.GetAsync($"{Onb.ReportExports}/{a.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.C.Admin.GetAsync($"{Onb.ReportExports}/{a.Id}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Onb.OpPostAsync(b.C.Admin, $"{Onb.ReportExports}/{a.Id}/cancel", new { })).StatusCode);
        var list = await b.C.Admin.GetAsync(Onb.ReportExports);
        var text = await list.Content.ReadAsStringAsync();
        Assert.True(list.StatusCode == HttpStatusCode.OK, $"B lists its own exports: {(int)list.StatusCode} {text}");
        Assert.DoesNotContain(a.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // NC1 negative control (API): A views its own id (200) and its list holds it
    public async Task NC1_ONB_R7_8_AC7_GivenOwnOrganization_WhenUsingOwnId_Then200()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.OK, (await a.C.Admin.GetAsync($"{Onb.ReportExports}/{a.Id}")).StatusCode);
        Assert.Contains(a.Id.ToString(), await (await a.C.Admin.GetAsync(Onb.ReportExports)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
