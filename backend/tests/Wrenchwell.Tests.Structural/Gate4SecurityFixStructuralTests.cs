using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 Gate 4, CSE-6 (F148), structural (QA, red first): every WRITE route of checklist templates (and their versions), permit
/// templates and work order templates is marked <c>.OnAllSites()</c> in its fluent chain, as the failure-code, labour-rate and
/// intake-link routes are; the READ routes of the same paths stay unmarked (reads unchanged). Source text of
/// backend/src/Wrenchwell.Api/Endpoints only: a filter added by AddEndpointFilter leaves no endpoint metadata to read at run time.
/// Assumption: the routes are mapped with a literal path beginning "/checklists/templates", "/checklists/permit-templates" or
/// "/checklists/work-order-templates" (as today); a move to a route group with relative paths makes the found-count check fail,
/// which is the signal to update this test, never to drop it.
/// </summary>
public sealed class Gate4SecurityFixStructuralTests
{
    private static readonly string[] WriteVerbs = ["MapPost", "MapPut", "MapPatch", "MapDelete"];
    private static readonly Regex TemplateRoute = new(@"^/?checklists/(templates|permit-templates|work-order-templates)(/|$)", RegexOptions.CultureInvariant);

    private sealed record Route(string Verb, string Path, string Where, bool OnAllSites);

    private static List<Route> TemplateRoutes()
    {
        var dir = Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api", "Endpoints");
        var routes = new List<Route>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (inv.Expression is not MemberAccessExpressionSyntax ma) continue;
                var verb = ma.Name.Identifier.Text;
                if (verb is not ("MapGet" or "MapPost" or "MapPut" or "MapPatch" or "MapDelete")) continue;
                if (inv.ArgumentList.Arguments.FirstOrDefault()?.Expression is not LiteralExpressionSyntax lit || !lit.IsKind(SyntaxKind.StringLiteralExpression)) continue;
                var path = lit.Token.ValueText;
                if (!TemplateRoute.IsMatch(path)) continue;

                // the fluent chain: climb while this call is the receiver of a further .Name(...)
                SyntaxNode top = inv;
                var names = new List<string>();
                while (top.Parent is MemberAccessExpressionSyntax pm && pm.Expression == top && pm.Parent is InvocationExpressionSyntax pi)
                {
                    names.Add(pm.Name.Identifier.Text);
                    top = pi;
                }

                var line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                routes.Add(new Route(verb, path, $"{Path.GetFileName(f)}:{line}", names.Contains("OnAllSites")));
            }
        }

        return routes;
    }

    [Fact] // CSE-6 / F148: every template, version, permit template and work order template write route requires its permission on all sites
    public void CSE_6_GivenTemplateWriteRoutes_WhenSourceRead_ThenEveryOneIsOnAllSites()
    {
        var writes = TemplateRoutes().Where(r => WriteVerbs.Contains(r.Verb)).ToList();

        Assert.True(writes.Count >= 13, $"expected at least 13 template write routes (template create, edit, withdraw; version save, draft, publish, abandon; permit template create, edit, retire; work order template create, edit, retire), found {writes.Count}: "
            + string.Join("; ", writes.Select(r => $"{r.Verb} {r.Path}")));
        var missing = writes.Where(r => !r.OnAllSites).Select(r => $"{r.Verb} {r.Path} ({r.Where})").ToList();
        Assert.True(missing.Count == 0, "template write routes without .OnAllSites(): " + string.Join("; ", missing));
    }

    [Fact] // CSE-6 / F148: reads unchanged - no GET of these paths is limited to all-sites holders
    public void CSE_6_GivenTemplateReadRoutes_WhenSourceRead_ThenNoneIsOnAllSites()
    {
        var reads = TemplateRoutes().Where(r => r.Verb == "MapGet").ToList();

        Assert.NotEmpty(reads);
        var marked = reads.Where(r => r.OnAllSites).Select(r => $"{r.Path} ({r.Where})").ToList();
        Assert.True(marked.Count == 0, "template read routes marked .OnAllSites(): " + string.Join("; ", marked));
    }
}
