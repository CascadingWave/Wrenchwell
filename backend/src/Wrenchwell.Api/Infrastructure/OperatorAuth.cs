using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Wrenchwell.Data;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Operator realm authentication (PLT-43, A19): its own cookie and scheme ("ww-operator"), validated against
/// platform.operator_session through the operator console's <see cref="PlatformDbContext"/>. It is never the default
/// scheme: staff routes authenticate with ww-session only, so an operator cookie never opens a staff route, and operator
/// routes authenticate with ww-operator only, so a staff cookie never opens an operator route.
/// </summary>
public static class OperatorAuth
{
    public const string SchemeName = "ww-operator";
    public const string OperatorId = "ww:operator";
    public const string SessionId = "ww:operator_session";
    public const string Role = "ww:operator_role";
    public const string IdleExpires = "ww:operator_idle";
    public const string AbsoluteExpires = "ww:operator_abs";

    public static string CookieName(WebOptions web) => web.SecureCookies ? "__Host-ww_operator" : "ww_operator";

    /// <summary>One line from <see cref="Composition.AddWrenchwellCore"/>: scheme, endpoint filter and the tenant-data boundary.</summary>
    public static void AddOperatorConsole(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, OperatorAuthenticationHandler>(SchemeName, null);
        builder.Services.AddScoped<OperatorFilter>();
        builder.Services.AddTransient<IStartupFilter, OperatorBoundaryStartupFilter>();
    }

    public static void SetCookie(HttpContext http, WebOptions web, OperatorSessionIssued s) =>
        http.Response.Cookies.Append(CookieName(web), s.CookieValue, new CookieOptions
        {
            HttpOnly = true, Secure = web.SecureCookies, SameSite = SameSiteMode.Strict, Path = "/", Expires = s.AbsoluteExpiresAt, IsEssential = true,
        });

    public static void DeleteCookie(HttpContext http, WebOptions web) =>
        http.Response.Cookies.Delete(CookieName(web), new CookieOptions { Path = "/", Secure = web.SecureCookies });

    /// <summary>Operator route (any operator, or the console administrator when a role is named).</summary>
    public static RouteHandlerBuilder Operator(this RouteHandlerBuilder b, string? role = null) =>
        b.WithMetadata(new RequireOperatorAttribute(role)).AddEndpointFilter<OperatorFilter>();

    /// <summary>Public operator sign-in step (no session yet).</summary>
    public static RouteHandlerBuilder OperatorPublic(this RouteHandlerBuilder b) =>
        b.WithMetadata(new OperatorPublicAttribute());
}

public sealed class OperatorAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IOptions<WebOptions> web)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(OperatorAuth.CookieName(web.Value), out var cookie) || string.IsNullOrEmpty(cookie)) return AuthenticateResult.NoResult();
        if (Context.RequestServices.GetService<PlatformDbContext>() is null) return AuthenticateResult.NoResult(); // operator database role not configured
        var p = await Context.RequestServices.GetRequiredService<OperatorAuthService>().ValidateAsync(cookie, Context.RequestAborted);
        if (p is null) return AuthenticateResult.NoResult();
        var identity = new ClaimsIdentity(
        [
            new Claim(OperatorAuth.OperatorId, p.OperatorId.ToString()), new Claim(OperatorAuth.SessionId, p.SessionId.ToString()), new Claim(OperatorAuth.Role, p.Role),
            new Claim(ClaimTypes.Name, p.Name), new Claim(ClaimTypes.Email, p.Email),
            new Claim(OperatorAuth.IdleExpires, p.IdleExpiresAt.ToString("O")), new Claim(OperatorAuth.AbsoluteExpires, p.AbsoluteExpiresAt.ToString("O")),
        ], OperatorAuth.SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), OperatorAuth.SchemeName));
    }
}

/// <summary>Authenticates the operator scheme on operator routes, fills <see cref="OperatorContext"/>, checks the console role.</summary>
public sealed class OperatorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var result = await http.AuthenticateAsync(OperatorAuth.SchemeName);
        if (!result.Succeeded || result.Principal is not { } p) throw new UnauthenticatedException();
        var op = http.RequestServices.GetRequiredService<OperatorContext>();
        op.Set(new OperatorPrincipal(
            Guid.Parse(p.FindFirst(OperatorAuth.OperatorId)!.Value), Guid.Parse(p.FindFirst(OperatorAuth.SessionId)!.Value), p.Identity?.Name ?? "operator",
            p.FindFirst(ClaimTypes.Email)?.Value ?? string.Empty, p.FindFirst(OperatorAuth.Role)!.Value,
            DateTimeOffset.Parse(p.FindFirst(OperatorAuth.IdleExpires)!.Value, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(p.FindFirst(OperatorAuth.AbsoluteExpires)!.Value, System.Globalization.CultureInfo.InvariantCulture)));
        op.RequestId = http.Items.TryGetValue("ww:request_id", out var r) && r is Guid g ? g : Ids.New();
        op.SourceAddress = http.Connection.RemoteIpAddress;
        http.User = p;
        var required = http.GetEndpoint()?.Metadata.GetMetadata<RequireOperatorAttribute>();
        if (required?.Role is { } role && op.Role != role) throw new ForbiddenException("Only the console administrator can do this.");
        return await next(context);
    }
}

/// <summary>
/// PLT-43 AC3: a request that carries a valid operator session (and no staff session) to any staff API route is
/// refused with 403 and written to platform.operator_action_log. The console offers no such route; this catches a
/// hand-made request. Authentication endpoints (/api/v1/auth/*) are not tenant data and pass through.
/// </summary>
public sealed class OperatorBoundaryStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, nextMw) =>
        {
            var path = ctx.Request.Path;
            var web = ctx.RequestServices.GetRequiredService<IOptions<WebOptions>>().Value;
            if (path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/v1/operator") && !path.StartsWithSegments("/api/v1/auth")
                && ctx.Request.Cookies.ContainsKey(OperatorAuth.CookieName(web)) && !ctx.Request.Cookies.ContainsKey(web.SessionCookieName)
                && ctx.RequestServices.GetService<PlatformDbContext>() is not null)
            {
                var result = await ctx.AuthenticateAsync(OperatorAuth.SchemeName);
                if (result.Succeeded && result.Principal?.FindFirst(OperatorAuth.OperatorId) is { } claim)
                {
                    var db = ctx.RequestServices.GetRequiredService<PlatformDbContext>();
                    var clock = ctx.RequestServices.GetRequiredService<IClock>();
                    var operatorId = Guid.Parse(claim.Value);
                    PlatformStore.Log(db, clock, operatorId, Ids.New(), ctx.Connection.RemoteIpAddress, OperatorActions.TenantDataDenied,
                        detail: new { method = ctx.Request.Method, path = path.Value });
                    await PlatformStore.SaveAsync(db, operatorId, ctx.RequestAborted);
                    ctx.RequestServices.GetRequiredService<ILogger<OperatorBoundaryStartupFilter>>()
                        .LogWarning("Operator session refused on a tenant route: {Method} {Path}", LogText.Clean(ctx.Request.Method), LogText.Clean(path.Value));
                    await Problems.WriteAsync(ctx, new ForbiddenException("The operator console has no access to tenant data."));
                    return;
                }
            }

            await nextMw(ctx);
        });
        next(app);
    };
}
