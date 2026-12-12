using System.Globalization;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Operations;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R7 (PEN-48 to PEN-53, AM-09, AM-23; D23 to D30; forks K719 and up; contract R7Support T3 to T8): the packet required items (read
/// only), the protected export download, release records and install checks (About), server clock health, the pack switch-off preview, and
/// the hold status contract (server half; the device cache waits for Run 8). Every route names a permission (the release list is signed-in);
/// another organization's or another site's id answers the unknown-id 404; external accounts read none of the R7 data (K718).
/// </summary>
public static class R7Endpoints
{
    /// <summary>A query value by its camelCase or snake_case name (devices send either).</summary>
    private static string? Query(HttpContext http, string camel, string snake) =>
        http.Request.Query.TryGetValue(camel, out var a) && !string.IsNullOrWhiteSpace(a) ? a.ToString()
        : http.Request.Query.TryGetValue(snake, out var b) && !string.IsNullOrWhiteSpace(b) ? b.ToString() : null;

    private static Guid? QueryGuid(HttpContext http, Guid? bound, string camel, string snake) =>
        bound ?? (Guid.TryParse(Query(http, camel, snake), out var g) ? g : null);

    public static void MapR7(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- PEN-48 packet required items (T3)
        api.MapGet("/packet-required-items", async (string? recordType, HttpContext http, PacketRequiredItemService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(recordType ?? Query(http, "recordType", "record_type"), ct) })).Requires(Areas.Reports, Actions.View);

        // ---------------------------------------------------------------- PEN-49 protected download (T4)
        api.MapPost("/exports/{id:guid}/protected-file", async (Guid id, ProtectExportRequest req, HttpContext http, ExportService exports,
            RecordPacketService packets, ExportProtectionService protection, CancellationToken ct) =>
        {
            ExportProtectionService.Validate(req);
            await protection.EnsureNotReportExportAsync(id, ct);
            ProtectedExport result;
            if (await packets.ContentAsync(id, ct) is { } packet)
                result = await protection.ProtectAsync(Wrenchwell.Data.Entities.R7Values.RefJob, id, packet.Name, packet.Content, req, ct);
            else
            {
                var (name, content) = await exports.StoredZipAsync(id, ct);
                result = await protection.ProtectAsync(Wrenchwell.Data.Entities.R7Values.RefManifest, id, name, content, req, ct);
            }

            http.Response.Headers["X-Manifest-Signature"] = result.Signature;
            return Results.File(result.Bytes, "application/octet-stream", await SandboxWatermark.FileNameAsync(http, result.FileName));
        }).Requires(Areas.Records, Actions.Export).RefusesOperationId(); // Run 9 Gate 4 V12: the body holds the key or passphrase

        // ---------------------------------------------------------------- PEN-50 release records and install checks (T5)
        api.MapGet("/about/releases", async (ReleaseRecordService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).SignedIn();
        api.MapGet("/about/install-checks", async (int? limit, InstallCheckService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(limit, ct)))
            .Requires(Areas.Configuration, Actions.View);
        api.MapGet("/about/install-checks/{id:guid}", async (Guid id, InstallCheckService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Configuration, Actions.View);
        api.MapPost("/about/install-check", async (InstallCheckService svc, CancellationToken ct) => Results.Ok(await svc.ManualAsync(ct)))
            .Requires(Areas.Configuration, Actions.Administer);

        // ---------------------------------------------------------------- PEN-51 clock health (T6)
        var clock = api.MapGroup("/platform/clock-health");
        clock.MapGet("", async (ClockHealthService svc, CancellationToken ct) => Results.Ok(await svc.ViewAsync(ct))).Requires(Areas.Configuration, Actions.View);
        clock.MapGet("/checks/{id:guid}", async (Guid id, ClockHealthService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Configuration, Actions.View);
        clock.MapPost("/check", async (ClockHealthService svc, CancellationToken ct) => Results.Ok(await svc.ManualAsync(ct))).Requires(Areas.Configuration, Actions.Administer);
        clock.MapPut("/settings", async (SaveClockSettings req, ClockHealthService svc, CancellationToken ct) => Results.Ok(await svc.SaveSettingsAsync(req, ct)))
            .Requires(Areas.Configuration, Actions.Administer);

        // ---------------------------------------------------------------- PEN-52 switch-off preview (T7)
        api.MapGet("/packs/{id:guid}/switch-blockers", async (Guid id, Guid? siteId, HttpContext http, PackSwitchService svc, CancellationToken ct) =>
            Results.Ok(await svc.BlockersAsync(id, QueryGuid(http, siteId, "siteId", "site_id"), ct))).Requires(Areas.Configuration, Actions.View);

        // ---------------------------------------------------------------- PEN-53 hold status (T8)
        api.MapGet("/hold-status", async (Guid? siteId, DateTimeOffset? changedSince, HttpContext http, HoldStatusReader svc, CancellationToken ct) =>
        {
            var since = changedSince ?? (DateTimeOffset.TryParse(Query(http, "changedSince", "changed_since"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null);
            return Results.Ok(await svc.SiteAsync(QueryGuid(http, siteId, "siteId", "site_id"), since, ct));
        }).Requires(Areas.Assets, Actions.View);
        api.MapGet("/assets/{id:guid}/hold-status", async (Guid id, HoldStatusReader svc, CancellationToken ct) =>
            Results.Ok(await svc.SubjectAsync(Wrenchwell.Data.Entities.R5Values.SubjectAsset, id, ct))).Requires(Areas.Assets, Actions.View);
        api.MapGet("/locations/{id:guid}/hold-status", async (Guid id, HoldStatusReader svc, CancellationToken ct) =>
            Results.Ok(await svc.SubjectAsync(Wrenchwell.Data.Entities.R5Values.SubjectLocation, id, ct))).Requires(Areas.Assets, Actions.View);
        api.MapPut("/hold-status/settings", async (SetHoldStatusSettings req, HoldStatusSettingsService svc, CancellationToken ct) => Results.Ok(await svc.SetAsync(req, ct)))
            .Requires(Areas.Configuration, Actions.Administer);
    }
}
