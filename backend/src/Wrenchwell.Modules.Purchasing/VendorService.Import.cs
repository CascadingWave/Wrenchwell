using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Run 5 R4 (INV-33, K233): the lean writes of the vendors import, on the same validation, uniqueness, one-primary and one-preferred rules and the
/// same audit events as the vendor screens (VN1, VN2 kinds fields / contact / part_link, VN3 for an undo). The tax id is written only with
/// purchasing.edit and never reaches an audit payload or a log; contact addresses and phone numbers are audited by field name only.
/// </summary>
public sealed partial class VendorService
{
    // CSE-R5-47: payload words of the import writes as constants (the screen paths in VendorService.cs use the same words)
    private const string ImpSource = "import";
    private const string ImpSourceUndo = "import_undo";
    private const string ImpKindFields = "fields";
    private const string ImpChangeAdded = "added";
    private const string ImpChangeEdited = "edited";
    private const string ImpChangeVendorPartNumber = "vendor_part_number";

    /// <summary>The active vendor with this name (the database name key: trimmed, inner spaces collapsed, ignoring case), else null.</summary>
    internal Task<Vendor?> ActiveByNameAsync(string name, CancellationToken ct)
    {
        var key = PurchasingText.NameKey(name);
        return db.Set<Vendor>().FirstOrDefaultAsync(v => v.Status == VendorStates.Active && v.NameKey == key, ct);
    }

    /// <summary>Other active vendors whose name is similar (punctuation ignored), for the row's warning (the import acknowledges it).</summary>
    internal async Task<IReadOnlyList<string>> SimilarNamesAsync(string name, Guid? self, CancellationToken ct)
    {
        var loose = PurchasingText.Loose(name);
        if (loose.Length == 0) return [];
        var key = PurchasingText.NameKey(name);
        var live = await db.Set<Vendor>().AsNoTracking().Where(v => v.Status == VendorStates.Active && v.Id != self).Select(v => v.Name).ToListAsync(ct);
        return live.Where(n => PurchasingText.NameKey(n) != key && PurchasingText.Loose(n) == loose).ToList();
    }

    /// <summary>VN1 by the import (status active; the tax id needs purchasing.edit).</summary>
    internal async Task<Vendor> ImportCreateAsync(string name, string? paymentTerms, string? taxId, string? notes, CancellationToken ct)
    {
        var n = PurchasingText.Required(name, 2, 120, "vendor_name", "The vendor name");
        await EnsureNameFreeAsync(n, null, acknowledged: true, ct);
        var v = new Vendor
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Name = n, Status = VendorStates.Active,
            PaymentTerms = PurchasingText.Optional(paymentTerms, 120, "payment_terms", "Payment terms"), TaxId = await TaxIdAsync(taxId, ct),
            Notes = PurchasingText.Optional(notes, 2000, "notes", "Notes"),
        };
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorCreated, PurchasingEntityTypes.Vendor, v.Id, null, new { name = v.Name, status = v.Status, source = ImpSource }), ct);
        return v;
    }

    /// <summary>VN2 kind fields by the import: a cell left empty keeps the stored value. Returns the changed field names (never their values).</summary>
    internal async Task<IReadOnlyList<string>> ImportFieldsAsync(Vendor v, string? paymentTerms, string? taxId, string? notes, bool apply, CancellationToken ct)
    {
        var changed = new List<string>();
        var terms = PurchasingText.Optional(paymentTerms, 120, "payment_terms", "Payment terms");
        if (terms is not null && terms != v.PaymentTerms) changed.Add("paymentTerms");
        var note = PurchasingText.Optional(notes, 2000, "notes", "Notes");
        if (note is not null && note != v.Notes) changed.Add("notes");
        var tax = PurchasingText.Optional(taxId, 40, "tax_id", "The tax id");
        if (tax is not null && tax != v.TaxId) changed.Add("taxId");
        if (!apply || changed.Count == 0) return changed;
        if (changed.Contains("paymentTerms")) v.PaymentTerms = terms;
        if (changed.Contains("notes")) v.Notes = note;
        if (changed.Contains("taxId")) v.TaxId = await TaxIdAsync(tax, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, null, new { kind = ImpKindFields, changed, source = ImpSource }), ct);
        return changed;
    }

    /// <summary>
    /// A contact of the import, matched by name on the vendor (ignoring case): added (primary when the vendor has no primary contact) or its
    /// role, email and phone updated where the row gives them. Returns whether anything changes; writes only when <paramref name="apply"/>.
    /// </summary>
    internal async Task<bool> ImportContactAsync(Vendor v, string name, string? role, string? email, string? phone, bool apply, CancellationToken ct)
    {
        var lower = name.Trim().ToLower();
        var c = await db.Set<VendorContact>().FirstOrDefaultAsync(x => x.VendorId == v.Id && x.RemovedAt == null && x.Name.ToLower() == lower, ct);
        if (c is null)
        {
            var probe = new VendorContact { OrgId = v.OrgId, Id = Ids.New(), VendorId = v.Id };
            ApplyContact(probe, new ContactBody(name, role, email, phone, null, null)); // validates (422 on a bad address) even in a read-only pass
            if (!apply) return true;
            probe.IsPrimary = !await db.Set<VendorContact>().AnyAsync(x => x.VendorId == v.Id && x.IsPrimary && x.RemovedAt == null, ct);
            db.Add(probe);
            await db.SaveChangesAsync(ct);
            await ContactAuditAsync(v.Id, probe.Id, ImpChangeAdded, ["name", "role", "email", "phone", "isPrimary"], ct);
            return true;
        }

        var body = new ContactBody(c.Name, role ?? c.Role, email ?? c.Email, phone ?? c.Phone, c.IsPrimary, c.Notes);
        var probe2 = new VendorContact { OrgId = v.OrgId, Id = c.Id, VendorId = v.Id };
        ApplyContact(probe2, body);
        var changed = new List<string>();
        if (probe2.Role != c.Role) changed.Add("role");
        if (probe2.Email != c.Email) changed.Add("email");
        if (probe2.Phone != c.Phone) changed.Add("phone");
        if (changed.Count == 0) return false;
        if (!apply) return true;
        c.Role = probe2.Role;
        c.Email = probe2.Email;
        c.Phone = probe2.Phone;
        await db.SaveChangesAsync(ct);
        await ContactAuditAsync(v.Id, c.Id, ImpChangeEdited, changed, ct);
        return true;
    }

    /// <summary>
    /// The part link of the import (ONE live link per part and vendor; ONE preferred vendor per part, the old flag cleared first): added, or its
    /// lead time, minimum order quantity and preferred flag updated where the row gives them. Returns whether anything changes.
    /// </summary>
    internal async Task<bool> ImportPartLinkAsync(Vendor v, Part part, int? leadTimeDays, decimal? minOrderQty, bool? preferred, bool apply, CancellationToken ct)
    {
        if (leadTimeDays is < 0 or > MaxLeadTimeDays) throw new ValidationException("lead_time_days", $"The lead time is 0 to {MaxLeadTimeDays} days.");
        if (minOrderQty is <= 0) throw new ValidationException("min_order_qty", "The minimum order quantity is greater than zero.");
        var link = await db.Set<PartVendor>().FirstOrDefaultAsync(l => l.PartId == part.Id && l.VendorId == v.Id && l.Active, ct);
        if (link is null)
        {
            if (!apply) return true;
            Guid[] displaced = preferred == true ? await ClearPreferredAsync(part.Id, null, ct) : [];
            link = new PartVendor
            {
                OrgId = v.OrgId, Id = Ids.New(), PartId = part.Id, VendorId = v.Id, Preferred = preferred == true, LeadTimeDays = leadTimeDays, MinOrderQty = minOrderQty, Active = true,
            };
            db.Add(link);
            await db.SaveChangesAsync(ct);
            // CSE-R5-45: the displaced preferred links are recorded (old value), so an undo of the batch can give the flag back
            await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, new { preferredLinkIds = displaced },
                new
                {
                    kind = PurchasingEventKinds.PartLink, change = ImpChangeAdded, linkId = link.Id, partId = link.PartId, preferred = link.Preferred,
                    leadTimeDays = link.LeadTimeDays, minOrderQty = link.MinOrderQty, source = ImpSource,
                }), ct);
            return true;
        }

        var changes = (leadTimeDays is not null && leadTimeDays != link.LeadTimeDays) || (minOrderQty is not null && minOrderQty != link.MinOrderQty)
                      || (preferred is not null && preferred != link.Preferred);
        if (!changes) return false;
        if (!apply) return true;
        Guid[] previous = [];
        if (preferred == true && !link.Preferred) previous = await ClearPreferredAsync(part.Id, link.Id, ct);
        if (leadTimeDays is not null) link.LeadTimeDays = leadTimeDays;
        if (minOrderQty is not null) link.MinOrderQty = minOrderQty;
        if (preferred is not null) link.Preferred = preferred.Value;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, new { preferredLinkIds = previous },
            new
            {
                kind = PurchasingEventKinds.PartLink, change = ImpChangeEdited, linkId = link.Id, partId = link.PartId, preferred = link.Preferred, leadTimeDays = link.LeadTimeDays,
                minOrderQty = link.MinOrderQty, source = ImpSource,
            }), ct);
        return true;
    }

    /// <summary>The vendor's own number for the part (app.part_supplier_number with the vendor key): added unless the part already carries it for this vendor.</summary>
    internal async Task<bool> ImportVendorPartNumberAsync(Vendor v, Part part, string vendorPartNumber, bool apply, CancellationToken ct)
    {
        var number = PurchasingText.Required(vendorPartNumber, 1, 64, "vendor_part_number", "The vendor part number");
        var key = number.ToLowerInvariant();
        if (await db.Set<PartSupplierNumber>().AnyAsync(s => s.PartId == part.Id && s.VendorId == v.Id && s.RetiredAt == null && s.SupplierPartNumberKey == key, ct)) return false;
        if (!apply) return true;
        var row = new PartSupplierNumber
        {
            OrgId = v.OrgId, Id = Ids.New(), PartId = part.Id, VendorId = v.Id, SupplierName = v.Name.Length > 120 ? v.Name[..120] : v.Name, SupplierPartNumber = number,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, null,
            new { kind = PurchasingEventKinds.PartLink, change = ImpChangeVendorPartNumber, partId = part.Id, supplierNumberId = row.Id, source = ImpSource }), ct);
        return true;
    }

    /// <summary>A price of the import (append-only history, source import): appended unless the current price already has this value and date.</summary>
    internal async Task<bool> ImportPriceAsync(Vendor v, Part part, decimal unitPriceUsd, DateOnly? effectiveOn, bool apply, CancellationToken ct)
    {
        if (!PriceFits(unitPriceUsd)) throw new ValidationException("unit_price_usd", "Enter a price of 0 or more with at most 4 decimals.");
        var on = effectiveOn ?? lookups.TodayUtc;
        var current = (await prices.CurrentAsync([part.Id], [v.Id], ct)).GetValueOrDefault((part.Id, v.Id));
        if (current is not null && current.UnitPriceUsd == unitPriceUsd && current.EffectiveOn == on && current.PurchaseUnitId is null) return false;
        if (!apply) return true;
        await prices.AppendAsync(part.Id, v.Id, unitPriceUsd, null, on, PriceSources.Import, null, ct);
        return true;
    }

    /// <summary>Undo of an imported vendor is refused once it has any requisition or purchase order (K233).</summary>
    internal async Task<string?> ImportUndoBlockerAsync(Guid vendorId, CancellationToken ct)
    {
        var v = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == vendorId, ct);
        if (v is null) return null;
        if (v.Status != VendorStates.Active) return $"vendor {v.Name} is already inactive.";
        if (await db.Set<Requisition>().AnyAsync(r => r.VendorId == vendorId, ct) || await db.Set<PurchaseOrder>().AnyAsync(o => o.VendorId == vendorId, ct))
            return $"vendor {v.Name} is on a requisition or a purchase order.";
        return null;
    }

    /// <summary>Undo of an imported vendor: deactivated with the reason (never deleted); its part links removed and its vendor part numbers retired.</summary>
    internal async Task ImportUndoAsync(Guid vendorId, string reason, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        if (v.Status != VendorStates.Active) return;
        var now = clock.UtcNow;
        var links = await db.Set<PartVendor>().Where(l => l.VendorId == v.Id && l.Active).ToListAsync(ct);
        var restore = await DisplacedPreferredAsync(v.Id, links.Where(l => l.Preferred).Select(l => l.Id).ToList(), ct);
        foreach (var link in links)
        {
            link.Active = false;
            link.Preferred = false;
            link.RemovedAt = now;
            link.RemovedBy = access.ActorId;
        }

        foreach (var s in await db.Set<PartSupplierNumber>().Where(s => s.VendorId == v.Id && s.RetiredAt == null).ToListAsync(ct))
        {
            s.RetiredAt = now;
            s.RetiredBy = access.ActorId;
        }

        var text = reason.Length > 500 ? reason[..500] : reason;
        v.Status = VendorStates.Inactive;
        v.DeactivatedAt = now;
        v.DeactivatedBy = access.ActorId;
        v.DeactivatedReason = text;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorDeactivated, PurchasingEntityTypes.Vendor, v.Id, new { status = VendorStates.Active },
            new { status = v.Status, source = ImpSourceUndo }, text), ct);
        await RestorePreferredAsync(restore, ct);
    }

    /// <summary>
    /// CSE-R5-45: the preferred links a batch displaced, read from the old value of the part_link events of the vendor (the screen and import
    /// paths both record preferredLinkIds, stored snake_case by the audit writer: preferred_link_ids / link_id), for each link of the vendor that is preferred now.
    /// </summary>
    private async Task<List<Guid>> DisplacedPreferredAsync(Guid vendorId, IReadOnlyList<Guid> preferredNow, CancellationToken ct)
    {
        if (preferredNow.Count == 0) return [];
        var events = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == PurchasingEvents.VendorUpdated && e.EntityId == vendorId && e.OldValue != null)
            .OrderByDescending(e => e.Seq).Select(e => new { e.OldValue, e.NewValue }).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var linkId in preferredNow)
        {
            var hit = events.FirstOrDefault(e => JsonGuid(e.NewValue, "link_id") == linkId);
            if (hit is not null) result.AddRange(JsonGuids(hit.OldValue, "preferred_link_ids"));
        }

        return result;
    }

    /// <summary>Gives the flag back to a displaced link that is still active, of an active vendor, on a part with no preferred link now (audited).</summary>
    private async Task RestorePreferredAsync(IReadOnlyList<Guid> linkIds, CancellationToken ct)
    {
        foreach (var id in linkIds.Distinct())
        {
            var link = await db.Set<PartVendor>().FirstOrDefaultAsync(l => l.Id == id && l.Active && !l.Preferred, ct);
            if (link is null) continue;
            if (!await db.Set<Vendor>().AnyAsync(x => x.Id == link.VendorId && x.Status == VendorStates.Active, ct)) continue;
            if (await db.Set<PartVendor>().AnyAsync(l => l.PartId == link.PartId && l.Active && l.Preferred, ct)) continue;
            link.Preferred = true;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, link.VendorId, null,
                new { kind = PurchasingEventKinds.PartLink, change = ImpChangePreferredRestored, linkId = link.Id, partId = link.PartId, source = ImpSourceUndo }), ct);
        }
    }

    private const string ImpChangePreferredRestored = "preferred_restored";

    private static System.Text.Json.JsonElement? JsonProperty(string? json, string name)
    {
        if (json is null) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var p) ? p.Clone() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static Guid? JsonGuid(string? json, string name) =>
        JsonProperty(json, name) is { ValueKind: System.Text.Json.JsonValueKind.String } p && p.TryGetGuid(out var g) ? g : null;

    private static IEnumerable<Guid> JsonGuids(string? json, string name) =>
        JsonProperty(json, name) is { ValueKind: System.Text.Json.JsonValueKind.Array } arr
            ? arr.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String && x.TryGetGuid(out _)).Select(x => x.GetGuid()).ToList()
            : [];

    /// <summary>Whether the caller may write the tax id (purchasing.edit).</summary>
    internal Task<bool> MayWriteTaxIdAsync(CancellationToken ct) => access.HasAllSitesAsync(Actions.Edit, ct); // CSE-R5-30: all sites
}
