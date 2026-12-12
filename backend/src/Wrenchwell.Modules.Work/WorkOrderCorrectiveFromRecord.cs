using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R6 (SAF-66 AC1, D8; Addendum S27; F920): the corrective work order a person raises from a pack record (an incident investigation),
/// through the one creation routine: type Corrective, source follow_up, Draft, the due date given, in the normal planner flow. Unlike the
/// inspection corrective order it runs as the calling person (the pack record service already refused every non-person), so the routine checks
/// work_orders.create at the location's site (404 Location otherwise) and the order's audit names the person. In the caller's unit of work: the
/// pack record link written after it shares the transaction (a refused link audit rolls the order back too).
/// </summary>
public sealed partial class WorkOrderService : ICorrectiveWorkOrders
{
    async Task<GeneratedWorkOrder> ICorrectiveWorkOrders.CreateCorrectiveAsync(CorrectiveWorkOrderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var type = await CorrectiveTypeIdAsync(ct);
        var create = new CreateWorkOrder(null, request.Title, request.Description, type, request.PriorityId, request.LocationId, request.AssetIds, request.DueOn, null, null, null,
            false, null, null);
        var (view, replayed) = await CreateFromAsync(create, new WorkOrderOrigin(WorkOrderSources.FollowUp), ct);
        log.LogInformation("Corrective work order {WorkOrderId} created from a pack record by a person", view.Id);
        return new GeneratedWorkOrder(view.Id, view.Number, view.Status, replayed);
    }
}
