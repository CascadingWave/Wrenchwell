using System.Reflection;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R1a, CO-R7-5 (test defect, QA-owned fix): Run4 R1aIsolationTests must not depend on the order xUnit picks inside the class. The
/// class's own test methods are invoked in-process against the one test database: the EF round-trip test (which COMMITS an open clock-template
/// version of organization B) before the cross-organization update test (AC1, the known failure: ck_clock_template_version_effective, 23514),
/// then every method of the class in 20 seeded permutations (AC3). Running the update test alone and the whole class through the runner is the
/// rest of AC3. Synthetic data only.
/// </summary>
public sealed class R1aIsolationOrderTests(TestDatabase fx)
{
    private const string EfRoundTrip = nameof(R1aIsolationTests.GivenEfScope_WhenReadingAndWritingM046Rows_ThenTheyRoundTrip_AndScopeAIsBlind);
    private const string Update = nameof(R1aIsolationTests.GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem);

    /// <summary>Every [Fact] and every [Theory] case (MemberData / InlineData expanded) of R1aIsolationTests, in declaration order.</summary>
    private static List<(string Name, MethodInfo Method, object?[] Args)> Cases()
    {
        var cases = new List<(string, MethodInfo, object?[])>();
        foreach (var m in typeof(R1aIsolationTests).GetMethods(BindingFlags.Public | BindingFlags.Instance).OrderBy(m => m.MetadataToken))
        {
            if (m.GetCustomAttribute<TheoryAttribute>() is not null)
            {
                foreach (var data in m.GetCustomAttributes<InlineDataAttribute>()) cases.Add(($"{m.Name}({string.Join(",", data.Data)})", m, data.Data));
                if (m.GetCustomAttribute<MemberDataAttribute>() is not null)
                {
                    foreach (var table in R1aIsolationTests.AllTables) cases.Add(($"{m.Name}({table})", m, [table]));
                }
            }
            else if (m.GetCustomAttribute<FactAttribute>() is not null)
            {
                cases.Add((m.Name, m, []));
            }
        }

        return cases;
    }

    private static Task RunAsync(R1aIsolationTests t, MethodInfo m, object?[] args) => (Task)m.Invoke(t, args)!;

    [Fact] // CO-R7-5-AC1 (red first on main: the update test throws 23514 ck_clock_template_version_effective after the EF round-trip committed its open version): EF round-trip first, the cross-organization update test second, one database: both pass
    public async Task CO_R7_5_AC1_GivenEfRoundTripFirst_WhenUpdateTestRunsSecond_ThenBothPass()
    {
        var t = new R1aIsolationTests(fx);
        var all = Cases();
        await RunAsync(t, all.Single(c => c.Name == EfRoundTrip).Method, []);
        await RunAsync(t, all.Single(c => c.Name == Update).Method, []);
    }

    [Fact] // CO-R7-5-AC3: every test case of the class, in 20 seeded permutations (each starting after the committing tests have run at least once), all pass
    public async Task CO_R7_5_AC3_GivenTheClass_WhenRunIn20Orders_ThenEveryCasePasses()
    {
        var t = new R1aIsolationTests(fx);
        var all = Cases();
        Assert.True(all.Count >= 19, $"the class has its {all.Count} cases");
        var failures = new List<string>();
        for (var round = 0; round < 20; round++)
        {
            var rng = new Random(7000 + round); // seeded: each order is reproducible from its round number
            var order = all.OrderBy(_ => rng.Next()).ToList();
            if (round == 1) order.Reverse();
            foreach (var (name, method, args) in order)
            {
                try
                {
                    await RunAsync(t, method, args);
                }
                catch (Exception e)
                {
                    failures.Add($"round {round} {name}: {(e is TargetInvocationException { InnerException: { } i } ? i : e).GetType().Name} {(e.InnerException ?? e).Message.Split('\n')[0]}");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failing case runs:\n" + string.Join("\n", failures.Take(15)));
    }
}
