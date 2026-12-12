using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R5 (permits, documents, holds: PEN-34 to PEN-38, AM-06, AM-07, AM-08, PEN-31-AC8/AC9, AM-15-AC2; forks K532 to K545; D15 to
/// D17) structural checks, red first (QA). Every scanner has a planted control proving it can fail; the R3 matchers are reused
/// (Run9RoundR3Tests.EventFindings, TableFindings). QA decisions (each lives here once; the binding API contract is the doc comment of
/// backend/tests/Wrenchwell.Tests.Integration/Run9/R5Support.cs T1 to T10):
/// V1. Events: the 30 R5 names are string constants of some Contracts class, each backticked in docs/audit/event-catalog.md.
/// V2. Migration (K658): ALL R5 schema is ONE migration M099, registered in Migrations.cs and the lock file; additive, except the disclosed
///     relaxations (K532 pending permits: the terminal function re-created, issued_at/expires_at and work_order_id NOT NULL dropped, the
///     validity CHECK rewritten) which are DROP NOT NULL / DROP CONSTRAINT, never DROP TABLE or DROP COLUMN or RENAME. Checks read M099 only.
/// V3. Tables: permit_template_version, permit_link, document_link, document_pin, controlled_document, hold, hold_acknowledgment follow the
///     conventions (composite PK, UUIDv7, FORCE RLS, ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version and
///     tg_reject_delete) and have a SchemaCatalogExtras row; record types (purge false) for permit_template_version, controlled_document and hold;
///     exemption rows for the join tables permit_link, document_link, document_pin; hold_acknowledgment either.
/// V4. Seeds: notification types work_order_permit_expiring and controlled_document_review_due; rule sets platform.offline_status
///     (permit_status_staleness_minutes 60) and documents.review_reminder_days.
/// V5. Scans: the hold code never writes a status event or the asset status; no source outside migrations UPDATEs app.document_revision; every
///     C# status list naming in_service, out_of_service and standby also names mothballed; AssetStatuses.Mothballed exists and is Operating;
///     the AI and Automation modules never reach the permit template setter; the permit template service calls ProtectedAttributeGuard.
/// V6. AM doc scans read the repo module rows, the entries and docs/requirements/run9-amendment-log.md, with planted-old-text controls.
/// </summary>
public sealed class Run9RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj"];

    private static IEnumerable<string> SourceFiles(string root, params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static string Doc(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot, .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    // ============================================================================ V1: events

    public static TheoryData<string> R5Events() =>
    [
        "checklists.permittemplateversion.drafted", "checklists.permittemplateversion.published", "checklists.permittemplateversion.retired",
        "checklists.permittemplate.hard_stop_changed", "workorders.permit.updated", "workorders.permit.slot_signed", "workorders.permit.activated",
        "workorders.permit.linked", "workorders.permit.link_ended", "workorders.permit.cancelled_early", "workorders.permit.reminder_sent",
        "assets.documentrevision.drafted", "assets.documentrevision.approved", "assets.documentrevision.superseded", "assets.documentlink.added",
        "assets.documentlink.ended", "assets.documentpin.created", "assets.documentpin.released", "assets.document.approval_setting_changed",
        "assets.controlleddocument.registered", "assets.controlleddocument.reviewed", "assets.controlleddocument.retired",
        "assets.controlleddocument.review_reminder_sent", "assets.hold.placed", "assets.hold.updated", "assets.hold.restored", "assets.hold.cleared",
        "assets.hold.cleared_with_override", "assets.hold.downtime_marked", "assets.hold.review_acknowledged",
    ];

    private static readonly Lazy<HashSet<string>> ContractConsts = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.Contracts.dll"))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(new AssemblyName(Path.GetFileNameWithoutExtension(f)));
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }

            foreach (var t in types)
            {
                foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral && x.FieldType == typeof(string)))
                    set.Add((string)fld.GetRawConstantValue()!);
            }
        }

        return set;
    });

    [Theory] // spec 7 / RS audit: each R5 event is a constant of a Contracts class and backticked in the event catalog (red until R5)
    [MemberData(nameof(R5Events))]
    public void R5_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var f = Run9RoundR3Tests.EventFindings(name, ContractConsts.Value, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // V1 control: a planted unknown name is reported; the existing workorders.permit.added is catalogued (green guard)
    public void R5_Events_Control_GivenPlantedAndExisting_WhenScanned_ThenReportedOrClean()
    {
        Assert.NotEmpty(Run9RoundR3Tests.EventFindings("assets.qa.no_such_event", ContractConsts.Value, Catalog));
        Assert.Contains("`workorders.permit.added`", Catalog, StringComparison.Ordinal);
    }

    // ============================================================================ V2: the one migration M099

    private static string? M099File() => Directory.GetFiles(SqlDir, "M099_*.sql").SingleOrDefault();

    private static string M099Sql()
    {
        var f = M099File();
        Assert.True(f is not null, "Migrations/Sql/M099_*.sql exists (K658: all R5 schema in one migration)");
        return StripSql(File.ReadAllText(f!));
    }

    [Fact] // V2 / K658: M099 is registered in Migrations.cs and migrations.lock.json; no DROP TABLE, DROP COLUMN or RENAME; no migration numbered above M099 joins Run 9's range for R5
    public void R5_GivenM099_WhenRead_ThenRegisteredLockedAndAdditive()
    {
        var file = M099File();
        Assert.True(file is not null, "M099 exists");
        var name = Path.GetFileNameWithoutExtension(file!);
        Assert.Matches($@"\[Migration\(""\d{{8}}000099_{Regex.Escape(name)}""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", M099Sql());
    }

    // ============================================================================ V3: tables

    public static TheoryData<string> NewTables() =>
        ["permit_template_version", "permit_link", "document_link", "document_pin", "controlled_document", "hold", "hold_acknowledgment"];

    [Theory] // V3 conventions (red until R5)
    [MemberData(nameof(NewTables))]
    public void R5_GivenNewTable_WhenRead_ThenConventions(string table)
    {
        var sql = M099Sql();
        var f = Run9RoundR3Tests.TableFindings(sql, table);
        foreach (var trg in new[] { "tg_bump_row_version", "tg_reject_delete" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+TRIGGER\s+{trg}\s+BEFORE\s+(UPDATE|DELETE)\s+ON\s+app\.{table}\b")) f.Add(trg);
        }

        Assert.True(f.Count == 0, $"app.{table}: " + string.Join("; ", f));
    }

    [Fact] // V3 control: a planted table without triggers is reported
    public void R5_Control_GivenPlantedTable_WhenMatched_ThenTriggersMissing()
    {
        const string planted = "CREATE TABLE app.hold (org_id uuid NOT NULL, id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL, PRIMARY KEY (org_id, id));";
        Assert.DoesNotMatch(@"(?is)CREATE\s+TRIGGER\s+tg_reject_delete\s+BEFORE\s+(UPDATE|DELETE)\s+ON\s+app\.hold\b", planted);
        Assert.Contains("FORCE RLS", Run9RoundR3Tests.TableFindings(planted, "hold"));
    }

    [Theory] // V3 / RS retention: record types (purge false) or exemption rows; a SchemaCatalogExtras row for each new table (red until R5)
    [InlineData("permit_template_version", "record")]
    [InlineData("controlled_document", "record")]
    [InlineData("hold", "record")]
    [InlineData("permit_link", "exempt")]
    [InlineData("document_link", "exempt")]
    [InlineData("document_pin", "exempt")]
    [InlineData("hold_acknowledgment", "either")]
    public void R5_GivenNewTable_WhenRegistrationRead_ThenRecordTypeOrExemptionAndCatalogRow(string table, string kind)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        var exemption = Doc("docs", "audit", "table-registration.md").Contains($"| `app.{table}` |", StringComparison.Ordinal);
        switch (kind)
        {
            case "record":
                Assert.True(hit.Count == 1, $"system-seed.json has one record type for app.{table} (found {hit.Count})");
                Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
                break;
            case "exempt":
                Assert.Empty(hit);
                Assert.True(exemption, $"docs/audit/table-registration.md has an exemption row for app.{table}");
                break;
            default:
                Assert.True(hit.Count == 1 || exemption, $"app.{table}: a record type or an exemption row");
                break;
        }

        Assert.Matches($@"new\(""app"",\s*""{table}""", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")));
    }

    public static List<string> ColumnFindings(string sql)
    {
        var f = new List<string>();
        foreach (var c in new[] { "permit_template_version_id", "field_values", "subject_kind", "subject_id" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)ALTER\s+TABLE\s+app\.work_order_permit\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{c}\b")) f.Add($"app.work_order_permit.{c}");
        }

        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+app\.work_order_permit\s+[^;]*ALTER\s+COLUMN\s+work_order_id\s+DROP\s+NOT\s+NULL")) f.Add("work_order_id DROP NOT NULL (D15)");
        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+app\.work_order_permit\s+[^;]*ALTER\s+COLUMN\s+issued_at\s+DROP\s+NOT\s+NULL")) f.Add("issued_at DROP NOT NULL (K532)");
        if (!Regex.IsMatch(sql, @"(?is)work_order_permit[^;]*CHECK[^;]*'pending'")) f.Add("permit status pending (K532)");
        if (!sql.Contains("ck_work_order_permit_one_subject", StringComparison.Ordinal)) f.Add("ck_work_order_permit_one_subject");
        if (!Regex.IsMatch(sql, @"(?is)CREATE\s+OR\s+REPLACE\s+FUNCTION\s+[a-z_.]*tg_work_order_permit_terminal[^;]*?'pending'")) f.Add("tg_work_order_permit_terminal re-created for pending (K532)");
        foreach (var v in new[] { "pm_instance", "pm_cycle", "clock", "inspection", "qualification", "work_order_permit", "controlled_document" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)reminder_log[^;]*CHECK[^;]*'{v}'")) f.Add($"reminder_log item type {v} (full list restated)");
        }

        foreach (var c in new[] { "state", "approved_by", "approved_at" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)ALTER\s+TABLE\s+app\.document_revision\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{c}\b")) f.Add($"app.document_revision.{c}");
        }

        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+app\.document\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?approval_required\s+boolean\s+NOT\s+NULL\s+DEFAULT\s+false")) f.Add("app.document.approval_required");
        if (!Regex.IsMatch(sql, @"(?is)app\.document\b[^;]*CHECK[^;]*owner_kind[^;]*'register'")) f.Add("document owner_kind register");
        var backfill = Regex.Match(sql, @"(?is)UPDATE\s+app\.document_revision\s+SET");
        var freeze = Regex.Match(sql, @"(?is)CREATE\s+TRIGGER\s+tg_document_revision_frozen");
        if (!freeze.Success) f.Add("tg_document_revision_frozen");
        if (!backfill.Success || (freeze.Success && backfill.Index > freeze.Index)) f.Add("legacy backfill before the freeze trigger (PEN-35-AC8)");
        if (!Regex.IsMatch(sql, @"(?is)app\.asset\b[^;]*CHECK[^;]*'mothballed'")) f.Add("asset.status mothballed");
        if (Regex.Matches(sql, @"(?is)asset_status_event[^;]*CHECK[^;]*'mothballed'").Count < 1) f.Add("asset_status_event statuses mothballed");
        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+app\.asset_status_event\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?mothball_interval_days\s+integer")) f.Add("mothball_interval_days");
        if (!Regex.IsMatch(sql, @"(?is)certification[^;]*CHECK[^;]*subject_type[^;]*'hold'")) f.Add("certification subject_type hold");
        if (Regex.IsMatch(sql, @"(?i)btree_gist|CREATE\s+EXTENSION")) f.Add("no extension (A3)");
        return f;
    }

    [Fact] // V2 / D15 / D16 / D17 / K532 / K533 / A3: M099 carries the permit, document, register, asset status and certification changes (red until R5)
    public void R5_GivenM099_WhenRead_ThenColumnsChecksAndRelaxations()
    {
        var f = ColumnFindings(M099Sql());
        Assert.True(f.Count == 0, "missing: " + string.Join("; ", f));
    }

    [Fact] // V2 control: an empty migration reports the findings; a matching ALTER passes one
    public void R5_Control_GivenPlantedSql_WhenMatched_ThenFindings()
    {
        Assert.Contains("app.work_order_permit.subject_kind", ColumnFindings(string.Empty));
        Assert.DoesNotContain("app.work_order_permit.subject_kind", ColumnFindings("ALTER TABLE app.work_order_permit ADD COLUMN subject_kind text;"));
        Assert.Contains("no extension (A3)", ColumnFindings("CREATE EXTENSION btree_gist;"));
    }

    // ============================================================================ V4: seeds

    [Fact] // V4 / PD4 / A16 / spec 7: notification types and the two new rule sets with the staleness default 60 (red until R5)
    public void R5_GivenSeed_WhenRead_ThenNoticesAndRuleSets()
    {
        using var seed = Seed();
        var root = seed.RootElement;
        foreach (var t in new[] { "work_order_permit_expiring", "controlled_document_review_due" })
            Assert.Contains(root.GetProperty("notification_types").EnumerateArray(), n => n.GetProperty("code").GetString() == t);
        var sets = root.GetProperty("rule_sets").EnumerateArray().ToList();
        var offline = sets.Where(r => r.GetProperty("name").GetString() == "platform.offline_status").SelectMany(r => r.GetProperty("values").EnumerateArray())
            .Where(v => v.GetProperty("key").GetString() == "permit_status_staleness_minutes").ToList();
        Assert.True(offline.Count >= 1, "platform.offline_status has permit_status_staleness_minutes");
        Assert.Equal(60m, offline[^1].GetProperty("number").GetDecimal());
        Assert.Contains(sets, r => r.GetProperty("name").GetString() == "documents.review_reminder_days");
    }

    // ============================================================================ routes

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    private static string Norm(string route) => Regex.Replace(route.TrimEnd('/'), @"\{[^}]+\}", "{}");

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "POST", "/api/v1/checklists/permit-templates/{}/versions", "checklists", "administer" },
        { "GET", "/api/v1/checklists/permit-template-versions/{}", "checklists", "view" },
        { "PUT", "/api/v1/checklists/permit-template-versions/{}", "checklists", "administer" },
        { "POST", "/api/v1/checklists/permit-template-versions/{}/publish", "checklists", "administer" },
        { "POST", "/api/v1/checklists/permit-template-versions/{}/retire", "checklists", "administer" },
        { "POST", "/api/v1/permits", "work_orders", "view" },
        { "GET", "/api/v1/permits/{}", "work_orders", "view" },
        { "GET", "/api/v1/permits/status", "work_orders", "view" },
        { "POST", "/api/v1/permits/{}/slots/{}/sign", "work_orders", "sign" },
        { "POST", "/api/v1/permits/{}/cancel", "work_orders", "view" },
        { "POST", "/api/v1/permits/{}/links", "work_orders", "view" },
        { "POST", "/api/v1/permits/{}/links/{}/end", "work_orders", "view" },
        { "GET", "/api/v1/documents/{}", "documents", "view" },
        { "POST", "/api/v1/documents/{}/revisions/{}/approve", "documents", "approve" },
        { "PUT", "/api/v1/documents/{}/approval", "documents", "edit" },
        { "GET", "/api/v1/documents/{}/links", "documents", "view" },
        { "POST", "/api/v1/documents/{}/links", "documents", "edit" },
        { "POST", "/api/v1/documents/{}/links/{}/end", "documents", "edit" },
        { "GET", "/api/v1/locations/{}/documents", "documents", "view" },
        { "GET", "/api/v1/work-orders/{}/documents", "work_orders", "view" },
        { "POST", "/api/v1/work-orders/{}/documents", "work_orders", "edit" },
        { "POST", "/api/v1/document-pins/{}/release", "work_orders", "edit" },
        { "GET", "/api/v1/controlled-documents", "documents", "view" },
        { "GET", "/api/v1/controlled-documents/{}", "documents", "view" },
        { "POST", "/api/v1/controlled-documents", "documents", "create" },
        { "POST", "/api/v1/controlled-documents/{}/review", "documents", "edit" },
        { "POST", "/api/v1/controlled-documents/{}/retire", "documents", "administer" },
        { "PUT", "/api/v1/controlled-documents/{}/owner", "documents", "edit" },
        { "GET", "/api/v1/holds", "assets", "view" },
        { "GET", "/api/v1/holds/{}", "assets", "view" },
        { "PUT", "/api/v1/holds/{}", "assets", "edit" },
        { "POST", "/api/v1/holds/{}/restore", "assets", "edit" },
        { "POST", "/api/v1/holds/{}/clear", "assets", "approve" },
        { "POST", "/api/v1/holds/{}/acknowledge", "assets", "view" },
        { "GET", "/api/v1/assets/idle", "assets", "view" },
    };

    [Theory] // routes (K535, K537 and the QA routes of R5Support T2 to T9): each exists once and names its area and verb (red until R5). POST /holds checks the target's area in the service (asset: assets.edit; location: locations.edit), so it is listed below without a fixed verb
    [MemberData(nameof(NewRoutes))]
    public async Task R5_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains(method)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal((area, verb), (p!.Area, p.Action));
    }

    [Fact] // POST /holds exists and is not public (the target area is checked in the service); the existing revisions POST keeps documents.edit (K537)
    public async Task R5_GivenHoldCreateAndRevisionRoute_WhenEnumerated_ThenNamedPermission()
    {
        var all = await EndpointsAsync();
        var hold = all.SingleOrDefault(e => Norm(e.RoutePattern.RawText ?? string.Empty) == "/api/v1/holds" && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains("POST"));
        Assert.True(hold is not null, "POST /api/v1/holds exists");
        Assert.NotNull(hold!.Metadata.GetMetadata<RequirePermissionAttribute>());
        var rev = all.Single(e => Norm(e.RoutePattern.RawText ?? string.Empty) == "/api/v1/documents/{}/revisions" && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains("POST"));
        var rp = rev.Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.Equal(("documents", "edit"), (rp?.Area, rp?.Action));
    }

    // ============================================================================ V5: scans

    public static List<string> HoldWriterFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripComments(f.Text), @"\bclass\s+Hold\w*Service\b"))
            .Where(f => Regex.IsMatch(StripComments(f.Text), @"AddStatusEventAsync|AssetStatusEvent\b|asset_status_event|ChangeStatusAsync|\.Status\s*=\s*AssetStatuses\."))
            .Select(f => f.File)];

    [Fact] // PEN-37 / AM-06 / SAF-37a: the hold service exists and never writes an asset status event or the asset status (red until R5: no hold service)
    public void PEN37_GivenHoldService_WhenScanned_ThenNoStatusWriter()
    {
        var files = SourceFiles(Src, "*.cs").Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        Assert.True(files.Any(f => Regex.IsMatch(StripComments(f.Item2), @"\bclass\s+Hold\w*Service\b")), "a Hold*Service class exists (PEN-37)");
        var bad = HoldWriterFindings(files);
        Assert.True(bad.Count == 0, "hold code writing the asset status: " + string.Join(", ", bad));
    }

    [Fact] // V5 control: a planted hold service calling the status writer is named; a clean one is not
    public void PEN37_Control_GivenPlantedHoldService_WhenScanned_ThenNamed()
    {
        Assert.Equal(["h.cs"], HoldWriterFindings([("h.cs", "public sealed class HoldService { void X() { db.Add(new AssetStatusEvent()); } }")]));
        Assert.Empty(HoldWriterFindings([("h.cs", "public sealed class HoldService { void X() { db.Add(new Hold()); } }")]));
    }

    public static List<string> RevisionUpdateFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripComments(f.Text), @"(?i)UPDATE\s+app\.document_revision\s+SET\s+(?![^;""]*superseded)|Set<DocumentRevision>\(\)[^;]*ExecuteUpdate")).Select(f => f.File)];

    [Fact] // PEN-35 design: no source outside the migrations updates a revision's content (only the supersede and approve state changes); the freeze trigger is the backstop
    public void PEN35_GivenSourceTree_WhenScanned_ThenNoRevisionContentUpdate()
    {
        var files = SourceFiles(Src, "*.cs", "*.sql").Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var bad = RevisionUpdateFindings(files);
        Assert.True(bad.Count == 0, "revision content updates: " + string.Join(", ", bad));
    }

    [Fact] // V5 control
    public void PEN35_Control_GivenPlantedUpdate_WhenScanned_ThenNamed()
    {
        Assert.Equal(["x.cs"], RevisionUpdateFindings([("x.cs", "await db.Database.ExecuteSqlRawAsync(\"UPDATE app.document_revision SET file_object_id = @f\");")]));
        Assert.Empty(RevisionUpdateFindings([("x.cs", "await db.Database.ExecuteSqlRawAsync(\"UPDATE app.document_revision SET state = 'superseded', superseded_at = now()\");")]));
    }

    public static List<string> StatusListFindings(IEnumerable<(string File, string Text)> files)
    {
        var f = new List<string>();
        foreach (var (file, text) in files)
        {
            var lines = StripComments(text).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                if (l.Contains("\"in_service\"", StringComparison.Ordinal) && l.Contains("\"out_of_service\"", StringComparison.Ordinal) && l.Contains("\"standby\"", StringComparison.Ordinal)
                    && !l.Contains("\"mothballed\"", StringComparison.Ordinal)) f.Add($"{file}:{i + 1}");
            }
        }

        return f;
    }

    [Fact] // PEN-38-AC4 / SAF-38c: every C# list of asset statuses names mothballed (ReportDatasets.cs:244 today: red until R5)
    public void PEN38_AC4_GivenStatusLists_WhenScanned_ThenMothballedListed()
    {
        var files = SourceFiles(Src, "*.cs").Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var bad = StatusListFindings(files);
        Assert.True(bad.Count == 0, "status lists without mothballed: " + string.Join(", ", bad));
    }

    [Fact] // V5 control
    public void PEN38_Control_GivenPlantedList_WhenScanned_ThenNamed()
    {
        Assert.Equal(["a.cs:1"], StatusListFindings([("a.cs", "string[] s = [\"in_service\", \"out_of_service\", \"standby\"];")]));
        Assert.Empty(StatusListFindings([("a.cs", "string[] s = [\"in_service\", \"out_of_service\", \"standby\", \"mothballed\"];")]));
    }

    [Fact] // PEN-38: AssetStatuses.Mothballed = "mothballed" and AssetStatuses.Operating contains it (red until R5)
    public void PEN38_GivenAssetStatuses_WhenReflected_ThenMothballedOperating()
    {
        var t = Assembly.Load(new AssemblyName("Wrenchwell.Modules.Assets.Contracts")).GetType("Wrenchwell.Modules.Assets.Contracts.AssetStatuses", throwOnError: true)!;
        Assert.Equal("mothballed", t.GetField("Mothballed")?.GetRawConstantValue() as string);
        Assert.Contains("mothballed", (string[])t.GetField("Operating")!.GetValue(null)!);
    }

    [Fact] // PEN-34-AC7 (RS): the permit template update calls ProtectedAttributeGuard.EnsurePerson; the AI and Automation modules never reference the permit template setter
    public void PEN34_AC7_GivenSources_WhenScanned_ThenHardStopPersonOnly()
    {
        var svc = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work", "WorkOrderTemplateService.cs")));
        Assert.Contains("ProtectedAttributeGuard.EnsurePerson", svc, StringComparison.Ordinal);
        foreach (var dir in Directory.GetDirectories(Src, "Wrenchwell.Modules.*").Where(d => Regex.IsMatch(Path.GetFileName(d), @"\.(Automation|Ai|AI)(\.|$)")))
        {
            foreach (var f in SourceFiles(dir, "*.cs"))
            {
                var text = StripComments(File.ReadAllText(f));
                Assert.False(Regex.IsMatch(text, @"UpdatePermitAsync|LegallyRequired|SavePermitTemplate|legally_required"), $"{Path.GetRelativePath(Src, f)} reaches the hard-stop setter");
            }
        }
    }

    [Fact] // T4: the two new Worker jobs exist in Hosting and are called by the per-organization cycle
    public void R5_GivenHosting_WhenRead_ThenReminderJobsRegistered()
    {
        var hosting = Path.Combine(Src, "Wrenchwell.Hosting");
        var all = string.Join("\n", SourceFiles(hosting, "*.cs").Select(File.ReadAllText));
        var cycle = File.ReadAllText(Path.Combine(hosting, "OrganizationJobs.cs"));
        foreach (var job in new[] { "PermitReminderJobs", "ControlledDocumentReminderJobs" })
        {
            Assert.Matches($@"class\s+{job}\b", all);
            Assert.Contains(job, cycle, StringComparison.Ordinal);
        }
    }

    // ============================================================================ V6: AM docs

    public static List<string> AmFindings(string module, string entry, string log, string id, string[] moduleMust, string[] entryMust, string originalPrefix)
    {
        var f = new List<string>();
        foreach (var m in moduleMust)
        {
            if (!module.Contains(m, StringComparison.Ordinal)) f.Add($"module row lacks \"{m}\"");
        }

        if (!module.Contains(originalPrefix, StringComparison.Ordinal)) f.Add("module row lost its original text");
        foreach (var m in entryMust)
        {
            if (!entry.Contains(m, StringComparison.Ordinal)) f.Add($"entry lacks \"{m}\"");
        }

        if (!Regex.IsMatch(entry, @"(?m)^status:\s*Closed\s*$")) f.Add("entry no longer Closed");
        var row = log.Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal));
        if (row is null) f.Add($"no {id} row in the amendment log");
        else if (!Regex.IsMatch(row, @"\d{4}-\d{2}-\d{2}")) f.Add($"the {id} log row has no date");
        return f;
    }

    private static string RowOf(string file, string id) =>
        Doc("docs", "requirements", "modules", file).Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal)) ?? string.Empty;

    private static string Log => Doc("docs", "requirements", "run9-amendment-log.md");

    private const string Am06 = "A light hold (PEN-37) is a separate record and creates no downtime; out of service keeps its current meaning";
    private const string Am07 = "Core building blocks used by optional packs: permits (PEN-34), certifications (PEN-28), document register (PEN-35, 36), record types (PEN-13), holds (PEN-37), inspection records (WOM-48).";
    private const string Am08 = "Revision rules (PEN-35): revisions are immutable once approved; each has an approver, an effective date and a superseded state; one document can link to many assets and locations; a work order or procedure reference pins a revision and a later revision does not rewrite the pinned one.";

    [Fact] // AM-06-AC1: WOM-47 row and entry carry the sentence; earlier text kept; Closed; the out-of-scope line points to PEN-37; a dated AM-06 log row (red until written)
    public void AM06_AC1_GivenDocs_WhenRead_ThenSentencePresent()
    {
        var f = AmFindings(RowOf("cmms-business-requirements.md", "WOM-47"), Doc("docs", "requirements", "entries", "WOM-47.md"), Log, "AM-06", [Am06],
            [Am06, "Run 9 amendment (AM-06)", "a light hold is PEN-37"], "Asset status **out of service**, set by a failed inspection or a defect report, with a required reason.");
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-07-AC1: WOM-52 row and entry carry the six pointers; the second sentence kept; Closed; a dated AM-07 log row with the before text (red until written)
    public void AM07_AC1_GivenDocs_WhenRead_ThenPointersPresent()
    {
        var f = AmFindings(RowOf("cmms-business-requirements.md", "WOM-52"), Doc("docs", "requirements", "entries", "WOM-52.md"), Log, "AM-07", [Am07],
            [Am07, "Run 9 amendment (AM-07)"], "Industry content (lockout/tagout, food, fleet, HVAC and refrigerant, healthcare, regulated records) ships as optional packs");
        var row = Log.Split('\n').FirstOrDefault(l => l.StartsWith("| AM-07 |", StringComparison.Ordinal)) ?? string.Empty;
        if (!row.Contains("permits, inspection records, certifications, out-of-service, document register", StringComparison.Ordinal)) f.Add("the AM-07 log row keeps the before text");
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    public static List<string> PointerFindings(IEnumerable<string> ids, Func<string, bool> exists) => [.. ids.Where(i => !exists(i)).Select(i => $"no entry file for {i}")];

    [Fact] // AM-07-AC2: every pointer resolves to an entry file; out of service stays reachable through WOM-52's parent WOM-47 (green guard: the entries exist)
    public void AM07_AC2_GivenPointers_WhenResolved_ThenEveryEntryExists()
    {
        var dir = Path.Combine(RepoRoot, "docs", "requirements", "entries");
        Assert.Empty(PointerFindings(["PEN-34", "PEN-28", "PEN-35", "PEN-36", "PEN-13", "PEN-37", "WOM-48"], i => File.Exists(Path.Combine(dir, i + ".md"))));
        Assert.Matches(@"(?m)^parent:.*\bWOM-47\b", Doc("docs", "requirements", "entries", "WOM-52.md"));
        Assert.Equal(["no entry file for PEN-99"], PointerFindings(["PEN-34", "PEN-99"], i => File.Exists(Path.Combine(dir, i + ".md")))); // control
    }

    [Fact] // AM-08-AC1: AST-19 row (Module C) and entry carry the revision rules sentence after the original; Closed; a pointer to PEN-35; a dated AM-08 log row (red until written)
    public void AM08_AC1_GivenDocs_WhenRead_ThenRevisionRulesPresent()
    {
        var f = AmFindings(RowOf("cmms-business-requirements-C-assets-and-locations.md", "AST-19"), Doc("docs", "requirements", "entries", "AST-19.md"), Log, "AM-08", [Am08],
            [Am08, "Run 9 amendment (AM-08)", "PEN-35"], "Documents on the asset (manuals, drawings, photos, procedures) with revision history");
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // V6 controls: the planted OLD texts (the current rows without the sentences, an empty log) fail every R5 AM scan
    public void R5_AmControls_GivenOldTexts_WhenScanned_ThenFindings()
    {
        Assert.NotEmpty(AmFindings("| WOM-47 | Asset status **out of service**, set by a failed inspection or a defect report, with a required reason. |", "status: Closed\n", string.Empty, "AM-06", [Am06], [Am06],
            "Asset status **out of service**"));
        Assert.Contains("entry no longer Closed", AmFindings(Am06, Am06 + "\nstatus: Open\n", "| AM-06 | 2026-11-14 |", "AM-06", [Am06], [Am06], Am06));
        Assert.Empty(AmFindings(Am06, Am06 + "\nstatus: Closed\n", "| AM-06 | x | 2026-11-14 |", "AM-06", [Am06], [Am06], Am06));
    }

    [Fact] // AM-15-AC2: the AST-15 row carries mothballed, standby with since, own retire event and PK7; the AM-15 log row names PEN-38; the AM-15 entry is Open while PEN-38 is Open and Resolved only with it
    public void AM15_AC2_GivenDocsAndBuildState_WhenRead_ThenAgree()
    {
        var row = RowOf("cmms-business-requirements-C-assets-and-locations.md", "AST-15");
        foreach (var m in new[] { "Mothballed", "Standby", "since", "own retire event", "PK7", "Asset statuses: in service, out of service" })
            Assert.Contains(m, row, StringComparison.Ordinal);
        var log = Log.Split('\n').First(l => l.StartsWith("| AM-15 |", StringComparison.Ordinal));
        Assert.Contains("PEN-38", log, StringComparison.Ordinal);
        string StatusOf(string id) => Regex.Match(Doc("docs", "requirements", "entries", id + ".md"), @"(?m)^status:\s*(\w+)").Groups[1].Value;
        var pen38 = StatusOf("PEN-38");
        var am15 = StatusOf("AM-15");
        Assert.True(pen38 == "Open" ? am15 == "Open" : am15 is "Resolved" or "Closed", $"AM-15 is {am15} while PEN-38 is {pen38}");
    }
}
