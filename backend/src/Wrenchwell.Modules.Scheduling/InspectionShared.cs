using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>Rule set scheduling.inspections version 1 (Inspections spec 11, K83; "orchestrator default, to confirm"): the keys, never the numbers.</summary>
internal static class InspectionRuleKeys
{
    public const string RuleSet = "scheduling.inspections";
    public const string ReminderDays = "reminder_days";
    public const string ExpiryWarnDays = "expiry_warn_days";
    public const string PreuseCadence = "preuse_cadence";
    public const string PreuseMissedVisibleDays = "preuse_missed_visible_days";
    public const string RouteStopMax = "route_stop_max";
}

/// <summary>Values of the inspection records (M051, K79-K81).</summary>
internal static class InspectionValues
{
    /// <summary>Audit entity type of an inspection instance and of a pre-use submission (K80).</summary>
    public const string EntityType = SchedulingEntityTypes.Inspection;

    /// <summary>numbering_sequence.applies_to of the inspection number ("INS-" + 6 digits, configuration baseline).</summary>
    public const string NumberSequence = "inspection_instance";

    public const string RetestKeyPrefix = "retest:";
    public const string CycleSourceRetest = "retest";
    public const string ResultPass = "pass";
    public const string ResultFail = "fail";
    public const string PerformedInternal = "internal";
    public const string PerformedContractor = "contractor";
    public const string FindingMinor = "minor";
    public const string FindingMajor = "major";
    public const string PreusePass = "pass";
    public const string PreuseFail = "fail";
    public const string PreuseNa = "na";

    public static readonly string[] Open = [InspectionStates.Due, InspectionStates.Scheduled, InspectionStates.Performed];
    public static readonly string[] Certified = [InspectionStates.Passed, InspectionStates.Sealed];

    /// <summary>K97: the states the due reminders treat as open: a Passed instance stays open until a second person seals it.</summary>
    public static readonly string[] OpenUntilSealed = [InspectionStates.Due, InspectionStates.Scheduled, InspectionStates.Performed, InspectionStates.Passed];
}

/// <summary>The scheduling.inspections values in force (read once per use; arrays are rule-data JSON).</summary>
internal sealed record InspectionRules(IReadOnlyList<int> ReminderDays, IReadOnlyList<int> ExpiryWarnDays, int MissedVisibleDays)
{
    public static async Task<InspectionRules> LoadAsync(RuleLookup rules, CancellationToken ct) => new(
        await DaysAsync(rules, InspectionRuleKeys.ReminderDays, ct),
        await DaysAsync(rules, InspectionRuleKeys.ExpiryWarnDays, ct),
        await rules.IntAsync(InspectionRuleKeys.RuleSet, InspectionRuleKeys.PreuseMissedVisibleDays, ct));

    private static async Task<IReadOnlyList<int>> DaysAsync(RuleLookup rules, string key, CancellationToken ct)
    {
        var v = await rules.GetAsync(InspectionRuleKeys.RuleSet, key, null, ct);
        var days = v.Json is { } json ? JsonSerializer.Deserialize<int[]>(json) ?? []
            : (v.Text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return [.. days.Distinct().OrderByDescending(d => d)];
    }
}

/// <summary>
/// IS1 (K79): the tracker instance of a generated cycle of a regulatory PM, created in the PM generation transaction (one per cycle, one per
/// asset: ux_inspection_instance_cycle), with the protected attributes snapshotted (requirement version, authority, requirement text, citation),
/// the due and latest-allowed dates of the cycle and the reminder thresholds copied from rule data; audited scheduling.inspection.due. The
/// retest of a failed instance uses the same path with its own cycle ("retest:&lt;id&gt;", source retest, no order).
/// </summary>
internal static class InspectionShared
{
    private const int NameMax = 200;

    /// <summary>Run 12 R4 (SAF-59, SAF-60): whether the checklist template carries an inspection tier (its PM's cycles are tracked inspections).</summary>
    internal static async Task<bool> TieredAsync(AppDbContext db, Guid? checklistTemplateId, CancellationToken ct) =>
        checklistTemplateId is { } t && await db.Set<ChecklistTemplate>().AsNoTracking().AnyAsync(x => x.Id == t && x.InspectionTier != null, ct);

    internal static async Task<InspectionInstance> CreateInstanceAsync(AppDbContext db, IAuditWriter audit, INumberingService numbering, RuleLookup rules, PmSchedule p,
        PmInstance i, Guid cycleId, DateOnly due, DateOnly? hardMax, Guid? workOrderId, Guid? retestOf, CancellationToken ct)
    {
        var r = await InspectionRules.LoadAsync(rules, ct);
        var name = p.Name.Length > NameMax ? p.Name[..NameMax] : p.Name;
        var x = new InspectionInstance
        {
            Id = Ids.New(), Number = await numbering.NextAsync(InspectionValues.NumberSequence, null, ct), Tier = InspectionTiers.Periodic, Source = InspectionSources.Generated,
            State = InspectionStates.Due, PmScheduleId = p.Id, PmInstanceId = i.Id, PmCycleId = cycleId, AssetId = i.AssetId, SiteId = i.SiteId, WorkOrderId = workOrderId,
            RequirementVersion = p.Version, RequirementName = name, Authority = p.Authority, RequirementText = p.RequirementText, Citation = p.SourceCitation,
            DueLocalDate = due, HardMaxLocalDate = hardMax, ReminderDays = [.. r.ReminderDays], SiteTzId = i.SiteTzId, RetestOfInstanceId = retestOf,
        };
        db.Add(x);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionDue, InspectionValues.EntityType, x.Id, null,
            new
            {
                number = x.Number, pm_schedule_id = p.Id, pm_number = p.Number, pm_instance_id = i.Id, pm_cycle_id = cycleId, asset_id = i.AssetId, due, hard_max = hardMax,
                work_order_id = workOrderId, requirement_version = x.RequirementVersion, retest_of_instance_id = retestOf, site_tz_id = x.SiteTzId,
            }, null, SiteId: x.SiteId), ct);
        return x;
    }
}
