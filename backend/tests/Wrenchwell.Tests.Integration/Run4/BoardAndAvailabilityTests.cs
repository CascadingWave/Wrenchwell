using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6a;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6a, the board read model (PLN-01 read side) and availability with capacity (PLN-03 AC1-AC6; Functional Spec Planning v1 sections
/// 4.3, 6.2 AV1-AV3, 7.4, 7.6, 8, 10, 13 E1/E2/E14/E15/E16; forks K103, K104). Assumptions P1-P10 in R6aSupport. Also:
/// V1. Every test owns its organization (fresh key): the board shows at most max_rows (50) people, so a shared organization would push the
///     test's people off the grid.
/// V2. Capacity numbers are hours (decimals) per local day: availableHours = pattern - leave - closed site day; scheduledHours = estimated hours
///     of the person's orders that day (an unestimated order counts 0 and adds 1 to unestimated).
/// V3. People rows are keyed by user id, crew rows by team id, location rows by location id.
/// Red until the round exists.
/// </summary>
public sealed class BoardAndAvailabilityTests(TestDatabase fx)
{
    private static DateOnly Tue => NextWeekday(Today().AddDays(7), DayOfWeek.Tuesday);

    private static string Key(string test) => $"r4r6a-brd-{test}";

    // ============================================================================ board shape (K103)

    [Fact] // K103 / spec 7.4: week view by people: 7 local-date columns Monday first, the zone named, the assignee's row, the scheduled order's card (number, title, priority, safety, readiness not_checked, noEstimate false, start/end, rowKey, draggable true, rowVersion), the unscheduled order in the tray with the same card shape and not on the grid
    public async Task K103_GivenScheduledAndUnscheduledOrders_WhenWeekBoardRead_ThenColumnsRowsCardsAndTray()
    {
        var c = await CtxAsync(fx, Key("shape"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var scheduled = await OrderAsync(c, 3m);
        var unscheduled = await OrderAsync(c, 2m);
        await ScheduleOkAsync(c.Admin, scheduled, At(Tue, 8), assignee: ana.Id);

        var board = await BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);

        Assert.Equal(Chicago, S(board, "siteTzId"));
        var cols = ColumnKeys(board);
        Assert.Equal(7, cols.Length);
        Assert.StartsWith(Day(MondayOf(Tue)), cols[0], StringComparison.Ordinal);
        Assert.True(RowOf(board, ana.Id) is not null, "Ana has a row");
        var card = CardOf(board, scheduled);
        Assert.True(card is not null, "the scheduled order has a card");
        foreach (var k in new[] { "number", "title", "priority", "safety", "readiness", "breakIn", "noEstimate", "start", "end", "rowKey", "draggable", "rowVersion" })
            Assert.True(card!.ContainsKey(k), $"the card carries {k}: {card.ToJsonString()}");
        // R6b disclosed edit (K121): cards carry the evaluated readiness instead of "not_checked"; with parts unknown until Run 5 the order is never Ready
        var readinessNode = card!["readiness"];
        var overall = readinessNode is System.Text.Json.Nodes.JsonObject ro ? (string?)ro["overall"] : (string?)readinessNode;
        Assert.Contains(overall, new[] { "not_ready", "unknown" });
        Assert.Equal(ana.Id.ToString(), S(card!, "rowKey"));
        Assert.True(B(card!, "draggable"));
        Assert.False(B(card!, "noEstimate"));
        Assert.Equal(At(Tue, 8), Instant(card!["start"]));
        Assert.True(TrayCardOf(board, unscheduled) is not null, "the unscheduled order is in the tray");
        Assert.True(CardOf(board, unscheduled) is null, "the unscheduled order is not on the grid");
        Assert.True(TrayCardOf(board, scheduled) is null, "the scheduled order left the tray");
    }

    [Fact] // K103 / SC1 / E8: a scheduled order that was started and completed stays on the board as a card that is not draggable
    public async Task K103_GivenCompletedOrder_WhenBoardRead_ThenCardNotDraggable()
    {
        var c = await CtxAsync(fx, Key("terminal"));
        var wo = await OrderAsync(c, 1m);
        await ScheduleOkAsync(c.Admin, wo, At(Today().AddDays(1), 8));
        await WoQa.StepAsync(c.Admin, wo, "start");
        await WoQa.OkAsync(await R6aQa.CompleteViaCloseoutAsync(c.Admin, wo), "complete");

        var card = CardOf(await BoardOkAsync(c.Admin, "week", Today().AddDays(1), "people", c.Site), wo);

        Assert.True(card is not null, "the completed order is still on the board");
        Assert.False(B(card!, "draggable"));
    }

    [Fact] // K103: day view columns are the hours of the local day (24; 23 on the spring-forward Sunday); month view one column per local date of the month; rows=crews keys teams, rows=locations keys locations
    public async Task K103_GivenViewsAndRowKinds_WhenBoardRead_ThenColumnCountsAndRowKinds()
    {
        var c = await CtxAsync(fx, Key("views"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var team = await Rb.TeamAsync(c.Admin, "QA crew", c.Site, ana.Id);
        var wo = await OrderAsync(c, 2m);
        await ScheduleOkAsync(c.Admin, wo, At(Tue, 8), team: team);

        Assert.Equal(24, ColumnKeys(await BoardOkAsync(c.Admin, "day", Tue, "people", c.Site)).Length);
        var dst = R3Pm.SpringForwardAfter(Today());
        Assert.Equal(23, ColumnKeys(await BoardOkAsync(c.Admin, "day", dst, "people", c.Site)).Length);
        Assert.Equal(DateTime.DaysInMonth(Tue.Year, Tue.Month), ColumnKeys(await BoardOkAsync(c.Admin, "month", Tue, "people", c.Site)).Length);

        var crews = await BoardOkAsync(c.Admin, "week", Tue, "crews", c.Site);
        Assert.True(RowOf(crews, team) is not null, "the crew has a row on the crews board");
        Assert.True(CardOf(crews, wo) is not null, "the crew's order is on the crews board");
        var locations = await BoardOkAsync(c.Admin, "week", Tue, "locations", c.Site);
        Assert.Contains(Rows(locations), r => S(r, "kind") is "location" or "locations");
    }

    [Fact] // spec 7.4 / K103 / E15: a Technician gets 403 on the board; another organization's administrator asking for this site's board 404; a planner limited to the main site asking for Second Depot 404
    public async Task K103_GivenTechnicianOtherOrgOrOutOfSite_WhenBoardRead_Then403Or404()
    {
        var c = await CtxAsync(fx, Key("perm"));
        var other = await CtxAsync(fx, Key("perm-other"));
        var tec = await UserAsync(fx, c, "TEC", "tec");
        var siteA = await UserAsync(fx, c, "PLN", "sitea", c.Site);

        await R2Pm.ForbiddenAsync(await BoardAsync(tec.Client, "week", Tue, "people", c.Site), "technician board");
        await R2Pm.NotFoundAsync(await BoardAsync(other.Admin, "week", Tue, "people", c.Site), "other org board");
        await R2Pm.NotFoundAsync(await BoardAsync(siteA.Client, "week", Tue, "people", c.Site2), "out-of-site board");
        await BoardOkAsync(siteA.Client, "week", Tue, "people", c.Site); // control
    }

    // ============================================================================ PLN-03 capacity

    [Fact] // PLN-03-AC1 / SC5 / E1: Ana works 8 h on Tuesday with 6 h booked; a 4 h order to her that day saves (no confirm asked) with guard capacity_warned; the board shows 10 h scheduled, 8 h available
    public async Task PLN03_AC1_GivenOverAllocation_WhenScheduled_ThenWarnsSavesAndStripShowsNumbers()
    {
        var c = await CtxAsync(fx, Key("over"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        var six = await OrderAsync(c, 6m);
        var four = await OrderAsync(c, 4m);
        await ScheduleOkAsync(c.Admin, six, At(Tue, 8), assignee: ana.Id);

        await ScheduleOkAsync(c.Admin, four, At(Tue, 10), assignee: ana.Id);

        var change = Assert.Single(await ChangesAsync(fx, c.Org, four));
        Assert.Contains(GCapacity, Guards(change));
        Assert.Equal("moved", S(change, "outcome"));
        var board = await BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);
        var cell = CapacityOn(board, RowOf(board, ana.Id)!, Tue);
        Assert.True(cell is not null, "Ana's capacity cell on Tuesday");
        Assert.Equal(8m, Hours(cell!, "availableHours"));
        Assert.Equal(10m, Hours(cell!, "scheduledHours"));
        Assert.False(B(cell!, "capacityNotSet"));
    }

    [Fact] // PLN-03-AC2 / SC6 / E2: Ben is on leave Wednesday: scheduling him that day answers 409 schedule_confirm_required naming leave_overlap_confirmed (nothing written); with the confirm it saves with the guard; his Wednesday shows 0 h available
    public async Task PLN03_AC2_GivenLeaveDay_WhenScheduled_ThenConfirmThenSavedWithFlag()
    {
        var c = await CtxAsync(fx, Key("leave"));
        var ben = await UserAsync(fx, c, "TEC", "ben");
        await WorkingHoursOkAsync(c.Admin, ben.Id, c.Site, Today());
        var wed = Tue.AddDays(1);
        await AddAvailabilityOkAsync(c.Admin, Leave(ben.Id, c.Site, wed, await LeaveTypeAsync(fx, c.Org)));
        var wo = await OrderAsync(c, 2m);

        await ConfirmRequiredAsync(await ScheduleAtAsync(c.Admin, wo, At(wed, 9), assignee: ben.Id), "leave day without confirm", GLeave);
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);

        await ScheduleOkAsync(c.Admin, wo, At(wed, 9), assignee: ben.Id, confirm: [GLeave]);

        Assert.Contains(GLeave, Guards(Assert.Single(await ChangesAsync(fx, c.Org, wo))));
        var board = await BoardOkAsync(c.Admin, "week", wed, "people", c.Site);
        Assert.Equal(0m, Hours(CapacityOn(board, RowOf(board, ben.Id)!, wed)!, "availableHours"));
    }

    [Fact] // PLN-03-AC3 / AV1 / spec 7.6: Ana has three orders on Thursday; a Supervisor enters leave for Thursday: 201, scheduling.availability.created once (no leave reason in the payload), the three cards are flagged, each planner recipient gets ONE schedule_leave_overlap notice, and nothing moves (starts unchanged, no schedule_change row)
    public async Task PLN03_AC3_GivenBookedDay_WhenLeaveEntered_ThenCardsFlaggedOneDigestNothingMoves()
    {
        var c = await CtxAsync(fx, Key("overlap"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var sup = await UserAsync(fx, c, "SUP", "sup");
        await UserAsync(fx, c, "PLN", "pln");
        await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        var thu = Tue.AddDays(2);
        var orders = new List<Guid>();
        foreach (var h in new[] { 8, 10, 13 })
        {
            var wo = await OrderAsync(c, 1m);
            await ScheduleOkAsync(c.Admin, wo, At(thu, h), assignee: ana.Id);
            orders.Add(wo);
        }

        var entry = await AddAvailabilityOkAsync(sup.Client, Leave(ana.Id, c.Site, thu, await LeaveTypeAsync(fx, c.Org), reason: "Family matter (synthetic private reason)"));

        var id = R1b.Id(entry);
        Assert.Equal(1L, await EntityAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityCreated, id));
        Assert.DoesNotContain("Family matter", await EntityAuditTextAsync(fx, c.Org, SchedulingEvents.AvailabilityCreated, id), StringComparison.Ordinal);
        var board = await BoardOkAsync(c.Admin, "week", thu, "people", c.Site);
        foreach (var wo in orders)
        {
            var card = CardOf(board, wo);
            Assert.True(card is not null, "the booked order is still on Thursday");
            Assert.True(card!.Any(kv => kv.Key.Contains("leave", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v && v.TryGetValue<bool>(out var b) && b),
                $"the card is flagged for leave (P7): {card.ToJsonString()}");
            Assert.Equal(1L, await ChangeCountAsync(fx, c.Org, wo));
        }

        Assert.Equal(new[] { At(thu, 8), At(thu, 10), At(thu, 13) }, await Task.WhenAll(orders.Select(async o => Instant((await OrderRowAsync(fx, c.Org, o))["scheduled_start"]))));
        var notices = await NoticesPerRecipientAsync(fx, c.Org, NLeaveOverlap);
        Assert.True(notices.Count > 0, "a planner got the leave-overlap notice");
        Assert.All(notices.Values, n => Assert.Equal(1L, n));
    }

    [Fact] // PLN-03-AC4 / spec 7.6: a person with no working-hours template: capacity not set and no overload warning, even with orders booked (no capacity_warned guard)
    public async Task PLN03_AC4_GivenNoTemplate_WhenBoardRead_ThenCapacityNotSetAndNoWarning()
    {
        var c = await CtxAsync(fx, Key("notset"));
        var cara = await UserAsync(fx, c, "TEC", "cara");
        var wo = await OrderAsync(c, 12m);

        await ScheduleOkAsync(c.Admin, wo, At(Tue, 8), assignee: cara.Id);

        Assert.DoesNotContain(GCapacity, Guards(Assert.Single(await ChangesAsync(fx, c.Org, wo))));
        var board = await BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);
        var cell = CapacityOn(board, RowOf(board, cara.Id)!, Tue);
        Assert.True(cell is not null, "Cara's capacity cell");
        Assert.True(B(cell!, "capacityNotSet"));
    }

    [Fact] // E1 / E9 / spec 7.6: an unestimated order counts 0 h and is flagged (unestimated 1, card noEstimate true, end = start + the default block); a closed site day leaves 0 h available
    public async Task PLN03_GivenUnestimatedOrderAndClosedDay_WhenBoardRead_ThenCountedZeroFlaggedAndClosedDayZero()
    {
        var c = await CtxAsync(fx, Key("unest"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        var wo = await OrderAsync(c, hours: null);
        await ScheduleOkAsync(c.Admin, wo, At(Tue, 9), assignee: ana.Id);
        var fri = Tue.AddDays(3);
        await R5Ins.ClosedDayAsync(c.Admin, c.Site, fri);

        var board = await BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);

        var cell = CapacityOn(board, RowOf(board, ana.Id)!, Tue)!;
        Assert.Equal(0m, Hours(cell, "scheduledHours"));
        Assert.Equal(1, (int?)cell["unestimated"]);
        Assert.True(B(CardOf(board, wo)!, "noEstimate"));
        Assert.Equal(0m, Hours(CapacityOn(board, RowOf(board, ana.Id)!, fri)!, "availableHours"));
        Assert.Equal(8m, Hours(cell, "availableHours"));
    }

    [Fact] // K104 / spec 7.6: crew capacity = sum of members (two members with 8 h on Tuesday -> 16 h)
    public async Task PLN03_GivenCrewOfTwo_WhenCrewBoardRead_ThenCapacityIsTheSum()
    {
        var c = await CtxAsync(fx, Key("crew"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var ben = await UserAsync(fx, c, "TEC", "ben");
        await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        await WorkingHoursOkAsync(c.Admin, ben.Id, c.Site, Today());
        var team = await Rb.TeamAsync(c.Admin, "QA crew", c.Site, ana.Id, ben.Id);

        var board = await BoardOkAsync(c.Admin, "week", Tue, "crews", c.Site);

        Assert.Equal(16m, Hours(CapacityOn(board, RowOf(board, team)!, Tue)!, "availableHours"));
    }

    [Fact] // PLN-03-AC6 / E14 / E16: a planner limited to the main site sees only main-site people; a Second Depot person (and that person's hours) is in no row of the main site's board
    public async Task PLN03_AC6_GivenSiteLimitedPlanner_WhenCapacityRead_ThenOnlyHisSitePeople()
    {
        var c = await CtxAsync(fx, Key("scope"));
        var siteA = await UserAsync(fx, c, "PLN", "sitea", c.Site);
        var mainTec = await UserAsync(fx, c, "TEC", "maintec", c.Site);
        var depotTec = await UserAsync(fx, c, "TEC", "depottec", c.Site2);
        await WorkingHoursOkAsync(c.Admin, mainTec.Id, c.Site, Today());
        await WorkingHoursOkAsync(c.Admin, depotTec.Id, c.Site2, Today());

        var board = await BoardOkAsync(siteA.Client, "week", Tue, "people", c.Site);

        Assert.True(RowOf(board, mainTec.Id) is not null, "the main-site technician has a row");
        Assert.True(RowOf(board, depotTec.Id) is null, "the Second Depot technician is not on the main-site board");
        Assert.DoesNotContain(depotTec.Id.ToString(), board.ToJsonString(), StringComparison.Ordinal);
    }

    // ============================================================================ availability CRUD (AV1-AV3) and privacy

    [Fact] // AV1-AV3 / K104: an overlapping working-hours template for the same person and site is refused (409 or 422, nothing written); edit with the row version (edited audited, stale 412); remove with a reason (removed, removed_reason, removed audited, the entry stays readable); remove without a reason 422
    public async Task AV_GivenEntries_WhenOverlappedEditedAndRemoved_ThenRefusedAuditedAndStillReadable()
    {
        var c = await CtxAsync(fx, Key("crud"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var id = await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        Assert.Equal(1L, await EntityAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityCreated, id));

        var overlap = await AddAvailabilityAsync(c.Admin, WorkingHours(ana.Id, c.Site, Today().AddDays(10)));
        Assert.True(overlap.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"overlapping hours refused: {(int)overlap.StatusCode} {await overlap.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await AvailabilityCountAsync(fx, c.Org, ana.Id));

        var rv = (int)(await AvailabilityRowAsync(fx, c.Org, id))["row_version"]!;
        await OkAsync(await EditAvailabilityAsync(c.Admin, id, WorkingHours(ana.Id, c.Site, Today(), start: "07:00", end: "15:00"), rv), "edit hours");
        Assert.Equal(1L, await EntityAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityEdited, id));
        await R1b.StatusAsync(await EditAvailabilityAsync(c.Admin, id, WorkingHours(ana.Id, c.Site, Today(), start: "06:00", end: "14:00"), rv), HttpStatusCode.PreconditionFailed, "stale edit");

        await R1b.FieldErrorAsync(await RemoveAvailabilityAsync(c.Admin, id, reason: null), "remove without a reason", "reason");
        await OkAsync(await RemoveAvailabilityAsync(c.Admin, id), "remove");

        var row = await AvailabilityRowAsync(fx, c.Org, id);
        Assert.Equal("removed", S(row, "state"));
        Assert.Equal("Entered for the wrong person (synthetic)", S(row, "removed_reason"));
        Assert.Equal(1L, await EntityAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityRemoved, id));
        var list = await R1b.OkAsync(await ListAvailabilityAsync(c.Admin, ana.Id, Today(), Today().AddDays(30)), "list availability");
        var listed = R5Ins.ItemsOf(list).FirstOrDefault(x => S(x, "id") == id.ToString());
        Assert.True(listed is not null, "the removed entry stays readable");
        Assert.Equal("removed", S(listed!, "state"));
    }

    [Fact] // spec 4.3 ruling R-P5 / K104: the leave reason is visible to a scheduling.availability holder (GET availability) and never on the board of a viewer without it (Auditor: "Absent" and the type only); the Auditor cannot read the availability route (403)
    public async Task K104_GivenLeaveWithReason_WhenReadWithAndWithoutAvailabilityRight_ThenReasonHiddenFromViewer()
    {
        var c = await CtxAsync(fx, Key("private"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var auditor = await UserAsync(fx, c, "AUD", "aud");
        var planner = await UserAsync(fx, c, "PLN", "pln");
        await WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today());
        const string Secret = "Medical appointment QA-PRIVATE-7731";
        await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, c.Site, Tue, await LeaveTypeAsync(fx, c.Org), reason: Secret));

        var withRight = await (await ListAvailabilityAsync(planner.Client, ana.Id, Today(), Today().AddDays(30))).Content.ReadAsStringAsync();
        Assert.Contains(Secret, withRight, StringComparison.Ordinal);
        var board = await BoardOkAsync(auditor.Client, "week", Tue, "people", c.Site);
        Assert.DoesNotContain("QA-PRIVATE-7731", board.ToJsonString(), StringComparison.Ordinal);
        await R2Pm.ForbiddenAsync(await ListAvailabilityAsync(auditor.Client, ana.Id, Today(), Today().AddDays(30)), "auditor reads availability");
    }

    [Fact] // PLN-03-AC5 / spec 8 / E13: a Technician and a planner-like role without scheduling.availability are refused a leave entry (403, nothing written); another organization's administrator editing or removing this entry gets 404 and it is unchanged
    public async Task PLN03_AC5_GivenNoRightOrOtherOrg_WhenLeaveWritten_Then403Or404AndNothingWritten()
    {
        var c = await CtxAsync(fx, Key("avperm"));
        var other = await CtxAsync(fx, Key("avperm-other"));
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var noRight = await RoleUserAsync(fx, c, "moveonly", "scheduling.view", "scheduling.move", "work_orders.view");
        var leaveType = await LeaveTypeAsync(fx, c.Org);

        await R2Pm.ForbiddenAsync(await AddAvailabilityAsync(ana.Client, Leave(ana.Id, c.Site, Tue, leaveType)), "technician leave");
        await R2Pm.ForbiddenAsync(await AddAvailabilityAsync(noRight.Client, Leave(ana.Id, c.Site, Tue, leaveType)), "no scheduling.availability");
        Assert.Equal(0L, await AvailabilityCountAsync(fx, c.Org, ana.Id));

        var id = R1b.Id(await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, c.Site, Tue, leaveType)));
        var rv = (int)(await AvailabilityRowAsync(fx, c.Org, id))["row_version"]!;
        await R2Pm.NotFoundAsync(await EditAvailabilityAsync(other.Admin, id, Leave(ana.Id, c.Site, Tue.AddDays(1), leaveType), rv), "other org edit");
        await R2Pm.NotFoundAsync(await RemoveAvailabilityAsync(other.Admin, id), "other org remove");
        Assert.Equal("active", S(await AvailabilityRowAsync(fx, c.Org, id), "state"));
        Assert.Equal(rv, (int)(await AvailabilityRowAsync(fx, c.Org, id))["row_version"]!);
    }
}
