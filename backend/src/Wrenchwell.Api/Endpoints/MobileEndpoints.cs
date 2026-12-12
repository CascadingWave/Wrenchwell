using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Mobile;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 8 R1a: the mobile token sign-in family (MR8-05), version policy and config (MOB-28) and the app-side device
/// routes (MOB-23, DR-1). The cookie path is untouched; a cookie session on these routes answers 401
/// (MobileBearerOnly), and these routes set no cookie.
/// </summary>
public static class MobileEndpoints
{
    public static void MapMobile(this RouteGroupBuilder api)
    {
        var mobile = api.MapGroup("/mobile");

        var auth = mobile.MapGroup("/auth");
        auth.MapPost("/sign-in", async (MobileSignInRequest req, HttpContext http, MobileAuthService svc, CancellationToken ct) =>
            Results.Ok(await svc.SignInAsync(req, http.Connection.RemoteIpAddress, ct))).Public();
        auth.MapPost("/mfa/verify", async (MobileMfaVerifyRequest req, HttpContext http, MobileAuthService svc, CancellationToken ct) =>
            Results.Ok(await svc.VerifyMfaAsync(req, http.Connection.RemoteIpAddress, ct))).Public();
        auth.MapPost("/refresh", async (MobileRefreshRequest req, HttpContext http, MobileAuthService svc, CancellationToken ct) =>
            Results.Ok(await svc.RefreshAsync(req, http.Connection.RemoteIpAddress, ct))).Public(); // authenticated by the refresh token itself
        // Run 8 R4a (PLT-53-R8, K8-47, R8-43): badge + PIN on the device -> mobile tokens carrying the Operator and Driver grants
        // only (badge eligibility: that baseline role alone). Throttled with the mobile sign-in family (RequestLimits). Every
        // refusal - no PIN, wrong PIN, unknown, other-organization or ineligible badge, an address outside the allow-list -
        // is the web badge's generic 401; a locked badge is 423 (web threshold + security/badge.lockout_minutes); never tokens.
        auth.MapPost("/badge", async (MobileBadgeSignInRequest req, HttpContext http, BadgeService badges, MobileAuthService svc, CancellationToken ct) =>
        {
            MobileAuthService.EnsureDevice(req.Device);
            var source = http.Connection.RemoteIpAddress;
            var outcome = await badges.MobileSignInAsync(req.Organization, req.Code, req.Pin, req.Device.InstallId.ToString("N"), source,
                user => svc.IssueForBadgeAsync(user, req.Device, source, ct), ct);
            return outcome switch
            {
                { Tokens: { } tokens } => Results.Ok(new MobileAuthResult("signed_in", Tokens: tokens)),
                { Result.Status: "locked" } => Results.Json(new { status = "locked", lockedUntil = outcome.Result.LockedUntil, detail = BadgeLocked }, statusCode: 423),
                { Result.Status: "rate_limited" } => Results.Json(new { status = "rate_limited", detail = BadgeRateLimited }, statusCode: 429),
                _ => Results.Json(new { status = "failed", detail = BadgeNotRecognised }, statusCode: 401),
            };
        }).Public();
        auth.MapPost("/sign-out", async (MobileSignOutRequest req, HttpContext http, MobileAuthService svc, CancellationToken ct) =>
        {
            await svc.SignOutAsync(http.MobilePrincipal().SessionId, req.RefreshToken, ct);
            return Results.Ok(new { status = "signed_out" });
        }).SignedIn().MobileBearerOnly();

        // MOB-28-AC3: pre-auth, status only, rate limited per address (RequestLimits); no number, version or tenant data
        mobile.MapGet("/version-policy", async (string? platform, string? version, MobileConfigService config, CancellationToken ct) =>
            Results.Ok(await config.PolicyAsync(platform ?? string.Empty, version, ct))).Public();

        mobile.MapGet("/config", async (HttpContext http, MobileConfigService config, CancellationToken ct) =>
            Results.Ok(await config.ConfigAsync(http.MobilePrincipal().Platform, http.MobilePrincipal().DeviceId, ct))).SignedIn().MobileBearerOnly();

        var devices = mobile.MapGroup("/devices");
        // DR-1 / R8-40: completes the install the sign-in created; the device secret is returned exactly once
        devices.MapPost("", async (RegisterDeviceRequest req, HttpContext http, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.RegisterAsync(http.MobilePrincipal().DeviceId, req, ct))).SignedIn().MobileBearerOnly().ReturnsSecret();
        devices.MapPut("/{id:guid}", async (Guid id, UpdateOwnDeviceRequest req, HttpContext http, DeviceRegistryService svc, CancellationToken ct) =>
        {
            await svc.UpdateOwnAsync(http.MobilePrincipal().DeviceId, id, req, ct);
            return Results.NoContent();
        }).SignedIn().MobileBearerOnly();

        // Run 8 R4a (MOB-20, DR-4, DS2, R8-40): the wipe/status poll and the app's acknowledgement, authenticated by
        // X-Device-Id + X-Device-Secret ONLY (the quarantine intake's credential), never the bearer - so a revoked device and
        // the final-sync window still reach it; exempt from the version gate by the "/status" suffix (VersionGateMiddleware).
        devices.MapGet("/{id:guid}/status", async (Guid id, HttpContext http, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.PollStatusAsync(DeviceHeader(http, id), SecretHeader(http), ct))).Public();
        devices.MapPost("/{id:guid}/status", async (Guid id, DeviceStatusReport req, HttpContext http, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(new { status = await svc.ReportStatusAsync(DeviceHeader(http, id), SecretHeader(http), req, ct) })).Public();
    }

    private const string BadgeNotRecognised = "We could not sign you in with that badge."; // the web badge's generic refusal (LabelEndpoints)
    private const string BadgeLocked = "This badge is locked. Ask a supervisor to unlock it.";
    private const string BadgeRateLimited = "Too many attempts on this device. Wait a few minutes and try again.";

    /// <summary>The X-Device-Id header must name the device of the route; anything else is the same 401 as a wrong secret.</summary>
    private static Guid DeviceHeader(HttpContext http, Guid routeId) =>
        Guid.TryParse(http.Request.Headers["X-Device-Id"].ToString(), out var header) && header == routeId ? header : throw new UnauthenticatedException();

    private static string? SecretHeader(HttpContext http) => http.Request.Headers["X-Device-Secret"].ToString() is { Length: > 0 } s ? s : null;
}
