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
/// Run 3 round R4b structural checks (R4b contract F61-F67, "Tests": events three segments; M038 lock; no literal thresholds or
/// minutes; the credential is never logged; photo refusal message). Source text, seed JSON, SQL and the built host's endpoint metadata
/// only, so the file compiles before the round exists.
/// 1. Events: every event the contract lists is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M038 is in the lock file; its SQL creates app.signature, app.work_order_safety_ack and app.work_order_permit with FORCE ROW LEVEL
///    SECURITY, the state/level/method/device/status CHECK values, triggers keeping the signature and the acknowledgement immutable,
///    and is additive only; the seed registers record type signature (regulated).
/// 3. Rule data: the signature keys (shared idle 10 minutes by default, throttle count/window/seconds, notice count, part11 off) are
///    seeded as platform rule values; no numeric literal in the round's signature/permit/gate code except 0, 1, -1 or a const.
/// 4. The signing never logs or audits a credential: no logger call or AuditEntry in the round's files mentions a password, PIN,
///    secret, credential, second factor or TOTP code.
/// 5. The D6 photo refusal message is in the frontend (client-side refusal) and the execute screen limits the file input to
///    image/jpeg,image/png.
/// 6. Routes: the contract's routes exist with an access marker and are not public; no change or delete route for signatures and
///    acknowledgements; no DELETE on permits.
/// 7. Seed: notification types work_order_gate_override, work_order_permit_expired and signature.failures with one template each.
/// 8. Frontend: /work/my and /work/:id are lazy routes; no screen string of the round says compliant or certified.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.* in files whose name contains Signature, Permit, StartGate,
/// SafetyPanel, SafetyAck or MyWork; the frontend screens under frontend/src/app/features (work-orders, checklists or a signatures
/// folder) in files whose name contains execute, my-work, sig, safety or permit.
/// </summary>
public sealed class Run3RoundR4bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Frontend => Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "src", "app");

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

    private static readonly string[] ContractEvents =
    [
        "workorders.signature.signed", "workorders.signature.superseded", "workorders.signature.attempt_failed",
        "workorders.safety.acknowledged",
        "workorders.workorder.safety_panel_edited", "workorders.workorder.gate_overridden", "workorders.workorder.start_blocked",
        "workorders.permit.added", "workorders.permit.cancelled", "workorders.permit.expired",
    ];

    [Fact] // contract "Events (three segments)": every R4b event is catalogued; every workorders.* constant has three segments
    public void WOM25_GivenEventCatalogs_WhenRead_ThenR4bEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal)), v => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M038 and the record type

    [Fact] // contract header "Next migration: M038": registered in the lock file (hashes: MigrationLockTests)
    public void WOM25_GivenLockFile_WhenRead_ThenM038Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M038_", StringComparison.Ordinal));
    }

    private static string M038Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M038_*.sql").ToList();
        Assert.True(files.Count >= 1, "M038_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    private static readonly string[] F61Tables = ["signature", "work_order_safety_ack", "work_order_permit"];

    [Fact] // F61: the three tables with FORCE RLS; the spec 10 and 8 CHECK values; additive only (no drop, rename or delete)
    public void WOM25_GivenM038_WhenRead_ThenTablesRlsChecksAndAdditive()
    {
        var sql = M038Sql();
        foreach (var t in F61Tables)
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        foreach (var s in new[] { "'signed'", "'superseded'", "'simple'", "'part11'", "'session'", "'credential'", "'pin'", "'credential_and_second_factor'", "'personal'", "'shared'",
                     "'work_order'", "'work_order_step'", "'inspection_record'", "'work_order_closeout'", "'work_order_approval'", "'current'", "'expired'", "'cancelled'" })
        {
            Assert.Contains(s, sql, StringComparison.Ordinal);
        }

        foreach (var c in new[] { "signer_name", "record_hash", "auth_method", "device_class", "signed_at", "occurred_at", "superseded_at", "snapshot", "permit_number", "expires_at" })
        {
            Assert.Contains(c, sql, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    [Fact] // F61 / spec 10.1: the signature content is immutable and the acknowledgement append-only (triggers, WW001); the permit is under the closed-order child seal
    public void WOM25_GivenM038_WhenRead_ThenImmutabilityTriggersAndChildSeal()
    {
        var sql = M038Sql();
        foreach (var t in F61Tables) Assert.Matches($@"create trigger [^;]*\bon app\.{t}\b", sql);
        Assert.Matches(@"on app\.work_order_permit [^;]*tg_work_order_child_sealed|tg_work_order_child_sealed[^;]*on app\.work_order_permit", sql);
        Assert.Contains("ww001", sql, StringComparison.Ordinal);
    }

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    [Fact] // F61: signature is a retention record type (regulated, never purged) on app.signature, registered through the seed
    public void WOM25_GivenSystemSeed_WhenRead_ThenSignatureRecordTypeRegulated()
    {
        using var doc = Seed();
        var record = doc.RootElement.GetProperty("record_types").EnumerateArray().SingleOrDefault(t => t.GetProperty("table").GetString() == "app.signature");
        Assert.True(record.ValueKind == JsonValueKind.Object, "a record type on app.signature is seeded");
        Assert.True(record.TryGetProperty("regulated", out var regulated) && regulated.GetBoolean(), "signature is regulated");
        Assert.False(record.GetProperty("purge").GetBoolean());
    }

    // ============================================================================ 3. rule data, no literal thresholds or minutes

    private static readonly string[] RuleKeys =
    [
        "signature.shared_idle_minutes", "signature.failure_throttle_count", "signature.failure_window_minutes", "signature.throttle_seconds",
        "signature.failures_notice_count", "signature.part11_enabled",
    ];

    [Fact] // F62/F63: the signing thresholds are platform rule values (shared idle 10 minutes by default per D9; part11 off by default)
    public void WOM25_GivenSystemSeed_WhenRead_ThenSignatureRuleKeysSeeded()
    {
        using var doc = Seed();
        // Run 4 R3 (M048, disclosed edit): a later rule-set version repeats the keys of the version it supersedes (scheduling.pm v2), so keys are not unique across versions
        var values = doc.RootElement.GetProperty("rule_sets").EnumerateArray().SelectMany(s => s.GetProperty("values").EnumerateArray())
            .GroupBy(v => v.GetProperty("key").GetString()!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var missing = RuleKeys.Where(k => !values.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "rule keys not seeded: " + string.Join(", ", missing));
        Assert.Equal(10m, values["signature.shared_idle_minutes"].GetProperty("number").GetDecimal());
        Assert.False(values["signature.part11_enabled"].GetProperty("bool").GetBoolean());
    }

    private static readonly string[] RoundNames = ["Signature", "Permit", "StartGate", "SafetyPanel", "SafetyAck", "MyWork"];

    private static List<string> RoundFiles() =>
        [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles)
            .Where(f => RoundNames.Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];

    [Fact] // contract "no literal thresholds/minutes": in the round's files a numeric literal is 0, 1 or -1, or initializes a named const field; throttle, window, idle and notice counts come from rule data
    public void WOM25_GivenRoundSources_WhenScanned_ThenNoLiteralThresholdsOrMinutes()
    {
        var files = RoundFiles();
        Assert.True(files.Count >= 2, "the round's Signature/Permit/StartGate files exist under Wrenchwell.Modules.*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                if (lit.Ancestors().OfType<LocalDeclarationStatementSyntax>().Any(ld => ld.IsConst)) continue;
                if (lit.Ancestors().OfType<ElementAccessExpressionSyntax>().Any()) continue; // indexers (p[0])
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 0m or 1m or -1m) continue;
                findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal threshold or minutes: " + string.Join("; ", findings));
    }

    // ============================================================================ 4. the credential is never logged

    private static readonly Regex Secretish = new("^(?i:passwd|pin|credential|credentials|totp|totpcode|code6)$|(?i:password|secret|secondfactor|second_factor)$", RegexOptions.Compiled);

    [Fact] // F63 / CLAUDE.md logging rules: no logger call and no AuditEntry in the signing, permit or gate code carries a password, PIN, secret, credential or code
    public void WOM25_GivenRoundSources_WhenScanned_ThenNoCredentialInLogsOrAudit()
    {
        var files = RoundFiles();
        Assert.True(files.Any(f => Path.GetFileName(f).Contains("Signature", StringComparison.Ordinal)), "the signature service source exists");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            var calls = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText.StartsWith("Log", StringComparison.Ordinal),
                IdentifierNameSyntax n => n.Identifier.ValueText.StartsWith("Log", StringComparison.Ordinal),
                _ => false,
            }).Select(i => (SyntaxNode)i.ArgumentList);
            var audits = root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                .Where(o => o.Type.ToString().EndsWith("AuditEntry", StringComparison.Ordinal) && o.ArgumentList is not null).Select(o => (SyntaxNode)o.ArgumentList!);
            foreach (var args in calls.Concat(audits))
            {
                foreach (var id in args.DescendantNodes().OfType<IdentifierNameSyntax>().Select(n => n.Identifier.ValueText).Where(n => Secretish.IsMatch(n)))
                {
                    findings.Add($"{Path.GetFileName(f)}:{args.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {id}");
                }

                foreach (var s in args.DescendantNodes().OfType<InterpolationSyntax>().SelectMany(i => i.DescendantNodes().OfType<IdentifierNameSyntax>())
                             .Select(n => n.Identifier.ValueText).Where(n => Secretish.IsMatch(n)))
                {
                    findings.Add($"{Path.GetFileName(f)}:{args.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {s} (interpolated)");
                }
            }
        }

        Assert.True(findings.Count == 0, "credential material in a log or audit call: " + string.Join("; ", findings.Distinct()));
    }

    // ============================================================================ 5. photo refusal on the phone

    private static IEnumerable<string> FrontendFiles(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Frontend, "features"), pattern, SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    private static List<string> RoundScreens() =>
        [.. FrontendFiles("*.*").Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(Path.GetFileName(f), "(?i)execute|my-work|mywork|sig|safety|permit"))];

    [Fact] // F66 / D6: the execute screen refuses HEIC/WebP on the phone with the D6 message and offers a JPEG/PNG camera input
    public void WOM16_GivenFrontendSources_WhenSearched_ThenPhotoRefusalMessageAndJpegPngInput()
    {
        const string Message = "Photos must be JPEG or PNG. Set the phone camera to Most Compatible.";
        var all = FrontendFiles("*.ts").Concat(FrontendFiles("*.html")).Concat(Directory.EnumerateFiles(Path.Combine(Frontend, "core"), "*.ts", SearchOption.AllDirectories))
            .Select(File.ReadAllText).ToList();
        Assert.Contains(all, t => t.Contains(Message, StringComparison.Ordinal));
        var screens = RoundScreens();
        Assert.True(screens.Count >= 1, "the execute screen exists under frontend/src/app/features");
        // Disclosed test edit (Developer, R4b): the JPEG/PNG accept value may live in a shared constant the step panel binds
        // ([accept]="PHOTO_ACCEPT"), so any work-order feature file holding the value counts
        var featureFiles = FrontendFiles("*.ts").Where(f => f.Replace('\\', '/').Contains("/features/work-orders/", StringComparison.Ordinal)).Select(File.ReadAllText).ToList();
        Assert.Contains(screens.Select(File.ReadAllText).Concat(featureFiles), t => Regex.IsMatch(t, @"accept=""image/jpeg,\s*image/png""|accept:\s*'image/jpeg,\s*image/png'|'image/jpeg,\s*image/png'"));
    }

    // ============================================================================ 6. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // contract "API summary": the round's routes exist once with an access marker and are not public; signatures and acknowledgements have no change or delete route; permits have no DELETE
    public async Task WOM25_GivenApiHost_WhenRoutesEnumerated_ThenR4bRoutesMarkedAndPrivate()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Id = @"\{id(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("POST", @"^/api/v1/signatures$"),
            ("GET", $@"^/api/v1/signatures/{Id}$"),
            ("GET", @"^/api/v1/signature-policy$"),
            ("PUT", $@"^/api/v1/work-orders/{Id}/safety-items$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/safety-ack$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/permits$"),
            ("GET", @"^/api/v1/work/my$"), // R4bQa D11: the QA pick of "/work/my or /work-orders?assignee=me" (Gate 3)
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/signatures", StringComparison.Ordinal) && (Is(x, "PUT") || Is(x, "PATCH") || Is(x, "DELETE")));
        Assert.DoesNotContain(endpoints, x => Raw(x).Contains("/safety-ack", StringComparison.Ordinal) && (Is(x, "PUT") || Is(x, "PATCH") || Is(x, "DELETE")));
        Assert.DoesNotContain(endpoints, x => Raw(x).Contains("/permits", StringComparison.Ordinal) && Raw(x).StartsWith("/api/v1/work-orders", StringComparison.Ordinal) && Is(x, "DELETE"));
    }

    // ============================================================================ 7. notification types

    [Fact] // F63 / F65 / spec 8: the gate override, permit expiry and signature failure notices are seeded once with in-app and email (no push) and one template each
    public void WOM27_GivenSystemSeed_WhenRead_ThenR4bNotificationTypesSeeded()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToList();
        var templates = doc.RootElement.GetProperty("notification_templates").EnumerateArray().ToList();
        foreach (var code in new[] { "work_order_gate_override", "work_order_permit_expired", "signature.failures" })
        {
            var hits = types.Where(t => t.GetProperty("code").GetString() == code).ToList();
            Assert.True(hits.Count == 1, $"{code} seeded once ({hits.Count})");
            var channels = hits[0].GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToList();
            Assert.Contains("in_app", channels);
            Assert.DoesNotContain("push", channels);
            Assert.True(templates.Count(t => t.GetProperty("type").GetString() == code) == 1, $"{code} has one template");
        }
    }

    // ============================================================================ 8. frontend

    [Fact] // contract "Frontend": /work/my and /work/:id are lazy routes (loadComponent), never eager imports
    public void MOB26_GivenRouteFiles_WhenRead_ThenTechnicianRoutesLazy()
    {
        var routes = FrontendFiles("*.routes.ts").Select(File.ReadAllText).Append(File.ReadAllText(Path.Combine(Frontend, "app.routes.ts"))).ToList();
        var lines = routes.SelectMany(r => r.Split('\n')).ToList();
        // Disclosed test edit (Developer, R4b): a lazy parent 'work' (loadChildren) with lazy children (loadComponent) also keeps the
        // screens out of the initial bundle
        foreach (var (parent, child) in new[] { ("work", "my"), ("work", ":id") })
        {
            var full = lines.FirstOrDefault(l => l.Contains($"path: '{parent}/{child}'", StringComparison.Ordinal));
            if (full is not null) { Assert.Contains("loadComponent", full, StringComparison.Ordinal); continue; }
            var p = lines.FirstOrDefault(l => l.Contains($"path: '{parent}'", StringComparison.Ordinal) && l.Contains("technician.routes", StringComparison.Ordinal));
            var c = lines.FirstOrDefault(l => l.Contains($"path: '{child}'", StringComparison.Ordinal) && l.Contains("loadComponent", StringComparison.Ordinal));
            Assert.True(p is not null && c is not null, $"a route for '{parent}/{child}' exists (full path, or lazy parent + child)");
            Assert.Contains("loadChildren", p!, StringComparison.Ordinal);
        }
    }

    [Fact] // spec 2.4 / WOM-26-AC5 "no screen text claims compliance": no execute, my-work, signature, safety or permit screen says compliant or certified
    public void WOM26_AC5_GivenRoundScreens_WhenRead_ThenNoComplianceClaims()
    {
        var files = RoundScreens();
        Assert.True(files.Count >= 1, "the round's screens exist under frontend/src/app/features");
        foreach (var f in files) Assert.DoesNotMatch(@"(?i)\b(compliant|certified)\b", File.ReadAllText(f));
    }
}
