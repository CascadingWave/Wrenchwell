using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 6 round R3a contracts of builder B3 (r3_contract.md sections 2 and 3): the report catalog (RPT-01), the allow-listed builder (RPT-02)
// and saved reports with their shares (RPT-02, D11). Runs answer the R2 ReportRunResult shape (R3Q3). The error codes live in ReportingErrors.

// ------------------------------------------------------------------------------------------------ catalog (RPT-01, spec 13)

/// <summary>
/// One catalog report the caller may open (a report whose source the caller cannot use is ABSENT, never greyed): <see cref="Available"/>
/// false with <see cref="Reason"/> for a source that is not built ("Not set up"); <see cref="CanExport"/> = reports.export plus the source
/// area's export verb at one site or more.
/// </summary>
public sealed record ReportCatalogItem(string Code, string Title, string Family, string Description, string? Dataset, bool Available, string? Reason, string SourceArea,
    string SourceVerb, string ExportVerb, bool CanExport, string? KpiCode, string DefinitionLink, bool Live, string Link, string? KpiLink);

public sealed record ReportCatalogFamily(string Family, string Title, IReadOnlyList<ReportCatalogItem> Items);

public sealed record ReportCatalogView(IReadOnlyList<ReportCatalogFamily> Families, int Count);

/// <summary>A dataset of the builder's picker (spec 11): the columns the caller may use (cost and price columns absent without the right).</summary>
public sealed record ReportDatasetColumnView(string Code, string Label, string Type, IReadOnlyList<string> Operators, IReadOnlyList<string>? Values, bool Cost, bool Price);

public sealed record ReportDatasetView(string Code, string Title, string SourceArea, string SourceVerb, IReadOnlyList<ReportDatasetColumnView> Columns, int HiddenColumns);

// ------------------------------------------------------------------------------------------------ builder spec (spec 8.3, grammar v1)

public sealed record ReportFilterSpec(string Column, string Op, JsonNode? Value);

public sealed record ReportSortSpec(string Column, string Dir);

public sealed record ReportAggregateSpec(string Column, string Fn);

/// <summary>The validated builder spec as stored on a saved report (a definition, never data, never SQL).</summary>
public sealed record ReportSpec(string Dataset, IReadOnlyList<string> Columns, IReadOnlyList<ReportFilterSpec> Filters, IReadOnlyList<ReportSortSpec> Sort,
    string? GroupBy, IReadOnlyList<ReportAggregateSpec> Aggregates);

// ------------------------------------------------------------------------------------------------ saved reports (spec 8.1, 8.2)

public sealed record SavedReportBody(string? Name, string? Description, string? Dataset, JsonObject? Spec, string? BaseReportCode = null, int? RowVersion = null);

public sealed record SavedReportShareBody(IReadOnlyList<Guid>? Roles, IReadOnlyList<Guid>? SiteIds);

public sealed record SavedReportRetireBody(string? Reason, int? RowVersion = null);

public sealed record SavedReportShareView(string Kind, Guid? RoleId, string? RoleName, Guid? SiteId, string? SiteName, DateTimeOffset SharedAt);

/// <summary>
/// A saved report as the caller may see it: <see cref="Mine"/> when the caller owns it; <see cref="SharedWithMe"/> when one of the caller's
/// roles is in its audience. The spec is the stored definition; a viewer's run always uses the viewer's own access (sharing never widens).
/// </summary>
public sealed record SavedReportView(Guid Id, string Name, string? Description, string Dataset, string? BaseReportCode, JsonObject Spec, int SpecVersion, string Visibility,
    string State, Guid OwnerUserId, string? OwnerName, bool Mine, bool SharedWithMe, IReadOnlyList<SavedReportShareView> Shares, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? RetiredAt, string? RetiredReason, int RowVersion, IReadOnlyList<string> Actions, string Link, string? BaseReportLink);
