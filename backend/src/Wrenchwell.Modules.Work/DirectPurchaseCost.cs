using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 5 R3 (INV-18, Addendum A5, D17; Functional Spec Purchasing v1 section 7.5): a direct purchase recorded or received for ONE work
/// order becomes a part line of source "direct", state used, with its actual cost - no stock movement, no reservation, no review queue
/// (it is a deliberate purchase, not a catalogue miss). A closed order answers 409 use_addendum and a cancelled one 409 sealed
/// (EnsureTakesExecutionData), in the purchasing caller's unit of work.
/// </summary>
public sealed class DirectPurchaseCost(AppDbContext db, IAuditWriter audit, IActorContext actor) : IDirectPurchaseCost
{
    /// <summary>The decimals of app.work_order_part_line.quantity (M039, frozen).</summary>
    private const int QuantityScale = 3;

    public async Task<Guid> AddDirectCostAsync(Guid workOrderId, string description, decimal quantity, string? unit, decimal unitCostUsd, Guid? partId,
        CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var w = await db.Set<WorkOrder>().SingleOrDefaultAsync(x => x.Id == workOrderId, ct) ?? throw new NotFoundException("Work order");
        WorkOrderService.EnsureTakesExecutionData(w);
        if (quantity <= 0) throw new ValidationException("quantity", "Enter a quantity greater than zero.");
        // CSE-R5-32: one scale for the stored quantity and the cost computed from it (work_order_part_line.quantity has 3 decimals): refuse, never round
        if (decimal.Round(quantity, QuantityScale) != quantity) throw new ValidationException("quantity", "A direct purchase quantity has at most 3 decimals.");
        if (unitCostUsd < 0) throw new ValidationException("unitCostUsd", "A unit cost cannot be negative.");
        var text = description.Trim();
        var line = new WorkOrderPartLine
        {
            OrgId = org, Id = Ids.New(), WorkOrderId = w.Id, Description = text.Length > 200 ? text[..200] : text, Quantity = quantity,
            Unit = unit is { Length: > 20 } ? unit[..20] : unit, NonCatalogue = false, ReviewFlag = false, State = PartLineStates.Used, Source = "direct",
            PartId = partId, UnitCostUsd = StockMath.RoundHalfAway(unitCostUsd, StockMath.MoneyScale), LineCostUsd = StockMath.LineCostUsd(quantity, unitCostUsd),
            EnteredBy = actor.ActorId,
        };
        db.Add(line);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineAdded, ExecutionEntityTypes.PartLine, line.Id, null,
            new { work_order_id = w.Id, number = w.Number, description = line.Description, quantity = line.Quantity, unit = line.Unit, source = line.Source, part_id = partId,
                  state = line.State }, "Direct purchase for this work order", SiteId: w.SiteId), ct);
        return line.Id;
    }
}
