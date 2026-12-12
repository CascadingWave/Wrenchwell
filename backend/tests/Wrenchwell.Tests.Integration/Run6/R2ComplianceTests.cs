using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-15 (compliance reports; contract 4: GET /reports/compliance -> [{code, title, available, reason, sourceVerb}] filtered by the
/// caller's verbs; GET /reports/compliance/{code}?siteId=&amp;from=&amp;to=&amp;page=&amp;pageSize= -> {columns, rows, total, truncated, live: true}). QA
/// assumptions: RC1 a report is found by its TITLE words (calibration, inspection, hold, permit, out of service), because contract 4 names
/// the spec codes (RW-CM-01..07) while the entry names cmp_*; RC2 a row is matched by the asset tag or record number anywhere in it (rows may be
/// objects or arrays). Unbuilt sources (permit register, Module K hold workflow) answer available false with "Not set up", never 0 or green;
/// out-of-site ids are 404; never-calibrated instruments come first in the calibration report. Red until R2 exists.
/// </summary>
public sealed class R2ComplianceTests(TestDatabase fx)
{
    private static async Task<JsonObject[]> ListAsync(ApiClient c) => await Inv.ListAsync(c, ComplianceReports);

    private static JsonObject? Find(JsonObject[] list, params string[] words) =>
        list.FirstOrDefault(r => words.Any(w => (S(r, "title") ?? string.Empty).Contains(w, StringComparison.OrdinalIgnoreCase)));

    private static string Code(JsonObject[] list, params string[] words) =>
        S(Find(list, words) ?? throw new Xunit.Sdk.XunitException($"a report titled {string.Join("/", words)}: {new JsonArray(list.Select(x => (JsonNode)Clone(x)).ToArray()).ToJsonString()}"), "code")!;

    private static async Task<JsonObject> RunAsync(ApiClient c, string code, Guid? site = null)
    {
        var res = await c.GetAsync($"{ComplianceReports}/{code}?page=1&pageSize=200" + (site is { } s ? $"&siteId={s}" : string.Empty));
        return await Inv.StatusAsync(res, HttpStatusCode.OK, $"run {code}");
    }

    private static List<string> RowTexts(JsonObject report) => report["rows"] is JsonArray a ? a.Select(r => r?.ToJsonString() ?? string.Empty).ToList() : [];

    // ================================================================================================ list

    [Fact] // RPT-15-AC8 / contract 4: the administrator's list names the calibration, inspections, clock breaches, qualifications, out-of-service and legal-hold reports (available, each with a source verb) and the permit register "Not set up" (available false, never a count)
    public async Task RPT15_AC8_GivenAdministrator_WhenListRead_ThenReportsWithVerbsAndNotSetUpTiles()
    {
        var c = await CtxAsync(fx, "r2-cmp-list");
        var list = await ListAsync(c.Admin);

        foreach (var words in new[] { new[] { "calibration" }, new[] { "inspection" }, new[] { "clock", "breach" }, new[] { "qualification", "certificate" }, new[] { "out-of-service", "out of service" }, new[] { "legal hold" } })
        {
            var r = Find(list, words);
            Assert.True(r is not null && B(r, "available") == true && !string.IsNullOrWhiteSpace(S(r, "sourceVerb")), $"{words[0]} listed, available, with a source verb: {r?.ToJsonString()}");
        }

        var permit = Find(list, "permit");
        Assert.True(permit is not null && B(permit, "available") == false && (S(permit, "reason") ?? string.Empty).Contains("Not set up", StringComparison.Ordinal),
            $"permit register not set up: {permit?.ToJsonString()}");
        Assert.True(permit!["count"] is null && permit["value"] is null, "no figure on a not-set-up tile");
    }

    [Fact] // RPT-15-AC3 / AC7 / contract 4: a caller holding inventory.view only (plus reports.view and a catalog verb) sees the calibration report but neither the inspections (scheduling.view) nor the legal-hold report (records.view); running the legal-hold report is 403
    public async Task RPT15_AC7_GivenInventoryOnlyCaller_WhenListRead_ThenFilteredByVerbs()
    {
        var c = await CtxAsync(fx, "r2-cmp-verbs");
        var holdsCode = Code(await ListAsync(c.Admin), "legal hold");
        var inv = await c.PermsAsync(fx, "cmpinv", [], "reports.view", "reports.export", "inventory.view");

        var list = await ListAsync(inv.Client);

        Assert.NotNull(Find(list, "calibration"));
        Assert.Null(Find(list, "inspection"));
        Assert.Null(Find(list, "legal hold"));
        Assert.Equal(HttpStatusCode.Forbidden, (await inv.Client.GetAsync($"{ComplianceReports}/{holdsCode}")).StatusCode);
    }

    [Fact] // RPT-15-AC8: running an unbuilt source answers "Not set up" (422 report_not_available, or 200 with available false and no rows), never rows of zeros
    public async Task RPT15_AC8_GivenPermitRegister_WhenRun_ThenNotSetUpNeverZero()
    {
        var c = await CtxAsync(fx, "r2-cmp-permit");
        var code = Code(await ListAsync(c.Admin), "permit");

        var res = await c.Admin.GetAsync($"{ComplianceReports}/{code}");
        var body = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject) ?? [];
        if ((int)res.StatusCode == 422) Assert.Equal(ReportNotAvailable, S(body, "code"));
        else Assert.True(res.StatusCode == HttpStatusCode.OK && B(body, "available") == false && RowTexts(body).Count == 0, $"not set up, no rows: {body.ToJsonString()}");
    }

    // ================================================================================================ calibration report

    [Fact] // RPT-15-AC3 / D24: the calibration report lists the never-calibrated instrument first, then the overdue one, then the current one; a Site A caller running it for Site B gets 404
    public async Task RPT15_AC3_GivenNeverOverdueAndCurrentInstruments_WhenCalibrationReportRun_ThenNeverFirstAndSiteScoped()
    {
        var f = await FixtureAsync(fx, "cmp-cal", ownSite: false);
        var c = f.C;
        var today = await TodayAsync(fx, c.Org);
        var (never, neverTag) = await InstrumentAsync(f, "Never gauge");
        var (overdue, overdueTag) = await InstrumentAsync(f, "Overdue gauge");
        var (current, currentTag) = await InstrumentAsync(f, "Current gauge");
        await RecordsAsync(f, overdue, today.AddDays(-400), today.AddDays(-10), 1);
        await RecordsAsync(f, current, today.AddDays(-5), today.AddDays(200), 1);
        _ = never;
        var code = Code(await ListAsync(c.Admin), "calibration");

        var rows = RowTexts(await RunAsync(c.Admin, code, c.SiteA));

        int At(string tag) => rows.FindIndex(r => r.Contains(tag, StringComparison.Ordinal));
        Assert.True(At(neverTag) == 0, $"never calibrated first: {string.Join(" / ", rows)}");
        Assert.True(At(overdueTag) > At(neverTag) && At(currentTag) > At(overdueTag), $"then overdue, then current: {string.Join(" / ", rows)}");

        var siteA = await c.PermsAsync(fx, "cmpsa", [c.SiteA], "reports.view", "reports.export", "inventory.view");
        Assert.Equal(HttpStatusCode.NotFound, (await siteA.Client.GetAsync($"{ComplianceReports}/{code}?siteId={c.SiteB}")).StatusCode);
    }

    private async Task<(Guid Id, string Tag)> InstrumentAsync(Fx f, string name)
    {
        var (id, tag) = await AssetAsync(fx, f, name);
        await Inv.OkAsync(await Inv.SetInstrumentAsync(f.Admin, id), "flag the instrument");
        return (id, tag);
    }

    private Task RecordsAsync(Fx f, Guid asset, DateOnly performed, DateOnly nextDue, int count) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.calibration_record (org_id, id, number, asset_id, performed_on, provider, standard_used, result, next_due, state, approved_by, approved_at, created_by, updated_by)
            SELECT @o, uuidv7(), @n || '-' || g, @a, @p, 'QA lab (synthetic)', 'QA standard (synthetic)', 'pass', @d, 'approved', @ap, now(), @c, @c
            FROM generate_series(1, @k) g
            """, ("o", f.Org), ("n", "CAL" + Hex(6)), ("a", asset), ("p", performed), ("d", nextDue), ("ap", f.C.Admin2Id), ("c", f.C.AdminId), ("k", count));

    // ================================================================================================ inspections report (site-local today)

    [Fact] // RPT-15-AC2: inspections due 8 days ago (due), due today (scheduled), due in 11 days (due), passed, and one 12 days overdue past its hard maximum: the report lists both overdue items and today's, and not the passed one
    public async Task RPT15_AC2_GivenInspectionInstances_WhenReportRun_ThenOverdueListedAndPerformedAbsent()
    {
        var f = await FixtureAsync(fx, "cmp-insp", ownSite: false);
        var c = f.C;
        var today = await TodayAsync(fx, c.Org);
        var (asset, _) = await AssetAsync(fx, f, "Inspected vessel");
        var od1 = await InspectionAsync(f, asset, today.AddDays(-8), "due");
        var dueToday = await InspectionAsync(f, asset, today, "scheduled");
        var later = await InspectionAsync(f, asset, today.AddDays(11), "due");
        var passed = await InspectionAsync(f, asset, today.AddDays(-20), "passed");
        var od2 = await InspectionAsync(f, asset, today.AddDays(-12), "due", hardMax: today.AddDays(-4));
        _ = later;
        var code = Code(await ListAsync(c.Admin), "inspection");

        var rows = RowTexts(await RunAsync(c.Admin, code, c.SiteA));

        Assert.Contains(rows, r => r.Contains(od1, StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Contains(od2, StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Contains(dueToday, StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Contains(passed, StringComparison.Ordinal));
    }

    private async Task<string> InspectionAsync(Fx f, Guid asset, DateOnly due, string state, DateOnly? hardMax = null)
    {
        var number = "INS-" + Hex(8);
        var done = state == "passed";
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.inspection_instance (org_id, id, number, tier, source, state, pm_schedule_id, pm_instance_id, pm_cycle_id, asset_id, site_id, due_local_date,
                hard_max_local_date, site_tz_id, scheduled_start, performed_local_date, performed_at, inspector_name, result, result_recorded_by, result_recorded_at, created_by, updated_by)
            VALUES (@o, @id, @num, 'periodic', 'generated', @st, @p, @pi, @cy, @asset, @site, @due, @hm, 'America/Chicago', @ss, @pd, @pa, @insp, @res, @rb, @ra, @a, @a)
            """, ("o", f.Org), ("id", Guid.CreateVersion7()), ("num", number), ("st", state), ("p", Guid.CreateVersion7()), ("pi", Guid.CreateVersion7()), ("cy", Guid.CreateVersion7()),
            ("asset", asset), ("site", f.Site), ("due", due), ("hm", hardMax), ("ss", state == "scheduled" ? (object)DateTimeOffset.UtcNow : null), ("pd", done ? (object)due : null),
            ("pa", done ? (object)DateTimeOffset.UtcNow.AddDays(-20) : null), ("insp", done ? "QA Inspector (synthetic)" : null), ("res", done ? "pass" : null),
            ("rb", done ? (object)f.C.AdminId : null), ("ra", done ? (object)DateTimeOffset.UtcNow.AddDays(-20) : null), ("a", f.C.AdminId));
        return number;
    }

    // ================================================================================================ out-of-service log

    [Fact] // RPT-15-AC6: an out-of-service interval whose return has no sign-off reference is listed for its asset (the log reads the status events; nothing is changed)
    public async Task RPT15_AC6_GivenIntervalWithoutSignoff_WhenOutOfServiceLogRun_ThenListed()
    {
        var f = await FixtureAsync(fx, "cmp-oos", ownSite: false);
        var (asset, tag) = await AssetAsync(fx, f, "Logged pump");
        var start = DateTimeOffset.UtcNow.AddDays(-6);
        await IntervalAsync(fx, f, asset, start, start.AddHours(5));
        var events = await fx.CountAsync(f.Org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));
        var code = Code(await ListAsync(f.Admin), "out-of-service", "out of service");

        var rows = RowTexts(await RunAsync(f.Admin, code, f.Site));

        Assert.Contains(rows, r => r.Contains(tag, StringComparison.Ordinal) || r.Contains(asset.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(events, await fx.CountAsync(f.Org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset)));
    }

    [Fact] // contract 4: a run answers live true with columns, total and the truncated flag
    public async Task RPT15_Contract4_GivenReport_WhenRun_ThenLiveColumnsTotalTruncated()
    {
        var c = await CtxAsync(fx, "r2-cmp-shape");
        var report = await RunAsync(c.Admin, Code(await ListAsync(c.Admin), "calibration"));

        Assert.True(B(report, "live") == true && report["columns"] is JsonArray && report["total"] is not null && B(report, "truncated") is not null, $"shape: {report.ToJsonString()}");
    }
}
