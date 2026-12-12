using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R1b: a site's time zone and history (PLN-09) and its calendar exclusions (PLN-08), area scheduling. Reads need
/// scheduling.view, changes scheduling.administer (Administrator only by baseline, Q1, RS); the service applies the site (404 out of
/// scope). No DELETE route: an exclusion is retired and keeps its history rows.
/// </summary>
public static class SchedulingSiteEndpoints
{
    public static void MapSchedulingSites(this RouteGroupBuilder api)
    {
        api.MapGet("/scheduling/sites/{siteId:guid}/time-zone", async (Guid siteId, ISiteSchedule svc, CancellationToken ct) => Results.Ok(await svc.TimeZoneAsync(siteId, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/sites/{siteId:guid}/time-zone/preview", async (Guid siteId, PreviewSiteTimeZone req, ISiteSchedule svc, CancellationToken ct) =>
            Results.Ok(await svc.PreviewTimeZoneAsync(siteId, req.TimeZone, ct))).Requires(Areas.Scheduling, Actions.Administer);
        api.MapPut("/scheduling/sites/{siteId:guid}/time-zone", async (Guid siteId, ChangeSiteTimeZone req, ISiteSchedule svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeTimeZoneAsync(siteId, req, ct))).Requires(Areas.Scheduling, Actions.Administer);
        api.MapGet("/scheduling/sites/{siteId:guid}/exclusions", async (Guid siteId, bool? includeRetired, ISiteSchedule svc, CancellationToken ct) =>
            Results.Ok(await svc.ExclusionsAsync(siteId, includeRetired ?? false, ct))).Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/sites/{siteId:guid}/exclusions", async (Guid siteId, AddSiteExclusion req, ISiteSchedule svc, CancellationToken ct) =>
        {
            var added = await svc.AddExclusionAsync(siteId, req, ct);
            return Results.Created($"/api/v1/scheduling/sites/{siteId}/exclusions", added);
        }).Requires(Areas.Scheduling, Actions.Administer);
        api.MapPost("/scheduling/sites/{siteId:guid}/exclusions/{id:guid}/retire", async (Guid siteId, Guid id, RetireSiteExclusion req, ISiteSchedule svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireExclusionAsync(siteId, id, req, ct))).Requires(Areas.Scheduling, Actions.Administer);
    }
}
