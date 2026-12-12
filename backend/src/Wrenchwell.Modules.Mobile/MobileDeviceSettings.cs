using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R4a (MR8-21 server routes, PLT-19-R8-AC3, K8-10, K8-49, K8-52): the device settings an Administrator reads and
/// changes. Reading answers the effective values CLAMPED to their bounds (the backstop for a value approved another way).
/// Saving never writes a value: it validates every given value against its bound (422 stating the bound, nothing drafted)
/// and plans one organization RULE DRAFT per mobile.* set touched, which the API hands to the rules module so the DS3
/// different-approver workflow applies unchanged. The rule keys stay in mobile.security and mobile.sync (K8-52).
/// </summary>
public sealed partial class MobileConfigService
{
    /// <summary>GET /devices/settings: the effective, clamped values; the access token life is fixed (R8-44).</summary>
    public async Task<DeviceSettingsView> SettingsAsync(CancellationToken ct = default) => new(
        HorizonDays: await ValueAsync(MobileSettingBounds.HorizonDays, ct),
        StorageLimitMb: await ValueAsync(MobileSettingBounds.StorageLimitMb, ct),
        OfflineSignInHours: await ValueAsync(MobileSettingBounds.OfflineSignInHours, ct),
        AutoLockSeconds: await ValueAsync(MobileSettingBounds.AutoLockSeconds, ct),
        PinFailures: await ValueAsync(MobileSettingBounds.PinFailures, ct),
        WorkstationIdleMinutes: await ValueAsync(MobileSettingBounds.WorkstationIdleMinutes, ct),
        FinalSyncWindowSeconds: await ValueAsync(MobileSettingBounds.FinalSyncWindowSeconds, ct),
        UploadQuotaMbPerDay: await ValueAsync(MobileSettingBounds.UploadQuotaMbPerDay, ct),
        RefreshIdleDays: await ValueAsync(MobileSettingBounds.RefreshIdleDays, ct),
        RefreshAbsoluteDays: await ValueAsync(MobileSettingBounds.RefreshAbsoluteDays, ct),
        AccessMinutes: MobileSettingBounds.AccessMinutes,
        Bounds: MobileSettingBounds.All.ToDictionary(s => s.Field, s => new SettingBoundView(s.Min, s.Max, s.Unit), StringComparer.Ordinal));

    /// <summary>
    /// PUT /devices/settings, the save-time half (K8-49): every given value inside its bound or 422 naming the bound; the
    /// fixed access life cannot be changed. Each touched set becomes ONE draft carrying the changed values merged over the
    /// set's current organization values (so approving it never silently drops a value set earlier) and the current
    /// effective, clamped value of every other administrator-set key of the set. Effective from the organization's today.
    /// </summary>
    public async Task<IReadOnlyList<SettingsDraftPlan>> PlanSettingsDraftAsync(DeviceSettingsUpdate update, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.AccessMinutes is { } access && access != MobileSettingBounds.AccessMinutes)
        {
            throw new ValidationException("accessMinutes", $"The access token life is fixed at {MobileSettingBounds.AccessMinutes} minutes.");
        }

        var given = new (MobileSettingBounds.Setting Setting, int? Value)[]
        {
            (MobileSettingBounds.HorizonDays, update.HorizonDays), (MobileSettingBounds.StorageLimitMb, update.StorageLimitMb),
            (MobileSettingBounds.OfflineSignInHours, update.OfflineSignInHours), (MobileSettingBounds.AutoLockSeconds, update.AutoLockSeconds),
            (MobileSettingBounds.PinFailures, update.PinFailures), (MobileSettingBounds.WorkstationIdleMinutes, update.WorkstationIdleMinutes),
            (MobileSettingBounds.FinalSyncWindowSeconds, update.FinalSyncWindowSeconds), (MobileSettingBounds.UploadQuotaMbPerDay, update.UploadQuotaMbPerDay),
            (MobileSettingBounds.RefreshIdleDays, update.RefreshIdleDays), (MobileSettingBounds.RefreshAbsoluteDays, update.RefreshAbsoluteDays),
        }.Where(g => g.Value is not null).Select(g => (g.Setting, Value: g.Value!.Value)).ToList();

        if (given.Count == 0) throw new ValidationException("settings", "Give at least one setting to change.");
        var errors = new Dictionary<string, string[]>();
        foreach (var (setting, value) in given)
        {
            if (value < setting.Min || value > setting.Max) errors[setting.Field] = [setting.BoundMessage];
        }

        if (errors.Count > 0) throw new ValidationException(errors, string.Join(" ", errors.Values.SelectMany(v => v)));

        var changed = given.ToDictionary(g => g.Setting, g => g.Value);
        var idle = changed.TryGetValue(MobileSettingBounds.RefreshIdleDays, out var i) ? i : await ValueAsync(MobileSettingBounds.RefreshIdleDays, ct);
        var absolute = changed.TryGetValue(MobileSettingBounds.RefreshAbsoluteDays, out var a) ? a : await ValueAsync(MobileSettingBounds.RefreshAbsoluteDays, ct);
        if (absolute < idle)
        {
            throw new ValidationException(MobileSettingBounds.RefreshAbsoluteDays.Field,
                $"The absolute session limit ({absolute} days) cannot be shorter than the idle session limit ({idle} days).");
        }

        // K8-61 (1): one pending change per rule set - each draft is based on the version in force, so approving two in turn
        // would silently revert the first. Refused for every administrator until the waiting draft is approved or rejected.
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var touched = changed.Keys.Select(s => s.Set).Distinct(StringComparer.Ordinal).ToList();
        if (await db.Set<RuleSet>().AnyAsync(s => s.OrgId == orgId && s.Status == "draft" && touched.Contains(s.Name), ct))
        {
            throw new ConflictException("A change to these settings is waiting for approval.");
        }

        var today = await BusinessDate.TodayAsync(db, ct);
        var plans = new List<SettingsDraftPlan>();
        foreach (var set in changed.Keys.Select(s => s.Set).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var values = new Dictionary<string, SettingsDraftValue>(StringComparer.Ordinal);
            foreach (var v in await CurrentOrganizationValuesAsync(set, today, ct)) values[v.Key] = v;
            foreach (var setting in MobileSettingBounds.All.Where(s => s.Set == set))
            {
                var number = changed.TryGetValue(setting, out var c) ? c : await ValueAsync(setting, ct);
                values[setting.Key] = new SettingsDraftValue(setting.Key, number, null, null, null, null, setting.Unit);
            }

            plans.Add(new SettingsDraftPlan(set, today, [.. values.Values.OrderBy(v => v.Key, StringComparer.Ordinal)]));
        }

        return plans;
    }

    /// <summary>The values of the organization's version of the set in force today (none when it has not overridden the set).</summary>
    private async Task<IReadOnlyList<SettingsDraftValue>> CurrentOrganizationValuesAsync(string set, DateOnly today, CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var current = await db.Set<RuleSet>().AsNoTracking()
            .Where(s => s.Name == set && s.OrgId == orgId && s.Status == "approved" && s.EffectiveFrom <= today && (s.EffectiveTo == null || s.EffectiveTo > today))
            .OrderByDescending(s => s.Version).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        if (current is not { } id) return [];
        return await db.Set<RuleValue>().AsNoTracking()
            .Where(v => v.RuleSetId == id && v.EffectiveFrom <= today && (v.EffectiveTo == null || v.EffectiveTo > today))
            .Select(v => new SettingsDraftValue(v.RuleKey, v.ValueNumber, v.ValueBool, v.ValueText, v.ValueDate, v.ValueJson, v.Unit)).ToListAsync(ct);
    }
}
