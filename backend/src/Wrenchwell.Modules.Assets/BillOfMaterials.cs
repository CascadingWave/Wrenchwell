using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// The asset's parts list (AST-20; INV-06 owns the bill of materials): free-text lines with a part placeholder until
/// the parts catalog arrives (S4). Run 5 R1 (INV-06, INV-07, AST-20; Addendum D7; M060 makes part_id a real composite foreign key):
/// a line links to a catalogue part (or is unlinked) by LinkAsync, which recomputes the derived criticality of the parts concerned in
/// the same unit of work. Asset-level lines only (model-level lines are a later item). The description text stays as written.
/// </summary>
public sealed class BomService(AppDbContext db, IAuditWriter audit, AssetRecordGuard guard, IPartCatalog parts)
{
    public const string RecordType = "asset_bom_line";

    public async Task<AssetBomView> ListAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        var lines = await db.Set<AssetBomLine>().Where(l => l.AssetId == assetId).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
        var names = await AssetRecordGuard.NamesAsync(db, lines.Select(l => l.CreatedBy), ct);
        var why = await guard.WhyNotAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        var partIds = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).Distinct().ToList();
        var numbers = partIds.Count == 0 ? [] : await db.Set<Part>().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PartNumber, ct);
        return new AssetBomView(assetId, lines.Select(l => Row(l, names) with { PartNumber = l.PartId is { } pid ? numbers.GetValueOrDefault(pid) : null }).ToList(), why is null, why);
    }

    /// <summary>AST-20 S1/S3: a description and a quantity greater than zero (at most three decimals).</summary>
    public async Task<BomLineRow> AddAsync(Guid assetId, NewBomLine req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        await guard.EnsureChangeAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        var errors = new Dictionary<string, string[]>();
        var description = AssetRecordGuard.Clean(req.PartDescription);
        if (description is null) errors["partDescription"] = ["Part description is required."];
        else if (description.Length > 300) errors["partDescription"] = ["Keep the part description to 300 characters."];
        if (req.Quantity is not { } qty) errors["quantity"] = ["Quantity is required."];
        else if (qty <= 0) errors["quantity"] = ["Quantity must be greater than 0."];
        else if (decimal.Round(qty, 3) != qty) errors["quantity"] = ["Use at most three decimal places."];
        else if (qty >= 1_000_000_000m) errors["quantity"] = ["The quantity is too large."];
        var note = AssetRecordGuard.Clean(req.Note);
        if (note is { Length: > 500 }) errors["note"] = ["Keep the note to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var line = new AssetBomLine { OrgId = orgId, Id = Ids.New(), AssetId = assetId, PartDescription = description!, Quantity = req.Quantity!.Value, Note = note };
        db.Add(line);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.bom_line_added", RecordType, line.Id, null,
            new { asset_id = assetId, part_description = description, quantity = line.Quantity, note, part_id = (Guid?)null }, SiteId: loc.SiteId), ct);
        return Row(line, await AssetRecordGuard.NamesAsync(db, [line.CreatedBy], ct));
    }

    /// <summary>INV-06 / AST-20 (Run 5): link the line to a catalogue part, or clear the link (partId null); assets.edit at the asset site.</summary>
    public async Task<BomLineRow> LinkAsync(Guid assetId, Guid lineId, Guid? partId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        await guard.EnsureChangeAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        var line = await db.Set<AssetBomLine>().SingleOrDefaultAsync(l => l.Id == lineId && l.AssetId == assetId, ct) ?? throw new NotFoundException("Parts list line");
        if (partId is { } pid && await parts.FindAsync(pid, ct) is null) throw new NotFoundException("Part");
        // INV-06-AC6: one line per part on an asset (the quantity is held on that line)
        if (partId is { } dup && await db.Set<AssetBomLine>().AnyAsync(l => l.AssetId == assetId && l.Id != lineId && l.PartId == dup, ct))
            throw new CodedException(409, "duplicate_bom_part", "Another line of this asset already links this part; change its quantity instead.");
        var before = line.PartId;
        if (before == partId) return Row(line, await AssetRecordGuard.NamesAsync(db, [line.CreatedBy], ct));
        line.PartId = partId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(LinkedEvent, RecordType, line.Id, new { part_id = before }, new { asset_id = assetId, part_id = partId }, SiteId: loc.SiteId), ct);
        await parts.RecomputeCriticalityAsync([.. new[] { before, partId }.Where(x => x is not null).Select(x => x!.Value).Distinct()], ct);
        var number = partId is { } p2 ? (await parts.FindAsync(p2, ct))?.PartNumber : null;
        return Row(line, await AssetRecordGuard.NamesAsync(db, [line.CreatedBy], ct)) with { PartNumber = number };
    }

    /// <summary>Run 5 three-segment audit name (UI Standard section 11) of a parts list line linked to (or unlinked from) a catalogue part.</summary>
    public const string LinkedEvent = "assets.bom_line.linked";

    private static BomLineRow Row(AssetBomLine l, Dictionary<Guid, string> names) =>
        new(l.Id, l.PartDescription, l.Quantity, l.Note, l.PartId, l.CreatedAt, names.GetValueOrDefault(l.CreatedBy, "Unknown"));
}
