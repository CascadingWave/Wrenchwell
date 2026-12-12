using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-12 (negative stock guard, override, override report and export). Contract 4 governs where the requirement text differs (QA
/// note): the rule false answers 409 negative_stock_not_allowed (INV-12-AC4 says override_not_allowed) and a caller without inventory.override
/// answers 409 override_not_permitted (INV-12-AC4 says 403). Settings follow the coordinator's ruling (draft by one administrator, approval by a
/// different one; the drafter's own approval is 403). R1 posts are receive/adjust/scrap (the issue route is R2), so the reducing post here is a
/// scrap. Two organizations: "neg-off" keeps the default rule, "neg-on" has allow_negative_stock true in force. Red until the module exists.
/// </summary>
public sealed class R1NegativeStockTests(TestDatabase fx)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _enabled;

    private Task<Ctx> OffAsync() => CtxAsync(fx, "neg-off");

    /// <summary>The "neg-on" organization with the rule true in force (drafted and approved once per run).</summary>
    private async Task<Ctx> OnAsync()
    {
        var x = await CtxAsync(fx, "neg-on");
        await Gate.WaitAsync();
        try
        {
            if (!_enabled)
            {
                await SetNegativeStockAsync(x, true);
                _enabled = true;
            }
        }
        finally
        {
            Gate.Release();
        }

        return x;
    }

    /// <summary>A custom-role user who may adjust and override (the R1 route that reduces stock is scrap, which needs inventory.adjust).</summary>
    private Task<U> OverriderAsync(Ctx x) => x.RoleUserAsync(fx, "overrider", "inventory.view", "inventory.adjust", "inventory.override");

    private async Task<(Guid Part, Guid Bin, Guid OtherBin, Guid? Reason)> StockAsync(Ctx x, decimal inBin, decimal inOther = 0m)
    {
        var (room, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var other = await BinAsync(x, room);
        var part = await PartAsync(x);
        if (inBin > 0) await ReceiveOkAsync(x.Admin, part, bin, inBin, x.Each);
        if (inOther > 0) await ReceiveOkAsync(x.Admin, part, other, inOther, x.Each);
        return (part, bin, other, await ReasonAsync(fx, x.Org));
    }

    [Fact] // INV-12-AC1/AC2: with the default rule a scrap of 3 or an adjust of -3 against 2 on hand is 409 insufficient_stock with binOnHand 2 and the other bins (otherBins); nothing written, balance 2
    public async Task INV12_AC1_AC2_GivenDefaultRule_WhenReducingBelowZero_Then409WithBinOnHandAndOtherBins()
    {
        var x = await OffAsync();
        var (part, bin, other, reason) = await StockAsync(x, 2m, 4m);

        var body = await RefusedAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, 3m, x.Each, reason)), 409, "insufficient_stock", "scrap 3 of 2");
        Assert.Equal(2m, Num(body, "binOnHand"));
        var others = body["otherBins"] as JsonArray;
        Assert.True(others is not null, $"otherBins listed: {body.ToJsonString()}");
        Assert.Contains(others!.OfType<JsonObject>(), o => (string?)o["binId"] == other.ToString() && Num(o, "onHand") == 4m);

        await RefusedAsync(await AdjustAsync(x.Admin, AdjustBody(part, bin, -3m, x.Each, reason)), 409, "insufficient_stock", "adjust -3 of 2");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(2L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-12-AC4 (rule false): an override-holder's below-zero scrap with the override flag is 409 negative_stock_not_allowed; nothing written
    public async Task INV12_AC4_GivenRuleFalse_WhenOverrideRequested_ThenNegativeStockNotAllowed()
    {
        var x = await OffAsync();
        var (part, bin, _, reason) = await StockAsync(x, 2m);

        await RefusedAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, 3m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true)),
            409, "negative_stock_not_allowed", "override with rule false");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND negative_override", ("p", part)));
    }

    [Fact] // coordinator ruling (3-11 second person): PUT settings is a DRAFT (202, not in force); the drafter's own approval is 403; a second administrator's approval puts it in force; audited drafted then approved
    public async Task Ruling_GivenSettingsDraft_WhenApprovedBySelfThenOther_Then403ThenInForce()
    {
        var x = await CtxAsync(fx, "neg-settings");
        var seq = await MaxSeqAsync(fx, x.Org);

        var draft = await StatusAsync(await x.Admin.PutAsync(Settings, new { allowNegativeStock = true, reason = "Emergency repairs need it (QA)" }), HttpStatusCode.Accepted, "draft");
        Assert.Equal("draft", (string?)draft["status"]);
        var draftId = Guid.Parse((string)draft["draftId"]!);

        var pending = await OkAsync(await x.Admin.GetAsync(Settings), "GET settings");
        Assert.False((bool?)pending["allowNegativeStock"] ?? true, "a draft is not in force");
        Assert.Equal(draftId.ToString(), (string?)pending["pendingDraft"]?["draftId"]);

        // not in force yet: an override is still refused by the rule
        var (part, bin, _, reason) = await StockAsync(x, 2m);
        await RefusedAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, 3m, x.Each, reason, overrideReason: "emergency", withOverride: true)), 409, "negative_stock_not_allowed", "while draft");

        await StatusAsync(await x.Admin.PostAsync($"{Settings}/drafts/{draftId}/approve", new { }), HttpStatusCode.Forbidden, "drafter approves own draft");
        Assert.False((bool?)(await OkAsync(await x.Admin.GetAsync(Settings), "GET settings"))["allowNegativeStock"] ?? true);

        await OkAsync(await x.Admin2.PostAsync($"{Settings}/drafts/{draftId}/approve", new { }), "second administrator approves");
        Assert.True((bool?)(await OkAsync(await x.Admin.GetAsync(Settings), "GET settings"))["allowNegativeStock"] ?? false);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, SettingsDrafted, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, SettingsApproved, seq));
    }

    [Fact] // coordinator ruling / CO-1-AC3: a Storeroom user (no inventory.administer) cannot draft settings (403)
    public async Task Ruling_GivenStoreroomUser_WhenDraftingSettings_Then403()
    {
        var x = await OffAsync();
        var store = await x.StoreroomAAsync(fx);
        await StatusAsync(await store.Client.PutAsync(Settings, new { allowNegativeStock = true, reason = "QA" }), HttpStatusCode.Forbidden, "storeroom drafts");
    }

    [Fact] // INV-12-AC4 (rule true, no permission): the Storeroom role (inventory.adjust, no inventory.override) gets 409 override_not_permitted; nothing written
    public async Task INV12_AC4_GivenRuleTrueWithoutOverridePermission_WhenOverrideRequested_ThenOverrideNotPermitted()
    {
        var x = await OnAsync();
        var store = await x.StoreroomAAsync(fx);
        var (part, bin, _, reason) = await StockAsync(x, 2m);

        await RefusedAsync(await ScrapAsync(store.Client, AdjustBody(part, bin, 3m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true)),
            409, "override_not_permitted", "storeroom override");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, bin));
    }

    [Fact] // INV-12-AC4 (no reason) and AC5: with the rule true and the permission held, an override with an empty reason is 422; a below-zero post WITHOUT the override flag is still 409 insufficient_stock
    public async Task INV12_AC4_AC5_GivenRuleTrueAndPermission_WhenNoReasonOrNoFlag_Then422Or409()
    {
        var x = await OnAsync();
        var who = await OverriderAsync(x);
        var (part, bin, _, reason) = await StockAsync(x, 2m);

        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, reason, overrideReason: "  ", withOverride: true)), (HttpStatusCode)422, "override without reason");
        await RefusedAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, reason)), 409, "insufficient_stock", "no override flag");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-12-AC3/AC8: rule true + inventory.override + reason: the row is written with negative_override, on hand -1, inventory.stock.override audited with the reason, and the row is in the report; the report row cannot be edited (no write route)
    public async Task INV12_AC3_GivenAllConditions_WhenOverridden_ThenNegativeRowAuditAndReport()
    {
        var x = await OnAsync();
        var who = await OverriderAsync(x);
        var (part, bin, _, reason) = await StockAsync(x, 2m);
        var seq = await MaxSeqAsync(fx, x.Org);
        var partNumber = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;

        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true)),
            HttpStatusCode.Created, "override scrap");

        Assert.Equal(-1m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND negative_override AND kind = 'scrap'", ("p", part)));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Override, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Scrapped, seq));
        Assert.Contains("emergency repair, count follows", await AuditTextSinceAsync(fx, x.Org, Override, seq), StringComparison.Ordinal);

        var report = await ListAsync(who.Client, OverrideReport);
        var row = report.SingleOrDefault(r => (string?)r["partNumber"] == partNumber);
        Assert.True(row is not null, "the override is in the report");
        Assert.Equal(-1m, Num(row!, "balanceAfter"));
        Assert.Contains("emergency repair", (string?)row["reason"] ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // INV-12-AC7: the override retried with the same key returns the first result: one row, one override event, one report line
    public async Task INV12_AC7_GivenOverrideRetry_WhenSameKey_ThenOneRowOneEventOneReportLine()
    {
        var x = await OnAsync();
        var who = await OverriderAsync(x);
        var (part, bin, _, reason) = await StockAsync(x, 1m);
        var seq = await MaxSeqAsync(fx, x.Org);
        var op = Guid.NewGuid().ToString();
        var body = AdjustBody(part, bin, 2m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true);
        var partNumber = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;

        await StatusAsync(await ScrapAsync(who.Client, body, op), HttpStatusCode.Created, "first");
        await StatusAsync(await ScrapAsync(who.Client, body, op), HttpStatusCode.Created, "replay");

        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "scrap"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Override, seq));
        Assert.Single(await ListAsync(who.Client, OverrideReport), r => (string?)r["partNumber"] == partNumber);
        Assert.Equal(-1m, await OnHandAsync(fx, x.Org, part, bin));
    }

    [Fact] // INV-12-AC9: the CSV export needs inventory.export (Technician 403); the Auditor gets a UTF-8 CSV with BOM holding the row, and one inventory.export.created event with the filter and row count
    public async Task INV12_AC9_GivenOverrideReport_WhenExported_ThenExportPermissionAndOneAuditWithRowCount()
    {
        var x = await OnAsync();
        var who = await OverriderAsync(x);
        var (part, bin, _, reason) = await StockAsync(x, 0m);
        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 1m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true)),
            HttpStatusCode.Created, "override scrap");
        var partNumber = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;
        var tech = await x.TechnicianAsync(fx);
        var auditor = await x.AuditorAsync(fx);

        var seq = await MaxSeqAsync(fx, x.Org);
        await StatusAsync(await tech.Client.GetAsync($"{OverrideReport}.csv"), HttpStatusCode.Forbidden, "technician export");
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, ExportCreated, seq));

        var res = await auditor.Client.GetAsync($"{OverrideReport}.csv");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"auditor export: {(int)res.StatusCode} {Encoding.UTF8.GetString(bytes)}");
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 with BOM");
        var csv = Encoding.UTF8.GetString(bytes);
        Assert.Contains(partNumber, csv, StringComparison.Ordinal);
        Assert.DoesNotContain("cost", csv.Split('\n')[0], StringComparison.OrdinalIgnoreCase);

        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ExportCreated, seq));
        var audit = await AuditTextSinceAsync(fx, x.Org, ExportCreated, seq);
        Assert.Matches("(?i)row", audit);
        Assert.DoesNotContain(partNumber, audit, StringComparison.Ordinal); // the event carries the count, not the rows
    }

    [Fact] // INV-12-AC8/AC10: a Technician of the org can read the report (inventory.view); a user of another organization never sees the override rows
    public async Task INV12_AC10_GivenOtherOrganization_WhenReportRead_ThenNoRowsOfA()
    {
        var x = await OnAsync();
        var who = await OverriderAsync(x);
        var (part, bin, _, reason) = await StockAsync(x, 0m);
        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 1m, x.Each, reason, overrideReason: "emergency repair, count follows", withOverride: true)),
            HttpStatusCode.Created, "override scrap");
        var partNumber = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;
        var y = await OffAsync();

        Assert.Contains(await ListAsync(x.Admin, OverrideReport), r => (string?)r["partNumber"] == partNumber); // control
        Assert.DoesNotContain(await ListAsync(y.Admin, OverrideReport), r => (string?)r["partNumber"] == partNumber);
    }
}
