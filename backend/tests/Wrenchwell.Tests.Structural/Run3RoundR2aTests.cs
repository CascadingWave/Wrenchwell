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
/// Run 3 round R2a structural checks (R2a contract sections 1 to 5: WRQ-01, 02, 03, 04, 12, MOB-03; PEN-13 request half).
/// Source text, seed JSON, SQL and the built host's endpoint metadata only, so the file compiles before the round exists.
/// 1. Every /api/v1/public/* endpoint carries the PublicEndpoint marker (the exact public list is in EndpointMetadataTests).
/// 2. RequestEvents (Modules.Work*) holds the R2a events, three segments requests.&lt;entity&gt;.&lt;transition&gt;, unique.
/// 3. No literal intake limit or duration in the request/intake code and RequestLimits.cs (rule data requests.intake only);
///    no seat or licence check in the request path (WRQ-01-AC2, decision P2).
/// 4. Seeds: rule set requests.intake with the spec section 6 keys and defaults and a "to confirm" citation; record types for
///    app.work_request (not regulated) with request_contact, request_attachment and request_status_history following it.
/// 5. M033 is in the lock file; its SQL (M033 plus an optional M034) creates the six tables, the status CHECK over all eleven
///    states, the source CHECK, widens file_object.scan_status with pending_scan, and adds platform.resolve_intake_link as
///    SECURITY DEFINER with a fixed search_path.
/// 6. IMalwareScanner (Modules.Files.Contracts) with IsConfigured and ScanAsync; the hold switch Files:AnonymousScanner is not
///    in any deploy default.
/// 7. Public pages (frontend features/requests) load no external URL, script or font (MOB-03-AC4, WRQ-02 test notes); the
///    deployed headers send frame-ancestors 'none' (F23).
/// 8. The CO-B restore-form radio fix: set() no longer dispatches "change" on every radio of a group.
/// Assumptions encoded: request code lives in files under Wrenchwell.Modules.Work* whose name contains "Request" or "Intake";
/// the frontend request feature lives under frontend/src/app/features/requests; status codes are snake_case (RequestQa).
/// </summary>
public sealed class Run3RoundR2aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Repo => Directory.GetParent(RepoPaths.Backend)!.FullName;

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static List<string> RequestFiles()
    {
        var files = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => Path.GetFileName(f).Contains("Request", StringComparison.Ordinal) || Path.GetFileName(f).Contains("Intake", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count > 0, "request/intake source files exist under Wrenchwell.Modules.Work*");
        return files;
    }

    private static JsonDocument SystemSeed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    // ============================================================================ 1. public routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // F23 / contract 3: every /api/v1/public/* endpoint is .Public() (and the six R2a routes exist); none needs a permission
    public async Task WRQ02_GivenApiHost_WhenPublicRoutesEnumerated_ThenAllCarryPublicMarker()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/public/", StringComparison.Ordinal)).ToList();
        Assert.True(endpoints.Count >= 6, $"the R2a public routes exist ({endpoints.Count})");
        Assert.All(endpoints, e => Assert.NotNull(e.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>()));
        Assert.All(endpoints, e => Assert.Null(e.Metadata.GetMetadata<Wrenchwell.Modules.Access.Contracts.RequirePermissionAttribute>()));
    }

    // ============================================================================ 2. events

    private static HashSet<string> RequestEventValues()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == "RequestEvents"))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        return values;
    }

    [Fact] // contract 3 "Events" / UI Standard 11: RequestEvents holds the R2a events, every constant three segments under requests., no duplicates
    public void WRQ_GivenRequestEvents_WhenRead_ThenR2aEventsPresentAndThreeSegments()
    {
        var values = RequestEventValues();
        Assert.True(values.Count > 0, "a RequestEvents catalog exists under Wrenchwell.Modules.Work*");
        string[] expected =
        [
            "requests.request.submitted", "requests.request.confirmed", "requests.request.held", "requests.request.expired",
            "requests.intakelink.created", "requests.intakelink.enabled", "requests.intakelink.disabled", "requests.intakelink.rotated",
            "requests.intakelink.expiry_extended", "requests.intakelink.expired", "requests.intakelink.reviewers_updated", "requests.intakelink.qr_printed",
            "requests.attachment.added",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values, v => Assert.Matches(@"^requests\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 3. no literal limits; no seat check

    [Fact] // F24 / spec 6 (rules as data; stack rules "no literal threshold"): the request/intake code and RequestLimits.cs hold no literal duration and no literal count threshold
    public void WRQ12_GivenRequestAndLimitSources_WhenScanned_ThenNoLiteralIntakeLimits()
    {
        var files = RequestFiles().Append(Path.Combine(Src, "Wrenchwell.Api", "Infrastructure", "RequestLimits.cs")).ToList();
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
                if (value is 48m or 10485760m or 26214400m) findings.Add($"{line} literal {lit.Token.Text}");
                if (lit.Parent is BinaryExpressionSyntax bin && bin.Kind() is SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
                    && value > 1m && !Regex.IsMatch(bin.ToString(), @"\.Length\b|Length\s*[<>]") && f.Contains("Modules.Work", StringComparison.Ordinal))
                {
                    findings.Add($"{line} comparison {bin}");
                }
            }
        }

        Assert.True(findings.Count == 0, "literal limit in the request/intake code: " + string.Join("; ", findings));
    }

    [Fact] // WRQ-01-AC2 (decision P2): no seat or licence check anywhere in the request path
    public void WRQ01_AC2_GivenRequestSources_WhenScanned_ThenNoSeatOrLicenceCheck()
    {
        var hits = RequestFiles().Where(f => Regex.IsMatch(File.ReadAllText(f), @"(?i)\bseat|licen[cs]e")).Select(Path.GetFileName).ToList();
        Assert.Empty(hits);
    }

    // ============================================================================ 4. seeds

    [Fact] // spec 6 / F24: rule set requests.intake is seeded with the section 6 keys and defaults, citation "to confirm"
    public void WRQ12_GivenSystemSeed_WhenRead_ThenRequestsIntakeRuleSetWithDefaults()
    {
        using var doc = SystemSeed();
        var sets = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == "requests.intake").ToList();
        Assert.True(sets.Count == 1, "rule set requests.intake seeded once");
        Assert.Contains("to confirm", sets[0].GetProperty("citation").GetString() ?? string.Empty, StringComparison.Ordinal);
        var values = sets[0].GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v.TryGetProperty("number", out var n) ? n.GetDecimal() : (decimal?)null);
        var expected = new Dictionary<string, decimal>
        {
            ["intake.per_ip_per_hour"] = 10, ["intake.per_link_per_hour"] = 60, ["intake.per_contact_per_day"] = 5,
            ["intake.safety_bypass_per_link_per_hour"] = 5, ["intake.safety_bypass_per_contact_per_day"] = 2,
            ["intake.form_token_minutes"] = 30, ["intake.min_fill_seconds"] = 4, ["intake.confirm_link_hours"] = 48,
            ["intake.unconfirmed_expiry_days"] = 7, ["intake.status_lookups_per_hour_per_ip"] = 10,
            ["intake.max_photos"] = 5, ["intake.max_photo_mb"] = 10, ["intake.max_request_mb"] = 25,
        };
        foreach (var (k, v) in expected)
        {
            Assert.True(values.TryGetValue(k, out var got), $"{k} seeded");
            Assert.Equal(v, got);
        }
    }

    [Fact] // PEN-13-AC1 / F30: app.work_request registered through record_types (not regulated); request_contact, request_attachment, request_status_history follow it
    public void PEN13_AC1_GivenSystemSeed_WhenRead_ThenRequestTypeAndFollowers()
    {
        using var doc = SystemSeed();
        var types = doc.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        var request = types.Where(e => e.GetProperty("table").GetString() == "app.work_request").ToList();
        Assert.True(request.Count == 1, "app.work_request registered once");
        Assert.False(request[0].TryGetProperty("regulated", out var reg) && reg.GetBoolean(), "requests are not regulated");
        Assert.False(request[0].TryGetProperty("follows", out _), "the request is a parent type");
        var code = request[0].GetProperty("code").GetString();
        foreach (var table in new[] { "app.request_contact", "app.request_attachment", "app.request_status_history" })
        {
            var child = types.Where(e => e.GetProperty("table").GetString() == table).ToList();
            Assert.True(child.Count == 1, $"{table} registered once");
            Assert.Equal(code, child[0].GetProperty("follows").GetString());
        }
    }

    // ============================================================================ 5. migrations

    [Fact] // contract 2: M033 is registered in the lock file (hashes: MigrationLockTests)
    public void WRQ_GivenLockFile_WhenRead_ThenM033Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M033_", StringComparison.Ordinal));
    }

    private static string R2aSql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M033_*.sql").Concat(Directory.EnumerateFiles(dir, "M034_*.sql")).ToList();
        Assert.True(files.Count >= 1, "M033_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // contract 2: the six tables; the status CHECK over all eleven spec 4.4 states; the source CHECK; file_object.scan_status widened with pending_scan; no DROP TABLE/COLUMN or RENAME
    public void WRQ_GivenM033_WhenRead_ThenTablesChecksAndAdditive()
    {
        var sql = R2aSql();
        foreach (var t in new[] { "work_request", "request_contact", "request_attachment", "request_status_history", "intake_link", "intake_reviewer" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
        }

        foreach (var s in new[] { "awaiting_confirmation", "held", "new", "in_review", "needs_information", "pending_second_review", "converted", "declined", "duplicate", "spam", "withdrawn" })
        {
            Assert.Contains($"'{s}'", sql, StringComparison.Ordinal);
        }

        foreach (var s in new[] { "signed_in", "staff_entered", "link", "qr" }) Assert.Contains($"'{s}'", sql, StringComparison.Ordinal);
        Assert.Matches(@"file_object.*scan_status.*'pending_scan'", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.Matches(@"submission_token_hash", sql);
        Assert.Matches(@"unique ?\(org_id, ?reference_code\)", sql);
    }

    [Fact] // F21: platform.resolve_intake_link(p_hash bytea) is SECURITY DEFINER with search_path pinned, EXECUTE revoked from PUBLIC and granted to ww_app only
    public void WRQ02_F21_GivenM033_WhenRead_ThenResolveFunctionIsPinnedSecurityDefiner()
    {
        var sql = R2aSql();
        Assert.Matches(@"create (or replace )?function platform\.resolve_intake_link\(p_hash bytea\)", sql);
        Assert.Matches(@"security definer", sql);
        Assert.Matches(@"set search_path = pg_catalog, ?app", sql);
        Assert.Matches(@"revoke (all|execute) on function platform\.resolve_intake_link\(bytea\) from public", sql);
        Assert.Matches(@"grant execute on function platform\.resolve_intake_link\(bytea\) to ww_app", sql);
    }

    // ============================================================================ 6. scanner hook

    [Fact] // F26: IMalwareScanner in Modules.Files.Contracts with IsConfigured and ScanAsync; default NoScannerConfigured; HoldingScanner exists
    public void WRQ03_GivenFilesContracts_WhenRead_ThenScannerHookWithFailClosedDefault()
    {
        var contracts = string.Join("\n", CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Files.Contracts")).Select(File.ReadAllText));
        Assert.Matches(@"interface IMalwareScanner\b", contracts);
        Assert.Matches(@"bool IsConfigured\b", contracts);
        Assert.Matches(@"Task<ScanVerdict> ScanAsync\(", contracts);
        var all = string.Join("\n", Directory.EnumerateDirectories(Src, "Wrenchwell.*").SelectMany(CsFiles).Select(File.ReadAllText));
        Assert.Matches(@"class NoScannerConfigured\b", all);
        Assert.Matches(@"class HoldingScanner\b", all);
    }

    [Fact] // F26: Files:AnonymousScanner=hold is test/dev only: no deploy default, compose file or appsettings sets it
    public void WRQ03_GivenDeployDefaults_WhenScanned_ThenHoldScannerSwitchAbsent()
    {
        var deploy = Path.Combine(Repo, "deploy");
        var files = Directory.Exists(deploy) ? Directory.EnumerateFiles(deploy, "*", SearchOption.AllDirectories).ToList() : [];
        files.AddRange(Directory.EnumerateFiles(Src, "appsettings*.json", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)));
        var hits = files.Where(f => File.ReadAllText(f).Contains("AnonymousScanner", StringComparison.Ordinal)).Select(f => Path.GetRelativePath(Repo, f)).ToList();
        Assert.Empty(hits);
    }

    // ============================================================================ 7. public pages: no third party; frame-ancestors

    [Fact] // MOB-03-AC4 / WRQ-02 test notes / 2.6: the request feature (public pages included) references no external URL, script, stylesheet or font
    public void MOB03_AC4_GivenRequestFeatureSources_WhenScanned_ThenNoExternalHost()
    {
        var dir = Path.Combine(Repo, "frontend", "src", "app", "features", "requests");
        Assert.True(Directory.Exists(dir), "frontend/src/app/features/requests exists");
        var findings = new List<string>();
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal) || f.EndsWith(".css", StringComparison.Ordinal) || f.EndsWith(".scss", StringComparison.Ordinal)))
        {
            if (f.EndsWith(".spec.ts", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"(https?:)?//[a-z0-9.-]+\.[a-z]{2,}[^\s'""`)]*", RegexOptions.IgnoreCase))
            {
                if (m.Value.Contains("www.w3.org", StringComparison.Ordinal)) continue; // SVG namespace, not a request
                findings.Add($"{Path.GetFileName(f)}: {m.Value}");
            }

            if (Regex.IsMatch(text, @"<script\b|@import\s+url\(|fonts\.(googleapis|gstatic)", RegexOptions.IgnoreCase)) findings.Add($"{Path.GetFileName(f)}: script/import/font");
        }

        Assert.True(findings.Count == 0, "external references in the request feature: " + string.Join("; ", findings));
    }

    [Fact] // F23: the deployed security headers (applied to every route, /r/* included) send frame-ancestors 'none'
    public void WRQ02_F23_GivenDeployHeaders_WhenRead_ThenFrameAncestorsNone()
    {
        var caddy = File.ReadAllText(Path.Combine(Repo, "deploy", "Caddyfile"));
        Assert.Contains("frame-ancestors 'none'", caddy, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?s)handle[^{]*/r/\*[^}]*header\s+-Content-Security-Policy", caddy); // no route-specific removal for /r/*
    }

    // ============================================================================ 8. CO-B restore-form radio fix

    [Fact] // contract 4 (CO-B): restore-form.ts set() no longer dispatches "change" unconditionally (only on the radio that ends checked)
    public void COB_GivenRestoreForm_WhenRead_ThenChangeNotDispatchedOnEveryRadio()
    {
        var text = File.ReadAllText(Path.Combine(Repo, "frontend", "src", "app", "shell", "restore-form.ts"));
        var m = Regex.Match(text, @"function set\([^)]*\)[^{]*\{(.*?)\n\}", RegexOptions.Singleline);
        Assert.True(m.Success, "restore-form.ts has function set(...)");
        var body = m.Groups[1].Value;
        Assert.Contains("'change'", body, StringComparison.Ordinal); // still tells Angular forms about the change
        var unconditional = Regex.IsMatch(body, @"^\s*el\.dispatchEvent\(new Event\('change'", RegexOptions.Multiline);
        var earlyReturn = Regex.IsMatch(body, @"radio[^;]*!\s*el\.checked[^;]*\)\s*return", RegexOptions.Singleline);
        Assert.True(!unconditional || earlyReturn, "set() must not dispatch 'change' on a radio that ends unchecked (CO-B)");
    }
}
