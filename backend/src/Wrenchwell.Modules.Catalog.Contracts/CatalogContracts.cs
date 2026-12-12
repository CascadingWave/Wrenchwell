namespace Wrenchwell.Modules.Catalog.Contracts;

// ---------- contracts other modules use (the asset builder, imports, reports) ----------

/// <summary>A class default field: which custom field applies to assets of the class, its default value (JSON) and whether the class requires it.</summary>
public sealed record ClassDefaultFieldRef(Guid CustomFieldDefinitionId, string Label, string DataKind, string? DefaultValueJson, string? DefaultValueText, bool Required);

/// <summary>What an asset of the class starts with (fn-ast-class-defaults): applied once at creation, never overwriting values.</summary>
public sealed record AssetClassDefaults(
    Guid ClassId,
    string Name,
    string Status,
    Guid? ParentClassId,
    string? NamingConvention,
    Guid? DefaultCriticalityLevelId,
    IReadOnlyList<ClassDefaultFieldRef> Fields);

public sealed record AssetClassOption(Guid Id, string Name, Guid? ParentClassId, string? NamingConvention, Guid? DefaultCriticalityLevelId);

/// <summary>Asset classes as other modules need them (AST-09). Organization-scoped; another organization's id is "absent".</summary>
public interface IAssetClassCatalog
{
    /// <summary>Any class, active or retired (an existing asset keeps a retired class), or null when absent.</summary>
    Task<AssetClassDefaults?> FindAsync(Guid classId, CancellationToken ct = default);

    /// <summary>
    /// The class for a NEW asset (AST-09 AC4: a retired class cannot be chosen). Throws a validation error on field
    /// <paramref name="field"/> when the class is absent or retired.
    /// </summary>
    Task<AssetClassDefaults> RequireSelectableAsync(Guid classId, string field = "assetClassId", CancellationToken ct = default);

    /// <summary>Active classes, by name (the class picker on Add asset).</summary>
    Task<IReadOnlyList<AssetClassOption>> ListSelectableAsync(CancellationToken ct = default);
}

/// <summary>A criticality level (AST-10). Assets store the level id, never the label.</summary>
public sealed record CriticalityLevelRef(Guid Id, string Label, int Rank, string ConsequenceText, bool Active);

public interface ICriticalityLevels
{
    Task<CriticalityLevelRef?> FindAsync(Guid levelId, CancellationToken ct = default);

    /// <summary>Levels of the organization's default scale in rank order; inactive levels only when asked (to show an asset's own inactive level).</summary>
    Task<IReadOnlyList<CriticalityLevelRef>> ListAsync(bool includeInactive = false, CancellationToken ct = default);

    /// <summary>A level for a NEW choice: must exist and be active; otherwise a validation error on <paramref name="field"/>.</summary>
    Task<CriticalityLevelRef> RequireSelectableAsync(Guid levelId, string field = "criticalityLevelId", CancellationToken ct = default);
}

/// <summary>A downtime cost rate in force (AST-29). USD only (P3); the figure is the customer's own and is labelled so.</summary>
public sealed record DowntimeRateRef(Guid Id, string AppliesTo, Guid TargetId, decimal RatePerHour, string Currency, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string? Note);

public interface IDowntimeRates
{
    /// <summary>The class-level rate in force on <paramref name="asOf"/> (default: the organization's business date today), or null.</summary>
    Task<DowntimeRateRef?> ClassRateAsync(Guid classId, DateOnly? asOf = null, CancellationToken ct = default);

    /// <summary>Every class rate row, newest first (never overwritten: a change ends one row and starts another).</summary>
    Task<IReadOnlyList<DowntimeRateRef>> ClassRateHistoryAsync(Guid classId, CancellationToken ct = default);
}

/// <summary>Values the naming convention placeholders draw from (AST-06).</summary>
public sealed record NamingAttributes(Guid? LocationId, string? Manufacturer, string? Model, long? Sequence);

/// <summary>
/// Result of a naming check: the class convention (null when the class has none), a suggestion with every known
/// placeholder filled in, and - when a name was proposed - whether it fits the convention. Never blocks (AST-06).
/// </summary>
public sealed record NamingCheck(string? Convention, string? Suggestion, bool? Matches, string? Message);

public interface INamingConvention
{
    /// <summary>Suggest a name from the class convention, and check <paramref name="proposedName"/> against it when given.</summary>
    Task<NamingCheck> SuggestOrCheckAsync(Guid classId, NamingAttributes attributes, string? proposedName = null, CancellationToken ct = default);
}

// ---------- API shapes (scr-ast-class-list / form, ref-ast-criticality) ----------

public sealed record AssetClassRow(
    Guid Id,
    string Name,
    string? ParentClassName,
    string? NamingConvention,
    string? DefaultCriticalityLabel,
    decimal? DowntimeRatePerHour,
    string Status,
    int AssetCount);

public sealed record AssetClassPage(IReadOnlyList<AssetClassRow> Items, int Total, int PageNumber, int PageSize);

public sealed record ClassDefaultFieldView(Guid Id, Guid CustomFieldDefinitionId, string Label, string DataKind, IReadOnlyList<string>? Choices, string? DefaultValue, bool Required);

public sealed record AssetClassDetail(
    Guid Id,
    string Name,
    string? Description,
    Guid? ParentClassId,
    string? ParentClassName,
    string? NamingConvention,
    Guid? DefaultCriticalityLevelId,
    string? DefaultCriticalityLabel,
    string? DefaultCriticalityConsequence,
    DowntimeRateRef? CurrentRate,
    IReadOnlyList<DowntimeRateRef> RateHistory,
    IReadOnlyList<ClassDefaultFieldView> DefaultFields,
    string Status,
    int AssetCount,
    int RowVersion,
    DateTimeOffset UpdatedAt,
    string? UpdatedByName,
    DateTimeOffset? RetiredAt,
    string? RetiredByName,
    bool IsPortable = false);

public sealed record SaveClassDefaultField(Guid CustomFieldDefinitionId, string? DefaultValue, bool Required);

public sealed record SaveAssetClass(
    string? Name,
    string? Description,
    Guid? ParentClassId,
    string? NamingConvention,
    Guid? DefaultCriticalityLevelId,
    decimal? DowntimeRatePerHour,
    IReadOnlyList<SaveClassDefaultField>? DefaultFields,
    int? RowVersion,
    string? Note,
    bool? IsPortable = null);

public sealed record RetireAssetClass(string? Reason, int RowVersion);

/// <summary>An asset custom field that can be a class default (the class form needs no configuration permission to offer it).</summary>
public sealed record ClassFieldOption(Guid Id, string Label, string DataKind, IReadOnlyList<string>? Choices, Guid? AssetClassId, bool Active);

/// <summary>Placeholders a naming convention may use, for the class form hint.</summary>
public sealed record NamingPlaceholders(IReadOnlyList<string> Placeholders);

public sealed record CriticalityLevelView(Guid Id, string Label, int Rank, string ConsequenceText, bool Active, int AssetCount, int ClassCount, int RowVersion);

public sealed record CriticalityScaleView(Guid? Id, string Name, IReadOnlyList<CriticalityLevelView> Levels);

public sealed record SaveCriticalityLevel(string? Label, string? ConsequenceText, int? RowVersion, string? Note);

public sealed record ReorderCriticalityLevels(IReadOnlyList<Guid>? LevelIds, string? Note);

public sealed record CriticalityLevelStatusChange(string? Reason);
