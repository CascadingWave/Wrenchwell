using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 12 R3 (SAF-27, SAF-31, SAF-32; Functional Spec Safety R3 section 5; forks F504, F739): the periodic inspection routes on the pack record
/// group (area pack_records): the eligible inspectors (view; the excluded names with reasons for edit holders), the deviations, their
/// follow-up and resolution (edit; accepting needs approve, decided by the service), and the certificate (view, audited). The services decide
/// the site, the pack switch and the person-only gate; a record outside them answers 404 with the unknown-id body. No DELETE route.
/// </summary>
public static class SafetyR3Endpoints
{
    public static void MapSafetyR3(this RouteGroupBuilder api)
    {
        var pr = api.MapGroup("/pack-records");
        pr.MapGet("/{id:guid}/eligible-inspectors", async (Guid id, InspectionEligibilityService svc, PackRecordService records, CancellationToken ct) =>
            Results.Ok(await svc.ForRecordAsync(records, id, ct))).Requires(Areas.PackRecords, Actions.View);
        pr.MapPost("/{id:guid}/deviations", async (Guid id, RecordDeviation req, DeviationService svc, CancellationToken ct) =>
        {
            var r = await svc.RecordAsync(id, req, ct);
            return Results.Created($"/api/v1/pack-records/{id}/entries/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        pr.MapPost("/{id:guid}/deviations/{entryId:guid}/follow-up", async (Guid id, Guid entryId, DeviationFollowUp req, DeviationService svc, CancellationToken ct) =>
        {
            var r = await svc.FollowUpAsync(id, entryId, req, ct);
            return Results.Created($"/api/v1/pack-records/{id}/links/{r.LinkId}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        pr.MapPost("/{id:guid}/deviations/{entryId:guid}/resolve", async (Guid id, Guid entryId, ResolveDeviation req, DeviationService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResolveAsync(id, entryId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId();
        pr.MapGet("/{id:guid}/certificate", async (Guid id, InspectionCertificationService svc, PackRecordService records, CancellationToken ct) =>
            Results.Ok(await svc.CertificateAsync(records, id, ct))).Requires(Areas.PackRecords, Actions.View);
    }
}
