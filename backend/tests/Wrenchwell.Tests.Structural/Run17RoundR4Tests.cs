using System.Reflection;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 R4 security baseline, S17-20 (Tools Program.cs:83-92, red first against 89d6c1fd): seed-dev and seed-perf write demo users with known
/// passwords, so they refuse any database that is not a run-scoped development database, before touching it. The rule (orchestrator, R4 table):
/// the name starts with "wrenchwell_" AND contains "_dev" or "_run"; null, empty or anything else is refused.
/// The guard is a public static helper the Developer adds: Wrenchwell.Tools.DevSeedGuard.EnsureDevDatabase(string? name), throwing on a refused name
/// (any exception) and returning normally on an accepted one. This test project does not reference Wrenchwell.Tools (and R4 adds no project
/// reference), so the tool assembly is loaded from its build output (src/Wrenchwell.Tools/bin/&lt;config&gt;/&lt;tfm&gt;, same as this project) and the
/// guard reached by reflection; red while the type is absent.
/// G1: the guard accepts run-scoped dev names and refuses every other name.
/// G2: in Program.cs the "seed-dev" and "seed-perf" cases call DevSeedGuard.EnsureDevDatabase BEFORE building services or running the seed.
/// </summary>
public sealed class Run17RoundR4Tests
{
    private static string Backend => RepoPaths.Backend;

    private static readonly string[] Accepted =
    [
        "wrenchwell_20261206_run17_dev_a", "wrenchwell_dev", "wrenchwell_20261206_run17", "wrenchwell_run9_scratch", "wrenchwell_qa_dev_local",
        // Run 17 Gate 4 self-close R1 (CR1-6, DISCLOSED EDIT by QA): a run label with a letter suffix, and a dated run plus dev segment
        "wrenchwell_run13b_chain", "wrenchwell_20261111_run7_dev_r1",
    ];

    private static readonly string?[] Refused =
    [
        null, "", "   ", "wrenchwell", "wrenchwell_prod", "wrenchwell_production", "wrenchwell_acme", "postgres", "acme_dev", "acme_run17",
        "prod_wrenchwell_dev", "wrenchwelldev_run",
        // Run 17 Gate 4 self-close R1 (CR1-6, DISCLOSED EDIT by QA): "_dev" / "_run" as a substring is not enough; a "_"-separated segment must
        // equal "dev" or match ^run[0-9]+[a-z]?$
        "wrenchwell_devices_prod", "wrenchwell_prod_runtime", "wrenchwell_rundown", "wrenchwell_prod_devops",
        // Run 17 Gate 4 self-close R2 (CR2-6, DISCLOSED EDIT by QA; red at db1888f8): a dev or run segment does not make a production, live or shared
        // database a dev one (each of these has an accepted segment today)
        "wrenchwell_prod_run3", "wrenchwell_shared_dev", "wrenchwell_live_run9", "wrenchwell_run17_production",
    ];

    private static Assembly LoadTools()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Wrenchwell.Tools");
        if (loaded is not null) return loaded;
        var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var path = Path.Combine(Backend, "src", "Wrenchwell.Tools", "bin", bin.Parent!.Name, bin.Name, "Wrenchwell.Tools.dll");
        Assert.True(File.Exists(path), $"Wrenchwell.Tools.dll is built at {path} (build backend\\Wrenchwell.sln first)");
        return Assembly.LoadFrom(path);
    }

    private static MethodInfo Guard()
    {
        var type = LoadTools().GetType("Wrenchwell.Tools.DevSeedGuard");
        Assert.True(type is not null, "Wrenchwell.Tools.DevSeedGuard is absent (S17-20: the seed-dev / seed-perf database guard)");
        var method = type!.GetMethod("EnsureDevDatabase", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
        Assert.True(method is not null, "public static DevSeedGuard.EnsureDevDatabase(string? name) is absent");
        return method!;
    }

    private static Exception? Call(MethodInfo guard, string? name)
    {
        try
        {
            guard.Invoke(null, [name]);
            return null;
        }
        catch (TargetInvocationException e)
        {
            return e.InnerException ?? e;
        }
    }

    [Fact] // S17-20 G1 (red first: DevSeedGuard absent): run-scoped dev database names pass; null, empty, other prefixes and names without _dev / _run are refused
    public void S17_20_G1_DevSeedGuard_accepts_only_run_scoped_dev_databases()
    {
        var guard = Guard();
        var wronglyRefused = Accepted.Where(n => Call(guard, n) is not null).Select(n => $"{n}: {Call(guard, n)!.Message}").ToList();
        var wronglyAccepted = Refused.Where(n => Call(guard, n) is null).Select(n => n is null ? "(null)" : $"'{n}'").ToList();
        Assert.True(wronglyRefused.Count == 0, "refused a run-scoped dev database: " + string.Join("; ", wronglyRefused));
        Assert.True(wronglyAccepted.Count == 0, "accepted a non-dev database: " + string.Join(", ", wronglyAccepted));
    }

    [Fact] // S17-20 G2 (red first): the seed-dev and seed-perf cases call DevSeedGuard.EnsureDevDatabase before AddWrenchwell and before the seed runs
    public void S17_20_G2_seed_commands_call_the_guard_before_touching_the_database()
    {
        var program = File.ReadAllText(Path.Combine(Backend, "src", "Wrenchwell.Tools", "Program.cs"));
        var problems = new List<string>();
        foreach (var (command, seedCall) in new[] { ("seed-dev", "DevSeed.RunAsync"), ("seed-perf", "DevSeedPerf.RunAsync") })
        {
            var m = Regex.Match(program, $"case \"{Regex.Escape(command)}\":(?<body>.*?)\\bbreak;", RegexOptions.Singleline);
            if (!m.Success) { problems.Add($"case \"{command}\" not found"); continue; }
            var body = m.Groups["body"].Value;
            var guard = body.IndexOf("DevSeedGuard.EnsureDevDatabase(", StringComparison.Ordinal);
            var services = body.IndexOf("AddWrenchwell(", StringComparison.Ordinal);
            var seed = body.IndexOf(seedCall + "(", StringComparison.Ordinal);
            if (guard < 0) { problems.Add($"{command}: no DevSeedGuard.EnsureDevDatabase call"); continue; }
            if (services >= 0 && guard > services) problems.Add($"{command}: the guard runs after AddWrenchwell");
            if (seed < 0) problems.Add($"{command}: {seedCall} not found (control)");
            else if (guard > seed) problems.Add($"{command}: the guard runs after {seedCall}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
