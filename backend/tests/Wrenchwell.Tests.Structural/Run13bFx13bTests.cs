using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R4 carried fixes (QA, red first), structural part: FX13b-5 (RecomputeAsync checks Pending before the series lock), FX13b-6 (the
/// contractor documentation reminder pages by keyset with a bound and a warning, no single 2,000 window), FX13b-7 (the operation id is never
/// written to the shared test client's Headers outside the middleware tests), FX13b-10 (the data dictionary has a row for every migration
/// M251..M263, M254 recorded as a gap), FX13b-11 (the ALD advisory reads couplings in one query, not per appliance). The integration items
/// are in Tests.Integration/Run13b/HealthcareFx13bTests. Asserted on source text where an integration test would need thousands of rows or a
/// second lock-holding connection with timing (disclosed). Missing files make a test FAIL with a message, never throw unhandled.
/// </summary>
public sealed class Run13bFx13bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Integration => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration");

    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return Regex.Replace(File.ReadAllText(path), @"//[^\n]*", string.Empty);
    }

    private static string Body(string text, string signature)
    {
        var start = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the source carries \"{signature}\"");
        var open = text.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
        }

        Assert.Fail($"\"{signature}\": unbalanced braces");
        return string.Empty;
    }

    [Fact] // FX13b-5-AC1/AC2: RecomputeAsync reads the request's state with its series key and returns before pg_advisory_xact_lock when it is not pending; the post-lock re-check stays (AC3)
    public void FX13b5_GivenRecompute_ThenPendingCheckBeforeLock()
    {
        var body = Body(Read(Path.Combine(Src, "Wrenchwell.Modules.Calculations", "CalculationServices.cs")), "public async Task<bool> RecomputeAsync(");
        var lockAt = body.IndexOf("pg_advisory_xact_lock", StringComparison.Ordinal);
        Assert.True(lockAt > 0, "RecomputeAsync takes the series lock");
        var pending = body.IndexOf("CalcRecomputeStates.Pending", StringComparison.Ordinal);
        Assert.True(pending >= 0 && pending < lockAt, $"the Pending check comes before the lock (first Pending at {pending}, lock at {lockAt})");
        Assert.True(body.IndexOf("CalcRecomputeStates.Pending", lockAt, StringComparison.Ordinal) > lockAt, "the post-lock re-check stays");
    }

    [Fact] // FX13b-6-AC1/AC3: the sweep pages candidates by keyset (CreatedAt, Id) 500 at a time with an absolute bound and one LogWarning when it is hit; the administrators are paged too; no single Take(ScanMax) window
    public void FX13b6_GivenReminderSweep_ThenKeysetPagedWithBound()
    {
        var text = Read(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant", "ContractorDocumentationReminders.cs"));
        Assert.DoesNotContain(".Take(ScanMax)", text, StringComparison.Ordinal);
        Assert.Contains("LogWarning", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\b500\b"), text);
        Assert.Matches(new Regex(@"\b100\b"), text);
        Assert.Matches(new Regex(@"CreatedAt\s*>|\.CreatedAt\s*==[^;]*Id\s*>|CompareTo", RegexOptions.CultureInvariant), text);
        Assert.Contains("DedupePrefix = \"refrigerant.contractor_doc:\"", text, StringComparison.Ordinal);
    }

    private static readonly Regex SharedOpWrite = new(@"Headers\s*\[\s*[^\]]*(OpHeader|Operation-Id|ClientOperationMiddleware\.Header)[^\]]*\]\s*=(?!=)", RegexOptions.CultureInvariant);

    /// <summary>FX13b-7: the files that may write the operation id into the shared Headers on purpose (they test the middleware header itself).</summary>
    private static readonly string[] OpHeaderAllowList = ["Identity/R6fSecretsAndSignInTests.cs", "Operations/R6dClosureTests.cs"];

    [Fact] // FX13b-7-AC3: no integration test source writes the operation id header into the shared ApiClient.Headers outside the allow-list
    public void FX13b7_GivenIntegrationSources_ThenNoSharedOperationIdWrite()
    {
        var offenders = Directory.GetFiles(Integration, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(p => (Rel: Path.GetRelativePath(Integration, p).Replace('\\', '/'), Text: File.ReadAllText(p)))
            .Where(f => !OpHeaderAllowList.Contains(f.Rel) && SharedOpWrite.IsMatch(f.Text)).Select(f => f.Rel).ToList();
        Assert.True(offenders.Count == 0, "FX13b-7: the operation id goes per request (ApiClient.Op / FlowScope), never the shared Headers: " + string.Join(", ", offenders));
    }

    [Fact] // FX13b-7-AC3 negative control: a planted offender line is caught by the pin's pattern; a per-request call is not
    public void FX13b7_GivenPlantedOffender_ThenCaught()
    {
        Assert.Matches(SharedOpWrite, "        c.Headers[R9Calc.OpHeader] = op ?? Guid.NewGuid().ToString();");
        Assert.Matches(SharedOpWrite, "        x.Admin.Headers[\"X-Client-Operation-Id\"] = clientId.ToString();");
        Assert.DoesNotMatch(SharedOpWrite, "        return await c.PutAsync(path, body, ApiClient.Op(op, OpHeader));");
        Assert.DoesNotMatch(SharedOpWrite, "        c.Headers[R6.RemoteIpHeader] = ip;");
    }

    [Fact] // FX13b-7-AC1: ApiClient has per-request overloads for PUT, PATCH and DELETE (the POST one of Run 14 R6 mirrored)
    public void FX13b7_GivenApiClient_ThenPerRequestOverloads()
    {
        var text = Read(Path.Combine(Integration, "Infrastructure", "ApiClient.cs"));
        foreach (var m in new[] { "PutAsync(string path, object? body, IReadOnlyDictionary<string, string> requestHeaders)", "PatchAsync(string path, object? body, IReadOnlyDictionary<string, string>?",
                     "DeleteAsync(string path, IReadOnlyDictionary<string, string>?" })
            Assert.Contains(m, text, StringComparison.Ordinal);
    }

    [Fact] // FX13b-10-AC1: docs/data-dictionary/migrations.md has a row for M251, M252, M253, M255, M256 and every Run 13b migration M257..M263; M254 is recorded as an absent number
    public void FX13b10_GivenDataDictionary_ThenEveryMigrationHasARow()
    {
        var text = Read(Path.Combine(RepoRoot, "docs", "data-dictionary", "migrations.md"));
        foreach (var n in new[] { 251, 252, 253, 255, 256, 257, 258, 259, 260, 261, 262, 263 })
            Assert.True(text.Contains($"| M{n} |", StringComparison.Ordinal), $"FX13b-10: migrations.md has a row for M{n}");
        Assert.Contains("M254", text, StringComparison.Ordinal);
    }

    [Fact] // FX13b-11-AC1: AldAdvisoryRows.RowsAsync reads the couplings for the page in one query (no AnyAldCoupledAsync call inside the per-appliance loop); site content stays memoised per site (ExceedanceContent cache)
    public void FX13b11_GivenAldAdvisory_ThenOneCouplingQuery()
    {
        var text = Read(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant", "RefrigerantR5Services.cs"));
        var cls = Body(text, "public sealed class AldAdvisoryRows(");
        var rows = Body(cls, "public async Task<IReadOnlyList<JsonObject>> RowsAsync(");
        var loop = rows.IndexOf("foreach", StringComparison.Ordinal);
        Assert.True(loop > 0, "RowsAsync loops over the appliances");
        Assert.DoesNotContain("AnyAldCoupledAsync(r.Id", rows[loop..], StringComparison.Ordinal);
        Assert.Contains("_cache", Read(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant", "ExceedanceContent.cs")), StringComparison.OrdinalIgnoreCase);
    }
}
