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
/// Run 3 round R3a structural checks (R3a contract F39-F46, "API additions", "Tests"). Source text, seed JSON, SQL and the built
/// host's endpoint metadata only, so the file compiles before the round exists.
/// 1. Events: RequestEvents holds every T-row event the round builds plus requests.request.status_notified,
///    requests.contactmail.sent / failed and requests.request.safety_flagged (WRQ-09-AC1 text); comments.comment.posted is in a
///    CommentEvents catalog (not RequestEvents: the R2a check requires every RequestEvents value to start with "requests.").
///    All three segments.
/// 2. M035 is in the lock file; its SQL creates app.comment, app.contact_mail_outbox and app.work_order_attachment with FORCE
///    ROW LEVEL SECURITY, the comment CHECKs (subject_type, visibility, author_kind, body 1..4000), widens the audit actor_kind
///    with 'contact' and source with 'public' keeping the old values, relaxes audit_event.actor_id NOT NULL, puts the retention
///    guard trigger (rules.tg_guard_retention_delete) on app.work_request; no DROP TABLE/COLUMN, RENAME or DELETE FROM.
/// 3. No literal windows or thresholds in the round's request code (duplicate window 30, score 0.3, mail attempts and backoff,
///    spam days, safety minutes): rule data only, and the four new rule keys are seeded.
/// 4. Routes: the public reply/withdraw/resend routes exist and are .Public(); every staff action route exists, needs a
///    permission and is not public; no DELETE route under /api/v1/requests.
/// Assumptions: the round's request code lives under Wrenchwell.Modules.Work* in files whose name contains Request, Intake,
/// Duplicate, ContactMail, Comment, Safety or Conversion.
/// </summary>
public sealed class Run3RoundR3aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static HashSet<string> CatalogValues(string className, string? srcDir = null)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        var files = srcDir is null ? Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles) : CsFiles(srcDir);
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == className))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        return values;
    }

    // ============================================================================ 1. events

    [Fact] // contract "Events": every T-row event built in R3a, status_notified, contactmail.sent/failed, safety_flagged; three segments
    public void WRQ_GivenRequestEvents_WhenRead_ThenR3aEventsPresentAndThreeSegments()
    {
        var values = CatalogValues("RequestEvents");
        string[] expected =
        [
            "requests.request.released", "requests.request.spam_marked", "requests.request.review_started", "requests.request.info_requested",
            "requests.request.info_provided", "requests.request.declined", "requests.request.decline_proposed", "requests.request.decline_confirmed",
            "requests.request.decline_rejected", "requests.request.converted", "requests.request.merged", "requests.request.unmerged",
            "requests.request.spam_restored", "requests.request.withdrawn", "requests.request.reopened", "requests.request.safety_acknowledged",
            "requests.request.safety_escalated", "requests.request.safety_unflagged", "requests.request.purged",
            "requests.request.status_notified", "requests.contactmail.sent", "requests.contactmail.failed", "requests.request.safety_flagged",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values, v => Assert.Matches(@"^requests\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    [Fact] // F39: comments.comment.posted in a CommentEvents catalog, three segments under comments.
    public void WRQ06_F39_GivenCommentEvents_WhenRead_ThenPostedPresent()
    {
        var values = CatalogValues("CommentEvents");
        Assert.Contains("comments.comment.posted", values);
        Assert.All(values, v => Assert.Matches(@"^comments\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M035

    [Fact] // contract header "Next migration: M035": registered in the lock file (hashes: MigrationLockTests)
    public void WRQ_GivenLockFile_WhenRead_ThenM035Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M035_", StringComparison.Ordinal));
    }

    private static string M035Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M035_*.sql").ToList();
        Assert.True(files.Count >= 1, "M035_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F39, F40, F41: the three new tables, FORCE RLS on each, the comment CHECKs; additive only
    public void WRQ_GivenM035_WhenRead_ThenTablesRlsChecksAndAdditive()
    {
        var sql = M035Sql();
        foreach (var t in new[] { "comment", "contact_mail_outbox", "work_order_attachment" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        foreach (var v in new[] { "'request'", "'work_order'", "'internal'", "'requester'", "'user'", "'contact'" }) Assert.Contains(v, sql, StringComparison.Ordinal);
        Assert.Matches(@"between 1 and 4000", sql);
        Assert.Contains("origin_comment_id", sql, StringComparison.Ordinal);
        foreach (var k in new[] { "'confirm'", "'status_link'", "'notice'", "'info_requested'", "'resend'" }) Assert.Contains(k, sql, StringComparison.Ordinal);
        foreach (var c in new[] { "attempts", "next_attempt_at", "sent_at", "failed_at", "last_error_class" }) Assert.Contains(c, sql, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    [Fact] // F46 / SF-20: the audit actor_kind CHECK gains 'contact' and the source CHECK 'public', both keeping every earlier value; actor_id may be NULL
    public void SF20_GivenM035_WhenRead_ThenAuditChecksWidenedAdditively()
    {
        var sql = M035Sql();
        Assert.Matches(@"alter table audit\.audit_event[^;]*'contact'", sql);
        Assert.Matches(@"alter table audit\.audit_event[^;]*'public'", sql);
        foreach (var kept in new[] { "'service_account'", "'system_job'", "'operator'", "'ai'", "'import_batch'", "'migration'", "'job'" }) Assert.Contains(kept, sql, StringComparison.Ordinal);
        Assert.Matches(@"alter table audit\.audit_event alter column actor_id drop not null", sql);
    }

    [Fact] // F44: the request table and its followers move from the reject-delete trigger to the retention delete guard (purge only)
    public void WRQ07_F44_GivenM035_WhenRead_ThenRetentionGuardOnRequestTables()
    {
        var sql = M035Sql();
        foreach (var t in new[] { "work_request", "request_contact", "request_status_history", "comment", "contact_mail_outbox" })
        {
            Assert.Matches($@"before delete on app\.{t} for each row execute function rules\.tg_guard_retention_delete\(\)", sql);
        }
    }

    // ============================================================================ 3. no literal windows / thresholds

    private static List<string> RoundFiles()
    {
        var names = new[] { "Request", "Intake", "Duplicate", "ContactMail", "Comment", "Safety", "Conversion" };
        return [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => names.Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];
    }

    [Fact] // stack rules "no literal threshold" / F40, F42, F43, F44: no literal 30, 0.3 or time-span literal in the round's request code
    public void WRQ_GivenRoundSources_WhenScanned_ThenNoLiteralWindowsOrThresholds()
    {
        var findings = new List<string>();
        foreach (var f in RoundFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                var line = $"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                var call = lit.Parent?.Parent is ArgumentListSyntax args && args.Parent is InvocationExpressionSyntax inv ? inv.Expression.ToString() : string.Empty;
                if (Regex.IsMatch(call, @"(From|Add)(Seconds|Minutes|Hours|Days)$") && value is not (0m or 1m or -1m)) findings.Add($"{line} {call}({lit.Token.Text})");
                // R2a's IntakeLinkService.MaxGraceDays = 30 (spec 5.3 L4 "max 30 days", a fixed product limit) predates this round
                var isGraceConst = lit.Ancestors().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText.Contains("Grace", StringComparison.Ordinal));
                if (value is 30m or 0.3m && !isGraceConst) findings.Add($"{line} literal {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal window or threshold: " + string.Join("; ", findings));
    }

    [Fact] // F40, F42: the new rule keys are seeded once each with their defaults (spam days and safety minutes exist since R2a)
    public void WRQ_GivenSystemSeed_WhenRead_ThenR3aRuleKeysSeeded()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var values = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray().Select(v => (Set: s.GetProperty("name").GetString(), Value: v))).ToList();
        foreach (var (key, number) in new (string, decimal)[]
        {
            ("requests.duplicate_window_days", 30m), ("requests.duplicate_min_score", 0.3m),
            ("requests.contact_mail_max_attempts", 5m), ("requests.contact_mail_backoff_minutes", 5m),
            ("requests.spam_retention_days", 30m), ("requests.safety_ack_minutes", 30m),
        })
        {
            var hits = values.Where(p => p.Value.GetProperty("key").GetString() is { } k && (k == key || $"{p.Set}.{k}" == key)).ToList();
            Assert.True(hits.Count == 1, $"{key} seeded once ({hits.Count})");
            Assert.Equal(number, hits[0].Value.GetProperty("number").GetDecimal());
        }
    }

    // ============================================================================ 4. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    private static readonly string[] StaffActions =
    [
        "start-review", "ask", "decline", "propose-decline", "confirm-decline", "reject-decline", "merge", "unmerge", "spam", "restore",
        "withdraw", "reopen", "ack-safety", "unflag-safety", "release", "discard", "convert", "comments",
    ];

    [Fact] // F45 + contract "API additions": public reply/withdraw/resend are .Public(); every staff action exists, carries a permission and is not public; GET duplicates exists; no DELETE under /requests
    public async Task WRQ_GivenApiHost_WhenRoutesEnumerated_ThenPublicAndStaffRoutesAsContracted()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool IsPost(RouteEndpoint e) => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("POST") ?? false;

        foreach (var route in new[] { "/api/v1/public/requests/status/reply", "/api/v1/public/requests/status/withdraw", "/api/v1/public/requests/status/resend" })
        {
            var e = endpoints.SingleOrDefault(x => Raw(x) == route);
            Assert.True(e is not null, $"{route} exists");
            Assert.True(IsPost(e!), $"{route} is POST");
            Assert.NotNull(e!.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        }

        foreach (var action in StaffActions)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), $@"^/api/v1/requests/\{{id(:guid)?\}}/{Regex.Escape(action)}$") && IsPost(x)).ToList();
            Assert.True(e.Count == 1, $"POST /api/v1/requests/{{id}}/{action} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{action} carries an access marker");
        }

        Assert.Contains(endpoints, x => Regex.IsMatch(Raw(x), @"^/api/v1/requests/\{id(:guid)?\}/duplicates$"));
        Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/requests", StringComparison.Ordinal)
            && (x.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("DELETE") ?? false));
    }
}
