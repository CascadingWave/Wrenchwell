using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record AlternateBody(Guid AlternatePartId, string? Direction, string? Note);

public sealed record SuitabilityBody(Guid AssetClassId, bool Suitable);

/// <summary>
/// One alternate pair as seen from the viewed part. <see cref="PartId"/> is the OTHER part. Direction: "both"; "one_way" = the listed
/// part may replace the viewed part; "one_way_reverse" = the viewed part may replace the listed part. A retired listed part is shown
/// struck and never offered (<see cref="Retired"/>). <see cref="CanApprove"/> false with <see cref="ApproveBlockedReason"/> when the
/// caller added the pair and the two-person rule is on.
/// </summary>
public sealed record AlternateRow(Guid Id, Guid PartId, string PartNumber, string Direction, bool Approved, string? ApprovedByName, string? AddedByName,
    string? Note, bool Retired, bool CanApprove, string? ApproveBlockedReason);

public sealed record SuitabilityRow(Guid Id, Guid AssetClassId, string AssetClassName, bool Suitable);

public sealed record AttachmentRow(Guid Id, string Kind, string? Title, bool IsPrimary, bool Superseded, DateTimeOffset AddedAt, string? AddedByName,
    string ContentType, bool Held, string? RevisionLabel = null, DateOnly? ReceivedOn = null); // Run 12 R6 (SAF-64): a sheet's revision label and date received

public sealed record PartContextView(IReadOnlyList<AlternateRow> Alternates, IReadOnlyList<SuitabilityRow> Suitability, IReadOnlyList<AttachmentRow> Attachments,
    bool Hazardous, Guid? CurrentSdsId, IReadOnlyList<SdsUseAreaRef>? SdsUseAreas = null); // Run 12 R6 screens (F1006): the chemical's use areas, so the editor starts from the set

/// <summary>Run 12 R6 screens (SAF-64, F1006): one area where a chemical is used (a location node id and its name).</summary>
public sealed record SdsUseAreaRef(Guid Id, string Name);

/// <summary>
/// The catalogue context of a part (INV-02 alternates, INV-03 suitability, INV-04 hazard and attachments; Functional Spec Inventory v1
/// sections 5.2, 5.6, 9.3; Addendum D8, D9; build contract r2_design.md section 7). Organization-wide data: writes need inventory.edit at
/// all sites (the route's OnAllSites filter). No delete: an alternate pair and a suitability row are soft-removed, an attachment is
/// removed or superseded (a new safety data sheet supersedes the current one). Every change writes one audit event in the caller's
/// unit of work. Also the rule seam the work order side calls (<see cref="IPartRules"/>).
/// </summary>
public sealed class CatalogueService(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, IClock clock) : IPartRules
{
    public const string AlternateTwoPerson = "alternate_two_person";
    public const string AttachedToType = "part";
    public const string AttachmentTypeNotAllowed = "attachment_type_not_allowed";
    public const string OneWay = "one_way";
    public const string Both = "both";
    public const string OneWayReverse = "one_way_reverse";
    public const string KindPhoto = "photo";
    public const string KindSds = "sds";
    public const string KindOther = "other";
    private const string AlternateEntity = "part_alternate";
    private const string SuitabilityEntity = "part_class_suitability";
    private const string AttachmentEntity = "part_attachment";
    private const string AnotherPersonMustApprove = "Another person must approve";
    private static readonly string[] Kinds = [KindPhoto, KindSds, KindOther];

    // ------------------------------------------------------------------ the context view

    public async Task<PartContextView> ContextAsync(Guid partId, CancellationToken ct)
    {
        var part = await PartAsync(partId, ct);
        var pairs = await db.Set<PartAlternate>().AsNoTracking().Where(a => a.RemovedAt == null && (a.PartId == partId || a.AlternatePartId == partId)).ToListAsync(ct);
        var otherIds = pairs.Select(a => a.PartId == partId ? a.AlternatePartId : a.PartId).Distinct().ToList();
        var others = await db.Set<Part>().AsNoTracking().Where(p => otherIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var suit = await (from s in db.Set<PartClassSuitability>().AsNoTracking().Where(s => s.PartId == partId && s.RemovedAt == null)
                          join c in db.Set<AssetClass>() on s.AssetClassId equals c.Id
                          orderby c.Name
                          select new SuitabilityRow(s.Id, s.AssetClassId, c.Name, s.Suitable)).ToListAsync(ct);
        var atts = await db.Set<PartAttachment>().AsNoTracking().Where(a => a.PartId == partId && a.RemovedAt == null)
            .OrderBy(a => a.Kind).ThenByDescending(a => a.CreatedAt).ToListAsync(ct);
        var fileIds = atts.Select(a => a.FileObjectId).ToList();
        var files = await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var names = await NamesAsync(pairs.Select(p => p.CreatedBy).Concat(pairs.Where(p => p.ApprovedBy != null).Select(p => p.ApprovedBy!.Value))
            .Concat(atts.Select(a => a.CreatedBy)), ct);
        var twoPerson = await rules.BoolAsync(InventoryRules.StockSet, AlternateTwoPerson, ct);

        var alternates = pairs.OrderBy(p => others.TryGetValue(p.PartId == partId ? p.AlternatePartId : p.PartId, out var o) ? o.PartNumberKey : string.Empty).Select(p =>
        {
            var otherId = p.PartId == partId ? p.AlternatePartId : p.PartId;
            var other = others.GetValueOrDefault(otherId);
            var direction = p.Direction == Both ? Both : p.PartId == partId ? OneWay : OneWayReverse;
            var blocked = !p.Approved && twoPerson && p.CreatedBy == access.ActorId && !access.IsSystem ? AnotherPersonMustApprove : null;
            return new AlternateRow(p.Id, otherId, other?.PartNumber ?? string.Empty, direction, p.Approved, p.ApprovedBy is { } ab ? names.GetValueOrDefault(ab) : null,
                names.GetValueOrDefault(p.CreatedBy), p.Note, other is null || other.Status != PartStates.Active, !p.Approved && blocked is null, blocked);
        }).ToList();
        var attachments = atts.Select(a =>
        {
            var f = files.GetValueOrDefault(a.FileObjectId);
            return new AttachmentRow(a.Id, a.Kind, a.Title, a.IsPrimary, a.SupersededAt != null, a.CreatedAt, names.GetValueOrDefault(a.CreatedBy),
                f?.ContentType ?? string.Empty, f is null || f.ScanStatus is "pending_scan" or "infected", a.RevisionLabel, a.ReceivedOn);
        }).ToList();
        var sds = atts.FirstOrDefault(a => a.Kind == KindSds && a.SupersededAt == null)?.Id;
        // Run 12 R6 screens (SAF-64, F1006): the use areas the part records (names of the nodes the caller's organization holds; an id that no
        // longer resolves is left out of the names, never shown as an id)
        var areaIds = part.SdsUseAreaIds ?? [];
        var areas = areaIds.Length == 0 ? [] : await db.Set<LocationNode>().AsNoTracking().Where(n => areaIds.Contains(n.Id)).OrderBy(n => n.Name)
            .Select(n => new SdsUseAreaRef(n.Id, n.Name)).ToListAsync(ct);
        return new PartContextView(alternates, suit, attachments, part.Hazardous, sds, areas);
    }

    // ------------------------------------------------------------------ alternates (INV-02, D8)

    public async Task<PartContextView> AddAlternateAsync(Guid partId, AlternateBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await PartAsync(partId, ct);
        var direction = string.IsNullOrWhiteSpace(body.Direction) ? OneWay : body.Direction.Trim();
        var errors = new Dictionary<string, string[]>();
        if (direction is not (OneWay or Both)) errors["direction"] = ["Choose one way or both ways."];
        var note = Trim(body.Note);
        if (note is { Length: > 300 }) errors["note"] = ["The note is at most 300 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (body.AlternatePartId == partId) throw new CodedException(422, InventoryErrors.AlternateSelf, "A part cannot be its own alternate.");
        var alt = await db.Set<Part>().SingleOrDefaultAsync(p => p.Id == body.AlternatePartId, ct) ?? throw new ValidationException("alternatePartId", "Choose an alternate part from the catalogue.");
        if (part.Status != PartStates.Active || alt.Status != PartStates.Active)
            throw new CodedException(409, InventoryErrors.PartRetired, "Both parts must be active to add an alternate.");
        var exists = await db.Set<PartAlternate>().AnyAsync(a => a.RemovedAt == null &&
            ((a.PartId == partId && a.AlternatePartId == alt.Id) || (a.PartId == alt.Id && a.AlternatePartId == partId)), ct);
        if (exists) throw new CodedException(422, InventoryErrors.AlternatePairExists, $"{part.PartNumber} and {alt.PartNumber} are already alternates; change the existing pair.");

        var row = new PartAlternate { OrgId = org, Id = Ids.New(), PartId = partId, AlternatePartId = alt.Id, Direction = direction, Approved = false, Note = note };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.AlternateAdded, AlternateEntity, row.Id, null,
            new { partId, partNumber = part.PartNumber, alternatePartId = alt.Id, alternatePartNumber = alt.PartNumber, direction, note }), ct);
        return await ContextAsync(partId, ct);
    }

    public async Task<PartContextView> ApproveAlternateAsync(Guid partId, Guid alternateId, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        var row = await PairAsync(partId, alternateId, ct);
        if (row.Approved) return await ContextAsync(partId, ct); // already approved: nothing changes, no second event
        if (!access.IsSystem && row.CreatedBy == access.ActorId && await rules.BoolAsync(InventoryRules.StockSet, AlternateTwoPerson, ct))
            throw new ForbiddenException(AnotherPersonMustApprove);
        row.Approved = true;
        row.ApprovedBy = access.ActorId;
        row.ApprovedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.AlternateApproved, AlternateEntity, row.Id, new { approved = false },
            new { approved = true, partId = row.PartId, alternatePartId = row.AlternatePartId, direction = row.Direction }), ct);
        return await ContextAsync(partId, ct);
    }

    public async Task<PartContextView> RemoveAlternateAsync(Guid partId, Guid alternateId, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        var row = await PairAsync(partId, alternateId, ct);
        row.RemovedAt = clock.UtcNow;
        row.RemovedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.AlternateRemoved, AlternateEntity, row.Id, new { row.Approved, row.Direction },
            new { removed = true, partId = row.PartId, alternatePartId = row.AlternatePartId }), ct);
        return await ContextAsync(partId, ct);
    }

    private async Task<PartAlternate> PairAsync(Guid partId, Guid alternateId, CancellationToken ct) =>
        await db.Set<PartAlternate>().SingleOrDefaultAsync(a => a.Id == alternateId && a.RemovedAt == null && (a.PartId == partId || a.AlternatePartId == partId), ct)
        ?? throw new NotFoundException("Alternate");

    // ------------------------------------------------------------------ suitability (INV-03)

    public async Task<PartContextView> SetSuitabilityAsync(Guid partId, SuitabilityBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await PartAsync(partId, ct);
        var cls = await db.Set<AssetClass>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == body.AssetClassId, ct)
                  ?? throw new ValidationException("assetClassId", "Choose an asset class.");
        // one row per part and class: a cleared row is revived rather than duplicated
        var row = await db.Set<PartClassSuitability>().Where(s => s.PartId == partId && s.AssetClassId == cls.Id)
            .OrderBy(s => s.RemovedAt != null).FirstOrDefaultAsync(ct);
        object? before = null;
        if (row is null)
        {
            row = new PartClassSuitability { OrgId = org, Id = Ids.New(), PartId = partId, AssetClassId = cls.Id, Suitable = body.Suitable };
            db.Add(row);
        }
        else
        {
            if (row.RemovedAt is null && row.Suitable == body.Suitable) return await ContextAsync(partId, ct); // no change, no event
            before = new { suitable = row.RemovedAt is null ? row.Suitable : (bool?)null };
            row.Suitable = body.Suitable;
            row.RemovedAt = null;
            row.RemovedBy = null;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SuitabilitySet, SuitabilityEntity, row.Id, before,
            new { partId, partNumber = part.PartNumber, assetClassId = cls.Id, assetClass = cls.Name, suitable = body.Suitable }), ct);
        return await ContextAsync(partId, ct);
    }

    public async Task<PartContextView> ClearSuitabilityAsync(Guid partId, Guid rowId, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        var row = await db.Set<PartClassSuitability>().SingleOrDefaultAsync(s => s.Id == rowId && s.PartId == partId && s.RemovedAt == null, ct)
                  ?? throw new NotFoundException("Suitability");
        row.RemovedAt = clock.UtcNow;
        row.RemovedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SuitabilityCleared, SuitabilityEntity, row.Id, new { suitable = row.Suitable },
            new { partId, assetClassId = row.AssetClassId, cleared = true }), ct);
        return await ContextAsync(partId, ct);
    }

    // ------------------------------------------------------------------ attachments (INV-04, D9)

    /// <summary>Checks the form before any byte is stored: the part exists, the kind is photo | sds | other, the title is at most 200 characters.</summary>
    public async Task<(string Kind, string? Title)> CheckAttachmentAsync(Guid partId, string? kind, string? title, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        var k = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (!Kinds.Contains(k)) throw new CodedException(422, AttachmentTypeNotAllowed, "Choose photo, safety data sheet or other.");
        var t = Trim(title);
        if (t is { Length: > 200 }) throw new ValidationException("title", "The title is at most 200 characters.");
        return (k, t);
    }

    /// <summary>
    /// Links a stored file (attached_to_type 'part', attached_to_id the part) as an attachment. A new safety data sheet supersedes the
    /// current one; a photo becomes the primary photo when asked or when the part has none.
    /// </summary>
    public async Task<AttachmentRow> AddAttachmentAsync(Guid partId, Guid fileObjectId, string kind, string? title, bool isPrimary, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await PartAsync(partId, ct);
        if (!await db.Set<FileObject>().AnyAsync(f => f.Id == fileObjectId && f.AttachedToType == AttachedToType && f.AttachedToId == partId, ct))
            throw new NotFoundException("File");
        var now = clock.UtcNow;
        Guid? superseded = null;
        if (kind == KindSds)
        {
            var current = await db.Set<PartAttachment>().SingleOrDefaultAsync(a => a.PartId == partId && a.Kind == KindSds && a.SupersededAt == null && a.RemovedAt == null, ct);
            if (current is not null)
            {
                current.SupersededAt = now;
                current.SupersededBy = access.ActorId;
                superseded = current.Id;
                await db.SaveChangesAsync(ct); // before the insert: one current safety data sheet per part (partial unique index)
            }
        }

        var primary = false;
        if (kind == KindPhoto)
        {
            var currentPrimary = await db.Set<PartAttachment>().SingleOrDefaultAsync(a => a.PartId == partId && a.Kind == KindPhoto && a.IsPrimary && a.RemovedAt == null, ct);
            primary = isPrimary || currentPrimary is null;
            if (primary && currentPrimary is not null)
            {
                currentPrimary.IsPrimary = false;
                await db.SaveChangesAsync(ct); // one primary photo per part (partial unique index)
            }
        }

        var row = new PartAttachment { OrgId = org, Id = Ids.New(), PartId = partId, FileObjectId = fileObjectId, Kind = kind, Title = title, IsPrimary = primary };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.AttachmentAdded, AttachmentEntity, row.Id, null,
            new { partId, partNumber = part.PartNumber, kind, title, fileId = fileObjectId, isPrimary = primary, supersededAttachmentId = superseded }), ct);
        return (await ContextAsync(partId, ct)).Attachments.First(a => a.Id == row.Id); // the created attachment (201)
    }

    public async Task<PartContextView> RemoveAttachmentAsync(Guid partId, Guid attachmentId, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        var row = await db.Set<PartAttachment>().SingleOrDefaultAsync(a => a.Id == attachmentId && a.PartId == partId && a.RemovedAt == null, ct)
                  ?? throw new NotFoundException("Attachment");
        row.RemovedAt = clock.UtcNow;
        row.RemovedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.AttachmentRemoved, AttachmentEntity, row.Id, new { row.Kind, row.Title, row.IsPrimary },
            new { partId, removed = true, fileId = row.FileObjectId }), ct);
        return await ContextAsync(partId, ct);
    }

    /// <summary>The file object of a live attachment of the part (a superseded sheet stays readable); 404 otherwise.</summary>
    public async Task<Guid> AttachmentFileAsync(Guid partId, Guid attachmentId, CancellationToken ct)
    {
        _ = await PartAsync(partId, ct);
        return await db.Set<PartAttachment>().Where(a => a.Id == attachmentId && a.PartId == partId && a.RemovedAt == null).Select(a => (Guid?)a.FileObjectId)
                   .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Attachment");
    }

    // ------------------------------------------------------------------ IPartRules

    /// <summary>
    /// Spec 5.2: a part with no suitability row may be used on every class. Once a row exists, the part is allowed only on a class marked
    /// suitable directly or through an ancestor class (app.asset_class.parent_class_id); the nearest row up the hierarchy wins, so a
    /// descendant's own row overrides its ancestor's.
    /// </summary>
    public async Task<string?> SuitabilityRefusalAsync(Guid partId, IReadOnlyCollection<(Guid AssetClassId, string AssetLabel)> assets, CancellationToken ct = default)
    {
        if (assets.Count == 0) return null;
        var rows = await db.Set<PartClassSuitability>().AsNoTracking().Where(s => s.PartId == partId && s.RemovedAt == null)
            .ToDictionaryAsync(s => s.AssetClassId, s => s.Suitable, ct);
        if (rows.Count == 0) return null;
        var classes = await db.Set<AssetClass>().AsNoTracking().Select(c => new { c.Id, c.ParentClassId, c.Name }).ToDictionaryAsync(c => c.Id, ct);
        var partNumber = await db.Set<Part>().Where(p => p.Id == partId).Select(p => p.PartNumber).SingleOrDefaultAsync(ct) ?? string.Empty;
        foreach (var (classId, label) in assets)
        {
            bool? decided = null;
            Guid? c = classId;
            for (var depth = 0; c is { } id && depth < 64 && decided is null; depth++)
            {
                if (rows.TryGetValue(id, out var suitable)) decided = suitable;
                c = classes.TryGetValue(id, out var node) ? node.ParentClassId : null;
            }

            if (decided != true)
            {
                var className = classes.TryGetValue(classId, out var own) ? own.Name : "its class";
                return $"Part {partNumber} is not suitable for {label} (asset class {className}).";
            }
        }

        return null;
    }

    /// <summary>A live pair where <paramref name="alternatePartId"/> may replace <paramref name="partId"/> (one way stored that way, or both), with an active alternate.</summary>
    public async Task<(bool Exists, bool Approved)> AlternateAsync(Guid partId, Guid alternatePartId, CancellationToken ct = default)
    {
        var row = await (from a in db.Set<PartAlternate>().AsNoTracking()
                         join p in db.Set<Part>() on alternatePartId equals p.Id
                         where a.RemovedAt == null && p.Status == PartStates.Active &&
                               ((a.PartId == partId && a.AlternatePartId == alternatePartId) || (a.Direction == Both && a.PartId == alternatePartId && a.AlternatePartId == partId))
                         select new { a.Approved }).FirstOrDefaultAsync(ct);
        return row is null ? (false, false) : (true, row.Approved);
    }

    public async Task<(bool Hazardous, Guid? CurrentSdsId)> HazardAsync(Guid partId, CancellationToken ct = default)
    {
        var hazardous = await db.Set<Part>().Where(p => p.Id == partId).Select(p => (bool?)p.Hazardous).SingleOrDefaultAsync(ct) ?? false;
        var sds = await db.Set<PartAttachment>().Where(a => a.PartId == partId && a.Kind == KindSds && a.SupersededAt == null && a.RemovedAt == null)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        return (hazardous, sds);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<Part> PartAsync(Guid partId, CancellationToken ct) =>
        await db.Set<Part>().SingleOrDefaultAsync(p => p.Id == partId, ct) ?? throw new NotFoundException("Part");

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
