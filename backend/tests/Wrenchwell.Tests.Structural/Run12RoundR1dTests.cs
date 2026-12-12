using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1d (QA, red first): structural checks of the procedure library and training (SAF-16, SAF-17, SAF-19 to SAF-22, SAF-34, SAF-35;
/// Addendum S6 to S9, S15, S27, S28; forks F515 to F520, F540, F548, F552). QA decisions (each lives here once; the Developer honours them or
/// raises them):
/// X1. Routes (spec 5, SAF entries' Design): the new routes are in the regenerated docs/api/openapi.v1.json with their verbs, including the QA
///     routes the spec leaves to the build: GET /documents/{id}/revisions/{n}/print (the print page data, audited), GET
///     /assets/no-procedure, GET /qualifications/warnings, GET /qualifications/{id}/certificate and the retraining task routes.
/// X2. Events (spec 7; the R1d rows 16 to 26 except the job-only 21 handled by the Worker): string constants of a Contracts class and
///     backticked rows of docs/audit/event-catalog.md.
/// X3. The guard (S27, F522): the procedure service that creates a procedure and a new revision names the RegulatedActor guard in each
///     method body (the R1c W1 rule, applied to the new write paths).
/// X4. The Worker job ProcedureRevisionNoticeJob (SAF-20 design) exists in Wrenchwell.Hosting and is called from OrganizationJobs.RunCycleAsync.
/// X5. The shipped procedure structure (SAF-16 design; structure only, F552): the energy_control_procedure layout carries the header fields
///     identifier, intended_use, equipment_covered and form (choice structured | attached), the six section texts (required at certify), the
///     entry kinds energy_source (energy_type, magnitude) and isolation_point (code unique, energy_type, location_text, device, lock_capability
///     lockable | tag_only), each with min_count_at_certify 1; the document kind carries retraining {task_title, due_days}; the notification types
///     procedure_newer_revision and retraining_due exist. No procedure text ships (labels only, the R1b scan).
/// </summary>
public sealed class Run12RoundR1dTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- X1 routes

    [Theory] // spec 5 / X1: the R1d routes are in the regenerated OpenAPI document with their verbs
    [InlineData(@"/api/v1/procedures", "post")]
    [InlineData(@"/api/v1/procedures", "get")]
    [InlineData(@"/api/v1/procedures/\{[^}/]+\}", "get")]
    [InlineData(@"/api/v1/procedures/\{[^}/]+\}/revisions", "post")]
    [InlineData(@"/api/v1/documents/\{[^}/]+\}/revisions/\{[^}/]+\}/approve", "post")]
    [InlineData(@"/api/v1/documents/\{[^}/]+\}/revisions/\{[^}/]+\}/print", "get")]
    [InlineData(@"/api/v1/documents/\{[^}/]+\}/revisions/\{[^}/]+\}/export", "get")]
    [InlineData(@"/api/v1/assets/no-procedure", "get")]
    [InlineData(@"/api/v1/retraining-tasks", "get")]
    [InlineData(@"/api/v1/retraining-tasks", "post")]
    [InlineData(@"/api/v1/retraining-tasks/\{[^}/]+\}/complete", "post")]
    [InlineData(@"/api/v1/retraining-tasks/\{[^}/]+\}/cancel", "post")]
    [InlineData(@"/api/v1/qualifications/\{[^}/]+\}/certificate", "get")]
    [InlineData(@"/api/v1/qualifications/warnings", "get")]
    public void X1_GivenOpenApi_WhenRead_ThenRouteAndVerbPresent(string pathPattern, string verb)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")));
        var paths = doc.RootElement.GetProperty("paths");
        var hit = paths.EnumerateObject().FirstOrDefault(p => Regex.IsMatch(p.Name, "^" + pathPattern + "$"));
        Assert.True(hit.Value.ValueKind == JsonValueKind.Object, $"openapi.v1.json has a path matching {pathPattern}");
        Assert.True(hit.Value.TryGetProperty(verb, out _), $"{hit.Name} has the verb {verb}");
    }

    // ------------------------------------------------------------------------------------------- X2 events

    public static readonly string[] Events =
    [
        "assets.documentrevision.signed", "assets.documentrevision.retraining_waived", "assets.documentrevision.printed", "assets.documentrevision.exported",
        "assets.documentpin.moved", "assets.documentpin.supervisor_notified", "identity.retrainingtask.created", "identity.retrainingtask.completed",
        "identity.retrainingtask.cancelled", "identity.qualification.certificate_printed", "identity.qualificationwarning.shown",
    ];

    [Fact] // spec 7 (events 16 to 26) / X2: each R1d event is a string constant of a Contracts class and a backticked row of the event catalog
    public void X2_GivenR1dEvents_WhenScanned_ThenConstantsAndCatalogRows()
    {
        var contracts = string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d).EndsWith(".Contracts", StringComparison.Ordinal) || Path.GetFileName(d) == "Wrenchwell.SharedKernel")
            .SelectMany(SourceFiles).Select(f => StripComments(File.ReadAllText(f))));
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var missing = new List<string>();
        foreach (var e in Events)
        {
            if (!Regex.IsMatch(contracts, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(e)}""")) missing.Add(e + " (no Contracts constant)");
            if (!catalog.Contains($"`{e}`", StringComparison.Ordinal)) missing.Add(e + " (no event-catalog row)");
        }

        Assert.True(missing.Count == 0, string.Join("; ", missing));
        // F516: the existing names stay (no second "created" event and no second approver code)
        Assert.DoesNotContain("`assets.documentrevision.created`", catalog, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- X3 the guard on the new write paths

    private static readonly Regex GuardCall = new(@"\bRegulatedActor\w*", RegexOptions.Compiled);

    [Theory] // S27 / F522 / SAF-23-AC1 (POST /procedures, POST revisions): the procedure service's create and new-revision methods call the guard in their own body
    [InlineData("CreateAsync")]
    [InlineData("CreateRevisionAsync")]
    public void X3_GivenProcedureService_WhenScanned_ThenWritePathsCallTheGuard(string method)
    {
        var file = SourceFiles(Src).FirstOrDefault(f => Regex.IsMatch(File.ReadAllText(f), @"\bclass\s+ProcedureService\b"));
        Assert.True(file is not null, "the procedure service exists (class ProcedureService, SAF-16 design, spec 4)");
        var body = Run12RoundR1cTests.MethodBody(StripComments(File.ReadAllText(file!)), method);
        Assert.True(body is not null, $"ProcedureService.{method} exists");
        Assert.Matches(GuardCall, body!);
    }

    // ------------------------------------------------------------------------------------------- X4 the Worker job

    [Fact] // SAF-20 design / X4: ProcedureRevisionNoticeJob exists in Wrenchwell.Hosting with a static RunInScopeAsync and runs in every organization cycle
    public void X4_GivenHosting_WhenScanned_ThenNoticeJobExistsAndRuns()
    {
        var hosting = Path.Combine(Src, "Wrenchwell.Hosting");
        var job = SourceFiles(hosting).Select(File.ReadAllText).FirstOrDefault(t => Regex.IsMatch(t, @"\bclass\s+ProcedureRevisionNoticeJob\b"));
        Assert.True(job is not null, "class ProcedureRevisionNoticeJob in Wrenchwell.Hosting");
        Assert.Matches(@"public\s+static\s+(async\s+)?Task\s+RunInScopeAsync\s*\(\s*IServiceScopeFactory", StripComments(job!));
        var cycle = StripComments(File.ReadAllText(Path.Combine(hosting, "OrganizationJobs.cs")));
        Assert.Matches(@"ProcedureRevisionNoticeJob\s*\.\s*RunInScopeAsync\s*\(", cycle);
    }

    // ------------------------------------------------------------------------------------------- X5 the shipped procedure structure

    private static JsonElement ShippedContent()
    {
        var file = Path.Combine(Src, "Wrenchwell.Packs.Content", "safety", "safety_energy_control.pack.json");
        Assert.True(File.Exists(file), "the shipped energy control pack exists (R1b)");
        return JsonDocument.Parse(File.ReadAllBytes(file)).RootElement.GetProperty("content").Clone();
    }

    /// <summary>The layout of energy_control_procedure in force (the highest layout_version).</summary>
    private static JsonElement ProcedureLayout(JsonElement content) =>
        content.GetProperty("record_layouts").EnumerateArray().Where(l => l.GetProperty("record_type_code").GetString() == "energy_control_procedure")
            .OrderByDescending(l => l.GetProperty("layout_version").GetInt32()).First();

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement FieldOf(JsonElement fields, string code, string owner)
    {
        var f = fields.EnumerateArray().FirstOrDefault(x => Str(x, "code") == code);
        Assert.True(f.ValueKind == JsonValueKind.Object, $"{owner} has the field {code}");
        return f;
    }

    private static string[] Choices(JsonElement f) => f.TryGetProperty("choices", out var c) ? [.. c.EnumerateArray().Select(x => x.GetString()!)] : [];

    public static readonly string[] Sections = ["shutdown_steps", "isolation_steps", "device_steps", "stored_energy_steps", "verification_steps", "release_steps"];

    [Fact] // SAF-16 design / X5: header fields identifier (text, required), intended_use, equipment_covered (text) and form (choice structured | attached, default structured)
    public void SAF16_GivenShippedLayout_WhenRead_ThenHeaderFields()
    {
        var fields = ProcedureLayout(ShippedContent()).GetProperty("fields");
        var id = FieldOf(fields, "identifier", "energy_control_procedure");
        Assert.True(Str(id, "kind") == "text" && id.TryGetProperty("required", out var r) && r.GetBoolean(), $"identifier is required text: {id}");
        Assert.Equal("text", Str(FieldOf(fields, "intended_use", "energy_control_procedure"), "kind"));
        Assert.Equal("text", Str(FieldOf(fields, "equipment_covered", "energy_control_procedure"), "kind"));
        var form = FieldOf(fields, "form", "energy_control_procedure");
        Assert.Equal("choice", Str(form, "kind"));
        Assert.Equal(["attached", "structured"], Choices(form).Order(StringComparer.Ordinal));
        Assert.Equal("structured", Str(form, "default"));
    }

    [Fact] // SAF-16 design / S5e / X5: the six section texts are text fields required at certify (the pack checks presence, never adequacy)
    public void SAF16_GivenShippedLayout_WhenRead_ThenSixSectionsRequiredAtCertify()
    {
        var fields = ProcedureLayout(ShippedContent()).GetProperty("fields");
        foreach (var s in Sections)
        {
            var f = FieldOf(fields, s, "energy_control_procedure");
            Assert.True(Str(f, "kind") == "text" && Str(f, "required_at") == "certify", $"{s} is text, required_at certify: {f}");
        }
    }

    [Fact] // SAF-16 design / X5: entry kinds energy_source (energy_type choice, magnitude text) and isolation_point (code unique, energy_type, location_text, device, lock_capability lockable | tag_only), at least one of each at certify
    public void SAF16_GivenShippedLayout_WhenRead_ThenEnergySourceAndIsolationPointEntryKinds()
    {
        var kinds = ProcedureLayout(ShippedContent()).GetProperty("entry_kinds").EnumerateArray().ToList();
        JsonElement Kind(string code)
        {
            var k = kinds.FirstOrDefault(x => Str(x, "code") == code);
            Assert.True(k.ValueKind == JsonValueKind.Object, $"entry kind {code}");
            Assert.True(k.TryGetProperty("min_count_at_certify", out var m) && m.GetInt32() >= 1, $"{code} has min_count_at_certify 1: {k}");
            return k;
        }

        var source = Kind("energy_source");
        Assert.Equal("choice", Str(FieldOf(source.GetProperty("fields"), "energy_type", "energy_source"), "kind"));
        Assert.Equal("text", Str(FieldOf(source.GetProperty("fields"), "magnitude", "energy_source"), "kind"));

        var point = Kind("isolation_point");
        Assert.Equal("code", Str(point, "unique_field"));
        foreach (var f in new[] { "code", "energy_type", "location_text", "device", "lock_capability" }) FieldOf(point.GetProperty("fields"), f, "isolation_point");
        Assert.Equal(["lockable", "tag_only"], Choices(FieldOf(point.GetProperty("fields"), "lock_capability", "isolation_point")).Order(StringComparer.Ordinal));
        Assert.False(point.TryGetProperty("post_lock", out var pl) && pl.GetBoolean(), "isolation points change only on a draft revision (not post_lock)");
    }

    [Fact] // SAF-21 design / X5: the procedure document kind carries retraining {task_title, due_days} as pack data (no number in code); the two notification types exist
    public void SAF21_GivenShippedKind_WhenRead_ThenRetrainingDataAndNotificationTypes()
    {
        var content = ShippedContent();
        var kind = content.GetProperty("document_kinds").EnumerateArray().Single(k => Str(k, "code") == "energy_control_procedure");
        Assert.True(kind.TryGetProperty("retraining", out var r) && r.ValueKind == JsonValueKind.Object, $"energy_control_procedure carries retraining: {kind}");
        Assert.False(string.IsNullOrWhiteSpace(Str(r, "task_title")), "retraining.task_title");
        Assert.True(r.TryGetProperty("due_days", out var d) && d.GetInt32() > 0, "retraining.due_days is a positive number");
        Assert.True(kind.TryGetProperty("header_record_type", out _) && Str(kind, "header_record_type") == "energy_control_procedure", "the header record type names the procedure layout");
        var types = content.GetProperty("notification_types").EnumerateArray().Select(t => Str(t, "code")).ToHashSet();
        Assert.Contains("procedure_newer_revision", types);
        Assert.Contains("retraining_due", types);
    }

    [Fact] // SAF-34 design (S9): the shipped qualification type of the procedure requirements takes the role codes authorized, affected and other
    public void SAF34_GivenShippedRequirements_WhenRead_ThenTypeTakesThreeRoles()
    {
        var reqs = ShippedContent().GetProperty("qualification_requirements").EnumerateArray().ToList();
        var doc = reqs.Single(q => Str(q, "subject_kind") == "document");
        var roles = doc.GetProperty("qualification_type").GetProperty("role_codes").EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["affected", "authorized", "other"], roles);
        Assert.Equal("authorized", Str(doc, "role_code"));
        // Run 12 R3 (disclosed amendment, F505/F739): the R1 requirements (document and asset flag subjects) stay warn at start; the R3 inspector
        // requirement (subject record_type, check_at signing only) is the one block F505 allows
        var r1 = reqs.Where(q => Str(q, "subject_kind") != "record_type").ToList();
        Assert.All(r1, q => Assert.Equal("warn", Str(q, "mode"))); // D6: never a block
        Assert.All(r1, q => Assert.Contains("start", q.GetProperty("check_at").EnumerateArray().Select(c => c.GetString())));
        Assert.All(reqs.Except(r1), q => Assert.True(q.GetProperty("check_at").EnumerateArray().All(c => c.GetString() == "signing"), "a block is at signing only (F505)"));
    }
}
