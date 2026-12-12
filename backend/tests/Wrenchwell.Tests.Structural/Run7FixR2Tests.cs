using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 review fix round 2 (QA qa13, red first), structural source reads (Roslyn syntax, so comments never count):
/// item 26 (ruling RS, retention and roles): the retention proposal write routes of RecordsEndpoints.cs (POST /records/proposals, its
/// approve and withdraw) carry .OnAllSites() like every sibling organization-wide records write (style of Run7FixR1Tests FIX1_19; the live
/// HTTP half is Run7/FixR2Tests in the integration project);
/// item 31 (roles, RS): FirstStepsService.cs and LocationExport.cs read EffectiveAccess.OwnGrants and never .Grants (delegated grants are not
/// the caller's own; the behaviour half is Unit/Run7/FixR2UnitTests).
/// </summary>
public sealed class Run7FixR2Tests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    // ================================================================================================ item 26

    private static readonly string[] ProposalWriteRoutes = ["/proposals", "/proposals/{id:guid}/approve", "/proposals/{id:guid}/withdraw"];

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

    [Fact] // fix item 26 (ruling RS): each retention proposal write route is .OnAllSites() (RED today: none of the three is)
    public void FIX2_26_GivenProposalWriteRoutes_WhenSourceRead_ThenEveryOneIsOnAllSites()
    {
        var routes = RecordsPostRoutes().Where(r => ProposalWriteRoutes.Contains(r.Path, StringComparer.Ordinal)).ToList();

        Assert.True(routes.Count == ProposalWriteRoutes.Length, $"expected the {ProposalWriteRoutes.Length} proposal write routes in RecordsEndpoints.cs, found {routes.Count}: "
            + string.Join("; ", routes.Select(r => r.Path)));
        var missing = routes.Where(r => !r.OnAllSites).Select(r => $"POST /records{r.Path} (RecordsEndpoints.cs:{r.Line})").ToList();
        Assert.True(missing.Count == 0, "retention proposal write routes without .OnAllSites(): " + string.Join("; ", missing));
    }

    // ================================================================================================ item 31

    /// <summary>The lines of <paramref name="source"/> that read a member named Grants (x.Grants), and whether OwnGrants is read anywhere.</summary>
    public static (List<int> GrantsReads, bool ReadsOwnGrants) GrantReads(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var accesses = root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().ToList();
        var grants = accesses.Where(m => m.Name.Identifier.Text == "Grants").Select(m => m.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToList();
        return (grants, accesses.Any(m => m.Name.Identifier.Text == "OwnGrants"));
    }

    [Theory] // fix item 31 (RS): the all-sites gate of the first steps and the export sites of the locations export use the caller's own grants (RED today: both read .Grants)
    [InlineData("Wrenchwell.Modules.Imports", "FirstStepsService.cs")]
    [InlineData("Wrenchwell.Modules.Locations", "LocationExport.cs")]
    public void FIX2_31_GivenAccessReadingSource_WhenScanned_ThenOwnGrantsOnly(string project, string file)
    {
        var (grants, own) = GrantReads(File.ReadAllText(Path.Combine(Src, project, file)));

        Assert.True(grants.Count == 0, $"{file} reads EffectiveAccess.Grants (own and delegated) at line(s) {string.Join(", ", grants)}; use SitesFor");
        // Developer, fix round 3 FR-R7-4 (disclosed amendment): the one rule is EffectiveAccess.SitesFor (Run7FixR4Tests holds the full check)
        _ = own;
        // qa27 amendment (CSE-FR3-5 ruling): FirstStepsService is an all-sites decision, so it uses the own grants only (OwnSitesFor)
        var rule = file == "FirstStepsService.cs" ? ".OwnSitesFor(" : ".SitesFor("; // qa27 amendment (CSE-FR3-5 ruling)
        Assert.Contains(rule, File.ReadAllText(Path.Combine(Src, project, file)), StringComparison.Ordinal); // qa27 amendment (CSE-FR3-5 ruling)
    }

    [Fact] // fix item 31 negative control: on a synthetic source the finder flags .Grants and sees .OwnGrants; a comment does not count
    public void FIX2_31_GivenSyntheticSource_WhenScanned_ThenGrantsFlaggedAndOwnGrantsSeen()
    {
        const string source = """
            class Probe
            {
                void Run(EffectiveAccess a)
                {
                    var x = a.Grants.TryGetValue("k", out var s);
                    var y = a.OwnGrants.ContainsKey("k");
                    // var z = a.Grants;
                }
            }
            """;

        var (grants, own) = GrantReads(source);

        Assert.Equal([5], grants);
        Assert.True(own);
    }
}
