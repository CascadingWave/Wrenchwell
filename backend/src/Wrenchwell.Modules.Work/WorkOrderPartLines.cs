using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V = Wrenchwell.Data.Entities.ExecutionDataValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The parts placeholder (Run 3 R5a: WOM-21, WOM-22, WOM-16 AC2; spec 4.2, 7.5; D15; contract F70). A part line is listed on the
/// order for the record: no stock, reservation or availability lookup ("Not tracked", never a number). A one-off part
/// (non-catalogue) is flagged for review; on a safety-flagged order it carries a visible warning but never blocks. A missing unit
/// cost is "Not available", never 0; cost members are omitted for a caller without work_orders.view_costs, and only a holder of
/// it enters a unit cost. Earlier descriptions are offered first so a one-off part keeps one spelling. Adding and changing a
/// line needs work_orders.execute or work_orders.edit at the order's site; a Closed order answers 409 use_addendum.
/// Run 5 R2 (WOM-21, INV-15, INV-16; Addendum D12, D18): a line may reference a catalogue part; such a line is reserved, issued from a
/// bin through the stock ledger (IStockService), returned or substituted (WorkOrderPartLinesR2.cs); text lines stay for the record.
/// </summary>
public sealed partial class PartLineService(AppDbContext db, IAuditWriter audit, WorkOrderService orders, ILogger<PartLineService> log,
    IStockService stock, IStockReservations reservations, IPartRules partRules, IPartCatalog catalogue, IPartsAvailability availability, IActorContext actor,
    IPartAttributeCheck partChecks) : IWorkOrderParts // Run 9 R6 (PEN-46): the part attribute hook at issue
{
    private const string LineEntity = "Part line";
    private const int DescriptionMax = 200;
    private const int ItemRefMax = 100;
    private const int UnitMax = 20;
    private const decimal QuantityMax = 99_999_999_999.999m; // numeric(14,3)
    private const decimal UnitCostMax = 999_999_999_999.99m; // numeric(14,2)
    private const int SuggestMin = 2;
    private const int SuggestTake = 10;

    private WorkAccess Access => orders.Access;

    public async Task<PartLinesView> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var lines = await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => l.WorkOrderId == w.Id).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
        var notice = lines.Any(l => l.PartId is not null) ? PartLineRules.StockNoticeCatalogue : PartLineRules.StockNotice;
        return new PartLinesView(await ViewsAsync(w, lines, ct), notice, PartLineRules.NotTracked);
    }

    public async Task<(PartLineView View, bool Replayed)> AddAsync(Guid workOrderId, AddPartLineRequest req, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.EnsureExecuteOrEditAsync(w, "You cannot list parts on work orders at this site.", ct);
        WorkOrderService.EnsureTakesExecutionData(w);
        PartRef? part = null;
        if (req.PartId is { } pid)
        {
            part = await catalogue.FindAsync(pid, ct) ?? throw new NotFoundException("Part");
            if (part.Status != "active") throw new CodedException(409, InventoryErrors.PartRetired, $"Part {part.PartNumber} is retired and cannot be added.");
            await EnsureSuitableAsync(w, part.Id, req.WorkOrderAssetId, ct);
            req = req with { Description = req.Description ?? part.Description, ItemRef = req.ItemRef ?? part.PartNumber, NonCatalogue = false };
            if (req.Quantity is { } q0 && decimal.Round(q0, 3) != q0) throw new ValidationException("quantity", "Use at most three decimal places on a work order line.");
        }

        var errors = new Dictionary<string, string[]>();
        var description = WorkOrderService.Clean(req.Description);
        if (description is null) errors["description"] = ["Describe the part."];
        else if (description.Length > DescriptionMax) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (!PartLineRules.QuantityValid(req.Quantity) || req.Quantity > QuantityMax) errors["quantity"] = ["Enter a quantity more than zero."];
        var unit = WorkOrderService.Clean(req.Unit);
        if (unit is { Length: > UnitMax }) errors["unit"] = [$"Keep the unit to {UnitMax} characters."];
        var itemRef = WorkOrderService.Clean(req.ItemRef);
        if (itemRef is { Length: > ItemRefMax }) errors["itemRef"] = [$"Keep the part reference to {ItemRefMax} characters."];
        if (req.UnitCostUsd is < 0 or > UnitCostMax) errors["unitCostUsd"] = ["The unit cost cannot be negative or that large."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (req.UnitCostUsd is not null)
        {
            await Access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot enter costs on work orders at this site.", ct);
        }

        if (req.WorkOrderAssetId is { } lineId && !await db.Set<WorkOrderAsset>().AnyAsync(l => l.Id == lineId && l.WorkOrderId == w.Id && l.RemovedAt == null, ct))
        {
            throw new ValidationException("workOrderAssetId", "Choose an asset of this work order.");
        }

        // Run 8 MR8-10: the same id with the same payload replays the original line; anything else is 422 (spec 2.5)
        if (req.Id is { } clientId && await db.Set<WorkOrderPartLine>().SingleOrDefaultAsync(l => l.Id == clientId, ct) is { } prior)
        {
            var same = prior.WorkOrderId == w.Id && prior.Description == description && prior.Quantity == req.Quantity
                       && prior.ItemRef == itemRef && prior.WorkOrderAssetId == req.WorkOrderAssetId
                       && (req.UnitCostUsd is null || prior.UnitCostUsd == req.UnitCostUsd) && (req.PartId is null || prior.PartId == req.PartId);
            if (same) return ((await ViewsAsync(w, [prior], ct))[0], true);
            throw ClientIds.Conflict("part line");
        }

        var nonCatalogue = part is null && (req.NonCatalogue ?? false);
        var unitCode = unit;
        if (part is not null)
        {
            var unitId = req.UnitId ?? part.BaseUnitId;
            unitCode = await UnitCodeAsync(part, unitId, ct);
            req = req with { UnitId = unitId };
        }

        var line = new WorkOrderPartLine
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w.Id, WorkOrderAssetId = req.WorkOrderAssetId, ItemRef = itemRef, Description = description!, Quantity = req.Quantity!.Value, Unit = unitCode,
            UnitCostUsd = part is null ? req.UnitCostUsd : null, NonCatalogue = nonCatalogue, ReviewFlag = PartLineRules.ReviewFlag(nonCatalogue), State = V.PartPlanned,
            Source = V.PartSourceEntered, EnteredBy = orders.Me, PartId = part?.Id, UnitId = req.UnitId, StoreroomId = req.StoreroomId,
            ReviewState = nonCatalogue ? "open" : "none",
        };
        db.Add(line);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("part line"); // Run 8 MR8-10: the same client id arrived twice at once
        }
        var warning = PartLineRules.SafetyWarningFor(line.ReviewFlag, w.SafetyFlag);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineAdded, ExecutionEntityTypes.PartLine, line.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, work_order_asset_id = line.WorkOrderAssetId, item_ref = line.ItemRef, description = line.Description,
                quantity = line.Quantity, unit = line.Unit, unit_cost_entered = line.UnitCostUsd is not null, non_catalogue = line.NonCatalogue,
                review_flag = line.ReviewFlag, state = line.State, source = line.Source, safety_flagged_order = w.SafetyFlag, warning,
            }, line.ReviewFlag ? "Not in any catalogue: flagged for review" : null, SiteId: w.SiteId), ct);
        log.LogInformation("Part line {LineId} added to work order {WorkOrderId} (review flag {ReviewFlag})", line.Id, w.Id, line.ReviewFlag);
        if (part is not null && req.Reserve == true) await ReserveCoreAsync(w, line, ct);
        return ((await ViewsAsync(w, [line], ct))[0], false);
    }

    public async Task<PartLineView> UpdateAsync(Guid workOrderId, Guid lineId, UpdatePartLineRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var line = await db.Set<WorkOrderPartLine>().SingleOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(LineEntity);
        await orders.EnsureExecuteOrEditAsync(w, "You cannot change parts on work orders at this site.", ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != line.RowVersion) throw new ConcurrencyException((await ViewsAsync(w, [line], ct))[0]);
        WorkOrderService.EnsureTakesExecutionData(w);
        var errors = new Dictionary<string, string[]>();
        var state = req.State?.Trim();
        if (state is not (V.PartPlanned or V.PartUsed)) errors["state"] = ["Choose planned or used."];
        if (line.PartId is not null && state != line.State)
        {
            throw new CodedException(409, InventoryErrors.PartlineInvalidTransition, "A catalogue part is reserved, issued or returned with its own actions, not marked used.");
        }
        if (req.Quantity is not null && (!PartLineRules.QuantityValid(req.Quantity) || req.Quantity > QuantityMax)) errors["quantity"] = ["Enter a quantity more than zero."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var old = new { state = line.State, quantity = line.Quantity };
        line.State = state!;
        if (req.Quantity is { } q) line.Quantity = q;
        if (old.state == line.State && old.quantity == line.Quantity) return (await ViewsAsync(w, [line], ct))[0];
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineUpdated, ExecutionEntityTypes.PartLine, line.Id, old,
            new { work_order_id = w.Id, number = w.Number, state = line.State, quantity = line.Quantity, description = line.Description }, SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    /// <summary>
    /// WOM-22-AC2: earlier descriptions of the organization's part lines that start with the typed text (case, trailing and
    /// doubled spaces ignored), one spelling per description (the most used), so a one-off part is reused rather than respelt.
    /// </summary>
    public async Task<IReadOnlyList<string>> SuggestAsync(Guid workOrderId, string? q, CancellationToken ct = default)
    {
        await orders.VisibleOrderAsync(workOrderId, ct);
        var typed = PartLineRules.NormalizeDescription(q);
        if (typed.Length < SuggestMin) return [];
        var first = typed.Split(' ')[0];
        var pattern = EscapeLike(first) + "%";
        var candidates = await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => EF.Functions.ILike(l.Description, pattern, "\\"))
            .GroupBy(l => l.Description).Select(g => new { Description = g.Key, Uses = g.Count() }).ToListAsync(ct);
        return [.. candidates.Where(c => PartLineRules.NormalizeDescription(c.Description).StartsWith(typed, StringComparison.Ordinal))
            .GroupBy(c => PartLineRules.NormalizeDescription(c.Description))
            .Select(g => g.OrderByDescending(c => c.Uses).ThenBy(c => c.Description, StringComparer.Ordinal).First())
            .OrderByDescending(c => c.Uses).ThenBy(c => c.Description, StringComparer.Ordinal)
            .Take(SuggestTake).Select(c => c.Description)];
    }

    /// <summary>R7a F129 seam; Run 5 R2: the line's reservations are released (order cancelled) in the caller's transaction.</summary>
    public async Task ReleaseAsync(WorkOrderPartLineSeam line, CancellationToken ct = default)
    {
        var n = await reservations.ReleaseForLineAsync(line.Id, ReservationReasons.OrderCancelled, ct);
        log.LogDebug("Part line {PartLineId} of work order {WorkOrderId} released ({Count} reservation(s))", line.Id, line.WorkOrderId, n);
    }

    /// <summary>The inventory seam (Run 5): the order's lines as entered.</summary>
    public async Task<IReadOnlyList<WorkOrderPartLineSeam>> LinesAsync(Guid workOrderId, CancellationToken ct = default) =>
        await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => l.WorkOrderId == workOrderId).OrderBy(l => l.CreatedAt)
            .Select(l => new WorkOrderPartLineSeam(l.Id, l.WorkOrderId, l.ItemRef, l.Description, l.Quantity, l.Unit, l.State, l.PartId, l.IssuedQuantity, l.ReturnedQuantity))
            .ToListAsync(ct);

    private async Task<List<PartLineView>> ViewsAsync(WorkOrder w, IReadOnlyList<WorkOrderPartLine> lines, CancellationToken ct)
    {
        if (lines.Count == 0) return [];
        var costs = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct);
        var names = await orders.NamesAsync(lines.Select(l => l.EnteredBy), ct);
        var info = await StockInfoAsync(w, lines, ct);
        return [.. lines.Select(l =>
        {
            var x = info[l.Id];
            if (l.PartId is not null)
            {
                var cost = costs ? l.LineCostUsd : null;
                return new PartLineView(l.Id, l.WorkOrderId, l.WorkOrderAssetId, l.ItemRef, l.Description, l.Quantity, l.Unit, l.NonCatalogue, l.ReviewFlag, l.State, l.Source,
                    x.Stock.Text, null, l.EnteredBy, names.GetValueOrDefault(l.EnteredBy), l.CreatedAt, l.RowVersion, costs ? l.UnitCostUsd : null, cost, costs ? PartLineRules.CostText(cost) : null,
                    l.PartId, x.PartNumber, x.ShortCode, x.Hazardous, x.SdsId, l.StoreroomId, l.BinId, x.Held, x.Backorder, l.IssuedQuantity, l.ReturnedQuantity, x.Stock,
                    x.Allowed, l.ReviewState);
            }

            var lineCost = PartLineRules.LineCost(l.Quantity, l.UnitCostUsd);
            return new PartLineView(l.Id, l.WorkOrderId, l.WorkOrderAssetId, l.ItemRef, l.Description, l.Quantity, l.Unit, l.NonCatalogue, l.ReviewFlag, l.State, l.Source,
                PartLineRules.NotTracked, PartLineRules.SafetyWarningFor(l.ReviewFlag, w.SafetyFlag), l.EnteredBy, names.GetValueOrDefault(l.EnteredBy), l.CreatedAt,
                l.RowVersion, costs ? l.UnitCostUsd : null, costs ? lineCost : null, costs ? PartLineRules.CostText(lineCost) : null,
                Stock: x.Stock, AllowedActions: x.Allowed, ReviewState: l.NonCatalogue && l.ReviewState == "none" ? "open" : l.ReviewState);
        })];
    }

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
}
