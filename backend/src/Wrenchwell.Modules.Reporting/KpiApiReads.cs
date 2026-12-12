using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>A KPI as the API lists it (RPT-24 Part A). A cost KPI the caller may not see is available false with the reason and NO figure (absent, never 0).</summary>
public sealed record KpiApiItem(string Code, string Name, string Family, string Unit, string Direction, string Grain, bool NeedsCost, bool Computed, bool Available,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    int? DefinitionVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LatestValue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LatestReasonCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? AsOf);

/// <summary>One snapshot value with the definition version it was computed under and its as-of time (computed_at).</summary>
public sealed record KpiApiValue(DateOnly PeriodStart, DateOnly PeriodEnd, string Scope, Guid? SiteId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode,
    int DefinitionVersion, DateTimeOffset AsOf);

public sealed record KpiApiValues(string Code, string Grain, Guid? SiteId, DateOnly From, DateOnly To, bool Available,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason, IReadOnlyList<KpiApiValue> Values);

/// <summary>The displayed definition in force (the same text the screens show; a cost parameter is absent without the cost right).</summary>
public sealed record KpiApiDefinition(string Code, string Name, string Unit, string Direction, string Grain, bool NeedsCost, int? DefinitionVersion, DateOnly? EffectiveFrom,
    string? FormulaText, string? InclusionRules, string? TimeBasis, string SourceArea, string SourceVerb);

/// <summary>
/// Run 6 R4a RPT-24 Part A (D16, RS1): the KPI reads of the versioned API for API keys and people: the list, the snapshot values with their
/// definition version and as-of time, and the displayed definition. Reads only snapshots (no second derivation) through the one gate
/// (ReportAccess: the KPI's source verbs, the site scope, the cost rule). An API key never holds view_costs, so a cost KPI is available false
/// ("not available to API keys") and carries no value. 404 for an unknown code or a site outside the caller's organization or scope.
/// </summary>
public sealed class KpiApiReads(AppDbContext db, ReportAccess gate, KpiStore store, KpiLibraryService library, RuleLookup rules)
{
    public const string NotForKeys = "not available to API keys";
    public const string NeedsCostRight = "needs work_orders.view_costs";

    private string CostReason => gate.IsServiceAccount ? NotForKeys : NeedsCostRight;

    public async Task<IReadOnlyList<KpiApiItem>> ListAsync(CancellationToken ct)
    {
        // Run 7 CO-R7-17 (F10): the definitions the list was built from serve the formula map (one definitions query per call)
        var (items, definitions) = await library.ListWithDefinitionsAsync(null, false, ct);
        // R4-10: the definitions are loaded once and the cost scope is computed once per distinct source set, never per item
        var formulas = definitions.ToDictionary(d => d.Code, d => KpiComputeRegistry.Find(d.ComputeKey), StringComparer.Ordinal);
        var costBySources = new Dictionary<string, bool>(StringComparer.Ordinal);
        async Task<bool> CostAllowedOnceAsync(string code)
        {
            if (formulas.GetValueOrDefault(code) is not { } f) return false;
            var key = string.Join("|", f.Sources.Select(x => x.ToString()).Order(StringComparer.Ordinal)); // every field of each source
            if (!costBySources.TryGetValue(key, out var allowed)) costBySources[key] = allowed = await CostAllowedAsync(f, ct);
            return allowed;
        }

        var result = new List<KpiApiItem>();
        foreach (var k in items)
        {
            var restricted = k.NeedsCost && (gate.IsServiceAccount || k.Latest?.ReasonCode == Run6ReportingValues.ReasonRestricted || !await CostAllowedOnceAsync(k.Code));
            result.Add(new KpiApiItem(k.Code, k.Name, k.Family, k.Unit, k.Direction, k.Grain, k.NeedsCost, k.Computed, !restricted, restricted ? CostReason : null,
                k.Current?.VersionNo, restricted ? null : k.Latest?.Value, restricted ? null : k.Latest?.ReasonCode, restricted ? null : k.Latest?.AsOf));
        }

        return result;
    }

    public async Task<KpiApiValues> ValuesAsync(string code, Guid? siteId, DateOnly? from, DateOnly? to, string? grain, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var (d, f) = await store.DefinitionAsync(code, ct);
        var kind = string.IsNullOrWhiteSpace(grain) ? Run6ReportingValues.PeriodDay : grain.Trim();
        if (!KpiPeriods.IsKind(kind)) throw new ValidationException("grain", "Choose day, week or month.");
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && (!sites.ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");
        var last = to ?? await store.OrgTodayAsync(ct);
        var span = await rules.IntAsync(ReportingRules.TrendSet, ReportingRules.TrendPeriods, ct);
        var first = from ?? last.AddDays(-span);
        if (first > last) throw new ValidationException("from", "The start is after the end.");

        var restricted = d.NeedsCost && !(scope.CostAllowed || (siteId is { } one && await gate.CostAllowedAtAsync(one, ct)));
        var q = db.Set<KpiSnapshot>().AsNoTracking()
            .Where(s => !db.Set<KpiSnapshot>().Any(n => n.SupersedesId == s.Id)) // current rows only (append-only snapshots, K281)
            .Where(s => s.KpiDefinitionId == d.Id && s.PeriodKind == kind && s.PeriodStart >= first && s.PeriodStart <= last);
        var visible = scope.Sites?.ToList();
        if (siteId is { } only) q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeSite && s.SiteId == only);
        else if (scope.AllSitesVisible) q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeAll);
        else q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeSite && visible!.Contains(s.SiteId!.Value)); // never the tenant roll-up row
        var rows = await q.OrderBy(s => s.PeriodStart).ThenBy(s => s.SiteId).ToListAsync(ct);
        var versionNo = (await store.VersionsAsync(d.Id, ct)).ToDictionary(v => v.Id, v => v.VersionNo);
        var values = rows.Select(r => new KpiApiValue(r.PeriodStart, r.PeriodEnd, r.ScopeKind, r.SiteId, restricted ? null : r.Value,
            restricted ? Run6ReportingValues.ReasonRestricted : r.ReasonCode, versionNo.GetValueOrDefault(r.KpiDefinitionVersionId), r.ComputedAt)).ToList();
        return new KpiApiValues(d.Code, kind, siteId, first, last, !restricted, restricted ? CostReason : null, values);
    }

    public async Task<KpiApiDefinition> DefinitionAsync(string code, CancellationToken ct)
    {
        var v = await library.GetAsync(code, ct);
        return new KpiApiDefinition(v.Code, v.Name, v.Unit, v.Direction, v.Grain, v.NeedsCost, v.Current?.VersionNo, v.Current?.EffectiveFrom, v.Current?.FormulaText,
            v.Current?.InclusionRules, v.Current?.TimeBasis, v.SourceArea, v.SourceVerb);
    }

    private async Task<bool> CostAllowedAsync(KpiFormula f, CancellationToken ct)
    {
        try
        {
            return (await gate.ScopeAsync(f.Sources, null, ct)).CostAllowed;
        }
        catch (DomainException e) when (e.Status == 403)
        {
            return false; // no source verb at any site: no figure either
        }
    }
}
