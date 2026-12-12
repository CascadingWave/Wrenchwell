using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Platform.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 round R4a structural checks (Runs/Run6/work/dev_scratch/r4_contract.md, section 0 binding; CO-R6-7, PLT-29, PLT-30, PLT-32, RPT-21,
/// RPT-24, PLT-54). Reached through source text, JSON, SQL text and reflection BY NAME, so this file compiles today and fails red until R4:
/// 1. M072 and M073 exist, are registered, locked and additive; M072 creates the R4 tables, ww_reporting and its two functions, org_kind and the
///    outbox 'suppressed' status; M073 carries the CO-R6-7 constraints; SchemaCatalogExtras and a Run 6 Isolation class cover every M072 table.
/// 2. CO-R6-7 item 3: the six part-line routes carry an any-of permission marker (work_orders.execute OR edit) that EndpointMetadataTests accepts;
///    inventory.issue is documented as reserved. Item 4: no `kind = "` / `change = "` literal in Purchasing; PurchasingEventKinds holds the two.
/// 3. PLT-29: docs/api/versioning.md and the changelog (integrity entry), the committed docs/api/openapi.v1.json covers every /api/v1 route with
///    x-ww-permission, every deprecation keeps 180 days of notice (a 30-day control fails), the OpenAPI package has its licence rows or is absent.
/// 4. PLT-30: IWebhookPushDispatcher has exactly one implementation, DisabledWebhookPushDispatcher; the design doc exists; push_enabled is false
///    in the seed; no outbound HTTP client in the Reporting module (a probe fails the scan).
/// 5. PLT-32 / RPT-21-AC8 (OperatorBoundaryTests extension): the sandbox routes are operator realm; no tenant route creates a sandbox; the operator
///    endpoints name no Reporting service. RPT-21-AC7: ExecSummaryBuilder holds no KPI arithmetic or threshold literal (a probe fails).
/// 6. The R4 audit events are registered (ReportingEvents, imports.onboarding.*) and catalogued.
/// Each scanner carries a control that proves it can fail.
/// </summary>
public sealed class Run6RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] M072Tables =
    [
        "report_schedule", "report_schedule_recipient", "report_schedule_run", "report_delivery", "webhook_subscription", "webhook_event", "webhook_delivery_log",
        "webhook_cursor", "onboarding_progress",
    ];

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            : [];

    private static readonly string[] Assemblies =
    [
        "Wrenchwell.Api", "Wrenchwell.Hosting", "Wrenchwell.Modules.Reporting", "Wrenchwell.Modules.Reporting.Contracts", "Wrenchwell.Modules.Purchasing.Contracts",
        "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Imports.Contracts", "Wrenchwell.Modules.Platform", "Wrenchwell.SharedKernel", "Wrenchwell.Modules.Access.Contracts",
    ];

    private static IEnumerable<Type> AllTypes()
    {
        _ = typeof(Program);
        foreach (var asm in Assemblies)
        {
            Type[] types;
            try
            {
                types = Assembly.Load(asm).GetTypes();
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            foreach (var t in types) yield return t;
        }
    }

    private static Type? FindType(string name) => AllTypes().FirstOrDefault(t => t.Name == name);

    private static List<string> Consts(Type t) => [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    // ============================================================================ 1. migrations

    private static string? MigrationFile(string n) => Directory.GetFiles(SqlDir, $"M{n}_*.sql").SingleOrDefault();

    private static void AssertRegisteredLockedAdditive(string n, string file)
    {
        Assert.Matches($@"\[Migration\(""\d{{11}}{n}_M{n}_\w+""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", StripSql(File.ReadAllText(file)));
    }

    [Fact] // contract 1: M072 exists, is registered, locked and additive; creates the nine R4 tables, ww_reporting NOLOGIN, current_bi_org, register_bi_login, org_kind and the outbox 'suppressed' status
    public void Contract1_GivenM072_WhenRead_ThenRegisteredAndCreatesR4Objects()
    {
        var file = MigrationFile("072");
        Assert.True(file is not null, "Migrations/Sql/M072_*.sql exists");
        AssertRegisteredLockedAdditive("072", file!);
        var sql = StripSql(File.ReadAllText(file!));
        var missing = M072Tables.Where(t => !Regex.IsMatch(sql, $@"CREATE TABLE app\.{t} \(")).ToList();
        Assert.True(missing.Count == 0, "M072 does not create: " + string.Join(", ", missing));
        Assert.Matches(@"(?is)CREATE\s+ROLE\s+ww_reporting\b.*NOLOGIN|ww_reporting.*NOLOGIN", sql);
        Assert.Matches(@"(?i)FUNCTION\s+reporting\.current_bi_org\s*\(", sql);
        Assert.Matches(@"(?i)FUNCTION\s+reporting\.register_bi_login\s*\(", sql);
        Assert.Matches(@"(?i)FOR\s+SELECT\s+TO\s+ww_reporting", sql);
        Assert.Matches(@"(?i)org_kind", sql);
        Assert.Matches(@"(?is)outbox_message.*'suppressed'", sql);
        Assert.DoesNotMatch(@"(?is)\b(CREATE|ALTER)\s+ROLE\s+\w+[^;]*(?<!NO)BYPASSRLS", sql); // no role is granted BYPASSRLS (the guards that refuse it are fine)
    }

    [Fact] // contract 1 / CO-R6-7: M073 is registered, locked and additive and carries override_reason + NOT VALID CHECK, the replaced receipt-line trigger function for expires_on, and the guarded VALIDATE of fk_asset_bom_line_part; M063 and M068 are not edited (lock)
    public void Contract1_GivenM073_WhenRead_ThenCoR67Constraints()
    {
        var file = MigrationFile("073");
        Assert.True(file is not null, "Migrations/Sql/M073_*.sql exists");
        AssertRegisteredLockedAdditive("073", file!);
        var sql = StripSql(File.ReadAllText(file!));
        Assert.Matches(@"(?i)ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?override_reason\b", sql);
        Assert.Matches(@"(?is)ck_stock_transaction_override_reason.*NOT\s+VALID", sql);
        Assert.Matches(@"(?i)CREATE\s+OR\s+REPLACE\s+FUNCTION\s+app\.tg_po_receipt_line_rules\s*\(", sql);
        Assert.Matches(@"(?is)tg_po_receipt_line_rules.*expires_on", sql);
        Assert.Matches(@"(?is)VALIDATE\s+CONSTRAINT\s+fk_asset_bom_line_part", sql);
    }

    [Fact] // D22: SchemaCatalogExtras lists each M072 table (group M072, org_id not null)
    public void Contract1_GivenSchemaCatalogExtras_WhenRead_ThenM072TablesListed()
    {
        var missing = M072Tables.Where(t => SchemaCatalogExtras.Tables.SingleOrDefault(x => x.Schema == "app" && x.Table == t) is not { Group: "M072", HasOrgId: true, OrgIdNotNull: true }).ToList();
        Assert.True(missing.Count == 0, "not listed (M072, org_id not null): " + string.Join(", ", missing));
    }

    [Fact] // D22: a Run 6 integration class with "Isolation" in its name names each M072 table and carries NC1_ and NC2_
    public void Contract1_GivenRun6IsolationClasses_WhenScanned_ThenEveryM072TableCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run6");
        var classes = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        var missing = M072Tables.Where(table => !classes.Any(c => c.Contains($"\"{table}\"", StringComparison.Ordinal))).ToList();
        Assert.True(missing.Count == 0, "no Isolation class covers: " + string.Join(", ", missing));
    }

    // ============================================================================ 2. CO-R6-7 items 3 and 4

    private static readonly string[] PartLineActions = ["reserve", "unreserve", "issue", "return", "substitute", "not-used"];

    private static object? AnyOf(Endpoint e) => e.Metadata.FirstOrDefault(m => m.GetType().Name.Contains("AnyPermission", StringComparison.Ordinal));

    private static string Describe(object meta) =>
        meta + " " + string.Join(" ", meta.GetType().GetProperties().Select(p => p.GetValue(meta) switch
        {
            string s => s,
            System.Collections.IEnumerable list => string.Join(",", list.Cast<object?>()),
            var v => v?.ToString() ?? string.Empty,
        }));

    [Fact] // CO-R6-7 item 3 / A7: the six part-line POST routes carry the any-of marker naming work_orders execute and edit, and EndpointMetadataTests.HasAccessMarker accepts the marker alone
    public async Task CO_R6_7_AC5_GivenPartLineRoutes_WhenEnumerated_ThenAnyOfMarkerAccepted()
    {
        var endpoints = await EndpointsAsync();
        var routes = PartLineActions.Select(a => endpoints.SingleOrDefault(e => e.RoutePattern.RawText == $"/api/v1/work-orders/{{id:guid}}/part-lines/{{lineId:guid}}/{a}")).ToList();
        Assert.All(routes, r => Assert.NotNull(r));
        var unmarked = routes.Where(r => AnyOf(r!) is null).Select(r => r!.RoutePattern.RawText).ToList();
        Assert.True(unmarked.Count == 0, "without the any-of marker: " + string.Join(", ", unmarked));
        foreach (var r in routes)
        {
            var text = Describe(AnyOf(r!)!);
            Assert.Contains("work_orders", text, StringComparison.Ordinal);
            Assert.Contains("execute", text, StringComparison.Ordinal);
            Assert.Contains("edit", text, StringComparison.Ordinal);
        }

        var probe = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(AnyOf(routes[0]!)!), "probe");
        Assert.True(EndpointMetadataTests.HasAccessMarker(probe), "EndpointMetadataTests accepts the any-of marker alone");
        Assert.False(EndpointMetadataTests.HasAccessMarker(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(), "probe"))); // control
    }

    [Fact] // CO-R6-7 item 3: inventory.issue stays reserved and unenforced by design: the Actions.Issue declaration says so
    public void CO_R6_7_AC5_GivenAccessContracts_WhenRead_ThenIssueVerbDocumentedReserved()
    {
        var lines = File.ReadAllLines(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts", "AccessContracts.cs"));
        var at = Array.FindIndex(lines, l => Regex.IsMatch(l, @"const string Issue\s*=\s*""issue"""));
        Assert.True(at >= 0, "Actions.Issue is declared");
        var near = string.Join("\n", lines.Skip(Math.Max(0, at - 3)).Take(5));
        Assert.Contains("reserved", near, StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> EventLiteralFindings(string file, string source) =>
        source.Split('\n').Select((l, i) => (Line: StripCs(l), No: i + 1)).Where(x => Regex.IsMatch(x.Line, @"\b(kind|change)\s*=\s*""")).Select(x => $"{file}:{x.No}").ToList();

    [Fact] // CO-R6-7-AC6: no `kind = "` or `change = "` literal remains in Wrenchwell.Modules.Purchasing; PurchasingEventKinds holds "fields" and "preferred"; a probe literal is flagged (control)
    public void CO_R6_7_AC6_GivenPurchasingSource_WhenScanned_ThenNoStrayEventLiterals()
    {
        Assert.Single(EventLiteralFindings("probe.cs", "audit(new { kind = \"fields\", changed });"));
        Assert.Empty(EventLiteralFindings("probe.cs", "Kind = \"vendors\"; // template kind constant"));
        var findings = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Purchasing")).SelectMany(f => EventLiteralFindings(Path.GetFileName(f), File.ReadAllText(f))).ToList();
        Assert.True(findings.Count == 0, "stray event literals: " + string.Join(", ", findings));
        var kinds = FindType("PurchasingEventKinds") ?? throw new Xunit.Sdk.XunitException("PurchasingEventKinds");
        var values = Consts(kinds);
        Assert.Contains("fields", values);
        Assert.Contains("preferred", values);
    }

    // ============================================================================ 3. PLT-29

    [Fact] // PLT-29 section 1: docs/api/versioning.md states v1 additive, /api/v2 reserved, 180 days of notice and the integrity exception; the changelog has an integrity entry for requisition approve
    public void PLT29_GivenPolicyDocs_WhenRead_ThenWrittenAndIntegrityEntry()
    {
        var policy = Path.Combine(RepoRoot, "docs", "api", "versioning.md");
        Assert.True(File.Exists(policy), "docs/api/versioning.md exists");
        var text = File.ReadAllText(policy);
        Assert.Contains("/api/v2", text, StringComparison.Ordinal);
        Assert.Contains("180", text, StringComparison.Ordinal);
        Assert.Contains("integrity", text, StringComparison.OrdinalIgnoreCase);
        var changelog = new[] { "CHANGELOG.md", "changelog.md" }.Select(n => Path.Combine(RepoRoot, "docs", "api", n)).FirstOrDefault(File.Exists);
        Assert.True(changelog is not null, "docs/api/CHANGELOG.md exists");
        var log = File.ReadAllText(changelog!);
        Assert.Matches(@"(?is)integrity.{0,400}requisition|requisition.{0,400}integrity", log);
    }

    public static bool NoticeOk(DateOnly deprecated, DateOnly sunset, int minDays = 180) => sunset.DayNumber - deprecated.DayNumber >= minDays;

    private static DateOnly? DateProp(object meta, params string[] names)
    {
        foreach (var p in meta.GetType().GetProperties().Where(p => names.Any(n => p.Name.Contains(n, StringComparison.OrdinalIgnoreCase))))
        {
            switch (p.GetValue(meta))
            {
                case DateOnly d: return d;
                case DateTime dt: return DateOnly.FromDateTime(dt);
                case DateTimeOffset dto: return DateOnly.FromDateTime(dto.UtcDateTime);
                case string s when DateOnly.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var ds): return ds;
            }
        }

        return null;
    }

    [Fact] // PLT-29-AC2: every endpoint carrying deprecation metadata keeps at least 180 days between Deprecation and Sunset; a 30-day probe fails (control)
    public async Task PLT29_AC2_GivenDeprecationMetadata_WhenRead_ThenAtLeast180DaysNotice()
    {
        Assert.False(NoticeOk(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)));
        Assert.True(NoticeOk(new DateOnly(2026, 12, 1), new DateOnly(2027, 6, 1)));
        var marked = (await EndpointsAsync()).Select(e => (e, Meta: e.Metadata.FirstOrDefault(m => m.GetType().Name.Contains("Deprecat", StringComparison.Ordinal) && m is not ObsoleteAttribute)))
            .Where(x => x.Meta is not null).ToList();
        Assert.True(marked.Count >= 1, "the deprecation metadata type exists and marks at least one endpoint");
        foreach (var (e, meta) in marked)
        {
            var since = DateProp(meta!, "Since", "Deprecat", "On");
            var sunset = DateProp(meta!, "Sunset");
            Assert.True(since is not null && sunset is not null && NoticeOk(since.Value, sunset.Value), $"{e.RoutePattern.RawText}: {since} -> {sunset}");
        }
    }

    private static string Template(string raw) => Regex.Replace(raw, @"\{([^}:=?]+)[^}]*\}", "{$1}").TrimEnd('/');

    private static bool Excluded(string raw) =>
        new[] { "/api/v1/operator", "/api/v1/auth", "/api/v1/account", "/api/v1/public", "/api/v1/openapi" }.Any(p => raw.StartsWith(p, StringComparison.Ordinal));

    [Fact] // PLT-29-AC3: the committed docs/api/openapi.v1.json is OpenAPI 3 and holds every mapped /api/v1 route (method + x-ww-permission + x-ww-key-allowed); no operator path
    public async Task PLT29_AC3_GivenCommittedDocument_WhenComparedWithRoutes_ThenEveryRouteCovered()
    {
        var path = Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json");
        Assert.True(File.Exists(path), "docs/api/openapi.v1.json is committed");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.StartsWith("3.", doc.RootElement.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        var paths = doc.RootElement.GetProperty("paths").EnumerateObject()
            .ToDictionary(p => Template(p.Name.StartsWith("/api/v1", StringComparison.Ordinal) ? p.Name : "/api/v1" + p.Name), p => p.Value.Clone());
        var problems = new List<string>();
        foreach (var e in (await EndpointsAsync()).Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1", StringComparison.Ordinal) && !Excluded(e.RoutePattern.RawText!)))
        {
            var key = Template(e.RoutePattern.RawText!);
            foreach (var m in e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                if (!paths.TryGetValue(key, out var item) || !item.TryGetProperty(m.ToLowerInvariant(), out var op)) problems.Add($"missing {m} {key}");
                else if (!op.TryGetProperty("x-ww-permission", out _) || !op.TryGetProperty("x-ww-key-allowed", out _)) problems.Add($"no x-ww-permission/x-ww-key-allowed {m} {key}");
            }
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problems, e.g. " + string.Join("; ", problems.Take(15)));
        Assert.DoesNotContain(paths.Keys, k => k.StartsWith("/api/v1/operator", StringComparison.Ordinal));
    }

    [Fact] // PLT-29-AC4: if Wrenchwell.Api references Microsoft.AspNetCore.OpenApi, docs/licence-register.md holds rows for it and for Microsoft.OpenApi; otherwise no OpenAPI package is referenced (D16 fallback)
    public void PLT29_AC4_GivenOpenApiDependency_WhenChecked_ThenLicenceRowsOrFallback()
    {
        var csproj = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Api", "Wrenchwell.Api.csproj"));
        var register = File.ReadAllText(Path.Combine(RepoRoot, "docs", "licence-register.md"));
        if (csproj.Contains("Microsoft.AspNetCore.OpenApi", StringComparison.Ordinal))
        {
            Assert.Contains("Microsoft.AspNetCore.OpenApi", register, StringComparison.Ordinal);
            Assert.Matches(@"Microsoft\.OpenApi\b", register);
        }
        else
        {
            Assert.DoesNotContain("Swashbuckle", csproj, StringComparison.Ordinal);
            Assert.DoesNotContain("NSwag", csproj, StringComparison.Ordinal);
        }
    }

    // ============================================================================ 4. PLT-30

    [Fact] // PLT-30-AC7 / C-09: IWebhookPushDispatcher exists and its only implementation is DisabledWebhookPushDispatcher; docs/security/webhook-push-design.md exists; the seed sets push_enabled false
    public void PLT30_AC7_GivenPushSeam_WhenReflected_ThenOnlyTheDisabledDispatcher()
    {
        var seam = FindType("IWebhookPushDispatcher");
        Assert.True(seam is { IsInterface: true }, "IWebhookPushDispatcher interface exists");
        var impls = AllTypes().Where(t => t.IsClass && !t.IsAbstract && seam!.IsAssignableFrom(t)).Select(t => t.Name).Distinct().ToList();
        Assert.Equal(new[] { "DisabledWebhookPushDispatcher" }, impls);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "security", "webhook-push-design.md")), "docs/security/webhook-push-design.md exists");
        var seed = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json"));
        Assert.Matches(@"""key""\s*:\s*""(webhooks\.)?push_enabled""\s*,\s*""bool""\s*:\s*false", seed);
    }

    [Fact] // PLT-30-AC7: the Reporting module (and contracts) holds no outbound HTTP client or absolute-URL call; a probe with new HttpClient( is flagged (control)
    public void PLT30_AC7_GivenReportingSource_WhenScanned_ThenNoOutboundClient()
    {
        Assert.NotEmpty(NoEgressAndNoLicenceTests.PhoneHomeFindings("var http = new HttpClient();", "probe.cs"));
        var files = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting")).Concat(CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting.Contracts"))).ToList();
        Assert.True(files.Count >= 10, $"the Reporting sources are scanned ({files.Count})");
        var findings = files.SelectMany(f => NoEgressAndNoLicenceTests.PhoneHomeFindings(File.ReadAllText(f), Path.GetFileName(f))).ToList();
        findings.AddRange(files.Where(f => Regex.IsMatch(StripCs(File.ReadAllText(f)), @"\bHttpClient\b|SendAsync\(\s*new\s+HttpRequestMessage")).Select(f => Path.GetFileName(f)));
        Assert.True(findings.Count == 0, "outbound HTTP in Reporting: " + string.Join("; ", findings));
    }

    // ============================================================================ 5. operator boundary (PLT-32, RPT-21-AC8, RPT-17-AC8) and the summary builder

    [Fact] // PLT-32-AC3 (OperatorBoundaryTests extension): GET/POST /api/v1/operator/sandboxes and POST .../{id}/reset exist and are operator realm; no tenant-realm route has "sandbox" in its path
    public async Task PLT32_AC3_GivenRoutes_WhenEnumerated_ThenSandboxesOperatorRealmOnly()
    {
        var endpoints = await EndpointsAsync();
        var sandbox = endpoints.Where(e => e.RoutePattern.RawText!.Contains("sandbox", StringComparison.OrdinalIgnoreCase)).ToList();
        string M(RouteEndpoint e) => string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []);
        Assert.Contains(sandbox, e => e.RoutePattern.RawText == "/api/v1/operator/sandboxes" && M(e).Contains("POST", StringComparison.Ordinal));
        Assert.Contains(sandbox, e => e.RoutePattern.RawText == "/api/v1/operator/sandboxes" && M(e).Contains("GET", StringComparison.Ordinal));
        Assert.Contains(sandbox, e => Regex.IsMatch(e.RoutePattern.RawText!, @"^/api/v1/operator/sandboxes/\{id[^}]*\}/reset$"));
        Assert.All(sandbox, e =>
        {
            Assert.StartsWith("/api/v1/operator/", e.RoutePattern.RawText!, StringComparison.Ordinal);
            Assert.NotNull(e.Metadata.GetMetadata<RequireOperatorAttribute>());
        });
    }

    [Fact] // RPT-21-AC8 / RPT-17-AC8: the operator endpoints and the operator module name no Reporting service (the hosted operator has no path to summaries or packets)
    public void RPT21_AC8_GivenOperatorSources_WhenScanned_ThenNoReportingService()
    {
        var files = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Platform")).Append(Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "OperatorEndpoints.cs")).ToList();
        var bad = files.Where(f => Regex.IsMatch(StripCs(File.ReadAllText(f)), @"\b(ReportAccess|ExecSummary\w*|ReportSchedule\w*|RecordPacket\w*|SavedReportService|DashboardService)\b"))
            .Select(Path.GetFileName).ToList();
        Assert.True(bad.Count == 0, "operator code naming Reporting services: " + string.Join(", ", bad));
        Assert.Matches(@"\bReportAccess\b","var x = sp.GetRequiredService<ReportAccess>();"); // control
    }

    /// <summary>Numeric literals other than 0 and 1 (string literals blanked first), and "* 100" / "/ 100" arithmetic, outside attributes and usings.</summary>
    public static List<string> ArithmeticFindings(string source) =>
        [.. StripCs(source).Split('\n').Select((l, i) => (Line: Regex.Replace(l, @"""(?:[^""\\]|\\.)*""", "\"\""), No: i + 1))
            .Where(x => !Regex.IsMatch(x.Line, @"^\s*(\[|using\b|namespace\b)"))
            .Where(x => Regex.Matches(x.Line, @"(?<![\w.])\d+(?:\.\d+)?[mMdDfF]?(?![\w.])").Any(m => !Regex.IsMatch(m.Value, @"^[01][mMdDfF]?$"))
                || Regex.IsMatch(x.Line, @"[*/]\s*100\b"))
            .Select(x => $"line {x.No}: {x.Line.Trim()}")];

    [Fact] // RPT-21-AC7: ExecSummaryBuilder reads snapshots only: no KPI arithmetic or threshold literal (other than 0 and 1); a probe with an inline percentage is flagged (control)
    public void RPT21_AC7_GivenExecSummaryBuilder_WhenScanned_ThenNoSecondDerivation()
    {
        Assert.NotEmpty(ArithmeticFindings("var pct = done / due * 100;"));
        Assert.NotEmpty(ArithmeticFindings("if (value > 0.85m) rag = \"off\";"));
        var file = CsFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting")).FirstOrDefault(f => Path.GetFileName(f).StartsWith("ExecSummaryBuilder", StringComparison.Ordinal));
        Assert.True(file is not null, "Wrenchwell.Modules.Reporting/ExecSummaryBuilder*.cs exists");
        var findings = ArithmeticFindings(File.ReadAllText(file!));
        Assert.True(findings.Count == 0, "KPI arithmetic or literals in ExecSummaryBuilder: " + string.Join("; ", findings.Take(10)));
    }

    // ============================================================================ 6. events

    [Fact] // digest (a): the R4 events are registered (ReportingEvents; imports.onboarding.* in a constants class) and catalogued in docs/audit/event-catalog.md
    public void Contract_GivenR4Events_WhenScanned_ThenRegisteredAndCatalogued()
    {
        var reporting = FindType("ReportingEvents") ?? throw new Xunit.Sdk.XunitException("ReportingEvents");
        var registered = Consts(reporting).ToHashSet();
        var everywhere = AllTypes().Where(t => t.IsAbstract && t.IsSealed).SelectMany(Consts).ToHashSet();
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var problems = new List<string>();
        foreach (var name in new[]
                 {
                     "reporting.schedule.created", "reporting.schedule.paused", "reporting.schedule.resumed", "reporting.schedule.retired", "reporting.delivery.recorded",
                     "reporting.packet.created", "reporting.packet.downloaded", "reporting.packet.failed", "reporting.packet.cancelled", "reporting.webhook.subscribed",
                     "reporting.webhook.revoked", "reporting.webhook.paused", "reporting.webhook.resumed", "reporting.webhook.rotated", "reporting.webhook.requeued",
                     "reporting.webhook.edited", "reporting.webhook.event_dead", "reporting.sandbox.created", "reporting.sandbox.reset",
                 })
        {
            if (!registered.Contains(name)) problems.Add($"{name}: not in ReportingEvents");
            if (!catalog.Contains(name, StringComparison.Ordinal)) problems.Add($"{name}: not in event-catalog.md");
        }

        foreach (var name in new[] { "imports.onboarding.updated", "imports.onboarding.done" })
        {
            if (!everywhere.Contains(name)) problems.Add($"{name}: no constant");
            if (!catalog.Contains(name, StringComparison.Ordinal)) problems.Add($"{name}: not in event-catalog.md");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
