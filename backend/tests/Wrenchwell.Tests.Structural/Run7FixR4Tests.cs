using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 fix round 3 (FR-R7-2, FR-R7-3, FR-R7-4), QA qa25, red first. Source reads use Roslyn syntax, so a comment never counts.
/// FR-R7-2 (export count and read in ONE snapshot): the source half is the rewritten Run6G4CseTests.R4_02, which calls
/// <see cref="SnapshotPlanProblems"/> below; the finder is pinned here on synthetic sources. The behaviour half is
/// Integration/Run7/FixR4SnapshotTests.
/// FR-R7-3 (domain rule 3 names the exceptions): docs/podium/domain-rules.md rule 3 names the eight tables the REL-R7-3 Developer decision
/// exempted (the list in docs/audit/table-registration.md) and the configuration and scratch deletes; every other numbered rule is
/// byte-identical to the committed version at d66f072 (SHA-256 of each rule's text, line endings normalised to LF).
/// FR-R7-4 (one rule for own versus delegated grants): AllSitesFilter (Pipeline.cs), FirstStepsService, LocationExport.ExportSitesAsync and
/// AssetAccess.SitesAsync call EffectiveAccess.SitesFor and read neither .Grants nor .OwnGrants for the site decision. The behaviour half is
/// Unit/Run7/FixR4GrantsUnitTests and Integration/Run7/FixR4GrantsTests.
/// qa27 amendment (CSE-FR3-5 ruling): the two ALL-SITES decisions (AllSitesFilter, FirstStepsService) call EffectiveAccess.OwnSitesFor instead
/// of SitesFor (a delegated grant never satisfies all sites); behaviour half Unit/Run7/FixR4OwnGrantsUnitTests, Integration/Run7/FixR4OwnGrantsTests.
/// </summary>
public sealed class Run7FixR4Tests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static SyntaxNode Parse(string source) => CSharpSyntaxTree.ParseText(source).GetRoot();

    private static SyntaxNode ParseFile(params string[] parts) => Parse(File.ReadAllText(Path.Combine([Src, .. parts])));

    /// <summary>The simple name an invocation calls (x.Name(...), Name(...), x.Name&lt;T&gt;(...)), or null.</summary>
    private static string? CalledName(InvocationExpressionSyntax inv) => inv.Expression switch
    {
        MemberAccessExpressionSyntax m => m.Name.Identifier.Text,
        IdentifierNameSyntax i => i.Identifier.Text,
        GenericNameSyntax g => g.Identifier.Text,
        MemberBindingExpressionSyntax b => b.Name.Identifier.Text,
        _ => null,
    };

    private static List<InvocationExpressionSyntax> Calls(SyntaxNode scope, params string[] names) =>
        [.. scope.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => CalledName(i) is { } n && names.Contains(n, StringComparer.Ordinal)).OrderBy(i => i.SpanStart)];

    private static List<MethodDeclarationSyntax> Methods(SyntaxNode root, string name) =>
        [.. root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == name)];

    private static int Line(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    // ================================================================================================ FR-R7-2 (finder used by Run6G4CseTests.R4_02)

    /// <summary>The count calls an export makes before its read.</summary>
    private static readonly string[] CountNames = ["CountAsync", "LongCountAsync", "Count", "LongCount", "CountExportAsync"];

    /// <summary>
    /// Every way the FR-R7-2 source contract is broken, as readable lines (empty = holds). <paramref name="sources"/> maps a short name to C#
    /// source: "AppDbContext", "ExportPlan", "ReportBuilder", "ReportExportRequestService" and one entry per caller file (any other name).
    /// </summary>
    public static List<string> SnapshotPlanProblems(IReadOnlyDictionary<string, string> sources)
    {
        var problems = new List<string>();

        // (1) AppDbContext: the old BeginTenantScopeAsync(Guid, CancellationToken = default) unchanged (default isolation) plus the overload
        var ctx = Parse(sources["AppDbContext"]);
        var begins = Methods(ctx, "BeginTenantScopeAsync");
        var old = begins.Where(m => m.ParameterList.Parameters.Count == 2 && m.ParameterList.Parameters[0].Type?.ToString() == "Guid"
                                    && m.ParameterList.Parameters[1].Type?.ToString() == "CancellationToken").ToList();
        if (old.Count != 1) problems.Add($"AppDbContext: exactly one BeginTenantScopeAsync(Guid, CancellationToken) (the existing signature), found {old.Count}");
        else
        {
            if (old[0].ParameterList.Parameters[1].Default is null) problems.Add("AppDbContext: the existing BeginTenantScopeAsync keeps 'CancellationToken ct = default'");
            var body = (SyntaxNode?)old[0].Body ?? old[0].ExpressionBody;
            if (body is not null && Regex.IsMatch(body.ToString(), @"\b(RepeatableRead|Serializable|Snapshot)\b"))
                problems.Add($"AppDbContext: the existing BeginTenantScopeAsync(Guid, CancellationToken) keeps the default isolation (line {Line(old[0])} names a stricter level)");
        }

        // Developer, fix round 3 rework after CSE-FR3-1..3 (disclosed amendment): the overload may carry ONE more parameter, optional, the
        // snapshot id to adopt (string? importSnapshot = null)
        var overload = begins.Where(m => m.ParameterList.Parameters.Count is 3 or 4 && m.ParameterList.Parameters[0].Type?.ToString() == "Guid"
                                         && Regex.IsMatch(m.ParameterList.Parameters[1].Type?.ToString() ?? string.Empty, @"^(System\.Data\.)?IsolationLevel$")
                                         && m.ParameterList.Parameters[2].Type?.ToString() == "CancellationToken"
                                         && (m.ParameterList.Parameters.Count == 3 || m.ParameterList.Parameters[3].Default is not null)).ToList();
        if (overload.Count != 1) problems.Add($"AppDbContext: one overload BeginTenantScopeAsync(Guid, IsolationLevel, CancellationToken), found {overload.Count}");

        // (2) ExportPlan.BeginSnapshotAsync(AppDbContext, CancellationToken): commit, then the tenant scope re-opened at REPEATABLE READ
        var plan = Parse(sources["ExportPlan"]);
        var snap = Methods(plan, "BeginSnapshotAsync").Where(m => m.ParameterList.Parameters.Count == 2 && m.ParameterList.Parameters[0].Type?.ToString() == "AppDbContext"
                                                                 && m.ParameterList.Parameters[1].Type?.ToString() == "CancellationToken").ToList();
        if (snap.Count != 1) problems.Add($"ExportPlan: one BeginSnapshotAsync(AppDbContext db, CancellationToken ct), found {snap.Count}");
        else
        {
            var reopen = Calls(snap[0], "BeginTenantScopeAsync").Where(i => i.ArgumentList.Arguments.Count is 3 or 4
                                                                           && i.ArgumentList.Arguments.Any(a => Regex.IsMatch(a.Expression.ToString(), @"(^|\.)RepeatableRead$"))).ToList();
            if (reopen.Count == 0) problems.Add("ExportPlan.BeginSnapshotAsync: re-opens the scope through BeginTenantScopeAsync(org, IsolationLevel.RepeatableRead, ct)");
            var commit = Calls(snap[0], "CommitTenantScopeAsync");
            if (commit.Count == 0 || (reopen.Count > 0 && commit[0].SpanStart > reopen[0].SpanStart))
                problems.Add("ExportPlan.BeginSnapshotAsync: commits what the request did so far (CommitTenantScopeAsync) BEFORE re-opening at REPEATABLE READ");
        }

        // (3) ExportPlan.StreamAsync (Developer, fix round 3 rework after CSE-FR3-1..3, disclosed amendment: the event is committed before
        // the first byte in BOTH modes, so the audit chain lock is not held across the download): in snapshot mode the read scope is re-opened
        // at REPEATABLE READ ADOPTING the snapshot of the count (a BeginTenantScopeAsync naming RepeatableRead and a snapshot argument, under a
        // condition on the snapshot state), so the count and the read see the same rows
        foreach (var stream in Methods(plan, "StreamAsync"))
        {
            var adopt = Calls(stream, "BeginTenantScopeAsync").Where(i => i.ArgumentList.Arguments.Count == 4
                && i.ArgumentList.Arguments.Any(a => Regex.IsMatch(a.Expression.ToString(), @"(^|\.)RepeatableRead$"))
                && Regex.IsMatch(i.ArgumentList.Arguments[3].Expression.ToString(), "(?i)snapshot")
                && SnapshotGuarded(stream, i)).ToList();
            if (adopt.Count == 0)
                problems.Add($"ExportPlan.StreamAsync (line {Line(stream)}): in snapshot mode the read re-opens the scope at REPEATABLE READ adopting the count's snapshot (BeginTenantScopeAsync(org, IsolationLevel.RepeatableRead, ct, snapshot.Id) under a condition on the snapshot)");
        }

        // (4) the interactive callers open the snapshot before their count
        foreach (var (name, source) in sources.Where(kv => kv.Key is not ("AppDbContext" or "ExportPlan" or "ReportBuilder" or "ReportExportRequestService")))
        {
            var root = Parse(source);
            var exports = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(m => Calls(m, "StreamAsync").Any(i => i.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "ExportPlan" } })).ToList();
            if (exports.Count == 0) problems.Add($"{name}: no method calls ExportPlan.StreamAsync (seam: the export method was not found)");
            foreach (var m in exports)
            {
                problems.AddRange(SnapshotBeforeCount(name, m));
                // Developer rework (disclosed): after the count, back to a default scope for the event (ExportPlan.AfterCountAsync)
                var after = Calls(m, "AfterCountAsync");
                var counts = Calls(m, CountNames);
                var streams = Calls(m, "StreamAsync");
                if (after.Count == 0) problems.Add($"{name}.{m.Identifier.Text}: calls ExportPlan.AfterCountAsync after its count (the event is written in a default scope)");
                else if ((counts.Count > 0 && after[0].SpanStart < counts[0].SpanStart) || (streams.Count > 0 && after[0].SpanStart > streams[0].SpanStart))
                    problems.Add($"{name}.{m.Identifier.Text}: ExportPlan.AfterCountAsync (line {Line(after[0])}) sits between the count and ExportPlan.StreamAsync");
            }
        }

        // (5) the report builder: catalog and saved exports streamed at or under queue_rows (ReportExportRequestService) and ReportBuilder.ExportAsync
        var builder = Parse(sources["ReportBuilder"]);
        var countExport = Methods(builder, "CountExportAsync").SingleOrDefault();
        var insideCount = countExport is not null && SnapshotBeforeCount("ReportBuilder.CountExportAsync", countExport, ["SqlQueryRaw", "CountSql"]).Count == 0;
        if (!insideCount)
        {
            foreach (var m in Methods(builder, "ExportAsync")) problems.AddRange(SnapshotBeforeCount("ReportBuilder", m));
            var req = Parse(sources["ReportExportRequestService"]);
            var streamed = req.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(m => Calls(m, "StreamExportAsync").Any(i => !i.ArgumentList.Arguments.Any(a => a.NameColon?.Name.Identifier.Text == "commit")) && Calls(m, "CountExportAsync").Count > 0).ToList();
            if (streamed.Count == 0) problems.Add("ReportExportRequestService: the streamed (at or under queue_rows) export method was not found (seam)");
            foreach (var m in streamed) problems.AddRange(SnapshotBeforeCount("ReportExportRequestService", m));
        }

        return problems;
    }

    private static List<string> SnapshotBeforeCount(string name, MethodDeclarationSyntax m, string[]? countNames = null)
    {
        var problems = new List<string>();
        var snapshot = Calls(m, "BeginSnapshotAsync");
        var counts = Calls(m, countNames ?? CountNames);
        if (snapshot.Count == 0) problems.Add($"{name}.{m.Identifier.Text} (line {Line(m)}): calls ExportPlan.BeginSnapshotAsync before its count");
        else if (counts.Count > 0 && counts[0].SpanStart < snapshot[0].SpanStart)
            problems.Add($"{name}.{m.Identifier.Text}: the count at line {Line(counts[0])} runs before ExportPlan.BeginSnapshotAsync (line {Line(snapshot[0])})");
        return problems;
    }

    /// <summary>A commit in snapshot mode is skipped: it sits under an if/conditional whose condition names the snapshot state, or an earlier
    /// if on the snapshot state returns before it.</summary>
    private static bool SnapshotGuarded(MethodDeclarationSyntax method, InvocationExpressionSyntax commit)
    {
        static bool NamesSnapshot(SyntaxNode? condition) => condition is not null && Regex.IsMatch(condition.ToString(), "(?i)snapshot|RepeatableRead");

        foreach (var a in commit.Ancestors().TakeWhile(a => a != method))
        {
            // either branch (Developer rework, disclosed: the adoption sits in the else of 'if (snapshot is null)')
            if (a is IfStatementSyntax ifs && ifs.Span.Contains(commit.Span) && NamesSnapshot(ifs.Condition)) return true;
            if (a is ConditionalExpressionSyntax ce && NamesSnapshot(ce.Condition)) return true;
        }

        return method.DescendantNodes().OfType<IfStatementSyntax>()
            .Any(ifs => ifs.Span.End <= commit.SpanStart && NamesSnapshot(ifs.Condition) && ifs.Statement.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().Any());
    }

    /// <summary>The live sources the FR-R7-2 contract reads (the six interactive callers by file).</summary>
    public static IReadOnlyDictionary<string, string> LiveSnapshotSources() => new Dictionary<string, string>
    {
        ["AppDbContext"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "AppDbContext.cs")),
        ["ExportPlan"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "ExportPlan.cs")),
        ["ReportBuilder"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Reporting", "ReportBuilder.cs")),
        ["ReportExportRequestService"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Reporting", "ReportExportRequestService.cs")),
        ["AssetExport"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Assets", "AssetExport.cs")),
        ["LocationExport"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Locations", "LocationExport.cs")),
        ["AssetClassExport"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Catalog", "AssetClassExport.cs")),
        ["StockService"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Inventory", "StockService.cs")),
        ["AutomationRunLog"] = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Automation", "AutomationRunLog.cs")),
    };

    private const string GoodContext = """
        class AppDbContext {
            public async Task BeginTenantScopeAsync(Guid orgId, CancellationToken ct = default) => await BeginTenantScopeAsync(orgId, IsolationLevel.ReadCommitted, ct);
            public async Task BeginTenantScopeAsync(Guid orgId, System.Data.IsolationLevel isolation, CancellationToken ct, string? importSnapshot = null) { await Database.BeginTransactionAsync(isolation, ct); }
        }
        """;

    private const string GoodPlan = """
        static class ExportPlan {
            public static async Task BeginSnapshotAsync(AppDbContext db, CancellationToken ct) {
                var org = db.ScopeOrgId.Value;
                // a comment: CommitTenantScopeAsync never counts
                await db.CommitTenantScopeAsync(ct);
                await db.BeginTenantScopeAsync(org, IsolationLevel.RepeatableRead, ct, id);
            }
            public static async Task<CsvStream> StreamAsync(AppDbContext db, CancellationToken ct, bool commit = true) {
                await db.CommitTenantScopeAsync(ct);
                if (snapshot is null) await db.BeginTenantScopeAsync(org, ct);
                else await db.BeginTenantScopeAsync(org, IsolationLevel.RepeatableRead, ct, snapshot.Id);
                return null;
            }
        }
        """;

    private const string GoodCaller = """
        class AssetExport {
            public async Task<CsvStream> ExportAsync(CancellationToken ct) {
                await ExportPlan.BeginSnapshotAsync(db, ct);
                var count = await q.CountAsync(ct);
                await ExportPlan.AfterCountAsync(db, ct);
                return await ExportPlan.StreamAsync(db, ct);
            }
        }
        """;

    private const string GoodBuilder = """
        class ReportBuilder {
            public async Task<ExportCount> CountExportAsync(CompiledReport c, CancellationToken ct) {
                await ExportPlan.BeginSnapshotAsync(db, ct);
                var total = await db.Database.SqlQueryRaw<int>(CountSql(c)).SingleAsync(ct);
                return null;
            }
        }
        """;

    private static Dictionary<string, string> Synthetic(string? context = null, string? plan = null, string? caller = null, string? builder = null) => new()
    {
        ["AppDbContext"] = context ?? GoodContext, ["ExportPlan"] = plan ?? GoodPlan, ["ReportBuilder"] = builder ?? GoodBuilder,
        ["ReportExportRequestService"] = "class ReportExportRequestService { }", ["AssetExport"] = caller ?? GoodCaller,
    };

    [Fact] // FR-R7-2 finder control: a synthetic source that follows the contract has no problem (the finder does not flag the chosen shape)
    public void FR_R7_2_GivenSyntheticSnapshotSources_WhenScanned_ThenNoProblem()
    {
        var problems = SnapshotPlanProblems(Synthetic());

        Assert.True(problems.Count == 0, "no problem on the contract-shaped synthetic sources:\n" + string.Join("\n", problems));
    }

    [Theory] // FR-R7-2 finder negative controls: each broken shape is flagged
    [InlineData("old-signature")]
    [InlineData("no-overload")]
    [InlineData("read-committed-snapshot")]
    [InlineData("unguarded-commit")]
    [InlineData("no-after-count")]
    [InlineData("count-before-snapshot")]
    [InlineData("no-snapshot")]
    public void FR_R7_2_GivenBrokenSyntheticSource_WhenScanned_ThenFlagged(string broken)
    {
        var sources = broken switch
        {
            "old-signature" => Synthetic(context: GoodContext.Replace("CancellationToken ct = default)", "CancellationToken ct)", StringComparison.Ordinal)),
            "no-overload" => Synthetic(context: "class AppDbContext { public async Task BeginTenantScopeAsync(Guid orgId, CancellationToken ct = default) { } }"),
            "read-committed-snapshot" => Synthetic(plan: GoodPlan.Replace("IsolationLevel.RepeatableRead", "IsolationLevel.ReadCommitted", StringComparison.Ordinal)),
            // the read re-opens a default scope in snapshot mode too (Developer rework: replaces the earlier no-commit control, disclosed)
            "unguarded-commit" => Synthetic(plan: GoodPlan.Replace("else await db.BeginTenantScopeAsync(org, IsolationLevel.RepeatableRead, ct, snapshot.Id);", "else await db.BeginTenantScopeAsync(org, ct);", StringComparison.Ordinal)),
            "no-after-count" => Synthetic(caller: GoodCaller.Replace("await ExportPlan.AfterCountAsync(db, ct);", string.Empty, StringComparison.Ordinal)),
            "count-before-snapshot" => Synthetic(caller: "class AssetExport { public async Task<CsvStream> ExportAsync(CancellationToken ct) { var count = await q.CountAsync(ct); "
                                                         + "await ExportPlan.BeginSnapshotAsync(db, ct); return await ExportPlan.StreamAsync(db, ct); } }"),
            _ => Synthetic(caller: GoodCaller.Replace("await ExportPlan.BeginSnapshotAsync(db, ct);", string.Empty, StringComparison.Ordinal)),
        };

        var problems = SnapshotPlanProblems(sources);

        Assert.True(problems.Count > 0, $"the broken shape '{broken}' is flagged");
    }

    // ================================================================================================ FR-R7-3 domain rule 3 names the exceptions

    /// <summary>The eight tables the REL-R7-3 Developer decision (ruling RS) exempted instead of registering.</summary>
    private static readonly string[] DecidedTables =
    [
        "app.work_order_approval", "app.work_order_assignment", "app.team_member", "app.team_role_assignment", "app.delegation", "app.invitation",
        "app.notification", "platform.organization",
    ];

    /// <summary>The configuration and scratch deletes rule 3 names (the services and the closure tables).</summary>
    private static readonly string[] NamedDeletes = ["ClientOperations", "Restrictions", "AssetClassService", "LocationTypeService", "SiteCalendarService", "closure"];

    /// <summary>
    /// SHA-256 of each numbered standing ruling of docs/podium/domain-rules.md at d66f072 except rule 3 (its lines from "N. " up to the next
    /// rule or the section end, joined by LF, trailing whitespace trimmed). Computed from <c>git show d66f072:docs/podium/domain-rules.md</c>.
    /// </summary>
    private static readonly Dictionary<int, string> CommittedRuleHashes = new()
    {
        [1] = "b687f08bbf27af09df6125a6be89508bee05299be3fe2288a08705f85eb6c7e7",
        [2] = "35e77a2a032e04e0ee5252e1efd37e84ce9c2736c1afca2614e25871539e0936",
        [4] = "e3603ba1ea118661c908a4825880ffdadbef0e9552e75eba1a20a300f90445cd",
        [5] = "7f04e4706b1aeac9f5b07de3edaa90c9c7ed1adba79d04a5f1b65293aa08245c",
        [6] = "b9f7f6f3accf1d7189f0f4dd18e9de224ea334d5191dac35109404a60270822c",
        [7] = "35a997888acc3106d661104a0f97450bbfbfc94c829ec28a126208aff2a4c28b",
        [8] = "c7a494140dee3369d23fc90ab96ebd4a2680ddcdf1bfca2747bf5727a7a71f43",
        [9] = "fefe652d9392ff0d673fa60e7e7fa98a006668e03355319b024eb8bc6031ea14",
        [10] = "03e15b161c984a08e6dd84eb68e70a8cb7043bafc91b311d0e822cc6419d2983",
        [11] = "e4e717ec424ff438396ad2faf3b4aeae8a0bffb671eb2492802331e049dde965",
        [12] = "728c56086a31ea59178293cb22975980d18851d19d1df19798b7842480c17d8f",
        [13] = "7b23174bd69edef6dc008704e3da933e31f00dad85ef85b3c596f3999138aa8b",
        [14] = "1b805f0dd247a13a8cf07a8bc0d97ab099f74e8574dc4f42fb63b534b188fc9f",
        [15] = "921dc867b7c207d2e2cee1288bd157ed93366ab121fe23984d74ed418cd9c0a1",
    };

    /// <summary>The numbered rules of the "## Standing rulings" section: number to text (LF, trailing whitespace trimmed).</summary>
    public static Dictionary<int, string> StandingRules(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd() == "## Standing rulings");
        if (start < 0) throw new InvalidOperationException("domain-rules.md has no '## Standing rulings' section");
        var rules = new Dictionary<int, List<string>>();
        int? current = null;
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            var m = Regex.Match(lines[i], @"^(\d+)\. ");
            if (m.Success)
            {
                current = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                rules[current.Value] = [];
            }

            if (current is { } n) rules[n].Add(lines[i]);
        }

        return rules.ToDictionary(kv => kv.Key, kv => string.Join("\n", kv.Value).TrimEnd());
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false).GetBytes(text)));

    private static string ReadDoc(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot, .. parts]));

    /// <summary>The tables the "Conservative rule (REL-R7-3)" paragraph of docs/audit/table-registration.md names (backticked schema.table).</summary>
    private static List<string> RegistrationDecidedTables()
    {
        var text = ReadDoc("docs", "audit", "table-registration.md").Replace("\r\n", "\n", StringComparison.Ordinal);
        var at = text.IndexOf("**Conservative rule (REL-R7-3).**", StringComparison.Ordinal);
        Assert.True(at >= 0, "seam: table-registration.md has the 'Conservative rule (REL-R7-3)' paragraph");
        var end = text.IndexOf("\n\n", at, StringComparison.Ordinal);
        var paragraph = end < 0 ? text[at..] : text[at..end];
        return [.. Regex.Matches(paragraph, @"`((?:app|platform|audit|rules|reporting)\.[a-z0-9_]+)`").Select(m => m.Groups[1].Value)];
    }

    [Fact] // FR-R7-3 seam: docs/audit/table-registration.md names exactly the eight decided tables (so rule 3 and the registration name the same list)
    public void FR_R7_3_GivenTableRegistration_WhenRead_ThenNamesTheEightDecidedTables()
    {
        var listed = RegistrationDecidedTables();

        Assert.Equal(DecidedTables.OrderBy(t => t, StringComparer.Ordinal), listed.Distinct().OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact] // FR-R7-3: rule 3 of docs/podium/domain-rules.md names every table of the REL-R7-3 decision (the table-registration list) and the configuration and scratch deletes (RED today: rule 3 names only app.saml_assertion_seen)
    public void FR_R7_3_GivenDomainRule3_WhenRead_ThenNamesEveryExemptionAndDelete()
    {
        var rules = StandingRules(ReadDoc("docs", "podium", "domain-rules.md"));
        Assert.True(rules.ContainsKey(3), "domain-rules.md has a rule 3");
        var rule3 = rules[3];

        var tables = RegistrationDecidedTables().Distinct().ToList();
        var missingTables = tables.Where(t => !Regex.IsMatch(rule3, @"(?<![\w.])" + Regex.Escape(t) + @"(?![\w])")).ToList();
        var missingDeletes = NamedDeletes.Where(d => rule3.IndexOf(d, StringComparison.OrdinalIgnoreCase) < 0).ToList();

        Assert.True(missingTables.Count == 0 && missingDeletes.Count == 0,
            $"rule 3 names the REL-R7-3 exemptions and the configuration and scratch deletes; missing tables: [{string.Join(", ", missingTables)}]; missing deletes: [{string.Join(", ", missingDeletes)}]. Rule 3 now:\n{rule3}");
    }

    [Fact] // FR-R7-3: only rule 3 changes: rules 1, 2 and 4 to 15 are byte-identical (LF) to d66f072, and no rule is added or removed
    public void FR_R7_3_GivenDomainRules_WhenRead_ThenEveryOtherRuleUnchangedSinceD66f072()
    {
        var rules = StandingRules(ReadDoc("docs", "podium", "domain-rules.md"));

        Assert.Equal(Enumerable.Range(1, 15), rules.Keys.OrderBy(k => k));
        var changed = CommittedRuleHashes.Where(kv => Sha256(rules[kv.Key]) != kv.Value).Select(kv => kv.Key).ToList();
        Assert.True(changed.Count == 0, $"only rule 3 may change; changed since d66f072: rule(s) {string.Join(", ", changed)}");
    }

    // ================================================================================================ FR-R7-4 one rule for own versus delegated grants

    /// <summary>
    /// The scope of the site decision: the member whose body decides, and in it (a) whether EffectiveAccess.SitesFor is called and (b) the
    /// lines reading a member named Grants or OwnGrants.
    /// </summary>
    public static (bool CallsSitesFor, List<int> DirectReads) GrantUse(SyntaxNode scope)
    {
        var calls = Calls(scope, "SitesFor").Count > 0;
        var reads = scope.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(m => m.Name.Identifier.Text is "Grants" or "OwnGrants").Select(Line).ToList();
        return (calls, reads);
    }

    // qa27 amendment (CSE-FR3-5 ruling): whether EffectiveAccess.OwnSitesFor (own grants of exactly the key, no delegation) is called in the scope
    public static bool CallsOwnSitesFor(SyntaxNode scope) => Calls(scope, "OwnSitesFor").Count > 0; // qa27 amendment (CSE-FR3-5 ruling)

    // qa27 amendment (CSE-FR3-5 ruling): the all-sites (organization-wide) decisions, which must use own grants only
    private static readonly HashSet<string> AllSitesDecisions = new(StringComparer.Ordinal) { "AllSitesFilter", "FirstStepsService" }; // qa27 amendment (CSE-FR3-5 ruling)

    private static SyntaxNode SiteDecisionScope(string where)
    {
        switch (where)
        {
            case "AllSitesFilter":
            {
                var root = ParseFile("Wrenchwell.Api", "Infrastructure", "Pipeline.cs");
                return root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.Text == "AllSitesFilter");
            }
            case "FirstStepsService":
            {
                var root = ParseFile("Wrenchwell.Modules.Imports", "FirstStepsService.cs");
                return root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.Text == "FirstStepsService");
            }
            case "LocationExport.ExportSitesAsync":
                return Methods(ParseFile("Wrenchwell.Modules.Locations", "LocationExport.cs"), "ExportSitesAsync").Single();
            case "AssetAccess.SitesAsync":
                return Methods(ParseFile("Wrenchwell.Modules.Assets", "AssetAccess.cs"), "SitesAsync").Single();
            default:
                throw new ArgumentOutOfRangeException(nameof(where));
        }
    }

    [Theory] // FR-R7-4: the four site decisions call EffectiveAccess.SitesFor (own grants of the key united with delegated grants of exactly that key) and read neither .Grants nor .OwnGrants (RED today: AllSitesFilter, FirstStepsService and LocationExport read OwnGrants, AssetAccess reads Grants)
    // qa27 amendment (CSE-FR3-5 ruling): a delegated grant never satisfies an all-sites requirement, so AllSitesFilter and FirstStepsService call
    // EffectiveAccess.OwnSitesFor and NOT SitesFor; the site-scoped decisions (LocationExport, AssetAccess) call SitesFor and NOT OwnSitesFor
    [InlineData("AllSitesFilter")]
    [InlineData("FirstStepsService")]
    [InlineData("LocationExport.ExportSitesAsync")]
    [InlineData("AssetAccess.SitesAsync")]
    public void FR_R7_4_GivenSiteDecision_WhenScanned_ThenUsesSitesForOnly(string where)
    {
        var scope = SiteDecisionScope(where); // qa27 amendment (CSE-FR3-5 ruling)
        var (calls, reads) = GrantUse(scope); // qa27 amendment (CSE-FR3-5 ruling)
        var callsOwn = CallsOwnSitesFor(scope); // qa27 amendment (CSE-FR3-5 ruling)
        var allSites = AllSitesDecisions.Contains(where); // qa27 amendment (CSE-FR3-5 ruling)

        Assert.True(reads.Count == 0, $"{where}: reads no .Grants / .OwnGrants (read at line(s) {string.Join(", ", reads)})"); // qa27 amendment (CSE-FR3-5 ruling)
        if (allSites) // qa27 amendment (CSE-FR3-5 ruling)
        {
            Assert.True(callsOwn && !calls, // qa27 amendment (CSE-FR3-5 ruling)
                $"{where} (all-sites decision, CSE-FR3-5): calls EffectiveAccess.OwnSitesFor ({callsOwn}) and not SitesFor ({calls}): a delegated grant never satisfies all sites"); // qa27 amendment (CSE-FR3-5 ruling)
        }
        else // qa27 amendment (CSE-FR3-5 ruling)
        {
            Assert.True(calls && !callsOwn, // qa27 amendment (CSE-FR3-5 ruling)
                $"{where} (site-scoped decision): calls EffectiveAccess.SitesFor ({calls}) and not OwnSitesFor ({callsOwn})"); // qa27 amendment (CSE-FR3-5 ruling)
        }
    }

    [Fact] // FR-R7-4 finder negative control: on a synthetic source a .Grants and an .OwnGrants read are flagged, a SitesFor call is seen, a comment does not count
    public void FR_R7_4_GivenSyntheticSource_WhenScanned_ThenReadsFlaggedAndSitesForSeen()
    {
        var root = Parse("""
            class Probe
            {
                void M(EffectiveAccess a)
                {
                    var s = a.SitesFor("assets.export");
                    var x = a.Grants.TryGetValue("k", out var g);
                    var y = a.OwnGrants.ContainsKey("k");
                    // var z = a.Grants; a.SitesFor("k")
                }
            }
            """);

        var (calls, reads) = GrantUse(root);
        var (callsNone, _) = GrantUse(Parse("class P { void M(EffectiveAccess a) { /* a.SitesFor(\"k\") */ } }"));

        Assert.True(calls);
        Assert.Equal(2, reads.Count);
        Assert.False(callsNone);

        // qa27 amendment (CSE-FR3-5 ruling): OwnSitesFor and SitesFor are told apart (neither counts as the other), and a comment does not count
        var ownOnly = Parse("class P { void M(EffectiveAccess a) { var s = a.OwnSitesFor(\"records.approve\"); } }"); // qa27 amendment (CSE-FR3-5 ruling)
        Assert.True(CallsOwnSitesFor(ownOnly)); // qa27 amendment (CSE-FR3-5 ruling)
        Assert.False(GrantUse(ownOnly).CallsSitesFor); // qa27 amendment (CSE-FR3-5 ruling)
        Assert.False(CallsOwnSitesFor(root)); // qa27 amendment (CSE-FR3-5 ruling): the probe calls SitesFor only
        Assert.False(CallsOwnSitesFor(Parse("class P { void M(EffectiveAccess a) { /* a.OwnSitesFor(\"k\") */ } }"))); // qa27 amendment (CSE-FR3-5 ruling)
    }
}
