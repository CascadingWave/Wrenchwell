using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Custom fields (PLT-36 AC4, ref-plt-custom-fields): the data kind is frozen once values exist (checked here for a
/// clear message; tg_custom_field_kind_freeze is the backstop); a field no longer wanted is made inactive and its values
/// stay; a regulatory fact the product itself needs (pack flags, built-in asset fields) is not offered as a custom field.
/// Run 3 R2b (WOM-40, fork F38): fields also apply to work orders; the number of active work order fields is limited by the
/// rule workorders.custom_fields_max (rule set workorders.custom_fields; rule data, never a literal here), and a choice
/// removed from a field stays on the records that hold it (new values must use a current choice).
/// </summary>
public sealed class CustomFieldService(AppDbContext db, IAuditWriter audit, IConfigChangeLog changes, ConfigBaseline baseline, RuleLookup rules)
{
    public static readonly string[] AppliesToValues = ["asset", "location_node", "work_order", "stock_location"]; // Run 9 R4 (K530): storerooms

    /// <summary>Rule set and key of the work order field limit (system-seed.json; organization-overridable).</summary>
    public const string WorkOrderFieldsRuleSet = "workorders.custom_fields";

    public const string WorkOrderFieldsMaxKey = "workorders.custom_fields_max";

    public const string LimitCode = "custom_field_limit";
    public static readonly string[] DataKinds = ["text", "number", "date", "boolean", "choice"];

    public async Task<IReadOnlyList<CustomFieldView>> ListAsync(CancellationToken ct = default)
    {
        var fields = await db.Set<CustomFieldDefinition>().OrderBy(f => f.AppliesTo).ThenBy(f => f.SortOrder).ThenBy(f => f.Label).ToListAsync(ct);
        var withValues = await db.Set<CustomFieldValue>().Select(v => v.DefinitionId).Distinct().ToListAsync(ct);
        return fields.Select(f => View(f, withValues.Contains(f.Id))).ToList();
    }

    public async Task<CustomFieldView> CreateAsync(SaveCustomField req, CancellationToken ct = default)
    {
        var (label, choices) = await ValidateAsync(req, null, ct);
        await EnsureBelowLimitAsync(req.AppliesTo, ct);
        var order = req.SortOrder ?? ((await db.Set<CustomFieldDefinition>().Where(f => f.AppliesTo == req.AppliesTo).MaxAsync(f => (int?)f.SortOrder, ct) ?? 0) + 10);
        var field = new CustomFieldDefinition
        {
            Id = Ids.New(), AppliesTo = req.AppliesTo, AssetClassId = req.AssetClassId, Label = label, DataKind = req.DataKind, Choices = choices,
            Required = req.Required, HelpText = Blank(req.HelpText), SortOrder = order,
        };
        db.Add(field);
        await db.SaveChangesAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("custom_field.created", "custom_field_definition", field.Id, null,
            new { field.AppliesTo, field.Label, field.DataKind, field.Required }, note), ct);
        await changes.RecordAsync(ConfigItemTypes.CustomField, field.Id, $"Custom field '{label}' added ({field.DataKind})", note, a, ct);
        return View(field, false);
    }

    public async Task<CustomFieldView> UpdateAsync(Guid id, SaveCustomField req, CancellationToken ct = default)
    {
        var field = await db.Set<CustomFieldDefinition>().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Custom field");
        if (req.RowVersion != field.RowVersion) throw new ConcurrencyException();
        if (req.AppliesTo != field.AppliesTo) throw new ValidationException("appliesTo", "What a field applies to cannot change; add a new field instead.");
        var hasValues = await db.Set<CustomFieldValue>().AnyAsync(v => v.DefinitionId == id, ct);
        if (req.DataKind != field.DataKind && hasValues)
        {
            throw new ConflictException("This field already has values; its data kind cannot change. Make it inactive and add a new field instead.");
        }

        var (label, choices) = await ValidateAsync(req, id, ct);
        var old = new { field.Label, field.DataKind, field.Choices, field.Required, field.HelpText, field.SortOrder };
        field.Label = label;
        field.DataKind = req.DataKind;
        field.Choices = choices;
        field.Required = req.Required;
        field.HelpText = Blank(req.HelpText);
        field.SortOrder = req.SortOrder ?? field.SortOrder;
        await db.SaveChangesAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("custom_field.updated", "custom_field_definition", field.Id, old,
            new { field.Label, field.DataKind, field.Choices, field.Required, field.HelpText, field.SortOrder }, note), ct);
        await changes.RecordAsync(ConfigItemTypes.CustomField, field.Id, $"Custom field '{label}' changed", note, a, ct);
        return View(field, hasValues);
    }

    /// <summary>Retire makes the field inactive; its values stay (PLT-36 AC4).</summary>
    public async Task<CustomFieldView> SetActiveAsync(Guid id, bool active, string? note, CancellationToken ct = default)
    {
        var field = await db.Set<CustomFieldDefinition>().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Custom field");
        var hasValues = await db.Set<CustomFieldValue>().AnyAsync(v => v.DefinitionId == id, ct);
        if (field.Active == active) return View(field, hasValues);
        if (active) await EnsureBelowLimitAsync(field.AppliesTo, ct);
        field.Active = active;
        await db.SaveChangesAsync(ct);
        var clean = ConfigChangeLog.CleanNote(note);
        var a = await audit.WriteAsync(new AuditEntry(active ? "custom_field.reactivated" : "custom_field.deactivated", "custom_field_definition", field.Id,
            new { active = !active }, new { active }, clean), ct);
        await changes.RecordAsync(ConfigItemTypes.CustomField, field.Id, $"Custom field '{field.Label}' {(active ? "reactivated" : "made inactive")}", clean, a, ct);
        return View(field, hasValues);
    }

    private async Task<(string Label, string? Choices)> ValidateAsync(SaveCustomField req, Guid? id, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var label = (req.Label ?? string.Empty).Trim();
        if (!AppliesToValues.Contains(req.AppliesTo)) errors["appliesTo"] = ["Choose what the field applies to."];
        if (!DataKinds.Contains(req.DataKind)) errors["dataKind"] = ["Choose a data kind."];
        if (label.Length == 0) errors["label"] = ["Enter a label."];
        else if (label.Length > 100) errors["label"] = ["Keep the label to 100 characters."];
        else if (await IsReservedAsync(label, ct)) errors["label"] = ["This is a fact the product records itself (a built-in field or pack flag); it is not offered as a custom field."];
        if (req.HelpText is { Length: > 500 }) errors["helpText"] = ["Keep the help text to 500 characters."];
        if (req.AssetClassId is not null && req.AppliesTo != "asset") errors["assetClassId"] = ["Only asset fields can be limited to an asset class."];
        string? choices = null;
        if (req.DataKind == "choice")
        {
            var list = (req.Choices ?? []).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count < 2) errors["choices"] = ["Give at least two choices."];
            else if (list.Any(c => c.Length > 100)) errors["choices"] = ["Keep each choice to 100 characters."];
            choices = JsonSerializer.Serialize(list);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var normalized = label.ToLowerInvariant();
        if (await db.Set<CustomFieldDefinition>().AnyAsync(f => f.Id != id && f.AppliesTo == req.AppliesTo && f.AssetClassId == req.AssetClassId && f.LabelNormalized == normalized, ct))
        {
            throw new ValidationException("label", "A field with this label already exists.");
        }

        return (label, choices);
    }

    /// <summary>WOM-40-AC3: a work order field beyond the limit of rule workorders.custom_fields_max is refused with the limit stated.</summary>
    [RuleGoverned]
    private async Task EnsureBelowLimitAsync(string appliesTo, CancellationToken ct)
    {
        if (appliesTo != "work_order") return;
        var max = await rules.IntAsync(WorkOrderFieldsRuleSet, WorkOrderFieldsMaxKey, ct);
        var count = await db.Set<CustomFieldDefinition>().CountAsync(f => f.AppliesTo == appliesTo && f.Active, ct);
        if (count >= max) throw LimitReached(count, max);
    }

    private static CodedException LimitReached(int count, int max) =>
        new(StatusCodes409, LimitCode, $"Work orders already have {count} active custom fields, the limit of {max}. Make a field inactive before adding another.",
            new Dictionary<string, object?> { ["limit"] = max });

    private const int StatusCodes409 = 409;

    private async Task<bool> IsReservedAsync(string label, CancellationToken ct)
    {
        var n = label.Trim().ToLowerInvariant();
        if (baseline.ReservedCustomFieldLabels.Contains(n)) return true;
        return await db.Set<PackFlagDefinition>().AnyAsync(f => f.Name.ToLower() == n || f.Code == n.Replace(' ', '_'), ct);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static CustomFieldView View(CustomFieldDefinition f, bool hasValues) =>
        new(f.Id, f.AppliesTo, f.AssetClassId, f.Label, f.DataKind, f.Choices is null ? null : JsonSerializer.Deserialize<List<string>>(f.Choices), f.Required, f.HelpText,
            f.Active, f.SortOrder, hasValues, f.RowVersion);
}
