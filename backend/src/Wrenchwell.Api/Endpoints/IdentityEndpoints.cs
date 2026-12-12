using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

public static class IdentityEndpoints
{
    public static void MapIdentity(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        auth.MapGet("/organization", async (string? org, SignInService signIn, CancellationToken ct) =>
        {
            var o = await signIn.ResolveOrganizationAsync(org, ct);
            return o is { Status: "active" } ? Results.Ok(new { name = o.Value.Name }) : Results.Ok(new { name = (string?)null });
        }).Public();

        auth.MapPost("/sign-in", async (SignInRequest req, HttpContext http, SignInService signIn, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            var result = await signIn.SignInAsync(req, http.Connection.RemoteIpAddress, ct);
            // UX1 contract B: a pending first-time setup is carried in the ww_enrol cookie; any other answer to a new
            // password sign-in ends an earlier pending setup in this browser
            if (result.Status == "mfa_enrolment_required" && result.Ticket is { } ticket) SetEnrolCookie(http, web.Value, ticket);
            else ClearEnrolCookie(http, web.Value);
            return SignInResponse(result, http, web.Value);
        }).Public();

        // R6d PLT-12 AC4: a password stopped by aging is replaced here; the person then signs in again with the new one
        auth.MapPost("/password-expired", async (ExpiredPasswordChange req, HttpContext http, SignInService signIn, CancellationToken ct) =>
        {
            await signIn.ChangeExpiredPasswordAsync(req, http.Connection.RemoteIpAddress, ct);
            return Results.Ok(new { status = "password_changed" });
        }).Public();

        auth.MapPost("/mfa/verify", async (MfaVerifyRequest req, HttpContext http, SignInService signIn, IOptions<WebOptions> web, CancellationToken ct) =>
            SignInResponse(await signIn.VerifyMfaAsync(req, http.Connection.RemoteIpAddress, ct), http, web.Value)).Public();

        // UX1 F24 (CSE-UX1-01): the ticket comes only from the body (the page that just signed in with the password), never
        // from the ww_enrol cookie: a cookie left in a shared browser must not let the next person enrol their authenticator
        auth.MapPost("/mfa/enrol/start", async (EnrolStartBody body, MfaService mfa, CancellationToken ct) =>
            Results.Ok(await mfa.StartAsync(EnrolTicket(body.Ticket), ct))).Public().ReturnsSecret();

        auth.MapPost("/mfa/enrol/confirm", async (MfaEnrolConfirm req, HttpContext http, MfaService mfa, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            var result = await mfa.ConfirmAsync(req with { Ticket = EnrolTicket(req.Ticket) }, http.Connection.RemoteIpAddress, ct);
            if (result.Session is { } s) SetSessionCookie(http, web.Value, s);
            ClearEnrolCookie(http, web.Value); // single use: the setup is complete
            return Results.Ok(new { recoveryCodes = result.RecoveryCodes, signedIn = result.Session is not null });
        }).Public().ReturnsSecret();

        // UX1 contract B: whether this browser holds a pending first-time setup (step 2 can resume after a refresh)
        auth.MapGet("/mfa/enrol/pending", async (HttpContext http, SignInService signIn, IUnitOfWork uow, CancellationToken ct) =>
        {
            if (signIn.ReadTicket(http.Request.Cookies[EnrolCookie], "enrol") is not { } t) return Results.Ok(new { pending = false });
            // UX1 F24 (CSE-UX1-01): only whether a setup is pending, never whose; resuming needs the password again
            var email = await uow.RunAsync(t.OrgId, sp => sp.GetRequiredService<MfaService>().PendingEnrolmentEmailAsync(t.UserId, ct), ct);
            return Results.Ok(new { pending = email is not null });
        }).Public();

        // C-02 (D3): passkeys as the second step. Never passwordless: every route needs the password-step ticket, the
        // forced-enrolment ticket or a signed-in session.
        auth.MapPost("/mfa/enrol/passkey/options", async (PasskeyTicketBody body, PasskeyService pk, CancellationToken ct) =>
            Results.Ok(await pk.RegisterOptionsAsync(EnrolTicket(body.Ticket) ?? throw new UnauthenticatedException("The sign-in step expired. Start again."), ct))).Public();
        auth.MapPost("/mfa/enrol/passkey/confirm", async (PasskeyRegisterBody req, HttpContext http, PasskeyService pk, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            var ticket = EnrolTicket(req.Ticket) ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
            var result = await pk.RegisterConfirmAsync(ticket, req.ChallengeToken, req.Attestation, req.Label, http.Connection.RemoteIpAddress, ct);
            if (result.Session is { } s) SetSessionCookie(http, web.Value, s);
            ClearEnrolCookie(http, web.Value);
            return Results.Ok(new { factorId = result.FactorId, recoveryCodes = result.RecoveryCodes, signedIn = result.Session is not null });
        }).Public().ReturnsSecret();
        auth.MapPost("/mfa/passkey/options", async (PasskeyTicketBody body, PasskeyService pk, CancellationToken ct) =>
            Results.Ok(await pk.AssertOptionsAsync(body.Ticket, ct))).Public();
        auth.MapPost("/mfa/passkey/verify", async (PasskeyVerifyBody req, HttpContext http, PasskeyService pk, IOptions<WebOptions> web, CancellationToken ct) =>
            SignInResponse(await pk.VerifyAsync(req.Ticket, req.ChallengeToken, req.Assertion, http.Connection.RemoteIpAddress, ct), http, web.Value)).Public();

        // UX1 contract B: Cancel at step 2 (no session yet, so not sign-out): forgets the pending setup in this browser
        auth.MapPost("/mfa/enrol/cancel", (HttpContext http, IOptions<WebOptions> web) =>
        {
            ClearEnrolCookie(http, web.Value);
            return Results.NoContent();
        }).Public();

        auth.MapPost("/sign-out", async (HttpContext http, AccountService account, ActorContext actor, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            if (actor.SessionId is { } sid) await account.RevokeSessionAsync(actor.ActorId, sid, ct);
            http.Response.Cookies.Delete(web.Value.SessionCookieName, new CookieOptions { Path = "/", Secure = web.Value.SecureCookies });
            ClearEnrolCookie(http, web.Value);
            return Results.NoContent();
        }).SignedIn();

        auth.MapGet("/me", async (HttpContext http, ActorContext actor, IAccessEvaluator access, ISiteService sites, AppDbContext db, CancellationToken ct) =>
        {
            var a = await access.ForUserAsync(actor.ActorId, null, ct);
            using var _ = db.UnscopedRegistryRead();
            var org = db.Set<Data.Entities.Organization>().Where(o => o.Id == actor.OrgId).Select(o => new { o.Id, o.Code, o.Name, o.DefaultTimeZone, o.OrgKind }).Single();
            // Run 13 R3 (Developer, E2E live run of R2): the session kind from the server, so a badge (shared-device) session is still known after a
            // full page load (a scanned label opens a new page); the screens asked the PIN only when the in-memory sign-in route said badge
            var sess = actor.SessionId is { } sid
                ? db.Set<Data.Entities.Session>().Where(s => s.Id == sid && s.UserId == actor.ActorId).Select(s => new { s.Kind, s.SharedDeviceDeclared }).SingleOrDefault()
                : null;
            return Results.Ok(new
            {
                // Run 6 R4a (PLT-32 rule 3, P 14 row 31): production | sandbox; the shell's permanent sandbox banner reads it
                environment = org.OrgKind,
                user = new { id = actor.ActorId, name = actor.ActorName, email = http.User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value },
                organization = org,
                permissions = a.PermissionKeys,
                // Run 5 R4 (K248): the caller's own grants that cover every site, so organization-wide actions (the part catalogue,
                // vendors, inventory settings; the server's OnAllSites rule) can be offered disabled-with-reason instead of refused
                allSitesPermissions = a.OwnGrants.Where(g => g.Value.AllSites).Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                sites = await sites.ListAsync(ct),
                session = new
                {
                    idleExpiresAt = http.User.FindFirst(Claims.IdleExpires)?.Value,
                    absoluteExpiresAt = http.User.FindFirst(Claims.AbsoluteExpires)?.Value,
                    // R4b K8-65: the timeout-warning claim exists only on a COOKIE session; a mobile bearer (allowed on every tenant
                    // route, K8-04) has none and the bare Parse answered 500. The session timer fields are cookie facts - null for a bearer.
                    warningSeconds = http.User.FindFirst(Claims.WarningSeconds)?.Value is { } warning
                        ? int.Parse(warning, System.Globalization.CultureInfo.InvariantCulture) : (int?)null,
                    sharedDevice = sess is not null && (sess.Kind == "shared_device" || sess.SharedDeviceDeclared),
                },
            });
        }).SignedIn();

        auth.MapPost("/keep-alive", (HttpContext http) => Results.Ok(new { idleExpiresAt = http.User.FindFirst(Claims.IdleExpires)?.Value })).SignedIn();

        // C-16: a page opened from an emailed link has made no /api call yet, so it has no XSRF-TOKEN cookie for its
        // first POST; this answer exists only so CsrfMiddleware sets that cookie (no body, nothing read or changed)
        auth.MapGet("/xsrf", () => Results.NoContent()).Public();

        // C-16 (D8): the token travels in a POST body; new links carry it in the URL fragment, never in a path or query
        auth.MapPost("/invitations/peek", async (LinkTokenBody req, InvitationService inv, CancellationToken ct) =>
            await inv.PeekAsync(req.Token ?? string.Empty, ct) is { } v ? Results.Ok(v) : Results.NotFound(new { detail = "This invitation is not valid or has expired." })).Public();
        auth.MapPost("/invitations/accept", async (AcceptInvitationBody req, InvitationService inv, CancellationToken ct) =>
            await inv.AcceptAsync(req.Token ?? string.Empty, new AcceptInvitationRequest(req.Password ?? string.Empty, req.FullName), ct)
                ? Results.Ok(new { accepted = true }) : Results.NotFound(new { detail = "This invitation is not valid or has expired." })).Public();

        // C-16: the path forms stay for one release (links already emailed keep working), marked deprecated
        auth.MapGet("/invitations/{token}", async (string token, HttpContext http, InvitationService inv, CancellationToken ct) =>
        {
            LinkTokenDeprecation.Mark(http);
            return await inv.PeekAsync(token, ct) is { } v ? Results.Ok(v) : Results.NotFound(new { detail = "This invitation is not valid or has expired." });
        }).Public().Deprecated("2026-11-01", "2027-05-01"); // PLT-29: C-16 path-token form (Run 2), sunset after one release

        auth.MapPost("/invitations/{token}", async (string token, AcceptInvitationRequest req, HttpContext http, InvitationService inv, CancellationToken ct) =>
        {
            LinkTokenDeprecation.Mark(http);
            return await inv.AcceptAsync(token, req, ct) ? Results.Ok(new { accepted = true }) : Results.NotFound(new { detail = "This invitation is not valid or has expired." });
        }).Public().Deprecated("2026-11-01", "2027-05-01"); // PLT-29: C-16 path-token form (Run 2), sunset after one release

        var account = api.MapGroup("/account");
        account.MapPost("/password", async (ChangePasswordRequest req, AccountService svc, CancellationToken ct) =>
        {
            await svc.ChangePasswordAsync(req, ct);
            return Results.NoContent();
        }).SignedIn();
        account.MapGet("/sessions", async (AccountService svc, ActorContext actor, CancellationToken ct) => Results.Ok(await svc.SessionsAsync(actor.ActorId, ct))).SignedIn();
        account.MapPost("/sessions/{id:guid}/revoke", async (Guid id, AccountService svc, ActorContext actor, CancellationToken ct) =>
        {
            await svc.RevokeSessionAsync(actor.ActorId, id, ct);
            return Results.NoContent();
        }).SignedIn();
        account.MapGet("/mfa", async (MfaService mfa, ActorContext actor, CancellationToken ct) => Results.Ok(await mfa.ListFactorsAsync(actor.ActorId, ct))).SignedIn();
        // C-02: add a passkey from My account (signed-in session; ruling Q1: no extra step-up, as for an authenticator app)
        account.MapPost("/mfa/passkey/register/options", async (PasskeyService pk, CancellationToken ct) => Results.Ok(await pk.RegisterOptionsAsync(null, ct))).SignedIn();
        account.MapPost("/mfa/passkey/register/confirm", async (PasskeyRegisterBody req, HttpContext http, PasskeyService pk, CancellationToken ct) =>
        {
            var result = await pk.RegisterConfirmAsync(null, req.ChallengeToken, req.Attestation, req.Label, http.Connection.RemoteIpAddress, ct);
            return Results.Ok(new { factorId = result.FactorId, recoveryCodes = result.RecoveryCodes });
        }).SignedIn().ReturnsSecret();
        account.MapPost("/mfa/{id:guid}/remove", async (Guid id, MfaService mfa, ActorContext actor, CancellationToken ct) =>
        {
            await mfa.RemoveOwnFactorAsync(actor.ActorId, id, ct);
            return Results.NoContent();
        }).SignedIn();

        var users = api.MapGroup("/users");
        users.MapGet("/", async ([AsParameters] PageQuery q, UserService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new PageRequest(q.Page ?? 1, q.PageSize ?? 25, q.Search, q.Status, q.Sort, q.Dir), ct))).Requires(Areas.Users, Actions.View);
        users.MapPost("/", async (InviteUserRequest req, UserService svc, CancellationToken ct) =>
            Results.Created((string?)null, await svc.InviteAsync(req, ct))).Requires(Areas.Users, Actions.Create).ReturnsSecret();
        users.MapGet("/{id:guid}", async (Guid id, UserService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Users, Actions.View);
        users.MapPut("/{id:guid}", async (Guid id, UpdateUserRequest req, UserService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Users, Actions.Edit);
        users.MapPost("/{id:guid}/reactivate", async (Guid id, DeactivateUserRequest req, UserService svc, CancellationToken ct) =>
        {
            await svc.ReactivateAsync(id, req, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);
        users.MapPost("/{id:guid}/invitation/withdraw", async (Guid id, DeactivateUserRequest req, UserService svc, CancellationToken ct) =>
        {
            await svc.WithdrawInvitationAsync(id, req, ct); // PLT-15 AC3
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);
        users.MapGet("/{id:guid}/effective-access", async (Guid id, DateOnly? asOf, UserService svc, IAccessEvaluator access, CancellationToken ct) =>
            Results.Ok(await svc.EffectiveAccessAsync(id, asOf, access, ct))).Requires(Areas.Users, Actions.View);
        users.MapPost("/{id:guid}/deactivate", async (Guid id, DeactivateUserRequest req, UserService svc, CancellationToken ct) =>
        {
            // Run 13 R4 (FLT-47-AC2): the confirmation lists the qualifications the deactivation ended (204 when none)
            var ended = await svc.DeactivateAsync(id, req, ct);
            return ended.Count == 0 ? Results.NoContent() : Results.Ok(new { endedQualifications = ended });
        }).Requires(Areas.Users, Actions.Administer);
        users.MapPost("/{id:guid}/role-assignments", async (Guid id, AssignRoleRequest req, UserService svc, CancellationToken ct) =>
            Results.Ok(await svc.AssignWithWarningsAsync(id, req, ct))).Requires(Areas.Users, Actions.Administer);
        users.MapPost("/role-assignments/{id:guid}/revoke", async (Guid id, RevokeAssignmentRequest req, UserService svc, CancellationToken ct) =>
        {
            await svc.RevokeAssignmentAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);
        users.MapPost("/{id:guid}/mfa-reset", async (Guid id, ReasonBody body, MfaService mfa, CredentialRequestService requests, CancellationToken ct) =>
        {
            await requests.EnsureDirectResetAllowedAsync(id, ct); // Run 15 R2 (REC-20): 409 credential_request_required with the regulated records pack on
            await mfa.ResetForUserAsync(id, body.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);
        users.MapGet("/{id:guid}/sessions", async (Guid id, AccountService svc, CancellationToken ct) => Results.Ok(await svc.SessionsAsync(id, ct))).Requires(Areas.Users, Actions.Administer);
        users.MapPost("/{id:guid}/sessions/{sid:guid}/revoke", async (Guid id, Guid sid, AccountService svc, CancellationToken ct) =>
        {
            await svc.RevokeSessionAsync(id, sid, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);

        var roles = api.MapGroup("/roles");
        roles.MapGet("/", async (string? status, RoleService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(status, ct))).Requires(Areas.Roles, Actions.View);
        roles.MapGet("/{id:guid}", async (Guid id, RoleService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Roles, Actions.View);
        roles.MapPost("/", async (SaveRoleRequest req, RoleService svc, CancellationToken ct) => Results.Ok(new { id = await svc.SaveAsync(null, req, ct) })).Requires(Areas.Roles, Actions.Create);
        roles.MapPut("/{id:guid}", async (Guid id, SaveRoleRequest req, RoleService svc, CancellationToken ct) => Results.Ok(new { id = await svc.SaveAsync(id, req, ct) })).Requires(Areas.Roles, Actions.Edit);
        roles.MapPost("/{id:guid}/retire", async (Guid id, ReasonBody body, RoleService svc, CancellationToken ct) =>
        {
            await svc.RetireAsync(id, body.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Roles, Actions.Administer);
        api.MapGet("/permissions", async (RoleService svc, CancellationToken ct) => Results.Ok(await svc.CatalogAsync(ct))).Requires(Areas.Roles, Actions.View);

        var sites = api.MapGroup("/sites");
        sites.MapGet("/", async (string? status, string? search, ISiteService svc, CancellationToken ct) => Results.Ok(await svc.ListVisibleAsync(status, search, ct))).Requires(Areas.Sites, Actions.View);
        sites.MapPost("/", async (SiteInput req, ISiteService svc, CancellationToken ct) => Results.Ok(new { id = await svc.CreateAsync(req, ct) })).Requires(Areas.Sites, Actions.Create);
        // Run 7 CO-R7-16: only zones the site form accepts (the database list filtered by the runtime resolver, SiteDateMath.IsKnownZone)
        api.MapGet("/time-zones", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok((await TimeZones.ListAsync(db, ct)).Where(SiteDateMath.IsKnownZone).ToList())).SignedIn();
    }

    private static IResult SignInResponse(SignInResult r, HttpContext http, WebOptions web)
    {
        if (r.Session is { } s) SetSessionCookie(http, web, s);
        return r.Status switch
        {
            "failed" => Results.Json(new { status = r.Status, ticket = r.Ticket, detail = "We could not sign you in with those details. Check them and try again." }, statusCode: 401),
            "locked" => Results.Json(new { status = r.Status, lockedUntil = r.LockedUntil }, statusCode: 423),
            "org_inactive" => Results.Json(new { status = r.Status, detail = "This organization is not active. Contact your administrator." }, statusCode: 403),
            "password_expired" when r.Reason is { } why => Results.Ok(new { status = r.Status, ticket = r.Ticket, needsCode = r.NeedsCode, reason = why }), // Run 15 R2 (F1603): must_change
            "password_expired" => Results.Ok(new { status = r.Status, ticket = r.Ticket, needsCode = r.NeedsCode }),
            // C-02: the methods are known only after the password step; a suspected clone is refused with its own code
            "mfa_required" => Results.Ok(new { status = r.Status, ticket = r.Ticket, methods = r.Methods ?? [] }),
            "clone_suspected" => Results.Json(new { status = "failed", code = "passkey_clone_suspected", detail = "This passkey was refused and switched off. Use your authenticator code or a recovery code, then add the passkey again." }, statusCode: 401),
            _ => Results.Ok(new { status = r.Status, ticket = r.Ticket }),
        };
    }

    /// <summary>The session cookie, for sign-in paths outside this file (single sign-on callback, R3).</summary>
    public static void AppendSessionCookie(HttpContext http, WebOptions web, SessionIssued s) => SetSessionCookie(http, web, s);

    private static void SetSessionCookie(HttpContext http, WebOptions web, SessionIssued s) =>
        http.Response.Cookies.Append(web.SessionCookieName, s.CookieValue, new CookieOptions
        {
            HttpOnly = true, Secure = web.SecureCookies, SameSite = SameSiteMode.Lax, Path = "/", Expires = s.AbsoluteExpiresAt, IsEssential = true,
        });

    /// <summary>
    /// The pending first-time setup cookie (UX1 contract B; UI Standard v2 rules 10.7, 10.9): the same stateless enrolment
    /// ticket the sign-in answer carries (data-protected, 10 minutes), scoped to the enrolment routes so the browser sends it
    /// nowhere else. HttpOnly, SameSite=Strict, Secure with the session cookie's setting. Never logged.
    /// </summary>
    public const string EnrolCookie = "ww_enrol";

    public const string EnrolCookiePath = "/api/v1/auth/mfa/enrol";

    private static void SetEnrolCookie(HttpContext http, WebOptions web, string ticket) =>
        http.Response.Cookies.Append(EnrolCookie, ticket, new CookieOptions
        {
            HttpOnly = true, Secure = web.SecureCookies, SameSite = SameSiteMode.Strict, Path = EnrolCookiePath, IsEssential = true, // UX1 F24 (CSE-UX1-01): a session cookie, never kept past the browser session
        });

    internal static void ClearEnrolCookie(HttpContext http, WebOptions web) =>
        http.Response.Cookies.Delete(EnrolCookie, new CookieOptions
        {
            HttpOnly = true, Secure = web.SecureCookies, SameSite = SameSiteMode.Strict, Path = EnrolCookiePath, IsEssential = true,
        });

    /// <summary>
    /// The enrolment ticket of a start or confirm: the body's only (UX1 F24). A signed-in person (enrolling another
    /// authenticator from My account) sends none: their own session is the authority.
    /// </summary>
    private static string? EnrolTicket(string? body) =>
        // F24: body only - never the ww_enrol cookie; with no body a signed-in person enrols on their own session, anyone
        // else gets 401 as in Run 1
        string.IsNullOrWhiteSpace(body) ? null : body;

    public sealed record EnrolStartBody(string? Ticket);

    public sealed record ReasonBody(string Reason);

    public sealed record PageQuery(int? Page, int? PageSize, string? Search, string? Status, string? Sort, string? Dir);
}

/// <summary>C-02: the sign-in or enrolment ticket for a passkey ceremony.</summary>
public sealed record PasskeyTicketBody(string? Ticket);

/// <summary>C-02: a registration answer (the browser's attestation, as WebAuthn JSON) with its challenge token.</summary>
public sealed record PasskeyRegisterBody(string? Ticket, string? ChallengeToken, System.Text.Json.JsonElement Attestation, string? Label) { public override string ToString() => "PasskeyRegisterBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>C-02: a sign-in answer (the browser's assertion, as WebAuthn JSON) with its challenge token.</summary>
public sealed record PasskeyVerifyBody(string? Ticket, string? ChallengeToken, System.Text.Json.JsonElement Assertion) { public override string ToString() => "PasskeyVerifyBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }
