using System.Security.Claims;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Mobile;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Mobile bearer authentication (Run 8 MR8-05, D2; fork F-G3-2): a second authentication path beside the cookie
/// session and the API key. The bearer authenticates the same person with the same permissions on every tenant route
/// (the sync queue replays the EXISTING routes, D9); it carries no cookie, so CSRF does not apply by construction. A
/// bearer value can never match a cookie session (separate hash columns) and a cookie can never satisfy a route marked
/// <see cref="MobileEndpointExtensions.MobileBearerOnly"/>. Fork K8 (RS device security): MR8-05-AC4's literal
/// "bearer on /work-orders is 401" is superseded by D9/MOB-28-AC1, which replay existing routes with the bearer.
/// </summary>
public sealed class MobileBearerMiddleware(RequestDelegate next)
{
    public const string AuthenticationType = "ww-mobile";
    public const string PrincipalItem = "ww:mobile";

    public async Task InvokeAsync(HttpContext ctx, MobileAuthService auth)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || ctx.User.Identity?.IsAuthenticated == true)
        {
            await next(ctx);
            return;
        }

        var principal = await auth.ValidateAccessAsync(header["Bearer ".Length..].Trim(), ctx.RequestAborted);
        if (principal is null)
        {
            // an invalid or expired bearer never falls back to anonymous on an API route: the route's own marker answers
            await next(ctx);
            return;
        }

        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(Claims.OrgId, principal.OrgId.ToString()), new Claim(Claims.UserId, principal.UserId.ToString()),
            new Claim(Claims.SessionId, principal.SessionId.ToString()),
            new Claim(ClaimTypes.Name, principal.FullName), new Claim(ClaimTypes.Email, principal.Email),
        ], AuthenticationType));
        ctx.Items[PrincipalItem] = principal;
        await next(ctx);
    }
}

/// <summary>
/// Request-context headers into the actor context (Run 8 MR8-06, R8-08): X-Device-Id, X-Client-Time,
/// X-Client-Clock-Offset-Ms, X-App-Version, X-Client-Platform. A malformed value is IGNORED and noted
/// (client_context_invalid); a header never fails a request. recorded_at stays the server clock.
/// </summary>
public sealed class RequestContextMiddleware(RequestDelegate next)
{
    private const int MaxDeviceId = 100, MaxVersion = 40;

    public async Task InvokeAsync(HttpContext ctx, ActorContext actor)
    {
        // R2 (R8-16, MB-7): EVERY api answer carries the Date header - the app learns its clock offset from it.
        // Kestrel stamps it anyway; this covers the in-process test server so the contract is enforceable.
        ctx.Response.OnStarting(static state =>
        {
            var res = ((HttpContext)state).Response;
            if (string.IsNullOrEmpty(res.Headers.Date)) res.Headers.Date = DateTimeOffset.UtcNow.ToString("R");
            return Task.CompletedTask;
        }, ctx);

        var h = ctx.Request.Headers;
        if (h.TryGetValue("X-Device-Id", out var device) && device.ToString() is { Length: > 0 } d)
        {
            if (d.Length <= MaxDeviceId && d.All(c => !char.IsControl(c))) actor.ClientDeviceId = d;
            else actor.ClientContextInvalid = true;
        }

        if (h.TryGetValue("X-Client-Time", out var time) && time.ToString() is { Length: > 0 } t)
        {
            if (DateTimeOffset.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)) actor.ClientTime = parsed;
            else actor.ClientContextInvalid = true;
        }

        if (h.TryGetValue("X-Client-Clock-Offset-Ms", out var offset) && offset.ToString() is { Length: > 0 } o)
        {
            // a clock can be days off, never more than about 10 years in milliseconds
            // review fix R1a-7: the audit column is an int; a value outside it is IGNORED and noted, never clamped
            if (int.TryParse(o, out var ms)) actor.ClientClockOffsetMs = ms;
            else actor.ClientContextInvalid = true;
        }

        if (h.TryGetValue("X-App-Version", out var version) && version.ToString() is { Length: > 0 } v)
        {
            if (v.Length <= MaxVersion && v.All(c => !char.IsControl(c))) actor.ClientAppVersion = v;
            else actor.ClientContextInvalid = true;
        }

        if (h.TryGetValue("X-Client-Platform", out var platform) && platform.ToString() is { Length: > 0 } p)
        {
            if (p is "ios" or "android" or "web") actor.ClientPlatform = p;
            else actor.ClientContextInvalid = true;
        }

        // review fix R1a-10 + fix 2 (verify_f3f6ad0 #1): on a mobile bearer request the audit device is the
        // AUTHENTICATED install, never the free-text header. The real app legitimately sends either identity of its
        // authenticated device - the device ROW id the token response carries, or the install id - in any Guid
        // spelling, so only a header that parses to NEITHER (or not to a Guid at all) is a spoof signal.
        if (ctx.Items[MobileBearerMiddleware.PrincipalItem] is MobileSessionPrincipal principal)
        {
            if (actor.ClientDeviceId is { } claimed
                && !(Guid.TryParse(claimed, out var claimedId) && (claimedId == principal.DeviceId || claimedId == principal.InstallId)))
            {
                actor.ClientContextInvalid = true;
            }

            actor.ClientDeviceId = principal.InstallId.ToString("N");
        }

        await next(ctx);
    }
}

/// <summary>
/// App version gate (Run 8 MOB-28, D19; PushAndVersion VC-1 to VC-4): on a mobile-bearer request, a missing
/// X-App-Version answers 400 (PS4, fail closed), a version below the organization's platform minimum answers 426
/// BEFORE any processing (this runs before the idempotency middleware and every handler), and queued work is never
/// touched. Runs inside the tenant scope so the per-organization rule applies. Exempt (VC-3, so queued work is never
/// stranded): sign-out, the quarantine intake and the device status poll.
/// </summary>
public sealed class VersionGateMiddleware(RequestDelegate next)
{
    private static readonly string[] ExemptSuffixes = ["/mobile/auth/sign-out", "/mobile/sync/quarantine", "/status"];

    public async Task InvokeAsync(HttpContext ctx, ActorContext actor, MobileConfigService config)
    {
        if (ctx.User.Identity?.AuthenticationType != MobileBearerMiddleware.AuthenticationType || Exempt(ctx.Request.Path))
        {
            await next(ctx);
            return;
        }

        if (actor.ClientAppVersion is not { } version)
        {
            await Problems.WriteAsync(ctx, new CodedException(400, "app_version_required",
                "This app did not say its version (header X-App-Version), so it cannot be checked for compatibility."));
            return;
        }

        // review fix R1a-4: the REGISTERED platform of the authenticated device governs; the header is display only
        var platform = ctx.MobilePrincipal().Platform;
        var (min, _, url) = await config.PolicyValuesAsync(platform, ctx.RequestAborted);
        if (min is not null && AppVersions.IsBelow(version, min))
        {
            await Problems.WriteAsync(ctx, new AppUpdateRequiredException(min, url));
            return;
        }

        await next(ctx);
    }

    private static bool Exempt(PathString path) =>
        ExemptSuffixes.Any(s => path.Value?.EndsWith(s, StringComparison.OrdinalIgnoreCase) == true)
        && path.StartsWithSegments("/api/v1/mobile");
}

/// <summary>426 app_update_required (MOB-28): the body names the minimum and the licensee's update address, no secret.</summary>
public sealed class AppUpdateRequiredException(string minVersion, string? updateUrl)
    : DomainException("Update the app to keep sending your entries. Nothing on this device is lost.")
{
    public override int Status => 426;
    public override string ProblemType => "urn:wrenchwell:problem:app_update_required";
    public override string Title => "App update required";
    public override IReadOnlyDictionary<string, object?>? Extensions => new Dictionary<string, object?> { ["minVersion"] = minVersion, ["updateUrl"] = updateUrl };
}

/// <summary>Marks a route group as mobile-bearer only: a cookie session (or anything else) answers 401 (MR8-05-AC4).</summary>
public sealed class MobileBearerOnlyFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.User.Identity?.AuthenticationType != MobileBearerMiddleware.AuthenticationType) throw new UnauthenticatedException();
        return await next(context);
    }
}

public static class MobileEndpointExtensions
{
    public static RouteHandlerBuilder MobileBearerOnly(this RouteHandlerBuilder b) => b.AddEndpointFilter<MobileBearerOnlyFilter>();

    /// <summary>The validated mobile principal of the request (set by <see cref="MobileBearerMiddleware"/>).</summary>
    public static MobileSessionPrincipal MobilePrincipal(this HttpContext ctx) =>
        ctx.Items[MobileBearerMiddleware.PrincipalItem] as MobileSessionPrincipal ?? throw new UnauthenticatedException();
}
