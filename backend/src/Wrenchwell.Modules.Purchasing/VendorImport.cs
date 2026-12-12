using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Run 5 R4 vendors import (INV-33; Functional Spec Purchasing v1 section 11; Addendum D22; fork K233), template kind vendors v1. Permission
/// imports.create plus purchasing.import; vendors are organization-wide, so every write also needs purchasing.edit on ALL sites (creating one:
/// purchasing.create on all sites). The key is vendor_name (the active vendor with that name, ignoring case and inner spaces); several rows may
/// name one vendor (one per contact or part). Status may only be active. The tax id is write-only: stored with purchasing.edit, never echoed
/// in a message, an audit payload or a log. A row with part_number links the part (part_vendor), records the vendor's number for it
/// (part_supplier_number with the vendor key), appends a price (part_price, source import) and may make the vendor the part's preferred
/// one. In create-only mode a row that would change a vendor that existed before the batch is an error. Undo deactivates the vendors the batch
/// created and is refused once a vendor has any requisition or purchase order. One purchasing.import.committed per committed batch (counts only).
/// No purchase order, receipt or requisition import.
/// </summary>
public sealed class VendorImportTemplate(AppDbContext db, VendorService vendors, PurchasingAccess access, IAuditWriter audit, RuleLookup rules, ILogger<VendorImportTemplate> log)
    : IImportTemplate, IImportBatchObserver, IImportRowLimit, IImportRedactedColumns
{
    public const string Kind = "vendors";
    private const string RuleSet = "inventory.import";
    private const string MaxRowsKey = "max_rows";

    private readonly HashSet<Guid> _createdThisRun = [];
    private Guid _runBatch;

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 85;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("vendor_name", true, "The vendor's name (2 to 120 characters); an active vendor with this name (ignoring case) is updated.", "Valley Supply"),
        new("status", false, "active (the only status an import may set; empty = active).", "active"),
        new("payment_terms", false, "Payment terms (up to 120 characters).", "Net 30"),
        new("tax_id", false, "The vendor's tax id (needs the vendor edit permission; never shown back).", null),
        new("notes", false, "Notes (up to 2000 characters).", null),
        new("contact_name", false, "A contact person; an existing contact with this name is updated.", "Kim Orders"),
        new("contact_role", false, "The contact's role (up to 60 characters).", "Orders desk"),
        new("contact_email", false, "The contact's email address.", "orders@example.com"),
        new("contact_phone", false, "The contact's phone number (up to 40 characters).", "+1 555 0100"),
        new("part_number", false, "A part the vendor supplies (an active part number).", "HB-M10-40"),
        new("vendor_part_number", false, "The vendor's number for the part (up to 64 characters).", "VS-10040"),
        new("unit_price_usd", false, "The vendor's unit price in USD in the part's base unit (up to 4 decimals).", "0.38"),
        new("price_effective_on", false, "The date the price applies from (yyyy-mm-dd; empty = today).", null),
        new("lead_time_days", false, "The vendor's lead time for the part in days (0 to 730).", "5"),
        new("min_order_qty", false, "The minimum order quantity in the base unit (greater than 0).", "100"),
        new("preferred", false, "yes to make this vendor the part's preferred vendor (the previous one is cleared), no to clear it.", "yes"),
    ];

    public (string Area, string Action) Permission => (Areas.Purchasing, Actions.Import);

    /// <summary>The tax id is write-only: the staged row values and the error file show it masked.</summary>
    public IReadOnlyCollection<string> RedactedColumns { get; } = ["tax_id"];

    public Task<int> MaxRowsAsync(CancellationToken ct = default) => rules.IntAsync(RuleSet, MaxRowsKey, ct);

    private static string? Text(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        if (_runBatch != context.BatchId)
        {
            _runBatch = context.BatchId;
            _createdThisRun.Clear();
        }

        var name = Text(values, "vendor_name");
        var key = name is null ? null : PurchasingText.NameKey(name);
        var errors = new List<ImportMessage>();
        if (name is null) errors.Add(new("vendor_name", "The vendor name is required."));
        var status = Text(values, "status");
        if (status is not null && !string.Equals(status, VendorStates.Active, StringComparison.OrdinalIgnoreCase))
            errors.Add(new("status", $"Only active vendors can be imported; '{status}' is not allowed. Deactivate a vendor on its page."));
        var taxId = Text(values, "tax_id");
        // CSE-R5-17: a re-uploaded error file carries the mask in place of the tax id: treat it as "not given", never as a value to store
        var taxMasked = taxId == ImportRedaction.Mask;
        if (taxMasked) taxId = null;
        if (taxId is not null && !await vendors.MayWriteTaxIdAsync(ct)) errors.Add(new("tax_id", "Only a person who may edit vendors can record a tax id."));
        var partNumber = Text(values, "part_number");
        var vendorPartNumber = Text(values, "vendor_part_number");
        decimal? price = null;
        if (Text(values, "unit_price_usd") is { } priceText)
        {
            if (decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var p)) price = p;
            else errors.Add(new("unit_price_usd", $"'{priceText}' is not an amount in USD."));
        }

        DateOnly? effective = null;
        if (Text(values, "price_effective_on") is { } dateText)
        {
            if (DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) effective = d;
            else errors.Add(new("price_effective_on", $"'{dateText}' is not a date (use yyyy-mm-dd)."));
        }

        int? lead = null;
        if (Text(values, "lead_time_days") is { } leadText)
        {
            if (int.TryParse(leadText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) lead = l;
            else errors.Add(new("lead_time_days", $"'{leadText}' is not a whole number of days."));
        }

        decimal? moq = null;
        if (Text(values, "min_order_qty") is { } moqText)
        {
            if (decimal.TryParse(moqText, NumberStyles.Number, CultureInfo.InvariantCulture, out var m)) moq = m;
            else errors.Add(new("min_order_qty", $"'{moqText}' is not a quantity."));
        }

        bool? preferred = null;
        if (Text(values, "preferred") is { } prefText)
        {
            preferred = prefText.ToLowerInvariant() switch { "yes" or "y" or "true" or "1" => true, "no" or "n" or "false" or "0" => false, _ => null };
            if (preferred is null) errors.Add(new("preferred", $"'{prefText}' is not yes or no."));
        }

        if (partNumber is null && (vendorPartNumber is not null || price is not null || effective is not null || lead is not null || moq is not null || preferred is not null))
            errors.Add(new("part_number", "Name the part the vendor part number, price, lead time, minimum or preferred flag is for."));
        var contactName = Text(values, "contact_name");
        if (contactName is null && (Text(values, "contact_role") ?? Text(values, "contact_email") ?? Text(values, "contact_phone")) is not null)
            errors.Add(new("contact_name", "Name the contact the role, email or phone is for."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        Part? part = null;
        if (partNumber is not null)
        {
            var partKey = string.Join(' ', partNumber.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            var hits = await db.Set<Part>().AsNoTracking().Where(p => p.PartNumberKey == partKey).ToListAsync(ct);
            part = hits.FirstOrDefault(p => p.Status == Run5InventoryValues.PartActive);
            if (part is null)
            {
                return ImportRowOutcome.Fail(key, hits.Count > 0
                    ? new ImportMessage("part_number", $"Part {partNumber} is retired (part_retired).")
                    : new ImportMessage("part_number", $"No part {partNumber} (part_not_found)."));
            }
        }

        var messages = new List<ImportMessage>();
        if (taxMasked) messages.Add(new("tax_id", "The tax id was hidden in the error file; the stored tax id is kept.", IsWarning: true));
        var vendor = await vendors.ActiveByNameAsync(name!, ct);
        string outcome;
        if (vendor is null)
        {
            if (!await access.HasAllSitesAsync(Actions.Create, ct))
                return ImportRowOutcome.Fail(key, new ImportMessage(null, $"Creating vendors needs the {Areas.Purchasing}.{Actions.Create} permission at all sites."));
            // CSE-R5-18: contacts, part links (the preferred flag), vendor part numbers and prices are vendor edits: the create path needs edit at all sites too
            if ((contactName is not null || part is not null) && !await access.HasAllSitesAsync(Actions.Edit, ct))
                return ImportRowOutcome.Fail(key, new ImportMessage(null,
                    $"Contacts, part links and prices of a new vendor need the {Areas.Purchasing}.{Actions.Edit} permission at all sites; import the vendor without them."));
            foreach (var similar in await vendors.SimilarNamesAsync(name!, null, ct)) messages.Add(new("vendor_name", $"A vendor with a similar name exists: {similar}.", IsWarning: true));
            vendor = await vendors.ImportCreateAsync(name!, Text(values, "payment_terms"), taxId, Text(values, "notes"), ct);
            _createdThisRun.Add(vendor.Id);
            outcome = ImportOutcomes.Created;
        }
        else
        {
            // read-only pass: does the row change the vendor at all?
            var changes = (await vendors.ImportFieldsAsync(vendor, Text(values, "payment_terms"), taxId, Text(values, "notes"), apply: false, ct)).Count > 0
                          || (contactName is not null && await vendors.ImportContactAsync(vendor, contactName, Text(values, "contact_role"), Text(values, "contact_email"),
                              Text(values, "contact_phone"), apply: false, ct))
                          || (part is not null && (await vendors.ImportPartLinkAsync(vendor, part, lead, moq, preferred, apply: false, ct)
                                                   || (vendorPartNumber is not null && await vendors.ImportVendorPartNumberAsync(vendor, part, vendorPartNumber, apply: false, ct))
                                                   || (price is not null && await vendors.ImportPriceAsync(vendor, part, price.Value, effective, apply: false, ct))));
            if (!changes) return new ImportRowOutcome(ImportOutcomes.Unchanged, PurchasingEntityTypes.Vendor, vendor.Id, key, []);
            if (!_createdThisRun.Contains(vendor.Id) && context.Mode != ImportModes.Update)
                return ImportRowOutcome.Fail(key, new ImportMessage("vendor_name", $"Vendor {vendor.Name} already exists and this row changes it; choose update existing to change it."));
            if (!await access.HasAllSitesAsync(Actions.Edit, ct))
                return ImportRowOutcome.Fail(key, new ImportMessage(null, $"Changing vendors needs the {Areas.Purchasing}.{Actions.Edit} permission at all sites."));
            await vendors.ImportFieldsAsync(vendor, Text(values, "payment_terms"), taxId, Text(values, "notes"), apply: true, ct);
            outcome = ImportOutcomes.Updated;
        }

        if (contactName is not null)
            await vendors.ImportContactAsync(vendor, contactName, Text(values, "contact_role"), Text(values, "contact_email"), Text(values, "contact_phone"), apply: true, ct);
        if (part is not null)
        {
            await vendors.ImportPartLinkAsync(vendor, part, lead, moq, preferred, apply: true, ct);
            if (vendorPartNumber is not null) await vendors.ImportVendorPartNumberAsync(vendor, part, vendorPartNumber, apply: true, ct);
            if (price is not null) await vendors.ImportPriceAsync(vendor, part, price.Value, effective, apply: true, ct);
        }

        return new ImportRowOutcome(outcome, PurchasingEntityTypes.Vendor, vendor.Id, key, messages);
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        targetRecordType == PurchasingEntityTypes.Vendor ? vendors.ImportUndoBlockerAsync(targetRecordId, ct) : Task.FromResult<string?>("this row created no vendor.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        targetRecordType == PurchasingEntityTypes.Vendor ? vendors.ImportUndoAsync(targetRecordId, reason, ct) : Task.CompletedTask;

    /// <summary>One purchasing.import.committed per committed batch: kind, file name and counts (never a row, never a tax id or an address).</summary>
    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.ImportCommitted, ImportEntityTypes.Batch, batch.BatchId, null, new
        {
            kind = Kind, batchNumber = batch.BatchNumber, fileName = batch.FileName, created = batch.Created, updated = batch.Updated, unchanged = batch.Unchanged,
            errors = batch.Errors, skipBadRows = batch.SkipBadRows,
        }, "Vendors imported"), ct);
        log.LogInformation("Vendor import {BatchId} committed: {Created} created, {Updated} updated, {Errors} not imported", batch.BatchId, batch.Created, batch.Updated, batch.Errors);
    }
}
