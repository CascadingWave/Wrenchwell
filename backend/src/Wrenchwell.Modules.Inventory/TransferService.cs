using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>A transfer line as entered: quantity in the part's base unit. <see cref="LineId"/> names a saved line of the draft.</summary>
public sealed record TransferLineBody(Guid? LineId, Guid PartId, Guid FromBinId, Guid ToBinId, decimal Quantity);

public sealed record TransferBody(Guid FromStoreroomId, Guid ToStoreroomId, string? Reference, string? Note, IReadOnlyList<TransferLineBody>? Lines, int? RowVersion);

public sealed record ReceiveLineBody(Guid LineId, decimal QuantityReceived, Guid? ShortfallReasonCodeId);

public sealed record ReceiveBody(IReadOnlyList<ReceiveLineBody>? Lines, string? WarningReason = null); // Run 9 R6 (PEN-46-AC2): the part check reason

public sealed record CancelTransferBody(string? Reason);

public sealed record TransferLineView(Guid Id, Guid PartId, string PartNumber, string Description, string UnitCode, Guid FromBinId, string FromBinCode, Guid ToBinId,
    string ToBinCode, decimal QuantityShipped, decimal? QuantityReceived, decimal? Shortfall, Guid? ShortfallReasonCodeId, string? ShortfallReason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCostUsd);

public sealed record TransferView(Guid Id, string Number, string State, Guid FromStoreroomId, string FromStoreroomCode, Guid ToStoreroomId, string ToStoreroomCode,
    Guid FromSiteId, Guid ToSiteId, string? Reference, string? Note, DateTimeOffset CreatedAt, string? CreatedByName, DateTimeOffset? ShippedAt, string? ShippedByName,
    DateTimeOffset? ReceivedAt, string? ReceivedByName, DateTimeOffset? CancelledAt, string? CancelledByName, string? CancelReason, bool Aged,
    IReadOnlyList<TransferLineView> Lines, IReadOnlyList<string> AllowedActions, string? ReceiveBlockedReason, int RowVersion);

public sealed record TransferListRow(Guid Id, string Number, string State, Guid FromStoreroomId, string FromStoreroomCode, Guid ToStoreroomId, string ToStoreroomCode,
    Guid FromSiteId, Guid ToSiteId, int LineCount, string? Reference, DateTimeOffset CreatedAt, DateTimeOffset? ShippedAt, bool Aged);

/// <summary>Transfer lifecycle (Functional Spec Inventory v1 section 10, TR1-TR6; Addendum D13; Gate 3 F-16 refined).</summary>
public static class TransferStates
{
    public const string Draft = "draft";
    public const string InTransit = "in_transit";
    public const string Received = "received";
    public const string Cancelled = "cancelled";
    public const string Edit = "edit";
    public const string Ship = "ship";
    public const string Receive = "receive";
    public const string Cancel = "cancel";

    public static readonly IReadOnlyList<PartTransitionRow> Rows =
    [
        new("TR1", "create", [], Draft, "inventory.transfer at the source site; both storerooms active", InventoryEvents.TransferCreated),
        new("TR2", Edit, [Draft], Draft, "inventory.transfer at the source site", "none (row_version)"),
        new("TR3", Ship, [Draft], InTransit, "inventory.transfer at the source site; bin on hand and available cover each line", InventoryEvents.TransferShipped),
        new("TR4", Receive, [InTransit], Received, "inventory.transfer at the destination site and at the source when cross-site (RS6); a shortfall needs a reason and inventory.adjust at the destination", InventoryEvents.TransferReceived),
        new("TR5", Cancel, [Draft], Cancelled, "the creator or inventory.transfer at the source site", InventoryEvents.TransferCancelled),
        new("TR6", Cancel, [InTransit], Cancelled, "inventory.transfer at the source site; reason; compensating adjust rows", InventoryEvents.TransferCancelled),
    ];
}

/// <summary>
/// Stock transfers between storerooms (INV-13; spec section 10; build contract r2_design.md section 7). Ship posts one transfer_out per
/// line through the ledger (operation key seq = line order); receive posts transfer_in for the RECEIVED quantity only (F-16 refined: a
/// shortfall never landed, so nothing is posted for it at the destination; it is recorded on the line with its reason and in the
/// inventory.transfer.received payload as a loss); cancelling in transit posts a compensating adjust per shipped line at the source with
/// reverses_transaction_id = the transfer_out row (inventory.stock.reversed, written by the ledger). Ship, receive and cancel take the
/// storeroom advisory lock (the key the storeroom close uses) of both storerooms in ascending id before any ledger lock.
/// A transfer is visible with inventory.view at either end; 404 otherwise. No delete: a saved line stays; the draft is cancelled instead.
/// </summary>
public sealed class TransferService(AppDbContext db, InventoryAccess access, StockLedger ledger, IAuditWriter audit, INumberingService numbering, RuleLookup rules,
    IClock clock, IPartAttributeCheck partChecks)
{
    public const string EntityType = "stock_transfer";
    private const string Entity = "Transfer";
    public const string NeedsDestination = "Needs transfer permission at the destination site";
    public const string NeedsBothSites = "Needs transfer permission at both sites";

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<TransferListRow>> ListAsync(string? state, Guid? siteId, Guid? partId, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = from t in db.Set<StockTransfer>().AsNoTracking()
                join f in db.Set<StockLocation>() on t.FromStoreroomId equals f.Id
                join d in db.Set<StockLocation>() on t.ToStoreroomId equals d.Id
                select new { t, FromCode = f.Code, ToCode = d.Code };
        if (sites is not null) q = q.Where(x => sites.Contains(x.t.FromSiteId) || sites.Contains(x.t.ToSiteId));
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.t.State == state);
        if (siteId is { } s) q = q.Where(x => x.t.FromSiteId == s || x.t.ToSiteId == s);
        if (partId is { } p) q = q.Where(x => db.Set<StockTransferLine>().Any(l => l.TransferId == x.t.Id && l.RemovedAt == null && l.PartId == p));
        var rows = await q.OrderByDescending(x => x.t.CreatedAt).ThenByDescending(x => x.t.Id).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.t.Id).ToList();
        var counts = await db.Set<StockTransferLine>().Where(l => ids.Contains(l.TransferId) && l.RemovedAt == null).GroupBy(l => l.TransferId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var agedBefore = await AgedBeforeAsync(ct);
        return rows.Select(r => new TransferListRow(r.t.Id, r.t.Number, r.t.State, r.t.FromStoreroomId, r.FromCode, r.t.ToStoreroomId, r.ToCode, r.t.FromSiteId,
            r.t.ToSiteId, counts.GetValueOrDefault(r.t.Id), r.t.Reference, r.t.CreatedAt, r.t.ShippedAt, IsAged(r.t, agedBefore))).ToList();
    }

    public async Task<TransferView> GetAsync(Guid id, CancellationToken ct) => await ViewAsync(await VisibleAsync(id, ct), ct);

    /// <summary>
    /// In transit per part and DESTINATION storeroom (spec 7.2): shipped - received of the lines of transfers still in transit. Not site
    /// filtered: the caller (PartService) limits the storerooms to the ones it shows.
    /// </summary>
    internal Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> InTransitAsync(IReadOnlyCollection<Guid> partIds,
        IReadOnlyCollection<Guid>? storeroomIds = null, CancellationToken ct = default) => InTransit.ByPartAndRoomAsync(db, partIds, storeroomIds, ct);

    // ------------------------------------------------------------------ TR1 create, TR2 edit

    public async Task<TransferView> CreateAsync(TransferBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (from, to) = await StoreroomsAsync(body.FromStoreroomId, body.ToStoreroomId, ct);
        await access.EnsureAsync(Actions.Transfer, from.SiteId, "Storeroom", "You cannot transfer stock out of this site.", ct);
        var (reference, note) = Texts(body);
        var t = new StockTransfer
        {
            OrgId = org, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.Transfer, null, ct), FromStoreroomId = from.Id, ToStoreroomId = to.Id,
            FromSiteId = from.SiteId, ToSiteId = to.SiteId, State = TransferStates.Draft, Reference = reference, Note = note,
        };
        db.Add(t);
        await db.SaveChangesAsync(ct);
        var lines = await ApplyLinesAsync(t, [], body.Lines ?? [], ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.TransferCreated, EntityType, t.Id, null,
            new { number = t.Number, fromStoreroomId = from.Id, fromStoreroom = from.Code, toStoreroomId = to.Id, toStoreroom = to.Code, t.Reference, lines = LinePayload(lines) },
            null, from.SiteId), ct);
        return await ViewAsync(t, ct);
    }

    public async Task<TransferView> EditAsync(Guid id, TransferBody body, CancellationToken ct)
    {
        var t = await VisibleAsync(id, ct);
        await access.EnsureAsync(Actions.Transfer, t.FromSiteId, Entity, "You cannot change transfers out of this site.", ct);
        if (t.State != TransferStates.Draft) throw Invalid(t, TransferStates.Edit);
        if (body.RowVersion is { } rv && rv != t.RowVersion) throw new ConcurrencyException(await ViewAsync(t, ct));
        if (body.FromStoreroomId != t.FromStoreroomId) throw new ValidationException("fromStoreroomId", "The source storeroom of a saved transfer cannot change; cancel it and start a new one.");
        var existing = await db.Set<StockTransferLine>().Where(l => l.TransferId == t.Id && l.RemovedAt == null).ToListAsync(ct);
        if (body.ToStoreroomId != t.ToStoreroomId)
        {
            var (_, to) = await StoreroomsAsync(t.FromStoreroomId, body.ToStoreroomId, ct);
            t.ToStoreroomId = to.Id;
            t.ToSiteId = to.SiteId;
        }

        (t.Reference, t.Note) = Texts(body);
        await db.SaveChangesAsync(ct);
        await ApplyLinesAsync(t, existing, body.Lines ?? [], ct);
        return await ViewAsync(t, ct); // TR2: no event; row_version records the change
    }

    // ------------------------------------------------------------------ TR3 ship

    public async Task<TransferView> ShipAsync(Guid id, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var t = await VisibleAsync(id, ct);
        await access.EnsureAsync(Actions.Transfer, t.FromSiteId, Entity, "You cannot ship transfers out of this site.", ct);
        if (t.State != TransferStates.Draft) throw Invalid(t, TransferStates.Ship);
        var lines = await LinesAsync(t.Id, ct);
        if (lines.Count == 0) throw new CodedException(409, InventoryErrors.TransferEmpty, "Add at least one line before shipping.");
        var key = OperationKey();
        await LockStoreroomsAsync(org, t, ct);

        // spec TR3: the storeroom's available (on hand - active reservations) must cover the shipped quantity, not only the bin
        foreach (var g in lines.GroupBy(l => l.PartId))
        {
            var bins = await (from b in db.Set<StockBalance>().Where(b => b.PartId == g.Key)
                              join l in db.Set<StockLocation>() on b.BinId equals l.Id
                              where l.ParentId == t.FromStoreroomId
                              select new { b.BinId, b.OnHand }).ToListAsync(ct);
            var binsCover = g.All(l => (bins.FirstOrDefault(b => b.BinId == l.FromBinId)?.OnHand ?? 0m) >= l.QuantityShipped);
            if (!binsCover) continue; // the ledger refuses with insufficient_stock and the bin quantities
            var held = await db.Set<StockReservation>()
                .Where(r => r.PartId == g.Key && r.StoreroomId == t.FromStoreroomId && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
                .ToListAsync(ct);
            var available = bins.Sum(b => b.OnHand) - held.Sum(r => r.Quantity - r.FulfilledQuantity);
            if (available < g.Sum(l => l.QuantityShipped))
            {
                var lineIds = held.Where(r => r.WorkOrderPartLineId != null).Select(r => r.WorkOrderPartLineId!.Value).Distinct().ToList();
                var orders = await db.Set<WorkOrderPartLine>().Where(l => lineIds.Contains(l.Id)).Select(l => l.WorkOrderId).Distinct().CountAsync(ct);
                var number = await db.Set<Part>().Where(p => p.Id == g.Key).Select(p => p.PartNumber).SingleAsync(ct);
                throw new CodedException(409, InventoryErrors.ReservedForOtherOrders,
                    $"Part {number} is reserved for other work orders in this storeroom; {Math.Max(0m, available).ToString(System.Globalization.CultureInfo.InvariantCulture)} available.",
                    new Dictionary<string, object?> { ["otherOrders"] = orders, ["available"] = Math.Max(0m, available) });
            }
        }

        var seq = 0;
        foreach (var l in lines.OrderBy(l => l.PartId).ThenBy(l => l.Id)) // CSE-R5-22: part order (same cost-lock order in every multi-line post)
        {
            var posted = await ledger.PostAsync(new StockPost(LedgerKinds.TransferOut, l.PartId, l.FromBinId, l.QuantityShipped, null, LedgerSources.TransferLine, SourceId: l.Id),
                key, ++seq, ct);
            l.OutTransactionId = posted.Id;
            l.UnitCostUsd = await db.Set<StockTransaction>().Where(x => x.Id == posted.Id).Select(x => x.UnitCostUsd).SingleAsync(ct);
        }

        t.State = TransferStates.InTransit;
        t.ShippedAt = clock.UtcNow;
        t.ShippedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.TransferShipped, EntityType, t.Id, new { state = TransferStates.Draft },
            new { state = t.State, number = t.Number, lines = LinePayload(lines) }, null, t.FromSiteId), ct);
        return await ViewAsync(t, ct);
    }

    // ------------------------------------------------------------------ TR4 receive

    public async Task<TransferView> ReceiveAsync(Guid id, ReceiveBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var t = await VisibleAsync(id, ct);
        await access.EnsureAsync(Actions.Transfer, t.ToSiteId, Entity, NeedsDestination + ".", ct);
        if (t.FromSiteId != t.ToSiteId && !await access.HasForSiteAsync(Areas.Inventory, Actions.Transfer, t.FromSiteId, ct))
            throw new ForbiddenException(NeedsBothSites + " to receive a transfer between sites.");
        if (t.State != TransferStates.InTransit) throw Invalid(t, TransferStates.Receive);
        var lines = await LinesAsync(t.Id, ct);
        var given = body.Lines ?? [];
        var parts = await db.Set<Part>().Where(p => lines.Select(l => l.PartId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var scales = await db.Set<UnitOfMeasure>().Where(u => parts.Values.Select(p => p.BaseUnitId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => (int)u.Scale, ct);
        var errors = new Dictionary<string, string[]>();
        if (given.Select(g => g.LineId).Distinct().Count() != given.Count || lines.Any(l => given.All(g => g.LineId != l.Id)) || given.Any(g => lines.All(l => l.Id != g.LineId)))
            throw new ValidationException("lines", "Enter the received quantity of every line of the transfer, once each.");
        var shortfall = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var g = given.First(x => x.LineId == l.Id);
            if (g.QuantityReceived < 0) errors[$"lines[{i}].quantityReceived"] = ["The received quantity cannot be negative."];
            else if (!StockMath.FitsScale(g.QuantityReceived, scales[parts[l.PartId].BaseUnitId]))
                throw new CodedException(422, InventoryErrors.ScaleExceeded, $"Part {parts[l.PartId].PartNumber} takes at most {scales[parts[l.PartId].BaseUnitId]} decimals.");
            else if (g.QuantityReceived > l.QuantityShipped)
                throw new CodedException(422, InventoryErrors.OverReceiptNotAllowed, $"More than shipped cannot be received: {l.QuantityShipped.ToString(System.Globalization.CultureInfo.InvariantCulture)} of {parts[l.PartId].PartNumber} was shipped.");
            else if (g.QuantityReceived < l.QuantityShipped)
            {
                shortfall = true;
                if (g.ShortfallReasonCodeId is null)
                    throw new CodedException(422, InventoryErrors.ShortfallReasonRequired, $"Choose the reason for the shortfall of {parts[l.PartId].PartNumber}.");
                await EnsureReasonCodeAsync(g.ShortfallReasonCodeId.Value, ct);
            }
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (shortfall && !await access.HasForSiteAsync(Areas.Inventory, Actions.Adjust, t.ToSiteId, ct))
            throw new ForbiddenException("Recording a shortfall needs the stock adjust permission at the destination site.");

        // Run 9 R6 (PEN-46-AC2): a transfer received into a flagged storeroom warns first (nothing is received without the reason)
        var toBins = lines.Select(l => l.ToBinId).Distinct().ToList();
        var rooms = await db.Set<StockLocation>().AsNoTracking().Where(b => toBins.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.ParentId, ct);
        var checkContext = new PartCheckContext(R6Values.EventReceipt, R6Values.MovementTransferReceive, t.ToSiteId);
        var checkItems = lines.Where(l => given.First(x => x.LineId == l.Id).QuantityReceived > 0 && rooms.GetValueOrDefault(l.ToBinId) is not null)
            .Select(l => new PartCheckItem(l.PartId, R6Values.AppliesStoreroom, rooms[l.ToBinId]!.Value)).Distinct().ToList();
        var warnings = await partChecks.EvaluateAsync(checkContext, checkItems, body.WarningReason, ct);
        var key = OperationKey();
        await LockStoreroomsAsync(org, t, ct);
        var seq = 0;
        var losses = new List<object>();
        foreach (var l in lines.OrderBy(l => l.PartId).ThenBy(l => l.Id)) // CSE-R5-22: part order
        {
            var g = given.First(x => x.LineId == l.Id);
            if (g.QuantityReceived > 0)
            {
                var posted = await ledger.PostAsync(new StockPost(LedgerKinds.TransferIn, l.PartId, l.ToBinId, g.QuantityReceived, null, LedgerSources.TransferLine, SourceId: l.Id),
                    key, ++seq, ct);
                l.InTransactionId = posted.Id;
            }

            l.QuantityReceived = g.QuantityReceived;
            if (g.QuantityReceived < l.QuantityShipped)
            {
                // OR47: under FIFO the shortfall leaves the cost layers too (no stock row: it never landed), on the line's transfer-out row
                // Run 17 R2 (FX17-17, OR62): a line without out_transaction_id finds its shipping row by source id, so the loss is never skipped
                var outRow = l.OutTransactionId ?? (await FifoCosting.ShippingRowAsync(db, l.Id, ct))?.Id;
                if (outRow is { } o) await ledger.ConsumeTransitLossAsync(l.PartId, l.QuantityShipped - g.QuantityReceived, o, ct);
                l.ShortfallReasonCodeId = g.ShortfallReasonCodeId;
                losses.Add(new { lineId = l.Id, partId = l.PartId, partNumber = parts[l.PartId].PartNumber, shortfall = l.QuantityShipped - g.QuantityReceived,
                                 shortfallReasonCodeId = g.ShortfallReasonCodeId });
            }
        }

        t.State = TransferStates.Received;
        t.ReceivedAt = clock.UtcNow;
        t.ReceivedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await partChecks.RecordAsync(checkContext, warnings, body.WarningReason, ct); // Run 9 R6 (PEN-46-AC2)
        await audit.WriteAsync(new AuditEntry(InventoryEvents.TransferReceived, EntityType, t.Id, new { state = TransferStates.InTransit },
            new { state = t.State, number = t.Number, lines = LinePayload(lines), shortfalls = losses }, null, t.ToSiteId), ct);
        return await ViewAsync(t, ct);
    }

    // ------------------------------------------------------------------ TR5, TR6 cancel

    public async Task<TransferView> CancelAsync(Guid id, CancelTransferBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var t = await VisibleAsync(id, ct);
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? null : body.Reason.Trim();
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "The reason is at most 500 characters.");
        var before = t.State;
        var lines = await LinesAsync(t.Id, ct);
        if (t.State == TransferStates.Draft)
        {
            if (t.CreatedBy != access.ActorId || access.IsSystem)
                await access.EnsureAsync(Actions.Transfer, t.FromSiteId, Entity, "Only the creator or a person with transfer permission at the source site can cancel this draft.", ct);
        }
        else if (t.State == TransferStates.InTransit)
        {
            await access.EnsureAsync(Actions.Transfer, t.FromSiteId, Entity, "You cannot cancel transfers out of this site.", ct);
            if (reason is null || reason.Length < 3) throw new CodedException(422, InventoryErrors.ReasonRequired, "Give the reason for cancelling a shipped transfer (3 to 500 characters).");
            var key = OperationKey();
            await LockStoreroomsAsync(org, t, ct);
            var seq = 0;
            // Gate 4 CSE-R5-02 (K258): only what is still un-reversed of each transfer_out row is compensated (the ledger re-checks it under its
            // lock); CSE-R5-22: lines are posted in part order so two multi-line posts take the part cost locks in the same order
            foreach (var l in lines.Where(l => l.OutTransactionId != null).OrderBy(l => l.PartId).ThenBy(l => l.Id))
            {
                var original = await db.Set<StockTransaction>().AsNoTracking().FirstAsync(x => x.Id == l.OutTransactionId, ct);
                var reversed = await db.Set<StockTransaction>().Where(x => x.ReversesTransactionId == original.Id).SumAsync(x => (decimal?)x.QuantityBase, ct) ?? 0m;
                var remaining = original.QuantityBase + reversed;
                if (remaining == 0) continue;
                await ledger.PostAsync(new StockPost(LedgerKinds.Adjust, l.PartId, l.FromBinId, -remaining, null, LedgerSources.TransferLine, SourceId: l.Id,
                    ReasonText: reason, ReversesTransactionId: original.Id), key, ++seq, ct); // inventory.stock.reversed per compensating row (the ledger's event)
            }
        }
        else
        {
            throw Invalid(t, TransferStates.Cancel);
        }

        t.State = TransferStates.Cancelled;
        t.CancelledAt = clock.UtcNow;
        t.CancelledBy = access.ActorId;
        t.CancelReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.TransferCancelled, EntityType, t.Id, new { state = before },
            new { state = t.State, number = t.Number, compensated = before == TransferStates.InTransit ? lines.Count : 0 }, reason, t.FromSiteId), ct);
        return await ViewAsync(t, ct);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<StockTransfer> VisibleAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Set<StockTransfer>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasForSiteAsync(Areas.Inventory, Actions.View, t.FromSiteId, ct) && !await access.HasForSiteAsync(Areas.Inventory, Actions.View, t.ToSiteId, ct))
            throw new NotFoundException(Entity);
        return t;
    }

    private async Task<(StockLocation From, StockLocation To)> StoreroomsAsync(Guid fromId, Guid toId, CancellationToken ct)
    {
        var from = await db.Set<StockLocation>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == fromId && l.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
        var to = await db.Set<StockLocation>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == toId && l.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
        await access.EnsureVisibleAsync(from.SiteId, "Storeroom", ct);
        await access.EnsureVisibleAsync(to.SiteId, "Storeroom", ct);
        if (from.Id == to.Id) throw new ValidationException("toStoreroomId", "Choose a destination storeroom other than the source; move stock between bins of one storeroom with an adjustment.");
        if (from.Status != LocationStates.Active || to.Status != LocationStates.Active)
            throw new CodedException(409, InventoryErrors.LocationClosed, "Both storerooms must be open.");
        return (from, to);
    }

    /// <summary>
    /// Upserts the draft's lines from the body (by line id, else by part and source bin). A saved line left out of the body is taken off
    /// the draft by removed_at / removed_by (no delete).
    /// </summary>
    private async Task<List<StockTransferLine>> ApplyLinesAsync(StockTransfer t, List<StockTransferLine> existing, IReadOnlyList<TransferLineBody> body, CancellationToken ct)
    {
        var org = t.OrgId;
        var partIds = body.Select(b => b.PartId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var binIds = body.SelectMany(b => new[] { b.FromBinId, b.ToBinId }).Distinct().ToList();
        var bins = await db.Set<StockLocation>().AsNoTracking().Where(l => binIds.Contains(l.Id) && l.Kind == LocationStates.Bin).ToDictionaryAsync(l => l.Id, ct);
        var unitIds = parts.Values.Select(p => p.BaseUnitId).Distinct().ToList();
        var scales = await db.Set<UnitOfMeasure>().AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => (int)u.Scale, ct);
        var errors = new Dictionary<string, string[]>();
        var seen = new HashSet<(Guid, Guid)>();
        var matched = new HashSet<Guid>();
        var result = new List<StockTransferLine>();
        var added = new List<StockTransferLine>();
        for (var i = 0; i < body.Count; i++)
        {
            var b = body[i];
            var p = $"lines[{i}]";
            if (!parts.TryGetValue(b.PartId, out var part)) { errors[$"{p}.partId"] = ["Choose a part from the catalogue."]; continue; }
            if (part.Status != PartStates.Active) throw new CodedException(409, InventoryErrors.PartRetired, $"Part {part.PartNumber} is retired; stock cannot be moved.");
            if (!bins.TryGetValue(b.FromBinId, out var fb) || fb.ParentId != t.FromStoreroomId) { errors[$"{p}.fromBinId"] = ["Choose a bin of the source storeroom."]; continue; }
            if (!bins.TryGetValue(b.ToBinId, out var tb) || tb.ParentId != t.ToStoreroomId) { errors[$"{p}.toBinId"] = ["Choose a bin of the destination storeroom."]; continue; }
            if (fb.Id == tb.Id) throw new CodedException(422, InventoryErrors.SameBin, "The source and destination bins must differ.");
            if (fb.Status != LocationStates.Active || tb.Status != LocationStates.Active)
                throw new CodedException(409, InventoryErrors.LocationClosed, $"Bin {(fb.Status != LocationStates.Active ? fb.Code : tb.Code)} is closed.");
            if (b.Quantity <= 0) throw new CodedException(422, InventoryErrors.QuantityNotPositive, "Enter a quantity greater than zero.");
            if (!StockMath.FitsScale(b.Quantity, scales[part.BaseUnitId]))
                throw new CodedException(422, InventoryErrors.ScaleExceeded, $"Part {part.PartNumber} takes at most {scales[part.BaseUnitId]} decimals.");
            if (!seen.Add((b.PartId, b.FromBinId))) { errors[$"{p}.partId"] = ["This part is already on the transfer from this bin."]; continue; }

            var row = (b.LineId is { } lid ? existing.FirstOrDefault(e => e.Id == lid) : null)
                      ?? existing.FirstOrDefault(e => e.PartId == b.PartId && e.FromBinId == b.FromBinId && !matched.Contains(e.Id));
            if (b.LineId is not null && row is null) { errors[$"{p}.lineId"] = ["This line is not on the transfer."]; continue; }
            if (row is null)
            {
                row = new StockTransferLine { OrgId = org, Id = Ids.New(), TransferId = t.Id, PartId = b.PartId, FromBinId = b.FromBinId, ToBinId = b.ToBinId, QuantityShipped = b.Quantity };
                added.Add(row);
            }
            else
            {
                row.PartId = b.PartId;
                row.FromBinId = b.FromBinId;
                row.ToBinId = b.ToBinId;
                row.QuantityShipped = b.Quantity;
            }

            matched.Add(row.Id);
            result.Add(row);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var now = clock.UtcNow;
        foreach (var gone in existing.Where(e => !matched.Contains(e.Id)))
        {
            gone.RemovedAt = now;
            gone.RemovedBy = access.ActorId;
        }

        await db.SaveChangesAsync(ct); // removals and changes first: one live line per part and source bin (partial unique index)
        if (added.Count > 0)
        {
            db.AddRange(added);
            await db.SaveChangesAsync(ct);
        }

        return result;
    }

    private async Task<List<StockTransferLine>> LinesAsync(Guid transferId, CancellationToken ct) =>
        await db.Set<StockTransferLine>().Where(l => l.TransferId == transferId && l.RemovedAt == null).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);

    /// <summary>The storeroom advisory lock (the key LocationService.CloseAsync takes) of both storerooms, ascending id (spec 10).</summary>
    private async Task LockStoreroomsAsync(Guid org, StockTransfer t, CancellationToken ct)
    {
        foreach (var room in new[] { t.FromStoreroomId, t.ToStoreroomId }.Distinct().OrderBy(g => g))
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"inventory:close:" + org + ":" + room}, 0))", ct);
    }

    private async Task EnsureReasonCodeAsync(Guid reasonCodeId, CancellationToken ct)
    {
        var ok = await (from v in db.Set<ConfigListValue>()
                        join l in db.Set<ConfigList>() on v.ListId equals l.Id
                        where v.Id == reasonCodeId && l.OwningArea == Areas.Inventory && l.Kind == "reason"
                        select v.Id).AnyAsync(ct);
        if (!ok) throw new ValidationException("shortfallReasonCodeId", "Choose a shortfall reason from the list.");
    }

    private async Task<DateTimeOffset> AgedBeforeAsync(CancellationToken ct) =>
        clock.UtcNow.AddDays(-await rules.IntAsync(InventoryRules.StockSet, InventoryRules.InTransitAgingDays, ct));

    private static bool IsAged(StockTransfer t, DateTimeOffset agedBefore) => t.State == TransferStates.InTransit && t.ShippedAt is { } s && s < agedBefore;

    private CodedException Invalid(StockTransfer t, string transition) =>
        new(409, InventoryErrors.TransferInvalidTransition, $"Transfer {t.Number} is {t.State.Replace('_', ' ')}; it cannot {transition} now.",
            new Dictionary<string, object?> { ["state"] = t.State, ["allowed"] = AllowedByState(t.State) });

    private static IReadOnlyList<string> AllowedByState(string state) => state switch
    {
        TransferStates.Draft => [TransferStates.Edit, TransferStates.Ship, TransferStates.Cancel],
        TransferStates.InTransit => [TransferStates.Receive, TransferStates.Cancel],
        _ => [],
    };

    private static (string? Reference, string? Note) Texts(TransferBody body)
    {
        var reference = string.IsNullOrWhiteSpace(body.Reference) ? null : body.Reference.Trim();
        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        var errors = new Dictionary<string, string[]>();
        if (reference is { Length: > 120 }) errors["reference"] = ["The reference is at most 120 characters."];
        if (note is { Length: > 500 }) errors["note"] = ["The note is at most 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (reference, note);
    }

    private static object LinePayload(IEnumerable<StockTransferLine> lines) =>
        lines.Select(l => new { lineId = l.Id, partId = l.PartId, fromBinId = l.FromBinId, toBinId = l.ToBinId, quantityShipped = l.QuantityShipped, quantityReceived = l.QuantityReceived })
            .ToList();

    private string OperationKey() => access.OperationKey
        ?? throw new CodedException(400, InventoryErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");

    private async Task<TransferView> ViewAsync(StockTransfer t, CancellationToken ct)
    {
        var rooms = await db.Set<StockLocation>().AsNoTracking().Where(l => l.Id == t.FromStoreroomId || l.Id == t.ToStoreroomId).ToDictionaryAsync(l => l.Id, l => l.Code, ct);
        var rows = await (from l in db.Set<StockTransferLine>().AsNoTracking().Where(l => l.TransferId == t.Id && l.RemovedAt == null)
                          join p in db.Set<Part>() on l.PartId equals p.Id
                          join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id
                          join fb in db.Set<StockLocation>() on l.FromBinId equals fb.Id
                          join tb in db.Set<StockLocation>() on l.ToBinId equals tb.Id
                          orderby l.CreatedAt, l.Id
                          select new { l, p.PartNumber, p.Description, UnitCode = u.Code, FromCode = fb.Code, ToCode = tb.Code }).ToListAsync(ct);
        var reasonIds = rows.Where(r => r.l.ShortfallReasonCodeId != null).Select(r => r.l.ShortfallReasonCodeId!.Value).Distinct().ToList();
        Dictionary<Guid, string> reasons = reasonIds.Count == 0 ? [] : await db.Set<ConfigListValue>().Where(v => reasonIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var costs = await access.CanSeeCostsAsync(ct);
        // Run 17 R2 (FX17-12, OR53, RS cost visibility): under FIFO a line's unit cost is the head layer cost of the organization-wide layers,
        // shown only to a work_orders.view_costs holder on ALL sites
        if (costs && (await FifoCosting.LatestCutoverAsync(db, ct))?.Method == CostingMethods.Fifo && !await access.CanSeeCostsEverywhereAsync(ct)) costs = false;
        var people = new[] { t.CreatedBy, t.ShippedBy, t.ReceivedBy, t.CancelledBy }.Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? NameOf(Guid? id) => id is { } g ? names.GetValueOrDefault(g) : null;

        var allowed = new List<string>();
        string? receiveBlocked = null;
        var atSource = await access.HasForSiteAsync(Areas.Inventory, Actions.Transfer, t.FromSiteId, ct);
        if (t.State == TransferStates.Draft)
        {
            if (atSource) { allowed.Add(TransferStates.Edit); allowed.Add(TransferStates.Ship); }
            if (atSource || (t.CreatedBy == access.ActorId && !access.IsSystem)) allowed.Add(TransferStates.Cancel);
        }
        else if (t.State == TransferStates.InTransit)
        {
            var atDestination = await access.HasForSiteAsync(Areas.Inventory, Actions.Transfer, t.ToSiteId, ct);
            if (!atDestination) receiveBlocked = NeedsDestination;
            else if (t.FromSiteId != t.ToSiteId && !atSource) receiveBlocked = NeedsBothSites;
            else allowed.Add(TransferStates.Receive);
            if (atSource) allowed.Add(TransferStates.Cancel);
        }

        var lines = rows.Select(r => new TransferLineView(r.l.Id, r.l.PartId, r.PartNumber, r.Description, r.UnitCode, r.l.FromBinId, r.FromCode, r.l.ToBinId, r.ToCode,
            r.l.QuantityShipped, r.l.QuantityReceived, r.l.QuantityReceived is { } q ? r.l.QuantityShipped - q : null, r.l.ShortfallReasonCodeId,
            r.l.ShortfallReasonCodeId is { } rc ? reasons.GetValueOrDefault(rc) : null, costs ? r.l.UnitCostUsd : null)).ToList();
        return new TransferView(t.Id, t.Number, t.State, t.FromStoreroomId, rooms.GetValueOrDefault(t.FromStoreroomId) ?? string.Empty, t.ToStoreroomId,
            rooms.GetValueOrDefault(t.ToStoreroomId) ?? string.Empty, t.FromSiteId, t.ToSiteId, t.Reference, t.Note, t.CreatedAt, NameOf(t.CreatedBy), t.ShippedAt,
            NameOf(t.ShippedBy), t.ReceivedAt, NameOf(t.ReceivedBy), t.CancelledAt, NameOf(t.CancelledBy), t.CancelReason, IsAged(t, await AgedBeforeAsync(ct)),
            lines, allowed, receiveBlocked, t.RowVersion);
    }
}
