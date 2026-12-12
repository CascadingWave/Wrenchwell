using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, reorder (INV-20-AC1-AC5, AC7, AC9, INV-22-AC3; r3_design.md section 4, D15, F-06): suggestions are computed at read time -
/// reorder point = max(min, round_up(demand rate x lead + safety)), suggested = max - position (available + on order + in transit + open
/// requisition lines); reorder off and no max carry reason chips instead of a suggestion. The InventoryReorderJobs sweep (called through the
/// test host's service provider, the Run 4 R3Pm.SweepAsync way, Q21) makes ONE open auto draft per (site, preferred vendor), a second run makes no
/// second draft and leaves a line a person edited as the person left it, never submits, approves or orders, and sends the low-stock notice to
/// users only. Each sweep test owns its organization (the job sweeps the whole org). Assumptions Q15-Q18, Q21 (R5R3Support). Red until R3a.
/// </summary>
public sealed class R3ReorderTests(TestDatabase fx)
{
    [Fact] // INV-20-AC1 / AC3: 90 issued in the window (90 days), lead 10, safety 5, min 8, max 60: reorder point 15 (1 x 10 + 5); available 10 -> suggested 50; an open requisition line of 3 -> 47; another 5 lifts the position above the point -> no suggestion
    public async Task INV20_AC1_GivenDemandLeadSafety_WhenSuggestionRead_ThenPointFifteenAndOpenLinesCounted()
    {
        var w = await WoAsync(fx, "r3-reorder-math");
        var x = w.I;
        var (part, room, main) = await StockedAsync(fx, x, x.SiteA, 100m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 90m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 90m), "issue 90");
        await OkAsync(await StockingAsync(x.Admin, part, room, 8m, 60m, leadTimeDays: 10, safety: 5m), "stocking levels");

        var row = await SuggestionAsync(x.Admin, part, room);
        Assert.NotNull(row);
        Assert.Equal(15m, Num(row!, "reorderPoint"));
        Assert.Equal(10m, Num(row!, "available"));
        Assert.Equal(50m, Num(row!, "suggestedBase"));
        Assert.True((bool?)row!["triggered"] ?? false);

        var v = await VendorAsync(x);
        await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(part, 3m, 2m, room)));
        var withOpen = (await SuggestionAsync(x.Admin, part, room))!;
        Assert.Equal(3m, Num(withOpen, "openRequisition"));
        Assert.Equal(47m, Num(withOpen, "suggestedBase"));

        await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(part, 5m, 2m, room)));
        var covered = await SuggestionAsync(x.Admin, part, room);
        Assert.False(covered is not null && ((bool?)covered["triggered"] ?? false), $"position 18 above point 15: no suggestion: {covered?.ToJsonString()}");
        Assert.False(covered is not null && Num(covered, "suggestedBase") is > 0m, covered?.ToJsonString());
    }

    [Fact] // INV-20-AC2 / D15: no usage and min 8 -> point 8; reorder off and no max give reason chips ("Reorder off", "No max set") and no suggestion; nothing about a suggestion is stored (no column)
    public async Task INV20_AC2_GivenReorderOffOrNoMax_WhenRead_ThenReasonsAndNoSuggestion()
    {
        var x = await CtxAsync(fx, "r3-reorder-reasons");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var off = await PartAsync(x);
        var noMax = await PartAsync(x);
        var quiet = await PartAsync(x);
        await OkAsync(await StockingAsync(x.Admin, off, room, 8m, 40m, enabled: false), "reorder off");
        await OkAsync(await StockingAsync(x.Admin, noMax, room, 8m, null), "no max");
        await OkAsync(await StockingAsync(x.Admin, quiet, room, 8m, 40m), "no usage");

        var o = (await SuggestionAsync(x.Admin, off, room))!;
        Assert.Contains(ReasonsOf(o), r => r.Contains("reorder off", StringComparison.OrdinalIgnoreCase));
        Assert.Null(Num(o, "suggestedBase"));
        var m = (await SuggestionAsync(x.Admin, noMax, room))!;
        Assert.Contains(ReasonsOf(m), r => r.Contains("no max", StringComparison.OrdinalIgnoreCase));
        Assert.Null(Num(m, "suggestedBase"));
        Assert.Equal(8m, Num((await SuggestionAsync(x.Admin, quiet, room))!, "reorderPoint"));
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app' AND column_name IN ('reorder_point', 'suggested_quantity', 'suggested_qty')
            """));
    }

    /// <summary>Three parts at 2 on hand, min 5 max 20 (triggered, suggested 18): two with preferred vendor V1, one with V2.</summary>
    private async Task<(Ctx X, Guid Room, Guid V1, Guid V2, Guid[] Parts)> ShortagesAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        var v1 = await VendorAsync(x);
        var v2 = await VendorAsync(x);
        var parts = new Guid[3];
        for (var i = 0; i < 3; i++)
        {
            parts[i] = await PartAsync(x);
            await ReceiveOkAsync(x.Admin, parts[i], main, 2m, x.Each, 3m);
            await OkAsync(await StockingAsync(x.Admin, parts[i], room, 5m, 20m), "stocking levels");
            await PreferredLinkAsync(fx, x, i < 2 ? v1 : v2, parts[i]);
        }

        return (x, room, v1, v2, parts);
    }

    [Fact] // INV-20-AC4 / AC7: one sweep makes ONE Draft per (site, preferred vendor) - V1 with two lines, V2 with one - drafted by the system, source reorder_draft; nothing submitted, approved or ordered; reorder.drafted audited
    public async Task INV20_AC4_GivenThreeShortParts_WhenSweepRuns_ThenOneDraftPerVendorNeverSubmitted()
    {
        var (x, _, v1, v2, parts) = await ShortagesAsync("r3-reorder-job");
        var seq = await MaxSeqAsync(fx, x.Org);

        await ReorderJobAsync(fx, x.Org);

        var drafts = await AutoDraftsAsync(fx, x.Org);
        Assert.Equal(2, drafts.Length);
        Assert.All(drafts, d => Assert.Equal("draft|system|" + x.SiteA, S(d, "state") + "|" + S(d, "drafted_by_actor_kind") + "|" + S(d, "site_id")));
        Assert.Equal(new[] { v1.ToString(), v2.ToString() }.Order(StringComparer.Ordinal), drafts.Select(d => S(d, "vendor_id")!).Order(StringComparer.Ordinal));
        var v1Draft = Id(drafts.Single(d => S(d, "vendor_id") == v1.ToString()));
        var v1Parts = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT part_id::text FROM app.requisition_line WHERE requisition_id = @r AND removed_at IS NULL ORDER BY part_id", ("r", v1Draft)));
        Assert.Equal(new[] { parts[0].ToString(), parts[1].ToString() }.Order(StringComparer.Ordinal), v1Parts);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.requisition_decision"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.purchase_order"));
        Assert.True(await AuditSinceAsync(fx, x.Org, ReorderDrafted, seq) >= 1);
    }

    [Fact] // INV-20-AC5 / F-06: a second sweep makes no second draft; a line a person edited (25 instead of the suggested 18) keeps the person's quantity; the drafts stay Draft
    public async Task INV20_AC5_GivenOpenAutoDrafts_WhenSweepRunsAgain_ThenNoSecondDraftAndPersonEditKept()
    {
        var (x, _, v1, _, parts) = await ShortagesAsync("r3-reorder-again");
        await ReorderJobAsync(fx, x.Org);
        var v1Draft = Id((await AutoDraftsAsync(fx, x.Org)).Single(d => S(d, "vendor_id") == v1.ToString()));
        var lineId = Guid.Parse(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT id::text FROM app.requisition_line WHERE requisition_id = @r AND part_id = @p AND removed_at IS NULL", ("r", v1Draft), ("p", parts[0]))));
        await OkAsync(await EditDraftAsync(x.Admin, v1Draft, lineId, 25m), "a person edits the draft line");

        await ReorderJobAsync(fx, x.Org);

        var drafts = await AutoDraftsAsync(fx, x.Org);
        Assert.Equal(2, drafts.Length);
        Assert.All(drafts, d => Assert.Equal("draft", S(d, "state")));
        Assert.Equal(25m, Dec(await RowAsync(fx, x.Org, "requisition_line", lineId), "quantity"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.requisition_line WHERE requisition_id = @r AND part_id = @p AND removed_at IS NULL", ("r", v1Draft), ("p", parts[0])));
    }

    [Fact] // INV-20-AC5: two sweeps at the same moment (per-org advisory lock) still leave one draft per vendor
    public async Task INV20_AC5_GivenTwoConcurrentSweeps_WhenRun_ThenOneDraftPerVendor()
    {
        var (x, _, _, _, _) = await ShortagesAsync("r3-reorder-race");

        await Task.WhenAll(ReorderJobAsync(fx, x.Org), ReorderJobAsync(fx, x.Org));

        Assert.Equal(2, (await AutoDraftsAsync(fx, x.Org)).Length);
    }

    [Fact] // section 3 notices: the sweep's inventory.low_stock notices go to users of the organization only (active people, never the system actor), and no vendor contact address appears in any notice
    public async Task INV20_AC4_GivenSweep_WhenLowStockNotified_ThenUsersOnly()
    {
        var (x, _, v1, _, _) = await ShortagesAsync("r3-reorder-notice");
        var contact = $"orders.{Guid.NewGuid().ToString("N")[..6]}@vendor-qa.test";
        await OkAsync(await AddContactAsync(x.Admin, v1, "Order desk (synthetic)", contact, primary: true), "vendor contact");

        await ReorderJobAsync(fx, x.Org);

        const string LowStock = """
            FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code IN ('inventory.low_stock', 'low_stock')
            """;
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) " + LowStock) >= 1, "a low-stock notice is created");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) " + LowStock + """
             AND NOT EXISTS (SELECT 1 FROM app.app_user u WHERE u.org_id = n.org_id AND u.id = n.recipient_user_id AND u.status = 'active')
            """));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.notification WHERE lower(body || ' ' || subject) LIKE @e", ("e", "%" + contact + "%")));
    }

    [Fact] // INV-20-AC9: a Planner holding inventory.view only is 403 on "Create requisition draft"; another organization reads the suggestions of A's storeroom as 404; nothing is stored
    public async Task INV20_AC9_GivenPlannerAndOtherOrg_WhenDraftOrRead_Then403And404()
    {
        var x = await CtxAsync(fx, "r3-reorder-auth");
        var other = await CtxAsync(fx, "r3-reorder-auth-b");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        var planner = await x.RoleUserAsync(fx, "r3invview", "inventory.view");

        var res = await OpPostAsync(planner.Client, $"{ReorderPath}/drafts",
            new Dictionary<string, object?> { ["rows"] = new List<Dictionary<string, object?>> { new() { ["partId"] = part, ["storeroomId"] = room } } });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{ReorderPath}?storeroomId={room}")).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.requisition"));
    }
}
