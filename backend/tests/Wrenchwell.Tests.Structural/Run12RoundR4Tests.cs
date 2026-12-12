using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R4 (QA17, red first): structural checks of equipment and operators (SAF-36, 09, 57 to 61, 05; Functional Spec Safety R4 sections 2,
/// 5, 7, 9; Addendum S1, S7, S14, S19, S38; forks F528, F529, F552, F756/O-1 style). QA decisions (each lives here once; the Developer honours
/// them or raises them):
/// V1. PEN07 extended (spec 2): asset_created (-&gt; the existing asset.created, a two-segment legacy name kept), asset_altered (-&gt;
///     assets.asset.altered_recorded) and pack_record_created (-&gt; records.packrecord.created; the refresher review task template listens to it
///     filtered by record type) are keys of BOTH ClockEventCodes.AuditEventOf and PmEventCodes.AuditEventOf with the same action. The existing
///     Run4RoundR4Tests exact PM key set (10 codes) needs a disclosed amendment by the Developer (not edited by QA).
/// V2. No pack-specific branch in core: no string literal naming an R4 pack code (classes, templates, PM definitions, qualification types,
///     record types, flags, the idle rule set) in backend/src C# or SQL outside Wrenchwell.Packs.Content (comments excluded). Guard (green
///     before the build, must stay green).
/// V3. No regulatory number in code: the R4 rule types and services (IdleInspectionRules, ReturnToServiceGateRules, QualificationValidityRules
///     and the classes implementing IReturnToServiceGate and IOutOfServiceService) exist, carry [RuleGoverned] (so the PLT-37 scan covers them),
///     and no numeric literal 6, 12 or 36 appears in them nor in any member of backend/src that reads the R4 columns (max_validity_months,
///     idle_since, inspection_tier, basis_kind; the C# names too) or the idle rule set.
/// V4. Route sweep: GET /api/v1/assets/{id}/return-readiness requires assets.view; the existing routes the round extends keep their area.
/// V5. Events (spec 7): the six R4 events are a Contracts constant and a backticked catalog row; the two warning events are either the entry
///     names (assets.custody.operator_warned, workorders.assignment.warning_acknowledged) or the B-7 proposal (identity.qualificationwarning.shown
///     with check point checkout, identity.qualificationwarning.acknowledged) - one of each pair.
/// V6. Shipped structure (spec 2, F552): the asset_classes, checklist_templates and pm_definitions keys carry the R4 items with the shapes
///     listed in R12EquipSupport.cs (integration) E1; numbers (36, the idle bands, the standby hard maximum) are DATA with a citation.
/// </summary>
public sealed class Run12RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- V1 PEN07 extended

    public static TheoryData<string, string> NewCodes => new()
    {
        { "asset_created", "asset.created" },
        { "asset_altered", "assets.asset.altered_recorded" },
        { "pack_record_created", "records.packrecord.created" },
    };

    [Theory] // spec 2 / SAF-59 / SAF-36: the allow-list codes in both dictionaries with the same audit action
    [MemberData(nameof(NewCodes))]
    public void V1_GivenR4EventCode_WhenBothDictionariesRead_ThenSameAction(string code, string action)
    {
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue(code, out var clock), $"ClockEventCodes.AuditEventOf has {code}");
        Assert.True(PmEventCodes.AuditEventOf.TryGetValue(code, out var pm), $"PmEventCodes.AuditEventOf has {code}");
        Assert.Equal(pm, clock);
        Assert.Equal(action, pm);
    }

    // ------------------------------------------------------------------------------------------- V2 no pack-specific branch

    private const string PackCodes =
        "powered_industrial_truck|overhead_crane|crane_hook|crane_chain|crane_component_certification|truck_operator|truck_preuse|crane_return_confirmation|" +
        "idle_inspection|authorized_repair|process_critical|designated_person|authorized_repairer|crane_initial|crane_standby|crane_frequent|crane_periodic";

    [Fact] // S1 / spec 9 / F756: no R4 pack code literal in backend/src C# or SQL outside Wrenchwell.Packs.Content (comments excluded)
    public void V2_GivenCoreSource_WhenScanned_ThenNoR4PackCodeLiteral()
    {
        var hits = new List<string>();
        var content = Path.Combine(Src, "Wrenchwell.Packs.Content");
        var rx = new Regex($@"""[^""\n]*({PackCodes})[^""\n]*""|'[^'\n]*({PackCodes})[^'\n]*'", RegexOptions.IgnoreCase);
        foreach (var f in Files(Src, "*.cs").Concat(Files(Src, "*.sql")).Where(f => !f.StartsWith(content, StringComparison.OrdinalIgnoreCase)))
        {
            var text = f.EndsWith(".cs", StringComparison.Ordinal) ? StripComments(File.ReadAllText(f)) : Regex.Replace(File.ReadAllText(f), @"--[^\n]*", string.Empty);
            foreach (Match m in rx.Matches(text)) hits.Add($"{Path.GetRelativePath(Src, f)}: {m.Value}");
        }

        Assert.True(hits.Count == 0, "R4 pack-specific literals in core: " + string.Join("; ", hits));
    }

    // ------------------------------------------------------------------------------------------- V3 no regulatory number in code

    private static readonly decimal[] Forbidden = [6m, 12m, 36m];

    private static readonly Regex R4Column = new(@"\b(max_validity_months|MaxValidityMonths|idle_since|IdleSince|inspection_tier|InspectionTier|basis_kind|BasisKind)\b|idle_inspection|IdleInspection");

    private static readonly string[] RuleTypes = ["IdleInspectionRules", "ReturnToServiceGateRules", "QualificationValidityRules"];

    private static readonly string[] ServiceInterfaces = ["IReturnToServiceGate", "IOutOfServiceService"];

    private static IEnumerable<(string File, SyntaxNode Root)> Trees() =>
        Files(Src, "*.cs").Where(f => !f.Contains(Path.DirectorySeparatorChar + "Migrations" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                                      && !f.Contains(Path.DirectorySeparatorChar + "Generated" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (f, CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot()));

    /// <summary>The numeric literals 6, 12, 36 inside <paramref name="node"/> (attribute arguments excluded).</summary>
    public static IEnumerable<string> ForbiddenLiterals(SyntaxNode node) =>
        node.DescendantNodes().OfType<LiteralExpressionSyntax>()
            .Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression) && !l.Ancestors().Any(a => a is AttributeListSyntax))
            .Where(l => Forbidden.Contains(Convert.ToDecimal(l.Token.Value, System.Globalization.CultureInfo.InvariantCulture)))
            .Select(l => $"line {l.GetLocation().GetLineSpan().StartLinePosition.Line + 1} '{l.Token.Text}'");

    private static bool Implements(TypeDeclarationSyntax t, string iface) =>
        t.BaseList?.Types.Any(b => b.Type.ToString() == iface || b.Type.ToString().EndsWith("." + iface, StringComparison.Ordinal)) == true;

    [Fact] // S38 / spec 9: the R4 rule types and the two core services exist and are [RuleGoverned]
    public void V3_GivenR4RuleTypesAndServices_WhenScanned_ThenDeclaredAndRuleGoverned()
    {
        var types = Trees().SelectMany(t => t.Root.DescendantNodes().OfType<TypeDeclarationSyntax>()).ToList();
        var missing = new List<string>();
        foreach (var name in RuleTypes)
        {
            var t = types.FirstOrDefault(x => x.Identifier.ValueText == name);
            if (t is null) missing.Add(name + " (not declared)");
            else if (!RuleGovernedLiteralTests.IsRuleGoverned(t.AttributeLists)) missing.Add(name + " (not [RuleGoverned])");
        }

        foreach (var iface in ServiceInterfaces)
        {
            if (!types.Any(x => x is InterfaceDeclarationSyntax && x.Identifier.ValueText == iface)) missing.Add(iface + " (interface not declared)");
            var impl = types.Where(x => x is ClassDeclarationSyntax && Implements(x, iface)).ToList();
            if (impl.Count == 0) missing.Add(iface + " (no implementation)");
            missing.AddRange(impl.Where(x => !RuleGovernedLiteralTests.IsRuleGoverned(x.AttributeLists)).Select(x => x.Identifier.ValueText + " (not [RuleGoverned])"));
        }

        Assert.True(missing.Count == 0, "R4 rule types and services: " + string.Join(", ", missing));
    }

    [Fact] // S14 / S38 / stack rule: no 6, 12 or 36 in the R4 rule types and services, nor in any member that reads the R4 columns or the idle rule set
    public void V3_GivenR4Code_WhenScanned_ThenNoRegulatoryNumberLiteral()
    {
        var findings = new List<string>();
        foreach (var (file, root) in Trees())
        {
            var rel = Path.GetRelativePath(Src, file);
            foreach (var t in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (RuleTypes.Contains(t.Identifier.ValueText) || ServiceInterfaces.Any(i => Implements(t, i)))
                    findings.AddRange(ForbiddenLiterals(t).Select(l => $"{rel} {t.Identifier.ValueText} {l}"));
            }

            foreach (var m in root.DescendantNodes().OfType<MemberDeclarationSyntax>().Where(m => m is MethodDeclarationSyntax or PropertyDeclarationSyntax or ConstructorDeclarationSyntax))
            {
                if (!R4Column.IsMatch(m.ToString())) continue;
                findings.AddRange(ForbiddenLiterals(m).Select(l => $"{rel} {l}"));
            }
        }

        Assert.True(findings.Count == 0, "regulatory number literals in R4 code (move them to pack data with a citation): " + string.Join("; ", findings.Distinct()));
    }

    [Fact] // control: the scan flags 36 and 6 in a member that reads max_validity_months / idle_since and ignores 1, 2 and attribute arguments
    public void V3_GivenProbeWithLiterals_WhenScanned_ThenFlagged()
    {
        const string source = """
            public class Probe
            {
                [System.ComponentModel.DefaultValue(36)]
                public int Cap(int? maxValidityMonths) => maxValidityMonths ?? 36;

                public int Idle(System.DateOnly idleSince) => idleSince.Month > 6 ? 2 : 1;
            }
            """;
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var hits = root.DescendantNodes().OfType<MethodDeclarationSyntax>().SelectMany(ForbiddenLiterals).ToList();
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Contains("'36'", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("'6'", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- V4 route sweep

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

    private static IEnumerable<string> Methods(Endpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];

    public static TheoryData<string, string, string, string> Routes() => new()
    {
        { "GET", "/api/v1/assets/{}/return-readiness", "assets", Actions.View }, // new (SAF-60, SAF-61)
        { "GET", "/api/v1/scan/resolve", "assets", Actions.View }, // extended (SAF-58)
        { "POST", "/api/v1/assets/{}/status", "assets", Actions.Edit }, // extended idleSince (SAF-60)
        { "POST", "/api/v1/scheduling/inspections/preuse/{}/submit", "checklists", "execute" }, // extended refusal (SAF-57, 58)
        { "POST", "/api/v1/scheduling/pm", "scheduling", Actions.Create }, // extended basis (SAF-05)
    };

    [Theory] // spec 5: the new route and the routes the round extends, with their permission (no new verb)
    [MemberData(nameof(Routes))]
    public async Task V4_GivenR4Route_WhenEnumerated_ThenExistsWithPermission(string method, string route, string area, string action)
    {
        var endpoints = await EndpointsAsync();
        Assert.True(endpoints.Count > 100, "the API endpoints are enumerated");
        var hit = endpoints.SingleOrDefault(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method));
        Assert.True(hit is not null, $"{method} {route} exists");
        var p = hit!.Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null && p.Area == area && p.Action == action, $"{method} {route} requires {area}.{action}, got {p?.Area}.{p?.Action}");
    }

    // ------------------------------------------------------------------------------------------- V5 events

    public static readonly string[] Events =
    [
        "assets.outofservice.set_by_check", "assets.status.idle_recorded", "assets.returntoservice.refused", "assets.returntoservice.gate_passed",
        "assets.asset.altered_recorded", "scheduling.pmschedule.basis_missing_flagged",
    ];

    private static string ContractsText() =>
        string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d).EndsWith(".Contracts", StringComparison.Ordinal) || Path.GetFileName(d) == "Wrenchwell.SharedKernel")
            .SelectMany(d => Files(d, "*.cs")).Select(f => StripComments(File.ReadAllText(f))));

    private static string Catalog() => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static bool Constant(string contracts, string e) => Regex.IsMatch(contracts, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(e)}""");

    [Fact] // spec 7: each R4 event is a Contracts constant and a backticked catalog row
    public void V5_GivenR4Events_WhenScanned_ThenConstantsAndCatalogRows()
    {
        var contracts = ContractsText();
        var catalog = Catalog();
        var missing = new List<string>();
        foreach (var e in Events)
        {
            if (!Constant(contracts, e)) missing.Add(e + " (no Contracts constant)");
            if (!catalog.Contains($"`{e}`", StringComparison.Ordinal)) missing.Add(e + " (no event-catalog row)");
        }

        Assert.True(missing.Count == 0, "R4 events: " + string.Join(", ", missing));
    }

    public static TheoryData<string, string> WarningEvents => new()
    {
        { "assets.custody.operator_warned", "identity.qualificationwarning.shown" },
        { "workorders.assignment.warning_acknowledged", "identity.qualificationwarning.acknowledged" },
    };

    [Theory] // SAF-36-AC3 / SAF-09-AC1 / B-7: the entry name or the B-7 name is a Contracts constant with a catalog row
    [MemberData(nameof(WarningEvents))]
    public void V5_GivenWarningEvent_WhenScanned_ThenEntryNameOrB7Name(string entryName, string b7Name)
    {
        var contracts = ContractsText();
        var catalog = Catalog();
        var ok = new[] { entryName, b7Name }.Any(e => Constant(contracts, e) && catalog.Contains($"`{e}`", StringComparison.Ordinal));
        var acknowledgedIsNew = b7Name.EndsWith("acknowledged", StringComparison.Ordinal);
        Assert.True(ok, $"{entryName} (entry) or {b7Name} (B-7) is a Contracts constant with an event-catalog row" + (acknowledgedIsNew ? " (neither exists today)" : " (the R1 shown event needs the checkout check point in its catalog text)"));
        if (!acknowledgedIsNew && !Constant(contracts, entryName))
            Assert.Contains("checkout", catalog.Split('\n').First(l => l.Contains($"`{b7Name}`", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- V6 shipped structure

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

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

    private static JsonElement[] Array(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];

    private const string Starter = "starter, review by your safety person";

    [Fact] // spec 2 / S19: the four asset classes (hooks and chains are their own classes, components by parent asset)
    public void V6_GivenShippedContent_WhenRead_ThenAssetClasses()
    {
        var codes = ShippedItems("asset_classes").Select(c => Str(c, "code")).ToHashSet();
        foreach (var c in new[] { "powered_industrial_truck", "overhead_crane", "crane_hook", "crane_chain" })
            Assert.True(codes.Contains(c), $"asset class {c} is shipped");
        Assert.All(ShippedItems("asset_classes").Where(c => Str(c, "code") is "crane_hook" or "crane_chain"),
            c => Assert.True(True(c, "identifier_required"), $"{Str(c, "code")}: components carry their own identifier (identifier_required true)"));
    }

    [Fact] // SAF-57-AC6 / F552: the truck pre-use starter - exactly three items, the two named topics and "other defect", each on_fail out_of_service, starter marked, attached to the truck class
    public void V6_GivenShippedContent_WhenRead_ThenTruckPreuseStarter()
    {
        var t = ShippedItems("checklist_templates").SingleOrDefault(x => Str(x, "code") == "ww_safety.truck_preuse_starter");
        Assert.True(t.ValueKind == JsonValueKind.Object, "checklist template ww_safety.truck_preuse_starter is shipped");
        Assert.True(True(t, "starter") && Str(t, "starter_label") == Starter, "marked starter");
        Assert.Equal("powered_industrial_truck", Str(t, "asset_class"));
        var steps = Array(t, "steps");
        Assert.Equal(["Exhaust: sparks or flame", "Overheating", "Other defect"], steps.Select(s => Str(s, "label")).ToArray());
        Assert.All(steps, s => Assert.Equal("out_of_service", Str(s, "on_fail")));
    }

    [Fact] // SAF-59 / SAF-60 / SAF-61: crane tier templates (initial, frequent, periodic), hook and chain monthly, and the three-item return confirmation
    public void V6_GivenShippedContent_WhenRead_ThenCraneTemplates()
    {
        var all = ShippedItems("checklist_templates");
        foreach (var tier in new[] { "initial", "frequent", "periodic" })
            Assert.True(all.Any(x => Str(x, "asset_class") == "overhead_crane" && Str(x, "inspection_tier") == tier), $"a crane {tier} tier template is shipped");
        foreach (var cls in new[] { "crane_hook", "crane_chain" })
            Assert.True(all.Any(x => Str(x, "asset_class") == cls), $"a {cls} monthly template is shipped");
        var rc = all.SingleOrDefault(x => Str(x, "code") == "ww_safety.crane_return_confirmation");
        Assert.True(rc.ValueKind == JsonValueKind.Object, "ww_safety.crane_return_confirmation is shipped");
        Assert.True(Str(rc, "asset_class") == "overhead_crane" && True(rc, "auto_attach"), "the return confirmation is auto-attached to crane work orders (asset_class overhead_crane, auto_attach true)");
        var steps = Array(rc, "steps");
        Assert.Equal(["Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed"], steps.Select(s => Str(s, "label")).ToArray());
        Assert.All(steps, s => Assert.True(True(s, "required") && !True(s, "skippable"), $"{Str(s, "label")} is required and not skippable"));
        Assert.All(all.Where(x => Str(x, "code")?.StartsWith("ww_safety.", StringComparison.Ordinal) == true), x => Assert.Equal(Starter, Str(x, "starter_label")));
    }

    [Fact] // SAF-57-AC6 / SAF-59-AC3 / SAF-60-AC6: the per-shift PM (inactive), the event-driven initial PM and the regulated standby PM (hard maximum as data with a citation)
    public void V6_GivenShippedContent_WhenRead_ThenPmDefinitions()
    {
        var pms = ShippedItems("pm_definitions");
        var shift = pms.SingleOrDefault(p => Str(p, "code") == "ww_safety.truck_preuse_per_shift");
        Assert.True(shift.ValueKind == JsonValueKind.Object && !True(shift, "active"), "ww_safety.truck_preuse_per_shift is shipped inactive");
        Assert.Equal("inspection_preuse", Str(shift, "kind"));
        var initial = pms.SingleOrDefault(p => Str(p, "code") == "ww_safety.crane_initial");
        Assert.True(initial.ValueKind == JsonValueKind.Object && !True(initial, "regulated"), "ww_safety.crane_initial is shipped, not regulated (records and reminds, S38)");
        Assert.Equal(["asset_altered", "asset_created"], Strings(initial, "event_codes").Order(StringComparer.Ordinal).ToArray());
        var standby = pms.SingleOrDefault(p => Str(p, "code") == "ww_safety.crane_standby_semiannual");
        Assert.True(standby.ValueKind == JsonValueKind.Object && True(standby, "regulated"), "ww_safety.crane_standby_semiannual is regulated");
        Assert.Equal("block", Str(standby, "hard_max_action"));
        Assert.True(Int(standby, "hard_max_value") > 0 && Str(standby, "hard_max_unit") == "months", "the hard maximum is data");
        Assert.False(string.IsNullOrWhiteSpace(Str(standby, "citation")), "the standby hard maximum carries a citation");
    }

    [Fact] // SAF-36 / S38 / SAF-09 / SAF-61: the truck operator cap (36 as data with citation), checkout warn, authorized repairer on the flag (warn), designated person (block at signing)
    public void V6_GivenShippedContent_WhenRead_ThenQualificationRequirements()
    {
        var reqs = ShippedItems("qualification_requirements");
        JsonElement Type(JsonElement r) => r.TryGetProperty("qualification_type", out var q) ? q : default;
        var truck = reqs.Where(r => Type(r).ValueKind == JsonValueKind.Object && Str(Type(r), "code") == "truck_operator").ToList();
        Assert.True(truck.Count >= 1, "a requirement naming qualification type truck_operator is shipped");
        var tt = Type(truck[0]);
        Assert.Equal(36, Int(tt, "max_validity_months"));
        Assert.False(string.IsNullOrWhiteSpace(Str(tt, "max_validity_citation")), "the cap carries its citation");
        Assert.Contains(truck, r => Str(r, "subject_kind") == "asset_class" && Str(r, "subject_ref") == "powered_industrial_truck" && Str(r, "mode") == "warn" && Strings(r, "check_at").Contains("checkout"));
        Assert.Contains(reqs, r => Type(r).ValueKind == JsonValueKind.Object && Str(Type(r), "code") == "authorized_repairer"
            && Str(r, "subject_kind") == "asset_flag" && Str(r, "subject_ref") == "safety.authorized_repair_only" && Str(r, "mode") == "warn"
            && Strings(r, "check_at").Contains("assignment"));
        Assert.Contains(reqs, r => Type(r).ValueKind == JsonValueKind.Object && Str(Type(r), "code") == "designated_person"
            && Str(r, "subject_kind") == "asset_class" && Str(r, "subject_ref") == "overhead_crane" && Str(r, "mode") == "block" && Strings(r, "check_at").SequenceEqual(["signing"]));
    }

    [Fact] // SAF-59 / SAF-36 / S23: the two record types (keep, none stated), the certification layout (lock on signing, item_identifier required at certify), the idle rule set, the refresher review template
    public void V6_GivenShippedContent_WhenRead_ThenRecordTypesRuleSetAndReviewTemplate()
    {
        var types = ShippedItems("record_types");
        var cert = types.SingleOrDefault(t => Str(t, "code") == "crane_component_certification");
        var trig = types.SingleOrDefault(t => Str(t, "code") == "truck_operator_refresher_trigger");
        Assert.True(cert.ValueKind == JsonValueKind.Object && True(cert, "regulated"), "crane_component_certification is shipped and regulated");
        Assert.True(trig.ValueKind == JsonValueKind.Object, "truck_operator_refresher_trigger is shipped");
        foreach (var t in new[] { cert, trig })
            Assert.Contains("keep", t.GetProperty("retention").GetRawText(), StringComparison.Ordinal);
        var layout = ShippedItems("record_layouts").Where(l => Str(l, "record_type_code") == "crane_component_certification").ToList();
        Assert.True(layout.Count >= 1 && True(layout[^1], "lock_on_signing"), "the certification layout locks on signing (S5f)");
        var fields = Array(layout[^1], "fields");
        Assert.Contains(fields, f => Str(f, "code") == "item_identifier" && Str(f, "required_at") == "certify");
        Assert.Contains(fields, f => Str(f, "code") == "inspected_on");
        var tl = ShippedItems("record_layouts").Where(l => Str(l, "record_type_code") == "truck_operator_refresher_trigger").ToList();
        Assert.True(tl.Count >= 1, "the refresher trigger layout is shipped");
        var trigger = Array(tl[^1], "fields").SingleOrDefault(f => Str(f, "code") == "trigger");
        Assert.True(trigger.ValueKind == JsonValueKind.Object && Array(trigger, "choices").Length == 5, "the trigger field offers the five source triggers");

        var rules = ShippedItems("ruleSets").Where(r => Str(r, "name") == "assets.idle_inspection").ToList();
        Assert.True(rules.Count == 1, "rule set assets.idle_inspection is shipped");
        var text = rules[0].GetRawText();
        Assert.Contains("frequent", text, StringComparison.Ordinal);
        Assert.Contains("periodic", text, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(Str(rules[0], "citation")), "the idle rule set carries a citation");

        Assert.Contains(ShippedItems("review_task_templates"), t => Str(t, "create_on_event_code") == "pack_record_created"
            && t.GetRawText().Contains("truck_operator_refresher_trigger", StringComparison.Ordinal));
    }
}
