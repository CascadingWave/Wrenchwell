using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Custom fields on work orders (Run 3 R2b: WOM-40; fork F38; Functional Spec Work Orders v1 section 7.6). The definitions
/// REUSE the configuration custom fields (custom_field_definition with applies_to work_order; their number is limited by
/// rule workorders.custom_fields_max in CustomFieldService); values are custom_field_value rows with record_type work_order.
/// NET-NEW: which type requires which field at create, start or closeout (custom_field_type_requirement; default closeout,
/// so the phone create path is not slowed). A choice removed from a field stays on the orders that hold it and cannot be
/// chosen for new values (pick-list history, AC2). Values are keyed by the definition id: text and choice as strings,
/// number as a JSON number, date "yyyy-MM-dd", boolean true or false.
/// </summary>
public sealed class WorkOrderCustomFields(AppDbContext db, IAuditWriter audit)
{
    public const string RecordType = "work_order";
    private const int TextMax = 1000;

    /// <summary>A parsed value: exactly one column set (ck_custom_field_value_one_value).</summary>
    public sealed record Parsed(Guid DefinitionId, string Label, string? Text, decimal? Number, DateOnly? Date, bool? Bool);

    // ------------------------------------------------------------------------------------------------ values

    /// <summary>
    /// Checks the submitted values (create or PATCH): every key a work order field that is active, every value of its kind
    /// (and, for a choice, one of the current choices). Errors answer 422 custom_field_invalid keyed customValues.{id}. JSON
    /// null (or empty text) means "not given".
    /// </summary>
    public async Task<List<Parsed>> ParseAsync(JsonObject? values, CancellationToken ct)
    {
        var result = new List<Parsed>();
        if (values is null || values.Count == 0) return result;
        var errors = new Dictionary<string, string[]>();
        var ids = new List<Guid>();
        foreach (var (key, _) in values)
        {
            if (Guid.TryParse(key, out var id)) ids.Add(id);
            else errors[$"customValues.{key}"] = ["This is not a work order field."];
        }

        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var (key, node) in values)
        {
            if (!Guid.TryParse(key, out var id)) continue;
            var at = $"customValues.{key}";
            if (!defs.TryGetValue(id, out var d) || d.AppliesTo != RecordType)
            {
                errors[at] = ["This is not a work order field."];
                continue;
            }

            if (!d.Active)
            {
                errors[at] = [$"{d.Label} is no longer in use."];
                continue;
            }

            if (IsMissing(node)) continue;
            var (parsed, error) = Parse(d, node!);
            if (error is not null) errors[at] = [error];
            else result.Add(parsed!);
        }

        if (errors.Count > 0)
        {
            throw new CodedException(422, WorkOrderCodes.CustomFieldInvalid, "Check the custom field values.", new Dictionary<string, object?> { ["errors"] = errors });
        }

        return result;
    }

    private static bool IsMissing(JsonNode? node) =>
        node is null || (node is JsonValue v && v.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetValue<string>()));

    private static (Parsed? Value, string? Error) Parse(CustomFieldDefinition d, JsonNode node)
    {
        var kind = node.GetValueKind();
        switch (d.DataKind)
        {
            case "text":
                if (kind != JsonValueKind.String) return (null, $"{d.Label} takes text.");
                var text = node.GetValue<string>().Trim();
                return text.Length > TextMax ? (null, $"Keep {d.Label} to {TextMax} characters.") : (new Parsed(d.Id, d.Label, text, null, null, null), null);
            case "number":
                return kind == JsonValueKind.Number ? (new Parsed(d.Id, d.Label, null, node.GetValue<decimal>(), null, null), null) : (null, $"{d.Label} takes a number.");
            case "date":
                return kind == JsonValueKind.String && DateOnly.TryParseExact(node.GetValue<string>().Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? (new Parsed(d.Id, d.Label, null, null, date, null), null)
                    : (null, $"{d.Label} takes a date (year-month-day).");
            case "boolean":
                return kind is JsonValueKind.True or JsonValueKind.False ? (new Parsed(d.Id, d.Label, null, null, null, node.GetValue<bool>()), null) : (null, $"{d.Label} takes yes or no.");
            case "choice":
                var choices = Choices(d.Choices);
                return kind == JsonValueKind.String && choices.Contains(node.GetValue<string>().Trim(), StringComparer.Ordinal)
                    ? (new Parsed(d.Id, d.Label, node.GetValue<string>().Trim(), null, null, null), null)
                    : (null, $"Choose one of the values of {d.Label}.");
            default:
                return (null, $"{d.Label} cannot be filled here.");
        }
    }

    private static List<string> Choices(string? json) => string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<string>>(json) ?? [];

    /// <summary>Adds the values of a new order (same SaveChanges as the order).</summary>
    public void AddForNew(Guid workOrderId, IEnumerable<Parsed> values)
    {
        foreach (var v in values)
        {
            db.Add(new CustomFieldValue
            {
                Id = Ids.New(), DefinitionId = v.DefinitionId, RecordType = RecordType, RecordId = workOrderId, ValueText = v.Text, ValueNumber = v.Number, ValueDate = v.Date, ValueBool = v.Bool,
            });
        }
    }

    /// <summary>Sets values of an existing order; returns the changes (label, old, new) for the field_changed audit events. Saving is the caller's.</summary>
    public async Task<List<(Guid DefinitionId, string Label, object? Old, object? New)>> SetAsync(Guid workOrderId, IEnumerable<Parsed> values, CancellationToken ct)
    {
        var list = values.ToList();
        var ids = list.Select(v => v.DefinitionId).ToList();
        var rows = await db.Set<CustomFieldValue>().Where(v => v.RecordType == RecordType && v.RecordId == workOrderId && ids.Contains(v.DefinitionId)).ToDictionaryAsync(v => v.DefinitionId, ct);
        var changes = new List<(Guid, string, object?, object?)>();
        foreach (var v in list)
        {
            var now = ValueOf(v.Text, v.Number, v.Date, v.Bool);
            if (rows.TryGetValue(v.DefinitionId, out var row))
            {
                var old = ValueOf(row.ValueText, row.ValueNumber, row.ValueDate, row.ValueBool);
                if (Equals(old, now)) continue;
                row.ValueText = v.Text;
                row.ValueNumber = v.Number;
                row.ValueDate = v.Date;
                row.ValueBool = v.Bool;
                changes.Add((v.DefinitionId, v.Label, old, now));
            }
            else
            {
                AddForNew(workOrderId, [v]);
                changes.Add((v.DefinitionId, v.Label, null, now));
            }
        }

        return changes;
    }

    private static object? ValueOf(string? text, decimal? number, DateOnly? date, bool? flag) =>
        (object?)text ?? (object?)number ?? (object?)date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? flag;

    /// <summary>
    /// R7a (WOM-40 leftovers, F122/F124): the values of the named custom field columns for a page of orders, per order and definition
    /// (text, number, yyyy-MM-dd or boolean; absent when the order has no value).
    /// </summary>
    public async Task<Dictionary<Guid, Dictionary<Guid, object?>>> ColumnsAsync(IReadOnlyCollection<Guid> workOrderIds, IReadOnlyCollection<Guid> definitionIds, CancellationToken ct)
    {
        var rows = await db.Set<CustomFieldValue>().AsNoTracking()
            .Where(v => v.RecordType == RecordType && workOrderIds.Contains(v.RecordId) && definitionIds.Contains(v.DefinitionId))
            .Select(v => new { v.RecordId, v.DefinitionId, v.ValueText, v.ValueNumber, v.ValueDate, v.ValueBool }).ToListAsync(ct);
        return rows.GroupBy(r => r.RecordId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.DefinitionId, r => ValueOf(r.ValueText, r.ValueNumber, r.ValueDate, r.ValueBool)));
    }

    /// <summary>R7a (F124): the labels of custom field definitions of work orders (CSV column headers).</summary>
    public async Task<Dictionary<Guid, string>> LabelsAsync(IReadOnlyCollection<Guid> definitionIds, CancellationToken ct) =>
        await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => definitionIds.Contains(d.Id) && d.AppliesTo == RecordType).ToDictionaryAsync(d => d.Id, d => d.Label, ct);

    /// <summary>The stored values of an order with their field (inactive fields and retired choices still show).</summary>
    public async Task<IReadOnlyList<WorkOrderCustomValue>> ValuesAsync(Guid workOrderId, CancellationToken ct)
    {
        var rows = await (from v in db.Set<CustomFieldValue>().AsNoTracking()
                          join d in db.Set<CustomFieldDefinition>().AsNoTracking() on v.DefinitionId equals d.Id
                          where v.RecordType == RecordType && v.RecordId == workOrderId
                          orderby d.SortOrder, d.Label
                          select new { d.Id, d.Label, d.DataKind, d.Active, v.ValueText, v.ValueNumber, v.ValueDate, v.ValueBool }).ToListAsync(ct);
        return [.. rows.Select(x => new WorkOrderCustomValue(x.Id, x.Label, x.DataKind, x.Active, ValueOf(x.ValueText, x.ValueNumber, x.ValueDate, x.ValueBool)))];
    }

    /// <summary>
    /// The fields the type requires at <paramref name="points"/> that the order has no value for (inactive fields never block).
    /// <paramref name="given"/> are values about to be stored (create).
    /// </summary>
    public async Task<List<(Guid Id, string Label)>> MissingAsync(Guid typeId, Guid? workOrderId, IReadOnlyCollection<Guid> given, string[] points, CancellationToken ct,
        IReadOnlyCollection<Guid>? assetIds = null)
    {
        var rows = await (from r in db.Set<CustomFieldTypeRequirement>().AsNoTracking()
                          join d in db.Set<CustomFieldDefinition>().AsNoTracking() on r.DefinitionId equals d.Id
                          where r.Active && d.Active && d.AppliesTo == RecordType && r.TypeValueId == typeId && points.Contains(r.RequiredAt)
                          orderby d.SortOrder, d.Label
                          select new { d.Id, d.Label, r.AssetClassCode }).ToListAsync(ct);
        // Run 13 R3 (FL7, FLT-19 AC3): a requirement limited to an asset class code (pack data) applies only to orders on an asset of that class
        if (rows.Any(r => r.AssetClassCode is not null))
        {
            var codes = await ClassCodesAsync(workOrderId, assetIds, ct);
            rows = [.. rows.Where(r => r.AssetClassCode is null || codes.Contains(r.AssetClassCode))];
        }

        var required = rows.Select(r => new { r.Id, r.Label }).Distinct().ToList();
        if (required.Count == 0) return [];
        var stored = workOrderId is { } w
            ? await db.Set<CustomFieldValue>().AsNoTracking().Where(v => v.RecordType == RecordType && v.RecordId == w).Select(v => v.DefinitionId).ToListAsync(ct)
            : [];
        return [.. required.Where(r => !given.Contains(r.Id) && !stored.Contains(r.Id)).Select(r => (r.Id, r.Label))];
    }

    /// <summary>Run 13 R3 (FL7): the pack class codes of the order's assets (its live asset lines, or the assets about to be put on it).</summary>
    public async Task<HashSet<string>> ClassCodesAsync(Guid? workOrderId, IReadOnlyCollection<Guid>? assetIds, CancellationToken ct)
    {
        var assets = assetIds?.ToList()
                     ?? (workOrderId is { } w ? await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w && l.RemovedAt == null).Select(l => l.AssetId).ToListAsync(ct) : []);
        if (assets.Count == 0) return [];
        return (await (from a in db.Set<Asset>().AsNoTracking()
                       join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                       where assets.Contains(a.Id) && c.PackItemCode != null
                       select c.PackItemCode!).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Run 13 R3 (FL7, FLT-19 AC1, AC6): the values a type mapping stamps at create: each active requirement of the type with a default value
    /// whose class code matches an asset of the order (and no value given for the field). Parsed like a submitted value.
    /// </summary>
    public async Task<List<Parsed>> DefaultsAsync(Guid typeId, IReadOnlyCollection<Guid> assetIds, IReadOnlyCollection<Guid> given, CancellationToken ct)
    {
        var rows = await (from r in db.Set<CustomFieldTypeRequirement>().AsNoTracking()
                          join d in db.Set<CustomFieldDefinition>().AsNoTracking() on r.DefinitionId equals d.Id
                          where r.Active && d.Active && d.AppliesTo == RecordType && r.TypeValueId == typeId && r.DefaultValue != null
                          select new { d.Id, d.Label, r.DefaultValue, r.AssetClassCode }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var codes = await ClassCodesAsync(null, assetIds, ct);
        return [.. rows.Where(r => !given.Contains(r.Id) && (r.AssetClassCode is null || codes.Contains(r.AssetClassCode)))
            .GroupBy(r => r.Id).Select(g => g.First()).Select(r => new Parsed(r.Id, r.Label, r.DefaultValue, null, null, null))];
    }

    // ------------------------------------------------------------------------------------------------ add-form lookups

    /// <summary>The active work order fields with the point the type requires each (null: not required, or no type given).</summary>
    public async Task<IReadOnlyList<LookupCustomField>> LookupAsync(Guid? typeId, CancellationToken ct)
    {
        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => d.AppliesTo == RecordType && d.Active).OrderBy(d => d.SortOrder).ThenBy(d => d.Label).ToListAsync(ct);
        var points = typeId is { } t
            ? await db.Set<CustomFieldTypeRequirement>().AsNoTracking().Where(r => r.Active && r.TypeValueId == t).ToDictionaryAsync(r => r.DefinitionId, r => r.RequiredAt, ct)
            : [];
        return [.. defs.Select(d => new LookupCustomField(d.Id, d.Label, d.DataKind, d.DataKind == "choice" ? Choices(d.Choices) : null, d.HelpText, d.SortOrder, points.GetValueOrDefault(d.Id)))];
    }

    // ------------------------------------------------------------------------------------------------ requirements per type (settings)

    public async Task<IReadOnlyList<CustomFieldRequirementView>> RequirementsAsync(CancellationToken ct = default) =>
        await (from r in db.Set<CustomFieldTypeRequirement>().AsNoTracking()
               join d in db.Set<CustomFieldDefinition>().AsNoTracking() on r.DefinitionId equals d.Id
               join v in db.Set<ConfigListValue>().AsNoTracking() on r.TypeValueId equals v.Id
               where r.Active
               orderby v.SortOrder, v.Label, d.SortOrder, d.Label
               select new CustomFieldRequirementView(r.Id, d.Id, d.Label, d.DataKind, v.Id, v.Label, r.RequiredAt, r.RowVersion)).ToListAsync(ct);

    /// <summary>
    /// Replaces the requirement list (spec 7.6): rows not listed are deactivated (never deleted), a changed point updates the
    /// row, new pairs are added. Each field must be an active work order field and each type a value of the list Work order
    /// type; requiredAt create, start or closeout (omitted = closeout). One audit event workorders.customfield.requirement_updated
    /// per changed row with before and after.
    /// </summary>
    public async Task<IReadOnlyList<CustomFieldRequirementView>> SetRequirementsAsync(SaveCustomFieldRequirements req, CancellationToken ct = default)
    {
        var items = req.Requirements ?? [];
        var errors = new Dictionary<string, string[]>();
        var wanted = new Dictionary<(Guid Definition, Guid Type), string>();
        var defIds = items.Where(i => i?.DefinitionId != null).Select(i => i!.DefinitionId!.Value).Distinct().ToList();
        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => defIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var typeIds = items.Where(i => i?.TypeId != null).Select(i => i!.TypeId!.Value).Distinct().ToList();
        var normalized = WorkOrderLists.Type.Trim().ToLowerInvariant();
        var types = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                           join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                           where typeIds.Contains(v.Id) && l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalized
                           select v.Id).ToListAsync(ct);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var at = $"requirements[{i}]";
            if (item?.DefinitionId is not { } def || !defs.TryGetValue(def, out var d) || d.AppliesTo != RecordType || !d.Active)
            {
                errors[$"{at}.definitionId"] = ["Choose an active work order custom field."];
                continue;
            }

            if (item.TypeId is not { } type || !types.Contains(type))
            {
                errors[$"{at}.typeId"] = ["Choose a work order type."];
                continue;
            }

            var point = string.IsNullOrWhiteSpace(item.RequiredAt) ? CustomFieldRequiredAt.Closeout : item.RequiredAt.Trim();
            if (!CustomFieldRequiredAt.All.Contains(point, StringComparer.Ordinal))
            {
                errors[$"{at}.requiredAt"] = ["Choose create, start or closeout."];
                continue;
            }

            if (!wanted.TryAdd((def, type), point)) errors[at] = ["Each field is listed once per type."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        var current = await db.Set<CustomFieldTypeRequirement>().Where(r => r.Active).ToListAsync(ct);
        var changes = new List<(CustomFieldTypeRequirement Row, object? Before)>();
        foreach (var row in current)
        {
            if (wanted.TryGetValue((row.DefinitionId, row.TypeValueId), out var point))
            {
                if (row.RequiredAt == point) continue;
                changes.Add((row, new { definition_id = row.DefinitionId, type_id = row.TypeValueId, required_at = row.RequiredAt, active = true }));
                row.RequiredAt = point;
            }
            else
            {
                changes.Add((row, new { definition_id = row.DefinitionId, type_id = row.TypeValueId, required_at = row.RequiredAt, active = true }));
                row.Active = false;
            }
        }

        foreach (var ((def, type), point) in wanted.Where(w => !current.Any(r => r.DefinitionId == w.Key.Definition && r.TypeValueId == w.Key.Type)))
        {
            var row = new CustomFieldTypeRequirement { Id = Ids.New(), DefinitionId = def, TypeValueId = type, RequiredAt = point, Active = true };
            db.Add(row);
            changes.Add((row, null));
        }

        if (changes.Count == 0) return await RequirementsAsync(ct);

        await db.SaveChangesAsync(ct);
        foreach (var (row, before) in changes)
        {
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.CustomFieldRequirementUpdated, WorkEntityTypes.CustomFieldRequirement, row.Id, before,
                new { definition_id = row.DefinitionId, type_id = row.TypeValueId, required_at = row.RequiredAt, active = row.Active }), ct);
        }

        return await RequirementsAsync(ct);
    }
}
