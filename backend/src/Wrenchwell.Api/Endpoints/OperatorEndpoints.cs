using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Operator console API under /api/v1/operator (PLT-43, PLT-44, PLT-46 hook, PLT-47). Every route is either an operator
/// sign-in step (OperatorPublic) or requires an operator session (ww-operator scheme). These handlers use the platform
/// services only; none of them takes the tenant data context (structural test OperatorBoundaryTests).
/// When Operator:Enabled is false (installed mode without hosting, PLT-43 AC8) no operator route is mapped.
/// </summary>
public static class OperatorEndpoints
{
    public static void MapOperator(this RouteGroupBuilder api)
    {
        var options = ((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<IOptions<OperatorOptions>>().Value;
        if (!options.Enabled) return;
        var g = api.MapGroup("/operator");
        const string Admin = OperatorRoles.ConsoleAdministrator;

        // ---------------------------------------------------------------- sign-in (operator realm)
        var auth = g.MapGroup("/auth");
        auth.MapPost("/sign-in", async (OperatorSignInRequest req, HttpContext http, OperatorAuthService svc, IOptions<WebOptions> web, CancellationToken ct) =>
            SignInResponse(await svc.SignInAsync(req, http.Connection.RemoteIpAddress, RequestId(http), ct), http, web.Value)).OperatorPublic();
        auth.MapPost("/mfa/verify", async (OperatorMfaVerifyRequest req, HttpContext http, OperatorAuthService svc, IOptions<WebOptions> web, CancellationToken ct) =>
            SignInResponse(await svc.VerifyMfaAsync(req, http.Connection.RemoteIpAddress, RequestId(http), ct), http, web.Value)).OperatorPublic();
        auth.MapPost("/mfa/enrol/start", async (OperatorEnrolStartRequest req, OperatorAuthService svc, CancellationToken ct) =>
            Results.Ok(await svc.EnrolStartAsync(req, ct))).OperatorPublic();
        auth.MapPost("/mfa/enrol/confirm", async (OperatorEnrolConfirmRequest req, HttpContext http, OperatorAuthService svc, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            var result = await svc.EnrolConfirmAsync(req, http.Connection.RemoteIpAddress, RequestId(http), ct);
            OperatorAuth.SetCookie(http, web.Value, result.Session);
            return Results.Ok(new { recoveryCodes = result.RecoveryCodes, signedIn = true });
        }).OperatorPublic();
        // C-16 (D8): token in the POST body; the path form below stays for one release, marked deprecated
        auth.MapPost("/setup", async (OperatorSetupBody req, HttpContext http, OperatorAuthService svc, CancellationToken ct) =>
        {
            await svc.SetPasswordFromSetupAsync(req.Token ?? string.Empty, new OperatorPasswordSetupRequest(req.Password), http.Connection.RemoteIpAddress, RequestId(http), ct);
            return Results.Ok(new { passwordSet = true });
        }).OperatorPublic();
        auth.MapPost("/setup/{token}", async (string token, OperatorPasswordSetupRequest req, HttpContext http, OperatorAuthService svc, CancellationToken ct) =>
        {
            LinkTokenDeprecation.Mark(http);
            await svc.SetPasswordFromSetupAsync(token, req, http.Connection.RemoteIpAddress, RequestId(http), ct);
            return Results.Ok(new { passwordSet = true });
        }).OperatorPublic();
        auth.MapGet("/me", (HttpContext http, OperatorContext op) => Results.Ok(new
        {
            id = op.OperatorId, name = op.Name, email = http.User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value, role = op.Role,
            session = new { idleExpiresAt = http.User.FindFirst(OperatorAuth.IdleExpires)?.Value, absoluteExpiresAt = http.User.FindFirst(OperatorAuth.AbsoluteExpires)?.Value },
        })).Operator();
        auth.MapPost("/keep-alive", (HttpContext http) => Results.Ok(new { idleExpiresAt = http.User.FindFirst(OperatorAuth.IdleExpires)?.Value })).Operator();
        auth.MapPost("/sign-out", async (HttpContext http, OperatorContext op, OperatorAuthService svc, IOptions<WebOptions> web, CancellationToken ct) =>
        {
            await svc.SignOutAsync(op, ct);
            OperatorAuth.DeleteCookie(http, web.Value);
            return Results.NoContent();
        }).Operator();

        // ---------------------------------------------------------------- tenants (registry, counts, lifecycle)
        var t = g.MapGroup("/tenants");
        t.MapGet("/", async (string? search, string? status, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(search, status, ct))).Operator();
        t.MapPost("/", async (ProvisionTenantRequest req, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.ProvisionAsync(req, ct))).Operator();
        t.MapGet("/{id:guid}", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Operator();
        t.MapPost("/{id:guid}/provision/resume", async (Guid id, ProvisionTenantRequest req, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResumeProvisioningAsync(id, req.FirstAdminEmail, ct))).Operator();
        t.MapGet("/{id:guid}/usage", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.UsageAsync(id, ct))).Operator();
        t.MapPost("/{id:guid}/usage/refresh", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.RefreshUsageAsync(id, ct))).Operator();
        t.MapGet("/{id:guid}/limits", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.LimitsAsync(id, ct))).Operator();
        t.MapPut("/{id:guid}/limits", async (Guid id, SetTenantLimitRequest req, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.SetLimitAsync(id, req, ct))).Operator();
        t.MapGet("/{id:guid}/events", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.EventsAsync(id, ct))).Operator();
        t.MapGet("/{id:guid}/grants", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.GrantsAsync(id, ct))).Operator();
        t.MapGet("/{id:guid}/backups", async (Guid id, TenantRegistryService tenants, OpsRegisterService svc, CancellationToken ct) =>
        {
            _ = await tenants.GetAsync(id, ct);
            return Results.Ok(await svc.ListAsync(null, "organization", null, id, ct));
        }).Operator();
        t.MapPost("/{id:guid}/suspend", async (Guid id, TenantActionRequest req, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.SuspendAsync(id, req, ct))).Operator();
        t.MapPost("/{id:guid}/reactivate", async (Guid id, TenantActionRequest req, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.ReactivateAsync(id, req, ct))).Operator();
        t.MapPost("/{id:guid}/exports", async (Guid id, TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.RequestExportAsync(id, ct))).Operator();
        t.MapGet("/{id:guid}/exports/{manifestId:guid}", async (Guid id, Guid manifestId, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ExportStatusAsync(id, manifestId, ct))).Operator();
        t.MapPost("/{id:guid}/offboarding/start", async (Guid id, TenantActionRequest req, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.StartOffboardingAsync(id, req, ct))).Operator();
        t.MapPost("/{id:guid}/offboarding/export-delivery", async (Guid id, RecordExportDeliveryRequest req, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordExportDeliveryAsync(id, req, ct))).Operator();
        t.MapPost("/{id:guid}/offboarding/decision", async (Guid id, KeepOrPurgeRequest req, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChooseKeepOrPurgeAsync(id, req, ct))).Operator();
        t.MapPost("/{id:guid}/offboarding/complete", async (Guid id, TenantActionRequest req, TenantRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.MarkOffboardedAsync(id, req, ct))).Operator();
        g.MapGet("/time-zones", async (TenantRegistryService svc, CancellationToken ct) => Results.Ok(await svc.TimeZonesAsync(ct))).Operator();

        // ---------------------------------------------------------------- operator accounts (separate realm)
        var a = g.MapGroup("/accounts");
        a.MapGet("/", async (string? search, string? status, OperatorAccountService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(search, status, ct))).Operator();
        a.MapPost("/", async (SaveOperatorRequest req, OperatorAccountService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct))).Operator(Admin);
        a.MapGet("/{id:guid}", async (Guid id, OperatorAccountService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Operator();
        a.MapPut("/{id:guid}", async (Guid id, SaveOperatorRequest req, OperatorAccountService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Operator(Admin);
        a.MapPost("/{id:guid}/deactivate", async (Guid id, OperatorReasonRequest req, OperatorAccountService svc, CancellationToken ct) =>
        {
            await svc.DeactivateAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Operator(Admin);
        a.MapPost("/{id:guid}/reactivate", async (Guid id, OperatorReasonRequest req, OperatorAccountService svc, CancellationToken ct) =>
        {
            await svc.ReactivateAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Operator(Admin);
        a.MapPost("/{id:guid}/mfa-reset", async (Guid id, OperatorReasonRequest req, OperatorAccountService svc, CancellationToken ct) =>
        {
            await svc.ResetMfaAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Operator(Admin);

        // ---------------------------------------------------------------- provisioning templates
        var tp = g.MapGroup("/templates");
        tp.MapGet("/", async (string? search, bool? active, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(search, active, ct))).Operator();
        tp.MapPost("/", async (SaveTemplateRequest req, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct))).Operator();
        tp.MapGet("/{id:guid}", async (Guid id, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Operator();
        tp.MapPut("/{id:guid}", async (Guid id, SaveTemplateRequest req, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.SaveNewVersionAsync(id, req, ct))).Operator();
        tp.MapPost("/{id:guid}/deactivate", async (Guid id, TemplateService svc, CancellationToken ct) =>
        {
            await svc.SetActiveAsync(id, false, ct);
            return Results.NoContent();
        }).Operator();
        tp.MapPost("/{id:guid}/reactivate", async (Guid id, TemplateService svc, CancellationToken ct) =>
        {
            await svc.SetActiveAsync(id, true, ct);
            return Results.NoContent();
        }).Operator();

        // ---------------------------------------------------------------- operations register (read only)
        g.MapGet("/operations", async (string? kind, string? scope, string? outcome, OpsRegisterService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(kind, scope, outcome, null, ct))).Operator();

        // ---------------------------------------------------------------- sandboxes (Run 6 R4a, PLT-32, A8; operator realm only, RS7)
        // (any operator, as tenant provisioning: creating a tenant of either kind is the same operator authority)
        g.MapGet("/sandboxes", async (string? search, string? status, SandboxService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(search, status, ct))).Operator();
        g.MapPost("/sandboxes", async (CreateSandboxRequest req, SandboxService svc, CancellationToken ct) => Results.Accepted(null, await svc.CreateAsync(req, ct))).Operator();
        g.MapPost("/sandboxes/{id:guid}/reset", async (Guid id, ResetSandboxRequest req, SandboxService svc, CancellationToken ct) =>
            Results.Accepted(null, await svc.ResetAsync(id, req, ct))).Operator();
    }

    private static Guid RequestId(HttpContext http) => http.Items.TryGetValue("ww:request_id", out var r) && r is Guid g ? g : Ids.New();

    private static IResult SignInResponse(OperatorSignInResult r, HttpContext http, WebOptions web)
    {
        if (r.Session is { } s) OperatorAuth.SetCookie(http, web, s);
        return r.Status switch
        {
            "failed" => Results.Json(new { status = r.Status, ticket = r.Ticket, detail = "We could not sign you in with those details. Check them and try again." }, statusCode: 401),
            "locked" => Results.Json(new { status = r.Status, lockedUntil = r.LockedUntil }, statusCode: 423),
            _ => Results.Ok(new { status = r.Status, ticket = r.Ticket }),
        };
    }
}
