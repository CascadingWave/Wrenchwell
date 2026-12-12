using System.Text;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2a structural checks, CO-R7-10 (CSE-R6-18; rulings register row CO-R7-10 / CSE-R6-18; Gate 3: "file answer" = a file the
/// platform GENERATES, the import source-file echo included; original-bytes downloads of a user's own uploads and the logo are on the written
/// allow-list). Every Results.File( / File( call in Api/Endpoints/*.cs sits inside a Map* endpoint statement that also calls
/// SandboxWatermark.FileNameAsync, or the endpoint (file, verb, route template) is on the allow-list. The scanner carries negative fixtures
/// (synthetic sources) that prove it can fail. Red on main aa4bbb2: six generated file answers skip the watermark.
/// </summary>
public partial class Run7RoundR2aTests
{
    /// <summary>The original-bytes downloads of users' uploaded documents (not renamed: the name is the user's evidence) and the logo (no file name).</summary>
    private static readonly HashSet<string> UploadDownloadAllowList = new(StringComparer.Ordinal)
    {
        "AssetRecordEndpoints.cs GET /{id:guid}/revisions/{revisionNo:int}/file",
        "CommentEndpoints.cs GET /{commentId:guid}/attachments/{attachmentId:guid}/content",
        "ConfigEndpoints.cs GET /logo",
        "ExecutionEndpoints.cs GET /work-orders/{id:guid}/attachments/{attachmentId:guid}/content",
        "InventoryCatalogEndpoints.cs GET /parts/{id:guid}/attachments/{attId:guid}/content",
        "PurchasingEndpoints.cs GET /purchasing/vendors/{id:guid}/certificates/{certId:guid}/content",
        "QualificationEvidenceEndpoints.cs GET /",
        "RequestEndpoints.cs GET /{id:guid}/attachments/{attachmentId:guid}",
        // Run 12 R6 (disclosed amendment, B28, SAF-64): the work order safety panel's read of a user-uploaded safety data sheet (the same file the
        // allow-listed part attachment route serves; audited inventory.sds.opened before the bytes)
        "SafetyR6Endpoints.cs GET /work-orders/{id:guid}/safety/sds/{attId:guid}/content",
        // Disclosed amendment (Run 16 Gate 4, F1877, INV-25): the vendor invoice document a person uploaded (served with nosniff, a sandbox CSP and
        // no-store; held files are not served), the same class as the vendor certificate above
        "PurchasingEndpoints.cs GET /purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/document/content",
    };

    private static readonly Regex FileCall = new(@"(?<![\w.])File\(|\b(?:Typed)?Results\.File\(", RegexOptions.Compiled);

    private static readonly Regex MapCall = new(@"\.Map(Get|Post|Put|Delete|Patch|Methods)\(", RegexOptions.Compiled);

    private const string Watermark = "SandboxWatermark.FileNameAsync";

    /// <summary>One file answer found by the scan: the endpoint key (file, verb, template) or null when the call is outside any Map* statement.</summary>
    private sealed record FileAnswer(string File, string? Key, bool Watermarked, int Line);

    /// <summary>Blanks comments and string/char literal CONTENTS (keeps their length and newlines) so parentheses and words inside them are ignored.</summary>
    private static string Blank(string src)
    {
        var sb = new StringBuilder(src);
        var i = 0;
        void Fill(int from, int to)
        {
            for (var k = from; k < to && k < sb.Length; k++) if (sb[k] != '\n' && sb[k] != '\r') sb[k] = ' ';
        }

        while (i < src.Length)
        {
            var c = src[i];
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                var end = src.IndexOf('\n', i);
                if (end < 0) end = src.Length;
                Fill(i, end);
                i = end;
            }
            else if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                var end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? src.Length : end + 2;
                Fill(i, end);
                i = end;
            }
            else if (c == '"' && i + 2 < src.Length && src[i + 1] == '"' && src[i + 2] == '"')
            {
                var end = src.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                end = end < 0 ? src.Length : end + 3;
                while (end < src.Length && src[end] == '"') end++;
                Fill(i + 1, end - 1);
                i = end;
            }
            else if (c == '"')
            {
                var verbatim = i > 0 && (src[i - 1] == '@' || (i > 1 && src[i - 1] == '$' && src[i - 2] == '@'));
                var j = i + 1;
                while (j < src.Length)
                {
                    if (verbatim && src[j] == '"' && j + 1 < src.Length && src[j + 1] == '"') { j += 2; continue; }
                    if (!verbatim && src[j] == '\\') { j += 2; continue; }
                    if (src[j] == '"') break;
                    j++;
                }

                Fill(i + 1, j);
                i = j + 1;
            }
            else if (c == '\'')
            {
                var j = i + 1;
                while (j < src.Length && src[j] != '\'') j += src[j] == '\\' ? 2 : 1;
                Fill(i + 1, j);
                i = j + 1;
            }
            else
            {
                i++;
            }
        }

        return sb.ToString();
    }

    /// <summary>The first string literal argument (the route template) at or after <paramref name="from"/> in the ORIGINAL source.</summary>
    private static string Template(string src, int from)
    {
        var m = new Regex("\"([^\"]*)\"").Match(src, from);
        return m.Success ? m.Groups[1].Value : "?";
    }

    /// <summary>The scan: every File( call in <paramref name="src"/> with the Map* statement around it (the extent of the Map call's parentheses).</summary>
    private static List<FileAnswer> ScanFileAnswers(string fileName, string src)
    {
        var blank = Blank(src);
        var statements = new List<(int Start, int End, string Key)>();
        foreach (Match m in MapCall.Matches(blank))
        {
            var open = m.Index + m.Length - 1;
            var depth = 0;
            var end = blank.Length;
            for (var k = open; k < blank.Length; k++)
            {
                if (blank[k] == '(') depth++;
                else if (blank[k] == ')' && --depth == 0) { end = k + 1; break; }
            }

            var verb = m.Groups[1].Value.ToUpperInvariant();
            statements.Add((m.Index, end, $"{fileName} {verb} {Template(src, open)}"));
        }

        var found = new List<FileAnswer>();
        foreach (Match f in FileCall.Matches(blank))
        {
            var line = blank.Take(f.Index).Count(ch => ch == '\n') + 1;
            var owners = statements.Where(s => s.Start <= f.Index && f.Index < s.End).ToList();
            if (owners.Count == 0)
            {
                found.Add(new FileAnswer(fileName, null, false, line));
                continue;
            }

            var owner = owners.OrderByDescending(s => s.Start).First(); // the innermost Map* statement
            var body = src[owner.Start..owner.End];
            found.Add(new FileAnswer(fileName, owner.Key, Blank(body).Contains(Watermark, StringComparison.Ordinal), line));
        }

        // a single File( call can be matched twice by the alternation (Results.File( and File(): keep one per position
        return [.. found.GroupBy(a => (a.File, a.Line, a.Key, a.Watermarked)).Select(g => g.First())];
    }

    private static List<string> Violations(IEnumerable<FileAnswer> answers) =>
        [.. answers.Where(a => !a.Watermarked && (a.Key is null || !UploadDownloadAllowList.Contains(a.Key)))
            .Select(a => a.Key is null ? $"{a.File}:{a.Line} File( outside a Map* endpoint statement" : $"{a.Key} ({a.File}:{a.Line})")];

    private static string EndpointsDir => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api", "Endpoints");

    [Fact] // CO-R7-10-AC3: every Results.File( / File( call under Api/Endpoints awaits SandboxWatermark.FileNameAsync in its endpoint lambda or is on the written allow-list of user-upload downloads (red on main: the six generated file answers)
    public void CO_R7_10_AC3_GivenEndpointSources_WhenFileAnswersScanned_ThenEachWatermarkedOrAllowListed()
    {
        var files = Directory.GetFiles(EndpointsDir, "*.cs", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(files);
        var answers = files.SelectMany(f => ScanFileAnswers(Path.GetFileName(f), File.ReadAllText(f))).ToList();
        Assert.True(answers.Count >= 10, $"the scan sees the endpoint file answers (found {answers.Count})"); // control: the scan is not blind
        Assert.Contains(answers, a => a.Watermarked); // control: the three watermarked answers on main are seen as such

        var violations = Violations(answers);
        Assert.True(violations.Count == 0, "file answers without SandboxWatermark.FileNameAsync and not on the upload allow-list:\n" + string.Join("\n", violations));

        // every allow-list entry still names a real endpoint (a stale entry would silently widen the list)
        var keys = answers.Where(a => a.Key is not null).Select(a => a.Key!).ToHashSet(StringComparer.Ordinal);
        Assert.All(UploadDownloadAllowList, k => Assert.True(keys.Contains(k), "allow-list entry with no file answer: " + k));
    }

    [Fact] // CO-R7-10-AC3 (negative fixture): a synthetic endpoint source with a new Results.File and no watermark call fails the scan; the same with the call passes; an allow-listed route passes; a File( outside an endpoint is reported
    public void CO_R7_10_AC3_GivenSyntheticSources_WhenScanned_ThenUnwatermarkedFileAnswerFails()
    {
        const string badRaw = """
            public static class FakeEndpoints
            {
                public static void Map(RouteGroupBuilder g)
                {
                    // Results.File( in a comment is ignored, and so is "Results.File(" in a string
                    g.MapGet("/fake/{id:guid}/download", async (Guid id, FakeService svc, CancellationToken ct) =>
                    {
                        var (name, content) = await svc.DownloadAsync(id, ct);
                        return Results.File(content, "application/zip", name);
                    }).Requires(Areas.Records, Actions.Export);
                }
            }
            """;
        var bad = badRaw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var badAnswers = ScanFileAnswers("FakeEndpoints.cs", bad);
        Assert.Single(badAnswers);
        Assert.Equal("FakeEndpoints.cs GET /fake/{id:guid}/download", badAnswers[0].Key);
        Assert.Single(Violations(badAnswers));

        var good = bad.Replace("return Results.File(content, \"application/zip\", name);",
            "return Results.File(content, \"application/zip\", await SandboxWatermark.FileNameAsync(http, name));", StringComparison.Ordinal);
        Assert.NotEqual(bad, good);
        Assert.Empty(Violations(ScanFileAnswers("FakeEndpoints.cs", good)));

        // the watermark call in ANOTHER endpoint of the same file does not cover this one
        var mixed = bad.Replace("    }\n}", "    g.MapGet(\"/other\", async (HttpContext http) => Results.Ok(await SandboxWatermark.FileNameAsync(http, \"x\")));\n    }\n}", StringComparison.Ordinal);
        Assert.NotEqual(bad, mixed);
        Assert.Single(Violations(ScanFileAnswers("FakeEndpoints.cs", mixed)));

        // an allow-listed upload download passes without the call
        var allowed = bad.Replace("/fake/{id:guid}/download", "/logo", StringComparison.Ordinal);
        Assert.Empty(Violations(ScanFileAnswers("ConfigEndpoints.cs", allowed)));
        Assert.Single(Violations(ScanFileAnswers("OtherEndpoints.cs", allowed))); // the allow-list is per file, not per template

        // a File( call outside any Map* statement is reported (a helper that answers files must be reviewed)
        const string helper = "static class H { static IResult Answer(byte[] b) => Results.File(b, \"text/csv\", \"x.csv\"); }";
        Assert.Single(Violations(ScanFileAnswers("HelperEndpoints.cs", helper)));
    }
}
