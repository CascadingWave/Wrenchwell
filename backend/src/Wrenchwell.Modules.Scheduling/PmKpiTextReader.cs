using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 6 R1 (RPT-08 item 4, C-12): the saved PM KPI definition text for the reporting library. READ ONLY: it never writes a PM definition.
/// An organization whose version 1 has not been created yet (Scheduling creates it lazily on first use, <see cref="PmKpi.EnsureAsync"/>) is
/// answered with the version 1 that first use will create: the same rule data and the same <see cref="PmKpi.FormulaText"/> builder.
/// </summary>
public sealed class PmKpiTextReader(AppDbContext db, RuleLookup rules) : IPmKpiText
{
    public async Task<PmKpiText> InForceAsync(DateOnly date, CancellationToken ct = default)
    {
        var versions = await db.Set<PmKpiDefinitionVersion>().AsNoTracking().OrderBy(k => k.Version).ToListAsync(ct);
        if (versions.Count == 0) return await FirstAsync(ct);
        var v = PmKpi.At(versions, date);
        return new PmKpiText(v.Version, v.EffectiveFrom, v.FormulaText);
    }

    public async Task<PmKpiText?> VersionAsync(int version, CancellationToken ct = default)
    {
        var v = await db.Set<PmKpiDefinitionVersion>().AsNoTracking().FirstOrDefaultAsync(x => x.Version == version, ct);
        if (v is not null) return new PmKpiText(v.Version, v.EffectiveFrom, v.FormulaText);
        if (version != 1 || await db.Set<PmKpiDefinitionVersion>().AnyAsync(ct)) return null;
        return await FirstAsync(ct);
    }

    /// <summary>The version 1 that <see cref="PmKpi.EnsureAsync"/> creates from rule data (grace days, and the default counting rules).</summary>
    private async Task<PmKpiText> FirstAsync(CancellationToken ct)
    {
        var regulated = await rules.GetAsync(PmRuleKeys.RuleSet, PmRuleKeys.GraceDaysRegulated, null, ct);
        var plain = await rules.GetAsync(PmRuleKeys.RuleSet, PmRuleKeys.GraceDaysNonRegulated, null, ct);
        var text = PmKpi.FormulaText((int)(regulated.Number ?? decimal.Zero), (int)(plain.Number ?? decimal.Zero), PmKpiCountRules.DefaultCancelled, PmKpiCountRules.DefaultSkipped,
            PmKpiCountRules.DefaultSuspended, PmKpiCountRules.DefaultConsolidated);
        return new PmKpiText(1, regulated.EffectiveFrom, text);
    }
}
