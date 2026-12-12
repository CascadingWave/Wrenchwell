using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// The organization's configuration baseline (PLT-36; PDM D-10), seeded from the embedded baseline-config.json at
/// provisioning (called by TenantProvisioning.EnsureTenantBaselineAsync). Idempotent: existing lists, values and
/// sequences are left as the organization has them.
/// </summary>
public sealed class ConfigBaseline(AppDbContext db, IAuditWriter audit) : IConfigBaseline
{
    private static readonly Lazy<JsonObject> Seed = new(() =>
    {
        using var s = typeof(ConfigBaseline).Assembly.GetManifestResourceStream("Wrenchwell.Modules.Config.Seed.baseline-config.json")
            ?? throw new InvalidOperationException("missing baseline-config.json");
        return JsonNode.Parse(s)!.AsObject();
    });

    private static readonly Lazy<HashSet<string>> Reserved = new(() =>
        Seed.Value["reservedCustomFieldLabels"]!.AsArray().Select(x => x!.GetValue<string>().ToLowerInvariant()).ToHashSet());

    /// <summary>Labels the product records itself; not offered as custom fields (PLT-36 AC4).</summary>
    public IReadOnlySet<string> ReservedCustomFieldLabels => Reserved.Value;

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var created = new List<string>();
        foreach (var l in Seed.Value["lists"]!.AsArray().Select(x => x!.AsObject()))
        {
            var name = l["name"]!.GetValue<string>();
            var area = l["area"]!.GetValue<string>();
            var normalized = name.Trim().ToLowerInvariant();
            var list = await db.Set<ConfigList>().SingleOrDefaultAsync(x => x.OwningArea == area && x.NameNormalized == normalized, ct);
            if (list is null)
            {
                list = new ConfigList
                {
                    Id = Ids.New(), Name = name, Kind = l["kind"]!.GetValue<string>(), OwningArea = area,
                    IsSystemLocked = l["systemLocked"]?.GetValue<bool>() ?? false,
                };
                db.Add(list);
                await db.SaveChangesAsync(ct);
                created.Add(name);
            }

            var codes = await db.Set<ConfigListValue>().Where(v => v.ListId == list.Id).Select(v => v.Code).ToListAsync(ct);
            var order = 0;
            foreach (var v in l["values"]!.AsArray().Select(x => x!.AsObject()))
            {
                order += 10;
                var code = v["code"]!.GetValue<string>();
                if (codes.Contains(code)) continue;
                db.Add(new ConfigListValue
                {
                    Id = Ids.New(), ListId = list.Id, Code = code, Label = v["label"]!.GetValue<string>(), SortOrder = order,
                    SystemDefined = v["system"]?.GetValue<bool>() ?? false, MeaningFlags = v["meaning"]?.ToJsonString() ?? "{}",
                });
            }

            await db.SaveChangesAsync(ct);
        }

        foreach (var n in Seed.Value["numbering"]!.AsArray().Select(x => x!.AsObject()))
        {
            var appliesTo = n["appliesTo"]!.GetValue<string>();
            if (await db.Set<NumberingSequence>().AnyAsync(x => x.AppliesTo == appliesTo && x.SiteId == null, ct)) continue;
            db.Add(new NumberingSequence
            {
                Id = Ids.New(), Name = n["name"]!.GetValue<string>(), AppliesTo = appliesTo, Prefix = n["prefix"]?.GetValue<string>(), NextNumber = 1,
                Digits = n["digits"]!.GetValue<short>(), RestartRule = n["restartRule"]!.GetValue<string>(), ScopeKind = "organization",
            });
            await db.SaveChangesAsync(ct);
            created.Add(n["name"]!.GetValue<string>());
        }

        // Run 3 R1a: the settings rows of the work order lists (types, priorities) and of the 11 statuses
        var settings = await EnsureWorkOrderSettingsAsync(ct);
        if (settings > 0) created.Add($"Work order settings ({settings})");

        // Run 3 R2b (F33): the starter request categories with their form version 1
        var categories = await EnsureRequestCategoriesAsync(ct);
        if (categories > 0) created.Add($"Request categories ({categories})");

        // Run 3 R6a (F97): the starter generic failure lists
        var failureCodes = await EnsureFailureCodesAsync(ct);
        if (failureCodes > 0) created.Add($"Failure codes ({failureCodes})");

        if (created.Count > 0)
        {
            await audit.WriteAsync(new AuditEntry("configuration.baseline_seeded", "organization", db.ScopeOrgId!.Value, null, new { created }), ct);
        }
    }

    /// <summary>
    /// Run 3 R1a (Functional Spec Work Orders v1 section 5; WOM-03, WOM-04): the organization's work order settings from
    /// the baseline's workOrderSettings section: one app.work_order_type_setting row per seeded "Work order type" value,
    /// one app.work_order_priority_setting row per seeded "Work order priority" value, and one
    /// app.work_order_status_setting row per status. Runs inside <see cref="EnsureAsync"/>, so a new organization gets the
    /// rows at provisioning and an existing organization gets them from the release upgrade
    /// (TenantProvisioning.EnsureBaselineUpgradesAsync calls <see cref="EnsureAsync"/>). Idempotent: a value or status that
    /// already has a row is left as the organization has it, and a value the organization deactivated still gets its row
    /// (settings follow the value, not its visibility). Needs the lists, so it runs after them. Returns the rows added.
    /// </summary>
    public async Task<int> EnsureWorkOrderSettingsAsync(CancellationToken ct = default)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var section = Seed.Value["workOrderSettings"]!.AsObject();
        var added = 0;

        var types = await ValueIdsAsync(WorkOrderLists.Type, ct);
        var typed = await db.Set<WorkOrderTypeSetting>().Select(x => x.TypeValueId).ToListAsync(ct);
        foreach (var t in section["types"]!.AsArray().Select(x => x!.AsObject()))
        {
            if (!types.TryGetValue(t["code"]!.GetValue<string>(), out var valueId) || typed.Contains(valueId)) continue;
            db.Add(new WorkOrderTypeSetting
            {
                Id = Ids.New(), TypeValueId = valueId, CloseoutLevel = t["closeoutLevel"]!.GetValue<string>(),
                VerificationRequired = t["verificationRequired"]!.GetValue<bool>(), ApprovalRequired = t["approvalRequired"]!.GetValue<bool>(),
                PlannedDefault = t["plannedDefault"]!.GetValue<bool>(), Regulated = t["regulated"]!.GetValue<bool>(),
            });
            added++;
        }

        var priorities = await ValueIdsAsync(WorkOrderLists.Priority, ct);
        var prioritized = await db.Set<WorkOrderPrioritySetting>().Select(x => x.PriorityValueId).ToListAsync(ct);
        foreach (var p in section["priorities"]!.AsArray().Select(x => x!.AsObject()))
        {
            if (!priorities.TryGetValue(p["code"]!.GetValue<string>(), out var valueId) || prioritized.Contains(valueId)) continue;
            db.Add(new WorkOrderPrioritySetting
            {
                Id = Ids.New(), PriorityValueId = valueId, Rank = p["rank"]!.GetValue<short>(), Emergency = p["emergency"]!.GetValue<bool>(),
                ResponseTargetMinutes = p["responseTargetMinutes"]?.GetValue<int>(), ClockBasis = p["clockBasis"]!.GetValue<string>(),
                BreachAction = p["breachAction"]!.GetValue<string>(),
            });
            added++;
        }

        var statuses = await db.Set<WorkOrderStatusSetting>().Select(x => x.Status).ToListAsync(ct);
        foreach (var st in section["statuses"]!.AsArray().Select(x => x!.AsObject()))
        {
            var status = st["status"]!.GetValue<string>();
            if (statuses.Contains(status)) continue;
            db.Add(new WorkOrderStatusSetting { Id = Ids.New(), Status = status, Label = st["label"]!.GetValue<string>() });
            added++;
        }

        if (added > 0) await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>
    /// Run 3 R2b (fork F33; Functional Spec Requests v1 section 14; M034): the organization's starter request categories from
    /// the baseline's requestCategories section, each with its form version 1 (no fields) added in the same SaveChanges (the
    /// deferred key fk_request_category_current_version is checked at commit). Runs inside <see cref="EnsureAsync"/>, so a new
    /// organization gets them at provisioning and an existing organization from the release upgrade
    /// (TenantProvisioning.EnsureBaselineUpgradesAsync). Idempotent and respectful of the organization's edits: an
    /// organization with no category gets all starters; one that already has categories only gets a missing system category
    /// back (matched by system code, never by name), so a renamed or retired starter is never re-added. Returns the
    /// categories added.
    /// </summary>
    public async Task<int> EnsureRequestCategoriesAsync(CancellationToken ct = default)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var seeds = Seed.Value["requestCategories"]!["categories"]!.AsArray().Select(x => x!.AsObject()).ToList();
        var any = await db.Set<RequestCategory>().AnyAsync(ct);
        var systemCodes = await db.Set<RequestCategory>().Where(c => c.SystemCode != null).Select(c => c.SystemCode!).ToListAsync(ct);
        var added = 0;
        foreach (var c in seeds)
        {
            var code = c["systemCode"]?.GetValue<string>();
            if (any && (code is null || systemCodes.Contains(code))) continue;
            var category = new RequestCategory
            {
                Id = Ids.New(), Name = c["name"]!.GetValue<string>(), SystemCode = code, Active = true,
                SortOrder = c["sortOrder"]!.GetValue<int>(), CurrentVersion = 1,
            };
            db.Add(category);
            db.Add(new RequestCategoryVersion { Id = Ids.New(), CategoryId = category.Id, Version = 1, Fields = "[]", Note = "Starter category" });
            added++;
        }

        if (added > 0) await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>
    /// Run 3 R6a (fork F97; Functional Spec Closeout v1 section 8.3; M041): the organization's starter generic failure lists
    /// from the baseline's failureCodes section, one app.failure_code row per kind and code with asset_class_id null, in the
    /// listed order (sort_order 10, 20, ...); "other" of each kind is a system code (never retired). Runs inside
    /// <see cref="EnsureAsync"/>, so a new organization gets them at provisioning and an existing organization from the
    /// release upgrade (TenantProvisioning.EnsureBaselineUpgradesAsync). Idempotent and respectful of the organization's
    /// edits: a generic kind and code that already exists (relabelled or retired) is left as it is, and nothing is ever
    /// re-activated. Returns the codes added.
    /// </summary>
    public async Task<int> EnsureFailureCodesAsync(CancellationToken ct = default)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var kinds = Seed.Value["failureCodes"]!["kinds"]!.AsObject();
        var existing = (await db.Set<FailureCode>().Where(f => f.AssetClassId == null).Select(f => new { f.Kind, f.Code }).ToListAsync(ct))
            .Select(f => (f.Kind, f.Code)).ToHashSet();
        var added = 0;
        foreach (var (kind, values) in kinds)
        {
            var order = 0;
            foreach (var v in values!.AsArray().Select(x => x!.AsObject()))
            {
                order += 10;
                var code = v["code"]!.GetValue<string>();
                if (existing.Contains((kind, code))) continue;
                db.Add(new FailureCode
                {
                    Id = Ids.New(), Kind = kind, Code = code, Label = v["label"]!.GetValue<string>(), Active = true,
                    System = v["system"]?.GetValue<bool>() ?? false, SortOrder = order,
                });
                added++;
            }
        }

        if (added > 0) await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>Code to value id of a baseline list of the work order area (empty when the list does not exist).</summary>
    private async Task<Dictionary<string, Guid>> ValueIdsAsync(string listName, CancellationToken ct)
    {
        var normalized = listName.Trim().ToLowerInvariant();
        return await db.Set<ConfigListValue>()
            .Where(v => db.Set<ConfigList>().Any(l => l.Id == v.ListId && l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalized))
            .ToDictionaryAsync(v => v.Code, v => v.Id, ct);
    }

    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
}
