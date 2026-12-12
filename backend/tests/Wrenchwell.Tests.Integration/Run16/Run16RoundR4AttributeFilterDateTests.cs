using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-15 (Run 15 final review C8; spec R4 4): the asset list filter attr=code:value (AssetQueryService.AttributeMatchesAsync) reads
/// "the value in force today" at each asset's SITE business date (R5Reads.LocalDateAsync per distinct site), not the UTC date of the clock
/// (AssetQueryService.cs:141). The world: an R9Clk organization (site South = the entry's North Plant, America/Chicago, UTC-6 in January; site
/// Main moved to Pacific/Auckland, UTC+13 in January, by set-up SQL), an organization-defined text attribute cert_class (set-up SQL, the entry's
/// code) and its effective-dated values written as history rows by set-up SQL (persisted edge state: a changed value effective on a date). The
/// caller is administrator A (all sites). The clock is pinned (R9Clk.Now). Red first: AC1, AC2 and AC3; AC4 is a pin.
/// </summary>
public sealed class Run16RoundR4AttributeFilterDateTests(TestDatabase fx)
{
    private const string Code = "cert_class";

    private static Task<HttpResponseMessage> ListAsync(ApiClient c, string filter) =>
        c.GetAsync($"/api/v1/assets?attr={Uri.EscapeDataString(filter)}&pageSize=200");

    private static async Task<List<Guid>> IdsAsync(ApiClient c, string filter) =>
        [.. R9Calc.Items((await R9Calc.OkAsync(await ListAsync(c, filter), "list by " + filter))["items"]).Select(i => R9Calc.Id(i))];

    /// <summary>An organization at 2027-01-10 15:00 UTC with the text attribute cert_class on assets; Main moved to Pacific/Auckland.</summary>
    private async Task<R9Calc.Ctx> WorldAsync(string key)
    {
        var x = await CtxAsync(fx, key, Utc(2027, 1, 10));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.attribute_definition (org_id, id, code, subject_kind, label, value_type, effective_dated, created_by, updated_by)
            VALUES (@o, uuidv7(), @c, 'asset', 'Certificate class', 'text', true, @u, @u)
            """, ("o", x.Org), ("c", Code), ("u", x.AdminAId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = 'Pacific/Auckland' WHERE id = @s", ("s", x.Main));
        return x;
    }

    /// <summary>A changed value of cert_class on <paramref name="asset"/> effective from <paramref name="from"/> (yyyy-MM-dd).</summary>
    private Task ValueAsync(R9Calc.Ctx x, Guid asset, string value, string from) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.attribute_value_history (org_id, id, subject_kind, subject_id, attribute_code, value, effective_from, edit_kind, recorded_by, recorded_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'asset', @a, @c, to_jsonb(@v::text), @f::date, 'changed', @u, now(), @u, @u)
            """, ("o", x.Org), ("a", asset), ("c", Code), ("v", value), ("f", from), ("u", x.AdminAId));

    [Fact] // FX16-15-AC1 (red first: the UTC date 2027-01-16 makes "B" the head today): P-12 at South (Chicago) has "A" from 2027-01-15 and "B" from 2027-01-16; at 2027-01-16 03:00 UTC (site date 2027-01-15, 21:00) the filter cert_class:A returns P-12
    public async Task FX16_15_AC1_GivenValueEffectiveOnSiteToday_WhenFilteredAtEvening_ThenMatched()
    {
        var x = await WorldAsync("r16-r4-af1");
        var p12 = await R6Q.AssetAsync(fx, x, x.South, "Press 12", "P-12-" + Hex(4));
        await ValueAsync(x, p12.Id, "A", "2027-01-15");
        await ValueAsync(x, p12.Id, "B", "2027-01-16");
        Now = Utc(2027, 1, 16, 3);
        Assert.Contains(p12.Id, await IdsAsync(x.AdminA, $"{Code}:A"));
    }

    [Fact] // FX16-15-AC2 (red first: matched today): at the same instant a value "B" effective 2027-01-16 is not yet in force at the Chicago site: cert_class:B does not return P-12
    public async Task FX16_15_AC2_GivenValueEffectiveTomorrowAtSite_WhenFiltered_ThenNotMatched()
    {
        var x = await WorldAsync("r16-r4-af2");
        var p12 = await R6Q.AssetAsync(fx, x, x.South, "Press 12", "P-12-" + Hex(4));
        await ValueAsync(x, p12.Id, "A", "2027-01-15");
        await ValueAsync(x, p12.Id, "B", "2027-01-16");
        Now = Utc(2027, 1, 16, 3);
        Assert.DoesNotContain(p12.Id, await IdsAsync(x.AdminA, $"{Code}:B"));
    }

    [Fact] // FX16-15-AC3 (red first: today neither matches, the UTC date is 2027-01-15): P-12 at South (Chicago) and T-3 at Main (Pacific/Auckland) both carry "C" from 2027-01-16; at 2027-01-15 20:00 UTC T-3 matches (site date 01-16) and P-12 does not (site date 01-15)
    public async Task FX16_15_AC3_GivenTwoSitesTwoDates_WhenFiltered_ThenEachBySiteDate()
    {
        var x = await WorldAsync("r16-r4-af3");
        var p12 = await R6Q.AssetAsync(fx, x, x.South, "Press 12", "P-12-" + Hex(4));
        var t3 = await R6Q.AssetAsync(fx, x, x.Main, "Tester 3", "T-3-" + Hex(4));
        await ValueAsync(x, p12.Id, "C", "2027-01-16");
        await ValueAsync(x, t3.Id, "C", "2027-01-16");
        Now = Utc(2027, 1, 15, 20);
        var ids = await IdsAsync(x.AdminA, $"{Code}:C");
        Assert.Contains(t3.Id, ids);
        Assert.DoesNotContain(p12.Id, ids);
    }

    [Fact] // FX16-15-AC3 (control: the boundary moves with the clock): at 2027-01-16 07:00 UTC (Chicago 01:00 on 01-16) both P-12 and T-3 match "C"
    public async Task FX16_15_AC3_GivenBothSitesPastMidnight_WhenFiltered_ThenBothMatch()
    {
        var x = await WorldAsync("r16-r4-af3c");
        var p12 = await R6Q.AssetAsync(fx, x, x.South, "Press 12", "P-12-" + Hex(4));
        var t3 = await R6Q.AssetAsync(fx, x, x.Main, "Tester 3", "T-3-" + Hex(4));
        await ValueAsync(x, p12.Id, "C", "2027-01-16");
        await ValueAsync(x, t3.Id, "C", "2027-01-16");
        Now = Utc(2027, 1, 16, 7);
        var ids = await IdsAsync(x.AdminA, $"{Code}:C");
        Assert.Contains(t3.Id, ids);
        Assert.Contains(p12.Id, ids);
    }

    [Fact] // FX16-15-AC4 (isolation with a control, pin): Bravo's asset with the same attribute code and value: Alpha's filter never returns it; Bravo's filter returns it
    public async Task FX16_15_AC4_GivenBravoSameValue_WhenAlphaFilters_ThenNoBravoAsset()
    {
        var a = await WorldAsync("r16-r4-af4");
        var b = await WorldAsync("r16-r4-af4b");
        var p12 = await R6Q.AssetAsync(fx, a, a.South, "Press 12", "P-12-" + Hex(4));
        var bp = await R6Q.AssetAsync(fx, b, b.South, "Press 12", "P-12-" + Hex(4));
        await ValueAsync(a, p12.Id, "A", "2027-01-01");
        await ValueAsync(b, bp.Id, "A", "2027-01-01");
        Now = Utc(2027, 1, 16, 3);
        var alpha = await IdsAsync(a.AdminA, $"{Code}:A");
        Assert.Contains(p12.Id, alpha);
        Assert.DoesNotContain(bp.Id, alpha);
        Assert.Contains(bp.Id, await IdsAsync(b.AdminA, $"{Code}:A"));
    }
}
