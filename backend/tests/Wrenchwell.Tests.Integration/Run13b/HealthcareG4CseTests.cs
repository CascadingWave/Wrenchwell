using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b Gate 4 Compliance/Security findings (QA, red first; the Developer's chosen fixes), integration part; the source checks are in
/// Tests.Structural/Run13bG4CseTests. Synthetic data only.
/// CONTRACT CSE-1: an external_read auditor (a role with the hcf_auditor view verbs; record types hcf_agency_inspection, hcf_agency_finding,
///   hcf_plan_check; dates from a year before the database date to the scenario today) sees no impairment: the board and history have no
///   impairment row, GET /healthcare/impairments/{id} and /{id}/elapsed of an impairment at the auditor's site answer 404, the impairment report
///   rows are empty. A staff user whose record-type visibility rule hides hcf_impairment gets no history row and 404 on {id}. Controls: the
///   life-safety officer (healthcare.view) sees the rows.
/// CONTRACT CSE-2 (corrected): the auditor's site_file packet request, a report CSV export and GET /assets/export.csv each answer 403, and the
///   security.access_denied rows of the auditor's actor_id (written by the pipeline in their own unit) grow by exactly 3.
/// CONTRACT CSE-3: GET /external-accounts/{id}/access-log by an administrator whose users.administer covers another site only: 404 (the
///   unknown-id body); the all-sites administrator: 200.
/// CONTRACT CSE-4: an organization switch row on with content_version_id NULL (set-up SQL), v1 effective in the past, v2 effective in the
///   future with other retire guards: ClassConfigFallback reads v1 (the newest version already in effect, never a future one).
/// CONTRACT CSE-5 / R4-1: GET /procedures/{id} without on answers the revision in force today (currentRevisionNo, and revision 1 keeps state
///   approved while revision 2's effective date has not come); with ?on=D it answers the revision in force on D INCLUDING its content: the view's
///   header (the field map) is that revision's header (its effective_date).
/// CONTRACT CSE-5 (switch): a revision approved with a future effective date is pending (current_revision_no unchanged); a safety-ack pins the
///   current revision; past the date the Worker job DocumentEffectiveRevisionJob (static RunInScopeAsync) moves current_revision_no, supersedes the
///   earlier revision and writes ONE assets.documentrevision.became_current; a second run changes nothing.
/// CONTRACT ORC-1 (reachable variant): with revision 2 approved and pending, revision 3 approved effective today becomes current and supersedes
///   every revision below it (fork (f): revision 2 never becomes current), writes no became_current row, and the job on revision 2's date changes
///   nothing. The orchestrator's confirmed scenario (a draft revision 2 approved under a pending revision 3) is unreachable through the API (one
///   open draft only: 409 procedure_draft_exists), so the src guard in Documents.ApproveAsync is defensive and has no API test (disclosed).
/// CONTRACT CSE-6: a restoration recorded after the limit clock breached, back-dated inside the limit with a late reason, never leaves the clock
///   "satisfied, not late" (it stays breached, or is satisfied with a late flag true), and the record's over_limit reads true.
/// CONTRACT CSE-7: an addendum on a closed impairment naming over_limit or limit_hours_applied is 422 field_locked (or no_addendum); the history
///   row is unchanged.
/// CONTRACT CSE-8: a bulk pack flag by filter (class) from a user with assets.edit at site A only lists only site A's assets, and no not_found.
/// CONTRACT CSE-9: a site A record whose text field holds a site B document id: the site file carries no file of that document.
/// CONTRACT CSE-10: a site file queued under the cap whose counted attachment bytes exceed the cap before the job runs: the job fails, ONE
///   reporting.packet.refused row, no file is ready.
/// CONTRACT CSE-11: Healthcare off at site A (site switch row off), on at B: A's site file has no healthcare section and no notice line.
/// CONTRACT CSE-12 (ruling b): a clock version with escalation_recipient_setting whose setting is UNSET still escalates: at least one
///   clock_escalation claim reaches a recipient (the version's role or the approvers), and the escalation audit row names the fallback (a payload
///   text containing "fallback", for example recipientFallback; the field name is loose).
/// CONTRACT CSE-13 (corrected by the coordinator, disclosed): a fire watch entry has no late-reason field (FireWatchEntryRequest; Run 9 PEN-47 marks a
///   late entry "late" and never refuses it), so the rule is pinned on the impairment's own late-reason path: an open with startAt older than the
///   late margin and lateReason "x" (1 character) is 422 late_reason_required naming lateReason, nothing stored; with "abc" it is 201.
/// CONTRACT CSE-14: a restoration_test link to a test of ANOTHER asset (not the impairment's system asset) is refused at the sign-off: 422
///   precondition_failed restoration_test; a test of the system asset signs (control).
/// CONTRACT R4-4 (retargeted, disclosed): the DOWNLOAD refusal of a site_file job names the records export permission and never reports.export
///   (structural, Run13bG4CseTests); here only the POST 403 is kept.
/// </summary>
public sealed class HealthcareG4CseTests(TestDatabase fx)
{
    private static readonly string[] AuditorVerbs = ["pack_records.view", "healthcare.view", "reports.view", "assets.view", "records.view"];

    private async Task<(HR2.IW I, Guid Imp, Guid Account, R2Pack.Person Lee)> AuditedImpairmentAsync(string key)
    {
        var i = await HR2.ImpWorldAsync(fx, key, At(6, 15, 7));
        Now = At(6, 15, 8, 2);
        var imp = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        var role = await R3Sig.RoleAsync(i.W.X, AuditorVerbs);
        var (account, lee) = await R4P.ExternalPersonAsync(fx, i.W.X, "LeeG4", role, [i.Site], HR4.R4Types, HR4.RealDay(-400), Dy(6, 15), Dy(6, 20));
        return (i, imp, account, lee);
    }

    // ============================================================================ CSE-1

    [Fact] // G4-CSE-1: the auditor: no impairment row on the board or history, 404 on the impairment and its elapsed read, no row in the impairment report; the officer sees them (control)
    public async Task G4_CSE1_GivenAuditor_WhenImpairmentReads_ThenNothing()
    {
        var (i, imp, _, lee) = await AuditedImpairmentAsync("g41a");
        // QA self-correction (first red run): the history lists closed impairments, so the open record's control is on the board
        Assert.NotNull(HR2.RowOf(await HR2.RowsAsync(i.Ravi.Client, HR2.Query(HR2.Board, site: i.Site)), imp)); // control
        foreach (var path in new[] { HR2.Query(HR2.History, site: i.Site), HR2.Query(HR2.Board, site: i.Site) })
        {
            var res = await lee.Client.GetAsync(path);
            if (res.StatusCode == HttpStatusCode.OK) Assert.Null(HR2.RowOf(R9Calc.Items((await ApiClient.JsonAsync(res))["items"]), imp));
            else Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{path}: no rows or refused, got {(int)res.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await HR2.GetImpAsync(lee.Client, imp)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await HR2.ElapsedAsync(lee.Client, imp)).StatusCode);
        var report = await lee.Client.GetAsync(ReportPath(HR2.BoardReport, i.Site));
        if (report.StatusCode == HttpStatusCode.OK)
            Assert.DoesNotContain(imp.ToString(), (await ApiClient.JsonAsync(report))["items"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        else Assert.True(report.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"the report: no rows or refused, got {(int)report.StatusCode}");
        Assert.Contains(imp.ToString(), (await ReportAsync(i.Ravi.Client, HR2.BoardReport, i.Site)).Body.ToJsonString(), StringComparison.Ordinal); // control
    }

    [Fact] // G4-CSE-1: a staff user with healthcare.view whose visibility rule hides hcf_impairment (visible only to another role): no history row and 404 on the impairment
    public async Task G4_CSE1_GivenHiddenType_WhenStaffReads_ThenNothing()
    {
        var i = await HR2.ImpWorldAsync(fx, "g41h", At(6, 15, 7));
        Now = At(6, 15, 8, 2);
        var imp = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await R4P.RuleOkAsync(i.Admin, "record_type", HR2.ImpType, null, i.OfficerRole, "visible_only");
        var viv = await HR2.VerbPersonAsync(fx, i, "VivG4", i.Site, "healthcare.view", "pack_records.view", "reports.view", "assets.view");
        Assert.Null(HR2.RowOf(await HR2.RowsAsync(viv.Client, HR2.Query(HR2.Board, site: i.Site)), imp));
        Assert.Equal(HttpStatusCode.NotFound, (await HR2.GetImpAsync(viv.Client, imp)).StatusCode);
        Assert.NotNull(HR2.RowOf(await HR2.RowsAsync(i.Ravi.Client, HR2.Query(HR2.Board, site: i.Site)), imp)); // control: the role it is visible to (board: the record is open)
    }

    // ============================================================================ CSE-2

    [Fact] // G4-CSE-2: the auditor's packet request, report CSV export and asset CSV export: three 403s and exactly three ".refused" audit rows of the auditor
    public async Task G4_CSE2_GivenAuditor_WhenExports_ThenThreeRefusalRows()
    {
        var r = await HR4.R4WorldAsync(fx, "g42", At(11, 20, 9));
        var (_, lee) = await HR4.AuditorAsync(fx, r);
        // contract correction (coordinator): the pipeline writes security.access_denied in its own unit for every 403 (Pipeline.cs:277, RecordDeniedAsync)
        Task<long> Refused() => fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE actor_id = @u AND action = 'security.access_denied'", ("u", lee.Id));
        var before = await Refused();
        Assert.Equal(HttpStatusCode.Forbidden, (await HR4.PacketAsync(lee.Client, r.Main)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lee.Client.GetAsync($"{Reports}/{HR3.DoorReport}/export.csv?siteId={r.Main}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lee.Client.GetAsync($"{HR1.Assets}/export.csv")).StatusCode);
        Assert.Equal(before + 3, await Refused());
    }

    // ============================================================================ CSE-3

    [Fact] // G4-CSE-3: the Plant 2-only administrator reading the access log of a Main Hospital auditor: the unknown-id 404; the all-sites administrator: 200
    public async Task G4_CSE3_GivenOtherSiteAdmin_WhenAccessLog_Then404()
    {
        var r = await HR4.R4WorldAsync(fx, "g43", At(11, 20, 9));
        var (account, _) = await HR4.AuditorAsync(fx, r);
        await SameNotFoundAsync(() => HR4.AccessLogAsync(r.W.Lena, Guid.CreateVersion7()), () => HR4.AccessLogAsync(r.W.Lena, account), "the Plant 2 administrator reads the log");
        await R9Calc.OkAsync(await HR4.AccessLogAsync(r.Admin, account), "the all-sites administrator");
    }

    // ============================================================================ CSE-4

    [Fact] // G4-CSE-4: organization switch row on with no pinned version (set-up SQL), v1 in effect, v2 effective in the future with other retire guards: the fallback reads v1
    public async Task G4_CSE4_GivenUnpinnedOrgAndFutureVersion_WhenFallbackRead_ThenVersionInEffect()
    {
        var code = NewCode();
        var v1 = await LoadCopyAsync(code, "1.0.0");
        Assert.True(v1.Outcome == PackFileOutcome.Loaded, "v1 loads: " + R12Pack.Show(v1));
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r13bg44-" + Hex(4), At(3, 2, 9));
        var w = new W(x, packId, code);
        var root1 = CopyRoot(code, "1.0.0");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", null, "Organization-wide (QA CSE-4)", Confirmations(root1)), "the copy on for the organization");
        var expected = Items(root1, "flag_definitions").First(f => (string?)f["code"] == code + ".life_safety")["class_config_fallback"]!["retire_guards"];
        var asset = await R2Pack.AssetAsync(fx, x, w.Plant1, "Generator G-44 " + Hex(3), "G44" + Hex(3).ToUpperInvariant());
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, $"{HR1.Assets}/{asset}/flags", new { code = code + ".life_safety", note = "Confirmed life-safety equipment" }), "flag");
        var v2 = await LoadCopyAsync(code, "1.0.1", r =>
        {
            foreach (var f in Items(r, "flag_definitions"))
                if (f["class_config_fallback"] is JsonObject fb) fb["retire_guards"] = new JsonArray("open_out_of_service");
            // QA self-correction (first red run): an item may not take effect before its file (pack_content_invalid), so every item date moves too
            foreach (var list in Content(r).Select(p => p.Value).OfType<JsonArray>())
                foreach (var item in list.OfType<JsonObject>())
                    if (item.ContainsKey("effective_from")) item["effective_from"] = Dy(1, 1, 5);
        }, effectiveFrom: Dy(1, 1, 5));
        Assert.True(v2.Outcome == PackFileOutcome.Loaded, "v2 (future) loads: " + R12Pack.Show(v2));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET content_version_id = NULL WHERE org_id = @o AND pack_id = @p", ("o", w.Org), ("p", packId)); // set-up only
        var retire = await fx.RunAsync(w.Org, sp => Wrenchwell.Modules.Assets.ClassConfigFallback.BlockAsync(sp.GetRequiredService<Wrenchwell.Data.AppDbContext>(), asset, "retire_guards",
            CancellationToken.None, Now)); // contract correction: the overload with the fixture clock instant (v1 effective before it, v2 after)
        Assert.True(retire is not null && JsonNode.DeepEquals(expected, retire["retire_guards"]), $"v1's guards {expected?.ToJsonString()}, got {retire?["retire_guards"]?.ToJsonString()}");
    }

    // ============================================================================ CSE-5 and R4-1

    private async Task<(HR4.R4W R, HR4.Plan P)> PlanApprovedAsync(string key, DateTimeOffset rev1At, string rev1Effective)
    {
        var r = await HR4.R4WorldAsync(fx, key, rev1At.AddDays(-5));
        var p = await HR4.PlanAsync(r.Dana.Client, r.Main);
        await R9Calc.OkAsync(await HR4.PatchAsync(r.Dana.Client, p.Header, HR4.PlanHeader(r.Dana.Id, r.Hannah.Id, rev1Effective, null)), "revision 1's header");
        Now = rev1At;
        await R9Calc.OkAsync(await HR4.ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 1), "approve revision 1");
        return (r, p);
    }

    private async Task<Guid> RevisionTwoAsync(HR4.R4W r, HR4.Plan p, DateTimeOffset approveAt, string effective)
    {
        Now = approveAt.AddDays(-2);
        var (_, header) = await HR4.NewRevisionAsync(r.Dana.Client, p.Doc);
        await R9Calc.OkAsync(await HR4.PatchAsync(r.Dana.Client, header, HR4.PlanHeader(r.Dana.Id, r.Hannah.Id, effective, "Added north annex")), "revision 2's header");
        Now = approveAt;
        await R9Calc.OkAsync(await HR4.ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 2), "approve revision 2");
        return header;
    }

    // QA self-correction (first red run): ProcedureView.Header is the field map of the revision shown (not an id), so the content check reads its
    // effective_date (each revision's header carries its own)
    private static string? HeaderOf(JsonObject view) => R9Calc.S(view["header"], "effective_date");

    [Fact] // G4-CSE-5: revision 2 approved today with effective today+18: without on, revision 1 is current and stays approved; on today+20 revision 2 with its header; on today+1 revision 1's header
    public async Task G4_CSE5_GivenFutureEffectiveRevision_WhenReadWithAndWithoutOn_ThenInForceContent()
    {
        var (r, p) = await PlanApprovedAsync("g45", At(2, 1, 9), Dy(2, 1));
        await RevisionTwoAsync(r, p, At(11, 27, 10), Dy(12, 15));
        var now = await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{HR4.Procedures}/{p.Doc}"), "GET the plan");
        Assert.Equal(1, (int?)now["currentRevisionNo"]);
        Assert.Equal("approved", R9Calc.S(R12Proc.Rev(now, 1), "state"));
        var later = await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{HR4.Procedures}/{p.Doc}?on={Dy(12, 17)}"), "GET the plan on today+20");
        Assert.Equal(2, (int?)later["currentRevisionNo"]);
        Assert.Equal(Dy(12, 15), HeaderOf(later));
        var soon = await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{HR4.Procedures}/{p.Doc}?on={Dy(11, 28)}"), "GET the plan on today+1");
        Assert.Equal(1, (int?)soon["currentRevisionNo"]);
        Assert.Equal(Dy(2, 1), HeaderOf(soon));
    }

    [Fact] // G4-R4-1: revision 1 effective in January, revision 2 in June: ?on=<a March date> answers revision 1's CONTENT (its header record id), not only currentRevisionNo 1
    public async Task G4_R4_1_GivenJanuaryAndJuneRevisions_WhenReadOnMarch_ThenRevisionOneContent()
    {
        var (r, p) = await PlanApprovedAsync("g4r41", At(1, 15, 9), Dy(1, 15));
        await RevisionTwoAsync(r, p, At(6, 1, 9), Dy(6, 1));
        var march = await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{HR4.Procedures}/{p.Doc}?on={Dy(3, 10)}"), "GET the plan in March");
        Assert.Equal(1, (int?)march["currentRevisionNo"]);
        Assert.Equal(Dy(1, 15), HeaderOf(march));
    }

    [Fact] // G4-CSE-5 (switch): revision 2 approved with a future effective date is pending; the safety-ack pins the CURRENT revision 1; past the date the Worker job DocumentEffectiveRevisionJob moves current_revision_no to 2, supersedes revision 1 and writes ONE assets.documentrevision.became_current; a second run changes nothing
    public async Task G4_CSE5_Switch_GivenPendingRevision_WhenDateComes_ThenJobSwitchesOnce()
    {
        var (r, p) = await PlanApprovedAsync("g45s", At(2, 1, 9), Dy(2, 1));
        await RevisionTwoAsync(r, p, At(11, 27, 10), Dy(12, 15));
        Task<int> CurrentNoAsync() => fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<int>(c, "SELECT coalesce(current_revision_no, 0) FROM app.document WHERE id = @d", ("d", p.Doc)));
        Assert.Equal(1, await CurrentNoAsync());

        // while pending: a safety-panel acknowledgment on a work order of a linked asset pins revision 1 (the revision in force), not the pending one
        var asset = await R2Pack.AssetAsync(fx, r.W.X, r.Main, "Fire pump FP-1 " + Hex(3), "FP" + Hex(4).ToUpperInvariant());
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(r.Dana.Client, p.Doc, asset), "link the plan to the asset");
        var wo = await R12Proc.OrderOnAsync(fx, r.W.X, asset);
        await R9Calc.OkAsync(await R12Proc.AckAsync(r.Admin, wo), "acknowledge the safety panel");
        Assert.Equal(await R12Proc.RevisionIdAsync(fx, r.Org, p.Doc, 1), await R12Proc.PinAsync(fx, r.Org, wo));

        await HR2.NamedJobAsync("DocumentEffectiveRevision", r.Org, At(12, 15, 6));
        Assert.Equal(2, await CurrentNoAsync());
        Assert.StartsWith("superseded|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 1), StringComparison.Ordinal);
        const string BecameCurrent = "assets.documentrevision.became_current";
        Assert.Equal(1L, await AuditAsync(fx, r.W, BecameCurrent));
        await HR2.NamedJobAsync("DocumentEffectiveRevision", r.Org, At(12, 15, 7));
        Assert.Equal(2, await CurrentNoAsync());
        Assert.Equal(1L, await AuditAsync(fx, r.W, BecameCurrent));
    }

    [Fact] // G4-ORC-1 (reachable variant): revision 2 approved pending (12-15), then revision 3 drafted and approved effective today: 3 is current, 1 and 2 superseded (2 never became current), no became_current row; the job on 12-15 changes nothing
    public async Task G4_ORC1_GivenEarlierPendingRevision_WhenLaterApprovedToday_ThenLaterCurrent()
    {
        var (r, p) = await PlanApprovedAsync("g4o1", At(2, 1, 9), Dy(2, 1));
        await RevisionTwoAsync(r, p, At(11, 27, 10), Dy(12, 15));
        Task<int> CurrentNoAsync() => fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<int>(c, "SELECT coalesce(current_revision_no, 0) FROM app.document WHERE id = @d", ("d", p.Doc)));
        Assert.Equal(1, await CurrentNoAsync()); // revision 2 is pending
        const string BecameCurrent = "assets.documentrevision.became_current";
        var before = await AuditAsync(fx, r.W, BecameCurrent);

        Now = At(11, 27, 11);
        var (no3, header3) = await HR4.NewRevisionAsync(r.Dana.Client, p.Doc, "Revision three, effective today");
        Assert.Equal(3, no3);
        await R9Calc.OkAsync(await HR4.PatchAsync(r.Dana.Client, header3, HR4.PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(11, 27), "Corrected evacuation section")), "revision 3's header");
        Now = At(11, 27, 12);
        await R9Calc.OkAsync(await HR4.ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 3), "approve revision 3 (effective today)");
        Assert.Equal(3, await CurrentNoAsync());
        Assert.StartsWith("superseded|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 1), StringComparison.Ordinal);
        Assert.StartsWith("superseded|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 2), StringComparison.Ordinal);
        Assert.Equal(before, await AuditAsync(fx, r.W, BecameCurrent));

        await HR2.NamedJobAsync("DocumentEffectiveRevision", r.Org, At(12, 15, 6));
        Assert.Equal(3, await CurrentNoAsync());
        Assert.StartsWith("superseded|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 2), StringComparison.Ordinal);
        Assert.Equal(before, await AuditAsync(fx, r.W, BecameCurrent));
    }

    // ============================================================================ CSE-6, CSE-7

    private Task<string> ClockLateAsync(Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(to_jsonb(k)->>'late', to_jsonb(k)->>'satisfied_late', to_jsonb(k)->>'late_satisfied', 'false') FROM app.work_order_clock k WHERE id = @k", ("k", clock)));

    [Fact] // G4-CSE-6: the limit clock breached by the sweep at 18:30; the restoration then recorded back-dated to 17:00 with a late reason: the clock is not "satisfied, not late", and over_limit reads true
    public async Task G4_CSE6_GivenBreachedClock_WhenBackdatedRestoration_ThenNotSatisfiedOnTime()
    {
        var i = await HR2.ImpWorldAsync(fx, "g46", At(6, 15, 7));
        Now = At(6, 15, 8, 2);
        var imp = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await HourJobAsync(i.Org, At(6, 15, 18, 30));
        Assert.Equal("breached", (await HR2.ClockAsync(fx, i.Org, imp)).Status); // set-up truth
        Now = At(6, 15, 18, 40);
        await R9Calc.OkAsync(await HR2.RestoreAsync(i.Dana.Client, imp, HR2.RestoreBody(At(6, 15, 17), lateReason: "Recorded late from the paper log")), "the back-dated restoration");
        var clock = await HR2.ClockAsync(fx, i.Org, imp);
        Assert.True(clock.Status == "breached" || (clock.Status == "satisfied" && await ClockLateAsync(i.Org, clock.Id) == "true"),
            $"the clock stays breached or is satisfied late: {clock.Status}, late={await ClockLateAsync(i.Org, clock.Id)}");
        Assert.True(HR2.B(await HR2.ViewAsync(i.Ravi.Client, imp), "over_limit") == true, "over_limit reads true");
    }

    [Theory] // G4-CSE-7: an addendum on a closed impairment naming a derived field (over_limit, limit_hours_applied) is 422 field_locked or no_addendum; the history row is unchanged
    [InlineData("over_limit", "false")]
    [InlineData("limit_hours_applied", "12")]
    public async Task G4_CSE7_GivenClosedImpairment_WhenDerivedFieldAddendum_Then422(string field, string value)
    {
        var i = await HR2.ImpWorldAsync(fx, "g47" + field[..3], At(6, 15, 5));
        var imp = await HR2.RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7), link: false);
        Now = At(6, 15, 7, 30);
        // QA self-correction (first red run): the CSE-14 rule refuses a test of another asset, so the test is of the system asset
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i.Admin, imp, await ClosedTestOfAsync(i, i.Sprinkler)), "link a test of the system asset");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, imp, 1), "the restoration sign-off closes the impairment");
        var history = HR2.Query(HR2.History, site: i.Site);
        var before = HR2.RowOf(await HR2.RowsAsync(i.Ravi.Client, history), imp)?.ToJsonString();
        var res = await HR4.AddendumAsync(i.Admin, imp, field, value, "Automated correction attempt (QA)");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && (body.Contains("field_locked", StringComparison.Ordinal) || body.Contains("no_addendum", StringComparison.Ordinal)),
            $"422 field_locked or no_addendum: {(int)res.StatusCode} {body}");
        Assert.Equal(before, HR2.RowOf(await HR2.RowsAsync(i.Ravi.Client, history), imp)?.ToJsonString());
    }

    // ============================================================================ CSE-8

    [Fact] // G4-CSE-8: a user with assets.edit at Plant 1 only flags doors by class filter (doors at both plants): only Plant 1's doors are listed, no not_found, Plant 2's door untouched
    public async Task G4_CSE8_GivenSiteLimitedUser_WhenBulkByFilter_ThenOwnSiteOnly()
    {
        var w = await WorldAsync(fx, "g48", At(5, 3, 8), alsoPlant2: true);
        var a1 = await HR3.DoorIdAsync(fx, w, "D-481");
        var a2 = await HR3.DoorIdAsync(fx, w, "D-482");
        var b1 = await HR3.DoorIdAsync(fx, w, "D-483", site: w.Plant2);
        var ana = await R4P.PersonAsync(fx, w.X, "AnaG4", [w.Plant1], "assets.view", "assets.edit");
        var cls = await ClassAsync(fx, w, HR3.DoorClass);
        var answer = await R9Calc.OkAsync(await HR3.BulkAsync(ana.Client, HR3.BulkBody(HR3.Corridor, true, null,
            filter: new Dictionary<string, object?> { ["siteId"] = null, ["classId"] = cls, ["locationId"] = null })), "Ana's bulk call by class");
        var ids = R9Calc.Items(answer["items"]).Select(i => R9Calc.S(i, "assetId")).ToHashSet();
        Assert.Contains(a1.ToString(), ids);
        Assert.Contains(a2.ToString(), ids);
        Assert.DoesNotContain(b1.ToString(), ids);
        Assert.Equal(0, HR3.CountOf(answer, "notFound"));
        Assert.Equal(0L, await HR3.LiveFlagAsync(fx, w, b1, HR3.Corridor));
    }

    // ============================================================================ CSE-9, CSE-10, CSE-11, R4-4

    private static bool IsBinary(string entry) =>
        !(entry.EndsWith(".json", StringComparison.Ordinal) || entry.EndsWith(".html", StringComparison.Ordinal) || entry.EndsWith(".csv", StringComparison.Ordinal)
          || entry.EndsWith(".txt", StringComparison.Ordinal));

    [Fact] // G4-CSE-9: a Main Hospital record whose text field holds a North Annex document id: the site file carries no file of that document
    public async Task G4_CSE9_GivenForeignSiteDocumentIdInText_WhenPacket_ThenNoFile()
    {
        var r = await HR4.R4WorldAsync(fx, "g49", At(11, 2, 9));
        var holder = await R2Pack.AssetAsync(fx, r.W.X, r.Annex, "Annex holder " + Hex(3), "AH" + Hex(4).ToUpperInvariant());
        var docB = Guid.Parse((string)(await R5Records.AddDocumentAsync(r.Admin, holder, await fx.CategoryAsync(r.Org), "Annex certificate scan", "annex scan text"))["id"]!);
        // positive control: a Main Hospital document linked through the document_ref field IS shipped
        var docA = await HR4.CertificateAsync(fx, r.W, "Main certificate scan");
        var fields = HR4.AgencyFields(docA, number: docB.ToString());
        var id = await HR4.RecordOkAsync(r.Hannah.Client, HR4.AgencyInspection, r.Main, "Agency inspection with a foreign id in text", fields);
        await R9Calc.OkAsync(await HR4.StatusAsync(r.Hannah.Client, id, "filed"), "file");
        var exporter = await HR4.ExporterAsync(fx, r, "ExpG49", [r.Main]);
        Now = At(11, 27, 9);
        var p = HR4.Ready(await HR4.PacketZipAsync(r.Org, exporter.Client, r.Main));
        Assert.DoesNotContain(p.Zip!.Keys, k => k.Contains(docB.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Single(p.Zip.Keys, IsBinary); // exactly the one file of the linked Main document (the control), never the Annex one
    }

    [Fact] // G4-CSE-10: a site file queued under the cap; the certificate's file then declares 300 MB before the job runs: the job fails, one reporting.packet.refused row, no file
    public async Task G4_CSE10_GivenAttachmentGrowsBeforeJob_WhenRun_ThenFailedAndRefused()
    {
        var r = await HR4.R4WorldAsync(fx, "g410", At(11, 2, 9));
        var cert = await HR4.CertificateAsync(fx, r.W);
        await HR4.FiledAgencyAsync(fx, r, cert);
        var exporter = await HR4.ExporterAsync(fx, r, "ExpG410", [r.Main]);
        Now = At(11, 27, 9);
        var res = await HR4.PacketAsync(exporter.Client, r.Main);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"queued under the cap: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var job = R9Calc.Id(JsonNode.Parse(await res.Content.ReadAsStringAsync()));
        var before = await AuditAsync(fx, r.W, HR4.PacketRefused);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET size_bytes = 314572800 WHERE id IN (SELECT file_object_id FROM app.document_revision WHERE document_id = @d)",
            ("d", cert)); // set-up only: the counted bytes now exceed the 250 MB cap
        JsonObject view = [];
        for (var n = 0; n < 6; n++)
        {
            await R7.RunQueueAsync(r.Org);
            view = await R9Calc.OkAsync(await exporter.Client.GetAsync($"{HR4.Exports}/{job}"), "GET the job");
            if (Run6.R4Fix.IsReady(view) || Run6.R4Fix.IsFailed(view)) break;
        }

        Assert.True(Run6.R4Fix.IsFailed(view), "the job fails: " + view.ToJsonString());
        Assert.Equal(before + 1, await AuditAsync(fx, r.W, HR4.PacketRefused));
        Assert.NotEqual(HttpStatusCode.OK, (await exporter.Client.GetAsync($"{HR4.Exports}/{job}/file")).StatusCode);
    }

    [Fact] // G4-CSE-11: Healthcare switched off at Main Hospital (on at North Annex): Main's site file has no healthcare section and no notice line
    public async Task G4_CSE11_GivenPackOffAtSite_WhenPacket_ThenNoHealthcareSection()
    {
        var r = await HR4.R4WorldAsync(fx, "g411", At(11, 2, 9));
        await R9Calc.OkAsync(await HR3.SwitchOffAsync(r.Admin, r.W.PackId, r.Main), "switch off at Main Hospital");
        var exporter = await HR4.ExporterAsync(fx, r, "ExpG411", [r.Main]);
        Now = At(11, 27, 9);
        var p = HR4.Ready(await HR4.PacketZipAsync(r.Org, exporter.Client, r.Main));
        var healthcare = HR4.SectionsIn(p).Where(s => s is not ("audit_trail" or "retention" or "holds_and_flags")).ToList();
        Assert.True(healthcare.Count == 0, "no healthcare section: " + string.Join(", ", healthcare));
        Assert.DoesNotContain(NoticeCode, p.All, StringComparison.Ordinal);
    }

    [Fact] // G4-R4-4 (integration half): a site file request without records.export is 403 (the message is pinned structurally on the download refusal)
    public async Task G4_R4_4_GivenNoExportRight_WhenPacket_Then403()
    {
        var r = await HR4.R4WorldAsync(fx, "g4r44", At(11, 20, 9));
        var viewer = await HR4.ExporterAsync(fx, r, "ViewG4", [r.Main], export: false);
        var res = await HR4.PacketAsync(viewer.Client, r.Main);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        // QA alignment (coordinator, disclosed): the POST is refused by the route pipeline's generic 403 by design; the R4-4 nit is the DOWNLOAD
        // refusal message, pinned structurally in Tests.Structural/Run13bG4CseTests (G4_R4_4_*); this test keeps only the 403
        _ = body;
    }

    // ============================================================================ CSE-12

    [Fact] // G4-CSE-12 (ruling b): no healthcare.escalation_roles set: the breach and escalation step still reaches a recipient (role or approvers), and the escalation audit row names the fallback
    public async Task G4_CSE12_GivenUnsetEscalationSetting_WhenEscalated_ThenFallbackRecipient()
    {
        var i = await HR2.ImpWorldAsync(fx, "g412", At(6, 15, 7));
        Now = At(6, 15, 8, 2);
        var imp = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        await HourJobAsync(i.Org, At(6, 15, 18, 30));
        await HourJobAsync(i.Org, At(6, 15, 20, 30));
        var clock = await HR2.ClockAsync(fx, i.Org, imp);
        Assert.True(await HR2.ClaimsAsync(fx, i.Org, clock.Id, "clock_escalation") >= 1, "at least one escalation claim reaches a recipient");
        var rows = await R12Rec.AuditSinceAsync(fx, i.Org, seq);
        Assert.Contains(rows, x => x.Contains("escalat", StringComparison.OrdinalIgnoreCase) && x.Contains("fallback", StringComparison.OrdinalIgnoreCase));
    }

    // ============================================================================ CSE-13

    [Fact] // G4-CSE-13 (corrected contract): an impairment opened with startAt two hours back (past the late margin) and lateReason "x" is 422 late_reason_required naming lateReason, nothing stored; "abc" opens it (201)
    public async Task G4_CSE13_GivenOneCharacterLateReason_WhenOpenedLate_Then422()
    {
        var i = await HR2.ImpWorldAsync(fx, "g413");
        Now = At(6, 15, 10, 1);
        var text = await R9Calc.RefusedAsync(await HR2.OpenAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8), lateReason: "x")), 422, "late_reason_required", null, "a 1-character late reason");
        Assert.Contains("lateReason", text, StringComparison.Ordinal);
        Assert.Equal(0L, await HR2.ImpairmentsAsync(fx, i.Org));
        var created = await HR2.OpenAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8), lateReason: "abc"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // ============================================================================ CSE-14

    private async Task<Guid> ClosedTestOfAsync(HR2.IW i, Guid asset)
    {
        var marcus = await PersonAsync(fx, i.W, "MarcusG4");
        var ines = await AdminPersonAsync(fx, i.W, "InesG4");
        var report = await DocumentAsync(fx, i.W, "Flow switch test report");
        var test = await RecordAsync(marcus.Client, Body(Outside, i.Site, "Flow switch test", OutsideFields(asset, "pass", report, Now.AddMinutes(-20)), asset: asset), "the test");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, ines, test, 1), "the test is accepted");
        return test;
    }

    [Fact] // G4-CSE-14: a restoration_test link to a test of another asset is refused at the sign-off (422 precondition_failed restoration_test); a test of the system asset signs (control)
    public async Task G4_CSE14_GivenTestOfOtherAsset_WhenSigned_ThenPreconditionFailed()
    {
        var i = await HR2.ImpWorldAsync(fx, "g414", At(6, 15, 5));
        var imp = await HR2.RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7), link: false);
        Now = At(6, 15, 7, 30);
        var otherAsset = await AssetAsync(fx, i.W, PowerClass, "Fire pump " + Hex(3));
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i.Admin, imp, await ClosedTestOfAsync(i, otherAsset)), "link a test of another asset");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, i.Ravi, imp, 1), 422, "precondition_failed", "restoration_test", "a test of another asset");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, imp));

        var i2 = await HR2.ImpWorldAsync(fx, "g414c", At(6, 15, 5));
        var imp2 = await HR2.RestoredAsync(fx, i2, At(6, 15, 6), At(6, 15, 7), link: false);
        Now = At(6, 15, 7, 30);
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i2.Admin, imp2, await ClosedTestOfAsync(i2, i2.Sprinkler)), "link a test of the system asset");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i2.Ravi, imp2, 1), "the control signs");
    }
}
