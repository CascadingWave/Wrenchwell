using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R6a planning (PLN-01, PLN-02, PLN-03, PLN-04; Functional Spec Planning v1 sections 6, 7.4-7.7, 8, 9; forks K102-K105, K108): the schedule
/// command (scheduling.move), its preview and history, the board and the freeze view (scheduling.view), availability (scheduling.availability),
/// freeze now and thaw (scheduling.freeze), the break-ins CSV (scheduling.export). The service applies the site (404 outside) and the verb at the
/// site. A recorded refusal (SC1, SC2: its schedule_change row and audit commit) is answered as a problem without rolling the request back.
/// No DELETE route: entries are removed by state, decisions are append-only.
/// </summary>
public static class PlanningEndpoints
{
    public static void MapPlanning(this RouteGroupBuilder api)
    {
        api.MapPost("/scheduling/work-orders/{id:guid}/schedule", async (Guid id, ScheduleCommand req, HttpContext http, IPlanningService svc, CancellationToken ct) =>
            await AnswerAsync(http, await svc.ScheduleAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Move);
        api.MapPost("/scheduling/work-orders/{id:guid}/unschedule", async (Guid id, UnscheduleCommand req, HttpContext http, IPlanningService svc, CancellationToken ct) =>
            await AnswerAsync(http, await svc.UnscheduleAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Move);
        api.MapGet("/scheduling/work-orders/{id:guid}/schedule-preview", async (Guid id, DateTimeOffset? start, Guid? assignee, decimal? duration, Guid? team, IPlanningService svc,
            CancellationToken ct) => Results.Ok(await svc.PreviewAsync(id, start, assignee, duration, team, ct))).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/work-orders/{id:guid}/schedule-history", async (Guid id, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.HistoryAsync(id, ct) })).Requires(Areas.Scheduling, Actions.View);

        // Run 7 CO-R7-16 (D3): the reschedule reasons and leave types the scheduling dialogs pick from, under scheduling.view (not configuration.view)
        api.MapGet("/scheduling/lookups", async (ConfigListService lists, CancellationToken ct) =>
            Results.Ok(await lists.ActiveListsAsync([Wrenchwell.Data.Entities.Run4PlanningValues.RescheduleReasonList, Wrenchwell.Data.Entities.Run4PlanningValues.LeaveTypeList], ct))).Requires(Areas.Scheduling, Actions.View);

        api.MapGet("/scheduling/board", async (string? view, DateOnly? date, string? rows, Guid? siteId, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.BoardAsync(view, date, rows, siteId, ct))).Requires(Areas.Scheduling, Actions.View);

        api.MapGet("/scheduling/availability", async (Guid? userId, DateOnly? from, DateOnly? to, bool? includeRemoved, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.AvailabilityAsync(userId, from, to, includeRemoved ?? false, ct) })).Requires(Areas.Scheduling, Actions.Availability);
        api.MapPost("/scheduling/availability", async (SaveAvailability req, IPlanningService svc, CancellationToken ct) =>
        {
            var entry = await svc.AddAvailabilityAsync(req, ct);
            return Results.Created($"/api/v1/scheduling/availability/{entry.Id}", entry);
        }).Requires(Areas.Scheduling, Actions.Availability);
        api.MapPut("/scheduling/availability/{id:guid}", async (Guid id, SaveAvailability req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditAvailabilityAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Availability);
        api.MapPost("/scheduling/availability/{id:guid}/remove", async (Guid id, RemoveAvailability req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveAvailabilityAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Availability);

        api.MapGet("/scheduling/freeze", async (Guid? siteId, IPlanningService svc, CancellationToken ct) => Results.Ok(await svc.FreezeAsync(siteId, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/freeze/{siteId:guid}/{weekStart}/freeze", async (Guid siteId, DateOnly weekStart, FreezeNowRequest? req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.FreezeNowAsync(siteId, weekStart, req ?? new FreezeNowRequest(null), ct))).Requires(Areas.Scheduling, Actions.Freeze);
        api.MapPost("/scheduling/freeze/{siteId:guid}/{weekStart}/thaw", async (Guid siteId, DateOnly weekStart, ThawRequest req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.ThawAsync(siteId, weekStart, req, ct))).Requires(Areas.Scheduling, Actions.Freeze);
        api.MapGet("/scheduling/freeze/breakins.csv", async (Guid? siteId, HttpContext http, IPlanningService svc, CancellationToken ct) =>
        {
            var f = await svc.BreakInsCsvAsync(siteId, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            return new CsvStreamResult(f.File, "text/csv");
        }).Requires(Areas.Scheduling, Actions.Export);

        MapR6b(api);
    }

    /// <summary>
    /// Run 4 R6b (PLN-05, PLN-06, PLN-07, PLN-11, PLN-15; forks K120-K128): the backlog, readiness and force ready (scheduling.edit, spec 8),
    /// My day (scheduling.view: the caller's own orders only), the schedule CSV (scheduling.export; the cap notice in X-Export-Notice), crafts
    /// (the list with view, a person's crafts and the primary with scheduling.availability). No DELETE route.
    /// </summary>
    private static void MapR6b(RouteGroupBuilder api)
    {
        api.MapGet("/scheduling/backlog", async (string? tab, Guid? site, Guid? siteId, Guid? type, Guid? priority, Guid? assignee, Guid? team, Guid? assetClass, string? source,
            bool? regulated, bool? ready, int? page, int? pageSize, string? sort, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.BacklogAsync(new BacklogQuery(tab, site ?? siteId, type, priority, assignee, team, assetClass, source, regulated, ready, page, pageSize, sort), ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/work-orders/{id:guid}/readiness", async (Guid id, IPlanningService svc, CancellationToken ct) => Results.Ok(await svc.ReadinessAsync(id, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/work-orders/{id:guid}/readiness/force", async (Guid id, ForceReadyRequest? req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.ForceReadyAsync(id, req ?? new ForceReadyRequest(null), ct))).Requires(Areas.Scheduling, Actions.Edit);

        api.MapGet("/scheduling/my-day", async (string? order, IPlanningService svc, CancellationToken ct) => Results.Ok(await svc.MyDayAsync(order, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/my-day/{id:guid}", async (Guid id, IPlanningService svc, CancellationToken ct) => Results.Ok(await svc.MyDayItemAsync(id, ct)))
            .Requires(Areas.Scheduling, Actions.View);

        api.MapGet("/scheduling/print.csv", async (string? view, DateOnly? date, string? rows, Guid? siteId, Guid? site, Guid? type, Guid? priority, Guid? assignee, Guid? team,
            Guid? assetClass, string? source, bool? regulated, bool? includeCosts, HttpContext http, IPlanningService svc, CancellationToken ct) =>
        {
            var f = await svc.PrintCsvAsync(view, date, rows, siteId, new BacklogQuery(null, site, type, priority, assignee, team, assetClass, source, regulated, null, null, null, null),
                includeCosts ?? false, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Export-Rows"] = f.Rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // Run 6 R3a (CO-R6-6): always streamed through CsvStreamWriter; a capped file carries X-Export-Notice (f.File.Notice)
            return new CsvStreamResult(f.File, "text/csv");
        }).Requires(Areas.Scheduling, Actions.Export);

        api.MapGet("/scheduling/availability/crafts", async (Guid? siteId, DateOnly? from, DateOnly? to, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.CraftsAsync(siteId, from, to, ct))).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/availability/people/{userId:guid}/crafts", async (Guid userId, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.PersonCraftsAsync(userId, ct))).Requires(Areas.Scheduling, Actions.Availability);
        api.MapPut("/scheduling/availability/people/{userId:guid}/crafts", async (Guid userId, SetPrimaryCraft req, IPlanningService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetPrimaryCraftAsync(userId, req, ct))).Requires(Areas.Scheduling, Actions.Availability);
    }

    /// <summary>A moved result answers 200; a recorded refusal answers its problem (409 wo_not_schedulable, 422 schedule_hard_max_blocked) and keeps its row.</summary>
    private static async Task<IResult> AnswerAsync(HttpContext http, ScheduleResult result)
    {
        if (result.Refusal is not { } r) return Results.Ok(result);
        await Problems.WriteAsync(http, new CodedException(r.Status, r.Code, r.Message, r.Extensions));
        return Results.Empty;
    }
}
