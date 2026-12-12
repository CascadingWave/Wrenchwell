using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round (orchestrator review R4 at 2a136580: OR21), the asset list attribute filter (AssetQueryService.AttributeMatchesAsync,
/// AssetQueryService.cs:159-160 at a8e11da8: "if (!siteOf.TryGetValue(g.Key, out var site)) continue;"). An asset whose location has no root
/// site (no location_closure row to a root node) is silently left out of every attr=code:value result, although the list itself shows it to an
/// all-sites viewer. Fix asked by the review: read such an asset's value at the ORGANIZATION business date (not dropped).
/// World: the Run16RoundR4AttributeFilterDateTests world (an R9Clk organization at 2027-01-10 15:00 UTC; the organization-defined text attribute
/// cert_class and its history rows written by set-up SQL). The "no root site" state is persisted edge state written by set-up SQL (the asset's
/// location loses its closure rows to a root node, as a location moved or imported without its closure would). Caller: administrator A (all sites).
/// </summary>
public sealed class Run16RoundFixORAssetTests(TestDatabase fx)
{
    private const string Code = "cert_class";

    private static async Task<List<Guid>> IdsAsync(ApiClient c, string filter) =>
        [.. R9Calc.Items((await R9Calc.OkAsync(await c.GetAsync($"/api/v1/assets?attr={Uri.EscapeDataString(filter)}&pageSize=200"), "list by " + filter))["items"]).Select(i => R9Calc.Id(i))];

    private static async Task<List<Guid>> AllIdsAsync(ApiClient c) =>
        [.. R9Calc.Items((await R9Calc.OkAsync(await c.GetAsync("/api/v1/assets?pageSize=200"), "list all"))["items"]).Select(i => R9Calc.Id(i))];

    private async Task<R9Calc.Ctx> WorldAsync(string key)
    {
        var x = await CtxAsync(fx, key, Utc(2027, 1, 10, 15));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.attribute_definition (org_id, id, code, subject_kind, label, value_type, effective_dated, created_by, updated_by)
            VALUES (@o, uuidv7(), @c, 'asset', 'Certificate class', 'text', true, @u, @u)
            """, ("o", x.Org), ("c", Code), ("u", x.AdminAId));
        return x;
    }

    private Task ValueAsync(R9Calc.Ctx x, Guid asset, string value, string from) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.attribute_value_history (org_id, id, subject_kind, subject_id, attribute_code, value, effective_from, edit_kind, recorded_by, recorded_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'asset', @a, @c, to_jsonb(@v::text), @f::date, 'changed', @u, now(), @u, @u)
            """, ("o", x.Org), ("a", asset), ("c", Code), ("v", value), ("f", from), ("u", x.AdminAId));

    /// <summary>Set-up: the asset's location keeps no closure row to a root node (the asset has no site by the filter's rule).</summary>
    private async Task OrphanAsync(R9Calc.Ctx x, Guid asset)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            DELETE FROM app.location_closure c
            USING app.asset a, app.location_node r
            WHERE a.org_id = @o AND a.id = @a AND c.org_id = a.org_id AND c.descendant_id = a.location_id AND r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            """, ("o", x.Org), ("a", asset));
        Assert.True(n >= 1, $"set-up: the asset's location lost its root closure row(s) (rows {n})");
    }

    // Expected red (a8e11da8): the orphan asset carries "A" in force (from 2027-01-01) and is listed without a filter, but cert_class:A leaves it
    // out (no site, so "continue").
    [Fact] // OR21: an asset with no root site and cert_class "A" from 2027-01-01 is returned by cert_class:A (read at the organization's business date 2027-01-10); a site asset with "A" is returned too (control); a value from 2099-01-01 is not in force (boundary)
    public async Task OR21_GivenAssetWithoutRootSite_WhenFilteredByAttribute_ThenReadAtOrganizationDate()
    {
        var x = await WorldAsync("r16-or21");
        var orphan = await R6Q.AssetAsync(fx, x, x.South, "Loose gauge", "LG-" + Hex(4));
        var sited = await R6Q.AssetAsync(fx, x, x.South, "Press 12", "P-12-" + Hex(4));
        var future = await R6Q.AssetAsync(fx, x, x.South, "Spare gauge", "SG-" + Hex(4));
        await ValueAsync(x, orphan.Id, "A", "2027-01-01");
        await ValueAsync(x, sited.Id, "A", "2027-01-01");
        await ValueAsync(x, future.Id, "A", "2099-01-01");
        await OrphanAsync(x, orphan.Id);
        await OrphanAsync(x, future.Id);
        Now = Utc(2027, 1, 10, 15);
        Assert.Contains(orphan.Id, await AllIdsAsync(x.AdminA)); // premise: the all-sites list shows the orphan asset

        var ids = await IdsAsync(x.AdminA, $"{Code}:A");

        Assert.Contains(sited.Id, ids);
        Assert.Contains(orphan.Id, ids); // an asset without a root site is matched at the organization's business date, never silently dropped
        Assert.DoesNotContain(future.Id, ids);
    }
}
