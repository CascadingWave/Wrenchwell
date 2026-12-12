using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Reservations of work order part lines (INV-15, INV-16; Functional Spec Inventory v1 section 8; Addendum D10, A13). Reserved is not a
/// ledger quantity: available = on hand of the storeroom's bins - active reservations of the storeroom. A reservation never drives
/// available below zero: the line keeps the shortfall as a backorder. Reserving takes the same advisory lock as the ledger (org, part,
/// storeroom), so a reserve and an issue of the last unit serialize. Every change is audited in the caller's unit of work.
/// Run 5 R4 (K239): a fulfilled or released reservation is stamped for retention (record type stock_reservation, rule inventory.retention
/// reservation_days) when it closes, so the retention engine may purge it after the period (the only purge-supported Run 5 record).
/// </summary>
public sealed class ReservationService(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, IClock clock, IRetentionStamper retention) : IStockReservations
{
    public async Task<ReservationOutcome> ReserveForLineAsync(Guid lineId, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var line = await db.Set<WorkOrderPartLine>().SingleOrDefaultAsync(l => l.Id == lineId, ct) ?? throw new NotFoundException("Part line");
        if (line.PartId is not { } partId) throw new CodedException(409, InventoryErrors.PartlineInvalidTransition, "Only a catalogue part can be reserved.");
        var order = await db.Set<WorkOrder>().SingleAsync(w => w.Id == line.WorkOrderId, ct);
        var part = await db.Set<Part>().SingleAsync(p => p.Id == partId, ct);
        if (part.Status != PartStates.Active) throw new CodedException(409, InventoryErrors.PartRetired, $"Part {part.PartNumber} is retired.");
        var storeroomId = line.StoreroomId ?? await DefaultStoreroomAsync(order.SiteId, ct)
                          ?? throw new CodedException(409, InventoryErrors.StoreroomRequired, "This site has no storeroom to reserve from; ask the storeroom to set one up.");
        await LockAsync(org, partId, storeroomId, ct);

        var need = await NeedAsync(line, part, ct);
        var available = await AvailableAsync(partId, storeroomId, ct);
        var reserve = Math.Max(0m, Math.Min(need, available));
        var now = clock.UtcNow;
        if (reserve > 0)
        {
            var row = new StockReservation
            {
                OrgId = org, Id = Ids.New(), PartId = partId, StoreroomId = storeroomId, WorkOrderPartLineId = line.Id, WorkOrderId = order.Id, Quantity = reserve, FulfilledQuantity = 0m,
                BackorderQuantity = need - reserve, State = ReservationStates.Active, StateChangedAt = now,
                CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
            };
            db.Add(row);
            line.ReservationId ??= row.Id;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(InventoryEvents.ReservationCreated, InventoryEntityTypes.Reservation, row.Id, null,
                new { lineId = line.Id, workOrderId = order.Id, number = order.Number, partId, partNumber = part.PartNumber, storeroomId, quantity = reserve, backorder = need - reserve,
                      actorKind = access.IsSystem ? LedgerActorKinds.System : LedgerActorKinds.Human }, null, order.SiteId), ct);
        }

        line.StoreroomId = storeroomId;
        var held = await HeldForLineAsync(line.Id, ct);
        line.ReserveRequested = need - reserve > 0;
        if (held > 0 && line.State == LineStates.Planned) line.State = LineStates.Reserved; // PL2 (spec 9.2)
        await db.SaveChangesAsync(ct);
        return new ReservationOutcome(reserve, Math.Max(0m, need - reserve), held);
    }

    public async Task<int> ReleaseForLineAsync(Guid lineId, string reason, CancellationToken ct = default)
    {
        var rows = await db.Set<StockReservation>().Where(r => r.WorkOrderPartLineId == lineId && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
            .ToListAsync(ct);
        return await ReleaseAsync(rows, reason, ct);
    }

    public async Task<int> ReleaseForOrderAsync(Guid workOrderId, string reason, CancellationToken ct = default)
    {
        var lineIds = db.Set<WorkOrderPartLine>().Where(l => l.WorkOrderId == workOrderId).Select(l => l.Id);
        var rows = await db.Set<StockReservation>().Where(r => r.WorkOrderPartLineId != null && lineIds.Contains(r.WorkOrderPartLineId!.Value)
                                                              && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged)).ToListAsync(ct);
        return await ReleaseAsync(rows, reason, ct);
    }

    public async Task FulfilAsync(Guid lineId, decimal issuedBase, CancellationToken ct = default)
    {
        var left = issuedBase;
        var rows = await db.Set<StockReservation>().Where(r => r.WorkOrderPartLineId == lineId && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        foreach (var r in rows)
        {
            if (left <= 0) break;
            var take = Math.Min(left, r.Quantity - r.FulfilledQuantity);
            if (take <= 0) continue;
            r.FulfilledQuantity += take;
            left -= take;
            r.UpdatedAt = clock.UtcNow;
            r.UpdatedBy = access.ActorId;
            if (r.FulfilledQuantity >= r.Quantity)
            {
                r.State = ReservationStates.Fulfilled;
                r.StateChangedAt = clock.UtcNow;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(InventoryEvents.ReservationFulfilled, InventoryEntityTypes.Reservation, r.Id, new { state = ReservationStates.Active },
                    new { state = r.State, lineId, quantity = r.Quantity }), ct);
                await StampClosedAsync(r, ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<decimal> HeldForLineAsync(Guid lineId, CancellationToken ct = default) =>
        await db.Set<StockReservation>().Where(r => r.WorkOrderPartLineId == lineId && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
            .SumAsync(r => (decimal?)(r.Quantity - r.FulfilledQuantity), ct) ?? 0m;

    /// <summary>Available in a storeroom: on hand of its active bins minus the active reservations held there (may be negative after an override).</summary>
    public async Task<decimal> AvailableAsync(Guid partId, Guid storeroomId, CancellationToken ct)
    {
        var onHand = await (from b in db.Set<StockBalance>().Where(b => b.PartId == partId)
                            join l in db.Set<StockLocation>() on b.BinId equals l.Id
                            where l.ParentId == storeroomId && l.Status == LocationStates.Active
                            select (decimal?)b.OnHand).SumAsync(ct) ?? 0m;
        return onHand - await ReservedAsync(partId, storeroomId, null, ct);
    }

    /// <summary>Active reservations of the part in the storeroom, optionally excluding one line's own.</summary>
    public async Task<decimal> ReservedAsync(Guid partId, Guid storeroomId, Guid? exceptLineId, CancellationToken ct) =>
        await db.Set<StockReservation>().Where(r => r.PartId == partId && r.StoreroomId == storeroomId && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged)
                                                     && (exceptLineId == null || r.WorkOrderPartLineId != exceptLineId))
            .SumAsync(r => (decimal?)(r.Quantity - r.FulfilledQuantity), ct) ?? 0m;

    public async Task<Guid?> DefaultStoreroomAsync(Guid siteId, CancellationToken ct)
    {
        var rooms = await db.Set<StockLocation>().Where(l => l.Kind == LocationStates.Storeroom && l.SiteId == siteId && l.Status == LocationStates.Active)
            .OrderByDescending(l => l.IsDefault).ThenBy(l => l.CodeKey).Select(l => l.Id).ToListAsync(ct);
        return rooms.Count == 0 ? null : rooms[0];
    }

    /// <summary>The line's remaining need in base units: line quantity (converted) - issued - held.</summary>
    public async Task<decimal> NeedAsync(WorkOrderPartLine line, Part part, CancellationToken ct)
    {
        var baseQty = await BaseQuantityAsync(line, part, ct);
        return Math.Max(0m, baseQty - line.IssuedQuantity - await HeldForLineAsync(line.Id, ct));
    }

    public async Task<decimal> BaseQuantityAsync(WorkOrderPartLine line, Part part, CancellationToken ct)
    {
        if (line.UnitId is null || line.UnitId == part.BaseUnitId) return line.Quantity;
        var conv = await db.Set<PartUomConversion>().SingleOrDefaultAsync(c => c.PartId == part.Id && c.UnitId == line.UnitId && c.RetiredAt == null, ct)
                   ?? throw new CodedException(422, InventoryErrors.UnitNotAllowedForPart, "The unit of this line has no conversion for the part.");
        var scale = await db.Set<UnitOfMeasure>().Where(u => u.Id == part.BaseUnitId).Select(u => (int)u.Scale).SingleAsync(ct);
        return StockMath.ToBase(line.Quantity, conv.FactorToBase, scale, await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowInexactConversion, ct));
    }

    /// <summary>
    /// K239 / Gate 4 CSE-R5-08 (K252): a closed reservation is stamped for the retention purge unless a work order part line still names it
    /// (work_order_part_line.reservation_id): that line may sit on a closed, sealed order, so it can never be detached and the reservation
    /// is kept with it (the default after expiry is keep). Every other closed reservation is purge-supported through the retention engine.
    /// </summary>
    private async Task StampClosedAsync(StockReservation r, CancellationToken ct)
    {
        if (await db.Set<WorkOrderPartLine>().AnyAsync(l => l.ReservationId == r.Id, ct)) return;
        await retention.StampAsync(InventoryEntityTypes.Reservation, r.Id, r.StateChangedAt, ct);
    }

    internal Task LockAsync(Guid org, Guid partId, Guid storeroomId, CancellationToken ct)
    {
        var key = $"inventory:{org}:{partId}:{storeroomId}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    private async Task<int> ReleaseAsync(List<StockReservation> rows, string reason, CancellationToken ct)
    {
        var lineIds = rows.Where(r => r.WorkOrderPartLineId != null).Select(r => r.WorkOrderPartLineId!.Value).Distinct().ToList();
        foreach (var line in await db.Set<WorkOrderPartLine>().Where(l => lineIds.Contains(l.Id) && l.State == LineStates.Reserved).ToListAsync(ct))
        {
            line.State = LineStates.Planned; // PL3: back to Planned (a caller that marks it not used sets that afterwards)
            line.ReserveRequested = false;
        }

        foreach (var r in rows)
        {
            var before = r.State;
            r.State = ReservationStates.Released;
            r.ReleasedReason = reason;
            r.ReleasedBy = access.ActorId;
            r.ReleasedAt = clock.UtcNow;
            r.StateChangedAt = clock.UtcNow;
            r.UpdatedAt = clock.UtcNow;
            r.UpdatedBy = access.ActorId;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(InventoryEvents.ReservationReleased, InventoryEntityTypes.Reservation, r.Id, new { state = before },
                new { state = r.State, reason, lineId = r.WorkOrderPartLineId, held = r.Quantity - r.FulfilledQuantity }, reason), ct);
            await StampClosedAsync(r, ct);
        }

        return rows.Count;
    }
}

/// <summary>Work order part line states as the inventory side writes them (Work.Contracts PartLineStates holds the full table).</summary>
internal static class LineStates
{
    public const string Planned = "planned";
    public const string Reserved = "reserved";
}

/// <summary>
/// Availability per part and site (INV-16) and the parts readiness of work orders (PLN-06; unknown is never Ready). On order comes from
/// Purchasing in R3 (IOnOrderSource, zero until then); in transit from open transfers.
/// </summary>
public sealed class AvailabilityService(AppDbContext db, ReservationService reservations, IOnOrderSource onOrder) : IPartsAvailability
{
    public async Task<IReadOnlyList<PartAvailabilityRow>> ForPartsAsync(Guid siteId, IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        var rooms = await db.Set<StockLocation>().Where(l => l.Kind == LocationStates.Storeroom && l.SiteId == siteId && l.Status == LocationStates.Active).Select(l => l.Id).ToListAsync(ct);
        var bal = await (from b in db.Set<StockBalance>().Where(b => partIds.Contains(b.PartId))
                         join l in db.Set<StockLocation>() on b.BinId equals l.Id
                         where l.ParentId != null && rooms.Contains(l.ParentId!.Value) && l.Status == LocationStates.Active
                         select new { b.PartId, b.OnHand }).ToListAsync(ct);
        var res = await db.Set<StockReservation>().Where(r => partIds.Contains(r.PartId) && rooms.Contains(r.StoreroomId)
                                                              && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
            .Select(r => new { r.PartId, Held = r.Quantity - r.FulfilledQuantity }).ToListAsync(ct);
        var ordered = await onOrder.OnOrderAsync(partIds, ct);
        var expected = await onOrder.ExpectedAsync(partIds, ct); // Run 5 R4 (K237): the earliest expected date of what is on order into the site's storerooms
        var transit = await InTransitAsync(partIds, rooms, ct);
        return partIds.Select(p =>
        {
            var on = bal.Where(b => b.PartId == p).Sum(b => b.OnHand);
            var r = res.Where(x => x.PartId == p).Sum(x => x.Held);
            return new PartAvailabilityRow(p, on, r, on - r, ordered.Where(o => o.Key.PartId == p && rooms.Contains(o.Key.StoreroomId)).Sum(o => o.Value),
                transit.GetValueOrDefault(p),
                expected.Where(e => e.Key.PartId == p && rooms.Contains(e.Key.StoreroomId)).Select(e => (DateOnly?)e.Value).Min());
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, PartsReadiness>> ReadinessAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct = default)
    {
        // Run 6 CO-R6-2 C2: a direct-purchase line was bought for the order and never comes from stock: it is not a need
        var lines = await (from l in db.Set<WorkOrderPartLine>().Where(l => workOrderIds.Contains(l.WorkOrderId) && l.State != "not_used"
                                                                         && l.Source != Run5InventoryValues.PartSourceDirect)
                           join w in db.Set<WorkOrder>() on l.WorkOrderId equals w.Id
                           select new { l, w.SiteId }).ToListAsync(ct);
        var result = workOrderIds.ToDictionary(id => id, _ => new PartsReadiness("not_applicable", "No parts on this order"));
        foreach (var g in lines.GroupBy(x => x.l.WorkOrderId))
        {
            var unknown = g.Count(x => x.l.PartId is null && x.l.State is "planned");
            var shortLines = 0;
            var reservedAll = true;
            var site = g.First().SiteId;
            var catalogue = g.Where(x => x.l.PartId is not null).Select(x => x.l).ToList();
            var avail = catalogue.Count == 0 ? [] : (await ForPartsAsync(site, catalogue.Select(l => l.PartId!.Value).Distinct().ToList(), ct)).ToDictionary(a => a.PartId);
            // Gate 4 review R6: the need of the order's unreserved lines is aggregated per part, so two lines of one part that each fit the
            // available stock alone but not together are reported short (the cumulative need is compared, line by line in creation order)
            var needed = new Dictionary<Guid, decimal>();
            var parts = await db.Set<Part>().Where(p => catalogue.Select(l => l.PartId!.Value).Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            foreach (var l in catalogue.OrderBy(l => l.CreatedAt).ThenBy(l => l.Id))
            {
                var need = await reservations.NeedAsync(l, parts[l.PartId!.Value], ct);
                if (need <= 0) continue;
                reservedAll = false;
                var cumulative = needed[l.PartId!.Value] = needed.GetValueOrDefault(l.PartId!.Value) + need;
                if ((avail.GetValueOrDefault(l.PartId!.Value)?.Available ?? 0m) < cumulative) shortLines++;
            }

            result[g.Key] = shortLines > 0 ? new PartsReadiness("not_ok", shortLines == 1 ? "Parts short: 1 line" : $"Parts short: {shortLines} lines")
                : unknown > 0 ? new PartsReadiness("unknown", "Some parts not checked")
                : catalogue.Count == 0 ? new PartsReadiness("not_applicable", "No catalogue parts on this order")
                : reservedAll ? new PartsReadiness("ok", "Parts reserved") : new PartsReadiness("ok", "Parts available");
        }

        return result;
    }

    /// <summary>Shipped minus received on in-transit transfers into the storerooms (spec 7.2), per part (the one query, CO-R6-2 RF-D2).</summary>
    public async Task<Dictionary<Guid, decimal>> InTransitAsync(IReadOnlyCollection<Guid> partIds, IReadOnlyCollection<Guid> storeroomIds, CancellationToken ct) =>
        (await InTransit.ByPartAndRoomAsync(db, partIds, storeroomIds, ct)).GroupBy(x => x.Key.PartId).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
}
