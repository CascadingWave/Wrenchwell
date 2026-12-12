using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 5 R4 parts import (INV-33; Functional Spec Inventory v1 section 15; Addendum D22; fork K233) through the import framework (PLT-31),
/// template kind parts v1. Permission imports.create plus inventory.import, and inventory.create (a new part) or inventory.edit (a change) on
/// ALL sites (parts are organization-wide). The key is the part number, ignoring case and inner spaces: a row naming an existing active part
/// updates it (update mode) or is unchanged; in create-only mode a row that would change an existing part is an error. A cell left empty keeps
/// the stored value. Row errors: unknown unit or category, a retired part (part_retired), a base unit change after stock moved
/// (unit_frozen_by_history), a different factor for a unit the part already converts (conversion_factor_differs), an unknown storeroom
/// (storeroom_not_found). Every write goes through <see cref="PartService"/> (same validation and audit events as the screens). Undo retires
/// only parts the batch created that nothing refers to and no stock moved on; updates are not undone. One inventory.import.committed per
/// committed batch with the counts (never the rows). Max rows: rule inventory.import max_rows, in addition to the tenant limit.
/// </summary>
public sealed class PartImportTemplate(AppDbContext db, PartService parts, InventoryAccess access, IAuditWriter audit, RuleLookup rules, ILogger<PartImportTemplate> log)
    : IImportTemplate, IImportBatchObserver, IImportRowLimit
{
    public const string Kind = "parts";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 80;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("part_number", true, "The part number (1 to 64 characters); an existing part with this number (ignoring case) is updated.", "HB-M10-40"),
        new("description", true, "What the part is (1 to 200 characters).", "Hex bolt M10 x 40, zinc"),
        new("base_unit_code", true, "The unit stock is counted in (a unit code, for example each).", "each"),
        new("manufacturer", false, "The manufacturer (up to 120 characters).", "Boltline"),
        new("manufacturer_part_number", false, "The manufacturer's part number (up to 64 characters).", "BL-1040Z"),
        new("category", false, "Part category code or name from the list.", "fasteners"),
        new("hazardous", false, "yes or no (empty = no for a new part).", "no"),
        new("shelf_life_days", false, "Shelf life in days (1 to 3650).", null),
        new("supplier_name", false, "A supplier of the part; give it with supplier_part_number.", "Valley Supply"),
        new("supplier_part_number", false, "The supplier's number for the part (up to 64 characters).", "VS-10040"),
        new("conversion_unit_code", false, "Another unit the part is bought or issued in; give it with conversion_factor.", "box"),
        new("conversion_factor", false, "Base units in one conversion unit (greater than 0, up to 6 decimals).", "50"),
        new("storeroom_code", false, "A storeroom to set the stocking levels of; give it with min, max or lead time.", "MAIN"),
        new("min_quantity", false, "The minimum (reorder point) in the base unit at that storeroom.", "20"),
        new("max_quantity", false, "The maximum in the base unit at that storeroom (not below the minimum).", "100"),
        new("lead_time_days", false, "The lead time in days (0 to 730) at that storeroom.", "5"),
    ];

    public (string Area, string Action) Permission => (Areas.Inventory, Actions.Import);

    public Task<int> MaxRowsAsync(CancellationToken ct = default) => rules.IntAsync(InventoryImportRules.Set, InventoryImportRules.MaxRows, ct);

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var number = ImportCells.Text(values, "part_number");
        var key = number is null ? null : PartService.NormalizeNumber(number);
        var errors = new List<ImportMessage>();
        var description = ImportCells.Text(values, "description");
        var unitCode = ImportCells.Text(values, "base_unit_code");
        if (key is null) errors.Add(new("part_number", "The part number is required."));
        if (description is null) errors.Add(new("description", "The description is required."));
        if (unitCode is null) errors.Add(new("base_unit_code", "The base unit is required."));
        var hazardous = ImportCells.YesNo(values, "hazardous", errors);
        var shelf = ImportCells.Int(values, "shelf_life_days", errors, "the shelf life");
        var factor = ImportCells.Decimal(values, "conversion_factor", errors, "the conversion factor");
        var min = ImportCells.Decimal(values, "min_quantity", errors, "the minimum");
        var max = ImportCells.Decimal(values, "max_quantity", errors, "the maximum");
        var lead = ImportCells.Int(values, "lead_time_days", errors, "the lead time");
        var convUnitCode = ImportCells.Text(values, "conversion_unit_code");
        if ((convUnitCode is null) != (factor is null)) errors.Add(new("conversion_factor", "Give the conversion unit and its factor together."));
        var supplierName = ImportCells.Text(values, "supplier_name");
        var supplierNumber = ImportCells.Text(values, "supplier_part_number");
        if ((supplierName is null) != (supplierNumber is null)) errors.Add(new("supplier_part_number", "Give the supplier name and the supplier part number together."));
        var roomCode = ImportCells.Text(values, "storeroom_code");
        if (roomCode is null && (min is not null || max is not null || lead is not null)) errors.Add(new("storeroom_code", "Name the storeroom the stocking levels are for."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var unit = await ImportLookups.UnitAsync(db, unitCode!, ct);
        if (unit is null) errors.Add(new("base_unit_code", $"No active unit {unitCode}."));
        Guid? category = null;
        if (ImportCells.Text(values, "category") is { } catText)
        {
            category = await parts.CategoryAsync(catText, ct);
            if (category is null) errors.Add(new("category", $"No part category {catText} in the list."));
        }

        UnitOfMeasure? convUnit = null;
        if (convUnitCode is not null)
        {
            convUnit = await ImportLookups.UnitAsync(db, convUnitCode, ct);
            if (convUnit is null) errors.Add(new("conversion_unit_code", $"No active unit {convUnitCode}."));
        }

        StockLocation? room = null;
        if (roomCode is not null)
        {
            // CSE-R5-39 (K233, INV-33-AC9): the storeroom is looked up among the sites where the caller may import AND edit (view intersected with both);
            // a storeroom outside them reads exactly like a missing one
            var roomSites = ImportLookups.Intersect(await ImportLookups.UsableSitesAsync(access, Actions.Import, ct), await ImportLookups.UsableSitesAsync(access, Actions.Edit, ct));
            var (r, matches) = await ImportLookups.StoreroomAsync(db, roomCode, roomSites, ct);
            if (matches == 0) errors.Add(ImportLookups.StoreroomUnknown("storeroom_code", roomCode));
            else if (matches > 1) errors.Add(ImportLookups.StoreroomAmbiguous("storeroom_code", roomCode));
            room = r;
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var (existing, retired) = await parts.ByNumberAsync(key!, ct);
        if (existing is null && retired)
            return ImportRowOutcome.Fail(key, new ImportMessage("part_number", $"Part {key} is retired; reactivate it before importing it again ({InventoryImportErrors.PartRetired})."));

        string outcome;
        Part part;
        if (existing is null)
        {
            if (!await AllSitesAsync(Actions.Create, ct))
                return ImportRowOutcome.Fail(key, new ImportMessage(null, $"Creating parts needs the {Areas.Inventory}.{Actions.Create} permission at all sites."));
            part = await parts.ImportCreateAsync(new PartBody(key!, description!, ImportCells.Text(values, "manufacturer"), ImportCells.Text(values, "manufacturer_part_number"),
                category, unit!.Id, hazardous ?? false, shelf, null, null), ct);
            outcome = ImportOutcomes.Created;
        }
        else
        {
            part = existing;
            var body = new PartBody(part.PartNumber, description!, ImportCells.Text(values, "manufacturer") ?? part.Manufacturer,
                ImportCells.Text(values, "manufacturer_part_number") ?? part.ManufacturerPartNumber, category ?? part.CategoryId, unit!.Id, hazardous ?? part.Hazardous,
                shelf ?? part.ShelfLifeDays, part.CountTier, null) { FoodGrade = part.FoodGrade }; // Run 9 R6 (K715): an import update keeps food grade
            var changed = body.Description != part.Description || body.Manufacturer != part.Manufacturer || body.ManufacturerPartNumber != part.ManufacturerPartNumber
                          || body.CategoryId != part.CategoryId || body.BaseUnitId != part.BaseUnitId || body.Hazardous != part.Hazardous || body.ShelfLifeDays != part.ShelfLifeDays;
            if (changed && part.FirstTransactionAt is not null && body.BaseUnitId != part.BaseUnitId)
                return ImportRowOutcome.Fail(key, new ImportMessage("base_unit_code",
                    $"The base unit of part {part.PartNumber} cannot change after stock has moved on it ({InventoryImportErrors.UnitFrozen})."));
            var extras = await ExtrasDifferAsync(part, convUnit, factor, supplierName, supplierNumber, room, min, max, lead, ct);
            if (!changed && !extras) return new ImportRowOutcome(ImportOutcomes.Unchanged, InventoryEntityTypes.Part, part.Id, key, []);
            if (context.Mode != ImportModes.Update)
                return ImportRowOutcome.Fail(key, new ImportMessage("part_number",
                    $"Part {part.PartNumber} already exists and this row changes it; choose update existing to change it ({InventoryImportErrors.AlreadyExists})."));
            if (!await AllSitesAsync(Actions.Edit, ct))
                return ImportRowOutcome.Fail(key, new ImportMessage(null, $"Changing parts needs the {Areas.Inventory}.{Actions.Edit} permission at all sites."));
            if (changed) await parts.ImportEditAsync(part, body, ct);
            outcome = ImportOutcomes.Updated;
        }

        if (convUnit is not null) await parts.ImportConversionAsync(part, convUnit, factor!.Value, ct);
        if (supplierName is not null) await parts.ImportSupplierNumberAsync(part, supplierName, supplierNumber!, ct);
        if (room is not null) await parts.ImportStockingAsync(part, room, min, max, lead, ct);
        return new ImportRowOutcome(outcome, InventoryEntityTypes.Part, part.Id, key, []);
    }

    /// <summary>Whether the conversion, supplier number or stocking cells of the row differ from what the part already has (read only).</summary>
    private async Task<bool> ExtrasDifferAsync(Part part, UnitOfMeasure? convUnit, decimal? factor, string? supplierName, string? supplierNumber, StockLocation? room,
        decimal? min, decimal? max, int? lead, CancellationToken ct)
    {
        if (convUnit is not null && !await db.Set<PartUomConversion>().AnyAsync(c => c.PartId == part.Id && c.UnitId == convUnit.Id && c.RetiredAt == null && c.FactorToBase == factor, ct))
            return true;
        if (supplierName is not null)
        {
            var k = supplierNumber!.Trim().ToLowerInvariant();
            var n = supplierName.Trim().ToLower();
            if (!await db.Set<PartSupplierNumber>().AnyAsync(s => s.PartId == part.Id && s.RetiredAt == null && s.SupplierPartNumberKey == k && s.SupplierName != null && s.SupplierName.ToLower() == n, ct))
                return true;
        }

        if (room is null) return false;
        var row = await db.Set<PartStoreroomSetting>().AsNoTracking().FirstOrDefaultAsync(s => s.PartId == part.Id && s.StoreroomId == room.Id, ct);
        if (row is null) return min is not null || max is not null || lead is not null;
        return (min is not null && min != row.MinQuantity) || (max is not null && max != row.MaxQuantity) || (lead is not null && lead != row.LeadTimeDays);
    }

    private async Task<bool> AllSitesAsync(string action, CancellationToken ct) => await access.SitesAsync(Areas.Inventory, action, ct) is null;

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        targetRecordType == InventoryEntityTypes.Part ? parts.ImportUndoBlockerAsync(targetRecordId, ct) : Task.FromResult<string?>("this row created no part.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        targetRecordType == InventoryEntityTypes.Part ? parts.ImportUndoAsync(targetRecordId, reason, ct) : Task.CompletedTask;

    /// <summary>One inventory.import.committed per committed batch: the kind, file name and counts, never the rows.</summary>
    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ImportCommitted, ImportEntityTypes.Batch, batch.BatchId, null, new
        {
            kind = Kind, batchNumber = batch.BatchNumber, fileName = batch.FileName, created = batch.Created, updated = batch.Updated, unchanged = batch.Unchanged,
            errors = batch.Errors, skipBadRows = batch.SkipBadRows,
        }, "Parts imported"), ct);
        log.LogInformation("Parts import {BatchId} committed: {Created} created, {Updated} updated, {Errors} not imported", batch.BatchId, batch.Created, batch.Updated, batch.Errors);
    }
}
