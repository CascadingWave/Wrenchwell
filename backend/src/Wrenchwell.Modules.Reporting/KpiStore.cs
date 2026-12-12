using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Shared reads of the KPI library (definitions, versions, the version in force, sites, names) and the one place a version's text is built
/// from its parameters (contract 5: the client never builds formula text; pm.compliance takes the saved PM KPI definition text, C-12).
/// </summary>
public sealed class KpiStore(AppDbContext db, RuleLookup rules, IPmKpiText pm, IClock clock)
{
    private KpiBounds? _bounds;
    private Dictionary<Guid, KpiSite>? _sites;

    public async Task<KpiBounds> BoundsAsync(CancellationToken ct) => _bounds ??= await KpiBounds.LoadAsync(rules, ct);

    public Task<List<KpiDefinition>> DefinitionsAsync(CancellationToken ct) =>
        db.Set<KpiDefinition>().AsNoTracking().Where(d => d.RetiredAt == null).OrderBy(d => d.Family).ThenBy(d => d.Code).ToListAsync(ct);

    /// <summary>The definition and its formula, or 404 (unknown code, another organization's code, or a code with no registry entry).</summary>
    public async Task<(KpiDefinition Definition, KpiFormula Formula)> DefinitionAsync(string code, CancellationToken ct, bool track = false)
    {
        var q = db.Set<KpiDefinition>().Where(d => d.Code == code);
        var def = await (track ? q : q.AsNoTracking()).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("KPI");
        var formula = KpiComputeRegistry.Find(def.ComputeKey) ?? throw new NotFoundException("KPI");
        return (def, formula);
    }

    public Task<List<KpiDefinitionVersion>> VersionsAsync(Guid definitionId, CancellationToken ct, bool track = false)
    {
        var q = db.Set<KpiDefinitionVersion>().Where(v => v.KpiDefinitionId == definitionId).OrderBy(v => v.VersionNo);
        return (track ? q : q.AsNoTracking()).ToListAsync(ct);
    }

    public async Task<Dictionary<Guid, List<KpiDefinitionVersion>>> AllVersionsAsync(CancellationToken ct) =>
        (await db.Set<KpiDefinitionVersion>().AsNoTracking().OrderBy(v => v.VersionNo).ToListAsync(ct)).GroupBy(v => v.KpiDefinitionId).ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>Approved, or superseded as replaced (K282): a version that was in force for its window.</summary>
    public static bool WasApproved(KpiDefinitionVersion v) =>
        v.Status == Run6ReportingValues.VersionApproved || (v.Status == Run6ReportingValues.VersionSuperseded && v.SupersededReason == Run6ReportingValues.SupersededReplaced);

    /// <summary>
    /// The version in force on <paramref name="date"/> (K282, R 4.2): of the approved and replaced versions whose window effective_from to
    /// effective_to contains the date, the one with the latest effective_from; a date before the first version's start uses the first version
    /// (the seeded version 1 starts on the seeding date and also rules the closed days before it, never a gap).
    /// </summary>
    public static KpiDefinitionVersion? InForce(IReadOnlyList<KpiDefinitionVersion> versions, DateOnly date)
    {
        var approved = versions.Where(WasApproved).ToList();
        var hit = approved.Where(v => v.EffectiveFrom <= date && (v.EffectiveTo is null || v.EffectiveTo >= date))
            .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.VersionNo).FirstOrDefault();
        if (hit is not null) return hit;
        var first = approved.OrderBy(v => v.VersionNo).FirstOrDefault();
        return first is not null && date < first.EffectiveFrom ? first : null;
    }

    public static KpiDefinitionVersion? Draft(IReadOnlyList<KpiDefinitionVersion> versions) => versions.FirstOrDefault(v => v.Status == Run6ReportingValues.VersionDraft);

    /// <summary>Validates <paramref name="raw"/> (422 kpi_parameter_invalid with errors keyed parameters.&lt;name&gt;) and builds its text.</summary>
    public async Task<(KpiParameters Parameters, KpiTextView Text)> ValidateAndBuildAsync(KpiFormula formula, JsonObject? raw, CancellationToken ct)
    {
        var (p, errors) = KpiParameterValidator.Validate(formula, raw, await BoundsAsync(ct));
        string? pmText = null;
        if (p is not null && formula.Code == KpiCodes.PmCompliance)
        {
            var version = await pm.VersionAsync(p.Int(PmPointer), ct);
            if (version is null) errors[KpiParameterValidator.Field(PmPointer)] = ["The organization has no PM KPI definition with this version."];
            else pmText = version.FormulaText;
        }

        if (p is null || errors.Count > 0)
        {
            throw new CodedException(422, ReportingErrors.KpiParameterInvalid, "The parameters are not valid for this KPI.",
                new Dictionary<string, object?> { ["errors"] = errors });
        }

        return (p, formula.Build(p, new KpiTextContext(pmText)));
    }

    public const string PmPointer = "pm_kpi_definition_version";

    /// <summary>The PM KPI definition version in force on a date (the pointer seeded into pm.compliance version 1).</summary>
    public Task<PmKpiText> PmInForceAsync(DateOnly date, CancellationToken ct) => pm.InForceAsync(date, ct);

    public KpiParameters StoredParameters(KpiFormula formula, KpiDefinitionVersion v) => KpiParameters.FromStored(formula, v.Parameters);

    public async Task<Dictionary<Guid, KpiSite>> SitesAsync(CancellationToken ct) =>
        _sites ??= await (from s in db.Set<Site>().AsNoTracking()
                          join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                          orderby n.Name
                          select new KpiSite(s.Id, n.Name, s.TimeZone)).ToDictionaryAsync(s => s.Id, ct);

    public async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    /// <summary>
    /// The organization's local date now. Run 12 R3b (F741): now is the application clock (IClock), as every site date of this store
    /// (<see cref="LatestSiteTodayAsync"/>, SiteDateMath.Today); it read the machine clock before, so the version in force did not follow
    /// the clock the snapshot job and the release upgrade run at. In production both clocks are the system clock.
    /// </summary>
    public Task<DateOnly> OrgTodayAsync(CancellationToken ct) => BusinessDate.DateOfAsync(db, clock.UtcNow, ct);

    /// <summary>
    /// Run 7 CO-R7-11 (CSE-R6-25): the latest of the organization's today and every site's local today (all sites of
    /// <see cref="SitesAsync"/>, inactive included: the snapshot service's site set). A KPI version may take effect on this date or later;
    /// an earlier date is already closed at the furthest-ahead site (KpiSnapshotService closes only days before the site's today).
    /// </summary>
    public async Task<DateOnly> LatestSiteTodayAsync(CancellationToken ct)
    {
        var latest = await OrgTodayAsync(ct);
        foreach (var site in (await SitesAsync(ct)).Values)
        {
            var local = SiteDateMath.Today(clock, site.TimeZone);
            if (local > latest) latest = local;
        }

        return latest;
    }
}
