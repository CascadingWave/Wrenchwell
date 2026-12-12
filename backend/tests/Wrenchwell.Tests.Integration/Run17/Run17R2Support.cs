using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 QA helpers (carried Run 16 FIFO findings OR53, OR55, OR58, OR61, OR62, OR63, OR64; FX17-10..17). Copies of the Run 16 patterns
/// (Run16RoundFix3CostLayersTests / Run16RoundFix4CostingTests / Run16RoundFix5CostingTests are not edited). Synthetic data only.
/// </summary>
public static class R17C
{
    public const string OverrideText = "Breakdown on line 2, stock in transit (QA R17)";

    /// <summary>A role holding exactly <paramref name="permissions"/>.</summary>
    public static async Task<Guid> RoleAsync(Ctx x, string key, params string[] permissions) =>
        Id(await OkAsync(await x.Admin.PostAsync($"{V1}/roles",
            new { name = $"QA R17R2 {key} {Guid.NewGuid():N}"[..28], description = "Run 17 R2 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }),
            "create role"));

    /// <summary>
    /// inventory.view on all sites, plus work_orders.view_costs and inventory.adjust at <paramref name="costSites"/> (empty: all sites) through a
    /// second role assignment (the CSE16-1 / OR50 pattern; inventory.adjust lets the person post a scrap to see a post result).
    /// </summary>
    public static async Task<U> CostViewerAsync(TestDatabase fx, Ctx x, string key, Guid[] costSites)
    {
        var u = await SiteRoleUserAsync(fx, x, key, [], "inventory.view");
        var costs = await RoleAsync(x, key + "c", "work_orders.view_costs", "inventory.adjust");
        await OkAsync(await x.Admin.PostAsync($"{V1}/users/{u.Id}/role-assignments",
            new { roleId = costs, allSites = costSites.Length == 0, siteIds = costSites.Length == 0 ? null : costSites, reason = "QA R17 R2 cost visibility" }), "assign the view_costs role");
        return u;
    }

    /// <summary>Negative stock allowed, then FIFO in force (the negative-stock draft keeps the method).</summary>
    public static async Task NegativeFifoAsync(Ctx x)
    {
        if ((bool?)(await SettingsAsync(x.Admin))["allowNegativeStock"] != true) await SetNegativeStockAsync(x, true);
        await SwitchAsync(x, "fifo");
        Assert.Equal(true, (bool?)(await SettingsAsync(x.Admin))["allowNegativeStock"]);
    }

    /// <summary>A manual scrap with a negative-stock override (201); returns the row id.</summary>
    public static async Task<Guid> OverrideScrapAsync(TestDatabase fx, Ctx x, Guid part, Guid bin, decimal qty, string? op = null) =>
        TxId(await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, qty, x.Each, await ReasonAsync(fx, x.Org), overrideReason: OverrideText, withOverride: true), op),
            HttpStatusCode.Created, $"override scrap {qty}"));

    /// <summary>part_cost.uncovered_qty as text (4 decimals).</summary>
    public static async Task<string> UncoveredAsync(TestDatabase fx, Guid org, Guid part) => (await PartCostAsync(fx, org, part)).Split('|')[0];

    /// <summary>part_cost.last_layer_unit_cost_usd as text ("null" when absent).</summary>
    public static async Task<string> LastLayerCostAsync(TestDatabase fx, Guid org, Guid part) => (await PartCostAsync(fx, org, part)).Split('|')[1];

    /// <summary>The over-threshold flag of the sheet's line of the part.</summary>
    public static Task<bool> OverThresholdAsync(TestDatabase fx, Guid org, Guid sheet, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool>(c, "SELECT over_threshold FROM app.count_line WHERE sheet_id = @s AND part_id = @p ORDER BY round DESC LIMIT 1", ("s", sheet), ("p", part)));

    public static Task<long> CountLineRowsAsync(TestDatabase fx, Guid org, Guid sheet) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.count_line WHERE sheet_id = @s", ("s", sheet));

    /// <summary>Rows that reverse <paramref name="original"/>.</summary>
    public static Task<long> ReversalsOfAsync(TestDatabase fx, Guid org, Guid original) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.stock_transaction WHERE reverses_transaction_id = @t", ("t", original));

    /// <summary>The line's out_transaction_id (the shipping row).</summary>
    public static Task<Guid> OutRowAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT out_transaction_id FROM app.stock_transfer_line WHERE id = @l", ("l", line)));

    /// <summary>The non-reversal transfer_in row cost of the line: "cost|method".</summary>
    public static Task<string> ReceivedRowCostAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(unit_cost_usd::text, 'null') || '|' || coalesce(costing_method, 'null') FROM app.stock_transaction WHERE kind = 'transfer_in' AND source_id = @l AND reverses_transaction_id IS NULL",
            ("l", line)));

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    /// <summary>The review lines of a count review answer (reviewLines).</summary>
    public static JsonObject[] ReviewLines(JsonObject review) => Items(review["reviewLines"]);
}
