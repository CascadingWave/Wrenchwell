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
/// Run 5 R4 stock levels import (INV-33; Functional Spec Inventory v1 section 15.3; Addendum D22; fork K233), template kind stock_levels v1:
/// the quantity a bin should hold. Permission imports.create plus inventory.import; each row only at a site where the caller holds
/// inventory.import AND inventory.view. A storeroom outside those sites is the row error storeroom_not_found, worded exactly like a storeroom
/// that does not exist (never revealed; the O1/O2 lesson of PmScheduleImport). Every quantity goes through the stock ledger
/// (<see cref="IStockService"/>; never a raw insert): no ledger row yet for the part in the bin = ONE opening row (inventory.stock.opened);
/// otherwise the difference to the bin's on hand as ONE adjust row (reason "Import", inventory.stock.adjusted); equal = unchanged and nothing
/// posted. Quantities convert to the base unit exactly (StockMath; an inexact conversion is refused unless the organization allows it). Undo
/// reverses each ledger row the batch posted through the ledger (a linked adjust row) while no later movement of that part in that bin
/// exists. One inventory.import.committed per committed batch (counts only). Max rows: rule inventory.import max_rows.
/// </summary>
public sealed class StockLevelImportTemplate(AppDbContext db, IStockService ledger, InventoryAccess access, IAuditWriter audit, RuleLookup rules, ILogger<StockLevelImportTemplate> log)
    : IImportTemplate, IImportBatchObserver, IImportRowLimit
{
    public const string Kind = "stock_levels";
    private const string ImportReasonText = "Import";
    private const string ImportReasonCode = "import";

    private IReadOnlySet<Guid>? _sites;
    private bool _sitesRead;

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 90;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("part_number", true, "The part number of an active part.", "HB-M10-40"),
        new("storeroom_code", true, "The storeroom code at one of your sites.", "MAIN"),
        new("bin_code", false, "The bin in that storeroom (empty = the storeroom's default bin code, MAIN unless your organization changed it).", "A-01"),
        new("quantity", true, "The quantity the bin holds now (0 or more), in unit_code.", "40"),
        new("unit_code", false, "The unit of the quantity (empty = the part's base unit); another unit needs a conversion on the part.", "each"),
        new("unit_cost_usd", false, "Unit cost in USD of an opening quantity (up to 4 decimals; needs the cost permission).", "0.42"),
        new("expires_on", false, "Expiry date of the stock (yyyy-mm-dd).", null),
        new("reason", false, "Why (3 to 500 characters); stored with the ledger row.", "Opening count"),
    ];

    public (string Area, string Action) Permission => (Areas.Inventory, Actions.Import);

    public Task<int> MaxRowsAsync(CancellationToken ct = default) => rules.IntAsync(InventoryImportRules.Set, InventoryImportRules.MaxRows, ct);

    private async Task<IReadOnlySet<Guid>?> SitesAsync(CancellationToken ct)
    {
        if (_sitesRead) return _sites;
        _sites = await ImportLookups.UsableSitesAsync(access, Actions.Import, ct);
        _sitesRead = true;
        return _sites;
    }

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var number = ImportCells.Text(values, "part_number");
        var key = number is null ? null : PartService.NormalizeNumber(number);
        var roomCode = ImportCells.Text(values, "storeroom_code");
        var errors = new List<ImportMessage>();
        if (key is null) errors.Add(new("part_number", "The part number is required."));
        if (roomCode is null) errors.Add(new("storeroom_code", "The storeroom is required."));
        var quantity = ImportCells.Decimal(values, "quantity", errors, "the quantity");
        if (ImportCells.Text(values, "quantity") is null) errors.Add(new("quantity", "The quantity is required."));
        else if (quantity is < 0) errors.Add(new("quantity", "The quantity cannot be negative."));
        var cost = ImportCells.Decimal(values, "unit_cost_usd", errors, "the unit cost");
        if (cost is { } c && (c < 0 || !StockMath.FitsScale(c, StockMath.UnitCostScale))) errors.Add(new("unit_cost_usd", "Enter a unit cost of 0 or more with at most 4 decimals."));
        var expires = ImportCells.Date(values, "expires_on", errors);
        var reason = ImportCells.Text(values, "reason");
        if (reason is { Length: < 3 or > 500 }) errors.Add(new("reason", "The reason is 3 to 500 characters."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        // the storeroom first, among the caller's import sites only: an out-of-site storeroom reads exactly like a missing one
        var (room, matches) = await ImportLookups.StoreroomAsync(db, roomCode!, await SitesAsync(ct), ct);
        if (matches == 0) return ImportRowOutcome.Fail(key, ImportLookups.StoreroomUnknown("storeroom_code", roomCode!));
        if (matches > 1) return ImportRowOutcome.Fail(key, ImportLookups.StoreroomAmbiguous("storeroom_code", roomCode!));
        var binCode = ImportCells.Text(values, "bin_code") ?? await DefaultBinCodeAsync(ct);
        var binKey = binCode.ToLowerInvariant();
        var bin = await db.Set<StockLocation>().AsNoTracking()
            .FirstOrDefaultAsync(l => l.Kind == LocationStates.Bin && l.ParentId == room!.Id && l.Status == LocationStates.Active && l.CodeKey == binKey, ct);
        if (bin is null) return ImportRowOutcome.Fail(key, new ImportMessage("bin_code", $"No open bin {binCode} in storeroom {room!.Code} ({InventoryImportErrors.BinNotFound})."));

        var partKey = key!.ToLowerInvariant();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => p.PartNumberKey == partKey).ToListAsync(ct);
        var part = parts.FirstOrDefault(p => p.Status == PartStates.Active);
        if (part is null)
        {
            return ImportRowOutcome.Fail(key, parts.Count > 0
                ? new ImportMessage("part_number", $"Part {key} is retired; stock cannot be loaded on it ({InventoryImportErrors.PartRetired}).")
                : new ImportMessage("part_number", $"No part {key} ({InventoryImportErrors.PartNotFound})."));
        }

        var baseUnit = await db.Set<UnitOfMeasure>().AsNoTracking().FirstAsync(u => u.Id == part.BaseUnitId, ct);
        decimal target;
        var unitCode = ImportCells.Text(values, "unit_code");
        if (unitCode is null || string.Equals(unitCode, baseUnit.Code, StringComparison.OrdinalIgnoreCase))
        {
            if (!StockMath.FitsScale(quantity!.Value, baseUnit.Scale))
                return ImportRowOutcome.Fail(key, new ImportMessage("quantity", $"The unit {baseUnit.Code} takes at most {baseUnit.Scale} decimals."));
            target = quantity.Value;
        }
        else
        {
            var unit = await ImportLookups.UnitAsync(db, unitCode, ct);
            var conv = unit is null ? null : await db.Set<PartUomConversion>().AsNoTracking().FirstOrDefaultAsync(x => x.PartId == part.Id && x.UnitId == unit.Id && x.RetiredAt == null, ct);
            if (unit is null || conv is null) return ImportRowOutcome.Fail(key, new ImportMessage("unit_code", $"Part {part.PartNumber} has no conversion for the unit {unitCode}."));
            if (!StockMath.FitsScale(quantity!.Value, unit.Scale))
                return ImportRowOutcome.Fail(key, new ImportMessage("quantity", $"The unit {unit.Code} takes at most {unit.Scale} decimals."));
            var inexact = await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowInexactConversion, ct);
            target = StockMath.ToBase(quantity.Value, conv.FactorToBase, baseUnit.Scale, inexact);
        }

        var messages = new List<ImportMessage>();
        if (cost is not null && !await access.CanSeeCostsAsync(ct))
        {
            messages.Add(new("unit_cost_usd", "The unit cost is not used: recording costs needs the cost permission; the average cost applies.", IsWarning: true));
            cost = null;
        }

        // Gate 4 CSE-R5-24: the ledger's own advisory lock (org, part, storeroom) is taken BEFORE on hand is read, so the delta is computed from
        // the balance the post will move (an issue committing in between, or a second import, waits); the lock is re-entrant in the transaction
        var lockKey = $"inventory:{db.ScopeOrgId}:{part.Id}:{bin.ParentId}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var hasLedger = await db.Set<StockTransaction>().AnyAsync(t => t.PartId == part.Id && t.BinId == bin.Id, ct);
        var onHand = await db.Set<StockBalance>().Where(b => b.PartId == part.Id && b.BinId == bin.Id).Select(b => (decimal?)b.OnHand).FirstOrDefaultAsync(ct) ?? 0m;
        var opKey = $"import:{context.BatchId:N}:{context.RowNumber}";
        var text = reason is null ? ImportReasonText : $"{ImportReasonText}: {reason}";
        if (text.Length > 500) text = text[..500];
        if (!hasLedger)
        {
            if (target == 0) return new ImportRowOutcome(ImportOutcomes.Unchanged, null, null, key, [new(null, "Unchanged: nothing on hand and nothing to load.", true)]);
            var opened = await ledger.PostAsync(new StockPost(LedgerKinds.Opening, part.Id, bin.Id, target, null, LedgerSources.ImportBatch, SourceId: context.BatchId,
                UnitCostUsd: cost, ReasonText: text, ExpiresOn: expires, ImportBatchId: context.BatchId, ActorKind: LedgerActorKinds.Import), opKey, 1, ct);
            messages.Add(new("quantity", $"Opening {ImportCells.Num(target)} {baseUnit.Code}", IsWarning: true));
            return new ImportRowOutcome(ImportOutcomes.Created, InventoryEntityTypes.Transaction, opened.Id, key, messages);
        }

        var delta = target - onHand;
        if (delta == 0) return new ImportRowOutcome(ImportOutcomes.Unchanged, null, null, key, [new(null, "Unchanged", true)]);
        if (cost is not null) messages.Add(new("unit_cost_usd", "The unit cost is used for an opening quantity only; a difference keeps the average cost.", IsWarning: true));
        var adjusted = await ledger.PostAsync(new StockPost(LedgerKinds.Adjust, part.Id, bin.Id, delta, null, LedgerSources.ImportBatch, SourceId: context.BatchId,
            ReasonCodeId: await ImportReasonIdAsync(ct), ReasonText: text, ExpiresOn: delta > 0 ? expires : null, ImportBatchId: context.BatchId,
            ActorKind: LedgerActorKinds.Import), opKey, 1, ct);
        messages.Add(new("quantity", $"Delta {(delta > 0 ? "+" : string.Empty)}{ImportCells.Num(delta)} {baseUnit.Code}", IsWarning: true));
        return new ImportRowOutcome(ImportOutcomes.Created, InventoryEntityTypes.Transaction, adjusted.Id, key, messages);
    }

    /// <summary>Undo is refused once a later movement of the same part in the same bin exists (the reversal would no longer restore the bin).</summary>
    public async Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default)
    {
        if (targetRecordType != InventoryEntityTypes.Transaction) return null;
        var row = await db.Set<StockTransaction>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == targetRecordId, ct);
        if (row is null) return "the stock movement is no longer available.";
        if (await SitesAsync(ct) is { } sites && !sites.Contains(row.SiteId)) return "the stock is at a site where you cannot import.";
        var later = await db.Set<StockTransaction>().AnyAsync(t => t.PartId == row.PartId && t.BinId == row.BinId && t.Id != row.Id &&
                                                                    (t.RecordedAt > row.RecordedAt || (t.RecordedAt == row.RecordedAt && t.Id.CompareTo(row.Id) > 0)), ct);
        return later ? "stock of this part moved in this bin after the import." : null;
    }

    /// <summary>Undo of one imported ledger row: a linked compensating adjust row through the ledger (never an edit or a delete).</summary>
    public async Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default)
    {
        if (targetRecordType != InventoryEntityTypes.Transaction) return;
        var row = await db.Set<StockTransaction>().AsNoTracking().FirstAsync(t => t.Id == targetRecordId, ct);
        var text = reason.Length > 500 ? reason[..500] : reason;
        await ledger.PostAsync(new StockPost(LedgerKinds.Adjust, row.PartId, row.BinId, -row.QuantityBase, null, LedgerSources.ImportBatch, SourceId: row.ImportBatchId,
            ReasonCodeId: await ImportReasonIdAsync(ct), ReasonText: text.Length < 3 ? "Import undone" : text, ReversesTransactionId: row.Id, ImportBatchId: row.ImportBatchId,
            ActorKind: LedgerActorKinds.Import), $"import-undo:{row.Id:N}", 1, ct);
    }

    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ImportCommitted, ImportEntityTypes.Batch, batch.BatchId, null, new
        {
            kind = Kind, batchNumber = batch.BatchNumber, fileName = batch.FileName, posted = batch.Created, unchanged = batch.Unchanged, errors = batch.Errors,
            skipBadRows = batch.SkipBadRows,
        }, "Stock levels imported"), ct);
        log.LogInformation("Stock levels import {BatchId} committed: {Posted} ledger rows, {Unchanged} unchanged, {Errors} not imported", batch.BatchId, batch.Created, batch.Unchanged,
            batch.Errors);
    }

    private async Task<string> DefaultBinCodeAsync(CancellationToken ct)
    {
        var v = await rules.TryGetAsync(InventoryRules.StockSet, InventoryRules.DefaultBinCode, null, ct);
        if (v?.Text is { Length: > 0 } t) return t;
        if (v?.Json is { Length: > 0 } j && System.Text.Json.JsonSerializer.Deserialize<string>(j) is { Length: > 0 } s) return s;
        throw new InvalidOperationException("Rule inventory.stock/default_bin_code has no value (system seed missing?).");
    }

    private async Task<Guid?> ImportReasonIdAsync(CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>()
               join l in db.Set<ConfigList>() on v.ListId equals l.Id
               where l.OwningArea == Areas.Inventory && l.Kind == "reason" && v.Code == ImportReasonCode && v.Active
               select (Guid?)v.Id).FirstOrDefaultAsync(ct);
}
