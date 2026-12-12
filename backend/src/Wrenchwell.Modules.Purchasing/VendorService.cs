using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Vendors (INV-22; Functional Spec Purchasing v1 section 4, VN1-VN5): an organization-wide object (view with purchasing.view at any
/// site, write with the verb at ALL sites, enforced by the route). Name unique among active vendors (normalized); a similar name
/// (letters and digits only) is a warning the caller acknowledges. Contacts, insurance certificates (expiry required; a new one
/// supersedes the live ones), part links (ONE preferred per part: the old flag is cleared first, in the same transaction) and the
/// append-only price history. Contact addresses, phone numbers and the tax id never reach an audit payload or a log; the tax id is
/// shown only to holders of purchasing.edit. No delete: a vendor is deactivated, a contact or a link removed.
/// </summary>
public sealed partial class VendorService(AppDbContext db, PurchasingAccess access, IAuditWriter audit, PurchasingLookups lookups, PriceHistory prices, IClock clock)
{
    private const string Entity = "Vendor";

    /// <summary>REL-R7-2: the longest vendor lead time accepted, in days (an input bound, not a rule value); the form and the import share it.</summary>
    private const int MaxLeadTimeDays = 730;

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<VendorListRow>> ListAsync(string? status, string? insurance, string? q, CancellationToken ct)
    {
        var query = db.Set<Vendor>().AsNoTracking();
        query = string.IsNullOrWhiteSpace(status) ? query.Where(v => v.Status == VendorStates.Active) : status == "all" ? query : query.Where(v => v.Status == status);
        if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim().ToLower(); query = query.Where(v => v.Name.ToLower().Contains(t)); }
        var vendors = await query.OrderBy(v => v.Name).Take(1000).ToListAsync(ct);
        var ids = vendors.Select(v => v.Id).ToList();
        var ins = await lookups.InsuranceAsync(ids, lookups.TodayUtc, ct);
        var primary = await db.Set<VendorContact>().AsNoTracking().Where(c => ids.Contains(c.VendorId) && c.IsPrimary && c.RemovedAt == null)
            .ToDictionaryAsync(c => c.VendorId, c => c.Name, ct);
        var parts = await db.Set<PartVendor>().AsNoTracking().Where(l => ids.Contains(l.VendorId) && l.Active).GroupBy(l => l.VendorId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var open = await db.Set<PurchaseOrder>().AsNoTracking().Where(o => ids.Contains(o.VendorId) && PurchaseOrderStates.Open.Contains(o.State)).GroupBy(o => o.VendorId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var rows = vendors.Select(v => new VendorListRow(v.Id, v.Name, v.Status, ins[v.Id].Status, ins[v.Id].ExpiresOn, primary.GetValueOrDefault(v.Id),
            parts.GetValueOrDefault(v.Id), open.GetValueOrDefault(v.Id)));
        return string.IsNullOrWhiteSpace(insurance) ? rows.ToList() : rows.Where(r => r.InsuranceStatus == insurance).ToList();
    }

    public async Task<VendorView> GetAsync(Guid id, CancellationToken ct) => await ViewAsync(await FindAsync(id, ct), ct);

    public async Task<IReadOnlyList<PartLinkView>> PartVendorsAsync(Guid partId, CancellationToken ct)
    {
        if (!await db.Set<Part>().AnyAsync(p => p.Id == partId, ct)) throw new NotFoundException("Part");
        var links = await db.Set<PartVendor>().AsNoTracking().Where(l => l.PartId == partId && l.Active).ToListAsync(ct);
        return await LinkViewsAsync(links, ct);
    }

    public async Task<IReadOnlyList<PriceView>> PricesAsync(Guid vendorId, Guid? partId, CancellationToken ct)
    {
        var vendor = await FindAsync(vendorId, ct);
        var q = db.Set<PartPrice>().AsNoTracking().Where(p => p.VendorId == vendor.Id);
        if (partId is { } pid) q = q.Where(p => p.PartId == pid);
        var rows = await q.OrderByDescending(p => p.EffectiveOn).ThenByDescending(p => p.RecordedAt).Take(1000).ToListAsync(ct);
        var partIds = rows.Select(r => r.PartId).Distinct().ToList();
        var numbers = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PartNumber, ct);
        var names = await lookups.UserNamesAsync(rows.Select(r => (Guid?)r.RecordedBy), ct);
        return rows.Select(r => new PriceView(r.Id, r.PartId, numbers.GetValueOrDefault(r.PartId, string.Empty), vendor.Id, vendor.Name, r.UnitPriceUsd, r.PurchaseUnitId,
            r.EffectiveOn, r.Source, r.ReceiptLineId, r.RecordedAt, names.GetValueOrDefault(r.RecordedBy))).ToList();
    }

    // ------------------------------------------------------------------ VN1 create, VN2 edit

    public async Task<VendorView> CreateAsync(VendorBody body, CancellationToken ct)
    {
        var name = PurchasingText.Required(body.Name, 2, 120, "name", "The vendor name");
        await EnsureNameFreeAsync(name, null, body.AcknowledgeSimilarName == true, ct);
        var taxId = await TaxIdAsync(body.TaxId, ct);
        var v = new Vendor
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Name = name, Status = VendorStates.Active,
            PaymentTerms = PurchasingText.Optional(body.PaymentTerms, 120, "paymentTerms", "Payment terms"), TaxId = taxId,
            Notes = PurchasingText.Optional(body.Notes, 2000, "notes", "Notes"),
        };
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorCreated, PurchasingEntityTypes.Vendor, v.Id, null, new { name = v.Name, status = v.Status }), ct);
        return await ViewAsync(v, ct);
    }

    public async Task<VendorView> EditAsync(Guid id, VendorBody body, CancellationToken ct)
    {
        var v = await FindAsync(id, ct);
        if (body.RowVersion is { } rv && rv != v.RowVersion) throw new ConcurrencyException(await ViewAsync(v, ct));
        var name = PurchasingText.Required(body.Name, 2, 120, "name", "The vendor name");
        var changed = new List<string>();
        if (name != v.Name)
        {
            if (v.Status == VendorStates.Active) await EnsureNameFreeAsync(name, v.Id, body.AcknowledgeSimilarName == true, ct);
            v.Name = name;
            changed.Add("name");
        }

        var terms = PurchasingText.Optional(body.PaymentTerms, 120, "paymentTerms", "Payment terms");
        if (terms != v.PaymentTerms) { v.PaymentTerms = terms; changed.Add("paymentTerms"); }
        var notes = PurchasingText.Optional(body.Notes, 2000, "notes", "Notes");
        if (notes != v.Notes) { v.Notes = notes; changed.Add("notes"); }
        // CSE-R5-30: an omitted tax id (null) keeps the stored one (a form without the field never clears it); an empty string clears it
        if (body.TaxId is not null)
        {
            var taxId = await TaxIdAsync(body.TaxId, ct);
            if (taxId is null && !await access.HasAllSitesAsync(Actions.Edit, ct)) throw new ForbiddenException("Only a person who may edit vendors at all sites can clear a tax id.");
            if (taxId != v.TaxId) { v.TaxId = taxId; changed.Add("taxId"); } // the value itself is never audited
        }
        if (changed.Count == 0) return await ViewAsync(v, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, null, new { kind = PurchasingEventKinds.Fields, changed }), ct);
        return await ViewAsync(v, ct);
    }

    // ------------------------------------------------------------------ VN3 deactivate, VN4 reactivate

    public async Task<VendorView> DeactivateAsync(Guid id, ReasonBody body, CancellationToken ct)
    {
        var v = await FindAsync(id, ct);
        if (v.Status != VendorStates.Active) throw new CodedException(409, PurchasingErrors.VendorNotInState, "This vendor is already inactive.");
        var reason = PurchasingText.Reason(body.Reason);
        var open = await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.VendorId == v.Id && PurchaseOrderStates.Open.Contains(o.State))
            .OrderBy(o => o.Number).Select(o => o.Number).ToListAsync(ct);
        if (open.Count > 0)
            throw new CodedException(409, PurchasingErrors.VendorHasOpenOrders, $"Open orders: {string.Join(", ", open)}. Close or cancel them first.",
                new Dictionary<string, object?> { ["orders"] = open });
        v.Status = VendorStates.Inactive;
        v.DeactivatedAt = clock.UtcNow;
        v.DeactivatedBy = access.ActorId;
        v.DeactivatedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorDeactivated, PurchasingEntityTypes.Vendor, v.Id, new { status = VendorStates.Active },
            new { status = v.Status }, reason), ct);
        return await ViewAsync(v, ct);
    }

    public async Task<VendorView> ReactivateAsync(Guid id, CancellationToken ct)
    {
        var v = await FindAsync(id, ct);
        if (v.Status != VendorStates.Inactive) throw new CodedException(409, PurchasingErrors.VendorNotInState, "This vendor is already active.");
        await EnsureNameFreeAsync(v.Name, v.Id, acknowledged: true, ct);
        v.Status = VendorStates.Active;
        v.DeactivatedAt = null;
        v.DeactivatedBy = null;
        v.DeactivatedReason = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, new { status = VendorStates.Inactive },
            new { kind = PurchasingEventKinds.Reactivated, status = v.Status }), ct);
        return await ViewAsync(v, ct);
    }

    // ------------------------------------------------------------------ contacts (VN2 kind contact)

    public async Task<VendorView> AddContactAsync(Guid vendorId, ContactBody body, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var c = new VendorContact { OrgId = v.OrgId, Id = Ids.New(), VendorId = v.Id };
        ApplyContact(c, body);
        if (c.IsPrimary) await ClearPrimaryAsync(v.Id, null, ct);
        db.Add(c);
        await db.SaveChangesAsync(ct);
        await ContactAuditAsync(v.Id, c.Id, "added", ["name", "role", "email", "phone", "isPrimary", "notes"], ct);
        return await ViewAsync(v, ct);
    }

    public async Task<VendorView> EditContactAsync(Guid vendorId, Guid contactId, ContactBody body, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var c = await db.Set<VendorContact>().SingleOrDefaultAsync(x => x.Id == contactId && x.VendorId == v.Id && x.RemovedAt == null, ct) ?? throw new NotFoundException("Contact");
        var before = (c.Name, c.Role, c.Email, c.Phone, c.IsPrimary, c.Notes);
        ApplyContact(c, body);
        if (c.IsPrimary && !before.IsPrimary) await ClearPrimaryAsync(v.Id, c.Id, ct);
        var changed = new List<string>();
        if (before.Name != c.Name) changed.Add("name");
        if (before.Role != c.Role) changed.Add("role");
        if (before.Email != c.Email) changed.Add("email");
        if (before.Phone != c.Phone) changed.Add("phone");
        if (before.IsPrimary != c.IsPrimary) changed.Add("isPrimary");
        if (before.Notes != c.Notes) changed.Add("notes");
        if (changed.Count == 0) return await ViewAsync(v, ct);
        await db.SaveChangesAsync(ct);
        await ContactAuditAsync(v.Id, c.Id, "edited", changed, ct);
        return await ViewAsync(v, ct);
    }

    public async Task<VendorView> RemoveContactAsync(Guid vendorId, Guid contactId, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var c = await db.Set<VendorContact>().SingleOrDefaultAsync(x => x.Id == contactId && x.VendorId == v.Id && x.RemovedAt == null, ct) ?? throw new NotFoundException("Contact");
        c.RemovedAt = clock.UtcNow;
        c.RemovedBy = access.ActorId;
        c.IsPrimary = false;
        await db.SaveChangesAsync(ct);
        await ContactAuditAsync(v.Id, c.Id, "removed", [], ct);
        return await ViewAsync(v, ct);
    }

    private static void ApplyContact(VendorContact c, ContactBody body)
    {
        c.Name = PurchasingText.Required(body.Name, 1, 120, "name", "The contact name");
        c.Role = PurchasingText.Optional(body.Role, 60, "role", "The role");
        var email = PurchasingText.Optional(body.Email, 254, "email", "The email address")?.ToLowerInvariant();
        if (email is not null && (email.Length < 3 || email.Count(ch => ch == '@') != 1 || email.StartsWith('@') || email.EndsWith('@') || email.Any(char.IsWhiteSpace)))
            throw new ValidationException("email", "Enter an email address such as name@example.com.");
        c.Email = email;
        c.Phone = PurchasingText.Optional(body.Phone, 40, "phone", "The phone number");
        c.IsPrimary = body.IsPrimary ?? c.IsPrimary;
        c.Notes = PurchasingText.Optional(body.Notes, 500, "notes", "Notes");
    }

    /// <summary>One live primary contact per vendor: the old flag is cleared and saved before the new one is written (ux_vendor_contact_primary).</summary>
    private async Task ClearPrimaryAsync(Guid vendorId, Guid? except, CancellationToken ct)
    {
        var old = await db.Set<VendorContact>().Where(x => x.VendorId == vendorId && x.IsPrimary && x.RemovedAt == null && x.Id != except).ToListAsync(ct);
        if (old.Count == 0) return;
        foreach (var o in old) o.IsPrimary = false;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Contact changes are audited by field NAME only: no address, phone or note text in a payload (CSE-17).</summary>
    private Task<AuditRef> ContactAuditAsync(Guid vendorId, Guid contactId, string change, IReadOnlyList<string> fields, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, vendorId, null,
            new { kind = PurchasingEventKinds.Contact, contactId, change, changed = fields }), ct);

    // ------------------------------------------------------------------ insurance certificates (VN2 kind certificate)

    /// <summary>Validates the certificate form BEFORE the file is stored (nothing is stored when the form is invalid).</summary>
    public async Task<CertificateFields> CheckCertificateAsync(Guid vendorId, CertificateFields fields, CancellationToken ct)
    {
        await FindAsync(vendorId, ct);
        if (fields.ExpiresOn is not { } expires) throw new ValidationException("expiresOn", "Enter the expiry date of the certificate.");
        if (fields.EffectiveOn is { } eff && eff > expires) throw new ValidationException("expiresOn", "The expiry date cannot be before the effective date.");
        return new CertificateFields(PurchasingText.Optional(fields.Insurer, 120, "insurer", "The insurer"),
            PurchasingText.Optional(fields.PolicyNumber, 60, "policyNumber", "The policy number"), fields.EffectiveOn, expires);
    }

    /// <summary>A past expiry is allowed (it shows Expired). The live certificates of the vendor are superseded by the new one.</summary>
    public async Task<VendorView> AddCertificateAsync(Guid vendorId, Guid fileId, CertificateFields fields, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var f = await CheckCertificateAsync(vendorId, fields, ct);
        var now = clock.UtcNow;
        var live = await db.Set<VendorInsuranceCertificate>().Where(c => c.VendorId == v.Id && c.SupersededAt == null).ToListAsync(ct);
        foreach (var old in live)
        {
            old.SupersededAt = now;
            old.SupersededBy = access.ActorId;
        }

        var cert = new VendorInsuranceCertificate
        {
            OrgId = v.OrgId, Id = Ids.New(), VendorId = v.Id, FileObjectId = fileId, Insurer = f.Insurer, PolicyNumber = f.PolicyNumber, EffectiveOn = f.EffectiveOn,
            ExpiresOn = f.ExpiresOn!.Value,
        };
        db.Add(cert);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, null,
            new { kind = PurchasingEventKinds.Certificate, certificateId = cert.Id, fileId, expiresOn = cert.ExpiresOn, superseded = live.Select(c => c.Id).ToArray() }), ct);
        return await ViewAsync(v, ct);
    }

    public async Task<Guid> CertificateFileAsync(Guid vendorId, Guid certificateId, CancellationToken ct)
    {
        await FindAsync(vendorId, ct);
        return await db.Set<VendorInsuranceCertificate>().AsNoTracking().Where(c => c.Id == certificateId && c.VendorId == vendorId).Select(c => (Guid?)c.FileObjectId)
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Certificate");
    }

    // ------------------------------------------------------------------ part links (VN2 kind part_link) and prices

    public async Task<VendorView> AddPartLinkAsync(Guid vendorId, PartLinkBody body, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var part = await db.Set<Part>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == body.PartId, ct) ?? throw new NotFoundException("Part");
        if (part.Status != Run5InventoryValues.PartActive) throw new CodedException(409, PurchasingErrors.PartRetired, $"Part {part.PartNumber} is retired.");
        if (await db.Set<PartVendor>().AnyAsync(l => l.PartId == part.Id && l.VendorId == v.Id && l.Active, ct))
            throw new CodedException(409, PurchasingErrors.PartLinkExists, $"Part {part.PartNumber} is already linked to {v.Name}.");
        if (body.LeadTimeDays is < 0 or > MaxLeadTimeDays) throw new ValidationException("leadTimeDays", $"The lead time is 0 to {MaxLeadTimeDays} days.");
        if (body.MinOrderQty is <= 0) throw new ValidationException("minOrderQty", "The minimum order quantity is greater than zero.");
        if (body.OrderMultiple is <= 0) throw new ValidationException("orderMultiple", "The order multiple is greater than zero.");
        await PurchaseFactorAsync(db, part.Id, part.BaseUnitId, body.PurchaseUnitId, ct);
        var preferred = body.Preferred == true;
        if (preferred) await ClearPreferredAsync(part.Id, null, ct);
        var link = new PartVendor
        {
            OrgId = v.OrgId, Id = Ids.New(), PartId = part.Id, VendorId = v.Id, Preferred = preferred, LeadTimeDays = body.LeadTimeDays, MinOrderQty = body.MinOrderQty,
            OrderMultiple = body.OrderMultiple, PurchaseUnitId = body.PurchaseUnitId == part.BaseUnitId ? null : body.PurchaseUnitId, Active = true,
        };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await LinkAuditAsync(v.Id, link, "added", ct);
        return await ViewAsync(v, ct);
    }

    /// <summary>"Make preferred" (D14): the previous preferred link of the part is cleared in the same transaction, both audited in one event.</summary>
    public async Task<VendorView> MakePreferredAsync(Guid vendorId, Guid linkId, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var link = await db.Set<PartVendor>().SingleOrDefaultAsync(l => l.Id == linkId && l.VendorId == v.Id && l.Active, ct) ?? throw new NotFoundException("Part link");
        if (link.Preferred) return await ViewAsync(v, ct);
        if (v.Status != VendorStates.Active) throw new CodedException(409, PurchasingErrors.VendorInactive, "An inactive vendor cannot be the preferred vendor of a part.");
        var previous = await ClearPreferredAsync(link.PartId, link.Id, ct);
        link.Preferred = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, v.Id, new { preferredLinkIds = previous },
            new { kind = PurchasingEventKinds.PartLink, change = PurchasingEventKinds.PreferredChange, linkId = link.Id, partId = link.PartId }), ct);
        return await ViewAsync(v, ct);
    }

    public async Task<VendorView> RemovePartLinkAsync(Guid vendorId, Guid linkId, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var link = await db.Set<PartVendor>().SingleOrDefaultAsync(l => l.Id == linkId && l.VendorId == v.Id && l.Active, ct) ?? throw new NotFoundException("Part link");
        link.Active = false;
        link.Preferred = false;
        link.RemovedAt = clock.UtcNow;
        link.RemovedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await LinkAuditAsync(v.Id, link, "removed", ct);
        return await ViewAsync(v, ct);
    }

    public async Task<PriceView> RecordPriceAsync(Guid vendorId, PriceBody body, CancellationToken ct)
    {
        var v = await FindAsync(vendorId, ct);
        var part = await db.Set<Part>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == body.PartId, ct) ?? throw new NotFoundException("Part");
        await PurchaseFactorAsync(db, part.Id, part.BaseUnitId, body.PurchaseUnitId, ct);
        if (!PriceFits(body.UnitPriceUsd)) throw new ValidationException("unitPriceUsd", "Enter a price of 0 or more with at most 4 decimals.");
        var row = await prices.AppendAsync(part.Id, v.Id, body.UnitPriceUsd, body.PurchaseUnitId == part.BaseUnitId ? null : body.PurchaseUnitId,
            body.EffectiveOn ?? lookups.TodayUtc, PriceSources.Manual, null, ct);
        var name = (await lookups.UserNamesAsync([row.RecordedBy], ct)).GetValueOrDefault(row.RecordedBy);
        return new PriceView(row.Id, part.Id, part.PartNumber, v.Id, v.Name, row.UnitPriceUsd, row.PurchaseUnitId, row.EffectiveOn, row.Source, null, row.RecordedAt, name);
    }

    internal static bool PriceFits(decimal price) => price >= 0 && decimal.Round(price, PurchasingMath.UnitPriceScale) == price;

    /// <summary>
    /// The exact conversion factor of a purchase unit to the part's base unit (spec 2.5): 1 for the base unit (or none); a unit with no
    /// live purchase conversion is refused (422 no_conversion).
    /// </summary>
    internal static async Task<decimal> PurchaseFactorAsync(AppDbContext db, Guid partId, Guid baseUnitId, Guid? unitId, CancellationToken ct)
    {
        if (unitId is null || unitId == baseUnitId) return 1m;
        return await db.Set<PartUomConversion>().AsNoTracking()
                   .Where(c => c.PartId == partId && c.UnitId == unitId && c.RetiredAt == null && c.ForPurchase).Select(c => (decimal?)c.FactorToBase).SingleOrDefaultAsync(ct)
               ?? throw new CodedException(422, PurchasingErrors.NoConversion, "This unit has no purchase conversion for the part; add the conversion on the part first.");
    }

    private async Task<Guid[]> ClearPreferredAsync(Guid partId, Guid? except, CancellationToken ct)
    {
        var old = await db.Set<PartVendor>().Where(l => l.PartId == partId && l.Preferred && l.Active && l.Id != except).ToListAsync(ct);
        if (old.Count == 0) return [];
        foreach (var o in old) o.Preferred = false;
        await db.SaveChangesAsync(ct); // ux_part_vendor_preferred: the old flag is gone before the new one is written
        return old.Select(o => o.Id).ToArray();
    }

    private Task<AuditRef> LinkAuditAsync(Guid vendorId, PartVendor link, string change, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorUpdated, PurchasingEntityTypes.Vendor, vendorId, null,
            new
            {
                kind = PurchasingEventKinds.PartLink, change, linkId = link.Id, partId = link.PartId, preferred = link.Preferred, leadTimeDays = link.LeadTimeDays,
                minOrderQty = link.MinOrderQty, orderMultiple = link.OrderMultiple, purchaseUnitId = link.PurchaseUnitId,
            }), ct);

    // ------------------------------------------------------------------ helpers

    private async Task<Vendor> FindAsync(Guid id, CancellationToken ct) =>
        await db.Set<Vendor>().SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException(Entity);

    /// <summary>409 vendor_name_taken among active vendors; a similar name (punctuation ignored) is a warning until acknowledged (spec 4.3).</summary>
    private async Task EnsureNameFreeAsync(string name, Guid? self, bool acknowledged, CancellationToken ct)
    {
        var key = PurchasingText.NameKey(name);
        var live = await db.Set<Vendor>().AsNoTracking().Where(v => v.Status == VendorStates.Active && v.Id != self).Select(v => new { v.Id, v.Name }).ToListAsync(ct);
        var taken = live.FirstOrDefault(v => PurchasingText.NameKey(v.Name) == key);
        if (taken is not null)
            throw new CodedException(409, PurchasingErrors.VendorNameTaken, $"An active vendor is already named {taken.Name}.", new Dictionary<string, object?> { ["vendorId"] = taken.Id });
        if (acknowledged) return;
        var loose = PurchasingText.Loose(name);
        var similar = live.Where(v => loose.Length > 0 && PurchasingText.Loose(v.Name) == loose).ToList();
        if (similar.Count > 0)
            throw new CodedException(409, PurchasingErrors.DuplicateNameWarning, $"A vendor with a similar name exists: {similar[0].Name}. Confirm to save it anyway.",
                new Dictionary<string, object?> { ["similar"] = similar.Select(s => new { id = s.Id, name = s.Name }).ToList() });
    }

    /// <summary>The tax id is written and shown only with purchasing.edit (spec 4.1); without it a value in the body is refused.</summary>
    private async Task<string?> TaxIdAsync(string? value, CancellationToken ct)
    {
        var t = PurchasingText.Optional(value, 40, "taxId", "The tax id");
        if (t is not null && !await access.HasAllSitesAsync(Actions.Edit, ct)) // CSE-R5-30: vendors are organization-wide, so the grant at ALL sites
            throw new ForbiddenException("Only a person who may edit vendors at all sites can record a tax id.");
        return t;
    }

    private async Task<VendorView> ViewAsync(Vendor v, CancellationToken ct)
    {
        var contacts = await db.Set<VendorContact>().AsNoTracking().Where(c => c.VendorId == v.Id && c.RemovedAt == null).OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Name)
            .Select(c => new VendorContactView(c.Id, c.Name, c.Role, c.Email, c.Phone, c.IsPrimary, c.Notes)).ToListAsync(ct);
        var certRows = await (from c in db.Set<VendorInsuranceCertificate>().AsNoTracking().Where(c => c.VendorId == v.Id)
                              join f in db.Set<FileObject>() on c.FileObjectId equals f.Id into files
                              from f in files.DefaultIfEmpty()
                              orderby c.ExpiresOn descending
                              select new { c, FileName = f == null ? null : f.OriginalName }).ToListAsync(ct);
        var today = lookups.TodayUtc;
        var certificates = certRows.Select(x => new CertificateView(x.c.Id, x.c.FileObjectId, x.FileName, x.c.Insurer, x.c.PolicyNumber, x.c.EffectiveOn, x.c.ExpiresOn,
            x.c.SupersededAt is not null ? InsuranceStatuses.Superseded : x.c.ExpiresOn >= today ? InsuranceStatuses.Current : InsuranceStatuses.Expired)).ToList();
        var ins = (await lookups.InsuranceAsync([v.Id], today, ct))[v.Id];
        var links = await db.Set<PartVendor>().AsNoTracking().Where(l => l.VendorId == v.Id && l.Active).ToListAsync(ct);
        var open = await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.VendorId == v.Id && PurchaseOrderStates.Open.Contains(o.State)).OrderBy(o => o.Number)
            .Select(o => new OrderRef(o.Id, o.Number, o.State)).ToListAsync(ct);
        var openReqs = await db.Set<Requisition>().AsNoTracking().CountAsync(r => r.VendorId == v.Id && RequisitionStates.Open.Contains(r.State), ct);
        var seeTaxId = await access.HasAllSitesAsync(Actions.Edit, ct); // CSE-R5-30
        var loose = PurchasingText.Loose(v.Name);
        var others = await db.Set<Vendor>().AsNoTracking().Where(x => x.Id != v.Id && x.Status == VendorStates.Active).Select(x => x.Name).ToListAsync(ct);
        var similar = others.Where(n => loose.Length > 0 && PurchasingText.Loose(n) == loose).ToList();
        return new VendorView(v.Id, v.Name, v.Status, v.PaymentTerms, seeTaxId ? v.TaxId : null, v.Notes, v.DeactivatedAt, v.DeactivatedReason, ins.Status, ins.ExpiresOn,
            contacts, certificates, await LinkViewsAsync(links, ct), open, openReqs, similar, v.RowVersion);
    }

    private async Task<IReadOnlyList<PartLinkView>> LinkViewsAsync(IReadOnlyList<PartVendor> links, CancellationToken ct)
    {
        if (links.Count == 0) return [];
        var partIds = links.Select(l => l.PartId).Distinct().ToList();
        var vendorIds = links.Select(l => l.VendorId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(x => vendorIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var unitIds = links.Where(l => l.PurchaseUnitId != null).Select(l => l.PurchaseUnitId!.Value).Distinct().ToList();
        var units = await db.Set<UnitOfMeasure>().AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Code, ct);
        var current = await prices.CurrentAsync(partIds, vendorIds, ct);
        return links.OrderBy(l => parts[l.PartId].PartNumber).Select(l =>
        {
            var price = current.GetValueOrDefault((l.PartId, l.VendorId));
            return new PartLinkView(l.Id, l.PartId, parts[l.PartId].PartNumber, parts[l.PartId].Description, l.VendorId, vendors[l.VendorId].Name, vendors[l.VendorId].Status,
                l.Preferred, l.LeadTimeDays, l.MinOrderQty, l.OrderMultiple, l.PurchaseUnitId, l.PurchaseUnitId is { } u ? units.GetValueOrDefault(u) : null, l.Active,
                price?.UnitPriceUsd, price?.EffectiveOn);
        }).ToList();
    }
}
