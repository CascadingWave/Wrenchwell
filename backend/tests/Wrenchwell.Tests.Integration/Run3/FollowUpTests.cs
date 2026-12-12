using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, follow-up work order from closeout in one step (WOM-32 AC1-AC5 server side; Closeout spec 10.2; contract F109). Created
/// through WorkOrderCreation: source follow_up, parent_work_order_id on the CHILD, assets and location carried, photos by reference (same
/// file object, new link rows), planned_work false, type Corrective by default, safety derived afresh, not assigned; the parent row is never
/// modified (a sealed parent stays sealed); workorders.workorder.follow_up_created audited on the parent; the same client id returns the
/// first follow-up. Shapes: <see cref="R6bQa"/> H8, H12.
/// </summary>
public sealed class FollowUpTests(TestDatabase fx)
{
    [Fact] // WOM-32-AC1: from a Completed order ("Needs more work"): one new order, source follow_up, parent link on the child, same assets and location, planned false, type Corrective, title "Follow-up: ...", photos by reference, no assignee; follow_up_created on the parent
    public async Task WOM32_AC1_GivenCompletedOrder_WhenFollowUpCreated_ThenCarriedOverAndLinked()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-fu-ac1");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "fu", x.O.Org.SiteId);
        var asset = await R6aQa.CriticalAssetAsync(fx, x);
        var parent = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset], plannedWork: true, title: "Quarterly check on the compressor");
        await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(tec.Client, parent, Images.Jpeg(withExif: false), "worn-belt.jpg", "image/jpeg", "after"), "parent photo");
        await R6aQa.CompleteOkAsync(tec.Client, parent, await R6aQa.CloseoutBodyForAsync(tec.Client, parent, "found"));
        var parentView = await WoQa.ViewAsync(x.Admin, parent);

        var child = await FollowUpOkAsync(tec.Client, parent);
        var childId = WoQa.Id(child);

        var row = await R6aQa.OrderRowAsync(fx, x.Org, childId);
        Assert.Equal("follow_up", (string?)row["source"]);
        Assert.Equal(parent.ToString(), (string?)row["parent_work_order_id"]);
        Assert.False((bool?)row["planned_work"] ?? true); // a follow-up is unplanned, never the parent's flag
        Assert.Equal(x.TypeCorrective.ToString(), (string?)row["type_id"]);
        Assert.Equal((string?)parentView["locationId"], (string?)row["location_id"]);
        Assert.StartsWith("Follow-up: ", (string?)child["title"], StringComparison.Ordinal);
        Assert.Contains("Quarterly check on the compressor", (string?)child["title"], StringComparison.Ordinal);
        Assert.Equal([asset.ToString()], R5aQa.Lines(child).Select(l => (string)l["assetId"]!).ToArray());
        Assert.Equal(parent.ToString(), (string?)child["parentWorkOrderId"]);
        Assert.Empty((child["assignees"] as System.Text.Json.Nodes.JsonArray) ?? []);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.work_order_attachment c WHERE c.work_order_id = @c
            AND c.file_id IN (SELECT p.file_id FROM app.work_order_attachment p WHERE p.work_order_id = @p)
            """, ("c", childId), ("p", parent))); // same file object, a new link row
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, FollowUpCreated, parent));
    }

    [Fact] // WOM-32-AC2: the link shows both ways (parent's follow-up list, child's parentWorkOrderId); cancelling the parent leaves the follow-up unchanged
    public async Task WOM32_AC2_GivenFollowUp_WhenBothViewedAndParentCancelled_ThenLinkedAndChildUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-fu-ac2");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "fu2", x.O.Org.SiteId);
        var parent = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await R6aQa.LowRiskAssetAsync(fx, x)]);
        await R6aQa.CompleteOkAsync(tec.Client, parent, await R6aQa.CloseoutBodyForAsync(tec.Client, parent));
        var child = WoQa.Id(await FollowUpOkAsync(x.Admin, parent));

        Assert.Contains(await FollowUpsAsync(x.Admin, parent), f => WoQa.Id(f) == child || (string?)f["workOrderId"] == child.ToString());
        Assert.Equal(parent.ToString(), (string?)(await WoQa.ViewAsync(x.Admin, child))["parentWorkOrderId"]);

        // AC2 "cancelling the parent": the state table has no cancel from Completed or Closed (WO16; WorkOrderTransitionTests completed->cancel
        // is 409), so the parent of a follow-up can never be cancelled; what is proven here is that a later change of the parent (close)
        // leaves the child row untouched (gap noted in the QA report)
        var childBefore = await R5bQa.OrderRowAsync(fx, x.Org, child);
        await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, parent), "close the parent");
        Assert.Equal(childBefore, await R5bQa.OrderRowAsync(fx, x.Org, child));
    }

    [Fact] // WOM-32-AC3 / F109: a Closed regulated parent: its row (row_version), signatures and audit chain verification are unchanged; the link is on the child
    public async Task WOM32_AC3_GivenClosedRegulatedParent_WhenFollowUpCreated_ThenParentUntouched()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-fu-ac3");
        await SetRegulatedAsync(x, x.TypeProject, true);
        var c = await ClosedAsync(fx, "r6b-fu-ac3", type: x.TypeProject);
        var orderBefore = await R5bQa.OrderRowAsync(fx, x.Org, c.Wo);
        var signaturesBefore = await AllSignaturesAsync(fx, x.Org, c.Wo);
        Assert.Equal("intact", await R5bQa.ChainAsync(fx, x.Org));

        var child = WoQa.Id(await FollowUpOkAsync(x.Admin, c.Wo));

        Assert.Equal(orderBefore, await R5bQa.OrderRowAsync(fx, x.Org, c.Wo));
        Assert.Equal(signaturesBefore, await AllSignaturesAsync(fx, x.Org, c.Wo));
        Assert.Equal("intact", await R5bQa.ChainAsync(fx, x.Org));
        Assert.Equal(c.Wo.ToString(), (string?)(await R6aQa.OrderRowAsync(fx, x.Org, child))["parent_work_order_id"]);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo));
    }

    [Fact] // WOM-32-AC4: no work_orders.create (storeroom) and an auditor 403; organization B 404; a parent In progress 409; no order created; the same client id twice creates one follow-up and answers the same id
    public async Task WOM32_AC4_GivenNoCreateAuditorOrgBAndRetry_WhenFollowUp_ThenRefusedOrOnce()
    {
        var c = await ClosedAsync(fx, "r6b-fu-ac4");
        var x = c.X;
        var str = await R3bQa.UserAsync(fx, x, "STR", "fustr");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "fuaud");
        var b = await WoQa.SetupAsync(fx, "r6b-fu-ac4-b");
        var orders = await fx.OrdersAsync(x.Org);

        await WoQa.RefusedAsync(await FollowUpAsync(str.Client, c.Wo), HttpStatusCode.Forbidden, null, "storeroom follow-up");
        await WoQa.RefusedAsync(await FollowUpAsync(aud.Client, c.Wo), HttpStatusCode.Forbidden, null, "auditor follow-up");
        await WoQa.RefusedAsync(await FollowUpAsync(b.Admin, c.Wo), HttpStatusCode.NotFound, null, "org B follow-up");
        Assert.Equal(orders, await fx.OrdersAsync(x.Org));

        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fuopen", x.O.Org.SiteId);
        var open = await R5aQa.InProgressAsync(fx, x, tec);
        Assert.Equal(HttpStatusCode.Conflict, (await FollowUpAsync(x.Admin, open)).StatusCode);
        Assert.Equal(0L, await ChildrenAsync(fx, x.Org, open));

        var clientId = Op();
        var first = await FollowUpOkAsync(x.Admin, c.Wo, clientId);
        var again = await FollowUpOkAsync(x.Admin, c.Wo, clientId);
        Assert.Equal(WoQa.Id(first), WoQa.Id(again));
        Assert.Equal(1L, await ChildrenAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, FollowUpCreated, c.Wo));
    }

    [Fact] // spec 10.2: the safety flag is derived afresh from the assets (a safety-critical asset flags the child even when the parent's flag was overridden off); the parent's assignee is not inherited
    public async Task WOM32_GivenSafetyAsset_WhenFollowUpCreated_ThenSafetyDerivedAndUnassigned()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-fu-safety");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "fus", x.O.Org.SiteId);
        var sup = await R6aQa.SignerAsync(fx, x, "SUP", "fusv");
        var parent = await R6aQa.SafetyCompletedAsync(fx, x, tec);
        await R6aQa.VerifyOkAsync(sup.Client, parent);

        var child = await FollowUpOkAsync(x.Admin, parent);

        Assert.True((bool?)child["safetyFlag"] ?? false, "safety derived from the safety-critical asset");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @c", ("c", WoQa.Id(child))));
    }
}
