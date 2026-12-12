using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 review fix round 3 (orchestrator delta review of d38e672; review_findings_d38e672.md C1, C2, C5): red-first tests.
/// H1 the PM import compares and keeps against the caller's EXPORT sites when they export anywhere, else the view sites (G2 import-only tests stay);
/// H2 cancel / decline withdraw every requested extension of the order's deadline clocks (breached clocks included), and no extension is requested or
/// approved afterwards (409); H3 a completed_at correction with no status history to anchor it is refused 422.
/// </summary>
public sealed class ReviewFix3Tests(TestDatabase fx)
{
    private static string Key(string name) => "r4rf3-" + name;

    private Task<long> LiveTargetAsync(Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_id = @a AND removed_at IS NULL", ("p", pm), ("a", asset));

    private Task<string> TagAsync(Guid org, Guid asset) => fx.AsAppAsync(org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", asset)));

    private static async Task<(string[] Header, string[] Row)> OwnRowAsync(ApiClient c, string name)
    {
        var rows = Csv.Parse(await R4Pm.ExportOkAsync(c, q: name));
        return (rows[0], Assert.Single(rows.Skip(1), r => r.Length > 1));
    }

    private static string Unique(string what) => "QAH" + Guid.NewGuid().ToString("N")[..8] + " " + what;

    // ============================================================================ H1 export-limited round trip keeps the targets it could not export

    [Fact] // H1 (b): a user who views Site A and B, exports at Site A only and creates/edits at A and B previews AND commits their own export of a two-site PM: no update, no proposal, and the Site B target stays live
    public async Task H1_GivenExportLimitedUser_WhenOwnExportPreviewedAndCommitted_ThenSiteBTargetKept()
    {
        var c = await R2Pm.SetupAsync(fx, Key("h1-own"));
        var name = Unique("two sites");
        var a = await R3Pm.NewAssetAsync(c);
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(a, c.Site), R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)])));
        var user = await RF2.ViewAbExportAAsync(fx, c, "h1own", "scheduling.create", "scheduling.edit");
        var (header, row) = await OwnRowAsync(user.Client, name);

        var report = await R4Pm.PreviewOkAsync(user.Client, Csv.Write([header, row]), "h1-own.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.True(R4Pm.N(report, "updates") == 0 && R4Pm.N(report, "proposals") == 0 && R4Pm.N(report, "creates") == 0, $"own export round trip changes nothing: {report.ToJsonString()}");
        await R4Pm.CommitOkAsync(user.Client, R4Pm.BatchId(report));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, a));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    [Fact] // H1 (c): the same export-limited user drops one of two Site A targets from their own export: one update; the commit removes that target only; the other Site A target and the Site B target stay live
    public async Task H1_GivenExportLimitedUser_WhenFileDropsASiteATarget_ThenOnlyThatTargetRemoved()
    {
        var c = await R2Pm.SetupAsync(fx, Key("h1-drop"));
        var name = Unique("three targets");
        var a1 = await R3Pm.NewAssetAsync(c);
        var a2 = await R3Pm.NewAssetAsync(c);
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name,
            targets: [R2Pm.AssetTarget(a1, c.Site), R2Pm.AssetTarget(a2, c.Site), R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)])));
        var user = await RF2.ViewAbExportAAsync(fx, c, "h1drop", "scheduling.create", "scheduling.edit");
        var (header, row) = await OwnRowAsync(user.Client, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColAssetTag)] = await TagAsync(c.Org, a1);

        var report = await R4Pm.PreviewOkAsync(user.Client, Csv.Write([header, changed]), "h1-drop.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.Equal(1, R4Pm.N(report, "updates"));
        await R4Pm.CommitOkAsync(user.Client, R4Pm.BatchId(report));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, a1));
        Assert.Equal(0L, await LiveTargetAsync(c.Org, pm, a2));
        Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, c.X.Site2Asset));
    }

    // H1 (a) import-only user: ReviewFix2SitesTests G2_GivenImportOnlyUser_* (changes nothing; a dropped target is removed; no proposal) stay green.

    // ============================================================================ H2 cancel / decline end every pending extension, breached clocks too

    private Task<JsonObject> ExtensionRowAsync(Guid org, Guid ext) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(e)::text FROM app.work_order_clock_extension e WHERE id = @id", ext);

    /// <summary>A 1-day deadline clock started 5 days ago on <paramref name="wo"/> (order back-dated 10 days), breached by the clock job, with one REQUESTED extension.</summary>
    private async Task<(Guid Clock, Guid Pending, DateOnly Start)> BreachedWithPendingAsync(WoQa.Ctx x, Guid wo)
    {
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(1, extensionMaxCount: 2, extensionCapDays: 60, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        await R1b.BackdateOrderAsync(fx, wo, 10);
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-5));
        var clock = R1b.Id(view);
        var start = R1b.ParseDay(view["startLocalDate"]);
        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.Zero);
        Assert.Equal("breached", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["status"]);
        await R3Pm.OkOrCreatedAsync(await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(20), "Parts on back order (synthetic)"), "extension request on the breached clock");
        var pending = R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock), "extensions").Single(e => (string?)e["status"] == "requested"));
        return (clock, pending, start);
    }

    private async Task AssertEndedNotRevivedAsync(WoQa.Ctx x, Guid wo, Guid clock, Guid pending, DateOnly start, string why)
    {
        var p = await ExtensionRowAsync(x.Org, pending);
        Assert.Equal("withdrawn", (string?)p["status"]);
        Assert.Equal(why, (string?)p["decision_reason"]);

        var approve = await R1b.DecideAsync(await fx.Admin2Async(x.O), wo, clock, pending, approve: true);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        var again = await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(25), "Ask again after the cancel (synthetic)");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var d = R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock);
        Assert.Equal("breached", (string?)d["status"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_extension WHERE clock_id = @c", ("c", clock)));
    }

    [Fact] // H2 (cancel): a BREACHED clock with a pending extension request: cancelling the order withdraws the request (reason "order cancelled"); a later approve and a new request are 409; the clock stays breached, never revived
    public async Task H2_GivenBreachedClockWithPendingRequest_WhenOrderCancelled_ThenWithdrawnAndNeverRevived()
    {
        var x = await WoQa.SetupAsync(fx, Key("h2-cancel"));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var (clock, pending, start) = await BreachedWithPendingAsync(x, wo);

        await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        await AssertEndedNotRevivedAsync(x, wo, clock, pending, start, "order cancelled");
    }

    [Fact] // H2 (decline): the same on a pending-approval order that is declined (reason "order declined"); a later approve and a new request are 409; the clock stays breached
    public async Task H2_GivenBreachedClockWithPendingRequest_WhenOrderDeclined_ThenWithdrawnAndNeverRevived()
    {
        var x = await WoQa.SetupAsync(fx, Key("h2-decline"));
        await R3bQa.SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, type: x.TypeCorrective)));
        await WoQa.StepAsync(x.Admin, wo, "submit");
        var (clock, pending, start) = await BreachedWithPendingAsync(x, wo);

        await WoQa.OkAsync(await R3bQa.DeclineAsync(await fx.Admin2Async(x.O), wo, await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListDecline, "over_budget"), "Not this year (synthetic)"), "decline");

        Assert.Equal("declined", await fx.DbStatusAsync(x.Org, wo));
        await AssertEndedNotRevivedAsync(x, wo, clock, pending, start, "order declined");
    }

    // H2 sibling paths: ReviewFix2Tests G6_* (running clock, approved extension untouched) and DeadlineClockApiTests (requests and approvals on open orders) stay green.

    // ============================================================================ H3 no status history: no anchor, refused

    [Fact] // H3: a closed order with NO status events and no recorded completion (set-up by superuser SQL on an imported order) refuses a completed_at correction 422 newValue; nothing recorded
    public async Task H3_GivenOrderWithoutStatusHistory_WhenCompletedAtCorrected_Then422()
    {
        var x = await WoQa.SetupAsync(fx, Key("h3-nohistory"));
        var plain = await R7aQa.ShortCodeAsync(x.Admin, x.PlainAsset);
        var legacy = "H3" + R7aQa.Stamp().ToUpperInvariant() + "-001";
        var batch = await R5Imports.StageAsync(x.Admin, R7aQa.ImportKind, R7aQa.ImportCsv([new R7aQa.ImportRow(legacy, "Historic job without history", "Done", plain, "corrective", "routine")]));
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch));
        var wo = await R7aQa.LegacyIdAsync(fx, x.Org, legacy);
        var first = await RF2.FirstEventAsync(fx, x.Org, wo);
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.work_order_status_event WHERE work_order_id = @w", ("w", wo)); // set-up only (an order with no status history)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET first_completed_at = NULL WHERE id = @w", ("w", wo));

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(x.Admin, wo, RF2.CompletedAt(RF2.Iso(first.AddDays(-1)))), "completedAt without status history", "newValue");
        Assert.Equal(0L, await RF2.AddendaAsync(fx, x.Org, wo));
    }

    // H3 sibling paths: ReviewFix2Tests G1_* (start floor, import floor at the recorded completion, before the first start 422) and ReviewFix1Tests F5_* stay green.
}
