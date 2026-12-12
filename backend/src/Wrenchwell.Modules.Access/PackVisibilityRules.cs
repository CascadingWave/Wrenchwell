using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Access;

/// <summary>
/// Run 12 R6 (SAF-65 AC6, K-PRV6; F907, F538, S22): the visibility_rules handler. Items {record_type, effect "visible_only", roles [labels],
/// owner_visible?}. Each role label must name a baseline role, or a role template (by code or label) of this file or of any loaded content
/// version; an unknown label refuses the whole file naming the label (nothing of the file is registered: the load rolls back). The rules
/// are content-held: the switch-on writes the organization's rows (<see cref="PackVisibilityRuleProvisioner"/>).
/// </summary>
public sealed class VisibilityRulesPackHandler : IPackContentHandler
{
    public const string RuleInvalid = "visibility_rule_invalid";

    /// <summary>The baseline role names a rule may name (Tenancy BaselineRoles, without the Administrator: a rule never needs it, F538).</summary>
    public static readonly IReadOnlyList<string> BaselineLabels =
        ["Administrator", "Planner/Scheduler", "Supervisor/Approver", "Technician", "Read-only/Auditor", "Operator and Driver", "Storeroom", "Requester"];

    public string Key => "visibility_rules";

    public int Order => 85;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list"));
            return problems;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            if (Str(item, "record_type") is not { Length: > 0 and <= 100 }) problems.Add(new PackProblem(fileName, at + ".record_type", "is required (a record type code)"));
            if (Str(item, "effect") != VisibilityValues.VisibleOnly) problems.Add(new PackProblem(fileName, at + ".effect", "must be visible_only"));
            if (!item.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array || roles.GetArrayLength() == 0
                || roles.EnumerateArray().Any(r => r.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(r.GetString()) || r.GetString()!.Length > 120))
                problems.Add(new PackProblem(fileName, at + ".roles", "must list at least one role or role template label"));
            if (item.TryGetProperty("owner_visible", out var ov) && ov.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                problems.Add(new PackProblem(fileName, at + ".owner_visible", "must be true or false"));
        }

        return problems;
    }

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        // the templates of every loaded content version (this file's version is already stored in the load transaction)
        var templates = new List<(string Code, string? Label)>();
        await using (var cmd = new NpgsqlCommand("SELECT content::text FROM platform.pack_content_version WHERE content -> 'role_templates' IS NOT NULL", conn, (NpgsqlTransaction)context.Transaction))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                if (JsonNode.Parse(r.GetString(0)) is not JsonObject o || o["role_templates"] is not JsonArray items) continue;
                foreach (var t in items.OfType<JsonObject>())
                {
                    if ((string?)t["code"] is { } c) templates.Add((c, (string?)t["label"]));
                }
            }
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"visibility_rules[{i++}]";
            var j = 0;
            foreach (var label in item.GetProperty("roles").EnumerateArray().Select(x => x.GetString()!))
            {
                var path = $"{at}.roles[{j++}]";
                if (Resolve(label, templates) is null)
                {
                    var message = $"names the role \"{label}\", which no baseline role or role template defines";
                    throw new PackContentRefusedException(RuleInvalid, $"Visibility rule {at} names the role \"{label}\", which no baseline role or role template defines.",
                        [new PackProblem(context.FileName, path, message)]);
                }
            }
        }
    }

    /// <summary>A label resolved: (true, name) for a baseline role, (false, code) for a role template; null when nothing defines it.</summary>
    internal static (bool Baseline, string Value)? Resolve(string label, IReadOnlyList<(string Code, string? Label)> templates)
    {
        var l = label.Trim();
        if (BaselineLabels.Contains(l, StringComparer.Ordinal)) return (true, l);
        var t = templates.FirstOrDefault(x => string.Equals(x.Code, l, StringComparison.Ordinal))
                is { Code: not null } byCode ? byCode : templates.FirstOrDefault(x => string.Equals(x.Label, l, StringComparison.OrdinalIgnoreCase));
        return t.Code is null ? null : (false, t.Code);
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Run 12 R6 (SAF-65 AC6, F907, F538): at switch-on the pack's visibility_rules (its latest content version) become the organization's
/// app.visibility_rule rows once, in the switch's unit of work: a baseline label names the organization's baseline role (role_id), a template
/// label names the template (role_template_code: one row covers every instance); owner_visible from the item. Idempotent by subject code
/// and role or template among the non-retired rules (a later switch-on, at another site or after a reload, creates none); each created row
/// writes access.visibilityrule.created. A rule an administrator retired is written again by a later switch-on (privacy first: the shipped
/// restriction comes back; the administrator may retire it again).
/// </summary>
public sealed class PackVisibilityRuleProvisioner(AppDbContext db, IAuditWriter audit, ILogger<PackVisibilityRuleProvisioner> log) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["visibility_rules"] is not JsonArray items || items.Count == 0) return;

        var templates = new List<(string Code, string? Label)>();
        foreach (var c in await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Content != null).Select(v => v.Content!).ToListAsync(ct))
        {
            if (JsonNode.Parse(c) is not JsonObject o || o["role_templates"] is not JsonArray ts) continue;
            foreach (var t in ts.OfType<JsonObject>())
            {
                if ((string?)t["code"] is { } code) templates.Add((code, (string?)t["label"]));
            }
        }

        var baselines = await db.Set<Role>().AsNoTracking().Where(r => r.Baseline && r.Status == "active").Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        foreach (var item in items.OfType<JsonObject>())
        {
            if ((string?)item["record_type"] is not { } subject || (string?)item["effect"] != VisibilityValues.VisibleOnly) continue;
            var ownerVisible = item["owner_visible"] is JsonValue ov && ov.TryGetValue<bool>(out var b) && b;
            // two switch-ons of the organization at once write the rule once (the second waits, then finds it)
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('wrenchwell.visibility_rule:' || {subject}, 0))", ct);
            var existing = await db.Set<VisibilityRule>().AsNoTracking()
                .Where(r => r.SubjectKind == VisibilityValues.RecordType && r.SubjectCode == subject && r.Effect == VisibilityValues.VisibleOnly && r.RetiredAt == null)
                .Select(r => new { r.RoleId, r.RoleTemplateCode }).ToListAsync(ct);
            foreach (var label in (item["roles"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>())
            {
                if (VisibilityRulesPackHandler.Resolve(label, templates) is not { } resolved) continue; // the loader refused such a file; nothing to write
                Guid? roleId = null;
                string? template = null;
                if (resolved.Baseline)
                {
                    roleId = baselines.FirstOrDefault(r => string.Equals(r.Name, resolved.Value, StringComparison.Ordinal))?.Id;
                    if (roleId is null)
                    {
                        log.LogWarning("Visibility rule of pack {Pack} names baseline role {Role}, which the organization does not have", packCode, resolved.Value);
                        continue;
                    }
                }
                else
                {
                    template = resolved.Value;
                }

                if (existing.Any(e => (roleId is not null && e.RoleId == roleId) || (template is not null && e.RoleTemplateCode == template))) continue;
                var row = new VisibilityRule
                {
                    Id = Ids.New(), SubjectKind = VisibilityValues.RecordType, SubjectCode = subject, RoleId = roleId, RoleTemplateCode = template,
                    Effect = VisibilityValues.VisibleOnly, OwnerVisible = ownerVisible, Note = $"Pack {packCode} visibility rule",
                };
                db.Add(row);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(AccessR4Events.VisibilityRuleCreated, VisibilityValues.EntityType, row.Id, null, new
                {
                    subject_kind = row.SubjectKind, subject_code = row.SubjectCode, field_code = (string?)null, role_id = row.RoleId, role_template_code = row.RoleTemplateCode,
                    effect = row.Effect, owner_visible = row.OwnerVisible, note = row.Note, pack_code = packCode,
                }), ct);
                existing.Add(new { RoleId = roleId, RoleTemplateCode = template });
            }
        }
    }
}
