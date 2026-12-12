using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Imports.Contracts.ImportCells;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// AST-08 template "assets" (R5a): one asset per row through the same create and edit paths as the screens. The
/// external key lives on the asset (app.asset.external_key, unique per organization), so a second import of the same
/// key never creates a second asset: "unchanged" when nothing differs, "updated" in update mode, an error in create
/// only mode. Class by name or class external key; location by location external key or by its path of short codes
/// from the site ("NG1/BLD-A/PR"); parent asset by external key. Warnings (duplicate serial, similar name, naming
/// convention, tag reuse) never block; they are reported per row and, when the batch commits, recorded as
/// data-quality items (AST-06 S4). A catch-all row needs an administrator (AST-07 S3).
/// </summary>
public sealed class AssetImportTemplate(AppDbContext db, AssetService assets, IImportKeyMap keys) : IImportTemplate, IImportParentLink
{
    public const string Kind = "assets";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 3;

    public string ParentKeyColumn => "parent_external_key";

    public (string Area, string Action) Permission => ("assets", "create");

    public IReadOnlyList<ImportColumn> Columns => TemplateColumns;

    /// <summary>
    /// The template columns; the Run 7 R3 export (ONB-R7-6) writes them minus the cost columns. Run 9 R4 (D40, K528, PEN-39, AST-08/AST-11):
    /// safety_critical is a protected attribute a person sets on the asset screen, so the template no longer offers it; a file that still
    /// carries the column (or a pack flag column such as life_safety) gets the header warning naming it and the column is ignored: an import
    /// never sets or clears safety_critical or a pack flag.
    /// </summary>
    public static readonly IReadOnlyList<ImportColumn> TemplateColumns =
    [
        new("external_key", true, "Your identifier for the asset. Importing the same key again never creates a second asset.", "PUMP-0001"),
        new("name", true, "Asset name (up to 200 characters).", "Feed pump 1"),
        new("class", true, "Asset class: its name, or its external key from a class import.", "Pumps"),
        new("location", true, "Location: its external key, or its path of short codes from the site, separated by /.", "NG1/PR"),
        new("tag", true, "Asset tag, unique among assets that are not retired.", "P-101"),
        new("serial_number", false, "Serial number.", "SN-48213"),
        new("manufacturer", false, "Manufacturer.", "Northfield Pumps"),
        new("model", false, "Model.", "NF-200"),
        new("description", false, "Description.", "Boiler feed pump"),
        new("criticality", false, "Criticality level label; blank uses the class default.", "High"),
        new("install_date", false, "Install date as YYYY-MM-DD.", "2024-05-01"),
        new("purchase_date", false, "Purchase date as YYYY-MM-DD.", "2024-04-15"),
        new("purchase_cost", false, "Purchase cost in USD: digits with a dot, no currency sign.", "12500.00"),
        new("replacement_value", false, "Replacement asset value in USD.", "15000.00"),
        new("supplier_name", false, "Supplier.", "Valley Supply"),
        new("parent_external_key", false, "External key of the parent asset (in this file or imported before); blank for none on a new asset and keeps the stored parent on an update.", ""),
        new("catch_all", false, "yes only for a generic catch-all asset (administrators only); blank is no.", "no"),
    ];

    private readonly Dictionary<string, Guid?> _classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid?> _locations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid?> _levels = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> FieldColumns = new(StringComparer.Ordinal)
    {
        ["name"] = "name", ["classId"] = "class", ["locationId"] = "location", ["tag"] = "tag", ["serialNumber"] = "serial_number", ["manufacturer"] = "manufacturer",
        ["model"] = "model", ["description"] = "description", ["criticalityLevelId"] = "criticality", ["installDate"] = "install_date", ["purchaseDate"] = "purchase_date",
        ["purchaseCost"] = "purchase_cost", ["replacementValue"] = "replacement_value", ["supplierName"] = "supplier_name", ["parentAssetId"] = "parent_external_key",
    };

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var key = Text(values, "external_key");
        var errors = new List<ImportMessage>();
        if (key is null) errors.Add(new("external_key", "The external key is required."));
        else if (key.Length > 100) errors.Add(new("external_key", "Keep the external key to 100 characters."));
        const bool safety = false; // Run 9 R4 (D40): a new asset from an import is never safety-critical; a person sets it
        if (!TryBool(values.GetValueOrDefault("catch_all"), false, out var catchAll)) errors.Add(new("catch_all", "Use yes or no."));
        if (!TryDate(values.GetValueOrDefault("install_date"), out var install)) errors.Add(new("install_date", "Use a date as YYYY-MM-DD."));
        if (!TryDate(values.GetValueOrDefault("purchase_date"), out var purchase)) errors.Add(new("purchase_date", "Use a date as YYYY-MM-DD."));
        if (!TryDecimal(values.GetValueOrDefault("purchase_cost"), out var cost)) errors.Add(new("purchase_cost", "Use an amount with digits and a dot, for example 1250.00."));
        if (!TryDecimal(values.GetValueOrDefault("replacement_value"), out var replacement)) errors.Add(new("replacement_value", "Use an amount with digits and a dot, for example 1250.00."));

        Guid? classId = null;
        if (Text(values, "class") is { } cls)
        {
            classId = await ClassAsync(cls, ct);
            if (classId is null) errors.Add(new("class", $"No asset class is named or keyed \"{cls}\"."));
        }
        else errors.Add(new("class", "The class is required."));

        Guid? locationId = null;
        if (Text(values, "location") is { } location)
        {
            locationId = await LocationAsync(location, ct);
            if (locationId is null) errors.Add(new("location", $"No location has the external key or short-code path \"{location}\"."));
        }
        else errors.Add(new("location", "The location is required."));

        Guid? levelId = null;
        if (Text(values, "criticality") is { } level)
        {
            levelId = await LevelAsync(level, ct);
            if (levelId is null) errors.Add(new("criticality", $"No active criticality level is labelled \"{level}\"."));
        }

        Guid? parentId = null;
        if (Text(values, ParentKeyColumn) is { } parentKey)
        {
            parentId = await db.Set<Asset>().Where(a => a.ExternalKey == parentKey).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (parentId is null) errors.Add(new(ParentKeyColumn, $"No asset has the external key \"{parentKey}\" (in this file or imported before)."));
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var existing = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.ExternalKey == key, ct);
        var name = Text(values, "name");
        var tag = Text(values, "tag");
        try
        {
            if (existing is null)
            {
                var req = new CreateAsset(null, name, classId, locationId, parentId, tag, Text(values, "description"), Text(values, "manufacturer"), Text(values, "model"),
                    Text(values, "serial_number"), levelId, safety, install, purchase, cost, replacement, Text(values, "supplier_name"), catchAll, false,
                    AssetService.AllWarningCodes, null, null);
                var (created, warnings) = await assets.CreateForImportAsync(req, new ImportStamp(context.BatchId, context.BatchNumber, key), ct);
                return new ImportRowOutcome(ImportOutcomes.Created, AssetService.RecordType, created.Id, key,
                    warnings.Select(w => new ImportMessage(Column(w.Field), w.Message, true)).ToList());
            }

            return await UpdateAsync(context, existing, key!, name, classId!.Value, locationId!.Value, parentId, tag, levelId, catchAll, install, purchase, cost, replacement, values, ct);
        }
        catch (ValidationException ex)
        {
            return ImportRowOutcome.Fail(key, [.. ex.Errors.Where(e => e.Key != "acknowledgedWarnings").SelectMany(e => e.Value.Select(t => new ImportMessage(Column(e.Key), t)))]);
        }
        catch (ForbiddenException ex)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(catchAll ? "catch_all" : "location", ex.Message));
        }
        catch (ConflictException ex)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(null, ex.Message));
        }
    }

    private async Task<ImportRowOutcome> UpdateAsync(ImportRowContext context, Asset a, string key, string? name, Guid classId, Guid locationId, Guid? parentId, string? tag,
        Guid? levelId, bool catchAll, DateOnly? install, DateOnly? purchase, decimal? cost, decimal? replacement, IReadOnlyDictionary<string, string?> values,
        CancellationToken ct)
    {
        if (!AssetStatuses.IsLive(a.Status)) return ImportRowOutcome.Fail(key, new ImportMessage("external_key", $"The asset with this key ({a.ShortCode}) is {a.Status}; reactivate it on the asset screen or use a new key."));
        if (a.LocationId != locationId) return ImportRowOutcome.Fail(key, new ImportMessage("location", $"{a.ShortCode} is in another location. Moving an asset is a transfer: request one on the Transfers screen."));
        if (catchAll != a.IsCatchAll) return ImportRowOutcome.Fail(key, new ImportMessage("catch_all", "The catch-all marking of an existing asset is not changed by import."));

        var changes = new List<ImportMessage>();
        void Diff(string column, object? before, object? after)
        {
            if (!Equals(before, after)) changes.Add(new ImportMessage(column, $"{Show(before)} to {Show(after)}", true));
        }

        Diff("name", a.Name, name);
        Diff("class", a.AssetClassId, classId);
        Diff("serial_number", a.SerialNumber, Text(values, "serial_number"));
        Diff("manufacturer", a.Manufacturer, Text(values, "manufacturer"));
        Diff("model", a.Model, Text(values, "model"));
        Diff("description", a.Description, Text(values, "description"));
        if (levelId is not null) Diff("criticality", a.CriticalityLevelId, levelId);
        Diff("install_date", a.InstallDate, install);
        Diff("purchase_date", a.PurchaseDate, purchase);
        // Run 7 R3 ONB-R7-6 (RB-12): the asset export carries no cost columns, so a blank or absent cost cell keeps the stored value (as a
        // blank criticality does) and an exported file re-imports unchanged; a cost is changed by giving the new amount
        if (cost is not null) Diff("purchase_cost", a.PurchaseCost, cost);
        if (replacement is not null) Diff("replacement_value", a.ReplacementValue, replacement);
        Diff("supplier_name", a.SupplierName, Text(values, "supplier_name"));
        // Review fix round 2 (30): a blank parent cell keeps the stored parent (like the other blank cells), so an exported file whose parent
        // has no external key re-imports unchanged; a parent is changed by giving its key (or cleared on the asset screen)
        parentId ??= a.ParentAssetId;
        Diff(ParentKeyColumn, a.ParentAssetId, parentId);
        var tagChanged = tag is not null && AssetService.NormalizeTag(tag) != a.TagNormalized;
        if (tagChanged) changes.Add(new ImportMessage("tag", $"{a.Tag} to {tag}", true));
        if (changes.Count == 0) return new ImportRowOutcome(ImportOutcomes.Unchanged, AssetService.RecordType, a.Id, key, []);
        if (context.Mode != ImportModes.Update)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage("external_key",
                $"An asset with this key already exists ({a.ShortCode}) with different values ({string.Join(", ", changes.Select(c => c.Column))}). Choose update existing to change it."));
        }

        if (changes.Any(c => c.Column != "tag"))
        {
            await assets.UpdateAsync(a.Id, new UpdateAsset(name, classId, parentId, Text(values, "description"), Text(values, "manufacturer"), Text(values, "model"),
                Text(values, "serial_number"), levelId ?? a.CriticalityLevelId, a.SafetyCritical, install, purchase, cost ?? a.PurchaseCost, replacement ?? a.ReplacementValue,
                Text(values, "supplier_name"), false,
                AssetService.AllWarningCodes, a.RowVersion), ct);
        }

        if (tagChanged)
        {
            var version = await db.Set<Asset>().Where(x => x.Id == a.Id).Select(x => x.RowVersion).SingleAsync(ct);
            await assets.ChangeTagAsync(a.Id, new ChangeTag(tag, $"Changed by import batch {context.BatchNumber}", version), ct);
        }

        return new ImportRowOutcome(ImportOutcomes.Updated, AssetService.RecordType, a.Id, key, changes);
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        targetRecordType == AssetService.RecordType ? assets.ImportUndoBlockerAsync(targetRecordId, ct) : Task.FromResult<string?>("unknown record type.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        targetRecordType == AssetService.RecordType ? assets.UndoImportAsync(targetRecordId, reason, ct) : Task.CompletedTask;

    private static string? Column(string field) => FieldColumns.GetValueOrDefault(field, field);

    private static string Show(object? v) => v switch
    {
        null => "(blank)",
        DateOnly d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
        bool b => b ? "yes" : "no",
        _ => v.ToString() ?? string.Empty,
    };

    private async Task<Guid?> ClassAsync(string value, CancellationToken ct)
    {
        if (_classes.TryGetValue(value, out var cached)) return cached;
        var id = await keys.FindAsync("asset_classes", value, ct);
        if (id is null)
        {
            var lower = value.Trim().ToLowerInvariant();
            id = await db.Set<AssetClass>().Where(c => c.NameNormalized == lower).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        }

        // a class created by an earlier row of the same run is not cached (it may roll back with a dry run)
        _classes[value] = id;
        return id;
    }

    private async Task<Guid?> LocationAsync(string value, CancellationToken ct)
    {
        if (_locations.TryGetValue(value, out var cached)) return cached;
        var id = await ImportLocationPath.ResolveAsync(db, value, ct);
        _locations[value] = id;
        return id;
    }

    private async Task<Guid?> LevelAsync(string label, CancellationToken ct)
    {
        if (_levels.TryGetValue(label, out var cached)) return cached;
        var lower = label.Trim().ToLowerInvariant();
        var id = await db.Set<CriticalityLevel>().Where(l => l.Active && l.Label.ToLower() == lower).OrderBy(l => l.Rank).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        _levels[label] = id;
        return id;
    }
}

/// <summary>
/// AST-08 template "asset_hierarchy" (R5a, decision D57): parent links for assets already imported. One row per asset:
/// its external key and the external key of its parent (blank makes it top level). Setting a parent where none is set
/// is allowed in create-only mode; changing or removing an existing parent needs update mode. Cycles are refused
/// (inside the file by the framework, against the tree by the asset service).
/// </summary>
public sealed class AssetHierarchyImportTemplate(AppDbContext db, AssetService assets) : IImportTemplate, IImportParentLink
{
    public const string Kind = "asset_hierarchy";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 4;

    public string ParentKeyColumn => "parent_external_key";

    public (string Area, string Action) Permission => ("assets", "edit");

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("external_key", true, "External key of the asset (from an asset import).", "PUMP-0001-M"),
        new("parent_external_key", false, "External key of its parent asset; blank makes the asset top level.", "PUMP-0001"),
    ];

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var key = ImportCells.Text(values, "external_key");
        if (key is null) return ImportRowOutcome.Fail(null, new ImportMessage("external_key", "The external key is required."));
        var a = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(x => x.ExternalKey == key, ct);
        if (a is null) return ImportRowOutcome.Fail(key, new ImportMessage("external_key", $"No asset has the external key \"{key}\". Import the assets first."));
        Guid? parentId = null;
        string? parentLabel = null;
        if (ImportCells.Text(values, ParentKeyColumn) is { } parentKey)
        {
            var p = await db.Set<Asset>().Where(x => x.ExternalKey == parentKey).Select(x => new { x.Id, x.ShortCode }).SingleOrDefaultAsync(ct);
            if (p is null) return ImportRowOutcome.Fail(key, new ImportMessage(ParentKeyColumn, $"No asset has the external key \"{parentKey}\"."));
            parentId = p.Id;
            parentLabel = p.ShortCode;
        }

        if (a.ParentAssetId == parentId) return new ImportRowOutcome(ImportOutcomes.Unchanged, AssetService.RecordType, a.Id, key, []);
        if (a.ParentAssetId is not null && context.Mode != ImportModes.Update)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(ParentKeyColumn, $"{a.ShortCode} already has a parent. Choose update existing to change it."));
        }

        try
        {
            await assets.UpdateAsync(a.Id, new UpdateAsset(a.Name, a.AssetClassId, parentId, a.Description, a.Manufacturer, a.Model, a.SerialNumber, a.CriticalityLevelId,
                a.SafetyCritical, a.InstallDate, a.PurchaseDate, a.PurchaseCost, a.ReplacementValue, a.SupplierName, false, AssetService.AllWarningCodes, a.RowVersion), ct);
        }
        catch (ValidationException ex)
        {
            return ImportRowOutcome.Fail(key, [.. ex.Errors.Where(e => e.Key != "acknowledgedWarnings").SelectMany(e => e.Value.Select(t => new ImportMessage(e.Key == "parentAssetId" ? ParentKeyColumn : e.Key, t)))]);
        }
        catch (DomainException ex) when (ex is ForbiddenException or ConflictException)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(null, ex.Message));
        }

        return new ImportRowOutcome(ImportOutcomes.Updated, AssetService.RecordType, a.Id, key,
            [new ImportMessage(ParentKeyColumn, parentLabel is null ? "Made top level." : $"Parent set to {parentLabel}.", true)]);
    }

    // a hierarchy row never creates a record, so undo has nothing to do for it
    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) => Task.FromResult<string?>(null);

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Resolves a location for an import cell: its external key first, otherwise its path of short codes from the site ("NG1/BLD-A/PR").</summary>
public static class ImportLocationPath
{
    public static async Task<Guid?> ResolveAsync(AppDbContext db, string value, CancellationToken ct)
    {
        var byKey = await db.Set<LocationNode>().Where(n => n.ExternalKey == value).Select(n => (Guid?)n.Id).SingleOrDefaultAsync(ct);
        if (byKey is not null) return byKey;
        var parts = value.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var first = parts[0].ToLowerInvariant();
        var current = await db.Set<LocationNode>().Where(n => n.IsRoot && n.ShortCode != null && n.ShortCode.ToLower() == first).Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
        foreach (var part in parts.Skip(1))
        {
            if (current is null) return null;
            var p = part.ToLowerInvariant();
            var parent = current;
            current = await db.Set<LocationNode>().Where(n => n.ParentId == parent && n.ShortCode != null && n.ShortCode.ToLower() == p).Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
        }

        return current;
    }
}
