using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1 QA helpers (INV-14, 14a, 14b, 14c: costing method as an organization setting, FIFO layers, closed order freeze, valuation).
/// Written BEFORE the round exists (red first): every new route is HTTP with dictionaries in and JsonNode out, every new table and view is SQL
/// text (app.costing_cutover, app.part_cost_layer, app.part_cost_layer_consumption, app.part_valuation, the part_cost and stock_transaction
/// columns), so the project compiles before the entities land. Synthetic data only. Contract (Developer-fixed, the QA brief of 2026-12-04):
/// G1. GET /inventory/settings -> {allowNegativeStock, costingMethod "average"|"fifo", costingSince|null, pendingDraft{draftId, allowNegativeStock,
///     costingMethod, draftedBy, draftedByName, draftedAt, status}|null}. PUT body {allowNegativeStock, costingMethod (null = keep), reason} -> 202
///     draft; an unknown method 422 costing_method_invalid. Approve by the drafter 403 (existing separate-approver refusal); a replaced draft 409
///     draft_not_pending.
/// G2. GET /inventory/costing/cutovers -> newest first [{id, method, previousMethod, effectiveAt, approvedBy, approvedByName, draftId, reason}]
///     (bare array or {items}).
/// G3. GET /inventory/parts/{id}/cost-layers -> {partId, method, valuationUnitCostUsd, averageUnitCostUsd, nextIssueUnitCostUsd, uncoveredQty,
///     layers[{id, seq, sourceKind, sourceTransactionId, createdAt, originalQty, remainingQty, unitCostUsd, state}], consumptions[{id, layerId,
///     transactionId, quantityBase, unitCostUsd, createdAt}]}; 403 costs_not_visible without work_orders.view_costs; another org's part 404 with
///     the missing-part body.
/// QA assumptions (each lives here once; the Developer honours them or raises them at Gate 4):
/// H1. Reversal of a CONSUMING row is exercised on a manual scrap (POST /inventory/stock/scrap then /transactions/{id}/reverse): an issue row of a
///     work order line answers 409 reverse_through_document on the reverse endpoint (Run 5 CSE-R5-01), so the INV-14a-AC2 "second issue row is
///     reversed" is proven on the equivalent consuming kind the reverse endpoint accepts.
/// H2. "Count variance +1" in the layer tests is a positive adjust (the count post IS an adjust row, spec 4.6); the count-review valuation is
///     exercised through the real count sheet in Run16RoundR1ValuationReportTests.
/// H3. A layer brought to remaining 0 by a reversal or a consumption is not 'open' (CHECK open implies remaining &gt; 0); tests read the open
///     layers as state = 'open'.
/// H4. The organization switch is drafted by Admin (Ada) and approved by Admin2 (Bea); allowNegativeStock is sent as currently in force.
/// </summary>
public static class R16
{
    public const string V1 = "/api/v1"; // the namespace Wrenchwell.Tests.Integration.Api hides Inv.Api inside this namespace
    public const string Cutovers = V1 + "/inventory/costing/cutovers";
    public const string CutoverEvent = "inventory.costing.cutover";

    public static string CostLayers(Guid part) => $"{V1}/inventory/parts/{part}/cost-layers";

    // ------------------------------------------------------------------------------------------- settings (G1)

    public static Dictionary<string, object?> SettingsBody(bool allowNegativeStock, string? costingMethod, string? reason = "Move to FIFO for the new fiscal year (QA)") => new()
    {
        ["allowNegativeStock"] = allowNegativeStock, ["costingMethod"] = costingMethod, ["reason"] = reason,
    };

    public static async Task<JsonObject> SettingsAsync(ApiClient c) => await StatusAsync(await c.GetAsync(Settings), HttpStatusCode.OK, "GET settings");

    public static Task<HttpResponseMessage> DraftAsync(ApiClient c, bool allowNegativeStock, string? costingMethod, string? reason = "Move to FIFO for the new fiscal year (QA)") =>
        c.PutAsync(Settings, SettingsBody(allowNegativeStock, costingMethod, reason));

    public static async Task<Guid> DraftOkAsync(ApiClient c, string? costingMethod, string reason = "Move to FIFO for the new fiscal year (QA)", bool? allowNegativeStock = null)
    {
        var allow = allowNegativeStock ?? ((bool?)(await SettingsAsync(c))["allowNegativeStock"] ?? false);
        var draft = await StatusAsync(await DraftAsync(c, allow, costingMethod, reason), HttpStatusCode.Accepted, $"draft costing method {costingMethod}");
        return Guid.Parse((string)draft["draftId"]!);
    }

    public static Task<HttpResponseMessage> ApproveAsync(ApiClient c, Guid draftId) => c.PostAsync($"{Settings}/drafts/{draftId}/approve", new { });

    /// <summary>H4: the method <paramref name="method"/> in force (drafted by Admin, approved by Admin2); a no-op when it already is. Returns the draft id or null.</summary>
    public static async Task<Guid?> SwitchAsync(Ctx x, string method, string reason = "Move to FIFO for the new fiscal year (QA)")
    {
        if ((string?)(await SettingsAsync(x.Admin))["costingMethod"] == method) return null;
        var draft = await DraftOkAsync(x.Admin, method, reason);
        await OkAsync(await ApproveAsync(x.Admin2, draft), $"approve the switch to {method}");
        Assert.Equal(method, (string?)(await SettingsAsync(x.Admin))["costingMethod"]);
        return draft;
    }

    public static async Task<JsonObject[]> CutoverListAsync(ApiClient c) => await ListAsync(c, Cutovers);

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    /// <summary>The organization's cut-over rows, oldest first: "previous|method|approved_by|draft_rule_set_id|reason".</summary>
    public static Task<List<string>> CutoverRowsAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT previous_method || '|' || method || '|' || approved_by::text || '|' || draft_rule_set_id::text || '|' || reason
            FROM app.costing_cutover ORDER BY effective_at, id
            """));

    /// <summary>Every layer of the part, by sequence: "seq|kind|original|remaining|cost|state" (cost "null" when unpriced; numeric text, 4 decimals).</summary>
    public static Task<List<string>> LayersAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT layer_seq::text || '|' || source_kind || '|' || original_qty::text || '|' || remaining_qty::text || '|' || coalesce(unit_cost_usd::text, 'null') || '|' || state
            FROM app.part_cost_layer WHERE part_id = @p ORDER BY layer_seq
            """, ("p", part)));

    /// <summary>The OPEN layers of the part, oldest first: "kind remaining@cost" (H3).</summary>
    public static Task<List<string>> OpenLayersAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT source_kind || ' ' || remaining_qty::text || '@' || coalesce(unit_cost_usd::text, 'null')
            FROM app.part_cost_layer WHERE part_id = @p AND state = 'open' ORDER BY layer_seq
            """, ("p", part)));

    /// <summary>The consumption rows of one ledger row, in insertion order: "layer kind or 'uncovered'|quantity|cost".</summary>
    public static Task<List<string>> ConsumptionsAsync(TestDatabase fx, Guid org, Guid transaction) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(l.source_kind || '#' || l.layer_seq::text, 'uncovered') || '|' || k.quantity_base::text || '|' || coalesce(k.unit_cost_usd::text, 'null')
            FROM app.part_cost_layer_consumption k LEFT JOIN app.part_cost_layer l ON l.org_id = k.org_id AND l.id = k.layer_id
            WHERE k.transaction_id = @t ORDER BY k.created_at, k.id
            """, ("t", transaction)));

    public static Task<long> ConsumptionCountAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.part_cost_layer_consumption WHERE part_id = @p", ("p", part));

    public static Task<long> LayerCountAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.part_cost_layer WHERE part_id = @p", ("p", part));

    /// <summary>The ledger row's cost and method: "unit_cost|costing_method" ("null" for either).</summary>
    public static Task<string> RowCostAsync(TestDatabase fx, Guid org, Guid transaction) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(unit_cost_usd::text, 'null') || '|' || coalesce(costing_method, 'null') FROM app.stock_transaction WHERE id = @t", ("t", transaction)));

    /// <summary>The part_cost FIFO fields: "uncovered|last_layer_cost|average" ("null" when absent).</summary>
    public static Task<string> PartCostAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT uncovered_qty::text || '|' || coalesce(last_layer_unit_cost_usd::text, 'null') || '|' || coalesce(average_unit_cost_usd::text, 'null') FROM app.part_cost WHERE part_id = @p",
            ("p", part)));

    public static Task<string?> ValuationAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c,
            "SELECT coalesce(method, 'null') || '|' || coalesce(valuation_unit_cost_usd::text, 'null') || '|' || coalesce(open_qty::text, 'null') FROM app.part_valuation WHERE part_id = @p",
            ("p", part)));

    /// <summary>
    /// Spec 4.6 invariant (RC5), H5: open layer remaining MINUS part_cost.uncovered_qty = on hand of every bin + the open in-transit quantity
    /// (shipped minus received of lines of transfers in transit). The spec text says "layers + uncovered"; with uncovered = 0 (every case but an
    /// override shortfall) both read the same, and in the shortfall case (layers 0, uncovered 2, on hand -2) only the minus form balances, so the
    /// minus form is asserted (QA ruling, reported). A failure message shows both sides.
    /// </summary>
    public static async Task AssertInvariantAsync(TestDatabase fx, Guid org, Guid part, string step)
    {
        var sides = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT ((SELECT coalesce(sum(remaining_qty), 0) FROM app.part_cost_layer WHERE part_id = @p AND state = 'open')
                   - (SELECT coalesce(max(uncovered_qty), 0) FROM app.part_cost WHERE part_id = @p))::text
                || '|' ||
                   ((SELECT coalesce(sum(on_hand), 0) FROM app.stock_balance WHERE part_id = @p)
                   + (SELECT coalesce(sum(l.quantity_shipped - coalesce(l.quantity_received, 0)), 0)
                      FROM app.stock_transfer_line l JOIN app.stock_transfer t ON t.org_id = l.org_id AND t.id = l.transfer_id
                      WHERE l.part_id = @p AND l.removed_at IS NULL AND t.state = 'in_transit'))::text
            """, ("p", part)));
        var parts = sides.Split('|');
        Assert.True(decimal.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) == decimal.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
            $"{step}: open layers - uncovered ({parts[0]}) equal on hand + in transit ({parts[1]})");
    }

    /// <summary>The issue row of a work order part line (the newest when several).</summary>
    public static Task<Guid> IssueRowAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_transaction WHERE source_type = 'work_order_part_line' AND source_id = @l AND kind = 'issue' ORDER BY recorded_at DESC, id DESC LIMIT 1", ("l", line)));

    public static Task<Guid> LatestRowAsync(TestDatabase fx, Guid org, Guid part, string kind) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_transaction WHERE part_id = @p AND kind = @k ORDER BY recorded_at DESC, id DESC LIMIT 1", ("p", part), ("k", kind)));

    /// <summary>A content hash (md5 of the ordered jsonb rows) of <paramref name="sql"/> as ww_app: a byte-identical check for "nothing posted changes".</summary>
    public static Task<string> HashAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce(md5(string_agg(x::text, '|' ORDER BY x::text)), 'empty') FROM ({sql}) AS q(x)", p));

    /// <summary>A post with a reason code: scrap of <paramref name="qty"/> from <paramref name="bin"/> (201); returns the row id.</summary>
    public static async Task<Guid> ScrapOkAsync(TestDatabase fx, Ctx x, Guid part, Guid bin, decimal qty) =>
        TxId(await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, qty, x.Each, await ReasonAsync(fx, x.Org))), HttpStatusCode.Created, $"scrap {qty}"));

    public static async Task<Guid> AdjustOkAsync(TestDatabase fx, Ctx x, Guid part, Guid bin, decimal qty) =>
        TxId(await StatusAsync(await AdjustAsync(x.Admin, AdjustBody(part, bin, qty, x.Each, await ReasonAsync(fx, x.Org))), HttpStatusCode.Created, $"adjust {qty}"));

    /// <summary>An issue of <paramref name="qty"/> to a work order line (2xx); returns the issue row id.</summary>
    public static async Task<Guid> IssueOkAsync(TestDatabase fx, Wo w, Guid wo, Guid line, Guid bin, decimal qty, string? op = null)
    {
        await OkAsync(await IssueAsync(w.Admin, wo, line, bin, qty, op), $"issue {qty}");
        return await IssueRowAsync(fx, w.Org, line);
    }

    /// <summary>Runs <paramref name="sql"/> as ww_app in <paramref name="org"/> inside a savepoint (Run 9 R9Calc.TryAsync); returns the error or null.</summary>
    public static Task<PostgresException?> TryAsAppAsync(TestDatabase fx, Guid org, string sql, params (string, object?)[] args) =>
        fx.AsAppAsync(org, c => Run9.R9Calc.TryAsync(c, sql, args));
}
