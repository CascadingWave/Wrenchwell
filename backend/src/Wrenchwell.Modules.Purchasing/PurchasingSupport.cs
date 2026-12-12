using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>Exact money and quantity arithmetic of the module (spec 2.4): decimals only, half away from zero.</summary>
public static class PurchasingMath
{
    public const int CentsScale = 2;
    public const int UnitPriceScale = 4;
    public const decimal Percent = 100m;

    public static decimal Cents(decimal v) => decimal.Round(v, CentsScale, MidpointRounding.AwayFromZero);

    public static decimal UnitPrice(decimal v) => decimal.Round(v, UnitPriceScale, MidpointRounding.AwayFromZero);

    /// <summary>abs(received - ordered) / ordered x 100 (spec 7.3); null when there is no ordered price to compare with.</summary>
    public static decimal? VariancePct(decimal received, decimal? ordered)
    {
        if (ordered is not { } o) return null;
        if (o == 0m) return received == 0m ? 0m : Percent;
        return decimal.Round(Math.Abs(received - o) / o * Percent, UnitPriceScale, MidpointRounding.AwayFromZero);
    }

    /// <summary>The quantity allowed within a percent tolerance of <paramref name="open"/> (never below zero).</summary>
    [RuleGoverned]
    public static decimal WithinTolerance(decimal open, decimal tolerancePct) => Math.Max(0m, open * (1m + tolerancePct / Percent));

    [RuleGoverned]
    public static bool PriceHeld(decimal? variancePct, decimal tolerancePct) => variancePct is { } v && v > tolerancePct;
}

/// <summary>The rule data the module reads (RuleLookup; no threshold in code, PLT-37).</summary>
public sealed class PurchasingRuleValues(RuleLookup rules)
{
    public async Task<decimal> NumberAsync(string set, string key, CancellationToken ct) =>
        (await rules.GetAsync(set, key, null, ct)).Number ?? throw new InvalidOperationException($"Rule {set}/{key} is not a number.");

    public Task<bool> BoolAsync(string set, string key, CancellationToken ct) => rules.BoolAsync(set, key, ct);

    public async Task<JsonElement?> JsonAsync(string set, string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(set, key, null, ct);
        if (v?.Json is not { } json) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public async Task<IReadOnlyList<int>> IntListAsync(string set, string key, CancellationToken ct)
    {
        var e = await JsonAsync(set, key, ct);
        if (e is not { ValueKind: JsonValueKind.Array } arr) return [];
        return arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList();
    }
}

/// <summary>Texts, names and the vendor insurance status shared by the services.</summary>
public static class PurchasingText
{
    /// <summary>Trimmed; null when empty; 422 when longer than <paramref name="max"/> (bounded columns error rather than truncate).</summary>
    public static string? Optional(string? value, int max, string field, string label)
    {
        var t = value?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (t.Length > max) throw new ValidationException(field, $"{label} is at most {max} characters.");
        return t;
    }

    public static string Required(string? value, int min, int max, string field, string label)
    {
        var t = value?.Trim() ?? string.Empty;
        if (t.Length < min || t.Length > max) throw new ValidationException(field, $"{label} is {min} to {max} characters.");
        return t;
    }

    public static string Reason(string? value, int max = 500)
    {
        var t = value?.Trim() ?? string.Empty;
        if (t.Length < 3 || t.Length > max) throw new CodedException(422, PurchasingErrors.ReasonRequired, $"Give the reason (3 to {max} characters).");
        return t;
    }

    /// <summary>The live vendor name key (database: lower, trimmed, inner whitespace collapsed).</summary>
    public static string NameKey(string name) => string.Join(' ', name.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>The "similar name" form (spec 4.3): letters and digits only.</summary>
    public static string Loose(string name) => new(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static JsonElement? Json(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static string ToJson(object value) => JsonSerializer.Serialize(value, JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

/// <summary>Lookups shared by the services: user, site and vendor names, the insurance status and today at a site.</summary>
public sealed class PurchasingLookups(AppDbContext db, IClock clock)
{
    public async Task<Dictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    public async Task<Dictionary<Guid, string>> SiteNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<LocationNode>().AsNoTracking().Where(n => list.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    public async Task<string> SiteZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";

    public async Task<DateOnly> TodayAtSiteAsync(Guid siteId, CancellationToken ct) =>
        Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.Today(clock, await SiteZoneAsync(siteId, ct));

    /// <summary>
    /// Insurance status per vendor (spec 4.1): the newest live (not superseded) certificate by expiry decides; current when it expires on
    /// or after <paramref name="today"/>, expired before, none without a certificate.
    /// </summary>
    public async Task<Dictionary<Guid, (string Status, DateOnly? ExpiresOn)>> InsuranceAsync(IReadOnlyCollection<Guid> vendorIds, DateOnly today, CancellationToken ct)
    {
        var rows = await db.Set<VendorInsuranceCertificate>().AsNoTracking().Where(c => vendorIds.Contains(c.VendorId) && c.SupersededAt == null)
            .Select(c => new { c.VendorId, c.ExpiresOn }).ToListAsync(ct);
        var result = new Dictionary<Guid, (string, DateOnly?)>();
        foreach (var v in vendorIds.Distinct())
        {
            var newest = rows.Where(r => r.VendorId == v).Select(r => (DateOnly?)r.ExpiresOn).Max();
            result[v] = newest is not { } e ? (InsuranceStatuses.None, null) : (e >= today ? InsuranceStatuses.Current : InsuranceStatuses.Expired, e);
        }

        return result;
    }

    public DateOnly TodayUtc => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
}

/// <summary>
/// The insurance warning of submit, approve, purchase order approve and send (spec 4.3, 6.4, RS7): an expired certificate (or none)
/// needs a reason (422 insurance_reason_required); with purchasing.vendor block_expired_insurance on, 409 vendor_insurance_expired.
/// Returns the trimmed reason to store, null when the vendor's insurance is current or there is no vendor.
/// </summary>
public sealed class InsuranceCheck(AppDbContext db, PurchasingLookups lookups, PurchasingRuleValues rules)
{
    public async Task<string?> CheckAsync(Guid? vendorId, Guid siteId, string? reason, CancellationToken ct)
    {
        if (vendorId is not { } vid) return null;
        var vendor = await db.Set<Vendor>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == vid, ct) ?? throw new NotFoundException("Vendor");
        if (vendor.Status != VendorStates.Active)
            throw new CodedException(409, PurchasingErrors.VendorInactive, $"Vendor {vendor.Name} is inactive; choose an active vendor.");
        var today = await lookups.TodayAtSiteAsync(siteId, ct);
        var (status, _) = (await lookups.InsuranceAsync([vid], today, ct))[vid];
        if (status == InsuranceStatuses.Current) return null;
        if (await rules.BoolAsync(PurchasingRules.VendorSet, PurchasingRules.BlockExpiredInsurance, ct))
            throw new CodedException(409, PurchasingErrors.VendorInsuranceExpired, $"The insurance of {vendor.Name} is not current; this organization blocks buying from it.");
        var t = reason?.Trim() ?? string.Empty;
        if (t.Length < 3 || t.Length > 500)
            throw new CodedException(422, PurchasingErrors.InsuranceReasonRequired,
                status == InsuranceStatuses.None ? $"{vendor.Name} has no insurance certificate on file; give the reason to go ahead." : $"The insurance certificate of {vendor.Name} has expired; give the reason to go ahead.");
        return t;
    }
}
