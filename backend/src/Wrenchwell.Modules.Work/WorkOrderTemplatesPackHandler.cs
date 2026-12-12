using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (REF-41; spec 2.1, 4.9; RR15): the work_order_templates handler. Items {code, name, title, description?, type_code (a
/// work_order_types code of the same file), checklist_template_code?, planned_work?, estimated_hours?, custom_field_codes?, citation} are content
/// data; it applies before qualification_requirements (R6 references the template codes). Provisioned by <see cref="PackWorkOrderTemplateProvisioner"/>.
/// </summary>
public sealed class WorkOrderTemplatesPackHandler : IPackContentHandler
{
    public const string ManifestKey = "work_order_templates";
    private const int CodeMax = PackItemBounds.CodeMax; // the M127 item code bound (shared)
    private const int NameMin = 3;
    private const int NameMax = PackItemBounds.CodeMax;
    private const int TitleMax = 200;
    private const int DescriptionMax = 4000;

    public string Key => ManifestKey;

    private const int HandlerOrder = 56; // after work_order_types (55): the templates name a type

    public int Order => HandlerOrder;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of work order templates");
            yield break;
        }

        var i = 0;
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                yield return new PackProblem(fileName, at, "must be an object");
                continue;
            }

            var code = ChecklistTemplatesPackHandler.Str(item, "code");
            if (code is not { Length: >= 1 and <= CodeMax }) yield return new PackProblem(fileName, at + ".code", $"is required (1 to {CodeMax} characters)");
            else if (!codes.Add(code)) yield return new PackProblem(fileName, at + ".code", "is used by another work order template of this file");
            if (ChecklistTemplatesPackHandler.Str(item, "name") is not { Length: >= NameMin and <= NameMax })
                yield return new PackProblem(fileName, at + ".name", $"is required ({NameMin} to {NameMax} characters)");
            if (ChecklistTemplatesPackHandler.Str(item, "title") is not { Length: >= NameMin and <= TitleMax })
                yield return new PackProblem(fileName, at + ".title", $"is required ({NameMin} to {TitleMax} characters)");
            if (ChecklistTemplatesPackHandler.Str(item, "description") is { Length: > DescriptionMax }) yield return new PackProblem(fileName, at + ".description", $"is at most {DescriptionMax} characters");
            if (ChecklistTemplatesPackHandler.Str(item, "type_code") is not { Length: > 0 }) yield return new PackProblem(fileName, at + ".type_code", "names a work order type of the pack");
            if (item.TryGetProperty("estimated_hours", out var h) && h.ValueKind is not (JsonValueKind.Null or JsonValueKind.Number))
                yield return new PackProblem(fileName, at + ".estimated_hours", "is a number or null");
            if (item.TryGetProperty("custom_field_codes", out var cf) && cf.ValueKind != JsonValueKind.Array)
                yield return new PackProblem(fileName, at + ".custom_field_codes", "is a list of custom field codes");
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 14 R4 (REF-41-AC4; spec 4.9; RR15): at switch-on and on content adopt, the pack's work order types and templates of the version pinned
/// at the site become organization rows stamped with the pack code and item code (M241). Idempotent by the stamp: an existing code is never
/// overwritten or adopted from a licensee row (a licensee value with the same code is left alone and the item is skipped); a template whose
/// definition changed in the newer content is updated in place and audited workorders.template.versioned (orders keep their own copy of the
/// title and description). Each step is audited. Runs before the custom field provisioner (the type requirements name the type codes).
/// </summary>
public sealed class PackWorkOrderTemplateProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    private static readonly string TypeList = WorkOrderLists.Type.ToLowerInvariant();

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        await ApplyAsync(packCode, content, siteId, ct);
    }

    /// <summary>REF-41-AC4: an adopt of newer content applies its work order types and templates (new codes added, changed templates updated, audited).</summary>
    public async Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == toVersionId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        await ApplyAsync(packCode, content, siteId, ct);
    }

    private async Task ApplyAsync(string packCode, string? content, Guid? siteId, CancellationToken ct)
    {
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest) return;
        if (manifest[WorkOrderTypesPackHandler.ManifestKey] is JsonArray types)
            foreach (var item in types.OfType<JsonObject>()) await TypeAsync(packCode, item, siteId, ct);
        if (manifest[WorkOrderTemplatesPackHandler.ManifestKey] is JsonArray templates)
            foreach (var item in templates.OfType<JsonObject>()) await TemplateAsync(packCode, item, siteId, ct);
    }

    private async Task TypeAsync(string packCode, JsonObject item, Guid? siteId, CancellationToken ct)
    {
        var code = (string?)item["code"];
        var name = ((string?)item["name"])?.Trim();
        var level = (string?)item["closeout_level"];
        if (code is null || string.IsNullOrEmpty(name) || level is null) return;
        if (await db.Set<WorkOrderTypeSetting>().AsNoTracking().AnyAsync(s => s.PackCode == packCode && s.PackItemCode == code, ct)) return;
        var list = await db.Set<ConfigList>().AsNoTracking().Where(l => l.OwningArea == WorkOrderLists.Area && l.NameNormalized == TypeList).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        if (list is not { } listId) return;
        // never adopt a licensee value with the same code (spec 4.9: never overwrite an existing code)
        if (await db.Set<ConfigListValue>().AsNoTracking().AnyAsync(v => v.ListId == listId && v.Code == code, ct)) return;
        var sort = await db.Set<ConfigListValue>().Where(v => v.ListId == listId).MaxAsync(v => (int?)v.SortOrder, ct) ?? 0;
        var value = new ConfigListValue { Id = Ids.New(), ListId = listId, Code = code, Label = name, SortOrder = sort + 1, Active = true };
        db.Add(value);
        var setting = new WorkOrderTypeSetting
        {
            Id = Ids.New(), TypeValueId = value.Id, CloseoutLevel = level, Regulated = (bool?)item["regulated"] ?? level == "regulated_inspection",
            PlannedDefault = (bool?)item["planned_default"] ?? false, PackCode = packCode, PackItemCode = code,
        };
        db.Add(setting);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackWorkOrderCodes.TypeProvisioned, WorkEntityTypes.WorkOrder, setting.Id, null,
            new { pack_code = packCode, pack_item_code = code, type_value_id = value.Id, label = name, closeout_level = level, regulated = setting.Regulated }, SiteId: siteId), ct);
    }

    private async Task TemplateAsync(string packCode, JsonObject item, Guid? siteId, CancellationToken ct)
    {
        var code = (string?)item["code"];
        var name = ((string?)item["name"])?.Trim();
        var title = ((string?)item["title"])?.Trim();
        if (code is null || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(title)) return;
        var typeCode = (string?)item["type_code"];
        var typeId = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => s.PackCode == packCode && s.PackItemCode == typeCode).Select(s => (Guid?)s.TypeValueId).FirstOrDefaultAsync(ct);
        if (typeId is null) return; // the type is not provisioned (a licensee code conflict): no template
        var checklistCode = (string?)item["checklist_template_code"];
        var checklist = checklistCode is null ? null
            : await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.PackItemCode == checklistCode && t.CurrentVersionId != null).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var description = ((string?)item["description"])?.Trim();
        var planned = (bool?)item["planned_work"] ?? false;
        decimal? hours = item["estimated_hours"] is JsonValue hv && hv.TryGetValue<decimal>(out var hd) ? hd : null;
        var existing = await db.Set<WorkOrderTemplate>().Where(t => t.PackCode == packCode && t.PackItemCode == code && t.Status == ChecklistValues.Active).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            if (existing.Title == title && existing.Description == description && existing.TypeId == typeId && existing.ChecklistTemplateId == checklist
                && existing.PlannedWork == planned && existing.EstimatedHours == hours) return;
            var old = new { existing.Title, existing.Description, existing.TypeId, existing.ChecklistTemplateId, existing.PlannedWork, existing.EstimatedHours };
            existing.Title = title;
            existing.Description = description;
            existing.TypeId = typeId;
            existing.ChecklistTemplateId = checklist;
            existing.PlannedWork = planned;
            existing.EstimatedHours = hours;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PackWorkOrderCodes.TemplateVersioned, WorkEntityTypes.WorkOrder, existing.Id,
                new { title = old.Title, description = old.Description, type_id = old.TypeId, checklist_template_id = old.ChecklistTemplateId, planned_work = old.PlannedWork },
                new { pack_code = packCode, pack_item_code = code, title, description, type_id = typeId, checklist_template_id = checklist, planned_work = planned }, SiteId: siteId), ct);
            return;
        }

        // the name is unique among active templates: a licensee template of the same name keeps it (the pack template is named with its code)
        var normalized = name.ToLowerInvariant();
        if (await db.Set<WorkOrderTemplate>().AsNoTracking().AnyAsync(t => t.Status == ChecklistValues.Active && t.Name.ToLower() == normalized, ct)) name = $"{name} ({code})";
        var row = new WorkOrderTemplate
        {
            Id = Ids.New(), Name = name, Title = title, Description = description, TypeId = typeId, ChecklistTemplateId = checklist, PlannedWork = planned, EstimatedHours = hours,
            Status = ChecklistValues.Active, PackCode = packCode, PackItemCode = code,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackWorkOrderCodes.TemplateProvisioned, WorkEntityTypes.WorkOrder, row.Id, null,
            new { pack_code = packCode, pack_item_code = code, name, title, description, type_id = typeId, checklist_template_id = checklist, planned_work = planned }, SiteId: siteId), ct);
    }
}
