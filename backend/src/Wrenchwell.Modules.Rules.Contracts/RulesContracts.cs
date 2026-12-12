namespace Wrenchwell.Modules.Rules.Contracts;

public sealed record RuleValueView(string Key, string Kind, decimal? Number, string? Text, bool? Bool, DateOnly? Date, string? Json, string? Unit, string? Citation, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record RuleSetVersionView(Guid Id, string Name, int Version, string Scope, string? PackCode, string Status, string? SourceCitation,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, Guid CreatedBy, string? CreatedByName, Guid? ApprovedBy, string? ApprovedByName, DateTimeOffset? ApprovedAt,
    IReadOnlyList<RuleValueView> Values);

public sealed record RuleSetSummary(string Name, string? PackCode, int Versions, int? ApprovedVersion, string? CurrentScope, DateOnly? EffectiveFrom, string? SourceCitation);

public sealed record NewRuleValue(string Key, decimal? Number, bool? Bool, string? Text, DateOnly? Date, string? Json, string? Unit, string? Citation);

public sealed record DraftRuleSetRequest(string Name, DateOnly EffectiveFrom, string SourceCitation, IReadOnlyList<NewRuleValue> Values);

public sealed record AsOfValue(string SetName, int SetVersion, string Key, decimal? Number, bool? Bool, string? Text, string? Json, string? Unit, string? Citation, DateOnly AsOf,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record PackView(Guid Id, string Code, string Name, string InstalledVersion, string Status, IReadOnlyList<PackContentView> Content);

public sealed record PackContentView(Guid Id, string Version, string SourceCitation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, DateOnly ReleasedOn, string Status, string ContentsSummary);
