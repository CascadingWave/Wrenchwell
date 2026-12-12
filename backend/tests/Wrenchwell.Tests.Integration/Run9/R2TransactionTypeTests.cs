using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2 (QA, red first): PEN-18 pack transaction types over the existing ledger (AC1 to AC3, AC5, AC6; AC4 isolation lives in
/// Run9AttributesIsolationTests) and AM-17-AC1, plus the reversal-remaining arithmetic with decimals. Mutable-clock host (R9Clk K1); stock
/// set up with the Run 5 Inv helpers on the R9 organization. Synthetic data. QA readings (stated):
/// T1. SPEC-ACCURACY FINDING: there is no generic issue route today (issues go through work-order part lines, POST
///     /work-orders/{id}/part-lines/{lineId}/issue); the spec says the "existing receive, issue, return, scrap and adjust movement routes" accept
///     packTypeCode. QA reads the typed issue as POST /inventory/stock/issue (inventory.issue, X-Client-Operation-Id, the StockMoveRequest
///     fields plus packTypeCode and assetId; quantity signed as stored, issue negative). The existing receive and adjust routes gain the same
///     two fields. The Developer confirms or rules the route at Gate 3/4.
/// T2. A posting answers 2xx with the transaction (Inv.TxId: body.transaction.id or body.id); the ledger row carries pack_transaction_type_id,
///     asset_id, actor_kind human; a reversal is POST /inventory/transactions/{id}/reverse (existing route).
/// T3. The "AI actor" of AC3(d) is a service-account API key holding inventory.issue on the mutable-clock host (no AI actor can post through
///     the API; a machine actor is the non-human actor the product can produce, D30).
/// </summary>
public sealed class R2TransactionTypeTests(TestDatabase fx)
{
    private const string Op1 = "0192f0bb-2222-7000-8000-000000000002";

    internal sealed record Stock(R9Calc.Ctx X, Guid Lb, Guid Part, Guid Room, Guid Bin, Guid Appliance, ApiClient Keeper);

    /// <summary>Org with test_pack on, bin CYL-22 at South holding "40.0000" lb of R-410A, appliance RTU-3 at South, a South storekeeper.</summary>
    internal static async Task<Stock> StockAsync(TestDatabase fx, string key, bool packOn = true)
    {
        var x = await OrgAsync(fx, key, packOn);
        R9Clk.Now = R9Clk.Utc(2027, 3, 1, 16);
        var lb = await Inv.UnitAsync(x.AdminA, "Pound (QA R2)", "weight", 4);
        var part = Inv.Id(await Inv.PartOkAsync(x.AdminA, Inv.PartBody(lb, description: "R-410A refrigerant (synthetic)")));
        var room = Inv.Id(await Inv.StatusAsync(await Inv.CreateStoreroomAsync(x.AdminA, x.South, name: "Cylinder store (QA)"), HttpStatusCode.Created, "storeroom"));
        var bin = Inv.Id(await Inv.StatusAsync(await Inv.CreateBinAsync(x.AdminA, room, "CYL-22"), HttpStatusCode.Created, "bin CYL-22"));
        await Inv.StatusAsync(await Inv.ReceiveAsync(x.AdminA, Inv.ReceiveBody(part, bin, 40.0000m, lb)), HttpStatusCode.Created, "receive 40 lb");
        var appliance = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        var keeper = await R9Clk.UserAsync(fx, x, BaselineRoles.Storeroom, "keeper", x.South);
        return new Stock(x, lb, part, room, bin, appliance, keeper.Client);
    }

    internal static Dictionary<string, object?> MoveBody(Stock s, decimal quantity, string? packTypeCode, Guid? asset, string? reason = "Topped up after leak repair") => new()
    {
        ["partId"] = s.Part, ["binId"] = s.Bin, ["quantity"] = quantity, ["unitId"] = s.Lb, ["unitCostUsd"] = null, ["expiresOn"] = null, ["reasonCodeId"] = null,
        ["reasonText"] = reason, ["override"] = null, ["packTypeCode"] = packTypeCode, ["assetId"] = asset,
    };

    internal static Task<HttpResponseMessage> IssueAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => Inv.OpPostAsync(c, StockIssue, body, op);

    private static async Task<Guid> PostedAsync(HttpResponseMessage res, string what) => Inv.TxId(await R9Calc.OkAsync(res, what));

    private Task<string> BalanceAsync(Stock s) => Inv.OnHandTextAsync(fx, s.X.Org, s.Part, s.Bin);

    private Task<long> RowsAsync(Stock s) => Inv.LedgerRowsAsync(fx, s.X.Org, s.Part);

    private async Task<Guid> AddToApplianceAsync(Stock s, string quantity = "-4.2500")
    {
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        return await PostedAsync(await IssueAsync(s.Keeper, MoveBody(s, decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture), AddToAppliance, s.Appliance)), "add to appliance");
    }

    private Task<HttpResponseMessage> ReverseAsync(ApiClient c, Guid tx, string reason = "Posted to the wrong appliance") => Inv.ReverseAsync(c, tx, null, reason);

    // ============================================================================ AC1

    [Fact] // PEN-18-AC1: a storekeeper posts "-4.2500" with packTypeCode test_pack_add_to_appliance, asset RTU-3 and a reason on 2027-03-15: one issue row with the type id, the asset and actor human; CYL-22 reads "35.7500"; inventory.stock.packposted audited
    public async Task PEN18_AC1_GivenAddToApplianceType_WhenPosted_ThenTypedIssueRowAndBalance()
    {
        var s = await StockAsync(fx, "p18-ac1");
        var tx = await AddToApplianceAsync(s);
        var row = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c, """
            SELECT t.kind, t.quantity_base::text, t.asset_id::text, t.actor_kind, pt.code FROM app.stock_transaction t
            JOIN app.pack_transaction_type pt ON pt.org_id = t.org_id AND pt.id = t.pack_transaction_type_id WHERE t.id = @t
            """, ("t", tx)));
        Assert.Equal([$"issue|-4.2500|{s.Appliance}|human|{AddToAppliance}"], row);
        Assert.Equal("35.7500", await BalanceAsync(s));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, PackPosted, tx));
        var ledger = await Inv.ListAsync(s.X.AdminA, $"{Inv.Transactions}?partId={s.Part}");
        Assert.Contains(ledger, l => Inv.Id(l) == tx && ((string?)l["packTypeLabel"] == "Add to appliance" || (string?)l["packTypeCode"] == AddToAppliance));
    }

    [Fact] // PEN-18-AC1 (target asset): a typed issue whose type targets an asset and names none is refused 422; nothing posted
    public async Task PEN18_AC1_GivenAssetTargetType_WhenNoAssetNamed_Then422()
    {
        var s = await StockAsync(fx, "p18-ac1n");
        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        await R9Calc.RefusedAsync(await IssueAsync(s.Keeper, MoveBody(s, -4.25m, AddToAppliance, null)), 422, null, null, "typed issue without the appliance");
        Assert.Equal(rows, await RowsAsync(s));
        Assert.Equal("40.0000", await BalanceAsync(s));
    }

    // ============================================================================ AC2 / AM-17-AC1

    [Fact] // PEN-18-AC2 / AM-17-AC1: reversed on 2027-03-16 by a user with inventory.adjust: a new adjust row "4.2500" reversing the original with the same type id, original unchanged, balance "40.0000", inventory.stock.reversed audited; a second reversal is refused with no new row; a direct UPDATE of the first row is refused by the grants
    public async Task PEN18_AC2_GivenTypedPosting_WhenReversed_ThenNewLinkedAdjustRowAndSecondRefused()
    {
        var s = await StockAsync(fx, "p18-ac2");
        var tx = await AddToApplianceAsync(s);
        var original = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", tx)));

        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 16);
        var rev = await PostedAsync(await ReverseAsync(s.X.AdminA, tx), "reverse the add-to-appliance posting");
        var row = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c, """
            SELECT r.kind, r.quantity_base::text, (r.reverses_transaction_id = @t)::text, (r.pack_transaction_type_id = o.pack_transaction_type_id)::text
            FROM app.stock_transaction r JOIN app.stock_transaction o ON o.org_id = r.org_id AND o.id = @t WHERE r.id = @r
            """, ("t", tx), ("r", rev)));
        Assert.Equal(["adjust|4.2500|true|true"], row);
        Assert.Equal(original, await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", tx))));
        Assert.Equal("40.0000", await BalanceAsync(s));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, StockReversed, rev) + await AuditAsync(fx, s.X.Org, StockReversed, tx));

        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 17);
        var again = await ReverseAsync(s.X.AdminA, tx, "Reversing twice by mistake");
        Assert.False(again.IsSuccessStatusCode, $"second reversal refused: {(int)again.StatusCode} {await again.Content.ReadAsStringAsync()}");
        Assert.Equal(rows, await RowsAsync(s));
        Assert.Equal("40.0000", await BalanceAsync(s));

        var ex = await fx.AsAppAsync(s.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.stock_transaction SET quantity_base = -1.0000 WHERE id = @t", ("t", tx)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"UPDATE refused by the grants (42501), got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // reversal-remaining arithmetic (pure-logic contract, decimals): a typed issue of "-0.0001" reversed returns exactly "40.0000"; nothing is left to reverse, so a second reversal is refused (ck_stock_transaction_reversal_remaining or the service's remaining rule)
    public async Task PEN18_ReversalRemaining_GivenSmallestQuantity_WhenReversed_ThenExactAndNothingLeft()
    {
        var s = await StockAsync(fx, "p18-rem");
        var tx = await AddToApplianceAsync(s, "-0.0001");
        Assert.Equal("39.9999", await BalanceAsync(s));
        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 16);
        await R9Calc.OkAsync(await ReverseAsync(s.X.AdminA, tx), "reverse 0.0001");
        Assert.Equal("40.0000", await BalanceAsync(s));
        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 17);
        Assert.False((await ReverseAsync(s.X.AdminA, tx, "Nothing should be left")).IsSuccessStatusCode, "nothing left to reverse");
        Assert.Equal(rows, await RowsAsync(s));
        var left = await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT (o.quantity_base + coalesce(sum(r.quantity_base), 0))::text FROM app.stock_transaction o LEFT JOIN app.stock_transaction r ON r.org_id = o.org_id AND r.reverses_transaction_id = o.id WHERE o.id = @t GROUP BY o.quantity_base",
            ("t", tx)));
        Assert.Equal("0.0000", left);
    }

    // ============================================================================ AC3

    [Fact] // PEN-18-AC3 (a): a recover-from-appliance posting (reversal_allowed false) reversed: 409 reversal_not_allowed with the entry text; no ledger row changes
    public async Task PEN18_AC3a_GivenNonReversibleType_WhenReversed_Then409()
    {
        var s = await StockAsync(fx, "p18-ac3a");
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        var tx = await PostedAsync(await Inv.OpPostAsync(s.X.AdminA, $"{Inv.Stock}/receive", MoveBody(s, 2.0000m, RecoverFromAppliance, s.Appliance, "Recovered before compressor swap")),
            "recover from appliance");
        Assert.Equal("42.0000", await BalanceAsync(s));
        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 16);
        await R9Calc.RefusedAsync(await ReverseAsync(s.X.AdminA, tx), 409, "reversal_not_allowed", "This transaction type cannot be reversed. Post a new transaction instead.", "reverse a recover posting");
        Assert.Equal(rows, await RowsAsync(s));
        Assert.Equal("42.0000", await BalanceAsync(s));
    }

    [Fact] // PEN-18-AC3 (b, c): a typed adjust with no reason is refused 422 (the existing reason rule); an unknown type code is 404 transaction_type_unknown; no ledger row
    public async Task PEN18_AC3bc_GivenNoReasonOrUnknownType_WhenPosted_ThenRefused()
    {
        var s = await StockAsync(fx, "p18-ac3b");
        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        var adjust = MoveBody(s, -1.0000m, ChargeCorrection, null, null);
        await R9Calc.RefusedAsync(await Inv.AdjustAsync(s.X.AdminA, adjust), 422, null, null, "typed adjust without a reason");
        await R9Calc.RefusedAsync(await IssueAsync(s.Keeper, MoveBody(s, -1.0000m, "test_pack_no_such_type", s.Appliance)), 404, "transaction_type_unknown", null, "unknown type code");
        Assert.Equal(rows, await RowsAsync(s));
        Assert.Equal("40.0000", await BalanceAsync(s));
    }

    [Fact] // PEN-18-AC3 (d, T3): a non-human (service-account key with inventory.view and inventory.edit; issue is a person verb) typed posting is refused 403; no row; control: the storekeeper posts
    public async Task PEN18_AC3d_GivenNonHumanActor_WhenPosting_Then403()
    {
        var s = await StockAsync(fx, "p18-ac3d");
        var x = s.X;
        // Run 9 R2 (QA test fix): the identity rule allows a service account only the view, create, edit and export verbs (inventory.issue is a
        // person verb), so the key holds inventory.view and inventory.edit. The issue route gate needs inventory.issue, which no service account
        // can ever hold, so the machine typed posting is refused 403 at the gate (StockService.PackTypeAsync's person rule is the second line).
        var scopes = new[] { "inventory.view", "inventory.edit" };
        var account = Guid.Parse((string)(await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/service-accounts",
            new { name = "Stock gateway " + R9Clk.Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes }), "service account"))["id"]!);
        var key = await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/service-accounts/{account}/keys",
            new { label = "qa key", scopes, expiresOn = DateOnly.FromDateTime(R9Clk.Now.UtcDateTime).AddDays(60) }), "service key");
        var secret = (string?)key["key"] ?? (string?)key["secret"] ?? (string?)key["apiKey"];
        Assert.False(string.IsNullOrEmpty(secret), "the key answer carries the key once");
        using var http = R9Clk.Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", secret!);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        var rows = await RowsAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);

        await R9Calc.RefusedAsync(await http.PostAsJsonAsync(StockIssue, MoveBody(s, -1.0000m, AddToAppliance, s.Appliance)), 403, null, null, "machine typed posting");
        Assert.Equal(rows, await RowsAsync(s));
        await AddToApplianceAsync(s, "-1.0000");
        Assert.Equal("39.0000", await BalanceAsync(s));
    }

    // ============================================================================ AC5: idempotency and concurrency

    [Fact] // PEN-18-AC5: the AC1 posting with X-Client-Operation-Id 0192f0bb-2222-7000-8000-000000000002 sent twice leaves one row (the second call returns it) and one packposted audit
    public async Task PEN18_AC5_GivenSameOperationId_WhenPostedTwice_ThenOneRow()
    {
        var s = await StockAsync(fx, "p18-ac5i");
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        var rows = await RowsAsync(s);
        var first = await PostedAsync(await IssueAsync(s.Keeper, MoveBody(s, -4.2500m, AddToAppliance, s.Appliance), Op1), "first post");
        var second = await PostedAsync(await IssueAsync(s.Keeper, MoveBody(s, -4.2500m, AddToAppliance, s.Appliance), Op1), "replayed post");
        Assert.Equal(first, second);
        Assert.Equal(rows + 1, await RowsAsync(s));
        Assert.Equal("35.7500", await BalanceAsync(s));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, PackPosted));
    }

    [Fact] // PEN-18-AC5: two administrators reverse the same original at the same moment: exactly one succeeds, the other gets the remaining-quantity refusal; the balance is "40.0000", not "44.2500"
    public async Task PEN18_AC5_GivenTwoConcurrentReversals_WhenCommitted_ThenOneWins()
    {
        var s = await StockAsync(fx, "p18-ac5r");
        var tx = await AddToApplianceAsync(s);
        R9Clk.Now = R9Clk.Utc(2027, 3, 16, 16);
        var results = await Task.WhenAll(ReverseAsync(s.X.AdminA, tx), ReverseAsync(s.X.AdminB, tx, "Wrong appliance, second clerk"));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal("40.0000", await BalanceAsync(s));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.stock_transaction WHERE reverses_transaction_id = @t", ("t", tx)));
    }

    // ============================================================================ AC6: built-in kinds untouched

    [Fact] // PEN-18-AC6: an untyped receive "10.0000" and issue "-2.5000" post as before (received audited, no packposted, no type id); a typed issue with a positive "2.5000" is refused by the sign rule and stores nothing
    public async Task PEN18_AC6_GivenBuiltInKinds_WhenPosted_ThenUnchangedAndWrongSignRefused()
    {
        var s = await StockAsync(fx, "p18-ac6");
        R9Clk.Now = R9Clk.Utc(2027, 3, 15, 16);
        var seq = await Inv.MaxSeqAsync(fx, s.X.Org);
        var rec = await PostedAsync(await Inv.ReceiveAsync(s.X.AdminA, Inv.ReceiveBody(s.Part, s.Bin, 10.0000m, s.Lb)), "untyped receive");
        var iss = await PostedAsync(await IssueAsync(s.Keeper, MoveBody(s, -2.5000m, null, null, "Shop use")), "untyped issue");
        Assert.Equal("47.5000", await BalanceAsync(s));
        Assert.Equal(1L, await Inv.AuditSinceAsync(fx, s.X.Org, Inv.Received, seq));
        Assert.Equal(0L, await Inv.AuditSinceAsync(fx, s.X.Org, PackPosted, seq));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.stock_transaction WHERE id IN (@a, @b) AND pack_transaction_type_id IS NOT NULL", ("a", rec), ("b", iss)));

        var rows = await RowsAsync(s);
        var wrong = await IssueAsync(s.Keeper, MoveBody(s, 2.5000m, AddToAppliance, s.Appliance));
        Assert.True((int)wrong.StatusCode is 409 or 422, $"typed issue with a positive quantity refused: {(int)wrong.StatusCode} {await wrong.Content.ReadAsStringAsync()}");
        Assert.Equal(rows, await RowsAsync(s));
        Assert.Equal("47.5000", await BalanceAsync(s));
        Assert.Equal(0L, await Inv.AuditSinceAsync(fx, s.X.Org, PackPosted, seq));
    }

    [Fact] // PEN-18 Design (database backstop): as ww_app a typed issue row with a positive quantity is refused by ck_stock_transaction_sign, and a typed row whose kind differs from the type's base kind is refused by the replaced tg_stock_transaction_check
    public async Task PEN18_AC6_GivenDirectRows_WhenKindOrSignWrong_ThenDatabaseRefuses()
    {
        var s = await StockAsync(fx, "p18-ac6db");
        var tx = await AddToApplianceAsync(s);
        var copy = await RowCopyAsync(fx, s.X.Org, "app", "stock_transaction", o => o["quantity_base"] = 4.25m, "id = @t", ("t", tx));
        var sql = await InsertCopySqlAsync(fx, "app", "stock_transaction");
        var sign = await fx.AsAppAsync(s.X.Org, c => R9Calc.TryAsync(c, sql, ("j", copy)));
        Assert.True(sign is not null, "a positive typed issue row is refused at the database (ck_stock_transaction_sign, or the replaced check trigger first)");
        Assert.True(sign!.ConstraintName == "ck_stock_transaction_sign" || sign.SqlState is "23514" or "P0001" or "WW001", $"refused by the sign rule or the check trigger: {sign.SqlState} {sign.ConstraintName} {sign.MessageText}");
        var asReceive = await RowCopyAsync(fx, s.X.Org, "app", "stock_transaction", o => { o["kind"] = "receive"; o["quantity_base"] = 4.25m; }, "id = @t", ("t", tx));
        var kind = await fx.AsAppAsync(s.X.Org, c => R9Calc.TryAsync(c, sql, ("j", asReceive)));
        Assert.True(kind is not null, "a receive row carrying the issue-based type id is refused (tg_stock_transaction_check)");
    }
}
