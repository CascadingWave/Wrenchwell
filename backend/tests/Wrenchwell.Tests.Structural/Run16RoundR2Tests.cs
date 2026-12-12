using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 round R2 (INV-25, 25a, 25b, 25c: light vendor invoices; Functional Spec R2 sections 3, 5, 6, 10, 11; RE8 numbering M289, M290; F1811)
/// structural checks, red first (QA). Missing files make a test FAIL with a message. Every scanner has a planted control. QA seams:
/// S1. Tables: app.vendor_invoice and app.vendor_invoice_line are each created by exactly one migration with a composite primary key (org_id, id),
///     FORCE ROW LEVEL SECURITY with ww_tenant_isolation, no DELETE grant to ww_app and the delete and truncate refusals. vendor_invoice: SELECT,
///     INSERT, UPDATE; the row-version trigger and its rules trigger (WW001); invoice_number_key generated from lower(btrim(invoice_number));
///     partial unique uq_vendor_invoice_number (org_id, vendor_id, invoice_number_key) WHERE state = 'recorded'; unique (org_id, idempotency_key);
///     the totals CHECK; the vendor = PO vendor trigger (F1811). vendor_invoice_line: SELECT, INSERT only; tg_reject_update; the PO line check (F1811).
/// S2. Registration: Migrations.cs classes and migrations.lock.json lines for M289 and M290; a SchemaCatalogExtras row (org_id, FORCE RLS) per table;
///     a system-seed record type per table (purge false; vendor_invoice follows purchase_order by purchase_order_id; the line follows vendor_invoice).
/// S3. Events: purchasing.invoice.recorded, purchasing.invoice.document_attached, purchasing.invoice.voided are consts of PurchasingEvents, in
///     PurchasingEvents.All, not in Later, three segments, backticked rows of docs/audit/event-catalog.md, and written by product code.
/// S4. Routes: the seven spec-5 routes are mapped and carry .Requires(Areas.Purchasing, ...); none is .Public; no DELETE route on invoices.
/// S5. No float or double in the invoice service (PurchaseOrderInvoices.cs) or InvoiceMath.cs.
/// S6. Information only (spec 4.1 rule 8, 12; P7): PurchaseOrderInvoices.cs names no IStockService, StockLedger, PartCost*, WorkOrderPartLine,
///     PriceHistory or PartPrice; ReceivingService.cs never reads invoice data (no VendorInvoice).
/// </summary>
public sealed class Run16RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Purchasing => Path.Combine(Src, "Wrenchwell.Modules.Purchasing");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static List<(string Name, string Text)> Migrations() =>
        [.. Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql").Select(f => (Path.GetFileName(f), StripSql(File.ReadAllText(f))))];

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    // ============================================================================ S1 tables

    private static string CreatingMigration(string table)
    {
        var m = Migrations().Where(f => Regex.IsMatch(f.Text, $@"CREATE TABLE app\.{table}\s*\(")).ToList();
        Assert.True(m.Count == 1, $"exactly one migration creates app.{table} (found {m.Count}: {string.Join(", ", m.Select(x => x.Name))})");
        return m[0].Text;
    }

    public static TheoryData<string> Tables() => new() { "vendor_invoice", "vendor_invoice_line" };

    [Theory] // spec 3.1, 3.2, 8 / S1: composite key (org_id, id), FORCE RLS with the tenant policy, no DELETE grant to ww_app, SELECT and INSERT granted, the delete and truncate refusals
    [MemberData(nameof(Tables))]
    public void INV25_GivenNewTable_WhenMigrationRead_ThenCompositeKeyForceRlsNoDelete(string table)
    {
        var t = CreatingMigration(table);
        Assert.Matches($@"(?i)ALTER TABLE app\.{table} ADD CONSTRAINT \w+ PRIMARY KEY \(\s*org_id\s*,\s*id\s*\)", t);
        Assert.Matches($@"(?i)ALTER TABLE app\.{table}\s+FORCE ROW LEVEL SECURITY", t);
        Assert.Matches($@"(?i)CREATE POLICY ww_tenant_isolation ON app\.{table}\b", t);
        Assert.DoesNotMatch($@"(?i)GRANT[^;]*\bDELETE\b[^;]*ON\s+(TABLE\s+)?app\.{table}\b", t);
        Assert.Matches($@"(?i)GRANT\s+SELECT\s*,\s*INSERT\b[^;]*ON\s+(TABLE\s+)?app\.{table}\s+TO\s+ww_app", t);
        Assert.Matches($@"(?i)CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\.{table}\b", t);
        Assert.Matches($@"(?i)CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app\.{table}\b", t);
        Assert.Matches(@"(?i)id uuid CHECK \(uuid_extract_version\(id\) = 7\)", t);
        Assert.DoesNotMatch(@"(?i)SECURITY DEFINER", t);
    }

    [Fact] // spec 3.1 / S1: vendor_invoice: UPDATE granted (void, document), the row-version trigger, the rules trigger (WW001) firing first, generated number key, partial unique number index on recorded, replay key unique, totals check, vendor = PO vendor trigger
    public void INV25_GivenInvoiceTable_WhenRead_ThenRulesUniquenessAndVendorCheck()
    {
        var t = CreatingMigration("vendor_invoice");
        Assert.Matches(@"(?i)GRANT\s+SELECT\s*,\s*INSERT\s*,\s*UPDATE\s+ON\s+(TABLE\s+)?app\.vendor_invoice\s+TO\s+ww_app", t);
        Assert.Matches(@"(?i)CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app\.vendor_invoice\b", t);
        Assert.Matches(@"(?i)row_version integer", t);
        Assert.Contains("WW001", t, StringComparison.Ordinal);
        Assert.Matches(@"(?i)CREATE TRIGGER tg_a_vendor_invoice_\w+ BEFORE UPDATE ON app\.vendor_invoice FOR EACH ROW", t);
        Assert.Matches(@"(?i)invoice_number_key text GENERATED ALWAYS AS \(\s*lower\(\s*btrim\(\s*invoice_number\s*\)\s*\)\s*\) STORED", t);
        Assert.Matches(@"(?i)CREATE UNIQUE INDEX uq_vendor_invoice_number ON app\.vendor_invoice \(\s*org_id\s*,\s*vendor_id\s*,\s*invoice_number_key\s*\)\s*WHERE\s+state\s*=\s*'recorded'", t);
        Assert.Matches(@"(?i)UNIQUE\s*\(\s*org_id\s*,\s*idempotency_key\s*\)", t);
        Assert.Matches(@"(?i)CHECK\s*\(\s*total_usd\s*=\s*goods_total_usd\s*\+\s*other_total_usd\s*\+\s*tax_total_usd\s*\)", t);
        Assert.Matches(@"(?i)state text DEFAULT 'recorded' CHECK \(state IN \('recorded','voided'\)\)", t);
        Assert.Matches(@"(?is)BEFORE INSERT ON app\.vendor_invoice FOR EACH ROW", t);
        Assert.Matches(@"(?is)vendor_id\s+(INTO|FROM)[^;]*app\.purchase_order|app\.purchase_order[^;]*vendor_id", t); // F1811: the insert trigger reads the PO's vendor
        Assert.Matches(@"(?i)numeric\(14,2\)", t);
        Assert.DoesNotMatch(@"(?i)\b(real|double precision|float\d?)\b", t);
    }

    [Fact] // spec 3.2 / S1: vendor_invoice_line: SELECT, INSERT only (no UPDATE grant), tg_reject_update, kind CHECK, the PO line check trigger (F1811)
    public void INV25_GivenLineTable_WhenRead_ThenImmutableAndPoLineCheck()
    {
        var t = CreatingMigration("vendor_invoice_line");
        Assert.DoesNotMatch(@"(?i)GRANT[^;]*\bUPDATE\b[^;]*ON\s+(TABLE\s+)?app\.vendor_invoice_line\b", t);
        Assert.Matches(@"(?i)CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app\.vendor_invoice_line\b", t);
        Assert.Matches(@"(?i)kind text CHECK \(kind IN \('goods','freight','tax','other'\)\)", t);
        Assert.Matches(@"(?i)UNIQUE\s*\(\s*org_id\s*,\s*vendor_invoice_id\s*,\s*line_no\s*\)", t);
        Assert.Matches(@"(?is)BEFORE INSERT ON app\.vendor_invoice_line FOR EACH ROW", t);
        Assert.Matches(@"(?is)app\.purchase_order_line[^;]*purchase_order_id", t); // F1811: the order line belongs to the invoice's order
        Assert.Matches(@"(?i)amount_usd numeric\(14,2\) CHECK \(amount_usd >= 0\)", t);
    }

    // ============================================================================ S2 registration

    public static TheoryData<string> R2Migrations() => new() { "M289", "M290" };

    [Theory] // spec 10 / RE8 / S2: M289 and M290 are Migrations.cs classes (Group) and migrations.lock.json lines
    [MemberData(nameof(R2Migrations))]
    public void Migrations_GivenR2Group_WhenLockAndMigrationsRead_ThenRegistered(string group)
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        Assert.Matches(new Regex($@"\[Migration\(""2026\d{{4}}000{group[1..]}_{group}_\w+""\)\]"), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
    }

    [Theory] // spec 3.3 / RS3 / S2: each table is a SchemaCatalogExtras row (org_id, FORCE RLS) of M289 or M290 and a system-seed record type (purge false) following its parent
    [InlineData("vendor_invoice", "purchase_order", "purchase_order_id")]
    [InlineData("vendor_invoice_line", "vendor_invoice", "vendor_invoice_id")]
    public void INV25_GivenNewTable_WhenCatalogAndSeedRead_ThenRegistered(string table, string follows, string followsColumn)
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"new\(\s*""app""\s*,\s*""{table}""\s*,\s*""M(289|290)""\s*,\s*true\s*,\s*true"), extras);
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray()
            .Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == $"app.{table}").ToList();
        Assert.True(hit.Count == 1, $"one system-seed record type on app.{table}, found {hit.Count}");
        Assert.Equal(table, hit[0].GetProperty("code").GetString());
        Assert.Equal("purchasing", hit[0].GetProperty("module").GetString());
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("purge").ValueKind);
        Assert.Equal(follows, hit[0].GetProperty("follows").GetString());
        Assert.Equal(followsColumn, hit[0].GetProperty("follows_column").GetString());
    }

    // ============================================================================ S3 events

    public static TheoryData<string> Events() => new() { "purchasing.invoice.recorded", "purchasing.invoice.document_attached", "purchasing.invoice.voided" };

    [Theory] // spec 6 / S3: the event is a const of PurchasingEvents, in All, not in Later, three segments, a backticked catalog row, and written by product code outside Contracts
    [MemberData(nameof(Events))]
    public void INV25_GivenEventRegistry_WhenRead_ThenInvoiceEventRegisteredCataloguedAndWritten(string name)
    {
        var type = typeof(Wrenchwell.Modules.Purchasing.Contracts.PurchasingEvents);
        var field = type.GetFields(BindingFlags.Public | BindingFlags.Static).SingleOrDefault(f => f.IsLiteral && f.FieldType == typeof(string) && (string)f.GetRawConstantValue()! == name);
        Assert.True(field is not null, $"{name} is a const of PurchasingEvents");
        Assert.Equal(3, name.Split('.').Length);
        Assert.Contains(name, Wrenchwell.Modules.Purchasing.Contracts.PurchasingEvents.All);
        Assert.DoesNotContain(name, Wrenchwell.Modules.Purchasing.Contracts.PurchasingEvents.Later);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
        var written = Directory.EnumerateFiles(Purchasing, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Any(f => Regex.IsMatch(StripComments(File.ReadAllText(f)), $@"PurchasingEvents\.{field!.Name}\b"));
        Assert.True(written, $"PurchasingEvents.{field!.Name} is written by the Purchasing module");
        Assert.Equal("vendor_invoice", Wrenchwell.Modules.Purchasing.Contracts.PurchasingEntityTypes.Invoice);
    }

    // ============================================================================ S4 routes

    /// <summary>The seven spec-5 routes: (verb, path regex inside the quotes).</summary>
    public static readonly (string Verb, string Path)[] Routes =
    [
        ("Post", @"/purchasing/orders/\{id(:guid)?\}/invoices"),
        ("Get", @"/purchasing/orders/\{id(:guid)?\}/invoices"),
        ("Get", @"/purchasing/orders/\{id(:guid)?\}/invoices/\{invoiceId(:guid)?\}"),
        ("Post", @"/purchasing/orders/\{id(:guid)?\}/invoices/\{invoiceId(:guid)?\}/document"),
        ("Get", @"/purchasing/orders/\{id(:guid)?\}/invoices/\{invoiceId(:guid)?\}/document/content"),
        ("Post", @"/purchasing/orders/\{id(:guid)?\}/invoices/\{invoiceId(:guid)?\}/void"),
        ("Get", @"/purchasing/invoices"),
    ];

    /// <summary>The statement of a route mapping: from the match to the first ';' at nesting depth 0.</summary>
    private static string Statement(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '(' or '{') depth++;
            else if (ch is ')' or '}') depth--;
            else if (ch == ';' && depth <= 0) return text[start..i];
        }

        return text[start..];
    }

    /// <summary>"not mapped", "mapped without .Requires(Areas.Purchasing", or ".Public" findings for one route in the endpoint text.</summary>
    public static List<string> RouteFindings(string text, string verb, string path)
    {
        var route = new Regex($@"Map{verb}\(\s*""{path}""", RegexOptions.Compiled);
        var hits = route.Matches(text).ToList();
        if (hits.Count == 0) return ["not mapped"];
        var findings = new List<string>();
        foreach (var s in hits.Select(m => Statement(text, m.Index)))
        {
            if (!Regex.IsMatch(s, @"\.Requires\(\s*Areas\.Purchasing\b")) findings.Add("mapped without .Requires(Areas.Purchasing, ...)");
            if (s.Contains(".Public(", StringComparison.Ordinal) || s.Contains("AllowAnonymous", StringComparison.Ordinal)) findings.Add("public");
        }

        return findings;
    }

    private static string ApiText() =>
        string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => StripComments(File.ReadAllText(f))));

    [Fact] // spec 5 / S4: every one of the seven invoice routes is mapped and carries .Requires(Areas.Purchasing, ...); none is public; there is no MapDelete on an invoice path
    public void INV25_GivenEndpoints_WhenScanned_ThenSevenRoutesRequirePurchasing()
    {
        var api = ApiText();
        var findings = Routes.SelectMany(r => RouteFindings(api, r.Verb, r.Path).Select(f => $"{r.Verb} {r.Path}: {f}")).ToList();
        Assert.True(findings.Count == 0, "invoice routes: " + string.Join("; ", findings));
        Assert.DoesNotMatch(@"MapDelete\(\s*""/purchasing/(orders/\{id(:guid)?\}/)?invoices", api);
    }

    [Fact] // S4 control: a planted mapping without .Requires and a public one are reported, a proper one is not, an absent one is "not mapped"
    public void INV25_Control_GivenPlantedRoutes_WhenScanned_ThenReported()
    {
        var (verb, path) = Routes[5];
        Assert.Equal(["mapped without .Requires(Areas.Purchasing, ...)"],
            RouteFindings("""api.MapPost("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/void", async (Guid id, Guid invoiceId, VoidInvoiceBody b, Svc s, CancellationToken ct) => Results.Ok(await s.VoidAsync(id, invoiceId, b, ct)));""", verb, path));
        Assert.Empty(RouteFindings("""api.MapPost("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/void", async (Guid id, Guid invoiceId, Svc s, CancellationToken ct) => Results.Ok(await s.VoidAsync(id, invoiceId, ct))).Requires(Areas.Purchasing, Actions.Order).RequiresOperationId();""", verb, path));
        Assert.Contains("public", RouteFindings("""api.MapPost("/purchasing/orders/{id:guid}/invoices/{invoiceId:guid}/void", h).Requires(Areas.Purchasing, Actions.Order).Public();""", verb, path));
        Assert.Equal(["not mapped"], RouteFindings("api.MapGet(\"/purchasing/orders\", h).Requires(Areas.Purchasing, Actions.View);", "Get", Routes[6].Path));
    }

    // ============================================================================ S5 no float / S6 information only

    private static readonly Regex FloatType = new(@"\b(float|double)\b|\bSystem\.(Single|Double|Half)\b|\b\d+(\.\d+)?[fFdD]\b", RegexOptions.Compiled);

    public static List<string> FloatFindings(string file, string source) =>
        [.. StripComments(source).Split('\n').Select((l, i) => (Line: l, No: i + 1)).Where(l => FloatType.IsMatch(l.Line)).Select(l => $"{file}:{l.No}")];

    private static readonly Regex StockOrCost = new(@"\b(IStockService|StockLedger|StockPost|PartCost\w*|WorkOrderPartLine\w*|PriceHistory|PartPrice)\b", RegexOptions.Compiled);

    public static List<string> SideEffectFindings(string file, string source) =>
        [.. StripComments(source).Split('\n').Select((l, i) => (Line: l, No: i + 1)).Where(l => StockOrCost.IsMatch(l.Line)).Select(l => $"{file}:{l.No} {StockOrCost.Match(l.Line).Value}")];

    [Fact] // spec 11 / S5: the invoice service and InvoiceMath use decimal only: no float, double or a float/double literal suffix
    public void INV25_GivenInvoiceSources_WhenScanned_ThenNoFloat()
    {
        var service = ReadOrFail(Path.Combine(Purchasing, "PurchaseOrderInvoices.cs"));
        var math = ReadOrFail(Path.Combine(Purchasing, "InvoiceMath.cs"));
        var hits = FloatFindings("PurchaseOrderInvoices.cs", service).Concat(FloatFindings("InvoiceMath.cs", math)).ToList();
        Assert.True(hits.Count == 0, "float or double in the invoice sources: " + string.Join(", ", hits));
    }

    [Fact] // spec 4.1 rule 8, 12 / P7 / S6: the invoice service names no stock or cost writer (IStockService, StockLedger, StockPost, PartCost*, WorkOrderPartLine*, PriceHistory, PartPrice); receiving never reads invoice data
    public void INV25_GivenInvoiceService_WhenScanned_ThenNoStockCostOrPriceDependency()
    {
        var service = ReadOrFail(Path.Combine(Purchasing, "PurchaseOrderInvoices.cs"));
        Assert.Contains("VendorInvoice", service, StringComparison.Ordinal); // detector control: it is the invoice service
        var hits = SideEffectFindings("PurchaseOrderInvoices.cs", service);
        Assert.True(hits.Count == 0, "the invoice service names a stock, cost or price type: " + string.Join(", ", hits));
        var receiving = StripComments(ReadOrFail(Path.Combine(Purchasing, "ReceivingService.cs")));
        Assert.DoesNotMatch(@"\bVendorInvoice\w*\b|vendor_invoice", receiving);
    }

    [Fact] // S5, S6 controls: planted float, double and literal suffixes and planted stock/cost names are found; decimal, comments and "Doubled" are not
    public void INV25_Control_GivenPlantedSources_WhenScanned_ThenFlagged()
    {
        Assert.Single(FloatFindings("a.cs", "var x = (double)amount;"));
        Assert.Single(FloatFindings("b.cs", "float pct = 1;"));
        Assert.Single(FloatFindings("c.cs", "var y = 0.5d * q;"));
        Assert.Empty(FloatFindings("d.cs", "decimal total = 0.5m; // double-check the total\nvar doubled = true;\nvar one = rows.Single(r => r.Id == id);"));
        Assert.Single(SideEffectFindings("e.cs", "public sealed class S(IStockService stock) { }"));
        Assert.Single(SideEffectFindings("f.cs", "db.Set<PartCostLayer>().Where(x => true);"));
        Assert.Single(SideEffectFindings("g.cs", "await prices.AppendAsync(part, vendor, price, unit, day, PriceSources.Receipt, id, ct); // PriceHistory\nPriceHistory prices;"));
        Assert.Empty(SideEffectFindings("h.cs", "// never touches StockLedger\nvar inv = new VendorInvoice();"));
    }
}
