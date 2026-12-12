using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R2b (QA, red first): structural checks of the permit engine (SAF-01, SAF-47, SAF-48, SAF-50, SAF-51; Functional Spec Safety R2 sections
/// 5, 7, 9; Addendum S17, S27; forks F502, F522, F525). QA decisions (each lives here once; the Developer honours them or raises them):
/// Y1. Events (spec 7 minus workorders.permit.actor_refused, dropped by F502): each is a string constant of a Contracts class and a backticked row
///     of docs/audit/event-catalog.md; the dropped name is neither.
/// Y2. Routes (spec 5): the new permit routes are in the regenerated docs/api/openapi.v1.json, and each is mapped with .Requires(...) in the
///     Api source (the write routes POST entries and POST cancel also .RequiresOperationId()).
/// Y3. The guard (S27, F522): PermitService CreateAsync, SignSlotAsync, CancelAsync and AddEntryAsync and the work-order permit path
///     (WorkOrderService.UpdatePermitAsync, AddPermitAsync) reach the RegulatedActor guard in their own body or through a PermitService call
///     (F525: the work-order path delegates create and cancel to PermitService).
/// Y4. No pack-specific branch in core (S1, spec 9): no "confined" or "hot_work" literal in backend/src C# or SQL outside
///     Wrenchwell.Packs.Content (the Safety content is data); this is a guard that is green before the build and must stay green.
/// Y5. The shipped structure (F552, SAF-47, SAF-50): the Safety content folder carries permit_templates cse_entry (the 15 locked keys),
///     hot_work_covered and hot_work_internal (selector group hot_work, flag safety.hot_work_covered_process, when_flag true and false) with every
///     field marked starter and the version offline start not allowed (legally required by default), and role templates entry_supervisor,
///     issuer and fire_watch.
/// </summary>
public sealed class Run12RoundR2bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- Y1 events

    public static readonly string[] Events =
    [
        "workorders.permit.field_entered", "workorders.permit.work_ended", "workorders.permit.duration_set", "workorders.permit.cancel_authority_override",
        "workorders.permit.child_kept", "workorders.permit.past_end_alert_sent", "workorders.permit.started_on_cache", "workorders.permit.offline_start_flagged",
        "workorders.permit.printed", "workorders.permit.mode_selected", "workorders.permit.review_reminder_sent",
        "checklists.permittemplate.pack_loaded", "checklists.permittemplate.selector_changed", "checklists.permittemplate.offline_changed",
    ];

    private static string ContractsText() =>
        string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d).EndsWith(".Contracts", StringComparison.Ordinal) || Path.GetFileName(d) == "Wrenchwell.SharedKernel")
            .SelectMany(d => Files(d, "*.cs")).Select(f => StripComments(File.ReadAllText(f))));

    [Fact] // spec 7 / Y1: each R2 event (14) is a Contracts constant and a backticked catalog row
    public void Y1_GivenR2Events_WhenScanned_ThenConstantsAndCatalogRows()
    {
        var contracts = ContractsText();
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var missing = new List<string>();
        foreach (var e in Events)
        {
            if (!Regex.IsMatch(contracts, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(e)}""")) missing.Add(e + " (no Contracts constant)");
            if (!catalog.Contains($"`{e}`", StringComparison.Ordinal)) missing.Add(e + " (no event-catalog row)");
        }

        Assert.True(missing.Count == 0, string.Join("; ", missing));
    }

    [Fact] // F502 / Y1: workorders.permit.actor_refused is not introduced (one refusal event, records.regulatedaction.refused)
    public void Y1_GivenF502_WhenScanned_ThenNoActorRefusedEvent()
    {
        Assert.DoesNotContain("\"workorders.permit.actor_refused\"", ContractsText(), StringComparison.Ordinal);
        Assert.DoesNotContain("`workorders.permit.actor_refused`", File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y2 routes

    [Theory] // spec 5 / Y2: the new routes are in the regenerated OpenAPI document with their verbs
    [InlineData(@"/api/v1/permits/\{[^}/]+\}/entries", "post")]
    [InlineData(@"/api/v1/permits/\{[^}/]+\}/cancel-preview", "get")]
    [InlineData(@"/api/v1/permits/\{[^}/]+\}/print", "get")]
    [InlineData(@"/api/v1/labels/permits/\{[^}/]+\}", "get")]
    public void Y2_GivenOpenApi_WhenRead_ThenRouteAndVerbPresent(string pathPattern, string verb)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")));
        var paths = doc.RootElement.GetProperty("paths");
        var hit = paths.EnumerateObject().FirstOrDefault(p => Regex.IsMatch(p.Name, "^" + pathPattern + "$"));
        Assert.True(hit.Value.ValueKind == JsonValueKind.Object, $"openapi.v1.json has a path matching {pathPattern}");
        Assert.True(hit.Value.TryGetProperty(verb, out _), $"{hit.Name} has the verb {verb}");
    }

    [Theory] // spec 5 / Y2: each new route is mapped with .Requires(...); the write routes also carry .RequiresOperationId()
    [InlineData("/{id:guid}/entries", "MapPost", true)]
    [InlineData("/{id:guid}/cancel-preview", "MapGet", false)]
    [InlineData("/{id:guid}/print", "MapGet", false)]
    [InlineData("/{id:guid}/cancel", "MapPost", true)]
    public void Y2_GivenApiSource_WhenScanned_ThenRoutesRequire(string route, string map, bool operationId)
    {
        var api = Path.Combine(Src, "Wrenchwell.Api");
        // Run 12 R2b (disclosed amendment, F672; register entry REG-R12-13): the scan keeps the PERMIT routes (the statement names PermitService);
        // the same route literal of other groups (transfers, jobs, packet and report exports, retraining tasks, pack record entries) is not a
        // permit route and keeps its own rules
        var statements = Files(api, "*.cs").Select(f => StripComments(File.ReadAllText(f)))
            .SelectMany(t => Regex.Matches(t, $@"{map}\(\s*""{Regex.Escape(route)}""[^;]*;", RegexOptions.Singleline).Select(m => m.Value))
            .Where(s => s.Contains("PermitService", StringComparison.Ordinal)).ToList();
        Assert.True(statements.Count >= 1, $"{map}(\"{route}\") is mapped in Wrenchwell.Api");
        Assert.All(statements, s => Assert.Matches(@"\.Requires(Any)?\(", s));
        if (operationId) Assert.All(statements, s => Assert.Contains(".RequiresOperationId()", s, StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- Y3 the guard

    private static readonly Regex GuardOrCore = new(@"\bRegulatedActor\w*|\bpermits?\s*\.\s*\w+Async\s*\(|\bPermitService\b|\bpermitCore\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Theory] // S27 / F522 / F525 / Y3: the issue, sign, cancel and entry methods of PermitService call the guard; the work-order path's add and cancel call it or PermitService
    [InlineData("PermitService", "CreateAsync", true)]
    [InlineData("PermitService", "SignSlotAsync", true)]
    [InlineData("PermitService", "CancelAsync", true)]
    [InlineData("PermitService", "AddEntryAsync", true)]
    [InlineData("WorkOrderService", "UpdatePermitAsync", false)]
    [InlineData("WorkOrderService", "AddPermitAsync", false)]
    public void Y3_GivenPermitWritePaths_WhenScanned_ThenGuardReached(string type, string method, bool guardItself)
    {
        var work = Path.Combine(Src, "Wrenchwell.Modules.Work");
        var bodies = Files(work, "*.cs").Select(f => StripComments(File.ReadAllText(f)))
            .Where(t => Regex.IsMatch(t, $@"\bclass\s+{type}\b")).Select(t => Run12RoundR1cTests.MethodBody(t, method)).Where(b => b is not null).ToList();
        Assert.True(bodies.Count >= 1, $"{type}.{method} exists");
        if (guardItself) Assert.Matches(new Regex(@"\bRegulatedActor\w*"), bodies[0]!);
        else Assert.Matches(GuardOrCore, bodies[0]!);
    }

    // ------------------------------------------------------------------------------------------- Y4 no pack-specific branch

    [Fact] // S1 / spec 9 / Y4: no "confined" or "hot_work" literal in backend/src C# or SQL outside Wrenchwell.Packs.Content (comments excluded)
    public void Y4_GivenCoreSource_WhenScanned_ThenNoPackSpecificLiteral()
    {
        var hits = new List<string>();
        var content = Path.Combine(Src, "Wrenchwell.Packs.Content");
        foreach (var f in Files(Src, "*.cs").Concat(Files(Src, "*.sql")).Where(f => !f.StartsWith(content, StringComparison.OrdinalIgnoreCase)))
        {
            var text = f.EndsWith(".cs", StringComparison.Ordinal) ? StripComments(File.ReadAllText(f)) : Regex.Replace(File.ReadAllText(f), @"--[^\n]*", string.Empty);
            foreach (Match m in Regex.Matches(text, @"""[^""\n]*(confined|hot_work)[^""\n]*""|'[^'\n]*(confined|hot_work)[^'\n]*'", RegexOptions.IgnoreCase))
                hits.Add($"{Path.GetRelativePath(Src, f)}: {m.Value}");
        }

        Assert.True(hits.Count == 0, "pack-specific literals in core: " + string.Join("; ", hits));
    }

    // ------------------------------------------------------------------------------------------- Y5 the shipped structure

    private static readonly string[] CseLocked =
    [
        "space", "purpose", "entry_date", "entrants", "attendants", "entry_supervisor", "hazards", "isolation_measures", "acceptable_conditions", "test_results",
        "rescue_services", "communication", "equipment", "other_information", "additional_permits",
    ];

    private static List<JsonElement> ShippedItems(string key)
    {
        var folder = Path.Combine(Src, "Wrenchwell.Packs.Content", "safety");
        var items = new List<JsonElement>();
        foreach (var f in Directory.EnumerateFiles(folder, "*.pack.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
            if (doc.RootElement.TryGetProperty("content", out var c) && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
                items.AddRange(a.EnumerateArray().Select(x => x.Clone()));
        }

        return items;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    [Fact] // SAF-47 / F552 / Y5: the shipped cse_entry template keeps the 15 locked keys, entrants_added and problems_noted post-sign, every field starter-marked, legally required, offline start not allowed
    public void Y5_GivenShippedContent_WhenRead_ThenConfinedSpaceStructure()
    {
        var cse = ShippedItems("permit_templates").SingleOrDefault(t => Str(t, "code") == "cse_entry");
        Assert.True(cse.ValueKind == JsonValueKind.Object, "the Safety content ships permit template cse_entry");
        Assert.True(True(cse, "legally_required"), "cse_entry is legally required by default");
        var version = cse.GetProperty("version");
        Assert.False(True(version, "offline_start_allowed"), "legally required: no offline start by default (S17m)");
        var fields = version.GetProperty("fields").EnumerateArray().ToList();
        foreach (var key in CseLocked) Assert.True(fields.Any(f => Str(f, "key") == key && True(f, "locked")), $"cse_entry locks {key}");
        Assert.True(fields.Any(f => Str(f, "key") == "test_results" && True(f, "post_sign")), "test_results is post_sign");
        Assert.True(fields.Any(f => Str(f, "key") == "problems_noted" && True(f, "post_sign")), "problems_noted is post_sign");
        Assert.True(fields.Any(f => Str(f, "key") == "entrants_added" && True(f, "post_sign") && True(f, "counts_entrants")), "entrants_added counts entrants");
        Assert.All(fields, f => Assert.True(True(f, "starter") && Str(f, "starter_label") == "starter, review by your safety person", $"field {Str(f, "key")} is starter-marked"));
        Assert.Equal("entry_supervisor", Str(version, "cancel_signer_role"));
    }

    [Fact] // SAF-50 / F513 / Y5: the shipped hot work pair is one selector group on the flag safety.hot_work_covered_process (covered when set, internal otherwise), anchored at work_ended_at; the role templates of the permit roles ship
    public void Y5_GivenShippedContent_WhenRead_ThenHotWorkSelectorAndRoles()
    {
        var templates = ShippedItems("permit_templates");
        foreach (var (code, when, legal) in new[] { ("hot_work_covered", true, true), ("hot_work_internal", false, false) })
        {
            var t = templates.SingleOrDefault(x => Str(x, "code") == code);
            Assert.True(t.ValueKind == JsonValueKind.Object, $"the Safety content ships {code}");
            Assert.Equal(legal, True(t, "legally_required"));
            var s = t.GetProperty("selector");
            Assert.Equal("hot_work", Str(s, "group"));
            Assert.Equal("safety.hot_work_covered_process", Str(s, "flag_code"));
            Assert.Equal(when, s.GetProperty("when_flag").GetBoolean());
            var version = t.GetProperty("version");
            Assert.Equal("work_ended_at", Str(version, "anchor_field"));
            Assert.True(version.GetProperty("fields").EnumerateArray().Any(f => Str(f, "key") == "work_ended_at" && Str(f, "type") == "datetime" && True(f, "post_sign")), $"{code} work_ended_at");
        }

        var roles = ShippedItems("role_templates").Select(r => Str(r, "code")).ToHashSet();
        foreach (var r in new[] { "entry_supervisor", "issuer", "fire_watch" }) Assert.Contains(r, roles);
        Assert.Contains(ShippedItems("flag_definitions"), f => Str(f, "code") == "safety.hot_work_covered_process");
    }
}
