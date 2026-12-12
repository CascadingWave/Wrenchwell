using Microsoft.Net.Http.Headers;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R4b: signatures (D9), the safety panel and its acknowledgement, permits and the technician's My work (WOM-16, WOM-25,
/// WOM-26, WOM-27, WOM-51, MOB-26; Functional Spec Checklists v1 sections 8 and 10; contract F61-F67). No PUT, PATCH or DELETE
/// on signatures (a signature is never altered; the system supersedes it on reopen or return) or on acknowledgements (append-only;
/// a correction is an addendum); no DELETE on permits (a wrong permit is cancelled with a reason). The start gate is part of the
/// start transition (POST /work-orders/{id}/transitions with gateReason). The markers name the base permission; site scope (404),
/// "who may do it", the level and device rules and the refusal codes are in the services.
/// </summary>
public static class SignatureEndpoints
{
    public static void MapSignaturesAndSafety(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- signatures (F63, F64)
        api.MapPost("/signatures", async (SignRequest req, HttpContext http, SignatureService svc, CancellationToken ct) =>
        {
            try
            {
                var (s, replayed) = await svc.SignAsync(req, ct);
                if (!replayed) return Results.Created($"/api/v1/signatures/{s.Id}", s);
                http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // Run 8 MR8-10 (spec 2.5)
                return Results.Ok(s);
            }
            catch (CodedException ex) when (ex.Code == SignatureCodes.Throttled && ex.Extensions is { } x && x.TryGetValue("retryAfterSeconds", out var v) && v is long seconds)
            {
                http.Response.Headers[HeaderNames.RetryAfter] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                throw;
            }
        }).Requires(Areas.WorkOrders, Actions.Sign);
        api.MapGet("/signatures/{id:guid}", async (Guid id, SignatureService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        // Run 9 R3 (Q5, K523): a pack record slot (subjectType pack_record, or recordId) answers the record signing policy with the step-up facts.
        // Run 9 R3-FIX B: the permission follows the branch: the pack branch needs pack_records.view at the route level and pack_records.sign at
        // the record's site (in PolicyAsync); the work-order branch keeps work_orders.sign. A refusal is 403 before anything is read.
        api.MapGet("/signature-policy", async (string? subjectType, Guid? subjectId, Guid? recordId, int? slotNo, SignatureService svc,
            Wrenchwell.Modules.Retention.RecordSignatureService records, ActorContext actor, IAccessEvaluator evaluator, CancellationToken ct) =>
        {
            var pack = recordId is not null || (subjectType == "pack_record" && subjectId is not null);
            var access = await evaluator.ForUserAsync(actor.ActorId, null, ct);
            // Run 9 R3-FIX2 R3d-2: the refusal names the permission of its branch, so the denial row carries it and repeated denials alert
            var (area, verb) = pack ? (Areas.PackRecords, Actions.View) : (Areas.WorkOrders, Actions.Sign);
            if (!access.Has(area, verb)) throw new ForbiddenException(permission: $"{area}.{verb}");
            return pack
                ? Results.Ok(await records.PolicyAsync(recordId ?? subjectId!.Value, slotNo, ct))
                : Results.Ok(await svc.PolicyAsync(subjectType, subjectId, ct, slotNo)); // Run 12 R2e (D-R2-1): a permit slot (work_order_permit) is answered Part 11
        }).SignedIn();
        api.MapGet("/work-orders/{id:guid}/signatures", async (Guid id, SignatureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.OfOrderAsync(id, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- safety panel and acknowledgement (WOM-26; F65)
        api.MapPut("/work-orders/{id:guid}/safety-items", async (Guid id, SaveSafetyItems req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditSafetyItemsAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/work-orders/{id:guid}/safety-ack", async (Guid id, SafetyAckRequest? req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.AcknowledgeSafetyAsync(id, req ?? new SafetyAckRequest(null), ct))).Requires(Areas.WorkOrders, Actions.Execute);

        // ---------------------------------------------------------------- permits (WOM-27; F65, F67: execute or edit, checked in the service)
        api.MapPost("/work-orders/{id:guid}/permits", async (Guid id, AddPermitRequest req, WorkOrderService svc, CancellationToken ct) =>
        {
            var p = await svc.AddPermitAsync(id, req, ct);
            return Results.Created($"/api/v1/work-orders/{id}/permits/{p.Id}", p);
        }).Requires(Areas.WorkOrders, Actions.View);
        api.MapPut("/work-orders/{id:guid}/permits/{permitId:guid}", async (Guid id, Guid permitId, UpdatePermitRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdatePermitAsync(id, permitId, req, ct))).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- My work (WOM-16, MOB-26; F66; D11)
        api.MapGet("/work/my", async (string? tab, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.MyWorkAsync(tab, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
    }
}
