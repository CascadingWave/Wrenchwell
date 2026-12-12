using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R3: organization settings and branding (PLT-45, PLT-38), configuration lists, custom fields, numbering and the
/// change log (PLT-36), pack switches and pack content (PLT-12), sites and business calendars (PLT-11, PLT-39), single
/// sign-on providers and the OpenID Connect round trip (PLT-14).
/// </summary>
public static class ConfigEndpoints
{
    private const string SsoBindingCookie = "ww_sso";

    public static void MapConfig(this RouteGroupBuilder api)
    {
        // ---------- organization settings ----------
        var settings = api.MapGroup("/settings");
        settings.MapGet("/", async (SettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.Organization, Actions.View);
        settings.MapPut("/organization", async (UpdateOrganizationSettings req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateOrganizationAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        settings.MapPut("/branding", async (UpdateBranding req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateBrandingAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        settings.MapPost("/branding/logo", async (UploadLogo req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UploadLogoAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        settings.MapPut("/policy", async (UpdatePolicy req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdatePolicyAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        settings.MapPut("/diagnostics", async (UpdateDiagnostics req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateDiagnosticsAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        settings.MapPut("/approvals", async (UpdateApprovals req, SettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateApprovalsAsync(req, ct))).Requires(Areas.Organization, Actions.Administer);

        // branding for every signed-in user (top bar) and printed output (PLT-38)
        var branding = api.MapGroup("/branding");
        branding.MapGet("/", async (SettingsService svc, CancellationToken ct) => Results.Ok(await svc.BrandingAsync(ct))).SignedIn();
        branding.MapGet("/print-header", async (SettingsService svc, CancellationToken ct) => Results.Ok(await svc.PrintHeaderAsync(ct))).SignedIn();
        branding.MapGet("/logo", async (HttpContext http, SettingsService svc, CancellationToken ct) =>
        {
            var logo = await svc.LogoAsync(ct);
            if (logo is not { } l) return Results.NotFound();
            // an uploaded SVG never runs script: sandboxed, no sniffing
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(l.Content, l.File.ContentType);
        }).SignedIn();

        // ---------- configuration change log ----------
        api.MapGet("/config-changes", async (string? search, string? itemType, DateOnly? from, DateOnly? to, int? page, int? pageSize, string? sort, string? dir,
            ConfigChangeQueryService svc, CancellationToken ct) =>
            Results.Ok(await svc.SearchAsync(new ConfigChangeQuery(search, itemType, from, to, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir)), ct))).Requires(Areas.Configuration, Actions.View);

        // ---------- configuration lists, custom fields, numbering ----------
        var config = api.MapGroup("/config");
        config.MapGet("/lists", async (ConfigListService svc, CancellationToken ct) => Results.Ok(await svc.ListsAsync(ct))).Requires(Areas.Configuration, Actions.View);
        config.MapPost("/lists/{id:guid}/values", async (Guid id, AddListValue req, ConfigListService svc, CancellationToken ct) =>
            Results.Ok(await svc.AddValueAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPut("/values/{id:guid}", async (Guid id, UpdateListValue req, ConfigListService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateValueAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPost("/values/{id:guid}/deactivate", async (Guid id, NoteBody body, ConfigListService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, false, body.Note, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPost("/values/{id:guid}/reactivate", async (Guid id, NoteBody body, ConfigListService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, true, body.Note, ct))).Requires(Areas.Configuration, Actions.Edit);

        config.MapGet("/custom-fields", async (CustomFieldService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Configuration, Actions.View);
        config.MapPost("/custom-fields", async (SaveCustomField req, CustomFieldService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreateAsync(req, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPut("/custom-fields/{id:guid}", async (Guid id, SaveCustomField req, CustomFieldService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPost("/custom-fields/{id:guid}/deactivate", async (Guid id, NoteBody body, CustomFieldService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, false, body.Note, ct))).Requires(Areas.Configuration, Actions.Edit);
        config.MapPost("/custom-fields/{id:guid}/reactivate", async (Guid id, NoteBody body, CustomFieldService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, true, body.Note, ct))).Requires(Areas.Configuration, Actions.Edit);

        config.MapGet("/numbering", async (NumberingService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Configuration, Actions.View);
        config.MapPut("/numbering/{id:guid}", async (Guid id, UpdateNumbering req, NumberingService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);

        // ---------- packs ----------
        var packs = api.MapGroup("/packs");
        packs.MapGet("/switches", async (PackSwitchService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Configuration, Actions.View);
        packs.MapPost("/{id:guid}/switch", async (Guid id, SetPackSwitch req, PackSwitchService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);
        packs.MapGet("/content", async (PackSwitchService svc, CancellationToken ct) => Results.Ok(await svc.ContentAsync(ct))).Requires(Areas.Configuration, Actions.View);
        // Run 12 R1b (SAF-12, SAF-13; spec R1 section 5): the applicability notices in force at a site, their confirmation, the packs in force at a site
        packs.MapGet("/notices", async (Guid? siteId, PackNoticeService svc, CancellationToken ct) => Results.Ok(await svc.NoticesAsync(siteId, ct))).SignedIn();
        packs.MapPost("/{id:guid}/notices/confirm", async (Guid id, ConfirmPackNotice req, PackNoticeService svc, CancellationToken ct) =>
            Results.Ok(await svc.ConfirmAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit);
        packs.MapGet("/active", async (Guid? siteId, PackNoticeService svc, CancellationToken ct) => Results.Ok(await svc.ActiveAsync(siteId, ct))).SignedIn();
        // Run 14 R1 (REF-02, RR4, RS-9): adopt a newer content version of a pack that is on (preview with hash, then one person adopts)
        packs.MapGet("/{id:guid}/content/adopt-preview", async (Guid id, Guid? siteId, Guid toVersionId, PackContentAdoptService svc, CancellationToken ct) =>
            Results.Ok(await svc.PreviewAsync(id, siteId, toVersionId, ct))).Requires(Areas.Configuration, Actions.Edit);
        packs.MapPost("/{id:guid}/content/adopt", async (Guid id, AdoptPackContent req, PackContentAdoptService svc, CancellationToken ct) =>
            Results.Ok(await svc.AdoptAsync(id, req, ct))).Requires(Areas.Configuration, Actions.Edit).RequiresOperationId();

        // ---------- sites and business calendars (GET /sites and POST /sites live in IdentityEndpoints since R1) ----------
        var sites = api.MapGroup("/sites");
        sites.MapGet("/{id:guid}", async (Guid id, ISiteService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Sites, Actions.View);
        sites.MapPut("/{id:guid}", async (Guid id, SiteUpdate req, ISiteService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Sites, Actions.Edit);
        sites.MapPost("/{id:guid}/close", async (Guid id, SiteStatusChange req, ISiteService svc, CancellationToken ct) => Results.Ok(await svc.CloseAsync(id, req, ct))).Requires(Areas.Sites, Actions.Close);
        sites.MapPost("/{id:guid}/reopen", async (Guid id, SiteStatusChange req, ISiteService svc, CancellationToken ct) => Results.Ok(await svc.ReopenAsync(id, req, ct))).Requires(Areas.Sites, Actions.Close);
        sites.MapGet("/{id:guid}/calendar", async (Guid id, ISiteCalendar svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Sites, Actions.View);
        sites.MapPut("/{id:guid}/calendar/pattern", async (Guid id, SetWorkingPattern req, ISiteCalendar svc, CancellationToken ct) =>
            Results.Ok(await svc.SetPatternAsync(id, req, ct))).Requires(Areas.Sites, Actions.Edit);
        sites.MapPost("/{id:guid}/calendar/exceptions", async (Guid id, SaveCalendarException req, ISiteCalendar svc, CancellationToken ct) =>
            Results.Ok(await svc.AddExceptionAsync(id, req, ct))).Requires(Areas.Sites, Actions.Edit);
        sites.MapPut("/{id:guid}/calendar/exceptions/{exceptionId:guid}", async (Guid id, Guid exceptionId, SaveCalendarException req, ISiteCalendar svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeExceptionAsync(id, exceptionId, req, ct))).Requires(Areas.Sites, Actions.Edit);
        sites.MapPost("/{id:guid}/calendar/exceptions/{exceptionId:guid}/withdraw", async (Guid id, Guid exceptionId, NoteBody body, ISiteCalendar svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawExceptionAsync(id, exceptionId, body.Note, ct))).Requires(Areas.Sites, Actions.Edit);

        // ---------- single sign-on providers (administration) ----------
        var idp = api.MapGroup("/identity-providers");
        idp.MapGet("/", async (IdentityProviderService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Organization, Actions.View);
        idp.MapPost("/", async (SaveIdentityProvider req, HttpContext http, IdentityProviderService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreateAsync(req, RequestBase(http), ct))).Requires(Areas.Organization, Actions.Administer);
        idp.MapPut("/{id:guid}", async (Guid id, SaveIdentityProvider req, HttpContext http, IdentityProviderService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, RequestBase(http), ct))).Requires(Areas.Organization, Actions.Administer);
        // C-01 (2.2): preview pasted IdP metadata (nothing saved, nothing fetched) and the SP values for the IdP administrator
        idp.MapPost("/saml/parse-metadata", (ParseSamlMetadata req, IdentityProviderService svc) => Results.Ok(svc.ParseMetadata(req))).Requires(Areas.Organization, Actions.Administer);
        idp.MapGet("/{id:guid}/saml-sp-info", async (Guid id, HttpContext http, IdentityProviderService svc, IConfiguration cfg, CancellationToken ct) =>
            Results.Ok(await svc.SpInfoAsync(id, PublicBase(http, cfg), ct))).Requires(Areas.Organization, Actions.View);
        idp.MapPost("/{id:guid}/enable", async (Guid id, ProviderSwitch req, IdentityProviderService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetEnabledAsync(id, true, req, ct))).Requires(Areas.Organization, Actions.Administer);
        idp.MapPost("/{id:guid}/disable", async (Guid id, ProviderSwitch req, IdentityProviderService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetEnabledAsync(id, false, req, ct))).Requires(Areas.Organization, Actions.Administer);

        // ---------- OpenID Connect round trip (public: the user is not signed in yet) ----------
        var sso = api.MapGroup("/auth/sso");
        sso.MapGet("/status", async (string? org, ExternalSignInService svc, CancellationToken ct) => Results.Ok(await svc.StatusAsync(org, ct))).Public();
        sso.MapPost("/start", async (SsoStartRequest req, HttpContext http, ExternalSignInService svc, SamlSignInService saml, IConfiguration cfg, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            // binds the round trip to this browser (login CSRF): the callback must present the same value
            // C-01: an organization whose enabled provider is SAML gets the AuthnRequest redirect (state in the RelayState)
            var binding = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            if (await saml.TryStartAsync(req, PublicBase(http, cfg), binding, ct) is { } samlRedirect)
            {
                // CSE-R2-01: the IdP's cross-site form POST carries this cookie only with SameSite=None; browsers require Secure
                // for that, which installations have (TLS, Web:SecureCookies); a plain-http development host has no real IdP
                http.Response.Cookies.Append(SamlProtocol.BindingCookie, binding, SamlBindingCookie(web.Value));
                return Results.Ok(samlRedirect);
            }


            var redirect = await svc.StartAsync(req, CallbackUrl(http, cfg), binding, ct);
            http.Response.Cookies.Append(SsoBindingCookie, binding, new CookieOptions
            {
                HttpOnly = true, Secure = web.Value.SecureCookies, SameSite = SameSiteMode.Lax, Path = "/api/v1/auth/sso", MaxAge = TimeSpan.FromMinutes(10), IsEssential = true,
            });
            return Results.Ok(redirect);
        }).Public();
        sso.MapGet("/callback", async (HttpContext http, ExternalSignInService svc, IConfiguration cfg, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            var q = http.Request.Query;
            var outcome = await svc.CompleteAsync(q["state"].ToString(), new ExternalCallback(q["code"].ToString(), Blank(q["error"].ToString()), Blank(q["error_description"].ToString())),
                CallbackUrl(http, cfg), http.Request.Cookies[SsoBindingCookie], http.Connection.RemoteIpAddress, ct);
            http.Response.Cookies.Delete(SsoBindingCookie, new CookieOptions { Path = "/api/v1/auth/sso", Secure = web.Value.SecureCookies });
            if (outcome is { Status: "signed_in", Session: { } s })
            {
                IdentityEndpoints.AppendSessionCookie(http, web.Value, s);
                return Results.Redirect(outcome.ReturnUrl ?? "/");
            }

            var org = outcome.OrganizationCode is { } code ? $"org={Uri.EscapeDataString(code)}&" : string.Empty;
            return Results.Redirect($"/sign-in?{org}sso={outcome.Status}");
        }).Public();

        // ---------- SAML 2.0 (C-01, Identity addendum 2.3): SP metadata and the Assertion Consumer Service ----------
        sso.MapGet("/saml/metadata", async (string? org, HttpContext http, SamlSignInService saml, IConfiguration cfg, CancellationToken ct) =>
            await saml.SpMetadataAsync(org, PublicBase(http, cfg), ct) is { } xml ? Results.Content(xml, "application/samlmetadata+xml") : Results.NotFound()).Public();
        // the HTTP-POST binding: the IdP's cross-site auto-submitted form. CsrfMiddleware exempts this route for a form POST only
        // (D2); 303 in every case so the browser follows with a GET. Every refusal is the same neutral sso=refused.
        sso.MapPost("/saml/acs", async (HttpContext http, SamlSignInService saml, IConfiguration cfg, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            string? response = null, relay = null;
            if (http.Request.HasFormContentType)
            {
                var form = await http.Request.ReadFormAsync(ct);
                response = form["SAMLResponse"].ToString();
                relay = form["RelayState"].ToString();
            }

            var outcome = await saml.CompleteAsync(response, relay, SamlProtocol.AcsUrl(PublicBase(http, cfg)), http.Request.Cookies[SamlProtocol.BindingCookie],
                http.Connection.RemoteIpAddress, ct);
            http.Response.Cookies.Delete(SamlProtocol.BindingCookie, SamlBindingCookie(web.Value)); // single use, every outcome
            IdentityEndpoints.ClearEnrolCookie(http, web.Value); // a pending first-time setup from an earlier password sign-in never survives
            if (outcome is { Status: "signed_in", Session: { } s })
            {
                IdentityEndpoints.AppendSessionCookie(http, web.Value, s);
                return SeeOther(http, outcome.ReturnUrl ?? "/");
            }

            var org = outcome.OrganizationCode is { } code ? $"org={Uri.EscapeDataString(code)}&" : string.Empty;
            return SeeOther(http, $"/sign-in?{org}sso=refused");
        }).Public();
    }

    private static CookieOptions SamlBindingCookie(WebOptions web) => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.None, Path = SamlProtocol.AcsPath, // CR-08: browsers drop SameSite=None without Secure; SAML needs HTTPS
        MaxAge = SamlProtocol.RelayLifetime, IsEssential = true,
    };

    private static IResult SeeOther(HttpContext http, string location)
    {
        http.Response.Headers.Location = location;
        return Results.StatusCode(StatusCodes.Status303SeeOther);
    }

    /// <summary>The request's own scheme and host (the default SP entityID when no public base URL is configured).</summary>
    private static string RequestBase(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}";

    /// <summary>C-01: Notifications:PublicBaseUrl when configured (the address the IdP knows), else the request's own.</summary>
    private static string PublicBase(HttpContext http, IConfiguration cfg) =>
        cfg["Notifications:PublicBaseUrl"] is { Length: > 0 } b ? b.TrimEnd('/') : RequestBase(http);

    /// <summary>
    /// The provider sends the browser back here. Run 17 R4 (S17-4): from the public base URL when configured (behind a TLS proxy the request
    /// itself arrives over http), as the SAML ACS; else the request's own scheme and host.
    /// </summary>
    private static string CallbackUrl(HttpContext http, IConfiguration cfg) => $"{PublicBase(http, cfg)}/api/v1/auth/sso/callback";

    private static string? Blank(string s) => string.IsNullOrEmpty(s) ? null : s;
}
