using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>A class field value parsed by its data kind; exactly one column is set (ck_custom_field_value_one_value).</summary>
public sealed record ParsedFieldValue(string? Text, decimal? Number, DateOnly? Date, bool? Bool)
{
    public string Display => Text ?? Number?.ToString("0.######", CultureInfo.InvariantCulture) ?? Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        ?? (Bool is { } b ? (b ? "true" : "false") : string.Empty);
}

/// <summary>
/// Class default fields on assets (AST-09 S2, fn-ast-class-defaults): the class's default fields (IAssetClassCatalog)
/// are pre-filled on Add asset and editable; on create a field the request does not list gets the class default once,
/// and a listed field keeps what the user entered (never overwritten later). Values are stored in app.custom_field_value
/// (record_type asset). Required class fields are enforced on a full create and on edit; a quick create is flagged
/// "needs completion" instead (AST-07).
/// </summary>
public sealed class ClassFieldValues(AppDbContext db, IAssetClassCatalog classes)
{
    public const string AssetRecord = "asset";

    public static string ErrorKey(Guid definitionId) => $"customFields.{definitionId}";

    public async Task<IReadOnlyList<ClassFieldDefinitionView>> DefinitionsAsync(Guid classId, CancellationToken ct = default)
    {
        var cls = await classes.FindAsync(classId, ct) ?? throw new NotFoundException("Asset class");
        var defs = await DefinitionMapAsync(cls.Fields.Select(f => f.CustomFieldDefinitionId), ct);
        return cls.Fields.Where(f => defs.ContainsKey(f.CustomFieldDefinitionId)).Select(f =>
        {
            var d = defs[f.CustomFieldDefinitionId];
            return new ClassFieldDefinitionView(d.Id, d.Label, d.DataKind, Choices(d.Choices), f.Required, FromJson(f.DefaultValueJson), d.HelpText);
        }).ToList();
    }

    /// <summary>
    /// Validates the create request's class fields into <paramref name="errors"/> and returns what to store: listed
    /// fields as entered, unlisted fields from the class default. Required fields are enforced when asked.
    /// </summary>
    public async Task<List<(Guid DefinitionId, string Label, ParsedFieldValue Value)>> ResolveForCreateAsync(Guid classId, IReadOnlyList<CustomFieldInput>? inputs, bool enforceRequired,
        Dictionary<string, string[]> errors, CancellationToken ct = default)
    {
        var result = new List<(Guid, string, ParsedFieldValue)>();
        var cls = await classes.FindAsync(classId, ct);
        if (cls is null) return result;
        var defs = await DefinitionMapAsync(cls.Fields.Select(f => f.CustomFieldDefinitionId), ct);
        var given = new Dictionary<Guid, string?>();
        foreach (var i in inputs ?? [])
        {
            if (cls.Fields.All(f => f.CustomFieldDefinitionId != i.DefinitionId)) errors[ErrorKey(i.DefinitionId)] = ["This field does not belong to the chosen class."];
            else given[i.DefinitionId] = i.Value;
        }

        foreach (var f in cls.Fields)
        {
            if (!defs.TryGetValue(f.CustomFieldDefinitionId, out var d)) continue;
            var raw = given.TryGetValue(d.Id, out var v) ? v : FromJson(f.DefaultValueJson);
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (enforceRequired && f.Required) errors[ErrorKey(d.Id)] = [$"{d.Label} is required for class {cls.Name}."];
                continue;
            }

            var (parsed, error) = Parse(d.Label, d.DataKind, Choices(d.Choices), raw);
            if (error is not null) errors[ErrorKey(d.Id)] = [error];
            else result.Add((d.Id, d.Label, parsed!));
        }

        return result;
    }

    public void Add(Guid orgId, Guid assetId, Guid definitionId, ParsedFieldValue v) =>
        db.Add(new CustomFieldValue
        {
            OrgId = orgId, Id = Ids.New(), DefinitionId = definitionId, RecordType = AssetRecord, RecordId = assetId, ValueText = v.Text, ValueNumber = v.Number,
            ValueDate = v.Date, ValueBool = v.Bool,
        });

    public async Task<Dictionary<Guid, CustomFieldDefinition>> DefinitionMapAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Set<CustomFieldDefinition>().Where(d => list.Contains(d.Id) && d.AppliesTo == AssetRecord).ToDictionaryAsync(d => d.Id, ct);
    }

    /// <summary>A value by data kind: text (at most 2000), number (dot decimal), date (YYYY-MM-DD), boolean (true/false), choice (one of the list).</summary>
    public static (ParsedFieldValue? Value, string? Error) Parse(string label, string kind, IReadOnlyList<string>? choices, string raw)
    {
        var v = raw.Trim();
        switch (kind)
        {
            case "number":
                return decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && Math.Abs(n) < 1_000_000_000_000_000_000m && decimal.Round(n, 6) == n
                    ? (new ParsedFieldValue(null, n, null, null), null) : (null, $"{label}: enter a number, for example 12.5.");
            case "date":
                return DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? (new ParsedFieldValue(null, null, d, null), null) : (null, $"{label}: enter a date as YYYY-MM-DD.");
            case "boolean":
                return v.ToLowerInvariant() switch
                {
                    "true" or "yes" => (new ParsedFieldValue(null, null, null, true), null),
                    "false" or "no" => (new ParsedFieldValue(null, null, null, false), null),
                    _ => (null, $"{label}: choose yes or no."),
                };
            case "choice":
                return (choices ?? []).Contains(v, StringComparer.Ordinal) ? (new ParsedFieldValue(v, null, null, null), null) : (null, $"{label}: choose one of the listed values.");
            default:
                return v.Length > 2000 ? (null, $"{label}: keep the value to 2000 characters.") : (new ParsedFieldValue(v, null, null, null), null);
        }
    }

    /// <summary>A class default (stored as JSON) as the text the form shows.</summary>
    public static string? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind switch
        {
            JsonValueKind.String => doc.RootElement.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => doc.RootElement.GetRawText(),
        };
    }

    public static IReadOnlyList<string>? Choices(string? json) => json is null ? null : JsonSerializer.Deserialize<List<string>>(json);

    public static ParsedFieldValue Of(CustomFieldValue v) => new(v.ValueText, v.ValueNumber, v.ValueDate, v.ValueBool);
}

/// <summary>Class fields on asset detail (AST-09 S2): shown, and editable with asset edit permission on a live asset.</summary>
public sealed class ClassFieldService(AppDbContext db, IAuditWriter audit, AssetRecordGuard guard, ClassFieldValues values, IAssetClassCatalog classes)
{
    public async Task<IReadOnlyList<ClassFieldDefinitionView>> DefinitionsAsync(Guid classId, CancellationToken ct = default) => await values.DefinitionsAsync(classId, ct);

    public async Task<AssetClassFieldsView> GetAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        var why = await guard.WhyNotAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        return new AssetClassFieldsView(assetId, asset.AssetClassId, await FieldsAsync(asset, ct), why is null, why);
    }

    /// <summary>
    /// Saves changed values (one audit event listing old and new). A stored value can be changed but not cleared (the
    /// value row is retention-governed and has no blank form); a required class field cannot be blank.
    /// </summary>
    public async Task<AssetClassFieldsView> SaveAsync(Guid assetId, SaveClassFields req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        await guard.EnsureChangeAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        var current = await FieldsAsync(asset, ct);
        var stored = await db.Set<CustomFieldValue>().Where(v => v.RecordType == ClassFieldValues.AssetRecord && v.RecordId == assetId).ToListAsync(ct);
        var errors = new Dictionary<string, string[]>();
        var changes = new List<(AssetClassFieldValue Field, string? Old, ParsedFieldValue New)>();
        foreach (var input in req.Fields ?? [])
        {
            var key = ClassFieldValues.ErrorKey(input.DefinitionId);
            var field = current.FirstOrDefault(f => f.DefinitionId == input.DefinitionId);
            if (field is null)
            {
                errors[key] = ["This field does not belong to the asset's class."];
                continue;
            }

            if (string.IsNullOrWhiteSpace(input.Value))
            {
                if (field.Required) errors[key] = [$"{field.Label} is required."];
                else if (field.Value is not null) errors[key] = [$"{field.Label}: a saved value can be changed but not cleared."];
                continue;
            }

            var (parsed, error) = ClassFieldValues.Parse(field.Label, field.DataKind, field.Choices, input.Value);
            if (error is not null) errors[key] = [error];
            else if (parsed!.Display != field.Value) changes.Add((field, field.Value, parsed));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (changes.Count == 0) return await GetAsync(assetId, ct);
        foreach (var (field, _, value) in changes)
        {
            var row = stored.FirstOrDefault(v => v.DefinitionId == field.DefinitionId);
            if (row is null) values.Add(orgId, assetId, field.DefinitionId, value);
            else
            {
                row.ValueText = value.Text;
                row.ValueNumber = value.Number;
                row.ValueDate = value.Date;
                row.ValueBool = value.Bool;
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.class_fields_changed", AssetService.RecordType, assetId,
            changes.ToDictionary(c => c.Field.Label, c => c.Old), changes.ToDictionary(c => c.Field.Label, c => (string?)c.New.Display), SiteId: loc.SiteId, FieldName: "custom_fields"), ct);
        return await GetAsync(assetId, ct);
    }

    /// <summary>The asset class's default fields, plus any other field the asset holds a value for (for example from an earlier class).</summary>
    private async Task<List<AssetClassFieldValue>> FieldsAsync(Asset asset, CancellationToken ct)
    {
        var cls = await classes.FindAsync(asset.AssetClassId, ct);
        var classFields = cls?.Fields ?? [];
        var stored = await db.Set<CustomFieldValue>().Where(v => v.RecordType == ClassFieldValues.AssetRecord && v.RecordId == asset.Id).ToListAsync(ct);
        var defs = await values.DefinitionMapAsync(classFields.Select(f => f.CustomFieldDefinitionId).Concat(stored.Select(s => s.DefinitionId)), ct);
        var result = new List<AssetClassFieldValue>();
        foreach (var f in classFields)
        {
            if (!defs.TryGetValue(f.CustomFieldDefinitionId, out var d)) continue;
            var v = stored.FirstOrDefault(s => s.DefinitionId == d.Id);
            result.Add(new AssetClassFieldValue(d.Id, d.Label, d.DataKind, ClassFieldValues.Choices(d.Choices), f.Required, v is null ? null : ClassFieldValues.Of(v).Display, d.HelpText, true));
        }

        foreach (var v in stored.Where(s => classFields.All(f => f.CustomFieldDefinitionId != s.DefinitionId)))
        {
            if (!defs.TryGetValue(v.DefinitionId, out var d)) continue;
            result.Add(new AssetClassFieldValue(d.Id, d.Label, d.DataKind, ClassFieldValues.Choices(d.Choices), false, ClassFieldValues.Of(v).Display, d.HelpText, false));
        }

        return result;
    }
}
