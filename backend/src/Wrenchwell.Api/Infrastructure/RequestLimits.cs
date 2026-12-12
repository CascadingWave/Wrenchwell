using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Global per-request rate limit (PLT-49 AC1, TA "request rate limiter"; R6b security observation 4). Built on ASP.NET
/// Core rate limiting: every /api request passes a chained limiter, one fixed window per organization and one per client
/// (the session, or the API key) inside it, so one organization or one client over its rate gets 429 with Retry-After
/// while every other organization is unaffected. The limit values are rule data (rule set platform.request_limits; an
/// organization version can be installed by the operator, but organizations cannot draft one, R6f D84), cached per
/// organization for one window. Requests with no
/// organization yet (sign-in, invitation and reset links) are limited per client address by the setting
/// Web:AnonymousRequestsPerWindow. The operator sees every breach in the structured log (organization id, partition).
/// </summary>
public static class RequestLimits
{
    public const string RuleSet = "platform.request_limits";
    public const string OrgKey = "http.organization_requests_per_window";
    public const string ClientKey = "http.client_requests_per_window";
    public const string WindowKey = "http.window_seconds";

    internal const string PartitionItem = "ww:limit_partition";

    public static IServiceCollection AddWrenchwellRequestLimits(this IServiceCollection services)
    {
        services.AddSingleton<RequestLimitCache>();
        services.AddSingleton<IntakeLimitCache>(); // Run 3 R2a F24: requests.intake values per link
        services.AddSingleton<IntakeWindows>();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // OR41: the general (organization and client) limiter marks the request it rejects, so the 429 text names the limit that was hit
            o.GlobalLimiter = new MarkingLimiter(PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(ctx => Partition(ctx, organization: true)),
                PartitionedRateLimiter.Create<HttpContext, string>(ctx => Partition(ctx, organization: false))));
            // C-14 (D6): a stricter fixed window per client address on the credential routes, composed with the global limiter
            o.AddPolicy(CredentialsPolicy, ctx => AddressWindow(ctx, CredentialsPolicy));
            // CO-C (Run 3 R2a, F24): the SAML ACS has its own bucket with the same values, so an address that used up its
            // credential attempts can still complete a single sign-on (and the other way round)
            o.AddPolicy(SamlAcsPolicy, ctx => AddressWindow(ctx, SamlAcsPolicy));
            // F24 (spec 6, 7.4): the public intake, per client address and per link, values from rule set requests.intake
            o.AddPolicy(PublicIntakePolicy, IntakePartition);
            // Run 16 R5 (FX16-35, F1720): the manual bulk signature verify, a fixed window per organization (concurrent runs inside it stay allowed)
            o.AddPolicy(SignatureVerifyPolicy, SignatureVerifyPartition);
            o.OnRejected = OnRejectedAsync;
        });
        return services;
    }

    /// <summary>
    /// CO-R7-14 (CSE-22): the client address key of every per-address window. Null is "unknown"; an IPv4 address is its text; an
    /// IPv4-mapped IPv6 address is the mapped IPv4 text (one window for both forms); any other IPv6 address is its /64 prefix (the low
    /// 8 bytes zeroed) written "&lt;prefix&gt;/64", so a client rotating addresses inside one /64 (the usual end-site allocation) meets one
    /// window. Window values, counts and the 429 behaviour are unchanged.
    /// </summary>
    public static string AddressKey(System.Net.IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new System.Net.IPAddress(bytes) + "/64";
    }

    private static RateLimitPartition<string> AddressWindow(HttpContext ctx, string policy)
    {
        var cfg = ctx.RequestServices.GetRequiredService<IConfiguration>();
        var permits = cfg.GetValue("Web:AuthRequestsPerWindow", 20);
        var seconds = cfg.GetValue("Web:AuthWindowSeconds", 60);
        var address = AddressKey(ctx.Connection.RemoteIpAddress);
        // Run 17 final review (FR-1): the badge routes keep the credentials policy but count in their OWN per-address bucket with a larger
        // allowance (Web:BadgeRequestsPerWindow, default 120 per window), so a kiosk site behind one NAT address is not refused at shift change
        // by successful sign-ins; failed badges and PINs stay limited by BadgeAttemptLimiter (per device, per address, per badge)
        if (policy == CredentialsPolicy && ctx.Request.Path.StartsWithSegments("/api/v1/auth/badge"))
        {
            var badgePermits = cfg.GetValue("Web:BadgeRequestsPerWindow", 120);
            return RateLimitPartition.GetFixedWindowLimiter($"{policy}-badge:{address}:{badgePermits}:{seconds}", _ => Window(badgePermits, seconds));
        }

        return RateLimitPartition.GetFixedWindowLimiter($"{policy}:{address}:{permits}:{seconds}", _ => Window(permits, seconds));
    }

    /// <summary>Name of the per-address policy on sign-in, MFA, invitation, reset, SSO start and operator sign-in routes (C-14).</summary>
    public const string CredentialsPolicy = "credentials";

    /// <summary>CO-C: the SAML Assertion Consumer Service's own per-address bucket (same values as <see cref="CredentialsPolicy"/>).</summary>
    public const string SamlAcsPolicy = "saml-acs";

    /// <summary>Run 16 R5 (FX16-35): POST /audit/verify-signatures only; Web:SignatureVerifyPerWindow (default 6) per Web:SignatureVerifyWindowSeconds (60).</summary>
    public const string SignatureVerifyPolicy = "signature-verify";

    private static RateLimitPartition<string> SignatureVerifyPartition(HttpContext ctx)
    {
        var cfg = ctx.RequestServices.GetRequiredService<IConfiguration>();
        var (permits, seconds) = VerifyValues(cfg);
        var org = (ctx.Items[PartitionItem] as LimitPartition)?.OrgId;
        return RateLimitPartition.GetFixedWindowLimiter($"{SignatureVerifyPolicy}:{(org is { } o ? o.ToString("N") : "no-organization")}:{permits}:{seconds}", _ => Window(permits, seconds));
    }

    /// <summary>OR45: the verify window values as the limiter applies them (at least 1 permit, at least 1 second).</summary>
    private static (int Permits, int Seconds) VerifyValues(IConfiguration cfg) =>
        (Math.Max(1, cfg.GetValue("Web:SignatureVerifyPerWindow", 6)), Math.Max(1, cfg.GetValue("Web:SignatureVerifyWindowSeconds", 60)));

    /// <summary>OR41: set on a request the general limiter rejected (the endpoint policy never ran for it).</summary>
    internal const string GeneralRejectedItem = "ww:general_limit_rejected";

    /// <summary>OR41: the general limiter, unchanged, marking the request it rejects.</summary>
    private sealed class MarkingLimiter(PartitionedRateLimiter<HttpContext> inner) : PartitionedRateLimiter<HttpContext>
    {
        public override RateLimiterStatistics? GetStatistics(HttpContext resource) => inner.GetStatistics(resource);

        protected override RateLimitLease AttemptAcquireCore(HttpContext resource, int permitCount) => Mark(resource, inner.AttemptAcquire(resource, permitCount));

        protected override async ValueTask<RateLimitLease> AcquireAsyncCore(HttpContext resource, int permitCount, CancellationToken cancellationToken) =>
            Mark(resource, await inner.AcquireAsync(resource, permitCount, cancellationToken));

        private static RateLimitLease Mark(HttpContext resource, RateLimitLease lease)
        {
            if (!lease.IsAcquired) resource.Items[GeneralRejectedItem] = true;
            return lease;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        protected override async ValueTask DisposeAsyncCore()
        {
            await inner.DisposeAsync();
            await base.DisposeAsyncCore();
        }
    }

    /// <summary>F24: every /api/v1/public/* route (form, submit, attachments, asset lookup, confirm, status).</summary>
    public const string PublicIntakePolicy = "public-intake";

    internal const string IntakeItem = "ww:intake_limits";

    private const string SamlAcsRoute = "/api/v1/auth/sso/saml/acs";

    /// <summary>CO-C AC2 (Run 3 R7b, F136): where a throttled ACS post is sent; the sign-in page shows the wait notice for this flag.</summary>
    internal const string SamlAcsThrottledLocation = "/sign-in?sso=throttled";

    /// <summary>
    /// The one rule that decides which routes are credential routes (C-14): POST sign-in, MFA verify and enrolment,
    /// password reset, SSO start and operator sign-in routes, the own password change and the badge routes (Run 17 R4), and every
    /// method of the invitation routes. The SAML ACS (C-01)
    /// is limited per address too, in its own bucket (<see cref="SamlAcsPolicy"/>, CO-C).
    /// </summary>
    public static bool IsCredentialRoute(string method, string pattern)
    {
        if (pattern.StartsWith("/api/v1/auth/invitations", StringComparison.Ordinal)) return true;
        // Run 8 MOB-28-AC3: the pre-auth version answer is rate limited per address like a credential route
        if (pattern == "/api/v1/mobile/version-policy") return true;
        if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)) return false;
        return pattern == "/api/v1/auth/sign-in" || pattern == "/api/v1/auth/mfa/verify" || pattern == "/api/v1/auth/sso/start"
            || pattern == "/api/v1/auth/password-expired" // CSE-R2-08: takes a second-factor or recovery code
            || pattern == "/api/v1/account/password" // Run 17 R4 (S17-8): takes the current password
            || pattern.StartsWith("/api/v1/auth/badge/", StringComparison.Ordinal) // Run 17 R4 (S17-10): badge check and badge sign-in
            || pattern.StartsWith("/api/v1/auth/mfa/enrol/", StringComparison.Ordinal)
            || pattern.StartsWith("/api/v1/auth/mfa/passkey/", StringComparison.Ordinal)
            || pattern.StartsWith("/api/v1/account/mfa/passkey/", StringComparison.Ordinal)
            || pattern.StartsWith("/api/v1/auth/password-reset", StringComparison.Ordinal)
            || pattern.StartsWith("/api/v1/operator/auth/", StringComparison.Ordinal)
            // Run 8 MR8-05: the mobile token sign-in family is throttled exactly like the web sign-in (per address and person)
            || pattern.StartsWith("/api/v1/mobile/auth/", StringComparison.Ordinal);
    }

    /// <summary>Adds the credentials policy to every endpoint of the group that <see cref="IsCredentialRoute"/> selects.</summary>
    public static TBuilder WithCredentialLimits<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(b =>
        {
            if (b is not RouteEndpointBuilder r) return;
            var pattern = "/" + (r.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            var methods = b.Metadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().LastOrDefault()?.HttpMethods ?? [];
            if (methods.Any(m => IsCredentialRoute(m, pattern))) b.Metadata.Add(new EnableRateLimitingAttribute(CredentialsPolicy));
            else if (pattern == SamlAcsRoute && methods.Any(m => string.Equals(m, "POST", StringComparison.OrdinalIgnoreCase))) b.Metadata.Add(new EnableRateLimitingAttribute(SamlAcsPolicy));
        });
        return builder;
    }

    /// <summary>
    /// The public-intake partition: the per-address window (and the per-link window on routes that carry a link token), or
    /// the per-address status-lookup window on the status route. Values were resolved by <see cref="RequestLimitPartitionMiddleware"/>.
    /// </summary>
    private static RateLimitPartition<string> IntakePartition(HttpContext ctx)
    {
        if (ctx.Items[IntakeItem] is not IntakeLimitValues v) return RateLimitPartition.GetNoLimiter("intake-unresolved");
        var windows = ctx.RequestServices.GetRequiredService<IntakeWindows>();
        var address = AddressKey(ctx.Connection.RemoteIpAddress);
        var hour = TimeSpan.FromHours(1);
        string[] keys = v.RefusedKey is { } refused
            ? [refused] // CSE-2 (F144): the per-address window refused before the link was resolved; nothing else is counted or created
            : v.Kind switch
            {
                IntakeRouteKind.Status => [IntakeWindows.Key("status", address, v.StatusPerIp, hour)],
                IntakeRouteKind.Link => [IntakeWindows.Key("ip", address, v.PerIp, hour), IntakeWindows.Key("link", v.LinkKey ?? IntakeLimitCache.UnresolvedLink, v.PerLink, hour)],
                _ => [IntakeWindows.Key("ip", address, v.PerIp, hour)],
            };
        return RateLimitPartition.Get(string.Join('|', keys), _ => new IntakeWindowsLimiter(windows, keys, v.MaxKeys));
    }

    private static RateLimitPartition<string> Partition(HttpContext ctx, bool organization)
    {
        if (ctx.Items[PartitionItem] is not LimitPartition p) return RateLimitPartition.GetNoLimiter("unlimited");
        if (organization)
        {
            if (p.OrgId is not { } org) return RateLimitPartition.GetNoLimiter("no-organization");
            return RateLimitPartition.GetFixedWindowLimiter($"org:{org:N}:{p.Values.OrgPerWindow}:{p.Values.WindowSeconds}", _ => Window(p.Values.OrgPerWindow, p.Values.WindowSeconds));
        }

        return RateLimitPartition.GetFixedWindowLimiter($"client:{p.ClientKey}:{p.Values.ClientPerWindow}:{p.Values.WindowSeconds}", _ => Window(p.Values.ClientPerWindow, p.Values.WindowSeconds));
    }

    private static FixedWindowRateLimiterOptions Window(int permits, int seconds) => new()
    {
        PermitLimit = Math.Max(permits, 1), Window = TimeSpan.FromSeconds(Math.Max(seconds, 1)), QueueLimit = 0, AutoReplenishment = true,
    };

    private static async ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var p = http.Items[PartitionItem] as LimitPartition;
        var retry = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : TimeSpan.FromSeconds(p?.Values.WindowSeconds ?? 60);
        var seconds = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds));
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RequestLimits))
            .LogWarning("Request rate limit reached for organization {OrgId} (client {Client}) on {Method} {Route}; retry after {Seconds} s",
                p?.OrgId?.ToString() ?? "(none)", p?.ClientKind ?? "(none)", http.Request.Method, ProblemMiddleware.RouteOf(http), seconds);
        var policy = http.GetEndpoint()?.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName;
        if (policy == SamlAcsPolicy)
        {
            // CO-C AC2 (Run 3 R7b, F136): the browser arrived by the IdP's form POST, so it goes back to the sign-in page (303, a GET)
            // with one bare flag; the page says to wait a minute. No JSON 429, no number and nothing naming the limit. The limiter
            // itself and the log line above are unchanged.
            http.Response.StatusCode = StatusCodes.Status303SeeOther;
            http.Response.Headers.Location = SamlAcsThrottledLocation;
            return;
        }

        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        if (policy == PublicIntakePolicy)
        {
            // F24: the public pages say only when to retry; nothing about which limit or whose
            await Problems.WriteAsync(http, new CodedException(StatusCodes.Status429TooManyRequests, "rate_limited", $"Too many reports were sent from here. Try again in {seconds} seconds."));
            return;
        }

        if (policy == SignatureVerifyPolicy && !http.Items.ContainsKey(GeneralRejectedItem))
        {
            // OR30: the signature verification has its own small window per organization; say so (and when to retry), not the general request limit
            var cfg = http.RequestServices.GetRequiredService<IConfiguration>();
            var (permits, window) = VerifyValues(cfg); // OR45: the same clamped values the limiter uses
            await Problems.WriteAsync(http, new RateLimitedException(
                $"Signature verification is limited to {permits} runs per {window} seconds for each organization, and that limit is reached. Try again in {seconds} seconds."));
            return;
        }

        var credential = policy is CredentialsPolicy or SamlAcsPolicy;
        // a credential route never says which limit was hit (C-14 AC2)
        var message = credential
            ? $"Too many attempts. Try again in {seconds} seconds."
            : p is null
            ? $"Too many requests. Try again in {seconds} seconds."
            : p.OrgId is null
                ? $"Too many requests from this address (limit {p.Values.ClientPerWindow} per {p.Values.WindowSeconds} seconds). Try again in {seconds} seconds."
                : $"Your organization or this session has reached its request rate limit ({p.Values.OrgPerWindow} requests per organization and {p.Values.ClientPerWindow} per session or key, per {p.Values.WindowSeconds} seconds). Try again in {seconds} seconds.";
        await Problems.WriteAsync(http, new RateLimitedException(message));
    }

    internal sealed record LimitPartition(Guid? OrgId, string ClientKey, string ClientKind, RequestLimitValues Values);
}

public sealed record RequestLimitValues(int OrgPerWindow, int ClientPerWindow, int WindowSeconds);

/// <summary>Per-organization limit values from rule data, cached for one window; <see cref="Forget"/> drops a cached entry.</summary>
public sealed class RequestLimitCache(IServiceScopeFactory scopes, IClock clock, IConfiguration cfg)
{
    private readonly UnitOfWork uow = new(scopes);

    private readonly ConcurrentDictionary<Guid, (RequestLimitValues Values, DateTimeOffset Until)> _byOrg = new();

    public async ValueTask<RequestLimitValues> ForOrganizationAsync(Guid orgId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (_byOrg.TryGetValue(orgId, out var hit) && hit.Until > now) return hit.Values;
        var values = await uow.RunAsync(orgId, async sp =>
        {
            var rules = sp.GetRequiredService<RuleLookup>();
            return new RequestLimitValues(
                await rules.IntAsync(RequestLimits.RuleSet, RequestLimits.OrgKey, ct),
                await rules.IntAsync(RequestLimits.RuleSet, RequestLimits.ClientKey, ct),
                await rules.IntAsync(RequestLimits.RuleSet, RequestLimits.WindowKey, ct));
        }, ct);
        _byOrg[orgId] = (values, now.AddSeconds(Math.Max(values.WindowSeconds, 1)));
        return values;
    }

    /// <summary>Requests without an organization: per client address, from settings (an operational setting, not tenant data).</summary>
    public RequestLimitValues Anonymous() =>
        new(0, cfg.GetValue("Web:AnonymousRequestsPerWindow", 1200), cfg.GetValue("Web:AnonymousWindowSeconds", 60));

    public void Forget(Guid orgId) => _byOrg.TryRemove(orgId, out _);
}

/// <summary>
/// Resolves who a request counts against before the rate limiter runs: the organization and the client (session or
/// API key) from the authenticated principal, or the client address when nobody is signed in. Only /api is limited.
/// </summary>
public sealed class RequestLimitPartitionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, RequestLimitCache cache, IntakeLimitCache intake)
    {
        if (ctx.Request.Path.StartsWithSegments("/api/v1/public"))
        {
            // F24: the public intake's own values (rule set requests.intake; the link's overrides first)
            var route = (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? string.Empty;
            var token = ctx.Request.RouteValues.TryGetValue("token", out var t) ? t as string : null;
            var kind = token is not null ? IntakeRouteKind.Link : route == "/api/v1/public/requests/status" ? IntakeRouteKind.Status : IntakeRouteKind.Address;
            // CSE-2 (F144): the per-address window is checked before the link is resolved
            var address = RequestLimits.AddressKey(ctx.Connection.RemoteIpAddress);
            ctx.Items[RequestLimits.IntakeItem] = await intake.ValuesAsync(kind, token, address, ctx.RequestAborted);
        }

        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            var user = ctx.User;
            if (user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirst(Claims.OrgId)?.Value, out var org))
            {
                var values = await cache.ForOrganizationAsync(org, ctx.RequestAborted);
                var (client, kind) = ctx.Items[ApiKeyMiddleware.PrincipalItem] is ApiKeyPrincipal key
                    ? ($"key:{key.KeyId:N}", "api key")
                    : ($"session:{user.FindFirst(Claims.SessionId)?.Value ?? user.FindFirst(Claims.UserId)?.Value ?? "unknown"}", "session");
                ctx.Items[RequestLimits.PartitionItem] = new RequestLimits.LimitPartition(org, client, kind, values);
            }
            else
            {
                var address = RequestLimits.AddressKey(ctx.Connection.RemoteIpAddress);
                ctx.Items[RequestLimits.PartitionItem] = new RequestLimits.LimitPartition(null, $"address:{address}", "address", cache.Anonymous());
            }
        }

        await next(ctx);
    }
}

/// <summary>Which windows of policy public-intake a public route counts against.</summary>
public enum IntakeRouteKind
{
    /// <summary>The per-address window only (the confirmation link).</summary>
    Address,

    /// <summary>The per-address and the per-link window (every route that carries a link token).</summary>
    Link,

    /// <summary>The per-address status-lookup window (intake.status_lookups_per_hour_per_ip).</summary>
    Status,
}

/// <summary>
/// The public-intake limits of one call: hourly permits per address, per link and for status lookups; the link key is the token
/// hash, or <see cref="IntakeLimitCache.UnresolvedLink"/> for every token that does not resolve (CSE-2, F144). <see cref="MaxKeys"/>
/// is the hard cap of each limiter table (rule intake.limiter_max_keys). <see cref="RefusedKey"/> is set when the pre-resolution window (CR-2)
/// refused the call before the link was resolved: the call counts against that window only.
/// </summary>
public sealed record IntakeLimitValues(IntakeRouteKind Kind, int PerIp, int PerLink, int StatusPerIp, string? LinkKey, int MaxKeys = int.MaxValue, string? RefusedKey = null);

/// <summary>
/// F24: the requests.intake values that apply to a link token (the organization's own version and the link's overrides
/// first), resolved through platform.resolve_intake_link like the public endpoints themselves, cached per token hash for a
/// minute. Unknown, disabled or retired tokens and routes without a token get the platform values.
/// CSE-2 (F144): the per-address window is checked first (with the platform values, which are cached under one key), so a
/// refused caller causes no link resolution and no cache entry; a token that does not resolve is not cached and shares the
/// one link key <see cref="UnresolvedLink"/>; the cache holds at most intake.limiter_max_keys entries, pruned oldest first.
/// </summary>
public sealed class IntakeLimitCache(IServiceScopeFactory scopes, IClock clock, IntakeWindows windows)
{
    /// <summary>CSE-2 (F144): the one per-link window shared by every token that does not resolve to a link.</summary>
    public const string UnresolvedLink = "unresolved";

    public const string MaxKeysRule = "intake.limiter_max_keys";

    /// <summary>Gate 4 CR-2 (F157): the kind of the per-address window counted before link resolution.</summary>
    public const string PreWindow = "pre";

    /// <summary>
    /// The limit of the pre-resolution window: the most calls per address and hour any link or organization may allow
    /// (<see cref="Wrenchwell.Modules.Work.Contracts.IntakeLinkLimitRanges.PerIpHourMax"/>, Functional Spec Requests v1 section 6:
    /// intake.per_ip_per_hour 1 to 100), or the platform value when that is higher.
    /// </summary>
    public static int PreLimit(int platformPerIp) => Math.Max(Wrenchwell.Modules.Work.Contracts.IntakeLinkLimitRanges.PerIpHourMax, platformPerIp);

    private long _resolutions;

    /// <summary>Gate 4 CR-2 (F157): the number of link resolutions (platform.resolve_intake_link) this cache has run.</summary>
    public long Resolutions => Interlocked.Read(ref _resolutions);

    private readonly UnitOfWork uow = new(scopes);
    private readonly ConcurrentDictionary<string, ((int PerIp, int PerLink, int Status) Values, DateTimeOffset Until)> _byKey = new();
    private readonly Lock _platformGate = new();
    private ((int PerIp, int PerLink, int Status) Values, int MaxKeys, DateTimeOffset Until)? _platform;

    private sealed class ResolvedLink
    {
        public Guid OrgId { get; set; }

        public Guid LinkId { get; set; }
    }

    /// <summary>The number of cached link entries (the platform values are held apart).</summary>
    public int Count => _byKey.Count;

    /// <summary>The values without the per-address pre-check (for callers that have no address).</summary>
    public ValueTask<IntakeLimitValues> ValuesAsync(IntakeRouteKind kind, string? token, CancellationToken ct) => ValuesAsync(kind, token, null, ct);

    public async ValueTask<IntakeLimitValues> ValuesAsync(IntakeRouteKind kind, string? token, string? address, CancellationToken ct)
    {
        var platform = await PlatformAsync(ct);
        var (p, max) = (platform.Values, platform.MaxKeys);
        if (token is null) return new IntakeLimitValues(kind, p.PerIp, p.PerLink, p.Status, null, max);

        // CSE-2 (F144), Gate 4 CR-2 (F157): one pre-resolution window per address, counted for EVERY call that carries a link token
        // (refused or not) before any link resolution or cache work. Its limit is the highest per-address value a link or an
        // organization may carry (IntakeLinkLimitRanges.PerIpHourMax, the spec 6 range; never below the platform value), so it never
        // refuses a call a link would allow; the resolved per-address and per-link windows still apply after it.
        if (address is not null)
        {
            var preKey = IntakeWindows.Key(PreWindow, address, PreLimit(p.PerIp), TimeSpan.FromHours(1));
            if (!windows.TryTake([preKey], max, out _)) return new IntakeLimitValues(kind, p.PerIp, p.PerLink, p.Status, null, max, preKey);
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        var key = Convert.ToHexString(hash);
        var now = clock.UtcNow;
        if (_byKey.TryGetValue(key, out var hit) && hit.Until > now)
        {
            return new IntakeLimitValues(kind, hit.Values.PerIp, hit.Values.PerLink, hit.Values.Status, key, max);
        }

        var resolved = await LoadAsync(hash, ct);
        if (resolved is not { } values)
        {
            _byKey.TryRemove(key, out _); // a token that stopped resolving is not kept; misses are never cached
            return new IntakeLimitValues(kind, p.PerIp, p.PerLink, p.Status, UnresolvedLink, max);
        }

        _byKey[key] = (values, now.AddMinutes(1));
        Prune(now, max);
        return new IntakeLimitValues(kind, values.PerIp, values.PerLink, values.Status, key, max);
    }

    /// <summary>At most <paramref name="max"/> entries: ended entries go first, then the oldest (earliest end time).</summary>
    private void Prune(DateTimeOffset now, int max)
    {
        if (_byKey.Count <= max) return;
        foreach (var stale in _byKey.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList()) _byKey.TryRemove(stale, out _);
        var over = _byKey.Count - IntakeWindows.Target(max);
        if (over <= 0) return;
        foreach (var oldest in _byKey.OrderBy(e => e.Value.Until).Take(over).Select(e => e.Key).ToList()) _byKey.TryRemove(oldest, out _);
    }

    /// <summary>The platform values (no link) and the table cap, read once a minute.</summary>
    private async ValueTask<((int PerIp, int PerLink, int Status) Values, int MaxKeys, DateTimeOffset Until)> PlatformAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        lock (_platformGate)
        {
            if (_platform is { } cached && cached.Until > now) return cached;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var _ = db.UnscopedRegistryRead();
        var rules = scope.ServiceProvider.GetRequiredService<RuleLookup>();
        var values = await ReadAsync(rules, null, ct);
        var max = Math.Max(await rules.IntAsync(RuleSets.RequestsIntake, MaxKeysRule, ct), 1);
        var entry = (values, max, now.AddMinutes(1));
        lock (_platformGate) _platform = entry;
        return entry;
    }

    /// <summary>The values of the link the token resolves to, or null when it does not resolve (unknown, disabled, retired).</summary>
    private async Task<(int PerIp, int PerLink, int Status)?> LoadAsync(byte[] hash, CancellationToken ct)
    {
        Interlocked.Increment(ref _resolutions);
        ResolvedLink? link;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var _ = db.UnscopedRegistryRead();
            link = await db.Database.SqlQuery<ResolvedLink>($"SELECT org_id AS \"OrgId\", link_id AS \"LinkId\" FROM platform.resolve_intake_link({hash})").FirstOrDefaultAsync(ct);
        }

        if (link is null) return null;
        return await uow.RunAsync(link.OrgId, async sp =>
        {
            var row = await sp.GetRequiredService<AppDbContext>().Set<Wrenchwell.Data.Entities.IntakeLink>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == link.LinkId, ct);
            return await ReadAsync(sp.GetRequiredService<RuleLookup>(), row, ct);
        }, ct);
    }

    private static async Task<(int, int, int)> ReadAsync(RuleLookup rules, Wrenchwell.Data.Entities.IntakeLink? link, CancellationToken ct) =>
    (
        link?.RatePerIpHour ?? await rules.IntAsync(RuleSets.RequestsIntake, "intake.per_ip_per_hour", ct),
        link?.RatePerLinkHour ?? await rules.IntAsync(RuleSets.RequestsIntake, "intake.per_link_per_hour", ct),
        await rules.IntAsync(RuleSets.RequestsIntake, "intake.status_lookups_per_hour_per_ip", ct)
    );
}

/// <summary>
/// Shared fixed windows of policy public-intake, keyed by kind, partition, permits and length. One call takes a permit from
/// every window it counts against, or from none (all are checked first, under one lock). No timers: a window restarts when a
/// call arrives after it ended. CSE-2 (F144): a refused call creates no window; the table holds at most the cap of per-address windows
/// (intake.limiter_max_keys) and is pruned on every path, ended windows first, then the oldest per-address ones; shared per-link
/// windows are never evicted (CR-3, F158).
/// </summary>
public sealed class IntakeWindows
{
    private sealed class Counter(int permits, TimeSpan length)
    {
        public int Permits { get; } = permits;

        public TimeSpan Length { get; } = length;

        public DateTimeOffset Start { get; set; } = DateTimeOffset.MinValue;

        public int Used { get; set; }
    }

    private readonly Dictionary<string, Counter> _counters = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private int _lastMax = int.MaxValue;

    public static string Key(string kind, string partition, int permits, TimeSpan length) =>
        $"{kind}:{partition}:{Math.Max(permits, 1)}:{(long)length.TotalSeconds}";

    /// <summary>Pruning goes a tenth below the cap, so a table at its cap is not re-sorted on every call.</summary>
    internal static int Target(int max) => Math.Max(max - (max / 10), 1);

    /// <summary>The number of windows held.</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _counters.Count;
        }
    }

    /// <summary>True when the window exists, has not ended and has no permit left (nothing is created or counted).</summary>
    public bool IsRefused(string key, int maxKeys)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            _lastMax = maxKeys;
            Prune(now, maxKeys);
            return _counters.TryGetValue(key, out var c) && now - c.Start < c.Length && c.Used >= c.Permits;
        }
    }

    /// <summary>Takes one permit of every window, or none, under the last cap seen (see the overload with the cap).</summary>
    public bool TryTake(IReadOnlyList<string> keys, out TimeSpan retryAfter)
    {
        int max;
        lock (_gate) max = _lastMax;
        return TryTake(keys, max, out retryAfter);
    }

    /// <summary>
    /// Takes one permit of every window, or none; on refusal the time until the latest refusing window restarts. Windows are
    /// created only when the call is allowed; the table is pruned to <paramref name="maxKeys"/> on every path.
    /// </summary>
    public bool TryTake(IReadOnlyList<string> keys, int maxKeys, out TimeSpan retryAfter)
    {
        var now = DateTimeOffset.UtcNow;
        retryAfter = TimeSpan.Zero;
        lock (_gate)
        {
            _lastMax = maxKeys;
            try
            {
                var refusing = new List<Counter>();
                foreach (var key in keys)
                {
                    if (!_counters.TryGetValue(key, out var c)) continue;
                    if (now - c.Start >= c.Length)
                    {
                        c.Start = now;
                        c.Used = 0;
                    }

                    if (c.Used >= c.Permits) refusing.Add(c);
                }

                if (refusing.Count > 0)
                {
                    retryAfter = refusing.Max(c => c.Start + c.Length - now);
                    return false;
                }

                foreach (var key in keys)
                {
                    if (!_counters.TryGetValue(key, out var c))
                    {
                        var parts = key.Split(':');
                        c = new Counter(int.Parse(parts[^2], CultureInfo.InvariantCulture), TimeSpan.FromSeconds(long.Parse(parts[^1], CultureInfo.InvariantCulture))) { Start = now };
                        _counters[key] = c;
                    }

                    c.Used++;
                }

                return true;
            }
            finally
            {
                Prune(now, maxKeys);
            }
        }
    }

    /// <summary>
    /// At most <paramref name="max"/> per-address windows: ended windows (of any kind; an ended window restarts anyway) go first, then
    /// the oldest per-address windows (earliest start). Gate 4 CR-3 (F158): a live shared per-link window (link:*, including
    /// link:unresolved) is never evicted, so rotating addresses cannot reset a link's hourly count. Called under the lock.
    /// </summary>
    private void Prune(DateTimeOffset now, int max)
    {
        if (_counters.Count <= max) return;
        foreach (var stale in _counters.Where(e => now - e.Value.Start >= e.Value.Length).Select(e => e.Key).ToList()) _counters.Remove(stale);
        var perAddress = _counters.Where(e => !IsShared(e.Key)).ToList();
        var over = perAddress.Count - Target(max);
        if (over <= 0) return;
        foreach (var oldest in perAddress.OrderBy(e => e.Value.Start).Take(over).Select(e => e.Key).ToList()) _counters.Remove(oldest);
    }

    /// <summary>CR-3 (F158): the shared per-link windows (kind "link"), kept by pruning.</summary>
    private static bool IsShared(string key) => key.StartsWith(SharedKind + ":", StringComparison.Ordinal);

    private const string SharedKind = "link";
}

/// <summary>The limiter of one public-intake partition over <see cref="IntakeWindows"/> (no queue; a refusal carries Retry-After).</summary>
internal sealed class IntakeWindowsLimiter(IntakeWindows windows, IReadOnlyList<string> keys, int maxKeys) : RateLimiter
{
    private long _lastUse = System.Diagnostics.Stopwatch.GetTimestamp();

    public override TimeSpan? IdleDuration => System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastUse));

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        Interlocked.Exchange(ref _lastUse, System.Diagnostics.Stopwatch.GetTimestamp());
        return permitCount == 0 ? new Lease(true, TimeSpan.Zero) : windows.TryTake(keys, maxKeys, out var retry) ? new Lease(true, TimeSpan.Zero) : new Lease(false, retry);
    }

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) => ValueTask.FromResult(AttemptAcquireCore(permitCount));

    private sealed class Lease(bool acquired, TimeSpan retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames => acquired ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = !acquired && metadataName == MetadataName.RetryAfter.Name ? retryAfter : null;
            return metadata is not null;
        }
    }
}
