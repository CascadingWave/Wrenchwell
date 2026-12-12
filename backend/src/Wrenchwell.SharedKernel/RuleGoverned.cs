namespace Wrenchwell.SharedKernel;

/// <summary>
/// Marks a decision function whose thresholds must come from rule data (PLT-37). The structural test fails the build
/// when a marked method contains a numeric literal other than 0 or 1 (obligation O10).
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
public sealed class RuleGovernedAttribute : Attribute;
