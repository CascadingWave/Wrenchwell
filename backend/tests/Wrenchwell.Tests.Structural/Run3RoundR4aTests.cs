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
/// Run 3 round R4a structural checks (R4a contract F54-F60, "Tests": events three segments; M037 lock; no literal tolerances or
/// counts in code; photo type refusal message). Source text, seed JSON, SQL and the built host's endpoint metadata only, so the
/// file compiles before the round exists.
/// 1. Events: every event the contract lists is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M037 is in the lock file; its SQL creates the twelve F54 tables with FORCE ROW LEVEL SECURITY, is additive only, and puts a
///    freeze trigger on app.inspection_record and app.checklist_template_step; the seed registers inspection_record (regulated).
/// 3. No literal tolerances or counts: numeric literals in the round's code are 0, 1, -1, or the value of a named const field.
/// 4. The D6 photo refusal message is in the backend source word for word.
/// 5. Routes: the contract's routes exist with an access marker and are not public; no DELETE route under /checklists; no PUT,
///    PATCH or DELETE on inspection records (a record is changed only by addendum).
/// 6. Seed: the notification types work_order_follow_up_created (F57) and checklist_step_failed (spec 7.5) with one template each.
/// 7. Frontend: the new routes are lazy (loadComponent); no checklist screen string says "compliant" or "certified" (spec 2.4).
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.Work* in files whose name contains Checklist, Step,
/// Inspection or WorkOrderTemplate; the frontend screens live under frontend/src/app/features (checklists or work-orders).
/// </summary>
public sealed class Run3RoundR4aTests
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
        "checklists.template.drafted", "checklists.template.edited", "checklists.template.published", "checklists.template.superseded",
        "checklists.template.abandoned", "checklists.template.withdrawn",
        "checklists.step.recorded", "checklists.step.failed", "checklists.step.skipped", "checklists.step.nothing_found", "checklists.step.revised",
        "checklists.step.follow_up_created",
        "checklists.inspection.recorded", "checklists.inspection.superseded",
        "checklists.permittemplate.created", "checklists.permittemplate.updated", "checklists.permittemplate.retired",
        "checklists.workordertemplate.created", "checklists.workordertemplate.updated", "checklists.workordertemplate.retired",
        "workorders.workorder.follow_up_created",
    ];

    [Fact] // contract "Events (three segments)": every R4a event is catalogued; every checklists.* and workorders.* constant has three segments
    public void WOM13_GivenEventCatalogs_WhenRead_ThenR4aEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("checklists.", StringComparison.Ordinal) || v.StartsWith("workorders.", StringComparison.Ordinal)),
            v => Assert.Matches(@"^(checklists|workorders)\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M037 and the record type

    [Fact] // contract header "Next migration: M037": registered in the lock file (hashes: MigrationLockTests)
    public void WOM13_GivenLockFile_WhenRead_ThenM037Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M037_", StringComparison.Ordinal));
    }

    private static string M037Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M037_*.sql").ToList();
        Assert.True(files.Count >= 1, "M037_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    private static readonly string[] F54Tables =
    [
        "checklist_template", "checklist_template_version", "checklist_template_step", "checklist_template_safety_item", "checklist_template_attachment",
        "work_order_template", "permit_template", "work_order_step", "work_order_safety_item", "work_order_origin_step", "inspection_record", "inspection_reading",
    ];

    [Fact] // F54: the twelve tables with FORCE RLS; the version and step state CHECKs; additive only (no drop, rename or delete)
    public void WOM13_GivenM037_WhenRead_ThenTablesRlsStatesAndAdditive()
    {
        var sql = M037Sql();
        foreach (var t in F54Tables)
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        foreach (var s in new[] { "'draft'", "'published'", "'superseded'", "'abandoned'", "'pending'", "'passed'", "'failed'", "'done'", "'skipped'", "'not_applicable'", "'nothing_found'",
                     "'check'", "'number'", "'text'", "'photo'", "'signature'", "'pick_list'", "'pass'", "'fail'", "'flagged'", "'recorded'" })
        {
            Assert.Contains(s, sql, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    [Fact] // F54: published versions' steps and the inspection record and readings are frozen by triggers (WW001); work_order_step is under the closed-order child seal
    public void WOM48_GivenM037_WhenRead_ThenFreezeTriggersOnRegulatedAndPublishedRows()
    {
        var sql = M037Sql();
        foreach (var t in new[] { "inspection_record", "inspection_reading", "checklist_template_step", "work_order_step" })
        {
            Assert.Matches($@"create trigger [^;]*\bon app\.{t}\b", sql);
        }

        Assert.Matches(@"on app\.work_order_step [^;]*tg_work_order_child_sealed|tg_work_order_child_sealed[^;]*on app\.work_order_step", sql);
        Assert.Contains("ww001", sql, StringComparison.Ordinal);
    }

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    [Fact] // F54 / PEN-13: inspection_record is registered through the seed's record types (the registration call), regulated, on app.inspection_record; inspection_reading follows it
    public void WOM48_GivenSystemSeed_WhenRead_ThenInspectionRecordTypeRegulated()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        var record = types.SingleOrDefault(t => t.GetProperty("code").GetString() == "inspection_record");
        Assert.True(record.ValueKind == JsonValueKind.Object, "record type inspection_record is seeded");
        Assert.Equal("app.inspection_record", record.GetProperty("table").GetString());
        Assert.True(record.TryGetProperty("regulated", out var regulated) && regulated.GetBoolean(), "inspection_record is regulated");
        Assert.False(record.GetProperty("purge").GetBoolean());
        var reading = types.SingleOrDefault(t => t.GetProperty("table").GetString() == "app.inspection_reading");
        Assert.True(reading.ValueKind == JsonValueKind.Object && reading.GetProperty("follows").GetString() == "inspection_record", "inspection_reading follows inspection_record");
    }

    // ============================================================================ 3. no literal tolerances or counts

    private static List<string> RoundFiles()
    {
        var names = new[] { "Checklist", "Step", "Inspection", "WorkOrderTemplate" };
        return [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => names.Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];
    }

    [Fact] // contract "no literal tolerances or counts in code": in the round's files a numeric literal is 0, 1 or -1, or initializes a named const field (field limits from spec 4.1); tolerances and photo counts come from the step definition
    public void WOM13_GivenRoundSources_WhenScanned_ThenNoLiteralTolerancesOrCounts()
    {
        var files = RoundFiles();
        Assert.True(files.Count >= 2, "the round's Checklist/Step/Inspection files exist under Wrenchwell.Modules.Work*");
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

        Assert.True(findings.Count == 0, "literal tolerance or count: " + string.Join("; ", findings));
    }

    // ============================================================================ 4. photo refusal message (D6)

    [Fact] // F55 / D6: the photo type refusal says exactly what to do on the phone
    public void WOM13_GivenBackendSource_WhenSearched_ThenPhotoRefusalMessagePresent()
    {
        const string Message = "Photos must be JPEG or PNG. Set the phone camera to Most Compatible.";
        var hit = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles).Any(f => File.ReadAllText(f).Contains(Message, StringComparison.Ordinal));
        Assert.True(hit, $"the refusal \"{Message}\" is in a Wrenchwell.Modules.* source file");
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

    [Fact] // contract "API": the round's routes exist once with an access marker and are not public; no DELETE under /checklists; no PUT/PATCH/DELETE on inspection records
    public async Task WOM13_GivenApiHost_WhenRoutesEnumerated_ThenR4aRoutesMarkedAndPrivate()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Id = @"\{id(:guid)?\}";
        const string Any = @"\{[a-zA-Z]+(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("GET", @"^/api/v1/checklists/templates$"),
            ("POST", @"^/api/v1/checklists/templates$"),
            ("GET", $@"^/api/v1/checklists/templates/{Id}$"),
            ("PUT", $@"^/api/v1/checklists/templates/{Id}$"),
            ("GET", $@"^/api/v1/checklists/templates/{Id}/versions/{Any}$"),
            ("PUT", $@"^/api/v1/checklists/templates/{Id}/versions/{Any}$"),
            ("POST", $@"^/api/v1/checklists/templates/{Id}/versions/{Any}/draft$"),
            ("POST", $@"^/api/v1/checklists/templates/{Id}/versions/{Any}/publish$"),
            ("POST", $@"^/api/v1/checklists/templates/{Id}/versions/{Any}/abandon$"),
            ("POST", $@"^/api/v1/checklists/templates/{Id}/withdraw$"),
            ("GET", @"^/api/v1/checklists/permit-templates$"),
            ("POST", @"^/api/v1/checklists/permit-templates$"),
            ("GET", @"^/api/v1/checklists/work-order-templates$"),
            ("POST", @"^/api/v1/checklists/work-order-templates$"),
            ("GET", $@"^/api/v1/work-orders/{Id}/steps$"),
            ("PUT", $@"^/api/v1/work-orders/{Id}/steps/{Any}$"),
            ("POST", $@"^/api/v1/work-orders/{Id}/steps/{Any}/follow-up$"),
            ("GET", $@"^/api/v1/work-orders/{Id}/inspection-records$"),
            ("GET", $@"^/api/v1/work-orders/{Id}/inspection-records/{Any}$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/checklists", StringComparison.Ordinal) && Is(x, "DELETE"));
        Assert.DoesNotContain(endpoints, x => Raw(x).Contains("inspection-records", StringComparison.Ordinal) && (Is(x, "PUT") || Is(x, "PATCH") || Is(x, "DELETE")));
        Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/work-orders", StringComparison.Ordinal) && Raw(x).Contains("/steps", StringComparison.Ordinal) && Is(x, "DELETE"));
    }

    // ============================================================================ 6. notification types

    [Fact] // F57 / spec 7.5: work_order_follow_up_created and checklist_step_failed are seeded once with in-app and email (no push) and one template each
    public void WOM14_GivenSystemSeed_WhenRead_ThenFollowUpAndStepFailedTypesSeeded()
    {
        using var doc = Seed();
        var types = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToList();
        var templates = doc.RootElement.GetProperty("notification_templates").EnumerateArray().ToList();
        foreach (var code in new[] { "work_order_follow_up_created", "checklist_step_failed" })
        {
            var hits = types.Where(t => t.GetProperty("code").GetString() == code).ToList();
            Assert.True(hits.Count == 1, $"{code} seeded once ({hits.Count})");
            var channels = hits[0].GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToList();
            Assert.Contains("in_app", channels);
            Assert.Contains("email", channels);
            Assert.DoesNotContain("push", channels);
            Assert.True(templates.Count(t => t.GetProperty("type").GetString() == code) == 1, $"{code} has one template");
        }
    }

    // ============================================================================ 7. frontend

    private static IEnumerable<string> FrontendFiles() =>
        Directory.EnumerateFiles(Path.Combine(Frontend, "features"), "*.ts", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    [Fact] // contract "Frontend": /checklists/templates, /checklists/templates/:id and /work-orders/:id/inspection/:recordId are lazy routes (loadComponent), never eager imports
    public void WOM13_GivenRouteFiles_WhenRead_ThenChecklistAndInspectionRoutesLazy()
    {
        var routes = FrontendFiles().Where(f => f.EndsWith(".routes.ts", StringComparison.Ordinal)).Select(File.ReadAllText)
            .Append(File.ReadAllText(Path.Combine(Frontend, "app.routes.ts"))).ToList();
        // Disclosed test edit (Developer, R4a): a full path may be one lazy route (loadComponent) OR a lazy parent (loadChildren) whose
        // child route is lazy (loadComponent) - both keep the screen out of the initial bundle
        var lines = routes.SelectMany(r => r.Split('\n')).ToList();
        foreach (var (parent, child) in new[] { ("checklists", "templates"), ("checklists", "templates/:id"), ("work-orders/:id/inspection", ":recordId") })
        {
            var full = lines.FirstOrDefault(l => l.Contains($"path: '{parent}/{child}'", StringComparison.Ordinal));
            if (full is not null) { Assert.Contains("loadComponent", full, StringComparison.Ordinal); continue; }
            var p = lines.FirstOrDefault(l => l.Contains($"path: '{parent}'", StringComparison.Ordinal));
            var c = lines.FirstOrDefault(l => l.Contains($"path: '{child}'", StringComparison.Ordinal));
            Assert.True(p is not null && c is not null, $"a route for '{parent}/{child}' exists (full path, or lazy parent + child)");
            Assert.Contains("loadChildren", p!, StringComparison.Ordinal);
            Assert.Contains("loadComponent", c!, StringComparison.Ordinal);
        }
    }

    [Fact] // spec 2.4 "the system records; it does not claim compliance": no checklist or inspection screen string says compliant or certified
    public void WOM48_GivenChecklistScreens_WhenRead_ThenNoComplianceClaims()
    {
        var files = FrontendFiles().Where(f =>
        {
            var name = Path.GetFileName(f);
            return name.Contains("checklist", StringComparison.OrdinalIgnoreCase) || name.Contains("chk-", StringComparison.OrdinalIgnoreCase)
                || name.Contains("inspection", StringComparison.OrdinalIgnoreCase) || f.Replace('\\', '/').Contains("/features/checklists/", StringComparison.Ordinal);
        }).ToList();
        Assert.True(files.Count >= 1, "the checklist screens exist under frontend/src/app/features");
        foreach (var f in files)
        {
            Assert.DoesNotMatch(@"(?i)\b(compliant|certified)\b", File.ReadAllText(f));
        }
    }
}
