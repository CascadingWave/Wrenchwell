using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Mobile.Contracts;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Effective org settings for the app (GET /mobile/config) and the version policy (MOB-28, D19). Every number is rule
/// data clamped to its bounds in code (F-G3-3); the late-entry margin reuses workorders.timestamps so the app and the
/// server decide lateness from the same value (MB-7).
/// </summary>
public sealed partial class MobileConfigService(RuleLookup rules, AppDbContext db, Wrenchwell.SharedKernel.IClock clock, IOfflineGrantSigner grants)
{
    public async Task<MobileConfigView> ConfigAsync(string platform, Guid? deviceId = null, CancellationToken ct = default)
    {
        var (min, recommended, url) = await PolicyValuesAsync(platform, ct);
        // R4b K8-63 (2): the device's own mode (tenant-scoped by RLS; another device's mode never leaks) and the push provider in
        // force - approved, not superseded and ENABLED; a pending proposal is not in force. No credential is read.
        var mode = deviceId is { } id
            ? await db.Set<MobileDevice>().AsNoTracking().Where(d => d.Id == id).Select(d => d.Mode).SingleOrDefaultAsync(ct)
            : null;
        var inForce = await db.Set<PushProviderSetting>().AsNoTracking().Where(s => s.ApprovedAt != null && s.SupersededAt == null)
            .OrderByDescending(s => s.Version).Select(s => new { s.Enabled, s.Provider }).FirstOrDefaultAsync(ct);
        return new MobileConfigView(
            OfflineSignInHours: await ValueAsync(MobileSettingBounds.OfflineSignInHours, ct),
            AutoLockSeconds: await ValueAsync(MobileSettingBounds.AutoLockSeconds, ct),
            PinFailures: await ValueAsync(MobileSettingBounds.PinFailures, ct),
            WorkstationIdleMinutes: await ValueAsync(MobileSettingBounds.WorkstationIdleMinutes, ct),
            FinalSyncWindowSeconds: await ValueAsync(MobileSettingBounds.FinalSyncWindowSeconds, ct),
            HorizonDays: await ValueAsync(MobileSettingBounds.HorizonDays, ct),
            StorageLimitMb: await ValueAsync(MobileSettingBounds.StorageLimitMb, ct),
            UploadQuotaMbPerDay: await ValueAsync(MobileSettingBounds.UploadQuotaMbPerDay, ct),
            LateEntryMarginMinutes: await LateMarginAsync(ct),
            MinVersion: min, RecommendedVersion: recommended, UpdateUrl: url,
            FieldOwnership: await FieldOwnershipAsync(ct),
            Mode: mode ?? "personal",
            PushProvider: inForce is { Enabled: true } ? inForce.Provider : null,
            // K8-130 (MOB-21-AC3): the installation's grant PUBLIC key; served only on this bearer-authenticated route
            GrantKey: grants.PublicKey);
    }

    /// <summary>R2 (D11, A13): the ownership map as rule data (mobile.sync field_ownership), code defaults from
    /// docs/work-orders/field-ownership.md. A field group has exactly one owner; the clamp drops any overlap.</summary>
    private async Task<FieldOwnershipView> FieldOwnershipAsync(CancellationToken ct)
    {
        string[] technician = ["time", "notes", "photos", "readings", "step_results", "signatures", "safety_acks", "parts_used", "completion"];
        string[] office = ["title", "description", "priority", "assignment", "schedule", "due_date", "location", "asset", "type", "planned_work"];
        var v = await rules.TryGetAsync(RuleSets.MobileSync, "field_ownership", null, ct);
        if (v?.Json is { } json)
        {
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<FieldOwnershipView>(json,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (parsed is { Technician.Count: > 0, Office.Count: > 0 })
                {
                    return new FieldOwnershipView(parsed.Technician, [.. parsed.Office.Except(parsed.Technician, StringComparer.OrdinalIgnoreCase)]);
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // a malformed rule value never breaks the config answer; the code defaults stand
            }
        }

        return new FieldOwnershipView(technician, office);
    }

    /// <summary>Pre-auth status answer (MOB-28-AC3): ok / update_recommended / update_required, nothing else.</summary>
    public async Task<VersionPolicyView> PolicyAsync(string platform, string? version, CancellationToken ct = default)
    {
        var (min, recommended, _) = await PolicyValuesAsync(platform, ct);
        if (!string.IsNullOrEmpty(min) && AppVersions.IsBelow(version, min)) return new VersionPolicyView("update_required");
        if (!string.IsNullOrEmpty(recommended) && AppVersions.IsBelow(version, recommended)) return new VersionPolicyView("update_recommended");
        return new VersionPolicyView("ok");
    }

    public async Task<(string? Min, string? Recommended, string? Url)> PolicyValuesAsync(string platform, CancellationToken ct = default)
    {
        var p = platform is "ios" or "android" ? platform : "android"; // web test target follows android policy (D30)
        if (!db.InTenantScope)
        {
            // pre-auth (MOB-28-AC3): the install default is the PLATFORM policy; no organization is known and none is read
            var values = await PlatformPolicyAsync(ct);
            return (values.GetValueOrDefault($"min_{p}"), values.GetValueOrDefault($"recommended_{p}"), values.GetValueOrDefault($"update_url_{p}"));
        }

        return (await Text($"min_{p}", ct), await Text($"recommended_{p}", ct), await Text($"update_url_{p}", ct));
    }

    private async Task<Dictionary<string, string?>> PlatformPolicyAsync(CancellationToken ct)
    {
        using var _ = db.UnscopedRegistryRead();
        var date = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var rows = await (from s in db.Set<Wrenchwell.Data.Entities.RuleSet>()
                          join v in db.Set<Wrenchwell.Data.Entities.RuleValue>() on s.Id equals v.RuleSetId
                          where s.Name == RuleSets.MobileAppVersion && s.OrgId == null
                                && (s.Status == "approved" || s.Status == "superseded")
                                && s.EffectiveFrom <= date && (s.EffectiveTo == null || s.EffectiveTo > date)
                                && v.EffectiveFrom <= date && (v.EffectiveTo == null || v.EffectiveTo > date)
                          orderby s.Version descending
                          select new { v.RuleKey, v.ValueText, v.ValueJson }).ToListAsync(ct);
        return rows.GroupBy(r => r.RuleKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
        {
            var r = g.First();
            var s = r.ValueText ?? r.ValueJson?.Trim('"');
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }, StringComparer.Ordinal);
    }

    private async Task<int> LateMarginAsync(CancellationToken ct)
    {
        var v = await rules.TryGetAsync(RuleSets.WorkOrderTimestamps, RuleSets.WorkOrderLateMarginMinutes, null, ct);
        return v?.Number is { } n ? (int)n : 15;
    }

    /// <summary>R4a (K8-10): one admin-set value, read as of today and clamped to its bounds from the one shared table.</summary>
    public async Task<int> ValueAsync(MobileSettingBounds.Setting setting, CancellationToken ct = default) =>
        setting.Clamp((await rules.TryGetAsync(setting.Set, setting.Key, null, ct))?.Number);

    private async Task<string?> Text(string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(RuleSets.MobileAppVersion, key, null, ct);
        // seeded as jsonb strings (the seeder's value kinds); an empty string means "not set"
        var s = v?.Text ?? v?.Json?.Trim('"');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
