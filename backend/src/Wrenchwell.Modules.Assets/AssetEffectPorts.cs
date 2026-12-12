using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 14 R5 (G1 set_flag, clear_flag; spec 2.3 "set and cleared only by record effects"): the asset flag writes of a signed record's effect, in
/// the signing transaction. Person-only (the protected-flag guard as built; the signer is the actor); the flag events are the AST-12 ones with
/// the record named in the note. The asset row is locked by the caller first. Generic: the flag code is the layout's data.
/// </summary>
public sealed class PackFlagEffects(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, IAssetStructureReader structure) : IPackFlagEffects
{
    private async Task<(Asset Asset, Guid SiteId, Guid DefId)> ResolveAsync(Guid assetId, string flagCode, CancellationToken ct)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        var def = await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => f.Code == flagCode && f.Active).Select(f => (Guid?)f.Id).SingleOrDefaultAsync(ct)
                  ?? throw new CodedException(422, "flag_unknown", $"No installed pack registers the flag {flagCode}.");
        return (asset, loc.SiteId, def);
    }

    public async Task<bool> SetAsync(Guid assetId, string flagCode, Guid recordId, CancellationToken ct = default)
    {
        var (asset, site, def) = await ResolveAsync(assetId, flagCode, ct);
        if (await db.Set<AssetPackFlag>().AnyAsync(f => f.AssetId == assetId && f.PackFlagDefinitionId == def && f.ClearedAt == null, ct)) return false;
        var note = $"Set by signed record {recordId:D}";
        db.Add(new AssetPackFlag { OrgId = asset.OrgId, Id = Ids.New(), AssetId = assetId, PackFlagDefinitionId = def, Note = note });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.pack_flag_set", AssetService.RecordType, assetId, new { flag = flagCode, set = false },
            new { flag = flagCode, set = true, note, source_record_id = recordId }, SiteId: site, FieldName: "pack_flag"), ct);
        return true;
    }

    public async Task<bool> ClearAsync(Guid assetId, string flagCode, Guid recordId, CancellationToken ct = default)
    {
        var (_, site, def) = await ResolveAsync(assetId, flagCode, ct);
        var flag = await db.Set<AssetPackFlag>().SingleOrDefaultAsync(f => f.AssetId == assetId && f.PackFlagDefinitionId == def && f.ClearedAt == null, ct);
        if (flag is null) return false;
        flag.ClearedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.pack_flag_cleared", AssetService.RecordType, assetId, new { flag = flagCode, set = true },
            new { flag = flagCode, set = false, source_record_id = recordId }, SiteId: site, FieldName: "pack_flag"), ct);
        return true;
    }
}

/// <summary>
/// Run 14 R5 (G1 set_attribute; RR22): an asset attribute written by a record effect through the one attribute service (the protected-attribute
/// path as the person: person-only, the class verbs, the change and correction rules, records.attribute.changed or .corrected).
/// </summary>
public sealed class PackAttributeEffects(AttributeValueService attributes) : IPackAttributeEffects
{
    public async Task SetAsync(Guid assetId, string attributeCode, string value, DateOnly effectiveFrom, string editKind, string reason, CancellationToken ct = default) =>
        _ = await attributes.SetAsync(assetId, attributeCode, new SetAttributeValue(value, effectiveFrom, editKind, reason), ct);
}
