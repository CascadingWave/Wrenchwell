using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 8 R5a structural check, MR8-23-AC1/AC4 strengthened (decision register K8-67 (6); R8-52). The R1a coverage test
/// (Run8RoundR1aTests.Violations) only asks that SOME Isolation file names each Run 8 table; this one asks that every Run 8
/// table - the closed list of 9 (M200-M203) plus any table a landed M2xx migration creates - is named by an Isolation
/// class that has BOTH an NC1_ (owner-context read control) AND an NC2_ (owner-context write control) method naming it,
/// either in the method body or through the [MemberData]/[InlineData] that feeds the method (the house Theory idiom,
/// Run8IsolationR1/R2/R4Tests). The checker is a pure function over source text so the detector controls below feed it
/// fabricated classes and prove it can fail. Expected state: the R1a, R2 and R4 isolation classes already carry
/// NC1_/NC2_ theories over their Tables() data, so the positive test is expected GREEN; the controls carry the red-capable
/// proof (MR8-23-AC4: a Mobile-range table without the controls fails naming the table). Authored, not run.
/// </summary>
public sealed class Run8RoundR5aTests
{
    private static readonly string[] Run8Tables =
    [
        "mobile_device", "mobile_refresh_token", "mobile_sync_state", "mobile_sync_run", "sync_quarantine_item", "sync_conflict",
        "push_registration", "push_provider_setting", "offline_document_mark",
    ];

    private static string SqlDir => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Migrations", "Sql");

    private static string IntegrationRoot => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration");

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static readonly Regex Literal = new("\"([a-z0-9_]+)\"", RegexOptions.Compiled);

    private static readonly Regex TheorySource = new(
        @"static\s+(?:TheoryData<[^>]*>|IEnumerable<object\[\]>|object\[\]\[\])\s+(\w+)\s*(?:\(\s*\))?\s*(?:=>|\{|=)(.*?);",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex Method = new(
        @"((?:\[[^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*\]\s*)*)public\s+(?:async\s+)?(?:Task|void)\s+(\w+)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex MemberDataRef = new(@"MemberData\(\s*(?:nameof\(\s*(\w+)\s*\)|""(\w+)"")", RegexOptions.Compiled);

    /// <summary>One NC method found in a file: its name and the table literals it covers.</summary>
    public sealed record NcMethod(string File, string Name, HashSet<string> Covers);

    /// <summary>Every NC1_/NC2_ method of the given Isolation sources with the string literals of its body and of the data feeding it.</summary>
    public static List<NcMethod> NcMethods(IReadOnlyList<(string Name, string Text)> files)
    {
        var found = new List<NcMethod>();
        foreach (var (name, raw) in files)
        {
            var text = StripCs(raw.Replace("\r\n", "\n", StringComparison.Ordinal));
            var sources = TheorySource.Matches(text).ToDictionary(m => m.Groups[1].Value,
                m => Literal.Matches(m.Groups[2].Value).Select(l => l.Groups[1].Value).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            var methods = Method.Matches(text).ToList();
            for (var i = 0; i < methods.Count; i++)
            {
                var m = methods[i];
                var method = m.Groups[2].Value;
                if (!method.StartsWith("NC1_", StringComparison.Ordinal) && !method.StartsWith("NC2_", StringComparison.Ordinal)) continue;
                var bodyStart = m.Index + m.Length;
                var bodyEnd = i + 1 < methods.Count ? methods[i + 1].Index : text.Length;
                var covers = Literal.Matches(text[bodyStart..bodyEnd]).Select(l => l.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                var attributes = m.Groups[1].Value;
                foreach (Match r in MemberDataRef.Matches(attributes))
                {
                    var source = r.Groups[1].Success ? r.Groups[1].Value : r.Groups[2].Value;
                    if (sources.TryGetValue(source, out var data)) covers.UnionWith(data);
                }

                covers.UnionWith(Literal.Matches(attributes).Select(l => l.Groups[1].Value)); // [InlineData("table")]
                found.Add(new NcMethod(name, method, covers));
            }
        }

        return found;
    }

    /// <summary>The tables that no single Isolation file covers with BOTH an NC1_ and an NC2_ method, each named in the message.</summary>
    public static List<string> NcViolations(IReadOnlyList<string> tables, IReadOnlyList<(string Name, string Text)> files)
    {
        var methods = NcMethods(files);
        var violations = new List<string>();
        foreach (var t in tables)
        {
            var ok = methods.GroupBy(m => m.File).Any(g =>
                g.Any(m => m.Name.StartsWith("NC1_", StringComparison.Ordinal) && m.Covers.Contains(t)) &&
                g.Any(m => m.Name.StartsWith("NC2_", StringComparison.Ordinal) && m.Covers.Contains(t)));
            if (!ok) violations.Add($"{t}: no Isolation class has both an NC1_ and an NC2_ method naming it (MR8-23-AC1/AC4)");
        }

        return violations;
    }

    private static List<(string Name, string Text)> IsolationSources() =>
        [.. Directory.EnumerateFiles(IntegrationRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains("Isolation", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)))];

    /// <summary>The closed Run 8 list plus every app table a landed M2xx migration creates (a new Mobile-range table joins automatically).</summary>
    private static List<string> Run8MigrationTables()
    {
        var created = Directory.GetFiles(SqlDir, "M2*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M2\d\d_"))
            .SelectMany(f => Regex.Matches(Regex.Replace(File.ReadAllText(f), @"--[^\n]*", string.Empty), @"CREATE TABLE\s+(?:IF NOT EXISTS\s+)?app\.(\w+)", RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value.ToLowerInvariant()));
        return [.. Run8Tables.Union(created, StringComparer.Ordinal)];
    }

    [Fact] // MR8-23-AC1 (K8-67 (6)): each Run 8 table is covered by an Isolation class with BOTH an NC1_ and an NC2_ method naming it
    public void MR823_AC1_GivenRun8Tables_WhenIsolationClassesScanned_ThenEachHasNc1AndNc2()
    {
        var files = IsolationSources();
        Assert.NotEmpty(files); // detector control: the scan found the isolation classes
        var methods = NcMethods(files);
        Assert.True(methods.Count(m => m.Name.StartsWith("NC1_", StringComparison.Ordinal)) >= 3, "detector control: the parser finds NC1_ methods at all");
        Assert.True(methods.Count(m => m.Name.StartsWith("NC2_", StringComparison.Ordinal)) >= 3, "detector control: the parser finds NC2_ methods at all");
        var tables = Run8MigrationTables();
        Assert.True(tables.Count >= 9, "the closed list of 9 Run 8 tables is checked");
        var violations = NcViolations(tables, files);
        Assert.True(violations.Count == 0, "Run 8 tables without paired negative controls: " + string.Join("; ", violations));
    }

    [Fact] // MR8-23-AC4 negative control: a Mobile-range table with no isolation class at all fails, naming the table
    public void MR823_AC4_GivenFabricatedTable_WhenChecked_ThenFailsNamingIt()
    {
        var violations = NcViolations(["mobile_fake_probe"], IsolationSources());
        var v = Assert.Single(violations);
        Assert.Contains("mobile_fake_probe", v, StringComparison.Ordinal);
    }

    private const string Nc1Only = """
        public sealed class FakeIsolationTests
        {
            public static TheoryData<string> Tables() => new("mobile_fake_probe");
            [Theory]
            [MemberData(nameof(Tables))]
            public async Task NC1_Fake_GivenOwner_WhenRead_ThenVisible(string table) { await Task.Yield(); }
            [Theory]
            [MemberData(nameof(Tables))]
            public async Task Fake_GivenOther_WhenInsert_Then42501(string table) { await Task.Yield(); }
        }
        """;

    private const string BothViaMemberData = """
        public sealed class FakeIsolationTests
        {
            public static TheoryData<string> Tables() => new("mobile_fake_probe", "mobile_fake_other");
            [Theory] // read control
            [MemberData(nameof(Tables))]
            public async Task NC1_Fake_GivenOwner_WhenRead_ThenVisible(string table) { await Task.Yield(); }
            [Theory]
            [MemberData(nameof(Tables))]
            public async Task NC2_Fake_GivenOwner_WhenInsert_ThenAccepted(string table) { await Task.Yield(); }
        }
        """;

    private const string NamedButControlsFedElsewhere = """
        public sealed class FakeIsolationTests
        {
            public static TheoryData<string> Tables() => new("mobile_fake_probe");
            public static TheoryData<string> Others() => new("mobile_device");
            [Theory]
            [MemberData(nameof(Tables))]
            public async Task Fake_GivenOther_WhenRead_ThenNone(string table) { await Task.Yield(); }
            [Theory]
            [MemberData(nameof(Others))]
            public async Task NC1_Fake_GivenOwner_WhenRead_ThenVisible(string table) { await Task.Yield(); }
            [Theory]
            [MemberData(nameof(Others))]
            public async Task NC2_Fake_GivenOwner_WhenInsert_ThenAccepted(string table) { await Task.Yield(); }
        }
        """;

    private const string SplitAcrossFiles1 = """
        public sealed class FakeIsolationAOne
        {
            [Fact]
            public async Task NC1_Fake_GivenOwner_WhenRead_ThenVisible() { await Read("mobile_fake_probe"); }
        }
        """;

    private const string SplitAcrossFiles2 = """
        public sealed class FakeIsolationBTwo
        {
            [Fact]
            public async Task NC2_Fake_GivenOwner_WhenInsert_ThenAccepted() { await Insert("mobile_fake_probe"); }
        }
        """;

    private const string BothInBodies = """
        public sealed class FakeIsolationTests
        {
            [Fact]
            public async Task NC1_Fake_GivenOwner_WhenRead_ThenVisible() { await Read("mobile_fake_probe"); }
            [Fact]
            public async Task NC2_Fake_GivenOwner_WhenInsert_ThenAccepted() { await Insert("mobile_fake_probe"); }
        }
        """;

    [Fact] // detector controls: NC1 only, controls fed by another data set, controls split across two classes all FAIL; both controls (data-fed or in bodies) PASS
    public void MR823_GivenFabricatedClasses_WhenChecked_ThenCheckerDistinguishesPairedControls()
    {
        string[] probe = ["mobile_fake_probe"];
        Assert.Single(NcViolations(probe, [("FakeIsolationTests.cs", Nc1Only)]));
        Assert.Single(NcViolations(probe, [("FakeIsolationTests.cs", NamedButControlsFedElsewhere)]));
        Assert.Single(NcViolations(probe, [("FakeIsolationAOne.cs", SplitAcrossFiles1), ("FakeIsolationBTwo.cs", SplitAcrossFiles2)]));
        Assert.Empty(NcViolations(probe, [("FakeIsolationTests.cs", BothViaMemberData)]));
        Assert.Empty(NcViolations(["mobile_fake_probe", "mobile_fake_other"], [("FakeIsolationTests.cs", BothViaMemberData)]));
        Assert.Empty(NcViolations(probe, [("FakeIsolationTests.cs", BothInBodies)]));
        // a commented-out control does not count
        var commented = BothInBodies.Replace("public async Task NC2_", "// public async Task NC2_", StringComparison.Ordinal);
        Assert.Single(NcViolations(probe, [("FakeIsolationTests.cs", commented)]));
    }
}
