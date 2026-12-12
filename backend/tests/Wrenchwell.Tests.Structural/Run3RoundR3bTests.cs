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
/// Run 3 round R3b structural checks (R3b contract F47-F52, R3a carry-ins, "Tests"). Source text, seed JSON, SQL and the built
/// host's endpoint metadata only, so the file compiles before the round exists.
/// 1. Events: every assignment and approval event of spec 6.2/6.3 is a constant of an *Events catalog in Wrenchwell.Modules.Work*,
///    all three segments (the two-segment qualification.warning_overridden is Identity's and stays as built).
/// 2. M036 is in the lock file; its SQL creates app.work_order_assignment and app.work_order_approval with FORCE ROW LEVEL SECURITY
///    and the state CHECKs, the pick partial unique index, the type setting column, and platform.resolve_request_resend SECURITY
///    DEFINER with EXECUTE to ww_app; additive only.
/// 3. No literal thresholds or windows in the round's code (amounts and hours are rule data); the two approval rule keys are not
///    seeded with a value (default: no threshold, no exemption).
/// 4. Notification types and templates: the new types are seeded with a template each; work_order_emergency is an emergency type;
///    work_order.clock_breached keeps its code; no new template carries comment or description text (R-8, "status words only").
/// 5. Routes (QA assumption B1-B8 of Run3/R3bQa.cs): the assignment, pick, check, approval and queue routes exist, carry an access
///    marker and are not public; the public resend route stays public.
/// 6. Push is not offered (WOM-33-AC4): the notification settings copy states email and in-app only, with a phone fallback.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.Work* in files whose name contains Assignment, Approval,
/// Overdue or WorkOrderNotice; the settings copy lives in frontend/src/app (core/strings or features/notifications).
/// </summary>
public sealed class Run3RoundR3bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static HashSet<string> EventCatalogValues()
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

        return values;
    }

    // ============================================================================ 1. events

    [Fact] // spec 6.2 / 6.3: the assignment and approval events are catalogued, three segments each
    public void WOM_GivenEventCatalogs_WhenRead_ThenR3bEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        string[] expected =
        [
            "workorders.assignment.assigned", "workorders.assignment.picked", "workorders.assignment.released", "workorders.assignment.reassigned",
            "workorders.assignment.assignee_deactivated", "workorders.approval.requested", "workorders.approval.approved", "workorders.approval.declined",
            "workorders.approval.exempted", "workorders.approval.lapsed",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal)), v => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M036

    [Fact] // contract header "Next migration: M036": registered in the lock file (hashes: MigrationLockTests)
    public void WOM_GivenLockFile_WhenRead_ThenM036Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M036_", StringComparison.Ordinal));
    }

    private static string M036Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M036_*.sql").ToList();
        Assert.True(files.Count >= 1, "M036_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F47, F49: both tables with FORCE RLS and their state CHECKs; the one-assignee CHECK; the pick partial unique index; additive only
    public void WOM_GivenM036_WhenRead_ThenTablesRlsChecksIndexAndAdditive()
    {
        var sql = M036Sql();
        foreach (var t in new[] { "work_order_assignment", "work_order_approval" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        foreach (var s in new[] { "'active'", "'released'", "'superseded'", "'pending'", "'approved'", "'declined'", "'exempt_pending'", "'exempt_approved'", "'exempt_lapsed'" })
        {
            Assert.Contains(s, sql, StringComparison.Ordinal);
        }

        Assert.Matches(@"num_nonnulls\(assignee_user_id, assignee_team_id\) = 1", sql);
        Assert.Matches(@"create unique index [a-z_]+ on app\.work_order_assignment \([^)]*work_order_id[^)]*\) where [^;]*state = 'active'", sql);
        Assert.Matches(@"alter table app\.work_order_type_setting add column (if not exists )?required_qualification_type_ids uuid\[\]", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    [Fact] // R3a carry-in: platform.resolve_request_resend(p_code text, p_email text) SECURITY DEFINER, search_path pinned, EXECUTE to ww_app only
    public void RS_GivenM036_WhenRead_ThenResendResolverDefinerAndGranted()
    {
        var sql = M036Sql();
        Assert.Matches(@"create (or replace )?function platform\.resolve_request_resend\(p_code text, p_email text\)", sql);
        Assert.Matches(@"function platform\.resolve_request_resend[^;]*security definer", sql);
        Assert.Matches(@"function platform\.resolve_request_resend[^;]*set search_path", sql);
        Assert.Matches(@"revoke (all|execute) on function platform\.resolve_request_resend\(text, ?text\) from public", sql);
        Assert.Matches(@"grant execute on function platform\.resolve_request_resend\(text, ?text\) to ww_app", sql);
    }

    // ============================================================================ 3. no literal thresholds or windows

    private static List<string> RoundFiles()
    {
        var names = new[] { "Assignment", "Approval", "Overdue", "WorkOrderNotice" };
        return [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => names.Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];
    }

    [Fact] // stack rules "no literal threshold" / F49: no time-span literal other than 0/1 and no money literal other than 0/1 in the round's code
    public void WOM_GivenRoundSources_WhenScanned_ThenNoLiteralThresholdsOrWindows()
    {
        var files = RoundFiles();
        Assert.True(files.Count >= 2, "the round's Assignment/Approval files exist under Wrenchwell.Modules.Work*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                var line = $"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                var call = lit.Parent?.Parent is ArgumentListSyntax args && args.Parent is InvocationExpressionSyntax inv ? inv.Expression.ToString() : string.Empty;
                if (Regex.IsMatch(call, @"(From|Add)(Seconds|Minutes|Hours|Days)$") && value is not (0m or 1m or -1m)) findings.Add($"{line} {call}({lit.Token.Text})");
                if (lit.Token.Value is decimal && value is not (0m or 1m)) findings.Add($"{line} money literal {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal threshold or window: " + string.Join("; ", findings));
    }

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    [Fact] // F49 / WOM-34 "Default: no thresholds": neither approval key carries a seeded value
    public void WOM34_GivenSystemSeed_WhenRead_ThenApprovalKeysHaveNoValue()
    {
        using var doc = Seed();
        var values = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray().Select(v => (Set: s.GetProperty("name").GetString(), Key: v.GetProperty("key").GetString()))).ToList();
        foreach (var key in new[] { "threshold_default_usd", "after_fact_approval_hours" })
        {
            Assert.DoesNotContain(values, v => v.Key is { } k && (k.EndsWith(key, StringComparison.Ordinal)));
        }
    }

    // ============================================================================ 4. notification types and templates

    private static readonly string[] NewTypes =
    [
        "work_order_assigned", "work_order_status_changed", "work_order_approval_needed", "work_order_overdue", "work_order_emergency",
        "work_order_after_fact_due", "request_new_for_triage", "request_held",
    ];

    [Fact] // F50 + carry-in 3: each new type seeded once with in-app and email and a template; work_order_emergency emergency; the R1b breach code kept
    public void WOM33_GivenSystemSeed_WhenRead_ThenNewTypesAndTemplatesSeeded()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToList();
        var templates = doc.RootElement.GetProperty("notification_templates").EnumerateArray().ToList();
        foreach (var code in NewTypes)
        {
            var hits = types.Where(t => t.GetProperty("code").GetString() == code).ToList();
            Assert.True(hits.Count == 1, $"{code} seeded once ({hits.Count})");
            var channels = hits[0].GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToList();
            Assert.Contains("in_app", channels);
            Assert.Contains("email", channels);
            // R4 K8-57(5): disclosed edit - R8-46 seeds push ON for assignment and emergency only
            if (code is "work_order_assigned" or "work_order_emergency") Assert.Contains("push", channels);
            else Assert.DoesNotContain("push", channels);
            Assert.True(templates.Count(t => t.GetProperty("type").GetString() == code) == 1, $"{code} has one template");
        }

        Assert.True(types.Single(t => t.GetProperty("code").GetString() == "work_order_emergency").GetProperty("emergency").GetBoolean());
        Assert.False(types.Single(t => t.GetProperty("code").GetString() == "work_order_assigned").GetProperty("emergency").GetBoolean());
        Assert.Single(types, t => t.GetProperty("code").GetString() == "work_order.clock_breached");
    }

    [Fact] // R-8 / F50 "status words only": no new template body or subject carries a comment, note or description placeholder
    public void WOM33_GivenNewTemplates_WhenRead_ThenNoCommentOrDescriptionPlaceholders()
    {
        using var doc = Seed();
        foreach (var t in doc.RootElement.GetProperty("notification_templates").EnumerateArray().Where(t => NewTypes.Contains(t.GetProperty("type").GetString())))
        {
            var text = t.GetProperty("subject").GetString() + " " + t.GetProperty("body").GetString();
            foreach (Match m in Regex.Matches(text, @"\{\{\s*([a-zA-Z_.]+)\s*\}\}"))
            {
                Assert.DoesNotMatch("(?i)comment|description|note|body|text", m.Groups[1].Value);
            }
        }
    }

    // ============================================================================ 5. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // B1-B8: the round's routes exist with an access marker and are not public; the resend route stays public
    public async Task WOM_GivenApiHost_WhenRoutesEnumerated_ThenR3bRoutesMarkedAndPrivate()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Id = @"\{id(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("POST", $@"^/api/v1/work-orders/{Id}/assignments$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/pick$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/assignments/\{{[a-zA-Z]+(:guid)?\}}/release$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/assignments/\{{[a-zA-Z]+(:guid)?\}}/reassign$"),
            ("GET", $@"^/api/v1/work-orders/{Id}/assignment-check$"),
            ("GET", @"^/api/v1/work-orders/approvals$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/approval/approve$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/approval/decline$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/approval/exempt$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        var resend = endpoints.SingleOrDefault(x => Raw(x) == "/api/v1/public/requests/status/resend");
        Assert.NotNull(resend);
        Assert.NotNull(resend!.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/work-orders", StringComparison.Ordinal) && Is(x, "DELETE"));
    }

    // ============================================================================ 6. push not offered

    [Fact] // WOM-33-AC4 / F50: the notification settings copy says email and in-app only and points to a phone call for emergencies
    public void WOM33_AC4_GivenFrontendCopy_WhenRead_ThenEmailAndInAppOnlyWithPhoneFallback()
    {
        var app = Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "src", "app");
        var files = Directory.EnumerateFiles(Path.Combine(app, "core", "strings"), "*.ts")
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "features", "notifications"), "*.ts"))
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));
        var hit = files.Select(File.ReadAllText).Any(t => Regex.IsMatch(t, @"(?i)email and in-app") && Regex.IsMatch(t, @"(?i)phone"));
        Assert.True(hit, "a settings string states that Wrenchwell sends email and in-app notices and that emergencies need a phone fallback");
    }
}
