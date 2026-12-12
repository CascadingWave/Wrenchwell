using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Tests.Unit.Run16;

/// <summary>
/// Run 16 review fix round 2, OR29 (orchestrator review R5 at a8e11da8): PackSourceReports.TextsOf and VersionOf (PackSourceReports.cs:78 and :86 at
/// b74ea50c) index JsonNode.Parse(d.Content)?["report_definitions"]; when the content root is not a JSON object (an array, a string, a number) the
/// JsonNode string indexer throws InvalidOperationException. CR2-5 contract: malformed content reads as not stated (null), never an exception. The
/// cheapest layer: the static readers called directly (a non-object content declares no report, so the case is not reachable over HTTP).
/// </summary>
public sealed class Run16RoundFix2JsonRootTests
{
    private static DeclaredReport Report(string content) => new("food.skipped_release_steps", "QA report", "pack_food_release_skips", "food", content, null);

    // Expected red (b74ea50c): JsonArray / JsonValue["report_definitions"] throws InvalidOperationException.
    [Theory] // OR29 (TextsOf): a content root that is an array, a string or a number: no exception, (null, null)
    [InlineData("[]")]
    [InlineData("[{\"report_definitions\":[]}]")]
    [InlineData("\"report_definitions\"")]
    [InlineData("7")]
    public void OR29_GivenNonObjectContentRoot_WhenTextsOf_ThenNotStated(string content)
    {
        var d = Report(content);
        var ex = Record.Exception(() => PackSourceReports.TextsOf(d));
        Assert.True(ex is null, $"content {content}: never {ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal<(string?, string?)>((null, null), PackSourceReports.TextsOf(d));
    }

    // Expected red (b74ea50c): the same indexer in VersionOf throws InvalidOperationException.
    [Theory] // OR29 (VersionOf): a content root that is an array, a string or a number: no exception, null
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("true")]
    public void OR29_GivenNonObjectContentRoot_WhenVersionOf_ThenNull(string content)
    {
        var d = Report(content);
        var ex = Record.Exception(() => PackSourceReports.VersionOf(d));
        Assert.True(ex is null, $"content {content}: never {ex?.GetType().Name}: {ex?.Message}");
        Assert.Null(PackSourceReports.VersionOf(d));
    }

    // Pin (green at b74ea50c): JSON null content and a valid object are unchanged.
    [Fact] // OR29 (pin): content "null" reads as not stated; a valid object still reads its texts and version
    public void OR29_GivenNullOrValidContent_WhenRead_ThenUnchanged()
    {
        Assert.Equal<(string?, string?)>((null, null), PackSourceReports.TextsOf(Report("null")));
        Assert.Null(PackSourceReports.VersionOf(Report("null")));
        var ok = Report("""{"report_definitions":[{"code":"food.skipped_release_steps","formula_text":"F","rules_text":"R","definition_version":"2"}]}""");
        Assert.Equal<(string?, string?)>(("F", "R"), PackSourceReports.TextsOf(ok));
        Assert.Equal("2", PackSourceReports.VersionOf(ok));
    }
}
