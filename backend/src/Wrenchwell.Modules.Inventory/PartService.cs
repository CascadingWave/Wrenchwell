using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record PartBody(string PartNumber, string Description, string? Manufacturer, string? ManufacturerPartNumber, Guid? CategoryId, Guid BaseUnitId,
    bool Hazardous, int? ShelfLifeDays, string? CountTier, int? RowVersion)
{
    private readonly bool? _foodGrade;

    /// <summary>Run 9 R6 (RS-19, AM-18-AC3): a plain part attribute (true, false or null = not recorded), never protected.</summary>
    public bool? FoodGrade
    {
        get => _foodGrade;
        init
        {
            _foodGrade = value;
            FoodGradeGiven = true;
        }
    }

    /// <summary>Run 9 R6-FIX (R6-3, F3): the body named foodGrade (an explicit null clears it); an omitted key leaves the stored value unchanged on an edit.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FoodGradeGiven { get; private init; }
}

public sealed record PartTransitionRequest(string Transition, string? Reason);

public sealed record CriticalityRequest(string? Override, string? Reason);

public sealed record ConversionBody(Guid UnitId, decimal FactorToBase, bool ForPurchase, bool ForIssue);

public sealed record SupplierNumberBody(string? SupplierName, Guid? VendorId, string SupplierPartNumber, string? Note);

public sealed record StoreroomSettingBody(decimal? MinQuantity, decimal? MaxQuantity, int? LeadTimeDays, decimal? SafetyStock, bool ReorderEnabled, Guid? DefaultBinId);

public sealed record PartListRow(Guid Id, string PartNumber, string Description, Guid? CategoryId, string? CategoryLabel, string? Criticality, string? CriticalityDerived,
    bool Hazardous, string Status, string ShortCode, string? CountTier, decimal OnHand, decimal Reserved, decimal Available, decimal OnOrder, decimal InTransit,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? AverageUnitCostUsd, bool BelowMin)
{
    /// <summary>Run 16 R1 (INV-14c): costing method in force (cost viewers only).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? CostingMethod { get; init; }

    /// <summary>Run 16 R1 (INV-14c): the unit cost of the next unit to be issued under FIFO (oldest open layer; cost viewers only).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public decimal? NextIssueUnitCostUsd { get; init; }

    /// <summary>Run 16 R1 (INV-14c): the valuation unit cost (app.part_valuation; equals the average under the average method).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public decimal? ValuationUnitCostUsd { get; init; }
}

public sealed record ConversionView(Guid Id, Guid UnitId, string UnitCode, decimal FactorToBase, bool ForPurchase, bool ForIssue, bool Retired);

public sealed record SupplierNumberView(Guid Id, string? SupplierName, Guid? VendorId, string SupplierPartNumber, string? Note);

public sealed record StoreroomSettingView(Guid StoreroomId, string StoreroomCode, Guid SiteId, decimal? MinQuantity, decimal? MaxQuantity, int? LeadTimeDays,
    decimal? SafetyStock, bool ReorderEnabled, Guid? DefaultBinId);

public sealed record PartView(Guid Id, string PartNumber, string Description, string? Manufacturer, string? ManufacturerPartNumber, Guid? CategoryId, Guid BaseUnitId,
    string BaseUnitCode, int BaseUnitScale, bool Hazardous, int? ShelfLifeDays, string? Criticality, string? CriticalityDerived, string? CriticalityOverride,
    string? CriticalityOverrideReason, string? CountTier, string EffectiveCountTier, string ShortCode, string Status, string? RetiredReason, bool HasHistory,
    decimal OnHand, decimal Reserved, decimal Available, decimal OnOrder, decimal InTransit, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? AverageUnitCostUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? LastReceiptUnitCostUsd,
    IReadOnlyList<ConversionView> Conversions, IReadOnlyList<SupplierNumberView> SupplierNumbers, IReadOnlyList<StoreroomSettingView> Storerooms,
    IReadOnlyList<string> AllowedTransitions, int RowVersion)
{
    /// <summary>Run 16 R1 (INV-14c): costing method in force (cost viewers only).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? CostingMethod { get; init; }

    /// <summary>Run 16 R1 (INV-14c): the unit cost of the next unit to be issued under FIFO (oldest open layer; cost viewers only).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public decimal? NextIssueUnitCostUsd { get; init; }

    /// <summary>Run 16 R1 (INV-14c): the valuation unit cost (app.part_valuation; equals the average under the average method).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public decimal? ValuationUnitCostUsd { get; init; }

    /// <summary>Run 16 R1 (INV-14c): when the costing method in force took effect (null = never switched; cost viewers only).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? CostingSince { get; init; }

    /// <summary>Run 9 R6 (RS-19): food grade (null = not recorded).</summary>
    public bool? FoodGrade { get; init; }
}

public sealed record BinStockRow(Guid StoreroomId, string StoreroomCode, string? StoreroomName, Guid BinId, string BinCode, Guid SiteId, decimal OnHand, decimal Reserved,
    decimal Available, string BinStatus);

public sealed record UsedOnRow(Guid AssetId, string AssetLabel, string ShortCode, decimal Quantity, string? Band);

/// <summary>
/// The part master (INV-01, INV-06, INV-07; spec sections 4 and 5; Addendum D2, D3, D7, A6, A8). Organization-wide: writes need the verb
/// at all sites (route filter); quantities and the used-on list are limited to the caller's sites. Part number and base unit freeze at
/// the first ledger row (also a database trigger). Criticality is derived from the bill of materials (rule data inventory.count_tier)
/// with an audited manual override. No delete: a part is retired (refused while stock is on hand) and may be reactivated.
/// </summary>
public sealed partial class PartService(AppDbContext db, InventoryAccess access, IAuditWriter audit, INumberingService numbering, RuleLookup rules,
    IOnOrderSource onOrder, IClock clock, IServiceProvider services) : IPartCatalog
{
    /// <summary>REL-R7-2: the longest storeroom lead time accepted, in days (an input bound, not a rule value).</summary>
    private const int MaxLeadTimeDays = 730;

    /// <summary>REL-R7-2: the longest shelf life accepted, in days (an input bound, not a rule value).</summary>
    private const int MaxShelfLifeDays = 3650;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string NormalizeNumber(string? s) => Spaces().Replace((s ?? string.Empty).Trim(), " ");

    public async Task<IReadOnlyList<PartListRow>> ListAsync(string? q, string? status, Guid? categoryId, bool? hazardous, string? criticality, Guid? storeroomId,
        bool? belowMin, CancellationToken ct)
    {
        var parts = db.Set<Part>().AsQueryable();
        parts = (status ?? PartStates.Active) switch { "all" => parts, var s => parts.Where(p => p.Status == s) };
        if (categoryId is { } c) parts = parts.Where(p => p.CategoryId == c);
        if (hazardous is { } h) parts = parts.Where(p => p.Hazardous == h);
        if (CriticalityBands.IsBand(criticality)) parts = parts.Where(p => (p.CriticalityOverride ?? p.CriticalityDerived ?? CriticalityBands.C) == criticality);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim().ToLower();
            var bySupplier = db.Set<PartSupplierNumber>().Where(s => s.RetiredAt == null && s.SupplierPartNumberKey.Contains(t)).Select(s => s.PartId);
            parts = parts.Where(p => p.PartNumberKey.Contains(t) || p.Description.ToLower().Contains(t) || (p.Manufacturer != null && p.Manufacturer.ToLower().Contains(t))
                                     || bySupplier.Contains(p.Id) || p.ShortCode.ToLower() == t);
        }

        var list = await parts.OrderBy(p => p.PartNumberKey).Take(500).ToListAsync(ct);
        var ids = list.Select(p => p.Id).ToList();
        var qty = await QuantitiesAsync(ids, storeroomId, ct);
        var categories = await CategoryLabelsAsync(list.Select(p => p.CategoryId), ct);
        var costs = await access.CanSeeCostsAsync(ct) ? await db.Set<PartCost>().Where(x => ids.Contains(x.PartId)).ToDictionaryAsync(x => x.PartId, ct) : null;
        var figures = costs is null ? null : await CostingReadService.FiguresAsync(db, ids, ct); // Run 16 R1 (INV-14c)
        var everywhere = figures is not null && await access.CanSeeCostsEverywhereAsync(ct); // OR50: the FIFO unit costs need view_costs on all sites
        var rows = list.Select(p =>
        {
            var x = qty[p.Id];
            return new PartListRow(p.Id, p.PartNumber, p.Description, p.CategoryId, p.CategoryId is { } cid ? categories.GetValueOrDefault(cid) : null,
                Effective(p), p.CriticalityDerived, p.Hazardous, p.Status, p.ShortCode, p.CountTier, x.OnHand, x.Reserved, x.OnHand - x.Reserved, x.OnOrder, x.InTransit,
                costs?.GetValueOrDefault(p.Id)?.AverageUnitCostUsd, x.BelowMin)
            {
                CostingMethod = figures?.GetValueOrDefault(p.Id)?.Method, NextIssueUnitCostUsd = everywhere ? figures?.GetValueOrDefault(p.Id)?.NextIssueUnitCostUsd : null,
                ValuationUnitCostUsd = everywhere ? figures?.GetValueOrDefault(p.Id)?.ValuationUnitCostUsd : null,
            };
        }).ToList();
        return belowMin == true ? rows.Where(r => r.BelowMin).ToList() : rows;
    }

    public async Task<PartView> GetAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        return await ViewAsync(p, ct);
    }

    public async Task<(PartView View, bool Created)> CreateAsync(PartBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // Run 15 G4 (CSE-6; F1617, PD22): food_grade is a protected attribute: only a person sets its initial value at create (the dedicated route's
        // guard and code); a non-person caller (service account, job, import, rule, AI, sync) giving a value is refused 403 with one required
        // refusal row; a create without a value is unchanged
        if (body.FoodGrade is not null && Actor() is var creator && !ProtectedAttributeGuard.IsAllowed(creator.ActorKind, creator.Source))
        {
            await Refusals().WriteRequiredAsync(new AuditEntry(FoodGradeRules.RefusedEvent, InventoryEntityTypes.Part, Guid.Empty, null,
                new { part_number = NormalizeNumber(body.PartNumber), attempted = body.FoodGrade, route = "part_create", code = ProtectedAttributeGuard.Code,
                    actor_kind = ActorKinds.ToDb(creator.ActorKind), source = creator.Source }), ct);
            throw new CodedException(403, ProtectedAttributeGuard.Code, "Food grade can only be set by a person.");
        }

        var number = NormalizeNumber(body.PartNumber);
        await ValidateAsync(body, number, null, ct);
        var now = clock.UtcNow;
        var part = new Part
        {
            OrgId = org, Id = Ids.New(), PartNumber = number, Description = body.Description.Trim(), Manufacturer = Trim(body.Manufacturer),
            ManufacturerPartNumber = Trim(body.ManufacturerPartNumber), CategoryId = body.CategoryId, BaseUnitId = body.BaseUnitId, Hazardous = body.Hazardous,
            ShelfLifeDays = body.ShelfLifeDays, CountTier = body.CountTier, FoodGrade = body.FoodGrade, CriticalityDerived = CriticalityBands.C, ShortCode = await numbering.NextAsync(InventoryNumbering.PartCode, null, ct),
            Status = PartStates.Active, CreatedActorKind = access.IsSystem ? LedgerActorKinds.System : LedgerActorKinds.Human,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartCreated, InventoryEntityTypes.Part, part.Id, null, Snapshot(part)), ct);
        return (await ViewAsync(part, ct), true);
    }

    public async Task<PartView> EditAsync(Guid id, PartBody body, CancellationToken ct)
    {
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        if (part.Status != PartStates.Active) throw new CodedException(409, InventoryErrors.PartRetired, "A retired part cannot be edited; reactivate it first.");
        // Run 15 R5 (FDA-09, F1617; spec Pack D R5 4.5): food_grade is protected: a CHANGED value through the part edit is refused 422 with one
        // refusal row in its own unit (the same value, or an omitted key, is no change); its one change path is SetFoodGradeAsync. Every pack state.
        if (body.FoodGradeGiven && body.FoodGrade != part.FoodGrade)
        {
            await Refusals().WriteAsync(new AuditEntry(FoodGradeRules.RefusedEvent, InventoryEntityTypes.Part, part.Id, new { food_grade = part.FoodGrade },
                new { part_id = part.Id, attempted = body.FoodGrade, route = "part_edit", code = FoodGradeRules.ProtectedCode, actor_kind = ActorKinds.ToDb(Actor().ActorKind) }), ct);
            throw new CodedException(422, FoodGradeRules.ProtectedCode, FoodGradeRules.ProtectedText);
        }

        if (body.RowVersion is { } rv && rv != part.RowVersion) throw new ConcurrencyException(await ViewAsync(part, ct));
        var number = NormalizeNumber(body.PartNumber);
        if (part.FirstTransactionAt is not null)
        {
            if (!string.Equals(number, part.PartNumber, StringComparison.Ordinal))
                throw new CodedException(409, InventoryErrors.PartNumberFrozen, "The part number cannot change after stock has moved on this part.");
            if (body.BaseUnitId != part.BaseUnitId)
                throw new CodedException(409, InventoryErrors.UnitFrozen, "The base unit cannot change after stock has moved on this part.");
        }

        await ValidateAsync(body, number, part.Id, ct);
        var before = Snapshot(part);
        part.PartNumber = number;
        part.Description = body.Description.Trim();
        part.Manufacturer = Trim(body.Manufacturer);
        part.ManufacturerPartNumber = Trim(body.ManufacturerPartNumber);
        part.CategoryId = body.CategoryId;
        part.BaseUnitId = body.BaseUnitId;
        part.Hazardous = body.Hazardous;
        part.ShelfLifeDays = body.ShelfLifeDays;
        part.CountTier = body.CountTier;
        // Run 15 R5 (F1617): the part edit never changes food_grade (a changed value was refused above; the same value or an omitted key keeps it)
        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, part.Id, before, Snapshot(part)), ct);
        return await ViewAsync(part, ct);
    }

    /// <summary>
    /// Run 15 R5 (FDA-09, F1617; spec Pack D R5 4.5, 9.2): the one change path of the protected food_grade attribute (true, false or null = not
    /// recorded). Another organization's or an unknown part is the unknown-id 404 first; a non-person actor (or a person through an import, rule,
    /// sync, AI or system source) is refused 403 protected_attribute_person_only with one inventory.part.foodgrade_refused row in its own unit;
    /// a reason of 3 to 500 characters and the row version are required (a stale one 409; the part row is locked first so two changes at once
    /// give one winner). One inventory.part.foodgrade_changed row with the old and new value, the actor kind and the reason.
    /// </summary>
    public async Task<PartView> SetFoodGradeAsync(Guid partId, SetFoodGrade req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!await db.Set<Part>().AsNoTracking().AnyAsync(x => x.Id == partId, ct)) throw new NotFoundException("Part");
        var actor = Actor();
        if (!ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await Refusals().WriteAsync(new AuditEntry(FoodGradeRules.RefusedEvent, InventoryEntityTypes.Part, partId, null,
                new { part_id = partId, attempted = req.Value, route = "food_grade", code = ProtectedAttributeGuard.Code, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source }), ct);
            throw new CodedException(403, ProtectedAttributeGuard.Code, "Food grade can only be changed by a person.");
        }

        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < FoodGradeRules.ReasonMin or > FoodGradeRules.ReasonMax)
            throw new ValidationException("reason", $"Give a reason of {FoodGradeRules.ReasonMin} to {FoodGradeRules.ReasonMax} characters.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.part WHERE id = {partId} FOR UPDATE", ct);
        var part = await db.Set<Part>().SingleAsync(x => x.Id == partId, ct);
        await db.Entry(part).ReloadAsync(ct);
        // spec 4.5 / 9.2: a stale row version is 409 (two changes at once: one wins); the loser reloads and decides again
        if (rv != part.RowVersion)
            throw new CodedException(409, FoodGradeRules.StaleCode, "Food grade changed since you loaded the part; reload and decide again.",
                new Dictionary<string, object?> { ["current"] = await ViewAsync(part, ct) });
        var old = part.FoodGrade;
        part.FoodGrade = req.Value;
        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(FoodGradeRules.ChangedEvent, InventoryEntityTypes.Part, part.Id, new { food_grade = old },
            new { part_id = part.Id, part.PartNumber, food_grade = req.Value, old_value = old, new_value = req.Value, actor_kind = ActorKinds.ToDb(actor.ActorKind), reason }, reason), ct);
        return await ViewAsync(part, ct);
    }

    private IActorContext Actor() => (IActorContext)services.GetService(typeof(IActorContext))!;

    private IRefusalAudit Refusals() => (IRefusalAudit)services.GetService(typeof(IRefusalAudit))!;

    public async Task<PartView> TransitionAsync(Guid id, PartTransitionRequest req, CancellationToken ct)
    {
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new ValidationException("reason", "Give a reason of 3 to 500 characters.");
        switch (req.Transition)
        {
            case PartStates.Retire when part.Status == PartStates.Active:
                var stock = await db.Set<StockBalance>().Where(b => b.PartId == part.Id && b.OnHand != 0)
                    .Join(db.Set<StockLocation>(), b => b.BinId, l => l.Id, (b, l) => new { binId = l.Id, binCode = l.Code, onHand = b.OnHand }).ToListAsync(ct);
                if (stock.Count > 0)
                    throw new CodedException(409, InventoryErrors.PartHasStock, "This part still has stock on hand; move, adjust or scrap it before retiring.",
                        new Dictionary<string, object?> { ["bins"] = stock });
                var open = await db.Set<StockReservation>().CountAsync(r => r.PartId == part.Id && (r.State == "active" || r.State == "flagged_aged"), ct);
                if (open > 0)
                    throw new CodedException(409, InventoryErrors.HasOpenReservations, "This part is reserved for open work; release the reservations first.",
                        new Dictionary<string, object?> { ["reservations"] = open });
                part.Status = PartStates.Retired;
                part.RetiredAt = clock.UtcNow;
                part.RetiredBy = access.ActorId;
                part.RetiredReason = reason;
                Touch(part);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(InventoryEvents.PartRetired, InventoryEntityTypes.Part, part.Id, new { status = PartStates.Active },
                    new { status = PartStates.Retired, part.PartNumber }, reason), ct);
                break;
            case PartStates.Reactivate when part.Status == PartStates.Retired:
                if (await db.Set<Part>().AnyAsync(x => x.Id != part.Id && x.Status == PartStates.Active && x.PartNumberKey == part.PartNumberKey, ct))
                    throw new CodedException(422, InventoryErrors.PartNumberTaken, $"Another active part already uses the number {part.PartNumber}.");
                part.Status = PartStates.Active;
                part.RetiredAt = null;
                part.RetiredBy = null;
                part.RetiredReason = null;
                Touch(part);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(InventoryEvents.PartReactivated, InventoryEntityTypes.Part, part.Id, new { status = PartStates.Retired },
                    new { status = PartStates.Active, part.PartNumber }, reason), ct);
                break;
            default:
                throw new CodedException(409, InventoryErrors.PartInvalidTransition, $"The part is {part.Status}; this change is not possible now.",
                    new Dictionary<string, object?> { ["allowed"] = Allowed(part) });
        }

        return await ViewAsync(part, ct);
    }

    public async Task<PartView> OverrideCriticalityAsync(Guid id, CriticalityRequest req, CancellationToken ct)
    {
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length is < 3 or > 500)
            throw new CodedException(422, InventoryErrors.CriticalityReasonRequired, "Give a reason of 3 to 500 characters for the criticality override.");
        if (req.Override is not null && !CriticalityBands.IsBand(req.Override)) throw new ValidationException("override", "Choose A, B or C, or clear the override.");
        var before = new { part.CriticalityOverride, effective = Effective(part) };
        if (req.Override is null)
        {
            part.CriticalityOverride = null;
            part.CriticalityOverrideReason = null;
            part.CriticalityOverrideBy = null;
            part.CriticalityOverrideAt = null;
        }
        else
        {
            part.CriticalityOverride = req.Override;
            part.CriticalityOverrideReason = reason;
            part.CriticalityOverrideBy = access.ActorId;
            part.CriticalityOverrideAt = clock.UtcNow;
        }

        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartCriticalityOverridden, InventoryEntityTypes.Part, part.Id, before,
            new { part.CriticalityOverride, effective = Effective(part), part.CriticalityDerived }, reason), ct);
        return await ViewAsync(part, ct);
    }

    public async Task<ConversionView> AddConversionAsync(Guid id, ConversionBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        if (part.Status != PartStates.Active) throw new CodedException(409, InventoryErrors.PartRetired, "A retired part cannot get a new unit.");
        if (body.FactorToBase <= 0) throw new CodedException(422, InventoryErrors.FactorNotPositive, "The conversion factor must be greater than zero.");
        if (!StockMath.FitsScale(body.FactorToBase, 6)) throw new ValidationException("factorToBase", "The factor takes at most 6 decimals.");
        if (body.UnitId == part.BaseUnitId) throw new CodedException(422, InventoryErrors.ConversionSameAsBase, "The base unit needs no conversion.");
        if (!body.ForPurchase && !body.ForIssue) throw new ValidationException("forPurchase", "Use the unit for purchasing, issuing or both.");
        var unit = await db.Set<UnitOfMeasure>().SingleOrDefaultAsync(u => u.Id == body.UnitId && u.Active, ct) ?? throw new ValidationException("unitId", "Choose an active unit.");
        if (await db.Set<PartUomConversion>().AnyAsync(c => c.PartId == part.Id && c.UnitId == unit.Id && c.RetiredAt == null, ct))
            throw new CodedException(409, InventoryErrors.ConversionUnitInUse, $"The part already has a conversion for {unit.Code}.");
        // spec 4.3: after the first transaction a unit already seen on the part never gets a second factor (a frozen conversion is never edited)
        if (part.FirstTransactionAt is not null && await db.Set<StockTransaction>().AnyAsync(t => t.PartId == part.Id && t.EnteredUnitId == unit.Id, ct))
            throw new CodedException(409, InventoryErrors.ConversionUnitInUse, $"{unit.Code} was already used on this part with another factor.");
        var now = clock.UtcNow;
        var row = new PartUomConversion
        {
            OrgId = org, Id = Ids.New(), PartId = part.Id, UnitId = unit.Id, FactorToBase = body.FactorToBase, ForPurchase = body.ForPurchase, ForIssue = body.ForIssue,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ConversionAdded, InventoryEntityTypes.Conversion, row.Id, null,
            new { partId = part.Id, part.PartNumber, unit = unit.Code, body.FactorToBase, body.ForPurchase, body.ForIssue }), ct);
        return new ConversionView(row.Id, unit.Id, unit.Code, row.FactorToBase, row.ForPurchase, row.ForIssue, false);
    }

    public async Task<PartView> RetireConversionAsync(Guid id, Guid conversionId, CancellationToken ct)
    {
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var row = await db.Set<PartUomConversion>().SingleOrDefaultAsync(c => c.Id == conversionId && c.PartId == id && c.RetiredAt == null, ct) ?? throw new NotFoundException("Conversion");
        if (await db.Set<StockTransaction>().AnyAsync(t => t.PartId == id && t.EnteredUnitId == row.UnitId, ct))
            throw new CodedException(409, InventoryErrors.ConversionInUse, "This unit was used in a stock movement; the conversion stays.");
        row.RetiredAt = clock.UtcNow;
        row.RetiredBy = access.ActorId;
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, part.Id, new { conversion = row.Id }, new { conversionRetired = row.Id }), ct);
        return await ViewAsync(part, ct);
    }

    public async Task<SupplierNumberView> AddSupplierNumberAsync(Guid id, SupplierNumberBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var name = Trim(body.SupplierName);
        var number = Trim(body.SupplierPartNumber);
        if (name is null && body.VendorId is null) throw new ValidationException("supplierName", "Name the supplier.");
        if (number is null || number.Length > 64) throw new ValidationException("supplierPartNumber", "Enter the supplier part number (up to 64 characters).");
        if (name is { Length: > 120 }) throw new ValidationException("supplierName", "The supplier name is at most 120 characters.");
        var key = number.ToLowerInvariant();
        if (await db.Set<PartSupplierNumber>().AnyAsync(s => s.PartId == id && s.RetiredAt == null && s.SupplierPartNumberKey == key &&
                                                              (s.VendorId == body.VendorId && body.VendorId != null || (s.SupplierName != null && name != null && s.SupplierName.ToLower() == name.ToLower())), ct))
            throw new CodedException(422, InventoryErrors.CodeTaken, "This supplier part number is already on the part.");
        var now = clock.UtcNow;
        var row = new PartSupplierNumber
        {
            OrgId = org, Id = Ids.New(), PartId = id, SupplierName = name, VendorId = body.VendorId, SupplierPartNumber = number, Note = Trim(body.Note),
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(row);
        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, id, null, new { supplierNumberAdded = number, supplier = name }), ct);
        return new SupplierNumberView(row.Id, row.SupplierName, row.VendorId, row.SupplierPartNumber, row.Note);
    }

    public async Task<PartView> RetireSupplierNumberAsync(Guid id, Guid supplierNumberId, CancellationToken ct)
    {
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var row = await db.Set<PartSupplierNumber>().SingleOrDefaultAsync(s => s.Id == supplierNumberId && s.PartId == id && s.RetiredAt == null, ct)
                  ?? throw new NotFoundException("Supplier part number");
        row.RetiredAt = clock.UtcNow;
        row.RetiredBy = access.ActorId;
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = access.ActorId;
        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, id, new { supplierNumber = row.SupplierPartNumber }, new { supplierNumberRemoved = row.Id }), ct);
        return await ViewAsync(part, ct);
    }

    public async Task<PartView> SetStoreroomAsync(Guid id, Guid storeroomId, StoreroomSettingBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var room = await db.Set<StockLocation>().SingleOrDefaultAsync(l => l.Id == storeroomId && l.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
        await access.EnsureAsync(Actions.Edit, room.SiteId, "Storeroom", "You cannot change stocking levels at this site.", ct);
        if (body.MinQuantity is < 0 || body.MaxQuantity is < 0 || body.SafetyStock is < 0) throw new ValidationException("minQuantity", "Stocking levels cannot be negative.");
        if (body.MinQuantity is { } mn && body.MaxQuantity is { } mx && mx < mn) throw new CodedException(422, InventoryErrors.MaxBelowMin, "The maximum cannot be below the minimum.");
        if (body.LeadTimeDays is < 0 or > MaxLeadTimeDays) throw new ValidationException("leadTimeDays", $"The lead time is 0 to {MaxLeadTimeDays} days.");
        foreach (var (name, v) in new[] { ("minQuantity", body.MinQuantity), ("maxQuantity", body.MaxQuantity), ("safetyStock", body.SafetyStock) })
            if (v is { } x && !StockMath.FitsScale(x, StockMath.QuantityScale)) throw new CodedException(422, InventoryErrors.ScaleExceeded, $"{name} takes at most 4 decimals.");
        if (body.DefaultBinId is { } bin && !await db.Set<StockLocation>().AnyAsync(l => l.Id == bin && l.ParentId == room.Id && l.Status == LocationStates.Active, ct))
            throw new ValidationException("defaultBinId", "Choose an open bin of this storeroom.");
        var row = await db.Set<PartStoreroomSetting>().SingleOrDefaultAsync(s => s.PartId == id && s.StoreroomId == storeroomId, ct);
        var before = row is null ? null : new { row.MinQuantity, row.MaxQuantity, row.LeadTimeDays, row.SafetyStock, row.ReorderEnabled, row.DefaultBinId };
        var now = clock.UtcNow;
        if (row is null)
        {
            row = new PartStoreroomSetting { OrgId = org, Id = Ids.New(), PartId = id, StoreroomId = storeroomId, CreatedAt = now, CreatedBy = access.ActorId };
            db.Add(row);
        }

        row.MinQuantity = body.MinQuantity;
        row.MaxQuantity = body.MaxQuantity;
        row.LeadTimeDays = body.LeadTimeDays;
        row.SafetyStock = body.SafetyStock;
        row.ReorderEnabled = body.ReorderEnabled;
        row.DefaultBinId = body.DefaultBinId;
        row.UpdatedAt = now;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.StoreroomSetting, row.Id, before,
            new { partId = id, storeroom = room.Code, body.MinQuantity, body.MaxQuantity, body.LeadTimeDays, body.SafetyStock, body.ReorderEnabled, body.DefaultBinId }, null, room.SiteId), ct);
        return await ViewAsync(part, ct);
    }

    public async Task<IReadOnlyList<BinStockRow>> StockAsync(Guid id, CancellationToken ct)
    {
        _ = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = from b in db.Set<StockBalance>().Where(b => b.PartId == id)
                join l in db.Set<StockLocation>() on b.BinId equals l.Id
                join s in db.Set<StockLocation>() on l.ParentId equals s.Id
                select new { b.OnHand, BinId = l.Id, BinCode = l.Code, l.SiteId, BinStatus = l.Status, StoreroomId = s.Id, StoreroomCode = s.Code, StoreroomName = s.Name };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        var rows = await q.OrderBy(x => x.StoreroomCode).ThenBy(x => x.BinCode).ToListAsync(ct);
        var reserved = await ReservedByStoreroomAsync([id], ct);
        // reserved is held per storeroom (D10): shown on the storeroom's first bin row so the column sums correctly
        var shown = new HashSet<Guid>();
        return rows.Select(r =>
        {
            var res = shown.Add(r.StoreroomId) ? reserved.GetValueOrDefault((id, r.StoreroomId)) : 0m;
            return new BinStockRow(r.StoreroomId, r.StoreroomCode, r.StoreroomName, r.BinId, r.BinCode, r.SiteId, r.OnHand, res, r.OnHand - res, r.BinStatus);
        }).ToList();
    }

    public async Task<IReadOnlyList<UsedOnRow>> UsedOnAsync(Guid id, CancellationToken ct)
    {
        _ = await db.Set<Part>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Part");
        var rows = await BomAssetsAsync([id], ct);
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        return rows.Where(r => sites is null || (r.SiteId is { } s && sites.Contains(s)))
            .Select(r => new UsedOnRow(r.AssetId, r.AssetName, r.ShortCode, r.Quantity, r.Band)).ToList();
    }

    // ------------------------------------------------------------------ IPartCatalog

    public async Task<PartRef?> FindAsync(Guid partId, CancellationToken ct = default) =>
        await db.Set<Part>().Where(p => p.Id == partId)
            .Select(p => new PartRef(p.Id, p.PartNumber, p.Description, p.Status, p.Hazardous, p.ShortCode, p.BaseUnitId)).SingleOrDefaultAsync(ct);

    /// <summary>D7, A4: derived = the highest band among the non-retired assets whose bill of materials lists the part; none = C.</summary>
    public async Task RecomputeCriticalityAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (partIds.Count == 0) return;
        var assets = await BomAssetsAsync(partIds, ct);
        var parts = await db.Set<Part>().Where(p => partIds.Contains(p.Id)).ToListAsync(ct);
        var fallback = await TextAsync(InventoryRules.CountTierSet, InventoryRules.DefaultBand, CriticalityBands.C, ct);
        foreach (var p in parts)
        {
            var derived = CriticalityBands.Highest(assets.Where(a => a.PartId == p.Id).Select(a => a.Band)) ?? fallback;
            if (derived == p.CriticalityDerived) continue;
            var before = p.CriticalityDerived;
            p.CriticalityDerived = derived;
            Touch(p);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, p.Id, new { criticalityDerived = before },
                new { criticalityDerived = derived, cause = "bill_of_materials", actorKind = LedgerActorKinds.Rule }), ct);
        }
    }

    // ------------------------------------------------------------------ helpers

    private sealed record BomAsset(Guid PartId, Guid AssetId, string AssetName, string ShortCode, Guid? SiteId, decimal Quantity, string? Band);

    private async Task<List<BomAsset>> BomAssetsAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct)
    {
        var rows = await (from l in db.Set<AssetBomLine>()
                          join a in db.Set<Asset>() on l.AssetId equals a.Id
                          join lv in db.Set<CriticalityLevel>() on a.CriticalityLevelId equals lv.Id into levels
                          from lv in levels.DefaultIfEmpty()
                          where l.PartId != null && partIds.Contains(l.PartId!.Value) && a.Status != "retired" && a.Status != "disposed"
                          select new { PartId = l.PartId!.Value, a.Id, a.Name, a.ShortCode, a.LocationId, a.SafetyCritical, Rank = lv == null ? (short?)null : lv.Rank, l.Quantity })
            .ToListAsync(ct);
        var aRanks = await RanksAsync(InventoryRules.BandARanks, ct);
        var bRanks = await RanksAsync(InventoryRules.BandBRanks, ct);
        var safety = await TextAsync(InventoryRules.CountTierSet, InventoryRules.SafetyCriticalBand, CriticalityBands.A, ct);
        var fallback = await TextAsync(InventoryRules.CountTierSet, InventoryRules.DefaultBand, CriticalityBands.C, ct);
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var siteOf = await (from c in db.Set<LocationClosure>()
                            join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                            where locIds.Contains(c.DescendantId) && n.IsRoot
                            select new { c.DescendantId, Site = n.Id }).ToListAsync(ct);
        return rows.Select(r =>
        {
            var band = r.SafetyCritical ? safety
                : r.Rank is { } k && aRanks.Contains(k) ? CriticalityBands.A
                : r.Rank is { } k2 && bRanks.Contains(k2) ? CriticalityBands.B
                : fallback;
            return new BomAsset(r.PartId, r.Id, r.Name, r.ShortCode, siteOf.FirstOrDefault(s => s.DescendantId == r.LocationId)?.Site, r.Quantity, band);
        }).ToList();
    }

    private async Task<HashSet<int>> RanksAsync(string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(InventoryRules.CountTierSet, key, null, ct);
        var json = v?.Json;
        if (string.IsNullOrWhiteSpace(json)) return [];
        return System.Text.Json.JsonSerializer.Deserialize<int[]>(json)?.ToHashSet() ?? [];
    }

    private async Task<string> TextAsync(string set, string key, string fallback, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(set, key, null, ct);
        if (v?.Text is { Length: > 0 } t) return t;
        if (v?.Json is { Length: > 0 } j) return System.Text.Json.JsonSerializer.Deserialize<string>(j) ?? fallback;
        return fallback;
    }

    internal sealed record Qty(decimal OnHand, decimal Reserved, decimal OnOrder, decimal InTransit, bool BelowMin);

    /// <summary>Spec 7.2: on hand = the bins of the caller's visible sites; reserved per storeroom (D10); on order from Purchasing (R3); in transit (R2).</summary>
    private async Task<Dictionary<Guid, Qty>> QuantitiesAsync(List<Guid> partIds, Guid? storeroomId, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = from b in db.Set<StockBalance>().Where(b => partIds.Contains(b.PartId))
                join l in db.Set<StockLocation>() on b.BinId equals l.Id
                select new { b.PartId, b.OnHand, l.SiteId, StoreroomId = l.ParentId!.Value };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        if (storeroomId is { } sid) q = q.Where(x => x.StoreroomId == sid);
        var bal = await q.ToListAsync(ct);
        var visibleRooms = await db.Set<StockLocation>().Where(l => l.Kind == LocationStates.Storeroom && (sites == null || sites.Contains(l.SiteId)) && (storeroomId == null || l.Id == storeroomId))
            .Select(l => l.Id).ToListAsync(ct);
        var reserved = await ReservedByStoreroomAsync(partIds, ct);
        var ordered = await onOrder.OnOrderAsync(partIds, ct);
        // R2 (INV-13): in transit into the visible storerooms (resolved lazily: AvailabilityService depends on the reservation side, not on parts)
        var transit = await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<AvailabilityService>(services)
            .InTransitAsync(partIds, visibleRooms, ct);
        var settings = await db.Set<PartStoreroomSetting>().Where(s => partIds.Contains(s.PartId) && s.MinQuantity != null && visibleRooms.Contains(s.StoreroomId)).ToListAsync(ct);
        var result = new Dictionary<Guid, Qty>();
        foreach (var id in partIds)
        {
            var onHand = bal.Where(b => b.PartId == id).Sum(b => b.OnHand);
            var res = reserved.Where(r => r.Key.PartId == id && visibleRooms.Contains(r.Key.StoreroomId)).Sum(r => r.Value);
            var ord = ordered.Where(r => r.Key.PartId == id && visibleRooms.Contains(r.Key.StoreroomId)).Sum(r => r.Value);
            var below = settings.Where(s => s.PartId == id).Any(s => bal.Where(b => b.PartId == id && b.StoreroomId == s.StoreroomId).Sum(b => b.OnHand) < s.MinQuantity);
            result[id] = new Qty(onHand, res, ord, transit.GetValueOrDefault(id), below);
        }

        return result;
    }

    private async Task<Dictionary<(Guid PartId, Guid StoreroomId), decimal>> ReservedByStoreroomAsync(List<Guid> partIds, CancellationToken ct) =>
        (await db.Set<StockReservation>().Where(r => partIds.Contains(r.PartId) && (r.State == "active" || r.State == "flagged_aged"))
            .GroupBy(r => new { r.PartId, r.StoreroomId }).Select(g => new { g.Key.PartId, g.Key.StoreroomId, Held = g.Sum(r => r.Quantity - r.FulfilledQuantity) })
            .ToListAsync(ct)).ToDictionary(x => (x.PartId, x.StoreroomId), x => x.Held);

    private async Task<PartView> ViewAsync(Part p, CancellationToken ct)
    {
        var unit = await db.Set<UnitOfMeasure>().SingleAsync(u => u.Id == p.BaseUnitId, ct);
        var qty = (await QuantitiesAsync([p.Id], null, ct))[p.Id];
        var conversions = await (from c in db.Set<PartUomConversion>().Where(c => c.PartId == p.Id)
                                 join u in db.Set<UnitOfMeasure>() on c.UnitId equals u.Id
                                 orderby u.Code
                                 select new ConversionView(c.Id, c.UnitId, u.Code, c.FactorToBase, c.ForPurchase, c.ForIssue, c.RetiredAt != null)).ToListAsync(ct);
        var suppliers = await db.Set<PartSupplierNumber>().Where(s => s.PartId == p.Id && s.RetiredAt == null).OrderBy(s => s.SupplierName)
            .Select(s => new SupplierNumberView(s.Id, s.SupplierName, s.VendorId, s.SupplierPartNumber, s.Note)).ToListAsync(ct);
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var rooms = await (from s in db.Set<PartStoreroomSetting>().Where(s => s.PartId == p.Id)
                           join l in db.Set<StockLocation>() on s.StoreroomId equals l.Id
                           where sites == null || sites.Contains(l.SiteId)
                           select new StoreroomSettingView(l.Id, l.Code, l.SiteId, s.MinQuantity, s.MaxQuantity, s.LeadTimeDays, s.SafetyStock, s.ReorderEnabled, s.DefaultBinId))
            .ToListAsync(ct);
        PartCost? cost = null;
        PartValuationFigures? figure = null;
        var everywhereCosts = false;
        if (await access.CanSeeCostsAsync(ct))
        {
            cost = await db.Set<PartCost>().SingleOrDefaultAsync(c => c.PartId == p.Id, ct);
            figure = (await CostingReadService.FiguresAsync(db, [p.Id], ct)).GetValueOrDefault(p.Id); // Run 16 R1 (INV-14c)
            everywhereCosts = await access.CanSeeCostsEverywhereAsync(ct); // OR50
        }
        return new PartView(p.Id, p.PartNumber, p.Description, p.Manufacturer, p.ManufacturerPartNumber, p.CategoryId, p.BaseUnitId, unit.Code, unit.Scale, p.Hazardous,
            p.ShelfLifeDays, Effective(p), p.CriticalityDerived, p.CriticalityOverride, p.CriticalityOverrideReason, p.CountTier, p.CountTier ?? Effective(p) ?? CriticalityBands.C,
            p.ShortCode, p.Status, p.RetiredReason, p.FirstTransactionAt is not null, qty.OnHand, qty.Reserved, qty.OnHand - qty.Reserved, qty.OnOrder, qty.InTransit,
            cost?.AverageUnitCostUsd, cost?.LastReceiptUnitCostUsd, conversions, suppliers, rooms, Allowed(p), p.RowVersion)
        {
            FoodGrade = p.FoodGrade, CostingMethod = figure?.Method, NextIssueUnitCostUsd = everywhereCosts ? figure?.NextIssueUnitCostUsd : null, ValuationUnitCostUsd = everywhereCosts ? figure?.ValuationUnitCostUsd : null, /* OR50 */
            CostingSince = figure is null ? null : (await FifoCosting.LatestCutoverAsync(db, ct))?.EffectiveAt,
        };
    }

    private async Task ValidateAsync(PartBody body, string number, Guid? self, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (number.Length is < 1 or > 64 || number.Any(char.IsControl)) errors["partNumber"] = ["Enter a part number of 1 to 64 characters."];
        if (string.IsNullOrWhiteSpace(body.Description) || body.Description.Trim().Length > 200) errors["description"] = ["Enter a description of 1 to 200 characters."];
        if (body.Manufacturer is { Length: > 120 }) errors["manufacturer"] = ["The manufacturer is at most 120 characters."];
        if (body.ManufacturerPartNumber is { Length: > 64 }) errors["manufacturerPartNumber"] = ["The manufacturer part number is at most 64 characters."];
        if (body.ShelfLifeDays is < 1 or > MaxShelfLifeDays) errors["shelfLifeDays"] = [$"Shelf life is 1 to {MaxShelfLifeDays} days."];
        if (body.CountTier is not null && !CriticalityBands.IsBand(body.CountTier)) errors["countTier"] = ["Choose count tier A, B or C."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (!await db.Set<UnitOfMeasure>().AnyAsync(u => u.Id == body.BaseUnitId && u.Active, ct))
            throw new CodedException(422, InventoryErrors.BaseUnitInactive, "Choose an active base unit.");
        if (body.CategoryId is { } cat && !await (from v in db.Set<ConfigListValue>() join l in db.Set<ConfigList>() on v.ListId equals l.Id
                                                  where v.Id == cat && l.OwningArea == Areas.Inventory && l.Kind == "category" select v).AnyAsync(ct))
            throw new ValidationException("categoryId", "Choose a part category from the list.");
        var key = number.ToLowerInvariant();
        var clash = await db.Set<Part>().Where(p => p.Status == PartStates.Active && p.PartNumberKey == key && p.Id != self).Select(p => p.PartNumber).FirstOrDefaultAsync(ct);
        if (clash is not null)
            throw new CodedException(422, InventoryErrors.PartNumberTaken, $"The part number is already used by part {clash} (part numbers ignore case).");
    }

    private async Task<Dictionary<Guid, string>> CategoryLabelsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<ConfigListValue>().Where(v => list.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
    }

    private static string? Effective(Part p) => p.CriticalityOverride ?? p.CriticalityDerived;

    private static IReadOnlyList<string> Allowed(Part p) => p.Status == PartStates.Active ? [PartStates.Retire] : [PartStates.Reactivate];

    private static object Snapshot(Part p) => new
    {
        p.PartNumber, p.Description, p.Manufacturer, p.ManufacturerPartNumber, p.CategoryId, p.BaseUnitId, p.Hazardous, p.ShelfLifeDays, p.CountTier, p.ShortCode, p.Status,
        p.FoodGrade,
    };

    private void Touch(Part p)
    {
        p.UpdatedAt = clock.UtcNow;
        p.UpdatedBy = access.ActorId;
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
