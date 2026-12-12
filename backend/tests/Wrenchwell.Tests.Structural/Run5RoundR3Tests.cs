using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 5 round R3a structural checks (r3_design.md, binding): written before the code, so everything new is reached through SQL text, source
/// text, csproj XML and reflection BY NAME; this file compiles today and fails red until the round exists.
/// 1. M062_Vendors.sql / M063_Purchasing.sql: every new table ENABLE + FORCE RLS with ww_tenant_isolation, REVOKE from PUBLIC, no DELETE/TRUNCATE
///    grant, tg_reject_delete, primary key leading with org_id, UUIDv7 id; the append-only tables SELECT, INSERT only; the one-preferred,
///    one-open-auto-draft, idempotent-PO and receipt idempotency uniques; a send reference never holding "@"; no floating point.
/// 2. PurchasingEvents: every constant purchasing.entity.transition (three segments, lower snake), unique, the contract names present, each
///    written by product code outside the constants class.
/// 3. The Purchasing module references only SharedKernel, Data and *.Contracts (ModuleReferenceTests.Violations), has no mail or PDF library
///    (package or source) and no outbound client (the PLT-42 phone-home scan).
/// 4. Routes: every /api/v1/purchasing route carries Requires(purchasing, verb); every POST there (and POST /inventory/reorder/drafts) carries the
///    operation-id marker; no DELETE route.
/// 5. The reorder job never calls an approve, submit, order or send method (source scan of the InventoryReorderJobs class) and does call the
///    draft upsert.
/// 6. SchemaCatalogExtras lists the M062/M063 tables; the lock file and Migrations.cs carry M062 and M063.
/// </summary>
public sealed class Run5RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] M062Tables = ["vendor", "vendor_contact", "vendor_insurance_certificate", "part_vendor", "part_price"];

    private static readonly string[] M063Tables =
    [
        "requisition", "requisition_line", "requisition_decision", "purchase_order", "purchase_order_line", "purchase_order_revision",
        "purchase_order_send_record", "po_receipt", "po_receipt_line",
    ];

    private static readonly string[] AppendOnly = ["part_price", "requisition_decision", "purchase_order_revision", "purchase_order_send_record", "po_receipt"];

    public static TheoryData<string> Tables() => new(M062Tables.Concat(M063Tables).ToArray());

    public static TheoryData<string> AppendOnlyTables() => new(AppendOnly);

    /// <summary>The PurchasingEvents registry names of the contract (section 3).</summary>
    private static readonly string[] ContractEvents =
    [
        "purchasing.vendor.created", "purchasing.vendor.updated", "purchasing.vendor.deactivated", "purchasing.vendor.insurance_expired",
        "purchasing.requisition.created", "purchasing.requisition.submitted", "purchasing.requisition.approved", "purchasing.requisition.rejected",
        "purchasing.requisition.changed", "purchasing.requisition.ordered", "purchasing.requisition.cancelled",
        "purchasing.order.created", "purchasing.order.approved", "purchasing.order.sent", "purchasing.order.revised", "purchasing.order.received_partial",
        "purchasing.order.received", "purchasing.order.closed", "purchasing.order.cancelled",
        "purchasing.receipt.created", "purchasing.receipt.held", "purchasing.receipt.accepted", "purchasing.receipt.returned",
        "purchasing.export.created", "purchasing.price.recorded",
    ];

    // ------------------------------------------------------------------------------------------- helpers

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static string Migration(string prefix)
    {
        var file = Directory.Exists(SqlDir) ? Directory.GetFiles(SqlDir, prefix + "_*.sql").SingleOrDefault() : null;
        Assert.True(file is not null, $"{prefix} migration exists under Migrations/Sql");
        return StripSqlComments(File.ReadAllText(file!).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    /// <summary>M062 and M063 as one text (a table, its grants and its triggers may sit in either, e.g. part_price's receipt key in M063).</summary>
    private static string R3Sql => Migration("M062") + "\n" + Migration("M063");

    private static string TableBlock(string sql, string table)
    {
        var m = Regex.Match(sql, @"CREATE TABLE app\." + table + @" \((.*?)\n\);", RegexOptions.Singleline);
        Assert.True(m.Success, $"M062/M063 creates app.{table}");
        return m.Groups[1].Value;
    }

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static Type? FindType(string name, params string[] assemblies)
    {
        _ = typeof(Program);
        foreach (var asm in assemblies)
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    private static (string Field, string Value)[] Consts(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (f.Name, (string)f.GetRawConstantValue()!))];

    private static string StripCsComments(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    // ============================================================================ 1. M062 / M063 SQL

    [Theory] // CO-1-AC8 / section 1: each R3 table ENABLE + FORCE RLS with the ww_tenant_isolation policy, REVOKE from PUBLIC
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenM062M063_WhenTableRead_ThenForceRlsAndTenantPolicy(string table)
    {
        var sql = R3Sql;
        _ = TableBlock(sql, table);
        Assert.Matches(@"ALTER TABLE app\." + table + @" ENABLE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"ALTER TABLE app\." + table + @" FORCE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"CREATE POLICY ww_tenant_isolation ON app\." + table + @" AS PERMISSIVE FOR ALL TO ww_app USING \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\) WITH CHECK \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\);", sql);
        Assert.Matches(@"REVOKE ALL ON app\." + table + @" FROM PUBLIC;", sql);
    }

    [Theory] // INV-01-AC7 / section 1: no DELETE (nor TRUNCATE, nor ALL) is granted on any R3 table; tg_reject_delete stops a role that bypasses the grants
    [MemberData(nameof(Tables))]
    public void INV01_AC7_GivenM062M063_WhenGrantsRead_ThenNoDeleteGrant(string table)
    {
        var sql = R3Sql;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\." + table + @" TO ww_app;").Select(m => m.Groups[1].Value).ToList();
        Assert.True(grants.Count >= 1, $"app.{table} is granted to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(@"\b(DELETE|TRUNCATE|ALL)\b", g));
        Assert.Matches(@"CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\." + table + @"\b", sql);
    }

    [Theory] // section 1: composite primary key leading with org_id; the id column is UUIDv7-checked
    [MemberData(nameof(Tables))]
    public void Section1_GivenM062M063_WhenTableRead_ThenPrimaryKeyLeadsWithOrgIdAndIdIsUuidV7(string table)
    {
        var sql = R3Sql;
        var block = TableBlock(sql, table);
        var inline = Regex.Match(block, @"PRIMARY KEY \(([^)]*)\)");
        var pk = inline.Success ? inline.Groups[1].Value : Regex.Match(sql, @"ALTER TABLE app\." + table + @" ADD CONSTRAINT \w+ PRIMARY KEY \(([^)]*)\)").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(pk), $"app.{table} has a primary key");
        Assert.StartsWith("org_id,", pk.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Matches(@"(?m)^\s*org_id uuid NOT NULL", block);
        Assert.Matches(@"(?m)^\s*id uuid CHECK \(uuid_extract_version\(id\) = 7\)", block);
    }

    [Theory] // section 1 (APPEND-ONLY): ww_app is granted SELECT, INSERT only on the append-only tables
    [MemberData(nameof(AppendOnlyTables))]
    public void Section1_GivenAppendOnlyTable_WhenGrantsRead_ThenSelectInsertOnly(string table)
    {
        var grants = Regex.Matches(R3Sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\." + table + @" TO ww_app;").Select(m => m.Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal)).ToList();
        Assert.Equal(["SELECT,INSERT"], grants);
    }

    [Fact] // INV-22-AC2 / D14: one preferred active link per part (partial unique on (org_id, part_id) WHERE preferred AND active); one live link per (part, vendor)
    public void INV22_AC2_GivenM062_WhenPartVendorRead_ThenOnePreferredUnique()
    {
        var sql = R3Sql;
        _ = TableBlock(sql, "part_vendor");
        Assert.Matches(@"UNIQUE INDEX \w+ ON app\.part_vendor \(\s*org_id,\s*part_id\s*\)\s*WHERE\s*\(?\s*preferred\s+AND\s+active\s*\)?", sql);
        Assert.Matches(@"UNIQUE INDEX \w+ ON app\.part_vendor \(\s*org_id,\s*part_id,\s*vendor_id\s*\)\s*WHERE\s*\(?\s*active\s*\)?", sql);
    }

    [Fact] // INV-22-AC4: part_price source is receipt|manual|import; the price is numeric(14,4) and never negative; an update-reject trigger exists
    public void INV22_AC4_GivenM062_WhenPartPriceRead_ThenSourcesAndUpdateReject()
    {
        var sql = R3Sql;
        var block = TableBlock(sql, "part_price");
        Assert.Matches(@"'receipt'\s*,\s*'manual'\s*,\s*'import'", block);
        Assert.Matches(@"unit_price_usd numeric\(14,\s?4\)[^\n]*>= 0", block);
        Assert.Matches(@"CREATE TRIGGER \w+ BEFORE UPDATE ON app\.part_price\b", sql);
    }

    [Fact] // F-06 / INV-20-AC5: one open auto draft per (site, preferred vendor): partial unique on requisition (org_id, site_id, vendor_id) WHERE source reorder_draft AND state draft; direct needs a work order
    public void INV20_AC5_GivenM063_WhenRequisitionRead_ThenOneOpenAutoDraftAndDirectNeedsOrder()
    {
        var sql = R3Sql;
        var block = TableBlock(sql, "requisition");
        Assert.Matches(@"UNIQUE INDEX \w+ ON app\.requisition \(\s*org_id,\s*site_id,\s*vendor_id\s*\)\s*(NULLS\s+NOT\s+DISTINCT\s*)?WHERE\s*\(?\s*source\s*=\s*'reorder_draft'\s+AND\s+state\s*=\s*'draft'\s*\)?", sql);
        Assert.Matches(@"'draft'\s*,\s*'submitted'\s*,\s*'approved'\s*,\s*'rejected'\s*,\s*'changed'\s*,\s*'ordered'\s*,\s*'cancelled'", block);
        Assert.Matches(@"kind\s*<>\s*'direct'\s+OR\s+work_order_id\s+IS\s+NOT\s+NULL", sql);
    }

    [Fact] // PO1 idempotent create: partial unique on purchase_order (org_id, requisition_id, vendor_id, ship_to_storeroom_id) WHERE state <> 'cancelled'; po_receipt idempotency_key unique per org
    public void INV24_PO1_GivenM063_WhenOrderAndReceiptRead_ThenIdempotencyUniques()
    {
        var sql = R3Sql;
        Assert.Matches(@"UNIQUE INDEX \w+ ON app\.purchase_order \(\s*org_id,\s*requisition_id,\s*vendor_id,\s*ship_to_storeroom_id\s*\)\s*WHERE\s*\(?\s*state\s*<>\s*'cancelled'\s*\)?", sql);
        Assert.Matches(@"UNIQUE\s*\(\s*org_id,\s*idempotency_key\s*\)|UNIQUE INDEX \w+ ON app\.po_receipt \(\s*org_id,\s*idempotency_key\s*\)", sql);
        Assert.Matches(@"'held'\s*,\s*'accepted'\s*,\s*'returned'", TableBlock(sql, "po_receipt_line"));
        Assert.Matches(@"'over_receipt'\s*,\s*'price_variance'\s*,\s*'work_order_closed'", TableBlock(sql, "po_receipt_line"));
    }

    [Fact] // INV-24-AC2 / section 1: a send record's method is printed|handed_over|emailed_outside and its reference can never be an email address (CHECK reference !~ '@')
    public void INV24_AC2_GivenM063_WhenSendRecordRead_ThenMethodsAndNoEmailReference()
    {
        var block = TableBlock(R3Sql, "purchase_order_send_record");
        Assert.Matches(@"'printed'\s*,\s*'handed_over'\s*,\s*'emailed_outside'", block);
        // Developer (K224): the CHECK may sit in the table block or in an ALTER TABLE ... ADD CONSTRAINT on the same table
        Assert.True(Regex.IsMatch(block, @"reference\s*!~\s*'@'")
                    || Regex.IsMatch(R3Sql, @"ALTER TABLE app\.purchase_order_send_record ADD CONSTRAINT \w+ CHECK \([^;]*reference\s*!~\s*'@'"),
            "send record reference CHECK refuses '@'");
    }

    [Fact] // INV-01-AC6 / CO-1-AC5: M062/M063 use no double precision, real or float type; detector control: numeric(18,4) and numeric(14,4) are present
    public void INV01_AC6_GivenM062M063_WhenScanned_ThenNoFloatingPointSqlType()
    {
        var sql = R3Sql;
        var noStrings = Regex.Replace(sql, "'[^']*'", "''");
        Assert.DoesNotMatch(new Regex(@"\b(double precision|real|float4|float8|float)\b", RegexOptions.IgnoreCase), noStrings);
        Assert.Matches(@"numeric\(18,\s?4\)", sql);
        Assert.Matches(@"numeric\(14,\s?4\)", sql);
    }

    // ============================================================================ 2. PurchasingEvents

    [Fact] // section 3: every PurchasingEvents constant is purchasing.entity.transition (three segments, lower snake), unique, and the contract names exist
    public void Section3_GivenPurchasingEvents_WhenReflected_ThenThreeSegmentsUniqueAndContractNames()
    {
        var t = FindType("PurchasingEvents", "Wrenchwell.Modules.Purchasing.Contracts", "Wrenchwell.Modules.Purchasing");
        Assert.True(t is not null, "PurchasingEvents exists (Wrenchwell.Modules.Purchasing.Contracts)");
        var values = Consts(t!).Select(c => c.Value).ToList();

        Assert.All(ContractEvents, n => Assert.Contains(n, values));
        Assert.All(values, v => Assert.Matches(@"^purchasing\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", v));
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact] // registry rule: every PurchasingEvents constant is written by product code (PurchasingEvents.Field) outside the constants class; no stray literal of a purchasing name
    public void Section3_GivenBackendSource_WhenScanned_ThenEveryPurchasingEventIsUsed()
    {
        var t = FindType("PurchasingEvents", "Wrenchwell.Modules.Purchasing.Contracts", "Wrenchwell.Modules.Purchasing");
        Assert.True(t is not null, "PurchasingEvents exists");
        var consts = Consts(t!);
        var files = SourceFiles(Src).Select(f => (Path: f, Text: File.ReadAllText(f))).Where(f => !Regex.IsMatch(f.Text, @"\bclass\s+PurchasingEvents\b")).ToList();

        // Developer (K224): names listed in PurchasingEvents.Later are written in their later round (import: R4)
        var later = (t!.GetField("Later")?.GetValue(null) as IReadOnlyList<string>) ?? [];
        var unused = consts.Where(c => !later.Contains(c.Value)).Where(c => !files.Any(f => Regex.IsMatch(f.Text, @"\bPurchasingEvents\." + c.Field + @"\b"))).Select(c => c.Value).ToList();
        Assert.True(unused.Count == 0, "purchasing audit names never written by product code: " + string.Join(", ", unused));
        var strays = files.SelectMany(f => consts.Where(c => f.Text.Contains('"' + c.Value + '"', StringComparison.Ordinal)).Select(c => $"{Path.GetRelativePath(Src, f.Path)}: {c.Value}")).ToList();
        Assert.True(strays.Count == 0, "purchasing audit literals outside PurchasingEvents: " + string.Join("; ", strays));
    }

    // ============================================================================ 3. the Purchasing module

    private static string PurchasingDir => Path.Combine(Src, "Wrenchwell.Modules.Purchasing");

    private static string PurchasingCsproj => Path.Combine(PurchasingDir, "Wrenchwell.Modules.Purchasing.csproj");

    [Fact] // section 3 / O10: Wrenchwell.Modules.Purchasing exists and references only SharedKernel, Data and *.Contracts (its own and Inventory's among them)
    public void Section3_GivenPurchasingModule_WhenReferencesRead_ThenOnlyKernelDataAndContracts()
    {
        Assert.True(File.Exists(PurchasingCsproj), "Wrenchwell.Modules.Purchasing.csproj exists");
        var xml = File.ReadAllText(PurchasingCsproj);

        Assert.Empty(ModuleReferenceTests.Violations("Wrenchwell.Modules.Purchasing", xml));
        var refs = XDocument.Parse(xml).Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension(((string?)r.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToList();
        Assert.Contains("Wrenchwell.Modules.Purchasing.Contracts", refs);
        Assert.Contains("Wrenchwell.Modules.Inventory.Contracts", refs);
        Assert.DoesNotContain("Wrenchwell.Modules.Inventory", refs);
        Assert.DoesNotContain("Wrenchwell.Modules.Work", refs);
    }

    private static readonly Regex MailOrPdfPackage = new(@"(?i)(MailKit|MimeKit|FluentEmail|SendGrid|Mailgun|Postmark|AWSSDK\.SimpleEmail|QuestPDF|PdfSharp|iText|itext7|DinkToPdf|wkhtmltopdf|PuppeteerSharp|Playwright|SelectPdf|IronPdf|Syncfusion\.Pdf|Aspose\.Pdf|PDFsharp|\bPdf\w*)");

    private static readonly Regex MailOrPdfSource = new(@"(?i)(\bSmtpClient\b|\bMailMessage\b|\bMailKit\b|\bMimeKit\b|\bQuestPDF\b|\bPdfDocument\b|\bPdfWriter\b|\bHtmlToPdf\b)");

    [Fact] // INV-24-AC2 / RS4: the Purchasing projects take no mail or PDF package and their source never builds a mail message or a PDF; the PLT-42 phone-home scan finds no outbound client there
    public void INV24_AC2_GivenPurchasingSource_WhenScanned_ThenNoMailNoPdfNoEgress()
    {
        var dirs = Directory.Exists(Src) ? Directory.GetDirectories(Src, "Wrenchwell.Modules.Purchasing*") : [];
        Assert.True(dirs.Length >= 1, "the Purchasing module exists (detector control)");
        var packages = dirs.SelectMany(d => Directory.GetFiles(d, "*.csproj"))
            .SelectMany(p => XDocument.Parse(File.ReadAllText(p)).Descendants("PackageReference").Select(r => (string?)r.Attribute("Include") ?? string.Empty)).ToList();
        var mailOrPdf = packages.Where(p => MailOrPdfPackage.IsMatch(p)).ToList();
        Assert.True(mailOrPdf.Count == 0, "mail or PDF packages: " + string.Join(", ", mailOrPdf));

        var files = dirs.SelectMany(d => SourceFiles(d)).ToList();
        Assert.NotEmpty(files);
        var findings = files.SelectMany(f =>
        {
            var text = StripCsComments(File.ReadAllText(f));
            var rel = Path.GetRelativePath(Src, f);
            return MailOrPdfSource.Matches(text).Select(m => $"{rel}: {m.Value}").Concat(NoEgressAndNoLicenceTests.PhoneHomeFindings(text, rel));
        }).ToList();
        Assert.True(findings.Count == 0, "mail, PDF or outbound code in Purchasing: " + string.Join("; ", findings));
    }

    [Theory] // detector control for the mail / PDF scanners
    [InlineData("MailKit", true)]
    [InlineData("QuestPDF", true)]
    [InlineData("Npgsql", false)]
    [InlineData("Microsoft.EntityFrameworkCore", false)]
    public void INV24_AC2_GivenProbePackage_WhenScanned_ThenFlagged(string package, bool flagged) => Assert.Equal(flagged, MailOrPdfPackage.IsMatch(package));

    [Theory] // detector control for the source scanner: building a mail message is flagged; the copy rule "Wrenchwell does not send anything" is not
    [InlineData("using var smtp = new SmtpClient(host);", true)]
    [InlineData("var doc = new PdfDocument();", true)]
    [InlineData("const string Note = \"This records that you sent it. Wrenchwell does not send anything to the vendor.\";", false)]
    public void INV24_AC2_GivenProbeSource_WhenScanned_ThenFlagged(string source, bool flagged) => Assert.Equal(flagged, MailOrPdfSource.IsMatch(source));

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

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    }

    private static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;

    private static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;

    private static bool HasOperationIdMarker(Endpoint e) =>
        e.Metadata.Any(m => m is not null && (m.GetType().Name.Contains("OperationId", StringComparison.Ordinal) || m.GetType().Name.Contains("ClientOperation", StringComparison.Ordinal)));

    private const string Pur = "^/api/v1/purchasing(/|$)";

    [Fact] // section 3: every /api/v1/purchasing route is not public and carries Requires(purchasing, verb); the contract's main routes exist
    public async Task Section3_GivenApiHost_WhenPurchasingRoutesEnumerated_ThenEachRequiresAPurchasingVerb()
    {
        var routes = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), Pur)).ToList();
        foreach (var p in new[] { "/purchasing/vendors$", "/purchasing/requisitions$", "/purchasing/requisitions/{[A-Za-z]+(:guid)?}/approve$", "/purchasing/orders/{[A-Za-z]+(:guid)?}/receipts$",
                     "/purchasing/orders/{[A-Za-z]+(:guid)?}/print$", "/purchasing/receipt-lines/{[A-Za-z]+(:guid)?}/approve$" })
            Assert.True(routes.Any(r => Regex.IsMatch(Raw(r), "^/api/v1" + p)), $"route {p} exists");

        var bad = routes.Where(r => r.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>() is not null
                                    || r.Metadata.GetMetadata<RequirePermissionAttribute>() is not { Area: "purchasing" }).Select(Raw).ToList();
        Assert.True(bad.Count == 0, "purchasing routes without Requires(purchasing, verb): " + string.Join(", ", bad));
    }

    [Fact] // section 3 / INV-20-AC10: every state-changing purchasing POST (and POST /inventory/reorder/drafts) carries the operation-id marker; control: GET routes do not; no DELETE route
    public async Task Section3_GivenApiHost_WhenPurchasingPostsEnumerated_ThenOperationIdMarkerOnEach()
    {
        var endpoints = await EndpointsAsync();
        var posts = endpoints.Where(x => Is(x, "POST") && (Regex.IsMatch(Raw(x), Pur) || Regex.IsMatch(Raw(x), "^/api/v1/inventory/reorder/drafts$"))).ToList();

        Assert.True(posts.Count >= 25, $"the purchasing POST routes exist ({posts.Count}: {string.Join(", ", posts.Select(Raw))})");
        Assert.Contains(posts, x => Regex.IsMatch(Raw(x), "^/api/v1/inventory/reorder/drafts$"));
        var missing = posts.Where(x => !HasOperationIdMarker(x)).Select(Raw).ToList();
        Assert.True(missing.Count == 0, "state-changing purchasing routes without the operation-id marker: " + string.Join(", ", missing));
        var purchasing = endpoints.Where(x => Regex.IsMatch(Raw(x), Pur)).ToList();
        Assert.DoesNotContain(purchasing, x => Is(x, "DELETE"));
        Assert.All(purchasing.Where(x => Is(x, "GET")), r => Assert.False(HasOperationIdMarker(r), $"a read route needs no operation id: {Raw(r)}"));
    }

    // ============================================================================ 5. the reorder job never decides

    private static readonly Regex DecidingCall = new(
        @"\.\s*(Approve|Submit|Resubmit|Reject|Order(?!By)|CreateOrders?|CreatePurchaseOrders?|RecordPurchase)\w*Async\s*\(", RegexOptions.Compiled);

    [Fact] // INV-20-AC7 / section 4: the InventoryReorderJobs source, with the ReorderService sweep it delegates to, calls the draft upsert and never an approve, submit, reject, order or record-purchase method
    public void INV20_AC7_GivenReorderJobSource_WhenScanned_ThenNoDecidingCall()
    {
        var files = SourceFiles(Src).Select(f => StripCsComments(File.ReadAllText(f))).ToList();
        var job = files.FirstOrDefault(t => Regex.IsMatch(t, @"\bclass\s+InventoryReorderJobs?\b"));
        Assert.True(job is not null, "the InventoryReorderJobs class exists (Hosting/InventoryReorderJobs.cs)");
        var sweep = files.FirstOrDefault(t => Regex.IsMatch(t, @"\bclass\s+ReorderService\b")) ?? string.Empty;
        var body = job![Regex.Match(job, @"\bclass\s+InventoryReorderJobs?\b").Index..] + "\n" + sweep;

        Assert.Contains("UpsertReorderDraftAsync", body, StringComparison.Ordinal); // detector control: the job makes drafts
        var calls = DecidingCall.Matches(body).Select(m => m.Value).ToList();
        Assert.True(calls.Count == 0, "the reorder job calls a deciding method: " + string.Join(", ", calls));
    }

    [Theory] // detector control for the deciding-call scan
    [InlineData("await requisitions.ApproveAsync(id, req, ct);", 1)]
    [InlineData("await svc.SubmitAsync(id, null, ct);", 1)]
    [InlineData("await orders.CreateOrdersAsync(id, ct);", 1)]
    [InlineData("await drafts.UpsertReorderDraftAsync(site, vendor, lines, true, ct);", 0)]
    [InlineData("var rows = await suggestions.SuggestAsync(null, null, null, true, ct);", 0)]
    [InlineData("var byVendor = rows.OrderBy(r => r.VendorName).ToList();", 0)]
    public void INV20_AC7_GivenProbeSource_WhenScanned_ThenFlagged(string source, int expected) => Assert.Equal(expected, DecidingCall.Matches(source).Count);

    // ============================================================================ 6. catalog and lock file

    [Theory] // CO-1-AC8 (G1, NC-4): SchemaCatalogExtras lists every R3 table with its migration group and a non-null org_id
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenSchemaCatalogExtras_WhenRead_ThenR3TableListed(string table)
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == table);
        Assert.True(fact is not null, $"SchemaCatalogExtras lists app.{table}");
        Assert.Equal(M062Tables.Contains(table) ? "M062" : "M063", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull, $"app.{table} carries a non-null org_id");
    }

    [Fact] // CO-1-AC10: migrations.lock.json lists M062 and M063 and Migrations.cs carries their classes
    public void CO1_AC10_GivenLockFile_WhenRead_ThenM062AndM063Listed()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var keys = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M062_Vendors.sql", keys);
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M063_Purchasing.sql", keys);
        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        Assert.Contains("[Migration(\"20261107000062_M062_Vendors\")]", migrations, StringComparison.Ordinal);
        Assert.Contains("[Migration(\"20261107000063_M063_Purchasing\")]", migrations, StringComparison.Ordinal);
    }
}
