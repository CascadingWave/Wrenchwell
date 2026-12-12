using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, CO-R6-5 backend (contract 5): GET /inventory/calibration ranks by INSTRUMENT (overdue or never first, then the instrument's
/// CURRENT next due), headline rows before history rows when more than 2000 rows exist (history of one instrument cannot crowd out another),
/// each instrument's history by its own performed date, and reports the cut (QA assumption CC1: the endpoint stays a bare array, D16, so the cut
/// is a response header: X-Truncated: true or X-Total-Rows above 2000); the export keeps every row in the grouped order and refuses over the cap
/// (422 export_too_large) before materialising. Records are planted in bulk as the superuser (RF2 D4 pattern; setup only). Red until R2 exists.
/// </summary>
public sealed class R2CalibrationTests(TestDatabase fx)
{
    private const int Cap = 2000;

    private async Task<(Guid Id, string Tag)> InstrumentAsync(Fx f, string name)
    {
        var (id, tag) = await AssetAsync(fx, f, name);
        await Inv.OkAsync(await Inv.SetInstrumentAsync(f.Admin, id), "flag the instrument");
        return (id, tag);
    }

    /// <summary><paramref name="count"/> approved pass records: record g performed <paramref name="latest"/> minus g-1 days, next due performed plus <paramref name="dueAfterDays"/>.</summary>
    private Task RecordsAsync(Fx f, Guid asset, DateOnly latest, int dueAfterDays, int count) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.calibration_record (org_id, id, number, asset_id, performed_on, provider, standard_used, result, next_due, state, approved_by, approved_at, created_by, updated_by)
            SELECT @o, uuidv7(), @n || '-' || g, @a, @p - (g - 1), 'QA lab (synthetic)', 'QA standard (synthetic)', 'pass', @p - (g - 1) + @d, 'approved', @ap,
                   now() - make_interval(secs => g), @c, @c
            FROM generate_series(1, @k) g
            """, ("o", f.Org), ("n", "CAL" + Hex(6)), ("a", asset), ("p", latest), ("d", dueAfterDays), ("ap", f.C.Admin2Id), ("c", f.C.AdminId), ("k", count));

    private static async Task<(JsonObject[] Rows, HttpResponseMessage Res)> ListAsync(ApiClient c, string query = "")
    {
        var res = await c.GetAsync(Calibration + query);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET calibration: {(int)res.StatusCode} {text}");
        return (Inv.Items(JsonNode.Parse(text)), res);
    }

    private static bool Truncated(HttpResponseMessage res) =>
        (res.Headers.TryGetValues("X-Truncated", out var t) && t.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase)))
        || (res.Headers.TryGetValues("X-Total-Rows", out var n) && n.Any(v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) && x > Cap));

    private static DateOnly? Performed(JsonObject r) => S(r, "performedOn") is { } s ? DateOnly.Parse(s, CultureInfo.InvariantCulture) : null;

    [Fact] // CO-R6-5-AC1: 2001 records of one current instrument plus one never-calibrated instrument: 2000 rows come back, the never-calibrated instrument's row is FIRST (rank 0), and the cut is reported
    public async Task CO5_AC1_GivenOverCapAndNeverCalibrated_WhenListed_ThenNeverFirstAndTruncatedReported()
    {
        var f = await FixtureAsync(fx, "cal-never", ownSite: false);
        var today = await TodayAsync(fx, f.Org);
        var (bulk, _) = await InstrumentAsync(f, "Bulk gauge");
        var (never, _) = await InstrumentAsync(f, "Never gauge");
        await RecordsAsync(f, bulk, today.AddDays(-1), 200, Cap + 1);

        var (rows, res) = await ListAsync(f.Admin);

        Assert.Equal(Cap, rows.Length);
        Assert.Equal(never.ToString(), S(rows[0], "assetId"));
        Assert.Equal("never", S(rows[0], "status"));
        Assert.True(Truncated(res), "the list reports the cut (X-Truncated or X-Total-Rows)");
        _ = bulk;
    }

    [Fact] // CO-R6-5-AC2: overdue X with 2000 records and overdue Y with 1: the first two rows are the headline rows of X and Y (Y never cut), then X's history by its own performed date descending
    public async Task CO5_AC2_GivenTwoOverdueInstrumentsWithManyRecords_WhenListed_ThenBothHeadlinesFirstThenHistoryByOwnDate()
    {
        var f = await FixtureAsync(fx, "cal-crowd", ownSite: false);
        var today = await TodayAsync(fx, f.Org);
        var (x, _) = await InstrumentAsync(f, "Overdue gauge X");
        var (y, _) = await InstrumentAsync(f, "Overdue gauge Y");
        await RecordsAsync(f, x, today.AddDays(-400), 30, Cap);
        await RecordsAsync(f, y, today.AddDays(-300), 30, 1);

        var (rows, _) = await ListAsync(f.Admin);

        Assert.Equal(Cap, rows.Length);
        Assert.Equal(new[] { x.ToString(), y.ToString() }.Order(), rows.Take(2).Select(r => S(r, "assetId")!).Order());
        var history = rows.Skip(2).ToList();
        Assert.All(history, r => Assert.Equal(x.ToString(), S(r, "assetId")));
        var dates = history.Select(Performed).ToList();
        Assert.Equal(dates.OrderByDescending(d => d).ToList(), dates);
    }

    [Fact] // CO-R6-5-AC3: X current (latest next due in 112 days, an old record next due long ago), Y due soon (11 days), Z current (51 days): the order is Y, Z, X headline, then X's old history row (never before Y)
    public async Task CO5_AC3_GivenCurrentAndDueSoon_WhenListedUnderCap_ThenInstrumentNextDueOrderAndGroupedHistory()
    {
        var f = await FixtureAsync(fx, "cal-order", ownSite: false);
        var today = await TodayAsync(fx, f.Org);
        var (x, _) = await InstrumentAsync(f, "Current gauge X");
        var (y, _) = await InstrumentAsync(f, "Due soon gauge Y");
        var (z, _) = await InstrumentAsync(f, "Current gauge Z");
        await RecordsAsync(f, x, today.AddDays(-1400), 30, 1);
        await RecordsAsync(f, x, today.AddDays(-253), 365, 1);
        await RecordsAsync(f, y, today.AddDays(-354), 365, 1);
        await RecordsAsync(f, z, today.AddDays(-314), 365, 1);

        var (rows, res) = await ListAsync(f.Admin);

        var mine = rows.Where(r => S(r, "assetId") is { } a && (a == x.ToString() || a == y.ToString() || a == z.ToString())).ToList();
        Assert.Equal([y.ToString(), z.ToString(), x.ToString(), x.ToString()], mine.Select(r => S(r, "assetId")!).ToArray());
        Assert.True(Performed(mine[2]) > Performed(mine[3]), "X headline (latest) before X history");
        Assert.False(Truncated(res));
    }

    [Fact] // CO-R6-5-AC5 / contract 5: the export keeps every row (2500, not cut at 2000) in the grouped order with one inventory.export.created; with the cap at 1 it answers 422 export_too_large (counted before materialising)
    public async Task CO5_AC5_GivenTwentyFiveHundredRows_WhenExported_ThenAllRowsAndOverCapRefused()
    {
        var f = await FixtureAsync(fx, "cal-export", ownSite: false);
        var today = await TodayAsync(fx, f.Org);
        var (x, _) = await InstrumentAsync(f, "Export gauge");
        await RecordsAsync(f, x, today.AddDays(-1), 200, 2500);
        var seq = await SeqAsync(fx, f.Org);

        var csv = await Inv.CsvAsync(f.Admin, $"{Calibration}/export.csv");
        Assert.Equal(HttpStatusCode.OK, csv.Status);
        var lines = csv.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2500 + 1, lines.Length);
        Assert.Equal(1L, await Inv.AuditSinceAsync(fx, f.Org, Inv.ExportCreated, seq));

        await Inv.OrgRulesAsync(fx, f.C.I, "inventory.export", ("max_rows", 1));
        await Inv.RefusedAsync(await f.Admin.GetAsync($"{Calibration}/export.csv"), 422, "export_too_large", "export over the cap");
    }

    [Fact] // CO-R6-5-AC7: a user with inventory.view at Site A only sees Site A instruments only and gets 404 for a Site B record
    public async Task CO5_AC7_GivenSiteAUser_WhenListedAndSiteBRecordRequested_ThenScoped()
    {
        var f = await FixtureAsync(fx, "cal-scope", ownSite: false);
        var c = f.C;
        var today = await TodayAsync(fx, c.Org);
        var (a, _) = await InstrumentAsync(f, "Site A gauge");
        var (b, _) = await AssetAsync(fx, f, "Site B gauge", c.X.S.Site2Room);
        await Inv.OkAsync(await Inv.SetInstrumentAsync(c.Admin, b), "flag the Site B instrument");
        await RecordsAsync(f, a, today.AddDays(-1), 200, 1);
        await RecordsAsync(f, b, today.AddDays(-1), 200, 1);
        var recordB = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.calibration_record WHERE asset_id = @a", ("a", b)));
        var user = await c.PermsAsync(fx, "calsa", [c.SiteA], "inventory.view", "assets.view");

        var (rows, _) = await ListAsync(user.Client);

        Assert.Contains(rows, r => S(r, "assetId") == a.ToString());
        Assert.DoesNotContain(rows, r => S(r, "assetId") == b.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"{Calibration}/{recordB}")).StatusCode);
    }
}
