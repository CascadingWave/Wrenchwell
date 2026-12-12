using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;
using static Wrenchwell.Modules.Imports.Contracts.ImportCells;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// AST-08 template "locations" (R5a): one location node per row through LocationService, so the same rules apply as
/// on Add location (allowed parent types, unique short code under a parent, closed parents refused). The external key
/// lives on the node (app.location_node.external_key). The parent is given by its external key (this file or earlier)
/// or by its path of short codes from the site ("NG1/BLD-A"); parents in the file are applied first and cycles in the
/// file are errors (framework). Moving a location is not done by import: it needs a reason on the location screen.
/// Undo closes a created location (never a delete) and releases its external key.
/// </summary>
public sealed class LocationImportTemplate(AppDbContext db, LocationService locations, IAuditWriter audit, ILocationDirectory directory) : IImportTemplate, IImportParentLink
{
    public const string Kind = "locations";
    private const string RecordType = "location_node";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 2;

    public string ParentKeyColumn => "parent_external_key";

    public (string Area, string Action) Permission => ("locations", "create");

    public IReadOnlyList<ImportColumn> Columns => TemplateColumns;

    /// <summary>The template columns, also the header of the Run 7 R3 export (ONB-R7-6: the export re-imports).</summary>
    public static readonly IReadOnlyList<ImportColumn> TemplateColumns =
    [
        new("external_key", true, "Your identifier for the location. Importing the same key again never creates a second location.", "LOC-PR"),
        new("name", true, "Location name.", "Pump room"),
        new("node_type", true, "Node type name, as on Location types.", "Room"),
        new("short_code", true, "Short code, unique under the same parent.", "PR"),
        new("parent_external_key", false, "External key of the parent location (this file or imported before). Give this or parent_path.", ""),
        new("parent_path", false, "Path of short codes from the site to the parent, separated by /. Give this or parent_external_key.", "NG1"),
        new("description", false, "Description.", "Basement pump room"),
    ];

    private static readonly Dictionary<string, string> FieldColumns = new(StringComparer.Ordinal)
    {
        ["name"] = "name", ["nodeTypeId"] = "node_type", ["parentId"] = "parent_path", ["shortCode"] = "short_code", ["description"] = "description", ["externalKey"] = "external_key",
    };

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var key = Text(values, "external_key");
        var errors = new List<ImportMessage>();
        if (key is null) errors.Add(new("external_key", "The external key is required."));
        Guid? typeId = null;
        if (Text(values, "node_type") is { } typeName)
        {
            var lower = typeName.ToLowerInvariant();
            typeId = await db.Set<LocationNodeType>().Where(t => t.NameNormalized == lower).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
            if (typeId is null) errors.Add(new("node_type", $"No node type is named \"{typeName}\"."));
        }
        else errors.Add(new("node_type", "The node type is required."));

        Guid? parentId = null;
        var parentKey = Text(values, ParentKeyColumn);
        var parentPath = Text(values, "parent_path");
        if (parentKey is not null)
        {
            parentId = await db.Set<LocationNode>().Where(n => n.ExternalKey == parentKey).Select(n => (Guid?)n.Id).SingleOrDefaultAsync(ct);
            if (parentId is null) errors.Add(new(ParentKeyColumn, $"No location has the external key \"{parentKey}\" (in this file or imported before)."));
        }
        else if (parentPath is not null)
        {
            parentId = await PathAsync(parentPath, ct);
            if (parentId is null) errors.Add(new("parent_path", $"No location has the short-code path \"{parentPath}\"."));
        }
        else errors.Add(new("parent_path", "Give the parent: parent_external_key or parent_path."));

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);
        var name = Text(values, "name");
        var code = Text(values, "short_code");
        var description = Text(values, "description");
        try
        {
            var existing = await db.Set<LocationNode>().AsNoTracking().SingleOrDefaultAsync(n => n.ExternalKey == key, ct);
            if (existing is null)
            {
                var created = await locations.CreateAsync(new LocationInput(name, typeId, parentId, code, description, key), ct);
                var node = await db.Set<LocationNode>().SingleAsync(n => n.Id == created.Id, ct);
                node.ImportBatchId = context.BatchId;
                await db.SaveChangesAsync(ct);
                return new ImportRowOutcome(ImportOutcomes.Created, RecordType, created.Id, key, []);
            }

            if (existing.Status == "closed") return ImportRowOutcome.Fail(key, new ImportMessage("external_key", "The location with this key is closed; reopen it on the location screen or use a new key."));
            if (existing.ParentId != parentId) return ImportRowOutcome.Fail(key, new ImportMessage("parent_path", "This location has another parent. Moving a location is done on the location screen with a reason."));
            var changes = new List<ImportMessage>();
            if (!string.Equals(existing.Name, name, StringComparison.Ordinal)) changes.Add(new("name", $"{existing.Name} to {name}", true));
            if (existing.NodeTypeId != typeId) changes.Add(new("node_type", "node type changed", true));
            if (!string.Equals(existing.ShortCode, code, StringComparison.Ordinal)) changes.Add(new("short_code", $"{existing.ShortCode} to {code}", true));
            if (!string.Equals(existing.Description, description, StringComparison.Ordinal)) changes.Add(new("description", "description changed", true));
            if (changes.Count == 0) return new ImportRowOutcome(ImportOutcomes.Unchanged, RecordType, existing.Id, key, []);
            if (context.Mode != ImportModes.Update)
            {
                return ImportRowOutcome.Fail(key, new ImportMessage("external_key",
                    $"A location with this key already exists with different values ({string.Join(", ", changes.Select(c => c.Column))}). Choose update existing to change it."));
            }

            await locations.UpdateAsync(existing.Id, new LocationUpdate(name, typeId, code, description, key, existing.RowVersion), ct);
            return new ImportRowOutcome(ImportOutcomes.Updated, RecordType, existing.Id, key, changes);
        }
        catch (ValidationException ex)
        {
            return ImportRowOutcome.Fail(key, [.. ex.Errors.SelectMany(e => e.Value.Select(t => new ImportMessage(FieldColumns.GetValueOrDefault(e.Key, e.Key), t)))]);
        }
        catch (DomainException ex) when (ex is ConflictException or ForbiddenException or NotFoundException)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(parentKey is null ? "parent_path" : ParentKeyColumn, ex is NotFoundException ? "The parent location is not in your sites." : ex.Message));
        }
    }

    public async Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default)
    {
        var n = await db.Set<LocationNode>().Where(x => x.Id == targetRecordId).Select(x => new { x.Name, x.Status, x.ImportBatchId }).SingleOrDefaultAsync(ct);
        if (n is null) return "the location no longer exists.";
        if (n.Status == "closed") return $"location {n.Name} is already closed.";
        var committedAt = await db.Set<ImportBatch>().Where(b => b.Id == n.ImportBatchId).Select(b => b.CommittedAt).SingleOrDefaultAsync(ct);
        if (committedAt is { } at && await db.Set<AuditEvent>().AnyAsync(e => e.EntityType == RecordType && e.EntityId == targetRecordId && e.OccurredAt > at, ct))
        {
            return $"location {n.Name} was changed after the import.";
        }

        if (await db.Set<LocationNode>().AnyAsync(c => c.ParentId == targetRecordId && c.ImportBatchId != n.ImportBatchId, ct)) return $"location {n.Name} has locations added after the import.";
        if (await db.Set<Asset>().AnyAsync(a => a.LocationId == targetRecordId, ct)) return $"location {n.Name} holds assets.";
        return null;
    }

    public async Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default)
    {
        var node = await db.Set<LocationNode>().AsNoTracking().SingleAsync(n => n.Id == targetRecordId, ct);
        if (node.Status != "closed") await locations.CloseAsync(targetRecordId, new LocationStatusChange(reason.Length > 500 ? reason[..500] : reason, node.RowVersion), ct);
        db.ChangeTracker.Clear();
        var tracked = await db.Set<LocationNode>().SingleAsync(n => n.Id == targetRecordId, ct);
        if (tracked.ExternalKey is not { } key) return;
        tracked.ExternalKey = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("location.import_undone", RecordType, targetRecordId, new { external_key = key, import_batch_id = tracked.ImportBatchId },
            new { external_key = (string?)null }, reason.Length > 500 ? reason[..500] : reason, SiteId: await directory.SiteOfAsync(targetRecordId, ct), FieldName: "external_key"), ct);
    }

    private async Task<Guid?> PathAsync(string path, CancellationToken ct)
    {
        var parts = path.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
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
