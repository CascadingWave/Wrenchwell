using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1b (QA, red first): structural checks of the pack loader, signed import, notices and families (SAF-12 to SAF-15; Addendum S1 to S4,
/// S33; forks F523, F552). QA decisions (each lives here once):
/// V1. One production loader path (F523): the service IPackContentLoader is registered in Wrenchwell.Hosting (AddWrenchwell) and the Tools
///     commands load-packs and import-pack go through it (Program.cs names it and the import-pack command, and reads the configured keys
///     Packs:SignedImport:Keys); the old static PackLoader.LoadFolderAsync is no longer called by Tools.
/// V2. The product never decides applicability (SAF-13 AC6): no code outside the Config module and the API calls the pack switch SetAsync (the
///     Worker, Imports, Automation and every other module are scanned); planted control.
/// V3. Families (S3): system-seed.json switchable_packs carries the ten family codes each with umbrella_code (or umbrella) "safety"; the "safety"
///     row stays (the umbrella, no umbrella of its own).
/// V4. Events: the R1b names are string constants of a Contracts class and backticked rows of docs/audit/event-catalog.md.
/// </summary>
public sealed class Run12RoundR1bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    public static readonly string[] Families =
    [
        "safety_energy_control", "safety_confined_space", "safety_hot_work", "safety_powered_trucks", "safety_overhead_cranes", "safety_ppe", "safety_hazcom",
        "safety_process_safety", "safety_electrical_tagging", "safety_construction_tagging",
    ];

    public static readonly string[] Events =
    [
        "platform.packcontent.loaded", "platform.packcontent.refused", "platform.packimport.imported", "platform.packimport.refused", "records.recordtype.layout_added",
        "records.retentionpolicy.pack_version_added", "config.packnotice.confirmed",
    ];

    // ------------------------------------------------------------------------------------------- V1

    [Fact] // F523 / SAF-14: IPackContentLoader is registered by the hosting composition (AddWrenchwell), so the Tools commands, the Worker and the API share one loader
    public void V1_GivenHosting_WhenScanned_ThenPackContentLoaderRegistered()
    {
        var hosting = SourceFiles(Path.Combine(Src, "Wrenchwell.Hosting")).Select(f => StripComments(File.ReadAllText(f)));
        Assert.Contains(hosting, t => Regex.IsMatch(t, @"Add\w*<\s*IPackContentLoader\s*,") || Regex.IsMatch(t, @"Add\w*\(\s*typeof\(\s*IPackContentLoader\s*\)"));
    }

    [Fact] // S2 / SAF-14-AC2: Tools has the import-pack command, reads Packs:SignedImport:Keys and goes through IPackContentLoader; load-packs no longer calls the static PackLoader directly
    public void V1_GivenToolsProgram_WhenScanned_ThenImportPackThroughTheLoader()
    {
        var program = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Tools", "Program.cs")));
        var tools = string.Join("\n", SourceFiles(Path.Combine(Src, "Wrenchwell.Tools")).Select(f => StripComments(File.ReadAllText(f))));
        Assert.Contains("\"import-pack\"", program, StringComparison.Ordinal);
        Assert.Contains("Packs:SignedImport:Keys", tools, StringComparison.Ordinal);
        Assert.Contains("IPackContentLoader", tools, StringComparison.Ordinal);
        Assert.DoesNotContain("PackLoader.LoadFolderAsync", tools, StringComparison.Ordinal);
    }

    [Fact] // S2 (no egress): the signed import uses built-in ECDsa only; no code of the pack loader path references HttpClient, sockets or a web request
    public void V1_GivenLoaderSources_WhenScanned_ThenNoNetworkAndBuiltInEcdsa()
    {
        var files = SourceFiles(Src).Where(f => File.ReadAllText(f).Contains("IPackContentLoader", StringComparison.Ordinal)
                                               || File.ReadAllText(f).Contains("SignedPackVerifier", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        foreach (var f in files)
        {
            var t = StripComments(File.ReadAllText(f));
            foreach (var net in new[] { "HttpClient", "System.Net.Sockets", "WebRequest", "TcpClient" })
                Assert.False(t.Contains(net, StringComparison.Ordinal), $"{Path.GetRelativePath(Src, f)} references {net} (no egress, S2)");
        }

        var verifier = string.Join("\n", files.Select(f => StripComments(File.ReadAllText(f))));
        Assert.Contains("IeeeP1363FixedFieldConcatenation", verifier, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- V2

    /// <summary>The files outside Config and Api that call SetAsync on the pack switch service (V2).</summary>
    public static List<string> SwitchCallers(IEnumerable<(string Path, string Text)> files) =>
        // Disclosed amendment (Run 16 Gate 4, F1877, FX16-3): the development seed's Run 9 E2E fixtures (Tools seed-dev, organization acme only, acting as
        // the acme administrator through the same PackSwitchService) are excepted by file; no product runtime path switches a pack
        [.. files.Where(f => !f.Path.Contains("Wrenchwell.Modules.Config", StringComparison.Ordinal) && !f.Path.Contains("Wrenchwell.Api", StringComparison.Ordinal)
                && !f.Path.EndsWith(Path.Combine("Wrenchwell.Tools", "DevSeed.Run9Fixtures.cs"), StringComparison.Ordinal))
            .Where(f => CallsSwitch(StripComments(f.Text)))
            .Select(f => f.Path)];

    /// <summary>A SetAsync call on a PackSwitchService value: a variable or parameter of that type, or a resolved service (IPackSwitches has no SetAsync).</summary>
    private static bool CallsSwitch(string text)
    {
        if (Regex.IsMatch(text, @"<\s*PackSwitchService\s*>\s*\(\s*\)\s*\)?\s*\.SetAsync\s*\(")) return true;
        var names = Regex.Matches(text, @"\bPackSwitchService\s+(\w+)").Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);
        return names.Any(n => Regex.IsMatch(text, $@"\b{Regex.Escape(n)}\s*\.SetAsync\s*\("));
    }

    [Fact] // SAF-13-AC6: no caller of PackSwitchService.SetAsync in the Worker, Imports, Automation or any module other than Config (and the API route)
    public void V2_GivenSources_WhenScanned_ThenNoProductCallerOfTheSwitch()
    {
        var files = SourceFiles(Src).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        Assert.Contains(files, f => f.Item1.StartsWith("Wrenchwell.Worker", StringComparison.Ordinal));
        var callers = SwitchCallers(files);
        Assert.True(callers.Count == 0, "the product never switches a pack itself: " + string.Join(", ", callers));
    }

    [Fact] // V2 control: a planted Worker job calling the switch is found
    public void V2_GivenPlantedWorkerCaller_WhenScanned_ThenFound()
    {
        (string, string)[] planted =
        [
            ("Wrenchwell.Worker/AutoSwitch.cs", "class AutoSwitch(PackSwitchService s) { Task Run() => s.SetAsync(id, req); }"),
            ("Wrenchwell.Modules.Config/PackSwitchService.cs", "class PackSwitchService { public Task SetAsync() => Task.CompletedTask; }"),
        ];
        Assert.Equal(["Wrenchwell.Worker/AutoSwitch.cs"], SwitchCallers(planted));
    }

    // ------------------------------------------------------------------------------------------- V3

    [Fact] // S3 / SAF-13: system-seed.json carries the ten family packs under the umbrella safety; the safety row stays as the umbrella
    public void V3_GivenSystemSeed_WhenRead_ThenTenFamiliesUnderSafety()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var packs = seed.RootElement.GetProperty("switchable_packs").EnumerateArray().ToArray();
        static string? Umbrella(JsonElement p) =>
            p.TryGetProperty("umbrella_code", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()
            : p.TryGetProperty("umbrella", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var f in Families)
        {
            var p = packs.FirstOrDefault(x => x.GetProperty("code").GetString() == f);
            Assert.True(p.ValueKind == JsonValueKind.Object, $"family {f} is a switchable pack");
            Assert.Equal("safety", Umbrella(p));
        }

        var safety = packs.Single(x => x.GetProperty("code").GetString() == "safety");
        Assert.Null(Umbrella(safety));
    }

    // ------------------------------------------------------------------------------------------- V4

    [Theory] // V4: each R1b event is a string constant of a Contracts class and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void V4_GivenEvent_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        var contracts = Directory.GetDirectories(Src, "*Contracts").SelectMany(SourceFiles).Select(f => StripComments(File.ReadAllText(f)));
        Assert.Contains(contracts, t => Regex.IsMatch(t, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""));
        Assert.Contains($"`{name}`", File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")), StringComparison.Ordinal);
    }

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in Events) data.Add(e);
        return data;
    }
}
