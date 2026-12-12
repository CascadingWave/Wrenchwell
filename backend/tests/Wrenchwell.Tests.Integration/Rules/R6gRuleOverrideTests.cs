using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Rules;

/// <summary>
/// Gate 4 fix round R6g (decision D87), from the integrator's /code-review medium self-check on f75d2a3: item 3 (the
/// operational limits and notification delivery limits are platform-only too) and item 4 (an organization version of a
/// platform-only set drafted or approved before the R6f fix can no longer be approved, and is ignored by the lookup).
/// </summary>
public sealed class R6gRuleOverrideTests(TestDatabase fx)
{
    private static object Draft(string name, DateOnly effectiveFrom, string key, decimal value) => new
    {
        name, effectiveFrom, sourceCitation = "QA override attempt",
        values = new[] { new { key, number = (decimal?)value, @bool = (bool?)null, text = (string?)null, date = (string?)null, json = (string?)null, unit = (string?)null, citation = (string?)null } },
    };

    [Theory] // R6g item 3: upload, page and import limits, and notification delivery limits, are platform-only; an organization draft is refused and nothing written
    [InlineData("platform.operational_defaults", "file.max_bytes")]
    [InlineData("platform.operational_defaults", "import.max_rows")]
    [InlineData("platform.notification_defaults", "notifications.delivery_batch_size")]
    [InlineData("platform.operations_defaults", "limit.import_rows")]
    public async Task R6g_3_GivenLimitRuleSet_WhenOrganizationDrafts_ThenRefusedAndNothingWritten(string set, string key)
    {
        var o = await R2.OrgAsync(fx, "r6g-rules");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var res = await admin.PostAsync("/api/v1/rules/drafts", Draft(set, today.AddDays(1), key, 999999999m));
        await R2.AssertStatusAsync((HttpStatusCode)422, res);
        Assert.Contains("cannot be overridden", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.rule_set WHERE org_id = @o AND name = @n", ("o", o.Org.OrgId), ("n", set)));
    }

    /// <summary>An organization version written the way the pre-fix DraftAsync (and ApproveAsync) wrote it.</summary>
    private Task<Guid> InsertOrgVersionAsync(Guid org, string set, string key, decimal value, DateOnly from, Guid? approvedBy) =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var version = new RuleSet
            {
                OrgId = org, Id = Ids.New(), Name = set, Version = 1, SourceCitation = "Written before R6g", EffectiveFrom = from,
                Status = approvedBy is null ? "draft" : "approved", ApprovedBy = approvedBy, ApprovedAt = approvedBy is null ? null : DateTimeOffset.UtcNow,
            };
            db.Add(version);
            db.Add(new RuleValue
            {
                OrgId = org, Id = Ids.New(), RuleSetId = version.Id, RuleKey = key, ValueKind = "number", ValueNumber = value, Citation = "Written before R6g", EffectiveFrom = from,
            });
            await db.SaveChangesAsync();
            return version.Id;
        });

    [Fact] // R6g item 4: a draft of a platform-only set written before the fix cannot be approved (409, still a draft, no approval audit)
    public async Task R6g_4_GivenPreFixDraftOfPlatformOnlySet_WhenApproved_ThenRefusedAndStillDraft()
    {
        var o = await R2.OrgAsync(fx, "r6g-rules-approve");
        var admin2 = await fx.Admin2Async(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var draft = await InsertOrgVersionAsync(o.Org.OrgId, "platform.security_defaults", "lockout.threshold", 1000m, today, null);

        var res = await admin2.PostAsync($"/api/v1/rules/versions/{draft}/approve", null);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, res);
        Assert.Contains("cannot be overridden", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("draft", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @id", ("id", draft))));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'rule_set.approved' AND entity_id = @id", ("id", draft)));

        // control: a draft of an overridable set written the same way is approved
        var overridable = await InsertOrgVersionAsync(o.Org.OrgId, "assets.warranty_defaults", "warranty.default_alert_lead_days", 21m, today, null);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin2.PostAsync($"/api/v1/rules/versions/{overridable}/approve", null));
    }

    [Fact] // R6g item 4: an approved organization version of a platform-only set (approved before the fix) no longer takes effect; the platform value answers
    public async Task R6g_4_GivenPreFixApprovedOverrideOfPlatformOnlySet_WhenLookedUp_ThenPlatformValueApplies()
    {
        var o = await R2.OrgAsync(fx, "r6g-rules-lookup");
        var admin = await fx.AdminAsync(o);
        var admin2Id = o.Admin2Id;
        var today = await fx.TodayAsync(o.Org.OrgId);
        var platform = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<decimal>(c,
            "SELECT v.value_number FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id WHERE s.org_id IS NULL AND s.name = 'platform.security_defaults' AND s.status = 'approved' AND v.rule_key = 'lockout.threshold'"));
        await InsertOrgVersionAsync(o.Org.OrgId, "platform.security_defaults", "lockout.threshold", 1000m, today, admin2Id);
        await InsertOrgVersionAsync(o.Org.OrgId, "platform.operational_defaults", "file.max_bytes", 999999999m, today, admin2Id);

        var lockout = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/rules/lookup?set=platform.security_defaults&key=lockout.threshold"));
        Assert.Equal(platform, (decimal)lockout["number"]!);
        var maxBytes = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/rules/lookup?set=platform.operational_defaults&key=file.max_bytes"));
        Assert.NotEqual(999999999m, (decimal)maxBytes["number"]!);
        // the rule set list does not present the ignored organization version as the current one
        var sets = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/rules/sets"));
        Assert.Equal("platform", (string?)sets.Single(s => (string)s!["name"]! == "platform.security_defaults")!["currentScope"]);

        // control: an approved organization version of an overridable set, written the same way, does take effect
        await InsertOrgVersionAsync(o.Org.OrgId, "assets.warranty_defaults", "warranty.default_alert_lead_days", 21m, today, admin2Id);
        var warranty = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/rules/lookup?set=assets.warranty_defaults&key=warranty.default_alert_lead_days"));
        Assert.Equal(21m, (decimal)warranty["number"]!);
    }
}
