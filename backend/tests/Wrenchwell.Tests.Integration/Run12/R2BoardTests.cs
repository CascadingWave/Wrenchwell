using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2c (QA, red first): SAF-53 the permit board (Addendum S17 (k) (l), S25, S26, S3, S37; forks F526, F531-like scoping, F548): GET /permits
/// board rows per site with site-local end time, minutes left, entrants count and the "past end, not cancelled" state; PermitReminderJobs lead
/// reminders to the enterer, the slot 1 signer and the site Supervisor role holders; PermitExpiryJobs past-end alerts for work order, asset and
/// location permits, repeated once a day until cancelled (workorders.permit.past_end_alert_sent once per permit per day); the dashboard list
/// tile permit_board registered. Contract: R12PermitR2cSupport.cs N1 to N3 (R12PermitSupport.cs M1 to M7). Synthetic data only; the world's
/// IClock is the database clock (N1). Red today: GET /permits does not exist, the reminders go to the enterer only and the expiry alerts only
/// in-progress work orders.
/// </summary>
public sealed class R2BoardTests(TestDatabase fx)
{
    private static string Q(Guid site, string? more = null) => $"siteId={site}" + (more is null ? string.Empty : "&" + more);

    // ============================================================================ AC1 board rows

    [Fact] // SAF-53-AC1: at Plant 1, P-0060 (cse_entry, Tank T-4, supervisor Dana, ends in 120 minutes, two entrants_added entries) shows the subject, the supervisor, the end as site-local "h:mm AM CDT", 119 to 120 minutes left, entrants 2, state current; pending P-0061 shows pending with the named supervisor
    public async Task SAF53_AC1_GivenCurrentAndPending_WhenBoardRead_ThenRowsWithTimeLeftAndEntrants()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac1");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p60 = await CurrentCseAsync(fx, w, v1, "P-0060");
        await DbTimesAsync(fx, w.X.Org, p60, -120, 120);
        await R12Rec.CreatedAsync(await EntryAsync(w.Pat.Client, p60, EntryBody("entrants_added", "K. Holt")), "first entrant added");
        await R12Rec.CreatedAsync(await EntryAsync(w.Pat.Client, p60, EntryBody("entrants_added", "M. Ruiz")), "second entrant added");
        var p61 = await CseAsync(w, v1, "P-0061");

        var rows = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South));
        var r60 = R12Prc.RowOf(rows, p60);
        Assert.True(r60 is not null, $"P-0060 is on the board: {new JsonArray([.. rows.Select(r => r.DeepClone())]).ToJsonString()}");
        var expires = Ts(await RowAsync(fx, w.X.Org, p60), "expires_at")!.Value;
        Assert.Equal("P-0060", R9Calc.S(r60, "permitNumber"));
        Assert.Equal(Cse, R9Calc.S(r60, "templateCode"));
        Assert.Equal("asset", R9Calc.S(r60, "subjectKind"));
        Assert.Equal("Tank T-4", R9Calc.S(r60, "subjectName"));
        Assert.Equal(w.Dana.Id, R9Calc.G(r60, "supervisorUserId"));
        Assert.Equal(w.Dana.Name, R9Calc.S(r60, "supervisorName"));
        Assert.Equal("current", R9Calc.S(r60, "status"));
        Assert.Equal("current", R9Calc.S(r60, "boardState"));
        Assert.Equal(LocalText(expires), R9Calc.S(r60, "expiresAtLocal"));
        var left = (int?)r60!["minutesLeft"];
        Assert.True(left is 119 or 120, $"minutes left by the database clock: {left}");
        Assert.Equal(2, (int?)r60["entrantsCount"]);
        Assert.Equal(w.X.South, R9Calc.G(r60, "siteId"));

        var r61 = R12Prc.RowOf(rows, p61);
        Assert.True(r61 is not null, "P-0061 (pending) is on the board");
        Assert.Equal("pending", R9Calc.S(r61, "status"));
        Assert.Equal("pending", R9Calc.S(r61, "boardState"));
        Assert.Equal(w.Dana.Id, R9Calc.G(r61, "supervisorUserId"));
    }

    [Fact] // SAF-53 design: an expired permit not cancelled is listed first as past_end_not_cancelled (S37: still open), then by least time left; a cancelled permit is not on the board; status, templateId and subjectKind filter the rows
    public async Task SAF53_AC1_GivenMixedStates_WhenBoardRead_ThenPastEndFirstAndFiltersApply()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ord");
        var v1 = await PublishedAsync(fx, w, Cse);
        var hot = await PublishedAsync(fx, w, HotInternal);
        var late = await CurrentCseAsync(fx, w, v1, "P-0062");
        await DbTimesAsync(fx, w.X.Org, late, -300, -10);
        await R5.PermitExpiryAsync(w.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, w.X.Org, late));
        var soon = await CurrentCseAsync(fx, w, v1, "P-0063");
        await DbTimesAsync(fx, w.X.Org, soon, -100, 20);
        var later = await CurrentCseAsync(fx, w, v1, "P-0064");
        await DbTimesAsync(fx, w.X.Org, later, -10, 200);
        var gone = await CurrentCseAsync(fx, w, v1, "P-0065");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, gone, "Work complete"), "cancel P-0065");
        var hotPermit = await CurrentHotAsync(fx, w, hot, w.Tank, "P-0066", basis: null);
        var wo = await OrderAsync(fx, w, w.Tank);
        var woPermit = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0067", CseValues(w), 240), "work-order permit P-0067"));

        var rows = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South));
        Assert.Equal("past_end_not_cancelled", R9Calc.S(R12Prc.RowOf(rows, late), "boardState"));
        Assert.Equal("expired", R9Calc.S(R12Prc.RowOf(rows, late), "status"));
        Assert.True((int?)R12Prc.RowOf(rows, late)!["minutesLeft"] < 0, "past the end: negative minutes left");
        Assert.Equal(0, R12Prc.IndexOf(rows, late));
        Assert.True(R12Prc.IndexOf(rows, soon) < R12Prc.IndexOf(rows, later), "least time left before more time left");
        Assert.Null(R12Prc.RowOf(rows, gone));

        var pending = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South, "status=pending"));
        Assert.Equal([woPermit], pending.Select(r => R9Calc.G(r, "id")!.Value).ToArray());
        var hotOnly = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South, $"templateId={await TemplateIdAsync(fx, w.X.Org, HotInternal)}"));
        Assert.Equal([hotPermit], hotOnly.Select(r => R9Calc.G(r, "id")!.Value).ToArray());
        var onOrders = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South, "subjectKind=work_order"));
        Assert.Equal([woPermit], onOrders.Select(r => R9Calc.G(r, "id")!.Value).ToArray());
        Assert.Equal(wo, R9Calc.G(R12Prc.RowOf(onOrders, woPermit), "workOrderId"));
    }

    [Fact] // SAF-53 performance floor: 30 open permits at Plant 1 answer the board within 3 seconds (recorded, not a load test)
    public async Task SAF53_Perf_GivenThirtyPermits_WhenBoardRead_ThenWithinThreshold()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-perf");
        var v1 = await PublishedAsync(fx, w, Cse);
        for (var i = 0; i < 30; i++) await CseAsync(w, v1, $"P-1{i:000}");
        await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South)); // warm
        var sw = Stopwatch.StartNew();
        var rows = await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South));
        sw.Stop();
        Assert.NotEmpty(rows);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"GET /permits answered in {sw.ElapsedMilliseconds} ms (threshold 3000 ms)");
    }

    // ============================================================================ AC4 isolation

    [Fact] // SAF-53-AC4: Bravo's administrator and an Alpha user outside Plant 1 get 404 (same body as an unknown permit) for the Plant 1 filter and for the permit id, and see no Alpha row without a filter; NC1 a Plant 1 user reads the rows (200); NC2 creates a permit (201); no session 401; a user without work_orders.view 403
    public async Task SAF53_AC4_GivenOutsiders_WhenBoardRead_Then404SameBody_NC()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-iso");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0060");
        var bravo = await BravoAsync(fx, "b-iso");

        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo administrator"), (w.X.OutOfSite, "Alpha user outside Plant 1") })
        {
            var unknown = await UnknownPermitBodyAsync(c);
            Assert.Equal(unknown, await R5.NotFoundAsync(await R12Prc.BoardAsync(c, Q(w.X.South)), $"{who}: board filtered on Plant 1"));
            Assert.Equal(unknown, await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{p}"), $"{who}: the permit id"));
            Assert.Null(R12Prc.RowOf(await R12Prc.BoardRowsAsync(c), p));
        }

        Assert.NotNull(R12Prc.RowOf(await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South)), p)); // NC1
        Assert.NotNull(R12Prc.RowOf(await R12Prc.BoardRowsAsync(w.Luis.Client), p)); // NC1 without a filter
        var created = await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0061", CseValues(w), 240));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode); // NC2

        var anonymous = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await R12Prc.BoardAsync(anonymous, Q(w.X.South))).StatusCode);
        var clerk = await R4P.PersonAsync(fx, w.X, "Nora", [w.X.South], "reports.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await R12Prc.BoardAsync(clerk.Client, Q(w.X.South))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await R12Prc.BoardAsync(w.Luis.Client, "siteId=not-a-site")).StatusCode);
    }

    // ============================================================================ AC2 past-end alerts

    [Fact] // SAF-53-AC2: P-0062 on an asset (no work order) passes its end: the expiry job alerts Luis (enterer), Dana (slot 1 signer) and the site Supervisor once each with one workorders.permit.past_end_alert_sent; a rerun the same day adds none; the next day one more each; after the cancel none; Pat (not involved) never
    public async Task SAF53_AC2_GivenAssetPermitPastEnd_WhenExpiryRunsDaily_ThenOneAlertPerRecipientPerDayUntilCancelled()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac2");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0062");
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        Guid[] people = [w.Luis.Id, w.Dana.Id, sup.Id];

        await R5.PermitExpiryAsync(w.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, w.X.Org, p));
        foreach (var u in people) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, w.Pat.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
        Assert.Equal("past_end_not_cancelled", R9Calc.S(R12Prc.RowOf(await R12Prc.BoardRowsAsync(w.Luis.Client, Q(w.X.South)), p), "boardState"));

        await R5.PermitExpiryAsync(w.X.Org, Now.AddMinutes(19)); // 12:20 the same day
        foreach (var u in people) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));

        await R12Prc.ClaimsBackAsync(fx, p); // N1: the next day
        await R5.PermitExpiryAsync(w.X.Org, Now.AddDays(1));
        foreach (var u in people) Assert.Equal(2L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(2L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));

        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Forgot to close"), "Dana cancels the past-end permit");
        await R12Prc.ClaimsBackAsync(fx, p);
        await R5.PermitExpiryAsync(w.X.Org, Now.AddDays(1));
        foreach (var u in people) Assert.Equal(2L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(2L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
    }

    [Fact] // SAF-53 design (S17 k): the past-end alert covers a permit on a work order that is NOT in progress and a permit on a location (the old alert covered in-progress orders only): one alert row each, the site Supervisor notified about each
    public async Task SAF53_AC2_GivenWorkOrderAndLocationPermits_WhenPastEnd_ThenAlertedToo()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac2k");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var pw = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0068", CseValues(w), 240), "work-order permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, pw, 1), "Dana signs P-0068");
        var loc = await R12Prc.LocationOfAsync(fx, w.X.Org, w.Tank);
        var pl = await CreateOkAsync(w.Luis.Client, PermitBody(v1, "location_node", loc, "P-0069", CseValues(w), 240), "location permit");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, pl, 1), "Dana signs P-0069");
        await DbTimesAsync(fx, w.X.Org, pw, -241, -1);
        await DbTimesAsync(fx, w.X.Org, pl, -241, -1);

        await R5.PermitExpiryAsync(w.X.Org, Now);
        foreach (var p in new[] { pw, pl })
        {
            Assert.Equal("expired", await StatusAsync(fx, w.X.Org, p));
            Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
            Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, sup.Id));
            Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, w.Dana.Id));
        }
    }

    // ============================================================================ AC3 lead reminders

    [Fact] // SAF-53-AC3: version lead 30 minutes, P-0060 ends in 29 minutes: the reminder sweep notifies Dana (slot 1 signer) and the site Supervisor in addition to Luis (enterer), once each; a second sweep adds none
    public async Task SAF53_AC3_GivenLeadDue_WhenReminderSweeps_ThenSupervisorsToo()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac3");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0060");
        await DbTimesAsync(fx, w.X.Org, p, -200, 29);

        await R5.PermitReminderAsync(w.X.Org, Now);
        foreach (var u in new[] { w.Luis.Id, w.Dana.Id, sup.Id }) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, w.Pat.Id));
        await R5.PermitReminderAsync(w.X.Org, Now.AddMinutes(1), times: 2);
        foreach (var u in new[] { w.Luis.Id, w.Dana.Id, sup.Id }) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.True(await AuditAsync(fx, w.X.Org, R12Prc.ReminderSent, p) >= 1, "the reminder is audited (workorders.permit.reminder_sent)");
    }

    // ============================================================================ AC5 pack-off

    [Fact] // SAF-53-AC5 (PEN-52, S37): switching the permit family off at Plant 1 is refused while P-0062 is past its end and not cancelled (the refusal names it); after the cancel the switch succeeds
    public async Task SAF53_AC5_GivenExpiredNotCancelled_WhenPackOff_ThenRefusedUntilCancelled()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac5");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0062");
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        await R5.PermitExpiryAsync(w.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, w.X.Org, p));

        var off = await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "off", w.X.South, "Plant 1 stops confined-space work (QA)");
        var body = await off.Content.ReadAsStringAsync();
        Assert.False(off.IsSuccessStatusCode, $"pack-off refused while a permit is past its end and not cancelled: {(int)off.StatusCode} {body}");
        Assert.Contains("P-0062", body, StringComparison.Ordinal);

        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Forgot to close"), "Dana cancels P-0062");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "off", w.X.South, "Plant 1 stops confined-space work (QA)"), "pack-off after the cancel");
    }

    // ============================================================================ AC6 atomicity and idempotency

    [Fact] // SAF-53-AC6: while the past-end alert's audit row cannot be written the job sends no notice about the permit; the rerun sends exactly one per recipient with one audit row; two concurrent runs add nothing
    public async Task SAF53_AC6_GivenAlertAuditFailsOnce_WhenRerun_ThenOneAlertNoNoticeWithoutAudit()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-ac6");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0062");
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        Guid[] people = [w.Luis.Id, w.Dana.Id, sup.Id];

        await WithAuditRefusedForAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p, async () =>
        {
            await R5.PermitExpiryAsync(w.X.Org, Now);
            return 0;
        });
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
        foreach (var u in people) Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));

        await R5.PermitExpiryAsync(w.X.Org, Now.AddMinutes(1));
        foreach (var u in people) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
        await R5.PermitExpiryAsync(w.X.Org, Now.AddMinutes(2), times: 2);
        foreach (var u in people) Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, u));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.PastEndAlertSent, p));
    }

    // ============================================================================ dashboard tile (S25, F508)

    [Fact] // SAF-53 design / S25: the list tile permit_board is registered: a dashboard with {kind list, ref permit_board} is created (201) and its tile links to /permits
    public async Task SAF53_Tile_GivenPermitBoardListTile_WhenDashboardCreated_ThenRegistered()
    {
        var w = await R12Prc.NowWorldAsync(fx, "b-tile");
        var res = await R9Calc.OpPostAsync(w.X.AdminA, $"{R12Prm.V1}/reports/dashboards", new Dictionary<string, object?>
        {
            ["name"] = "Plant 1 permits (QA)", ["description"] = "Open permits", ["tiles"] = new object[] { new Dictionary<string, object?> { ["kind"] = "list", ["ref"] = "permit_board", ["settings"] = new { } } },
        });
        var body = await R9Calc.OkAsync(res, "create a dashboard with the permit_board list tile");
        var tile = (body["tiles"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(t => R9Calc.S(t, "ref") == "permit_board");
        Assert.True(tile is not null, $"the dashboard carries the permit_board tile: {body.ToJsonString()}");
        Assert.Equal("/permits", R9Calc.S(tile, "link"));
    }
}
