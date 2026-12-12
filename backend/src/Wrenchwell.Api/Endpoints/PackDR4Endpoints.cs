using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R4 (Pack D written policy, REC-48; spec Pack D R4 section 5): the person's own acknowledgment of the revision in force of the
/// e-signature policy (201; 409 already_acknowledged with the first row; another organization's document is the unknown-id 404), the caller's
/// pending list for the banner, and the acknowledgment list (audit.view at every site reads any person's rows; anyone else only their own).
/// A statement about oneself needs a signed-in person only. Tenant by RLS.
/// </summary>
public static class PackDR4Endpoints
{
    public static void MapPackDR4(this RouteGroupBuilder api)
    {
        var acks = api.MapGroup("/regulated-records/policy-acknowledgments");
        acks.MapPost("/", async (AcknowledgePolicy req, PolicyAcknowledgmentService svc, CancellationToken ct) =>
        {
            var row = await svc.AcknowledgeAsync(req.DocumentId ?? Guid.Empty, req.RevisionNo ?? 0, req.FileSha256, req.Confirm == true, ct);
            return Results.Created($"/api/v1/regulated-records/policy-acknowledgments/{row.Id}", row);
        }).SignedIn();
        acks.MapGet("/pending", async (PolicyAcknowledgmentService svc, CancellationToken ct) => Results.Ok(new { items = await svc.PendingAsync(ct) })).SignedIn();
        acks.MapGet("/", async (Guid? userId, Guid? documentId, PolicyAcknowledgmentService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(userId, documentId, ct) })).SignedIn();
    }
}
