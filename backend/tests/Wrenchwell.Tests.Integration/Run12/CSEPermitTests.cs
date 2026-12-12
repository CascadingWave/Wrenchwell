using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop, permits (QA30 writer C, red first; head 3b26a0b9): Compliance/Security report gate4\cse_report.md CSE-3,
/// CSE-4, CSE-5, CSE-22 (with the permit half of ruling F1064) and the CSE-33 permit visibility sub-items, under the Developer rulings F1058,
/// F1059 and F1064 (dev_status.md Gate 4). The cancel-side findings (CSE-6, CSE-15, CSE-20 and the F1064 cancel guard order) are in
/// CSEPermitCancelTests. QA contract (each lives here once; the Developer honours it or raises it):
/// C3 (F1058, legal hard stop). A person-supplied work_ended_at must lie between the permit's issued_at and the database clock now (plus the
///     2-minute device tolerance): otherwise 422 work_ended_at_invalid and nothing is written - on POST /permits/{id}/entries (C3a before the
///     issue, C3c in the future) and in the cancel body (C3b, the cancel refused, the permit stays current). C3d (guard): an anchor inside the
///     window is recorded and the cancel after the wait passes. C3e (cross-org, guard): Bravo gets the unknown-id answer on both paths.
/// C4 (F1059, legal hard stop). The version-less POST /work-orders/{id}/permits refuses every PACK template: a pack template whose versions
///     are drafts only answers 409 permit_template_not_published (C4a cse_entry, C4b hot_work_covered) and stores no permit; with a published
///     version the Run 9 422 permit_version_required stays (C4c guard). C4d (guard): an organization's own template without versions still
///     takes the Run 3 route (201). C4e (cross-org, guard): Bravo gets 404 and no permit is stored.
/// C5 (CSE-5, legal hard stop). The start gate honours the hot-work selector: on an order of an asset flagged covered, a hot_work_internal
///     panel item is either refused when saved or blocks the start as a hard stop (409 wo_gate_blocked even with a gate reason, C5a); the
///     converse - a hot_work_covered item on an unflagged asset - is either refused when saved or satisfied by the selector's internal permit
///     (C5b). C5c (guard): a covered item with a current covered permit starts. C5d (cross-org, guard): Bravo's panel edit is 404.
/// C22 (CSE-22, F1064). PUT /permits/{id} (UpdateFieldsAsync), POST /permits/{id}/links (LinkAsync) and POST .../links/{linkId}/end
///     (EndLinkAsync) run the person-only guard: an import replay (a person of the site behind it) is refused 403
///     regulated_action_person_only with exactly one records.regulatedaction.refused row and nothing changes (C22a-c). C22d: linking a permit to
///     a work order at a site where the caller holds work_orders.view only is refused (403 or 404) and no link row is written; C22e (guard):
///     the same caller links to an order of their own site. C22f (cross-org, guard): Bravo gets the unknown-id answer.
/// C33 (CSE-33 permit sub-items, QA reading of S21-style site scope): a depends_on child at a site the caller cannot see is not shown by
///     number or as a child item in GET /permits/{id}/cancel-preview (C33a), in the cancel refusal (C33b) or in GET /permits/{id} children[]
///     (C33c); the mobile feed does not carry a permit of another site linked to the order (C33d). C33e (guard): an administrator of both sites
///     sees the child. C33f (cross-org, guard): Bravo's preview is the unknown-id 404.
/// World: R12Prc.NowWorldAsync (IClock = the database clock + 30 minutes, N1); Plant 1 = South (America/Chicago). Synthetic data only.
/// </summary>
public sealed class CSEPermitTests(TestDatabase fx)
{
    private const string WorkEndedInvalid = "work_ended_at_invalid";
    private const string NotPublished = "permit_template_not_published";
    private const string GateBlocked = "wo_gate_blocked";

    // a sync replay is not driven here: through the service it fails today at save (DbUpdateException) before any guard, so it is no clean red (QA30 A-C3)
    public static TheoryData<string> Replays() => new() { "import_batch" };

    // ------------------------------------------------------------------------------------------- set-up

    private sealed record Hot(World W, Guid Covered, Guid Internal, Guid Pump, Guid Bench);

    /// <summary>Both hot work templates published; "Reactor feed pump P-101" flagged covered, "Shop bench" not.</summary>
    private async Task<Hot> HotAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-" + key);
        var covered = await PublishedAsync(fx, w, HotCovered);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA30)"), "flag P-101 covered");
        return new Hot(w, covered, internalV, pump, bench);
    }

    /// <summary>A current covered hot work permit on P-101 (fire watch condition true) issued 60 minutes ago by the database clock, ending in 6 hours.</summary>
    private async Task<Guid> HotIssuedAsync(Hot h, string number)
    {
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, number);
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360);
        return p;
    }

    private static object[] AnchorBody(DateTimeOffset ended) => [EntryBody("work_ended_at", Iso(ended))];

    private Task<string> TemplateNameAsync(Guid org, Guid template) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.permit_template WHERE id = @t", ("t", template)));

    private Task<long> LiveItemsAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_safety_item WHERE work_order_id = @w AND removed_at IS NULL", ("w", wo));

    private Task<long> LinksAsync(Guid org, Guid permit) => fx.CountAsync(org, "SELECT count(*) FROM app.permit_link WHERE permit_id = @p", ("p", permit));

    private Task<long> OpenLinksAsync(Guid org, Guid permit) => fx.CountAsync(org, "SELECT count(*) FROM app.permit_link WHERE permit_id = @p AND ended_at IS NULL", ("p", permit));

    private static Task<HttpResponseMessage> LinkOrderAsync(ApiClient c, Guid permit, Guid wo) =>
        R9Calc.OpPostAsync(c, $"{Permits}/{permit}/links", new Dictionary<string, object?> { ["targetKind"] = "work_order", ["targetId"] = wo, ["linkKind"] = "covers" });

    private static async Task<int> PermitRvAsync(ApiClient c, Guid permit) => (int)(await GetAsync(c, permit))["rowVersion"]!;

    // ================================================================================= C3 work_ended_at window (F1058)

    [Fact] // C3a (red): work_ended_at entered 60 minutes BEFORE the permit's issue -> 422 work_ended_at_invalid; no anchor entry, no clock (today 201 and the fire watch starts in the past)
    public async Task C3_GivenAnchorBeforeIssue_WhenEntered_Then422NoClock()
    {
        var h = await HotAsync("c3a");
        var p = await HotIssuedAsync(h, "P-3001");
        var res = await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-120));
        await R9Calc.RefusedAsync(res, 422, WorkEndedInvalid, null, "work ended an hour before the permit was issued");
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3b (red, sibling path - the cancel body): cancel 2 minutes after issue with work_ended_at "2026-01-01T00:00:00Z" in the body -> 422 work_ended_at_invalid; the permit stays current, no entry (today 200 cancelled: the 30-minute fire watch skipped)
    public async Task C3_GivenBackdatedAnchorInCancelBody_WhenCancelled_Then422StaysCurrent()
    {
        var h = await HotAsync("c3b");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-3002");
        var res = await CancelAsync(h.W.Ivan.Client, p, "Weld complete", entries: AnchorBody(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        await R9Calc.RefusedAsync(res, 422, WorkEndedInvalid, null, "cancel with a back-dated work ended in the body");
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3c (red): work_ended_at 90 minutes after the database clock now (beyond the 2-minute device tolerance) -> 422 work_ended_at_invalid; no entry, no clock (today 201)
    public async Task C3_GivenAnchorInFuture_WhenEntered_Then422()
    {
        var h = await HotAsync("c3c");
        var p = await HotIssuedAsync(h, "P-3003");
        await R9Calc.RefusedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(90)), 422, WorkEndedInvalid, null, "work ended in the future");
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3d (guard): issued 60 minutes ago, work ended 40 minutes ago (inside the window) -> 201, one clock at ended + 30; the cancel after the wait -> 200 cancelled
    public async Task C3_Sibling_GivenAnchorInsideWindow_WhenEnteredThenCancelled_ThenOk()
    {
        var h = await HotAsync("c3d");
        var p = await HotIssuedAsync(h, "P-3004");
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-40)), "work ended 40 minutes ago");
        Assert.Single(await ClocksAsync(fx, h.W.X.Org, p));
        await R9Calc.OkAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete"), "cancel after the fire watch");
        Assert.Equal("cancelled", await StatusAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3e cross-org (guard): Bravo's administrator records a back-dated work ended and cancels with one in the body -> the unknown-id answer on both; Alpha's permit current, no entry
    public async Task C3_CrossOrg_GivenBravo_WhenBackdatedAnchor_ThenUnknownId()
    {
        var h = await HotAsync("c3x");
        var p = await HotIssuedAsync(h, "P-3005");
        var b = await BravoAsync(fx, "cse-c-c3x");
        var unknown = await UnknownPermitBodyAsync(b.AdminA);
        Assert.Equal(unknown, await R5.NotFoundAsync(await WorkEndedAsync(b.AdminA, p, (await DbNowAsync(fx)).AddMinutes(-120)), "Bravo records work ended"));
        Assert.Equal(unknown, await R5.NotFoundAsync(await CancelAsync(b.AdminA, p, "Weld complete", entries: AnchorBody(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))), "Bravo cancels"));
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p));
    }

    // ================================================================================= C3 lower-bound device tolerance (F1114)
    // Run 12 Gate 4 regression triage (Developer ruling F1114, legal hard stop kept): the F1058 window's lower bound takes the same 2-minute device
    // tolerance as the upper bound, so an end of work entered at minute resolution in the issue minute (up to 59 s before the stored issued_at)
    // is recorded; an end more than 2 minutes before the issue is still 422; the wait counts from the recorded end. Regression: run12-r2 demo
    // (gate4\regression_a3fbc95a.md, "Hot work ended at" typed as the site-local minute of now, refused 422).

    /// <summary>The permit's stored issued_at (UTC).</summary>
    private Task<DateTimeOffset> IssuedAtAsync(Guid org, Guid permit) =>
        fx.AsAppAsync(org, async c => new DateTimeOffset(DateTime.SpecifyKind(
            await Sql.ScalarAsync<DateTime>(c, "SELECT issued_at FROM app.work_order_permit WHERE id = @p", ("p", permit)), DateTimeKind.Utc)));

    /// <summary>A current covered hot work permit issued at the database clock now (ending in 6 hours) and its stored issued_at.</summary>
    private async Task<(Guid Permit, DateTimeOffset Issued)> HotIssuedNowAsync(Hot h, string number)
    {
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, number);
        await DbTimesAsync(fx, h.W.X.Org, p, 0, 360);
        return (p, await IssuedAtAsync(h.W.X.Org, p));
    }

    [Fact] // C3f (red, F1114): issued at the database now; work_ended_at 90 seconds before the stored issue (inside the 2-minute device tolerance, a minute-resolution entry in the issue minute) -> 201, one clock (today 422 work_ended_at_invalid)
    public async Task C3_GivenAnchorWithinToleranceBeforeIssue_WhenEntered_Then201OneClock()
    {
        var h = await HotAsync("c3f");
        var (p, issued) = await HotIssuedNowAsync(h, "P-3006");
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, issued.AddSeconds(-90)), "work ended 90 s before the stored issue");
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Single(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3f2 (red, F1114, the run12-r2 shape): work_ended_at = the issue instant truncated to its minute (seconds dropped, as a minute-resolution form sends it) -> 201
    public async Task C3_GivenAnchorAtIssueMinute_WhenEntered_Then201()
    {
        var h = await HotAsync("c3f2");
        var (p, issued) = await HotIssuedNowAsync(h, "P-3009");
        var minute = new DateTimeOffset(issued.Year, issued.Month, issued.Day, issued.Hour, issued.Minute, 0, TimeSpan.Zero);
        // the truncated minute is up to 59.999 s before the stored issue; make the case non-trivial when the issue fell on second 0
        if (issued - minute < TimeSpan.FromSeconds(1)) minute = minute.AddSeconds(-1);
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, minute), "work ended in the issue minute (minute resolution)");
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
    }

    [Fact] // C3g (guard, sibling, F1114): work_ended_at 3 minutes before the stored issue (beyond the 2-minute tolerance) -> still 422 work_ended_at_invalid; no entry, no clock
    public async Task C3_Sibling_GivenAnchorBeyondToleranceBeforeIssue_WhenEntered_Then422()
    {
        var h = await HotAsync("c3g");
        var (p, issued) = await HotIssuedNowAsync(h, "P-3007");
        await R9Calc.RefusedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, issued.AddMinutes(-3)), 422, WorkEndedInvalid, null, "work ended 3 minutes before the issue");
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C3h cross-org (guard, F1114): Bravo's administrator records work ended 60 s before the issue of Alpha's permit -> the unknown-id answer; no entry
    public async Task C3_CrossOrg_GivenBravo_WhenAnchorWithinTolerance_ThenUnknownId()
    {
        var h = await HotAsync("c3h");
        var (p, issued) = await HotIssuedNowAsync(h, "P-3008");
        var b = await BravoAsync(fx, "cse-c-c3h");
        var unknown = await UnknownPermitBodyAsync(b.AdminA);
        Assert.Equal(unknown, await R5.NotFoundAsync(await WorkEndedAsync(b.AdminA, p, issued.AddSeconds(-60)), "Bravo records work ended"));
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p));
    }

    // ================================================================================= C4 version-less route (F1059)

    private static Task<HttpResponseMessage> VersionlessAsync(ApiClient c, Guid wo, Guid template, string number, DateTimeOffset expires) =>
        R9Calc.OpPostAsync(c, $"{R12Prm.V1}/work-orders/{wo}/permits", new Dictionary<string, object?>
        {
            ["id"] = null, ["permitTemplateId"] = template, ["permitTemplateVersionId"] = null, ["templateGroup"] = null, ["permitNumber"] = number,
            ["issuedAt"] = null, ["expiresAt"] = expires,
        });

    [Theory] // C4a / C4b (red): the permit family on, its templates drafts only; Luis posts a version-less cse_entry / hot_work_covered permit expiring in 300 days -> 409 permit_template_not_published, no permit stored (today 201 current, no fields, no signature)
    [InlineData(Cse)]
    [InlineData(HotCovered)]
    public async Task C4_GivenDraftOnlyPackTemplate_WhenVersionlessPermitAdded_Then409NotPublished(string code)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-c4a" + code[..3]);
        var template = await TemplateIdAsync(fx, w.X.Org, code);
        var wo = await OrderAsync(fx, w, w.Tank);
        var res = await VersionlessAsync(w.Luis.Client, wo, template, "P-4001", (await DbNowAsync(fx)).AddDays(300));
        await R9Calc.RefusedAsync(res, 409, NotPublished, null, $"a version-less {code} permit on a draft-only pack template");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-4001"));
    }

    [Fact] // C4c (guard): with cse_entry v1 published the version-less route still refuses (422 permit_version_required, or 409) and stores nothing
    public async Task C4_Sibling_GivenPublishedPackTemplate_WhenVersionless_ThenRefused()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-c4c");
        await PublishedAsync(fx, w, Cse);
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var res = await VersionlessAsync(w.Luis.Client, wo, template, "P-4002", (await DbNowAsync(fx)).AddDays(300));
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict, $"refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-4002"));
    }

    [Fact] // C4d (guard, the allowed path): an organization's own permit template without versions still takes the Run 3 version-less route (201 current)
    public async Task C4_Sibling_GivenOrganizationTemplateWithoutVersions_WhenVersionless_Then201()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-c4d");
        var (own, _) = await R4bQa.PermitTemplateAsync(w.X.AdminA, "Roof access (QA30)", legallyRequired: false);
        var wo = await OrderAsync(fx, w, w.Tank);
        var res = await VersionlessAsync(w.Luis.Client, wo, own, "P-4003", (await DbNowAsync(fx)).AddHours(8));
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the Run 3 route: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await PermitsNumberedAsync(fx, w.X.Org, "P-4003"));
    }

    [Fact] // C4e cross-org (guard): Bravo's administrator posts a version-less permit on Alpha's order with Alpha's draft-only cse_entry -> 404, no permit in Alpha
    public async Task C4_CrossOrg_GivenBravo_WhenVersionlessOnAlphaOrder_Then404()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-c4x");
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var b = await BravoAsync(fx, "cse-c-c4x");
        Assert.Equal(HttpStatusCode.NotFound, (await VersionlessAsync(b.AdminA, wo, template, "P-4004", (await DbNowAsync(fx)).AddDays(300))).StatusCode);
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-4004"));
    }

    // ================================================================================= C5 start gate and the selector (CSE-5)

    private async Task<HttpResponseMessage> PanelAsync(Hot h, Guid wo, Guid template) =>
        await R4bQa.PutSafetyItemsAsync(h.W.X.AdminA, wo, [R4aQa.Safety("permit", await TemplateNameAsync(h.W.X.Org, template), permitTemplate: template)]);

    private static Task<HttpResponseMessage> StartAsync(ApiClient c, Guid wo, string? gateReason) => R12Proc.MoveAsync(c, wo, "start", gateReason);

    [Fact] // C5a (red): an order on P-101 (flagged covered) with a hot_work_internal panel item and no permit: the item is refused when saved, or Pat's start with a gate reason is 409 wo_gate_blocked (hard) and the order stays approved (today: started on the soft item)
    public async Task C5_GivenInternalItemOnFlaggedAsset_WhenStartedWithReason_ThenHardStop()
    {
        var h = await HotAsync("c5a");
        var wo = await OrderAsync(fx, h.W, h.Pump, "Weld the pump bracket");
        var internalT = await TemplateIdAsync(fx, h.W.X.Org, HotInternal);
        var put = await PanelAsync(h, wo, internalT);
        if (!put.IsSuccessStatusCode) return; // the fix that refuses a panel item disagreeing with the selector (CSE fix, option 2)
        await R12Prc.ReadyAsync(h.W, wo, h.W.Pat);
        var res = await StartAsync(h.W.Pat.Client, wo, "Welder on site, permit to follow (QA30)");
        await R9Calc.RefusedAsync(res, 409, GateBlocked, null, "start a covered-process order on the internal item with a reason");
        Assert.Equal("approved", await fx.DbStatusAsync(h.W.X.Org, wo));
    }

    [Fact] // C5b (red, converse): an order on the unflagged bench with a hot_work_covered panel item: the item is refused when saved, or the selector's internal permit (by group, current) satisfies it and Pat starts without a reason (today 409 wo_gate_blocked for ever: a covered permit cannot be issued for the bench)
    public async Task C5_GivenCoveredItemOnUnflaggedAsset_WhenInternalPermitCurrent_ThenStartsOrItemRefused()
    {
        var h = await HotAsync("c5b");
        var wo = await OrderAsync(fx, h.W, h.Bench, "Weld the bench frame");
        var coveredT = await TemplateIdAsync(fx, h.W.X.Org, HotCovered);
        var put = await PanelAsync(h, wo, coveredT);
        if (!put.IsSuccessStatusCode) return;
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(h.W.Luis.Client, wo, null, "P-5002", HotValues(h.W), group: HotGroup), "the selector's permit for the bench"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, h.W.Ivan, p, 1), "Ivan signs");
        await R12Prc.ReadyAsync(h.W, wo, h.W.Pat);
        await R9Calc.OkAsync(await StartAsync(h.W.Pat.Client, wo, null), "start on the selector's current permit");
        Assert.Equal("in_progress", await fx.DbStatusAsync(h.W.X.Org, wo));
    }

    [Fact] // C5c (guard): an order on P-101 with a hot_work_covered item and the covered permit current (by group) starts without a reason
    public async Task C5_Sibling_GivenCoveredItemAndCoveredPermit_WhenStarted_ThenInProgress()
    {
        var h = await HotAsync("c5c");
        var wo = await OrderAsync(fx, h.W, h.Pump, "Weld the pump bracket");
        await R9Calc.OkAsync(await PanelAsync(h, wo, await TemplateIdAsync(fx, h.W.X.Org, HotCovered)), "the covered item on the panel");
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(h.W.Luis.Client, wo, null, "P-5003", HotValues(h.W), group: HotGroup), "the covered permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, h.W.Ivan, p, 1), "Ivan signs");
        await R12Prc.ReadyAsync(h.W, wo, h.W.Pat);
        await R9Calc.OkAsync(await StartAsync(h.W.Pat.Client, wo, null), "start");
        Assert.Equal("in_progress", await fx.DbStatusAsync(h.W.X.Org, wo));
    }

    [Fact] // C5d cross-org (guard): Bravo's administrator puts a hot_work_internal item on Alpha's P-101 order -> 404; Alpha's panel unchanged
    public async Task C5_CrossOrg_GivenBravo_WhenPanelEdited_Then404()
    {
        var h = await HotAsync("c5x");
        var wo = await OrderAsync(fx, h.W, h.Pump, "Weld the pump bracket");
        await R9Calc.OkAsync(await PanelAsync(h, wo, await TemplateIdAsync(fx, h.W.X.Org, HotCovered)), "the covered item");
        var b = await BravoAsync(fx, "cse-c-c5x");
        var internalT = await TemplateIdAsync(fx, h.W.X.Org, HotInternal);
        var res = await R4bQa.PutSafetyItemsAsync(b.AdminA, wo, [R4aQa.Safety("permit", "Hot work, internal", permitTemplate: internalT)], rvFrom: h.W.X.AdminA);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(1L, await LiveItemsAsync(h.W.X.Org, wo));
    }

    // ================================================================================= C22 person-only on every permit write (F1064, CSE-22)

    [Theory] // C22a (red): Luis behind an import replay changes the requested duration of pending P-2201 (PermitService.UpdateFieldsAsync) -> 403 regulated_action_person_only with exactly one refusal row; the duration unchanged (today 240 -> 300)
    [MemberData(nameof(Replays))]
    public async Task C22_GivenReplay_WhenPermitFieldsUpdated_ThenPersonOnlyOneRow(string source)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-22a" + source[..2]);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-2201");
        var rv = await PermitRvAsync(w.Luis.Client, p);
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var ex = await R12Rec.InvokeAsync(w.X.Org, ActorKind.User, w.Luis.Id, source, "PermitService", "UpdateFieldsAsync", new { requestedDurationMinutes = 300, rowVersion = rv }, [p]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} replay changes the permit: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "user", $"{source} replay changes the permit", "permit");
        Assert.Equal(240, (int?)(await RowAsync(fx, w.X.Org, p))["requested_duration_minutes"]);
    }

    [Theory] // C22b (red): the same replay links current P-2202 to a Plant 1 work order (LinkAsync) -> 403 person only, one refusal row, no link row (today linked: the order's gate can count it)
    [MemberData(nameof(Replays))]
    public async Task C22_GivenReplay_WhenPermitLinked_ThenPersonOnlyNoLink(string source)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-22b" + source[..2]);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-2202");
        var wo = await OrderAsync(fx, w, w.Tank);
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var ex = await R12Rec.InvokeAsync(w.X.Org, ActorKind.User, w.Luis.Id, source, "PermitService", "LinkAsync", new { targetKind = "work_order", targetId = wo, linkKind = "covers" }, [p]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} replay links the permit: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "user", $"{source} replay links the permit", "permit");
        Assert.Equal(0L, await LinksAsync(w.X.Org, p));
    }

    [Theory] // C22c (red): the same replay ends Luis's open link of P-2203 (EndLinkAsync) -> 403 person only, one refusal row, the link still open (today ended)
    [MemberData(nameof(Replays))]
    public async Task C22_GivenReplay_WhenPermitLinkEnded_ThenPersonOnlyLinkOpen(string source)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-22c" + source[..2]);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-2203");
        var wo = await OrderAsync(fx, w, w.Tank);
        var link = R9Calc.Id(await R9Calc.OkAsync(await LinkOrderAsync(w.Luis.Client, p, wo), "Luis links P-2203 to the order"));
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var ex = await R12Rec.InvokeAsync(w.X.Org, ActorKind.User, w.Luis.Id, source, "PermitService", "EndLinkAsync", null, [p, link]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} replay ends the link: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "user", $"{source} replay ends the link", "permit");
        Assert.Equal(1L, await OpenLinksAsync(w.X.Org, p));
    }

    private async Task<(World W, Guid Permit, R2Pack.Person Vera)> VeraAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-" + key);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-2204");
        var vera = await R4P.PersonAsync(fx, w.X, "Vera", [w.X.South], "work_orders.view", "work_orders.execute");
        var viewRole = await R4P.RoleAsync(w.X, "work_orders.view");
        await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"{R12Prm.V1}/users/{vera.Id}/role-assignments",
            new { roleId = viewRole, allSites = false, siteIds = new[] { w.X.Main }, reason = "Reads Main Plant orders (QA30 set-up)" }), "Vera views Main Plant orders");
        return (w, p, vera);
    }

    [Fact] // C22d (red): Vera (execute at Plant 1, work_orders.view only at Main Plant) links Plant 1 permit P-2204 to a Main Plant order -> refused 403 or 404, no link row (today 201: a permit of another site counts toward that order)
    public async Task C22_GivenViewOnlyAtTargetSite_WhenLinkedToOrder_ThenRefusedNoLink()
    {
        var (w, p, vera) = await VeraAsync("22d");
        var mainAsset = await R2Pack.AssetAsync(fx, w.X, w.X.Main, "Mixer M-7", "M7");
        var mainOrder = await R12Proc.OrderOnAsync(fx, w.X, mainAsset, "Inspect the mixer seal");
        var res = await LinkOrderAsync(vera.Client, p, mainOrder);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"link to a Main Plant order with view only: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await LinksAsync(w.X.Org, p));
    }

    [Fact] // C22e (guard, sibling): Vera links P-2204 to a Plant 1 order -> 201; Luis (a person) changes the duration of a pending permit -> 200
    public async Task C22_Sibling_GivenOwnSiteOrderAndPerson_WhenLinkedAndUpdated_ThenOk()
    {
        var (w, p, vera) = await VeraAsync("22e");
        var wo = await OrderAsync(fx, w, w.Tank);
        await R12Rec.CreatedAsync(await LinkOrderAsync(vera.Client, p, wo), "Vera links to a Plant 1 order");
        var v1 = R9Calc.G(await GetAsync(w.Luis.Client, p), "permitTemplateVersionId")!.Value;
        var pending = await CseAsync(w, v1, "P-2205");
        await R9Calc.OkAsync(await PutAsync(w.Luis.Client, pending, new Dictionary<string, object?> { ["requestedDurationMinutes"] = 300, ["rowVersion"] = await PermitRvAsync(w.Luis.Client, pending) }),
            "Luis changes the duration");
        Assert.Equal(300, (int?)(await RowAsync(fx, w.X.Org, pending))["requested_duration_minutes"]);
    }

    [Fact] // C22f cross-org (guard): Bravo's administrator changes Alpha's permit and links it -> the unknown-id answer; no link row, the duration unchanged
    public async Task C22_CrossOrg_GivenBravo_WhenUpdatedOrLinked_ThenUnknownId()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-22x");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-2206");
        var b = await BravoAsync(fx, "cse-c-22x");
        var bravoOrder = Guid.CreateVersion7();
        var unknown = await UnknownPermitBodyAsync(b.AdminA);
        Assert.Equal(unknown, await R5.NotFoundAsync(await PutAsync(b.AdminA, p, new Dictionary<string, object?> { ["requestedDurationMinutes"] = 300, ["rowVersion"] = 1 }), "Bravo changes"));
        Assert.Equal(unknown, await R5.NotFoundAsync(await LinkOrderAsync(b.AdminA, p, bravoOrder), "Bravo links"));
        Assert.Equal(0L, await LinksAsync(w.X.Org, p));
        Assert.Equal(240, (int?)(await RowAsync(fx, w.X.Org, p))["requested_duration_minutes"]);
    }

    // ================================================================================= C33 children and linked permits of another site

    private sealed record Kids(World W, Guid Parent, Guid Child, R2Pack.Person Mara);

    /// <summary>
    /// Parent P-0901 at Plant 1 (Dana's site) depends on child P-0902 on "Vessel V-9" at Main Plant (the permit family on there too; Mara holds
    /// entry_supervisor at Main Plant only), linked by administrator A (both sites). Dana cannot see Main Plant.
    /// </summary>
    private async Task<Kids> KidsAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-c-" + key);
        var v1 = await PublishedAsync(fx, w, Cse);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.Main, "Main Plant prepares confined-space permits (QA30)"), "permit family on at Main Plant");
        var mara = await R4P.PersonAsync(fx, w.X, "Mara", [w.X.Main], "work_orders.view", "work_orders.edit", "work_orders.execute", "work_orders.sign");
        await HoldRoleAsync(w.X, mara, RoleEntrySupervisor, w.X.Main);
        var vessel = await R2Pack.AssetAsync(fx, w.X, w.X.Main, "Vessel V-9", "V9");
        var child = await CreateOkAsync(mara.Client, PermitBody(v1, "asset", vessel, "P-0902", CseValues(w, v => v["entry_supervisor"] = mara.Id.ToString()), 240), "prepare P-0902");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, mara, child, 1), "Mara signs P-0902");
        var parent = await CurrentCseAsync(fx, w, v1, "P-0901");
        await R9Calc.OkAsync(await DependsOnAsync(w.X.AdminA, parent, child), "administrator A links P-0902 under P-0901");
        return new Kids(w, parent, child, mara);
    }

    private static bool ListsChild(JsonNode? node, Guid child) =>
        node?["children"] is JsonArray a && a.OfType<JsonObject>().Any(c => R9Calc.G(c, "permitId") == child || R9Calc.G(c, "id") == child);

    [Fact] // C33a (red): Dana (Plant 1 only) reads the cancel preview of P-0901 -> the child at Main Plant is not listed and its number P-0902 is not in the answer (today listed with number, status and end)
    public async Task C33_GivenChildAtHiddenSite_WhenCancelPreviewRead_ThenChildNotShown()
    {
        var k = await KidsAsync("33a");
        var res = await PreviewAsync(k.W.Dana.Client, k.Parent);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"preview: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain("P-0902", text, StringComparison.Ordinal);
        Assert.False(ListsChild(JsonNode.Parse(text), k.Child), "the hidden child is not a child item: " + text);
    }

    [Fact] // C33b (red): Dana cancels P-0901 without decisions -> whatever the answer, it does not name P-0902 or its id; the child stays current (today 409 permit_children_open listing "P-0902 (id) current until ...")
    public async Task C33_GivenChildAtHiddenSite_WhenParentCancelRefused_ThenChildNotNamed()
    {
        var k = await KidsAsync("33b");
        var res = await CancelAsync(k.W.Dana.Client, k.Parent, "Entry complete");
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("P-0902", text, StringComparison.Ordinal);
        Assert.DoesNotContain(k.Child.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Child));
    }

    [Fact] // C33c (red): Dana reads P-0901 (GET /permits/{id}) -> children[] does not carry the Main Plant child and the number P-0902 is not in the answer (today children[] lists it)
    public async Task C33_GivenChildAtHiddenSite_WhenDetailRead_ThenChildNotShown()
    {
        var k = await KidsAsync("33c");
        var detail = await GetAsync(k.W.Dana.Client, k.Parent);
        Assert.DoesNotContain("P-0902", detail.ToJsonString(), StringComparison.Ordinal);
        Assert.False(ListsChild(detail, k.Child), "the hidden child is not in children[]: " + detail.ToJsonString());
    }

    [Fact] // C33d (red): a Main Plant permit P-0903 linked (covers) by administrator A to a Plant 1 order -> Pat's (Plant 1 only) mobile feed of the order does not carry it; the order's own Plant 1 permit is still carried (today both)
    public async Task C33_GivenLinkedPermitOfHiddenSite_WhenFeedRead_ThenNotCarried()
    {
        var k = await KidsAsync("33d");
        var v1 = R9Calc.G(await GetAsync(k.W.X.AdminA, k.Parent), "permitTemplateVersionId")!.Value;
        var wo = await OrderAsync(fx, k.W, k.W.Tank);
        var own = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(k.W.Luis.Client, wo, v1, "P-0904", CseValues(k.W), 240), "the order's own permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, k.W.Dana, own, 1), "Dana signs P-0904");
        await R9Calc.OkAsync(await LinkOrderAsync(k.W.X.AdminA, k.Child, wo), "administrator A links the Main Plant permit to the Plant 1 order");
        var permits = R12Prc.FeedPermits(await R12Prc.FeedAsync(k.W.X.Org, k.W.Pat.Id, wo), wo);
        var shown = new JsonArray([.. permits.Select(p => p.DeepClone())]).ToJsonString();
        Assert.NotNull(R12Prc.RowOf(permits, own));
        Assert.Null(R12Prc.RowOf(permits, k.Child));
        Assert.DoesNotContain("P-0902", shown, StringComparison.Ordinal);
    }

    [Fact] // C33e (guard, sibling): administrator A (both sites) reads the cancel preview of P-0901 -> P-0902 is listed
    public async Task C33_Sibling_GivenViewerOfBothSites_WhenPreviewRead_ThenChildListed()
    {
        var k = await KidsAsync("33e");
        var res = await PreviewAsync(k.W.X.AdminA, k.Parent);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK && text.Contains("P-0902", StringComparison.Ordinal), $"administrator A sees the child: {(int)res.StatusCode} {text}");
    }

    [Fact] // C33f cross-org (guard): Bravo's administrator reads the cancel preview of Alpha's P-0901 -> the unknown-id 404 body
    public async Task C33_CrossOrg_GivenBravo_WhenPreviewRead_ThenUnknownId()
    {
        var k = await KidsAsync("33x");
        var b = await BravoAsync(fx, "cse-c-33x");
        Assert.Equal(await UnknownPermitBodyAsync(b.AdminA), await R5.NotFoundAsync(await PreviewAsync(b.AdminA, k.Parent), "Bravo previews"));
    }
}
