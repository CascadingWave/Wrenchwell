using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R1b structural checks (R1b contract sections 1 to 8: WOM-06, MOB-02, MOB-08, MOB-09, PEN-13, PEN-16, PEN-31).
/// Everything is read from source text, seed JSON, SQL and docs (the Work projects are not referenced by this project), so the
/// file compiles before the round exists and fails at run time (red).
/// 1. The clock events (workorders.clock.started/paused/resumed/stopped/breached) and workorders.priority.updated are in the
///    WorkOrderEvents catalog (the R1 test already enforces three segments and uniqueness for every constant).
/// 2. No literal response target in the clock code (rule data only, "no literal targets in code", contract 1); the breach job
///    exists and is called from OrganizationJobs.RunCycleAsync (spec 10.3).
/// 3. Seeds: notification type work_order.clock_breached; record type work_order (app.work_order, trigger closed, regulated)
///    with work_order_asset and work_order_status_event following it (PEN-13, contract 5).
/// 4. M032 is registered in the lock file and adds rules.record_type.regulated and rules.retention_policy.anchor_kind/anchor_event.
/// 5. Docs: docs/work-orders/field-ownership.md (MOB-09) and docs/work-orders/browser-support.md (MOB-02-AC1).
/// 6. index.html carries a small inline feature check with no network call and no third-party script (MOB-02-AC3).
/// Assumption encoded: the seed key for the flag is "regulated" (the existing record_types entries use short keys).
/// </summary>
public sealed class Run3RoundR1bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Repo => Directory.GetParent(RepoPaths.Backend)!.FullName;

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static List<string> WorkFiles()
    {
        var dirs = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").ToList();
        Assert.True(dirs.Count > 0, "backend/src/Wrenchwell.Modules.Work exists");
        return [.. dirs.SelectMany(CsFiles)];
    }

    private static HashSet<string> WorkOrderEventValues()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in WorkFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == "WorkOrderEvents"))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        return values;
    }

    private static JsonDocument SystemSeed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    // ============================================================================ 1. events

    [Fact] // WOM-06-AC1/AC2/AC3 (contract 1): the five clock events and the priority list event are in the catalog, three segments
    public void WOM06_GivenWorkOrderEvents_WhenRead_ThenClockAndPriorityEventsPresent()
    {
        var values = WorkOrderEventValues();
        string[] expected =
        [
            "workorders.clock.started", "workorders.clock.paused", "workorders.clock.resumed", "workorders.clock.stopped", "workorders.clock.breached",
            "workorders.priority.updated",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        // the entry's two-segment spellings (clock_paused ...) are not used
        Assert.DoesNotContain(values, v => Regex.IsMatch(v, @"\.clock_(paused|resumed|stopped|started)$"));
    }

    // ============================================================================ 2. no literal targets; the job

    /// <summary>The clock code: files under Modules.Work*, Modules.Tenancy and Hosting whose file name contains "Clock".</summary>
    private static List<string> ClockFiles()
    {
        var dirs = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*")
            .Append(Path.Combine(Src, "Wrenchwell.Hosting")).Append(Path.Combine(Src, "Wrenchwell.Modules.Tenancy")).Append(Path.Combine(Src, "Wrenchwell.Modules.Tenancy.Contracts"));
        return [.. dirs.Where(Directory.Exists).SelectMany(CsFiles).Where(f => Path.GetFileName(f).Contains("Clock", StringComparison.Ordinal))];
    }

    [Fact] // WOM-06 (contract 1 "No literal targets in code"; stack rules: no literal threshold): the clock code holds none of the seeded targets and no FromMinutes/FromHours literal
    public void WOM06_GivenClockSources_WhenScanned_ThenNoLiteralTargets()
    {
        var files = ClockFiles();
        Assert.Contains(files, f => File.ReadAllText(f).Contains("class WorkOrderClockJobs", StringComparison.Ordinal)); // spec 10.3: the breach job lives in a clock source file
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            var businessCalendar = f.Contains("Tenancy", StringComparison.Ordinal); // calendar arithmetic may convert hours to minutes
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                if (value is 240m or 2880m || (value == 60m && !businessCalendar)) findings.Add($"{Path.GetFileName(f)}:{line} literal {lit.Token.Text}");
                if (lit.Parent?.Parent is ArgumentListSyntax args && args.Parent is InvocationExpressionSyntax inv
                    && (inv.Expression.ToString().EndsWith("FromMinutes", StringComparison.Ordinal) || inv.Expression.ToString().EndsWith("FromHours", StringComparison.Ordinal)
                        || inv.Expression.ToString().EndsWith("AddMinutes", StringComparison.Ordinal) || inv.Expression.ToString().EndsWith("AddHours", StringComparison.Ordinal))
                    && value is not (0m or 1m or -1m))
                {
                    findings.Add($"{Path.GetFileName(f)}:{line} {inv.Expression}({lit.Token.Text})");
                }
            }
        }

        Assert.True(findings.Count == 0, "literal target in the clock code: " + string.Join("; ", findings));
    }

    [Fact] // WOM-06 (contract 1): no seeded target value (240, 2880) appears anywhere in the Work module; targets come from app.work_order_priority_setting
    public void WOM06_GivenWorkModule_WhenScanned_ThenSeededTargetsNotInCode()
    {
        var findings = new List<string>();
        foreach (var f in WorkFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 240m or 2880m) findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
            }
        }

        Assert.True(findings.Count == 0, "seeded target literal in the Work module: " + string.Join("; ", findings));
    }

    [Fact] // WOM-06-AC3 / spec 10.3: the breach job runs on the organization cycle (OrganizationJobs.RunCycleAsync calls WorkOrderClockJobs)
    public void WOM06_AC3_GivenOrganizationJobs_WhenRead_ThenRunCycleCallsTheClockJob()
    {
        var text = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        var cycle = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "RunCycleAsync");
        Assert.Contains("WorkOrderClockJobs", cycle.ToString(), StringComparison.Ordinal);
    }

    // ============================================================================ 3. seeds

    [Fact] // WOM-06-AC3 (contract 1): the breach notice type work_order.clock_breached is registered like the existing types
    public void WOM06_AC3_GivenSystemSeed_WhenRead_ThenClockBreachedNotificationTypeRegistered()
    {
        using var doc = SystemSeed();
        var t = doc.RootElement.GetProperty("notification_types").EnumerateArray().Where(e => e.GetProperty("code").GetString() == "work_order.clock_breached").ToList();
        Assert.True(t.Count == 1, "notification type work_order.clock_breached seeded once");
        Assert.False(string.IsNullOrWhiteSpace(t[0].GetProperty("name").GetString()));
        Assert.Contains("in_app", t[0].GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
    }

    private static List<JsonElement> RecordTypes(JsonDocument doc) => [.. doc.RootElement.GetProperty("record_types").EnumerateArray()];

    [Fact] // PEN-13-AC1/AC2 (contract 5; spec 7.12): work_order registered through the record_types seed - app.work_order, trigger closed, regulated true
    public void PEN13_AC1_AC2_GivenSystemSeed_WhenRead_ThenWorkOrderTypeRegisteredRegulatedWithClosedTrigger()
    {
        using var doc = SystemSeed();
        var wo = RecordTypes(doc).Where(e => e.GetProperty("code").GetString() == "work_order").ToList();
        Assert.True(wo.Count == 1, "record type work_order seeded once");
        Assert.Equal("app.work_order", wo[0].GetProperty("table").GetString());
        Assert.Equal("closed", wo[0].GetProperty("event").GetString());
        Assert.True(wo[0].TryGetProperty("regulated", out var reg) && reg.GetBoolean(), "work_order carries regulated: true");
        Assert.False(wo[0].TryGetProperty("follows", out _), "work_order is a parent type");
        // existing types are not regulated unless they say so (default false)
        Assert.All(RecordTypes(doc).Where(e => e.GetProperty("code").GetString() is "operator" or "custody_record"),
            e => Assert.False(e.TryGetProperty("regulated", out var r) && r.GetBoolean()));
    }

    [Theory] // PEN-13 (contract 5): the children whose retention follows the order are registered as followers of work_order
    [InlineData("app.work_order_asset")]
    [InlineData("app.work_order_status_event")]
    public void PEN13_GivenSystemSeed_WhenRead_ThenWorkOrderChildrenFollowWorkOrder(string table)
    {
        using var doc = SystemSeed();
        var child = RecordTypes(doc).Where(e => e.GetProperty("table").GetString() == table).ToList();
        Assert.True(child.Count == 1, $"{table} registered once");
        Assert.Equal("work_order", child[0].GetProperty("follows").GetString());
        Assert.Equal("work_order_id", child[0].GetProperty("follows_column").GetString());
    }

    // ============================================================================ 4. M032

    [Fact] // PEN-13 / PEN-16 (contract 5 and 6): M032_RetentionRecordTypes is registered in the lock file (hashes: MigrationLockTests)
    public void PEN13_PEN16_GivenLockFile_WhenRead_ThenM032Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M032_RetentionRecordTypes", StringComparison.Ordinal));
    }

    [Fact] // PEN-13-AC2 / PEN-16 (contract 5 and 6): M032 is additive - regulated NOT NULL DEFAULT false; anchor_kind with the three kinds, default own_event; anchor_event nullable; no DROP or RENAME
    public void PEN13_PEN16_GivenM032_WhenRead_ThenAdditiveColumnsWithChecks()
    {
        var file = Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M032_*.sql").SingleOrDefault();
        Assert.True(file is not null, "M032_*.sql exists");
        var sql = Regex.Replace(File.ReadAllText(file!), @"\s+", " ").ToLowerInvariant();
        Assert.Matches(@"alter table rules\.record_type add column (if not exists )?regulated boolean not null default false", sql);
        Assert.Matches(@"alter table rules\.retention_policy add column (if not exists )?anchor_kind text not null default 'own_event'", sql);
        Assert.Matches(@"anchor_kind in \('own_event', ?'later_of', ?'linked_record_event'\)", sql);
        Assert.Matches(@"add column (if not exists )?anchor_event text", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
    }

    // ============================================================================ 5. docs

    [Fact] // MOB-09 (contract 3): docs/work-orders/field-ownership.md names every work_order field with its owner and the conflict rules
    public void MOB09_GivenFieldOwnershipDoc_WhenRead_ThenEveryWorkOrderFieldHasAnOwner()
    {
        var path = Path.Combine(Repo, "docs", "work-orders", "field-ownership.md");
        Assert.True(File.Exists(path), "docs/work-orders/field-ownership.md exists");
        var doc = File.ReadAllText(path);
        var m030 = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M030_*.sql").Single());
        var body = Regex.Match(m030, @"CREATE TABLE app\.work_order \((.*?)\r?\n\);", RegexOptions.Singleline).Groups[1].Value;
        string[] technical = ["org_id", "id", "created_at", "created_by", "updated_at", "updated_by", "row_version", "client_time", "device_id"];
        var columns = Regex.Matches(body, @"^\s*([a-z_]+) ", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Where(c => !technical.Contains(c)).ToList();
        Assert.True(columns.Count > 30, $"read the work_order columns from M030 ({columns.Count})");
        static string Camel(string s) => Regex.Replace(s, "_([a-z])", m => m.Groups[1].Value.ToUpperInvariant());
        var missing = columns.Where(c => !doc.Contains(c, StringComparison.Ordinal) && !doc.Contains(Camel(c), StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "fields without an owner row: " + string.Join(", ", missing));
        foreach (var word in new[] { "office", "technician", "system" }) Assert.Contains(word, doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("412", doc, StringComparison.Ordinal); // office-owned conflicts: row_version 412 with the server values
        Assert.Contains("correction", doc, StringComparison.OrdinalIgnoreCase); // technician-owned values change only by a logged correction
    }

    [Fact] // MOB-02-AC1 (contract 4): the browser support matrix lists browsers and minimums on iOS, Android and desktop, camera scanning per browser, the owed real-device checks, and that verification was by emulation
    public void MOB02_AC1_GivenBrowserSupportDoc_WhenRead_ThenMatrixIsComplete()
    {
        var path = Path.Combine(Repo, "docs", "work-orders", "browser-support.md");
        Assert.True(File.Exists(path), "docs/work-orders/browser-support.md exists");
        var doc = File.ReadAllText(path);
        foreach (var word in new[] { "Chrome", "Edge", "Firefox", "Safari", "iOS", "Android", "BarcodeDetector", "jsQR", "typed", "owed", "Playwright" })
        {
            Assert.Contains(word, doc, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Matches(@"(?i)iOS[^\n]*17", doc); // iOS Safari 17+
        Assert.Matches(@"(?i)emulat", doc); // verified only by emulation and the Playwright phone project (said so)
        Assert.Matches(@"(?i)label printer", doc);
    }

    // ============================================================================ 6. unsupported-browser notice

    [Fact] // MOB-02-AC3 (contract 4): index.html runs a small feature check (no network call) before the app, the notice lists the minimum versions, and no script comes from another origin.
    // Disclosed test edit (Developer, R1b): the check may be inline OR a same-origin file under frontend/public, because the deployed CSP (deploy/Caddyfile) allows no new inline script.
    public void MOB02_AC3_GivenIndexHtml_WhenRead_ThenFeatureCheckWithoutNetworkOrThirdPartyScript()
    {
        var html = File.ReadAllText(Path.Combine(Repo, "frontend", "src", "index.html"));
        var parts = Regex.Matches(html, @"<script(?![^>]*\bsrc=)[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToList();
        foreach (Match m in Regex.Matches(html, @"<script[^>]*\bsrc=[""']?([^""'\s>]+)", RegexOptions.IgnoreCase))
        {
            var src = m.Groups[1].Value;
            Assert.DoesNotMatch(@"^(https?:)?//", src); // same origin only
            var file = Path.Combine(Repo, "frontend", "public", src.TrimStart('/'));
            Assert.True(File.Exists(file), $"the referenced check {src} exists under frontend/public");
            parts.Add(File.ReadAllText(file));
        }
        Assert.True(parts.Count >= 1, "a feature check runs from index.html");
        var check = string.Join(Environment.NewLine, parts);
        Assert.Matches(@"structuredClone|CSS\.supports|:has", check);
        Assert.DoesNotMatch(@"fetch\(|XMLHttpRequest|sendBeacon|WebSocket|EventSource|import\(", check);
        Assert.Matches(@"(?i)(chrome|safari|firefox|edge)[^<]{0,40}\d+", html + check); // the notice names minimum versions
        Assert.True(check.Length < 4000, $"the check stays small ({check.Length} characters)");
    }

    // ============================================================================ 7. operator role scope

    [Fact] // PEN-31-AC4 (contract 7): the role service refuses administer or export for the Operator and Driver role with code role_scope_operator
    public void PEN31_AC4_GivenIdentitySources_WhenScanned_ThenRoleScopeOperatorCodeExists()
    {
        var identity = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Identity")).Concat(CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Identity.Contracts")));
        Assert.Contains(identity, f => File.ReadAllText(f).Contains("\"role_scope_operator\"", StringComparison.Ordinal));
    }
}
