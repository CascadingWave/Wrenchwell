using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R5b structural checks (R5b contract F76-F82, "Tests": events three segments; no delete route for comments; email
/// templates for internal comments carry no body placeholder; no literal 15/10/30 in code). Source text, seed JSON, SQL and the
/// built host's endpoint metadata only, so the file compiles before the round exists.
/// 1. Events: comments.comment.{posted, edited, visibility_changed, hidden, unhidden, mention_notified} are constants of an *Events
///    catalog in Wrenchwell.Modules.Work*; every comments.* constant has three segments.
/// 2. Routes: the contract's routes exist once with an access marker and are not public; no DELETE route containing "comments".
/// 3. Notifications: the five comment types are seeded with templates; the templates of comment_mentioned, comment_requester_reply and
///    comment_safety carry no placeholder that could hold comment text (body, text, comment, excerpt, preview, message, snippet).
/// 4. Rule data: comments.edit_window_minutes 15, comments.digest_window_minutes 10, comments.mention_rate_per_hour 30 are seeded; the
///    round's comment sources hold no literal 15, 10 or 30 outside const fields and attributes.
/// 5. Migration: the migration that creates app.comment_revision (M040 unless R5a used more) is in the lock file; it creates
///    app.comment_revision, app.comment_mention and app.comment_attachment with FORCE ROW LEVEL SECURITY, grants no UPDATE or DELETE on
///    comment_revision, and drops or renames nothing.
/// 6. Retention: comment_attachment, comment_revision and comment_mention are registered record types following comment.
/// 7. Copy and keys: the sealed-record sentence and the generic mention refusal are in the sources; the thread form key "cmt-thread"
///    is a constant.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.* in files whose name contains "Comment" or "Mention".
/// </summary>
public sealed class Run3RoundR5bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Frontend => Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "src", "app");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    // ============================================================================ 1. events

    private static readonly string[] ContractEvents =
    [
        "comments.comment.posted", "comments.comment.edited", "comments.comment.visibility_changed", "comments.comment.hidden",
        "comments.comment.unhidden", "comments.comment.mention_notified",
    ];

    [Fact] // spec 5 / contract "events three segments": every comment event is catalogued; every comments.* constant has three segments
    public void WOM59_GivenEventCatalogs_WhenRead_ThenCommentEventsPresentAndThreeSegments()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText.EndsWith("Events", StringComparison.Ordinal)))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("comments.", StringComparison.Ordinal)), v => Assert.Matches(@"^comments\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // F76/F77 and WOM-59-AC2 "no endpoint can delete it": the comment routes exist once, carry an access marker, are not public; no DELETE route mentions comments
    public async Task WOM59_GivenApiHost_WhenRoutesEnumerated_ThenCommentRoutesMarkedAndNoDelete()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string G = @"\{[a-zA-Z]+(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("GET", $"^/api/v1/requests/{G}/comments$"), ("POST", $"^/api/v1/requests/{G}/comments$"),
            ("GET", $"^/api/v1/work-orders/{G}/comments$"), ("POST", $"^/api/v1/work-orders/{G}/comments$"),
            ("PUT", $"^/api/v1/comments/{G}$"), ("POST", $"^/api/v1/comments/{G}/visibility$"), ("POST", $"^/api/v1/comments/{G}/hide$"),
            ("POST", $"^/api/v1/comments/{G}/unhide$"), ("GET", $"^/api/v1/comments/{G}/revisions$"), ("GET", "^/api/v1/comments/mention-candidates$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        Assert.DoesNotContain(endpoints, x => Raw(x).Contains("comment", StringComparison.OrdinalIgnoreCase) && Is(x, "DELETE"));
    }

    // ============================================================================ 3. notification types and templates

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static readonly string[] CommentTypes = ["comment_mentioned", "comment_on_assigned", "comment_requester_visible", "comment_requester_reply", "comment_safety"];

    private static readonly Regex TextPlaceholder = new(@"\{\{\s*[a-z_]*(body|text|comment|excerpt|preview|message|snippet)[a-z_]*\s*\}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact] // F79 / R-8: the five comment notification types are seeded with templates; the internal-capable link-only types carry no text placeholder in subject or body
    public void WOM58_GivenSystemSeed_WhenTemplatesRead_ThenCommentTypesSeededAndLinkOnly()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("notification_types").EnumerateArray().Select(t => t.GetProperty("code").GetString()).ToHashSet();
        var templates = doc.RootElement.GetProperty("notification_templates").EnumerateArray().ToList();
        foreach (var code in CommentTypes)
        {
            Assert.True(types.Contains(code), $"notification type {code} seeded");
            Assert.Contains(templates, t => t.GetProperty("type").GetString() == code);
        }

        foreach (var t in templates.Where(t => t.GetProperty("type").GetString() is "comment_mentioned" or "comment_requester_reply" or "comment_safety"))
        {
            foreach (var part in new[] { "subject", "body" })
            {
                var text = t.TryGetProperty(part, out var v) ? v.GetString() ?? string.Empty : string.Empty;
                Assert.False(TextPlaceholder.IsMatch(text), $"{t.GetProperty("type").GetString()} {part} carries a comment-text placeholder: {text}");
            }
        }
    }

    // ============================================================================ 4. rule data and no literal 15/10/30

    [Theory] // F76/F79: the edit window, the digest window and the mention rate are platform rule data
    [InlineData("comments.edit_window_minutes", 15)]
    [InlineData("comments.digest_window_minutes", 10)]
    [InlineData("comments.mention_rate_per_hour", 30)]
    public void WOM59_GivenSystemSeed_WhenRuleValuesRead_ThenCommentRulesSeeded(string key, int number)
    {
        using var doc = Seed();
        var values = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray())
            .Where(v => v.GetProperty("key").GetString() == key).ToList();
        var value = Assert.Single(values);
        Assert.Equal(number, value.GetProperty("number").GetDecimal());
    }

    private static List<string> CommentSources() =>
        [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles)
            .Where(f => Path.GetFileName(f).Contains("Comment", StringComparison.Ordinal) || Path.GetFileName(f).Contains("Mention", StringComparison.Ordinal))];

    [Fact] // contract "no literal 15/10/30 in code": the comment sources read the windows and the rate from rule data (const fields and attributes excepted)
    public void WOM59_GivenCommentSources_WhenScanned_ThenNoLiteralWindowsOrRate()
    {
        var files = CommentSources();
        Assert.True(files.Count >= 1, "the comment sources exist under Wrenchwell.Modules.*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 15m or 10m or 30m) findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal window or rate: " + string.Join("; ", findings));
    }

    // ============================================================================ 5. migration

    private static (string Name, string Sql) RoundMigration()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var file = Directory.EnumerateFiles(dir, "M*.sql").FirstOrDefault(f => Regex.IsMatch(File.ReadAllText(f), @"(?i)create table (if not exists )?app\.comment_revision\b"));
        Assert.True(file is not null, "a migration creates app.comment_revision");
        var text = Regex.Replace(File.ReadAllText(file!), @"--[^\n]*", string.Empty);
        return (Path.GetFileName(file!)[..4], Regex.Replace(text, @"\s+", " ").ToLowerInvariant());
    }

    [Fact] // contract header "Next migration": the round's migration is in the lock file (hashes: MigrationLockTests) and comes after M039
    public void WOM57_GivenLockFile_WhenRead_ThenRoundMigrationRegistered()
    {
        var (name, _) = RoundMigration();
        Assert.True(int.Parse(name[1..], System.Globalization.CultureInfo.InvariantCulture) >= 40, $"{name} comes after R5a's M039");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains($".{name}_", StringComparison.Ordinal));
    }

    [Fact] // spec 3 / 3.2 item 7: comment_revision, comment_mention, comment_attachment with FORCE RLS; comment_revision append-only (no UPDATE or DELETE grant); unique (comment_id, user_id) on mentions; additive only
    public void WOM59_GivenRoundMigration_WhenRead_ThenChildTablesRlsAndAppendOnlyRevisions()
    {
        var (_, sql) = RoundMigration();
        foreach (var t in new[] { "comment_revision", "comment_mention", "comment_attachment" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        var grant = Regex.Match(sql, @"grant ([a-z, ]+) on app\.comment_revision to ww_app").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(grant), "comment_revision is granted to ww_app");
        Assert.DoesNotContain("update", grant, StringComparison.Ordinal);
        Assert.DoesNotContain("delete", grant, StringComparison.Ordinal);
        Assert.Matches(@"create unique index [a-z_]+ on app\.comment_mention \([^)]*comment_id[^)]*user_id[^)]*\)", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column|constraint)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"alter table app\.comment (alter|drop|rename)", sql);
    }

    // ============================================================================ 6. retention

    [Fact] // F82 / PEN-13: comment_attachment, comment_revision and comment_mention are registered record types following comment (system-seed record_types, the shared registration call)
    public void PEN13_GivenSystemSeed_WhenRecordTypesRead_ThenCommentChildrenFollowComment()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        Assert.Contains(types, t => t.GetProperty("code").GetString() == "comment" && t.GetProperty("table").GetString() == "app.comment");
        foreach (var table in new[] { "app.comment_attachment", "app.comment_revision", "app.comment_mention" })
        {
            var row = types.SingleOrDefault(t => t.GetProperty("table").GetString() == table);
            Assert.True(row.ValueKind == JsonValueKind.Object, $"{table} is a registered record type");
            Assert.Equal("comment", row.TryGetProperty("follows", out var f) ? f.GetString() : null);
        }
    }

    // ============================================================================ 7. copy and keys

    private static IEnumerable<string> FrontendFiles(string pattern) =>
        Directory.EnumerateFiles(Frontend, pattern, SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    [Fact] // F80 / F77: the sealed-record sentence is in the frontend; the generic mention refusal is in the backend; "cmt-thread" is a form-key constant
    public void WOM64_GivenSources_WhenSearched_ThenSealedSentenceGenericRefusalAndFormKey()
    {
        var front = FrontendFiles("*.ts").Concat(FrontendFiles("*.html")).Select(File.ReadAllText).ToList();
        Assert.Contains(front, t => t.Contains("Comments do not change the record. To correct it, add an addendum.", StringComparison.Ordinal));
        Assert.Contains(front, t => Regex.IsMatch(t, @"export const [A-Z_]+ = 'cmt-thread'"));
        var back = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles).Select(File.ReadAllText).ToList();
        Assert.Contains(back, t => t.Contains("One or more people you mentioned cannot be notified about this record", StringComparison.Ordinal));
    }
}
