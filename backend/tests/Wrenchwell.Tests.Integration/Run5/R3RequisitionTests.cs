using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, requisitions (INV-23, INV-18-AC1/AC2, INV-22-AC5/AC6; r3_design.md sections 0 and 3): standard and direct create / submit / approve,
/// duty separation with the SERVER-COMPUTED decision block (canDecide false, reasonCode requester_cannot_approve) and the 409
/// requisition_self_approval, approver change > Changed > resubmit, edit after approval back to Submitted, reject with a reason, the split check
/// (same requester and vendor within 24 h: approve needs splitAcknowledged; another requester is not grouped), and the expired-insurance reason
/// (422 insurance_reason_required) or block (409 vendor_insurance_expired). The administrator requests, the second administrator approves.
/// Assumptions Q15-Q18, Q23 (R5R3Support). Red until R3a exists.
/// </summary>
public sealed class R3RequisitionTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "r3-req");

    [Fact] // INV-23-AC1 / AC2: a two-line standard requisition gets a REQ- number in Draft, Submitted on submit, Approved by another approver; created, submitted and approved are audited
    public async Task INV23_AC1_GivenTwoLines_WhenCreatedSubmittedApproved_ThenNumberStatesAndAudit()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var v = await VendorAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        var view = await OkAsync(await CreateReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 10m, 4.5m, room), ReqLine(await PartAsync(x), 2m, 12m, room))), "create");
        var req = Id(view);
        Assert.StartsWith("REQ-", S(view, "number"), StringComparison.Ordinal);
        Assert.Equal("draft", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(2, (await ReqLineIdsAsync(fx, x.Org, req)).Length);

        await OkAsync(await SubmitAsync(x.Admin, req), "submit");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "approve");

        Assert.Equal("approved", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionCreated, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionSubmitted, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionApproved, seq));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.requisition_decision WHERE requisition_id = @r AND decision = 'approve' AND decided_by = @u",
            ("r", req), ("u", x.O.Admin2Id)));
    }

    [Fact] // INV-18-AC1 / AC2: a direct requisition for one open work order stores kind direct and the order; it is submitted and approved by another person like any requisition
    public async Task INV18_AC1_GivenDirectForOneOrder_WhenCreatedSubmittedApproved_ThenKindDirectAndApproved()
    {
        var w = await WAsync();
        var x = w.I;
        var wo = await OrderAsync(fx, w);

        var req = await ReqAsync(x.Admin, DirectBody(x.SiteA, wo, DirectLine()));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit direct");
        await RefusedAsync(await ApproveReqAsync(x.Admin, req), 409, "requisition_self_approval", "requester approves own direct requisition");
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "approve direct");

        var row = await RowAsync(fx, x.Org, "requisition", req);
        Assert.Equal("direct|approved|" + wo, S(row, "kind") + "|" + S(row, "state") + "|" + S(row, "work_order_id"));
    }

    [Fact] // INV-23-AC3: the requester's own view says canDecide false with reasonCode requester_cannot_approve; POST approve is 409 requisition_self_approval and the state stays Submitted; the other approver's view says canDecide true
    public async Task INV23_AC3_GivenRequester_WhenApprovingOwn_ThenDecisionBlockFalseAnd409()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 5m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit");

        var mine = await DecisionAsync(x.Admin, req);
        Assert.False((bool?)mine["canDecide"] ?? true, mine.ToJsonString());
        Assert.Equal("requester_cannot_approve", S(mine, "reasonCode"));
        await RefusedAsync(await ApproveReqAsync(x.Admin, req), 409, "requisition_self_approval", "self approval");

        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.requisition_decision WHERE requisition_id = @r", ("r", req)));
        var theirs = await DecisionAsync(x.Admin2, req);
        Assert.True((bool?)theirs["canDecide"] ?? false, theirs.ToJsonString());
        Assert.Null(S(theirs, "reasonCode"));
    }

    [Fact] // INV-23-AC5 / RQ6 / RQ7: the approver changes 10 to 6 with a reason (Changed, the line reads 6, changed audited); the requester resubmits (Submitted)
    public async Task INV23_AC5_GivenSubmitted_WhenApproverChangesQuantity_ThenChangedThenResubmitted()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 10m, 5m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit");
        var line = Assert.Single(await ReqLineIdsAsync(fx, x.Org, req));
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await ChangeAsync(x.Admin2, req, line, 6m), "change quantity");

        Assert.Equal("changed", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(6m, Dec(await RowAsync(fx, x.Org, "requisition_line", line), "quantity"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionChanged, seq));
        await OkAsync(await ReqActionAsync(x.Admin, req, "resubmit"), "resubmit");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
    }

    [Fact] // INV-23-AC6 / RQ8: the requester edits a quantity of an Approved requisition: it returns to Submitted, and no PO can be created from it until approved again
    public async Task INV23_AC6_GivenApproved_WhenRequesterEdits_ThenSubmittedAndNoPo()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ApprovedReqAsync(x, await VendorAsync(x), ReqLine(await PartAsync(x), 4m, 5m, room));
        var line = Assert.Single(await ReqLineIdsAsync(fx, x.Org, req));

        await OkAsync(await EditApprovedAsync(x.Admin, req, line, 5m, 5m), "edit after approval");

        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(5m, Dec(await RowAsync(fx, x.Org, "requisition_line", line), "quantity"));
        var po = await CreatePoAsync(x.Admin, req);
        Assert.Equal(HttpStatusCode.Conflict, po.StatusCode);
        Assert.Empty(await PoIdsAsync(fx, x.Org, req));
    }

    [Fact] // INV-23-AC2 / RQ5: a reject without a reason is refused (state Submitted); with a reason it is Rejected, the reason stored and rejected audited
    public async Task INV23_AC2_GivenSubmitted_WhenRejectedWithoutThenWithReason_ThenReasonRequired()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 5m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit");
        var seq = await MaxSeqAsync(fx, x.Org);

        var bare = await RejectAsync(x.Admin2, req, null);
        Assert.True((int)bare.StatusCode is 400 or 422, $"reject without a reason: {(int)bare.StatusCode}");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));

        await OkAsync(await RejectAsync(x.Admin2, req, "Use the stock at North Depot (QA)"), "reject with reason");

        var row = await RowAsync(fx, x.Org, "requisition", req);
        Assert.Equal("rejected", S(row, "state"));
        Assert.Equal("Use the stock at North Depot (QA)", S(row, "rejected_reason"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionRejected, seq));
    }

    [Fact] // INV-23-AC7: two requisitions by the same requester and vendor within 24 h: the second carries the split flag and acknowledgeRequired; approve without splitAcknowledged is refused, with it accepted; another requester's requisition to the same vendor is not grouped
    public async Task INV23_AC7_GivenSiblingWithin24h_WhenApproved_ThenSplitNeedsAcknowledgement()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var v = await VendorAsync(x);
        var first = await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 10m, 30m, room)));
        await OkAsync(await SubmitAsync(x.Admin, first), "submit first");
        var second = await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 10m, 30m, room)));
        await OkAsync(await SubmitAsync(x.Admin, second), "submit second");

        var split = (await DecisionAsync(x.Admin2, second))["split"] as JsonObject;
        Assert.NotNull(split);
        Assert.True((Num(split!, "count") ?? 0m) >= 1m, split!.ToJsonString());
        Assert.True((bool?)split["acknowledgeRequired"] ?? false, split.ToJsonString());
        Assert.True((bool?)(await RowAsync(fx, x.Org, "requisition", second))["split_flag"] ?? false, "split_flag stored on the second requisition");

        var bare = await ApproveReqAsync(x.Admin2, second, splitAcknowledged: false);
        Assert.True((int)bare.StatusCode is 409 or 422, $"approve without the acknowledgement: {(int)bare.StatusCode}");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, second));
        await OkAsync(await ApproveReqAsync(x.Admin2, second, splitAcknowledged: true), "approve with the acknowledgement");
        Assert.Equal("approved", await ReqStateAsync(fx, x.Org, second));
        Assert.Equal(x.O.Admin2Id.ToString(), S(await RowAsync(fx, x.Org, "requisition", second), "split_acknowledged_by"));

        var storeroom = await x.StoreroomAAsync(fx); // a different requester, same vendor: not grouped
        var third = await ReqAsync(storeroom.Client, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 10m, 30m, room)));
        await OkAsync(await SubmitAsync(storeroom.Client, third), "submit by another requester");
        var other = (await DecisionAsync(x.Admin2, third))["split"] as JsonObject;
        Assert.False(other is not null && ((bool?)other["acknowledgeRequired"] ?? false), $"another requester is not grouped: {other?.ToJsonString()}");
    }

    [Fact] // INV-22-AC5 / INV-23-AC9: a vendor whose certificate expired yesterday: submit without a reason is 422 insurance_reason_required; with a reason it is Submitted and the reason stored
    public async Task INV22_AC5_GivenExpiredInsurance_WhenSubmitted_ThenReasonRequiredAndStored()
    {
        var w = await WAsync();
        var x = w.I;
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var v = await VendorAsync(x, Today.AddDays(-2)); // review fix round 1 disclosed edit (K267): expired at every site whatever the UTC hour
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 2m, 5m, room)));

        await RefusedAsync(await SubmitAsync(x.Admin, req), 422, "insurance_reason_required", "submit without an insurance reason");
        Assert.Equal("draft", await ReqStateAsync(fx, x.Org, req));

        await OkAsync(await SubmitAsync(x.Admin, req, "Renewal certificate is in the post (QA)"), "submit with a reason");

        var row = await RowAsync(fx, x.Org, "requisition", req);
        Assert.Equal("submitted|Renewal certificate is in the post (QA)", S(row, "state") + "|" + S(row, "insurance_override_reason"));
    }

    [Fact] // INV-22-AC6: with purchasing.vendor block_expired_insurance on, a submit naming a vendor with an expired certificate is 409 vendor_insurance_expired even with a reason; the state stays Draft
    public async Task INV22_AC6_GivenBlockSettingOn_WhenSubmittedWithExpiredInsurance_Then409()
    {
        var x = await CtxAsync(fx, "r3-req-block");
        await OrgRulesAsync(fx, x, "purchasing.vendor", ("block_expired_insurance", true), ("insurance_reminder_days", new[] { 30, 7 }));
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var v = await VendorAsync(x, Today.AddDays(-2)); // review fix round 1 disclosed edit (K267): expired at every site whatever the UTC hour
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 2m, 5m, room)));

        await RefusedAsync(await SubmitAsync(x.Admin, req, "Renewal certificate is in the post (QA)"), 409, "vendor_insurance_expired", "blocked submit");

        Assert.Equal("draft", await ReqStateAsync(fx, x.Org, req));
    }

    [Fact] // INV-23-AC10: a Planner without purchasing.approve is 403 on approve; another organization reads the requisition as 404 like a missing one; nothing is stored
    public async Task INV23_AC10_GivenPlannerAndOtherOrg_WhenApprovingOrReading_Then403And404()
    {
        var w = await WAsync();
        var x = w.I;
        var other = await CtxAsync(fx, "r3-req-b");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 2m, 5m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit");
        var planner = await x.RoleUserAsync(fx, "r3planner", "purchasing.view", "inventory.view");

        Assert.Equal(HttpStatusCode.Forbidden, (await ReqActionAsync(planner.Client, req, "approve", new Dictionary<string, object?> { ["splitAcknowledged"] = false, ["rowVersion"] = 1 })).StatusCode);
        Assert.Equal(await NotFoundBodyAsync(await other.Admin.GetAsync($"{Requisitions}/{Guid.CreateVersion7()}"), "missing"),
            await NotFoundBodyAsync(await other.Admin.GetAsync($"{Requisitions}/{req}"), "other org"));
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
    }
}
