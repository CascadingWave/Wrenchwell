using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-31 Run 9 amendment (AC6, AC7; AC8 and AC9 are built and tested in R5 with PEN-37, Deferred) and AM-10-AC2. The role is the
/// "Operator and Driver" baseline role (SAF-K4-08: the bare word Operator is the platform staff realm). AC6 pins the grants of a freshly
/// provisioned organization (the structural Run9RoundR4Tests pins the baseline definition); AC7 keeps the role ceiling and refuses the role
/// for an external account (PEN-33, 422 external_role_not_read_only). AM-10-AC2 re-reads the built scope on a fresh organization.
/// </summary>
public sealed class R4OperatorScopeTests(TestDatabase fx)
{
    private static readonly string[] Pinned = ["assets.view", "checklists.execute", "comments.view", "meters.create", "meters.view", "requests.create", "requests.view"];

    private static async Task<(Guid Id, JsonObject Detail)> RoleAsync(ApiClient admin)
    {
        var roles = R9Calc.Items(JsonNode.Parse(await TextAsync(await admin.GetAsync("/api/v1/roles"))));
        var id = R9Calc.Id(roles.Single(r => (string?)r["name"] == BaselineRoles.OperatorDriver));
        return (id, await R9Calc.OkAsync(await admin.GetAsync($"/api/v1/roles/{id}"), "Operator and Driver role"));
    }

    private static string[] Perms(JsonObject role) => [.. role["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal)];

    // ============================================================================ AC6

    [Fact] // PEN-31-AC6: in a freshly provisioned organization the Operator and Driver role holds exactly assets.view, meters.view and create, requests.view and create, comments.view, checklists.execute
    public async Task PEN31_AC6_GivenFreshOrganization_WhenRoleRead_ThenExactlyPinnedGrants()
    {
        var x = await WoQa.SetupAsync(fx, "r4-p31-ac6-" + Hex(4));
        var (_, role) = await RoleAsync(x.Admin);
        Assert.Equal(Pinned, Perms(role));
    }

    // ============================================================================ AC7

    [Theory] // PEN-31-AC7: an administrator adding export or administer to the Operator and Driver role is refused with role_scope_operator as today; the grants stay pinned
    [InlineData("assets.export")]
    [InlineData("requests.administer")]
    public async Task PEN31_AC7_GivenOperatorAndDriverRole_WhenExportOrAdministerAdded_ThenRoleScopeOperator(string permission)
    {
        var x = await WoQa.SetupAsync(fx, "r4-p31-ac7-" + permission[..6]);
        var (id, role) = await RoleAsync(x.Admin);
        var res = await x.Admin.PutAsync($"/api/v1/roles/{id}", new
        {
            name = (string)role["name"]!, description = (string?)role["description"], sessionTimeoutOverrideMinutes = (int?)role["sessionTimeoutOverrideMinutes"],
            permissions = Perms(role).Append(permission).ToArray(), rowVersion = (int)role["rowVersion"]!,
        });
        var text = await TextAsync(res);
        Assert.True((int)res.StatusCode is 422 or 409 or 403, $"{permission}: expected a refusal, got {(int)res.StatusCode}: {text}");
        Assert.Contains(RoleScopeOperator, text, StringComparison.Ordinal);
        Assert.Equal(Pinned, Perms((await RoleAsync(x.Admin)).Detail));
    }

    [Fact] // PEN-31-AC7: an external account created with the Operator and Driver role, and the role granted to an existing external_read user, both answer 422 external_role_not_read_only; no role assignment row is written
    public async Task PEN31_AC7_GivenExternalAccount_WhenGivenOperatorAndDriverRole_Then422NoAssignment()
    {
        var x = await OrgAsync(fx, "p31-ac7-ext");
        Now = Feb(1, 9);
        var opRole = await fx.RoleIdAsync(x.Org, BaselineRoles.OperatorDriver);
        var email = $"dana.{Hex(8)}@surveyor.test";
        await R9Calc.RefusedAsync(await CreateExternalAsync(x.AdminA, ExternalBody("Dana Whitfield " + Hex(4), email, opRole, [x.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", "2027-02-12")),
            422, RoleNotReadOnly, null, "create with the Operator and Driver role");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.app_user WHERE lower(email) = lower(@e)", ("e", email)));

        var viewRole = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "External Auditor (view only)", "pack_records.view");
        var (_, dana) = await ExternalPersonAsync(fx, x, "Dana", viewRole, [x.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", "2027-02-12");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", dana.Id));
        await R9Calc.RefusedAsync(await x.AdminA.PostAsync($"{V1}/users/{dana.Id}/role-assignments", new { roleId = opRole, allSites = false, siteIds = new[] { x.South }, reason = "Drive the yard truck (QA)" }),
            422, RoleNotReadOnly, null, "grant the Operator and Driver role to the external user");
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u", ("u", dana.Id)));
    }

    // ============================================================================ AM-10-AC2

    [Fact] // AM-10-AC2: an Operator and Driver of a fresh organization gets 403 on a work order start and read and no cost or rate field in any answer; the role's grants are the pinned list the amended wording implies
    public async Task AM10_AC2_GivenOperatorAndDriver_WhenExecutingOrReadingCosts_Then403NoCost()
    {
        var x = await WoQa.SetupAsync(fx, "r4-am10-ac2-" + Hex(4));
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprdrv", x.O.Org.SiteId);
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, estimatedCost: 4321.75m));
        var start = await WoQa.MoveAsync(opr.Client, wo, WoQa.Transition("start", WoQa.Rv(view)));
        var read = await WoQa.GetAsync(opr.Client, wo);
        foreach (var res in new[] { start, read })
        {
            var text = await TextAsync(res);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"Operator and Driver: expected 403, got {(int)res.StatusCode}: {text}");
            Assert.Empty(R4bQa.MoneyKeys(JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text)));
            Assert.DoesNotContain("4321.75", text, StringComparison.Ordinal);
        }

        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, wo));
        Assert.Equal(Pinned, Perms((await RoleAsync(x.Admin)).Detail));
    }
}
