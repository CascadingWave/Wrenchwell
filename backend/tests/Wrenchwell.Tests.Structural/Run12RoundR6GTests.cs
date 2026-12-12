using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 review fix cluster G, structural half (QA25, red first; head 9ffcec86): work\fixitems_r5.txt items 1 and 5 under rulings F881 and
/// F882. QA decisions (each lives here once; the Developer honours them or raises them):
/// G1s. F881: the internal procedure-copy bypass of the requires_verb check is not reachable from any route: the route body CreatePackRecord
///      (Wrenchwell.Modules.Retention.Contracts/PackRecordContracts.cs, bound by POST /pack-records) keeps exactly its six members
///      (RecordTypeCode, SiteId, AssetId, LocationNodeId, Title, Fields) - no copy or bypass member (guard; the integration twin is
///      RFG1RequiresVerbCreateTests).
/// G5a. F882: record_sealed_regulated is the code of a closed regulated record's status-change refusal for every regulated type and is
///      documented: docs/api/openapi.v1.json names it on POST /api/v1/pack-records/{id}/status (red: not there today); docs/api/CHANGELOG.md
///      names it with the closed regulated record it applies to (guard: the R5 entry already does).
/// </summary>
public sealed class Run12RoundR6GTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Contracts => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Retention.Contracts", "PackRecordContracts.cs");

    private const string Sealed = "record_sealed_regulated";

    [Fact] // G1s (guard): CreatePackRecord carries exactly RecordTypeCode, SiteId, AssetId, LocationNodeId, Title, Fields - no internal copy or bypass member reachable from the route
    public void G1_GivenRouteBody_WhenRead_ThenNoCopyOrBypassMember()
    {
        var text = File.ReadAllText(Contracts);
        var m = Regex.Match(text, @"public\s+sealed\s+record\s+CreatePackRecord\s*\((?<p>[^)]*)\)\s*(?<rest>;|\{)", RegexOptions.Singleline);
        Assert.True(m.Success, "CreatePackRecord is a positional record in PackRecordContracts.cs");
        var names = Regex.Replace(m.Groups["p"].Value, "<[^<>]*>", string.Empty).Split(',').Select(p => p.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Last()).ToArray();
        Assert.Equal(["RecordTypeCode", "SiteId", "AssetId", "LocationNodeId", "Title", "Fields"], names);
        Assert.Equal(";", m.Groups["rest"].Value); // no body with extra members
    }

    [Fact] // G5a (red): the openapi document names record_sealed_regulated on POST /api/v1/pack-records/{id}/status
    public void G5_GivenOpenApi_WhenStatusRouteRead_ThenSealedRegulatedDocumented()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")));
        Assert.True(doc.RootElement.GetProperty("paths").TryGetProperty("/api/v1/pack-records/{id}/status", out var path), "the status route is in the openapi document");
        var post = path.GetProperty("post").GetRawText();
        Assert.True(post.Contains(Sealed, StringComparison.Ordinal), $"POST /api/v1/pack-records/{{id}}/status documents {Sealed}: {post}");
    }

    // Run 15 R7 (disclosed amendment, F1704): the guard pins the entry that introduced the F882 rule (the Run 12 R6 review fix clusters G
    // and H section), not the first line of the file naming the code: the changelog is newest first, so every later entry that merely
    // uses record_sealed_regulated (Run 15 R7 reclassify, "409 record_sealed_regulated on a reclassified record") became the line read and
    // failed although the introducing entry still states the rule. Later entries are not required to restate it.
    private const string IntroducingSection = "R6 review fix clusters G and H";

    [Fact] // G5a (guard): the API changelog names record_sealed_regulated with the closed regulated record it applies to
    public void G5_GivenChangelog_WhenRead_ThenSealedRegulatedDocumented()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot, "docs", "api", "CHANGELOG.md"));
        var section = Array.FindIndex(lines, l => l.StartsWith("## ", StringComparison.Ordinal) && l.Contains(IntroducingSection, StringComparison.Ordinal));
        Assert.True(section >= 0, $"CHANGELOG.md has the section that introduced {Sealed} ({IntroducingSection})");
        var end = Array.FindIndex(lines, section + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
        if (end < 0) end = lines.Length;
        var at = Array.FindIndex(lines, section + 1, end - section - 1, l => l.Contains(Sealed, StringComparison.Ordinal));
        Assert.True(at >= 0, $"CHANGELOG.md names {Sealed}");
        var entry = string.Join(' ', lines.Skip(Math.Max(0, at - 2)).Take(3));
        Assert.True(entry.Contains("regulated record", StringComparison.OrdinalIgnoreCase), $"the entry names the closed regulated record: {entry}");
    }
}
