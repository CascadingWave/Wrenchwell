using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Imports.Contracts.ImportCells;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// AST-08 template "asset_classes" (R5a): one class per row through AssetClassService (same validation as the class
/// form: unique name, naming convention syntax, parent not itself or below itself, active criticality level). A class
/// has no external_key column in the PDM, so its key maps through the committed import row results (IImportKeyMap,
/// decision D58); a row whose key is unknown but whose name matches an existing class is matched to that class (class
/// names are unique). Undo retires a created class (AST-09: never a delete).
/// </summary>
public sealed class AssetClassImportTemplate(AppDbContext db, AssetClassService classes, IImportKeyMap keys) : IImportTemplate, IImportParentLink
{
    public const string Kind = "asset_classes";
    private const string RecordType = "asset_class";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 1;

    public string ParentKeyColumn => "parent_class";

    public (string Area, string Action) Permission => ("asset_classes", "create");

    public IReadOnlyList<ImportColumn> Columns => TemplateColumns;

    /// <summary>The template columns, also the header of the Run 7 R3 export (ONB-R7-6: the export re-imports).</summary>
    public static readonly IReadOnlyList<ImportColumn> TemplateColumns =
    [
        new("external_key", true, "Your identifier for the class. Importing the same key again never creates a second class.", "CLS-PUMP"),
        new("name", true, "Class name, unique in the organization.", "Pumps"),
        new("description", false, "Description.", "Centrifugal and positive displacement pumps"),
        new("parent_class", false, "Parent class: its name or its external key (in this file or imported before).", ""),
        new("naming_convention", false, "Naming convention with placeholders, as on the class form.", ""),
        new("default_criticality", false, "Default criticality level label.", ""),
    ];

    private static readonly Dictionary<string, string> FieldColumns = new(StringComparer.Ordinal)
    {
        ["name"] = "name", ["description"] = "description", ["parentClassId"] = "parent_class", ["namingConvention"] = "naming_convention",
        ["defaultCriticalityLevelId"] = "default_criticality",
    };

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var key = Text(values, "external_key");
        var name = Text(values, "name");
        var errors = new List<ImportMessage>();
        if (key is null) errors.Add(new("external_key", "The external key is required."));
        else if (key.Length > 100) errors.Add(new("external_key", "Keep the external key to 100 characters."));
        if (name is null) errors.Add(new("name", "The name is required."));

        Guid? parentId = null;
        if (Text(values, ParentKeyColumn) is { } parent)
        {
            parentId = await ClassIdAsync(parent, ct);
            if (parentId is null) errors.Add(new(ParentKeyColumn, $"No class is named or keyed \"{parent}\"."));
        }

        Guid? levelId = null;
        if (Text(values, "default_criticality") is { } label)
        {
            var lower = label.ToLowerInvariant();
            levelId = await db.Set<CriticalityLevel>().Where(l => l.Active && l.Label.ToLower() == lower).OrderBy(l => l.Rank).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
            if (levelId is null) errors.Add(new("default_criticality", $"No active criticality level is labelled \"{label}\"."));
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);
        var description = Text(values, "description");
        var naming = Text(values, "naming_convention");
        try
        {
            var existingId = await keys.FindAsync(Kind, key!, ct) ?? await ClassByNameAsync(name!, ct);
            var existing = existingId is { } id ? await db.Set<AssetClass>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) : null;
            if (existing is null)
            {
                var created = await classes.CreateAsync(new SaveAssetClass(name, description, parentId, naming, levelId, null, [], null, $"Import {context.BatchNumber}"), ct);
                var cls = await db.Set<AssetClass>().SingleAsync(c => c.Id == created.Id, ct);
                cls.ImportBatchId = context.BatchId;
                await db.SaveChangesAsync(ct);
                return new ImportRowOutcome(ImportOutcomes.Created, RecordType, created.Id, key, []);
            }

            if (existing.Status != "active") return ImportRowOutcome.Fail(key, new ImportMessage("name", $"Class {existing.Name} is retired; it cannot be changed by import."));
            var changes = new List<ImportMessage>();
            if (!string.Equals(existing.Name, name, StringComparison.Ordinal)) changes.Add(new("name", $"{existing.Name} to {name}", true));
            if (!string.Equals(existing.Description, description, StringComparison.Ordinal)) changes.Add(new("description", "description changed", true));
            if (existing.ParentClassId != parentId) changes.Add(new(ParentKeyColumn, "parent class changed", true));
            if (!string.Equals(existing.NamingConvention, naming, StringComparison.Ordinal)) changes.Add(new("naming_convention", $"{existing.NamingConvention ?? "(blank)"} to {naming ?? "(blank)"}", true));
            if (levelId is not null && existing.DefaultCriticalityLevelId != levelId) changes.Add(new("default_criticality", "default criticality changed", true));
            if (changes.Count == 0) return new ImportRowOutcome(ImportOutcomes.Unchanged, RecordType, existing.Id, key, []);
            if (context.Mode != ImportModes.Update)
            {
                return ImportRowOutcome.Fail(key, new ImportMessage("external_key",
                    $"Class {existing.Name} already exists with different values ({string.Join(", ", changes.Select(c => c.Column))}). Choose update existing to change it."));
            }

            // the class form round trip: default fields and the downtime rate stay as they are
            var detail = await classes.GetAsync(existing.Id, ct);
            await classes.UpdateAsync(existing.Id, new SaveAssetClass(name, description, parentId, naming, levelId ?? existing.DefaultCriticalityLevelId, detail.CurrentRate?.RatePerHour,
                detail.DefaultFields.Select(f => new SaveClassDefaultField(f.CustomFieldDefinitionId, f.DefaultValue, f.Required)).ToList(), existing.RowVersion,
                $"Import {context.BatchNumber}"), ct);
            return new ImportRowOutcome(ImportOutcomes.Updated, RecordType, existing.Id, key, changes);
        }
        catch (ValidationException ex)
        {
            return ImportRowOutcome.Fail(key, [.. ex.Errors.SelectMany(e => e.Value.Select(t => new ImportMessage(FieldColumns.GetValueOrDefault(e.Key, e.Key), t)))]);
        }
        catch (ConflictException ex)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(null, ex.Message));
        }
    }

    public async Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default)
    {
        var c = await db.Set<AssetClass>().Where(x => x.Id == targetRecordId).Select(x => new { x.Name, x.Status, x.ImportBatchId }).SingleOrDefaultAsync(ct);
        if (c is null) return "the class no longer exists.";
        if (c.Status != "active") return $"class {c.Name} is already retired.";
        var committedAt = await db.Set<ImportBatch>().Where(b => b.Id == c.ImportBatchId).Select(b => b.CommittedAt).SingleOrDefaultAsync(ct);
        if (committedAt is { } at && await db.Set<AuditEvent>().AnyAsync(e => e.EntityType == RecordType && e.EntityId == targetRecordId && e.OccurredAt > at, ct))
        {
            return $"class {c.Name} was changed after the import.";
        }

        if (await db.Set<Asset>().AnyAsync(a => a.AssetClassId == targetRecordId, ct)) return $"class {c.Name} is used by assets.";
        if (await db.Set<AssetClass>().AnyAsync(s => s.ParentClassId == targetRecordId && s.ImportBatchId != c.ImportBatchId, ct)) return $"class {c.Name} has subclasses added after the import.";
        return null;
    }

    public async Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default)
    {
        var c = await db.Set<AssetClass>().AsNoTracking().SingleAsync(x => x.Id == targetRecordId, ct);
        if (c.Status != "active") return;
        await classes.RetireAsync(targetRecordId, new RetireAssetClass(reason.Length > 500 ? reason[..500] : reason, c.RowVersion), ct);
    }

    private async Task<Guid?> ClassIdAsync(string value, CancellationToken ct) => await keys.FindAsync(Kind, value, ct) ?? await ClassByNameAsync(value, ct);

    private async Task<Guid?> ClassByNameAsync(string name, CancellationToken ct)
    {
        var lower = name.Trim().ToLowerInvariant();
        return await db.Set<AssetClass>().Where(c => c.NameNormalized == lower).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
    }
}
