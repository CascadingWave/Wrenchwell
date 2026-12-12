using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record StockMoveRequest(Guid PartId, Guid BinId, decimal Quantity, Guid? UnitId, decimal? UnitCostUsd, DateOnly? ExpiresOn, Guid? ReasonCodeId,
    string? ReasonText, StockOverrideInput? Override, string? PackTypeCode = null, Guid? AssetId = null,
    string? WarningReason = null); // Run 9 R6 (PEN-46): the reason to go ahead despite a part check warning (receive)

/// <summary>Run 9 R2 (PEN-18): a pack transaction type of the organization (GET /inventory/transaction-types).</summary>
public sealed record PackTransactionTypeView(Guid Id, string Code, string Label, string PackCode, string BaseKind, string TargetKind, bool RequiresReason, bool ReversalAllowed,
    string ReversalVerb, bool AllowImport);

public sealed record StockOverrideInput(string? Reason);

public sealed record ReverseRequest(Guid? ReasonCodeId, string? ReasonText);

public sealed record LedgerRow(Guid Id, DateTimeOffset RecordedAt, string Kind, Guid PartId, string PartNumber, Guid BinId, string StoreroomCode, string BinCode,
    Guid SiteId, decimal QuantityBase, string UnitCode, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCostUsd, string? Reason, string SourceType, Guid? SourceId, Guid? WorkOrderId,
    Guid ActorUserId, string? ActorName, string ActorKind, bool NegativeOverride, Guid? ReversesTransactionId, Guid? ReversedById, Guid? AssetId = null,
    string? PackTypeCode = null, string? PackTypeLabel = null, bool? ReversalAllowed = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CostingMethod = null); // Run 16 R1 (INV-14c): cost viewers only

public sealed record OverrideReportRow(Guid TransactionId, DateTimeOffset RecordedAt, string PartNumber, string StoreroomCode, string BinCode, decimal Quantity,
    decimal BalanceAfter, string? Reason, string? UserName, Guid? WorkOrderId, decimal CurrentBalance);

/// <summary>
/// The stock screens (scr-stk-ledger, scr-stk-adjust; spec 7.3, 7.4, 7.8): receive without a purchase order (inventory.receive), adjust
/// up or down and scrap (inventory.adjust), reverse (inventory.adjust; a linked adjust row, never an edit), the movement history and the
/// negative stock override report (view; CSV with inventory.export). Every write runs through <see cref="StockLedger"/>.
/// </summary>
public sealed class StockService(AppDbContext db, InventoryAccess access, StockLedger ledger, IAuditWriter audit, Wrenchwell.Modules.Config.Contracts.IPackSwitches packs,
    IPartAttributeCheck partChecks)
{
    /// <summary>
    /// Run 9 R2 (K573, PEN-18-AC1): the stock issue route (inventory.issue). The quantity is signed as stored (an issue is negative); a
    /// positive quantity is refused. Without a pack type it is a plain manual issue; with one it is the typed posting of the type.
    /// </summary>
    public Task<StockPostResult> IssueAsync(StockMoveRequest r, CancellationToken ct)
    {
        if (r.Quantity >= 0) throw new CodedException(422, InventoryErrors.TransactionTypeMismatch, "An issue takes stock out: enter a negative quantity.");
        return MoveAsync(LedgerKinds.Issue, Actions.Issue, r with { Quantity = -r.Quantity }, requireReason: false, ct);
    }

    /// <summary>The pack transaction types of the organization whose pack is on (for the organization or one of the caller's sites).</summary>
    public async Task<IReadOnlyList<PackTransactionTypeView>> TransactionTypesAsync(CancellationToken ct)
    {
        var rows = await db.Set<PackTransactionType>().AsNoTracking().Where(t => t.Active).OrderBy(t => t.Label).ToListAsync(ct);
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var siteList = sites?.ToList() ?? await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var result = new List<PackTransactionTypeView>();
        foreach (var t in rows)
        {
            var on = await packs.IsActiveAsync(t.PackCode, null, ct);
            foreach (var s in siteList)
            {
                if (on) break;
                on = await packs.IsActiveAsync(t.PackCode, s, ct);
            }

            if (on) result.Add(new PackTransactionTypeView(t.Id, t.Code, t.Label, t.PackCode, t.BaseKind, t.TargetKind, t.RequiresReason, t.ReversalAllowed, t.ReversalVerb, t.AllowImport));
        }

        return result;
    }

    private static CodedException TypeUnknown() => new(404, InventoryErrors.TransactionTypeUnknown, "There is no transaction type with this code.");

    /// <summary>
    /// Run 9 R2 (PEN-18): the type of a typed posting: a person only (403); the code is a type of the organization whose pack is on at the
    /// bin's site, and the bin is at one of the caller's sites (404 transaction_type_unknown, one body for all three); the route is the type's
    /// base kind (422); the asset is named when the type targets an asset (422).
    /// </summary>
    private async Task<PackTransactionType> PackTypeAsync(string kind, StockMoveRequest r, CancellationToken ct)
    {
        if (!access.IsPerson) throw new CodedException(403, InventoryErrors.PersonOnly, "Only a person can post a pack transaction type.");
        var code = r.PackTypeCode!.Trim();
        var type = await db.Set<PackTransactionType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code && t.Active, ct) ?? throw TypeUnknown();
        var bin = await db.Set<StockLocation>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == r.BinId && l.Kind == LocationStates.Bin, ct) ?? throw TypeUnknown();
        if (!await packs.IsActiveAsync(type.PackCode, bin.SiteId, ct) || !await access.HasForSiteAsync(Areas.Inventory, Actions.View, bin.SiteId, ct)) throw TypeUnknown();
        if (type.BaseKind != kind)
            throw new CodedException(422, InventoryErrors.TransactionTypeMismatch, $"{type.Label} is posted as {type.BaseKind}, not {kind}.");
        if (type.TargetKind == PackTargetKinds.Asset)
        {
            if (r.AssetId is not { } asset) throw new ValidationException("assetId", $"{type.Label} names the asset it applies to.");
            if (!await db.Set<Asset>().AnyAsync(a => a.Id == asset, ct)) throw new ValidationException("assetId", "Choose an asset of this organization.");
        }

        return type;
    }
    public Task<StockPostResult> ReceiveAsync(StockMoveRequest r, CancellationToken ct) =>
        MoveAsync(LedgerKinds.Receive, Actions.Receive, r, requireReason: true, ct);

    public Task<StockPostResult> AdjustAsync(StockMoveRequest r, CancellationToken ct) =>
        MoveAsync(LedgerKinds.Adjust, Actions.Adjust, r, requireReason: true, ct);

    public Task<StockPostResult> ScrapAsync(StockMoveRequest r, CancellationToken ct) =>
        MoveAsync(LedgerKinds.Scrap, Actions.Adjust, r, requireReason: true, ct);

    private async Task<StockPostResult> MoveAsync(string kind, string action, StockMoveRequest r, bool requireReason, CancellationToken ct)
    {
        var typed = string.IsNullOrWhiteSpace(r.PackTypeCode) ? null : await PackTypeAsync(kind, r, ct);
        var bin = await db.Set<StockLocation>().SingleOrDefaultAsync(l => l.Id == r.BinId && l.Kind == LocationStates.Bin, ct) ?? throw new NotFoundException("Bin");
        await access.EnsureAsync(action, bin.SiteId, "Bin", "You cannot post this stock movement at this site.", ct);
        if (requireReason || typed is { RequiresReason: true }) await EnsureReasonAsync(r.ReasonCodeId, r.ReasonText, ct);
        var cost = kind == LedgerKinds.Receive && await access.CanSeeCostsAsync(ct) ? r.UnitCostUsd : null; // spec 7.3: without view_costs the average is used
        // Run 9 R6 (PEN-46-AC2): a receipt into a flagged storeroom warns first (the storeroom holding the receiving bin)
        var checkContext = new PartCheckContext(R6Values.EventReceipt, R6Values.MovementStockReceive, bin.SiteId);
        var warnings = kind == LedgerKinds.Receive && bin.ParentId is { } room
            ? await partChecks.EvaluateAsync(checkContext, [new PartCheckItem(r.PartId, R6Values.AppliesStoreroom, room)], r.WarningReason, ct)
            : [];
        var posted = await ledger.PostAsync(new StockPost(kind, r.PartId, r.BinId, r.Quantity, r.UnitId, LedgerSources.Manual, UnitCostUsd: cost, ReasonCodeId: r.ReasonCodeId,
            ReasonText: r.ReasonText, AssetId: typed is not null ? r.AssetId : null, ExpiresOn: kind == LedgerKinds.Receive ? r.ExpiresOn : null,
            OverrideReason: r.Override is null ? null : r.Override.Reason ?? string.Empty, PackTransactionTypeId: typed?.Id), OperationKey(), 1, ct);
        await partChecks.RecordAsync(checkContext, warnings, r.WarningReason, ct);
        return posted;
    }

    public async Task<StockPostResult> ReverseAsync(Guid transactionId, ReverseRequest r, CancellationToken ct)
    {
        var original = await db.Set<StockTransaction>().SingleOrDefaultAsync(t => t.Id == transactionId, ct) ?? throw new NotFoundException("Stock transaction");
        await access.EnsureAsync(Actions.Adjust, original.SiteId, "Stock transaction", "You cannot reverse stock movements at this site.", ct);
        await EnsureReasonAsync(r.ReasonCodeId, r.ReasonText, ct);
        if (original.ReversesTransactionId is not null)
            throw new CodedException(409, InventoryErrors.CannotReverseReversal, "A reversal cannot be reversed; post a new movement instead.");
        if (original.SourceType == LedgerSources.PoReceiptLine)
            throw new CodedException(409, InventoryErrors.UseReturnToVendor, "This stock came in on a purchase order receipt; use Return to vendor on the receipt.");
        // Gate 4 CSE-R5-01 (K258): only a movement without a document (receive without PO, adjust, scrap) is reversed here; a row owned by a
        // work order line, a transfer, a count line or an import batch is corrected by its document (return, cancel transfer, recount, undo import)
        if (original.SourceType != LedgerSources.Manual)
            throw new CodedException(409, InventoryR4Errors.ReverseThroughDocument, original.SourceType switch
            {
                LedgerSources.WorkOrderPartLine => "This movement belongs to a work order part line; correct it on the work order (return or reverse there).",
                LedgerSources.TransferLine => "This movement belongs to a transfer; cancel or receive the transfer instead.",
                LedgerSources.CountLine => "This movement was posted by a count; count again instead.",
                LedgerSources.ImportBatch => "This movement came from an import; undo the import instead.",
                _ => "This movement belongs to a document; correct it through that document.",
            }, new Dictionary<string, object?> { ["sourceType"] = original.SourceType, ["sourceId"] = original.SourceId });
        // Run 9 R2 (PEN-18-AC2, AC3): a typed posting is reversed only when its type allows it; the reversal carries the type
        if (original.PackTransactionTypeId is { } typeId)
        {
            // R-FIX2 R2-2 (RS): as the typed post, the reversal is a person's (403 person only) holding the type's reversal verb
            if (!access.IsPerson) throw new CodedException(403, InventoryErrors.PersonOnly, "Only a person can reverse a pack transaction type.");
            var type = await db.Set<PackTransactionType>().AsNoTracking().SingleAsync(t => t.Id == typeId, ct);
            await access.EnsureAsync(type.ReversalVerb, original.SiteId, "Stock transaction", "You cannot reverse this transaction type at this site.", ct);
            if (!type.ReversalAllowed)
                throw new CodedException(409, InventoryErrors.ReversalNotAllowed, "This transaction type cannot be reversed. Post a new transaction instead.");
        }

        var reversed = await db.Set<StockTransaction>().Where(t => t.ReversesTransactionId == original.Id).SumAsync(t => (decimal?)t.QuantityBase, ct) ?? 0m;
        var remaining = original.QuantityBase + reversed;
        if (remaining == 0) throw new CodedException(409, InventoryErrors.AlreadyReversed, "This movement has already been reversed.");
        return await ledger.PostAsync(new StockPost(LedgerKinds.Adjust, original.PartId, original.BinId, -remaining, null, LedgerSources.Manual,
            ReasonCodeId: r.ReasonCodeId, ReasonText: r.ReasonText, WorkOrderId: original.WorkOrderId, AssetId: original.PackTransactionTypeId is null ? null : original.AssetId,
            ReversesTransactionId: original.Id, PackTransactionTypeId: original.PackTransactionTypeId), OperationKey(), 1, ct);
    }

    public async Task<IReadOnlyList<LedgerRow>> LedgerAsync(Guid? partId, Guid? binId, Guid? storeroomId, string? kind, DateTimeOffset? from, DateTimeOffset? to,
        int? take, CancellationToken ct, string? text = null)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = from t in db.Set<StockTransaction>()
                join p in db.Set<Part>() on t.PartId equals p.Id
                join b in db.Set<StockLocation>() on t.BinId equals b.Id
                join s in db.Set<StockLocation>() on b.ParentId equals s.Id
                join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id
                join usr in db.Set<AppUser>() on t.ActorUserId equals usr.Id into users
                from usr in users.DefaultIfEmpty()
                select new { t, p.PartNumber, StoreroomId = s.Id, StoreroomCode = s.Code, BinCode = b.Code, UnitCode = u.Code, ActorName = usr == null ? null : usr.FullName };
        if (sites is not null) q = q.Where(x => sites.Contains(x.t.SiteId));
        if (partId is { } pid) q = q.Where(x => x.t.PartId == pid);
        if (binId is { } bid) q = q.Where(x => x.t.BinId == bid);
        if (storeroomId is { } sid) q = q.Where(x => x.StoreroomId == sid);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(x => x.t.Kind == kind);
        if (!string.IsNullOrWhiteSpace(text)) { var t = text.Trim().ToLower(); q = q.Where(x => x.PartNumber.ToLower().Contains(t) || x.BinCode.ToLower().Contains(t) || x.StoreroomCode.ToLower().Contains(t)); }
        if (from is { } f) q = q.Where(x => x.t.RecordedAt >= f);
        if (to is { } tt) q = q.Where(x => x.t.RecordedAt < tt);
        var rows = await q.OrderByDescending(x => x.t.RecordedAt).ThenByDescending(x => x.t.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync(ct);
        var ids = rows.Select(r => r.t.Id).ToList();
        var reversedBy = await db.Set<StockTransaction>().Where(t => t.ReversesTransactionId != null && ids.Contains(t.ReversesTransactionId!.Value))
            .Select(t => new { Of = t.ReversesTransactionId!.Value, t.Id }).ToListAsync(ct);
        var reasons = await ReasonLabelsAsync(rows.Select(r => r.t.ReasonCodeId), ct);
        var costs = await access.CanSeeCostsAsync(ct);
        // Run 17 R2 (FX17-12, OR53, RS cost visibility): a FIFO-costed row's unit cost derives the organization-wide layers, so it is shown only
        // to a work_orders.view_costs holder on ALL sites; average-costed rows keep the any-site rule
        var everywhere = costs && await access.CanSeeCostsEverywhereAsync(ct);
        var typeIds = rows.Where(r => r.t.PackTransactionTypeId != null).Select(r => r.t.PackTransactionTypeId!.Value).Distinct().ToList();
        var types = typeIds.Count == 0 ? [] : await db.Set<PackTransactionType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        return rows.Select(r => new LedgerRow(r.t.Id, r.t.RecordedAt, r.t.Kind, r.t.PartId, r.PartNumber, r.t.BinId, r.StoreroomCode, r.BinCode, r.t.SiteId,
            r.t.QuantityBase, r.UnitCode, costs && (everywhere || r.t.CostingMethod != CostingMethods.Fifo) ? r.t.UnitCostUsd : null, ReasonText(reasons, r.t.ReasonCodeId, r.t.ReasonText), r.t.SourceType, r.t.SourceId,
            r.t.WorkOrderId, r.t.ActorUserId, r.ActorName, r.t.ActorKind, r.t.NegativeOverride, r.t.ReversesTransactionId,
            reversedBy.FirstOrDefault(x => x.Of == r.t.Id)?.Id, r.t.AssetId,
            r.t.PackTransactionTypeId is { } pt && types.TryGetValue(pt, out var ty) ? ty.Code : null,
            r.t.PackTransactionTypeId is { } pt2 && types.TryGetValue(pt2, out var ty2) ? ty2.Label : null,
            // Run 9 R3-FIX X5: a typed row says whether its type can be reversed (the screen hides Reverse when not); null on an untyped row
            r.t.PackTransactionTypeId is { } pt3 && types.TryGetValue(pt3, out var ty3) ? ty3.ReversalAllowed : null,
            costs ? r.t.CostingMethod : null)).ToList();
    }

    public async Task<IReadOnlyList<OverrideReportRow>> OverrideReportAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = from t in db.Set<StockTransaction>().Where(t => t.NegativeOverride)
                join p in db.Set<Part>() on t.PartId equals p.Id
                join b in db.Set<StockLocation>() on t.BinId equals b.Id
                join s in db.Set<StockLocation>() on b.ParentId equals s.Id
                join usr in db.Set<AppUser>() on t.ActorUserId equals usr.Id into users
                from usr in users.DefaultIfEmpty()
                select new { t, p.PartNumber, StoreroomCode = s.Code, BinCode = b.Code, UserName = usr == null ? null : usr.FullName };
        if (sites is not null) q = q.Where(x => sites.Contains(x.t.SiteId));
        var rows = await q.OrderByDescending(x => x.t.RecordedAt).Take(5000).ToListAsync(ct);
        if (rows.Count == 0) return [];
        // Gate 4 CSE-R5-38: three set queries for the whole report instead of three per row. Balance after = the running sum of the bin's
        // ledger up to and including the row (the ledger is the truth, D5), in (recorded_at, id) order with ids compared as PostgreSQL does
        var partIds = rows.Select(r => r.t.PartId).Distinct().ToList();
        var binIds = rows.Select(r => r.t.BinId).Distinct().ToList();
        var pairs = rows.Select(r => (r.t.PartId, r.t.BinId)).ToHashSet();
        var ledgerRows = (await db.Set<StockTransaction>().AsNoTracking().Where(t => partIds.Contains(t.PartId) && binIds.Contains(t.BinId))
                .Select(t => new { t.Id, t.PartId, t.BinId, t.RecordedAt, t.QuantityBase }).ToListAsync(ct))
            .Where(t => pairs.Contains((t.PartId, t.BinId))).ToList();
        var afterById = new Dictionary<Guid, decimal>();
        foreach (var g in ledgerRows.GroupBy(t => (t.PartId, t.BinId)))
        {
            var sum = 0m;
            foreach (var t in g.OrderBy(t => t.RecordedAt).ThenBy(t => Convert.ToHexString(t.Id.ToByteArray(bigEndian: true)), StringComparer.Ordinal))
            {
                sum += t.QuantityBase;
                afterById[t.Id] = sum;
            }
        }

        var balances = (await db.Set<StockBalance>().AsNoTracking().Where(b => partIds.Contains(b.PartId) && binIds.Contains(b.BinId))
            .Select(b => new { b.PartId, b.BinId, b.OnHand }).ToListAsync(ct)).ToDictionary(b => (b.PartId, b.BinId), b => b.OnHand);
        var ids = rows.Select(r => r.t.Id).ToList();
        var reasons = (await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == InventoryEvents.StockOverride && ids.Contains(e.EntityId))
                .OrderBy(e => e.Seq).Select(e => new { e.EntityId, e.Reason }).ToListAsync(ct))
            .GroupBy(e => e.EntityId).ToDictionary(g => g.Key, g => g.First().Reason);
        return rows.Select(r => new OverrideReportRow(r.t.Id, r.t.RecordedAt, r.PartNumber, r.StoreroomCode, r.BinCode, r.t.QuantityBase, afterById.GetValueOrDefault(r.t.Id),
            r.t.OverrideReason ?? reasons.GetValueOrDefault(r.t.Id) ?? r.t.ReasonText, r.UserName, r.t.WorkOrderId, balances.GetValueOrDefault((r.t.PartId, r.t.BinId)))).ToList();
    }

    /// <summary>
    /// The negative stock override report as CSV (inventory.export at the caller's usable export sites). Run 6 R3a (CO-R6-6-AC3, K313): no
    /// longer cut silently at 5000 rows (the on-screen report keeps its own limit): counted, capped by rule exports max_rows before the first
    /// byte, one inventory.export.created with the row count committed before streaming, then streamed in (recorded_at, id) descending order.
    /// Balance after, the reason of the override event and the current balance are computed per row by the one streamed query (the same
    /// definitions as <see cref="OverrideReportAsync"/>: the bin's ledger summed up to and including the row in (recorded_at, id) order).
    /// </summary>
    public async Task<CsvStream> OverrideReportCsvAsync(RuleLookup rules, CancellationToken ct)
    {
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        var sites = await ImportLookups.UsableSitesAsync(access, Actions.Export, ct);
        var count = await db.Set<StockTransaction>().CountAsync(t => t.NegativeOverride && (sites == null || sites.Contains(t.SiteId)), ct);
        var max = await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction, the read adopts the snapshot
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ExportCreated, "export", Ids.New(), null,
            new { report = "negative_stock_overrides", filter = new { sites = sites is null ? "all" : "export sites" }, rowCount = count }), ct);
        var all = sites is null;
        var siteIds = sites?.ToArray() ?? [];
        var rows = db.Database.SqlQuery<OverrideCsvRow>($"""
            SELECT t.recorded_at AS "RecordedAt", t.id AS "Id", p.part_number AS "PartNumber", s.code AS "StoreroomCode", b.code AS "BinCode", t.quantity_base AS "Quantity",
                   (SELECT sum(x.quantity_base) FROM app.stock_transaction x
                     WHERE x.part_id = t.part_id AND x.bin_id = t.bin_id AND (x.recorded_at, x.id) <= (t.recorded_at, t.id)) AS "BalanceAfter",
                   coalesce(t.override_reason, (SELECT e.reason FROM audit.audit_event e WHERE e.action = {InventoryEvents.StockOverride} AND e.entity_id = t.id ORDER BY e.seq LIMIT 1),
                            t.reason_text) AS "Reason",
                   u.full_name AS "UserName", t.work_order_id AS "WorkOrderId",
                   coalesce((SELECT sb.on_hand FROM app.stock_balance sb WHERE sb.part_id = t.part_id AND sb.bin_id = t.bin_id), 0) AS "CurrentBalance"
            FROM app.stock_transaction t
            JOIN app.part p ON p.org_id = t.org_id AND p.id = t.part_id
            JOIN app.stock_location b ON b.org_id = t.org_id AND b.id = t.bin_id
            JOIN app.stock_location s ON s.org_id = b.org_id AND s.id = b.parent_id
            LEFT JOIN app.app_user u ON u.org_id = t.org_id AND u.id = t.actor_user_id
            WHERE t.negative_override AND ({all} OR t.site_id = ANY({siteIds}))
            ORDER BY t.recorded_at DESC, t.id DESC
            """);
        return await ExportPlan.StreamAsync(db, "negative-stock-overrides.csv",
            ["Recorded at (UTC)", "Part number", "Storeroom", "Bin", "Quantity", "Balance after", "Reason", "User", "Work order", "Current balance"],
            ExportPlan.Rows(rows, r => [r.RecordedAt, r.PartNumber, r.StoreroomCode, r.BinCode, r.Quantity, r.BalanceAfter ?? 0m, r.Reason, r.UserName, r.WorkOrderId,
                r.CurrentBalance], ct, max), ct, rules: rules);
    }

    /// <summary>A row of the streamed override CSV (<see cref="OverrideReportCsvAsync"/>).</summary>
    public sealed class OverrideCsvRow
    {
        public DateTimeOffset RecordedAt { get; set; }

        public Guid Id { get; set; }

        public string PartNumber { get; set; } = string.Empty;

        public string StoreroomCode { get; set; } = string.Empty;

        public string BinCode { get; set; } = string.Empty;

        public decimal Quantity { get; set; }

        public decimal? BalanceAfter { get; set; }

        public string? Reason { get; set; }

        public string? UserName { get; set; }

        public Guid? WorkOrderId { get; set; }

        public decimal CurrentBalance { get; set; }
    }

    private async Task EnsureReasonAsync(Guid? reasonCodeId, string? reasonText, CancellationToken ct)
    {
        if (reasonCodeId is null && string.IsNullOrWhiteSpace(reasonText))
            throw new CodedException(422, InventoryErrors.ReasonRequired, "Choose a reason for this movement.");
        if (reasonCodeId is { } id)
        {
            var value = await (from v in db.Set<ConfigListValue>()
                               join l in db.Set<ConfigList>() on v.ListId equals l.Id
                               where v.Id == id && l.OwningArea == Areas.Inventory && l.Kind == "reason"
                               select v).SingleOrDefaultAsync(ct) ?? throw new ValidationException("reasonCodeId", "Choose a reason from the list.");
            if (value.Code == "other" && string.IsNullOrWhiteSpace(reasonText))
                throw new CodedException(422, InventoryErrors.ReasonRequired, "Describe the reason when you choose Other.");
        }
    }

    private async Task<Dictionary<Guid, string>> ReasonLabelsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<ConfigListValue>().Where(v => list.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
    }

    private static string? ReasonText(Dictionary<Guid, string> labels, Guid? code, string? text)
    {
        var label = code is { } c && labels.TryGetValue(c, out var l) ? l : null;
        return (label, text) switch
        {
            (null, null) => null,
            (null, _) => text,
            (_, null) => label,
            _ => $"{label}: {text}",
        };
    }

    private string OperationKey() => access.OperationKey
        ?? throw new CodedException(400, InventoryErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");
}

/// <summary>The target kinds of app.pack_transaction_type (M093).</summary>
public static class PackTargetKinds
{
    public const string Bin = "bin";
    public const string Asset = "asset";
}
