using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using R4aQa = Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3, Orchestrator ruling CSE-FR3-5, QA qa27, red first, live HTTP half. A delegated grant counts for site-scoped checks of
/// exactly its verb, but NEVER satisfies an all-sites (organization-wide) requirement: the routes carrying OnAllSites (AllSitesFilter) decide on
/// the caller's OWN grants (EffectiveAccess.OwnSitesFor). Setup: Bea Approver (administrator, records/checklists/transfers approve on all sites)
/// delegates her approvals on ALL sites to Eli, a technician with no approve right of his own; Ada Admin creates the object, so the separation
/// of duties check (Eli acts for Bea, not for Ada) does not refuse and the all-sites rule is what is tested.
/// Red today: AllSitesFilter uses SitesFor, which counts the delegated all-sites grant, so Eli's release / approve / publish succeeds.
/// Each refusal asserts nothing changed, then Bea's own grant does the same action (control: the object was actionable).
/// Site-scoped control (green today and after): the same kind of delegation still lets Eli approve a transfer (transfers.approve is site scoped).
/// Unit half: Unit/Run7/FixR4OwnGrantsUnitTests; structural half: Structural/Run7FixR4Tests (qa27 amendment). Each test owns its organization.
/// </summary>
public sealed class FixR4OwnGrantsTests(TestDatabase fx)
{
    private sealed record Setup(ApprovalOrg O, ApiClient Ada, ApiClient Bea, Guid EliId, ApiClient Eli, DateOnly Today);

    private static async Task<JsonObject> Ok(HttpResponseMessage res) => await R2.OkJsonAsync(res);

    /// <summary>A fresh organization, Ada, Bea and Eli (technician); Bea delegates <paramref name="areas"/> on all sites to Eli, in period now.</summary>
    private async Task<Setup> DelegatedAsync(string key, params string[] areas)
    {
        var o = await R2.OrgAsync(fx, key + "-" + Guid.NewGuid().ToString("N")[..6]);
        var ada = await fx.AdminAsync(o);
        var bea = await fx.Admin2Async(o);
        var email = $"eli.{Guid.NewGuid():N}"[..16] + $"@{o.Org.Code}.test";
        var eliId = await fx.CreateUserAsync(o.Org.OrgId, "Eli Delegate", email, BaselineRoles.Technician);
        var eli = await fx.SessionAsync(o.Org.Code, email);
        var today = await fx.TodayAsync(o.Org.OrgId);

        var before = (await Ok(await eli.GetAsync("/api/v1/auth/me")))["permissions"] as JsonArray ?? [];
        foreach (var area in areas)
        {
            Assert.False(before.Any(p => (string?)p == $"{area}.approve"), $"setup: Eli holds no own {area}.approve");
        }

        var del = await bea.PostAsync("/api/v1/delegations", new
        {
            delegatorId = (Guid?)null, delegateId = eliId, startsOn = today, endsOn = today.AddDays(3), areas, allSites = true, siteIds = Array.Empty<Guid>(),
            reason = "Annual leave (QA CSE-FR3-5)",
        });
        Assert.True(del.StatusCode == HttpStatusCode.Created, $"setup: Bea's all-sites delegation of [{string.Join(", ", areas)}] is created: {(int)del.StatusCode} {await del.Content.ReadAsStringAsync()}");
        var perms = ((await Ok(await eli.GetAsync("/api/v1/auth/me")))["permissions"] as JsonArray ?? []).Select(p => (string?)p).ToList();
        foreach (var area in areas)
        {
            Assert.True(perms.Contains($"{area}.approve"), $"setup: the delegated {area}.approve is in force for Eli: [{string.Join(", ", perms)}]");
        }

        return new Setup(o, ada, bea, eliId, eli, today);
    }

    [Fact] // CSE-FR3-5: a delegated records.approve (all sites) does not release a legal hold (OnAllSites): 403, the hold stays active; site-scoped control: the same delegation of transfers lets Eli approve a transfer
    public async Task CSE_FR3_5_GivenDelegatedRecordsApproveOnly_WhenDelegateReleasesHold_ThenForbiddenAndHoldStays()
    {
        var x = await DelegatedAsync("r7own-hold", "records", "transfers");
        var holdId = Guid.Parse((string)(await Ok(await x.Ada.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = x.O.Org.TechId, reason = "QA CSE-FR3-5 dispute" })))["id"]!);
        var rv = (int)(await Ok(await x.Ada.GetAsync($"/api/v1/records/holds/{holdId}")))["rowVersion"]!;

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Eli.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Released as Bea's delegate", rowVersion = rv }));
        var after = await Ok(await x.Ada.GetAsync($"/api/v1/records/holds/{holdId}"));
        Assert.Null(after["releasedAt"]);
        Assert.Equal(rv, (int)after["rowVersion"]!);
        Assert.Equal(0L, await R6.AuditCountAsync(fx, x.O.Org.OrgId, "legal_hold.released", holdId));

        // site-scoped control (the ruling keeps delegations for site-scoped checks): Eli approves Ada's transfer as Bea's delegate
        var s = await fx.StructureAsync(x.O);
        var tag = "OWN-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var asset = await R4Assets.CreateAssetAsync(x.Ada, R4Assets.NewAsset(s.PumpClass, s.Room1, "Own-grants pump " + tag, tag));
        var reason = await fx.ListValueAsync(x.O.Org.OrgId, "Transfer reason", "relocation");
        var t = await R3.CreatedJsonAsync(await x.Ada.PostAsync("/api/v1/transfers", new { assetId = asset, toLocationId = s.Room2, reasonValueId = reason, childrenFollow = false }));
        var transferId = Guid.Parse((string)t["id"]!);
        var trv = (int)(await Ok(await x.Ada.GetAsync($"/api/v1/transfers/{transferId}")))["rowVersion"]!;
        var approved = await Ok(await x.Eli.PostAsync($"/api/v1/transfers/{transferId}/approve", new { rowVersion = trv }));
        Assert.Equal("approved", (string)approved["status"]!);

        // control: Bea's own records.approve (all sites) releases the same hold
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Bea.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Case closed", rowVersion = rv }));
        Assert.NotNull((await Ok(await x.Ada.GetAsync($"/api/v1/records/holds/{holdId}")))["releasedAt"]);
    }

    [Fact] // CSE-FR3-5: a delegated records.approve (all sites) does not approve a purge policy (OnAllSites): 403, the policy stays draft
    public async Task CSE_FR3_5_GivenDelegatedRecordsApproveOnly_WhenDelegateApprovesPurgePolicy_ThenForbiddenAndStillDraft()
    {
        var x = await DelegatedAsync("r7own-purge", "records");
        var typeId = await fx.RecordTypeIdAsync(x.O.Org.OrgId, RecordTypes.ExportManifest);
        var policyId = Guid.Parse((string)(await Ok(await x.Ada.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await Ok(await x.Ada.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        var rv = (int)(await Ok(await x.Ada.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!["rowVersion"]!;

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Eli.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));
        var after = (JsonObject)(await Ok(await x.Ada.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!;
        Assert.Equal("draft", (string?)after["status"]);
        Assert.Equal(rv, (int)after["rowVersion"]!);
        Assert.Equal(0L, await R6.AuditCountAsync(fx, x.O.Org.OrgId, "purge_policy.approved", policyId));

        // control: Bea's own records.approve approves it
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Bea.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));
        Assert.Equal("approved", (string?)(await Ok(await x.Ada.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!["status"]);
    }

    [Fact] // CSE-FR3-5: a delegated records.approve (all sites) does not approve a retention policy proposal (OnAllSites): 403, the proposal stays pending
    public async Task CSE_FR3_5_GivenDelegatedRecordsApproveOnly_WhenDelegateApprovesRetentionProposal_ThenForbiddenAndStillPending()
    {
        var x = await DelegatedAsync("r7own-prop", "records");
        var typeId = await fx.RecordTypeIdAsync(x.O.Org.OrgId, RecordTypes.ExportManifest);
        var proposalId = (string)(await Ok(await x.Ada.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = 10, periodUnit = "year", basis = "company_policy", sourceCitation = "QA CSE-FR3-5 policy", effectiveFrom = (DateOnly?)null })))["id"]!;

        async Task<string?> StatusAsync() =>
            (string?)(await R2.OkArrayAsync(await x.Ada.GetAsync("/api/v1/records/proposals"))).Single(p => (string?)p!["id"] == proposalId)!["status"];

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await x.Eli.PostAsync($"/api/v1/records/proposals/{proposalId}/approve", null));
        Assert.Equal("pending", await StatusAsync());

        // control: Bea's own records.approve approves it
        await Ok(await x.Bea.PostAsync($"/api/v1/records/proposals/{proposalId}/approve", null));
        Assert.NotEqual("pending", await StatusAsync());
    }

    [Fact] // CSE-FR3-5: a delegated checklists.approve (all sites) does not publish a checklist template version (OnAllSites, CSE-6): 403, the version stays draft
    public async Task CSE_FR3_5_GivenDelegatedChecklistsApproveOnly_WhenDelegatePublishes_ThenForbiddenAndStillDraft()
    {
        var x = await DelegatedAsync("r7own-chk", "checklists");
        var (t, v) = await R4aQa.DraftAsync(x.Ada, R4aQa.Unique("CSE-FR3-5 walk"), [R4aQa.Step("check", "Guard in place")]);

        var refused = await R4aQa.PublishAsync(x.Eli, t, v, rvFrom: x.Ada);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, refused);
        Assert.Equal("draft", (string?)(await R4aQa.VersionAsync(x.Ada, t, v))["state"]);

        // control: Bea's own checklists.approve publishes it
        await R2.AssertStatusAsync(HttpStatusCode.OK, await R4aQa.PublishAsync(x.Bea, t, v, rvFrom: x.Ada));
        Assert.Equal("published", (string?)(await R4aQa.VersionAsync(x.Ada, t, v))["state"]);
    }
}
