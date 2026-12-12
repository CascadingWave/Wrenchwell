using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3b, WOM-09 assignment and the unassigned queue (spec 6.2 AS1-AS5, 6.1 WO9 assignee guard, 7.3, 8; contract F47).
/// Routes, bodies and reads: <see cref="R3bQa"/> B1-B6, B10, B11. Events (three segments): workorders.assignment.assigned,
/// .picked, .released, .reassigned, .assignee_deactivated.
/// WOM-09-AC2 "batch of ten orders" is the bulk screen (R7, scr-wom-bulk); this round proves the per-assignee half (one call,
/// each person or team evaluated separately, refusals listed while the rest succeed).
/// </summary>
public sealed class WorkOrderAssignmentTests(TestDatabase fx)
{
    private const string Assigned = "workorders.assignment.assigned";
    private const string Picked = "workorders.assignment.picked";
    private const string Released = "workorders.assignment.released";
    private const string Reassigned = "workorders.assignment.reassigned";
    private const string Deactivated = "workorders.assignment.assignee_deactivated";

    private async Task<(WoQa.Ctx X, R3bQa.U Pln, Guid Wo)> ApprovedByPlannerAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pat");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm), pln.Client);
        return (x, pln, wo);
    }

    // ============================================================================ AS2 pick (AC1, AC3)

    [Fact] // WOM-09-AC1: an unassigned order at the technician's site is in their queue; Pick assigns it to them, the planner is notified, workorders.assignment.picked is written; it leaves the queue
    public async Task WOM09_AC1_GivenUnassignedOrder_WhenTechnicianPicks_ThenAssignedNotifiedAuditedAndGoneFromQueue()
    {
        var (x, pln, wo) = await ApprovedByPlannerAsync("r3b-asg-pick");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "toni", x.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, x, "TEC", "olly", x.O.Org.SiteId);
        Assert.Contains(wo, await R3bQa.UnassignedAsync(tec.Client));

        await WoQa.OkAsync(await R3bQa.PickAsync(tec.Client, wo), "pick");

        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, x.Org, wo));
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, wo, user: tec.Id));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, x.Org, Picked, wo));
        var panel = (await WoQa.ViewAsync(pln.Client, wo))["assignees"]; // B12: the assignee panel data on the view
        Assert.True(panel is JsonArray a && a.Any(n => (string?)n!["name"] == tec.Name && (string?)n["userId"] == tec.Id.ToString()), $"assignees: {panel?.ToJsonString()}");
        Assert.True(await R3bQa.AnyWoNoticesAsync(fx, x.Org, pln.Id, wo) >= 1, "the planner (creator) is notified of the pick");
        Assert.DoesNotContain(wo, await R3bQa.UnassignedAsync(other.Client));
        Assert.DoesNotContain(wo, await R3bQa.UnassignedAsync(pln.Client));
    }

    [Fact] // WOM-09-AC3 / AS2: two technicians pick the same order at the same moment: one 200, the other 409 wo_already_taken naming the winner; exactly one assignment
    public async Task WOM09_AC3_GivenTwoSimultaneousPicks_WhenSent_ThenOneWinsOtherAlreadyTaken()
    {
        var (x, _, wo) = await ApprovedByPlannerAsync("r3b-asg-race");
        var a = await R3bQa.UserAsync(fx, x, "TEC", "ana", x.O.Org.SiteId);
        var b = await R3bQa.UserAsync(fx, x, "TEC", "ben", x.O.Org.SiteId);
        var rv = await R3bQa.RvAsync(a.Client, wo);

        var results = await Task.WhenAll(R3bQa.PickAsync(a.Client, wo, rv), R3bQa.PickAsync(b.Client, wo, rv));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        var loser = results.Single(r => r.StatusCode != HttpStatusCode.OK);
        var winner = results[0].StatusCode == HttpStatusCode.OK ? a : b;
        var body = await WoQa.RefusedAsync(loser, HttpStatusCode.Conflict, "wo_already_taken", "second pick");
        Assert.Contains($"Already taken by {winner.Name}", body!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.RowsAsync(fx, x.Org, wo));

        // a later pick (fresh row version) is refused the same way: never a silent double assignment
        var again = await R3bQa.PickAsync(winner == a ? b.Client : a.Client, wo, await R3bQa.RvAsync(x.Admin, wo));
        Assert.True(again.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"late pick: {(int)again.StatusCode}");
        Assert.Equal(1L, await R3bQa.RowsAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-09-AC3 (negative): without work_orders.pick 403; a technician of site 2 404; an organization B administrator 404; no session 401; nothing assigned
    public async Task WOM09_AC3_GivenNoPickRightOtherSiteOrgBOrAnonymous_WhenPicking_ThenRefusedAndNothingAssigned()
    {
        var (x, _, wo) = await ApprovedByPlannerAsync("r3b-asg-pickneg");
        var b = await WoQa.SetupAsync(fx, "r3b-asg-pickneg-b");
        var noPick = await R3bQa.RoleUserAsync(fx, x, "nopick", "work_orders.view", "work_orders.execute");
        var site2 = await R3bQa.UserAsync(fx, x, "TEC", "far", x.S.Site2);
        var rv = await R3bQa.RvAsync(x.Admin, wo);

        await WoQa.RefusedAsync(await R3bQa.PickAsync(noPick.Client, wo, rv), HttpStatusCode.Forbidden, null, "pick without pick right");
        await WoQa.RefusedAsync(await R3bQa.PickAsync(site2.Client, wo, rv), HttpStatusCode.NotFound, null, "pick from site 2");
        await WoQa.RefusedAsync(await R3bQa.PickAsync(b.Admin, wo, rv), HttpStatusCode.NotFound, null, "pick from organization B");
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).PostAsync($"{R3bQa.Base}/{wo}/pick", new { rowVersion = rv }), HttpStatusCode.Unauthorized, null, "anonymous pick");
        await WoQa.RefusedAsync(await R3bQa.PickAsync(x.Admin, Guid.NewGuid(), rv), HttpStatusCode.NotFound, null, "unknown order");
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, x.Org, wo));
        Assert.DoesNotContain(wo, await R3bQa.UnassignedAsync(site2.Client));
    }

    // ============================================================================ AS1 assign (AC2)

    [Fact] // WOM-09-AC2 (per assignee) / AS1: one call with a team and two people: the team and the person at the site are assigned; the person without access to the site is listed as refused; one assigned event per row
    public async Task WOM09_AC2_GivenTeamAndPeopleInOneCall_WhenAssigned_ThenEachEvaluatedAndRefusalListed()
    {
        var (x, pln, wo) = await ApprovedByPlannerAsync("r3b-asg-batch");
        var member = await R3bQa.UserAsync(fx, x, "TEC", "mel", x.O.Org.SiteId);
        var team = await Rb.TeamAsync(x.Admin, "Day shift", x.O.Org.SiteId, member.Id);
        var here = await R3bQa.UserAsync(fx, x, "TEC", "hal", x.O.Org.SiteId);
        var away = await R3bQa.UserAsync(fx, x, "TEC", "awa", x.S.Site2);

        var answer = await R3bQa.AssignOkAsync(pln.Client, wo, [here.Id, away.Id], team);

        Assert.Equal(2L, await R3bQa.ActiveRowsAsync(fx, x.Org, wo));
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, wo, team: team));
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, wo, user: here.Id));
        Assert.Equal(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, wo, user: away.Id));
        Assert.Contains(R3bQa.Refused(answer), r => (string?)r["userId"] == away.Id.ToString());
        Assert.Equal(2L, await R3bQa.AssignAuditAsync(fx, x.Org, Assigned, wo));
        Assert.DoesNotContain(wo, await R3bQa.UnassignedAsync(member.Client)); // assigned: not in the queue
    }

    [Fact] // AS1 guards and the endpoint checklist: a cancelled order 409; nobody chosen 422; a malformed body 400/422; without work_orders.assign 403; organization B 404; no session 401; a deactivated person is refused; nothing assigned
    public async Task WOM09_AS1_GivenSealedEmptyMalformedOrUnpermitted_WhenAssigned_ThenRefusedAndNothingWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-asg-neg");
        var b = await WoQa.SetupAsync(fx, "r3b-asg-neg-b");
        var (cancelled, _) = await WoQa.OrderInAsync(fx, x, "cancelled");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tia", x.O.Org.SiteId);
        var gone = await R3bQa.UserAsync(fx, x, "TEC", "gon", x.O.Org.SiteId);
        await R3bQa.DeactivateAsync(x.Admin, gone.Id);

        await WoQa.RefusedAsync(await R3bQa.AssignAsync(x.Admin, cancelled, [tec.Id]), HttpStatusCode.Conflict, null, "assign a cancelled order");
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(x.Admin, wo), (HttpStatusCode)422, null, "assign nobody");
        var malformed = await x.Admin.PostAsync($"{R3bQa.Base}/{wo}/assignments", new { userIds = "everyone", teamId = 12 });
        Assert.True(malformed.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed body: {(int)malformed.StatusCode}");
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(tec.Client, wo, [tec.Id]), HttpStatusCode.Forbidden, null, "assign without work_orders.assign");
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(b.Admin, wo, [tec.Id]), HttpStatusCode.NotFound, null, "assign from organization B");
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).PostAsync($"{R3bQa.Base}/{wo}/assignments", R3bQa.AssignBody([tec.Id])), HttpStatusCode.Unauthorized, null, "anonymous assign");

        var inactive = await x.Admin.PostAsync($"{R3bQa.Base}/{wo}/assignments", R3bQa.AssignBody([gone.Id]));
        if (inactive.StatusCode == HttpStatusCode.OK)
        {
            Assert.Contains(R3bQa.Refused((JsonNode.Parse(await inactive.Content.ReadAsStringAsync()) as JsonObject)!), r => (string?)r["userId"] == gone.Id.ToString());
        }
        else
        {
            Assert.True(inactive.StatusCode is (HttpStatusCode)422 or HttpStatusCode.Conflict, $"a deactivated person: {(int)inactive.StatusCode}");
        }

        Assert.Equal(0L, await R3bQa.RowsAsync(fx, x.Org, wo));
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, x.Org, cancelled));
        Assert.Equal(0L, await R3bQa.AssignAuditAsync(fx, x.Org, Assigned, wo));
    }

    // ============================================================================ AS3 release, AS4 reassign

    [Fact] // AS3: the assignee releases (released, back in the queue, workorders.assignment.released); another technician without assign cannot release (403)
    public async Task WOM09_AS3_GivenAssignee_WhenReleases_ThenReleasedAndBackInQueue()
    {
        var (x, _, wo) = await ApprovedByPlannerAsync("r3b-asg-release");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rae", x.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, x, "TEC", "oth", x.O.Org.SiteId);
        await WoQa.OkAsync(await R3bQa.PickAsync(tec.Client, wo), "pick");
        var row = await R3bQa.RowIdAsync(fx, x.Org, wo, user: tec.Id);

        // TEC scope (spec 8): the order is no longer in the queue, so another technician may not even see it (404) or is refused (403)
        var byOther = await R3bQa.ReleaseAsync(other.Client, wo, row);
        Assert.True(byOther.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"release by someone else: {(int)byOther.StatusCode}");
        Assert.StartsWith("active|", await R3bQa.RowAsync(fx, x.Org, row));

        await WoQa.OkAsync(await R3bQa.ReleaseAsync(tec.Client, wo, row), "release by the assignee");
        Assert.StartsWith("released|", await R3bQa.RowAsync(fx, x.Org, row));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, x.Org, Released, wo));
        Assert.Contains(wo, await R3bQa.UnassignedAsync(other.Client));
        Assert.Equal(1L, await R3bQa.RowsAsync(fx, x.Org, wo)); // kept, never deleted
    }

    [Fact] // AS4: reassign supersedes the old row (kept) and creates a new active row; workorders.assignment.reassigned; the planner without assign rights of organization B gets 404
    public async Task WOM09_AS4_GivenAssigned_WhenReassigned_ThenOldSupersededNewActiveAndAudited()
    {
        var (x, pln, wo) = await ApprovedByPlannerAsync("r3b-asg-reassign");
        var b = await WoQa.SetupAsync(fx, "r3b-asg-reassign-b");
        var first = await R3bQa.UserAsync(fx, x, "TEC", "fir", x.O.Org.SiteId);
        var second = await R3bQa.UserAsync(fx, x, "TEC", "sec", x.O.Org.SiteId);
        await R3bQa.AssignOkAsync(pln.Client, wo, [first.Id]);
        var oldRow = await R3bQa.RowIdAsync(fx, x.Org, wo, user: first.Id);

        await WoQa.RefusedAsync(await R3bQa.ReassignAsync(b.Admin, wo, oldRow, second.Id), HttpStatusCode.NotFound, null, "reassign from organization B");
        await WoQa.OkAsync(await R3bQa.ReassignAsync(pln.Client, wo, oldRow, second.Id), "reassign");

        Assert.StartsWith("superseded|", await R3bQa.RowAsync(fx, x.Org, oldRow));
        Assert.StartsWith("active|", await R3bQa.RowAsync(fx, x.Org, await R3bQa.RowIdAsync(fx, x.Org, wo, user: second.Id)));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, x.Org, Reassigned, wo));
    }

    // ============================================================================ AS5 deactivated assignee (AC4)

    [Fact] // WOM-09-AC4 / AS5: the assignee is deactivated; the job flags the row (assignee_inactive_at, assignee_deactivated audited), the order returns to the queue; the planner releases the flagged row (workorders.assignment.released)
    public async Task WOM09_AC4_GivenAssigneeDeactivated_WhenJobRuns_ThenFlaggedBackInQueueAndPlannerReleases()
    {
        var (x, pln, wo) = await ApprovedByPlannerAsync("r3b-asg-deact");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "lea", x.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, x, "TEC", "stay", x.O.Org.SiteId);
        await R3bQa.AssignOkAsync(pln.Client, wo, [tec.Id]);
        var row = await R3bQa.RowIdAsync(fx, x.Org, wo, user: tec.Id);
        Assert.DoesNotContain(wo, await R3bQa.UnassignedAsync(other.Client));

        await R3bQa.DeactivateAsync(x.Admin, tec.Id);
        await R3bQa.RunJobIfPresentAsync(R3bQa.DeactivatedJob, x.Org, TimeSpan.Zero);
        await R3bQa.RunJobIfPresentAsync(R3bQa.DeactivatedJob, x.Org, TimeSpan.Zero); // idempotent

        Assert.Equal("active|true|0", await R3bQa.RowAsync(fx, x.Org, row));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, x.Org, Deactivated, wo));
        Assert.Contains(wo, await R3bQa.UnassignedAsync(other.Client));

        await WoQa.OkAsync(await R3bQa.ReleaseAsync(pln.Client, wo, row, "Assignee left; back to the pool"), "planner releases the flagged row");
        Assert.StartsWith("released|", await R3bQa.RowAsync(fx, x.Org, row));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, x.Org, Released, wo));
    }

    // ============================================================================ WO9 start needs an assignee

    [Fact] // WO9: an unassigned order started by a technician with pick is taken by them (active row, picked); a supervisor starting an unassigned order becomes the assignee
    public async Task WOM09_WO9_GivenUnassigned_WhenTechnicianOrSupervisorStarts_ThenStarterBecomesAssignee()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-asg-start");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "sta", x.O.Org.SiteId);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "sup");
        var (byTec, _) = await WoQa.OrderInAsync(fx, x, "approved");
        var (bySup, _) = await WoQa.OrderInAsync(fx, x, "approved");

        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(tec.Client, byTec, "start"))["status"]);
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, byTec, user: tec.Id));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, x.Org, byTec));

        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(sup.Client, bySup, "start"))["status"]);
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, x.Org, bySup, user: sup.Id));
    }

    [Fact] // WO9 (negative): an order assigned to one technician cannot be started by another technician (403), nor by a technician of another team; a member of the assigned team can start it
    public async Task WOM09_WO9_GivenAssignedToOthers_WhenNonAssigneeStarts_ThenRefusedAndTeamMemberMayStart()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-asg-startneg");
        var owner = await R3bQa.UserAsync(fx, x, "TEC", "own", x.O.Org.SiteId);
        var stranger = await R3bQa.UserAsync(fx, x, "TEC", "str", x.O.Org.SiteId);
        var member = await R3bQa.UserAsync(fx, x, "TEC", "mem", x.O.Org.SiteId);
        var team = await Rb.TeamAsync(x.Admin, "Night shift", x.O.Org.SiteId, member.Id);
        var (personal, _) = await WoQa.OrderInAsync(fx, x, "approved");
        var (teamOrder, _) = await WoQa.OrderInAsync(fx, x, "approved");
        await R3bQa.AssignOkAsync(x.Admin, personal, [owner.Id]);
        await R3bQa.AssignOkAsync(x.Admin, teamOrder, team: team);

        var refused = await R3bQa.TransitionAsync(stranger.Client, personal, "start", await R3bQa.RvAsync(x.Admin, personal));
        Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a non-assignee starts: {(int)refused.StatusCode}");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, personal));
        var refusedTeam = await R3bQa.TransitionAsync(stranger.Client, teamOrder, "start", await R3bQa.RvAsync(x.Admin, teamOrder));
        Assert.True(refusedTeam.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a non-member starts a team order: {(int)refusedTeam.StatusCode}");

        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(member.Client, teamOrder, "start"))["status"]);
        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(owner.Client, personal, "start"))["status"]);
    }

    // ============================================================================ the unassigned queue

    [Fact] // spec 6.2 / 7.3: the queue lists Approved, Planned and Scheduled orders with no active assignee at the caller's sites only; Draft and In progress are not listed; organization B never
    public async Task WOM09_Queue_GivenStatusesSitesAndOrgs_WhenListed_ThenOnlyPickableAtOwnSites()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-asg-queue");
        var b = await WoQa.SetupAsync(fx, "r3b-asg-queue-b");
        var site1 = await R3bQa.UserAsync(fx, x, "TEC", "one", x.O.Org.SiteId);
        var site2 = await R3bQa.UserAsync(fx, x, "TEC", "two", x.S.Site2);
        var (draft, _) = await WoQa.OrderInAsync(fx, x, "draft");
        var (approved, _) = await WoQa.OrderInAsync(fx, x, "approved");
        var (planned, _) = await WoQa.OrderInAsync(fx, x, "planned");
        var (scheduled, _) = await WoQa.OrderInAsync(fx, x, "scheduled");
        var (started, _) = await WoQa.OrderInAsync(fx, x, "in_progress");
        var (far, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var (other, _) = await WoQa.OrderInAsync(fx, b, "approved");

        var mine = await R3bQa.UnassignedAsync(site1.Client);
        Assert.Contains(approved, mine);
        Assert.Contains(planned, mine);
        Assert.Contains(scheduled, mine);
        Assert.DoesNotContain(draft, mine);
        Assert.DoesNotContain(started, mine);
        Assert.DoesNotContain(far, mine);
        Assert.DoesNotContain(other, mine);
        var theirs = await R3bQa.UnassignedAsync(site2.Client);
        Assert.Contains(far, theirs);
        Assert.DoesNotContain(approved, theirs);
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).GetAsync($"{R3bQa.Base}?unassigned=true"), HttpStatusCode.Unauthorized, null, "anonymous queue");
    }

    [Fact] // performance floor (qa-engineer.md): with 30 unassigned orders at the site the queue answers within 3 seconds and lists them all
    public async Task WOM09_Perf_GivenThirtyUnassignedOrders_WhenQueueListed_ThenWithinThreshold()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-asg-perf");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prf", x.O.Org.SiteId);
        var ids = new List<Guid>();
        for (var i = 0; i < 30; i++) ids.Add((await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: $"Queue load {i:00}", type: x.TypeRoutinePm))).Id);

        var watch = Stopwatch.StartNew();
        var listed = await R3bQa.UnassignedAsync(tec.Client);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"queue answered in {watch.ElapsedMilliseconds} ms");
        Assert.All(ids, id => Assert.Contains(id, listed));
    }
}
