using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 14 R5 (REF-57-AC6, spec 5; RR20): the generic signing reads of round R5. GET /pack-record-types/{code}/eligible-signers?siteId lists who
/// holds, by assignment at the site, a role template the type's layout restricts signing to. An unknown type, a site outside the caller's pack
/// record view sites or another organization's site answer the same 404 as an unknown code.
/// </summary>
public static class PackSigningR5Endpoints
{
    public static void MapPackSigningR5(this RouteGroupBuilder api)
    {
        api.MapGet("/pack-record-types/{code}/eligible-signers", async (string code, Guid? siteId, EligibleSignerService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(code, siteId, ct))).Requires(Areas.PackRecords, Actions.View);
    }
}
