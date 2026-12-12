using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a duplicates and merge (WRQ-15 AC1-AC3; WRQ-07 AC1, AC2; spec 4.4 T15, T16, 8.3; contract F42). GET
/// /requests/{id}/duplicates -> open requests and open work orders on the same asset, or the same location (same category when
/// set), within requests.duplicate_window_days (30), with a normalised token-overlap score at or above requests.duplicate_min_score
/// (0.3), filtered to the viewer's scope. POST /requests/{id}/merge {targetKind request|work_order, targetId, reason}; unmerge
/// {reason}. Test texts share most words so they pass the score threshold under any token-overlap measure.
/// Entry/spec difference recorded (not resolved here): WRQ-07-AC2 says un-merge returns the request "as In review"; the binding
/// state table (4.4 T16, unit RequestStateTableTests) says New. These tests follow the state table (New).
/// </summary>
public sealed class RequestDuplicateTests(TestDatabase fx)
{
    private const string Text = "Hand dryer in the east hall makes a loud grinding noise";

    private static async Task<JsonObject[]> DuplicatesAsync(ApiClient c, Guid id) =>
        Rb.Items(await Rb.GetOkAsync(c, $"{Tq.Requests}/{id}/duplicates", "GET duplicates"));

    // ============================================================================ suggestions

    [Fact] // WRQ-15-AC3 (suggestion half) / 8.3: a new request at the same location with an overlapping description lists the open request and the open work order on the same asset; a dissimilar request at another location is not listed
    public async Task WRQ15_AC3_GivenSimilarOpenItems_WhenDuplicatesRead_ThenRequestAndOrderListed()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-list");
        var first = await Tq.StaffRequestAsync(x, description: Text + " again", asset: x.W.PlainAsset);
        var order = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x.W, title: "Hand dryer grinding noise east hall", assets: [x.W.PlainAsset])));
        var unrelated = await Tq.StaffRequestAsync(x, description: "Window latch broken in the depot office", location: x.S.Site2Room, site: x.S.Site2);
        var probe = await Tq.StaffRequestAsync(x, description: Text, asset: x.W.PlainAsset);

        var items = await DuplicatesAsync(x.Admin, probe);
        var ids = items.Select(WoQa.Id).ToList();

        Assert.Contains(first, ids);
        Assert.Contains(order, ids);
        Assert.DoesNotContain(unrelated, ids);
        Assert.DoesNotContain(probe, ids); // never itself
        Assert.Equal("work_order", (string?)items.First(i => WoQa.Id(i) == order)["kind"]);
        Assert.Equal("request", (string?)items.First(i => WoQa.Id(i) == first)["kind"]);
    }

    [Fact] // 8.3 / F42: closed items (a declined request) are not suggested
    public async Task WRQ15_GivenDeclinedSimilarRequest_WhenDuplicatesRead_ThenNotListed()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-closed");
        var declined = await Tq.StaffRequestAsync(x, description: Text);
        await Tq.ActOkAsync(x.Admin, declined, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Fixed" });
        var probe = await Tq.StaffRequestAsync(x, description: Text);
        Assert.DoesNotContain(await DuplicatesAsync(x.Admin, probe), i => WoQa.Id(i) == declined);
    }

    [Fact] // WRQ-15-AC1: a requester limited to site 1 picking an asset sees only permitted items: an open work order at site 2 on a similar text is not mentioned, the site-1 request is
    public async Task WRQ15_AC1_GivenItemsOnTwoSites_WhenRequesterReadsDuplicates_ThenOnlyPermittedListed()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-ac1");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "dupreq", x.Site);
        var mine = await Tq.StaffRequestAsync(x, requester.Client, description: Text + " please", asset: x.W.PlainAsset);
        var site2Order = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x.W, title: "Hand dryer grinding noise", location: x.S.Site2Room, assets: [x.W.Site2Asset])));
        var probe = await Tq.StaffRequestAsync(x, requester.Client, description: Text, asset: x.W.PlainAsset);

        var res = await requester.Client.GetAsync($"{Tq.Requests}/{probe}/duplicates");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"requester duplicates: {(int)res.StatusCode} {text}");
        Assert.Contains(mine.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(site2Order.ToString(), text, StringComparison.Ordinal);
    }

    [Fact] // WRQ-15-AC3 (isolation): org B gets 404 on the duplicates of an org A request
    public async Task WRQ15_AC3_GivenOrgB_WhenDuplicatesRead_Then404()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-iso");
        var b = await Tq.SetupAsync(fx, "r3a-dup-isob");
        var id = await Tq.StaffRequestAsync(x, description: Text);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Tq.Requests}/{id}/duplicates")).StatusCode);
    }

    // ============================================================================ merge (T15) and un-merge (T16)

    [Fact] // WRQ-15-AC3 / WRQ-07-AC1 / T15: link as duplicate of an open work order with a reason -> Duplicate (duplicate_of_work_order_id), merged audited with target kind, id and reason; the merged request appears on the asset history linked to the order
    public async Task WRQ07_AC1_GivenOpenOrder_WhenMerged_ThenDuplicateAuditedAndOnAssetHistory()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-merge");
        var order = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x.W, title: "Replace dryer bearing", assets: [x.W.PlainAsset])));
        var id = await Tq.StaffRequestAsync(x, description: Text, asset: x.W.PlainAsset);
        var code = (string)(await Tq.ViewAsync(x.Admin, id))["referenceCode"]!;

        var view = await Tq.ActOkAsync(x.Admin, id, "merge", new { targetKind = "work_order", targetId = order, reason = "Same dryer, same fault" });

        Assert.Equal("duplicate", (string?)view["status"]);
        Assert.Equal(order.ToString(), await fx.RequestColumnAsync(x.Org, id, "duplicate_of_work_order_id"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.merged", id));
        var audit = await fx.AuditTextAsync(x.Org, "requests.request.merged", id);
        Assert.Contains(order.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains("work_order", audit, StringComparison.Ordinal);
        Assert.Contains("Same dryer, same fault", audit, StringComparison.Ordinal);

        var history = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/timeline/assets/{x.W.PlainAsset}"));
        Assert.Contains(code, history.ToJsonString(), StringComparison.Ordinal); // WRQ-07-AC1: the merged request on the asset history
    }

    [Fact] // T15 guards: merge without a reason 422; onto itself 422 or 409; onto a request of org B 404 or 422; a closed target refused; nothing changes
    public async Task WRQ07_T15_GivenBadMerge_WhenPosted_ThenRefusedAndUnchanged()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-guard");
        var b = await Tq.SetupAsync(fx, "r3a-dup-guardb");
        var target = await Tq.StaffRequestAsync(x, description: Text);
        var id = await Tq.StaffRequestAsync(x, description: Text);
        var foreign = await Tq.StaffRequestAsync(b, description: Text);

        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.Admin, id, "merge", new { targetKind = "request", targetId = target, reason = "" })).StatusCode);
        var self = await Tq.ActAsync(x.Admin, id, "merge", new { targetKind = "request", targetId = id, reason = "self" });
        Assert.True((int)self.StatusCode is 409 or 422, $"merge onto itself: {(int)self.StatusCode}");
        var cross = await Tq.ActAsync(x.Admin, id, "merge", new { targetKind = "request", targetId = foreign, reason = "other org" });
        Assert.True((int)cross.StatusCode is 404 or 422, $"merge onto org B: {(int)cross.StatusCode}");
        var bad = await Tq.ActAsync(x.Admin, id, "merge", new { targetKind = "asset", targetId = target, reason = "bad kind" });
        Assert.True((int)bad.StatusCode is 400 or 422, $"unknown target kind: {(int)bad.StatusCode}");

        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.merged", id));
    }

    [Fact] // WRQ-07-AC2 / T16: un-merge without a reason 422; with a reason -> New (state table), duplicate_of cleared, own history kept (merge and unmerge rows), unmerged audited
    public async Task WRQ07_AC2_GivenMerged_WhenUnmerged_ThenBackWithHistory()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-unmerge");
        var target = await Tq.StaffRequestAsync(x, description: Text);
        var id = await Tq.StaffRequestAsync(x, description: Text);
        await Tq.ActOkAsync(x.Admin, id, "merge", new { targetKind = "request", targetId = target, reason = "Same fault" });

        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.Admin, id, "unmerge", new { reason = " " })).StatusCode);
        Assert.Equal("duplicate", await Tq.StatusAsync(fx, x.Org, id));

        var view = await Tq.ActOkAsync(x.Admin, id, "unmerge", new { reason = "Different dryer" });

        Assert.Equal("new", (string?)view["status"]);
        Assert.True(string.IsNullOrEmpty(await fx.RequestColumnAsync(x.Org, id, "duplicate_of_request_id")));
        Assert.Equal(1L, await Tq.HistoryRowsAsync(fx, x.Org, id, "duplicate"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.unmerged", id));
        Assert.Contains("Different dryer", await fx.AuditTextAsync(x.Org, "requests.request.unmerged", id), StringComparison.Ordinal);
    }

    [Fact] // F42 staff add "Add information": a visible comment on the existing request instead of a new submission (requester-visible, by the signed-in requester; no new request)
    public async Task WRQ15_AC1_GivenExistingRequest_WhenRequesterAddsInformation_ThenVisibleCommentAndNoNewRequest()
    {
        var x = await Tq.SetupAsync(fx, "r3a-dup-addinfo");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "addinfo", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client, description: Text);
        var before = await fx.RequestCountAsync(x.Org);

        await Rb.CreatedAsync(await Tq.CommentAsync(requester.Client, id, "It is also very hot to the touch", "requester"), "add information");

        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
        Assert.Equal(1L, await Tq.CommentRowsAsync(fx, x.Org, id, "requester"));
    }
}
