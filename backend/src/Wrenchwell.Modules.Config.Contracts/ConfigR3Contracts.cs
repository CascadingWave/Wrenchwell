namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>
/// Run 12 R3 (RPT-06-AC6, S25, F508): the report codes declared by the content of the packs on for the organization or one of its sites
/// (manifest report_definitions). A pack-provided compliance report is available while its code is declared.
/// </summary>
public interface IDeclaredReports
{
    Task<IReadOnlySet<string>> CodesAsync(CancellationToken ct = default);

    /// <summary>Run 13 R3 (FLT-18, FLT-40): the declared report definitions (code, name, source) of the packs on, with the sites they are on at (null: the organization).</summary>
    Task<IReadOnlyList<DeclaredReport>> DefinitionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DeclaredReport>>([]);
}

/// <summary>Run 13 R3: one declared pack report definition, the content it came from and the sites its pack is on at (null: on for the organization).</summary>
public sealed record DeclaredReport(string Code, string Name, string Source, string PackCode, string Content, IReadOnlySet<Guid>? Sites);

/// <summary>
/// Run 12 R6 (SAF-70, D12, S25): the content in force of each pack that is on for the organization or one of its sites (the same versions
/// <see cref="IDeclaredReports"/> reads), so a consumer reads the registered items (dashboard tiles, role templates, record types, asset
/// classes, flag definitions) without reading a switch itself. Ordered by pack code; one item per pack (the newest in-force version when
/// several switches of the pack are on).
/// </summary>
public interface IPackContentInForce
{
    Task<IReadOnlyList<PackContentInForceItem>> ContentsAsync(CancellationToken ct = default);

    /// <summary>
    /// Gate 4 fix (CSE-11): the packs ON AT one site (the site's live switch row, else the organization's) with the content in force there
    /// (site pin, then organization pin, then the newest effective at the site's date of <paramref name="now"/>), ordered by pack code.
    /// </summary>
    Task<IReadOnlyList<PackContentInForceItem>> ContentsAtSiteAsync(Guid siteId, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>One pack's content in force: the pack, the content version id and its content JSON.</summary>
public sealed record PackContentInForceItem(Guid PackId, string PackCode, Guid ContentVersionId, string Content);
