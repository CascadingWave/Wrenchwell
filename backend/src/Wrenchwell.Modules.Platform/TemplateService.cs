using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Provisioning templates (scr-plt-template-list / scr-plt-template-form, PLT-44). Versioned: saving an existing
/// template records a new version row (name, version + 1) and supersedes the previous one; organizations keep the
/// version they were provisioned from (AC4). Template content is JSON validated against known keys only; a template
/// never names or copies another organization's data (AC2).
/// </summary>
public sealed class TemplateService(PlatformDbContext db, IClock clock, OperatorContext op)
{
    /// <summary>Known default-configuration keys (non-security tenant configuration values).</summary>
    public static readonly IReadOnlyDictionary<string, JsonValueKind> ConfigKeys = new Dictionary<string, JsonValueKind>
    {
        ["licensee_display_name"] = JsonValueKind.String,
        ["mail_sender_name"] = JsonValueKind.String,
        ["mail_sender_address"] = JsonValueKind.String,
        ["diagnostics_opt_in"] = JsonValueKind.True,
    };

    public static readonly string[] InvitationKeys = ["subject", "message"];

    public static readonly string[] BaselineRoleNames =
    [
        BaselineRoles.Administrator, BaselineRoles.Planner, BaselineRoles.Supervisor, BaselineRoles.Technician, BaselineRoles.Auditor,
        BaselineRoles.OperatorDriver, BaselineRoles.Storeroom, BaselineRoles.Requester,
    ];

    public async Task<IReadOnlyList<TemplateListItem>> ListAsync(string? search, bool? active, CancellationToken ct = default)
    {
        op.Require();
        var all = await db.Set<ProvisioningTemplate>().AsNoTracking().ToListAsync(ct);
        var latest = all.GroupBy(t => t.Name).Select(g => g.OrderByDescending(t => t.Version).First());
        if (!string.IsNullOrWhiteSpace(search)) latest = latest.Where(t => t.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));
        if (active is { } a) latest = latest.Where(t => t.Active == a);
        return latest.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => new TemplateListItem(t.Id, t.Name, t.Version, t.Active, t.UpdatedAt, KindOf(t))).ToList();
    }

    public async Task<TemplateDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        op.Require();
        var t = await db.Set<ProvisioningTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Template");
        var newer = await db.Set<ProvisioningTemplate>().AnyAsync(x => x.Name == t.Name && x.Version > t.Version, ct);
        return new TemplateDetail(t.Id, t.Name, t.Version, t.Active, t.DefaultConfig, t.DefaultPackSwitches, t.DefaultRoles, t.FirstAdminInvitation, t.RowVersion, !newer, KindOf(t));
    }

    public async Task<TemplateDetail> CreateAsync(SaveTemplateRequest req, CancellationToken ct = default)
    {
        op.Require();
        var content = await ValidateAsync(req, ct);
        if (await db.Set<ProvisioningTemplate>().AnyAsync(t => t.Name == content.Name, ct)) throw new ConflictException("A template with this name already exists. Open it to record a new version.");
        var t = New(content, 1);
        db.Add(t);
        PlatformStore.Log(db, clock, op, OperatorActions.TemplateSaved, entityType: "provisioning_template", entityId: t.Id, detail: new { t.Name, t.Version });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await GetAsync(t.Id, ct);
    }

    /// <summary>Records a new version from the latest one; the previous version is superseded (inactive) and kept.</summary>
    public async Task<TemplateDetail> SaveNewVersionAsync(Guid id, SaveTemplateRequest req, CancellationToken ct = default)
    {
        op.Require();
        var current = await db.Set<ProvisioningTemplate>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Template");
        if (await db.Set<ProvisioningTemplate>().AnyAsync(x => x.Name == current.Name && x.Version > current.Version, ct) || req.RowVersion != current.RowVersion)
        {
            throw new ConcurrencyException();
        }

        if (!current.Active) throw new ConflictException("This template is inactive and cannot be edited. Reactivate it from the list.");
        var content = await ValidateAsync(req with { Name = current.Name, Kind = req.Kind ?? KindOf(current) }, ct);
        current.Active = false;
        var next = New(content, current.Version + 1);
        db.Add(next);
        PlatformStore.Log(db, clock, op, OperatorActions.TemplateSaved, entityType: "provisioning_template", entityId: next.Id, detail: new { next.Name, next.Version, supersedes = current.Id });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await GetAsync(next.Id, ct);
    }

    public async Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        op.Require();
        var t = await db.Set<ProvisioningTemplate>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Template");
        if (await db.Set<ProvisioningTemplate>().AnyAsync(x => x.Name == t.Name && x.Version > t.Version, ct)) throw new ConflictException("Only the latest version of a template can be activated or deactivated.");
        if (t.Active == active) return;
        t.Active = active;
        PlatformStore.Log(db, clock, op, active ? OperatorActions.TemplateReactivated : OperatorActions.TemplateDeactivated, entityType: "provisioning_template", entityId: t.Id);
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    /// <summary>The template content provisioning applies (re-validated: the pack catalog may have changed since save).</summary>
    public async Task<TemplateContent> ContentAsync(ProvisioningTemplate t, CancellationToken ct = default)
    {
        var v = await ValidateAsync(new SaveTemplateRequest(t.Name, t.DefaultConfig, t.DefaultPackSwitches, t.DefaultRoles, t.FirstAdminInvitation, null), ct);
        return new TemplateContent(t.Name, t.Version, v.Config, v.Packs, v.Roles, v.Subject, v.Message, v.Kind);
    }

    /// <summary>Run 6 R4a (PLT-32): the kind a stored template version carries (production when unmarked).</summary>
    public static string KindOf(ProvisioningTemplate t)
    {
        try
        {
            return JsonNode.Parse(t.DefaultConfig)?[TemplateKinds.ConfigKey]?.GetValue<string>() is TemplateKinds.Sandbox ? TemplateKinds.Sandbox : TemplateKinds.Production;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return TemplateKinds.Production;
        }
    }

    private ProvisioningTemplate New(Validated c, int version) => new()
    {
        Id = Ids.New(), Name = c.Name, Version = version, DefaultConfig = c.ConfigJson, DefaultPackSwitches = c.PacksJson, DefaultRoles = c.RolesJson,
        FirstAdminInvitation = c.InvitationJson, Active = true,
    };

    private sealed record Validated(
        string Name, string ConfigJson, string? PacksJson, string RolesJson, string? InvitationJson,
        Dictionary<string, object?> Config, Dictionary<string, string> Packs, List<string> Roles, string? Subject, string? Message, string Kind);

    /// <summary>Validates every JSON field against its known keys; an unknown key or a wrong type is refused by field.</summary>
    private async Task<Validated> ValidateAsync(SaveTemplateRequest req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Err(string field, string message) => errors[field] = [message];
        var name = req.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) Err("name", "Enter the template name.");
        else if (name.Length > 120) Err("name", "Use at most 120 characters.");

        var config = new Dictionary<string, object?>();
        var configObj = ParseObject(req.DefaultConfig, "defaultConfig", required: false, Err);
        // Run 6 R4a (PLT-32 rule 1): the template kind (production | sandbox) is kept in the stored configuration under its reserved key;
        // it is never a tenant configuration value (provisioning applies the known keys only)
        var storedKind = configObj?[TemplateKinds.ConfigKey]?.GetValueKind() == JsonValueKind.String ? configObj[TemplateKinds.ConfigKey]!.GetValue<string>() : null;
        configObj?.Remove(TemplateKinds.ConfigKey);
        var templateKind = (req.Kind ?? storedKind ?? TemplateKinds.Production).Trim().ToLowerInvariant();
        if (!TemplateKinds.All.Contains(templateKind)) Err("kind", "Choose production or sandbox.");
        if (configObj is not null)
        {
            foreach (var (key, value) in configObj)
            {
                if (!ConfigKeys.TryGetValue(key, out var kind)) { Err("defaultConfig", $"Unknown configuration key \"{key}\". Known keys: {string.Join(", ", ConfigKeys.Keys)}."); break; }
                var vk = value?.GetValueKind() ?? JsonValueKind.Null;
                if (kind == JsonValueKind.True ? vk is not (JsonValueKind.True or JsonValueKind.False) : vk != kind) { Err("defaultConfig", $"\"{key}\" has the wrong type."); break; }
                if (vk == JsonValueKind.String)
                {
                    var s = value!.GetValue<string>().Trim();
                    if (s.Length is 0 or > 200 || (key == "mail_sender_address" && !s.Contains('@'))) { Err("defaultConfig", $"\"{key}\" is not a valid value."); break; }
                    config[key] = s;
                }
                else
                {
                    config[key] = value!.GetValue<bool>();
                }
            }
        }

        var packs = new Dictionary<string, string>();
        var packObj = ParseObject(req.DefaultPackSwitches, "defaultPackSwitches", required: false, Err);
        if (packObj is not null)
        {
            var known = await db.Set<Pack>().Select(p => p.Code).ToListAsync(ct);
            foreach (var (key, value) in packObj)
            {
                if (!known.Contains(key)) { Err("defaultPackSwitches", $"Unknown pack \"{key}\". Installed packs: {string.Join(", ", known)}."); break; }
                var state = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
                if (state is not ("on" or "off")) { Err("defaultPackSwitches", $"Pack \"{key}\" must be \"on\" or \"off\"."); break; }
                packs[key] = state;
            }
        }

        var roles = new List<string>();
        if (string.IsNullOrWhiteSpace(req.DefaultRoles))
        {
            roles.AddRange(BaselineRoleNames);
        }
        else
        {
            try
            {
                if (JsonNode.Parse(req.DefaultRoles) is not JsonArray arr) Err("defaultRoles", "Give a JSON list of baseline role names.");
                else
                {
                    foreach (var item in arr)
                    {
                        var r = item?.GetValueKind() == JsonValueKind.String ? item.GetValue<string>() : null;
                        if (r is null || !BaselineRoleNames.Contains(r)) { Err("defaultRoles", $"Unknown role \"{item?.ToJsonString()}\". Known roles: {string.Join(", ", BaselineRoleNames)}."); break; }
                        if (!roles.Contains(r)) roles.Add(r);
                    }

                    if (!errors.ContainsKey("defaultRoles") && !roles.Contains(BaselineRoles.Administrator)) Err("defaultRoles", "Include the Administrator role; the first administrator is invited with it.");
                }
            }
            catch (JsonException)
            {
                Err("defaultRoles", "This is not valid JSON.");
            }
        }

        string? subject = null, message = null;
        var invObj = ParseObject(req.FirstAdminInvitation, "firstAdminInvitation", required: false, Err);
        if (invObj is not null)
        {
            foreach (var (key, value) in invObj)
            {
                if (!InvitationKeys.Contains(key)) { Err("firstAdminInvitation", $"Unknown invitation key \"{key}\". Known keys: subject, message."); break; }
                var s = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>().Trim() : null;
                var max = key == "subject" ? 200 : 2000;
                if (s is null || s.Length == 0 || s.Length > max) { Err("firstAdminInvitation", $"\"{key}\" must be text of 1 to {max} characters."); break; }
                if (key == "subject") subject = s; else message = s;
            }
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return new Validated(name, JsonSerializer.Serialize(templateKind == TemplateKinds.Sandbox ? new Dictionary<string, object?>(config) { [TemplateKinds.ConfigKey] = templateKind } : config), packObj is null ? null : JsonSerializer.Serialize(packs), JsonSerializer.Serialize(roles),
            invObj is null ? null : JsonSerializer.Serialize(new Dictionary<string, string?> { ["subject"] = subject, ["message"] = message }.Where(kv => kv.Value is not null).ToDictionary()),
            config, packs, roles, subject, message, templateKind);
    }

    private static JsonObject? ParseObject(string? json, string field, bool required, Action<string, string> err)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            if (required) err(field, "This field is required.");
            return null;
        }

        try
        {
            if (JsonNode.Parse(json) is JsonObject o) return o;
            err(field, "Give a JSON object, for example {\"key\": \"value\"}.");
        }
        catch (JsonException)
        {
            err(field, "This is not valid JSON.");
        }

        return null;
    }
}
