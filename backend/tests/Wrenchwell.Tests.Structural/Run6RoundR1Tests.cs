using System.Reflection;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 round R1a structural checks for the carry-overs (CO-R6-1 to CO-R6-4; Runs/Run6/work/grounding_C.md). Written before the code: source
/// text and reflection BY NAME only, so this file compiles today and fails red until the fixes exist.
/// 1. CO-R6-1-AC2: the identifier KeepAverage appears nowhere in backend/src (C# source, comments included) and StockPost has no such member.
/// 2. CO-R6-2-AC6 (D2): the in-transit arithmetic (shipped minus received of a transfer line) has ONE implementation in the Inventory module.
/// 3. CO-R6-3-AC4 (D6): no constant InventoryR4Errors.ReasonInvalid; CO-R6-3-AC8 (D10): no literal "CodedException(422," in CalibrationService.cs.
/// 4. CO-R6-4-AC2 (O3): the pending-extension query exists once in DeadlineClocks.cs and the close path (OnOrderClosedAsync) withdraws.
/// 5. CO-R6-4-AC9 (CSE-27): the four new audit names are in backend/src and in docs/audit/event-catalog.md, each with three segments.
/// </summary>
public sealed class Run6RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static IEnumerable<string> SourceFiles(string dir) =>
        Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string StripCsComments(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Src, .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact] // CO-R6-1-AC2: KeepAverage is retired: no source file under backend/src names it and the StockPost record has no KeepAverage member
    public void CO_R6_1_AC2_GivenSource_WhenSearched_ThenNoKeepAverage()
    {
        var hits = SourceFiles(Src).Where(f => File.ReadAllText(f).Contains("KeepAverage", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Src, f)).ToList();
        Assert.True(hits.Count == 0, "KeepAverage is still named in: " + string.Join(", ", hits));

        Type? stockPost = null;
        try
        {
            stockPost = Assembly.Load("Wrenchwell.Modules.Inventory.Contracts").GetTypes().FirstOrDefault(t => t.Name == "StockPost");
        }
        catch (FileNotFoundException)
        {
        }

        if (stockPost is not null) Assert.Null(stockPost.GetProperty("KeepAverage"));
    }

    [Fact] // CO-R6-2-AC6 (D2): one in-transit implementation: the expression "QuantityShipped - (l.QuantityReceived ?? 0m)" appears once in the Inventory module (today ReservationService and TransferService both carry it)
    public void CO_R6_2_D2_GivenInventorySource_WhenSearched_ThenOneInTransitQuery()
    {
        var pattern = new Regex(@"QuantityShipped\s*-\s*\(\s*\w+\.QuantityReceived\s*\?\?\s*0m\s*\)");
        var hits = SourceFiles(Path.Combine(Src, "Wrenchwell.Modules.Inventory"))
            .SelectMany(f => pattern.Matches(StripCsComments(File.ReadAllText(f))).Select(_ => Path.GetFileName(f))).ToList();
        Assert.True(hits.Count == 1, $"in-transit arithmetic implemented {hits.Count} times: " + string.Join(", ", hits));
    }

    [Fact] // CO-R6-3-AC4 (D6): one reason code: InventoryR4Errors has no ReasonInvalid constant
    public void CO_R6_3_D6_GivenContracts_WhenSearched_ThenNoReasonInvalid()
    {
        var text = StripCsComments(Read("Wrenchwell.Modules.Inventory.Contracts", "InventoryR4Contracts.cs"));
        Assert.DoesNotContain("ReasonInvalid", text, StringComparison.Ordinal);
    }

    [Fact] // CO-R6-3-AC8 (D10): CalibrationService answers every 422 through UnprocessableStatus (no literal "CodedException(422,")
    public void CO_R6_3_D10_GivenCalibrationService_WhenSearched_ThenNoLiteral422()
    {
        var text = StripCsComments(Read("Wrenchwell.Modules.Inventory", "CalibrationService.cs"));
        Assert.True(!Regex.IsMatch(text, @"CodedException\(\s*422\s*,"), "CalibrationService.cs still throws CodedException(422, ...)");
    }

    [Fact] // CO-R6-4-AC2 (O3): the pending-extension withdrawal exists once (one query for Requested extensions in DeadlineClocks.cs) and the close path uses it
    public void CO_R6_4_O3_GivenDeadlineClocks_WhenSearched_ThenWithdrawalOnceAndUsedOnClose()
    {
        var text = StripCsComments(Read("Wrenchwell.Modules.Work", "DeadlineClocks.cs"));
        var queries = Regex.Matches(text, @"Status\s*==\s*ES\.Requested\s*\)\s*\.ToListAsync").Count;
        Assert.True(queries == 1, $"the pending-extension query appears {queries} times in DeadlineClocks.cs");
        var close = Regex.Match(text, @"Task\s+OnOrderClosedAsync\s*\(.*?(?=\n    (internal|public|private)\s)", RegexOptions.Singleline);
        Assert.True(close.Success, "OnOrderClosedAsync exists");
        Assert.True(close.Value.Contains("Withdraw", StringComparison.Ordinal), "OnOrderClosedAsync withdraws pending extensions (calls the shared withdrawal)");
    }

    private static readonly string[] Cse27Events =
    [
        "workorders.timeentry.limit_flagged", "comments.comment.first_shown", "requests.intakelink.reviewer_deactivated", "requests.request.retention_released",
    ];

    public static TheoryData<string> Cse27() => new(Cse27Events);

    [Theory] // CO-R6-4-AC9 (CSE-27): each new audit name has three segments, is declared in backend/src and is listed in docs/audit/event-catalog.md
    [MemberData(nameof(Cse27))]
    public void CO_R6_4_CSE27_GivenNewEvent_WhenRegistryChecked_ThenInSourceAndCatalog(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        Assert.True(SourceFiles(Src).Any(f => File.ReadAllText(f).Contains($"\"{name}\"", StringComparison.Ordinal)), $"{name} is declared in backend/src");
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        Assert.Contains(name, catalog, StringComparison.Ordinal);
    }
}
