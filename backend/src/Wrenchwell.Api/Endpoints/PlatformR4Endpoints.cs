using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R4a tenant routes of builder C4 (r4_contract.md section 0): webhook subscriptions and the signed pull feed (PLT-30, C-09, A9)
/// and the onboarding sequence (PLT-54, A10). Webhook management is human-only (service_accounts.* is never a machine scope, and the
/// service refuses a key person_only); creating a subscription needs reports.administer at the route AND service_accounts.administer in
/// the service. The feed is machine-only (machine_only for a person). Secrets travel only in the create and rotate answers
/// (ReturnsSecret, Cache-Control: no-store). No route makes an outbound call. The sandbox routes are operator realm (OperatorEndpoints).
/// </summary>
public static class PlatformR4Endpoints
{
    public static void MapPlatformR4(this RouteGroupBuilder api)
    {
        var w = api.MapGroup("/webhooks");
        w.MapGet("/event-types", (WebhookService svc) => Results.Ok(svc.EventTypes())).Requires(Areas.ServiceAccounts, Actions.View);
        w.MapGet("/", async (string? state, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(state, ct))).Requires(Areas.ServiceAccounts, Actions.View);
        w.MapGet("/{id:guid}", async (Guid id, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.ServiceAccounts, Actions.View);
        w.MapPost("/", async (WebhookSubscribeBody body, HttpContext http, WebhookService svc, CancellationToken ct) =>
        {
            var shown = await svc.CreateAsync(body, ct);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Created($"/api/v1/webhooks/{shown.Id}", shown);
        }).Requires(Areas.Reports, Actions.Administer).RequiresOperationId().ReturnsSecret();
        w.MapPut("/{id:guid}", async (Guid id, WebhookEditBody body, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.ServiceAccounts, Actions.Administer).RequiresOperationId();
        w.MapPost("/{id:guid}/pause", async (Guid id, WebhookReasonBody body, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.PauseAsync(id, body, ct)))
            .Requires(Areas.ServiceAccounts, Actions.Administer).RequiresOperationId();
        w.MapPost("/{id:guid}/resume", async (Guid id, WebhookReasonBody body, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.ResumeAsync(id, body, ct)))
            .Requires(Areas.ServiceAccounts, Actions.Administer).RequiresOperationId();
        w.MapPost("/{id:guid}/rotate-secret", async (Guid id, WebhookRotateBody body, HttpContext http, WebhookService svc, CancellationToken ct) =>
        {
            var shown = await svc.RotateAsync(id, body, ct);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(shown);
        }).Requires(Areas.ServiceAccounts, Actions.Administer).RequiresOperationId().ReturnsSecret();
        w.MapPost("/{id:guid}/revoke", async (Guid id, WebhookReasonBody body, WebhookService svc, CancellationToken ct) => Results.Ok(await svc.RevokeAsync(id, body, ct)))
            .Requires(Areas.ServiceAccounts, Actions.Administer).RequiresOperationId();
        w.MapGet("/{id:guid}/deliveries", async (Guid id, DateTimeOffset? from, DateTimeOffset? to, string? outcome, WebhookService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeliveriesAsync(id, from, to, outcome, ct))).Requires(Areas.ServiceAccounts, Actions.View);

        // the pull feed (machine only): reports.view at the route, the source permission per event in the feed
        var e = api.MapGroup("/events");
        e.MapGet("/", async (long? after, int? limit, Guid? subscriptionId, WebhookFeed feed, CancellationToken ct) =>
            Results.Ok(await feed.PullAsync(after, limit, subscriptionId, ct))).Requires(Areas.Reports, Actions.View);
        e.MapPost("/ack", async (WebhookAckBody body, WebhookFeed feed, CancellationToken ct) => Results.Ok(await feed.AckAsync(body, ct)))
            .Requires(Areas.Reports, Actions.View);

        // onboarding (PLT-54): imports.view reads, imports.create starts, skips and completes; each import itself goes through /imports
        var o = api.MapGroup("/onboarding");
        o.MapGet("/", async (OnboardingService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.Imports, Actions.View);
        // Run 7 R3 ONB-R7-4 (RB-14): the first-steps facts for Home; imports.administer on ALL sites is checked in the service (403 otherwise)
        o.MapGet("/first-steps", async (FirstStepsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.Imports, Actions.Administer);
        o.MapPost("/", async (OnboardingStartBody body, OnboardingService svc, CancellationToken ct) => Results.Created("/api/v1/onboarding", await svc.StartAsync(body, ct)))
            .Requires(Areas.Imports, Actions.Create).RequiresOperationId();
        o.MapPost("/steps/{id}/skip", async (string id, OnboardingSkipBody body, OnboardingService svc, CancellationToken ct) => Results.Ok(await svc.SkipAsync(id, body, ct)))
            .Requires(Areas.Imports, Actions.Create).RequiresOperationId();
        o.MapPost("/complete", async (OnboardingService svc, CancellationToken ct) => Results.Ok(await svc.CompleteAsync(ct)))
            .Requires(Areas.Imports, Actions.Create).RequiresOperationId();
    }
}
