using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13 R1 (FLT-13; spec R1 section 5): POST /assets/{id}/attributes/batch. Several attribute values of an asset of a pack class from one
/// effective date, all or none: the class required rules on the values in force at that date (owner required when ownership is not
/// carrier-owned), the person-only guard for protected attributes, the class action verb, a correction with a reason, one value per date (409).
/// </summary>
public sealed class VehicleAttributeBatch(AssetService assets, ClassPackRules rules, IAssetStructureReader structure, AttributeValueService values)
{
    public async Task<IReadOnlyList<AttributeChange>> SaveAsync(Guid assetId, AttributeBatch req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        await assets.EnsureEditableAsync(asset, loc, ct);
        var cls = await structure.ClassAsync(asset.AssetClassId, ct);
        var cfg = ClassPackRules.Config(cls) ?? ClassPackConfig.Empty;
        var items = (req.Items ?? []).Where(i => !string.IsNullOrWhiteSpace(i.Code)).Select(i => i with { Code = i.Code!.Trim(), Value = i.Value?.Trim() }).ToList();
        if (items.Count == 0) throw new ValidationException("items", "Give at least one attribute value.");
        if (items.GroupBy(i => i.Code).Any(g => g.Count() > 1)) throw new ValidationException("items", "Give each attribute once.");
        var kind = req.EditKind?.Trim() ?? AttributeEditKinds.Changed;
        if (!AttributeEditKinds.All.Contains(kind)) throw new ValidationException("editKind", "Choose changed (a new value from a date) or correction (the value was wrong).");

        var protectedFields = items.Where(i => cfg.Protects("attribute:" + i.Code)).Select(i => "attribute:" + i.Code!).ToList();
        await rules.EnsurePersonAsync(asset.Id, protectedFields, "POST /assets/{id}/attributes/batch", ct, cfg);
        // Run 13 R5 FX13-3 A1 / A2 (Developer rulings): after the class guard (its code and refusal row on a pack class), the single route's
        // checks on every item: the definition's own Protected flag through the same person-only guard (whatever the class), and a back-dated
        // "changed" value refused on effectiveFrom when a value is already recorded
        var batchToday = await rules.SiteTodayAsync(loc.SiteId, ct);
        await values.EnsureBatchAsync(asset.Id, loc.SiteId, [.. items.Select(i => i.Code!)], kind, req.EffectiveFrom ?? batchToday, ct);
        if (items.Any(i => cfg.IdentificationFields.Contains("attribute:" + i.Code) || cfg.OwnershipFields.Contains("attribute:" + i.Code)))
            await rules.EnsureVerbAsync(cfg.EditIdentificationVerb, loc.SiteId, ct);
        await rules.EnsureProtectedVerbAsync(cfg, protectedFields, loc.SiteId, ct); // Run 14 R1 (F1303)

        var today = await rules.SiteTodayAsync(loc.SiteId, ct);
        var from = req.EffectiveFrom ?? today;
        string? reason = req.Reason?.Trim();
        if (kind == AttributeEditKinds.Correction && (reason is null || reason.Length < ClassPackRules.ReasonMin))
            throw new CodedException(422, AttributeCodes.ReasonRequired, $"Give a reason of at least {ClassPackRules.ReasonMin} characters for a correction.");
        if (reason is { Length: > ClassPackRules.ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ClassPackRules.ReasonMax} characters.");

        var inForce = await rules.InForceAsync(asset.Id, from, ct);
        var resulting = new Dictionary<string, string?>(inForce, StringComparer.Ordinal);
        foreach (var i in items) if (!string.IsNullOrWhiteSpace(i.Value)) resulting[i.Code!] = i.Value;
        var errors = new Dictionary<string, string[]>();
        ClassPackRules.CheckRequired(cfg, cls?.Name ?? "asset", new ClassPackRules.Values(asset.Manufacturer, asset.Model, asset.SerialNumber, resulting), today.Year, errors);
        if (errors.Count > 0) throw new ValidationException(errors);

        var writes = await rules.WriteAsync(asset.OrgId, asset.Id, [.. items.Select(i => i with { EffectiveFrom = from })], from, kind, reason, ct, cfg);
        var after = new Dictionary<string, string?>(inForce, StringComparer.Ordinal);
        foreach (var w in writes) after[w.Code] = w.New;
        await rules.SavedAsync(asset.Id, loc.SiteId, cfg, new ClassPackRules.Values(asset.Manufacturer, asset.Model, asset.SerialNumber, inForce),
            new ClassPackRules.Values(asset.Manufacturer, asset.Model, asset.SerialNumber, after), writes, from, kind, ct);
        return [.. writes.Select(w => new AttributeChange(w.Code, w.Old, w.New, from, kind))];
    }
}

/// <summary>One value the batch wrote.</summary>
public sealed record AttributeChange(string Code, string? OldValue, string NewValue, DateOnly EffectiveFrom, string EditKind);
