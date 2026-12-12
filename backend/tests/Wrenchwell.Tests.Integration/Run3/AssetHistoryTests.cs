using System.Diagnostics;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, asset history on the execute screen (WOM-16 AC4; WorkOrders spec 7.5, 9.1; contract F73): the five most recent orders
/// with failures on the asset (any status, the caller's sites only), then "Load more" by cursor; bounded so an asset with hundreds of
/// orders opens fast. Route: <see cref="R5aQa"/> E14. Past orders are made through the API and their failure and completion time set
/// in SQL (data setup; row_version bumped).
/// </summary>
public sealed class AssetHistoryTests(TestDatabase fx)
{
    /// <summary>An order on <paramref name="asset"/> whose line is failed (or done) and whose last completion was <paramref name="hoursAgo"/> ago.</summary>
    private async Task<Guid> PastOrderAsync(WoQa.Ctx x, Guid asset, double hoursAgo, bool failed, string title)
    {
        var made = await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, title: title, assets: [asset]));
        var wo = WoQa.Id(made);
        await fx.AsAppAsync(x.Org, async c =>
        {
            await Sql.ExecAsync(c, failed
                    ? "UPDATE app.work_order_asset SET outcome = 'failed', failure_time_unknown = true, row_version = row_version + 1 WHERE work_order_id = @w"
                    : "UPDATE app.work_order_asset SET outcome = 'done', row_version = row_version + 1 WHERE work_order_id = @w",
                ("w", wo));
            await Sql.ExecAsync(c, "UPDATE app.work_order SET last_completed_at = now() - make_interval(secs => @s), row_version = row_version + 1 WHERE id = @w",
                ("s", hoursAgo * 3600d), ("w", wo));
            return 0;
        }, commit: true);
        return wo;
    }

    [Fact] // WOM-16-AC4 / F73: seven past failures and two clean jobs: the first page is the five most recent failures (newest first) with a cursor; Load more gives the other two and no further cursor; clean jobs never listed
    public async Task WOM16_AC4_GivenSevenPastFailures_WhenHistoryOpened_ThenFiveNewestThenLoadMore()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-hist-page");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "his", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "History pump");
        var failures = new List<Guid>();
        for (var i = 1; i <= 7; i++) failures.Add(await PastOrderAsync(x, asset, i * 24, true, $"Past failure {i}"));
        var clean1 = await PastOrderAsync(x, asset, 12, false, "Clean job 1");
        var clean2 = await PastOrderAsync(x, asset, 36, false, "Clean job 2");
        var wo = await InProgressAsync(fx, x, tec, [asset], title: "Current job on the history pump");

        var first = await WoQa.OkAsync(await HistoryAsync(tec.Client, wo, asset), "history page 1");
        var page1 = Items(first).Select(HistoryId).ToList();
        Assert.Equal(failures.Take(5).ToList(), page1); // newest first: 1 day, 2 days ... 5 days ago
        var cursor = (string?)first["nextCursor"];
        Assert.False(string.IsNullOrEmpty(cursor), "a Load more cursor after the first page");

        var second = await WoQa.OkAsync(await HistoryAsync(tec.Client, wo, asset, before: cursor), "history page 2");
        Assert.Equal(failures.Skip(5).ToList(), Items(second).Select(HistoryId).ToList());
        Assert.True(second["nextCursor"] is null || string.IsNullOrEmpty((string?)second["nextCursor"]), "no cursor after the last page");

        var all = page1.Concat(Items(second).Select(HistoryId)).ToList();
        Assert.DoesNotContain(clean1, all);
        Assert.DoesNotContain(clean2, all);
        Assert.DoesNotContain(wo, all);
        Assert.False(string.IsNullOrWhiteSpace((string?)Items(first)[0]["number"]));
    }

    [Fact] // WOM-16-AC4 performance (QA role "Performance coverage"): an asset with 40 past failures opens with a bounded first page (5 rows) within 2 s
    public async Task WOM16_AC4_GivenManyPastOrders_WhenHistoryOpened_ThenBoundedPageFast()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-hist-volume");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "vol", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Busy pump");
        for (var i = 1; i <= 40; i++) await PastOrderAsync(x, asset, i, true, $"Busy failure {i}");
        var wo = await InProgressAsync(fx, x, tec, [asset], title: "Current job on the busy pump");
        await HistoryAsync(tec.Client, wo, asset); // warm-up (first call JIT)

        var sw = Stopwatch.StartNew();
        var page = await WoQa.OkAsync(await HistoryAsync(tec.Client, wo, asset), "history");
        sw.Stop();
        Assert.Equal(5, Items(page).Length);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"first page in {sw.ElapsedMilliseconds} ms");
    }

    [Fact] // F73 scope: organization B gets 404; a technician of another site gets 404 on the order's history; an asset not on the order 404; unauthenticated 401
    public async Task WOM16_AC4_GivenOtherOrgOrSite_WhenHistoryRequested_ThenNotFound()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-hist-scope");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "hsc", x.O.Org.SiteId);
        var far = await R3bQa.UserAsync(fx, x, "TEC", "far", x.S.Site2);
        var (asset, _) = await R4aQa.AssetAsync(x, "Scoped pump");
        await PastOrderAsync(x, asset, 24, true, "Scoped failure");
        var wo = await InProgressAsync(fx, x, tec, [asset]);

        await WoQa.RefusedAsync(await HistoryAsync(far.Client, wo, asset), HttpStatusCode.NotFound, null, "other site");
        await WoQa.RefusedAsync(await HistoryAsync(tec.Client, wo, x.SafetyAsset), HttpStatusCode.NotFound, null, "asset not on the order");
        var other = await WoQa.SetupAsync(fx, "r5a-hist-scope-b");
        await WoQa.RefusedAsync(await HistoryAsync(other.Admin, wo, asset), HttpStatusCode.NotFound, null, "org B");
        Assert.Equal(HttpStatusCode.Unauthorized, (await HistoryAsync(new ApiClient(fx.Api), wo, asset)).StatusCode);
    }
}
