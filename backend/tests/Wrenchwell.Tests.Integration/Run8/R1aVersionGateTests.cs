using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// MOB-28 app version compatibility (D19, G12, R8-09; PushAndVersion VC-1..VC-7, PS4). RED until the gate exists.
/// The queue side (AC2 blocked_version) is a /mobile Jest concern; the server half asserted here is: 426 BEFORE
/// processing, nothing persisted, fail-closed on a missing header, pre-auth policy answers status only, and a
/// minimum change needs a different approver (A8 in <see cref="R8"/>).
/// </summary>
public sealed class R1aVersionGateTests(TestDatabase fx)
{
    [Fact] // MOB-28-AC1: below-minimum app gets 426 app_update_required BEFORE processing; no record created
    public async Task MOB28_AC1_GivenOldApp_WhenPosting_Then426AndNothingPersisted()
    {
        var o = await R2.OrgAsync(fx, "r8-vgate");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "vg1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8.SetMinVersionAsync(fx, o, R8.Platform, "1.2.0");

        var before = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_request"));
        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, "/api/v1/requests",
            new { title = "Old app probe", description = "QA MOB-28 AC1" }, appVersion: "1.1.9");
        Assert.Equal((HttpStatusCode)426, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("app_update_required", body, StringComparison.Ordinal);
        var after = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_request"));
        Assert.Equal(before, after);
    }

    [Fact] // PS4 fail closed: a bearer request without X-App-Version is 400 app_version_required; the web cookie path is untouched
    public async Task MOB28_PS4_GivenMissingVersionHeader_WhenBearerRequest_Then400AndWebUnaffected()
    {
        var o = await R2.OrgAsync(fx, "r8-vgate");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "vg2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config", appVersion: null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("app_version_required", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var admin = await fx.AdminAsync(o); // cookie request with no version header keeps working
        var web = await admin.GetAsync("/api/v1/requests");
        Assert.Equal(HttpStatusCode.OK, web.StatusCode);
    }

    [Fact] // MOB-28-AC3: pre-auth policy answers {status} only - no minimum, no server version, no tenant data
    public async Task MOB28_AC3_GivenAnonymousCaller_WhenVersionPolicy_ThenStatusOnly()
    {
        var res = await R8.Raw(fx).GetAsync("/api/v1/mobile/version-policy?platform=ios&version=0.0.1");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await R8.JsonAsync(res);
        Assert.True(body.ContainsKey("status"), "the answer names its status");
        Assert.Contains((string?)body["status"], new[] { "ok", "update_recommended", "update_required" });
        Assert.Single(body); // nothing else: no minimum number, no server version, no tenant data
    }

    [Fact] // MOB-28-AC3 rate limit: the pre-auth route is limited per address
    public async Task MOB28_AC3_GivenHammering_WhenOver60PerMinute_ThenRateLimited()
    {
        // Developer adjustment (R1a): the suite-wide host raises Web:AuthRequestsPerWindow to 100000
        // (TestEnvironment), so the hammering probe builds a host with the real values - the exact
        // CredentialRateLimitTests idiom - and simulates a client address.
        _ = fx.Api;
        var values = new Dictionary<string, string?> { ["Web:AuthRequestsPerWindow"] = "20", ["Web:AuthWindowSeconds"] = "60" };
        var host = fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:AuthRequestsPerWindow", "20");
            b.UseSetting("Web:AuthWindowSeconds", "60");
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
        });
        var before = Environment.GetEnvironmentVariable("WW_Web__AuthRequestsPerWindow");
        try
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", "20");
            _ = host.Server;
        }
        finally
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", before);
        }

        var http = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var limited = false;
        for (var i = 0; i < 40 && !limited; i++)
        {
            var res = await http.GetAsync("/api/v1/mobile/version-policy?platform=ios&version=9.9.9");
            limited = res.StatusCode == HttpStatusCode.TooManyRequests;
        }

        Assert.True(limited, "more than the per-address window of pre-auth version calls hits a 429");
    }

    [Fact] // MOB-28-AC4: the same Administrator cannot approve their own minimum-version draft; a second one can
    public async Task MOB28_AC4_GivenDraftByAdminA_WhenAdminAApproves_ThenRefusedAndSecondAdminSucceeds()
    {
        var o = await R2.OrgAsync(fx, "r8-vgate-appr");
        var admin = await fx.AdminAsync(o);
        // Developer adjustment (R1a): the drafts endpoint takes DraftRuleSetRequest(Name, EffectiveFrom, SourceCitation, Values)
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "mobile.app_version",
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA AC4 raise",
            values = new[] { new { key = "min_ios", text = "1.3.0" } },
        });
        Assert.True((int)res.StatusCode < 300, $"the draft is accepted ({(int)res.StatusCode})");
        var draft = await ApiClient.JsonAsync(res);
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        Assert.False(string.IsNullOrEmpty(versionId));

        var self = await admin.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA self approve" });
        Assert.True(self.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden or HttpStatusCode.Conflict,
            $"self-approval refused ({(int)self.StatusCode})");

        var admin2 = await fx.Admin2Async(o);
        var other = await admin2.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA second approve" });
        Assert.True((int)other.StatusCode < 300, $"a different Administrator approves ({(int)other.StatusCode})");
    }
}
