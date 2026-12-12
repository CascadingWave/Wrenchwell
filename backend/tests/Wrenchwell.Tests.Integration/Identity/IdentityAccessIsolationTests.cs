using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Database-floor organization isolation for every table round R6c writes (PLT-09, PLT-17/18/19/20/21): context A reads
/// and updates none of B's rows and cannot insert a row for B; negative control: context B sees its own rows. The API
/// side (404 identical to a never-existing id) is asserted per area in ServiceAccountTests, TeamAndQualificationTests and
/// DelegationTests.
/// </summary>
public sealed class IdentityAccessIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new()
    {
        "service_account", "api_key", "team", "team_member", "team_role_assignment", "qualification_type", "qualification", "delegation", "ip_allow_entry",
        "password_reset_request",
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (ApprovalOrg A, ApprovalOrg B)? _orgs;

    /// <summary>Organization B holds a row in every table, created through B's own API.</summary>
    private async Task<(ApprovalOrg A, ApprovalOrg B)> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_orgs is { } done) return done;
            var a = await R2.OrgAsync(fx, "r6-iso-a");
            var b = await R2.OrgAsync(fx, "r6-iso-b");
            var admin = await fx.AdminAsync(b);
            var today = await fx.TodayAsync(b.Org.OrgId);
            var account = await R6.ServiceAccountAsync(admin, b.Org.AdminId, "Iso feed", "assets.view");
            await R6.KeyAsync(admin, account, today.AddDays(30));
            var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams", new { name = "Iso crew", siteId = b.Org.SiteId })))["id"]!);
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = b.Org.TechId }));
            var planner = await fx.RoleIdAsync(b.Org.OrgId, BaselineRoles.Planner);
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/roles", new { roleId = planner, allSites = true, reason = "Isolation" }));
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/ip-ranges", new { range = "192.0.2.0/24" }));
            var type = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/qualification-types", new { name = "Iso type", requiresExpiry = false, requiresEvidence = false })))["id"]!);
            await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/users/{b.Org.TechId}/qualifications", new { qualificationTypeId = type, certificateNumber = "ISO-1", verified = false }));
            var bea = await fx.Admin2Async(b);
            await R3.CreatedJsonAsync(await bea.PostAsync("/api/v1/delegations", new { delegateId = b.Org.TechId, startsOn = today, endsOn = today.AddDays(1), areas = new[] { "transfers" }, allSites = true, reason = "Isolation" }));
            var anon = new ApiClient(fx.Api);
            await anon.PostAsync("/api/v1/auth/password-reset", new { organization = b.Org.Code, email = b.Org.TechEmail });
            _orgs = (a, b);
            return _orgs.Value;
        }
        finally
        {
            Gate.Release();
        }
    }

    [Theory] // PLT-09 AC1/AC2 at the database floor for every R6c table: A reads, updates and inserts none of B's rows; control: B sees its rows
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenR6IdentityTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
    {
        var (orgA, orgB) = await DataAsync();
        var a = orgA.Org.OrgId;
        var b = orgB.Org.OrgId;
        string json;
        string cols;
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            json = await Sql.ScalarAsync<string>(su, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @b LIMIT 1", ("b", b));
            cols = await Sql.ScalarAsync<string>(su, """
                SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position) FROM information_schema.columns
                WHERE table_schema = 'app' AND table_name = @t AND is_generated = 'NEVER'
                """, ("t", table));
        }

        Assert.False(string.IsNullOrEmpty(json), $"setup: organization B has no row in app.{table}");
        var control = await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b)));
        Assert.True(control > 0, $"negative control: context B must see its own app.{table} rows");
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b))));
        // without any organization in context nothing is visible either (fail closed)
        Assert.Equal(0, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, jsonb_set(@j::jsonb, '{{id}}', to_jsonb(uuidv7())))", ("j", json)));
        Assert.Equal("42501", ex.SqlState);
    }
}
