using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Automation.Contracts;
using C = Wrenchwell.Modules.Automation.AutomationCatalogData;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>A rule body after validation, normalised for storage (the version's conditions and actions are the stored JSON).</summary>
internal sealed record RuleInput(
    string Name, string? Description, int Priority, string TriggerEvent, JsonArray Conditions, JsonArray Actions, Guid[]? SiteIds, bool IncludeImports,
    int CooldownMinutes, string? ChangeNote, int? RowVersion);

/// <summary>
/// The rule form's server checks (spec 4.1, 4.2, 6.2; K134, K135, K138; E20, E21, E23, E28). Errors are keyed by field ("name",
/// "triggerEvent", "conditions[0].op", "actions[1].params.userId") and answered 422 together; nothing is saved when any field is wrong.
/// Conditions are AND only over the allow-list with values from the live lists; actions are one to three of the four kinds, a team or queue
/// (never a named person), a settable field from rule data (never a status, clock or due date) and an active template.
/// </summary>
internal sealed class AutomationRuleValidation(AppDbContext db, AutomationEvaluator evaluator)
{
    private const int CooldownMax = 525600;
    private const int ChangeNoteMax = 500;

    public async Task<(RuleInput? Input, Dictionary<string, string[]> Errors)> ParseAsync(JsonObject body, EngineConfig cfg, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Err(string key, string message) => errors[key] = [message];

        var name = Text(body, "name")?.Trim();
        if (string.IsNullOrEmpty(name)) Err("name", "Enter a name.");
        else if (name.Length is < C.NameMin or > C.NameMax) Err("name", $"Use {C.NameMin} to {C.NameMax} characters.");
        var description = Text(body, "description")?.Trim();
        if (description is { Length: 0 }) description = null;
        if (description is { Length: > C.DescriptionMax }) Err("description", $"Keep the description to {C.DescriptionMax} characters.");
        var priority = C.DefaultPriority;
        if (body["priority"] is { } pn)
        {
            if (AutomationEvaluator.NumberOf(pn) is not { } pv || pv != Math.Floor(pv) || pv < 0 || pv > C.PriorityMax) Err("priority", $"Use a whole number from 0 to {C.PriorityMax}.");
            else priority = (int)pv;
        }

        var trigger = Text(body, "triggerEvent");
        if (string.IsNullOrWhiteSpace(trigger)) Err("triggerEvent", "Choose the event that starts the rule.");
        else if (AutomationTriggerEvents.Find(trigger) is null) Err("triggerEvent", "Choose an event from the list.");

        var cooldown = 0;
        if (body["cooldownMinutes"] is { } cn)
        {
            if (AutomationEvaluator.NumberOf(cn) is not { } cv || cv != Math.Floor(cv) || cv < 0 || cv > CooldownMax) Err("cooldownMinutes", "Use a whole number of minutes, 0 or more.");
            else cooldown = (int)cv;
        }

        var includeImports = body["includeImports"] is { } ii && AutomationEvaluator.BoolOf(ii) == true;
        var changeNote = Text(body, "changeNote")?.Trim();
        if (changeNote is { Length: 0 }) changeNote = null;
        if (changeNote is { Length: > ChangeNoteMax }) Err("changeNote", $"Keep the note to {ChangeNoteMax} characters.");

        Guid[]? sites = null;
        if (body["siteIds"] is JsonArray sa)
        {
            var parsed = sa.Select(AutomationJson.Str).Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).ToList();
            if (parsed.Count == 0 || parsed.Contains(Guid.Empty)) Err("siteIds", "Choose at least one site, or every site.");
            else
            {
                sites = [.. parsed.Distinct()];
                var known = await db.Set<Site>().AsNoTracking().Where(s => sites.Contains(s.Id)).CountAsync(ct);
                if (known != sites.Length) Err("siteIds", "Choose sites of the organization.");
            }
        }
        else if (body["siteIds"] is not null and not JsonArray)
        {
            Err("siteIds", "Choose at least one site, or every site.");
        }

        var conditions = await ConditionsAsync(body["conditions"], errors, ct);
        var actions = await ActionsAsync(body["actions"], cfg, errors, ct);
        // Run 14 R7 (REF-70-AC1, ruling F1466; PLT-58): a notify-only trigger (the refrigerant clock overdue) takes notify actions only
        if (AutomationTriggerEvents.Find(trigger) is { NotifyOnly: true }
            && (body["actions"] as JsonArray ?? []).Any(a => (a as JsonObject)?["kind"] is not JsonValue k || !k.TryGetValue<string>(out var kind) || kind != V.ActionNotify))
            Err("actions", "Rules on this event may notify only; they never create or change a clock, sign, close or change a refrigerant record.");
        int? rowVersion = body["rowVersion"] is { } rv && AutomationEvaluator.NumberOf(rv) is { } r ? (int)r : null;
        if (errors.Count > 0) return (null, errors);
        return (new RuleInput(name!, description, priority, trigger!, conditions, actions, sites, includeImports, cooldown, changeNote, rowVersion), errors);
    }

    private static string? Text(JsonObject body, string key) => body[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // ------------------------------------------------------------------------------------------------ conditions (K134)

    private async Task<JsonArray> ConditionsAsync(JsonNode? node, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var result = new JsonArray();
        if (node is null) return result;
        if (node is not JsonArray list)
        {
            errors["conditions"] = ["Conditions are a list of field, operator and value rows."];
            return result;
        }

        if (list.Count > C.MaxClauses) errors["conditions"] = [$"Use at most {C.MaxClauses} conditions."];
        for (var i = 0; i < list.Count; i++)
        {
            var key = $"conditions[{i}]";
            if (list[i] is not JsonObject o || o["field"] is not JsonValue || o.Any(kv => kv.Key is not ("field" or "op" or "value")))
            {
                errors[key] = ["Each condition is one field, one operator and one value; OR, nesting and expressions are not supported."];
                continue;
            }

            var field = AutomationJson.Str(o["field"]);
            var def = C.Field(field);
            if (def is null)
            {
                errors[$"{key}.field"] = ["Choose a field from the list."];
                continue;
            }

            var op = AutomationJson.Str(o["op"]);
            if (op is null || !def.Ops.Contains(op))
            {
                errors[$"{key}.op"] = [$"Choose an operator for {def.Label}."];
                continue;
            }

            JsonNode? value = null;
            if (op is not ("is_null" or "is_not_null"))
            {
                var problem = await ValueProblemAsync(def, op, o["value"], ct);
                if (problem is not null)
                {
                    errors[$"{key}.value"] = [problem];
                    continue;
                }

                value = Normalised(def, o["value"]);
            }

            result.Add(new JsonObject { ["field"] = def.Field, ["op"] = op, ["value"] = value });
        }

        return result;
    }

    private static JsonNode? Normalised(FieldDef def, JsonNode? value)
    {
        JsonNode? One(JsonNode? n) => def.Type switch
        {
            C.TypeBool => JsonValue.Create(AutomationEvaluator.BoolOf(n)),
            C.TypeNumber => JsonValue.Create(AutomationEvaluator.NumberOf(n)),
            _ => JsonValue.Create(AutomationJson.Str(n)),
        };
        return value is JsonArray a ? new JsonArray([.. a.Select(One)]) : One(value);
    }

    private async Task<string?> ValueProblemAsync(FieldDef def, string op, JsonNode? value, CancellationToken ct)
    {
        var many = op is "in" or "not_in";
        if (many && value is not JsonArray { Count: > 0 }) return "Choose one or more values.";
        if (!many && value is JsonArray) return "Choose one value.";
        var values = value is JsonArray a ? a.ToList() : [value];
        foreach (var v in values)
        {
            switch (def.Type)
            {
                case C.TypeBool when AutomationEvaluator.BoolOf(v) is null:
                    return "Choose yes or no.";
                case C.TypeNumber when AutomationEvaluator.NumberOf(v) is null:
                    return "Enter a number.";
                case C.TypeSite:
                    if (!Guid.TryParse(AutomationJson.Str(v), out var site) || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct)) return "Choose a site of the organization.";
                    break;
                case C.TypeText when string.IsNullOrWhiteSpace(AutomationJson.Str(v)) || AutomationJson.Str(v)!.Length > C.NameMax:
                    return "Enter a value.";
                case C.TypeCode:
                    var code = AutomationJson.Str(v);
                    if (string.IsNullOrWhiteSpace(code) || !(await CodesAsync(def.Field, ct)).Contains(code, StringComparer.OrdinalIgnoreCase)) return $"Choose a value from the {def.Label} list.";
                    break;
            }
        }

        return null;
    }

    /// <summary>The live codes of a code field (spec 6.2: values are validated against live lists).</summary>
    public async Task<IReadOnlyList<string>> CodesAsync(string field, CancellationToken ct) => field switch
    {
        "type" => [.. (await evaluator.TypesAsync(ct)).Where(t => t.Value.Active).Select(t => t.Key)],
        "priority" => [.. (await evaluator.PrioritiesAsync(ct)).Where(p => p.Value.Active).Select(p => p.Key)],
        "status" => [.. C.Statuses.Select(s => s.Code)],
        "source" => [.. C.Sources.Select(s => s.Code)],
        "pm.kind" => [.. C.PmKindValues.Select(s => s.Code)],
        "inspection.result" => [.. C.InspectionResultValues.Select(s => s.Code)],
        _ => [],
    };

    // ------------------------------------------------------------------------------------------------ actions (K135, K138)

    private async Task<JsonArray> ActionsAsync(JsonNode? node, EngineConfig cfg, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var result = new JsonArray();
        if (node is not JsonArray list || list.Count == 0)
        {
            errors["actions"] = ["Add at least one action."];
            return result;
        }

        if (list.Count > C.MaxActionsPerRule)
        {
            errors["actions"] = [$"A rule has at most {C.MaxActionsPerRule} actions."];
            return result;
        }

        for (var i = 0; i < list.Count; i++)
        {
            var key = $"actions[{i}]";
            if (list[i] is not JsonObject o)
            {
                errors[key] = ["Each action is a kind and its settings."];
                continue;
            }

            var kind = AutomationJson.Str(o["kind"]);
            var p = o["params"] as JsonObject ?? [];
            if (kind is null || !V.ActionKinds.Contains(kind))
            {
                errors[$"{key}.kind"] = ["Rules can notify, assign to a team or queue, set an allowed field or create a work order from a template; nothing else (no status change, approval, sign-off, close or outside call)."];
                continue;
            }

            var normalised = kind switch
            {
                V.ActionNotify => await NotifyAsync(p, key, errors, ct),
                V.ActionAssign => await AssignAsync(p, key, errors, ct),
                V.ActionSetField => await SetFieldAsync(p, key, cfg, errors, ct),
                _ => await CreateAsync(p, key, errors, ct),
            };
            if (normalised is not null) result.Add(new JsonObject { ["kind"] = kind, ["params"] = normalised });
        }

        return result;
    }

    private static Guid? IdOf(JsonObject p, string key) => Guid.TryParse(AutomationJson.Str(p[key]), out var g) ? g : null;

    private async Task<JsonObject?> NotifyAsync(JsonObject p, string key, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var recipients = AutomationJson.Str(p["recipients"]) ?? AutomationJson.Str(p["recipientKind"]);
        var message = (AutomationJson.Str(p["message"]) ?? AutomationJson.Str(p["template"]) ?? string.Empty).Trim();
        var o = new JsonObject { ["recipients"] = recipients };
        switch (recipients)
        {
            case C.RecipientRole:
                if (IdOf(p, "roleId") is not { } role || !await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == role && r.Status == "active", ct))
                {
                    errors[$"{key}.params.roleId"] = ["Choose an active role."];
                    return null;
                }

                o["roleId"] = role.ToString();
                break;
            case C.RecipientTeam:
                if (IdOf(p, "teamId") is not { } team || !await db.Set<Team>().AsNoTracking().AnyAsync(t => t.Id == team && t.Status == "active", ct))
                {
                    errors[$"{key}.params.teamId"] = ["Choose an active team."];
                    return null;
                }

                o["teamId"] = team.ToString();
                break;
            case C.RecipientAssignee or C.RecipientSupervisors:
                break;
            default:
                errors[$"{key}.params.recipients"] = ["Choose who is told: a role at the record's site, a team, the order's assignee or the record's supervisors."];
                return null;
        }

        if (message.Length > C.MessageMax)
        {
            errors[$"{key}.params.message"] = [$"Keep the message to {C.MessageMax} characters."];
            return null;
        }

        var unknown = C.Placeholder.Matches(message).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Where(x => !C.Placeholders.Contains(x)).ToList();
        if (unknown.Count > 0)
        {
            errors[$"{key}.params.message"] = [$"Only these placeholders can be used: {string.Join(", ", C.Placeholders)}."];
            return null;
        }

        o["message"] = message;
        return o;
    }

    private async Task<JsonObject?> AssignAsync(JsonObject p, string key, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (p.ContainsKey("userId") || p.ContainsKey("userIds") || p.ContainsKey("assigneeUserId"))
        {
            errors[$"{key}.params.userId"] = ["A rule assigns to a team or leaves the order in the queue, never to a named person."];
            return null;
        }

        if (IdOf(p, "teamId") is { } team)
        {
            if (!await db.Set<Team>().AsNoTracking().AnyAsync(t => t.Id == team && t.Status == "active", ct))
            {
                errors[$"{key}.params.teamId"] = ["Choose an active team."];
                return null;
            }

            return new JsonObject { ["teamId"] = team.ToString() };
        }

        if (AutomationEvaluator.BoolOf(p["queue"]) == true) return new JsonObject { ["queue"] = true };
        errors[$"{key}.params.teamId"] = ["Choose a team, or leave the order in the site queue."];
        return null;
    }

    private async Task<JsonObject?> SetFieldAsync(JsonObject p, string key, EngineConfig cfg, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var field = AutomationJson.Str(p["field"]);
        if (field is null || C.NeverSettable.Contains(field) || !cfg.SettableFields.Contains(field, StringComparer.Ordinal))
        {
            errors[$"{key}.params.field"] = [$"A rule may set only {string.Join(", ", cfg.SettableFields)}; never a status, a clock or a due date."];
            return null;
        }

        var value = AutomationJson.Str(p["value"]);
        if (field == "priority" && (value is null || !((await evaluator.PrioritiesAsync(ct)).TryGetValue(value, out var pr) && pr.Active)))
        {
            errors[$"{key}.params.value"] = ["Choose a priority from the list."];
            return null;
        }

        return new JsonObject { ["field"] = field, ["value"] = value };
    }

    private async Task<JsonObject?> CreateAsync(JsonObject p, string key, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (IdOf(p, "templateId") is not { } template
            || !await db.Set<WorkOrderTemplate>().AsNoTracking().AnyAsync(t => t.Id == template && t.Status == ChecklistValues.Active, ct))
        {
            errors[$"{key}.params.templateId"] = ["Choose an active work order template."];
            return null;
        }

        return new JsonObject { ["templateId"] = template.ToString() };
    }
}
