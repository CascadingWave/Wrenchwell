using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Reporting.Contracts;

/// <summary>
/// Run 14 R1 (REF-07, RC12; spec R1 4.7): a pack report source whose rows a pack module computes (the derived facts live with the module that
/// owns them, for example the completeness of a refrigerant appliance). Reporting serves the declared definitions of the source like any pack
/// report (listed and run while the pack is on, the caller's sites, the export path); the module answers the rows of the sites asked. Generic:
/// Reporting never names a pack; the source code is pack content (report_definitions[].source) and the module that registers it.
/// </summary>
public interface IPackRowSource
{
    string Source { get; }

    /// <summary>The columns (key, label, kind text, number, date or bool), in display order.</summary>
    IReadOnlyList<PackRowColumn> Columns { get; }

    /// <summary>The permission that reads the report (area, verb).</summary>
    (string Area, string Action) Permission { get; }

    /// <summary>The rows at <paramref name="sites"/> (null = every site of the organization), one JSON object per row keyed by column key.</summary>
    Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default);
}

public sealed record PackRowColumn(string Key, string Label, string Kind);

/// <summary>
/// Run 14 R7 review B1 (additive): a row source that bounds the subjects it reads says so after RowsAsync; the run then answers Truncated true
/// (never a silent drop), like the runner's own row cap.
/// </summary>
public interface IPackRowSourceTruncation
{
    bool Truncated { get; }
}

/// <summary>
/// Run 15 final review (S1, additive): a row source whose rows are organization-level (they carry no site, or are not limited to the run's
/// sites: the audit-backed regulated_records sources). Its definition is built AllSites and OrgWide like the other organization-wide report
/// sources (the legal holds and qualifications reports, the audit viewer's all-sites rule): the source verb is needed at EVERY site (403
/// report_source_forbidden otherwise) and the definition is not listed for a caller who holds it at some sites only. A source that does not
/// implement it is unchanged.
/// </summary>
public interface IPackRowSourceOrgWide;

/// <summary>
/// Run 13b R2 (HCF-28-AC3, additive): a pack row source whose CSV export needs its own area verb (for example healthcare.export) besides the
/// report export route's reports.export; a source that does not implement it exports as before.
/// </summary>
public interface IPackRowSourceExport
{
    (string Area, string Action) ExportPermission { get; }
}

/// <summary>
/// Run 13b R1 (F1509; HR14 fallback: the runner has no column filters for a pack source): a row source that reads the run's as-of date and
/// filters (site set first, as RowsAsync). Additive: a source that does not implement it is called through RowsAsync unchanged.
/// </summary>
public interface IPackRowSourceFiltered
{
    Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default);
}

/// <summary>The as-of date, the date range and the other query parameters of one run (names lower-case).</summary>
public sealed record PackRowFilter(DateOnly? AsOf, DateOnly? From, DateOnly? To, IReadOnlyDictionary<string, string> Parameters)
{
    public string? Text(string name) => Parameters.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}
