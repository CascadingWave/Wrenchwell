using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a (K8-59, found by the R3 real-API contract run - R3ContractTests.R3_GivenNoValidBearer...): an EXPIRED (or invalid)
/// bearer on an unsafe replay must answer 401, never 403. The app's queue maps 401 to blocked_auth (refresh, then retry) and 403
/// to quarantined ("real work that lost authority", queue/index.ts); signatures and closeouts are never replayed out of
/// quarantine (K8-26). A technician offline longer than the 15-minute access lifetime always comes back with an expired token,
/// so a 403 here would strand valid regulated entries. Cause: a bearer that did not authenticate fell through to the cookie
/// CSRF check, which refuses an unsafe request without the double-submit token with 403.
/// </summary>
public sealed class R4aExpiredBearerTests(TestDatabase fx)
{
    [Fact] // the field case: a REAL access token past its expiry, on unsafe replay routes -> 401 and nothing changes
    public async Task K859_GivenExpiredAccessToken_WhenUnsafeOpReplayed_Then401AndNothingApplied()
    {
        var x = await WoQa.SetupAsync(fx, "r8-expired-bearer");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "exp", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var (template, _) = await R4bQa.TemplateAsync(x, "R4a expired bearer", [R4aQa.Step("check", "Guard in place")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, template, u.Id, title: "R4a expired bearer");
        var before = await fx.DbStatusAsync(x.Org, wo);

        // the access token's lifetime ends (exactly what 15 minutes offline does); the refresh token is untouched
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.session SET access_expires_at = now() - interval '1 minute' WHERE mobile_device_id = @d AND ended_at IS NULL",
            ("d", s.DeviceId)));

        var transition = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"/api/v1/work-orders/{wo}/transitions",
            new { transition = "start", rowVersion = 1, occurredAt = DateTimeOffset.UtcNow.ToString("o") }, operationId: Guid.CreateVersion7().ToString());
        Assert.True(transition.StatusCode == HttpStatusCode.Unauthorized,
            $"an expired bearer must answer 401 (refresh + retry), not {(int)transition.StatusCode} (the app would quarantine the op)");
        var note = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"/api/v1/work-orders/{wo}/comments",
            new { body = "offline note", id = Guid.CreateVersion7() }, operationId: Guid.CreateVersion7().ToString());
        Assert.True(note.StatusCode == HttpStatusCode.Unauthorized, $"note replay with an expired bearer: expected 401, got {(int)note.StatusCode}");

        Assert.Equal(before, await fx.DbStatusAsync(x.Org, wo)); // nothing was applied
    }

    [Fact] // the guard that must survive the fix: a bearer request that ALSO carries a browser session cookie gets no CSRF exemption
    public async Task K859_GivenBearerHeaderPlusSessionCookieWithoutXsrf_WhenUnsafePost_ThenStill403()
    {
        var res = await R8.Raw(fx).SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/work-orders")
        {
            Headers = { { "Authorization", "Bearer not-a-token" }, { "Cookie", "ww_session=forged" } },
            Content = System.Net.Http.Json.JsonContent.Create(new { }),
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
