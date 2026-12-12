using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 13 R4 (FLT-45; Functional Spec Fleet R4 section 4; FL7; F1221): the responsible inspector field of a work order. A pack custom_fields item
/// with value_kind user_ref, a qualification_type (pack type code) and a checklist_template names the field: on a work order with a step from
/// that template the field is defaulted at assignment to the first assignee holding a current qualification of the type; a person naming a
/// user who does not hold it is warned (409 qualification_warning, D6: never blocked) and proceeds with acknowledgeWarnings and a reason
/// (recorded as the qualification override). Each set writes workorders.workorder.brake_inspector_set (old, new, reason, actor kind, source).
/// Generic: every code is the pack item's data, read from the content the pack's switch pinned.
/// </summary>
public sealed partial class WorkOrderService
{
    private sealed record ResponsibleRule(Guid DefinitionId, string Label, Guid QualificationTypeId, string TypeName, Guid? ChecklistTemplateId);

    private async Task<List<ResponsibleRule>> ResponsibleRulesAsync(CancellationToken ct)
    {
        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => d.PackItemCode != null && d.AppliesTo == WorkOrderCustomFields.RecordType)
            .Select(d => new { d.Id, d.Label, d.PackItemCode }).ToListAsync(ct);
        if (defs.Count == 0) return [];
        var packs = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.State == "on" && s.EffectiveTo == null).Select(s => new { s.PackId, s.SiteId }).Distinct().ToListAsync(ct);
        var rules = new List<ResponsibleRule>();
        foreach (var p in packs)
        {
            var content = await PackContentPins.SwitchedOn(db, p.PackId, p.SiteId).Select(v => v.Content).FirstOrDefaultAsync(ct);
            if (content is null || !content.Contains("\"value_kind\"", StringComparison.Ordinal) || JsonNode.Parse(content) is not JsonObject manifest) continue;
            foreach (var item in (manifest["custom_fields"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)item["value_kind"] != "user_ref" || (string?)item["qualification_type"] is not { } typeCode) continue;
                var def = defs.FirstOrDefault(d => d.PackItemCode == (string?)item["code"]);
                if (def is null || rules.Any(r => r.DefinitionId == def.Id)) continue;
                var typeName = (manifest["qualification_requirements"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(q => q["qualification_type"] as JsonObject).FirstOrDefault(t => (string?)t?["code"] == typeCode)?["name"]?.GetValue<string>();
                if (typeName is null) continue;
                var normalized = typeName.Trim().ToLowerInvariant();
                var type = await db.Set<QualificationType>().AsNoTracking().Where(t => t.NameNormalized == normalized).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
                if (type is not { } typeId) continue;
                var template = (string?)item["checklist_template"] is { } tc
                    ? await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.PackItemCode == tc).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct)
                    : null;
                rules.Add(new ResponsibleRule(def.Id, def.Label, typeId, typeName.Trim(), template));
            }
        }

        return rules;
    }

    private async Task<string?> ResponsibleValueAsync(Guid workOrderId, Guid definitionId, CancellationToken ct) =>
        await db.Set<CustomFieldValue>().AsNoTracking().Where(v => v.DefinitionId == definitionId && v.RecordType == WorkOrderCustomFields.RecordType && v.RecordId == workOrderId)
            .Select(v => v.ValueText).FirstOrDefaultAsync(ct);

    private async Task<List<QualificationWarning>> GapsAsync(Guid userId, Guid typeId, CancellationToken ct) =>
        [.. (await qualifications.CheckAssignmentAsync(userId, [typeId], ct)).Where(w => w.Status != "expiring")];

    private sealed record ResponsibleChange(ResponsibleRule Rule, string? Old, Guid New, List<QualificationWarning> Gaps);

    /// <summary>FLT-45-AC6: the responsible fields a PATCH sets, checked before anything is written (409 qualification_warning without the acknowledgment).</summary>
    private async Task<List<ResponsibleChange>> ResponsibleChangesAsync(WorkOrder w, IReadOnlyList<WorkOrderCustomFields.Parsed> parsed, bool ack, string? reason, CancellationToken ct)
    {
        if (parsed.Count == 0) return [];
        var rules = await ResponsibleRulesAsync(ct);
        var changes = new List<ResponsibleChange>();
        foreach (var p in parsed)
        {
            var rule = rules.FirstOrDefault(r => r.DefinitionId == p.DefinitionId);
            if (rule is null) continue;
            if (!Guid.TryParse(p.Text, out var user) || !await ActiveUserAsync(user, ct))
                throw new ValidationException($"customValues.{p.DefinitionId}", "Choose an active person.");
            var old = await ResponsibleValueAsync(w.Id, rule.DefinitionId, ct);
            if (old == user.ToString()) continue;
            var gaps = await GapsAsync(user, rule.QualificationTypeId, ct);
            if (gaps.Count > 0 && !(ack && !string.IsNullOrWhiteSpace(reason)))
                throw new CodedException(409, "qualification_warning", $"{rule.Label}: the person does not hold a current {rule.TypeName} qualification. Acknowledge and give a reason to name them anyway.",
                    new Dictionary<string, object?> { ["warnings"] = gaps.Select(g => new { typeName = g.TypeName, status = g.Status, userId = user }).ToList() });
            changes.Add(new ResponsibleChange(rule, old, user, gaps));
        }

        return changes;
    }

    /// <summary>FLT-45-AC6: after the values are saved: the override of a warned person and one brake_inspector_set per change.</summary>
    private async Task ResponsibleSetAsync(WorkOrder w, IReadOnlyList<ResponsibleChange> changes, string? reason, string source, CancellationToken ct)
    {
        foreach (var c in changes)
        {
            if (c.Gaps.Count > 0 && reason is not null) await qualifications.RecordOverrideAsync(c.New, WorkEntityTypes.WorkOrder, w.Id, c.Gaps, reason, ct);
            await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Work.Contracts.FleetMaintenanceEvents.BrakeInspectorSet, WorkEntityTypes.WorkOrder, w.Id,
                new Dictionary<string, object?> { ["user_id"] = c.Old },
                new Dictionary<string, object?>
                {
                    ["work_order_id"] = w.Id, ["number"] = w.Number, ["definition_id"] = c.Rule.DefinitionId, ["label"] = c.Rule.Label, ["old_user_id"] = c.Old, ["new_user_id"] = c.New,
                    ["qualification_type"] = c.Rule.TypeName, ["warned"] = c.Gaps.Count > 0, ["reason"] = reason, ["actor_kind"] = ActorKinds.ToDb(actor.ActorKind), ["source"] = source,
                }, reason, w.SiteId), ct);
        }
    }

    /// <summary>FLT-45-AC2: at assignment, an empty responsible field of an order with the rule's template step takes the first qualified assignee.</summary>
    private async Task ResponsibleDefaultAsync(WorkOrder w, IReadOnlyList<Guid> assignees, CancellationToken ct)
    {
        if (assignees.Count == 0) return;
        var rules = await ResponsibleRulesAsync(ct);
        if (rules.Count == 0) return;
        var templates = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id).Select(s => s.SourceTemplateId).Distinct().ToListAsync(ct);
        foreach (var rule in rules.Where(r => r.ChecklistTemplateId is { } t && templates.Contains(t)))
        {
            if (!string.IsNullOrEmpty(await ResponsibleValueAsync(w.Id, rule.DefinitionId, ct))) continue;
            Guid? pick = null;
            foreach (var u in assignees)
            {
                if ((await GapsAsync(u, rule.QualificationTypeId, ct)).Count == 0)
                {
                    pick = u;
                    break;
                }
            }

            if (pick is not { } user) continue;
            await customFields.SetAsync(w.Id, [new WorkOrderCustomFields.Parsed(rule.DefinitionId, rule.Label, user.ToString(), null, null, null)], ct);
            await ResponsibleSetAsync(w, [new ResponsibleChange(rule, null, user, [])], null, "assignment_default", ct);
        }
    }

    /// <summary>FLT-45-AC2: the people of an order holding each required type now (its assignees and its responsible fields).</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> RequirementHoldersAsync(Guid workOrderId, IReadOnlyCollection<Guid> typeIds, CancellationToken ct = default)
    {
        var people = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId && a.AssigneeUserId != null && a.State == WorkOrderAssignmentValues.Active)
            .Select(a => a.AssigneeUserId!.Value).Distinct().ToListAsync(ct);
        foreach (var rule in await ResponsibleRulesAsync(ct))
            if (Guid.TryParse(await ResponsibleValueAsync(workOrderId, rule.DefinitionId, ct), out var named) && !people.Contains(named)) people.Add(named);
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var type in typeIds)
        {
            var holders = new List<Guid>();
            foreach (var p in people)
                if ((await GapsAsync(p, type, ct)).Count == 0) holders.Add(p);
            result[type] = holders;
        }

        return result;
    }
}
