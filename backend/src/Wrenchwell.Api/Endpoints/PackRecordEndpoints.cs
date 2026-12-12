using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R2 (PEN-13 to PEN-16; Functional Spec Pack enablement R2 section 5; forks K514, K517, K525): generic pack records in the pack_records
/// area (never the retention area records), the signature levels of a record type (records.administer to save, records.approve to approve a
/// lowering), the retention floor acknowledgments report and the pending anchors list (records.view). The services decide site scope and the
/// pack switch (404 with the unknown-id body outside them). No DELETE route: records are closed, levels superseded by a later date.
/// </summary>
public static class PackRecordEndpoints
{
    public static void MapPackRecords(this RouteGroupBuilder api)
    {
        var pr = api.MapGroup("/pack-records");
        pr.MapGet("/types", async (PackRecordService svc, CancellationToken ct) => Results.Ok(new { items = await svc.TypesAsync(ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        pr.MapPost("/", async (CreatePackRecord req, PackRecordService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/pack-records/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        // Run 9 R4 (PEN-32-AC2, AC3): q (or search) matches the title; field and value filter a field of the type (422 unknown_field when unknown or hidden)
        pr.MapGet("/", async (string? type, string? status, Guid? siteId, int? page, int? pageSize, string? q, string? search, string? field, string? value, PackRecordService svc,
                CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(type, status, siteId, page ?? 1, Math.Clamp(pageSize ?? 100, 1, 200), q ?? search, field, value, ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        // Run 12 R6b (R6-D3, F1017, RS identity): the people of a site for the person fields of a new record (create or edit at the site; else the
        // unknown-site 404) and of an existing record (its detail rule; else the unknown-id 404) - id and name only, no users.view, no audit row
        pr.MapGet("/people", async (Guid? siteId, string? recordType, PackRecordService svc, CancellationToken ct) =>
            {
                var page = await svc.SitePeopleAsync(siteId, recordType, ct);
                return Results.Ok(new { items = page.Items, truncated = page.Truncated });
            })
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The active people at the site (direct or team-held role), id and name only, for the person fields of a record of the type; truncated is "
                             + "true when the cap cut the list. Needs pack_records.create or pack_records.edit at the site; any other site answers as an unknown site (404).");
        pr.MapGet("/{id:guid}", async (Guid id, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View);
        // Run 12 review fix L1-L3 (DR-11, F1040, F1036): a write right on the record type at its site; truncated says the cap cut the list
        pr.MapGet("/{id:guid}/people", async (Guid id, PackRecordService svc, CancellationToken ct) =>
            {
                var page = await svc.RecordPeopleAsync(id, ct);
                return Results.Ok(new { items = page.Items, truncated = page.Truncated });
            })
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The active people at the record's site (direct or team-held role), id and name only, plus the people already named on the record; truncated "
                             + "is true when the cap cut the list. Needs pack_records.edit, create or sign at the record's site; anyone else gets the unknown-id 404.");
        pr.MapPatch("/{id:guid}", async (Guid id, EditPackRecord req, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, req, ct)))
            .Requires(Areas.PackRecords, Actions.Edit);
        pr.MapPost("/{id:guid}/status", async (Guid id, ChangePackRecordStatus req, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.ChangeStatusAsync(id, req, ct)))
            .Requires(Areas.PackRecords, Actions.Edit)
            // Run 12 R6 cluster G (F882): the seal codes documented in the API document
            .WithDescription("Moves the record to another status of its type. A closed regulated record is sealed: any move answers 409 record_sealed_regulated. "
                             + "A closed record of a type that is not regulated answers 409 record_sealed.");
        pr.MapPost("/{id:guid}/sign", async (Guid id, SignPackRecord req, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.SignAsync(id, req, ct)))
            .Requires(Areas.PackRecords, Actions.Sign).RequiresOperationId(); // Run 9 R3-FIX X2: a retry replays, never signs twice
        pr.MapPost("/{id:guid}/reopen", async (Guid id, ReopenPackRecord req, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.ReopenAsync(id, req, ct)))
            .Requires(Areas.PackRecords, Actions.Administer);
        pr.MapPost("/{id:guid}/addenda", async (Guid id, AddPackAddendum req, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.AddAddendumAsync(id, req, ct)))
            .Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId(); // Run 9 R3-FIX X2: a retry replays, never adds twice
        pr.MapGet("/{id:guid}/effective", async (Guid id, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.EffectiveAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View);
        // Run 13 R3 (FLT-38): the printable report and the summary of a record (page model; audited records.packrecord.printed before the answer)
        pr.MapGet("/{id:guid}/print", async (Guid id, PackRecordPrintService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(id, PackPrintKinds.Report, ct)))
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The printable page model of the record (its component set, follow-up dates and valid through); every print is audited.");
        pr.MapGet("/{id:guid}/summary", async (Guid id, PackRecordPrintService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(id, PackPrintKinds.Summary, ct)))
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The summary of a signed record whose every component passes (409 summary_requires_signed_report, summary_requires_all_pass); audited.");
        // Run 12 R6 (F912; SAF-07 AC6, SAF-68 AC4): the retention status of one record under the record's visibility (unknown-id 404 otherwise)
        pr.MapGet("/{id:guid}/retention", async (Guid id, PackRecordService svc, CancellationToken ct) => Results.Ok(await svc.RetentionAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View)
            .WithDescription("The retention status of the record: retainUntil and status from its stamp; a type without a stated period answers retainUntil null and "
                             + "\"No period stated by the source; kept until you set one\".");

        // Run 12 R6 (SAF-66 AC1, AC4, AC5; F920; D8): a corrective work order raised from a record and linked to it in one transaction. The route
        // needs pack_records.view (an unknown, hidden or out-of-site record answers the unknown-id 404 to everyone); the service checks
        // pack_records.edit at the record's site and the work order routine work_orders.create at the location's site; person only.
        pr.MapPost("/{id:guid}/corrective-work-orders", async (Guid id, CreateCorrectiveWorkOrder body, PackRecordService svc, CancellationToken ct) =>
            {
                var r = await svc.CreateCorrectiveWorkOrderAsync(id, body, ct);
                return Results.Created($"/api/v1/work-orders/{r.WorkOrderId}", r);
            }).Requires(Areas.PackRecords, Actions.View).RequiresOperationId().ReplayCreatedAsOk()
            .WithDescription("Creates a corrective work order (type Corrective, source follow_up, Draft) and links it to the record (kind work_order) in one "
                             + "transaction. A person only: any other caller answers 403 regulated_action_person_only. Needs pack_records.edit at the record's site "
                             + "and work_orders.create at the order's location. A replay of the same X-Client-Operation-Id answers 200 with the same ids.");

        var rec = api.MapGroup("/records");
        rec.MapGet("/record-types/{code}/signature-levels", async (string code, PackRecordSignatureLevelService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(code, ct) })).Requires(Areas.Records, Actions.View);
        rec.MapPost("/record-types/{code}/signature-levels", async (string code, SaveSignatureLevel req, PackRecordSignatureLevelService svc, CancellationToken ct) =>
            Results.Ok(await svc.SaveAsync(code, req, ct))).Requires(Areas.Records, Actions.Administer).OnAllSites();
        rec.MapPost("/record-types/{code}/signature-levels/{id:guid}/approve", async (string code, Guid id, PackRecordSignatureLevelService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(code, id, ct))).Requires(Areas.Records, Actions.Approve).OnAllSites();
        rec.MapGet("/retention/acknowledgments", async (string? recordType, DateOnly? from, DateOnly? to, RetentionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.AcknowledgmentsAsync(recordType, from, to, ct) })).Requires(Areas.Records, Actions.View);
        rec.MapGet("/retention/acknowledgments/{id:guid}", async (Guid id, RetentionService svc, CancellationToken ct) => Results.Ok(await svc.AcknowledgmentAsync(id, ct)))
            .Requires(Areas.Records, Actions.View);
        rec.MapGet("/retention/pending-anchors", async (Guid? recordId, RetentionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.PendingAnchorsAsync(recordId, ct) })).Requires(Areas.Records, Actions.View);
    }
}
