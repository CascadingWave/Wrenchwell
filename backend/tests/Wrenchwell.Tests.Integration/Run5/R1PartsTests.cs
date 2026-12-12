using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-01 (part catalogue: create, duplicate, frozen after first transaction, conversions, supplier numbers, retire/reactivate)
/// and INV-07-AC5/AC6 (criticality override) through the API, plus INV-10-AC10 (no cost leak without work_orders.view_costs).
/// Contract r1_design.md section 4 governs the codes where the requirement text differs (QA note): part_number_frozen_by_history /
/// unit_frozen_by_history (INV-01-AC4 says part_frozen), part_number_taken (INV-01-AC2). Red until the Inventory module exists.
/// </summary>
public sealed class R1PartsTests(TestDatabase fx)
{
    private Task<Ctx> CtxAsync() => Inv.CtxAsync(fx, "parts");

    private async Task<Guid> StockedBinAsync(Ctx x)
    {
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        return main;
    }

    [Fact] // INV-01-AC1: a part saved with number, description, manufacturer, base unit and shelf life is Active with a UUIDv7 id in the org, listed, and inventory.part.created is audited with the actor
    public async Task INV01_AC1_GivenAdmin_WhenPartCreated_ThenActiveUuidV7ListedAndAudited()
    {
        var x = await CtxAsync();
        var seq = await MaxSeqAsync(fx, x.Org);
        var number = Unique("BRG-6204");

        var view = await PartOkAsync(x.Admin, PartBody(x.Each, number, shelfLifeDays: 365));

        var id = Id(view);
        Assert.True(IsUuidV7(id), $"the id is UUIDv7: {id}");
        Assert.Equal("active", (string?)view["status"]);
        Assert.Equal(number, (string?)view["partNumber"]);
        Assert.Equal(x.Org, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT org_id FROM app.part WHERE id = @p", ("p", id))));
        Assert.Contains(await ListAsync(x.Admin, $"{Parts}?q={Uri.EscapeDataString(number)}"), r => Id(r) == id);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, PartCreated, seq));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND seq > @s AND actor_id = @u",
            ("a", PartCreated), ("s", seq), ("u", x.O.Org.AdminId)));
    }

    [Fact] // INV-01-AC2: " brg-6204 " (case and spaces differ) is refused 422 part_number_taken and nothing is created; a retired part's number may be used again
    public async Task INV01_AC2_GivenLivePart_WhenSameNumberDifferentCase_ThenRefused_AndRetiredNumberReusable()
    {
        var x = await CtxAsync();
        var number = Unique("BRG-6204");
        var first = Id(await PartOkAsync(x.Admin, PartBody(x.Each, number)));
        const string count = "SELECT count(*) FROM app.part WHERE lower(btrim(part_number)) = lower(@n)";
        Assert.Equal(1L, await fx.CountAsync(x.Org, count, ("n", number)));

        await RefusedAsync(await CreatePartAsync(x.Admin, PartBody(x.Each, $" {number.ToLowerInvariant()} ")), 422, "part_number_taken", "duplicate number");
        Assert.Equal(1L, await fx.CountAsync(x.Org, count, ("n", number)));

        await OkAsync(await TransitionAsync(x.Admin, first, "retire"), "retire");
        var again = await PartOkAsync(x.Admin, PartBody(x.Each, number));
        Assert.NotEqual(first, Id(again));
    }

    [Fact] // INV-01-AC2 control: the same number in another organization is accepted (unique per organization only)
    public async Task INV01_AC2_GivenNumberInOtherOrg_WhenCreated_ThenAccepted()
    {
        var x = await CtxAsync();
        var y = await Inv.CtxAsync(fx, "parts-other");
        var number = Unique("BRG-6204");
        await PartOkAsync(x.Admin, PartBody(x.Each, number));
        await PartOkAsync(y.Admin, PartBody(y.Each, number));
    }

    [Fact] // INV-01-AC4: before any transaction a number and base-unit edit succeeds and is audited; after the first transaction both are refused 409 and nothing changes
    public async Task INV01_AC4_GivenFirstTransaction_WhenNumberOrBaseUnitEdited_ThenRefused409_AndBeforeItSucceeds()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var bin = await StockedBinAsync(x);

        var seq = await MaxSeqAsync(fx, x.Org);
        var renamed = Unique("BRG-6205");
        await OkAsync(await EditPartAsync(x.Admin, part, b => { b["partNumber"] = renamed; b["baseUnitId"] = x.Lb; }), "edit before history");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, PartUpdated, seq));
        await OkAsync(await EditPartAsync(x.Admin, part, b => b["baseUnitId"] = x.Each), "unit back before history");

        await ReceiveOkAsync(x.Admin, part, bin, 1m, x.Each);
        Assert.NotNull(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime?>(c, "SELECT first_transaction_at FROM app.part WHERE id = @p", ("p", part))));

        await RefusedAsync(await EditPartAsync(x.Admin, part, b => b["partNumber"] = Unique("BRG-6206")), 409, "part_number_frozen_by_history", "number after history");
        await RefusedAsync(await EditPartAsync(x.Admin, part, b => b["baseUnitId"] = x.Lb), 409, "unit_frozen_by_history", "unit after history");
        var v = await GetPartAsync(x.Admin, part);
        Assert.Equal(renamed, (string?)v["partNumber"]);
        Assert.Equal(x.Each.ToString(), (string?)v["baseUnitId"]);

        // a description edit is still allowed after history
        await OkAsync(await EditPartAsync(x.Admin, part, b => b["description"] = "Bearing 6205, sealed (synthetic)"), "description after history");
    }

    [Fact] // INV-01-AC4 floor: the database refuses a number change once first_transaction_at is set (tg_part_frozen_after_first_txn, WW001) even for ww_app
    public async Task INV01_AC4_GivenFrozenPart_WhenNumberChangedInDatabase_ThenWW001()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, await StockedBinAsync(x), 1m, x.Each);

        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.part SET part_number = 'PROBE-1', row_version = row_version + 1 WHERE id = @p", ("p", part)));
        Assert.Equal("WW001", ex.SqlState);
    }

    [Fact] // INV-01-AC5: a case = 12 each conversion: receiving 1 case posts 12 base units, 2 case 24; inventory.conversion.added is audited
    public async Task INV01_AC5_GivenCaseOfTwelve_WhenReceivedInCases_ThenTwelveBaseUnitsPerCase()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var bin = await StockedBinAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await StatusAsync(await ConversionAsync(x.Admin, part, x.Case, 12.000000m), HttpStatusCode.Created, "add conversion");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ConversionAdded, seq));

        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 1m, x.Case)), HttpStatusCode.Created, "receive 1 case");
        Assert.Equal(12m, await OnHandAsync(fx, x.Org, part, bin));
        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 2m, x.Case)), HttpStatusCode.Created, "receive 2 case");
        Assert.Equal(36m, await OnHandAsync(fx, x.Org, part, bin));

        Assert.Equal(["1.0000|12.0000", "2.0000|24.0000"], await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT entered_quantity::text || '|' || quantity_base::text FROM app.stock_transaction WHERE part_id = @p ORDER BY recorded_at, id", ("p", part))));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND entered_unit_id = @u", ("p", part), ("u", x.Case)));
    }

    [Fact] // INV-01-AC5 / contract 4: a factor of 0 is refused 422 factor_not_positive; a conversion to the base unit itself 422 conversion_same_as_base; a used conversion cannot be retired (409 conversion_in_use)
    public async Task INV01_AC5_GivenBadConversions_WhenAdded_ThenRefused_AndUsedConversionNotRetired()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);

        await RefusedAsync(await ConversionAsync(x.Admin, part, x.Case, 0m), 422, "factor_not_positive", "factor 0");
        await RefusedAsync(await ConversionAsync(x.Admin, part, x.Case, -12m), 422, "factor_not_positive", "factor negative");
        await RefusedAsync(await ConversionAsync(x.Admin, part, x.Each, 1m), 422, "conversion_same_as_base", "base unit");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_uom_conversion WHERE part_id = @p", ("p", part)));

        var conv = Id(await StatusAsync(await ConversionAsync(x.Admin, part, x.Case, 12m), HttpStatusCode.Created, "add conversion"));
        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, await StockedBinAsync(x), 1m, x.Case)), HttpStatusCode.Created, "receive in case");
        await RefusedAsync(await x.Admin.PostAsync($"{Parts}/{part}/conversions/{conv}/retire", new { reason = "Supplier changed pack (QA)" }), 409, "conversion_in_use", "retire used");

        // floor: the factor of a conversion is immutable (WW001)
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.part_uom_conversion SET factor_to_base = 24 WHERE id = @c", ("c", conv)));
        Assert.Equal("WW001", ex.SqlState);
    }

    [Fact] // INV-01-AC6: a quantity with more decimals than the base unit's scale (each, scale 0) is refused with 422, not rounded, and nothing is posted
    public async Task INV01_AC6_GivenInexactQuantity_WhenReceived_ThenRefused422AndNothingPosted()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var bin = await StockedBinAsync(x);

        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 0.5m, x.Each)), (HttpStatusCode)422, "half an each");
        await StatusAsync(await ConversionAsync(x.Admin, part, x.Case, 0.5m), HttpStatusCode.Created, "half-each pack");
        await RefusedAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 1m, x.Case)), 422, "conversion_not_exact", "1 pack = 0.5 each");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-01-AC3: two supplier part numbers are added and one retired; a duplicate number for the same supplier is refused; inventory.part.updated records the changes
    public async Task INV01_AC3_GivenPart_WhenSupplierNumbersAddedAndRemoved_ThenDuplicateRefusedAndAudited()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        var s1 = Id(await OkAsync(await x.Admin.PostAsync($"{Parts}/{part}/supplier-numbers", new { supplierName = "Acme Bearings", supplierPartNumber = "AC-6204", note = (string?)null }), "supplier 1"));
        await OkAsync(await x.Admin.PostAsync($"{Parts}/{part}/supplier-numbers", new { supplierName = "Bolt Supply", supplierPartNumber = "BS-77", note = (string?)null }), "supplier 2");
        var dup = await x.Admin.PostAsync($"{Parts}/{part}/supplier-numbers", new { supplierName = "acme bearings", supplierPartNumber = "ac-6204", note = (string?)null });
        Assert.True(dup.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"duplicate supplier number refused: {(int)dup.StatusCode} {await dup.Content.ReadAsStringAsync()}");
        await OkAsync(await x.Admin.PostAsync($"{Parts}/{part}/supplier-numbers/{s1}/retire", new { reason = "Supplier dropped (QA)" }), "retire supplier 1");

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_supplier_number WHERE part_id = @p AND retired_at IS NULL", ("p", part)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_supplier_number WHERE part_id = @p", ("p", part)));
        Assert.True(await AuditSinceAsync(fx, x.Org, PartUpdated, seq) >= 3, "each supplier number change audits inventory.part.updated");

        // INV-01-AC9: a supplier part number finds the part in the list search
        Assert.Contains(await ListAsync(x.Admin, $"{Parts}?q=BS-77"), r => Id(r) == part);
    }

    [Fact] // INV-01-AC7: an Active part with no stock is retired and reactivated; both audited; the row stays (no delete)
    public async Task INV01_AC7_GivenPartWithoutStock_WhenRetiredAndReactivated_ThenAuditedAndRowKept()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await TransitionAsync(x.Admin, part, "retire"), "retire");
        Assert.Equal("retired", await PartStatusAsync(fx, x.Org, part));
        Assert.Equal("retired", (string?)(await GetPartAsync(x.Admin, part))["status"]);
        await OkAsync(await TransitionAsync(x.Admin, part, "reactivate"), "reactivate");
        Assert.Equal("active", await PartStatusAsync(fx, x.Org, part));

        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, PartRetired, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, PartReactivated, seq));
        await RefusedAsync(await TransitionAsync(x.Admin, part, "reactivate"), 409, "part_invalid_transition", "reactivate an active part");
    }

    [Fact] // INV-01-AC7: a Retired part cannot be received
    public async Task INV01_AC7_GivenRetiredPart_WhenReceived_ThenRefusedAndNothingPosted()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var bin = await StockedBinAsync(x);
        await OkAsync(await TransitionAsync(x.Admin, part, "retire"), "retire");

        var res = await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 1m, x.Each));
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"receive of a retired part refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-01-AC8: a part with 3 on hand is not retired: 409 part_has_stock listing the bin and quantity, and it stays Active
    public async Task INV01_AC8_GivenStock_WhenRetired_ThenRefused409PartHasStock()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var bin = await StockedBinAsync(x);
        await ReceiveOkAsync(x.Admin, part, bin, 3m, x.Each);

        var body = await RefusedAsync(await TransitionAsync(x.Admin, part, "retire"), 409, "part_has_stock", "retire with stock");
        Assert.Contains(bin.ToString(), body.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("active", await PartStatusAsync(fx, x.Org, part));
    }

    [Fact] // INV-07-AC5/AC6: an override without (or with a whitespace) reason is refused 422 criticality_reason_required; with a reason the effective value is the override, derived kept beside it, audited
    public async Task INV07_AC5_AC6_GivenOverride_WhenReasonMissingThenGiven_ThenRefusedThenStoredAndAudited()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await RefusedAsync(await x.Admin.PostAsync($"{Parts}/{part}/criticality", new { @override = "A", reason = "   " }), 422, "criticality_reason_required", "whitespace reason");
        await RefusedAsync(await x.Admin.PostAsync($"{Parts}/{part}/criticality", new { @override = "A", reason = (string?)null }), 422, "criticality_reason_required", "no reason");
        Assert.Null(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string?>(c, "SELECT criticality_override FROM app.part WHERE id = @p", ("p", part))));

        await OkAsync(await x.Admin.PostAsync($"{Parts}/{part}/criticality", new { @override = "A", reason = "single supplier, long lead" }), "override");
        var v = await GetPartAsync(x.Admin, part);
        Assert.Equal("A", (string?)v["criticality"]);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CriticalityOverridden, seq));
        Assert.Contains("single supplier, long lead", await AuditTextSinceAsync(fx, x.Org, CriticalityOverridden, seq), StringComparison.Ordinal);
    }

    [Fact] // INV-10-AC10 / contract 4: averageUnitCostUsd is present for a caller with work_orders.view_costs and ABSENT (not null) for the Storeroom role
    public async Task INV10_AC10_GivenNoViewCosts_WhenPartRead_ThenCostPropertyAbsent()
    {
        var x = await CtxAsync();
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, await StockedBinAsync(x), 12m, x.Each, 2.5m);
        var store = await x.StoreroomAAsync(fx);

        Assert.True((await GetPartAsync(x.Admin, part)).ContainsKey("averageUnitCostUsd"), "the administrator sees the cost");
        var plain = await GetPartAsync(store.Client, part);
        Assert.DoesNotContain(AllKeys(plain), k => k.Contains("cost", StringComparison.OrdinalIgnoreCase));
        var row = (await ListAsync(store.Client, $"{Parts}?q={Uri.EscapeDataString((string)plain["partNumber"]!)}")).Single(r => Id(r) == part);
        Assert.DoesNotContain(AllKeys(row), k => k.Contains("cost", StringComparison.OrdinalIgnoreCase));
        var ledger = await store.Client.GetAsync($"{Transactions}?partId={part}");
        var ledgerText = await ledger.Content.ReadAsStringAsync();
        Assert.True(ledger.StatusCode == HttpStatusCode.OK, $"ledger: {(int)ledger.StatusCode} {ledgerText}");
        Assert.NotEmpty(Items(JsonNode.Parse(ledgerText))); // detector control: the row is there
        Assert.DoesNotContain(AllKeys(JsonNode.Parse(ledgerText)), k => k.Contains("cost", StringComparison.OrdinalIgnoreCase));
        var adminLedger = await ListAsync(x.Admin, $"{Transactions}?partId={part}");
        Assert.Contains(adminLedger, r => r.ContainsKey("unitCostUsd"));
    }

    [Fact] // CO-1-AC3 / INV-01: a Technician (inventory.view only) cannot create or edit a part (403, nothing created); another organization's part answers 404 like a missing one
    public async Task CO1_AC3_GivenTechnicianAndOtherOrg_WhenWritingOrReading_Then403And404SameBody()
    {
        var x = await CtxAsync();
        var y = await Inv.CtxAsync(fx, "parts-other");
        var tech = await x.TechnicianAsync(fx);
        var number = Unique("TEC");

        await StatusAsync(await CreatePartAsync(tech.Client, PartBody(x.Each, number)), HttpStatusCode.Forbidden, "technician create");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part WHERE part_number = @n", ("n", number)));

        var foreign = await PartAsync(y);
        var other = await NotFoundBodyAsync(await x.Admin.GetAsync($"{Parts}/{foreign}"), "other org part");
        var missing = await NotFoundBodyAsync(await x.Admin.GetAsync($"{Parts}/{Guid.CreateVersion7()}"), "missing part");
        Assert.Equal(missing, other);
    }
}
