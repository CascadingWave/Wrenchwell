namespace Wrenchwell.Tools;

/// <summary>
/// Run 17 R4 (S17-20): seed-dev and seed-perf write demo users with known passwords, so they run only against a run-scoped development database.
/// The rule: the database name starts with "wrenchwell_" and has a "_"-separated segment "dev" or run&lt;number&gt; (CR1-6); null, empty or any other name is refused before the
/// command builds services or touches the database.
/// </summary>
public static class DevSeedGuard
{
    public static void EnsureDevDatabase(string? name)
    {
        // Gate 4 self-close review (CR1-6): a whole "_"-separated segment must be "dev" or a run label (run<number>, optional letter), so look-alike
        // names such as wrenchwell_devices_prod or wrenchwell_prod_runtime are refused
        var accepted = !string.IsNullOrWhiteSpace(name)
            && name.StartsWith("wrenchwell_", StringComparison.Ordinal)
            && name.Split('_').Skip(1).Any(s => s == "dev" || System.Text.RegularExpressions.Regex.IsMatch(s, "^run[0-9]+[a-z]?$"))
            // review round 2 (CR2-6): a production-like segment refuses the name whatever else it holds (wrenchwell_dev stays allowed on purpose)
            && !name.Split('_').Skip(1).Any(s => s is "prod" or "production" or "shared" or "live");
        if (!accepted)
        {
            throw new InvalidOperationException(
                "Demo seeding runs only against a run-scoped development database: WW_Db__Name must start with wrenchwell_ and contain _dev or _run.");
        }
    }
}
