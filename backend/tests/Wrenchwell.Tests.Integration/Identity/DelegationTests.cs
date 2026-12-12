using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Delegation of approvals (PLT-17 AC1-AC5), exercised on transfer approvals (transfers.approve is site-scoped). Bea
/// Approver (administrator) delegates to a person without approve rights; Ada Admin requests the transfers.
/// </summary>
public sealed class DelegationTests(TestDatabase fx)
{
    private sealed record Setup(ApprovalOrg O, R4Assets.Structure S, ApiClient Ada, ApiClient Bea, Guid DelegateId, ApiClient Delegate, DateOnly Today);

    private async Task<Setup> SetupAsync(string key, string delegateRole = BaselineRoles.Technician)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await StructureOnceAsync(o);
        var ada = await fx.AdminAsync(o);
        var bea = await fx.Admin2Async(o);
        var email = $"del.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserAsync(o.Org.OrgId, "Dee Delegate", email, delegateRole);
        return new Setup(o, s, ada, bea, id, await fx.SessionAsync(o.Org.Code, email), await fx.TodayAsync(o.Org.OrgId));
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, R4Assets.Structure> Structures = [];

    private async Task<R4Assets.Structure> StructureOnceAsync(ApprovalOrg o)
    {
        await Gate.WaitAsync();
        try
        {
            if (!Structures.TryGetValue(o.Org.Code, out var s))
            {
                s = await fx.StructureAsync(o);
                Structures[o.Org.Code] = s;
            }

            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Guid Id, int RowVersion)> TransferAsync(Setup x, ApiClient requester, Guid from, Guid to)
    {
        var tag = "DEL-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var asset = await R4Assets.CreateAssetAsync(x.Ada, R4Assets.NewAsset(x.S.PumpClass, from, "Delegated pump " + tag, tag));
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");
        var t = await R3.CreatedJsonAsync(await requester.PostAsync("/api/v1/transfers", new { assetId = asset, toLocationId = to, reasonValueId = reason, childrenFollow = false }));
        var id = Guid.Parse((string)t["id"]!);
        return (id, (int)(await R2.OkJsonAsync(await x.Ada.GetAsync($"/api/v1/transfers/{id}")))["rowVersion"]!);
    }

    private static Task<HttpResponseMessage> DelegateAsync(ApiClient by, Guid delegateId, DateOnly starts, DateOnly ends, Guid[]? sites, string area = "transfers", Guid? delegatorId = null) =>
        by.PostAsync("/api/v1/delegations", new
        {
            delegatorId, delegateId, startsOn = starts, endsOn = ends, areas = new[] { area }, allSites = sites is null, siteIds = sites ?? [], reason = "Annual leave",
        });

    private static Task<HttpResponseMessage> ApproveAsync(ApiClient c, (Guid Id, int RowVersion) t) => c.PostAsync($"/api/v1/transfers/{t.Id}/approve", new { rowVersion = t.RowVersion });

    [Fact] // PLT-17 AC1: within the period and scope the delegate's approval is allowed and logged as performed by the delegate on behalf of the approver
    public async Task PLT17_AC1_GivenDelegationInPeriod_WhenDelegateApproves_ThenAllowedAndLoggedOnBehalf()
    {
        var x = await SetupAsync("r6-del");
        var t = await TransferAsync(x, x.Ada, x.S.Room1, x.S.Room2);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await ApproveAsync(x.Delegate, t)); // before: no approve right
        var del = Guid.Parse((string)(await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today, x.Today.AddDays(3), [x.O.Org.SiteId])))["id"]!);

        var approved = await R2.OkJsonAsync(await ApproveAsync(x.Delegate, t));
        Assert.Equal("approved", (string)approved["status"]!);
        Assert.Equal("Dee Delegate", (string)approved["approverName"]!);
        var ev = await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT actor_name || '|' || actor_kind || '|' || coalesce(actor_role_snapshot, '') FROM audit.audit_event WHERE entity_type = 'asset_transfer' AND entity_id = @t AND action LIKE '%approved' ORDER BY seq DESC LIMIT 1",
            ("t", t.Id)));
        Assert.StartsWith("Dee Delegate|user|", ev);
        Assert.Contains("delegate on behalf of " + R2.Admin2Name, ev, StringComparison.Ordinal);
        // the delegation is listed for both people, active
        var mine = await R2.OkArrayAsync(await x.Delegate.GetAsync("/api/v1/delegations"));
        Assert.Equal("active", (string)mine.Single(d => (string)d!["id"]! == del.ToString())!["status"]!);
        // the delegate gained approve only: no other right of the administrator
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Delegate.GetAsync("/api/v1/users"));
    }

    [Fact] // PLT-17 AC2: a delegation that ended yesterday or starts tomorrow has no effect: refused
    public async Task PLT17_AC2_GivenDelegationOutsidePeriod_WhenDelegateApproves_ThenRefused()
    {
        var x = await SetupAsync("r6-del");
        var t = await TransferAsync(x, x.Ada, x.S.Room1, x.S.Room2);
        var future = Guid.Parse((string)(await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today.AddDays(1), x.Today.AddDays(5), null)))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await ApproveAsync(x.Delegate, t));
        Assert.Equal("scheduled", (string)(await R2.OkJsonAsync(await x.Bea.GetAsync($"/api/v1/delegations/{future}")))["status"]!);
        // a period that ended yesterday (dates moved by setup statement: the API refuses periods starting in the past)
        await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ExecAsync(c, "UPDATE app.delegation SET starts_on = @s, ends_on = @e, row_version = row_version + 1 WHERE id = @id",
            ("s", x.Today.AddDays(-5)), ("e", x.Today.AddDays(-1)), ("id", future)), commit: true);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await ApproveAsync(x.Delegate, t));
        Assert.Equal("ended", (string)(await R2.OkJsonAsync(await x.Bea.GetAsync($"/api/v1/delegations/{future}")))["status"]!);
        // the API refuses a period starting in the past or ending before it starts
        var bad = await R4Assets.ProblemAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today.AddDays(-1), x.Today.AddDays(2), null), (HttpStatusCode)422);
        Assert.NotNull(bad["errors"]!["startsOn"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today.AddDays(3), x.Today.AddDays(2), null), (HttpStatusCode)422))["errors"]!["endsOn"]);
    }

    [Fact] // PLT-17 AC3: a delegation limited to site 1 does not let the delegate approve at site 2
    public async Task PLT17_AC3_GivenDelegationForSite1_WhenDelegateApprovesAtSite2_ThenRefused()
    {
        var x = await SetupAsync("r6-del");
        var site2Room2 = await fx.LocationAsync(x.O.Org.OrgId, x.S.Site2, "Bay " + Guid.NewGuid().ToString("N")[..4]);
        var atSite2 = await TransferAsync(x, x.Ada, x.S.Site2Room, site2Room2);
        var atSite1 = await TransferAsync(x, x.Ada, x.S.Room1, x.S.Room2);
        await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today, x.Today.AddDays(2), [x.O.Org.SiteId]));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await ApproveAsync(x.Delegate, atSite2));
        Assert.Equal("requested", (string)(await R2.OkJsonAsync(await x.Ada.GetAsync($"/api/v1/transfers/{atSite2.Id}")))["status"]!);
        Assert.Equal("approved", (string)(await R2.OkJsonAsync(await ApproveAsync(x.Delegate, atSite1)))["status"]!); // control: site 1 works
    }

    [Fact] // PLT-17 AC4: creation and revocation are audited; the revocation applies on the next request
    public async Task PLT17_AC4_GivenDelegation_WhenCreatedThenRevoked_ThenBothAuditedAndRevocationImmediate()
    {
        var x = await SetupAsync("r6-del");
        var t = await TransferAsync(x, x.Ada, x.S.Room1, x.S.Room2);
        var id = Guid.Parse((string)(await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today, x.Today.AddDays(7), null)))["id"]!);
        Assert.Contains("transfers.approve", (await R2.OkJsonAsync(await x.Delegate.GetAsync("/api/v1/auth/me")))["permissions"]!.AsArray().Select(p => (string)p!));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Bea.PostAsync($"/api/v1/delegations/{id}/revoke", new { reason = "Back early" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await ApproveAsync(x.Delegate, t));
        Assert.DoesNotContain("transfers.approve", (await R2.OkJsonAsync(await x.Delegate.GetAsync("/api/v1/auth/me")))["permissions"]!.AsArray().Select(p => (string)p!));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, x.O.Org.OrgId, "delegation.created", id));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'delegation.revoked' AND entity_id = @id AND reason = 'Back early'", ("id", id)));
        // only the approver (or an administrator of delegations) may revoke; the delegate cannot
        var other = Guid.Parse((string)(await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today, x.Today.AddDays(1), null)))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Delegate.PostAsync($"/api/v1/delegations/{other}/revoke", new { reason = "Not mine to end" }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await x.Bea.PostAsync($"/api/v1/delegations/{id}/revoke", new { reason = "Again" }));
    }

    [Fact] // PLT-17 AC5: separation of duties: a delegate who created the change cannot approve it; nor can a delegate approve the delegator's own change on their behalf
    public async Task PLT17_AC5_GivenDelegateWhoCreatedTheChange_WhenApprovingAsDelegate_ThenRefused()
    {
        var x = await SetupAsync("r6-del", BaselineRoles.Planner); // planners request transfers, they do not approve them
        await R3.CreatedJsonAsync(await DelegateAsync(x.Bea, x.DelegateId, x.Today, x.Today.AddDays(2), null));
        var own = await TransferAsync(x, x.Delegate, x.S.Room1, x.S.Room2);
        var refused = await ApproveAsync(x.Delegate, own);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("different person", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // no self-delegation, no re-delegation (the delegate's delegated rights are not their own)
        Assert.NotNull((await R4Assets.ProblemAsync(await DelegateAsync(x.Bea, x.O.Admin2Id, x.Today, x.Today.AddDays(1), null), (HttpStatusCode)422))["errors"]!["delegateId"]);
        var redelegate = await DelegateAsync(x.Delegate, x.O.Org.TechId, x.Today, x.Today.AddDays(1), null);
        Assert.NotNull((await R4Assets.ProblemAsync(redelegate, (HttpStatusCode)422))["errors"]!["areas"]);
        // delegating for someone else needs delegations.administer
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await DelegateAsync(x.Delegate, x.O.Org.TechId, x.Today, x.Today.AddDays(1), null, delegatorId: x.O.Admin2Id));
    }

    [Fact] // PLT-17 AC5 strict: only the delegator's delegation, and the delegator requested the change: refused with the separation-of-duties message
    public async Task PLT17_AC5_GivenOnlyRequestersDelegation_WhenDelegateApprovesRequestersChange_ThenRefused()
    {
        var x = await SetupAsync("r6-del-sod");
        await R3.CreatedJsonAsync(await DelegateAsync(x.Ada, x.DelegateId, x.Today, x.Today.AddDays(2), null));
        var adas = await TransferAsync(x, x.Ada, x.S.Room1, x.S.Room2);
        var res = await ApproveAsync(x.Delegate, adas);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("person you act for", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("requested", (string)(await R2.OkJsonAsync(await x.Ada.GetAsync($"/api/v1/transfers/{adas.Id}")))["status"]!);
    }

    [Fact] // PLT-17 organization isolation: B's delegation id from A is a 404 identical to a never-existing id; nothing changes in B
    public async Task PLT17_GivenOrgBDelegation_WhenOrgARequests_Then404()
    {
        var x = await SetupAsync("r6-del");
        var b = await SetupAsync("r6-del-b");
        var idB = Guid.Parse((string)(await R3.CreatedJsonAsync(await DelegateAsync(b.Bea, b.DelegateId, b.Today, b.Today.AddDays(2), null)))["id"]!);
        foreach (var (m, p, body) in new (HttpMethod, string, object?)[] { (HttpMethod.Get, "/api/v1/delegations/{d}", null), (HttpMethod.Post, "/api/v1/delegations/{d}/revoke", new { reason = "x" }) })
        {
            var cross = await x.Ada.SendAsync(m, p.Replace("{d}", idB.ToString()), body);
            var never = await x.Ada.SendAsync(m, p.Replace("{d}", Ids.New().ToString()), body);
            Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
            var c1 = (JsonNode.Parse(await cross.Content.ReadAsStringAsync()) as JsonObject)!;
            var c2 = (JsonNode.Parse(await never.Content.ReadAsStringAsync()) as JsonObject)!;
            c1.Remove("traceId");
            c2.Remove("traceId");
            Assert.Equal(c2.ToJsonString(), c1.ToJsonString());
        }

        Assert.Equal("active", (string)(await R2.OkJsonAsync(await b.Bea.GetAsync($"/api/v1/delegations/{idB}")))["status"]!);
        // a person of A cannot be named as delegate in B's organization and vice versa
        Assert.NotNull((await R4Assets.ProblemAsync(await DelegateAsync(x.Bea, b.DelegateId, x.Today, x.Today.AddDays(1), null), (HttpStatusCode)422))["errors"]!["delegateId"]);
    }
}
