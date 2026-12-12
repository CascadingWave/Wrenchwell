using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4b, the server half of K8-63(2) (QA Engineer, mobile half; RED FIRST). GET /api/v1/mobile/config (MobileEndpoints.cs,
/// SignedIn + MobileBearerOnly, MobileConfigService.ConfigAsync) gains, ADDITIVELY:
///   mode         the CALLER'S OWN device's mode (personal | workstation; admin-set through PUT /devices/{id}/mode, K8-57) -
///                personal for a new device, workstation after the administrator's PUT; a device the bearer is not on never
///                leaks into it.
///   pushProvider the organization's IN-FORCE push provider (fake | expo | fcm_apns | cw_relay) - null while push is off (no
///                approved enabling version, or a pending proposal only); the provider once a second administrator approved
///                the enable; NEVER the credential (K8-56 credential_enc stays server-side).
/// The app reads both there (the token source follows the provider, K8-63 3; the workstation flow follows the mode). Every
/// other config member stays (the existing R1a/R4a tests pin them). Reached by URL only, so this compiles before R4b.
/// K8-109 B1 / K8-110 (W6-F, disclosed QA edit): only "fake" has a sender, so K863_GivenPushOffThenProposedThenApproved enables the
/// fake and stores its credential sentinel through a disabled fcm_apns configuration.
/// </summary>
public sealed class R4bMobileConfigTests(TestDatabase fx)
{
    private const string Config = "/api/v1/mobile/config";
    private const string Credential = "qa-push-credential-SENTINEL-7f3a";

    private static string ModeUrl(Guid id) => $"/api/v1/devices/{id}/mode";

    private async Task<(JsonObject Body, string Raw)> ConfigAsync(R8.MobileSession s)
    {
        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, Config);
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /mobile/config answers 200 (got {(int)res.StatusCode}: {raw})");
        return ((JsonObject)JsonNode.Parse(raw)!, raw);
    }

    [Fact] // K8-63(2) mode: personal by default; workstation after the administrator's PUT /devices/{id}/mode
    public async Task K863_GivenNewDevice_WhenAdminSetsWorkstation_ThenConfigCarriesTheDevicesOwnMode()
    {
        var o = await R2.OrgAsync(fx, "r8-cfg-mode");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cm1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var (before, _) = await ConfigAsync(s);
        Assert.True(before.ContainsKey("mode"), "the mobile config carries the device's mode (K8-63 2)");
        Assert.Equal("personal", (string?)before["mode"]);

        var admin = await fx.AdminAsync(o);
        var put = await admin.PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" });
        Assert.True((int)put.StatusCode < 300, $"administrator sets the mode ({(int)put.StatusCode}: {await put.Content.ReadAsStringAsync()})");

        var (after, _) = await ConfigAsync(s);
        Assert.Equal("workstation", (string?)after["mode"]);
        Assert.True(after.ContainsKey("workstationIdleMinutes"), "the idle value the workstation uses stays in the config");
    }

    [Fact] // K8-63(2) mode is the CALLER'S device: another device of the same organization switched to workstation does not leak
    public async Task K863_GivenAnotherDeviceInWorkstation_WhenConfigRead_ThenOwnDeviceStillPersonal()
    {
        var o = await R2.OrgAsync(fx, "r8-cfg-mode");
        var a = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cm2");
        var b = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cm3");
        var sa = await R8.MobileSignInAsync(fx, o.Org.Code, a);
        var sb = await R8.MobileSignInAsync(fx, o.Org.Code, b);

        var admin = await fx.AdminAsync(o);
        Assert.True((int)(await admin.PutAsync(ModeUrl(sb.DeviceId), new { mode = "workstation" })).StatusCode < 300);

        Assert.Equal("personal", (string?)(await ConfigAsync(sa)).Body["mode"]);
        Assert.Equal("workstation", (string?)(await ConfigAsync(sb)).Body["mode"]); // control: the detector sees a change
    }

    [Fact] // K8-63(2) pushProvider: null while push is off, null while only a proposal is pending, the provider once approved; never the credential
    public async Task K863_GivenPushOffThenProposedThenApproved_WhenConfigRead_ThenPushProviderFollowsTheInForceVersion()
    {
        var o = await R2.OrgAsync(fx, "r8-cfg-push");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cp1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var (off, _) = await ConfigAsync(s);
        Assert.True(off.ContainsKey("pushProvider"), "the mobile config carries pushProvider (null when push is off, K8-63 2)");
        Assert.Null((string?)off["pushProvider"]);

        // K8-109 B1 / K8-110 (W6-F, disclosed edit): fcm_apns has no sender and can no longer be enabled, so the proposal/approval flow
        // runs on the fake (the provider is not the point). The credential sentinel is still stored, encrypted, through a DISABLED
        // fcm_apns configuration (applies at once; push stays off) so "never the credential" keeps a real credential behind it.
        var proposer = await fx.AdminAsync(o);
        Assert.True((int)(await proposer.PutAsync(R8Push.PushSettings,
            new { provider = "fcm_apns", payloadMode = "minimal", enabled = false, credential = Credential, hostedExceptionAcknowledged = false })).StatusCode < 300);
        var (stillOff, stillOffRaw) = await ConfigAsync(s);
        Assert.Null((string?)stillOff["pushProvider"]); // a disabled configuration in force is push off
        Assert.DoesNotContain(Credential, stillOffRaw, StringComparison.Ordinal);

        var proposed = await R2.OkJsonAsync(await proposer.PutAsync(R8Push.PushSettings,
            new { provider = "fake", payloadMode = "minimal", enabled = true, hostedExceptionAcknowledged = false }));
        var proposalId = R8Push.ProposalId(proposed);
        Assert.False(string.IsNullOrEmpty(proposalId), "enabling push is a proposal awaiting a second administrator");

        var (pending, pendingRaw) = await ConfigAsync(s);
        Assert.Null((string?)pending["pushProvider"]); // a proposal is not in force
        Assert.DoesNotContain(Credential, pendingRaw, StringComparison.Ordinal);

        var approver = await fx.Admin2Async(o);
        var ok = await approver.PostAsync(R8Push.ApproveUrl(proposalId!), new { });
        Assert.True((int)ok.StatusCode < 300, $"second administrator approves ({(int)ok.StatusCode}: {await ok.Content.ReadAsStringAsync()})");

        var (on, onRaw) = await ConfigAsync(s);
        Assert.Equal("fake", (string?)on["pushProvider"]); // K8-110: was "fcm_apns"
        Assert.DoesNotContain(Credential, onRaw, StringComparison.Ordinal); // never the credential (K8-56)
        Assert.DoesNotContain("credential", onRaw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K8-63(2) pushProvider: turning push off again (applies at once, K8-56) returns the config to null
    public async Task K863_GivenPushEnabledThenDisabled_WhenConfigRead_ThenPushProviderNullAgain()
    {
        var o = await R2.OrgAsync(fx, "r8-cfg-push");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cp2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        await R8Push.EnablePushAsync(fx, o); // provider fake, approved by a second administrator
        Assert.Equal("fake", (string?)(await ConfigAsync(s)).Body["pushProvider"]);

        var admin = await fx.AdminAsync(o);
        var off = await admin.PutAsync(R8Push.PushSettings, new { provider = "fake", payloadMode = "minimal", enabled = false, credential = (string?)null, hostedExceptionAcknowledged = false });
        Assert.True((int)off.StatusCode < 300, $"turning push off applies at once ({(int)off.StatusCode}: {await off.Content.ReadAsStringAsync()})");

        Assert.Null((string?)(await ConfigAsync(s)).Body["pushProvider"]);
    }

    [Fact] // negative floor: the config stays mobile-bearer only - a cookie session 401, anonymous 401
    public async Task K863_GivenNoMobileBearer_WhenConfigRead_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r8-cfg-neg");
        var admin = await fx.AdminAsync(o);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(Config)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(Config)).StatusCode);
    }
}
