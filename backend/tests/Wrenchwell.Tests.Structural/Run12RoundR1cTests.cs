using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1c (QA, red first): structural checks of the pack record foundation services (S5, S10, S22, S27, S31; SAF-18, SAF-23, SAF-24; forks
/// F500 to F506, F522, F537). QA decisions (each lives here once; the Developer honours them or raises them):
/// W1. Guard-call coverage (S27, RegulatedSubjects): every listed service method of a registered regulated subject names the guard (a type or
///     member whose name starts with RegulatedActor, for example RegulatedActorGuard.Ensure or an audited wrapper RegulatedActorGate) in its own
///     body; and every C# file that writes a pack record entry or link names it too.
/// W2. Events: the R1c names are string constants of a *.Contracts class and backticked rows of docs/audit/event-catalog.md (F500, F501, F502,
///     F504: records.packentry.status_changed as the kickoff names it).
/// W3. Routes: the new routes are in docs/api/openapi.v1.json (regenerated), with the verbs of the R1 spec section 5.
/// W4. Verbs (S22, S31, F506): area pack_records gains approve; new areas permits (administer, templates) and retention (acknowledge_floor) in
///     AreaActions and system-seed.json (permission_areas, area_actions); templates and acknowledge_floor are sensitive verbs.
/// W5. The shipped exception claim (SAF-18 design, S10): the shipped energy_exception layout carries the eight answers c1..c8 (bool, required at
///     certify), decider and reviewer (user_ref, required at certify) and decided_on (date, required at certify), a withdrawn flag changed only by
///     addendum, lock_on_signing, slot 1 signed by the decider and slot 2 by the reviewer (two required signature_slot_rules), the incident
///     warning rule (record type safety_incident, incident_type unexpected_energization, same asset) and no expiry of any kind.
/// </summary>
public sealed class Run12RoundR1cTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- W1 guard-call coverage

    private static readonly Regex GuardCall = new(@"\bRegulatedActor\w*", RegexOptions.Compiled);

    /// <summary>The body (braces included) of the first method named <paramref name="method"/> declared in <paramref name="text"/>, or null.</summary>
    public static string? MethodBody(string text, string method)
    {
        var m = Regex.Match(text, $@"\b(public|internal|private)\s+(static\s+)?(async\s+)?[\w<>\[\],\s\?\.]+?\s+{Regex.Escape(method)}\s*\(");
        if (!m.Success) return null;
        var open = text.IndexOf('{', m.Index + m.Length);
        var arrow = text.IndexOf("=>", m.Index + m.Length, StringComparison.Ordinal);
        if (open < 0 || (arrow >= 0 && arrow < open)) return arrow < 0 ? null : text[arrow..Math.Min(text.Length, text.IndexOf(';', arrow) + 1)];
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[open..(i + 1)];
        }

        return null;
    }

    /// <summary>Methods of the registered subjects (S27 list as built in R1: pack records of regulated types, document revisions of regulated kinds).</summary>
    public static readonly (string File, string Method)[] Covered =
    [
        ("Wrenchwell.Modules.Retention/PackRecordService.cs", "CreateAsync"),
        ("Wrenchwell.Modules.Retention/PackRecordService.cs", "EditAsync"),
        ("Wrenchwell.Modules.Retention/PackRecordService.cs", "ChangeStatusAsync"),
        ("Wrenchwell.Modules.Retention/PackRecordService.cs", "SignAsync"),
        ("Wrenchwell.Modules.Retention/PackRecordService.cs", "AddAddendumAsync"),
        ("Wrenchwell.Modules.Retention/RecordSigning.cs", "SignAsync"),
        ("Wrenchwell.Modules.Assets/Documents.cs", "AddRevisionAsync"),
        ("Wrenchwell.Modules.Assets/Documents.cs", "ApproveAsync"),
        ("Wrenchwell.Modules.Assets/Documents.cs", "SetApprovalAsync"),
        ("Wrenchwell.Modules.Inventory/CalibrationService.cs", "ApproveAsync"), // Run 15 R6 (Developer, FDA-28-AC5): RegulatedSubjects.CalibrationRecord
    ];

    public static List<string> CoverageFindings(IEnumerable<(string File, string Method, string? Text)> methods) =>
        [.. methods.Where(m => m.Text is null || MethodBody(StripComments(m.Text), m.Method) is not { } body || !GuardCall.IsMatch(body)).Select(m => $"{m.File} {m.Method}")];

    [Fact] // S27 / F522 / SAF-23-AC1: each registered service method of a regulated subject calls the regulated-actor guard in its own body
    public void S27_GivenRegisteredSubjectMethods_WhenScanned_ThenEachCallsTheGuard()
    {
        var methods = Covered.Select(c =>
        {
            var p = Path.Combine(Src, c.File.Replace('/', Path.DirectorySeparatorChar));
            return (c.File, c.Method, File.Exists(p) ? File.ReadAllText(p) : null);
        }).ToList();
        var missing = CoverageFindings(methods);
        Assert.True(missing.Count == 0, "regulated service methods without the RegulatedActor guard: " + string.Join(", ", missing));
    }

    private static readonly Regex EntryOrLinkWrites = new(
        @"(?i)INSERT\s+INTO\s+app\.pack_record_(entry|link)\b|Set<PackRecord(Entry|Link)>\(\)\s*\.\s*Add|\bnew\s+PackRecord(Entry|Link)\s*(\{|\(|\r?\n)", RegexOptions.Compiled);

    public static List<string> EntryLinkWriterFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => EntryOrLinkWrites.IsMatch(StripComments(f.Text)) && !GuardCall.IsMatch(StripComments(f.Text))).Select(f => f.File)];

    [Fact] // S5b, S5c / S27: the pack record entry and link writers exist (R1c services) and each names the guard (regulated parents are person-only)
    public void S5_GivenSourceTree_WhenScanningEntryAndLinkWriters_ThenFoundAndEachCallsTheGuard()
    {
        var files = SourceFiles(Src).Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var writers = files.Where(f => EntryOrLinkWrites.IsMatch(StripComments(f.Item2))).ToList();
        Assert.True(writers.Count >= 1, "the pack record entry and link writers exist (R1c services)");
        var missing = EntryLinkWriterFindings(files);
        Assert.True(missing.Count == 0, "entry/link writers without the guard: " + string.Join(", ", missing));
    }

    [Fact] // W1 control: a body without the guard is reported, with it not; a comment naming the guard does not count; a missing file or method is reported
    public void W1_Control_GivenPlantedMethods_WhenScanned_ThenReported()
    {
        const string with = "public async Task<X> CreateAsync(Req r, CancellationToken ct) { await gate.RegulatedActorGate(ct); return x; }";
        const string without = "public async Task<X> CreateAsync(Req r, CancellationToken ct) { // RegulatedActorGuard.Ensure\n return x; }";
        Assert.Empty(CoverageFindings([("a.cs", "CreateAsync", with)]));
        Assert.Equal(["b.cs CreateAsync"], CoverageFindings([("b.cs", "CreateAsync", without)]));
        Assert.Equal(["c.cs CreateAsync"], CoverageFindings([("c.cs", "CreateAsync", null)]));
        Assert.Equal(["d.cs EditAsync"], CoverageFindings([("d.cs", "EditAsync", with)]));
        Assert.Equal(["e.cs"], EntryLinkWriterFindings([("e.cs", "db.Set<PackRecordEntry>().Add(row);")]));
        Assert.Empty(EntryLinkWriterFindings([("f.cs", "RegulatedActorGuard.Ensure(k, s); db.Add(new PackRecordLink { Id = id });")]));
    }

    // ------------------------------------------------------------------------------------------- W2 events

    public static readonly string[] Events =
    [
        "records.packlink.added", "records.packlink.ended", "records.packentry.added", "records.packentry.status_changed", "records.packrecord.locked",
        "records.regulatedaction.refused", "access.roletemplate.instantiated",
    ];

    [Fact] // F500, F501, F502, F504 / spec 7: each R1c event is a string constant of a Contracts class and a backticked row of the event catalog
    public void W2_GivenR1cEvents_WhenScanned_ThenConstantsAndCatalogRows()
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
        Assert.DoesNotContain("`records.packrecordlink.added`", catalog, StringComparison.Ordinal); // F500: the addendum names win over the R1 spec's
    }

    // ------------------------------------------------------------------------------------------- W3 routes

    [Theory] // spec 5 / S5b, S5c, S22: the new routes are in the regenerated OpenAPI document with their verbs
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/links", "get")]
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/links", "post")]
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/links/\{[^}/]+\}/end", "post")]
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/entries", "get")]
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/entries", "post")]
    [InlineData(@"/api/v1/pack-records/\{[^}/]+\}/entries/\{[^}/]+\}/status", "patch")]
    [InlineData(@"/api/v1/role-templates", "get")]
    [InlineData(@"/api/v1/role-templates/\{[^}/]+\}/instances", "post")]
    public void W3_GivenOpenApi_WhenRead_ThenRouteAndVerbPresent(string pathPattern, string verb)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")));
        var paths = doc.RootElement.GetProperty("paths");
        var hit = paths.EnumerateObject().FirstOrDefault(p => Regex.IsMatch(p.Name, "^" + pathPattern + "$"));
        Assert.True(hit.Value.ValueKind == JsonValueKind.Object, $"openapi.v1.json has a path matching {pathPattern}");
        Assert.True(hit.Value.TryGetProperty(verb, out _), $"{hit.Name} has the verb {verb}");
    }

    // ------------------------------------------------------------------------------------------- W4 verbs

    [Fact] // S22 / S31 / F506 / SAF-24-AC3: pack_records gains approve; permits has exactly administer and templates; retention exactly acknowledge_floor
    public void W4_GivenAreaActions_WhenRead_ThenNewVerbs()
    {
        Assert.Contains(Actions.Approve, AreaActions.Of(Areas.PackRecords));
        Assert.Equal(["administer", "templates"], AreaActions.Of("permits").Order(StringComparer.Ordinal));
        Assert.Equal(["acknowledge_floor"], AreaActions.Of("retention"));
    }

    [Fact] // S22 / S31 (spec 5, conventions section 5): system-seed.json lists the two areas, their verbs, approve on pack_records, and the two new verb words as sensitive
    public void W4_GivenSystemSeed_WhenRead_ThenAreasVerbsAndSensitive()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var root = seed.RootElement;
        var areas = root.GetProperty("permission_areas").EnumerateArray().Select(a => a.GetString()).ToHashSet();
        Assert.Contains("permits", areas);
        Assert.Contains("retention", areas);
        var actions = root.GetProperty("area_actions");
        Assert.Contains("approve", actions.GetProperty("pack_records").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(["administer", "templates"], actions.GetProperty("permits").EnumerateArray().Select(a => a.GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(["acknowledge_floor"], actions.GetProperty("retention").EnumerateArray().Select(a => a.GetString()!));
        var sensitive = root.GetProperty("sensitive_actions").EnumerateArray().Select(a => a.GetString()).ToHashSet();
        Assert.Contains("templates", sensitive);
        Assert.Contains("acknowledge_floor", sensitive);
        Assert.Contains("approve", sensitive);
        Assert.Contains("administer", sensitive);
    }

    // ------------------------------------------------------------------------------------------- W5 the shipped exception claim

    private static JsonElement ShippedPack()
    {
        var file = Path.Combine(Src, "Wrenchwell.Packs.Content", "safety", "safety_energy_control.pack.json");
        Assert.True(File.Exists(file), "the shipped energy control pack exists (R1b)");
        return JsonDocument.Parse(File.ReadAllBytes(file)).RootElement.Clone();
    }

    private static JsonElement ExceptionLayout(JsonElement pack) =>
        pack.GetProperty("content").GetProperty("record_layouts").EnumerateArray().Single(l => l.GetProperty("record_type_code").GetString() == "energy_exception");

    private static JsonElement FieldOf(JsonElement layout, string code)
    {
        var f = layout.GetProperty("fields").EnumerateArray().FirstOrDefault(x => x.GetProperty("code").GetString() == code);
        Assert.True(f.ValueKind == JsonValueKind.Object, $"energy_exception has the field {code}");
        return f;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact] // SAF-18 design / S5e: c1..c8 are bool answers required at certify; decider and reviewer user_ref and decided_on date are required at certify; withdrawn is a bool (default false)
    public void SAF18_GivenShippedLayout_WhenRead_ThenAnswersAndPeopleRequiredAtCertify()
    {
        var layout = ExceptionLayout(ShippedPack());
        for (var i = 1; i <= 8; i++)
        {
            var c = FieldOf(layout, "c" + i);
            Assert.True(Str(c, "kind") == "bool" && Str(c, "required_at") == "certify", $"c{i} is bool, required_at certify: {c}");
        }

        foreach (var (code, kind) in new[] { ("decider", "user_ref"), ("reviewer", "user_ref"), ("decided_on", "date") })
        {
            var f = FieldOf(layout, code);
            Assert.True(Str(f, "kind") == kind && Str(f, "required_at") == "certify", $"{code} is {kind}, required_at certify: {f}");
        }

        Assert.Equal("bool", Str(FieldOf(layout, "withdrawn"), "kind"));
    }

    [Fact] // SAF-18 design / S5f: lock on signing; slot 1 signed by the decider, slot 2 by the reviewer; both slots are required signature slot rules of the type
    public void SAF18_GivenShippedLayout_WhenRead_ThenLockAndTwoNamedSlots()
    {
        var pack = ShippedPack();
        var layout = ExceptionLayout(pack);
        Assert.True(layout.GetProperty("lock_on_signing").GetBoolean(), "energy_exception locks on signing");
        Assert.True(layout.TryGetProperty("slot_signers", out var signers), "energy_exception names its slot signers");
        Assert.Equal("decider", Str(signers, "1"));
        Assert.Equal("reviewer", Str(signers, "2"));
        Assert.True(pack.GetProperty("content").TryGetProperty("signature_slot_rules", out var rules), "the shipped content carries signature_slot_rules");
        var slots = rules.EnumerateArray().Where(r => Str(r, "record_type") == "energy_exception").ToList();
        Assert.Equal([1, 2], slots.Select(s => s.GetProperty("slot_no").GetInt32()).Order());
        Assert.All(slots, s => Assert.True(s.GetProperty("required").GetBoolean(), $"slot {s.GetProperty("slot_no")} is required"));
        var type = pack.GetProperty("content").GetProperty("record_types").EnumerateArray().Single(t => Str(t, "code") == "energy_exception");
        Assert.True(type.GetProperty("regulated").GetBoolean(), "energy_exception is regulated (lock_on_signing is valid only for a regulated type)");
    }

    [Fact] // SAF-18-AC5 / S42: the incident warning is data: record type safety_incident, match incident_type unexpected_energization, scope same asset (no free text)
    public void SAF18_AC5_GivenShippedLayout_WhenRead_ThenIncidentWarningRule()
    {
        var layout = ExceptionLayout(ShippedPack());
        Assert.True(layout.TryGetProperty("warning_rules", out var rules), "energy_exception carries warning_rules");
        var rule = rules.EnumerateArray().SingleOrDefault(r => Str(r, "code") == "incident_on_asset");
        Assert.True(rule.ValueKind == JsonValueKind.Object, "warning rule incident_on_asset");
        Assert.Equal("safety_incident", Str(rule, "record_type"));
        Assert.Equal("unexpected_energization", Str(rule.GetProperty("match"), "incident_type"));
        Assert.Equal("same_asset", Str(rule, "scope"));
    }

    [Fact] // S10: no expiry: neither the energy_exception record type nor its layout carries an expiry, validity or re-confirmation setting
    public void S10_GivenShippedException_WhenRead_ThenNoExpiry()
    {
        var pack = ShippedPack();
        var text = ExceptionLayout(pack).GetRawText() + pack.GetProperty("content").GetProperty("record_types").EnumerateArray().Single(t => Str(t, "code") == "energy_exception").GetRawText();
        Assert.DoesNotMatch(@"(?i)""(expires?\w*|expiry\w*|valid_for\w*|validity\w*|reconfirm\w*|review_every\w*)""\s*:", text);
    }
}
