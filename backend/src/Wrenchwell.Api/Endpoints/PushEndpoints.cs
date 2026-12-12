using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 8 R4a push routes (MR8-20, PLT-27-R8; contract P1..P3; K8-49, K8-56):
/// the app registers and unregisters the push token of its OWN device (mobile bearer only, a cookie session answers 401);
/// Administrators read and change the organization's push provider settings (devices.administer), where a change that
/// enables push is a proposal a DIFFERENT administrator approves. No route returns a token or the credential.
/// </summary>
public static class PushEndpoints
{
    public static void MapPush(this RouteGroupBuilder api)
    {
        var registrations = api.MapGroup("/mobile/push/registrations");
        registrations.MapPost("", async (RegisterPushRequest req, HttpContext http, PushRegistrationService svc, CancellationToken ct) =>
            Results.Ok(await svc.RegisterAsync(http.MobilePrincipal().DeviceId, req, ct))).SignedIn().MobileBearerOnly();
        // K8-124 (PLT-23 AC2: no API route deletes anything): unregister is a POST, not a DELETE verb (was MapDelete /{id}).
        registrations.MapPost("/{id:guid}/unregister", async (Guid id, PushRegistrationService svc, CancellationToken ct) =>
        {
            await svc.UnregisterAsync(id, ct);
            return Results.NoContent();
        }).SignedIn().MobileBearerOnly();

        var settings = api.MapGroup("/devices/push-settings");
        settings.MapGet("", async (PushSettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct)))
            .Requires(Areas.Devices, Actions.Administer);
        settings.MapPut("", async (SavePushSettingsRequest req, PushSettingsService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(req, ct)))
            .Requires(Areas.Devices, Actions.Administer);
        settings.MapPost("/{id:guid}/approve", async (Guid id, PushSettingsService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Devices, Actions.Administer);
    }
}
