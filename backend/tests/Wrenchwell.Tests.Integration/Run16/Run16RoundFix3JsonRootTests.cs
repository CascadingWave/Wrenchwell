using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run13.F13;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 3, OR43 (orchestrator review at db32fb75; pre-existing): a pack content root that is not a JSON object still throws where
/// the content is indexed by a member name (the JsonNode string indexer on a JsonArray / JsonValue throws InvalidOperationException).
/// - PackSourceReports.RunCoreAsync, the pack_pm_coverage branch (PackSourceReports.cs:148 at db32fb75): JsonNode.Parse(source.Content)?["asset_classes"].
///   CONTRACT (CR2-5, as OR29): a non-object root reads as "no classes" (the run answers, never an exception).
///   Reachability: NOT reachable over HTTP or from stored data. DeclaredReports.DefinitionsAsync declares a report only from an object root
///   (DeclaredReports.cs:65), and platform.pack_content_version.content carries CHECK ck_pack_content_version_content (jsonb_typeof = 'object',
///   M089). The cheapest layer that reaches the private branch: the scoped PackSourceReports resolved in a unit of work of a fleet organization
///   (system actor, so the report gate passes), the REAL declared schedule-completeness definition, its content replaced in memory (record with).
/// - RetentionSlots.WithoutDroppedAlternativesAsync (RetentionSlots.cs:391): ParseOrNull(text)?["retention_policies"] on the latest content.
///   DOES NOT REPRODUCE through any input: the text is SELECT content::text FROM platform.pack_content_version, and the same CHECK constraint
///   (M089) refuses a non-object content (a NULL content is skipped by the "is { } text" test, keys null, every policy kept). The method is private
///   and not reachable from a unit test without reflection; no test (recorded in the QA report).
/// </summary>
public sealed class Run16RoundFix3JsonRootTests(TestDatabase fx)
{
    private static readonly ReportQuery Query = new(null, null, null, 1, 50);

    /// <summary>Runs the declared pack_pm_coverage definition of a fleet organization with <paramref name="content"/> (null: the declared content as is).</summary>
    private async Task<Exception?> RunCoverageAsync(Guid org, string? content) =>
        await Record.ExceptionAsync(() => fx.RunAsync(org, async sp =>
        {
            var reports = sp.GetService<PackSourceReports>() ?? ActivatorUtilities.CreateInstance<PackSourceReports>(sp);
            var declared = (await sp.GetRequiredService<IDeclaredReports>().DefinitionsAsync(CancellationToken.None))
                .FirstOrDefault(d => d.Source == PackReportSources.PackPmCoverage);
            Assert.True(declared is not null, "set-up: the fleet organization declares a pack_pm_coverage report");
            var hit = await reports.DefinitionAsync(declared!.Code, CancellationToken.None);
            Assert.True(hit is not null, "set-up: PackSourceReports serves the declared schedule completeness definition");
            var source = content is null ? hit!.Value.Declared : hit!.Value.Declared with { Content = content };
            var result = await reports.RunAsync(hit.Value.Definition, source, Query, CancellationToken.None);
            Assert.NotNull(result);
            return 0;
        }));

    // Pin (green at db32fb75): the declared (object) content runs.
    [Fact] // OR43 (control, pin): the schedule completeness definition with its declared content runs without an exception
    public async Task OR43_GivenDeclaredContent_WhenCoverageRuns_ThenAnswers()
    {
        var w = await WorldAsync(fx, "r16fx3-or43c", At(1, 16, 8));
        var ex = await RunCoverageAsync(w.Org, null);
        Assert.True(ex is null, $"the declared content runs: {ex?.GetType().Name}: {ex?.Message}");
    }

    // Expected red (db32fb75): JsonArray["asset_classes"] / JsonValue["asset_classes"] throws InvalidOperationException (PackSourceReports.cs:148).
    [Theory] // OR43 (PackSourceReports pack_pm_coverage): a content root that is an array, a string or a number: no exception, the run answers (no classes)
    [InlineData("a0", "[]")]
    [InlineData("a1", "[{\"asset_classes\":[{\"code\":\"fleet_power_unit\"}]}]")]
    [InlineData("s", "\"asset_classes\"")]
    [InlineData("n", "7")]
    public async Task OR43_GivenNonObjectContentRoot_WhenCoverageRuns_ThenNoException(string key, string content)
    {
        var w = await WorldAsync(fx, "r16fx3-or43-" + key, At(1, 16, 8));
        var ex = await RunCoverageAsync(w.Org, content);
        Assert.True(ex is null, $"content {content}: never {ex?.GetType().Name}: {ex?.Message}");
    }
}
