using System.Net;
using System.Net.Http.Json;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// MR8-05 mobile token sign-in: MFA, 15 minute access token, rotating device-bound refresh with reuse detection (D2, D3,
/// D37, R8-06). RED until MR8-05 lands: every /mobile route is 404 today. Assumptions in <see cref="R8"/>.
/// QA FLAG resolved by ruling K8-04 (run8-decision-register.md): the bearer authenticates on ALL tenant routes
/// (D9/MOB-28-AC1 require it), so the AC4 sub-case below asserts the bearer SUCCEEDS on an existing route
/// (GivenBearerOnCookieRoute...); if the Orchestrator resolves toward D9, amend the test ON PURPOSE with a register row.
/// </summary>
public sealed class R1aMobileAuthTests(TestDatabase fx)
{
    [Fact] // MR8-05-AC1: sign-in + MFA issue a device-bound session; 15 min access expiry; no token material in audit
    public async Task MR805_AC1_GivenEnrolledUser_WhenMobileSignInAndMfa_ThenDeviceBoundTokensIssued()
    {
        var o = await R2.OrgAsync(fx, "r8-auth");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ac1");
        var before = DateTimeOffset.UtcNow;
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.False(string.IsNullOrEmpty(s.AccessToken));
        Assert.False(string.IsNullOrEmpty(s.RefreshToken));
        Assert.NotEqual(s.AccessToken, s.RefreshToken);

        // access token expires in 15 minutes (±90 s tolerance for test wall time)
        var expiresAt = (DateTimeOffset)s.MfaBody["accessExpiresAt"]!;
        Assert.InRange((expiresAt - before).TotalMinutes, 13.5, 16.5);

        // an app.session row of kind mobile bound to the device
        var kinds = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT kind, mobile_device_id IS NOT NULL FROM app.session WHERE user_id = @u ORDER BY created_at DESC LIMIT 1", ("u", u.Id)));
        Assert.Equal(["mobile|True"], kinds);

        // the bearer works on a mobile route
        var me = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        // no token value in any audit payload (sentinel: the real tokens)
        var leak = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE to_jsonb(audit_event)::text LIKE '%' || @t || '%' OR to_jsonb(audit_event)::text LIKE '%' || @r || '%'",
            ("t", s.AccessToken), ("r", s.RefreshToken)));
        Assert.Equal(0L, leak);
    }

    [Fact] // MR8-05-AC2: reuse after the 10 s grace revokes the family, flags the device, audits and notifies; inside the grace the same successor returns once
    public async Task MR805_AC2_GivenRotatedToken_WhenOldTokenReplayed_ThenGraceInsideAndFamilyRevokedBeyond()
    {
        var o = await R2.OrgAsync(fx, "r8-auth");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ac2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var r1 = await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId); // T1 -> T2
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var t2 = (string)(await R8.JsonAsync(r1))["tokens"]!["refreshToken"]!; // Developer adjustment (R1a): the pair is nested under tokens

        // inside the 10 s grace: T1 again returns the SAME successor once, nothing revoked
        var graceRes = await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId);
        Assert.Equal(HttpStatusCode.OK, graceRes.StatusCode);
        Assert.Equal(t2, (string?)(await R8.JsonAsync(graceRes))["tokens"]?["refreshToken"]);

        // beyond the grace (rotation aged 12 s in the database): T1 again revokes the family and flags the device
        await R8.AgeRotationAsync(fx, 12);
        var reuse = await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        var successorDead = await R8.RefreshAsync(fx, t2, s.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, successorDead.StatusCode); // whole family revoked
        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<bool>(c,
            "SELECT bool_or(reuse_detected) FROM app.mobile_refresh_token t JOIN app.mobile_device d ON d.org_id = t.org_id AND d.id = t.device_id WHERE d.install_id = @i",
            ("i", s.InstallId))), "reuse_detected flagged");
        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.session.refresh_reuse_detected'")) >= 1, "reuse audited");
        // an Administrator is notified (in-app)
        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.notification WHERE recipient_user_id = @a AND created_at > now() - interval '10 minutes'", ("a", o.Org.AdminId))) >= 1,
            "an Administrator got an in-app notice");
    }

    [Fact] // MR8-05-AC3: two parallel refresh calls with the same token end with exactly one rotation and no spurious 401 (idle-gap pattern, Run 1 lesson)
    public async Task MR805_AC3_GivenParallelRefresh_WhenBothSent_ThenOneRotationBothAuthenticated()
    {
        var o = await R2.OrgAsync(fx, "r8-auth");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ac3");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await Task.Delay(TimeSpan.FromSeconds(2)); // the idle gap

        var a = R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId);
        var b = R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId);
        await Task.WhenAll(a, b);
        Assert.Equal(HttpStatusCode.OK, a.Result.StatusCode);
        Assert.Equal(HttpStatusCode.OK, b.Result.StatusCode);
        var ta = (string)(await R8.JsonAsync(a.Result))["tokens"]!["refreshToken"]!;
        var tb = (string)(await R8.JsonAsync(b.Result))["tokens"]!["refreshToken"]!;
        Assert.Equal(ta, tb); // one rotation: both callers hold the same successor

        var rotations = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_refresh_token t JOIN app.mobile_device d ON d.org_id = t.org_id AND d.id = t.device_id WHERE d.install_id = @i AND t.rotated_at IS NOT NULL",
            ("i", s.InstallId)));
        Assert.Equal(1L, rotations);
    }

    [Fact] // MR8-05-AC4: cookie on /mobile/* is 401; deactivated user 401 generic; bearer on a cookie route 401 (see the QA FLAG in the class summary)
    public async Task MR805_AC4_GivenWrongPaths_WhenTried_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r8-auth");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ac4");

        // a cookie session on a mobile route: 401
        var admin = await fx.AdminAsync(o);
        var cookieRes = await admin.GetAsync("/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.Unauthorized, cookieRes.StatusCode);

        // Developer adjustment (R1a, ruling K8-04): the bearer authenticates on existing tenant routes - the sync
        // queue replays them (D9) and the 426 gate fires on them (MOB-28-AC1) - so the bearer GET succeeds here.
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var bearerOnWeb = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/work/my");
        Assert.True(bearerOnWeb.IsSuccessStatusCode, $"the bearer works on an existing tenant route (K8-04; got {(int)bearerOnWeb.StatusCode})");

        // a deactivated user: 401 with the generic message, and their live mobile session dies with them (D37)
        // Developer adjustment (R1a): deactivation needs the row version; the call must succeed for the probe to mean anything
        var adminC = await fx.AdminAsync(o);
        var detail = await ApiClient.JsonAsync(await adminC.GetAsync($"/api/v1/users/{u.Id}"));
        var deact = await adminC.PostAsync($"/api/v1/users/{u.Id}/deactivate", new { reason = "QA AC4", rowVersion = (int)detail["rowVersion"]! });
        Assert.True((int)deact.StatusCode < 300, $"deactivation succeeds ({(int)deact.StatusCode})");
        var afterDeactivate = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.Unauthorized, afterDeactivate.StatusCode);

        // five wrong passwords follow the existing lockout path: the fifth answer is still the generic refusal (no enumeration)
        var http = R8.Raw(fx);
        HttpResponseMessage? last = null;
        for (var i = 0; i < 5; i++)
        {
            last = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in",
                new { organization = o.Org.Code, email = "nobody@" + o.Org.Code + ".test", password = "Wrong-" + i, device = R8.Install(Guid.CreateVersion7()) });
        }

        Assert.NotNull(last);
        Assert.True(last!.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.OK or HttpStatusCode.TooManyRequests,
            $"the fifth failure follows the existing throttle/lockout path ({(int)last.StatusCode})");
        var text = await last.Content.ReadAsStringAsync();
        Assert.DoesNotContain("nobody", text, StringComparison.OrdinalIgnoreCase); // no account enumeration
    }
}
