using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Xunit;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>Standards Guide 5 (test at volume) for the import framework, and the installed template rows against the code.</summary>
public sealed class ImportVolumeAndSeedTests(TestDatabase fx, ITestOutputHelper output)
{
    /// <summary>Stated threshold (AST-08, decision D59): a 5,000-row assets file dry-runs and commits within 300 seconds each on the development machine.</summary>
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(300);

    [Fact] // Standards Guide 5: a 5,000-row assets file is staged, dry-run and committed within the stated time; the row pages stay paged
    public async Task AST08_Volume_Given5000RowAssetsFile_WhenDryRunAndCommit_ThenWithinThreshold()
    {
        var o = await R2.OrgAsync(fx, "imp-vol");
        var admin = await fx.AdminAsync(o);
        await fx.LocationsAsync(o, admin, "V");
        await fx.ClassAsync(o.Org.OrgId, "Pumps vol");
        var csv = AssetsCsv("VOL", "Pumps vol", "LOC-V-1", 5000);

        var sw = Stopwatch.StartNew();
        var batch = await StageAsync(admin, "assets", csv);
        var staged = sw.Elapsed;
        sw.Restart();
        var dry = await DryRunAsync(admin, Id(batch));
        var dryTime = sw.Elapsed;
        Assert.Equal(5000, Count(dry, "created"));
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(o.Org.OrgId, "VOL"));
        sw.Restart();
        var done = await CommitAsync(admin, Id(batch));
        var commitTime = sw.Elapsed;
        Assert.Equal(5000, Count(done, "created"));
        Assert.Equal(5000, await fx.AssetsWithPrefixAsync(o.Org.OrgId, "VOL"));
        sw.Restart();
        var page = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/imports/{Id(batch)}/rows?page=20&pageSize=25"));
        var pageTime = sw.Elapsed;
        Assert.Equal(25, page["items"]!.AsArray().Count);
        output.WriteLine($"5,000 rows: staged {staged.TotalSeconds:F1} s, dry run {dryTime.TotalSeconds:F1} s, commit {commitTime.TotalSeconds:F1} s, row page {pageTime.TotalMilliseconds:F0} ms");
        Assert.True(dryTime < Threshold, $"dry run took {dryTime.TotalSeconds:F1} s (threshold {Threshold.TotalSeconds} s)");
        Assert.True(commitTime < Threshold, $"commit took {commitTime.TotalSeconds:F1} s (threshold {Threshold.TotalSeconds} s)");
        Assert.True(pageTime < TimeSpan.FromSeconds(2), $"row page took {pageTime.TotalMilliseconds:F0} ms");
    }

    [Fact] // the seeded platform.import_template rows equal the columns of the registered templates (one source per version; the seed cannot drift from the code)
    public async Task PLT31_GivenRegisteredTemplates_WhenComparedWithInstalledRows_ThenColumnsEqual()
    {
        var o = await R2.OrgAsync(fx, "imp-seed");
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT target_kind, version, columns_def::text, import_order FROM platform.import_template"));
        await using var scope = fx.Services.CreateAsyncScope();
        var templates = scope.ServiceProvider.GetServices<IImportTemplate>().ToList();
        Assert.NotEmpty(templates);
        foreach (var t in templates)
        {
            var row = rows.SingleOrDefault(r => r.StartsWith($"{t.TargetKind}|{t.Version}|", StringComparison.Ordinal));
            Assert.True(row is not null, $"template {t.TargetKind} v{t.Version} is registered but not installed (system-seed.json import_templates)");
            var parts = row!.Split('|');
            var installed = JsonSerializer.Deserialize<List<JsonElement>>(parts[2])!.Select(e => (e.GetProperty("name").GetString(), e.GetProperty("required").GetBoolean())).ToList();
            Assert.Equal(t.Columns.Select(c => ((string?)c.Name, c.Required)).ToList(), installed);
            Assert.Equal(t.ImportOrder.ToString(System.Globalization.CultureInfo.InvariantCulture), parts[3]);
        }
    }
}
