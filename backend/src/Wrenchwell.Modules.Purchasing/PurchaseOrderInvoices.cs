using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Run 16 R2 (INV-25, 25a, 25b, 25c; Functional Spec R2 sections 4 to 9): light vendor invoices recorded against a purchase order. INFORMATION
/// ONLY: an invoice never posts stock, never changes a cost, an order line, a receipt or the order's state, and nothing is matched or paid. This
/// service reads receiving data and never writes it (P7). Every write runs under the order row lock (ReceivingService.LockOrderAsync, F1808),
/// writes its audit event in the same transaction, and is replayed by the client operation id. Amounts are shown only to holders of order prices
/// at the order's site (RS2, K250).
/// </summary>
/// <summary>The stored document facts the attach records (from IFileService; no Files module reference here).</summary>
public sealed record InvoiceDocument(Guid Id, string OriginalName, string ContentType, long SizeBytes);

public sealed class PurchaseOrderInvoiceService(AppDbContext db, PurchasingAccess access, IAuditWriter audit, PurchasingLookups lookups)
{
    private const string Entity = "Purchase order";
    private const int MaxLines = 50;
    private const int ListPageSize = 50;
    private const int ListPageCap = 100;
    private static readonly DateOnly EarliestInvoiceDate = new(2000, 1, 1);

    private static readonly string[] InvoiceStatesForOrder =
        [PurchaseOrderStates.Approved, PurchaseOrderStates.Sent, PurchaseOrderStates.PartiallyReceived, PurchaseOrderStates.Received, PurchaseOrderStates.Closed];

    // ------------------------------------------------------------------ record (spec 4.1)

    /// <summary>Records an invoice; Created is false for a replay of the same operation by the same person on the same order (200 with the first invoice).</summary>
    public async Task<(VendorInvoiceView View, bool Created)> RecordAsync(Guid orderId, RecordInvoiceBody body, CancellationToken ct)
    {
        var key = access.RequireOperationKey();
        var po = await ReceivingService.LockOrderAsync(db, access, orderId, ct); // 404 outside the caller's sites; the lock orders a racing cancel
        await access.EnsureAsync(Actions.Order, po.SiteId, Entity, "You cannot record invoices at this site.", ct);
        var hit = await db.Set<VendorInvoice>().AsNoTracking().FirstOrDefaultAsync(i => i.IdempotencyKey == key, ct);
        if (hit is not null)
        {
            if (hit.PurchaseOrderId != po.Id || hit.CreatedBy != access.ActorId)
                throw new CodedException(422, PurchasingErrors.OperationIdReused, "This client operation id was already used for another invoice; send the request with a new one.");
            return (await ViewAsync(po, hit, ct), false);
        }

        if (!InvoiceStatesForOrder.Contains(po.State))
            throw new CodedException(409, PurchasingErrors.InvoicePoState, $"Purchase order {po.Number} is {po.State}; an invoice is recorded on an approved, sent, received or closed order.");

        var today = await lookups.TodayAtSiteAsync(po.SiteId, ct);
        var lines = await ValidateAsync(po, body, today, ct);
        var totals = InvoiceMath.Totals(lines.Select(l => (l.Kind, l.AmountUsd)));
        var number = body.InvoiceNumber!.Trim();
        var numberKey = number.ToLowerInvariant();
        // spec 4.1 rule 5: unique per vendor among recorded invoices of any order (the partial unique index is the backstop for a race)
        if (await db.Set<VendorInvoice>().AnyAsync(i => i.VendorId == po.VendorId && i.State == InvoiceStates.Recorded && i.InvoiceNumber.Trim().ToLower() == numberKey, ct))
            throw NumberTaken(number);

        var invoice = new VendorInvoice
        {
            OrgId = po.OrgId, Id = Ids.New(), PurchaseOrderId = po.Id, VendorId = po.VendorId, InvoiceNumber = number, InvoiceDate = body.InvoiceDate!.Value,
            ReceivedOn = body.ReceivedOn, DueDate = body.DueDate, GoodsTotalUsd = totals.Goods, OtherTotalUsd = totals.Other, TaxTotalUsd = totals.Tax, TotalUsd = totals.Total,
            Note = PurchasingText.Optional(body.Note, 500, "note", "The note"), State = InvoiceStates.Recorded, IdempotencyKey = key, CreatedBy = access.ActorId,
            UpdatedBy = access.ActorId,
        };
        db.Add(invoice);
        var no = 0;
        foreach (var l in lines)
        {
            db.Add(new VendorInvoiceLine
            {
                OrgId = po.OrgId, Id = Ids.New(), VendorInvoiceId = invoice.Id, LineNo = ++no, Kind = l.Kind, Description = l.Description, PurchaseOrderLineId = l.PurchaseOrderLineId,
                Quantity = l.Quantity, AmountUsd = l.AmountUsd, CreatedBy = access.ActorId,
            });
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: NumberConstraint })
        {
            throw NumberTaken(number); // two clerks with the same number at once (spec 9.2)
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: IdempotencyConstraint })
        {
            // OR5: the same operation id raced on ANOTHER order (the order lock serializes the same order, whose retry finds the hit above)
            throw new CodedException(422, PurchasingErrors.OperationIdReused, "This client operation id was already used for another invoice; send the request with a new one.");
        }

        var vendorName = await VendorNameAsync(po.VendorId, ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.InvoiceRecorded, PurchasingEntityTypes.Invoice, invoice.Id, null, new
        {
            invoiceId = invoice.Id, invoiceNumber = number, orderId = po.Id, orderNumber = po.Number, vendorId = po.VendorId, vendorName,
            goodsTotalUsd = totals.Goods, otherTotalUsd = totals.Other, taxTotalUsd = totals.Tax, totalUsd = totals.Total, lineCount = lines.Count,
            invoiceDate = invoice.InvoiceDate, receivedOn = invoice.ReceivedOn, dueDate = invoice.DueDate, hasDocument = false,
        }, null, po.SiteId), ct);
        var saved = await db.Set<VendorInvoice>().AsNoTracking().SingleAsync(i => i.Id == invoice.Id, ct); // created_at is the database clock
        return (await ViewAsync(po, saved, ct), true);
    }

    private sealed record LineIn(string Kind, string Description, decimal AmountUsd, Guid? PurchaseOrderLineId, decimal? Quantity);

    private async Task<List<LineIn>> ValidateAsync(PurchaseOrder po, RecordInvoiceBody body, DateOnly today, CancellationToken ct)
    {
        if (body.Lines is { Count: > 0 } && (body.AmountUsd is not null || body.TaxUsd is not null))
            throw new CodedException(422, PurchasingErrors.InvoiceFormAmbiguous, "Send either the invoice lines or one amount, not both.");
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Add(string field, string message) { if (!errors.ContainsKey(field)) errors[field] = [message]; }

        var number = body.InvoiceNumber?.Trim() ?? string.Empty;
        if (number.Length is < 1 or > 60) Add("invoiceNumber", "The vendor invoice number is 1 to 60 characters.");
        if (body.InvoiceDate is not { } date) Add("invoiceDate", "Enter the invoice date.");
        else
        {
            if (date > today) Add("invoiceDate", "The invoice date cannot be after today at the order's site.");
            if (date < EarliestInvoiceDate) Add("invoiceDate", "The invoice date cannot be before 2000-01-01.");
            if (body.ReceivedOn is { } rec && rec < date) Add("receivedOn", "The received date cannot be before the invoice date.");
            if (body.DueDate is { } due && due < date) Add("dueDate", "The due date cannot be before the invoice date.");
        }

        if (body.Note is { } note && note.Trim().Length > 500) Add("note", "The note is at most 500 characters.");

        var lines = new List<LineIn>();
        if (body.Lines is { Count: > 0 } given)
        {
            if (given.Count > MaxLines) Add("lines", $"An invoice has at most {MaxLines} lines.");
            var orderLines = (await db.Set<PurchaseOrderLine>().AsNoTracking().Where(l => l.PurchaseOrderId == po.Id).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            for (var i = 0; i < given.Count && i < MaxLines; i++)
            {
                var l = given[i];
                var kind = l.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
                if (!InvoiceStates.Kinds.Contains(kind)) Add($"lines[{i}].kind", "Choose goods, freight, tax or other.");
                var description = l.Description?.Trim() ?? string.Empty;
                if (description.Length is < 1 or > 200) Add($"lines[{i}].description", "The description is 1 to 200 characters.");
                if (!Amount(l.AmountUsd, $"lines[{i}].amountUsd", Add)) continue;
                if (l.Quantity is { } q && (q <= 0 || decimal.Round(q, 4) != q)) Add($"lines[{i}].quantity", "The quantity is above zero with at most 4 decimals.");
                if (l.PurchaseOrderLineId is { } pol && !orderLines.Contains(pol))
                    throw new CodedException(422, PurchasingErrors.InvoiceLineNotOnOrder, "An invoice line names an order line that is not on this purchase order.");
                lines.Add(new LineIn(kind, description, l.AmountUsd!.Value, l.PurchaseOrderLineId, l.Quantity));
            }
        }
        else if (body.AmountUsd is not null || body.TaxUsd is not null)
        {
            var ok = Amount(body.AmountUsd, "amountUsd", Add);
            if (body.TaxUsd is not null) ok &= Amount(body.TaxUsd, "taxUsd", Add);
            if (ok) lines.AddRange(InvoiceMath.AmountOnly(body.AmountUsd!.Value, body.TaxUsd).Select(x => new LineIn(x.Kind, x.Description, x.AmountUsd, null, null)));
        }
        else Add("lines", "Enter the invoice lines or one amount.");

        if (errors.Count == 0)
        {
            if (lines.All(l => l.Kind == InvoiceStates.KindTax)) Add("lines", "An invoice has at least one line that is not tax.");
            else if (InvoiceMath.Totals(lines.Select(l => (l.Kind, l.AmountUsd))).Total <= 0m) Add("lines", "The invoice total must be above zero.");
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return lines;
    }

    private static bool Amount(decimal? value, string field, Action<string, string> add)
    {
        if (value is not { } v) { add(field, "Enter the amount."); return false; }
        if (v < 0m || v > InvoiceMath.MaxAmountUsd) { add(field, "The amount is 0.00 to 999,999,999.99 USD."); return false; }
        if (!InvoiceMath.HasCents(v)) { add(field, "The amount has at most 2 decimals."); return false; }
        return true;
    }

    private static CodedException NumberTaken(string number) =>
        new(409, PurchasingErrors.InvoiceNumberTaken, $"Invoice number {number} is already recorded for this vendor.");

    // ------------------------------------------------------------------ document (spec 4.2)

    /// <summary>The checks before a file is stored (nothing is stored when the invoice is not on the order, voided or already has a document).</summary>
    public async Task CheckDocumentAsync(Guid orderId, Guid invoiceId, CancellationToken ct)
    {
        var po = await ReceivingService.LockOrderAsync(db, access, orderId, ct);
        await access.EnsureAsync(Actions.Order, po.SiteId, Entity, "You cannot attach invoice documents at this site.", ct);
        EnsureAttachable(await LockInvoiceAsync(po, invoiceId, ct));
    }

    public async Task<VendorInvoiceView> AttachDocumentAsync(Guid orderId, Guid invoiceId, InvoiceDocument file, CancellationToken ct)
    {
        var po = await ReceivingService.LockOrderAsync(db, access, orderId, ct);
        await access.EnsureAsync(Actions.Order, po.SiteId, Entity, "You cannot attach invoice documents at this site.", ct);
        var invoice = await LockInvoiceAsync(po, invoiceId, ct);
        EnsureAttachable(invoice);
        invoice.FileObjectId = file.Id;
        invoice.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.InvoiceDocumentAttached, PurchasingEntityTypes.Invoice, invoice.Id, new { fileObjectId = (Guid?)null }, new
        {
            invoiceId = invoice.Id, invoiceNumber = invoice.InvoiceNumber, orderId = po.Id, fileObjectId = file.Id, originalName = file.OriginalName,
            contentType = file.ContentType, sizeBytes = file.SizeBytes,
        }, null, po.SiteId), ct);
        return await ViewAsync(po, invoice, ct);
    }

    private static void EnsureAttachable(VendorInvoice invoice)
    {
        if (invoice.State == InvoiceStates.Voided) throw new CodedException(409, PurchasingErrors.InvoiceVoided, $"Invoice {invoice.InvoiceNumber} is voided.");
        if (invoice.FileObjectId is not null)
            throw new CodedException(409, PurchasingErrors.InvoiceDocumentExists, $"Invoice {invoice.InvoiceNumber} already has its document; void and record it again to replace it.");
    }

    /// <summary>The stored file id of an invoice document for the download (null = no document; the caller answers 404).</summary>
    public async Task<Guid?> DocumentFileAsync(Guid orderId, Guid invoiceId, CancellationToken ct)
    {
        var (_, invoice) = await ReadableAsync(orderId, invoiceId, ct);
        return invoice.FileObjectId;
    }

    // ------------------------------------------------------------------ void (spec 4.4)

    public async Task<VendorInvoiceView> VoidAsync(Guid orderId, Guid invoiceId, VoidInvoiceBody body, CancellationToken ct)
    {
        var key = access.RequireOperationKey();
        var po = await ReceivingService.LockOrderAsync(db, access, orderId, ct);
        await access.EnsureAsync(Actions.Order, po.SiteId, Entity, "You cannot void invoices at this site.", ct);
        var invoice = await LockInvoiceAsync(po, invoiceId, ct);
        if (invoice.State == InvoiceStates.Voided)
        {
            // OR4: a retry of THIS void (same operation key, same person, this invoice: its own voided audit row says so) answers the voided view
            // and writes nothing, even after the generic idempotency row is gone; any other void of a voided invoice stays 409
            var mine = await db.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Action == PurchasingEvents.InvoiceVoided && e.EntityId == invoice.Id
                && e.ClientOperationKey == key && e.ActorId == access.ActorId, ct);
            if (mine) return await ViewAsync(po, await db.Set<VendorInvoice>().AsNoTracking().SingleAsync(i => i.Id == invoice.Id, ct), ct);
            throw new CodedException(409, PurchasingErrors.InvoiceAlreadyVoided, $"Invoice {invoice.InvoiceNumber} is already voided.");
        }
        var reason = PurchasingText.Reason(body.Reason, 300);
        invoice.State = InvoiceStates.Voided;
        invoice.VoidedAt = await DbClock.NowAsync(db, ct); // the legal time is the database clock (the rules trigger keeps it)
        invoice.VoidedBy = access.ActorId;
        invoice.VoidReason = reason;
        invoice.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.InvoiceVoided, PurchasingEntityTypes.Invoice, invoice.Id, new { state = InvoiceStates.Recorded }, new
        {
            state = InvoiceStates.Voided, invoiceId = invoice.Id, invoiceNumber = invoice.InvoiceNumber, orderId = po.Id, totalUsd = invoice.TotalUsd,
        }, reason, po.SiteId), ct);
        var saved = await db.Set<VendorInvoice>().AsNoTracking().SingleAsync(i => i.Id == invoice.Id, ct);
        return await ViewAsync(po, saved, ct);
    }

    // ------------------------------------------------------------------ reads (spec 4.5)

    public async Task<IReadOnlyList<VendorInvoiceView>> ListForOrderAsync(Guid orderId, CancellationToken ct)
    {
        var po = await VisibleOrderAsync(orderId, ct);
        var invoices = await db.Set<VendorInvoice>().AsNoTracking().Where(i => i.PurchaseOrderId == po.Id).OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.Id).ToListAsync(ct);
        if (invoices.Count == 0) return [];
        // OR6: one query per kind of lookup for the whole list (lines, people, documents, vendor), not one set per invoice
        var ids = invoices.Select(i => i.Id).ToList();
        var lines = (await db.Set<VendorInvoiceLine>().AsNoTracking().Where(l => ids.Contains(l.VendorInvoiceId)).OrderBy(l => l.LineNo).ToListAsync(ct))
            .ToLookup(l => l.VendorInvoiceId, l => new InvoiceLineView(l.Id, l.LineNo, l.Kind, l.Description, l.PurchaseOrderLineId, l.Quantity, l.AmountUsd));
        var names = await lookups.UserNamesAsync(invoices.SelectMany(i => new[] { (Guid?)i.CreatedBy, i.VoidedBy }), ct);
        var fileIds = invoices.Where(i => i.FileObjectId is not null).Select(i => i.FileObjectId!.Value).Distinct().ToList();
        var files = fileIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.OriginalName, ct);
        var vendors = new Dictionary<Guid, string>();
        foreach (var v in invoices.Select(i => i.VendorId).Distinct()) vendors[v] = await VendorNameAsync(v, ct);
        var summary = await SummaryAsync(db, po.Id, ct);
        return [.. invoices.Select(i => Build(po, i, [.. lines[i.Id]], names, i.FileObjectId is { } f ? files.GetValueOrDefault(f) : null, vendors[i.VendorId], summary))];
    }

    public async Task<VendorInvoiceView> GetAsync(Guid orderId, Guid invoiceId, CancellationToken ct)
    {
        var (po, invoice) = await ReadableAsync(orderId, invoiceId, ct);
        return await ViewAsync(po, invoice, ct);
    }

    /// <summary>GET /purchasing/invoices: invoices of orders at sites where the caller sees order prices (sites applied in the query), newest first.</summary>
    public async Task<InvoicePage> ListAsync(Guid? vendorId, string? state, string? q, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct)
    {
        var viewSites = await access.SitesAsync(Actions.View, ct);
        var orderSites = await access.SitesAsync(Actions.Order, ct);
        var approveSites = await access.SitesAsync(Actions.Approve, ct);
        // K250: prices at a site = order or approve there (null = every site); intersected with the view sites
        IReadOnlySet<Guid>? priceSites = orderSites is null || approveSites is null ? null : orderSites.Union(approveSites).ToHashSet();
        var query = from i in db.Set<VendorInvoice>().AsNoTracking()
                    join o in db.Set<PurchaseOrder>() on i.PurchaseOrderId equals o.Id
                    join v in db.Set<Vendor>() on i.VendorId equals v.Id
                    select new { i, o.Number, o.SiteId, VendorName = v.Name };
        if (viewSites is not null) query = query.Where(x => viewSites.Contains(x.SiteId));
        if (priceSites is not null) query = query.Where(x => priceSites.Contains(x.SiteId));
        if (vendorId is { } vid) query = query.Where(x => x.i.VendorId == vid);
        if (!string.IsNullOrWhiteSpace(state)) query = query.Where(x => x.i.State == state.Trim());
        if (from is { } f) query = query.Where(x => x.i.InvoiceDate >= f);
        if (to is { } t) query = query.Where(x => x.i.InvoiceDate <= t);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(x => EF.Functions.ILike(x.i.InvoiceNumber, pattern, "\\") || EF.Functions.ILike(x.Number, pattern, "\\"));
        }

        var size = pageSize <= 0 ? ListPageSize : Math.Min(pageSize, ListPageCap);
        var p = Math.Max(1, page);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.i.InvoiceDate).ThenByDescending(x => x.i.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return new InvoicePage(rows.Select(x => new InvoiceListRow(x.i.Id, x.i.PurchaseOrderId, x.Number, x.i.VendorId, x.VendorName, x.SiteId, x.i.InvoiceNumber, x.i.InvoiceDate,
            x.i.DueDate, x.i.TaxTotalUsd, x.i.TotalUsd, x.i.State, x.i.FileObjectId is not null, x.i.CreatedAt)).ToList(), p, size, total);
    }

    /// <summary>The invoice status of one order (spec 4.3), computed on read.</summary>
    public static async Task<InvoiceSummaryView> SummaryAsync(AppDbContext db, Guid orderId, CancellationToken ct)
    {
        var live = await db.Set<VendorInvoice>().AsNoTracking().Where(i => i.PurchaseOrderId == orderId && i.State == InvoiceStates.Recorded)
            .Select(i => new { i.GoodsTotalUsd, i.OtherTotalUsd, i.TaxTotalUsd, i.TotalUsd }).ToListAsync(ct);
        var receipt = await (from l in db.Set<PoReceiptLine>().AsNoTracking()
                             join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
                             where r.PurchaseOrderId == orderId
                             select new { l.Kind, l.State, l.Quantity, l.ReceivedUnitPriceUsd }).ToListAsync(ct);
        var received = InvoiceMath.ReceivedValue(receipt.Select(x => (x.Kind, x.State, x.Quantity, x.ReceivedUnitPriceUsd)));
        var goods = live.Sum(x => x.GoodsTotalUsd);
        var difference = goods - received;
        return new InvoiceSummaryView(InvoiceMath.Status(live.Count, goods, received), live.Count, goods, live.Sum(x => x.OtherTotalUsd), live.Sum(x => x.TaxTotalUsd),
            live.Sum(x => x.TotalUsd), received, difference, InvoiceMath.DifferencePct(difference, received));
    }

    /// <summary>The invoice status of many orders at once for the order list (one set-based read per table; no N+1; SA-R16-7).</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> StatusesAsync(AppDbContext db, IReadOnlyCollection<Guid> orderIds, CancellationToken ct)
    {
        if (orderIds.Count == 0) return new Dictionary<Guid, string>();
        var live = await db.Set<VendorInvoice>().AsNoTracking().Where(i => orderIds.Contains(i.PurchaseOrderId) && i.State == InvoiceStates.Recorded)
            .GroupBy(i => i.PurchaseOrderId).Select(g => new { Id = g.Key, Count = g.Count(), Goods = g.Sum(i => i.GoodsTotalUsd) }).ToListAsync(ct);
        var withInvoices = live.Select(x => x.Id).ToList();
        var receipt = await (from l in db.Set<PoReceiptLine>().AsNoTracking()
                             join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
                             where r.PurchaseOrderId != null && withInvoices.Contains(r.PurchaseOrderId!.Value)
                             select new { OrderId = r.PurchaseOrderId!.Value, l.Kind, l.State, l.Quantity, l.ReceivedUnitPriceUsd }).ToListAsync(ct);
        var result = orderIds.ToDictionary(id => id, _ => InvoiceStatuses.None);
        foreach (var x in live)
        {
            var received = InvoiceMath.ReceivedValue(receipt.Where(r => r.OrderId == x.Id).Select(r => (r.Kind, r.State, r.Quantity, r.ReceivedUnitPriceUsd)));
            result[x.Id] = InvoiceMath.Status(x.Count, x.Goods, received);
        }

        return result;
    }

    // ------------------------------------------------------------------ helpers

    private async Task<PurchaseOrder> VisibleOrderAsync(Guid orderId, CancellationToken ct)
    {
        var po = await db.Set<PurchaseOrder>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(po.SiteId, Entity, ct);
        if (!await access.SeesOrderPricesAsync(po.SiteId, ct))
            throw new CodedException(403, PurchasingErrors.InvoiceNotVisible, "Invoices are shown to people who see this order's prices.");
        return po;
    }

    private async Task<(PurchaseOrder Po, VendorInvoice Invoice)> ReadableAsync(Guid orderId, Guid invoiceId, CancellationToken ct)
    {
        var po = await VisibleOrderAsync(orderId, ct);
        var invoice = await db.Set<VendorInvoice>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId && i.PurchaseOrderId == po.Id, ct)
                      ?? throw new NotFoundException("Invoice");
        return (po, invoice);
    }

    /// <summary>The invoice row FOR UPDATE (void and attach serialize on it); an id of another order is 404.</summary>
    private async Task<VendorInvoice> LockInvoiceAsync(PurchaseOrder po, Guid invoiceId, CancellationToken ct) =>
        await db.Set<VendorInvoice>().FromSqlInterpolated($"SELECT * FROM app.vendor_invoice WHERE org_id = {po.OrgId} AND id = {invoiceId} FOR UPDATE")
            .Where(i => i.PurchaseOrderId == po.Id).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Invoice");

    private async Task<string> VendorNameAsync(Guid vendorId, CancellationToken ct) =>
        await db.Set<Vendor>().AsNoTracking().Where(v => v.Id == vendorId).Select(v => v.Name).SingleAsync(ct);

    private async Task<VendorInvoiceView> ViewAsync(PurchaseOrder po, VendorInvoice i, CancellationToken ct, InvoiceSummaryView? summary = null)
    {
        var lines = await db.Set<VendorInvoiceLine>().AsNoTracking().Where(l => l.VendorInvoiceId == i.Id).OrderBy(l => l.LineNo)
            .Select(l => new InvoiceLineView(l.Id, l.LineNo, l.Kind, l.Description, l.PurchaseOrderLineId, l.Quantity, l.AmountUsd)).ToListAsync(ct);
        var names = await lookups.UserNamesAsync([i.CreatedBy, i.VoidedBy], ct);
        var documentName = i.FileObjectId is { } fid
            ? await db.Set<FileObject>().AsNoTracking().Where(f => f.Id == fid).Select(f => f.OriginalName).FirstOrDefaultAsync(ct)
            : null;
        return Build(po, i, lines, names, documentName, await VendorNameAsync(i.VendorId, ct), summary ?? await SummaryAsync(db, po.Id, ct));
    }

    private static VendorInvoiceView Build(PurchaseOrder po, VendorInvoice i, IReadOnlyList<InvoiceLineView> lines, IReadOnlyDictionary<Guid, string> names, string? documentName,
        string vendorName, InvoiceSummaryView summary) =>
        new(i.Id, po.Id, po.Number, i.VendorId, vendorName, i.InvoiceNumber, i.InvoiceDate, i.ReceivedOn, i.DueDate,
            i.GoodsTotalUsd, i.OtherTotalUsd, i.TaxTotalUsd, i.TotalUsd, i.Note, i.State, i.FileObjectId is not null, documentName, i.CreatedAt, i.CreatedBy,
            names.GetValueOrDefault(i.CreatedBy), i.VoidedAt, i.VoidedBy, i.VoidedBy is { } vb ? names.GetValueOrDefault(vb) : null, i.VoidReason, lines,
            summary, i.RowVersion);

    /// <summary>The unique index of an invoice number per vendor among recorded invoices (M289).</summary>
    private const string NumberConstraint = "uq_vendor_invoice_number";

    /// <summary>The unique operation key of an invoice (M289).</summary>
    private const string IdempotencyConstraint = "uq_vendor_invoice_idempotency_key";
}
