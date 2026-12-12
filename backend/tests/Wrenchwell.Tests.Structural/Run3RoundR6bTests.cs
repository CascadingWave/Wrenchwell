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
/// Run 3 round R6b structural checks (R6b contract F105-F112, "Tests": events; M042 lock; no DELETE route under work-orders; no literal 7;
/// addendum/comment labels present). Source text, seed JSON, SQL and the built host's endpoint metadata only, so the file compiles before
/// the round exists.
/// 1. Events: every event the contract names is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M042 is in the lock file; its SQL creates app.work_order_addendum and app.work_order_correction_request with FORCE RLS, redefines
///    app.tg_work_order_child_sealed by CREATE OR REPLACE (M030 and M038 untouched), keys work_order_attachment.addendum_id to the addendum
///    with org_id, and drops, renames or deletes nothing.
/// 3. No literal 7 (the reopen window) in the round's backend sources outside constants and attributes; the window is rule data (R6a).
/// 4. Routes: the round's routes exist once with an access marker, not public; NO DELETE route anywhere under /api/v1/work-orders or
///    /api/v1/admin/labor-rates (WOM-49 AC1: no user delete for any work order record), and no PUT/PATCH on a labour rate (append-only).
/// 5. Frontend: the addendum and reopen modes and the print view are lazy routes; the labels "Addendum", "Comment (not an addendum)" and
///    "Comments after closing - not a correction" and "Regulated records take addenda only" are in the frontend; the round's form keys are
///    constants; the initial budget is not raised; the record types are seeded following work_order.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.* in files whose name contains Addend, Correction, Reopen, FollowUp,
/// Retention or LaborRate; the routes are /work-orders/:id/addendum, /work-orders/:id/reopen and /work-orders/:id/print.
/// </summary>
public sealed class Run3RoundR6bTests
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
        "workorders.addendum.added", "workorders.correction.requested", "workorders.correction.filed", "workorders.correction.declined",
        "workorders.workorder.reopened", "workorders.closeout.superseded", "workorders.signature.superseded", "workorders.workorder.follow_up_created",
        "workorders.laborrate.changed",
    ];

    [Fact] // F105, F107, F108, F109, F111: every R6b event is catalogued; every workorders.* constant has three segments
    public void WOM30_GivenEventCatalogs_WhenRead_ThenR6bEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal)), v => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M042

    [Fact] // contract header "Next migration: M042": registered in the lock file (hashes: MigrationLockTests)
    public void WOM30_GivenLockFile_WhenRead_ThenM042Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M042_", StringComparison.Ordinal));
    }

    private static string Sql(string prefix)
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, prefix + "_*.sql").ToList();
        Assert.True(files.Count >= 1, $"{prefix}_*.sql exists");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        text = Regex.Replace(text, @"--[^\n]*", string.Empty); // comments describe, they do not change the schema
        return Regex.Replace(text, @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F105 / F107 / spec 4: the two tables with FORCE RLS, append-only addendum (own trigger), the spec's columns and value lists
    public void WOM30_GivenM042_WhenRead_ThenTablesRlsAndColumns()
    {
        var sql = Sql("M042");
        foreach (var t in new[] { "work_order_addendum", "work_order_correction_request" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
            Assert.Matches($@"create trigger [a-z_]+ before [a-z ]*delete[a-z ]* on app\.{t} ", sql); // tg_reject_delete or the table's own append-only trigger
            Assert.DoesNotMatch($@"grant [a-z, ]*delete[a-z, ]* on app\.{t} to ww_app", sql);
        }

        foreach (var c in new[]
                 {
                     "seq", "reason", "target_kind", "target_id", "field_name", "old_value", "new_value", "body", "cost_impact_note", "correction_request_id", "occurred_at",
                     "recorded_at", "signature_id", "requested_by", "addendum_id", "decided_by", "decided_at", "decline_reason",
                 })
        {
            Assert.Contains(c, sql, StringComparison.Ordinal);
        }

        foreach (var s in new[] { "'field'", "'time_entry'", "'step'", "'attachment'", "'cost'", "'other'", "'requested'", "'filed'", "'declined'" })
        {
            Assert.Contains(s, sql, StringComparison.Ordinal);
        }

        // append-only (F105 "its own trigger rejects UPDATE and DELETE"): a BEFORE UPDATE trigger on the addendum, or no UPDATE grant at all
        Assert.True(Regex.IsMatch(sql, @"before update on app\.work_order_addendum") || !Regex.IsMatch(sql, @"grant [a-z, ]*update[a-z, ]* on app\.work_order_addendum to ww_app"),
            "the addendum refuses UPDATE");
    }

    [Fact] // F106: the seal function is redefined by CREATE OR REPLACE and names the exceptions; the attachment's addendum key carries org_id; nothing dropped, renamed or deleted
    public void WOM30_GivenM042_WhenRead_ThenSealRedefinedAndAdditive()
    {
        var sql = Sql("M042");
        var fn = Regex.Match(sql, @"create or replace function app\.tg_work_order_child_sealed\(.*?\$\$ *;", RegexOptions.Singleline).Value;
        Assert.False(string.IsNullOrEmpty(fn), "CREATE OR REPLACE FUNCTION app.tg_work_order_child_sealed");
        foreach (var word in new[] { "work_order_attachment", "addendum_id", "signature", "work_order_addendum", "work_order_correction_request" })
        {
            Assert.Contains(word, fn, StringComparison.Ordinal);
        }

        // the key carries org_id (and, better, the order: an attachment can only name an addendum of its own order)
        Assert.Matches(@"add constraint [a-z_]+ foreign key \(org_id, ?(work_order_id, ?)?addendum_id\) references app\.work_order_addendum ?\(org_id, ?(work_order_id, ?)?id\)", sql);
        // the one allowed trigger drop: tg_immutable_keys of work_order_attachment re-created with addendum_id (an attachment never moves
        // into or out of an addendum; PostgreSQL cannot change a trigger's arguments in place) - it must be re-created in the same file
        const string rekey = "drop trigger tg_immutable_keys on app.work_order_attachment;";
        if (sql.Contains(rekey, StringComparison.Ordinal))
        {
            Assert.Matches(@"create trigger tg_immutable_keys before update on app\.work_order_attachment [^;]*addendum_id", sql);
        }

        Assert.DoesNotMatch(@"\bdrop (table|column|function|trigger)\b|\brename\b", sql.Replace(rekey, string.Empty, StringComparison.Ordinal));
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
        Assert.DoesNotMatch(@"alter table app\.[a-z_]+ alter column", sql);
    }

    [Fact] // F106 "M030/M038 untouched": the original seal function and the signature seal are where they were (hashes: MigrationLockTests)
    public void WOM30_GivenM030AndM038_WhenRead_ThenUntouched()
    {
        Assert.Contains("create function app.tg_work_order_child_sealed()", Sql("M030"), StringComparison.Ordinal);
        // disclosed edit (R6b): M030's own message already says "(record an addendum)"; untouched means it never names the M042 table
        Assert.DoesNotContain("work_order_addendum", Regex.Match(Sql("M030"), @"create function app\.tg_work_order_child_sealed\(.*?\$\$ *;").Value, StringComparison.Ordinal);
        Assert.DoesNotContain("work_order_addendum", Sql("M038"), StringComparison.Ordinal);
    }

    // ============================================================================ 3. no literal 7

    private static readonly string[] RoundNames = ["Addend", "Correction", "Reopen", "FollowUp", "Retention", "LaborRate"];

    private static List<string> RoundFiles() =>
        [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => RoundNames.Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];

    [Fact] // F90 / F108 "no literal 7": the reopen and addendum sources read the window from rule data (closeout.reopen_window_days)
    public void WOM31_GivenRoundSources_WhenScanned_ThenNoLiteralWindow()
    {
        var files = RoundFiles();
        Assert.True(files.Count >= 1, "the R6b sources exist under Wrenchwell.Modules.Work*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 7m or 14m or 30m) findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal reopen window: " + string.Join("; ", findings));
        Assert.Contains(files.Select(File.ReadAllText), t => t.Contains("ReopenWindowDays", StringComparison.Ordinal) || t.Contains("reopen_window_days", StringComparison.Ordinal));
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

    [Fact] // contract (F105-F111): the round's routes exist once with an access marker, not public; WOM-49-AC1 / F110: NO DELETE route under /api/v1/work-orders (every Work route) nor on labour rates; no PUT/PATCH on a rate version
    public async Task WOM49_AC1_GivenApiHost_WhenRoutesEnumerated_ThenR6bRoutesMarkedAndNoDelete()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Wo = @"^/api/v1/work-orders/\{id(:guid)?\}";
        const string G = @"\{[a-zA-Z]+(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("POST", $"{Wo}/addenda$"), ("GET", $"{Wo}/addenda$"), ("POST", $"{Wo}/addenda/{G}/attachments$"),
            ("POST", $"{Wo}/correction-requests$"), ("GET", $"{Wo}/correction-requests$"), ("POST", $"{Wo}/correction-requests/{G}/file$"),
            ("POST", $"{Wo}/correction-requests/{G}/decline$"), ("POST", $"{Wo}/reopen$"), ("POST", $"{Wo}/follow-ups$"), ("GET", $"{Wo}/follow-ups$"),
            ("GET", $"{Wo}/retention$"), ("GET", @"^/api/v1/admin/labor-rates$"), ("POST", @"^/api/v1/admin/labor-rates$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        var deletes = endpoints.Where(x => Is(x, "DELETE") && Regex.IsMatch(Raw(x), @"^/api/v1/(work-orders|admin/labor-rates)(/|$)")).Select(Raw).ToList();
        Assert.True(deletes.Count == 0, "DELETE routes for work order records: " + string.Join(", ", deletes));
        Assert.DoesNotContain(endpoints, x => Regex.IsMatch(Raw(x), @"^/api/v1/admin/labor-rates/") && (Is(x, "PUT") || Is(x, "PATCH")));
    }

    // ============================================================================ 5. frontend, seed

    private static IEnumerable<string> FrontendTexts() =>
        Directory.EnumerateFiles(Frontend, "*.ts", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(Frontend, "*.html", SearchOption.AllDirectories))
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal)).Select(File.ReadAllText);

    [Fact] // F112 / WOM-64-AC4 / spec 9.2 rules 3-4 and 6.3: the label words are in the frontend (screen and print)
    public void WOM64_AC4_GivenFrontendSources_WhenSearched_ThenAddendumAndCommentLabelsPresent()
    {
        var all = FrontendTexts().ToList();
        foreach (var words in new[] { "Comment (not an addendum)", "Comments after closing - not a correction", "Regulated records take addenda only", "Retention: held", "Retention: kept" })
        {
            Assert.Contains(all, t => t.Contains(words, StringComparison.Ordinal));
        }

        Assert.Contains(all, t => Regex.IsMatch(t, @"['""`]Addendum['""`]"));
    }

    [Fact] // contract "Frontend": the addendum and reopen modes of scr-wom-closeout and the print view are lazy routes (loadComponent), never eager
    public void WOM30_GivenFrontendRoutes_WhenRead_ThenAddendumReopenPrintLazy()
    {
        var staff = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "work-orders.routes.ts"));
        foreach (var p in new[] { "addendum", "reopen", "print" })
        {
            Assert.Matches($@"path: 'work-orders/:id/{p}'[^\n]*loadComponent: \(\) => import\(", staff);
        }

        var app = Directory.EnumerateFiles(Frontend, "app.routes.ts", SearchOption.TopDirectoryOnly).Select(File.ReadAllText).SingleOrDefault() ?? string.Empty;
        Assert.DoesNotMatch(@"import \{[^}]*\} from '\./features/work-orders/wo-(addend|reopen|print|labor)", app);
    }

    [Fact] // contract "Frontend": the initial bundle budget is never raised (maximumWarning 600kB for type initial)
    public void WOM30_GivenAngularJson_WhenRead_ThenInitialBudgetUnchanged()
    {
        var json = File.ReadAllText(Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "angular.json"));
        Assert.Matches(@"""type"":\s*""initial"",\s*""maximumWarning"":\s*""600kB""", json);
    }

    [Fact] // contract "Form keys constants": the round's forms are declared in form-keys.ts (wom-reopen as scr-wom-verify draws it; addendum, correction, follow-up, labour rate)
    public void WOM30_GivenFormKeys_WhenRead_ThenR6bKeysDeclared()
    {
        var keys = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "form-keys.ts"));
        Assert.Contains("'wom-reopen'", keys, StringComparison.Ordinal);
        Assert.Matches(@"'wom-[a-z-]*addend[a-z-]*'", keys);
        Assert.Matches(@"'wom-[a-z-]*(correction|decline)[a-z-]*'", keys);
        Assert.Matches(@"'wom-[a-z-]*follow[a-z-]*'", keys);
        Assert.Matches(@"'wom-[a-z-]*(labor|labour)[a-z-]*'", keys);
    }

    [Fact] // F110: the two record types are seeded through the system-seed registration path, following work_order on work_order_id, regulated
    public void WOM49_GivenSystemSeed_WhenRead_ThenR6bRecordTypesFollowWorkOrder()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        foreach (var table in new[] { "app.work_order_addendum", "app.work_order_correction_request" })
        {
            var t = doc.RootElement.GetProperty("record_types").EnumerateArray().SingleOrDefault(e => e.GetProperty("table").GetString() == table);
            Assert.True(t.ValueKind == JsonValueKind.Object, $"record type for {table}");
            Assert.Equal("work_order", t.GetProperty("follows").GetString());
            Assert.Equal("work_order_id", t.GetProperty("follows_column").GetString());
            Assert.False(t.TryGetProperty("purge", out var purge) && purge.GetBoolean(), $"{table} is never purge-supported");
        }
    }
}
