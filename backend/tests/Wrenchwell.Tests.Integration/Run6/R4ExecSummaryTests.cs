using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, RPT-21 (monthly executive summary; r4_contract.md section 0 RPT-21, digest R4.2): a print view built from the SAME snapshot rows
/// as the dashboards (value, the definition version stored on the snapshot, as-of), cost tiles only for a recipient with the cost verb ("Not
/// available for your role" and no figure otherwise), a missing month says "No snapshot for this month" and never 0, reports.view + reports.export
/// to open; a recorded send = a schedule of kind executive_summary, format print_link only, delivering in_app and email_enqueued (no csv file,
/// no PDF), once per period (claim row). R4Q1 route GET /reports/executive-summary?month=YYYY-MM; R4Q2 schedule body. Red until R4.
/// </summary>
public sealed class R4ExecSummaryTests(TestDatabase fx)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Ctx C, DateOnly Month)? _f;
    private static readonly SmtpSink Sink = new(); // kept for the run

    /// <summary>The R1 context with a month snapshot of the backlog at Site A (value 7) for the previous month (planted, RQ7).</summary>
    private async Task<(Ctx C, DateOnly Month)> FAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_f is { } hit) return hit;
            var c = await CtxAsync(fx, "r6r4-exec");
            var today = await TodayAsync(fx, c.Org);
            var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, month, 7m, periodKind: "month");
            await PlantSnapshotAsync(fx, c.Org, Backlog, null, month, 7m, periodKind: "month");
            await R3.UseSinkAsync(c.Admin, Sink); // K318: the organization's mail server, so the email is enqueued
            _f = (c, month);
            return _f.Value;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Path(DateOnly month, Guid? site = null) => $"{ExecSummary}?month={Month(month)}" + (site is { } s ? $"&siteId={s}" : string.Empty);

    private static JsonObject[] AllTiles(JsonNode? summary) => [.. Objects(summary).Where(o => TileRef(o) is not null && (o.ContainsKey("value") || o.ContainsKey("reason") || o.ContainsKey("notice")))];

    [Fact] // RPT-21-AC1: the backlog tile shows the snapshot value 7, the definition version stored on the snapshot row and its as-of time
    public async Task RPT21_AC1_GivenMonthSnapshot_WhenSummaryOpened_ThenValueVersionAndAsOfFromSnapshot()
    {
        var (c, month) = await FAsync();
        var summary = await Inv.StatusAsync(await c.Admin.GetAsync(Path(month, c.SiteA)), HttpStatusCode.OK, "GET executive summary");
        var tile = AllTiles(summary).FirstOrDefault(t => TileRef(t) == Backlog) ?? throw new Xunit.Sdk.XunitException("a backlog tile: " + summary.ToJsonString());
        Assert.Equal(7m, N(tile, "value"));
        Assert.True((tile["definitionVersion"] ?? tile["versionNo"] ?? tile["definition_version"]) is not null, "the tile names its definition version: " + tile.ToJsonString());
        Assert.True((tile["asOf"] ?? tile["computedAt"]) is not null, "the tile carries the as-of time: " + tile.ToJsonString());
    }

    [Fact] // RPT-21-AC3: R1 (Site A, no cost verb) sees "Not available for your role" and no figure on every cost tile; the administrator sees cost tiles
    public async Task RPT21_AC3_GivenRecipientWithoutCostVerb_WhenSummaryOpened_ThenCostTilesRestricted()
    {
        var (c, month) = await FAsync();
        var r1 = await c.PermsAsync(fx, "r6r4-exec-r1", [c.SiteA], "reports.view", "reports.export", "work_orders.view");
        var summary = await Inv.StatusAsync(await r1.Client.GetAsync(Path(month, c.SiteA)), HttpStatusCode.OK, "GET summary as R1");
        var costTiles = AllTiles(summary).Where(t => (TileRef(t) ?? string.Empty).StartsWith("cost.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(costTiles);
        Assert.All(costTiles, t => AssertRestricted(t, "R1 cost tile " + TileRef(t)));
        var admin = await Inv.StatusAsync(await c.Admin.GetAsync(Path(month, c.SiteA)), HttpStatusCode.OK, "GET summary as administrator");
        Assert.DoesNotContain(AllTiles(admin).Where(t => (TileRef(t) ?? string.Empty).StartsWith("cost.", StringComparison.Ordinal)),
            t => t.ToJsonString().Contains(NotForRole, StringComparison.Ordinal));
    }

    [Fact] // RPT-21-AC5: a month without snapshots: tiles say "No snapshot for this month", none shows 0 for missing data, nothing is recomputed (no snapshot row written)
    public async Task RPT21_AC5_GivenNoSnapshots_WhenSummaryOpened_ThenNoSnapshotTextNeverZero()
    {
        var c = await CtxAsync(fx, "r6r4-exec-empty");
        var month = new DateOnly(2024, 1, 1);
        var before = await SnapshotCountAsync(fx, c.Org);
        var res = await c.Admin.GetAsync(Path(month));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET summary: 200, got {(int)res.StatusCode}: {body}");
        Assert.Contains("No snapshot for this month", body, StringComparison.Ordinal);
        Assert.DoesNotContain(AllTiles(JsonNode.Parse(body)), t => N(t, "value") == 0m);
        Assert.Equal(before, await SnapshotCountAsync(fx, c.Org));
    }

    [Fact] // digest R4.2: the summary needs reports.view + reports.export: reports.view alone and no reports grant are 403
    public async Task RPT21_AC8_GivenMissingVerbs_WhenOpening_Then403()
    {
        var (c, month) = await FAsync();
        var viewOnly = await c.PermsAsync(fx, "r6r4-exec-view", [], "reports.view", "work_orders.view");
        var none = await c.PermsAsync(fx, "r6r4-exec-none", [], "work_orders.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewOnly.Client.GetAsync(Path(month))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.Client.GetAsync(Path(month))).StatusCode);
    }

    [Fact] // RPT-21-AC2 / AC6: a monthly executive_summary schedule (print_link) delivers in_app and email_enqueued to the recipient, no csv_file, no PDF; a re-run of the period delivers nothing more; format csv is 422
    public async Task RPT21_AC2_AC6_GivenMonthlySchedule_WhenRunTwice_ThenViewLinkOnceNoPdf()
    {
        var (c, _) = await FAsync();
        await RefusedAnyAsync(await CreateScheduleAsync(c.Admin, ScheduleBody("Exec CSV (QA) " + Hex(6), null, [c.Admin2Id], "monthly", "csv", "executive_summary", dayOfMonth: 1, timeOfDay: "07:00")),
            422, "executive summary as csv", "schedule_format_invalid");
        var id = await ScheduleOkAsync(c.Admin, ScheduleBody("Exec monthly (QA) " + Hex(6), null, [c.Admin2Id], "monthly", "print_link", "executive_summary", dayOfMonth: 1, timeOfDay: "07:00"));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, id));
        await RunScheduleJobAsync(fx, c.Org);

        var methods = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, "SELECT method || '|' || status FROM app.report_delivery WHERE schedule_id = @s ORDER BY method", ("s", id)));
        Assert.Contains(methods, m => m.StartsWith("in_app|", StringComparison.Ordinal) && !m.Contains("|skipped", StringComparison.Ordinal));
        Assert.Contains(methods, m => m.StartsWith("email_enqueued|", StringComparison.Ordinal));
        Assert.DoesNotContain(methods, m => m.StartsWith("csv_file|", StringComparison.Ordinal));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.file_object f JOIN app.report_delivery d ON d.org_id = f.org_id AND d.file_id = f.id WHERE d.schedule_id = @s AND (f.content_type = 'application/pdf' OR f.original_name ILIKE '%.pdf')", ("s", id)));
        var count = await DeliveriesAsync(fx, c.Org, id);

        await RunScheduleJobAsync(fx, c.Org, 2);
        Assert.Equal(count, await DeliveriesAsync(fx, c.Org, id));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_schedule_run WHERE schedule_id = @s", ("s", id)));
    }
}
