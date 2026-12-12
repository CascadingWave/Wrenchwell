using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R1a (CO-R7-1 AC7, CO-R7-2 AC3, CO-R7-3 structural, CO-R7-5 AC2): source reads. Comments are stripped before matching (the
/// Run6G4CseTests convention), so a fix explained in a comment but missing in code fails.
/// </summary>
public sealed class Run7RoundR1Tests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static string Strip(string text)
    {
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", string.Empty);
    }

    private static string Code(params string[] parts) => Strip(File.ReadAllText(Path.Combine([Src, .. parts])));

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(d => d is "bin" or "obj"));

    // ================================================================================================ CO-R7-1

    [Fact] // CO-R7-1-AC7 (F7/F8): the lifecycle event literal "offboard_started" appears in backend/src in exactly ONE place, the constant TenantLifecycleKinds.OffboardStarted in Wrenchwell.Modules.Platform.Contracts (main aa4bbb2: SandboxService.cs:186 and TenantRegistryService.cs:261, :362)
    public void CO_R7_1_AC7_GivenBackendSources_WhenScanned_ThenOffboardStartedLiteralOnlyInTheConstant()
    {
        var hits = (from f in SourceFiles()
                    let s = Strip(File.ReadAllText(f))
                    from Match m in Regex.Matches(s, "\"offboard_started\"")
                    select (File: Path.GetRelativePath(Src, f), Line: s[..m.Index].Count(c => c == '\n') + 1, Text: LineAt(s, m.Index))).ToList();

        var where = string.Join("; ", hits.Select(h => $"{h.File}:{h.Line} {h.Text.Trim()}"));
        Assert.True(hits.Count == 1, "exactly one \"offboard_started\" literal in backend/src: " + where);
        var only = hits[0];
        Assert.StartsWith("Wrenchwell.Modules.Platform.Contracts", only.File, StringComparison.Ordinal);
        Assert.Matches(@"const\s+string\s+OffboardStarted\s*=\s*""offboard_started""", only.Text);
        Assert.Matches(@"static\s+class\s+TenantLifecycleKinds\b", Code(only.File));
    }

    private static string LineAt(string s, int index)
    {
        var start = s.LastIndexOf('\n', Math.Max(index - 1, 0)) + 1;
        var end = s.IndexOf('\n', index);
        return s[start..(end < 0 ? s.Length : end)];
    }

    // ================================================================================================ CO-R7-2

    public static TheoryData<string, string> ExportSources() => new()
    {
        { "Wrenchwell.Modules.Work", "WorkOrderListQuery.cs" },
        { "Wrenchwell.Modules.Work", "RequestService.cs" },
        { "Wrenchwell.Modules.Automation", "AutomationRunLog.cs" },
    };

    [Theory] // CO-R7-2-AC3 (R4-9): each of the three paged export sources has no OFFSET pager in its export path (no skip loop, no Take(CsvStreamWriter.BatchRows)) and reads through the one shared helper ExportPlan.OneStatement
    [MemberData(nameof(ExportSources))]
    public void CO_R7_2_AC3_GivenPagedExportSource_WhenRead_ThenNoOffsetPagerAndOneStatementHelper(string project, string file)
    {
        var s = Code(project, file);
        Assert.DoesNotMatch(@"for\s*\(\s*var\s+skip\b", s);
        Assert.DoesNotMatch(@"\.Skip\(\s*skip\s*\)", s);
        Assert.DoesNotMatch(@"Take\(\s*CsvStreamWriter\.BatchRows\s*\)", s);
        Assert.Contains("ExportPlan.OneStatement(", s, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-2-AC3 / CSE-R6-23: ExportPlan defines OneStatement (LIMIT through Take), Rows takes an optional maxRows, and StreamAsync re-applies the transaction-local statement_timeout
    public void CO_R7_2_AC3_GivenExportPlan_WhenRead_ThenOneStatementLimitAndTimeout()
    {
        var s = Code("Wrenchwell.Data", "ExportPlan.cs");
        Assert.Matches(@"OneStatement\s*<\s*T\s*>\s*\(", s);
        Assert.Matches(@"Rows\s*<\s*T\s*>\s*\([^)]*maxRows", s);
        Assert.Contains(".Take(", s, StringComparison.Ordinal);
        Assert.Matches(@"set_config\(\s*'statement_timeout'[^)]*true\s*\)", s);
        // Developer, fix round 3 FR-R7-2 (disclosed amendment): ruling 7 option (a) replaces option (b): the one REPEATABLE READ isolation is
        // opened only by ExportPlan.BeginSnapshotAsync (Run6G4CseTests.R4_02 holds the full check); the one-statement and LIMIT checks stay
        Assert.Contains("IsolationLevel.RepeatableRead", s, StringComparison.Ordinal);
        Assert.Contains("BeginSnapshotAsync", s, StringComparison.Ordinal);
    }

    // ================================================================================================ CO-R7-3

    [Fact] // CO-R7-3 (audit registry): CloseoutEvents carries SettingsDrafted and SettingsRejected with their workorders.closeout.* names, and docs/audit/event-catalog.md lists both (same change)
    public void CO_R7_3_GivenCloseoutEvents_WhenRead_ThenDraftedAndRejectedRegisteredAndCatalogued()
    {
        var events = typeof(Wrenchwell.Modules.Work.Contracts.CloseoutRuleKeys).Assembly.GetType("Wrenchwell.Modules.Work.Contracts.CloseoutEvents", throwOnError: true)!;
        Assert.Equal("workorders.closeout.settings_drafted", events.GetField("SettingsDrafted")?.GetValue(null));
        Assert.Equal("workorders.closeout.settings_rejected", events.GetField("SettingsRejected")?.GetValue(null));
        var catalog = File.ReadAllText(Path.Combine(RepoPaths.Backend, "..", "docs", "audit", "event-catalog.md"));
        Assert.Contains("`workorders.closeout.settings_drafted`", catalog, StringComparison.Ordinal);
        Assert.Contains("`workorders.closeout.settings_rejected`", catalog, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-3 (F114): CloseoutSettingsService assigns the approved status ONLY inside ApproveAsync (SaveAsync writes a draft); main aa4bbb2 stamps Status = Approved in SaveAsync
    public void CO_R7_3_GivenCloseoutSettingsService_WhenRead_ThenApprovedStatusOnlyInApproveAsync()
    {
        var s = Code("Wrenchwell.Modules.Work", "CloseoutSettingsService.cs");
        var decl = Regex.Match(s, @"\bTask(<[^>]+>)?\s+ApproveAsync\s*\(");
        Assert.True(decl.Success, "CloseoutSettingsService.ApproveAsync exists");
        var next = Regex.Match(s[(decl.Index + decl.Length)..], @"\n    (public|private|internal|protected)\s");
        var end = next.Success ? decl.Index + decl.Length + next.Index : s.Length;
        var stamps = Regex.Matches(s, @"Status\s*=\s*(Approved|""approved"")\b").Select(m => m.Index).ToList();
        Assert.NotEmpty(stamps);
        Assert.All(stamps, i => Assert.True(i > decl.Index && i < end, $"Status = Approved at offset {i} lies outside ApproveAsync [{decl.Index}, {end})"));
    }

    // ================================================================================================ CO-R7-5

    [Fact] // CO-R7-5-AC2: R1aIsolationTests (comments stripped) has no DATE '20.. literal, no new DateOnly(20.. other than the anchor declaration, no Random.Shared in a date or timestamp value, and no UtcNow.Add.. reaching a row (the published-at comparison is the one read-side use)
    public void CO_R7_5_AC2_GivenR1aIsolationTests_WhenScanned_ThenNoCalendarLiteralsOrRandomTimestamps()
    {
        var path = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run4", "R1aIsolationTests.cs");
        var lines = Strip(File.ReadAllText(path)).Split('\n');

        var literals = lines.Where(l => l.Contains("DATE '20", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.True(literals.Count == 0, $"{literals.Count} DATE '20.. literals: " + string.Join(" | ", literals.Take(5)));
        var dates = lines.Where(l => l.Contains("new DateOnly(20", StringComparison.Ordinal)).ToList();
        Assert.True(dates.Count <= 1 && dates.All(l => l.Contains("Anchor", StringComparison.Ordinal)), "only the anchor declaration: " + string.Join(" | ", dates.Select(d => d.Trim())));
        Assert.Empty(lines.Where(l => l.Contains("Random.Shared", StringComparison.Ordinal) && Regex.IsMatch(l, @"(Date|Time|\.Add(Seconds|Minutes|Hours|Days|Months|Years)\()")).Select(l => l.Trim()));
        Assert.Empty(lines.Where(l => l.Contains("UtcNow.Add", StringComparison.Ordinal) && !l.Contains("PublishedAt > DateTimeOffset.UtcNow.AddMinutes(", StringComparison.Ordinal)).Select(l => l.Trim()));
    }
}
