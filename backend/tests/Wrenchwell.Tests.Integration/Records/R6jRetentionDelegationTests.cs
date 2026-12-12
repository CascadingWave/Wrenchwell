using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Records;

/// <summary>
/// Review fix round 2 (R6j, decision D90), item C3: releasing a legal hold and approving a purge policy through a
/// delegation on the creator's behalf counts as the creator acting (PLT-17, fixed separation of duties). D (Ada Admin)
/// places the hold or creates the purge policy and delegates records approval to E (a technician without approve rights);
/// E acting on D's behalf is refused and nothing changes; F (Bea Approver, her own records.approve) succeeds.
/// Red on 04b2a0f (dev_scratch\r6j\logs\red_c3.log), green after the fix.
/// </summary>
public sealed class R6jRetentionDelegationTests(TestDatabase fx)
{
    private static async Task<JsonObject> Ok(HttpResponseMessage res) => await R2.OkJsonAsync(res);

    private async Task<(ApprovalOrg O, ApiClient D, ApiClient F, ApiClient E)> DelegatedAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var d = await fx.AdminAsync(o);
        var f = await fx.Admin2Async(o);
        var email = $"eli.{Guid.NewGuid():N}"[..16] + $"@{o.Org.Code}.test";
        var eId = await fx.CreateUserAsync(o.Org.OrgId, "Eli Delegate", email, BaselineRoles.Technician);
        var today = await fx.TodayAsync(o.Org.OrgId);
        await R3.CreatedJsonAsync(await d.PostAsync("/api/v1/delegations", new
        {
            delegatorId = (Guid?)null, delegateId = eId, startsOn = today, endsOn = today.AddDays(3), areas = new[] { "records" }, allSites = true, siteIds = Array.Empty<Guid>(),
            reason = "Annual leave",
        }));
        return (o, d, f, await fx.SessionAsync(o.Org.Code, email));
    }

    [Fact] // PLT-17 AC5, PLT-23 AC4 (R6j C3): a delegate cannot release, on the placer's behalf, the hold the placer created; a separate approver can
    public async Task R6j_C3_GivenHoldPlacedByDelegator_WhenDelegateReleasesOnTheirBehalf_ThenForbiddenAndHoldStays()
    {
        var (o, d, f, e) = await DelegatedAsync("r6j-ret-hold");
        var holdId = Guid.Parse((string)(await Ok(await d.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = "R6j dispute" })))["id"]!);
        var rv = (int)(await Ok(await d.GetAsync($"/api/v1/records/holds/{holdId}")))["rowVersion"]!;

        var refused = await e.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Released on Ada's behalf", rowVersion = rv });
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, refused);
        var after = await Ok(await d.GetAsync($"/api/v1/records/holds/{holdId}"));
        Assert.Null(after["releasedAt"]);
        Assert.Equal(rv, (int)after["rowVersion"]!);
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "legal_hold.released", holdId));

        // control: F holds records.approve herself and did not place the hold
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await f.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Case closed", rowVersion = rv }));
        Assert.NotNull((await Ok(await d.GetAsync($"/api/v1/records/holds/{holdId}")))["releasedAt"]);
    }

    [Fact] // PLT-17 AC5, PLT-23 AC6 (R6j C3): a delegate cannot approve, on the creator's behalf, the purge policy the creator drafted; a separate approver can
    public async Task R6j_C3_GivenPurgePolicyCreatedByDelegator_WhenDelegateApprovesOnTheirBehalf_ThenForbiddenAndStillDraft()
    {
        var (o, d, f, e) = await DelegatedAsync("r6j-ret-purge");
        var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, RecordTypes.ExportManifest);
        var policyId = Guid.Parse((string)(await Ok(await d.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await Ok(await d.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        var rv = (int)(await Ok(await d.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!["rowVersion"]!;

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await e.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));
        var after = (JsonObject)(await Ok(await d.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!;
        Assert.Equal("draft", (string?)after["status"]);
        Assert.Equal(rv, (int)after["rowVersion"]!);
        Assert.Equal(0L, await R6.AuditCountAsync(fx, o.Org.OrgId, "purge_policy.approved", policyId));

        // control: F approves with her own grant
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await f.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));
        Assert.Equal("approved", (string?)(await Ok(await d.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!["status"]);
    }
}
