namespace Wrenchwell.Packs.Contracts;

/// <summary>
/// Named code extension points (PLT-37, panel review R-14): where rule data alone cannot express a rule, a pack supplies
/// deterministic code behind one of these interfaces. Every number such code uses comes from <see cref="IRuleValues"/>
/// (versioned, cited data), never from a literal. Calculations are never delegated to a model (DI4).
/// This assembly references nothing, so pack assemblies depend only on it.
/// </summary>
public interface IPackExtension
{
    /// <summary>The pack code (platform.pack.code) this extension belongs to.</summary>
    string PackCode { get; }
}

/// <summary>Rule values as of a date, with their citation (the as-of lookup of PDM section 8).</summary>
public interface IRuleValues
{
    DateOnly AsOf { get; }

    decimal Number(string ruleSet, string key);

    bool Flag(string ruleSet, string key);

    string Citation(string ruleSet, string key);
}

// Run 9 R1 (fork K510; Addendum D2, PK1): the unused pack-code seams IDeadlineClockExtension and IReadingCalculationExtension were
// removed: deadline clocks are template data over the core clock engine and calculations are core code in
// Wrenchwell.Modules.Calculations with pack parameter sets only, so a pack never ships clock or calculation code.

/// <summary>A pack's maximum-interval rule for planned work: a PM with a legal maximum interval cannot drift past it.</summary>
public interface IMaximumIntervalExtension : IPackExtension
{
    string IntervalCode { get; }

    DateOnly LatestAllowed(DateOnly lastDone, IRuleValues rules);
}
