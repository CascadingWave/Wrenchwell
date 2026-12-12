using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-18 (security review, Low, Confirmed; QA red first, tests only, grounded at 89d6c1fd). Two list searches build an ILIKE pattern
/// as $"%{search.Trim()}%" with no wildcard escaping and no length cap: ConfigChangeQueryService.SearchAsync (ConfigChangeLog.cs:61, GET
/// /api/v1/config-changes?search=) and SiteService.ListVisibleAsync (SiteService.cs:71, GET /api/v1/sites?search=).
/// CONTRACT (the shared EscapeLike sites, e.g. WorkOrderLookupService.cs:157-160 and :181): % and _ (and \) in the search match literally, so
/// "50%" does not match "500 Main" and "Bay_7" does not match "Bay17"; an over-long search (more than 200 characters) is refused (400/422) or
/// trimmed to its first 200 characters (the WorkOrderLookupService contract: term[..QueryMax]) - never searched in full. The length case is
/// observable: the search is a 200-character text that is stored, followed by four characters that are not; trimmed, it finds the row; refused,
/// it answers 400 or 422; searched in full (today), it finds nothing.
/// Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataSearchTests(TestDatabase fx)
{
    private static string Hex(int n = 6) => Guid.NewGuid().ToString("N")[..n];

    private static object NewSite(string name, string address = "1 Sample Street") => new
    {
        name, shortCode = (string?)null, addressLine1 = address, addressLine2 = (string?)null, city = "Springfield", region = "IL", postalCode = (string?)null,
        country = "US", timeZone = "America/Chicago", contactName = "Sam Supervisor", contactDetails = "site.contact@example.test", latitude = 39.7817m, longitude = -89.6501m,
    };

    private static async Task<Guid> SiteAsync(ApiClient admin, string name, string address = "1 Sample Street") =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/sites", NewSite(name, address))))["id"]!);

    private static async Task<string> OkTextAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return text;
    }

    private static string Q(string s) => Uri.EscapeDataString(s);

    /// <summary>A 200-character text starting with <paramref name="prefix"/> (letters and spaces only).</summary>
    private static string Exactly200(string prefix) => (prefix + " " + string.Concat(Enumerable.Repeat("long search text ", 20)))[..199] + "z";

    /// <summary>Over-long search: refused (400/422) or trimmed to 200 characters (the stored 200-character text is found); never searched in full.</summary>
    private static async Task AssertRefusedOrTrimmedAsync(HttpResponseMessage res, Guid expected, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422) return; // refused
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 400, 422 or 200, got {(int)res.StatusCode}: {text}");
        Assert.True(text.Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase),
            $"{what}: a search over 200 characters is trimmed to 200 (or refused); searched in full it found nothing: {text}");
    }

    // ============================================================================ sites (SiteService.cs:71)

    // Expected red (89d6c1fd): the pattern %50%% matches "500 Main ..." too.
    [Fact] // S17-18 (red first): sites "Rate 50% Yard <hex>" and "500 Main Yard <hex>": searching "50%" lists the first only; searching "Bay_7" lists "Bay_7 <hex>" but not "Bay17 <hex>"
    public async Task S17_18_GivenWildcardsInSiteSearch_WhenListed_ThenMatchedLiterally()
    {
        var o = await R2.OrgAsync(fx, "r17r4-srch-site");
        var admin = await fx.AdminAsync(o);
        var h = Hex();
        var percent = await SiteAsync(admin, $"Rate 50% Yard {h}");
        var main = await SiteAsync(admin, $"500 Main Yard {h}");
        var under = await SiteAsync(admin, $"Bay_7 {h}");
        var digit = await SiteAsync(admin, $"Bay17 {h}");

        var p = await OkTextAsync(await admin.GetAsync("/api/v1/sites?search=" + Q("50%")), "search 50%");
        Assert.Contains(percent.ToString(), p, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(main.ToString(), p, StringComparison.OrdinalIgnoreCase);

        var u = await OkTextAsync(await admin.GetAsync("/api/v1/sites?search=" + Q("Bay_7")), "search Bay_7");
        Assert.Contains(under.ToString(), u, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(digit.ToString(), u, StringComparison.OrdinalIgnoreCase);
    }

    // Expected red (89d6c1fd): the 204-character search is used whole: 200 with no match.
    [Fact] // S17-18 (red first): a site whose address is a 200-character text; the search is that text plus "QQQQ" (204 characters): refused (400/422) or trimmed to 200 (the site is listed)
    public async Task S17_18_GivenOverLongSiteSearch_WhenListed_ThenRefusedOrTrimmed()
    {
        var o = await R2.OrgAsync(fx, "r17r4-srch-sitelen");
        var admin = await fx.AdminAsync(o);
        var address = Exactly200("Site " + Hex(8));
        var site = await SiteAsync(admin, "Long Address Yard " + Hex(), address);
        Assert.Contains(site.ToString(), await OkTextAsync(await admin.GetAsync("/api/v1/sites?search=" + Q(address)), "control: the 200-character search"),
            StringComparison.OrdinalIgnoreCase);

        await AssertRefusedOrTrimmedAsync(await admin.GetAsync("/api/v1/sites?search=" + Q(address + "QQQQ")), site, "the 204-character site search");
    }

    // ============================================================================ configuration change log (ConfigChangeLog.cs:61)

    private Task RecordChangeAsync(Guid org, Guid item, string summary) =>
        fx.RunAsync(org, async sp =>
        {
            await sp.GetRequiredService<IConfigChangeLog>().RecordAsync("qa_item", item, summary, null, new AuditRef(Guid.CreateVersion7(), DateTimeOffset.UtcNow, 0));
            return 0;
        });

    // Expected red (89d6c1fd): "%50%%" matches "Pump 500 Main".
    [Fact] // S17-18 (red first): change log rows "Discount set to 50% <hex>" and "Pump 500 Main <hex>": searching "50%" finds the first only; "Bay_7" finds "Bay_7 renamed" but not "Bay17 renamed"
    public async Task S17_18_GivenWildcardsInChangeLogSearch_WhenSearched_ThenMatchedLiterally()
    {
        var o = await R2.OrgAsync(fx, "r17r4-srch-cfg");
        var admin = await fx.AdminAsync(o);
        var h = Hex();
        var (percent, main, under, digit) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await RecordChangeAsync(o.Org.OrgId, percent, $"Discount set to 50% {h}");
        await RecordChangeAsync(o.Org.OrgId, main, $"Pump 500 Main {h}");
        await RecordChangeAsync(o.Org.OrgId, under, $"Bay_7 renamed {h}");
        await RecordChangeAsync(o.Org.OrgId, digit, $"Bay17 renamed {h}");

        var p = await OkTextAsync(await admin.GetAsync("/api/v1/config-changes?pageSize=200&search=" + Q("50%")), "search 50%");
        Assert.Contains(percent.ToString(), p, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(main.ToString(), p, StringComparison.OrdinalIgnoreCase);

        var u = await OkTextAsync(await admin.GetAsync("/api/v1/config-changes?pageSize=200&search=" + Q("Bay_7")), "search Bay_7");
        Assert.Contains(under.ToString(), u, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(digit.ToString(), u, StringComparison.OrdinalIgnoreCase);
    }

    // Expected red (89d6c1fd): the 204-character search is used whole: no match.
    [Fact] // S17-18 (red first): a change log row whose summary is a 200-character text; the search is that text plus "QQQQ": refused (400/422) or trimmed to 200 (the row is found)
    public async Task S17_18_GivenOverLongChangeLogSearch_WhenSearched_ThenRefusedOrTrimmed()
    {
        var o = await R2.OrgAsync(fx, "r17r4-srch-cfglen");
        var admin = await fx.AdminAsync(o);
        var item = Guid.CreateVersion7();
        var summary = Exactly200("Change " + Hex(8));
        await RecordChangeAsync(o.Org.OrgId, item, summary);
        Assert.Contains(item.ToString(), await OkTextAsync(await admin.GetAsync("/api/v1/config-changes?search=" + Q(summary)), "control: the 200-character search"),
            StringComparison.OrdinalIgnoreCase);

        await AssertRefusedOrTrimmedAsync(await admin.GetAsync("/api/v1/config-changes?search=" + Q(summary + "QQQQ")), item, "the 204-character change log search");
    }
}
