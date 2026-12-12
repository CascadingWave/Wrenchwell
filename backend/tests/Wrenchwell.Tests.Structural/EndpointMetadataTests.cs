using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Platform.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Obligation O10: every mapped API endpoint declares its access rule - RequirePermission, RequireSignedIn or an
/// explicit PublicEndpoint marker. Builds the real host in process (no ports, no database access); the database
/// name is pointed at the run's test database (WW_Db__Name + "_test") so the run database is never addressed.
/// </summary>
public sealed class EndpointMetadataTests
{
    public static bool HasAccessMarker(Endpoint e) =>
        e.Metadata.GetMetadata<RequirePermissionAttribute>() is not null
        || e.Metadata.GetMetadata<RequireSignedInAttribute>() is not null
        // Run 6 CO-R6-7 item 3 (A7): the any-of marker (work_orders.execute OR edit on the six part-line routes)
        || e.Metadata.GetMetadata<RequireAnyPermissionAttribute>() is not null
        || e.Metadata.GetMetadata<PublicEndpointAttribute>() is not null
        // R3 operator console (PLT-43): operator-realm routes and the operator sign-in steps
        || e.Metadata.GetMetadata<RequireOperatorAttribute>() is not null
        || e.Metadata.GetMetadata<OperatorPublicAttribute>() is not null;

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests; there is no default database name.");
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact]
    public async Task O10_GivenTheApiHost_WhenEnumeratingEndpoints_ThenEveryEndpointCarriesAnAccessMarker()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.True(endpoints.Count >= 30, $"expected the identity API surface, found {endpoints.Count} endpoints");
        Assert.Contains(endpoints, e => e.RoutePattern.RawText == "/api/v1/users/{id:guid}");
        var unmarked = endpoints.Where(e => !HasAccessMarker(e)).Select(e => e.DisplayName ?? e.RoutePattern.RawText).ToList();
        Assert.Empty(unmarked);

        // the public surface stays small and deliberate
        var publicRoutes = endpoints.Where(e => e.Metadata.GetMetadata<PublicEndpointAttribute>() is not null).Select(e => e.RoutePattern.RawText!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
        [
            "/api/v1/auth/badge/check", // R5b PLT-53: badge sign-in (the operator is not signed in yet)
            "/api/v1/auth/badge/sign-in",
            "/api/v1/auth/invitations/accept", // Run 2 C-16: the token in the POST body, never in the URL
            "/api/v1/auth/invitations/peek",
            "/api/v1/auth/invitations/{token}", // Run 2 C-16: kept, answers carry Deprecation: true
            "/api/v1/auth/invitations/{token}",
            "/api/v1/auth/mfa/enrol/cancel", // UX1 Round B: Cancel at first-time setup step 2 (no session yet) clears the enrolment cookie
            "/api/v1/auth/mfa/enrol/confirm",
            "/api/v1/auth/mfa/enrol/passkey/confirm", // Run 2 C-02: forced enrolment by passkey (enrolment ticket in the body)
            "/api/v1/auth/mfa/enrol/passkey/options",
            "/api/v1/auth/mfa/enrol/pending", // UX1 Round B: a refresh at step 2 finds the pending enrolment (cookie only)
            "/api/v1/auth/mfa/enrol/start",
            "/api/v1/auth/mfa/passkey/options", // Run 2 C-02: second step by passkey (password-step ticket in the body)
            "/api/v1/auth/mfa/passkey/verify",
            "/api/v1/auth/mfa/verify",
            "/api/v1/auth/organization",
            "/api/v1/auth/password-expired", // R6d PLT-12 AC4: a password stopped by aging is replaced before any session exists
            "/api/v1/auth/password-reset/", // R6c PLT-21: password reset by email (the user cannot sign in)
            "/api/v1/auth/password-reset/complete", // Run 2 C-16: the token in the POST body
            "/api/v1/auth/password-reset/peek",
            "/api/v1/auth/password-reset/{token}",
            "/api/v1/auth/password-reset/{token}",
            "/api/v1/auth/sign-in",
            "/api/v1/auth/sso/callback", // R3 PLT-14: OpenID Connect round trip (the user is not signed in yet)
            "/api/v1/auth/sso/saml/acs", // Run 2 C-01: the SAML Assertion Consumer Service (the IdP's cross-site form POST)
            "/api/v1/auth/sso/saml/metadata", // Run 2 C-01: the SP metadata the IdP administrator imports
            "/api/v1/auth/sso/start",
            "/api/v1/auth/sso/status",
            "/api/v1/auth/xsrf", // Run 2 C-16: sets the XSRF cookie for a page opened from an emailed link
            // Run 8 R1a (MR8-05, MOB-28; deliberate amendment of the public surface, register K8-04 family): the mobile
            // token sign-in family (throttled like /auth/sign-in via RequestLimits) and the pre-auth version answer
            // (status only, rate limited). The refresh route is public because the refresh token IS the credential.
            "/api/v1/mobile/auth/badge", // R4 K8-57(5): disclosed edit - badge + PIN on the device (PLT-53-R8), throttled with the mobile sign-in family
            "/api/v1/mobile/auth/mfa/verify",
            "/api/v1/mobile/auth/refresh",
            "/api/v1/mobile/auth/sign-in",
            "/api/v1/mobile/devices/{id:guid}/status", // R4 K8-57(5): disclosed edit - GET wipe/status poll (MOB-20, DS2): device id + SECRET inside the handler
            "/api/v1/mobile/devices/{id:guid}/status", // R4 K8-57(5): disclosed edit - POST the app's wipe acknowledgement, same device-secret credential
            "/api/v1/mobile/sync/quarantine", // Run 8 R2 MR8-15 (D13, OS5): authenticated by device id + SECRET inside the handler; reads nothing; rate and size capped
            "/api/v1/mobile/version-policy",
            "/api/v1/public/intake/{token}/assets/{code}", // Run 3 R2a (contract F23 + SF-19, disclosed QA edit): an in-scope asset by short code or tag
            "/api/v1/public/intake/{token}/attachments", // R2a: anonymous photo upload (404 when no scanner is wired)
            "/api/v1/public/intake/{token}/form", // R2a: form, notice, scope labels and form token
            "/api/v1/public/intake/{token}/requests", // R2a: anonymous submit (T1)
            "/api/v1/public/requests/confirm", // R2a: confirmation link target (T4)
            "/api/v1/public/requests/status", // R2a: status lookup by code and emailed token (F29)
            "/api/v1/public/requests/status/reply", // Run 3 R3a (contract F45, disclosed QA edit): the contact's reply (T9) by code and token
            "/api/v1/public/requests/status/resend", // R3a (F40): the status link sent again; generic 202 for every code
            "/api/v1/public/requests/status/withdraw", // R3a (F45): the contact withdraws (T19) by code and token
            "/healthz",
        ], publicRoutes);
    }

    [Fact] // control: an endpoint without any marker is detected; each marker alone satisfies the check
    public void O10_GivenEndpointWithoutMarker_WhenChecking_ThenDetected()
    {
        static Endpoint Make(params object[] metadata) => new(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "probe");
        Assert.False(HasAccessMarker(Make()));
        Assert.True(HasAccessMarker(Make(new RequirePermissionAttribute("users", "view"))));
        Assert.True(HasAccessMarker(Make(new RequireSignedInAttribute())));
        Assert.True(HasAccessMarker(Make(new PublicEndpointAttribute())));
    }
}
