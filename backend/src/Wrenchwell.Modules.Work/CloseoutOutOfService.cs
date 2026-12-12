using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Out of service and return to service from the work order (Run 3 R6a: WOM-47; Closeout spec 10.1 OS1, OS3; contract F101). OS1 writes
/// app.asset_status_event with source out_of_service and the order through the asset module's own status path (the reason list, the
/// effective time; authorized by work_orders.execute on the order, the F69 pattern); it is the one downtime record of the interval
/// (merged with an R5a "asset down" in the order's downtime view). OS3 on the detail ("Return to service", the defect report case)
/// needs work_orders.verify, a signature (meaning "Returned to service") whose id becomes signoff_ref, and - unless the asset is
/// low-risk - a person outside the order's doer set holding the required qualifications.
/// </summary>
public sealed partial class CloseoutService
{
    public async Task<OutOfServiceResult> OutOfServiceAsync(Guid workOrderId, OutOfServiceRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, "You cannot take assets out of service on work orders at this site.", ct);
        if (!await orders.HoldsAsync(w, ct) && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct))
        {
            throw new ForbiddenException("Only the people working on this order, or a supervisor, can take its assets out of service.");
        }

        if (req.AssetId is not { } assetId) throw new ValidationException("assetId", "Choose the asset.");
        if (req.ReasonId is null) throw new ValidationException("reasonId", "Choose why the asset is out of service.");
        if (!await db.Set<WorkOrderAsset>().AsNoTracking().AnyAsync(l => l.WorkOrderId == w.Id && l.AssetId == assetId && l.RemovedAt == null, ct)) throw new NotFoundException("Asset");
        WorkOrderService.EnsureTakesExecutionData(w);
        if (w.Status == S.Completed) throw new CodedException(Conflict, WorkOrderCodes.InvalidTransition, "The work is completed; the verifier returns it before more changes.");

        WorkOrderStatusResult result;
        try
        {
            result = await assets.RecordAsync(new WorkOrderStatusChange(assetId, w.Id, true, req.ReasonId, req.OccurredAt?.ToUniversalTime(), null, OutOfServiceEpisodes.Source), ct);
        }
        catch (ValidationException ex)
        {
            throw new ValidationException(ex.Errors.ToDictionary(e => e.Key switch
            {
                "reasonValueId" => "reasonId",
                "effectiveAt" => "occurredAt",
                "backdateReason" => "lateReason",
                _ => e.Key,
            }, e => e.Value), ex.Message);
        }

        await audit.WriteAsync(new AuditEntry(CloseoutEvents.OutOfService, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, asset_id = assetId, status_event_id = result.EventId, reason_id = req.ReasonId, occurred_at = req.OccurredAt, source = OutOfServiceEpisodes.Source },
            null, SiteId: w.SiteId), ct);
        log.LogInformation("Asset {AssetId} taken out of service from work order {WorkOrderId}", assetId, w.Id);
        return new OutOfServiceResult(result.EventId, assetId, result.Status);
    }

    public async Task<OutOfServiceResult> ReturnToServiceAsync(Guid workOrderId, ReturnToServiceRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct, track: true);
        // Run 12 R4 (S27, F502, SAF-61-AC4): a return to service is a person's; any other actor is refused with one refusal row in its own unit
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, WorkEntityTypes.WorkOrder, w.Id, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "return_to_service", subject_kind = WorkEntityTypes.WorkOrder,
                    asset_id = req.AssetId, reason = "human_only", code = RegulatedActorGuard.Code,
                }, SiteId: w.SiteId), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        await access.EnsureAsync(Areas.WorkOrders, Actions.Verify, w.SiteId, "You cannot sign a return to service at this site.", ct);
        if (req.AssetId is not { } assetId) throw new ValidationException("assetId", "Choose the asset.");
        if (!await db.Set<WorkOrderAsset>().AsNoTracking().AnyAsync(l => l.WorkOrderId == w.Id && l.AssetId == assetId, ct)) throw new NotFoundException("Asset");
        await outOfService.LockStatusAsync(assetId, ct); // Run 12 R4 (SAF-58-AC5, SAF-61-AC6): one return or check of the asset at a time
        // Run 13 R4 (FLT-48-AC3): an episode set by an official order record is returned from one of that order's repair work orders
        if (await OutOfServiceEpisodes.OpenOrderAsync(db, assetId, ct) != w.Id && !await OutOfServiceEpisodes.OpenByOrderOfAsync(db, assetId, w.Id, ct))
        {
            throw new CodedException(Conflict, CloseoutCodes.NotOutOfService, "This asset has no open out-of-service episode on this work order.");
        }

        if (req.Signature is null) throw new ValidationException("signature", "Sign the return to service.");
        if (w.Status == S.Closed) throw new CodedException(Conflict, WorkOrderCodes.Sealed, "This work order is closed.");

        var f = await FactsAsync(w, ct);
        var line = f.Lines.FirstOrDefault(l => l.AssetId == assetId);
        var lowRisk = line is not null && VerificationRules.IsLowRisk(line.Risk, f.RankMax);
        if (!lowRisk) await EnsureSeparationAsync(w, Live(await RoundsAsync(w.Id, false, ct)), ct);
        // Run 12 R4 (S38, F529, SAF-61-AC2, AC3): the gate - the class's confirmation items on this order, the designated qualification (block at
        // signing) of every doer of the order (step recorders, time entries, assignees) and of the signer
        // Run 13 R3 (FL19, FLT-42 AC1): overdue regulated items of the asset, decided before this unit writes anything (block or reason required)
        var overdueDecision = await returnGate.DecideOverdueAsync(assetId, w.SiteId, req.OverdueRegulatedReason, "work_order", w.Id, ct);
        await returnGate.EnsureWorkOrderReturnAsync(new WorkOrderReturnFacts(assetId, w.Id, actor.ActorId, await ReturnDoersAsync(w.Id, ct), w.SiteId), ct);

        var content = new JsonObject
        {
            ["workOrderId"] = w.Id.ToString(), ["number"] = w.Number, ["assetId"] = assetId.ToString(), ["meaning"] = MeaningReturnedToService,
        };
        // Gate 4 CR-1 (F156): checked before this unit writes anything (nothing above writes audit), then signed
        var verified = await signatures.PreVerifyAsync(w, SignatureValues.SubjectWorkOrder, w.Id, SignatureValues.RoleVerifier, MeaningReturnedToService, req.Signature, ct);
        var sig = await signatures.SignForCloseoutAsync(w, verified, content, ct);
        var result = await assets.RecordAsync(new WorkOrderStatusChange(assetId, w.Id, false, null, null, null, OutOfServiceEpisodes.Source, sig.Id), ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.ReturnedToService, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, asset_id = assetId, status_event_id = result.EventId, signoff_ref = sig.Id, low_risk = lowRisk, path = "detail" }, null, SiteId: w.SiteId), ct);
        await returnGate.AnswerOverdueAsync(overdueDecision, ct); // Run 13 R3 (FL19): the warned return's event and notice, same unit
        log.LogInformation("Asset {AssetId} returned to service from work order {WorkOrderId} with sign-off {SignatureId}", assetId, w.Id, sig.Id);
        return new OutOfServiceResult(result.EventId, assetId, result.Status);
    }

    /// <summary>The order's doer set for the return-to-service gate: step recorders, time entries and assignees (never the system actor).</summary>
    private async Task<List<Guid>> ReturnDoersAsync(Guid workOrderId, CancellationToken ct)
    {
        var recorders = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == workOrderId && s.CompletedBy != null).Select(s => s.CompletedBy!.Value).ToListAsync(ct);
        var timeUsers = await db.Set<TimeEntry>().AsNoTracking().Where(t => t.WorkOrderId == workOrderId).Select(t => t.UserId).ToListAsync(ct);
        var assignees = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId && a.AssigneeUserId != null)
            .Select(a => a.AssigneeUserId!.Value).ToListAsync(ct);
        return [.. recorders.Concat(timeUsers).Concat(assignees).Where(u => u != SystemActor.Id).Distinct()];
    }

    /// <summary>
    /// Run 12 R4c (D-5, S38, F529, SAF-61-AC2/AC3; Tier 1 candidate): the return-to-service gate of every asset whose open out-of-service
    /// episode belongs to this order, run by the verify-and-close (V2), the remote verify (V3) and the self-certification BEFORE that unit
    /// writes anything (the same gate, doer set and signer as the detail's "Return to service"; the signer is the verifier or the
    /// self-certifying completer). Each asset's status row is locked first (SAF-61-AC6). Every asset is decided before any row is written: a
    /// refusal writes one assets.returntoservice.refused row in its own unit and answers the gate's 409, so the whole verify rolls back; a
    /// pass writes assets.returntoservice.gate_passed in the caller's transaction. A class without gate data returns as before.
    /// </summary>
    private async Task<List<Wrenchwell.Modules.Assets.Contracts.OverdueReturnDecision?>> EnsureEpisodeReturnGatesAsync(WorkOrder w, string? overdueRegulatedReason,
        CancellationToken ct)
    {
        var assetIds = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id).Select(l => l.AssetId).Distinct().OrderBy(a => a).ToListAsync(ct);
        var facts = new List<WorkOrderReturnFacts>();
        List<Guid>? doers = null;
        foreach (var assetId in assetIds)
        {
            if (await OutOfServiceEpisodes.OpenOrderAsync(db, assetId, ct) != w.Id) continue;
            await outOfService.LockStatusAsync(assetId, ct);
            doers ??= await ReturnDoersAsync(w.Id, ct);
            facts.Add(new WorkOrderReturnFacts(assetId, w.Id, Me, doers, w.SiteId));
        }

        // Run 13 Gate 4 (CS13-1 P2, CS13-2; Tier 1 candidates): the verify-and-close, remote verify and self-certification returns pass the same
        // stops as the detail's "Return to service" and the status route, before anything is written: an open official order (FLT-48-AC2, no
        // override; an order that reused this episode, FLT-48-AC6), then the FLT-42 overdue regulated decision.
        // Run 13 Gate 4 code review round 1 (CR1-3): these routes carry the warn-mode reason (overdueRegulatedReason, the request's); without it an
        // overdue item still answers 409 (blocked, or reason required). A warned decision is returned to the caller, which answers it (the
        // assets.returntoservice.warned row and the supervisor notice) after its writes, in the same unit, as the detail's "Return to service" does.
        var overdue = new List<Wrenchwell.Modules.Assets.Contracts.OverdueReturnDecision?>();
        foreach (var f in facts)
        {
            await returnGate.EnsureNoOpenOrderAsync(f.AssetId, w.SiteId, ct);
            await returnGate.EnsureCalibrationPassedAsync(f.AssetId, w.SiteId, ct); // Run 15 R6 (FDA-28, F1616): out of calibration blocks the verify-and-close return
            overdue.Add(await returnGate.DecideOverdueAsync(f.AssetId, w.SiteId, overdueRegulatedReason, "work_order", w.Id, ct));
        }

        // Run 12 R6 cluster H (fixitems_r4b R4 delta 3): the gate decides each asset once and is answered with that decision: every asset is
        // decided first, a refusal is answered before any gate_passed row (the refusal row in its own unit, then 409), then the passes
        var decided = new List<Wrenchwell.Modules.Assets.Contracts.WorkOrderReturnDecision>();
        foreach (var f in facts) decided.Add(await returnGate.DecideWorkOrderReturnAsync(f, ct));
        foreach (var d in decided.Where(d => !d.Passes)) await returnGate.AnswerWorkOrderReturnAsync(d, ct); // writes the refusal, throws 409
        foreach (var d in decided) await returnGate.AnswerWorkOrderReturnAsync(d, ct); // gate_passed rows
        return overdue;
    }
}
