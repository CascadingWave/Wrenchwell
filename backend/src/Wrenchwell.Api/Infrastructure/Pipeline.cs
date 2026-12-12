using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

public sealed class WebOptions
{
    public const string Section = "Web";

    /// <summary>True behind TLS: cookies get Secure and the __Host- prefix (decision D09).</summary>
    public bool SecureCookies { get; set; }

    public string SessionCookieName => SecureCookies ? "__Host-ww_session" : "ww_session";

    public const string XsrfCookie = "XSRF-TOKEN";
    public const string XsrfHeader = "X-XSRF-TOKEN";
}

public static class Claims
{
    public const string OrgId = "ww:org";
    public const string UserId = "ww:user";
    public const string SessionId = "ww:session";
    public const string IdleExpires = "ww:idle";
    public const string AbsoluteExpires = "ww:abs";
    public const string WarningSeconds = "ww:warn";
    public const string ServiceAccountId = "ww:service_account";
}

/// <summary>Server-side session cookie authentication (TA 6.1). The organization comes only from the session.</summary>
public sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ISessionValidator validator, IOptions<WebOptions> web)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ww-session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(web.Value.SessionCookieName, out var cookie) || string.IsNullOrEmpty(cookie)) return AuthenticateResult.NoResult();
        var p = await validator.ValidateAsync(cookie, Context.Connection.RemoteIpAddress, Context.RequestAborted);
        if (p is null) return AuthenticateResult.NoResult();
        var identity = new ClaimsIdentity(
        [
            new Claim(Claims.OrgId, p.OrgId.ToString()), new Claim(Claims.UserId, p.UserId.ToString()), new Claim(Claims.SessionId, p.SessionId.ToString()),
            new Claim(ClaimTypes.Name, p.FullName), new Claim(ClaimTypes.Email, p.Email),
            new Claim(Claims.IdleExpires, p.IdleExpiresAt.ToString("O")), new Claim(Claims.AbsoluteExpires, p.AbsoluteExpiresAt.ToString("O")),
            new Claim(Claims.WarningSeconds, p.WarningSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

/// <summary>
/// Double-submit CSRF check (decision D20): unsafe /api requests must echo the readable XSRF-TOKEN cookie in the
/// X-XSRF-TOKEN header (Angular's HttpClient does this), and a present Origin header must match the host.
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next, IOptions<WebOptions> web)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var req = ctx.Request;
        if (!req.Cookies.ContainsKey(WebOptions.XsrfCookie))
        {
            ctx.Response.Cookies.Append(WebOptions.XsrfCookie, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                new CookieOptions { HttpOnly = false, SameSite = SameSiteMode.Strict, Secure = web.Value.SecureCookies, Path = "/" });
        }

        var unsafeMethod = !(HttpMethods.IsGet(req.Method) || HttpMethods.IsHead(req.Method) || HttpMethods.IsOptions(req.Method));
        // PLT-20: a machine client authenticated by an API key header (no cookies) is not a browser, so there is no
        // cross-site request to forge; a browser session never reaches this exemption
        var apiKeyCall = ctx.User.Identity?.AuthenticationType == ApiKeyMiddleware.AuthenticationType;
        // Run 8 (D2, F-G3-2): a mobile bearer carries no cookie, so there is no ambient authority to forge; a browser
        // session never authenticates as ww-mobile (separate hash columns), so this exemption is unreachable for it
        var mobileCall = ctx.User.Identity?.AuthenticationType == MobileBearerMiddleware.AuthenticationType;
        // Run 8: the /mobile/* routes never accept a cookie session (MobileBearerOnly / explicit credentials in the
        // body), so there is no ambient authority to forge; the double-submit check would only break the native app.
        // Fix-round regression guard (C01_AC4): the exemption holds only WITHOUT a foreign Origin - a native app sends
        // none and the web test target is same-origin - so a cross-site browser POST is still refused with 403.
        var mobileRoute = req.Path.StartsWithSegments("/api/v1/mobile") && OriginMatchesHost(req);
        // Run 8 R4a (K8-59, RS device security): a request carrying a Bearer header and NO cookie that holds authority (no session,
        // no operator cookie) has no ambient authority for CSRF to protect, even when the bearer did NOT authenticate (expired or
        // invalid). It goes to the route's own auth, which answers 401 - the app refreshes and retries. Before this, an expired
        // bearer fell into the double-submit check and got 403, which the app's queue quarantines as "lost authority" - and a
        // signature or closeout is never replayed from quarantine (K8-26). A request that ALSO carries a session or operator
        // cookie gets no exemption, and a foreign Origin is still refused (C01_AC4).
        var cookielessBearer = req.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal)
            && !req.Cookies.ContainsKey(web.Value.SessionCookieName) && !req.Cookies.ContainsKey(OperatorAuth.CookieName(web.Value))
            && OriginMatchesHost(req);
        if (unsafeMethod && !apiKeyCall && !mobileCall && !mobileRoute && !cookielessBearer && req.Path.StartsWithSegments("/api") && !IsSamlAcsFormPost(req))
        {
            var cookie = req.Cookies[WebOptions.XsrfCookie];
            var header = req.Headers[WebOptions.XsrfHeader].ToString();
            if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(header) || !OriginMatchesHost(req)
                || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(cookie), Encoding.ASCII.GetBytes(header)))
            {
                await Problems.WriteAsync(ctx, new ForbiddenException("The request could not be verified. Reload the page and try again."));
                return;
            }
        }

        await next(ctx);
    }

    /// <summary>
    /// C-01 (D2): the SAML Assertion Consumer Service is the one route exempt from the XSRF header and Origin checks, and only
    /// for the HTTP-POST binding (a form-encoded POST): the identity provider's auto-submitted form is cross-site by design and
    /// cannot carry the header. Its own defences replace them: the signed, solicited assertion (InResponseTo bound to the
    /// protected RelayState) and the replay table. A JSON POST to the same path keeps the checks.
    /// </summary>
    public const string SamlAcsPath = "/api/v1/auth/sso/saml/acs";

    private static bool IsSamlAcsFormPost(HttpRequest req) =>
        HttpMethods.IsPost(req.Method) && string.Equals(req.Path.Value, SamlAcsPath, StringComparison.OrdinalIgnoreCase)
        && req.HasFormContentType && req.ContentType!.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Review fix 2 (verify_f3f6ad0 #9): the ONE Origin rule for both CSRF sites - no Origin at all (a native app or
    /// a non-browser client), or an absolute Origin whose authority is this request's own host.
    /// </summary>
    private static bool OriginMatchesHost(HttpRequest req)
    {
        var origin = req.Headers.Origin.ToString();
        return string.IsNullOrEmpty(origin)
            || Uri.TryCreate(origin, UriKind.Absolute, out var o) && string.Equals(o.Authority, req.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Resolves the actor from the principal and opens the request's tenant scope (PDM 3.2): one transaction per
/// request, app.org_id set locally, committed on success and rolled back on any exception.
/// </summary>
public sealed class TenantScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, AppDbContext db, ActorContext actor)
    {
        actor.RequestId = Ids.New();
        actor.SourceAddress = ctx.Connection.RemoteIpAddress;
        actor.Source = "ui";
        ctx.Items["ww:request_id"] = actor.RequestId;
        var user = ctx.User;
        if (user.Identity?.IsAuthenticated != true || user.FindFirst(Claims.OrgId) is not { } orgClaim)
        {
            await next(ctx);
            return;
        }

        if (ctx.Items[ApiKeyMiddleware.PrincipalItem] is ApiKeyPrincipal key)
        {
            actor.SetServiceAccount(key.OrgId, key.ServiceAccountId, key.Name, key.KeyId, key.Scopes);
            actor.SourceAddress = ctx.Connection.RemoteIpAddress;
        }
        else
        {
            actor.SetUser(Guid.Parse(orgClaim.Value), Guid.Parse(user.FindFirst(Claims.UserId)!.Value), user.Identity.Name ?? "user",
                Guid.Parse(user.FindFirst(Claims.SessionId)!.Value));
        }

        await db.BeginTenantScopeAsync(actor.OrgId!.Value, ctx.RequestAborted);
        try
        {
            await next(ctx);
            if (db.InTenantScope) await db.CommitTenantScopeAsync(ctx.RequestAborted);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            // fix round 3 review item 1: an export snapshot holder (a second, unpooled connection) never outlives its request, whatever
            // refused or failed between ExportPlan.BeginSnapshotAsync and the read
            await Wrenchwell.Data.ExportPlan.ReleaseSnapshotAsync(db);
        }
    }
}

/// <summary>
/// API key authentication (PLT-20). A key travels only in the X-Api-Key header: a key-like query parameter (or any query
/// value that looks like a key) is refused with 400 before anything else runs, and its value is never logged (AC5,
/// PLT-21 AC4). A header key is validated by <see cref="IApiKeyValidator"/>; a refused key is a 401 with a generic
/// message (expired keys have no grace period, AC2). A valid key sets the organization from the key and the service
/// account as the actor; its scope limits every permission check (AC1). Browser sessions are untouched.
/// </summary>
public sealed class ApiKeyMiddleware(RequestDelegate next)
{
    public const string AuthenticationType = "ww-apikey";
    public const string PrincipalItem = "ww:apikey";

    private static readonly string[] KeyParameterNames = ["api_key", "apikey", "api-key", "x-api-key", "access_token", "token", "password", "secret"];

    public async Task InvokeAsync(HttpContext ctx, IApiKeyValidator validator)
    {
        if (ctx.Request.Path.StartsWithSegments("/api") && QueryCarriesSecret(ctx.Request.Query))
        {
            await Problems.WriteAsync(ctx, new ValidationException("query", "Credentials are not accepted in a web address. Send the API key in the X-Api-Key header."));
            return;
        }

        if (!ctx.Request.Headers.TryGetValue(ApiKeyHeader.Name, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
        {
            await next(ctx);
            return;
        }

        var route = ProblemMiddleware.RouteOf(ctx);
        var check = await validator.ValidateAsync(values.ToString().Trim(), ctx.Request.Method, route, ctx.Connection.RemoteIpAddress, ctx.RequestAborted);
        if (check.Principal is not { } p)
        {
            await Problems.WriteAsync(ctx, new UnauthenticatedException("The API key is not valid."));
            return;
        }

        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(Claims.OrgId, p.OrgId.ToString()), new Claim(Claims.ServiceAccountId, p.ServiceAccountId.ToString()), new Claim(ClaimTypes.Name, p.Name),
        ], AuthenticationType));
        ctx.Items[PrincipalItem] = p;
        await next(ctx);
    }

    public static bool QueryCarriesSecret(IQueryCollection query) =>
        query.Any(q => KeyParameterNames.Contains(q.Key, StringComparer.OrdinalIgnoreCase)
                       || q.Value.Any(v => v is not null && ApiKeyHeader.Prefixes.Any(p => v.Contains(p, StringComparison.Ordinal)))); // Run 6 R4a: both key kinds
}

/// <summary>
/// One structured log line per request (R6d, R6b security observation 1): method, the matched route template, status and
/// duration. The raw path and query are never logged, because invitation and password-reset links carry their one-time
/// token in the path; the framework's own request lines (which print the raw path) are filtered out in Composition.
/// </summary>
public sealed class RequestLogMiddleware(RequestDelegate next, ILogger<RequestLogMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await next(ctx);
        }
        finally
        {
            log.LogInformation("Request {Method} {Route} answered {Status} in {ElapsedMs} ms", ctx.Request.Method, ProblemMiddleware.RouteOf(ctx),
                ctx.Response.StatusCode, (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}

/// <summary>Maps errors to application/problem+json (TA section 18) and records denied attempts (PLT-09 AC1, PLT-26).</summary>
public sealed class ProblemMiddleware(RequestDelegate next, ILogger<ProblemMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx, IServiceProvider sp)
    {
        try
        {
            await next(ctx);
        }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            var mapped = Map(ex);
            // PLT-21 AC1: the route template is logged, never the raw path or query (invitation and reset tokens travel in the path)
            var route = RouteOf(ctx);
            if (mapped.Status >= 500) log.LogError(ex, "Unhandled error on {Method} {Route}", ctx.Request.Method, route);
            else log.LogInformation("Request refused: {Status} {Type} on {Method} {Route}", mapped.Status, mapped.ProblemType, ctx.Request.Method, route);
            if (mapped is NotFoundException or ForbiddenException) await RecordDeniedAsync(ctx, sp, mapped);
            // PLT-23 AC1: every refused delete (screen, API, import replace, cascade, or the database guard) leaves a denied-delete event
            if (mapped is RetentionBlockedException blocked) await RecordDeniedAsync(ctx, sp, mapped, SecurityActions.DeleteDenied, blocked.EntityType, blocked.EntityId);
            if (mapped is DeleteNotAllowedException refused) await RecordDeniedAsync(ctx, sp, mapped, SecurityActions.DeleteDenied, refused.EntityType, refused.EntityId);
            if (mapped.Data[DeleteDenial.EntityTypeKey] is string markedType && mapped.Data[DeleteDenial.EntityIdKey] is Guid markedId)
            {
                await RecordDeniedAsync(ctx, sp, mapped, SecurityActions.DeleteDenied, markedType, markedId);
            }
            await Problems.WriteAsync(ctx, mapped);
        }
    }

    /// <summary>The matched route template (never the raw path, which may carry a one-time token).</summary>
    public static string RouteOf(HttpContext ctx) => (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";

    /// <summary>Route parameter names whose values are secrets (one-time invitation, password-reset and setup tokens).</summary>
    private static readonly string[] SecretRouteParameters = ["token", "secret", "key"];

    /// <summary>
    /// The request path safe to record: the raw path (with the ids that were asked for) unless the matched route has a
    /// secret parameter, or no route matched (an unmatched path may itself be a mistyped token link), then the template.
    /// </summary>
    public static string SafePathOf(HttpContext ctx)
    {
        if (ctx.GetEndpoint() is not RouteEndpoint e) return "(no route)";
        return e.RoutePattern.Parameters.Any(p => SecretRouteParameters.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            ? e.RoutePattern.RawText ?? "(no route)"
            : ctx.Request.Path.Value ?? string.Empty;
    }

    internal static DomainException Map(Exception ex) => ex switch
    {
        DomainException d => d,
        RefusalNotRecordedException => new ServerError(), // Run 15 R2 (PD10, F1620): never mapped from the database error it carries
        DbUpdateConcurrencyException => new ConcurrencyException(),
        BadHttpRequestException => new ValidationException("body", "The request could not be read."),
        System.Text.Json.JsonException => new ValidationException("body", "The request could not be read."),
        _ when FindPostgres(ex) is { } pg => pg.SqlState switch
        {
            "23505" => new ConflictException("A record with these details already exists."),
            "40001" => new ConcurrencyException(),
            "WW002" => new RetentionBlockedException("This record is kept by the retention rules and cannot be removed."),
            "WW001" or "WW003" => new ConflictException("This record cannot be changed this way."),
            // Run 5 R1 (M059 ck_stock_balance_on_hand): the ledger trigger refused a bin balance below zero without an override (backstop of RS1)
            "WW010" => new CodedException(409, "insufficient_stock", "There is not enough stock in this bin."),
            "23514" or "23503" => new ConflictException("The change conflicts with related records."),
            "42501" => new NotFoundException("Record"),
            _ => new ServerError(),
        },
        _ => new ServerError(),
    };

    private static PostgresException? FindPostgres(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is PostgresException pg) return pg;
            ex = ex.InnerException;
        }

        return null;
    }

    private async Task RecordDeniedAsync(HttpContext ctx, IServiceProvider sp, DomainException ex, string action = SecurityActions.AccessDenied,
        string? entityType = null, Guid? entityId = null)
    {
        var current = sp.GetRequiredService<ActorContext>();
        if (current.OrgId is null || !ActorKinds.IsEvaluated(current.ActorKind)) return;
        await using var scope = sp.CreateAsyncScope();
        AsCaller(scope.ServiceProvider.GetRequiredService<ActorContext>(), current);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(current.OrgId.Value);
        // a path carrying a one-time token is recorded by its route template only (R6b observation 1); other paths keep the probed id
        // Run 9 R3 (PEN-23-AC4): a refusal at a route's permission names it ("area.action"), so repeated denials of a sensitive action raise one alert
        // Run 9 R3-FIX2 R3d-2: a refusal decided in the handler or service names its own permission (and site), ahead of the route's
        var forbidden = action == SecurityActions.AccessDenied ? ex as ForbiddenException : null;
        var routePerm = forbidden is not null ? ctx.GetEndpoint()?.Metadata.GetMetadata<RequirePermissionAttribute>() : null;
        var permission = forbidden?.Permission ?? (routePerm is null ? null : $"{routePerm.Area}.{routePerm.Action}");
        object payload = permission is null
            ? new { method = ctx.Request.Method, path = SafePathOf(ctx), status = ex.Status, reason = action == SecurityActions.AccessDenied ? null : ex.Message }
            : forbidden?.SiteId is { } site
                ? (object)new { method = ctx.Request.Method, path = SafePathOf(ctx), status = ex.Status, reason = (string?)null, permission, site_id = site }
                : new { method = ctx.Request.Method, path = SafePathOf(ctx), status = ex.Status, reason = (string?)null, permission };
        try
        {
            await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(action, entityType ?? "request", entityId ?? Guid.Empty, null, payload,
                SiteId: forbidden?.SiteId));
            await db.CommitTenantScopeAsync();
        }
        catch (Exception e)
        {
            // Run 9 R3-FIX2 DECISION (RS): fail closed. A refusal whose denial row cannot be written is not answered as an ordinary 403; the
            // failure is logged here (route template and kind only, never the raw path, the body or the person) and rethrown (500)
            log.LogError(e, "The denial audit row could not be written on {Method} {Route} ({Action}, status {Status}); the refusal fails closed",
                ctx.Request.Method, RouteOf(ctx), action, ex.Status);
            throw;
        }

        // Run 9 R3-FIX E: the unauthorized-use alert runs after the denial row is committed, in a unit of its own: a failing alert is logged and
        // never turns the refusal into a 500 or loses the denial row (a failed statement aborts its Postgres transaction)
        if (permission is not null && current.ActorKind == ActorKind.User) await AlertAsync(sp, current, permission, ctx);
    }

    private async Task AlertAsync(IServiceProvider sp, ActorContext current, string permission, HttpContext ctx)
    {
        await using var scope = sp.CreateAsyncScope();
        AsCaller(scope.ServiceProvider.GetRequiredService<ActorContext>(), current);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        try
        {
            await db.BeginTenantScopeAsync(current.OrgId!.Value);
            await scope.ServiceProvider.GetRequiredService<Wrenchwell.Modules.Identity.Contracts.ISecurityAlerts>().OnDeniedAsync(permission);
            await db.CommitTenantScopeAsync();
        }
        catch (Exception e)
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            log.LogError(e, "The unauthorized-use alert failed on {Method} {Route}", ctx.Request.Method, RouteOf(ctx));
        }
    }

    private static void AsCaller(ActorContext actor, ActorContext current)
    {
        if (current.ActorKind == ActorKind.ServiceAccount)
        {
            // PLT-20 AC1: a key refused for scope leaves a permission-denied event with actor kind service account
            actor.SetServiceAccount(current.OrgId!.Value, current.ActorId, current.ActorName, current.ApiKeyId ?? Guid.Empty, current.CredentialScopes ?? []);
        }
        else
        {
            actor.SetUser(current.OrgId!.Value, current.ActorId, current.ActorName, current.SessionId);
        }

        actor.RequestId = current.RequestId;
        actor.SourceAddress = current.SourceAddress;
    }

    private sealed class ServerError() : DomainException("Something went wrong on our side. Try again; if it keeps happening, give the reference to your administrator.")
    {
        public override int Status => 500;
        public override string ProblemType => "urn:wrenchwell:problem:server";
        public override string Title => "Server error";
    }
}

public static class Problems
{
    public static async Task WriteAsync(HttpContext ctx, DomainException ex)
    {
        ctx.Response.StatusCode = ex.Status;
        ctx.Response.ContentType = "application/problem+json";
        var traceId = ctx.Items.TryGetValue("ww:request_id", out var r) ? r?.ToString() : ctx.TraceIdentifier;
        var body = new Dictionary<string, object?>
        {
            ["type"] = ex.ProblemType,
            ["title"] = ex.Title,
            ["status"] = ex.Status,
            // a not-found body never names the entity: identical for absent and other-organization ids
            ["detail"] = ex is NotFoundException ? "The record was not found." : ex.Message,
            ["traceId"] = traceId,
        };
        if (ex is ValidationException v) body["errors"] = v.Errors;
        if (ex.Code is { } code) body["code"] = code;
        foreach (var (key, value) in ex.Extensions ?? new Dictionary<string, object?>()) body.TryAdd(key, value);
        await ctx.Response.WriteAsJsonAsync(body);
    }
}

/// <summary>Endpoint filter enforcing <see cref="RequirePermissionAttribute"/> / <see cref="RequireSignedInAttribute"/>.</summary>
public sealed class PermissionFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var endpoint = http.GetEndpoint();
        var perm = endpoint?.Metadata.GetMetadata<RequirePermissionAttribute>();
        var signedIn = endpoint?.Metadata.GetMetadata<RequireSignedInAttribute>();
        if (perm is null && signedIn is null) return await next(context);
        var actor = http.RequestServices.GetRequiredService<ActorContext>();
        if (actor.OrgId is null || actor.ActorKind == ActorKind.SystemJob) throw new UnauthenticatedException();
        // PLT-20: "signed in" means a person's session; a service account reaches only routes whose permission its key holds
        // PLT-29 (Run 6 R4a): a SignedIn route marked AllowsApiKeys (the OpenAPI document) also admits a valid key
        if (perm is null && actor.ActorKind != ActorKind.User
            && !(actor.ActorKind == ActorKind.ServiceAccount && endpoint?.Metadata.GetMetadata<AllowsApiKeysAttribute>() is not null)) throw new ForbiddenException();
        if (perm is not null)
        {
            var access = await http.RequestServices.GetRequiredService<IAccessEvaluator>().ForUserAsync(actor.ActorId, null, http.RequestAborted);
            // Run 14 R4 (REF-42, REF-43; spec 5): a route marked OrRequires also admits a holder of the alternate verb (the service decides the record's site and verb)
            if (!access.Has(perm.Area, perm.Action) && !(endpoint?.Metadata.GetOrderedMetadata<AlternatePermissionAttribute>() ?? []).Any(p => access.Has(p.Area, p.Action)))
            {
                await DelegateSigningRefusalAsync(http, actor, perm);
                throw new ForbiddenException();
            }
        }

        return await next(context);
    }

    /// <summary>
    /// Run 15 R2 (REC-19, RC5; contract C6): a person refused a route's sign verb who is an active delegate for its area is answered by name
    /// (403 signature_delegate_not_allowed: a delegation never covers a signature), with the signing refusal row of the area in its own unit,
    /// required (F1620: an unwritable row is a 500); the pipeline then writes its security.access_denied row as for any refusal.
    /// </summary>
    private static async Task DelegateSigningRefusalAsync(HttpContext http, ActorContext actor, RequirePermissionAttribute perm)
    {
        if (perm.Action != Actions.Sign || actor.ActorKind != ActorKind.User) return;
        var evaluator = http.RequestServices.GetRequiredService<IAccessEvaluator>();
        if (!await evaluator.HasActiveDelegationAsync(actor.ActorId, perm.Area, http.RequestAborted)) return;
        // Run 16 R4 (FX16-16, C9): the event follows the route's area AND signing kind (a permit slot is a record slot), one mapping
        var kind = http.GetEndpoint()?.Metadata.GetMetadata<Wrenchwell.Modules.Identity.Contracts.SigningRouteKindMetadata>()?.Kind
                   ?? Wrenchwell.Modules.Identity.Contracts.SigningRouteKind.WorkOrder;
        // Run 16 Gate 4 (F1877, W6): the healthcare area's event comes from the Healthcare module (no healthcare literal in a core module)
        var action = perm.Area == Areas.Healthcare ? Wrenchwell.Modules.Healthcare.Contracts.HcfR2Events.SignRefused
            : Wrenchwell.Modules.Identity.Contracts.SigningRefusalEvents.For(perm.Area, kind);
        await http.RequestServices.GetRequiredService<Wrenchwell.Modules.Audit.Contracts.IRefusalAudit>().WriteRequiredOrFailAsync(new Wrenchwell.Modules.Audit.Contracts.AuditEntry(action,
            "request", Guid.Empty, null,
            new
            {
                code = Wrenchwell.Modules.Identity.Contracts.SigningR2Codes.DelegateNotAllowed, permission = $"{perm.Area}.{perm.Action}", signer_user_id = actor.ActorId,
                actor_kind = ActorKinds.ToDb(actor.ActorKind), route = ProblemMiddleware.RouteOf(http),
            }, null), http.RequestAborted);
        throw new ForbiddenException(Wrenchwell.Modules.Identity.Contracts.SigningR2Codes.DelegateNotAllowedText, code: Wrenchwell.Modules.Identity.Contracts.SigningR2Codes.DelegateNotAllowed);
    }
}

/// <summary>
/// Endpoint filter of <see cref="RequireAnyPermissionAttribute"/> (Run 6 CO-R6-7 item 3, A7): the caller must hold ANY ONE of the listed
/// verbs of the area (at some site; the service still checks the record's site). Refused with 403 at the route, before the handler loads
/// the record, so a nonexistent id answers 403 to a person who could never act on it.
/// </summary>
public sealed class AnyPermissionFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var any = http.GetEndpoint()?.Metadata.GetMetadata<RequireAnyPermissionAttribute>()
                  ?? throw new InvalidOperationException("AnyPermissionFilter needs RequireAnyPermission metadata on the same route.");
        var actor = http.RequestServices.GetRequiredService<ActorContext>();
        if (actor.OrgId is null || actor.ActorKind == ActorKind.SystemJob) throw new UnauthenticatedException();
        var access = await http.RequestServices.GetRequiredService<IAccessEvaluator>().ForUserAsync(actor.ActorId, null, http.RequestAborted);
        if (!any.Actions.Any(a => access.Has(any.Area, a))) throw new ForbiddenException();
        return await next(context);
    }
}

/// <summary>
/// Endpoint filter of <see cref="EndpointExtensions.OnAllSites"/> (R6h SR1, D88): the route reads organization-wide data that
/// is not filtered by site, so the permission of its <see cref="RequirePermissionAttribute"/> must be held on all sites
/// (an own grant, as for import batches, R6f finding 6). A grant limited to named sites is refused with 403, audited as an
/// access denial by the pipeline. Runs after <see cref="PermissionFilter"/>.
/// </summary>
public sealed class AllSitesFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var perm = http.GetEndpoint()?.Metadata.GetMetadata<RequirePermissionAttribute>()
                   ?? throw new InvalidOperationException("OnAllSites needs Requires(area, action) on the same route.");
        // Run 13 R4 (FLT-51-AC5): a read narrowed by the named query parameter is decided by the service at the asset's site instead.
        // Run 13 fix round 2 (A1, RS): only a non-empty Guid narrows it; an empty or unreadable value keeps the all-sites requirement
        if (http.GetEndpoint()?.Metadata.GetMetadata<AllSitesWaivedByQueryAttribute>() is { } waived && http.Request.Query.TryGetValue(waived.Parameter, out var narrowed)
            && narrowed.Count == 1 && Guid.TryParse(narrowed[0], out var narrowedId) && narrowedId != Guid.Empty)
            return await next(context);
        var actor = http.RequestServices.GetRequiredService<ActorContext>();
        var access = await http.RequestServices.GetRequiredService<IAccessEvaluator>().ForUserAsync(actor.ActorId, null, http.RequestAborted);
        // fix round 3 ruling RS (CSE-FR3-5): an all-sites requirement is met by an OWN grant only; a delegation never satisfies it
        if (access.OwnSitesFor($"{perm.Area}.{perm.Action}") is not { AllSites: true })
        {
            throw new ForbiddenException("This needs the permission on all sites; yours is limited to named sites.");
        }

        return await next(context);
    }
}

/// <summary>Run 14 R4: an alternate route permission (<see cref="EndpointExtensions.OrRequires"/>).</summary>
public sealed record AlternatePermissionAttribute(string Area, string Action);

/// <summary>Run 13 R4 (FLT-51-AC5): the all-sites requirement of the route does not apply when the request carries this query parameter (the service scopes it).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllSitesWaivedByQueryAttribute(string parameter) : Attribute
{
    public string Parameter { get; } = parameter;
}

public static class EndpointExtensions
{
    public static RouteHandlerBuilder Requires(this RouteHandlerBuilder b, string area, string action) =>
        b.WithMetadata(new RequirePermissionAttribute(area, action)).AddEndpointFilter<PermissionFilter>();

    /// <summary>
    /// Run 6 CO-R6-7 item 3 (A7): the route requires ANY ONE of <paramref name="actions"/> on <paramref name="area"/> (the any-of marker,
    /// <see cref="RequireAnyPermissionAttribute"/>), enforced at the route by <see cref="AnyPermissionFilter"/>.
    /// </summary>
    /// <summary>
    /// Run 14 R4 (REF-42, REF-43; spec 5): the route's <see cref="Requires"/> permission OR this one admits the caller at the route (at some
    /// site); the service still decides the record's site and the verb its layout names (a pack whose people act through their own area, such
    /// as the refrigerant technician on the generic entry routes of a refrigerant record).
    /// </summary>
    public static RouteHandlerBuilder OrRequires(this RouteHandlerBuilder b, string area, string action) => b.WithMetadata(new AlternatePermissionAttribute(area, action));

    public static RouteHandlerBuilder RequiresAny(this RouteHandlerBuilder b, string area, params string[] actions) =>
        b.WithMetadata(new RequireAnyPermissionAttribute(area, actions)).AddEndpointFilter<AnyPermissionFilter>();

    /// <summary>The <see cref="Requires"/> permission must be held on all sites (organization-wide data; R6h SR1, D88).</summary>
    public static RouteHandlerBuilder OnAllSites(this RouteHandlerBuilder b) => b.AddEndpointFilter<AllSitesFilter>();

    public static RouteHandlerBuilder SignedIn(this RouteHandlerBuilder b) =>
        b.WithMetadata(new RequireSignedInAttribute()).AddEndpointFilter<PermissionFilter>();

    /// <summary>Explicitly public (sign-in, invitation, health). The structural test accepts only these three markers.</summary>
    public static RouteHandlerBuilder Public(this RouteHandlerBuilder b) => b.WithMetadata(new PublicEndpointAttribute());

    /// <summary>
    /// The answer carries a secret shown once (an API key, a badge code, an invitation link, an authenticator key or
    /// recovery codes). The client-operation middleware never stores its body and refuses a replay (R6f finding 7, D84).
    /// </summary>
    public static RouteHandlerBuilder ReturnsSecret(this RouteHandlerBuilder b) => b.WithMetadata(new ReturnsSecretAttribute());

    /// <summary>
    /// Run 5 R1 (Addendum D29, Gate 3 SF-R5-9): a stock-changing or receiving route REQUIRES the X-Client-Operation-Id header (400
    /// operation_id_required without it), so the client-operation middleware always records it and a retried or doubled request
    /// replays the first answer instead of posting twice. The structural test lists these routes by this metadata.
    /// </summary>
    public static RouteHandlerBuilder RequiresOperationId(this RouteHandlerBuilder b) =>
        b.WithMetadata(new RequiresOperationIdAttribute()).AddEndpointFilter<OperationIdFilter>();

    /// <summary>Run 9 R2 (PEN-13-AC9): a replay of this create answers 200 with the first body (see <see cref="ReplayCreatedAsOkAttribute"/>).</summary>
    public static RouteHandlerBuilder ReplayCreatedAsOk(this RouteHandlerBuilder b) => b.WithMetadata(new ReplayCreatedAsOkAttribute());

    /// <summary>
    /// Run 9 Gate 4 V12: the request body carries key material (a key or a passphrase), so the client-operation middleware refuses the
    /// X-Client-Operation-Id header on this route (400 operation_id_not_accepted) and never stores a hash of the body.
    /// </summary>
    public static RouteHandlerBuilder RefusesOperationId(this RouteHandlerBuilder b) => b.WithMetadata(new RefusesOperationIdAttribute());
}

/// <summary>Endpoint metadata: the route's body carries key material; an X-Client-Operation-Id is refused (see <see cref="EndpointExtensions.RefusesOperationId"/>).</summary>
public sealed record RefusesOperationIdAttribute;

/// <summary>Endpoint metadata: the route refuses a request without X-Client-Operation-Id (see <see cref="EndpointExtensions.RequiresOperationId"/>).</summary>
public sealed record RequiresOperationIdAttribute;

/// <summary>
/// Run 9 R2 (PEN-13-AC9): endpoint metadata of a create route whose replay (the same X-Client-Operation-Id again) answers 200 with the stored body
/// instead of the stored 201: the client learns the record exists already, nothing is created twice. Only routes marked with it change.
/// </summary>
public sealed record ReplayCreatedAsOkAttribute;

public sealed class OperationIdFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var headers = context.HttpContext.Request.Headers;
        if (!headers.TryGetValue(ClientOperationMiddleware.Header, out var raw) || string.IsNullOrWhiteSpace(raw.ToString()))
        {
            throw new CodedException(400, "operation_id_required",
                "This change needs a client operation id (header X-Client-Operation-Id) so that a retry never posts it twice.");
        }

        return await next(context);
    }
}

public sealed record PublicEndpointAttribute;

/// <summary>Endpoint metadata: the response carries a shown-once secret (see <see cref="EndpointExtensions.ReturnsSecret"/>).</summary>
public sealed record ReturnsSecretAttribute;
