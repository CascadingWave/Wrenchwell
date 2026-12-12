using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4a, WOM-14 failed-step follow-up and notify (Checklists spec 7.4, 7.5, 5.1 ST6; contract F57; ruling B1-11: built in,
/// the shared creation routine of WOM-32, not the rules engine). Red until the round exists. Assumptions C9 and C13 in
/// R4aQa.cs. The child order is read in SQL (source, parent_work_order_id, parent_step_id, work_order_origin_step) because the
/// R1 view does not carry the parent link. Photos "by reference" are not asserted (a check step carries no photo; the photo
/// carry-over needs the R4b execute screen's multi-step dialog) - noted for Gate 4.
/// </summary>
public sealed class FailedStepFollowUpTests(TestDatabase fx)
{
    private static Dictionary<string, object?> FollowUpCheck(string label, Guid[]? notifyRoles = null, string onFail = "follow_up") =>
        Step("check", label, onFail: onFail, notifyRoles: notifyRoles);

    private async Task<(WoQa.Ctx X, Guid Template, Guid Wo)> FailedOrderAsync(string key, IEnumerable<Dictionary<string, object?>> steps, Guid? asset = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Follow-up " + key), steps);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset ?? x.PlainAsset]), t));
        return (x, t, wo);
    }

    private Task<string> ChildAsync(WoQa.Ctx x, Guid child) =>
        fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT w.source || '|' || coalesce(w.parent_work_order_id::text, '') || '|' || coalesce(w.parent_step_id::text, '') || '|' || w.status
                || '|' || w.site_id::text || '|' || coalesce(w.description, '') || '|' || w.type_id::text || '|' || w.planned_work::text
            FROM app.work_order w WHERE w.id = @w
            """, ("w", child)));

    private Task<long> OriginsAsync(WoQa.Ctx x, Guid child) =>
        fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_origin_step WHERE work_order_id = @w", ("w", child));

    // ============================================================================ WOM-14-AC1

    [Fact] // WOM-14-AC1: Create follow-up on a failed step makes one order through WorkOrderCreation (source failed_step) linked to the parent and the step, carrying the step label and note, on the same asset and site, type Corrective, with the follow-up events on both sides
    public async Task WOM14_AC1_GivenFailedStep_WhenFollowUpCreated_ThenLinkedChildWithContextAndEvents()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-ac1", [FollowUpCheck("Mechanical seal dry")]);
        var step = await StepIdAsync(x.Admin, wo, "Mechanical seal dry");
        await RecordOkAsync(x.Admin, wo, step, "failed", note: "Weeping at the gland, 1 drop per second");
        var parentRv = WoQa.Rv(await WoQa.ViewAsync(x.Admin, wo));

        var child = await FollowUpOkAsync(x.Admin, wo, step);
        var row = (await ChildAsync(x, child)).Split('|');
        Assert.Equal("failed_step", row[0]);
        Assert.Equal(wo.ToString(), row[1]);
        Assert.Equal(step.ToString(), row[2]);
        Assert.Contains(row[3], new[] { "draft", "approved" });
        var parent = await WoQa.ViewAsync(x.Admin, wo);
        Assert.Equal((string?)parent["siteId"], row[4]);
        Assert.Contains("Mechanical seal dry", row[5], StringComparison.Ordinal);
        Assert.Contains("Weeping at the gland", row[5], StringComparison.Ordinal);
        Assert.Equal(x.TypeCorrective.ToString(), row[6]);
        Assert.Equal("false", row[7]); // planned_work false (spec 7.4)

        var childView = await WoQa.ViewAsync(x.Admin, child);
        Assert.Equal("failed_step", (string?)childView["source"]);
        Assert.Equal([x.PlainAsset], childView["assets"]!.AsArray().Select(a => Guid.Parse((string)a!["assetId"]!)).ToArray());
        Assert.Equal(1L, await OriginsAsync(x, child));
        Assert.Equal(child.ToString(), (await StepRowAsync(fx, x.Org, step)).Split('|')[7]);
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "workorders.workorder.follow_up_created", child));
        Assert.Equal(1L, await StepAuditAsync(fx, x.Org, "checklists.step.follow_up_created", wo));
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "workorders.workorder.created", child));
        Assert.Contains("failed_step", await WoQa.AuditTextAsync(fx, x.Org, "workorders.workorder.created", child), StringComparison.Ordinal);
        Assert.True(await AllNoticesAsync(fx, x.Org, "work_order_follow_up_created", child, wo) >= 1, "the order's planner/supervisor is told (F57)");
        Assert.True(WoQa.Rv(await WoQa.ViewAsync(x.Admin, wo)) >= parentRv);
    }

    [Fact] // ST6 guard: a follow-up is offered only from a failed step - a passed or pending step is refused (409) and nothing is created
    public async Task WOM14_GivenPassedOrPendingStep_WhenFollowUpAsked_ThenRefused()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-notfailed", [FollowUpCheck("Passed one"), FollowUpCheck("Pending one")]);
        var passed = await StepIdAsync(x.Admin, wo, "Passed one");
        await RecordOkAsync(x.Admin, wo, passed, "passed");
        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");

        Assert.Equal(HttpStatusCode.Conflict, (await FollowUpAsync(x.Admin, wo, passed)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FollowUpAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Pending one"))).StatusCode);
        Assert.Equal(before, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
    }

    // ============================================================================ WOM-14-AC2

    [Fact] // WOM-14-AC2: a step configured to notify the Supervisor role notifies the supervisors at the order's site once (in-app; email logged), and nobody at another site or in another organization
    public async Task WOM14_AC2_GivenNotifyRoles_WhenStepFails_ThenSiteScopedPeopleNotifiedOnce()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-fu-ac2");
        var b = await WoQa.SetupAsync(fx, "r4a-fu-ac2-b");
        var supRole = await fx.RoleIdAsync(x.Org, BaselineRoles.Supervisor);
        var here = await R3bQa.UserAsync(fx, x, "SUP", "suphere");
        var site2 = await R3bQa.UserAsync(fx, x, "SUP", "supaway", x.S.Site2);
        var orgB = await R3bQa.UserAsync(fx, b, "SUP", "supb");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Notify round"), [FollowUpCheck("Relief valve lifts", [supRole], onFail: "notify")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var step = await StepIdAsync(x.Admin, wo, "Relief valve lifts");

        await RecordOkAsync(x.Admin, wo, step, "failed", note: "Stuck shut");
        await RecordOkAsync(x.Admin, wo, step, "failed", note: "Stuck shut, rechecked"); // a revision to the same result notifies no one again

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "checklist_step_failed", here.Id, wo, step));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, "checklist_step_failed", site2.Id, wo, step));
        Assert.Equal(0L, await fx.CountAsync(b.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'checklist_step_failed' AND n.recipient_user_id = @u
            """, ("u", orgB.Id)));
        var deliveries = await R3bQa.DeliveriesAsync(fx, x.Org, "checklist_step_failed", here.Id, wo);
        var stepDeliveries = await R3bQa.DeliveriesAsync(fx, x.Org, "checklist_step_failed", here.Id, step);
        Assert.Contains(deliveries.Concat(stepDeliveries), d => d.StartsWith("email", StringComparison.Ordinal));
        Assert.Equal(0L, await OrdersBySourceAsync(fx, x.Org, "failed_step")); // notify only: no follow-up created silently
    }

    // ============================================================================ WOM-14-AC3

    [Fact] // WOM-14-AC3: an open follow-up for the same asset and source step definition is offered (409 follow_up_exists with its id) instead of a new one; a new one only on an explicit choice
    public async Task WOM14_AC3_GivenOpenFollowUpForSameAssetAndStep_WhenAnotherFailure_ThenExistingOffered()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-fu-ac3");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Duplicate guard"), [FollowUpCheck("Impeller rub")]);
        var (first, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var s1 = await StepIdAsync(x.Admin, first, "Impeller rub");
        await RecordOkAsync(x.Admin, first, s1, "failed");
        var existing = await FollowUpOkAsync(x.Admin, first, s1);

        var (second, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var s2 = await StepIdAsync(x.Admin, second, "Impeller rub");
        await RecordOkAsync(x.Admin, second, s2, "failed");
        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");

        var offered = await WoQa.RefusedAsync(await FollowUpAsync(x.Admin, second, s2), HttpStatusCode.Conflict, "follow_up_exists", "duplicate guard");
        Assert.Equal(existing.ToString(), (string?)offered?["existingWorkOrderId"]);
        Assert.Equal(before, await OrdersBySourceAsync(fx, x.Org, "failed_step"));

        var fresh = await FollowUpOkAsync(x.Admin, second, s2, createNew: true);
        Assert.NotEqual(existing, fresh);
        Assert.Equal(before + 1, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
    }

    [Fact] // WOM-14-AC3: a user without work_orders.create gets 403 on Create follow-up and nothing is created; unauthenticated 401; organization B 404
    public async Task WOM14_AC3_GivenNoCreatePermission_WhenFollowUpAsked_Then403AndNothingCreated()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-perm", [FollowUpCheck("Bearing hot")]);
        var b = await WoQa.SetupAsync(fx, "r4a-fu-perm-b");
        var step = await StepIdAsync(x.Admin, wo, "Bearing hot");
        await RecordOkAsync(x.Admin, wo, step, "failed");
        var noCreate = await R3bQa.RoleUserAsync(fx, x, "exec", "work_orders.view", "work_orders.execute", "work_orders.pick", "checklists.view");
        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");

        Assert.Equal(HttpStatusCode.Forbidden, (await FollowUpAsync(noCreate.Client, wo, step)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await FollowUpAsync(new ApiClient(fx.Api), wo, step)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpAsync(b.Admin, wo, step)).StatusCode);
        Assert.Equal(before, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
        Assert.Equal(string.Empty, (await StepRowAsync(fx, x.Org, step)).Split('|')[7]);
    }

    // ============================================================================ WOM-14-AC4

    [Fact] // WOM-14-AC4: three failed steps selected make exactly one follow-up linked to all three (three origin rows; each step carries the link)
    public async Task WOM14_AC4_GivenThreeFailedSteps_WhenOneFollowUpCreated_ThenOneOrderLinkedToThree()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-ac4", [FollowUpCheck("Guard cracked"), FollowUpCheck("Belt frayed"), FollowUpCheck("Base bolt loose")]);
        var ids = new List<Guid>();
        foreach (var label in new[] { "Guard cracked", "Belt frayed", "Base bolt loose" })
        {
            var id = await StepIdAsync(x.Admin, wo, label);
            await RecordOkAsync(x.Admin, wo, id, "failed");
            ids.Add(id);
        }

        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");
        var child = await FollowUpOkAsync(x.Admin, wo, ids[0], others: [ids[1], ids[2]]);

        Assert.Equal(before + 1, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
        Assert.Equal(3L, await OriginsAsync(x, child));
        foreach (var id in ids) Assert.Equal(child.ToString(), (await StepRowAsync(fx, x.Org, id)).Split('|')[7]);
        Assert.Equal(ids[0].ToString(), (await ChildAsync(x, child)).Split('|')[2]); // the header holds the first
        var description = (await ChildAsync(x, child)).Split('|')[5];
        foreach (var label in new[] { "Guard cracked", "Belt frayed", "Base bolt loose" }) Assert.Contains(label, description, StringComparison.Ordinal);
    }

    [Fact] // spec 7.4: the other selected steps must be failed steps of the same order - a passed step or another order's step is refused and nothing is created
    public async Task WOM14_AC4_GivenOtherStepNotFailedOrForeign_WhenFollowUpCreated_ThenRefused()
    {
        var (x, t, wo) = await FailedOrderAsync("r4a-fu-ac4neg", [FollowUpCheck("Failed here"), FollowUpCheck("Passed here")]);
        var failed = await StepIdAsync(x.Admin, wo, "Failed here");
        var passed = await StepIdAsync(x.Admin, wo, "Passed here");
        await RecordOkAsync(x.Admin, wo, failed, "failed");
        await RecordOkAsync(x.Admin, wo, passed, "passed");
        var (otherWo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        var foreign = await StepIdAsync(x.Admin, otherWo, "Failed here");
        await RecordOkAsync(x.Admin, otherWo, foreign, "failed");
        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");

        Assert.True((int)(await FollowUpAsync(x.Admin, wo, failed, others: [passed])).StatusCode is 409 or 422);
        Assert.True((int)(await FollowUpAsync(x.Admin, wo, failed, others: [foreign])).StatusCode is 404 or 409 or 422);
        Assert.Equal(before, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
    }

    // ============================================================================ WOM-14-AC5

    [Fact] // WOM-14-AC5: Create follow-up tapped twice (same client operation id) makes exactly one order; a later call for the same step returns the same child (idempotent per step)
    public async Task WOM14_AC5_GivenDoubleTap_WhenFollowUpSentTwice_ThenExactlyOneOrder()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-ac5", [FollowUpCheck("Vibration high")]);
        var step = await StepIdAsync(x.Admin, wo, "Vibration high");
        await RecordOkAsync(x.Admin, wo, step, "failed");
        var before = await OrdersBySourceAsync(fx, x.Org, "failed_step");
        var op = Guid.CreateVersion7().ToString();

        var first = await FollowUpOkAsync(x.Admin, wo, step, op: op);
        var replay = await FollowUpOkAsync(x.Admin, wo, step, op: op);
        var later = await FollowUpOkAsync(x.Admin, wo, step);

        Assert.Equal(first, replay);
        Assert.Equal(first, later);
        Assert.Equal(before + 1, await OrdersBySourceAsync(fx, x.Org, "failed_step"));
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "workorders.workorder.follow_up_created", first));
    }

    // ============================================================================ sealed parent

    [Fact] // F57: the follow-up never modifies a sealed parent - from a closed order the child is still created (linked through work_order_origin_step) and the parent and its step rows are unchanged
    public async Task WOM14_GivenClosedParent_WhenFollowUpCreated_ThenChildMadeAndParentUntouched()
    {
        var (x, _, wo) = await FailedOrderAsync("r4a-fu-sealed", [FollowUpCheck("Corrosion on frame", onFail: "follow_up")]);
        var step = await StepIdAsync(x.Admin, wo, "Corrosion on frame");
        await RecordOkAsync(x.Admin, wo, step, "failed", note: "Surface rust");
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w", ("w", wo)), commit: true);
        var parentBefore = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT row_version::text || '|' || status FROM app.work_order WHERE id = @w", ("w", wo)));
        var stepBefore = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT row_version::text FROM app.work_order_step WHERE id = @s", ("s", step)));

        var child = await FollowUpOkAsync(x.Admin, wo, step);

        Assert.Equal(1L, await OriginsAsync(x, child));
        Assert.Equal(parentBefore, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT row_version::text || '|' || status FROM app.work_order WHERE id = @w", ("w", wo))));
        Assert.Equal(stepBefore, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT row_version::text FROM app.work_order_step WHERE id = @s", ("s", step))));
    }
}
