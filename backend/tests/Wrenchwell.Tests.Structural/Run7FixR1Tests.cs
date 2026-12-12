using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 review fix round 1 (QA qa9, red first), structural source reads (Roslyn syntax, so comments never count):
/// item 1 (CO-R7-2, MEDIUM): every call of ExportPlan.StreamAsync( in backend/src passes the caller's RuleLookup as the rules argument
/// (named rules: or the seventh positional argument), so every streamed read gets the reporting.query timeout_seconds statement timeout;
/// item 19 (ruling RS, retention and roles): the organization-wide records WRITE routes of RecordsEndpoints.cs (the /records group:
/// eligibility run, hold placement and release, purge-policy create, preview, approve, status, execute, nightly run) carry .OnAllSites()
/// like the organization-level reads (a filter added by AddEndpointFilter leaves no endpoint metadata, so the source is read; the live
/// HTTP half is Run7/FixR1Tests in the integration project).
/// </summary>
public sealed class Run7FixR1Tests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(d => d is "bin" or "obj"));

    // ================================================================================================ item 1 (CO-R7-2)

    /// <summary>The rules parameter of ExportPlan.StreamAsync is the seventh (db, fileName, header, rows, ct, notice, rules, commit).</summary>
    private const int RulesPosition = 6;

    /// <summary>Every ExportPlan.StreamAsync( call in <paramref name="source"/>: (line, passes rules).</summary>
    public static List<(int Line, bool PassesRules)> StreamCalls(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var found = new List<(int, bool)>();
        foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (inv.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "StreamAsync", Expression: IdentifierNameSyntax { Identifier.Text: "ExportPlan" } }) continue;
            var args = inv.ArgumentList.Arguments;
            var named = args.Any(a => a.NameColon?.Name.Identifier.Text == "rules");
            var positional = args.Count > RulesPosition && args.Take(RulesPosition + 1).All(a => a.NameColon is null);
            found.Add((inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1, named || positional));
        }

        return found;
    }

    [Fact] // fix item 1 (CO-R7-2 MEDIUM): every ExportPlan.StreamAsync caller passes rules (RED today: Calibration, PurchaseOrderDocuments, ReportBuilder, ReportCatalog, InspectionService, PlanningFreeze, PlanningPrint, PmScheduleImport)
    public void FIX1_1_GivenBackendSources_WhenScanned_ThenEveryExportPlanStreamAsyncCallPassesRules()
    {
        var calls = (from f in SourceFiles()
                     let text = File.ReadAllText(f)
                     where text.Contains("ExportPlan.StreamAsync", StringComparison.Ordinal)
                     from c in StreamCalls(text)
                     select (File: Path.GetRelativePath(Src, f), c.Line, c.PassesRules)).ToList();

        Assert.True(calls.Count >= 20, $"expected at least 20 ExportPlan.StreamAsync callers (the review counted 20), found {calls.Count}");
        var missing = calls.Where(c => !c.PassesRules).Select(c => $"{c.File}:{c.Line}").ToList();
        Assert.True(missing.Count == 0, "ExportPlan.StreamAsync calls without rules (no statement timeout on the streamed read): " + string.Join("; ", missing));
    }

    [Fact] // fix item 1 negative control: on a synthetic source the finder flags the call without rules and accepts named rules: and the seventh positional argument
    public void FIX1_1_GivenSyntheticSource_WhenScanned_ThenOnlyTheCallWithoutRulesIsFlagged()
    {
        const string source = """
            class Probe
            {
                async System.Threading.Tasks.Task Run()
                {
                    var a = await ExportPlan.StreamAsync(db, "a.csv", header, rows, ct);
                    var b = await ExportPlan.StreamAsync(db, "b.csv", header, rows, ct, rules: rules);
                    var c = await ExportPlan.StreamAsync(db, "c.csv", header, rows, ct, null, rules);
                    var d = await ExportPlan.StreamAsync(db, "d.csv", header, rows, ct, commit: false);
                    var e = await Other.StreamAsync(db, "e.csv", header, rows, ct);
                    // var f = await ExportPlan.StreamAsync(db, "f.csv", header, rows, ct);
                }
            }
            """;

        var calls = StreamCalls(source);

        Assert.Equal(4, calls.Count); // the comment and the other type's StreamAsync are not calls of ExportPlan.StreamAsync
        Assert.Equal(new[] { false, true, true, false }, calls.Select(c => c.PassesRules).ToArray());
    }

    // ================================================================================================ item 19 (ruling RS)

    /// <summary>The organization-wide write routes of the /records group (paths relative to the group, as mapped in RecordsEndpoints.cs).</summary>
    private static readonly string[] RecordsWriteRoutes =
    [
        "/eligibility/run", "/holds", "/holds/{id:guid}/release", "/purge-policies", "/purge-policies/{id:guid}/preview", "/purge-policies/{id:guid}/approve",
        "/purge-policies/{id:guid}/status", "/purge-policies/{id:guid}/execute", "/nightly/run",
    ];

    private sealed record Route(string Path, int Line, bool OnAllSites);

    private static List<Route> RecordsPostRoutes()
    {
        var file = Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "RecordsEndpoints.cs");
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
        var routes = new List<Route>();
        foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (inv.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "MapPost", Expression: IdentifierNameSyntax { Identifier.Text: "rec" } }) continue;
            if (inv.ArgumentList.Arguments.FirstOrDefault()?.Expression is not LiteralExpressionSyntax lit || !lit.IsKind(SyntaxKind.StringLiteralExpression)) continue;
            SyntaxNode top = inv;
            var names = new List<string>();
            while (top.Parent is MemberAccessExpressionSyntax pm && pm.Expression == top && pm.Parent is InvocationExpressionSyntax pi)
            {
                names.Add(pm.Name.Identifier.Text);
                top = pi;
            }

            routes.Add(new Route(lit.Token.ValueText, inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1, names.Contains("OnAllSites")));
        }

        return routes;
    }

    [Fact] // fix item 19 (ruling RS): each organization-wide records write route is .OnAllSites() (RED today: none of the nine is)
    public void FIX1_19_GivenRecordsWriteRoutes_WhenSourceRead_ThenEveryOneIsOnAllSites()
    {
        var routes = RecordsPostRoutes().Where(r => RecordsWriteRoutes.Contains(r.Path, StringComparer.Ordinal)).ToList();

        Assert.True(routes.Count == RecordsWriteRoutes.Length, $"expected the {RecordsWriteRoutes.Length} records write routes in RecordsEndpoints.cs, found {routes.Count}: "
            + string.Join("; ", routes.Select(r => r.Path)));
        var missing = routes.Where(r => !r.OnAllSites).Select(r => $"POST /records{r.Path} (RecordsEndpoints.cs:{r.Line})").ToList();
        Assert.True(missing.Count == 0, "records write routes without .OnAllSites(): " + string.Join("; ", missing));
    }
}
