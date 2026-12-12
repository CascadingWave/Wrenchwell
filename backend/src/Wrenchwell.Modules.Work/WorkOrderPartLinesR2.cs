using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

public sealed record BomSuggestion(Guid PartId, string PartNumber, string Description, decimal Quantity, Guid AssetId, string AssetName);

/// <summary>
/// Run 5 R2 structured consumption of catalogue part lines (WOM-21, INV-15, INV-02, INV-03, INV-04; Functional Spec Inventory v1 section 9;
/// state table <see cref="PartLineStates"/>). Every stock change goes through IStockService in the request's transaction with its client
/// operation id; reservations through IStockReservations. A closed order answers 409 use_addendum, a cancelled or declined one 409 sealed
/// (EnsureTakesExecutionData, unchanged). The actions a line offers come from the server (AllowedActions), never re-derived by the client.
/// </summary>
public sealed partial class PartLineService
{
    public async Task<PartLineView> ReserveAsync(Guid workOrderId, Guid lineId, CancellationToken ct = default)
    {
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Planned, PartLineStates.Reserved], ct);
        await ReserveCoreAsync(w, line, ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    public async Task<PartLineView> UnreserveAsync(Guid workOrderId, Guid lineId, PartLineReasonRequest req, CancellationToken ct = default)
    {
        // Run 6 CO-R6-3 RF-D5: the line and its state are checked first (404, then 409) as in SubstituteAsync; only then the body.
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Reserved], ct);
        // review fix C4: no reason means the manual default; a given reason is stored as the release reason, so it must fit that column
        // (3 to 500 characters after trimming, M059) or the request answers 422 before anything changes (never a 500).
        // Run 6 CO-R6-3 RF-D6: the one code for the 3-500 character rule is reason_required (reason_invalid retired)
        var reason = string.IsNullOrWhiteSpace(req.ReasonCode) ? ReservationReasons.Manual : req.ReasonCode.Trim();
        if (reason.Length is < 3 or > 500)
            throw new CodedException(422, InventoryErrors.ReasonRequired, "The reason is 3 to 500 characters; leave it empty for a manual release.");
        await reservations.ReleaseForLineAsync(line.Id, reason, ct);
        line.State = PartLineStates.Planned;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineUpdated, ExecutionEntityTypes.PartLine, line.Id, new { state = PartLineStates.Reserved },
            new { work_order_id = w.Id, number = w.Number, state = line.State, unreserved = true }, reason, SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    public async Task<PartLineView> NotUsedAsync(Guid workOrderId, Guid lineId, PartLineReasonRequest req, CancellationToken ct = default)
    {
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Planned, PartLineStates.Reserved], ct);
        var before = line.State;
        await reservations.ReleaseForLineAsync(line.Id, ReservationReasons.NotUsed, ct);
        line.State = PartLineStates.NotUsed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineReleased, ExecutionEntityTypes.PartLine, line.Id, new { state = before },
            new { work_order_id = w.Id, number = w.Number, state = line.State }, req.ReasonCode ?? "Not used", SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    public async Task<PartLineView> IssueAsync(Guid workOrderId, Guid lineId, IssuePartLineRequest req, CancellationToken ct = default)
    {
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Planned, PartLineStates.Reserved, PartLineStates.Issued], ct);
        if (req.BinId is not { } binId) throw new ValidationException("binId", "Choose the bin the part comes from.");
        if (req.Quantity is not > 0) throw new CodedException(422, InventoryErrors.QuantityNotPositive, "Enter a quantity greater than zero.");
        var partId = line.PartId!.Value;
        await EnsureSuitableAsync(w, partId, line.WorkOrderAssetId, ct);
        var lineBase = await ToBaseAsync(partId, line.UnitId, line.Quantity, ct);
        var issueBase = await ToBaseAsync(partId, req.UnitId, req.Quantity.Value, ct);
        if (line.IssuedQuantity + issueBase > lineBase)
            throw new CodedException(422, InventoryErrors.QuantityExceedsLine, "This is more than the line asks for; change the line quantity first.",
                new Dictionary<string, object?> { ["lineQuantity"] = lineBase, ["issued"] = line.IssuedQuantity });
        await EnsureBinAtOrderSiteAsync(w, binId, ct); // Gate 4 CSE-R5-16 (K251)
        // Gate 4 review R5: while the line holds an active reservation in another storeroom, an issue from this storeroom would fulfil the
        // reservation there while the stock leaves here; the user unreserves first (409 reserved_in_other_storeroom)
        var binRoom = await db.Set<StockLocation>().AsNoTracking().Where(l => l.Id == binId).Select(l => l.ParentId).FirstOrDefaultAsync(ct);
        if (binRoom is { } room && await db.Set<StockReservation>().AsNoTracking().AnyAsync(r => r.WorkOrderPartLineId == line.Id
                && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged) && r.StoreroomId != room, ct))
            throw new CodedException(409, InventoryR4Errors.ReservedInOtherStoreroom,
                "This line holds a reservation in another storeroom. Issue from that storeroom, or unreserve the line first.");
        // Run 9 R6 (PEN-46-AC1, AC3): the part check warns before any movement (a reason is required to go ahead); the targets are the line's
        // own asset, or every asset line of the order
        var checkContext = new PartCheckContext(R6Values.EventIssue, R6Values.MovementIssue, w.SiteId, w.Id);
        var targets = await LineAssetAsync(line, ct) is { } own ? [own]
            : await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == w.Id && a.RemovedAt == null).Select(a => a.AssetId).ToListAsync(ct);
        var warnings = await partChecks.EvaluateAsync(checkContext, [.. targets.Select(t => new PartCheckItem(partId, R6Values.AppliesAsset, t))], req.WarningReason, ct);
        var result = await stock.PostAsync(new StockPost(LedgerKinds.Issue, partId, binId, req.Quantity.Value, req.UnitId, LedgerSources.WorkOrderPartLine, line.Id,
            WorkOrderId: w.Id, AssetId: await LineAssetAsync(line, ct), OverrideReason: req.Override is null ? null : req.Override.Reason ?? string.Empty,
            ReservationLineId: line.Id), OperationKey(), 1, ct);
        var issued = -result.QuantityBase;
        await reservations.FulfilAsync(line.Id, issued, ct);
        var unitCost = await db.Set<StockTransaction>().Where(t => t.Id == result.Id).Select(t => t.UnitCostUsd).SingleAsync(ct);
        var before = new { state = line.State, issued = line.IssuedQuantity };
        line.IssuedQuantity += issued;
        line.BinId = binId;
        line.IssueTransactionId = result.Id;
        line.State = PartLineStates.Issued;
        if (unitCost is { } c)
        {
            var add = StockMath.LineCostUsd(issued, c);
            line.LineCostUsd = line.LineCostUsd is { } prev ? prev + add : add; // never a "?? 0" fallback on a cost (WOM21_AC3)
            line.UnitCostUsd = StockMath.RoundHalfAway(c, StockMath.MoneyScale); // D6: the issue writes the line's unit cost (numeric(14,2) column; the ledger keeps 4 decimals)
        }
        line.ReserveRequested = false;
        await db.SaveChangesAsync(ct);
        await partChecks.RecordAsync(checkContext, warnings, req.WarningReason, ct); // Run 9 R6 (PEN-46-AC1, AC6): the acknowledged warnings, same transaction
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineIssued, ExecutionEntityTypes.PartLine, line.Id, before,
            new { work_order_id = w.Id, number = w.Number, state = line.State, issued = line.IssuedQuantity, bin_id = binId, transaction_id = result.Id, negative_override = result.NegativeOverride },
            SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    public async Task<PartLineView> ReturnAsync(Guid workOrderId, Guid lineId, ReturnPartLineRequest req, CancellationToken ct = default)
    {
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Issued], ct, allowCancelled: true);
        if (req.Quantity is not > 0) throw new CodedException(422, InventoryErrors.QuantityNotPositive, "Enter a quantity greater than zero.");
        var partId = line.PartId!.Value;
        var qty = await ToBaseAsync(partId, null, req.Quantity.Value, ct);
        if (qty > line.IssuedQuantity - line.ReturnedQuantity)
            throw new CodedException(422, InventoryErrors.ReturnExceedsIssued, "You can return at most what was issued and not yet returned.",
                new Dictionary<string, object?> { ["returnable"] = line.IssuedQuantity - line.ReturnedQuantity });
        var scrap = string.Equals(req.Mode, "scrap", StringComparison.Ordinal);
        if (!scrap && !string.Equals(req.Mode ?? "restock", "restock", StringComparison.Ordinal)) throw new ValidationException("mode", "Choose Return to stock or Scrap.");
        if (scrap && req.ReasonCodeId is null && string.IsNullOrWhiteSpace(req.ReasonText))
            throw new CodedException(422, InventoryErrors.ReasonRequired, "Choose why the part is scrapped.");
        var binId = req.BinId ?? line.BinId ?? throw new ValidationException("binId", "Choose the bin the part goes back to.");
        await EnsureBinAtOrderSiteAsync(w, binId, ct); // Gate 4 CSE-R5-16 (K251)
        var key = OperationKey();
        // review fix C6: the return is credited at the line's weighted average issued cost (line cost / quantity still issued), not at the
        // last issue's cost, so the line cost and the stock value move by the same amount whatever the issue history
        var outstanding = line.IssuedQuantity - line.ReturnedQuantity;
        decimal? averageCost = line.LineCostUsd is { } issuedCost && outstanding > 0 ? StockMath.RoundHalfAway(issuedCost / outstanding, StockMath.UnitCostScale) : null;
        var back = await stock.PostAsync(new StockPost(LedgerKinds.Return, partId, binId, qty, null, LedgerSources.WorkOrderPartLine, line.Id, WorkOrderId: w.Id,
            ReturnOfTransactionId: line.IssueTransactionId, ReasonCodeId: req.ReasonCodeId, ReasonText: req.ReasonText, UnitCostUsd: averageCost), key, 1, ct);
        // Run 6 CO-R6-1 (K272): the scrap leg is booked at the same issued cost as the return row; the ledger restores the average
        if (scrap)
            await stock.PostAsync(new StockPost(LedgerKinds.Scrap, partId, binId, qty, null, LedgerSources.WorkOrderPartLine, line.Id, WorkOrderId: w.Id,
                ReasonCodeId: req.ReasonCodeId, ReasonText: req.ReasonText, UnitCostUsd: averageCost), key, 2, ct);
        var cost = await db.Set<StockTransaction>().Where(t => t.Id == back.Id).Select(t => t.UnitCostUsd).SingleAsync(ct);
        var before = new { state = line.State, returned = line.ReturnedQuantity };
        line.ReturnedQuantity += qty;
        if (cost is { } c && line.LineCostUsd is { } lc) line.LineCostUsd = Math.Max(0m, lc - StockMath.LineCostUsd(qty, c));
        if (line.LineCostUsd is not null && line.ReturnedQuantity >= line.IssuedQuantity) line.LineCostUsd = 0m; // everything back: no rounding residue stays on the line
        if (line.ReturnedQuantity >= line.IssuedQuantity) line.State = PartLineStates.Returned;
        await db.SaveChangesAsync(ct);
        // Gate 4 review R1: a fully returned line needs nothing more; any reservation remainder it still holds ends (audited per reservation)
        if (line.State == PartLineStates.Returned) await reservations.ReleaseForLineAsync(line.Id, ReservationReasons.NotUsed, ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineReturned, ExecutionEntityTypes.PartLine, line.Id, before,
            new { work_order_id = w.Id, number = w.Number, state = line.State, returned = line.ReturnedQuantity, mode = scrap ? "scrap" : "restock", bin_id = binId },
            req.ReasonText, SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    public async Task<PartLineView> SubstituteAsync(Guid workOrderId, Guid lineId, SubstitutePartLineRequest req, CancellationToken ct = default)
    {
        var (w, line) = await CatalogueLineAsync(workOrderId, lineId, [PartLineStates.Planned, PartLineStates.Reserved], ct);
        if (req.PartId is not { } newPartId) throw new ValidationException("partId", "Choose the alternate part.");
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new CodedException(422, InventoryErrors.ReasonRequired, "Give the reason for the substitution (3 to 500 characters).");
        var oldPartId = line.PartId!.Value;
        var newPart = await catalogue.FindAsync(newPartId, ct) ?? throw new NotFoundException("Part");
        if (newPart.Status != "active") throw new CodedException(409, InventoryErrors.PartRetired, $"Part {newPart.PartNumber} is retired.");
        var (exists, approved) = await partRules.AlternateAsync(oldPartId, newPartId, ct);
        if (!exists) throw new CodedException(409, InventoryErrors.AlternateNotApproved, "This part is not an alternate of the line's part.");
        if (!approved && !await Access.HasForSiteAsync(Areas.Inventory, Actions.Override, w.SiteId, ct))
            throw new CodedException(409, InventoryErrors.AlternateNotApproved, "Needs approval: this alternate is not approved; a person with the override permission must substitute it.");
        await EnsureSuitableAsync(w, newPartId, line.WorkOrderAssetId, ct);
        // Gate 4 review R2: the line quantity is carried over exactly into the new part's base unit (through the old part's base quantity);
        // an inexact or missing conversion is refused (422), nothing changes
        var newQuantity = await SubstituteQuantityAsync(oldPartId, line.UnitId, line.Quantity, newPart, ct);
        var before = new { part_id = oldPartId, state = line.State, quantity = line.Quantity, unit = line.Unit }; // Gate 4 review R3: captured before the release
        await reservations.ReleaseForLineAsync(line.Id, ReservationReasons.Substituted, ct);
        line.SubstitutedForPartId ??= oldPartId;
        line.PartId = newPartId;
        line.ItemRef = newPart.PartNumber;
        line.Description = newPart.Description;
        line.UnitId = newPart.BaseUnitId;
        line.Unit = await UnitCodeAsync(newPart, newPart.BaseUnitId, ct);
        line.Quantity = newQuantity;
        line.State = PartLineStates.Planned;
        line.SubstitutionReason = reason;
        if (!approved)
        {
            line.SubstitutionApprovedBy = orders.Me;
            line.SubstitutionApprovedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineSubstituted, ExecutionEntityTypes.PartLine, line.Id, before,
            new { work_order_id = w.Id, number = w.Number, part_id = newPartId, part_number = newPart.PartNumber, approved_alternate = approved, quantity = line.Quantity, unit = line.Unit },
            reason, SiteId: w.SiteId), ct);
        if (!approved)
            await audit.WriteAsync(new AuditEntry(InventoryEvents.StockSubstituted, ExecutionEntityTypes.PartLine, line.Id, new { part_id = oldPartId },
                new { part_id = newPartId, work_order_id = w.Id, under_override = true }, reason, SiteId: w.SiteId), ct);
        return (await ViewsAsync(w, [line], ct))[0];
    }

    /// <summary>INV-06 "Parts for this asset": BOM lines of the order's assets that are linked to catalogue parts.</summary>
    public async Task<IReadOnlyList<BomSuggestion>> BomSuggestionsAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        return await (from oa in db.Set<WorkOrderAsset>().Where(a => a.WorkOrderId == w.Id && a.RemovedAt == null)
                      join a in db.Set<Asset>() on oa.AssetId equals a.Id
                      join b in db.Set<AssetBomLine>() on a.Id equals b.AssetId
                      join p in db.Set<Part>() on b.PartId equals p.Id
                      where p.Status == "active"
                      orderby a.Name, p.PartNumberKey
                      select new BomSuggestion(p.Id, p.PartNumber, p.Description, b.Quantity, a.Id, a.Name)).ToListAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<(WorkOrder W, WorkOrderPartLine Line)> CatalogueLineAsync(Guid workOrderId, Guid lineId, string[] from, CancellationToken ct, bool allowCancelled = false)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var line = await db.Set<WorkOrderPartLine>().SingleOrDefaultAsync(l => l.Id == lineId && l.WorkOrderId == w.Id, ct) ?? throw new NotFoundException("Part line");
        await orders.EnsureExecuteOrEditAsync(w, "You cannot change parts on work orders at this site.", ct);
        // K206 (revised): unused issued parts of a cancelled or declined order may still come back to stock; a closed order takes an addendum
        if (!(allowCancelled && w.Status is S.Cancelled or S.Declined)) WorkOrderService.EnsureTakesExecutionData(w);
        if (line.PartId is null) throw new CodedException(409, InventoryErrors.PartlineInvalidTransition, "This line is not a catalogue part; it is kept for the record.");
        if (!from.Contains(line.State))
            throw new CodedException(409, InventoryErrors.PartlineInvalidTransition, $"The line is {line.State}; this action is not possible now.",
                new Dictionary<string, object?> { ["allowed"] = (await StockInfoAsync(w, [line], ct))[line.Id].Allowed });
        return (w, line);
    }

    internal async Task ReserveCoreAsync(WorkOrder w, WorkOrderPartLine line, CancellationToken ct)
    {
        await EnsureSuitableAsync(w, line.PartId!.Value, line.WorkOrderAssetId, ct);
        var before = line.State;
        var outcome = await reservations.ReserveForLineAsync(line.Id, ct);
        await db.Entry(line).ReloadAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineReserved, ExecutionEntityTypes.PartLine, line.Id, new { state = before },
            new { work_order_id = w.Id, number = w.Number, state = line.State, reserved = outcome.ReservedBase, backorder = outcome.BackorderBase, held = outcome.HeldBase },
            SiteId: w.SiteId), ct);
    }

    private async Task EnsureSuitableAsync(WorkOrder w, Guid partId, Guid? workOrderAssetId, CancellationToken ct)
    {
        var assets = await (from oa in db.Set<WorkOrderAsset>().Where(a => a.WorkOrderId == w.Id && a.RemovedAt == null && (workOrderAssetId == null || a.Id == workOrderAssetId))
                            join a in db.Set<Asset>() on oa.AssetId equals a.Id
                            select new { a.AssetClassId, a.Name }).ToListAsync(ct);
        var refusal = await partRules.SuitabilityRefusalAsync(partId, assets.Select(a => (a.AssetClassId, a.Name)).ToList(), ct);
        if (refusal is not null) throw new CodedException(422, InventoryErrors.PartNotSuitable, refusal);
    }

    private async Task<Guid?> LineAssetAsync(WorkOrderPartLine line, CancellationToken ct) =>
        line.WorkOrderAssetId is { } id ? await db.Set<WorkOrderAsset>().Where(a => a.Id == id).Select(a => (Guid?)a.AssetId).SingleOrDefaultAsync(ct) : null;

    private async Task<string> UnitCodeAsync(PartRef part, Guid unitId, CancellationToken ct)
    {
        if (unitId != part.BaseUnitId && !await db.Set<PartUomConversion>().AnyAsync(c => c.PartId == part.Id && c.UnitId == unitId && c.RetiredAt == null, ct))
            throw new CodedException(422, InventoryErrors.UnitNotAllowedForPart, "This unit has no conversion for the part.");
        var code = await db.Set<UnitOfMeasure>().Where(u => u.Id == unitId).Select(u => u.Code).SingleAsync(ct);
        return code.Length > 20 ? code[..20] : code;
    }

    /// <summary>
    /// Gate 4 review R2: the substitute's quantity in its own base unit. Old line quantity -> old part base quantity (exact) -> the new part's
    /// base unit: the same unit as is, else through the new part's live conversion of the old base unit. Exact only (allow_inexact false,
    /// as every line conversion here); 422 unit_not_allowed_for_part / conversion_not_exact / scale_exceeded otherwise.
    /// </summary>
    private async Task<decimal> SubstituteQuantityAsync(Guid oldPartId, Guid? unitId, decimal quantity, PartRef newPart, CancellationToken ct)
    {
        var oldBase = await ToBaseAsync(oldPartId, unitId, quantity, ct);
        var oldBaseUnit = await db.Set<Part>().AsNoTracking().Where(p => p.Id == oldPartId).Select(p => p.BaseUnitId).FirstAsync(ct);
        var scale = await db.Set<UnitOfMeasure>().AsNoTracking().Where(u => u.Id == newPart.BaseUnitId).Select(u => (int)u.Scale).FirstAsync(ct);
        if (oldBaseUnit == newPart.BaseUnitId)
        {
            if (!StockMath.FitsScale(oldBase, scale)) throw new CodedException(422, InventoryErrors.ScaleExceeded, $"The unit of part {newPart.PartNumber} takes at most {scale} decimals.");
            return oldBase;
        }

        var conv = await db.Set<PartUomConversion>().AsNoTracking().FirstOrDefaultAsync(c => c.PartId == newPart.Id && c.UnitId == oldBaseUnit && c.RetiredAt == null, ct)
                   ?? throw new CodedException(422, InventoryErrors.UnitNotAllowedForPart,
                       $"Part {newPart.PartNumber} has no conversion for the unit of the planned part; add that conversion to the alternate part first.");
        return StockMath.ToBase(oldBase, conv.FactorToBase, scale, allowInexact: false);
    }

    private async Task<decimal> ToBaseAsync(Guid partId, Guid? unitId, decimal quantity, CancellationToken ct)
    {
        var baseUnit = await db.Set<Part>().Where(p => p.Id == partId).Select(p => p.BaseUnitId).SingleAsync(ct);
        if (unitId is null || unitId == baseUnit) return quantity;
        var conv = await db.Set<PartUomConversion>().SingleOrDefaultAsync(c => c.PartId == partId && c.UnitId == unitId && c.RetiredAt == null, ct)
                   ?? throw new CodedException(422, InventoryErrors.UnitNotAllowedForPart, "This unit has no conversion for the part.");
        var scale = await db.Set<UnitOfMeasure>().Where(u => u.Id == baseUnit).Select(u => (int)u.Scale).SingleAsync(ct);
        return StockMath.ToBase(quantity, conv.FactorToBase, scale, allowInexact: false);
    }

    /// <summary>
    /// Gate 4 CSE-R5-16 (K251): a part is issued from (and returned to) a storeroom at the work order's site only; another site's bin answers
    /// 409 storeroom_other_site (moving stock between sites is a transfer). A bin at a site the caller cannot see answers 404 like a missing one.
    /// </summary>
    private async Task EnsureBinAtOrderSiteAsync(WorkOrder w, Guid binId, CancellationToken ct)
    {
        var binSite = await db.Set<StockLocation>().AsNoTracking().Where(l => l.Id == binId).Select(l => (Guid?)l.SiteId).FirstOrDefaultAsync(ct);
        if (binSite is not { } site || site == w.SiteId) return; // a missing bin is the ledger's 404
        if (!await Access.HasForSiteAsync(Areas.Inventory, Actions.View, site, ct)) throw new NotFoundException("Bin");
        throw new CodedException(409, InventoryR4Errors.StoreroomOtherSite, "This bin is in a storeroom of another site; use a storeroom at the work order's site, or transfer the stock first.");
    }

    private string OperationKey() => actor.ClientOperationKey
        ?? throw new CodedException(400, InventoryErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");

    private sealed record LineStock(string? PartNumber, string? ShortCode, bool Hazardous, Guid? SdsId, decimal Held, decimal Backorder, PartLineAvailability Stock,
        IReadOnlyList<string> Allowed);

    private async Task<Dictionary<Guid, LineStock>> StockInfoAsync(WorkOrder w, IReadOnlyList<WorkOrderPartLine> lines, CancellationToken ct)
    {
        var takesData = !S.IsSealed(w.Status);
        var returnOnly = w.Status is S.Cancelled or S.Declined; // K206: only Return stays open on a cancelled or declined order
        var mayAct = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct) || await Access.HasForSiteAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, ct);
        var partIds = lines.Where(l => l.PartId is not null).Select(l => l.PartId!.Value).Distinct().ToList();
        var avail = partIds.Count == 0 ? [] : (await availability.ForPartsAsync(w.SiteId, partIds, ct)).ToDictionary(a => a.PartId);
        var result = new Dictionary<Guid, LineStock>();
        foreach (var l in lines)
        {
            if (l.PartId is not { } pid)
            {
                result[l.Id] = new LineStock(null, null, false, null, 0m, 0m, new PartLineAvailability("not_tracked", null, null, "Not checked"),
                    PartLineStates.Allowed(l.State, false, takesData, mayAct, false));
                continue;
            }

            var part = await catalogue.FindAsync(pid, ct);
            var (hazardous, sds) = await partRules.HazardAsync(pid, ct);
            var held = await reservations.HeldForLineAsync(l.Id, ct);
            var lineBase = await ToBaseAsync(pid, l.UnitId, l.Quantity, ct);
            var need = Math.Max(0m, lineBase - l.IssuedQuantity - held);
            var a = avail.GetValueOrDefault(pid)?.Available ?? 0m;
            PartLineAvailability stockState = l.State switch
            {
                // Run 6 CO-R6-2 C2: a direct-purchase line was bought for this order; it never draws on stock and is never short
                _ when l.Source == Run5InventoryValues.PartSourceDirect => new("issued", null, null, "Bought for this order"),
                PartLineStates.Issued or PartLineStates.Returned when need <= 0 => new("issued", a, null, "Issued"),
                PartLineStates.NotUsed => new("not_used", null, null, "Not used"),
                _ when need <= 0 => new("reserved", a, null, "Reserved"),
                _ when a >= need => new("available", a, null, "Available " + N(a)),
                _ => new("short", a, need - Math.Max(0m, a), "Short " + N(need - Math.Max(0m, a))),
            };
            stockState = stockState with { OnOrderExpected = avail.GetValueOrDefault(pid)?.OnOrderExpected }; // Run 5 R4 (K237): the expected date of what is on order
            var allowed = returnOnly
                ? (mayAct && l.State == PartLineStates.Issued && l.IssuedQuantity > l.ReturnedQuantity ? [PartLineStates.ActReturn] : [])
                : PartLineStates.Allowed(l.State, true, takesData, mayAct, l.IssuedQuantity >= lineBase);
            result[l.Id] = new LineStock(part?.PartNumber, part?.ShortCode, hazardous, sds, held, l.ReserveRequested ? need : 0m, stockState, allowed);
        }

        return result;
    }

    private static string N(decimal d) => d.ToString("0.####", CultureInfo.InvariantCulture);
}
