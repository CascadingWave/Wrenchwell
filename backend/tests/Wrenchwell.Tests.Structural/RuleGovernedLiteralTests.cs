using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// PLT-37 AC5 (structural): a method or type marked [RuleGoverned] (Wrenchwell.SharedKernel.RuleGovernedAttribute)
/// takes its thresholds from rule data, so it may not contain a numeric literal other than 0 or 1. Parses every .cs
/// file under backend/src with Roslyn (excluding Generated, Seed, bin and obj).
/// </summary>
public sealed class RuleGovernedLiteralTests
{
    private static readonly string[] ExcludedSegments = ["Generated", "Seed", "bin", "obj"];

    public sealed record Finding(string File, int Line, string Member, string Literal);

    public static bool IsRuleGoverned(SyntaxList<AttributeListSyntax> lists) =>
        lists.SelectMany(l => l.Attributes).Any(a =>
        {
            var name = a.Name switch
            {
                QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax q => q.Name.Identifier.ValueText,
                SimpleNameSyntax s => s.Identifier.ValueText,
                _ => a.Name.ToString(),
            };
            return name is "RuleGoverned" or "RuleGovernedAttribute";
        });

    /// <summary>Numeric literals other than 0 and 1 inside [RuleGoverned] members and types (attribute arguments excluded).</summary>
    public static (List<Finding> Findings, int MarkedMembers) Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var marked = root.DescendantNodes().OfType<MemberDeclarationSyntax>().Where(m => IsRuleGoverned(m.AttributeLists)).ToList();
        var seen = new HashSet<TextSpan>();
        var findings = new List<Finding>();
        foreach (var m in marked)
        {
            foreach (var lit in m.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax) || !seen.Add(lit.Span)) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 0m or 1m) continue;
                findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, Name(m), lit.Token.Text));
            }
        }

        return (findings, marked.Count);
    }

    private static string Name(MemberDeclarationSyntax m) => m switch
    {
        MethodDeclarationSyntax x => x.Identifier.ValueText,
        BaseTypeDeclarationSyntax x => x.Identifier.ValueText,
        PropertyDeclarationSyntax x => x.Identifier.ValueText,
        ConstructorDeclarationSyntax x => x.Identifier.ValueText,
        _ => m.Kind().ToString(),
    };

    public static IEnumerable<string> SourceFiles()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => ExcludedSegments.Contains(s, StringComparer.OrdinalIgnoreCase)));
    }

    [Fact] // PLT-37 AC5: no [RuleGoverned] method or type in backend/src contains a numeric literal other than 0 or 1
    public void PLT37_AC5_GivenSourceTree_WhenScanningRuleGovernedMembers_ThenNoThresholdLiterals()
    {
        var files = SourceFiles().ToList();
        Assert.True(files.Count >= 40, $"expected the backend source tree, found {files.Count} files");
        var findings = new List<Finding>();
        var marked = 0;
        foreach (var f in files)
        {
            var (fs, m) = Scan(File.ReadAllText(f), Path.GetRelativePath(RepoPaths.Backend, f));
            findings.AddRange(fs);
            marked += m;
        }

        Assert.True(marked >= 2, $"control: expected the [RuleGoverned] members of the retention engine, found {marked}");
        Assert.True(findings.Count == 0, "Threshold literals in [RuleGoverned] code (move them to rule data): " +
            string.Join("; ", findings.Select(x => $"{x.File}:{x.Line} {x.Member} '{x.Literal}'")));
    }

    [Fact] // control: the scan flags a [RuleGoverned] method (and type) containing 5, and ignores 0, 1 and unmarked code
    public void PLT37_AC5_GivenRuleGovernedMethodWithLiteral5_WhenScanned_ThenFlagged()
    {
        const string source = """
            using Wrenchwell.SharedKernel;
            public class Probe
            {
                [RuleGoverned]
                public bool Overdue(int days) => days > 5;

                [Wrenchwell.SharedKernel.RuleGovernedAttribute]
                public int Fine(int x) => x * 1 + 0;

                public bool Unmarked(int days) => days > 30;
            }

            [RuleGoverned]
            public class MarkedType
            {
                private const decimal Limit = 2.5m;
            }
            """;
        var (findings, marked) = Scan(source, "probe.cs");
        Assert.Equal(3, marked);
        Assert.Equal(["MarkedType:2.5m", "Overdue:5"], findings.Select(f => $"{f.Member}:{f.Literal}").Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(5, findings.Single(f => f.Member == "Overdue").Line);
    }
}
