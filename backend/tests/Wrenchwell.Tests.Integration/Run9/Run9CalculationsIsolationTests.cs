using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1a, PEN-06-AC6 and PEN-09-AC7 (RS isolation): the three new tenant tables "calc_parameter_set", "calc_run" and
/// "calc_recompute_request" at the database floor and through the API (the R3ReportExportRequestIsolationTests pattern; the Run6 coverage
/// scan amended for the Run9 folder, D28 / K546). As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B
/// row: 42501 by the policy WITH CHECK) or updated (0 rows; calc_run has no UPDATE grant at all: 42501); DELETE is refused (no grant); the
/// catalog facts hold (FORCE RLS, composite primary key (org_id, id), a UUIDv7 CHECK on id, no DELETE privilege for ww_app). Through the API
/// a user of B and an administrator of A limited to Main Plant (the run is at South) get the same 404 not_found body as an unknown id on read,
/// replay and supersede, see no A row in lists, and get an empty recompute-request list for A's request; A's South technician and A's
/// administrators read, replay and see the chain. Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_
/// (write). Rows are seeded through the API on the pinned host (R9Calc C1). Synthetic data; probes rolled back. Red until R1.
/// </summary>
public sealed class Run9CalculationsIsolationTests(TestDatabase fx)
{
    private sealed record Seed(Ctx X, Guid Set, Guid Run, Guid SeriesRun, Guid Request);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, key);
            var set = await LeakSetAsync(x);
            var run = Id(await LeakRunAsync(x));
            await SeriesSetAsync(x);
            var r1 = Id(await SeriesRunAsync(x, "5.000", On(2027, 2, 1)));
            await SeriesRunAsync(x, "4.000", On(2027, 4, 1));
            var late = Id(await SeriesRunAsync(x, "3.000", On(2027, 3, 1)));
            var request = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.calc_recompute_request WHERE trigger_run_id = @t", ("t", late)));
            Assert.NotEqual(Guid.Empty, request); // seed: the late entry wrote its pending request
            var s = new Seed(x, set, run, r1, request);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("iso-a"), await SeedAsync("iso-b"));

    /// <summary>A copy of one of <paramref name="org"/>'s rows, made insertable apart from the policy: a fresh code and draft state for a set, no supersession for a run.</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "calc_parameter_set" => RowCopyAsync(fx, org, table, o =>
        {
            o["code"] = "qa.copy." + Hex(8);
            o["status"] = "draft";
            o["approved_by"] = null;
            o["approved_at"] = null;
            o["supersedes_id"] = null;
        }),
        "calc_run" => RowCopyAsync(fx, org, table, o =>
        {
            o["supersedes_run_id"] = null;
            o["correction_reason"] = null;
        }, "supersedes_run_id IS NULL"),
        _ => RowCopyAsync(fx, org, table),
    };

    // ================================================================================================ database floor

    [Theory] // PEN-06-AC6 / PEN-09-AC7: A's context reads none of B's rows; no context reads nothing
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task PEN06_AC6_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task NC1_PEN06_AC6_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // PEN-06-AC6: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task PEN06_AC6_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task NC2_PEN06_AC6_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // PEN-06-AC6: A's UPDATE aimed at B's rows reaches nothing (0 rows); calc_run grants ww_app no UPDATE at all (42501, append-only)
    [InlineData("calc_parameter_set", false)]
    [InlineData("calc_run", true)]
    [InlineData("calc_recompute_request", false)]
    public async Task PEN06_AC6_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRowsOrNoGrant(string table, bool appendOnly)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET created_at = created_at WHERE org_id = @b", ("b", b.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });

        if (appendOnly) Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: UPDATE refused 42501 (no grant), got {ex?.SqlState} {rows}");
        else Assert.True(ex is null && rows == 0, $"{table}: 0 rows, got {rows} {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // PEN-06-AC6: ww_app holds no DELETE on the table: a DELETE of the owner's own rows is refused 42501
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task PEN06_AC6_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // PEN-06-AC6 catalog facts: FORCE ROW LEVEL SECURITY, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, no DELETE privilege for ww_app (calc_run: no UPDATE either)
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public async Task PEN06_AC6_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'app.{table}'::regclass"), "RLS enabled and forced");
        var pk = await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'p'");
        Assert.Equal("PRIMARY KEY (org_id, id)", pk);
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'SELECT') AND has_table_privilege('ww_app', 'app.{table}', 'INSERT')"), "ww_app can SELECT and INSERT");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = 'app.{table}'::regclass AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        if (table == "calc_run")
        {
            Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.calc_run', 'UPDATE')"), "calc_run is append-only: no UPDATE grant");
            Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'app.calc_run'::regclass AND tgname = 'tg_a_calc_run_frozen'") == 1, "tg_a_calc_run_frozen");
        }
    }

    // ================================================================================================ API (PEN-06-AC6)

    private static async Task<string> UnknownBodyAsync(ApiClient c) => await Inv.NotFoundBodyAsync(await c.GetAsync($"{Runs}/{Guid.CreateVersion7()}"), "unknown run id");

    [Fact] // PEN-06-AC6: a user of B reads, replays and supersedes A's run: 404 not_found with the same body as an unknown id; B's lists hold no A run or set; B cannot approve or withdraw A's set
    public async Task PEN06_AC6_GivenOtherOrganization_WhenUsingARunAndSet_Then404AndNoListRow()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        var unknown = await UnknownBodyAsync(c);
        Assert.Contains("urn:wrenchwell:problem:not-found", unknown, StringComparison.Ordinal); // the product's 404 problem type (the entries' "not_found" names this body)
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{Runs}/{a.Run}"), "B reads A's run"));
        Assert.Equal(HttpStatusCode.NotFound, (await OpPostAsync(c, $"{Runs}/{a.Run}/replay", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SupersedeAsync(c, a.Run, LeakInputs("125.000"), "Stranger correction")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveAsync(c, a.Set)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpPostAsync(c, $"{Sets}/{a.Set}/withdraw", new { reason = "Stranger" })).StatusCode);

        var runs = await ListAsync(c, Runs);
        Assert.DoesNotContain(runs, r => G(r, "id") == a.Run || G(r, "id") == a.SeriesRun);
        Assert.Contains(runs, r => G(r, "id") == b.Run); // control: B's list is real
        var sets = await ListAsync(c, Sets);
        Assert.DoesNotContain(sets, s => G(s, "id") == a.Set);
        Assert.Equal(1L, await CountAsync(fx, a.X.Org, "SELECT count(*) FROM app.calc_run WHERE id = @r AND supersedes_run_id IS NULL", ("r", a.Run))); // nothing changed in A
        Assert.Equal(0L, await CountAsync(fx, a.X.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", a.Run)));
    }

    [Fact] // PEN-06-AC6: an administrator of A limited to Main Plant reads, replays and supersedes the South run: 404 with the unknown-id body; the run is not in their list
    public async Task PEN06_AC6_GivenOutOfSiteUser_WhenUsingSouthRun_Then404AndNoListRow()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.OutOfSite;
        var unknown = await UnknownBodyAsync(c);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{Runs}/{a.Run}"), "out-of-site read"));
        Assert.Equal(HttpStatusCode.NotFound, (await OpPostAsync(c, $"{Runs}/{a.Run}/replay", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SupersedeAsync(c, a.Run, LeakInputs("125.000"), "Out of site correction")).StatusCode);
        Assert.DoesNotContain(await ListAsync(c, Runs), r => G(r, "id") == a.Run);
        Assert.Equal(0L, await CountAsync(fx, a.X.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", a.Run)));
    }

    [Fact] // NC1 negative control (API): A's South technician reads and replays the run (200, match true) and lists it; A's administrator lists the set
    public async Task NC1_PEN06_AC6_GivenOwnSiteUser_WhenUsingRun_Then200()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(a.Run, Id(await GetRunAsync(a.X.SouthTech, a.Run)));
        var replay = await OkAsync(await OpPostAsync(a.X.SouthTech, $"{Runs}/{a.Run}/replay", new { }), "South technician replays");
        Assert.True((bool?)replay["match"] == true, replay.ToJsonString());
        Assert.Contains(await ListAsync(a.X.SouthTech, Runs), r => G(r, "id") == a.Run);
        Assert.Contains(await ListAsync(a.X.AdminA, Sets), s => G(s, "id") == a.Set);
    }

    // ================================================================================================ API (PEN-09-AC7)

    [Fact] // PEN-09-AC7: B's administrator and A's Main-only administrator list recompute requests and read the chain: no A request in the list, no A run in the chain, 404 for the series run id
    public async Task PEN09_AC7_GivenStrangers_WhenListingRequestsOrChain_ThenEmptyAnd404()
    {
        var (a, b) = await OrgsAsync();
        foreach (var (who, c) in new[] { ("org B", b.X.AdminA), ("out of site", a.X.OutOfSite) })
        {
            Assert.DoesNotContain(await ListAsync(c, $"{Recompute}?state=pending"), r => G(r, "id") == a.Request);
            Assert.DoesNotContain(await ListAsync(c, Recompute), r => G(r, "id") == a.Request);
            Assert.DoesNotContain(await ListAsync(c, $"{Runs}?seriesKey=unit-12"), r => G(r, "id") == a.SeriesRun);
            Assert.True((await c.GetAsync($"{Runs}/{a.SeriesRun}")).StatusCode == HttpStatusCode.NotFound, $"{who}: 404 for the series run");
        }
    }

    [Fact] // NC1 negative control (PEN-09-AC7): A's administrator sees the pending request and the chain with its runs
    public async Task NC1_PEN09_AC7_GivenOwnerAdministrator_WhenListing_ThenRequestAndChainVisible()
    {
        var (a, _) = await OrgsAsync();
        Assert.Contains(await ListAsync(a.X.AdminA, $"{Recompute}?state=pending"), r => G(r, "id") == a.Request);
        var chain = await ListAsync(a.X.AdminA, $"{Runs}?seriesKey=unit-12");
        Assert.Contains(chain, r => G(r, "id") == a.SeriesRun);
        Assert.True(chain.Length >= 3, $"the chain holds the three series runs ({chain.Length})");
    }

    [Fact] // PEN-09-AC7 / spec 5: the recompute-request list needs calculations.administer: the South technician (view and create only) is refused 403
    public async Task PEN09_AC7_GivenTechnician_WhenListingRequests_Then403()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await a.X.SouthTech.GetAsync(Recompute)).StatusCode);
    }
}
