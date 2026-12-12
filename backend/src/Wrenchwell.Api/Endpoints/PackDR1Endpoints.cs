using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R1 (Pack D signature foundation, REC-01 and REC-12; spec Pack D R1 section 5): the regulated records settings read (configuration.view;
/// the unknown-resource 404 while the pack is off for the caller's organization) and the bulk signature verify (audit.view, all sites, an
/// operation id; counts and the first mismatch, its ids only when the caller can see its record). Tenant by RLS; nothing here takes an id.
/// </summary>
public static class PackDR1Endpoints
{
    public static void MapPackDR1(this RouteGroupBuilder api)
    {
        api.MapGet("/regulated-records/settings", async (RegulatedRecordsSettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct)))
            .Requires(Areas.Configuration, Actions.View);

        api.MapPost("/audit/verify-signatures", async (ISignatureIntegrity svc, CancellationToken ct) => Results.Ok(await svc.VerifyAllAsync(Run15RecordsR1Values.TriggerManual, ct)))
            .Requires(Areas.Audit, Actions.View).RequiresOperationId().RequireRateLimiting(RequestLimits.SignatureVerifyPolicy); // Run 16 R5 (FX16-35)
    }
}
