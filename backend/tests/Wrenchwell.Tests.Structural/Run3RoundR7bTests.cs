using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R7b structural checks (R7b contract F134-F139, "Tests": no literal 30 for the grace; CO-I constants used; event names
/// three segments). Source text and seed JSON only, so the file compiles before the round exists (red first).
/// 1. F137 grace: IntakeLinkService has no MaxGraceDays constant and no literal 30; the rule key intake.rotation_grace_days_max is read by
///    the work module and seeded once in requests.intake with 30 days.
/// 2. CO-I: documents.ts defines each of document-add and document-revise once (a constant), binds the templates with
///    [attr.data-ww-form] and passes the constants to dirty.clear.
/// 3. F137 events: every ChecklistEvents value has three segments; checklists.template.created and .attached are written outside the
///    contracts project (referenced by the work module).
/// 4. F134/F135/F136/F137 words: the banner texts, the throttled sign-in notice and the rotate dialog's reason hint are in the frontend;
///    the rotate dialog no longer marks the reason "Optional".
/// 5. F134 opt-in: the S2 forms (work order add, closeout, time add, triage decline, request staff add) carry wwRestore; dirty.ts is
///    byte-for-byte what it was at 344590d (line endings normalised); the draft store never touches localStorage.
/// 6. F135: no service worker (offline sync is 1b).
/// 7. F138 / MOB-02-AC1: the pointer file docs/browser-support-matrix.md exists and points at docs/work-orders/browser-support.md.
/// Assumptions: the rotate dialog's reason field keeps id il-reason; the S2 forms keep their form-key bindings (formKey, addKey,
/// declineKey); the rule key is referenced as a string literal somewhere under Wrenchwell.Modules.Work* or Wrenchwell.Data.
/// </summary>
public sealed class Run3RoundR7bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Repo => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FrontendRoot => Path.Combine(Repo, "frontend");

    private static string Frontend => Path.Combine(FrontendRoot, "src", "app");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static IEnumerable<string> FrontendSources() =>
        Directory.EnumerateFiles(Frontend, "*.ts", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(Frontend, "*.html", SearchOption.AllDirectories))
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts));

    // ============================================================================ 1. F137: grace from rule data

    [Fact] // F137 / stack rules "no literal threshold": IntakeLinkService has no MaxGraceDays constant and no numeric literal 30
    public void F137_GivenIntakeLinkService_WhenScanned_ThenNoGraceConstantAndNoLiteral30()
    {
        var file = Path.Combine(Src, "Wrenchwell.Modules.Work", "IntakeLinkService.cs");
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
        Assert.DoesNotContain(root.DescendantNodes().OfType<VariableDeclaratorSyntax>(), v => v.Identifier.ValueText == "MaxGraceDays");
        var thirty = root.DescendantNodes().OfType<LiteralExpressionSyntax>()
            .Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression) && !l.Ancestors().Any(a => a is AttributeListSyntax))
            .Where(l => Convert.ToDecimal(l.Token.Value, System.Globalization.CultureInfo.InvariantCulture) == 30m)
            .Select(l => $"IntakeLinkService.cs:{l.GetLocation().GetLineSpan().StartLinePosition.Line + 1}").ToList();
        Assert.True(thirty.Count == 0, "literal 30 (the grace maximum is rule data): " + string.Join(", ", thirty));
    }

    [Fact] // F137: the rule key is read by the backend (a string literal in the work module or the data project)
    public void F137_GivenBackendSources_WhenSearched_ThenGraceRuleKeyRead()
    {
        var files = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").Append(Path.Combine(Src, "Wrenchwell.Data")).SelectMany(CsFiles);
        Assert.Contains(files, f => File.ReadAllText(f).Contains("\"intake.rotation_grace_days_max\"", StringComparison.Ordinal));
    }

    [Fact] // F137: intake.rotation_grace_days_max is seeded once, in requests.intake, 30 days
    public void F137_GivenSystemSeed_WhenRead_ThenGraceKeySeededOnceWith30Days()
    {
        using var doc = JsonDocument.Parse(Read(Src, "Wrenchwell.Data", "Seed", "system-seed.json"));
        var hits = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray().Select(v => (Set: s.GetProperty("name").GetString(), Value: v)))
            .Where(x => x.Value.GetProperty("key").GetString() == "intake.rotation_grace_days_max").ToList();
        var hit = Assert.Single(hits);
        Assert.Equal("requests.intake", hit.Set);
        Assert.Equal(30m, hit.Value.GetProperty("number").GetDecimal());
        Assert.Equal("days", hit.Value.GetProperty("unit").GetString());
    }

    // ============================================================================ 2. CO-I: documents.ts form-key constants

    [Fact] // CO-I-AC1: each key string is defined once (a constant); the templates bind it; dirty.clear takes the constants
    public void COI_AC1_GivenDocumentsTs_WhenSearched_ThenEachFormKeyDefinedOnceAndBound()
    {
        var text = Read(Frontend, "features", "asset-records", "documents.ts");
        foreach (var key in new[] { "document-add", "document-revise" })
        {
            var count = Regex.Matches(text, $@"['""`]{Regex.Escape(key)}['""`]").Count;
            Assert.True(count == 1, $"'{key}' appears {count} times as a string; expected once (the constant)");
            Assert.DoesNotContain($"data-ww-form=\"{key}\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain($"dirty.clear('{key}')", text, StringComparison.Ordinal);
        }

        Assert.True(Regex.Matches(text, @"\[attr\.data-ww-form\]=").Count >= 2, "the add and revise forms bind data-ww-form to the constants");
    }

    // ============================================================================ 3. F137: checklist events

    private static Dictionary<string, string> ChecklistEventValues()
    {
        var file = Path.Combine(Src, "Wrenchwell.Modules.Work.Contracts", "ChecklistContracts.cs");
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
        var cls = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "ChecklistEvents");
        return cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables)
            .Where(v => v.Initializer?.Value is LiteralExpressionSyntax)
            .ToDictionary(v => v.Identifier.ValueText, v => ((LiteralExpressionSyntax)v.Initializer!.Value).Token.ValueText);
    }

    [Fact] // F137 / contract "event names three segments": every checklist event constant is checklists.<noun>.<verb>
    public void F137_GivenChecklistEvents_WhenRead_ThenThreeSegments()
    {
        var values = ChecklistEventValues();
        Assert.Equal("checklists.template.created", values["TemplateCreated"]);
        Assert.Equal("checklists.template.attached", values["TemplateAttached"]);
        Assert.All(values.Values, v => Assert.Matches(@"^checklists\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    [Fact] // F137: TemplateCreated and TemplateAttached are written (referenced by the work module, not only defined in the contracts)
    public void F137_GivenWorkModule_WhenSearched_ThenTemplateCreatedAndAttachedReferenced()
    {
        var sources = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Work")).Select(File.ReadAllText).ToList();
        foreach (var name in new[] { "TemplateCreated", "TemplateAttached" })
        {
            Assert.Contains(sources, t => Regex.IsMatch(t, $@"ChecklistEvents\.{name}\b") || t.Contains($"\"checklists.template.{name["Template".Length..].ToLowerInvariant()}\"", StringComparison.Ordinal));
        }
    }

    // ============================================================================ 4. words of the round

    [Fact] // F135 / F136 / F137: the round's words are in the frontend ("Draft restored" is asserted on screen by the unit spec and the E2E)
    public void F135_GivenFrontendSources_WhenSearched_ThenRoundWordsPresent()
    {
        var all = FrontendSources().Select(File.ReadAllText).ToList();
        foreach (var words in new[]
                 {
                     "You are offline - changes will be kept here and sent when you reconnect", // F135, a form keeps the draft
                     "Too many sign-in attempts - wait a minute and try again", // F136, the throttled ACS notice
                     "required when keeping the old link for a grace period", // F137, the rotate dialog's reason
                 })
        {
            Assert.True(all.Any(t => t.Contains(words, StringComparison.Ordinal)), $"missing in the frontend: \"{words}\"");
        }

        Assert.Contains(all, t => Regex.IsMatch(t, @"['""`]You are offline\.?['""`]")); // F135, elsewhere: the plain text
    }

    [Fact] // F137: the rotate dialog's reason field is no longer marked optional (the server requires it when grace days > 0)
    public void F137_GivenRotateDialog_WhenRead_ThenReasonNotMarkedOptional()
    {
        var text = Read(Frontend, "features", "requests", "intake-admin.ts");
        var label = Regex.Match(text, @"<label for=""il-reason"">.*?</label>", RegexOptions.Singleline);
        Assert.True(label.Success, "the rotate dialog keeps the reason field il-reason");
        Assert.DoesNotContain("c.opt", label.Value, StringComparison.Ordinal);
    }

    // ============================================================================ 5. F134: opt-in, dirty.ts untouched, session storage only

    [Theory] // F134: each S2 form opts in to restore (form[wwRestore]) and its component imports RestoreForm
    [InlineData("work-orders", "wo-add.ts", "formKey")]
    [InlineData("work-orders", "wo-closeout.ts", "formKey")]
    [InlineData("work-orders", "wo-time.ts", "addKey")]
    [InlineData("requests", "detail.ts", "declineKey")]
    [InlineData("requests", "staff-add.ts", "formKey")]
    public void MOB25_GivenS2Form_WhenRead_ThenOptedInToRestore(string area, string file, string keyBinding)
    {
        var text = Read(Frontend, "features", area, file);
        var forms = Regex.Matches(text, @"<form\b[^>]*>").Select(m => m.Value).Where(t => t.Contains($"[attr.data-ww-form]=\"{keyBinding}\"", StringComparison.Ordinal)).ToList();
        Assert.True(forms.Count >= 1, $"{file}: the form bound to {keyBinding} exists");
        Assert.All(forms, t => Assert.Matches(@"\bwwRestore\b", t));
        Assert.Matches(@"\bRestoreForm\b", text);
    }

    [Fact] // F134 / OF1 lesson: shell/dirty.ts is untouched (same content as at 344590d, line endings normalised)
    public void MOB25_GivenDirtyTs_WhenHashed_ThenUnchangedSince344590d()
    {
        var text = Read(Frontend, "shell", "dirty.ts").Replace("\r\n", "\n", StringComparison.Ordinal);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        Assert.Equal("610d392b9d015c6cf75d8833887d67402716a5ce314faec51294efcf5b28bcac", hash);
    }

    [Fact] // MOB-25-AC4 / F134: drafts are session-scoped (sessionStorage); the draft store and the restore directive never use localStorage
    public void MOB25_AC4_GivenDraftSources_WhenRead_ThenNoLocalStorage()
    {
        foreach (var f in new[] { Path.Combine(Frontend, "core", "drafts.ts"), Path.Combine(Frontend, "shell", "restore-form.ts") })
        {
            Assert.DoesNotMatch(@"localStorage\s*[.\[]", File.ReadAllText(f));
        }
    }

    // ============================================================================ 6. F135: no service worker

    [Fact] // F135 / MOB-25 out of scope: no service worker and no offline sync in 1a
    public void F135_GivenFrontend_WhenSearched_ThenNoServiceWorker()
    {
        Assert.False(File.Exists(Path.Combine(FrontendRoot, "ngsw-config.json")), "no ngsw-config.json");
        Assert.DoesNotContain(FrontendSources(), f => Regex.IsMatch(File.ReadAllText(f), @"serviceWorker\s*\.\s*register|provideServiceWorker"));
        Assert.DoesNotContain("@angular/service-worker", Read(FrontendRoot, "package.json"), StringComparison.Ordinal);
    }

    // ============================================================================ 7. F138 / MOB-02-AC1: matrix pointer

    [Fact] // F138 / MOB-02-AC1: the spec's path docs/browser-support-matrix.md points at the published matrix, which names the browsers and camera scanning
    public void MOB02_AC1_GivenDocs_WhenRead_ThenPointerAndMatrixPublished()
    {
        var pointer = Path.Combine(Repo, "docs", "browser-support-matrix.md");
        Assert.True(File.Exists(pointer), "docs/browser-support-matrix.md exists (one-line pointer, F138)");
        Assert.Contains("work-orders/browser-support.md", File.ReadAllText(pointer), StringComparison.Ordinal);
        var matrix = Read(Repo, "docs", "work-orders", "browser-support.md");
        foreach (var word in new[] { "Safari", "Chrome", "Edge", "Firefox", "Android", "iOS" }) Assert.Contains(word, matrix, StringComparison.Ordinal);
        Assert.Matches(new Regex("camera|scan", RegexOptions.IgnoreCase), matrix);
    }
}
