using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 (RS isolation, D28, O1; PEN-48-AC4, PEN-49-AC5, PEN-50-AC4, PEN-51-AC5, PEN-53-AC4): the five new tenant tables of M110 to M119,
/// "packet_required_item", "export_protection", "release_record", "install_check_result" and "clock_check", at the database floor and through the
/// API. As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or updated (0
/// rows); DELETE is refused (no grant); the catalog facts hold (FORCE RLS, composite key, UUIDv7, ww_tenant_isolation, no DELETE, tg_reject_delete,
/// tg_bump_row_version, tg_immutable_keys). Through the API a B administrator and an A administrator limited to Main Plant (the rows are at South)
/// get the same 404 body as an unknown id; B's Worker cycles never write A's rows. Every positive check is paired with an owner-context negative
/// control NC1_ (read) or NC2_ (write). Rows are seeded through the product (switch-on, jobs, a protected download). Contract: R7Support.cs T3 to T8.
/// </summary>
public sealed class Run9R7IsolationTests(TestDatabase fx)
{
    public sealed record Seed(R9Calc.Ctx X, Guid Export, Guid Check, Guid Clock, Guid Release, R6Q.AssetRef Truck);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await R2Pack.OrgAsync(fx, key);
            await CoverPackOnAsync(fx, x);
            await ClockJobAsync(fx, x.Org, 0);
            await WriteReleaseAsync("1.0.0", "2027-01-04", 1, RealMigrationIds(3), "ISO " + key);
            Now = Utc(2027, 2, 10, 15);
            await ReleaseJobAsync(x.Org);
            var export = await R2.ExportUserAsync(x.AdminA, x.O.Org.TechId);
            var res = await ProtectAsync(x.AdminA, export, Key0To31B64);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"seed: protected download {(int)res.StatusCode}");
            var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
            var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
            await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", truck.Id, reason, "Isolation fixture hold"));
            var check = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.install_check_result LIMIT 1"));
            var clock = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.clock_check LIMIT 1"));
            var release = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.release_record LIMIT 1"));
            var s = new Seed(x, export, check, clock, release, truck);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r7-iso-a"), await SeedAsync("r7-iso-b"));

    public static TheoryData<string> Tables() => ["packet_required_item", "export_protection", "release_record", "install_check_result", "clock_check"];

    // ================================================================================================ database floor

    [Theory] // RS isolation: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task R7_Iso_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_R7_Iso_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task R7_Iso_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (a unique key may refuse it; rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_R7_Iso_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [MemberData(nameof(Tables))]
    public async Task R7_Iso_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.X.Org))));
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS never deleted: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [MemberData(nameof(Tables))]
    public async Task R7_Iso_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, policy ww_tenant_isolation, no DELETE privilege, tg_reject_delete, tg_bump_row_version and tg_immutable_keys
    [MemberData(nameof(Tables))]
    public async Task R7_Iso_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        Assert.Equal(3L, await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_trigger WHERE tgrelid = to_regclass('app.{table}') AND tgname IN ('tg_reject_delete', 'tg_bump_row_version', 'tg_immutable_keys')"));
    }

    [Fact] // RS isolation (composite keys): a copy of A's own install check naming B's release record is refused by the key, not the policy; NC2 control: naming A's own release is accepted (rolled back)
    public async Task R7_Iso_GivenOwnCheckNamingOrgBRelease_WhenInserted_ThenRefusedByKey()
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, "install_check_result");
        var bad = await R9Calc.RowCopyAsync(fx, a.X.Org, "install_check_result", o => o["release_record_id"] = b.Release.ToString());
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", bad)));
        Assert.True(ex is not null && ex.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"naming B's release: a key refusal, got {ex?.SqlState} {ex?.MessageText}");
        var good = await R9Calc.RowCopyAsync(fx, a.X.Org, "install_check_result", o => o["release_record_id"] = a.Release.ToString());
        var ok = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", good)));
        Assert.True(ok is null, $"own release: {ok?.SqlState} {ok?.MessageText}");
    }

    // ================================================================================================ API

    [Fact] // PEN-50-AC4 / PEN-51-AC5 / PEN-49-AC5 / PEN-48-AC4: B's administrator reads A's install check and clock check ids and posts to A's export: the unknown-id 404 each time; B's list of required items holds none of A's rows
    public async Task R7_Iso_GivenOtherOrganization_WhenReadingIds_Then404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        await SameAsUnknownAsync(c, $"{InstallChecks}/{a.Check}", $"{InstallChecks}/{Guid.CreateVersion7()}", "install check");
        await SameAsUnknownAsync(c, $"{ClockHealth}/checks/{a.Clock}", $"{ClockHealth}/checks/{Guid.CreateVersion7()}", "clock check");
        Assert.Equal(await NotFoundAsync(await ProtectAsync(c, Guid.CreateVersion7(), Key0To31B64), "unknown export"), await NotFoundAsync(await ProtectAsync(c, a.Export, Key0To31B64), "A's export"));
        var aItems = await fx.AsAppAsync(a.X.Org, cn => Sql.RowsAsync(cn, "SELECT id::text FROM app.packet_required_item"));
        var bList = await TextAsync(await c.GetAsync($"{RequiredItems}?record_type=asset&recordType=asset"));
        Assert.All(aItems, id => Assert.DoesNotContain(id, bList, StringComparison.OrdinalIgnoreCase));
        foreach (var path in new[] { InstallChecks, ClockHealth, Releases })
        {
            var text = await TextAsync(await c.GetAsync(path));
            Assert.DoesNotContain(a.Check.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(a.Clock.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ISO r7-iso-a", text, StringComparison.Ordinal);
        }
    }

    [Fact] // PEN-53-AC4: A's administrator limited to Main Plant reads the South truck's hold status and the South list: 404 like an unknown id
    public async Task R7_Iso_GivenOutOfSiteUser_WhenReadingSouthHoldStatus_Then404()
    {
        var (a, _) = await OrgsAsync();
        await SameAsUnknownAsync(a.X.OutOfSite, $"{ApiV1}/assets/{a.Truck.Id}/hold-status", $"{ApiV1}/assets/{Guid.CreateVersion7()}/hold-status", "South truck hold status");
        Assert.Equal(HttpStatusCode.NotFound, (await a.X.OutOfSite.GetAsync($"{HoldStatus}?siteId={a.X.South}&site_id={a.X.South}")).StatusCode);
    }

    [Fact] // PEN-50-AC5 / PEN-51 (Worker isolation): B's release and clock jobs never write A's rows
    public async Task R7_Iso_GivenOtherOrganizationJobs_WhenRun_ThenNeverWriteA()
    {
        var (a, b) = await OrgsAsync();
        var before = (await RowsAsync(fx, a.X.Org, "release_record"), await RowsAsync(fx, a.X.Org, "install_check_result"), await RowsAsync(fx, a.X.Org, "clock_check"));
        await WriteReleaseAsync("1.0.1", "2027-02-11", 1, RealMigrationIds(3), "ISO jobs");
        await ReleaseJobAsync(b.X.Org);
        await ClockJobAsync(fx, b.X.Org, 0);
        Assert.Equal(before, (await RowsAsync(fx, a.X.Org, "release_record"), await RowsAsync(fx, a.X.Org, "install_check_result"), await RowsAsync(fx, a.X.Org, "clock_check")));
        Assert.Equal(1L, await RowsAsync(fx, b.X.Org, "release_record", "version = '1.0.1'")); // control: B's own job wrote
    }

    [Fact] // NC1 (API): A's own administrator reads the same ids (200) and sees them in the lists
    public async Task NC1_R7_Iso_GivenOwnAdministrator_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.AdminA;
        foreach (var path in new[] { $"{InstallChecks}/{a.Check}", $"{ClockHealth}/checks/{a.Clock}", $"{ApiV1}/assets/{a.Truck.Id}/hold-status" })
            Assert.True((await c.GetAsync(path)).StatusCode == HttpStatusCode.OK, $"own administrator reads {path}");
        Assert.Contains(a.Check.ToString(), await TextAsync(await c.GetAsync(InstallChecks)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // NC2 (API): an own administrator's protected download succeeds where B was refused, and writes one more row
    public async Task NC2_R7_Iso_GivenOwnAdministrator_WhenProtecting_Then200()
    {
        var (a, _) = await OrgsAsync();
        var rows = await RowsAsync(fx, a.X.Org, "export_protection");
        Assert.Equal(HttpStatusCode.OK, (await ProtectAsync(a.X.AdminA, a.Export, Key0To31B64)).StatusCode);
        Assert.Equal(rows + 1, await RowsAsync(fx, a.X.Org, "export_protection"));
    }
}
