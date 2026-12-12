using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R1bQa;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-37 bulk (AC2, AC3, AC4; spec 7.9, 10.2; F123) with the WOM-06 clock rule for bulk reprioritize (F126). Assumptions H6,
/// H7 (R7aQa). Every order is evaluated on its own with the guards of the single action; refusals carry reasons; one audit event per order
/// per change carries the shared bulk_operation_id; close, verify, sign and complete are never bulk.
/// </summary>
public sealed class BulkTests(TestDatabase fx)
{
    private async Task<Guid> ApprovedAsync(Ctx x, string title, Guid? location = null, Guid[]? assets = null, Guid? priority = null) =>
        (await OrderInAsync(fx, x, "approved", NewWo(x, title: title, type: x.TypeRoutinePm, location: location, assets: assets, priority: priority))).Id;

    // ============================================================================ AC2 bulk assign evaluates each order

    [Fact] // WOM-37-AC2: ten selected, two at a site where the user lacks work_orders.assign: eight assigned, two refused with a reason; one assigned event per assigned order with the bulk id
    public async Task WOM37_AC2_GivenTenOrdersTwoOutsideAssignGrant_WhenBulkAssigned_ThenEightAppliedTwoRefusedWithReasons()
    {
        var x = await SetupAsync(fx, "r7a-bulk-ac2");
        var tag = "BA" + Stamp();
        var site1 = new List<Guid>();
        for (var i = 0; i < 8; i++) site1.Add(await ApprovedAsync(x, $"{tag} s1 {i}"));
        var site2 = new List<Guid> { await ApprovedAsync(x, $"{tag} s2 a", x.S.Site2Room, [x.Site2Asset]), await ApprovedAsync(x, $"{tag} s2 b", x.S.Site2Room, [x.Site2Asset]) };
        // Planner (assign) at site 1 only, Storeroom (view only) everywhere: site 2 orders are visible but not assignable
        var planner = await TwoRoleUserAsync(fx, x, "PLN", [x.O.Org.SiteId], "STR", [], "r7abulk");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7abtec");

        var bulk = await BulkOkAsync(planner.Client, "assign", [.. site1, .. site2], new { userIds = new[] { tec.Id }, teamId = (Guid?)null, acknowledgeWarnings = true, reason = "Bulk QA" });

        var op = (string)bulk["bulkOperationId"]!;
        Assert.False(string.IsNullOrWhiteSpace(op));
        Assert.Equal(10, Results(bulk).Length);
        Assert.Equal(site1.Order(), Applied(bulk).Order());
        Assert.Equal(site2.Order(), RefusedIds(bulk).Order());
        foreach (var id in site2)
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)ResultOf(bulk, id)["reason"]), "a refusal carries its reason");
            Assert.Equal(0L, await R3bQa.ActiveRowsAsync(fx, x.Org, id));
            Assert.Equal(0L, await AuditAsync(fx, x.Org, Assigned, id));
        }

        foreach (var id in site1)
        {
            Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, x.Org, id));
            Assert.Equal(1L, await BulkAuditAsync(fx, x.Org, Assigned, id, op));
        }
    }

    // ============================================================================ AC3 status matrix, never bulk, reprioritize

    [Theory] // WOM-37-AC3 / spec 7.9: close, verify, sign, complete (and approve, start, reopen) are never bulk: 422 bulk_not_allowed, nothing changes, nothing audited
    [InlineData("close")]
    [InlineData("verify")]
    [InlineData("sign")]
    [InlineData("complete")]
    [InlineData("approve")]
    [InlineData("start")]
    [InlineData("reopen")]
    public async Task WOM37_AC3_GivenNeverBulkOperation_WhenPosted_Then422BulkNotAllowedAndNothingChanged(string operation)
    {
        var x = await SetupAsync(fx, "r7a-bulk-never");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "r7anvr", x.O.Org.SiteId);
        var needsVerify = await R6aQa.SafetyCompletedAsync(fx, x, tec); // a safety-critical order awaiting verification
        var (approved, _) = await OrderInAsync(fx, x, "approved");
        var audits = await fx.WoAuditTotalAsync(x.Org, needsVerify) + await fx.WoAuditTotalAsync(x.Org, approved);

        var refused = await RefusedAsync(await BulkAsync(x.Admin, operation, [needsVerify, approved]), (HttpStatusCode)422, BulkNotAllowed, $"bulk {operation}");
        Assert.False(string.IsNullOrWhiteSpace((string?)refused?["detail"] ?? refused?.ToJsonString()), "the refusal states why");

        Assert.Equal("completed", await fx.DbStatusAsync(x.Org, needsVerify));
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, approved));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, needsVerify) + await fx.WoAuditTotalAsync(x.Org, approved));
    }

    [Fact] // WOM-37-AC3 / spec 7.9: bulk hold follows the matrix per order - In progress goes On hold with the reason; Draft and Closed are refused with reasons; one held event per applied order with the bulk id
    public async Task WOM37_AC3_GivenMixedStatuses_WhenBulkHeld_ThenMatrixPerOrder()
    {
        var x = await SetupAsync(fx, "r7a-bulk-hold");
        var (progress, _) = await OrderInAsync(fx, x, "in_progress");
        var (draft, _) = await OrderInAsync(fx, x, "draft");
        var closed = (await R6bQa.ClosedAsync(fx, "r7a-bulk-hold")).Wo;

        var bulk = await BulkOkAsync(x.Admin, "hold", [progress, draft, closed], new { reasonId = await HoldReasonAsync(fx, x.Org), reasonText = "Waiting for parts" });

        Assert.Equal("applied", Outcome(bulk, progress));
        Assert.Equal("refused", Outcome(bulk, draft));
        Assert.Equal("refused", Outcome(bulk, closed));
        Assert.Equal("on_hold", await fx.DbStatusAsync(x.Org, progress));
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, draft));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, closed));
        Assert.Equal(1L, await BulkAuditAsync(fx, x.Org, Held, progress, (string)bulk["bulkOperationId"]!));
        Assert.False(string.IsNullOrWhiteSpace((string?)ResultOf(bulk, closed)["reason"]));
    }

    [Fact] // WOM-37-AC3 + WOM-06 (F126): bulk reprioritize logs one change per order and follows the clock rule - a running clock takes the new target, keeping its counted time
    public async Task WOM37_AC3_GivenRunningClocks_WhenBulkReprioritized_ThenOneEventPerOrderAndTargetsRecalculated()
    {
        var x = await SetupAsync(fx, "r7a-bulk-prio");
        var a = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Bulk prio a " + Stamp(), type: x.TypeCorrective, priority: x.PrioRoutine)));
        var b = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Bulk prio b " + Stamp(), type: x.TypeCorrective, priority: x.PrioRoutine)));
        Assert.Equal("running", ClockState(await ViewAsync(x.Admin, a)));

        var bulk = await BulkOkAsync(x.Admin, "reprioritize", [a, b], new { priorityId = x.PrioEmergency });
        var op = (string)bulk["bulkOperationId"]!;

        foreach (var id in new[] { a, b })
        {
            Assert.Equal("applied", Outcome(bulk, id));
            var v = await ViewAsync(x.Admin, id);
            Assert.Equal(x.PrioEmergency.ToString(), (string?)v["priorityId"]);
            Assert.Equal(60, (int)Clock(v)["targetMinutes"]!);
            Assert.Equal("running", ClockState(v));
            Assert.InRange(Remaining(v), 55m, 60m); // counted time kept (seconds since creation), not restarted from the new target
            Assert.Equal(1L, await BulkAuditAsync(fx, x.Org, FieldChanged, id, op));
            Assert.Equal(1L, await AuditAsync(fx, x.Org, Retargeted, id));
        }
    }

    [Fact] // spec 10.2 "no partial state inside one order": an order whose single action fails (a stale or refused one) is refused whole; the others still apply
    public async Task WOM37_GivenOneOrderRefused_WhenBulkCancelled_ThenOthersApplyAndRefusedUnchanged()
    {
        var x = await SetupAsync(fx, "r7a-bulk-cancel");
        var (ok1, _) = await OrderInAsync(fx, x, "approved");
        var (ok2, _) = await OrderInAsync(fx, x, "draft");
        var closed = (await R6bQa.ClosedAsync(fx, "r7a-bulk-cancel")).Wo;
        var before = await fx.WoAuditTotalAsync(x.Org, closed);

        var bulk = await BulkOkAsync(x.Admin, "cancel", [ok1, ok2, closed], new { reasonId = await CancelReasonAsync(fx, x.Org), reasonText = "Duplicate" });

        Assert.Equal(new[] { ok1, ok2 }.Order(), Applied(bulk).Order());
        Assert.Equal("cancelled", await fx.DbStatusAsync(x.Org, ok1));
        Assert.Equal("cancelled", await fx.DbStatusAsync(x.Org, ok2));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, closed));
        Assert.Equal(before, await fx.WoAuditTotalAsync(x.Org, closed));
    }

    // ============================================================================ cap, empty, replay

    [Fact] // F123: more than workorders.bulk_max_selection (100) ids -> 422 bulk_too_many before anything is read; none at all -> 422
    public async Task WOM37_GivenTooManyOrNoIds_WhenPosted_Then422()
    {
        var x = await SetupAsync(fx, "r7a-bulk-cap");
        var (one, _) = await OrderInAsync(fx, x, "approved");
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.CreateVersion7()).Append(one).ToArray();

        await RefusedAsync(await BulkAsync(x.Admin, "reprioritize", ids, new { priorityId = x.PrioUrgent }), (HttpStatusCode)422, BulkTooMany, "101 ids");
        Assert.Equal(x.PrioRoutine.ToString(), (string?)(await ViewAsync(x.Admin, one))["priorityId"]);
        Assert.Equal((HttpStatusCode)422, (await BulkAsync(x.Admin, "reprioritize", [], new { priorityId = x.PrioUrgent })).StatusCode);
    }

    [Fact] // F123: the cap is rule data - exactly 100 ids is allowed (unknown ids are refused per order, not the call)
    public async Task WOM37_GivenExactlyTheCap_WhenPosted_Then200WithPerOrderResults()
    {
        var x = await SetupAsync(fx, "r7a-bulk-cap100");
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.CreateVersion7()).ToArray();
        var bulk = await BulkOkAsync(x.Admin, "reprioritize", ids, new { priorityId = x.PrioUrgent });
        Assert.Equal(100, Results(bulk).Length);
        Assert.All(Results(bulk), r => Assert.Equal("refused", (string?)r["outcome"]));
    }

    [Fact] // idempotency (clientId, MOB-25 pattern): the same bulk sent twice answers the same bulk id and applies nothing twice
    public async Task WOM37_GivenSameClientId_WhenPostedTwice_ThenSameResultNothingTwice()
    {
        var x = await SetupAsync(fx, "r7a-bulk-replay");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        var client = Op();

        var first = await BulkOkAsync(x.Admin, "reprioritize", [wo], new { priorityId = x.PrioUrgent }, client);
        var second = await BulkOkAsync(x.Admin, "reprioritize", [wo], new { priorityId = x.PrioUrgent }, client);

        Assert.Equal((string)first["bulkOperationId"]!, (string)second["bulkOperationId"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, FieldChanged, wo));
    }

    // ============================================================================ AC4 tenant and permission

    [Fact] // WOM-37-AC4: no work_orders.view (Requester) -> 403; organization B naming A's ids and a site-limited user naming site-2 ids get "not found" per order with the same reason, nothing changes
    public async Task WOM37_AC4_GivenNoViewOtherOrgAndOtherSite_WhenBulkPosted_Then403OrNotFoundWithoutHint()
    {
        var x = await SetupAsync(fx, "r7a-bulk-ac4");
        var b = await SetupAsync(fx, "r7a-bulk-ac4-b");
        var mine = await ApprovedAsync(x, "Bulk scope site 1 " + Stamp());
        var site2 = await ApprovedAsync(x, "Bulk scope site 2 " + Stamp(), x.S.Site2Room, [x.Site2Asset]);

        var requester = await R3bQa.UserAsync(fx, x, "REQ", "r7abreq");
        Assert.Equal(HttpStatusCode.Forbidden, (await BulkAsync(requester.Client, "reprioritize", [mine], new { priorityId = x.PrioUrgent })).StatusCode);

        var fromB = await BulkOkAsync(b.Admin, "reprioritize", [mine], new { priorityId = b.PrioUrgent });
        Assert.Equal("refused", Outcome(fromB, mine));
        Assert.Equal("not_found", (string?)ResultOf(fromB, mine)["code"]);

        var limited = await R3bQa.UserAsync(fx, x, "PLN", "r7ablim", x.O.Org.SiteId);
        var fromLimited = await BulkOkAsync(limited.Client, "reprioritize", [site2, Guid.CreateVersion7()], new { priorityId = x.PrioUrgent });
        var outOfSite = ResultOf(fromLimited, site2);
        var unknown = Results(fromLimited).Single(r => (string?)r["id"] != site2.ToString());
        Assert.Equal("not_found", (string?)outOfSite["code"]);
        Assert.Equal((string?)unknown["reason"], (string?)outOfSite["reason"]); // no hint that it exists

        Assert.Equal(x.PrioRoutine.ToString(), (string?)(await ViewAsync(x.Admin, mine))["priorityId"]);
        Assert.Equal(x.PrioRoutine.ToString(), (string?)(await ViewAsync(x.Admin, site2))["priorityId"]);
        Assert.Equal(0L, await AuditAsync(fx, x.Org, FieldChanged, site2));
    }

    [Fact] // checklist floor: no session 401; a malformed body (ids not an array) 400 or 422; Technician (no work_orders.edit) 403
    public async Task WOM37_GivenNoSessionMalformedOrNoEdit_WhenPosted_Then401Or4xxOr403()
    {
        var x = await SetupAsync(fx, "r7a-bulk-neg");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync(Bulk, BulkBody("reprioritize", [wo]))).StatusCode);
        var malformed = await x.Admin.PostAsync(Bulk, new { operation = "reprioritize", ids = "all", @params = new { priorityId = x.PrioUrgent } });
        Assert.True(malformed.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed ids: {(int)malformed.StatusCode}");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7abtec2");
        Assert.Equal(HttpStatusCode.Forbidden, (await BulkAsync(tec.Client, "reprioritize", [wo], new { priorityId = x.PrioUrgent })).StatusCode);
        Assert.Equal(x.PrioRoutine.ToString(), (string?)(await ViewAsync(x.Admin, wo))["priorityId"]);
    }
}
