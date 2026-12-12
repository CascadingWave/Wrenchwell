using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Wrenchwell.Modules.Audit;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2b, FND-R7-6 (CO-R7-18 follow-on): the CO-R7-18 AC4 sweep reads anonymous-object payload members only, so a payload
/// built as a dictionary literal (CloseoutService.VerifiedAuditAsync: ["verifier_user_id"] = ...) escaped it and AuditWriter.IsSecretName
/// redacted WHO verified and WHICH signature. This guard reads every string-literal dictionary key written as ["name"] = ... (collection
/// initializer or indexer assignment) of a dictionary that feeds a `new AuditEntry(` in the same method or local function (inline in its
/// arguments, or a variable named there), and asserts none is redacted by AuditWriter.IsSecretName. No allow-list: a dictionary-built
/// audit payload carries no secret material today.
/// </summary>
public sealed class Run7RoundR2bVerifierAuditTests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "bin" or "obj"));

    private static bool IsAuditEntry(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax i => i.Identifier.Text == "AuditEntry",
        QualifiedNameSyntax q => q.Right.Identifier.Text == "AuditEntry",
        AliasQualifiedNameSyntax a => a.Name.Identifier.Text == "AuditEntry",
        _ => false,
    };

    /// <summary>The string-literal key of a single-argument ["key"] (implicit initializer element or indexer) that is the target of an assignment.</summary>
    private static string? AssignedLiteralKey(SyntaxNode node)
    {
        var args = node switch
        {
            ImplicitElementAccessSyntax ie => ie.ArgumentList,
            ElementAccessExpressionSyntax ea => ea.ArgumentList,
            _ => null,
        };
        if (args is not { Arguments.Count: 1 }) return null;
        if (node.Parent is not AssignmentExpressionSyntax asg || asg.Left != node) return null;
        return args.Arguments[0].Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression) ? lit.Token.ValueText : null;
    }

    /// <summary>
    /// Whether a ["key"] = target feeds an AuditEntry of the same method: the initializer sits inside the AuditEntry arguments, or
    /// the dictionary (initializer of a local, or the receiver of an indexer assignment) is a variable named in those arguments.
    /// A validation-errors dictionary or an import row edited beside an audit write is not a payload.
    /// </summary>
    private static bool FeedsAudit(SyntaxNode target, IReadOnlyCollection<ObjectCreationExpressionSyntax> entries, HashSet<string> payloadVars)
    {
        if (entries.Any(e => e.ArgumentList is { } al && al.Span.Contains(target.Span))) return true;
        if (target is ElementAccessExpressionSyntax { Expression: IdentifierNameSyntax recv }) return payloadVars.Contains(recv.Identifier.Text);
        var declarator = target.Ancestors().TakeWhile(a => a is not StatementSyntax).OfType<VariableDeclaratorSyntax>().FirstOrDefault();
        if (declarator is not null) return payloadVars.Contains(declarator.Identifier.Text);
        var assigned = target.Ancestors().TakeWhile(a => a is not StatementSyntax).OfType<AssignmentExpressionSyntax>()
            .FirstOrDefault(a => a.Left is IdentifierNameSyntax && a.Right.Span.Contains(target.Span));
        return assigned?.Left is IdentifierNameSyntax lhs && payloadVars.Contains(lhs.Identifier.Text);
    }

    /// <summary>Every ["name"] = key of a dictionary that feeds a `new AuditEntry(` in the same method or local function, with file and line.</summary>
    internal static List<(string Name, string Where)> DictionaryPayloadKeys(string code, string file)
    {
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        var keys = new List<(string, string)>();
        var bodies = root.DescendantNodes().Where(n => n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
        foreach (var body in bodies)
        {
            var entries = body.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(o => IsAuditEntry(o.Type)).ToList();
            if (entries.Count == 0) continue;
            var payloadVars = entries.SelectMany(e => e.ArgumentList?.DescendantNodes().OfType<IdentifierNameSyntax>() ?? []).Select(i => i.Identifier.Text).ToHashSet(StringComparer.Ordinal);
            foreach (var n in body.DescendantNodes())
            {
                if (AssignedLiteralKey(n) is { } k && FeedsAudit(n, entries, payloadVars))
                {
                    keys.Add((k, $"{Path.GetFileName(file)}:{n.GetLocation().GetLineSpan().StartLinePosition.Line + 1}"));
                }
            }
        }

        return keys.Distinct().ToList();
    }

    internal static List<string> Redacted(IEnumerable<(string Name, string Where)> keys) =>
        keys.Where(k => AuditWriter.IsSecretName(k.Name)).Select(k => $"{k.Name} ({k.Where})").Distinct().ToList();

    [Fact] // FND-R7-6 (red): no string-literal dictionary key of an audit payload in src is redacted by AuditWriter.IsSecretName (RED today: verifier_user_id and verifier_signature_id in CloseoutService.VerifiedAuditAsync)
    public void FND_R7_6_GivenDictionaryAuditPayloadKeys_WhenIsSecretNameRuns_ThenNoneRedacted()
    {
        var keys = SourceFiles().SelectMany(f => DictionaryPayloadKeys(File.ReadAllText(f), f)).ToList();
        // control: the sweep reaches the closeout verification payload (keys present before and after the rename)
        Assert.Contains(keys, k => k.Name == "round_no" && k.Where.StartsWith("CloseoutService.cs:", StringComparison.Ordinal));
        Assert.Contains(keys, k => k.Name == "verification_mode" && k.Where.StartsWith("CloseoutService.cs:", StringComparison.Ordinal));

        var redacted = Redacted(keys);
        Assert.True(redacted.Count == 0, $"{redacted.Count} dictionary audit payload keys are redacted by IsSecretName: {string.Join(", ", redacted)}");
    }

    [Fact] // FND-R7-6 negative control: a synthetic payload with ["verifier_user_id"] (initializer), payload["pin"] (indexer) and an inline ["verifier_signature_id"] inside the AuditEntry is flagged; the renamed keys, a read-only indexer, a non-literal key, an errors dictionary beside the write and a dictionary in a method without an AuditEntry are not
    public void FND_R7_6_GivenProbeSource_WhenSwept_ThenVerifierKeyFlaggedAndRenamedKeysKept()
    {
        const string probe = """
            class P {
                async Task M(IAuditWriter audit, Guid id, string name) {
                    var payload = new Dictionary<string, object?> { ["verifier_user_id"] = id, ["verified_by_user_id"] = id, ["verified_by_signature_id"] = id, [name] = id };
                    payload["pin"] = "1234";
                    var read = payload["token"];
                    var errors = new Dictionary<string, string[]> { ["passcode_secret"] = ["x"] };
                    errors["secret"] = ["too long"];
                    await audit.WriteAsync(new Modules.Audit.Contracts.AuditEntry("x.y.z", "thing", id, null, payload));
                    await audit.WriteAsync(new AuditEntry("x.y.w", "thing", id, null, new Dictionary<string, object?> { ["verifier_signature_id"] = id }));
                }
                void NoAudit(Guid id) { var d = new Dictionary<string, object?> { ["password"] = id }; }
            }
            """;
        var keys = DictionaryPayloadKeys(probe, "probe.cs");
        var flagged = Redacted(keys).Select(r => r.Split(' ')[0]).ToList();

        Assert.Contains("verifier_user_id", flagged);
        Assert.Contains("pin", flagged);
        Assert.Contains("verifier_signature_id", flagged); // inline dictionary inside the AuditEntry arguments
        Assert.DoesNotContain("secret", flagged); // a validation-errors dictionary beside the audit write, not its payload
        Assert.DoesNotContain("passcode_secret", flagged);
        Assert.DoesNotContain("verified_by_user_id", flagged);
        Assert.DoesNotContain("verified_by_signature_id", flagged);
        Assert.DoesNotContain("token", flagged); // a read, not a payload key
        Assert.DoesNotContain("password", flagged); // no AuditEntry in that method
        Assert.Contains(keys, k => k.Name == "verified_by_user_id"); // the renamed key is still swept
    }
}
