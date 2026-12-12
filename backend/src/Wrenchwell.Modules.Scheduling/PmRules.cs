using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// The numbers of the PM engine, every one read from rule set scheduling.pm (spec 11; "orchestrator default, to confirm"): no numeric
/// literal for the sweep interval, heartbeat staleness, the generation cap, the open-order cap, grace days, warning or reminder days.
/// </summary>
internal sealed record PmEngineRules(int SweepMinutes, int StaleMinutes, int GenerationCap, int MaxOpen, int GraceRegulated, int GraceNonRegulated,
    IReadOnlyList<int> HardMaxWarnDays, int DueReminderDays)
{
    public int GraceFor(bool regulated) => regulated ? GraceRegulated : GraceNonRegulated;

    /// <summary>
    /// Run 7 CO-R7-16 (A14): the bounds every engine value must meet where it is read. An organization value outside its bound (or of the wrong
    /// type, or warning-days text that does not parse) is replaced by the platform default and logged (rule set and keys only); the sweep never
    /// throws on organization rule data. The bounds are not regulatory numbers: they only say a count or interval cannot be zero or negative.
    /// </summary>
    private const int Positive = 1;
    private const int NotNegative = 0;

    internal static readonly IReadOnlyDictionary<string, int> MinimumOf = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [PmRuleKeys.SweepMinutes] = Positive, [PmRuleKeys.HeartbeatStaleMinutes] = Positive, [PmRuleKeys.GenerationCapPerCycle] = Positive, [PmRuleKeys.MaxOpenPerInstance] = Positive,
        [PmRuleKeys.GraceDaysRegulated] = NotNegative, [PmRuleKeys.GraceDaysNonRegulated] = NotNegative, [PmRuleKeys.DueReminderDays] = NotNegative,
        [PmRuleKeys.HardMaxWarnDays] = NotNegative,
    };

    /// <summary>The replaced keys last warned per organization (process lifetime; one short entry per organization).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> Warned = new();

    public static async Task<PmEngineRules> LoadAsync(RuleLookup rules, AppDbContext db, IClock clock, ILogger log, CancellationToken ct)
    {
        var replaced = new List<string>();
        async Task<int> Int(string key)
        {
            if (Bounded(await rules.GetAsync(PmRuleKeys.RuleSet, key, null, ct), key) is { } v) return v;
            replaced.Add(key);
            return Bounded(await PlatformAsync(db, Today(clock), key, ct), key) ?? MinimumOf[key];
        }

        var sweep = await Int(PmRuleKeys.SweepMinutes);
        var stale = await Int(PmRuleKeys.HeartbeatStaleMinutes);
        var cap = await Int(PmRuleKeys.GenerationCapPerCycle);
        var maxOpen = await Int(PmRuleKeys.MaxOpenPerInstance);
        var graceRegulated = await Int(PmRuleKeys.GraceDaysRegulated);
        var gracePlain = await Int(PmRuleKeys.GraceDaysNonRegulated);
        var warnDays = WarnDays(await rules.GetAsync(PmRuleKeys.RuleSet, PmRuleKeys.HardMaxWarnDays, null, ct));
        if (warnDays is null)
        {
            replaced.Add(PmRuleKeys.HardMaxWarnDays);
            warnDays = WarnDays(await PlatformAsync(db, Today(clock), PmRuleKeys.HardMaxWarnDays, ct)) ?? [];
        }

        var reminder = await Int(PmRuleKeys.DueReminderDays);
        // REL-R7-2 (review R2b carry, warn once): the warning is written once per organization and set of replaced keys, not on every load
        // (the sweep loads the rules on every cycle); a repeat is Debug; a load with nothing replaced resets it, so a later regression warns again
        var keys = string.Join(", ", replaced);
        var org = db.ScopeOrgId ?? Guid.Empty;
        if (replaced.Count == 0) Warned.TryRemove(org, out _);
        else if (Warned.TryGetValue(org, out var last) && last == keys)
            log.LogDebug("PM engine rule values out of range in rule set {RuleSet}; the platform defaults are used for {RuleKeys}", PmRuleKeys.RuleSet, keys);
        else
        {
            Warned[org] = keys;
            log.LogWarning("PM engine rule values out of range in rule set {RuleSet}; the platform defaults are used for {RuleKeys}", PmRuleKeys.RuleSet, keys);
        }

        return new PmEngineRules(sweep, stale, cap, maxOpen, graceRegulated, gracePlain, [.. warnDays.Distinct().OrderByDescending(d => d)], reminder);
    }

    /// <summary>A whole number at or above the key's minimum, or null (missing, not a number, fractional, out of range).</summary>
    internal static int? Bounded(RuleValueAsOf? v, string key) =>
        v?.Number is { } n && n == decimal.Truncate(n) && n >= MinimumOf[key] && n <= int.MaxValue ? (int)n : null;

    /// <summary>The warning days (JSON array or comma-separated text), each a whole number of zero or more; null when any entry is not.</summary>
    private static int[]? WarnDays(RuleValueAsOf? v)
    {
        if (v is null) return null;
        string[] parts;
        if (v.Json is { } json)
        {
            try
            {
                parts = JsonSerializer.Deserialize<decimal[]>(json)?.Select(d => d.ToString(CultureInfo.InvariantCulture)).ToArray() ?? [];
            }
            catch (JsonException)
            {
                return null;
            }
        }
        else
        {
            parts = (v.Text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }

        var days = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) || d < MinimumOf[PmRuleKeys.HardMaxWarnDays]) return null;
            days.Add(d);
        }

        return [.. days];
    }

    private static DateOnly Today(IClock clock) => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    /// <summary>The platform (seed or pack) value of a scheduling.pm key as of the date, ignoring the organization's own versions.</summary>
    internal static Task<RuleValueAsOf?> PlatformAsync(AppDbContext db, DateOnly date, string key, CancellationToken ct)
    {
        return (
            from s in db.Set<RuleSet>()
            join v in db.Set<RuleValue>() on s.Id equals v.RuleSetId
            where s.Name == PmRuleKeys.RuleSet && s.OrgId == null && (s.Status == "approved" || s.Status == "superseded")
                  && s.EffectiveFrom <= date && (s.EffectiveTo == null || s.EffectiveTo > date)
                  && v.RuleKey == key && v.EffectiveFrom <= date && (v.EffectiveTo == null || v.EffectiveTo > date)
            orderby s.Version descending, v.EffectiveFrom descending
            select new RuleValueAsOf(s.Name, s.Version, v.RuleKey, v.ValueNumber, v.ValueBool, v.ValueText, v.ValueJson, v.Unit, v.Citation ?? s.SourceCitation,
                v.EffectiveFrom, v.EffectiveTo))
            .FirstOrDefaultAsync(ct);
    }
}

/// <summary>
/// The versioned KPI definitions of an organization (pm_kpi_definition, D19): version 1 is created lazily from rule data on first use;
/// a change is a new version, never an edit (the table is append-only); a cycle snapshots the version in force on its completion date.
/// </summary>
internal static class PmKpi
{
    internal const string Excluded = PmKpiCountRules.Excluded;
    internal const string NotCompleted = PmKpiCountRules.NotCompleted;
    internal const string CompletedIfSurvivorOnTime = PmKpiCountRules.CompletedIfSurvivorOnTime;

    /// <summary>
    /// G4-A7: the displayed definition is BUILT from the version's own values (grace days and how each outcome counts), so the text can never
    /// differ from the definition the compliance figure is computed with (domain amplification: a KPI computed differently from its display).
    /// </summary>
    internal static string FormulaText(int graceRegulated, int graceNonRegulated, string countCancelled, string countSkipped, string countSuspended, string countConsolidated)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return "On time = completed on a site-local date no later than the due date plus " +
               $"{graceRegulated.ToString(inv)} grace day(s) for a regulated PM, or {graceNonRegulated.ToString(inv)} grace day(s) otherwise. " +
               "Compliance = cycles completed on time / cycles due. " +
               $"Skipped cycles (with a reason): {Counted(countSkipped)}; suspended cycles: {Counted(countSuspended)}; cancelled cycles: {Counted(countCancelled)}; " +
               $"consolidated cycles: {Counted(countConsolidated)}.";
    }

    private static string Counted(string how) => how switch
    {
        Excluded => "excluded",
        NotCompleted => "counted as not completed",
        CompletedIfSurvivorOnTime => "counted as completed only if the surviving order completed by its own due date plus grace",
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, "Unknown KPI count rule."),
    };

    internal static async Task<List<PmKpiDefinitionVersion>> EnsureAsync(AppDbContext db, RuleLookup rules, Guid actorId, CancellationToken ct)
    {
        var rows = await db.Set<PmKpiDefinitionVersion>().AsNoTracking().OrderBy(k => k.Version).ToListAsync(ct);
        if (rows.Count > 0) return rows;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var regulated = await rules.GetAsync(PmRuleKeys.RuleSet, PmRuleKeys.GraceDaysRegulated, null, ct);
        var plain = await rules.GetAsync(PmRuleKeys.RuleSet, PmRuleKeys.GraceDaysNonRegulated, null, ct);
        // Run 7 CO-R7-16 (A14): the same bounds as the engine read; an out-of-range organization grace falls back to the platform value
        int graceRegulated = PmEngineRules.Bounded(regulated, PmRuleKeys.GraceDaysRegulated)
                             ?? PmEngineRules.Bounded(await PmEngineRules.PlatformAsync(db, regulated.EffectiveFrom, PmRuleKeys.GraceDaysRegulated, ct), PmRuleKeys.GraceDaysRegulated) ?? PmEngineRules.MinimumOf[PmRuleKeys.GraceDaysRegulated];
        int gracePlain = PmEngineRules.Bounded(plain, PmRuleKeys.GraceDaysNonRegulated)
                         ?? PmEngineRules.Bounded(await PmEngineRules.PlatformAsync(db, plain.EffectiveFrom, PmRuleKeys.GraceDaysNonRegulated, ct), PmRuleKeys.GraceDaysNonRegulated) ?? PmEngineRules.MinimumOf[PmRuleKeys.GraceDaysNonRegulated];
        var from = regulated.EffectiveFrom;
        var who = actorId == Guid.Empty ? SystemActor.Id : actorId;
        var reason = $"Version 1 from rule data {regulated.SetName} version {regulated.SetVersion} ({regulated.Citation})";
        if (reason.Length > 1000) reason = reason[..1000];
        var formula = FormulaText(graceRegulated, gracePlain, PmKpiCountRules.DefaultCancelled, PmKpiCountRules.DefaultSkipped, PmKpiCountRules.DefaultSuspended,
            PmKpiCountRules.DefaultConsolidated); // G4-A7
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                               count_consolidated, effective_from, formula_text, reason, created_by, updated_by)
            VALUES ({org}, {Ids.New()}, 1, {graceRegulated}, {gracePlain}, {PmKpiCountRules.DefaultCancelled}, {PmKpiCountRules.DefaultSkipped}, {PmKpiCountRules.DefaultSuspended}, {PmKpiCountRules.DefaultConsolidated}, {from}, {formula},
                    {reason}, {who}, {who})
            ON CONFLICT ON CONSTRAINT uq_pm_kpi_definition_version DO NOTHING
            """, ct);
        return await db.Set<PmKpiDefinitionVersion>().AsNoTracking().OrderBy(k => k.Version).ToListAsync(ct);
    }

    /// <summary>The version in force on a site-local date (the highest version effective on or before it; version 1 otherwise).</summary>
    internal static PmKpiDefinitionVersion At(IReadOnlyList<PmKpiDefinitionVersion> versions, DateOnly date) =>
        versions.Where(v => v.EffectiveFrom <= date).OrderByDescending(v => v.Version).FirstOrDefault() ?? versions.OrderBy(v => v.Version).First();

    internal static PmKpiDefinition View(PmKpiDefinitionVersion k) =>
        new(k.Version, k.GraceDaysRegulated, k.GraceDaysNonregulated, k.CountCancelled, k.CountSkipped, k.CountSuspended, k.CountConsolidated, k.EffectiveFrom, k.FormulaText,
            k.CreatedBy, k.CreatedAt);
}
