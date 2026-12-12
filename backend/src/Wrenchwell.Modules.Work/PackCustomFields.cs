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
/// Run 13 R3 (FL7; FLT-19; contract 7): the custom_fields handler. Items {code, applies_to work_order, label, data_kind text|choice, choices?,
/// required_at create|start|closeout, asset_class?, type_requirements [{type_code, default_value?}], citation} are content data; the organization's
/// fields are written at switch-on (<see cref="PackCustomFieldProvisioner"/>). Structure only: the field, its choices and the per-type mapping.
/// </summary>
public sealed class CustomFieldsPackHandler : IPackContentHandler
{
    public string Key => "custom_fields";

    public int Order => 97;

    private static readonly string[] Kinds = ["text", "choice"];

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of custom fields");
            yield break;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                yield return new PackProblem(fileName, at, "must be an object");
                continue;
            }

            if (Str(item, "code") is not { Length: >= 1 and <= 120 }) yield return new PackProblem(fileName, at + ".code", "is required (1 to 120 characters)");
            if (Str(item, "applies_to") != WorkOrderCustomFields.RecordType) yield return new PackProblem(fileName, at + ".applies_to", "must be work_order");
            if (Str(item, "label") is not { Length: >= 1 and <= 120 }) yield return new PackProblem(fileName, at + ".label", "is required (1 to 120 characters)");
            if (Str(item, "data_kind") is not { } kind || !Kinds.Contains(kind)) yield return new PackProblem(fileName, at + ".data_kind", "must be text or choice");
            if (Str(item, "data_kind") == "choice" && (!item.TryGetProperty("choices", out var ch) || ch.ValueKind != JsonValueKind.Array || ch.GetArrayLength() == 0))
                yield return new PackProblem(fileName, at + ".choices", "a choice field lists its choices");
            if (Str(item, "required_at") is { } point && !CustomFieldRequiredAt.All.Contains(point, StringComparer.Ordinal))
                yield return new PackProblem(fileName, at + ".required_at", "must be create, start or closeout");
            if (item.TryGetProperty("type_requirements", out var tr) && tr.ValueKind == JsonValueKind.Array)
            {
                var k = 0;
                foreach (var r in tr.EnumerateArray())
                {
                    var rp = $"{at}.type_requirements[{k++}]";
                    if (Str(r, "type_code") is not { Length: > 0 }) yield return new PackProblem(fileName, rp + ".type_code", "is required");
                    if (Str(r, "default_value") is { } dv && Str(item, "data_kind") == "choice"
                        && !(item.TryGetProperty("choices", out var cs) && cs.ValueKind == JsonValueKind.Array && cs.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == dv)))
                        yield return new PackProblem(fileName, rp + ".default_value", $"{dv} is not a choice of the field");
                }
            }
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Run 13 R3 (FL7; FLT-19 AC1, AC3, AC6): at a switch-on each custom_fields item of the pinned content becomes the organization's field once
/// (found by its pack item code, M218; a field of the same label that is not the pack's refuses the switch-on, F1210) with its per-type
/// requirement rows (required at the item's point, the type's default value, limited to the item's asset class code). Idempotent: an existing
/// field and an active requirement row of the same type are kept as they are. config.customfield.provisioned once per field, same unit of work.
/// </summary>
public sealed class PackCustomFieldProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public const string LabelTakenCode = "pack_custom_field_label_taken";

    /// <summary>
    /// Run 15 R6 (FDA-21, spec Pack D R6 O1, RC12): an adopted newer content version adds the fields it has, as a switch-on does (additions only: a
    /// field found by its pack item code is kept as it is; an active requirement row is never changed).
    /// </summary>
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["custom_fields"] is not JsonArray items) return;
        var typeList = WorkOrderLists.Type.ToLowerInvariant();
        foreach (var item in items.OfType<JsonObject>())
        {
            var code = ((string?)item["code"])?.Trim();
            var label = ((string?)item["label"])?.Trim();
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(label)) continue;
            var field = await db.Set<CustomFieldDefinition>().SingleOrDefaultAsync(d => d.AppliesTo == WorkOrderCustomFields.RecordType && d.PackItemCode == code, ct);
            var created = false;
            if (field is null)
            {
                var normalized = label.ToLowerInvariant();
                if (await db.Set<CustomFieldDefinition>().AnyAsync(d => d.AppliesTo == WorkOrderCustomFields.RecordType && d.LabelNormalized == normalized, ct))
                    throw new CodedException(409, LabelTakenCode, $"The work order field {label} already exists in this organization; the pack cannot be switched on.");
                var choices = item["choices"] is JsonArray ch ? JsonSerializer.Serialize(ch.Select(c => (string?)c).OfType<string>().ToList()) : null;
                field = new CustomFieldDefinition
                {
                    Id = Ids.New(), AppliesTo = WorkOrderCustomFields.RecordType, Label = label, DataKind = (string?)item["data_kind"] ?? "text", Choices = choices, Required = false,
                    Active = true, SortOrder = 0, PackItemCode = code,
                };
                db.Add(field);
                await db.SaveChangesAsync(ct);
                created = true;
            }

            var point = (string?)item["required_at"] ?? CustomFieldRequiredAt.Closeout;
            var cls = (string?)item["asset_class"];
            var rows = new List<object>();
            foreach (var r in (item["type_requirements"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)r["type_code"] is not { } typeCode) continue;
                var typeId = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                                    join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                                    where l.NameNormalized == typeList && l.OwningArea == WorkOrderLists.Area && v.Code == typeCode
                                    select (Guid?)v.Id).FirstOrDefaultAsync(ct);
                if (typeId is not { } t) continue; // a type the organization does not have is left out (no core value is created)
                // Run 13 fix round 2 (nit, R3 review; known limitation, not changed here): an active row is kept as it is, so a newer content version
                // that changes the item's required_at, default_value or asset_class never updates an existing requirement row (a later round decides
                // whether the provisioner versions or replaces it)
                if (await db.Set<CustomFieldTypeRequirement>().AnyAsync(x => x.DefinitionId == field.Id && x.TypeValueId == t && x.Active, ct)) continue;
                var row = new CustomFieldTypeRequirement
                {
                    Id = Ids.New(), DefinitionId = field.Id, TypeValueId = t, RequiredAt = point, Active = true, DefaultValue = (string?)r["default_value"], AssetClassCode = cls,
                };
                db.Add(row);
                rows.Add(new { requirement_id = row.Id, type_code = typeCode, default_value = row.DefaultValue, asset_class_code = cls, required_at = point });
            }

            await db.SaveChangesAsync(ct);
            if (created || rows.Count > 0)
            {
                await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.FieldProvisioned, WorkEntityTypes.CustomFieldRequirement, field.Id, null,
                    new { definition_id = field.Id, pack_code = packCode, pack_item_code = code, label, created, requirements = rows }, SiteId: siteId), ct);
            }
        }
    }
}
