using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Wrenchwell.Modules.Audit;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2b structural tests, CO-R7-18 (AC4: the audit payload redaction sweep, row 13 / lead CR8) and CO-R7-19 (AC6:
/// registry, catalog and threat-model note of records.retentionpolicy.backstamped). Partial of <see cref="Run7RoundR2bTests"/>;
/// helpers prefixed Co18 / Co19.
/// </summary>
public sealed partial class Run7RoundR2bTests
{
    private static readonly string Co18Src = Path.Combine(RepoPaths.Backend, "src");
    private static readonly string Co19Repo = Directory.GetParent(RepoPaths.Backend)!.FullName;

    // ================================================================================================ CO-R7-18 AC4 (row 13, CR8)

    /// <summary>
    /// Payload member names that AuditWriter.IsSecretName flags (so their values are written as "[redacted]") and that are
    /// accepted as secret material, each with its reason. A name outside this list that the sweep flags is either a real secret a
    /// writer should not send (fix the writer) or an id/prefix field the redaction hides (fix IsSecretName): either way a finding.
    /// </summary>
    private static readonly Dictionary<string, string> Co18RedactionAllowList = new(StringComparer.Ordinal)
    {
    };

    private static IEnumerable<string> Co18SourceFiles() =>
        Directory.EnumerateFiles(Co18Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "bin" or "obj"));

    private static bool Co18IsAuditEntry(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax i => i.Identifier.Text == "AuditEntry",
        QualifiedNameSyntax q => q.Right.Identifier.Text == "AuditEntry",
        AliasQualifiedNameSyntax a => a.Name.Identifier.Text == "AuditEntry",
        _ => false,
    };

    private static string? Co18MemberName(AnonymousObjectMemberDeclaratorSyntax m) =>
        m.NameEquals is { } ne ? ne.Name.Identifier.Text
        : m.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            ConditionalAccessExpressionSyntax { WhenNotNull: MemberBindingExpressionSyntax mb } => mb.Name.Identifier.Text,
            _ => null,
        };

    /// <summary>Every anonymous-object member name written inside a `new AuditEntry(...)` call in the code, with its file and line.</summary>
    private static List<(string Name, string Where)> Co18PayloadNames(string code, string file)
    {
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        var names = new List<(string, string)>();
        foreach (var call in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(o => Co18IsAuditEntry(o.Type)))
        {
            foreach (var m in call.ArgumentList?.DescendantNodes().OfType<AnonymousObjectMemberDeclaratorSyntax>() ?? [])
            {
                if (Co18MemberName(m) is { } n) names.Add((n, $"{Path.GetFileName(file)}:{m.GetLocation().GetLineSpan().StartLinePosition.Line + 1}"));
            }
        }

        return names;
    }

    /// <summary>The flagged names (IsSecretName true) that are not on the allow-list.</summary>
    private static List<string> Co18Unlisted(IEnumerable<(string Name, string Where)> names) =>
        names.Where(n => AuditWriter.IsSecretName(n.Name) && !Co18RedactionAllowList.ContainsKey(n.Name)).Select(n => $"{n.Name} ({n.Where})").Distinct().ToList();

    [Fact] // CO-R7-18-AC4 (row 13, CR8): every audit payload member name written by an AuditEntry( call in src that IsSecretName flags is on the written allow-list with a reason (test only; a flagged unlisted name is a finding)
    public void CO_R7_18_AC4_GivenAuditPayloadNames_WhenIsSecretNameRuns_ThenOnlyAllowListedNamesFlagged()
    {
        var names = Co18SourceFiles().SelectMany(f => Co18PayloadNames(File.ReadAllText(f), f)).ToList();
        Assert.True(names.Count > 500, $"the sweep finds the audit payloads (found {names.Count} member names)"); // control: the parser reaches the writers
        Assert.Contains(names, n => n.Name == "contact_email_hash"); // Run 3 fields are part of the sweep
        Assert.Contains(names, n => n.Name == "file_id");

        var unlisted = Co18Unlisted(names);
        Assert.True(unlisted.Count == 0, $"{unlisted.Count} audit payload names are redacted by IsSecretName and not on the allow-list: {string.Join(", ", unlisted)}");
        // the allow-list holds only names that are still written (no stale reason)
        Assert.All(Co18RedactionAllowList.Keys, k => Assert.Contains(names, n => n.Name == k));
    }

    [Fact] // CO-R7-18-AC4 negative control: a payload member named password (and a camelCase pinCode) is flagged; an id or prefix field is not
    public void CO_R7_18_AC4_GivenProbePayload_WhenSwept_ThenPasswordFlaggedAndIdsKept()
    {
        const string probe = """
            class P { async Task M(IAuditWriter audit, Guid id, string p) {
                await audit.WriteAsync(new AuditEntry("x.y.z", "thing", id, null, new { password = p, pinCode = p, reference_code = p, file_id = id, contact_email_hash = p }));
                await audit.WriteAsync(new Modules.Audit.Contracts.AuditEntry("x.y.w", "thing", id, null, new { inner = new { secret = p } }));
            } }
            """;
        var unlisted = Co18Unlisted(Co18PayloadNames(probe, "probe.cs")).Select(u => u.Split(' ')[0]).ToList();

        Assert.Contains("password", unlisted);
        Assert.Contains("pinCode", unlisted);
        Assert.Contains("secret", unlisted);
        Assert.DoesNotContain("reference_code", unlisted);
        Assert.DoesNotContain("file_id", unlisted);
        Assert.DoesNotContain("contact_email_hash", unlisted);
    }

    // ================================================================================================ CO-R7-19 AC6

    private const string Co19Event = "records.retentionpolicy.backstamped";

    [Fact] // CO-R7-19-AC6 (red): the event name is a three-segment constant in src and docs/audit/event-catalog.md lists it with the same name
    public void CO_R7_19_AC6_GivenBackStampedEvent_WhenRegistryAndCatalogRead_ThenListedWithSameName()
    {
        Assert.Matches("^[a-z_]+\\.[a-z_]+\\.[a-z_]+$", Co19Event);
        var written = Co18SourceFiles().Where(f => File.ReadAllText(f).Contains($"\"{Co19Event}\"", StringComparison.Ordinal)).ToList();
        Assert.True(written.Count >= 1, $"{Co19Event} is declared in src (RED today: no such constant)");
        var catalog = File.ReadAllText(Path.Combine(Co19Repo, "docs", "audit", "event-catalog.md"));
        Assert.Contains($"`{Co19Event}`", catalog, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-19-AC6 (red): RR-9 of docs/security/run3-threat-model.md states the wording fix and the unchanged engine (no longer "carried; Tier candidate")
    public void CO_R7_19_AC6_GivenThreatModel_WhenRr9Read_ThenWordingFixedEngineUnchanged()
    {
        var lines = File.ReadAllLines(Path.Combine(Co19Repo, "docs", "security", "run3-threat-model.md"));
        var rr9 = Assert.Single(lines, l => l.StartsWith("| RR-9 ", StringComparison.Ordinal));
        Assert.Contains("CO-R7-19", rr9, StringComparison.Ordinal);
        Assert.Matches(new Regex("wording", RegexOptions.IgnoreCase), rr9);
        Assert.Matches(new Regex("engine unchanged|unchanged by ruling", RegexOptions.IgnoreCase), rr9);
        Assert.DoesNotContain("Tier candidate", rr9, StringComparison.Ordinal);
    }
}
