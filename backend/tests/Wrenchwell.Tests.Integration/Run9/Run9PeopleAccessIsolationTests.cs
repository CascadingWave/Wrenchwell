using System.Net;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4 (RS isolation, D28): the three new tenant tables of the round, "qualification_requirement", "visibility_rule" and
/// "location_pack_flag", at the database floor and through the API, plus the new columns of the R3 table "external_account" (kind
/// external_read: role_id, sites) and of "qualification" (assessor_user_id) whose composite foreign keys must refuse another organization's
/// ids. As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or
/// updated (0 rows); DELETE is refused (no grant); the catalog facts hold. Through the API a B administrator and an A administrator limited to
/// Main Plant (the records are at South) get the same 404 body as an unknown id. Every positive check is paired with an owner-context negative
/// control NC1_ (read) or NC2_ (write). Rows are seeded through the API on the mutable-clock host. Synthetic data; probes rolled back.
/// </summary>
public sealed class Run9PeopleAccessIsolationTests(TestDatabase fx)
{
    public sealed record Seed(R9Calc.Ctx X, Guid Requirement, Guid Rule, Guid Location, Guid Flag, Guid Account, Guid Role, Guid Qualification, Guid Person);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            await EnsureFlagsAsync(fx);
            var x = await OrgAsync(fx, key);
            Now = Feb(1, 9);
            var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
            var req = R9Calc.Id(await ReqOkAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type)));
            var role = await CustodyQa.CustomRoleAsync(x.AdminA, "External Auditor (view only)", "pack_records.view");
            var rule = await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, role, "visible_only");
            var loc = await fx.LocationAsync(x.Org, x.South, "Boiler room B " + Hex(4));
            await R9Calc.OkAsync(await FlagAsync(x.AdminA, LocationsApi, loc, EmergencyPower), "flag the location");
            var flag = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.location_pack_flag WHERE location_node_id = @l", ("l", loc)));
            var (account, person) = await ExternalPersonAsync(fx, x, "Dana", role, [x.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", "2027-02-12");
            var tec = await BaselineAsync(fx, x, BaselineRoles.Technician, "Ana", x.South);
            var qual = await AddQualOkAsync(x.AdminA, tec.Id, QualBody(type, "2027-01-05", null, assessor: x.AdminAId));
            var s = new Seed(x, req, rule, loc, flag, account, role, qual, person.Id);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("pa-iso-a"), await SeedAsync("pa-iso-b"));

    public static TheoryData<string> Tables() => ["qualification_requirement", "visibility_rule", "location_pack_flag"];

    /// <summary>A copy of one of <paramref name="org"/>'s rows; a flag copy is cleared so the unique live index does not answer first.</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "location_pack_flag" => R9Calc.RowCopyAsync(fx, org, table, o =>
        {
            o["cleared_at"] = "2027-01-05T00:00:00+00:00";
            o["cleared_by"] = o["created_by"]?.DeepClone();
        }),
        _ => R9Calc.RowCopyAsync(fx, org, table),
    };

    // ================================================================================================ database floor

    [Theory] // RS isolation: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task R4_Iso_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_R4_Iso_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task R4_Iso_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_R4_Iso_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [MemberData(nameof(Tables))]
    public async Task R4_Iso_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var rows = await fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.X.Org)));
        Assert.Equal(0, rows);
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS isolation / never deleted: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [MemberData(nameof(Tables))]
    public async Task R4_Iso_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, policy ww_tenant_isolation, no DELETE privilege, tg_reject_delete and tg_bump_row_version
    [MemberData(nameof(Tables))]
    public async Task R4_Iso_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        Assert.Equal(2L, await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_trigger WHERE tgrelid = to_regclass('app.{table}') AND tgname IN ('tg_reject_delete', 'tg_bump_row_version')"));
    }

    // ================================================================================================ new columns of existing tables

    [Theory] // RS isolation (polymorphic and composite keys): a copy of A's own row naming B's role (external_account.role_id) or B's person (qualification.assessor_user_id) is refused by the composite foreign key (23503)
    [InlineData("external_account", "role_id")]
    [InlineData("qualification", "assessor_user_id")]
    public async Task R4_Iso_GivenOwnRowNamingOrgBId_WhenInserted_ThenForeignKeyRefuses(string table, string column)
    {
        var (a, b) = await OrgsAsync();
        var foreign = column == "role_id" ? b.Role : b.Person;
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, table, o => o[column] = foreign.ToString(), column + " IS NOT NULL");
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.ForeignKeyViolation, $"{table}.{column} naming B's id: expected 23503, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 control: the same copy naming A's own id is not refused by the foreign key (another key may answer instead)
    [InlineData("external_account", "role_id")]
    [InlineData("qualification", "assessor_user_id")]
    public async Task NC2_R4_Iso_GivenOwnRowNamingOwnId_WhenInserted_ThenForeignKeyAccepts(string table, string column)
    {
        var (a, _) = await OrgsAsync();
        var own = column == "role_id" ? a.Role : a.X.AdminAId;
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, table, o => o[column] = own.ToString(), column + " IS NOT NULL");
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState != PostgresErrorCodes.ForeignKeyViolation, $"{table}.{column}: own id accepted by the key: {ex?.MessageText}");
    }

    [Fact] // K526: the R4 rows of app.external_account carry kind external_read; the kind CHECK refuses anything else (external_auditor of the spec is not a kind)
    public async Task R4_Iso_GivenExternalAccountKind_WhenAuditorNameWritten_ThenRefused()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal("external_read", await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT kind FROM app.external_account WHERE id = @i", ("i", a.Account))));
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.external_account SET kind = 'external_auditor' WHERE id = @i", ("i", a.Account)));
        Assert.NotNull(ex);
    }

    // ================================================================================================ API

    [Fact] // RS isolation (API): B's administrator uses A's requirement, rule, location (fields and flags) and external account ids: the same 404 as an unknown id each time; nothing changes in A
    public async Task R4_Iso_GivenOtherOrganization_WhenUsingIds_Then404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        var u = Guid.CreateVersion7();
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{Requirements}/{u}"), "unknown"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{Requirements}/{a.Requirement}"), "requirement"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await RetireReqAsync(c, u), "unknown"), await Inv.NotFoundBodyAsync(await RetireReqAsync(c, a.Requirement), "retire requirement"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(c, $"{Visibility}/{u}/retire", new { }), "unknown"),
            await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(c, $"{Visibility}/{a.Rule}/retire", new { }), "retire rule"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{u}/fields"), "unknown"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{a.Location}/fields"), "location fields"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await FlagClearAsync(c, LocationsApi, u, EmergencyPower), "unknown"),
            await Inv.NotFoundBodyAsync(await FlagClearAsync(c, LocationsApi, a.Location, EmergencyPower), "clear A's flag"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{External}/{u}"), "unknown"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{External}/{a.Account}"), "external account"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, Requirements), r => R9Calc.Id(r) == a.Requirement);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, Visibility), r => R9Calc.Id(r) == a.Rule);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, External), r => R9Calc.Id(r) == a.Account);
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE id = @f AND cleared_at IS NULL", ("f", a.Flag)));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.qualification_requirement WHERE id = @r AND retired_at IS NULL", ("r", a.Requirement)));
    }

    [Fact] // RS isolation (API, out of site): A's administrator limited to Main Plant reads the South location's fields and clears its flag: the unknown-id 404; nothing changes
    public async Task R4_Iso_GivenOutOfSiteUser_WhenUsingSouthLocation_Then404()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.OutOfSite;
        var u = Guid.CreateVersion7();
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{u}/fields"), "unknown"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{a.Location}/fields"), "out of site"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await FlagClearAsync(c, LocationsApi, u, EmergencyPower), "unknown"),
            await Inv.NotFoundBodyAsync(await FlagClearAsync(c, LocationsApi, a.Location, EmergencyPower), "out-of-site clear"));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE id = @f AND cleared_at IS NULL", ("f", a.Flag)));
    }

    [Fact] // NC1 (API): A's own administrator reads the same ids (200)
    public async Task NC1_R4_Iso_GivenOwnAdministrator_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync($"{Requirements}/{a.Requirement}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync($"{LocationsApi}/{a.Location}/fields")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync($"{External}/{a.Account}")).StatusCode);
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminA, Visibility), r => R9Calc.Id(r) == a.Rule);
    }

    [Fact] // NC2 (API): A's own administrator retires A's requirement where B was refused (an own write succeeds)
    public async Task NC2_R4_Iso_GivenOwnAdministrator_WhenRetiring_Then200()
    {
        await EnsureFlagsAsync(fx);
        var x = await OrgAsync(fx, "pa-iso-nc2");
        Now = Feb(1, 9);
        var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        var req = R9Calc.Id(await ReqOkAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type)));
        Assert.True((await RetireReqAsync(x.AdminA, req)).IsSuccessStatusCode, "retire own");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ReqRetired, req));
    }
}
