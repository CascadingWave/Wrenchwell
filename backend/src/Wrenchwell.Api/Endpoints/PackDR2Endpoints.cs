using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R2 (Pack D ceremony, identity and authority; spec Pack D R2 section 5, forks F1602 and F1605): the credential requests (REC-20;
/// users.administer; another organization's id is the unknown-id 404 by RLS) and the regulated records settings writes on the fleet settings
/// pattern (REC-30 device check and signing ranges; draft by one person holding pack_records.administer, approval by another; the keys are the
/// pack content's pack_settings).
/// </summary>
public static class PackDR2Endpoints
{
    public static void MapPackDR2(this RouteGroupBuilder api)
    {
        var cr = api.MapGroup("/credential-requests");
        cr.MapGet("/", async (string? status, bool? flagged, CredentialRequestService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(status, flagged, ct) }))
            .Requires(Areas.Users, Actions.Administer);
        cr.MapGet("/{id:guid}", async (Guid id, CredentialRequestService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Users, Actions.Administer);
        cr.MapPost("/", async (CreateCredentialRequest body, HttpContext http, CredentialRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreateAsync(body, http.Connection.RemoteIpAddress, ct))).Requires(Areas.Users, Actions.Administer).RequiresOperationId();
        cr.MapPost("/{id:guid}/approve", async (Guid id, HttpContext http, CredentialRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(id, http.Connection.RemoteIpAddress, ct))).Requires(Areas.Users, Actions.Administer).RequiresOperationId(); // Run 15 G4 (CSE-7)
        cr.MapPost("/{id:guid}/reject", async (Guid id, DecideCredentialRequest body, CredentialRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(id, body, ct))).Requires(Areas.Users, Actions.Administer).RequiresOperationId(); // Run 15 G4 (CSE-7)
        cr.MapPost("/{id:guid}/withdraw", async (Guid id, DecideCredentialRequest? body, CredentialRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.Users, Actions.Administer).RequiresOperationId(); // Run 15 G4 (CSE-7)

        var rr = api.MapGroup("/regulated-records/settings");
        rr.MapPut("/{key}", async (string key, DraftPackSetting body, PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.DraftAsync(RegulatedRecordsPack.Code, key, body, ct))).Requires(Areas.PackRecords, Actions.Administer);
        rr.MapPost("/{id:guid}/approve", async (Guid id, PackSiteSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.Administer);
        rr.MapPost("/{id:guid}/withdraw", async (Guid id, WithdrawPackSetting? body, PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.PackRecords, Actions.Administer);
    }
}
