using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-46 (validation hook at part receipt and issue: warn with a required reason; never a hard stop; SAF-46a/b) and AM-18-AC3 (the
/// food-grade attribute is a plain part field, evaluated only where the pack is on; RS-19), red first. Contract: R6Support.cs T1, T7. test_pack is
/// on at South (the Baton Rouge plant); the fixture flag food_contact applies to assets and storerooms (the R4 location_pack_flag table, verified on
/// disk: stock_location_id target). Isolation (AC5) is in Run9R6IsolationTests. Synthetic data only.
/// </summary>
public sealed class R6PartCheckTests(TestDatabase fx)
{
    private sealed record P(R9Calc.Ctx X, Inv.Ctx I, Guid Oil, Guid OilFg, AssetRef F3, Guid Room, Guid Bin, Guid Check);

    private async Task<P> SetupAsync(string key, string[]? events = null, string appliesTo = "asset")
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r6p-" + key);
        Now = Mar(1, 8);
        var inv = await InvAsync(x);
        var oil = await PartAsync(x.AdminA, inv.Lb, "Gear oil 220", false);
        var fg = await PartAsync(x.AdminA, inv.Lb, "Gear oil 220 FG", true);
        var (room, bin) = await Inv.StoreroomAsync(fx, inv, x.South);
        await Inv.ReceiveOkAsync(x.AdminA, oil, bin, 10m, inv.Lb, 4.5m);
        await Inv.ReceiveOkAsync(x.AdminA, fg, bin, 10m, inv.Lb, 6.5m);
        var f3 = await AssetAsync(fx, x, x.South, "Filler F-3", "F-3");
        await FlagAssetAsync(x.AdminA, f3.Id);
        var check = await CheckOkAsync(x.AdminA, CheckBody(appliesTo, events ?? ["issue"]));
        return new P(x, inv, oil, fg, f3, room, bin, check);
    }

    private async Task<(Guid Wo, Guid Line)> LineAsync(P p, Guid part, decimal qty = 2m)
    {
        var wo = await OrderOnAsync(fx, p.X, [p.F3]);
        await StartAsync(p.X.AdminA, wo);
        return (wo, await Inv.CatalogueLineAsync(p.X.AdminA, wo, part, qty, p.Room));
    }

    [Fact] // PEN-46-AC1: issuing 2 litres of non-food-grade Gear oil 220 to F-3 (food_contact) without a reason is 422 warning_reason_required with the check's message and no movement; with the reason it succeeds, one warning row with the reason and actor, inventory.partcheck.warned; the food-grade part warns nothing
    public async Task PEN46_AC1_GivenNonFoodGradeToFlaggedAsset_WhenIssued_ThenReasonRequiredThenWarnedOnce()
    {
        var p = await SetupAsync("ac1");
        var (wo, line) = await LineAsync(p, p.Oil);
        var before = await MovementsAsync(fx, p.X.Org, p.Oil);
        Now = Mar(10, 3);
        var refused = await R9Calc.RefusedAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, null), 422, WarningReasonRequired, "This part is not food grade", "issue without a reason");
        Assert.Contains(p.Check.ToString(), refused, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await MovementsAsync(fx, p.X.Org, p.Oil));
        await R9Calc.RefusedAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "ok"), 422, WarningReasonRequired, null, "a reason under 3 characters");

        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "food-grade oil out of stock, line down, supervisor informed"), "issue with a reason");
        Assert.Equal(before + 1, await MovementsAsync(fx, p.X.Org, p.Oil));
        Assert.Equal(1L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
        Assert.Equal("food-grade oil out of stock, line down, supervisor informed", await fx.AsAppAsync(p.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT reason FROM app.part_check_warning WHERE part_id = @p", ("p", p.Oil))));
        Assert.Equal(p.X.AdminAId, await fx.AsAppAsync(p.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT acknowledged_by FROM app.part_check_warning WHERE part_id = @p", ("p", p.Oil))));
        Assert.Equal(1L, await AuditNamingAsync(fx, p.X.Org, PartCheckWarned, p.Oil));

        var (wo2, line2) = await LineAsync(p, p.OilFg);
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo2, line2, p.Bin, 2m, null), "food-grade part: no warning");
        Assert.Equal(0L, await WarningRowsAsync(fx, p.X.Org, p.OilFg));
    }

    [Fact] // PEN-46-AC2: a stock receive of Lubricant X (food_grade null) into the flagged Packaging store without a reason is 422 with "Food-grade is not recorded ..." and stores nothing; with the reason it stores the receipt and the warning row
    public async Task PEN46_AC2_GivenUnknownFoodGrade_WhenStockReceivedIntoFlaggedStoreroom_ThenWarnedAsNotFoodGrade()
    {
        var p = await SetupAsync("ac2", ["receipt"], "storeroom");
        var (pack, packBin) = await Inv.StoreroomAsync(fx, p.I, p.X.South);
        await FlagStoreroomAsync(p.X.AdminA, pack);
        var lub = await PartAsync(p.X.AdminA, p.I.Lb, "Lubricant X", null);
        Now = Mar(10, 9);
        await R9Calc.RefusedAsync(await StockReceiveAsync(p.X.AdminA, lub, packBin, 12m, p.I.Lb, null), 422, WarningReasonRequired, FoodGradeUnknownText, "receive without a reason");
        Assert.Equal(0L, await MovementsAsync(fx, p.X.Org, lub));
        await R9Calc.OkAsync(await StockReceiveAsync(p.X.AdminA, lub, packBin, 12m, p.I.Lb, "supplier sheet shows food-grade, record not yet updated"), "receive with a reason");
        Assert.Equal(1L, await MovementsAsync(fx, p.X.Org, lub));
        Assert.Equal(1L, await WarningRowsAsync(fx, p.X.Org, lub));
    }

    [Fact] // PEN-46-AC2: a transfer received into the flagged storeroom behaves the same: refused without a reason (nothing received), stored with one
    public async Task PEN46_AC2_GivenTransferIntoFlaggedStoreroom_WhenReceived_ThenReasonRequired()
    {
        var p = await SetupAsync("ac2t", ["receipt"], "storeroom");
        var (pack, packBin) = await Inv.StoreroomAsync(fx, p.I, p.X.South);
        await FlagStoreroomAsync(p.X.AdminA, pack);
        var made = await Inv.CreateTransferOkAsync(p.X.AdminA, p.Room, pack, Inv.TransferLine(p.Oil, p.Bin, packBin, 2m));
        var transfer = R9Calc.Id(made);
        var lineId = R9Calc.Id(R9Calc.Items(made["lines"])[0]);
        await R9Calc.OkAsync(await Inv.ShipAsync(p.X.AdminA, transfer), "ship");
        Now = Mar(10, 9);
        var body = new Dictionary<string, object?>
        {
            ["lines"] = new List<Dictionary<string, object?>> { new() { ["lineId"] = lineId, ["quantityReceived"] = 2m, ["shortfallReasonCodeId"] = null } }, ["warningReason"] = null,
        };
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(p.X.AdminA, $"{Inv.Transfers}/{transfer}/receive", body), 422, WarningReasonRequired, null, "transfer receive without a reason");
        Assert.Equal(0L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
        body["warningReason"] = "only gear oil on hand, packaging line maintenance";
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.X.AdminA, $"{Inv.Transfers}/{transfer}/receive", body), "transfer receive with a reason");
        Assert.Equal(1L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
    }

    [Fact] // PEN-46-AC2: a purchase receipt into the flagged storeroom without a reason is refused and stores no receipt line; with the reason it stores the receipt and a warning
    public async Task PEN46_AC2_GivenPurchaseReceiptIntoFlaggedStoreroom_WhenReceived_ThenReasonRequired()
    {
        var p = await SetupAsync("ac2p", ["receipt"], "storeroom");
        var (pack, packBin) = await Inv.StoreroomAsync(fx, p.I, p.X.South);
        await FlagStoreroomAsync(p.X.AdminA, pack);
        var lub = await PartAsync(p.X.AdminA, p.I.Lb, "Lubricant X", null);
        var chain = await Inv.PoChainAsync(fx, p.I, 12m, 3.25m, lub, (pack, packBin));
        var receiver = await R4P.PersonAsync(fx, p.X, "Rex", [p.X.South], "purchasing.view", "purchasing.receive", "inventory.view"); // a third person (the requester and approvers may not receive: receiver_conflict)
        Now = Mar(10, 9);
        Dictionary<string, object?> Body(string? reason) => new()
        {
            ["packingSlipRef"] = "PS-" + Hex(6), ["note"] = null, ["warningReason"] = reason,
            ["lines"] = new List<Dictionary<string, object?>> { Inv.RcvLine(chain.PoLine, 12m, packBin) },
        };
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(receiver.Client, $"{Inv.PurchaseOrders}/{chain.Po}/receipts", Body(null)), 422, WarningReasonRequired, FoodGradeUnknownText, "PO receipt without a reason");
        Assert.Equal(0L, await Inv.ReceiptCountAsync(fx, p.X.Org, chain.Po));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(receiver.Client, $"{Inv.PurchaseOrders}/{chain.Po}/receipts", Body("supplier sheet shows food-grade, record not yet updated")), "PO receipt with a reason");
        Assert.Equal(1L, await Inv.ReceiptCountAsync(fx, p.X.Org, chain.Po));
        Assert.Equal(1L, await WarningRowsAsync(fx, p.X.Org, lub));
    }

    [Fact] // PEN-46-AC3 / AM-18-AC3: the pack switched off at South, an asset without the flag, and the flag cleared on 2027-03-05: the same issue on 2027-03-10 warns nothing, writes no warning row and behaves as before the hook
    public async Task PEN46_AC3_GivenNoPackNoFlagOrCleared_WhenIssued_ThenNoWarning()
    {
        var p = await SetupAsync("ac3");
        var plain = await AssetAsync(fx, p.X, p.X.South, "Filler F-4", "F-4");
        var wo = await OrderOnAsync(fx, p.X, [plain]);
        await StartAsync(p.X.AdminA, wo);
        var line = await Inv.CatalogueLineAsync(p.X.AdminA, wo, p.Oil, 1m, p.Room);
        Now = Mar(10, 9);
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 1m, null), "no flag: no warning");

        Now = Mar(5, 9);
        await R9Calc.OkAsync(await R4P.AssetFlagClearAsync(p.X.AdminA, p.F3.Id, FoodContact), "clear the flag 2027-03-05");
        var (wo2, line2) = await LineAsync(p, p.Oil, 1m);
        Now = Mar(10, 10);
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo2, line2, p.Bin, 1m, null), "cleared flag: no warning");

        await FlagAssetAsync(p.X.AdminA, p.F3.Id);
        var (wo3, line3) = await LineAsync(p, p.Oil, 1m);
        await R2Pack.SwitchAsync(p.X.AdminA, "off", p.X.South, "Plant leaves the test pack (QA)");
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo3, line3, p.Bin, 1m, null), "pack off: no warning");
        Assert.Equal(0L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
        Assert.Equal(0L, await AuditAsync(fx, p.X.Org, PartCheckWarned));
    }

    [Fact] // PEN-46-AC4: the issue with reason sent twice with the same operation id makes one movement and one warning row; the second answer is the first result
    public async Task PEN46_AC4_GivenRetryWithSameOperation_WhenIssued_ThenOneMovementOneWarning()
    {
        var p = await SetupAsync("ac4");
        var (wo, line) = await LineAsync(p, p.Oil);
        var before = await MovementsAsync(fx, p.X.Org, p.Oil);
        Now = Mar(10, 9);
        const string op = "op-2027-03-10-0042";
        var opId = Guid.CreateVersion7().ToString();
        var first = await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "food-grade oil out of stock, line down, supervisor informed", opId), "first " + op);
        var second = await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "food-grade oil out of stock, line down, supervisor informed", opId), "retry " + op);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(first, second), $"the replay answers the first result (key order ignored): {first.ToJsonString()} vs {second.ToJsonString()}");
        Assert.Equal(before + 1, await MovementsAsync(fx, p.X.Org, p.Oil));
        Assert.Equal(1L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
    }

    [Fact] // PEN-46-AC4: two users issue the last 2 litres at once (each with a reason): the existing stock rules decide (one succeeds, the other is refused) and no warning row is written for the refused issue
    public async Task PEN46_AC4_GivenLastStockConcurrently_WhenIssued_ThenOneRefusedNoWarningForIt()
    {
        var p = await SetupAsync("ac4c");
        var (wo, line) = await LineAsync(p, p.Oil, 9m);
        Now = Mar(10, 9);
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 8m, "food-grade oil out of stock, line down, supervisor informed"), "issue 8 of 10");
        var (woA, lineA) = await LineAsync(p, p.Oil);
        var (woB, lineB) = await LineAsync(p, p.Oil);
        var answers = await Task.WhenAll(
            IssueAsync(p.X.AdminA, woA, lineA, p.Bin, 2m, "line down, supervisor informed (A)"),
            IssueAsync(p.X.AdminB, woB, lineB, p.Bin, 2m, "line down, supervisor informed (B)"));
        Assert.Equal(1, answers.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(2L, await WarningRowsAsync(fx, p.X.Org, p.Oil)); // the 8-litre issue and the one successful 2-litre issue
    }

    [Fact] // PEN-46-AC6: with inventory.partcheck.warned refused neither the movement nor the warning row exists; on success the event carries part, asset, check and reason
    public async Task PEN46_AC6_GivenAuditFailure_WhenIssued_ThenNoMovementNoWarning()
    {
        var p = await SetupAsync("ac6");
        var (wo, line) = await LineAsync(p, p.Oil);
        var before = await MovementsAsync(fx, p.X.Org, p.Oil);
        Now = Mar(10, 9);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, p.X.Org, PartCheckWarned, () => IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "food-grade oil out of stock, line down"));
        Assert.False(failed.IsSuccessStatusCode, $"the issue fails with the audit refused: {(int)failed.StatusCode}");
        Assert.Equal(before, await MovementsAsync(fx, p.X.Org, p.Oil));
        Assert.Equal(0L, await WarningRowsAsync(fx, p.X.Org, p.Oil));
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, "food-grade oil out of stock, line down"), "issue");
        var text = await AuditTextAsync(fx, p.X.Org, PartCheckWarned, p.Oil);
        foreach (var part in new[] { p.F3.Id.ToString(), p.Check.ToString(), "food-grade oil out of stock, line down" }) Assert.Contains(part, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PEN-46 administration: an unknown attribute 422 check_attribute_unknown; an unknown id 404 part_check_not_found; created, updated and retired are audited; a retired check warns no more
    public async Task PEN46_GivenAdministration_WhenSavedAndRetired_ThenValidatedAuditedAndInactive()
    {
        var p = await SetupAsync("adm");
        await R9Calc.RefusedAsync(await CreateCheckAsync(p.X.AdminA, CheckBody("asset", ["issue"], attribute: "halal")), 422, CheckAttributeUnknown, null, "unknown attribute");
        await R9Calc.RefusedAsync(await p.X.AdminA.GetAsync($"{PartChecks}/{Guid.CreateVersion7()}"), 404, PartCheckNotFound, null, "unknown check");
        Assert.Equal(1L, await AuditNamingAsync(fx, p.X.Org, PartCheckCreated, p.Check));
        var rv = (int)(await R9Calc.OkAsync(await p.X.AdminA.GetAsync($"{PartChecks}/{p.Check}"), "GET check"))["rowVersion"]!;
        var put = new Dictionary<string, object?>(CheckBody("asset", ["issue"], "Gear oil is not food grade; the filler is food-contact.")) { ["rowVersion"] = rv };
        await R9Calc.OkAsync(await p.X.AdminA.PutAsync($"{PartChecks}/{p.Check}", put), "update the message");
        Assert.Equal(1L, await AuditNamingAsync(fx, p.X.Org, PartCheckUpdated, p.Check));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.X.AdminA, $"{PartChecks}/{p.Check}/retire", new { reason = "Pack content replaced (QA)" }), "retire");
        Assert.Equal(1L, await AuditNamingAsync(fx, p.X.Org, PartCheckRetired, p.Check));
        var (wo, line) = await LineAsync(p, p.Oil);
        Now = Mar(10, 9);
        await R9Calc.OkAsync(await IssueAsync(p.X.AdminA, wo, line, p.Bin, 2m, null), "a retired check warns nothing");
    }

    // Run 15 R5 (disclosed amendment, F1617): food_grade is a protected attribute: a CHANGED value through the part editor (PUT /parts/{id}) is
    // 422 food_grade_protected with the pack on and with it off (nothing stored, one inventory.part.foodgrade_refused row each); the dedicated
    // route POST /parts/{id}/food-grade (a person, a reason, the row version) changes it in either case, audited inventory.part.foodgrade_changed.
    // The new expectations mirror Run15R5PartTests.F1617_AM18_AC3.
    [Fact] // AM-18-AC3 / RS-19 as amended by F1617
    public async Task AM18_AC3_GivenPartEditor_WhenFoodGradeSet_ThenStoredRegardlessOfPack()
    {
        var p = await SetupAsync("am18");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(p.X.AdminA, p.Oil, b => b["foodGrade"] = true), 422, "food_grade_protected", null, "PUT with the pack on");
        await R2Pack.SwitchAsync(p.X.AdminA, "off", p.X.South, "Plant leaves the test pack (QA)");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(p.X.AdminA, p.Oil, b => b["foodGrade"] = true), 422, "food_grade_protected", null, "PUT with the pack off");
        Assert.False(await fx.AsAppAsync(p.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT food_grade FROM app.part WHERE id = @p", ("p", p.Oil))));
        Assert.Equal(2L, await AuditNamingAsync(fx, p.X.Org, "inventory.part.foodgrade_refused", p.Oil));
        var rv = (int)(await Inv.GetPartAsync(p.X.AdminA, p.Oil))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.X.AdminA, $"/api/v1/parts/{p.Oil}/food-grade",
            new Dictionary<string, object?> { ["value"] = true, ["reason"] = "Supplier sheet reviewed (QA)", ["rowVersion"] = rv }), "the dedicated route with the pack off");
        Assert.True((bool?)(await Inv.GetPartAsync(p.X.AdminA, p.Oil))["foodGrade"]);
        Assert.Equal(1L, await AuditNamingAsync(fx, p.X.Org, "inventory.part.foodgrade_changed", p.Oil));
    }
}
