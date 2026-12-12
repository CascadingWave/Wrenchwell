using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 12 R5 (per-job lockout record and procedure exchange, SAF-37 to SAF-44; Functional Spec Safety R5 section 5): area pack_records (view
/// to read, create to open, edit to write entries; removal by another person and replacing a responsible person also need approve, decided
/// by the service). The services decide the site, the pack switch, the person-only gate and who may move what; a record, a work order or a
/// site outside them answers 404 with the unknown-id body. Every POST takes X-Client-Operation-Id (a replay answers the first result). The
/// close is the existing POST /pack-records/{id}/status (close_requires). No DELETE route.
/// </summary>
public static class SafetyR5Endpoints
{
    public static void MapSafetyR5(this RouteGroupBuilder api)
    {
        var lr = api.MapGroup("/lockout-records");
        lr.MapPost("/", async (CreateLockoutRecord req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/lockout-records/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapGet("/open", async (Guid? siteId, LockoutRecordService svc, CancellationToken ct) => Results.Ok(new { items = await svc.OpenAsync(siteId, ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        lr.MapGet("/skipped-steps", async (Guid? siteId, DateOnly? from, DateOnly? to, LockoutRecordService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.SkippedAsync(siteId, from, to, ct) })).Requires(Areas.PackRecords, Actions.View);
        lr.MapGet("/{id:guid}", async (Guid id, LockoutRecordService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View);
        // Run 12 R5b (R5-D1, F868): the record's people (id and display name) for its person lists; the record's detail rule, no users.view.
        // Run 12 review fix L1-L3 (DR-11, F1036): plus a write right on the record type at its site; truncated says the cap cut the list
        lr.MapGet("/{id:guid}/people", async (Guid id, LockoutRecordService svc, CancellationToken ct) =>
            {
                var page = await svc.PeopleAsync(id, ct);
                return Results.Ok(new { items = page.Items, truncated = page.Truncated });
            })
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The active people at the record's site (direct or team-held role), id and name only, plus the people already named on the record; truncated "
                             + "is true when the cap cut the list. Needs pack_records.edit, create or sign at the record's site; anyone else gets the unknown-id 404.");
        lr.MapPost("/{id:guid}/devices", async (Guid id, ApplyLockoutDevice req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.ApplyDeviceAsync(id, req, ct);
            return Results.Created($"/api/v1/lockout-records/{id}/devices/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapPost("/{id:guid}/devices/{entryId:guid}/remove", async (Guid id, Guid entryId, RemoveLockoutDevice req, LockoutRecordService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveDeviceAsync(id, entryId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId();
        lr.MapPost("/{id:guid}/devices/{entryId:guid}/remove-by-other", async (Guid id, Guid entryId, RemoveLockoutDeviceByOther req, LockoutRecordService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveDeviceByOtherAsync(id, entryId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId();
        lr.MapPost("/{id:guid}/steps", async (Guid id, RecordLockoutStep req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var (entry, created) = await svc.RecordStepAsync(id, req, ct);
            return created ? Results.Created($"/api/v1/lockout-records/{id}/steps/{entry.Id}", entry) : Results.Ok(entry);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapPost("/{id:guid}/notifications", async (Guid id, RecordLockoutNotice req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.RecordNoticeAsync(id, req, ct);
            return Results.Created($"/api/v1/lockout-records/{id}/notifications/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapPost("/{id:guid}/participants", async (Guid id, JoinLockoutGroup req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.JoinAsync(id, req, ct);
            return Results.Created($"/api/v1/lockout-records/{id}/participants/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapPost("/{id:guid}/participants/{entryId:guid}/leave", async (Guid id, Guid entryId, LeaveLockoutGroup req, LockoutRecordService svc, CancellationToken ct) =>
            Results.Ok(await svc.LeaveAsync(id, entryId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId();
        lr.MapPost("/{id:guid}/responsible", async (Guid id, NameLockoutResponsible req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.NameResponsibleAsync(id, req, ct);
            return Results.Created($"/api/v1/lockout-records/{id}/responsible/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        lr.MapPost("/{id:guid}/handover", async (Guid id, LockoutHandover req, LockoutRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.HandoverAsync(id, req, ct);
            return Results.Created($"/api/v1/lockout-records/{id}/handover/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();

        var px = api.MapGroup("/procedure-exchanges");
        px.MapPost("/", async (CreateProcedureExchange req, ProcedureExchangeService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/procedure-exchanges/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        px.MapGet("/{id:guid}", async (Guid id, ProcedureExchangeService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View);
    }
}
