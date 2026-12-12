using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 review fix round 2 helpers (orchestrator delta review of 3d95cd8; brief dev_scratch\briefs\rf2_fixes.md). Everything is reached through
/// HTTP, SQL text or the existing job helpers so the project compiles before the fixes exist (red). Set-up only SQL is marked as such.
/// </summary>
public static class RF2
{
    public static string Key(string name) => "r4rf2-" + name;

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static Dictionary<string, object?> CompletedAt(string value) =>
        R6bQa.Addendum(reason: "Completion was recorded at the wrong time (synthetic)", targetKind: "field", fieldName: R4Pm.CompletionField, newValue: value, body: null);

    public static Task<long> AddendaAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", wo));

    /// <summary>The earliest occurred_at among the order's status events (any transition).</summary>
    public static async Task<DateTimeOffset> FirstEventAsync(TestDatabase fx, Guid org, Guid wo) =>
        new(DateTime.SpecifyKind(await fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTime>(c,
            "SELECT min(occurred_at) FROM app.work_order_status_event WHERE work_order_id = @w", ("w", wo))), DateTimeKind.Utc));

    /// <summary>A user viewing Site A and Site B (role 1, plus <paramref name="extra"/>) who exports at Site A only (role 2: view + export at A).</summary>
    public static async Task<R3bQa.U> ViewAbExportAAsync(TestDatabase fx, R2Pm.Ctx c, string who, params string[] extra)
    {
        var u = await R7.RoleUserAsync(fx, c, who, [c.Site, c.Site2], ["scheduling.view", .. extra]);
        var exportRole = await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA RF2 exp {Guid.NewGuid():N}"[..28], description = "RF2 export at Site A", sessionTimeoutOverrideMinutes = (int?)null,
                permissions = new[] { "scheduling.view", "scheduling.export" }, rowVersion = (int?)null }), "create export role");
        await R1b.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = R1b.Id(exportRole), allSites = false, siteIds = new[] { c.Site }, reason = "QA export at Site A only" }), "assign export role at Site A");
        return new R3bQa.U(u.Id, await fx.SessionAsync(c.X.O.Org.Code, u.Email), u.Name, u.Email);
    }
}

/// <summary>
/// Run 4 review fix round 2 (work orders and deadline clocks): G1 the corrected completion's lower bound is the first start event (else the first
/// status event), never the creation; G5 the deadline breach job loads only the due clocks; G6 cancel / decline end the pending extension
/// requests of the clocks they close; G8 the two pm_cycle cancel_cause checks carry every value. Red first.
/// </summary>
public sealed class ReviewFix2Tests(TestDatabase fx)
{
    // ============================================================================ G1 corrected completion lower bound

    [Fact] // G1 (a), Developer ruling RS-1 (K175): an IMPORTED closed order (WOM-44, historical dates, created today, no start event; its import event sits at the file's close instant) accepts a corrected completion at its RECORDED historical completion (first_completed_at, before the close and before CreatedAt); one second before that is 422 newValue
    public async Task G1_GivenImportedClosedOrder_WhenCompletedAtCorrectedToRecordedCompletion_ThenAcceptedAndEarlier422()
    {
        var x = await WoQa.SetupAsync(fx, RF2.Key("g1-import"));
        var plain = await R7aQa.ShortCodeAsync(x.Admin, x.PlainAsset);
        var legacy = "G1" + R7aQa.Stamp().ToUpperInvariant() + "-001";
        var batch = await R5Imports.StageAsync(x.Admin, R7aQa.ImportKind, R7aQa.ImportCsv([new R7aQa.ImportRow(legacy, "Historic seal job", "Seal replaced", plain, "corrective", "routine")]));
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch));
        var wo = await R7aQa.LegacyIdAsync(fx, x.Org, legacy);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
        var first = await RF2.FirstEventAsync(fx, x.Org, wo);
        Assert.True(first < DateTimeOffset.UtcNow.AddDays(-30), $"pre-condition: the import event carries the historical date ({first:O})");

        var doneUtc = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT first_completed_at FROM app.work_order WHERE id = @w", ("w", wo)));
        var done = new DateTimeOffset(DateTime.SpecifyKind(doneUtc, DateTimeKind.Utc));
        Assert.True(done < first, $"pre-condition: the recorded historical completion ({done:O}) is before the import event at the close ({first:O})");

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(x.Admin, wo, RF2.CompletedAt(RF2.Iso(done.AddSeconds(-1)))), "completedAt before the recorded completion", "newValue");
        Assert.Equal(0L, await RF2.AddendaAsync(fx, x.Org, wo));

        var view = await R6bQa.AddAddendumOkAsync(x.Admin, wo, RF2.CompletedAt(RF2.Iso(done)));

        Assert.Equal(R4Pm.CompletionField, (string?)view["fieldName"]);
        Assert.Equal(1L, await RF2.AddendaAsync(fx, x.Org, wo));
    }

    /// <summary>A routine order assigned to a technician who records the START late (occurredAt two days back, with a late reason), completes and the second administrator closes it.</summary>
    private async Task<(WoQa.Ctx X, Guid Wo, DateTimeOffset Started)> LateEnteredAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, RF2.Key(key));
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "rf2g1", x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x, "RF2 low-risk fan");
        var wo = await R6aQa.AssignedAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var started = DateTimeOffset.UtcNow.AddDays(-2);
        await WoQa.OkAsync(await WoQa.MoveAsync(tec.Client, wo, new
        {
            transition = "start", rowVersion = await R3bQa.RvAsync(tec.Client, wo), reasonId = (Guid?)null, reasonText = (string?)null, occurredAt = (DateTimeOffset?)started,
            lateReason = "Job done before the order was entered (synthetic)", scheduledStart = (DateTimeOffset?)null, gateReason = (string?)null,
        }), "late-entered start");
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(await fx.Admin2Async(x.O), wo), "close");
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
        return (x, wo, started);
    }

    [Fact] // G1 (b): a late-entered order (its start event occurred two days before the order was created) accepts a corrected completion one day back: before CreatedAt, after the first start
    public async Task G1_GivenLateEnteredOrder_WhenCompletedAtBeforeCreatedAfterStart_ThenAccepted()
    {
        var (x, wo, _) = await LateEnteredAsync("g1-late");

        var view = await R6bQa.AddAddendumOkAsync(x.Admin, wo, RF2.CompletedAt(RF2.Iso(DateTimeOffset.UtcNow.AddDays(-1))));

        Assert.Equal(R4Pm.CompletionField, (string?)view["fieldName"]);
        Assert.Equal(1L, await RF2.AddendaAsync(fx, x.Org, wo));
    }

    [Fact] // G1 (c): on the same late-entered order a corrected completion before the first start event is 422 newValue; nothing recorded
    public async Task G1_GivenLateEnteredOrder_WhenCompletedAtBeforeFirstStart_Then422()
    {
        var (x, wo, started) = await LateEnteredAsync("g1-late-early");

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(x.Admin, wo, RF2.CompletedAt(RF2.Iso(started.AddHours(-1)))), "completedAt before the first start", "newValue");

        Assert.Equal(0L, await RF2.AddendaAsync(fx, x.Org, wo));
    }

    // ============================================================================ G5 the breach job loads only the due clocks

    private static async Task<Guid> TemplateIdAsync(WoQa.Ctx x, int days, int extensions = 0, int? capDays = null) =>
        R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(days, extensionMaxCount: extensions, extensionCapDays: capDays, effectiveFrom: R1b.LocalToday(Chicago))));

    private const string Chicago = "America/Chicago";

    [Fact] // G5: twelve open deadline clocks of which two are past due: the job breaches exactly the two (two breach audits), the ten others stay running
    public async Task G5_GivenTwelveOpenClocksTwoDue_WhenClockJobRuns_ThenExactlyTwoBreached()
    {
        var x = await WoQa.SetupAsync(fx, RF2.Key("g5-many"));
        var shortT = await TemplateIdAsync(x, 1);
        var longT = await TemplateIdAsync(x, 30);
        var clocks = new List<Guid>();
        for (var k = 0; k < 12; k++)
        {
            var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
            clocks.Add(R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, k < 2 ? shortT : longT, DateTimeOffset.UtcNow)));
        }

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));

        var statuses = new List<string?>();
        foreach (var c in clocks) statuses.Add((string?)(await R1b.ClockRowAsync(fx, x.Org, c))["deadline_status"]);
        Assert.Equal(["breached", "breached"], statuses.Take(2));
        Assert.All(statuses.Skip(2), s => Assert.Equal("running", s));
        var audits = 0L;
        foreach (var c in clocks) audits += await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, c);
        Assert.Equal(2L, audits);
    }

    // ============================================================================ G6 cancel / decline end the pending extension requests

    private Task<JsonObject> ExtensionRowAsync(Guid org, Guid ext) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(e)::text FROM app.work_order_clock_extension e WHERE id = @id", ext);

    /// <summary>A running deadline clock (2 extensions allowed) with one APPROVED extension and one REQUESTED (pending) extension.</summary>
    private async Task<(Guid Clock, Guid Approved, Guid Pending)> ClockWithPendingAsync(WoQa.Ctx x, Guid wo)
    {
        var tid = await TemplateIdAsync(x, 1, extensions: 2, capDays: 30);
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = R1b.Id(view);
        var start = R1b.ParseDay(view["startLocalDate"]);
        var admin2 = await fx.Admin2Async(x.O);
        await R1b.OkAsync(await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(2), "Parts on back order (synthetic)"), "first extension request");
        var first = R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock), "extensions").Single());
        await R1b.OkAsync(await R1b.DecideAsync(admin2, wo, clock, first, approve: true), "approve the first extension");
        await R1b.OkAsync(await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(4), "Vendor slipped again (synthetic)"), "second extension request");
        var pending = R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock), "extensions").Single(e => (string?)e["status"] == "requested"));
        return (clock, first, pending);
    }

    private async Task AssertEndedAsync(WoQa.Ctx x, Guid clock, Guid approved, Guid pending, string why)
    {
        var p = await ExtensionRowAsync(x.Org, pending);
        Assert.Equal("withdrawn", (string?)p["status"]);
        Assert.NotNull(p["decided_at"]);
        Assert.Null(p["decided_by"]);
        Assert.Equal(why, (string?)p["decision_reason"]);
        Assert.Equal(2L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockRetargeted, pending)); // the request, then its end
        Assert.Contains("\"withdrawn\"", await RF1.ClockAuditTextAsync(fx, x.Org, R1b.ClockRetargeted, pending), StringComparison.Ordinal);
        var a = await ExtensionRowAsync(x.Org, approved);
        Assert.Equal("approved", (string?)a["status"]);
        Assert.NotEqual(why, (string?)a["decision_reason"]);
        Assert.Equal("closed", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
    }

    [Fact] // G6 (cancel): cancelling the order closes its clock AND ends the pending extension request (withdrawn, decided_at set, no decider, reason "order cancelled", workorders.clock.retargeted as the withdraw path writes); the approved extension is untouched
    public async Task G6_GivenPendingExtension_WhenOrderCancelled_ThenRequestWithdrawnAndApprovedUntouched()
    {
        var x = await WoQa.SetupAsync(fx, RF2.Key("g6-cancel"));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, priority: x.PrioEmergency)));
        var (clock, approved, pending) = await ClockWithPendingAsync(x, wo);

        await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        await AssertEndedAsync(x, clock, approved, pending, "order cancelled");
    }

    [Fact] // G6 (decline): declining the pending order ends the pending extension request the same way (reason "order declined"); the approved extension is untouched
    public async Task G6_GivenPendingExtension_WhenOrderDeclined_ThenRequestWithdrawnAndApprovedUntouched()
    {
        var x = await WoQa.SetupAsync(fx, RF2.Key("g6-decline"));
        await R3bQa.SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, type: x.TypeCorrective)));
        await WoQa.StepAsync(x.Admin, wo, "submit");
        var (clock, approved, pending) = await ClockWithPendingAsync(x, wo);

        await WoQa.OkAsync(await R3bQa.DeclineAsync(await fx.Admin2Async(x.O), wo, await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListDecline, "over_budget"), "Not this year (synthetic)"), "decline");

        Assert.Equal("declined", await fx.DbStatusAsync(x.Org, wo));
        await AssertEndedAsync(x, clock, approved, pending, "order declined");
    }

    // ============================================================================ G8 the pm_cycle cancel_cause checks

    [Fact] // G8 (process): both CHECKs on app.pm_cycle.cancel_cause exist (M049 names re-added by M058), are validated, and carry order_declined and every earlier value
    public async Task G8_GivenPmCycle_WhenCancelCauseChecksRead_ThenBothCarryEveryValue()
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        foreach (var name in new[] { "pm_cycle_cancel_cause_check", "ck_pm_cycle_cancel_cause" })
        {
            var def = await Sql.ScalarAsync<string>(conn,
                "SELECT pg_get_constraintdef(c.oid) || CASE WHEN c.convalidated THEN ' [validated]' ELSE ' [not validated]' END FROM pg_constraint c WHERE c.conrelid = 'app.pm_cycle'::regclass AND c.conname = @n",
                ("n", name));
            Assert.False(string.IsNullOrEmpty(def), $"{name} exists on app.pm_cycle");
            foreach (var v in new[] { "order_cancelled", "order_declined", "retired_cancelled", "retired_converted", "skipped_group" })
            {
                Assert.True(def.Contains($"'{v}'", StringComparison.Ordinal), $"{name} carries '{v}': {def}");
            }

            Assert.EndsWith("[validated]", def, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// Run 4 review fix round 2 (scheduling): G2 the PM import compares and replaces against the caller's VIEW sites (the export keeps its export-site
/// narrowing); G3 the proposal-site check applies to approve only; G4 it fails closed on a target or stop that resolves to no site; G7 the break-ins
/// CSV needs scheduling.export at the site. Red first.
/// </summary>
public sealed class ReviewFix2SitesTests(TestDatabase fx)
{
    private const string ApproveScopeCode = "pm_approve_site_scope";

    private Task<long> LiveTargetAsync(Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_id = @a AND removed_at IS NULL", ("p", pm), ("a", asset));

    private Task<string> TagAsync(Guid org, Guid asset) => fx.AsAppAsync(org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", asset)));

    private static async Task<(string[] Header, string[] Row)> AdminRowAsync(ApiClient admin, string name)
    {
        var rows = Csv.Parse(await R4Pm.ExportOkAsync(admin, q: name));
        return (rows[0], Assert.Single(rows.Skip(1), r => r.Length > 1));
    }

    private static string Unique(string what) => "QAG" + Guid.NewGuid().ToString("N")[..8] + " " + what;

    // ============================================================================ G2 the import compares against the VIEW sites

    [Fact] // G2: an import-only user (scheduling.view + create + edit at Site A and B, NO export) previews a file built from the administrator's export rows of a two-site PM: it changes nothing (0 creates, 0 updates, 0 proposals, no error)
    public async Task G2_GivenImportOnlyUser_WhenAdminExportRoundTripped_ThenChangesNothing()
    {
        var c = await R2Pm.SetupAsync(fx, RF2.Key("g2-roundtrip"));
        var name = Unique("two sites");
        await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site), R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)]));
        var user = await R7.RoleUserAsync(fx, c, "g2imp", [c.Site, c.Site2], "scheduling.view", "scheduling.create", "scheduling.edit");
        var (header, row) = await AdminRowAsync(c.Admin, name);

        var report = await R4Pm.PreviewOkAsync(user.Client, Csv.Write([header, row]), "g2-roundtrip.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.True(R4Pm.N(report, "updates") == 0 && R4Pm.N(report, "proposals") == 0 && R4Pm.N(report, "creates") == 0, $"a round trip changes nothing: {report.ToJsonString()}");
    }

    [Fact] // G2: the import-only user (view + create + edit at Site A, NO export) removes one of two Site A targets in a file built from the administrator's export: the preview is one update and the commit removes that target, the other stays
    public async Task G2_GivenImportOnlyUser_WhenFileDropsATarget_ThenTargetRemoved()
    {
        var c = await R2Pm.SetupAsync(fx, RF2.Key("g2-remove"));
        var name = Unique("two assets");
        var a1 = await R3Pm.NewAssetAsync(c);
        var a2 = await R3Pm.NewAssetAsync(c);
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(a1, c.Site), R2Pm.AssetTarget(a2, c.Site)])));
        var user = await R7.RoleUserAsync(fx, c, "g2rem", [c.Site], "scheduling.view", "scheduling.create", "scheduling.edit");
        var (header, row) = await AdminRowAsync(c.Admin, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColAssetTag)] = await TagAsync(c.Org, a1);

        var report = await R4Pm.PreviewOkAsync(user.Client, Csv.Write([header, changed]), "g2-remove.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.Equal(1, R4Pm.N(report, "updates"));
        await R4Pm.CommitOkAsync(user.Client, R4Pm.BatchId(report));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, a1));
        Assert.Equal(0L, await LiveTargetAsync(c.Org, pm, a2));
    }

    [Fact] // G2: the import-only user's unchanged row of an ACTIVE REGULATED two-site PM makes no proposal (0 proposals, 0 updates, no error)
    public async Task G2_GivenImportOnlyUser_WhenRegulatedRowUnchanged_ThenNoProposal()
    {
        var c = await R2Pm.SetupAsync(fx, RF2.Key("g2-regulated"));
        var name = Unique("regulated two sites");
        var pm = R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, name: name, triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))],
            targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site), R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)]))));
        var user = await R7.RoleUserAsync(fx, c, "g2reg", [c.Site, c.Site2], "scheduling.view", "scheduling.create", "scheduling.edit");
        var (header, row) = await AdminRowAsync(c.Admin, name);

        var report = await R4Pm.PreviewOkAsync(user.Client, Csv.Write([header, row]), "g2-regulated.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.True(R4Pm.N(report, "proposals") == 0 && R4Pm.N(report, "updates") == 0, $"an unchanged regulated row makes no proposal: {report.ToJsonString()}");
        Assert.Empty(await R4Pm.ProposalsOfAsync(fx, c.Org, pm));
    }

    // ============================================================================ G3 / G4 the proposal-site check

    private async Task<(R2Pm.Ctx C, Guid Pm)> RegulatedSiteAPmAsync(string key)
    {
        var c = await R2Pm.SetupAsync(fx, RF2.Key(key));
        var pm = R1b.Id(await R2Pm.ActiveRegulatedAsync(fx, c, R2Pm.Regulated(R2Pm.Input(c, triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))],
            targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]))));
        return (c, pm);
    }

    [Fact] // G3: a proposal adding a Site B target cannot be APPROVED by the Site A approver (403 pm_approve_site_scope, still Proposed) but CAN be REJECTED by them (Rejected, PM unchanged)
    public async Task G3_GivenProposalAddingSiteB_WhenSiteAApproverDecides_ThenApprove403AndRejectAllowed()
    {
        var (c, pm) = await RegulatedSiteAPmAsync("g3-reject");
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "g3supa", c.Site);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => ((List<Dictionary<string, object?>>)i["targets"]!).Add(R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)),
            reason: "Authority bulletin QA-9 adds the Site B unit"));

        await R1b.CodeAsync(await R2Pm.DecideAsync(supA.Client, pid, true), HttpStatusCode.Forbidden, ApproveScopeCode, "Site A approver approves a Site B proposal");
        Assert.Equal(PmProposalStates.Proposed, (string?)(await R2Pm.ProposalAsync(c.Admin, pid))["state"]);

        var rejected = await R1b.OkAsync(await R2Pm.DecideAsync(supA.Client, pid, false, "Not until the Site B survey is done"), "Site A approver rejects");

        Assert.Equal(PmProposalStates.Rejected, (string?)rejected["state"]);
        Assert.Equal(1, (int)(await R2Pm.ViewAsync(c.Admin, pm))["version"]!);
        Assert.Equal(0L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    /// <summary>A no-new-site proposal (longer maximum) whose stored snapshot is then given one extra target or stop by set-up SQL (superuser, triggers off).</summary>
    private async Task<(R2Pm.Ctx C, Guid Proposal)> ProposalWithSnapshotAsync(string key, Func<R2Pm.Ctx, (string Sql, string Json)> extra)
    {
        var (c, pm) = await RegulatedSiteAPmAsync(key);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => i["hardMaxValue"] = 18));
        var (sql, json) = extra(c);
        var n = await fx.SuperExecWithoutTriggersAsync($"UPDATE app.pm_change_proposal SET proposed_snapshot = {sql} WHERE id = @pid", ("pid", pid), ("t", json)); // set-up only
        Assert.Equal(1, n);
        return (c, pid);
    }

    private const string AddTarget = "jsonb_set(proposed_snapshot, '{input,targets}', coalesce(proposed_snapshot->'input'->'targets', '[]'::jsonb) || jsonb_build_array(@t::jsonb))";
    private const string SetStops = "jsonb_set(proposed_snapshot, '{input,stops}', jsonb_build_array(@t::jsonb))";

    private static string Target(string type, Guid? asset, Guid? cls, Guid? location, Guid? site) => new JsonObject
    {
        ["targetType"] = type, ["assetId"] = asset?.ToString(), ["assetClassId"] = cls?.ToString(), ["locationId"] = location?.ToString(), ["siteId"] = site?.ToString(),
    }.ToJsonString();

    private static string Stop(Guid? asset, Guid? location) => new JsonObject
    {
        ["assetId"] = asset?.ToString(), ["locationId"] = location?.ToString(), ["checklistTemplateId"] = null, ["sequence"] = 1,
    }.ToJsonString();

    /// <summary>The extra snapshot entry of each case: asset / location / class target / route stop / unknown type, unresolvable to a site.</summary>
    private static (string Sql, string Json) Unresolved(string kind, R2Pm.Ctx c) => kind switch
    {
        "asset" => (AddTarget, Target("asset", Guid.CreateVersion7(), null, null, c.Site)),
        "location" => (AddTarget, Target("location", null, null, Guid.CreateVersion7(), c.Site)),
        "asset_class_no_site" => (AddTarget, Target("asset_class", null, c.X.S.MotorClass, null, null)),
        "stop_missing_asset" => (SetStops, Stop(Guid.CreateVersion7(), null)),
        "stop_empty" => (SetStops, Stop(null, null)),
        "unknown_type" => (AddTarget, Target("zone", null, null, null, c.Site)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The extra snapshot entry of each case, resolvable to Site B: a class target at B, a location at B, a route stop on the Site B asset or room.</summary>
    private static (string Sql, string Json) SiteB(string kind, R2Pm.Ctx c) => kind switch
    {
        "asset_class" => (AddTarget, Target("asset_class", null, c.X.S.MotorClass, null, c.Site2)),
        "location" => (AddTarget, Target("location", null, null, c.X.S.Site2Room, c.Site2)),
        "stop_asset" => (SetStops, Stop(c.X.Site2Asset, null)),
        "stop_location" => (SetStops, Stop(null, c.X.S.Site2Room)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory] // G4 (fail closed): the proposal snapshot names a target or stop that resolves to no site (asset or location that does not exist, a class target without its site, a stop on a missing asset or naming nothing, an unknown target type): the Site A approver's APPROVE is refused 403 pm_approve_site_scope and the proposal stays Proposed
    [InlineData("asset")]
    [InlineData("location")]
    [InlineData("asset_class_no_site")]
    [InlineData("stop_missing_asset")]
    [InlineData("stop_empty")]
    [InlineData("unknown_type")]
    public async Task G4_GivenSnapshotEntryWithoutSite_WhenSiteAApproverApproves_Then403(string kind)
    {
        var (c, pid) = await ProposalWithSnapshotAsync("g4-none-" + kind.Replace('_', '-'), cc => Unresolved(kind, cc));
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "g4n" + kind[..3], c.Site);

        await R1b.CodeAsync(await R2Pm.DecideAsync(supA.Client, pid, true), HttpStatusCode.Forbidden, ApproveScopeCode, $"approve with an unresolvable {kind}");

        Assert.Equal(PmProposalStates.Proposed, (string?)(await R2Pm.ProposalAsync(c.Admin, pid))["state"]);
    }

    [Theory] // G4 (every target type): a snapshot entry at Site B of each type the check resolves (class target with its site, location, route stop by asset, route stop by location; the asset target is F9's test) refuses the Site A approver's APPROVE 403 pm_approve_site_scope
    [InlineData("asset_class")]
    [InlineData("location")]
    [InlineData("stop_asset")]
    [InlineData("stop_location")]
    public async Task G4_GivenSnapshotEntryAtSiteB_WhenSiteAApproverApproves_Then403(string kind)
    {
        var (c, pid) = await ProposalWithSnapshotAsync("g4-siteb-" + kind.Replace('_', '-'), cc => SiteB(kind, cc));
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "g4b" + kind[..3], c.Site);

        await R1b.CodeAsync(await R2Pm.DecideAsync(supA.Client, pid, true), HttpStatusCode.Forbidden, ApproveScopeCode, $"approve with a Site B {kind}");

        Assert.Equal(PmProposalStates.Proposed, (string?)(await R2Pm.ProposalAsync(c.Admin, pid))["state"]);
    }

    [Fact] // G4 sibling: a no-new-site proposal (snapshot unchanged) is still approved by the Site A approver
    public async Task G4_Sibling_GivenProposalWithoutNewSite_WhenSiteAApproverApproves_ThenApproved()
    {
        var (c, pm) = await RegulatedSiteAPmAsync("g4-nosite");
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "g4sib", c.Site);
        var pid = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, pm, i => i["hardMaxValue"] = 18));

        var decided = await R1b.OkAsync(await R2Pm.DecideAsync(supA.Client, pid, true), "Site A approver approves a Site A change");

        Assert.Equal(PmProposalStates.Approved, (string?)decided["state"]);
        Assert.Equal(2, (int)(await R2Pm.ViewAsync(c.Admin, pm))["version"]!);
    }

    // ============================================================================ G7 the break-ins CSV needs scheduling.export at the site

    [Fact] // G7: a user with scheduling.export at Site A and scheduling.view only at Site B: the break-ins CSV of Site B is 403 (no export audit), of Site A 200 (one export audit)
    public async Task G7_GivenExportAtAViewAtB_WhenBreakInsCsvRequested_ThenB403A200()
    {
        var c = await R6a.CtxAsync(fx, RF2.Key("g7-breakins"));
        var user = await RF2.ViewAbExportAAsync(fx, c, "g7bi");
        var before = await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated);

        await R2Pm.ForbiddenAsync(await R6a.BreakinsCsvAsync(user.Client, c.Site2), "break-ins CSV at the view-only site");
        Assert.Equal(before, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));

        await R6a.CsvOkAsync(await R6a.BreakinsCsvAsync(user.Client, c.Site), "break-ins CSV at the export site");
        Assert.Equal(before + 1, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));
    }

    [Fact] // G7 sibling: the planning print CSV of the same user is unchanged: Site B 403, Site A 200
    public async Task G7_Sibling_GivenExportAtAViewAtB_WhenPrintCsvRequested_ThenB403A200()
    {
        var c = await R6a.CtxAsync(fx, RF2.Key("g7-print"));
        var user = await RF2.ViewAbExportAAsync(fx, c, "g7pr");

        await R2Pm.ForbiddenAsync(await R6b.PrintCsvAsync(user.Client, c.Site2, R6a.Today()), "print CSV at the view-only site");
        await R6a.CsvOkAsync(await R6b.PrintCsvAsync(user.Client, c.Site, R6a.Today()), "print CSV at the export site");
    }
}
