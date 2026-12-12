using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Mobile;
using Wrenchwell.Modules.Mobile.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 8 R2 (MR8-12..15, MOB-09-R8; OfflineSync spec v1 section 13): the sync read side, run report, reconcile,
/// quarantine (intake by device secret; decisions by devices.administer), conflicts and offline document marks.
/// The queue itself replays the EXISTING write routes one at a time (D9) - there is no batch-apply endpoint.
/// </summary>
public static class MobileSyncEndpoints
{
    public static void MapMobileSync(this RouteGroupBuilder api)
    {
        var sync = api.MapGroup("/mobile/sync");

        sync.MapGet("/manifest", async (Guid? siteId, int? horizonDays, MobileSyncService svc, CancellationToken ct) =>
            Results.Ok(await svc.ManifestAsync(siteId, horizonDays, ct))).SignedIn().MobileBearerOnly();

        // R5a (K8-67): work_order rows carry the nested detail and the asset, count and lookup collections serve their own flat
        // rows; the API composition assembles what only other modules' services can read as the caller (MobileFeedAssembler)
        // Run 8 W5a (MOB-06-AC3, K8-101 (4)): horizonDays widens the work_order scope up to 30 days, as the manifest does
        sync.MapGet("/changes", async (string? collection, string? cursor, int? horizonDays, HttpContext http, MobileSyncService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangesAsync(http.MobilePrincipal().DeviceId, collection, cursor, Assembler(http), ct, horizonDays))).SignedIn().MobileBearerOnly();

        sync.MapPost("/fetch", async (SyncFetchRequest req, HttpContext http, MobileSyncService svc, CancellationToken ct) =>
            Results.Ok(await svc.FetchAsync(http.MobilePrincipal().DeviceId, req, Assembler(http), ct))).SignedIn().MobileBearerOnly();

        sync.MapGet("/catalogue", async (Guid? storeroomId, string? cursor, MobileSyncService svc, CancellationToken ct) =>
        {
            if (storeroomId is not { } room) throw new Wrenchwell.SharedKernel.ValidationException("storeroomId", "Name the storeroom.");
            return Results.Ok(await svc.CatalogueAsync(room, cursor, ct));
        }).Requires(Areas.Inventory, Actions.View).MobileBearerOnly();

        sync.MapPost("/reconcile", async (ReconcileRequest req, MobileSyncService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ReconcileAsync(req, ct) })).SignedIn().MobileBearerOnly();

        sync.MapPost("/runs", async (ReportSyncRunRequest req, HttpContext http, MobileSyncService svc, CancellationToken ct) =>
        {
            await svc.ReportRunAsync(http.MobilePrincipal().DeviceId, req, ct);
            return Results.Ok(new { status = "recorded" });
        }).SignedIn().MobileBearerOnly();

        // D13/OS5: the intake authenticates by device id + device secret ONLY (no bearer, no cookie), writes held
        // envelopes and reads nothing; it is version-gate exempt (VC-3) so queued work is never stranded
        sync.MapPost("/quarantine", async (QuarantineIntakeRequest req, HttpContext http, MobileQuarantineService svc, CancellationToken ct) =>
        {
            var deviceHeader = http.Request.Headers["X-Device-Id"].ToString();
            if (!Guid.TryParse(deviceHeader, out var deviceId)) throw new Wrenchwell.SharedKernel.UnauthenticatedException();
            var held = await svc.IntakeAsync(deviceId, http.Request.Headers["X-Device-Secret"].ToString() is { Length: > 0 } s ? s : null, req, ct);
            return Results.Ok(new { status = "received", held });
        }).Public();
        // W6-E (K8-116 (4), MR8-18-AC3): the app reads the state of ITS OWN held envelopes after each pass (device-scoped, bearer
        // only; the K8-96 conflict-read pattern) - held, or the administrator's accept / reject with the reason
        sync.MapGet("/quarantine", async (HttpContext http, MobileQuarantineService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.DeviceListAsync(http.MobilePrincipal().DeviceId, ct) })).SignedIn().MobileBearerOnly();

        sync.MapPost("/conflicts", async (RaiseConflictRequest req, HttpContext http, MobileConflictService svc, CancellationToken ct) =>
            Results.Ok(new { id = await svc.RaiseAsync(http.MobilePrincipal().DeviceId, req, ct) })).SignedIn().MobileBearerOnly();
        // W4a (K8-96 (3)): the app reads the decisions on ITS OWN conflicts after each sync (device-scoped, bearer only)
        sync.MapGet("/conflicts", async (HttpContext http, MobileConflictService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.DeviceListAsync(http.MobilePrincipal().DeviceId, ct) })).SignedIn().MobileBearerOnly();

        // planner resolution (web session): work_orders.edit at the record's site (AC2/AC5)
        api.MapGet("/sync-conflicts", async (MobileConflictService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(ct) })).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/sync-conflicts/{id:guid}/resolve", async (Guid id, ResolveConflictRequest req, MobileConflictService svc, CancellationToken ct) =>
        {
            await svc.ResolveAsync(id, req, ct);
            return Results.Ok(new { status = "resolved" });
        }).Requires(Areas.WorkOrders, Actions.Edit);

        // MR8-14: offline marks (documents.edit marks; any signed-in caller lists - the app downloads from it)
        api.MapPost("/documents/{id:guid}/offline-mark", async (Guid id, OfflineDocumentMarkService svc, CancellationToken ct) =>
            Results.Ok(new { id = await svc.MarkAsync(id, ct), status = "marked" })).Requires(Areas.Documents, Actions.Edit);
        // K8-124 (PLT-23 AC2: no API route deletes anything): the retire is a POST, not a DELETE verb (was MapDelete .../offline-mark).
        api.MapPost("/documents/{id:guid}/offline-mark/retire", async (Guid id, OfflineDocumentMarkService svc, CancellationToken ct) =>
        {
            await svc.UnmarkAsync(id, ct);
            return Results.Ok(new { status = "unmarked" });
        }).Requires(Areas.Documents, Actions.Edit);
        api.MapGet("/documents/offline-marked", async (OfflineDocumentMarkService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(ct) })).SignedIn();
    }

    private static MobileFeedAssembler Assembler(HttpContext http) =>
        Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<MobileFeedAssembler>(http.RequestServices);

    /// <summary>The admin review of held envelopes (MR8-15; D14: the devices area, Administrator by baseline).</summary>
    public static void MapDeviceQuarantine(this RouteGroupBuilder api)
    {
        var devices = api.MapGroup("/devices/quarantine");
        devices.MapGet("", async (MobileQuarantineService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(ct) })).Requires(Areas.Devices, Actions.View);
        devices.MapPost("/{id:guid}/accept", async (Guid id, QuarantineDecisionRequest req, MobileQuarantineService svc, CancellationToken ct) =>
        {
            await svc.AcceptAsync(id, req.Reason, ct);
            return Results.Ok(new { status = "accepted" });
        }).Requires(Areas.Devices, Actions.Administer);
        devices.MapPost("/{id:guid}/reject", async (Guid id, QuarantineDecisionRequest req, MobileQuarantineService svc, CancellationToken ct) =>
        {
            await svc.RejectAsync(id, req.Reason, ct);
            return Results.Ok(new { status = "rejected" });
        }).Requires(Areas.Devices, Actions.Administer);
    }
}
