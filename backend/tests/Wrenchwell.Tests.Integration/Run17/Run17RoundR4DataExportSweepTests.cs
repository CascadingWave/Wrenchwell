using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-13 (security review, Low, Confirmed, domain-amplified: retention; QA red first, tests only, grounded at 89d6c1fd).
/// ReportExportRequestService.ClearExpiredContentAsync (ReportExportRequestService.cs:459, DueFrom :500) clears an expired export's stored CSV when
/// its retention stamp has "s.retain_until &lt;= @today" with today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime): one day early (&lt;=), and on
/// the UTC date rather than the organization's business date.
/// CONTRACT: the bytes are cleared only when retain_until &lt; the organization's BUSINESS date (its default time zone, America/Chicago here);
/// an export whose retain_until is the business date itself keeps its bytes and content_cleared_at stays null; one whose retain_until passed
/// (two days before) is cleared (control).
/// The fixed-clock case runs the service with an injected IClock at 03:00 UTC of the next UTC day (still the evening of the current UTC day in
/// Chicago), so the UTC date is one day after the business date. The setup copies Run7 FixR4CseTests (not edited). Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataExportSweepTests(TestDatabase fx)
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private async Task<Rpt.Ctx> ExportOrgAsync(string key)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30), ("content_clear_days", 0));
        return c;
    }

    private async Task<(Guid Id, Guid File)> ReadyExportAsync(Rpt.Ctx c)
    {
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock r17r4 " + G6(), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var q = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
        var qText = await q.Content.ReadAsStringAsync();
        Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"setup: queued export request: 202, got {(int)q.StatusCode}: {qText}");
        var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
        await R4Fix.RunQueuedAsync(fx, c.Org);
        var row = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(status, '') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));
        Assert.True(row.StartsWith("ready|", StringComparison.Ordinal), "setup: the export is ready: " + row);
        return (id, Guid.Parse(row.Split('|')[1]));
    }

    /// <summary>Setup (superuser, triggers off): expired a day ago (status expired) and the retention stamp's retain_until = <paramref name="retainUntil"/>.</summary>
    private async Task AgeAsync(Guid org, Guid id, DateOnly retainUntil)
    {
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.report_export_request SET status = 'expired', expires_at = now() - interval '1 day', updated_at = now() - interval '31 days' WHERE org_id = @o AND id = @i",
            ("o", org), ("i", id));
        var stamps = await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = @d WHERE org_id = @o AND record_id = @i",
            ("d", retainUntil), ("o", org), ("i", id));
        Assert.True(stamps >= 1, $"setup: the export {id} has a retention stamp ({stamps} updated)");
    }

    private async Task<bool> StoredAsync(Guid org, Guid file)
    {
        var key = await fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT storage_key FROM app.file_object WHERE id = @f", ("f", file)));
        await using var scope = fx.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileStore>().ExistsAsync(key);
    }

    private Task<bool> ClearedAtSetAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<bool>(cn, "SELECT content_cleared_at IS NOT NULL FROM app.file_object WHERE id = @f", ("f", file)));

    /// <summary>The Worker's entries (expiry, then the content sweep, both phases) on the real clock.</summary>
    private async Task SweepAsync(Guid org)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var jobs = scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>();
        await jobs.ExpireReportExportsAsync(org, CancellationToken.None);
        await jobs.ClearExpiredReportExportContentAsync(org, CancellationToken.None);
    }

    private static DateOnly BusinessToday() => SiteDateMath.ToSiteLocalDate(DateTimeOffset.UtcNow, "America/Chicago");

    // Expected red (89d6c1fd): retain_until (business today) <= the UTC date, so the sweep clears it.
    [Fact] // S17-13 (red first, real clock): an expired export whose retain_until is the business date (America/Chicago) keeps its bytes and content_cleared_at null; the one whose retain_until was two business days ago is cleared (control)
    public async Task S17_13_GivenRetainUntilIsBusinessToday_WhenSwept_ThenBytesKept()
    {
        var c = await ExportOrgAsync("r17r4-sweep");
        var (kept, keptFile) = await ReadyExportAsync(c);
        var (due, dueFile) = await ReadyExportAsync(c);
        var today = BusinessToday();
        await AgeAsync(c.Org, kept, today);
        await AgeAsync(c.Org, due, today.AddDays(-2));

        await SweepAsync(c.Org);

        Assert.False(await StoredAsync(c.Org, dueFile), "control: the export whose retain_until passed is cleared (bytes gone)");
        Assert.True(await ClearedAtSetAsync(c.Org, dueFile), "control: content_cleared_at set");
        Assert.True(await StoredAsync(c.Org, keptFile), "retain_until = the business date: the bytes stay until the next business day");
        Assert.False(await ClearedAtSetAsync(c.Org, keptFile), "retain_until = the business date: content_cleared_at stays null");
    }

    // Expected red (89d6c1fd): at 03:00 UTC of the next UTC day the code's "today" is the UTC date, a day after the business date.
    [Fact] // S17-13 (red first, fixed clock): the sweep runs at 03:00 UTC of the next UTC day (the evening before in Chicago); an export whose retain_until is today's UTC date (the business date or the day after it) keeps its bytes; one two days earlier is cleared (control)
    public async Task S17_13_GivenUtcDateAheadOfBusinessDate_WhenSwept_ThenUtcDateIsNotUsed()
    {
        var c = await ExportOrgAsync("r17r4-sweep-utc");
        var (kept, keptFile) = await ReadyExportAsync(c);
        var (due, dueFile) = await ReadyExportAsync(c);
        var utcToday = DateOnly.FromDateTime(DateTime.UtcNow);
        var at = new DateTimeOffset(utcToday.AddDays(1).ToDateTime(new TimeOnly(3, 0)), TimeSpan.Zero);
        Assert.Equal(utcToday, SiteDateMath.ToSiteLocalDate(at, "America/Chicago")); // the business date of the fixed instant is utcToday; its UTC date is utcToday + 1
        await AgeAsync(c.Org, kept, utcToday);
        await AgeAsync(c.Org, due, utcToday.AddDays(-2));

        await fx.RunAsync(c.Org, sp => ActivatorUtilities.CreateInstance<ReportExportRequestService>(sp, new FixedClock(at)).ClearExpiredContentAsync(CancellationToken.None));

        Assert.True(await ClearedAtSetAsync(c.Org, dueFile), "control: the export whose retain_until passed is cleared");
        Assert.False(await ClearedAtSetAsync(c.Org, keptFile), "retain_until = the business date of the sweep: content_cleared_at stays null");
        Assert.True(await StoredAsync(c.Org, keptFile), "retain_until = the business date of the sweep: the bytes stay");
    }
}
