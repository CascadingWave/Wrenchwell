using System.Diagnostics;
using System.Net;
using Wrenchwell.Data;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Meters;

/// <summary>
/// Volume (Standards Guide #5, QA performance coverage): 100,000 readings on one meter, loaded in one batched
/// statement (Database Engineer data setup, Standards Guide #4), then the screens' calls are timed through the API:
/// the readings history (first page and a deep page, server-side paging), the daily aggregates, a manual reading
/// (neighbour checks under the meter lock), the asset's meter list and the asset timeline (daily aggregates). Each
/// must answer within the stated threshold of 2 seconds on this machine; the measured times are written to the test
/// output.
/// </summary>
public sealed class MeterVolumeTests(TestDatabase fx, ITestOutputHelper output)
{
    private const int Readings = 100_000;
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task AST22_Volume_Given100kReadingsOnOneMeter_WhenHistoryDailyAndTimelineRead_ThenEachWithinThreshold()
    {
        var c = await fx.NewAssetAsync("mtr-vol");
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours, source: "api"));
        var org = c.Org.Org.OrgId;
        var start = DateTimeOffset.UtcNow.AddMinutes(-Readings - 60);
        var load = Stopwatch.StartNew();
        await fx.AsAppAsync(org, conn => Sql.ExecAsync(conn, """
            INSERT INTO app.meter_reading (org_id, id, meter_id, meter_epoch_id, value, observed_at, received_at, source, source_ref, created_by, updated_by)
            SELECT @org, uuidv7(), @m, e.id, g * 0.25, @start + make_interval(mins => g), @start + make_interval(mins => g), 'api', 'vol-' || g, @u, @u
            FROM generate_series(1, @n) g
            CROSS JOIN (SELECT id FROM app.meter_epoch WHERE meter_id = @m AND epoch_no = 1) e
            """, ("org", org), ("m", meter), ("start", start), ("u", c.Org.Org.AdminId), ("n", Readings)), commit: true);
        output.WriteLine($"loaded {Readings} readings in {load.ElapsedMilliseconds} ms");
        await using (var owner = await fx.OpenAsync(DbRole.Owner)) await Sql.ExecAsync(owner, "ANALYZE app.meter_reading");
        Assert.Equal(Readings, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));

        async Task<long> TimeAsync(string what, Func<Task<HttpResponseMessage>> call, HttpStatusCode expected = HttpStatusCode.OK)
        {
            await call(); // warm the plan cache and the connection pool once
            var sw = Stopwatch.StartNew();
            var res = await call();
            sw.Stop();
            Assert.True(res.StatusCode == expected, $"{what}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            output.WriteLine($"{what}: {sw.ElapsedMilliseconds} ms");
            Assert.True(sw.Elapsed < Threshold, $"{what} took {sw.ElapsedMilliseconds} ms (threshold {Threshold.TotalMilliseconds} ms)");
            return sw.ElapsedMilliseconds;
        }

        await TimeAsync("readings page 1 (50 rows)", () => c.Admin.GetAsync($"/api/v1/meters/{meter}/readings?page=1&pageSize=50"));
        await TimeAsync("readings page 1000 (50 rows, offset 49,950)", () => c.Admin.GetAsync($"/api/v1/meters/{meter}/readings?page=1000&pageSize=50"));
        await TimeAsync("daily aggregates page 1 (31 days)", () => c.Admin.GetAsync($"/api/v1/meters/{meter}/daily?page=1&pageSize=31"));
        await TimeAsync("asset meter list (current value, flags)", () => c.Admin.GetAsync($"/api/v1/assets/{c.Asset}/meters"));
        await TimeAsync("asset timeline, meter readings (daily aggregates)", () => c.Admin.GetAsync($"/api/v1/timeline/assets/{c.Asset}?eventType=meter_reading&pageSize=50"));
        var n = 0;
        await TimeAsync("record one reading (neighbour checks under lock)", () => PostReadingAsync(c.Admin, meter, Readings * 0.25m + 1m + n, DateTimeOffset.UtcNow.AddSeconds(-30 + 10 * n++)), HttpStatusCode.Created);

        var page = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/meters/{meter}/readings?page=1&pageSize=50"));
        Assert.Equal(Readings + 2, (int)page["total"]!);
        Assert.Equal(50, page["items"]!.AsArray().Count);
        var daily = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/meters/{meter}/daily?page=1&pageSize=31"));
        Assert.True((int)daily["total"]! >= 69, $"expected about 70 days, got {(int)daily["total"]!}");
        Assert.Equal(31, daily["items"]!.AsArray().Count);
    }
}
