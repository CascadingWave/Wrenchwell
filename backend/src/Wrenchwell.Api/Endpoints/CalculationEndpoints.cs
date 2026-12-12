using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R1: the calculation registry (PEN-06 to PEN-09; Addendum D2, D3, D38). Area calculations, existing verbs only: view (list,
/// read, replay), create (store or correct a run at a site), edit (draft or withdraw a parameter set, organization-wide), approve
/// (approve a parameter set; never the drafter), administer (the recompute queue). Storing a run REQUIRES X-Client-Operation-Id
/// (a retry replays the first answer). No DELETE or PUT route: runs are append-only, sets are superseded.
/// </summary>
public static class CalculationEndpoints
{
    public static void MapCalculations(this RouteGroupBuilder api)
    {
        api.MapGet("/calculations", (ICalculationRegistry registry) => Results.Ok(new
        {
            items = registry.All.Select(c => new CalcDescriptorView(c.Name, c.Version, c.Descriptor.Title, c.Descriptor.Citation, c.Descriptor.Inputs, c.Descriptor.Results,
                c.Descriptor.Parameters, c.Descriptor.Events, c.Descriptor.SeriesScope)),
        })).Requires(Areas.Calculations, Actions.View);

        // Run 14 R2 (spec R2 section 1 item 10): the additive filters status and packCode
        api.MapGet("/calculations/parameter-sets", async (string? code, string? calculation, string? status, string? packCode, CalcParameterSetService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(code, calculation, ct, status, packCode) })).Requires(Areas.Calculations, Actions.View);
        api.MapGet("/calculations/parameter-sets/{id:guid}", async (Guid id, CalcParameterSetService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.View);
        api.MapPost("/calculations/parameter-sets", async (CalcParameterSetInput req, CalcParameterSetService svc, CancellationToken ct) =>
        {
            var s = await svc.DraftAsync(req, ct);
            return Results.Created($"/api/v1/calculations/parameter-sets/{s.Id}", s);
        }).Requires(Areas.Calculations, Actions.Edit).OnAllSites();
        api.MapPost("/calculations/parameter-sets/{id:guid}/approve", async (Guid id, CalcParameterSetService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.Approve).OnAllSites();
        api.MapPost("/calculations/parameter-sets/{id:guid}/withdraw", async (Guid id, CalcParameterSetService svc, CancellationToken ct) => Results.Ok(await svc.WithdrawAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.Edit).OnAllSites();

        api.MapPost("/calculations/runs", async (CalcRunRequest req, CalcRunService svc, CancellationToken ct) =>
        {
            var r = await svc.RunAsync(req, ct);
            return Results.Created($"/api/v1/calculations/runs/{r.Id}", r);
        }).Requires(Areas.Calculations, Actions.Create).RequiresOperationId();
        api.MapGet("/calculations/runs", async (string? seriesKey, string? calculation, CalcRunService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(seriesKey, calculation, ct) })).Requires(Areas.Calculations, Actions.View);
        api.MapGet("/calculations/runs/{id:guid}", async (Guid id, CalcRunService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.View);
        api.MapPost("/calculations/runs/{id:guid}/supersede", async (Guid id, CalcSupersedeRequest req, CalcRunService svc, CancellationToken ct) =>
        {
            var r = await svc.SupersedeAsync(id, req, ct);
            return Results.Created($"/api/v1/calculations/runs/{r.Id}", r);
        }).Requires(Areas.Calculations, Actions.Create).RequiresOperationId();
        api.MapPost("/calculations/runs/{id:guid}/replay", async (Guid id, CalcRunService svc, CancellationToken ct) => Results.Ok(await svc.ReplayAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.View);
        // Run 14 R3 (REF-26, RR10; spec R3 3.4, 5): the self-test over the shipped vectors (organization-wide; a replay of the operation id answers the first row 200)
        api.MapPost("/calculations/self-test", async (HttpContext http, SelfTestService svc, CancellationToken ct) =>
        {
            var op = Guid.TryParse(http.Request.Headers["X-Client-Operation-Id"].ToString(), out var g) ? g : (Guid?)null;
            var r = await svc.RunAsync(new SelfTestRequest(op), ct);
            return Results.Created($"/api/v1/calculations/self-test/runs/{r.Id}", r);
        }).Requires(Areas.Calculations, Actions.Administer).OnAllSites().RequiresOperationId().ReplayCreatedAsOk();
        api.MapGet("/calculations/self-test/runs", async (SelfTestService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.Calculations, Actions.Administer).OnAllSites();
        api.MapGet("/calculations/self-test/runs/{id:guid}", async (Guid id, SelfTestService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Calculations, Actions.Administer).OnAllSites();
        api.MapGet("/calculations/recompute-requests", async (string? state, CalcRunService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.RecomputeRequestsAsync(state, ct) })).Requires(Areas.Calculations, Actions.Administer);
        // Run 15 K (FX15-25, PD10): a person puts a failed request back to pending (409 not_failed otherwise; a non-person 403, audited); a replay of
        // the operation id answers the first result
        api.MapPost("/calculations/recompute-requests/{id:guid}/requeue", async (Guid id, CalcRecomputeRequeueService svc, CancellationToken ct) =>
            Results.Ok(await svc.RequeueAsync(id, ct))).Requires(Areas.Calculations, Actions.Administer).RequiresOperationId();
    }
}
