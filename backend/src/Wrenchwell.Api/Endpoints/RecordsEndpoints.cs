using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Rules;
using Wrenchwell.Modules.Rules.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>Audit trail, chain seals, security report, retention, holds, purge, rules and exports (round R2).</summary>
public static class RecordsEndpoints
{
    public static void MapRecords(this RouteGroupBuilder api)
    {
        var audit = api.MapGroup("/audit");
        audit.MapGet("/events", async ([AsParameters] AuditFilter f, AuditQueryService svc, CancellationToken ct) =>
            Results.Ok(await svc.SearchAsync(new AuditQuery(f.Search, f.EntityType, f.EntityId, f.ActorId, f.Action, f.SiteId, f.From, f.To, f.SecurityOnly ?? false, f.Page ?? 1, f.PageSize ?? 25, new SortRequest(f.Sort, f.Dir), f.RelatedToRecordId), ct)))
            .Requires(Areas.Audit, Actions.View).OnAllSites(); // R6h SR1 (D88): organization-wide events, not filtered by site
        audit.MapGet("/events/{id:guid}", async (Guid id, AuditQueryService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Audit, Actions.View).OnAllSites();
        audit.MapGet("/security", async (DateOnly? from, DateOnly? to, string? kind, Guid? userId, AuditQueryService svc, AppData data, CancellationToken ct) =>
        {
            var today = await data.TodayAsync(ct);
            return Results.Ok(await svc.SecurityAsync(from ?? today.AddDays(-6), to ?? today, kind, userId, ct));
        }).Requires(Areas.Audit, Actions.View).OnAllSites();
        audit.MapPost("/security/export", async (DateOnly from, DateOnly to, HttpContext http, AuditQueryService svc, Modules.Audit.Contracts.IAuditWriter writer, CancellationToken ct) =>
        {
            var report = await svc.SecurityAsync(from, to, null, null, ct);
            await writer.WriteAsync(new Modules.Audit.Contracts.AuditEntry("export.security_report", "security_report", Guid.Empty, null, new { from, to, events = report.Events.Count }), ct);
            var lines = new List<string> { "day,failed_sign_in,permission_denied,lockout,admin_change" };
            lines.AddRange(report.Days.Select(d => $"{d.Day:yyyy-MM-dd},{d.FailedSignIn},{d.PermissionDenied},{d.Lockout},{d.AdminChange}"));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n"), "text/csv",
                await SandboxWatermark.FileNameAsync(http, $"security-events-{from:yyyyMMdd}-{to:yyyyMMdd}.csv")); // CO-R7-10 (CSE-R6-18)
        }).Requires(Areas.Audit, Actions.Export).OnAllSites();
        audit.MapGet("/seals", async (DateOnly? from, DateOnly? to, string? result, AuditChainService svc, CancellationToken ct) =>
            Results.Ok(new { seals = await svc.SealsAsync(from, to, result, ct), latest = await svc.LatestVerificationAsync(ct) })).Requires(Areas.Audit, Actions.View).OnAllSites(); // CO-R7-18 row 8 (D2, RS): organization-level records
        audit.MapPost("/verify", async (AuditChainService svc, CancellationToken ct) =>
        {
            await svc.SealAsync(ct);
            return Results.Ok(await svc.VerifyAsync(ct));
        }).Requires(Areas.Audit, Actions.View).OnAllSites(); // CO-R7-18 row 8

        var rec = api.MapGroup("/records");
        rec.MapGet("/record-types", async (RetentionService svc, CancellationToken ct) => Results.Ok(await svc.RecordTypesAsync(ct))).Requires(Areas.Records, Actions.View);
        rec.MapGet("/policies", async (Guid? recordTypeId, string? scope, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.PoliciesAsync(recordTypeId, scope, ct))).Requires(Areas.Records, Actions.View);
        rec.MapGet("/proposals", async (RetentionService svc, CancellationToken ct) => Results.Ok(await svc.ProposalsAsync(ct))).Requires(Areas.Records, Actions.View);
        rec.MapPost("/proposals", async (ProposePolicyRequest req, RetentionService svc, CancellationToken ct) => Results.Ok(new { id = await svc.ProposeAsync(req, ct) })).Requires(Areas.Records, Actions.Administer).OnAllSites(); // review fix round 2 (26, RS): org-wide proposal writes need the verb on all sites
        rec.MapPost("/proposals/{id:guid}/approve", async (Guid id, RetentionService svc, CancellationToken ct) => Results.Ok(new { policyId = await svc.ApproveProposalAsync(id, ct) })).Requires(Areas.Records, Actions.Approve).OnAllSites();
        rec.MapPost("/proposals/{id:guid}/withdraw", async (Guid id, IdentityEndpoints.ReasonBody body, RetentionService svc, CancellationToken ct) =>
        {
            await svc.WithdrawProposalAsync(id, body.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Records, Actions.Administer).OnAllSites();
        // Run 13 R4 (FLT-51-AC5, spec 5): assetId narrows the read to one asset's records, scoped to the caller's records.view sites (an asset out of them, of
        // another organization or unknown answers an empty page); without it the read stays all-sites (CO-R7-18 row 8)
        rec.MapGet("/stamps", async (string? recordType, string? status, DateOnly? from, DateOnly? to, int? page, int? pageSize, string? sort, string? dir, Guid? assetId, RetentionService svc,
            CancellationToken ct) =>
            Results.Ok(await svc.StampsAsync(recordType, status, from, to, page ?? 1, Math.Clamp(pageSize ?? 25, 1, 200), new SortRequest(sort, dir), ct, assetId)))
            .Requires(Areas.Records, Actions.View).OnAllSites().WithMetadata(new AllSitesWaivedByQueryAttribute("assetId")); // CO-R7-18 row 8 (ruling Q3, stricter)
        // Review fix round 1 (19, ruling RS): the org-wide records writes need the verb on all sites, like the reads (CO-R7-18 row 8)
        rec.MapPost("/eligibility/run", async (RetentionService svc, CancellationToken ct) =>
        {
            var (eligible, held, released) = await svc.RunEligibilityAsync(ct);
            return Results.Ok(new { eligible, held, released });
        }).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapGet("/holds", async (bool? active, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.HoldsAsync(active, ct))).Requires(Areas.Records, Actions.View).OnAllSites(); // CO-R7-18 row 8
        rec.MapGet("/holds/{id:guid}", async (Guid id, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.HoldAsync(id, ct))).Requires(Areas.Records, Actions.View).OnAllSites();
        rec.MapPost("/holds", async (PlaceHoldRequest req, RetentionService svc, CancellationToken ct) => Results.Ok(new { id = await svc.PlaceHoldAsync(req, ct) })).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapPost("/holds/{id:guid}/release", async (Guid id, ReleaseHoldRequest req, RetentionService svc, CancellationToken ct) =>
        {
            await svc.ReleaseHoldAsync(id, req, ct);
            return Results.NoContent();
        }).Requires(Areas.Records, Actions.Approve).OnAllSites();
        rec.MapGet("/purge-policies", async (RetentionService svc, CancellationToken ct) => Results.Ok(await svc.PurgePoliciesAsync(ct))).Requires(Areas.Records, Actions.View).OnAllSites();
        rec.MapGet("/purge-policies/{id:guid}", async (Guid id, RetentionService svc, CancellationToken ct) =>
            Results.Ok(new { policy = await svc.PurgePolicyAsync(id, ct), records = await svc.PurgeRecordsAsync(id, ct) })).Requires(Areas.Records, Actions.View).OnAllSites();
        rec.MapPost("/purge-policies", async (CreatePurgePolicyRequest req, RetentionService svc, CancellationToken ct) => Results.Ok(new { id = await svc.CreatePurgePolicyAsync(req, ct) })).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapPost("/purge-policies/{id:guid}/preview", async (Guid id, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(id, ct))).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapPost("/purge-policies/{id:guid}/approve", async (Guid id, VersionBody body, RetentionService svc, CancellationToken ct) =>
        {
            await svc.ApproveAsync(id, body.RowVersion, ct);
            return Results.NoContent();
        }).Requires(Areas.Records, Actions.Approve).OnAllSites();
        rec.MapPost("/purge-policies/{id:guid}/status", async (Guid id, StatusBody body, RetentionService svc, CancellationToken ct) =>
        {
            await svc.SetStatusAsync(id, body.Status, body.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapPost("/purge-policies/{id:guid}/execute", async (Guid id, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.ExecuteAsync(id, ct))).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapGet("/purge-records", async (RetentionService svc, CancellationToken ct) => Results.Ok(await svc.PurgeRecordsAsync(null, ct))).Requires(Areas.Records, Actions.View).OnAllSites(); // CO-R7-18 row 8 (ruling Q3, stricter)
        rec.MapPost("/nightly/run", async (ActorContext actor, OrganizationJobs jobs, CancellationToken ct) =>
            Results.Ok(new { jobId = await jobs.RunNightlyIfDueAsync(actor.OrgId!.Value, force: true, ct) })).Requires(Areas.Records, Actions.Administer).OnAllSites();

        var rules = api.MapGroup("/rules");
        rules.MapGet("/sets", async (RulesService svc, CancellationToken ct) => Results.Ok(await svc.SetsAsync(ct))).Requires(Areas.Configuration, Actions.View);
        rules.MapGet("/sets/{name}", async (string name, RulesService svc, CancellationToken ct) => Results.Ok(await svc.VersionsAsync(name, ct))).Requires(Areas.Configuration, Actions.View);
        rules.MapPost("/drafts", async (DraftRuleSetRequest req, RulesService svc, CancellationToken ct) => Results.Ok(new { id = await svc.DraftAsync(req, ct) })).Requires(Areas.Configuration, Actions.Edit);
        rules.MapPost("/versions/{id:guid}/approve", async (Guid id, RulesService svc, CancellationToken ct) =>
        {
            await svc.ApproveAsync(id, ct);
            return Results.NoContent();
        }).Requires(Areas.Configuration, Actions.Approve);
        rules.MapGet("/lookup", async (string set, string key, DateOnly? asOf, RulesService svc, CancellationToken ct) => Results.Ok(await svc.LookupAsync(set, key, asOf, ct))).Requires(Areas.Configuration, Actions.View);
        api.MapGet("/packs", async (RulesService svc, CancellationToken ct) => Results.Ok(await svc.PacksAsync(ct))).Requires(Areas.Configuration, Actions.View);

        var exports = api.MapGroup("/exports");
        // Run 13 Gate 4 (relay item 3): the list stays a bare JSON array (an x-ww-key-allowed contract); the cut is told by X-Truncated and, when
        // cut, X-Truncated-At (the row cap), as the calibration list tells it (CO-R6-5)
        exports.MapGet("/", async (string? kind, HttpContext http, ExportService svc, CancellationToken ct) =>
        {
            var list = await svc.ListAsync(kind, ct);
            http.Response.Headers["X-Truncated"] = list.Truncated ? "true" : "false";
            if (list.TruncatedAt is { } at) http.Response.Headers["X-Truncated-At"] = at.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Ok(list.Items);
        }).Requires(Areas.Records, Actions.Export);
        exports.MapPost("/", async (ExportRequest req, HttpContext http, ExportService svc, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
        {
            if (req.Kind != Wrenchwell.Modules.Reporting.Contracts.ReportingDeliveryKinds.RecordPacket) return Results.Ok(new { id = await svc.RequestAsync(req, ct) });
            // Run 6 R4a RPT-17 (E-25): the queued record audit packet; K329: the packet kind REQUIRES X-Client-Operation-Id (the other kinds keep their contract)
            if (string.IsNullOrWhiteSpace(http.Request.Headers[ClientOperationMiddleware.Header].ToString()))
                throw new CodedException(400, "operation_id_required", "This change needs a client operation id (header X-Client-Operation-Id) so that a retry never posts it twice.");
            // Run 9 R7 (PEN-48): the cover choice; Run 13 R4 (FLT-50-AC3): the vehicle packet's includeTamperCheck
            // Run 15 R3 (REC-36): the inspection_set kind carries its filter
            return Results.Accepted(null, new { id = await packets.RequestAsync(req.EntityType, req.EntityId, req.Formats, ct, req.Cover, req.IncludeTamperCheck, req.From, req.To, req.Filter), status = "queued" });
        }).Requires(Areas.Records, Actions.Export);
        exports.MapGet("/{id:guid}", async (Guid id, ExportService svc, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
            await packets.FindAsync(id, ct) is { } packet ? Results.Ok(packet) : Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Records, Actions.Export);
        // Run 6 R4a RPT-17 (E-27, E-28): the packet ZIP to its requester only (404 otherwise), 409 packet_not_ready, 410 packet_expired; cancel while queued
        exports.MapGet("/{id:guid}/file", async (Guid id, HttpContext http, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
            await packets.DownloadAsync(id, ct) is { } f
                ? Results.File(f.Content, "application/zip", await SandboxWatermark.FileNameAsync(http, f.Name)) // K329 / K326
                : throw new NotFoundException("Audit packet"))
            .Requires(Areas.Records, Actions.Export);
        exports.MapPost("/{id:guid}/cancel", async (Guid id, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
            await packets.CancelAsync(id, ct) is { } v ? Results.Ok(v) : throw new NotFoundException("Audit packet")).Requires(Areas.Records, Actions.Export);
        exports.MapGet("/{id:guid}/download", async (Guid id, HttpContext http, ExportService svc, CancellationToken ct) =>
        {
            var (name, content) = await svc.DownloadAsync(id, ct);
            return Results.File(content, "application/zip", await SandboxWatermark.FileNameAsync(http, name)); // CO-R7-10 (CSE-R6-18)
        }).Requires(Areas.Records, Actions.Export);
        exports.MapPost("/{id:guid}/verify", async (Guid id, ExportService svc, CancellationToken ct) => Results.Ok(await svc.VerifyHashesAsync(id, ct))).Requires(Areas.Records, Actions.Export);
    }

    public sealed record AuditFilter(string? Search, string? EntityType, Guid? EntityId, Guid? ActorId, string? Action, Guid? SiteId, DateOnly? From, DateOnly? To, bool? SecurityOnly, int? Page, int? PageSize, string? Sort = null, string? Dir = null,
        Guid? RelatedToRecordId = null); // Run 15 R3 (REC-39)

    public sealed record VersionBody(int RowVersion);

    public sealed record StatusBody(string Status, string Reason);
}

/// <summary>Small data helpers for endpoints.</summary>
public sealed class AppData(Data.AppDbContext db)
{
    public Task<DateOnly> TodayAsync(CancellationToken ct) => Data.BusinessDate.TodayAsync(db, ct);
}
