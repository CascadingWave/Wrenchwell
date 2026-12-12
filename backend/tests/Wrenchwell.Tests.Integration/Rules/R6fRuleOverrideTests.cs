using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Rules;

/// <summary>
/// Gate 4 Compliance/Security fix loop, round R6f (decision D84): finding 5 (organization overrides of security and limit
/// rule sets, back-dated effective dates) and observation 7 (creator-cannot-approve was switchable for rule-set and
/// retention-policy approvals). Red before the fix, green after; each with a control.
/// </summary>
public sealed class R6fRuleOverrideTests(TestDatabase fx)
{
    private const string OverridableSet = "assets.warranty_defaults";

    private static object Draft(string name, DateOnly effectiveFrom, string citation, string key = "warranty.default_alert_lead_days", decimal value = 21m) => new
    {
        name, effectiveFrom, sourceCitation = citation,
        values = new[] { new { key, number = (decimal?)value, @bool = (bool?)null, text = (string?)null, date = (string?)null, json = (string?)null, unit = "days", citation = (string?)null } },
    };

    [Theory] // R6f finding 5 (Medium): security, identity and request-limit rule sets are platform-only; an organization draft is refused with the reason
    [InlineData("platform.security_defaults", "badge.session_minutes")]
    [InlineData("platform.identity_defaults", "api_key.max_lifetime_days")]
    [InlineData("platform.request_limits", "http.client_requests_per_window")]
    public async Task R6f_F5_GivenSecurityOrLimitRuleSet_WhenOrganizationDrafts_ThenRefusedAndNothingWritten(string set, string key)
    {
        var o = await R2.OrgAsync(fx, "r6f-rules");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var res = await admin.PostAsync("/api/v1/rules/drafts", Draft(set, today.AddDays(1), "QA override attempt", key, 999m));
        await R2.AssertStatusAsync((HttpStatusCode)422, res);
        Assert.Contains("cannot be overridden", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.rule_set WHERE org_id = @o AND name = @n", ("o", o.Org.OrgId), ("n", set)));
    }

    [Fact] // R6f finding 5 (Medium): an organization version cannot start before the organization's business date (no back-dating); today and later are accepted
    public async Task R6f_F5_GivenBackDatedEffectiveFrom_WhenOrganizationDrafts_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r6f-rules");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var res = await admin.PostAsync("/api/v1/rules/drafts", Draft(OverridableSet, today.AddDays(-1), "QA back-dated"));
        await R2.AssertStatusAsync((HttpStatusCode)422, res);
        Assert.Contains("effectiveFrom", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.rule_set WHERE org_id = @o AND source_citation = 'QA back-dated'", ("o", o.Org.OrgId)));

        // control: an overridable set from today is accepted as a draft
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/rules/drafts", Draft(OverridableSet, today, "QA from today")));
    }

    [Fact] // R6f observation 7: with the organization setting Off, the creator still cannot approve their own rule-set draft (hard-coded separation)
    public async Task R6f_Obs7_GivenCreatorCannotApproveOff_WhenCreatorApprovesOwnRuleDraft_ThenStillForbidden()
    {
        var o = await R2.OrgAsync(fx, "r6f-separation");
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        await R2.OkJsonAsync(await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = false, note = "QA single administrator" }));
        try
        {
            var today = await fx.TodayAsync(o.Org.OrgId);
            var draft = (string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/rules/drafts", Draft(OverridableSet, today.AddDays(2), "QA own rule"))))["id"]!;
            await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/rules/versions/{draft}/approve", null));
            Assert.Equal("draft", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @id", ("id", Guid.Parse(draft)))));
            // control: another administrator approves it
            await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin2.PostAsync($"/api/v1/rules/versions/{draft}/approve", null));
        }
        finally
        {
            await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = true, note = "QA restored" });
        }
    }

    [Fact] // R6f observation 7: retention policy governs regulated records: with the setting Off the proposer still cannot approve their own version
    public async Task R6f_Obs7_GivenCreatorCannotApproveOff_WhenProposerApprovesOwnRetentionVersion_ThenStillForbidden()
    {
        var o = await R2.OrgAsync(fx, "r6f-separation");
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        await R2.OkJsonAsync(await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = false, note = "QA single administrator" }));
        try
        {
            var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, "user");
            var proposal = (string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/proposals",
                new { recordTypeId = typeId, periodValue = 9, periodUnit = "year", basis = "company_policy", sourceCitation = "QA own retention", effectiveFrom = (DateOnly?)null })))["id"]!;
            await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/records/proposals/{proposal}/approve", null));
            // control: a different administrator approves it
            await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/records/proposals/{proposal}/approve", null));
        }
        finally
        {
            await admin.PutAsync("/api/v1/settings/approvals", new { creatorCannotApprove = true, note = "QA restored" });
        }
    }
}
