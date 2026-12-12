using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// The asset aggregate (scr-ast-asset-add, scr-ast-asset-detail): identity and tag rules (AST-05), equipment tree
/// (AST-02), duplicate and naming warnings (AST-06), catch-all guard and quick create (AST-07), safety-critical flag
/// (AST-11), pack flags (AST-12), statuses and derived downtime (AST-15), retire never delete (AST-16), commercial
/// values (AST-18), restricted editing (AST-26) and the asset-level downtime cost rate (AST-29). Every change writes
/// one audit event in the same transaction (PLT-22).
/// </summary>
public sealed partial class AssetService(
    AppDbContext db,
    IAuditWriter audit,
    AssetAccess access,
    IAssetStructureReader structure,
    RestrictionEvaluator restrictions,
    DataQualityRecorder dq,
    EquipmentTree tree,
    INumberingService numbering,
    IPackSwitches packs,
    IRetentionStamper retention,
    Wrenchwell.Modules.Catalog.Contracts.INamingConvention naming,
    ClassFieldValues classFields,
    IClock clock,
    Wrenchwell.Modules.Inventory.Contracts.IInstrumentCalibration calibration,
    IActorContext actor,
    IRefusalAudit refusals,
    IReturnToServiceGate returnGate,
    Wrenchwell.Data.RuleLookup ruleData,
    ClassPackRules packRules,
    IEnumerable<IDisposalGuard> disposalGuards,
    IServiceProvider services,
    IClassMeterProvisioner classMeters,
    IEnumerable<IAssetFlagObserver> flagObservers, // Run 15 R5 (FDA-06): told after a person's flag set or clear
    Microsoft.Extensions.Logging.ILogger<AssetService> log)
{
    // Run 13 R1 (FL5): resolved on use (the disposal service needs this service; no constructor cycle)
    private AssetDisposalService DisposalService() => (AssetDisposalService)services.GetService(typeof(AssetDisposalService))!;

    public const string RecordType = "asset";
    private const string ShortCodeSequence = "asset_short_code";
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);
    private static readonly string[] NoSerial = ["", "n/a", "na", "none", "unknown", "0"];

    // ---------------------------------------------------------------- create

    public async Task<AssetCheckResult> CheckAsync(CreateAsset req, CancellationToken ct = default)
    {
        var loc = req.LocationId is { } l ? await structure.LocationAsync(l, ct) : null;
        var cls = req.ClassId is { } c ? await structure.ClassAsync(c, ct) : null;
        var parent = req.ParentAssetId is { } p ? await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == p, ct) : null;
        return new AssetCheckResult(await WarningsAsync(null, req.Name, req.Manufacturer, req.SerialNumber, loc, cls, parent, req.InstallDate, req.PurchaseDate, ct));
    }

    public async Task<CreatedAsset> CreateAsync(CreateAsset req, CancellationToken ct = default)
    {
        var created = (await CreateCoreAsync(req, null, ct)).Created;
        return created with { ValueCheckFindings = await ValueCheckFindingsAsync(created.Id, ct) }; // Run 13b R3 (HCF-30)
    }

    /// <summary>The create path shared by Add asset and the CSV import (R5a): same validation, warnings and data-quality items.</summary>
    private async Task<(CreatedAsset Created, List<AssetWarning> Warnings)> CreateCoreAsync(CreateAsset req, ImportStamp? import, CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (req.Id is { } clientId)
        {
            if (!Ids.IsVersion7(clientId)) throw new ValidationException("id", "Use a version 7 UUID for a client-generated id.");
            var existing = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == clientId, ct);
            if (existing is not null)
            {
                // PDM Decision 1: an idempotent replay returns the original result; a different payload under the same id is a conflict
                if (SamePayload(existing, req)) return (new CreatedAsset(existing.Id, existing.ShortCode, true), []);
                throw new ConflictException("An asset with this id already exists with different details.");
            }
        }

        if (req.CatchAll && !await access.HasAsync(Areas.Assets, Actions.Administer, ct))
        {
            throw new ForbiddenException("Only an administrator can create a catch-all asset.");
        }

        var errors = new Dictionary<string, string[]>();
        var name = Clean(req.Name);
        if (name is null) errors["name"] = ["Name is required."];
        else if (name.Length > 200) errors["name"] = ["Keep the name to 200 characters."];

        LocationFacts? loc = null;
        if (req.LocationId is null) errors["locationId"] = ["Location is required."];
        else
        {
            loc = await structure.LocationAsync(req.LocationId.Value, ct);
            if (loc is null || !await access.HasForSiteAsync(Areas.Assets, Actions.Create, loc.SiteId, ct)) errors["locationId"] = ["Choose a location in your sites."];
            else if (!loc.Open) errors["locationId"] = ["This location or its site is closed and takes no new assets."];
        }

        ClassFacts? cls = null;
        if (req.ClassId is null) errors["classId"] = ["Class is required."];
        else
        {
            cls = await structure.ClassAsync(req.ClassId.Value, ct);
            if (cls is null) errors["classId"] = ["Choose a class."];
            else if (!cls.Active) errors["classId"] = ["This class is retired; choose an active class."];
        }

        var tag = Clean(req.Tag);
        if (tag is null && !req.QuickCreate) errors["tag"] = ["Tag is required."];
        else if (tag is { Length: > 100 }) errors["tag"] = ["Keep the tag to 100 characters."];
        else if (tag is not null && await TagHolderAsync(tag, null, ct) is { } holder) errors["tag"] = [$"Tag {tag} is already used by {holder}, which is not retired."];

        ValidateText(errors, "description", req.Description, 4000);
        ValidateText(errors, "manufacturer", req.Manufacturer, 150);
        ValidateText(errors, "model", req.Model, 150);
        ValidateText(errors, "serialNumber", req.SerialNumber, 150);
        ValidateText(errors, "supplierName", req.SupplierName, 200);
        ValidateMoney(errors, "purchaseCost", req.PurchaseCost, "Purchase cost");
        ValidateMoney(errors, "replacementValue", req.ReplacementValue, "Replacement value");

        var criticalityId = req.CriticalityLevelId ?? cls?.DefaultCriticalityLevelId; // class default applied once at creation (fn-ast-class-defaults)
        if (req.CriticalityLevelId is { } levelId && await structure.CriticalityAsync(levelId, ct) is not { Active: true }) errors["criticalityLevelId"] = ["Choose an active criticality level."];

        Asset? parent = null;
        if (req.ParentAssetId is { } parentId)
        {
            parent = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == parentId, ct);
            if (parent is null || !await VisibleAsync(parent, ct)) errors["parentAssetId"] = ["Choose a parent asset."];
            else if (!AssetStatuses.IsLive(parent.Status)) errors["parentAssetId"] = ["The parent asset is retired; choose an active parent."];
        }

        // R5c (AST-09 S2): class fields, listed as entered or from the class default; required ones enforced on a full create
        var fieldValues = cls is null ? [] : await classFields.ResolveForCreateAsync(cls.Id, req.CustomFields, !req.QuickCreate, errors, ct);

        // Run 13 R1 (FL2, FL3; FLT-12, 13, 56): the class rules of a pack class (required fields, the class action verb, person-only fields)
        var packCfg = ClassPackRules.Config(cls);
        var attributes = req.Attributes ?? [];
        DateOnly? siteToday = null;
        if (packCfg is not null && loc is not null)
        {
            if (packCfg.RequiredFields.Count > 0 && req.QuickCreate)
                throw new CodedException(422, AssetPackClassCodes.ClassRequiresFullRecord, $"An asset of class {cls!.Name} needs its full record; quick create is not available for this class.");
            siteToday = await packRules.SiteTodayAsync(loc.SiteId, ct);
            var values = new ClassPackRules.Values(Clean(req.Manufacturer), Clean(req.Model), Clean(req.SerialNumber),
                attributes.Where(a => a.Code is not null).GroupBy(a => a.Code!.Trim()).ToDictionary(g => g.Key, g => g.Last().Value?.Trim()));
            ClassPackRules.CheckRequired(packCfg, cls!.Name, values, siteToday.Value.Year, errors);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (packCfg is not null && loc is not null)
        {
            var protectedSent = attributes.Where(a => a.Code is not null && !string.IsNullOrWhiteSpace(a.Value) && packCfg.Protects("attribute:" + a.Code.Trim()))
                .Select(a => "attribute:" + a.Code!.Trim()).ToList();
            if (req.SafetyCritical && packCfg.Protects("safety_critical")) protectedSent.Add("safety_critical");
            await packRules.EnsurePersonAsync(req.Id ?? Guid.Empty, protectedSent, "POST /assets", ct, packCfg, import is not null);
            // Run 14 R1 (F1303, REF-10): a class that names a create verb checks it INSTEAD of edit_identification (a technician creates the
            // minimal appliance); a protected value sent with the create also needs the class edit_protected verb
            await packRules.EnsureVerbAsync(packCfg.CreateVerb ?? packCfg.EditIdentificationVerb, loc.SiteId, ct);
            await packRules.EnsureProtectedVerbAsync(packCfg, protectedSent, loc.SiteId, ct);
        }

        var warnings = await WarningsAsync(null, name, req.Manufacturer, req.SerialNumber, loc, cls, parent, req.InstallDate, req.PurchaseDate, ct);
        EnsureAcknowledged(warnings, req.AcknowledgedWarnings);

        var canEdit = await access.HasForSiteAsync(Areas.Assets, Actions.Edit, loc!.SiteId, ct);
        var needsCompletion = req.QuickCreate || !canEdit; // a technician's create is a quick create flagged for completion (AST-07 S4)
        await tree.LockAsync(ct);
        var shortCode = await numbering.NextAsync(ShortCodeSequence, null, ct);
        var now = clock.UtcNow;
        var asset = new Asset
        {
            OrgId = orgId, Id = req.Id ?? Ids.New(), ShortCode = shortCode, Tag = tag ?? shortCode, Name = name!, Description = Clean(req.Description),
            AssetClassId = cls!.Id, LocationId = loc.Id, ParentAssetId = parent?.Id, Manufacturer = Clean(req.Manufacturer), Model = Clean(req.Model),
            SerialNumber = Clean(req.SerialNumber), CriticalityLevelId = criticalityId, SafetyCritical = req.SafetyCritical, Status = AssetStatuses.InService,
            InstallDate = req.InstallDate, PurchaseDate = req.PurchaseDate, PurchaseCost = req.PurchaseCost, ReplacementValue = req.ReplacementValue,
            SupplierName = Clean(req.SupplierName), IsCatchAll = req.CatchAll, NeedsCompletion = needsCompletion, ClientTime = req.ClientTime,
            DeviceId = Clean(req.DeviceId), ExternalKey = import?.ExternalKey, ImportBatchId = import?.BatchId,
        };
        db.Add(asset);
        await db.SaveChangesAsync(ct);
        await tree.InsertLeafAsync(asset.Id, parent?.Id, ct);
        db.Add(new AssetTagHistory { OrgId = orgId, Id = Ids.New(), AssetId = asset.Id, Tag = asset.Tag, ValidFrom = now, ChangeReason = "Created" });
        foreach (var (definitionId, _, value) in fieldValues) classFields.Add(orgId, asset.Id, definitionId, value);
        await db.SaveChangesAsync(ct);
        // Run 13 R1 (FLT-12 AC2): the attribute values land in the same unit of work as the asset
        var attrWrites = siteToday is { } today ? await packRules.WriteAsync(orgId, asset.Id, attributes, today, AttributeEditKinds.Changed, null, ct, packCfg) : [];

        var acknowledged = warnings.Select(w => w.Code).ToList();
        var source = import is null ? "Asset add" : $"Import {import.BatchNumber}";
        foreach (var w in warnings)
        {
            var kind = DataQualityKinds.ForWarning(w.Code);
            if (kind.Length > 0) await dq.RecordAsync(kind, RecordType, asset.Id, "rule", new { source, warning = w.Code, message = w.Message, related_asset_id = w.RelatedAssetId, acknowledged_by = access.ActorId }, ct);
        }

        if (await RetiredTagHolderAsync(asset.Tag, asset.Id, ct) is { } previous)
        {
            await dq.RecordAsync(DataQualityKinds.TagReuse, RecordType, asset.Id, "rule", new { source, tag = asset.Tag, previous_asset_id = previous }, ct);
            warnings.Add(new AssetWarning(AssetWarningCodes.TagReuse, "tag", $"Tag {asset.Tag} was used before by a retired asset.", previous, null));
        }

        if (req.CatchAll) await dq.RecordAsync(DataQualityKinds.CatchAll, RecordType, asset.Id, "user", new { source = import is null ? "Create catch-all asset" : source }, ct);
        // Run 13b R1 (HR3, HCF-11-AC2): a class that expects pack flags asks for them: the missing_field item names them (a new asset has none
        // set); the save is never refused (D4)
        IReadOnlyList<string> missingFlags = packCfg is null ? [] : ClassPackConfigRules.ExpectedFlags(cls.PackConfig);
        if (missingFlags.Count > 0)
            await dq.RecordAsync(DataQualityKinds.MissingField, RecordType, asset.Id, "rule",
                new { source = needsCompletion ? (import is null ? "Quick create" : source) : "Expected flag", missing_flags = missingFlags }, ct);
        else if (needsCompletion) await dq.RecordAsync(DataQualityKinds.MissingField, RecordType, asset.Id, "rule", new { source = import is null ? "Quick create" : source }, ct);

        await audit.WriteAsync(new AuditEntry("asset.created", RecordType, asset.Id, null, new
        {
            short_code = asset.ShortCode, asset.Tag, asset.Name, class_id = asset.AssetClassId, location_id = asset.LocationId, parent_asset_id = asset.ParentAssetId,
            asset.Manufacturer, asset.Model, serial_number = asset.SerialNumber, criticality_level_id = asset.CriticalityLevelId, safety_critical = asset.SafetyCritical,
            install_date = asset.InstallDate, purchase_date = asset.PurchaseDate, purchase_cost = asset.PurchaseCost, replacement_value = asset.ReplacementValue,
            supplier_name = asset.SupplierName, is_catch_all = asset.IsCatchAll, needs_completion = asset.NeedsCompletion, acknowledged_warnings = acknowledged,
            client_time = asset.ClientTime, custom_fields = fieldValues.ToDictionary(f => f.Label, f => f.Value.Display),
            external_key = asset.ExternalKey, import_batch_id = asset.ImportBatchId,
        }, SiteId: loc.SiteId), ct);
        if (packCfg is { Meters.Count: > 0 }) await classMeters.EnsureAsync(asset.Id, packCfg, null, ct); // Run 13 R1 (FLT-15 AC1)
        if (packCfg is not null)
            await packRules.SavedAsync(asset.Id, loc.SiteId, packCfg, new ClassPackRules.Values(null, null, null, new Dictionary<string, string?>()),
                new ClassPackRules.Values(asset.Manufacturer, asset.Model, asset.SerialNumber, attrWrites.ToDictionary(w => w.Code, w => (string?)w.New)),
                attrWrites, siteToday!.Value, AttributeEditKinds.Changed, ct, created: true);
        // Run 14 R5 (G10, REF-50-AC3): a pack class asset gets the instances of the PMs that activate on its own attribute date in this transaction
        if (packCfg is not null && services.GetService(typeof(IClassPmInstances)) is IClassPmInstances classPms) await classPms.EnsureForAssetAsync(asset.Id, ct);
        return (new CreatedAsset(asset.Id, asset.ShortCode, false), warnings);
    }

    // ---------------------------------------------------------------- edit

    public async Task<AssetDetail> UpdateAsync(Guid id, UpdateAsset req, CancellationToken ct = default)
    {
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();

        var errors = new Dictionary<string, string[]>();
        var name = Clean(req.Name);
        if (name is null) errors["name"] = ["Name is required."];
        else if (name.Length > 200) errors["name"] = ["Keep the name to 200 characters."];
        ClassFacts? cls = null;
        if (req.ClassId is null) errors["classId"] = ["Class is required."];
        else
        {
            cls = await structure.ClassAsync(req.ClassId.Value, ct);
            if (cls is null) errors["classId"] = ["Choose a class."];
            else if (!cls.Active && cls.Id != asset.AssetClassId) errors["classId"] = ["This class is retired; choose an active class."];
        }

        ValidateText(errors, "description", req.Description, 4000);
        ValidateText(errors, "manufacturer", req.Manufacturer, 150);
        ValidateText(errors, "model", req.Model, 150);
        ValidateText(errors, "serialNumber", req.SerialNumber, 150);
        ValidateText(errors, "supplierName", req.SupplierName, 200);
        ValidateMoney(errors, "purchaseCost", req.PurchaseCost, "Purchase cost");
        ValidateMoney(errors, "replacementValue", req.ReplacementValue, "Replacement value");
        if (req.CriticalityLevelId is { } levelId && levelId != asset.CriticalityLevelId && await structure.CriticalityAsync(levelId, ct) is not { Active: true })
        {
            errors["criticalityLevelId"] = ["Choose an active criticality level."];
        }

        Asset? parent = null;
        var parentChanged = req.ParentAssetId != asset.ParentAssetId;
        if (parentChanged && req.ParentAssetId is { } parentId)
        {
            parent = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == parentId, ct);
            if (parent is null || !await VisibleAsync(parent, ct)) errors["parentAssetId"] = ["Choose a parent asset."];
            else if (!AssetStatuses.IsLive(parent.Status)) errors["parentAssetId"] = ["The parent asset is retired; choose an active parent."];
            else if (await tree.WouldCycleAsync(asset.Id, parentId, ct)) errors["parentAssetId"] = ["This parent would make a cycle: it is this asset or one of its components."];
        }
        else if (!parentChanged && asset.ParentAssetId is { } current)
        {
            parent = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == current, ct);
        }

        // Run 13 R1 (FL2, FL3; FLT-12 AC3 to AC5, FLT-56): the class rules of the old and the new class
        var oldCfg = ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct));
        var newCfg = cls is null ? null : ClassPackRules.Config(cls);
        var cfg = newCfg ?? oldCfg;
        var attributes = req.Attributes ?? [];
        DateOnly today = default;
        Dictionary<string, string?> inForce = [];
        var protectedChanged = new List<(string Field, object? Old, object? New)>();
        var identificationChanged = false;
        if (cfg is not null)
        {
            today = await packRules.SiteTodayAsync(loc.SiteId, ct);
            // Run 13 Gate 4 (CS13-9; Tier 1 candidate: a back-dated vehicle record): the asset edit writes attribute values as of the site's today,
            // the date its protected-change check compares; a value dated any other day goes through the attribute routes (a dated change or a
            // correction with its reason and checks), so it is refused here before anything is decided
            if (attributes.Any(a => a.EffectiveFrom is { } ef && ef != today))
                throw new ValidationException("attributes", "The asset edit records attribute values as of today. Use the attribute history to record a value on another date.");
            inForce = await packRules.InForceAsync(asset.Id, today, ct);
            var sent = attributes.Where(a => a.Code is not null).GroupBy(a => a.Code!.Trim()).ToDictionary(g => g.Key, g => g.Last().Value?.Trim());
            var resulting = new Dictionary<string, string?>(inForce, StringComparer.Ordinal);
            foreach (var (k, v) in sent) if (!string.IsNullOrWhiteSpace(v)) resulting[k] = v;
            if (newCfg is not null && cls is not null)
                ClassPackRules.CheckRequired(newCfg, cls.Name, new ClassPackRules.Values(Clean(req.Manufacturer), Clean(req.Model), Clean(req.SerialNumber), resulting), today.Year, errors);
            bool Protects(string f) => (oldCfg?.Protects(f) ?? false) || (newCfg?.Protects(f) ?? false);
            if (cls is not null && cls.Id != asset.AssetClassId && Protects("class")) protectedChanged.Add(("class", asset.AssetClassId, cls.Id));
            if (req.SafetyCritical != asset.SafetyCritical && Protects("safety_critical")) protectedChanged.Add(("safety_critical", asset.SafetyCritical, req.SafetyCritical));
            foreach (var (k, v) in sent)
                if (!string.IsNullOrWhiteSpace(v) && !string.Equals(inForce.GetValueOrDefault(k), v, StringComparison.Ordinal) && Protects("attribute:" + k))
                    protectedChanged.Add(("attribute:" + k, inForce.GetValueOrDefault(k), v));
            identificationChanged = !Same(req.Manufacturer, asset.Manufacturer) || !Same(req.Model, asset.Model) || !Same(req.SerialNumber, asset.SerialNumber)
                || sent.Any(s => !string.IsNullOrWhiteSpace(s.Value) && !string.Equals(inForce.GetValueOrDefault(s.Key), s.Value, StringComparison.Ordinal)
                                 && (cfg.IdentificationFields.Contains("attribute:" + s.Key) || cfg.OwnershipFields.Contains("attribute:" + s.Key)));
        }

        if (cfg is not null)
        {
            // a non-person is refused before anything else is reported (FLT-56 AC1); a person needs the class verb and a reason
            await packRules.EnsurePersonAsync(asset.Id, [.. protectedChanged.Select(p => p.Field)], "PUT /assets/{id}", ct, cfg, false);
            if (identificationChanged) await packRules.EnsureVerbAsync(cfg.EditIdentificationVerb, loc.SiteId, ct);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        // a protected field (class, safety critical, a flag) needs a reason; a protected attribute keeps its own edit kinds (a correction needs a reason)
        var protectedReason = protectedChanged.Any(p => !p.Field.StartsWith("attribute:", StringComparison.Ordinal)) ? ClassPackRules.RequireReason(req.Reason) : req.Reason?.Trim();

        // warnings only for what this edit changes
        var all = await WarningsAsync(asset.Id, name, req.Manufacturer, req.SerialNumber, loc, cls, parent, req.InstallDate, req.PurchaseDate, ct);
        var changed = all.Where(w => w.Code switch
        {
            AssetWarningCodes.DuplicateSerial => !Same(req.SerialNumber, asset.SerialNumber) || !Same(req.Manufacturer, asset.Manufacturer),
            AssetWarningCodes.SimilarName or AssetWarningCodes.NamingConvention => !Same(name, asset.Name) || cls!.Id != asset.AssetClassId,
            AssetWarningCodes.ParentInOtherLocation => parentChanged,
            AssetWarningCodes.PurchaseAfterInstall => req.InstallDate != asset.InstallDate || req.PurchaseDate != asset.PurchaseDate,
            _ => true,
        }).ToList();
        EnsureAcknowledged(changed, req.AcknowledgedWarnings);

        await CustodyGuard.EnsureClassChangeAllowedAsync(db, access, asset.Id, asset.AssetClassId, cls!.Id, ct); // custody (spec 4.6): not to a non-portable class while out
        var before = Snapshot(asset);
        if (parentChanged)
        {
            await tree.LockAsync(ct);
            // re-check under the lock: a concurrent move may have changed the tree since validation
            if (req.ParentAssetId is { } p2 && await tree.WouldCycleAsync(asset.Id, p2, ct)) throw new ValidationException("parentAssetId", "This parent would make a cycle: it is this asset or one of its components.");
            await tree.MoveSubtreeAsync(asset.Id, req.ParentAssetId, ct);
        }

        asset.Name = name!;
        asset.AssetClassId = cls!.Id;
        asset.ParentAssetId = req.ParentAssetId;
        asset.Description = Clean(req.Description);
        asset.Manufacturer = Clean(req.Manufacturer);
        asset.Model = Clean(req.Model);
        asset.SerialNumber = Clean(req.SerialNumber);
        asset.CriticalityLevelId = req.CriticalityLevelId;
        asset.SafetyCritical = req.SafetyCritical;
        asset.InstallDate = req.InstallDate;
        asset.PurchaseDate = req.PurchaseDate;
        asset.PurchaseCost = req.PurchaseCost;
        asset.ReplacementValue = req.ReplacementValue;
        asset.SupplierName = Clean(req.SupplierName);
        var completed = req.MarkComplete && asset.NeedsCompletion;
        if (completed) asset.NeedsCompletion = false;
        var after = Snapshot(asset);
        var diffOld = Diff(before, after, true);
        var attrWrites = cfg is not null ? await packRules.WriteAsync(asset.OrgId, asset.Id, attributes, today, AttributeEditKinds.Changed, protectedReason, ct) : [];
        if (diffOld.Count == 0 && attrWrites.Count == 0) return await DetailAsync(id, ct);
        await db.SaveChangesAsync(ct);
        if (cfg is not null)
        {
            foreach (var (field, o, n) in protectedChanged) await packRules.ChangedAsync(asset.Id, loc.SiteId, field, o, n, protectedReason ?? string.Empty, ct);
            var afterAttrs = new Dictionary<string, string?>(inForce, StringComparer.Ordinal);
            foreach (var w in attrWrites) afterAttrs[w.Code] = w.New;
            await packRules.SavedAsync(asset.Id, loc.SiteId, cfg, new ClassPackRules.Values(before.GetValueOrDefault("manufacturer") as string, before.GetValueOrDefault("model") as string,
                    before.GetValueOrDefault("serial_number") as string, inForce),
                new ClassPackRules.Values(asset.Manufacturer, asset.Model, asset.SerialNumber, afterAttrs), attrWrites, today, AttributeEditKinds.Changed, ct);
            if (newCfg is { Meters.Count: > 0 }) await classMeters.EnsureAsync(asset.Id, newCfg, null, ct); // Run 13 R1 (FLT-15 AC1): idempotent by code
            if (diffOld.Count == 0) return await DetailAsync(id, ct);
        }

        foreach (var w in changed)
        {
            var kind = DataQualityKinds.ForWarning(w.Code);
            if (kind.Length > 0) await dq.RecordAsync(kind, RecordType, asset.Id, "rule", new { source = "Asset edit", warning = w.Code, message = w.Message, related_asset_id = w.RelatedAssetId, acknowledged_by = access.ActorId }, ct);
        }

        if (completed) await dq.ResolveAsync(DataQualityKinds.MissingField, RecordType, asset.Id, "Record completed", ct);
        var newValues = Diff(before, after, false);
        newValues["acknowledged_warnings"] = changed.Select(w => w.Code).ToList();
        await audit.WriteAsync(new AuditEntry("asset.updated", RecordType, asset.Id, diffOld, newValues, SiteId: loc.SiteId), ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>AST-05 S1: the tag changes, the short code and system id never do; the old tag stays in the history and searchable.</summary>
    public async Task<AssetDetail> ChangeTagAsync(Guid id, ChangeTag req, CancellationToken ct = default)
    {
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var tag = Clean(req.Tag);
        var reason = Clean(req.Reason);
        if (tag is null) errors["tag"] = ["Tag is required."];
        else if (tag.Length > 100) errors["tag"] = ["Keep the tag to 100 characters."];
        else if (NormalizeTag(tag) == asset.TagNormalized) errors["tag"] = ["This is the current tag."];
        else if (await TagHolderAsync(tag, asset.Id, ct) is { } holder) errors["tag"] = [$"Tag {tag} is already used by {holder}, which is not retired."];
        if (reason is null) errors["reason"] = ["Give a reason for the tag change."];
        else if (reason.Length > 500) errors["reason"] = ["Keep the reason to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var oldTag = asset.Tag;
        await ReplaceTagAsync(asset, tag!, reason!, ct);
        await audit.WriteAsync(new AuditEntry("asset.tag_changed", RecordType, asset.Id, new { tag = oldTag }, new { tag = asset.Tag }, reason, SiteId: loc.SiteId, FieldName: "tag"), ct);
        return await DetailAsync(id, ct);
    }

    private async Task ReplaceTagAsync(Asset asset, string tag, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var current = await db.Set<AssetTagHistory>().SingleOrDefaultAsync(h => h.AssetId == asset.Id && h.ValidTo == null, ct);
        if (current is not null)
        {
            current.ValidTo = current.ValidFrom >= now ? current.ValidFrom.AddTicks(10) : now;
            await db.SaveChangesAsync(ct); // close the old row before the new current row (uq_asset_tag_history_current)
        }

        asset.Tag = tag;
        db.Add(new AssetTagHistory { OrgId = asset.OrgId, Id = Ids.New(), AssetId = asset.Id, Tag = tag, ValidFrom = current?.ValidTo ?? now, ChangeReason = reason });
        await db.SaveChangesAsync(ct);
        if (await RetiredTagHolderAsync(tag, asset.Id, ct) is { } previous)
        {
            await dq.RecordAsync(DataQualityKinds.TagReuse, RecordType, asset.Id, "rule", new { source = "Tag change", tag, previous_asset_id = previous }, ct);
        }
    }

    /// <summary>Run 13 R1 (FLT-15 AC1): "Add engine-hour meter": an on-demand meter of the class pack_config, once per asset.</summary>
    public async Task<AssetDetail> AddClassMeterAsync(Guid id, string code, CancellationToken ct = default)
    {
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        var cfg = ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)) ?? throw new ValidationException("code", "This class has no class meters.");
        await classMeters.EnsureAsync(asset.Id, cfg, code.Trim(), ct);
        return await DetailAsync(id, ct);
    }

    // ---------------------------------------------------------------- pack flags (AST-12)

    /// <summary>Review fix (FX3-5): the coded state of a flag already as asked (set already set, clear already clear), read by the bulk path, never by message text.</summary>
    internal static readonly IReadOnlyDictionary<string, object?> PackFlagUnchanged = new Dictionary<string, object?> { ["state"] = "unchanged" };

    public async Task<AssetDetail> SetPackFlagAsync(Guid id, SetPackFlag req, CancellationToken ct = default)
    {
        await GuardFlagAsync(id, req?.Code, "set", ct); // Run 9 R4 (PEN-39-AC2, AC4): a person only, before anything is looked up
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        ArgumentNullException.ThrowIfNull(req);
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        var code = Clean(req.Code);
        var def = code is null ? null : await PackFlagAsync(code, ct);
        if (def is null) throw new ValidationException("code", "No installed pack registers this flag.");
        if (def.Value.AppliesTo == Wrenchwell.Data.Entities.R4Values.AppliesLocation)
            throw new CodedException(422, AssetR4Codes.FlagNotForAsset, "This flag is set on locations or storerooms, not on assets."); // Run 9 R4 (D18)
        if (!await packs.IsActiveAsync(def.Value.PackCode, loc.SiteId, ct)) throw new ValidationException("code", "This flag's pack is not switched on for this site.");
        var note = Clean(req.Note);
        // Run 15 R5 (FDA-05-AC2, spec 4.2): a flag whose content item says reason_required needs a note of 3 to 500 characters
        if (await PackFlagGroups.ReasonRequiredAsync(db, def.Value.Id, loc.SiteId, ct) && note is not { Length: >= PackFlagReasons.Min and <= PackFlagReasons.Max })
            throw new CodedException(422, PackFlagReasons.ReasonRequiredCode, PackFlagReasons.Message);
        if (note is { Length: > 500 }) throw new ValidationException("note", "Keep the note to 500 characters.");
        if (await db.Set<AssetPackFlag>().AnyAsync(f => f.AssetId == id && f.PackFlagDefinitionId == def.Value.Id && f.ClearedAt == null, ct))
        {
            throw new ConflictException("This flag is already set.", PackFlagUnchanged);
        }

        // Run 14 R6 (REF-62-AC4, RR23): at most one live flag of an exclusive group per asset (content key exclusive_group; the asset row lock
        // orders two people at once); the first flag stays
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {id} FOR UPDATE", ct);
        if (await PackFlagGroups.ConflictAsync(db, id, def.Value.Id, loc.SiteId, ct) is { } other)
            throw new CodedException(409, PackFlagGroups.ConflictCode, $"This asset already carries {other}, a flag of the same group. Clear it first.");

        var assignmentId = Ids.New();
        db.Add(new AssetPackFlag { OrgId = asset.OrgId, Id = assignmentId, AssetId = id, PackFlagDefinitionId = def.Value.Id, Note = note });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("This flag is already set.", PackFlagUnchanged); // PEN-39-AC3: two people at the same moment, the unique live index answers
        }
        await audit.WriteAsync(new AuditEntry("asset.pack_flag_set", RecordType, id, new { flag = code, set = false }, new { flag = code, set = true, note }, SiteId: loc.SiteId, FieldName: "pack_flag"), ct);
        await dq.ExpectedFlagChangedAsync(id, code!, set: true, ct); // Run 13b R1 (HCF-11-AC3): an expected flag set clears its data-quality ask
        // Run 12 R4 (SAF-05-AC6): a flag the PM basis rule names, set over basis-less inspection PMs, writes one notice listing them (they keep running)
        if ((await Wrenchwell.Data.PmBasisData.FlagIdsAsync(db, ruleData, ct)).Contains(def.Value.Id)
            && await Wrenchwell.Data.PmBasisData.BasislessAsync(db, ruleData, id, ct) is { Count: > 0 } basisless)
        {
            await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Scheduling.Contracts.PmBasisEvents.BasisMissingFlagged, RecordType, id, null,
                new { asset_id = id, flag = code, pm_schedule_ids = basisless, count = basisless.Count }, null, SiteId: loc.SiteId), ct);
        }

        await TellFlagObserversAsync(id, loc.SiteId, code!, true, assignmentId, ct); // Run 15 R5 (FDA-06-AC3)
        return await DetailAsync(id, ct);
    }

    public Task<AssetDetail> ClearPackFlagAsync(Guid id, string code, CancellationToken ct = default) => ClearPackFlagAsync(id, code, null, ct);

    /// <summary>Run 15 R5 (FDA-05, spec 4.2): the clear takes an optional note, required (3 to 500 characters) for a reason_required flag; the clear audit row carries it.</summary>
    public async Task<AssetDetail> ClearPackFlagAsync(Guid id, string code, ClearPackFlag? req, CancellationToken ct = default)
    {
        await GuardFlagAsync(id, code, "clear", ct); // Run 9 R4 (PEN-39-AC2, AC4)
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        var def = await PackFlagAsync(code, ct) ?? throw new ValidationException("code", "No installed pack registers this flag.");
        // Run 15 G4 (CR1-4): a flag that is not set answers 409 unchanged before the note is judged (the bulk route then reports unchanged)
        var flag = await db.Set<AssetPackFlag>().SingleOrDefaultAsync(f => f.AssetId == id && f.PackFlagDefinitionId == def.Id && f.ClearedAt == null, ct)
                   ?? throw new ConflictException("This flag is not set.", PackFlagUnchanged);
        var note = Clean(req?.Note);
        if (await PackFlagGroups.ReasonRequiredAsync(db, def.Id, loc.SiteId, ct) && note is not { Length: >= PackFlagReasons.Min and <= PackFlagReasons.Max })
            throw new CodedException(422, PackFlagReasons.ReasonRequiredCode, PackFlagReasons.Message);
        if (note is { Length: > ClearNoteMax }) throw new ValidationException("note", $"Keep the note to {ClearNoteMax} characters.");
        flag.ClearedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.pack_flag_cleared", RecordType, id, new { flag = code, set = true }, new { flag = code, set = false, note }, note, SiteId: loc.SiteId,
            FieldName: "pack_flag"), ct);
        await dq.ExpectedFlagChangedAsync(id, code, set: false, ct); // Run 13b R1 (HCF-17-AC2): a cleared expected flag is asked for again
        await TellFlagObserversAsync(id, loc.SiteId, code, false, flag.Id, ct); // Run 15 R5 (FDA-06)
        return await DetailAsync(id, ct);
    }

    /// <summary>The bulk route's reason (3 to 1000) is the clear note of a flag that does not ask for one.</summary>
    private const int ClearNoteMax = 1000;

    /// <summary>
    /// Run 15 R5 (FDA-06, spec 4.2): the flag observers of the pack modules, after the change is stored, in the same unit of work. A failing
    /// observer never blocks the flag change (D4): its error is logged without personal data and the change stands.
    /// </summary>
    /// <remarks>
    /// Run 15 G4 (CR1-1): each observer runs under a savepoint (the FX15-6 pattern of <see cref="ShutdownPromptSavepoint"/>): a database error
    /// in it (which aborts a PostgreSQL transaction even when caught) is rolled back to the savepoint, and the entities the observer left
    /// tracked are detached, so the flag change, its audit row and the other observers still commit and nothing of the failed observer does.
    /// Run 15 G4 (CR2-1): the entities tracked before the observer ran are put back to their state and values of that moment (current and
    /// original values, state, modified properties), so the change tracker matches the database after the rollback: an observer's edit of an
    /// already-tracked entity (saved or not) never reaches the response, the audit or a later save.
    /// Run 15 G4 (CR2-2): with no ambient transaction there is no savepoint to roll back to, so a database error of an observer is rethrown
    /// (the behaviour before CR1-1) instead of being swallowed with nothing undone; other errors are logged as before and the tracker is not
    /// restored (without a transaction what the observer saved stays saved). Every caller today runs inside the request's tenant scope, which
    /// is a transaction (Pipeline BeginTenantScopeAsync; SetPackFlagAsync and ClearPackFlagAsync are reached only from the asset flag routes
    /// and PackFlagBulk), so this branch is defensive.
    /// </remarks>
    private async Task TellFlagObserversAsync(Guid assetId, Guid siteId, string code, bool set, Guid assignmentId, CancellationToken ct)
    {
        foreach (var o in flagObservers)
        {
            var tx = db.Database.CurrentTransaction;
            var before = TrackerSnapshot.Take(db);
            if (tx is not null) await tx.CreateSavepointAsync(FlagObserverSavepoint, ct);
            try
            {
                await o.OnFlagChangedAsync(assetId, siteId, code, set, assignmentId, ct);
                if (tx is not null) await tx.ReleaseSavepointAsync(FlagObserverSavepoint, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException && (tx is not null || e is not (DbUpdateException or Npgsql.PostgresException)))
            {
                if (tx is not null) await tx.RollbackToSavepointAsync(FlagObserverSavepoint, CancellationToken.None);
                before.Restore(db, rolledBack: tx is not null);
                Microsoft.Extensions.Logging.LoggerExtensions.LogError(log, "The flag observer {Observer} failed for asset {AssetId} flag {FlagCode}: {ErrorType}", o.GetType().Name, assetId, code, e.GetType().Name); // Run 17 R4 (S17-19)
            }
        }
    }

    private const string FlagObserverSavepoint = "flag_observer"; // Run 15 G4 (CR1-1)

// Run 15 G4 (CR2-1): the tracker snapshot moved to Wrenchwell.Data.TrackerSnapshot (OR37-1), shared with the failure observers.

    private async Task<(Guid Id, string Code, string Name, string Meaning, string PackCode, string AppliesTo)?> PackFlagAsync(string code, CancellationToken ct)
    {
        var row = await (from f in db.Set<PackFlagDefinition>()
                         join p in db.Set<Pack>() on f.PackId equals p.Id
                         where f.Code == code && f.Active
                         select new { f.Id, f.Code, f.Name, f.Meaning, PackCode = p.Code, f.AppliesTo }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.Id, row.Code, row.Name, row.Meaning, row.PackCode, row.AppliesTo);
    }

    /// <summary>Run 9 R4 (PEN-39-AC2): the refusal of a non-person actor is audited (assets.packflag.refused, naming the actor kind) in its own unit.</summary>
    private async Task GuardFlagAsync(Guid id, string? code, string verb, CancellationToken ct)
    {
        if (ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source)) return; // Run 12 R1c (F522): the source decides too
        // Run 13b R3 (HCF-48-AC4): an asset of another organization is the unknown-id 404 before any refusal detail (no row anywhere)
        if (!await db.Set<Asset>().AsNoTracking().AnyAsync(x => x.Id == id, ct)) throw new NotFoundException("Asset");
        await refusals.WriteAsync(new AuditEntry(AssetR4Events.PackFlagRefused, RecordType, id, null,
            new { flag = code?.Trim(), action = verb, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = ProtectedAttributeGuard.Code }, null), ct);
    }

    // ---------------------------------------------------------------- downtime cost rate (AST-29)

    public async Task<AssetDetail> SetDowntimeRateAsync(Guid id, SetDowntimeRate req, CancellationToken ct = default)
    {
        var (asset, loc) = await LoadAsync(id, ct);
        await EnsureEditableAsync(asset, loc, ct);
        if (req.RatePerHour is not { } rate) throw new ValidationException("ratePerHour", "Enter the rate per hour.");
        if (rate < 0) throw new ValidationException("ratePerHour", "The rate cannot be negative.");
        if (rate >= 10_000_000_000m) throw new ValidationException("ratePerHour", "The rate is too large.");
        if (decimal.Round(rate, 2) != rate) throw new ValidationException("ratePerHour", "Use at most two decimal places.");
        var note = Clean(req.Note);
        if (note is { Length: > 500 }) throw new ValidationException("note", "Keep the note to 500 characters.");
        var today = await BusinessDate.TodayAsync(db, ct);
        var rows = await db.Set<DowntimeCostRate>().Where(r => r.AppliesTo == "asset" && r.AssetId == id).OrderByDescending(r => r.EffectiveFrom).ToListAsync(ct);
        var inForce = rows.FirstOrDefault(r => r.EffectiveFrom <= today && (r.EffectiveTo == null || r.EffectiveTo > today));
        decimal? old = inForce?.RatePerHour;
        if (inForce is not null && inForce.EffectiveFrom == today)
        {
            // a second change on the same day replaces that day's rate; earlier days keep theirs (AST-29 S4)
            inForce.RatePerHour = rate;
            inForce.Note = note;
        }
        else
        {
            if (inForce is not null) inForce.EffectiveTo = today;
            db.Add(new DowntimeCostRate { OrgId = asset.OrgId, Id = Ids.New(), AppliesTo = "asset", AssetId = id, RatePerHour = rate, EffectiveFrom = today, Note = note });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.downtime_rate_set", RecordType, id, new { rate_per_hour = old }, new { rate_per_hour = rate, effective_from = today, note },
            SiteId: loc.SiteId, FieldName: "downtime_cost_rate"), ct);
        return await DetailAsync(id, ct);
    }

    // ---------------------------------------------------------------- shared helpers

    /// <summary>The asset and its location facts, or not found when absent, in another organization or outside the viewer's site scope.</summary>
    internal async Task<(Asset Asset, LocationFacts Location)> LoadAsync(Guid id, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        await access.EnsureVisibleAsync(Areas.Assets, loc.SiteId, "Asset", ct);
        return (asset, loc);
    }

    private async Task<bool> VisibleAsync(Asset a, CancellationToken ct)
    {
        var loc = await structure.LocationAsync(a.LocationId, ct);
        return loc is not null && await access.HasForSiteAsync(Areas.Assets, Actions.View, loc.SiteId, ct);
    }

    /// <summary>Edit permission at the asset's site, then the edit restriction, then the lifecycle (disposed is terminal, retired needs reactivation).</summary>
    internal async Task EnsureEditableAsync(Asset asset, LocationFacts loc, CancellationToken ct, bool allowRetired = false)
    {
        await access.EnsureAsync(Areas.Assets, Actions.Edit, loc.SiteId, "You do not have permission to change assets at this site.", ct);
        await restrictions.EnsureCanEditAsync(asset, ct);
        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("A disposed asset is terminal and cannot be changed.");
        if (asset.Status == AssetStatuses.Retired && !allowRetired) throw new ConflictException("This asset is retired. Reactivate it with a reason to make changes.");
    }

    public static string NormalizeTag(string tag) => Regex.Replace(tag.Trim(), @"\s+", " ").ToLowerInvariant();

    public static string? NormalizeSerial(string? serial)
    {
        if (serial is null) return null;
        var s = serial.Trim().ToLowerInvariant();
        return NoSerial.Contains(s) ? null : s;
    }

    /// <summary>Normalized-equal names: case, spacing and punctuation ignored ("Feed Pump 1" ~ "feed-pump 1").</summary>
    public static string NameKey(string name) => new(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Label of the live asset (not retired or disposed) holding the tag after normalization, or null.</summary>
    private async Task<string?> TagHolderAsync(string tag, Guid? self, CancellationToken ct)
    {
        var norm = NormalizeTag(tag);
        var holder = await db.Set<Asset>().Where(a => a.TagNormalized == norm && a.Id != self && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed)
            .Select(a => new { a.ShortCode, a.Name }).FirstOrDefaultAsync(ct);
        return holder is null ? null : $"{holder.ShortCode} {holder.Name}";
    }

    private async Task<Guid?> RetiredTagHolderAsync(string tag, Guid self, CancellationToken ct)
    {
        var norm = NormalizeTag(tag);
        return await db.Set<Asset>().Where(a => a.TagNormalized == norm && a.Id != self && (a.Status == AssetStatuses.Retired || a.Status == AssetStatuses.Disposed))
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
    }

    private async Task<List<AssetWarning>> WarningsAsync(Guid? self, string? name, string? manufacturer, string? serial, LocationFacts? loc, ClassFacts? cls, Asset? parent,
        DateOnly? installDate, DateOnly? purchaseDate, CancellationToken ct)
    {
        var warnings = new List<AssetWarning>();
        var serialNorm = NormalizeSerial(serial);
        if (serialNorm is not null)
        {
            var maker = Clean(manufacturer)?.ToLowerInvariant();
            var dup = await db.Set<Asset>().Where(a => a.SerialNormalized == serialNorm && a.Id != self && a.Status != AssetStatuses.Disposed)
                .Where(a => maker == null || a.Manufacturer == null || a.Manufacturer.ToLower() == maker)
                .Select(a => new { a.Id, a.ShortCode, a.Name }).FirstOrDefaultAsync(ct);
            if (dup is not null) warnings.Add(new AssetWarning(AssetWarningCodes.DuplicateSerial, "serialNumber", $"Serial {serial!.Trim()} is already on {dup.ShortCode} {dup.Name}.", dup.Id, dup.ShortCode));
        }

        if (Clean(name) is { } n && loc is not null && cls is not null)
        {
            var key = NameKey(n);
            var candidates = await db.Set<Asset>().Where(a => a.LocationId == loc.Id && a.AssetClassId == cls.Id && a.Id != self && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed)
                .Select(a => new { a.Id, a.ShortCode, a.Name }).ToListAsync(ct);
            var similar = candidates.FirstOrDefault(c => NameKey(c.Name) == key);
            if (similar is not null) warnings.Add(new AssetWarning(AssetWarningCodes.SimilarName, "name", $"{similar.ShortCode} {similar.Name} has a similar name in this location and class.", similar.Id, similar.ShortCode));
            // one convention syntax for the product: the Catalog placeholders ({site}, {class}, {nnn}, ...), D49
            if (!string.IsNullOrWhiteSpace(cls.NamingConvention))
            {
                var check = await naming.SuggestOrCheckAsync(cls.Id, new Wrenchwell.Modules.Catalog.Contracts.NamingAttributes(loc.Id, Clean(manufacturer), null, null), n, ct);
                if (check.Matches == false) warnings.Add(new AssetWarning(AssetWarningCodes.NamingConvention, "name", check.Message ?? $"The name does not follow the class naming convention {cls.NamingConvention}.", null, null));
            }
        }

        if (parent is not null && loc is not null && parent.LocationId != loc.Id)
        {
            warnings.Add(new AssetWarning(AssetWarningCodes.ParentInOtherLocation, "parentAssetId", $"The parent {parent.ShortCode} {parent.Name} is in another location.", parent.Id, parent.ShortCode));
        }

        if (installDate is { } i && purchaseDate is { } p && p > i)
        {
            warnings.Add(new AssetWarning(AssetWarningCodes.PurchaseAfterInstall, "purchaseDate", "The purchase date is later than the install date.", null, null));
        }

        return warnings;
    }

    private static void EnsureAcknowledged(IReadOnlyList<AssetWarning> warnings, IReadOnlyList<string>? acknowledged)
    {
        var missing = warnings.Where(w => acknowledged is null || !acknowledged.Contains(w.Code)).ToList();
        if (missing.Count == 0) return;
        var errors = new Dictionary<string, string[]> { ["acknowledgedWarnings"] = missing.Select(w => w.Code).ToArray() };
        foreach (var g in missing.GroupBy(w => w.Field)) errors[g.Key] = g.Select(w => w.Message).ToArray(); // every warning on a field, not only the last
        throw new ValidationException(errors, "Review and acknowledge the warnings before saving.");
    }

    private static bool SamePayload(Asset a, CreateAsset r) =>
        Same(r.Name, a.Name) && r.ClassId == a.AssetClassId && r.LocationId == a.LocationId && r.ParentAssetId == a.ParentAssetId
        && (Clean(r.Tag) is null || NormalizeTag(r.Tag!) == a.TagNormalized) && Same(r.Manufacturer, a.Manufacturer) && Same(r.Model, a.Model)
        && Same(r.SerialNumber, a.SerialNumber) && Same(r.Description, a.Description) && Same(r.SupplierName, a.SupplierName) && r.SafetyCritical == a.SafetyCritical
        && r.InstallDate == a.InstallDate && r.PurchaseDate == a.PurchaseDate && r.PurchaseCost == a.PurchaseCost && r.ReplacementValue == a.ReplacementValue
        && r.CatchAll == a.IsCatchAll && (r.CriticalityLevelId is null || r.CriticalityLevelId == a.CriticalityLevelId);

    private static bool Same(string? x, string? y) => string.Equals(Clean(x), Clean(y), StringComparison.Ordinal);

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void ValidateText(Dictionary<string, string[]> errors, string field, string? value, int max)
    {
        if (Clean(value) is { } v && v.Length > max) errors[field] = [$"Keep this to {max} characters."];
    }

    private static void ValidateMoney(Dictionary<string, string[]> errors, string field, decimal? value, string label)
    {
        if (value is not { } v) return;
        if (v < 0) errors[field] = [$"{label} cannot be negative."];
        else if (v >= 1_000_000_000_000m) errors[field] = [$"{label} is too large."];
        else if (decimal.Round(v, 2) != v) errors[field] = ["Use at most two decimal places."];
    }

    private static Dictionary<string, object?> Snapshot(Asset a) => new()
    {
        ["name"] = a.Name, ["class_id"] = a.AssetClassId, ["parent_asset_id"] = a.ParentAssetId, ["description"] = a.Description, ["manufacturer"] = a.Manufacturer,
        ["model"] = a.Model, ["serial_number"] = a.SerialNumber, ["criticality_level_id"] = a.CriticalityLevelId, ["safety_critical"] = a.SafetyCritical,
        ["install_date"] = a.InstallDate, ["purchase_date"] = a.PurchaseDate, ["purchase_cost"] = a.PurchaseCost, ["replacement_value"] = a.ReplacementValue,
        ["supplier_name"] = a.SupplierName, ["needs_completion"] = a.NeedsCompletion,
    };

    private static Dictionary<string, object?> Diff(Dictionary<string, object?> before, Dictionary<string, object?> after, bool old) =>
        before.Where(kv => !Equals(kv.Value, after[kv.Key])).ToDictionary(kv => kv.Key, kv => old ? kv.Value : after[kv.Key]);
}
