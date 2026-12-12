using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Scheduling.Contracts.PmStates;

namespace Wrenchwell.Modules.Scheduling;

public sealed partial class PmScheduleService
{
    /// <summary>A validated definition: the input plus the resolved site of every target.</summary>
    private sealed record CheckedInput(PmScheduleInput Input, string Name, string Kind, IReadOnlyList<(PmTargetInput Target, Guid SiteId)> TargetSites, IReadOnlyList<PmTriggerInput> Triggers,
        int LeadTimeDays, bool Regulated, string EarlyCompletionRule, R5Values? R5 = null)
    {
        public IReadOnlyList<(PmTargetInput Target, Guid SiteId)> Targets => TargetSites;

        /// <summary>R5 (K82): the route stops (none for other kinds).</summary>
        public IReadOnlyList<CheckedStop> Stops => R5?.Stops ?? [];

        /// <summary>Every site of the definition: target sites and stop sites (the permission checks of create, edit and propose).</summary>
        public IEnumerable<Guid> Sites => TargetSites.Select(t => t.SiteId).Concat(Stops.Select(s => s.SiteId)).Distinct();
    }

    /// <summary>Protected attributes (spec 4.3), compared on a regulated PM.</summary>
    private static readonly string[] ProtectedNames =
    [
        "regulated", "hardMaxValue", "hardMaxUnit", "earliestAllowedValue", "earliestAllowedUnit", "sourceCitation", "intervalEffectiveDate", "procedureRevision",
        "earlyCompletionRule", "triggers",
        "regulatory", "authority", "requirementText", "certificateRequired", // R5 (K79, K89)
        "hardMaxAction", // R6a (K109): the hard maximum mode (block | warn) of a regulated PM is protected like its interval
        "completesCalibrationKind", // Run 15 R6 (FDA-25, spec Pack D R6 3.6): which approved record completes a regulated PM is protected
        // Run 7 CO-R7-8 (A11, Tier-1; ruling RS): these change WHICH regulated work is generated (when the PM ends, what it covers, which
        // months it runs), so on an active or suspended regulated PM they need a proposal and a separate approver too (activeFrom is not
        // added: ruling). One list drives the API, the import and the screen (PmScheduleImport reads it).
        "activeTo", "targets", "seasonMonths",
    ];

    /// <summary>
    /// G4 self-review CR-4 / CR-12, delta review CR-16 (fail closed): on a draft EVERY change makes the person a protected editor (no activation by
    /// them) except these cosmetic or staffing fields; a field added later is covered without anyone remembering to list it.
    /// </summary>
    private static readonly string[] DraftCosmeticNames = ["name", "description", "estimatedHours"]; // CR-17: the assignee team is not cosmetic

    // ------------------------------------------------------------------------------------------------ validation (PM1 guards)

    private async Task<CheckedInput> ValidateAsync(PmScheduleInput i, PmSchedule? existing, CancellationToken ct)
    {
        var e = new Dictionary<string, string[]>();
        var max = await MaxIntervalAsync(ct);
        var name = Clean(i.Name);
        if (name is null || name.Length is < NameMin or > NameMax) e["name"] = [$"Use {NameMin} to {NameMax} characters."];
        if (Clean(i.Description) is { Length: > DescriptionMax }) e["description"] = [$"Keep the description to {DescriptionMax} characters."];
        var kind = Clean(i.Kind) ?? PmKinds.Maintenance;
        if (!PmKinds.All.Contains(kind)) e["kind"] = ["Choose the kind of PM."];
        if (i.WorkOrderTypeId is not { } type || !await InListAsync(type, WorkOrderLists.Type, ct)) e["workOrderTypeId"] = ["Choose a work order type from the list."];
        if (i.PriorityId is not { } prio || !await InListAsync(prio, WorkOrderLists.Priority, ct)) e["priorityId"] = ["Choose a priority from the list."];
        if (i.ChecklistTemplateId is { } cl && !await db.Set<ChecklistTemplate>().AnyAsync(c => c.Id == cl && c.Status == ChecklistValues.Active, ct)) e["checklistTemplateId"] = ["Choose an active checklist template."];
        // Run 13 R1 (FL14, FLT-10 AC2): a template a pack shipped empty (empty_allowed) cannot start an inspection until the licensee adds its components
        else if (i.ChecklistTemplateId is { } shipped && await db.Set<ChecklistTemplate>().AsNoTracking().Where(c => c.Id == shipped && c.EmptyAllowed)
                     .Select(c => new { c.CurrentVersionId }).SingleOrDefaultAsync(ct) is { } emptyAllowed
                 && !await db.Set<ChecklistTemplateStep>().AsNoTracking().AnyAsync(st => st.VersionId == emptyAllowed.CurrentVersionId && st.RemovedAt == null, ct))
            throw new CodedException(422, "template_empty", "This template has no components yet. Add the components your fleet inspects under Checklist templates.");
        if (i.WorkOrderTemplateId is { } wt && !await db.Set<WorkOrderTemplate>().AnyAsync(t => t.Id == wt && t.Status == ChecklistValues.Active, ct)) e["workOrderTemplateId"] = ["Choose an active work order template."];
        if (i.AssigneeTeamId is { } team && !await db.Set<Team>().AnyAsync(t => t.Id == team, ct)) e["assigneeTeamId"] = ["Choose a team of this organization."];
        if (Clean(i.ProcedureRevision) is { Length: > RevisionMax }) e["procedureRevision"] = [$"Keep the revision to {RevisionMax} characters."];
        if (i.EstimatedHours is < 0 or > 9_999_999m) e["estimatedHours"] = ["Hours cannot be negative or that large."];
        var lead = i.LeadTimeDays ?? await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.LeadTimeDefaultDays, ct);
        if (lead is < 0 or > LeadMax) e["leadTimeDays"] = [$"Lead time is 0 to {LeadMax} days."];
        if (i.AutoApprove is { } aa && aa is not (PmAutoApprove.FollowType or PmAutoApprove.Approve)) e["autoApprove"] = ["Choose follow the type, or approve."];
        if (i.OpenOrderPolicy is { } op && op is not (PmOpenOrderPolicies.CreateNew or PmOpenOrderPolicies.Consolidate)) e["openOrderPolicy"] = ["Choose create new or consolidate."];
        if (i.HardMaxAction is { } ha && ha is not (PmHardMaxActions.Block or PmHardMaxActions.Warn)) e["hardMaxAction"] = ["Choose block or warn."];
        if (i.ActiveFrom is { } af && i.ActiveTo is { } at && at < af) e["activeTo"] = ["The end date cannot be before the start date."];
        foreach (var x in PmCalendar.ValidateSeason(i.SeasonMonths)) e[x.Key] = [x.Value];

        var regulated = i.Regulated ?? false;
        // Run 9 R1b (PEN-12-AC3): keep running is for non-regulated PMs (ck_pm_schedule_keep_running backs it)
        if (regulated && (i.KeepRunningWhenOutOfService ?? (existing?.KeepRunningWhenOutOfService ?? false)))
        {
            e["keepRunningWhenOutOfService"] = ["Regulated PMs already keep running; this option is for non-regulated PMs"];
        }

        var early = Clean(i.EarlyCompletionRule) ?? (regulated ? PmEarlyCompletionRules.FromPreviousDue : PmEarlyCompletionRules.ResetFromCompletion);
        if (early is not (PmEarlyCompletionRules.FromPreviousDue or PmEarlyCompletionRules.ResetFromCompletion)) e["earlyCompletionRule"] = ["Choose how early completion counts."];
        if (i.HardMaxValue is not null || i.HardMaxUnit is not null || regulated)
        {
            foreach (var x in PmCalendar.ValidateHardMax(i.HardMaxValue, i.HardMaxUnit, max)) e[x.Key] = [regulated && i.HardMaxValue is null ? "A regulated PM needs its hard maximum." : x.Value];
        }

        if ((i.EarliestAllowedValue is null) != (i.EarliestAllowedUnit is null)) e["earliestAllowedValue"] = ["Give the earliest-allowed value and unit together."];
        else if (i.EarliestAllowedValue is { } ev) foreach (var x in PmCalendar.ValidateHardMax(ev, i.EarliestAllowedUnit, max)) e[x.Key.Replace("hardMax", "earliestAllowed", StringComparison.Ordinal)] = [x.Value];
        if (regulated)
        {
            if (Clean(i.SourceCitation) is null) e["sourceCitation"] = ["A regulated PM needs the source citation of its interval."];
            if (i.IntervalEffectiveDate is null) e["intervalEffectiveDate"] = ["A regulated PM needs the date its interval took effect."];
            if (i.OpenOrderPolicy == PmOpenOrderPolicies.Consolidate) e["openOrderPolicy"] = ["A regulated PM is never consolidated."];
        }

        if (Clean(i.SourceCitation) is { Length: > CitationMax }) e["sourceCitation"] = [$"Keep the citation to {CitationMax} characters."];

        // targets (PMS-01 AC1, PMS-09)
        var targets = new List<(PmTargetInput, Guid)>();
        var ts = i.Targets ?? [];
        if (kind == PmKinds.Route && ts.Count > 0) e["targets"] = ["A route lists its stops, not targets."]; // R5 (K82)
        else if (ts.Count == 0 && kind != PmKinds.Route) e["targets"] = ["Add at least one target: an asset, an asset class or a location."];
        else if (ts.Count > TargetsMax) e["targets"] = [$"Add at most {TargetsMax} targets."];
        for (var k = 0; k < ts.Count && ts.Count <= TargetsMax; k++)
        {
            var (site, err) = await TargetSiteAsync(ts[k], ct);
            if (err is not null) e[$"targets[{k}]"] = [err];
            else targets.Add((ts[k], site!.Value));
        }

        // R4 (K52, K57): the asset set of the targets (meter of a target asset; a child covers its parent's assets)
        var targetAssets = await PmShared.AssetsOfAsync(db, targets.Select(x => (x.Item1.TargetType, x.Item1.AssetId, x.Item1.AssetClassId, x.Item1.LocationId, x.Item2)), ct);

        // triggers (PMS-02, PMS-07): at least one active; calendar validated; regulated never floating unless the rule allows it
        var triggers = (i.Triggers ?? []).ToList();
        var active = triggers.Where(t => t.Active ?? true).ToList();
        if (active.Count == 0) e["triggers"] = ["Add at least one active trigger."];
        else if (triggers.Count > TriggersMax) e["triggers"] = [$"Add at most {TriggersMax} triggers."];
        var floatingAllowed = await rules.BoolAsync(PmRuleKeys.RuleSet, PmRuleKeys.RegulatedFloatingAllowed, ct);
        for (var k = 0; k < triggers.Count; k++)
        {
            var t = triggers[k];
            if (t.Kind is PmTriggerKinds.Meter or PmTriggerKinds.Event)
            {
                // R4 (K57, K59, K63): camelCase params; an inactive trigger is being removed and is not checked
                if (!(t.Active ?? true)) continue;
                var (normalized, errors) = t.Kind == PmTriggerKinds.Meter ? await PmMeters.ValidateAsync(db, t.Params, targetAssets, ct) : ValidateEventParams(t.Params);
                foreach (var x in errors) e[$"triggers[{k}].{x.Key}"] = [x.Value];
                if (normalized is not null) triggers[k] = t with { Calendar = null, Params = normalized };
                continue;
            }

            if (t.Kind != PmTriggerKinds.Calendar)
            {
                e[$"triggers[{k}].kind"] = ["Choose a calendar, meter or event trigger."];
                continue;
            }

            if (t.Calendar is null) { e[$"triggers[{k}]"] = ["Enter the calendar rule."]; continue; }
            foreach (var x in PmCalendar.Validate(t.Calendar, max)) e[$"triggers[{k}].{x.Key}"] = [x.Value];
            if (regulated && !floatingAllowed && t.Calendar.Mode == PmCalendarModes.Floating && (t.Active ?? true))
            {
                e["triggers"] = ["A regulated PM cannot float: choose a fixed schedule (PMS-02)."];
            }
        }

        // the triggers field also carries the first trigger error, so a form shows it at the triggers panel
        if (!e.ContainsKey("triggers") && e.Keys.FirstOrDefault(k => k.StartsWith("triggers[", StringComparison.Ordinal)) is { } firstTrigger) e["triggers"] = e[firstTrigger];

        // PM1 guard: a job plan pin (checklist template or work order template)
        // R5 (K82): a route's job plan is the checklist of each stop
        // Run 13 R3 (FL15, SA-44, fork): a PM completed by a signed record (completion sources, pack data) has the record as its job plan
        if (i.ChecklistTemplateId is null && i.WorkOrderTemplateId is null && kind != PmKinds.Route && (i.CompletionSources ?? existing?.CompletionSources) is null)
            e["checklistTemplateId"] = ["Pin the job plan: a checklist template or a work order template."];

        // PMS-03 AC6: the hard maximum cannot be shorter than a trigger's interval
        if (!e.ContainsKey("hardMaxValue") && i.HardMaxValue is { } hv && i.HardMaxUnit is { } hu)
        {
            var reference = new DateOnly(2027, 1, 1);
            var maxEnd = PmCalendar.AddInterval(reference, hv, hu);
            foreach (var t in active.Where(t => t.Kind == PmTriggerKinds.Calendar && t.Calendar is { IntervalN: > 0 } c && PmIntervalUnits.All.Contains(c.IntervalUnit)))
            {
                if (PmCalendar.AddInterval(reference, t.Calendar!.IntervalN, t.Calendar.IntervalUnit) > maxEnd)
                {
                    e["hardMaxValue"] = [$"The hard maximum ({hv} {hu}) is shorter than the trigger interval ({t.Calendar.IntervalN} {t.Calendar.IntervalUnit})."];
                }
            }
        }

        if (regulated && e.Count == 0 && PmCalendar.SeasonConflict(i.SeasonMonths, new HardMaximum(i.HardMaxValue!.Value, i.HardMaxUnit!)) is { } conflict)
        {
            e["seasonMonths"] = [conflict];
        }

        var (parent, roll, lines) = await ValidateR4Async(i, existing, regulated, targetAssets, e, ct);
        var r5 = await ValidateR5Async(i, existing, kind, regulated, e, ct);
        if (e.Count > 0) throw new ValidationException(e);
        await ValidateCompletesCalibrationAsync(i, kind, targetAssets, ct); // Run 15 R6 (FDA-25)
        var basis = await ValidateBasisAsync(i, kind, targetAssets, ct); // Run 12 R4 (SAF-05)
        var normalizedInput = i with
        {
            Triggers = triggers, ParentPmScheduleId = parent, ExclusionRoll = roll, PartLines = lines,
            Stops = [.. r5.Stops.Select(s => s.Stop with { Sequence = s.Sequence })], CertificateRequired = r5.CertificateRequired, Regulatory = r5.Regulatory,
            Authority = r5.Authority, RequirementText = r5.RequirementText, BasisKind = basis.Kind, BasisNote = basis.Note,
        };
        return new CheckedInput(normalizedInput, name!, kind, targets, triggers, lead, regulated, early, r5);
    }

    /// <summary>
    /// Run 15 R6 (FDA-25; spec Pack D R6 3.6; R6-RC3): a PM that completes from an approved calibration record names one of the two record kinds,
    /// is a maintenance or periodic inspection PM, and every asset its targets resolve to is a measuring instrument (422
    /// completes_record_requires_instrument with the count of the others).
    /// </summary>
    private async Task ValidateCompletesCalibrationAsync(PmScheduleInput i, string kind, IReadOnlyCollection<Guid> targetAssets, CancellationToken ct)
    {
        if (i.CompletesCalibrationKind is not { } completes) return;
        if (completes is not (Run15R6Values.KindCalibration or Run15R6Values.KindAccuracyCheck))
            throw new ValidationException("completesCalibrationKind", "Choose calibration or accuracy check, or leave it empty.");
        if (kind is not (PmKinds.Maintenance or PmKinds.InspectionPeriodic))
            throw new ValidationException("completesCalibrationKind", "Only a maintenance or periodic inspection PM completes from a calibration record.");
        var others = targetAssets.Count == 0 ? 0 : await db.Set<Asset>().AsNoTracking().CountAsync(a => targetAssets.Contains(a.Id) && !a.MeasuringInstrument, ct);
        if (others > 0)
        {
            throw new CodedException(422, CompletesRequiresInstrumentCode,
                $"A PM that completes from a calibration record targets measuring instruments only; {others} target asset(s) are not marked as one.",
                new Dictionary<string, object?> { ["count"] = others });
        }
    }

    /// <summary>Run 15 R6 (FDA-25): 422 when a calibration-completing PM targets an asset that is not a measuring instrument.</summary>
    public const string CompletesRequiresInstrumentCode = "completes_record_requires_instrument";

    /// <summary>Run 12 R4: true while an import row is validated (its target problems stay row errors).</summary>
    private bool importingRow;

    private async Task<(Guid? Site, string? Error)> TargetSiteAsync(PmTargetInput t, CancellationToken ct)
    {
        switch (t.TargetType)
        {
            case PmTargetTypes.Asset:
                if (t.AssetId is not { } aid || t.AssetClassId is not null || t.LocationId is not null) return (null, "An asset target names one asset.");
                var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == aid, ct);
                // Run 12 R4 (SAF-05-AC5, RS isolation): an unknown asset, another organization's, or one at a site the caller cannot see is the unknown-asset 404
                // (an import row keeps its row error and its site check)
                if (asset is null && importingRow) return (null, "Choose a live asset of this organization.");
                if (asset is null) throw new NotFoundException("Asset");
                var assetSite = await SiteOfLocationAsync(asset.LocationId, ct);
                if (!importingRow && assetSite is { } seen && !await HasAsync(Actions.View, seen, ct)) throw new NotFoundException("Asset");
                if (asset.Status is "retired" or "disposed") return (null, "Choose a live asset of this organization.");
                return (assetSite, null);
            case PmTargetTypes.AssetClass:
                if (t.AssetClassId is not { } cid || t.SiteId is not { } site || t.AssetId is not null || t.LocationId is not null) return (null, "A class target names the class and its site.");
                if (!await db.Set<AssetClass>().AnyAsync(c => c.Id == cid, ct)) return (null, "Choose an asset class of this organization.");
                if (!await db.Set<Site>().AnyAsync(s => s.Id == site, ct)) return (null, "Choose a site of this organization.");
                return (site, null);
            case PmTargetTypes.Location:
                if (t.LocationId is not { } lid || t.AssetId is not null || t.AssetClassId is not null) return (null, "A location target names one location.");
                if (!await db.Set<LocationNode>().AnyAsync(n => n.Id == lid, ct)) return (null, "Choose a location of this organization.");
                return (await SiteOfLocationAsync(lid, ct), null);
            case PmTargetTypes.PackFlag:
                // Run 13 R3 (FLT-20, M218): the assets carrying a pack flag at the target's site (the flag is a definition of a pack)
                if (t.PackFlagCode is not { Length: > 0 } flag || t.SiteId is not { } flagSite || t.AssetId is not null || t.AssetClassId is not null || t.LocationId is not null)
                    return (null, "A flag target names the flag and its site.");
                if (!await db.Set<PackFlagDefinition>().AsNoTracking().AnyAsync(f => f.Code == flag, ct)) return (null, "Choose a flag of a pack.");
                if (!await db.Set<Site>().AnyAsync(s => s.Id == flagSite, ct)) return (null, "Choose a site of this organization.");
                return (flagSite, null);
            default:
                return (null, "Choose an asset, an asset class or a location.");
        }
    }

    /// <summary>
    /// Run 12 R4 (SAF-05; S19): the inspection basis. Required when the PM kind is one the rule set scheduling.pm_basis lists and a target asset
    /// carries a flag it lists (pack data: the protected process critical flag), never by a flag code in code; 422 basis_required,
    /// basis_note_required or basis_invalid. The note is kept for operating experience only.
    /// </summary>
    private async Task<(string? Kind, string? Note)> ValidateBasisAsync(PmScheduleInput i, string kind, IReadOnlyCollection<Guid> targetAssets, CancellationToken ct)
    {
        var required = await PmBasisData.RequiredAsync(db, rules, kind, targetAssets, ct);
        if (PmBasisRules.Validate(required, i.BasisKind, i.BasisNote) is { } code)
        {
            var field = code == PmBasisCodes.BasisNoteRequired ? "basisNote" : "basisKind";
            var message = code switch
            {
                PmBasisCodes.BasisRequired => "Choose the inspection basis: a target asset is flagged and this inspection needs its basis recorded.",
                PmBasisCodes.BasisNoteRequired => $"Describe the operating experience ({PmBasisRules.NoteMin} to {PmBasisRules.NoteMax} characters).",
                _ => "Choose manufacturer recommendation, recognized good practice or operating experience.",
            };
            throw new CodedException(422, code, message, new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } });
        }

        var k = string.IsNullOrWhiteSpace(i.BasisKind) ? null : i.BasisKind.Trim();
        return (k, k == PmBasisKinds.OperatingExperience ? i.BasisNote?.Trim() : null);
    }

    /// <summary>Run 12 R4 (SAF-05): the inspection basis as ValidateBasisAsync normalized it (its own member: the R4 no-literal scan reads it).</summary>
    private static void ApplyBasis(PmSchedule p, PmScheduleInput i)
    {
        p.BasisKind = i.BasisKind;
        p.BasisNote = i.BasisNote;
    }

    private void Apply(PmSchedule p, CheckedInput c)
    {
        var i = c.Input;
        ApplyBasis(p, i);
        if (i.CompletionSources is { } sources) p.CompletionSources = sources; // Run 13 R3 (FL15): written by the pack provisioner only
        p.Name = c.Name;
        p.Description = Clean(i.Description);
        p.Kind = c.Kind;
        p.WorkOrderTypeId = i.WorkOrderTypeId!.Value;
        p.PriorityId = i.PriorityId!.Value;
        p.ChecklistTemplateId = i.ChecklistTemplateId;
        p.WorkOrderTemplateId = i.WorkOrderTemplateId;
        p.ProcedureRevision = Clean(i.ProcedureRevision);
        p.EstimatedHours = i.EstimatedHours;
        p.AssigneeTeamId = i.AssigneeTeamId;
        p.LeadTimeDays = c.LeadTimeDays;
        p.AutoApprove = i.AutoApprove ?? PmAutoApprove.FollowType;
        p.OpenOrderPolicy = i.OpenOrderPolicy ?? PmOpenOrderPolicies.CreateNew;
        p.SeasonMonths = i.SeasonMonths is { Count: 12 } ? null : i.SeasonMonths?.Select(m => (short)m).ToArray(); // all twelve months = no window (PMS-15 AC5); order kept
        p.ActiveFrom = i.ActiveFrom;
        p.ActiveTo = i.ActiveTo;
        p.Regulated = c.Regulated;
        p.HardMaxValue = i.HardMaxValue;
        p.HardMaxUnit = i.HardMaxValue is null ? null : i.HardMaxUnit;
        p.EarliestAllowedValue = i.EarliestAllowedValue;
        p.EarliestAllowedUnit = i.EarliestAllowedUnit;
        p.SourceCitation = Clean(i.SourceCitation);
        p.IntervalEffectiveDate = i.IntervalEffectiveDate;
        p.HardMaxAction = i.HardMaxAction ?? PmHardMaxActions.Block;
        p.EarlyCompletionRule = c.EarlyCompletionRule;
        p.ModeFloating = c.Triggers.Any(t => (t.Active ?? true) && t.Calendar?.Mode == PmCalendarModes.Floating);
        p.ParentPmScheduleId = i.ParentPmScheduleId; // K52: an ordinary (non-protected) edit
        p.ExclusionRoll = i.ExclusionRoll ?? p.ExclusionRoll;
        p.KeepRunningWhenOutOfService = i.KeepRunningWhenOutOfService ?? p.KeepRunningWhenOutOfService; // Run 9 R1b (PEN-12; null keeps it)
        if (i.CompletesCalibrationKindSent) p.CompletesCalibrationKind = i.CompletesCalibrationKind; // Run 15 R6 (FDA-25; an absent key keeps it)
        if (_importBatchId is { } batch) p.ImportBatchId = batch; // K61: the last import batch that touched the PM
        p.MissedCyclePolicy = c.Regulated ? "immediate_overdue" : "latest_only";
        if (c.R5 is { } r5)
        {
            // R5 (K79, K89): protected attributes; regulatory implies regulated (validated)
            p.CertificateRequired = r5.CertificateRequired;
            p.Regulatory = r5.Regulatory;
            p.Authority = r5.Authority;
            p.RequirementText = r5.RequirementText;
        }

        if (p.ChecklistTemplateId is { } cl)
        {
            // job plan pin: the published version in force (re-pinned on activation)
            p.ChecklistTemplateVersion = db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == cl && v.State == ChecklistValues.Published)
                .OrderByDescending(v => v.VersionNo).Select(v => (int?)v.VersionNo).FirstOrDefault();
        }
        else
        {
            p.ChecklistTemplateVersion = null;
        }
    }

    /// <summary>Targets: the live set becomes the input set (a removed target is marked removed, never deleted).</summary>
    private async Task WriteTargetsAsync(PmSchedule p, IReadOnlyList<(PmTargetInput Target, Guid SiteId)> targets, CancellationToken ct)
    {
        var live = await db.Set<PmTarget>().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType != PmStopValues.TargetType).ToListAsync(ct); // R5: stops are written by WriteStopsAsync
        static string Key(string type, Guid? a, Guid? c, Guid? l, string? flag, Guid site) => $"{type}|{a ?? c ?? l}|{flag}|{site}";
        var wanted = targets.Select((t, k) => (t, k))
            .ToDictionary(x => Key(x.t.Target.TargetType, x.t.Target.AssetId, x.t.Target.AssetClassId, x.t.Target.LocationId, x.t.Target.PackFlagCode, x.t.SiteId), x => x);
        foreach (var t in live.Where(t => !wanted.ContainsKey(Key(t.TargetType, t.AssetId, t.AssetClassId, t.LocationId, t.PackFlagCode, t.SiteId))))
        {
            t.RemovedAt = clock.UtcNow;
            t.RemovedBy = Me;
        }

        var have = live.Select(t => Key(t.TargetType, t.AssetId, t.AssetClassId, t.LocationId, t.PackFlagCode, t.SiteId)).ToHashSet();
        foreach (var (key, (t, k)) in wanted.Where(w => !have.Contains(w.Key)))
        {
            db.Add(new PmTarget
            {
                Id = Ids.New(), PmScheduleId = p.Id, TargetType = t.Target.TargetType, AssetId = t.Target.AssetId, AssetClassId = t.Target.AssetClassId, LocationId = t.Target.LocationId,
                SiteId = t.SiteId, Sequence = k, PackFlagCode = t.Target.PackFlagCode,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Triggers: matched by id; new ones added, changed ones edited, missing ones made inactive (PMS-07 AC4: future cycles only).</summary>
    private async Task<List<(string Name, Guid Id, object Payload)>> WriteTriggersAsync(PmSchedule p, IReadOnlyList<PmTriggerInput> triggers, CancellationToken ct)
    {
        var events = new List<(string, Guid, object)>();
        var rows = await db.Set<PmTrigger>().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null).ToListAsync(ct);
        var keep = new HashSet<Guid>();
        for (var k = 0; k < triggers.Count; k++)
        {
            var t = triggers[k];
            var json = ParamsOf(t);
            var row = t.Id is { } tid ? rows.SingleOrDefault(r => r.Id == tid) : null;
            if (row is null)
            {
                row = new PmTrigger { Id = Ids.New(), PmScheduleId = p.Id, Kind = t.Kind, Sequence = k, Params = json, Active = t.Active ?? true };
                db.Add(row);
                events.Add((SchedulingEvents.TriggerAdded, row.Id, new { pm_schedule_id = p.Id, kind = t.Kind, sequence = k, @params = JsonNode.Parse(json) }));
            }
            else if (row.Active && !(t.Active ?? true))
            {
                // PMS-07 AC4: a trigger set inactive is removed for future cycles (kept, never deleted)
                row.Active = false;
                row.RemovedAt = clock.UtcNow;
                row.RemovedBy = Me;
                events.Add((SchedulingEvents.TriggerRemoved, row.Id, new { pm_schedule_id = p.Id, kind = row.Kind, applies_to = "future cycles only" }));
            }
            else if (!JsonNode.DeepEquals(JsonNode.Parse(row.Params), JsonNode.Parse(json)) || row.Active != (t.Active ?? true) || row.Sequence != k) // jsonb reorders keys: compare by value
            {
                var old = new { @params = JsonNode.Parse(row.Params), active = row.Active, sequence = row.Sequence };
                row.Params = json;
                row.Active = t.Active ?? true;
                row.Sequence = k;
                events.Add((SchedulingEvents.TriggerEdited, row.Id, new { pm_schedule_id = p.Id, before = old, @params = JsonNode.Parse(json), active = row.Active, sequence = k }));
            }

            keep.Add(row.Id);
        }

        foreach (var r in rows.Where(r => !keep.Contains(r.Id)))
        {
            r.Active = false;
            r.RemovedAt = clock.UtcNow;
            r.RemovedBy = Me;
            events.Add((SchedulingEvents.TriggerRemoved, r.Id, new { pm_schedule_id = p.Id, kind = r.Kind, applies_to = "future cycles only" }));
        }

        await db.SaveChangesAsync(ct);
        return events;
    }

    private static string ParamsOf(PmTriggerInput t) => t.Kind == PmTriggerKinds.Calendar && t.Calendar is not null
        ? JsonSerializer.Serialize(t.Calendar, Json)
        : (t.Params ?? new JsonObject()).ToJsonString();

    // ------------------------------------------------------------------------------------------------ instances (IN1, IN7)

    /// <summary>IN1: one instance per live target asset (class: the class and its subclasses at the site; location: that location and below).</summary>
    private async Task SyncInstancesAsync(PmSchedule p, CancellationToken ct)
    {
        try
        {
            await PmShared.SyncInstancesAsync(db, clock, audit, p, ct);
        }
        catch (PmRuleException e)
        {
            throw new ValidationException(e.Field, e.Message);
        }
    }

    /// <summary>IN7: recompute next due from the rules (edit, approved change, resume); never touches cycles or orders; history kept by the audit.</summary>
    private async Task RebaseInstancesAsync(PmSchedule p, string why, CancellationToken ct, bool resume = false)
    {
        await SyncInstancesAsync(p, ct); // a target added by the edit gets its instance
        var rule = await RuleOfAsync(p, ct);
        var cap = resume ? (await PmEngineRules.LoadAsync(rules, db, clock, log, ct)).GenerationCap : 0; // Run 7 CO-R7-16 (A14): the bounded engine read
        var instances = await db.Set<PmInstance>().Where(i => i.PmScheduleId == p.Id && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        var live = (await TargetAssetsAsync(p.Id, ct)).Select(a => a.AssetId).ToHashSet();
        foreach (var i in instances)
        {
            if (!live.Contains(i.AssetId))
            {
                // the asset left the targets: its instance stops (PMS-09 AC4), history kept
                i.State = PmInstanceStates.Retired;
                await db.SaveChangesAsync(ct);
                continue;
            }

            var today = SiteDateMath.Today(clock, i.SiteTzId);
            // K54: the dues inside the suspension that were never generated are recorded (suspended_excluded, source resume) before the rebase
            var gap = resume ? await RecordGapAsync(p, i, rule, today, cap, ct) : (0, 0, new List<string>());
            var anchor = resume ? today : i.ActivatedLocalDate;
            var state = new PmAnchorState(anchor, resume ? null : i.LastDueLocalDate, i.LastCompletionLocalDate);
            var due = Rule(() => PmShared.Dates(rule, state));
            var old = new { next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate, state = i.State };
            var oldDue = i.NextDueLocalDate;
            i.NextDueLocalDate = due.Next;
            i.HardMaxDueLocalDate = due.Latest;
            i.EffectiveDueLocalDate = due.Effective;
            if (p.State == PS.Active && i.State == PmInstanceStates.Suspended) i.State = PmInstanceStates.Waiting;
            i.RebasedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id, old,
                new
                {
                    next_due = due.Next, latest_allowed = due.Latest, effective_due = due.Effective, state = i.State, cause = why,
                    gap_recorded = resume ? gap.Item1 : (int?)null, gap_not_recorded = resume ? gap.Item2 : (int?)null, gap_keys = resume ? gap.Item3 : null,
                }, why, SiteId: i.SiteId), ct);
            if (resume && oldDue != due.Next) await parts.PmRescheduledAsync(new PmRescheduled(OrgId, p.Id, i.Id, oldDue, due.Next, "resumed"), ct); // K51
        }
    }

    private Task<List<(Guid AssetId, Guid SiteId)>> TargetAssetsAsync(Guid pmId, CancellationToken ct) => PmShared.TargetAssetsAsync(db, pmId, ct);

    private async Task<PmDueRule> RuleOfAsync(PmSchedule p, CancellationToken ct) => (await PmShared.RuleOfAsync(db, p, ct)).Rule;

    // ------------------------------------------------------------------------------------------------ snapshots and change sets

    private async Task<PmScheduleInput> CurrentInputAsync(PmSchedule p, CancellationToken ct)
    {
        var targets = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType != PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null).OrderBy(t => t.Sequence).ToListAsync(ct);
        return new PmScheduleInput(p.Name, p.Description, p.Kind, p.WorkOrderTypeId, p.PriorityId, p.ChecklistTemplateId, p.WorkOrderTemplateId, p.ProcedureRevision,
            p.EstimatedHours, p.AssigneeTeamId, p.LeadTimeDays, p.AutoApprove, p.OpenOrderPolicy, p.SeasonMonths?.Select(m => (int)m).ToList(), p.ActiveFrom, p.ActiveTo,
            p.Regulated, p.HardMaxValue, p.HardMaxUnit, p.EarliestAllowedValue, p.EarliestAllowedUnit, p.SourceCitation, p.IntervalEffectiveDate, p.HardMaxAction,
            p.EarlyCompletionRule,
            targets.Select(t => new PmTargetInput(t.TargetType, t.AssetId, t.AssetClassId, t.LocationId, t.TargetType is PmTargetTypes.AssetClass or PmTargetTypes.PackFlag ? t.SiteId : null,
                t.PackFlagCode)).ToList(),
            triggers.Select(t => new PmTriggerInput(t.Id, t.Kind, t.Kind == PmTriggerKinds.Calendar ? JsonSerializer.Deserialize<CalendarTrigger>(t.Params, Json) : null,
                t.Kind == PmTriggerKinds.Calendar ? null : JsonNode.Parse(t.Params) as JsonObject, t.Active)).ToList(),
            p.ParentPmScheduleId, p.ExclusionRoll, await CurrentPartLinesAsync(p.Id, ct),
            await CurrentStopsAsync(p.Id, ct), p.CertificateRequired, p.Regulatory, p.Authority, p.RequirementText, // R5 (K79, K82, K89)
            p.KeepRunningWhenOutOfService) // Run 9 R1b (PEN-12)
        {
            BasisKind = StoredBasis(p).Kind, BasisNote = StoredBasis(p).Note, // Run 12 R4 (SAF-05): the stored basis is re-validated with the rest
            CompletesCalibrationKind = p.CompletesCalibrationKind, // Run 15 R6 (FDA-25)
        };
    }

    /// <summary>
    /// Run 12 R4b (F808, SAF-05; Tier 1 candidate: a regulated basis is never lost silently): an edit or a proposal whose schedule leaves a basis
    /// key OUT keeps the stored value of that key; a key sent (null included) is taken as sent and validated with the rest (an explicit null on a
    /// flagged asset's PM is 422 basis_required; on an unflagged PM it clears the basis).
    /// </summary>
    private static PmScheduleInput KeepAbsentBasis(PmScheduleInput i, PmSchedule p)
    {
        if (!i.BasisKindSent) i = i with { BasisKind = StoredBasis(p).Kind };
        if (!i.BasisNoteSent) i = i with { BasisNote = StoredBasis(p).Note };
        if (!i.CompletesCalibrationKindSent) i = i with { CompletesCalibrationKind = p.CompletesCalibrationKind }; // Run 15 R6 (FDA-25): an absent key keeps it
        return i;
    }

    /// <summary>Run 12 R4 (SAF-05): the stored inspection basis of a PM (its own member: the R4 no-literal scan reads it).</summary>
    private static (string? Kind, string? Note) StoredBasis(PmSchedule p) => (p.BasisKind, p.BasisNote);

    private JsonObject Snapshot(PmSchedule p, CheckedInput c, bool overrideInput = false) => Snapshot(p, c.Input, overrideInput);

    private JsonObject Snapshot(PmSchedule p, PmScheduleInput input, bool overrideInput = false)
    {
        var o = new JsonObject { ["number"] = p.Number, ["state"] = p.State, ["version"] = p.Version, ["input"] = JsonSerializer.SerializeToNode(input, Json) };
        // Run 9 R1b (PEN-12-AC6): the toggle at the top level of the edited event and of the version snapshot (old and new value)
        o["keep_running_when_out_of_service"] = overrideInput ? input.KeepRunningWhenOutOfService ?? p.KeepRunningWhenOutOfService : p.KeepRunningWhenOutOfService;
        if (_importBatchId is { } batch) o["import_batch_id"] = batch.ToString(); // K61 / K65: the audit names the batch; the actor stays the committing user
        return o;
    }

    private static Dictionary<string, string?> Flat(PmScheduleInput i) => new(StringComparer.Ordinal)
    {
        ["name"] = i.Name?.Trim(), ["description"] = i.Description?.Trim(), ["kind"] = i.Kind, ["workOrderTypeId"] = i.WorkOrderTypeId?.ToString(), ["priorityId"] = i.PriorityId?.ToString(),
        ["checklistTemplateId"] = i.ChecklistTemplateId?.ToString(), ["workOrderTemplateId"] = i.WorkOrderTemplateId?.ToString(), ["procedureRevision"] = i.ProcedureRevision?.Trim(),
        ["estimatedHours"] = i.EstimatedHours?.ToString(System.Globalization.CultureInfo.InvariantCulture), ["assigneeTeamId"] = i.AssigneeTeamId?.ToString(),
        ["leadTimeDays"] = i.LeadTimeDays?.ToString(System.Globalization.CultureInfo.InvariantCulture), ["autoApprove"] = i.AutoApprove ?? PmAutoApprove.FollowType,
        ["openOrderPolicy"] = i.OpenOrderPolicy ?? PmOpenOrderPolicies.CreateNew, ["seasonMonths"] = i.SeasonMonths is null or { Count: 12 } ? null : string.Join(",", i.SeasonMonths.Order()),
        ["activeFrom"] = i.ActiveFrom?.ToString("O"), ["activeTo"] = i.ActiveTo?.ToString("O"), ["regulated"] = (i.Regulated ?? false).ToString(),
        ["hardMaxValue"] = i.HardMaxValue?.ToString(System.Globalization.CultureInfo.InvariantCulture), ["hardMaxUnit"] = i.HardMaxValue is null ? null : i.HardMaxUnit,
        ["earliestAllowedValue"] = i.EarliestAllowedValue?.ToString(System.Globalization.CultureInfo.InvariantCulture), ["earliestAllowedUnit"] = i.EarliestAllowedUnit,
        ["sourceCitation"] = i.SourceCitation?.Trim(), ["intervalEffectiveDate"] = i.IntervalEffectiveDate?.ToString("O"), ["hardMaxAction"] = i.HardMaxAction ?? PmHardMaxActions.Block,
        ["earlyCompletionRule"] = i.EarlyCompletionRule,
        ["targets"] = string.Join(";", (i.Targets ?? []).Select(t => $"{t.TargetType}:{t.AssetId ?? t.AssetClassId ?? t.LocationId}:{(t.TargetType == PmTargetTypes.AssetClass ? t.SiteId : null)}").Order()),
        ["triggers"] = string.Join(";", (i.Triggers ?? []).Where(t => t.Active ?? true).Select(t => t.Kind + ":" + ParamsOf(t))),
        ["parentPmScheduleId"] = i.ParentPmScheduleId?.ToString(), ["exclusionRoll"] = i.ExclusionRoll ?? PmExclusionRolls.Forward, ["partLines"] = PartLinesText(i.PartLines),
        // R5 (K79, K82, K89): null means "unchanged" in an input; the compared values are the resolved ones (validated input, stored definition)
        ["stops"] = i.Stops is null ? null : string.Join(";", i.Stops.Select(s => $"{s.Sequence}:{s.AssetId ?? s.LocationId}:{s.ChecklistTemplateId}")),
        ["certificateRequired"] = i.CertificateRequired?.ToString(), ["regulatory"] = i.Regulatory?.ToString(), ["authority"] = i.Authority?.Trim(),
        ["requirementText"] = i.RequirementText?.Trim(),
        ["completesCalibrationKind"] = i.CompletesCalibrationKind, // Run 15 R6 (FDA-25): protected on a regulated PM
    };

    private static List<string> AllChanges(PmScheduleInput before, CheckedInput after)
    {
        var a = Flat(before);
        // G4 delta review (CR-17): the resolved values (a null lead time or kind means the default) are compared, never the raw nulls
        var b = Flat(after.Input with { EarlyCompletionRule = after.EarlyCompletionRule, Regulated = after.Regulated, LeadTimeDays = after.LeadTimeDays, Kind = after.Kind });
        a["earlyCompletionRule"] ??= b["earlyCompletionRule"];
        return a.Keys.Where(k => a[k] != b[k]).ToList();
    }

    /// <summary>
    /// Run 7 CO-R7-16 (A10, RS): the approved input is the PM's CURRENT input with only the attributes the proposal changed taken from the
    /// proposed input, so an intervening edit of any other attribute survives the approval. Every key <see cref="Flat"/> can emit (the names
    /// <see cref="AllChanges"/> produces) has a case here; an unknown name fails closed rather than being dropped from the delta.
    /// </summary>
    private static PmScheduleInput OverlayChanged(PmScheduleInput current, PmScheduleInput proposed, IEnumerable<string> changed)
    {
        var r = current;
        foreach (var k in changed)
        {
            r = k switch
            {
                "name" => r with { Name = proposed.Name },
                "description" => r with { Description = proposed.Description },
                "kind" => r with { Kind = proposed.Kind },
                "workOrderTypeId" => r with { WorkOrderTypeId = proposed.WorkOrderTypeId },
                "priorityId" => r with { PriorityId = proposed.PriorityId },
                "checklistTemplateId" => r with { ChecklistTemplateId = proposed.ChecklistTemplateId },
                "workOrderTemplateId" => r with { WorkOrderTemplateId = proposed.WorkOrderTemplateId },
                "procedureRevision" => r with { ProcedureRevision = proposed.ProcedureRevision },
                "estimatedHours" => r with { EstimatedHours = proposed.EstimatedHours },
                "assigneeTeamId" => r with { AssigneeTeamId = proposed.AssigneeTeamId },
                "leadTimeDays" => r with { LeadTimeDays = proposed.LeadTimeDays },
                "autoApprove" => r with { AutoApprove = proposed.AutoApprove },
                "openOrderPolicy" => r with { OpenOrderPolicy = proposed.OpenOrderPolicy },
                "seasonMonths" => r with { SeasonMonths = proposed.SeasonMonths },
                "activeFrom" => r with { ActiveFrom = proposed.ActiveFrom },
                "activeTo" => r with { ActiveTo = proposed.ActiveTo },
                "regulated" => r with { Regulated = proposed.Regulated },
                "hardMaxValue" => r with { HardMaxValue = proposed.HardMaxValue },
                "hardMaxUnit" => r with { HardMaxUnit = proposed.HardMaxUnit },
                "earliestAllowedValue" => r with { EarliestAllowedValue = proposed.EarliestAllowedValue },
                "earliestAllowedUnit" => r with { EarliestAllowedUnit = proposed.EarliestAllowedUnit },
                "sourceCitation" => r with { SourceCitation = proposed.SourceCitation },
                "intervalEffectiveDate" => r with { IntervalEffectiveDate = proposed.IntervalEffectiveDate },
                "hardMaxAction" => r with { HardMaxAction = proposed.HardMaxAction },
                "earlyCompletionRule" => r with { EarlyCompletionRule = proposed.EarlyCompletionRule },
                "targets" => r with { Targets = proposed.Targets },
                "triggers" => r with { Triggers = proposed.Triggers },
                "parentPmScheduleId" => r with { ParentPmScheduleId = proposed.ParentPmScheduleId },
                "exclusionRoll" => r with { ExclusionRoll = proposed.ExclusionRoll },
                "partLines" => r with { PartLines = proposed.PartLines },
                "stops" => r with { Stops = proposed.Stops },
                "certificateRequired" => r with { CertificateRequired = proposed.CertificateRequired },
                "regulatory" => r with { Regulatory = proposed.Regulatory },
                "authority" => r with { Authority = proposed.Authority },
                "requirementText" => r with { RequirementText = proposed.RequirementText },
                "completesCalibrationKind" => r with { CompletesCalibrationKind = proposed.CompletesCalibrationKind }, // Run 15 R6 (FDA-25)
                _ => throw new InvalidOperationException($"The changed attribute '{k}' has no overlay mapping."),
            };
        }

        return r;
    }

    /// <summary>
    /// Run 7 CO-R7-16 (A10, Gate 3 stricter rule): the attributes the proposal changes whose CURRENT value differs from the value the proposal
    /// was made against (an intervening edit of the same attribute); approval is refused when any is found.
    /// </summary>
    private static List<string> MovedSinceProposal(PmScheduleInput atProposal, PmScheduleInput current, IEnumerable<string> changed)
    {
        var a = Flat(atProposal);
        var b = Flat(current);
        return changed.Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k)).ToList();
    }

    /// <summary>The protected attributes (4.3) a change touches; the triggers count as protected only for their interval on a regulated PM.</summary>
    private static List<string> ProtectedChanges(PmSchedule p, PmScheduleInput before, CheckedInput after) =>
        AllChanges(before, after).Where(k => ProtectedNames.Contains(k)).ToList();

    // ------------------------------------------------------------------------------------------------ views

    private async Task<PmScheduleView> ViewAsync(PmSchedule p, CancellationToken ct)
    {
        var sites = await SitesAsync(Actions.View, ct);
        var targets = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType != PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        targets = targets.Where(t => InScope(sites, t.SiteId)).ToList();
        var assetIds = targets.Where(t => t.AssetId != null).Select(t => t.AssetId!.Value).ToList();
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => i.PmScheduleId == p.Id).OrderBy(i => i.EffectiveDueLocalDate).ToListAsync(ct);
        instances = instances.Where(i => InScope(sites, i.SiteId)).ToList();
        assetIds.AddRange(instances.Select(i => i.AssetId));
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var classIds = targets.Where(t => t.AssetClassId != null).Select(t => t.AssetClassId!.Value).ToList();
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var nodeIds = targets.Where(t => t.LocationId != null).Select(t => t.LocationId!.Value).Concat(targets.Select(t => t.SiteId)).Distinct().ToList();
        var nodes = await db.Set<LocationNode>().AsNoTracking().Where(n => nodeIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null).OrderBy(t => t.Sequence).ToListAsync(ct);
        var versions = await db.Set<PmScheduleVersion>().AsNoTracking().Where(v => v.PmScheduleId == p.Id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var proposals = await db.Set<PmChangeProposal>().AsNoTracking().Where(x => x.PmScheduleId == p.Id).OrderByDescending(x => x.ProposedAt).ToListAsync(ct);
        var userIds = versions.Select(v => v.ProposedBy).Concat(versions.Where(v => v.ApprovedBy != null).Select(v => v.ApprovedBy!.Value)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var instanceIds = instances.Select(i => i.Id).ToList();
        var openSkips = (await db.Set<PmCycle>().AsNoTracking().Where(c => instanceIds.Contains(c.InstanceId) && c.Outcome == PmCycleOutcomes.Open && c.SkipState != null)
            .OrderByDescending(c => c.DueLocalDate).Select(c => new { c.InstanceId, c.SkipState }).ToListAsync(ct))
            .GroupBy(c => c.InstanceId).ToDictionary(g => g.Key, g => g.First().SkipState);
        var proposalViews = new List<PmProposalView>();
        foreach (var x in proposals) proposalViews.Add(await ProposalViewAsync(x, ct, p));
        var parentNumber = p.ParentPmScheduleId is { } parentId
            ? await db.Set<PmSchedule>().AsNoTracking().Where(x => x.Id == parentId).Select(x => x.Number).SingleOrDefaultAsync(ct) : null;
        var partLines = await db.Set<PmPartLine>().AsNoTracking().Where(l => l.PmScheduleId == p.Id && l.RetiredAt == null).OrderBy(l => l.LineNo)
            .Select(l => new PmPartLineView(l.Id, l.LineNo, l.ItemCode, l.Description, l.Quantity, l.Unit, l.PartId)).ToListAsync(ct);
        return new PmScheduleView(p.Id, p.Number, p.Name, p.Description, p.State, p.Kind, p.WorkOrderTypeId, p.PriorityId, p.ChecklistTemplateId, p.ChecklistTemplateVersion,
            p.WorkOrderTemplateId, p.ProcedureRevision, p.EstimatedHours, p.AssigneeTeamId, p.LeadTimeDays, p.AutoApprove, p.OpenOrderPolicy, p.SeasonMonths?.Select(m => (int)m).ToList(),
            p.ActiveFrom, p.ActiveTo, p.Regulated, p.HardMaxValue, p.HardMaxUnit, p.EarliestAllowedValue, p.EarliestAllowedUnit, p.SourceCitation, p.IntervalEffectiveDate,
            p.HardMaxAction, p.EarlyCompletionRule, p.ModeFloating, p.SuspendCause, p.SuspendReasonText, p.SuspendUntil, p.Version, p.CreatedBy, p.RowVersion,
            targets.Select(t => new PmTargetView(t.Id, t.TargetType, t.AssetId, t.AssetId is { } a ? assets.GetValueOrDefault(a) : null, t.AssetClassId,
                t.AssetClassId is { } c ? classes.GetValueOrDefault(c) : null, t.LocationId, t.LocationId is { } l ? nodes.GetValueOrDefault(l) : null, t.SiteId, nodes.GetValueOrDefault(t.SiteId))).ToList(),
            triggers.Select(t => new PmTriggerView(t.Id, t.Kind, t.Sequence, t.Kind == PmTriggerKinds.Calendar ? JsonSerializer.Deserialize<CalendarTrigger>(t.Params, Json) : null,
                t.Kind == PmTriggerKinds.Calendar ? null : JsonNode.Parse(t.Params) as JsonObject, t.Active)).ToList(),
            instances.Select(i => new PmInstanceView(i.Id, i.AssetId, assets.GetValueOrDefault(i.AssetId), i.SiteId, i.SiteTzId, i.State, i.NextDueLocalDate, i.HardMaxDueLocalDate,
                i.EffectiveDueLocalDate, i.LastCompletionLocalDate, i.CycleCounter, i.OpenOrderCount, openSkips.GetValueOrDefault(i.Id))).ToList(),
            versions.Select(v => new PmVersionView(v.Id, v.Version, v.EffectiveDate, v.ProposedBy, names.GetValueOrDefault(v.ProposedBy), v.ApprovedBy,
                v.ApprovedBy is { } ab ? names.GetValueOrDefault(ab) : null, v.ApprovedAt, v.Reason, (JsonNode.Parse(v.Snapshot) as JsonObject)!)).ToList(),
            proposalViews, await AllowedForCallerAsync(p, ct), p.ParentPmScheduleId, parentNumber, p.ExclusionRoll, partLines, p.ImportBatchId,
            await StopViewsAsync(p.Id, ct), p.CertificateRequired, p.Regulatory, p.Authority, p.RequirementText, // R5 (K79, K82, K89)
            KeepRunningWhenOutOfService: p.KeepRunningWhenOutOfService, // Run 9 R1b (PEN-12)
            BasisKind: StoredBasis(p).Kind, BasisNote: StoredBasis(p).Note, // Run 12 R4b (F808): the stored basis, so the form prefills it
            CompletesCalibrationKind: p.CompletesCalibrationKind); // Run 15 R6 (FDA-25)
    }

    private async Task<PmProposalView> ProposalViewAsync(PmChangeProposal x, CancellationToken ct, PmSchedule? pm = null)
    {
        pm ??= await db.Set<PmSchedule>().AsNoTracking().SingleAsync(p => p.Id == x.PmScheduleId, ct);
        var ids = new[] { x.ProposedBy }.Concat(x.DecidedBy is { } d ? [d] : []).ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var open = await orders.OpenOrderCountAsync(x.PmScheduleId, ct);
        return new PmProposalView(x.Id, x.PmScheduleId, pm.Number, pm.Name, x.State, x.BaseVersion, x.ProposedBy, names.GetValueOrDefault(x.ProposedBy), x.ProposedAt, x.Reason,
            x.EffectiveDate, (JsonNode.Parse(x.CurrentSnapshot) as JsonObject)!, (JsonNode.Parse(x.ProposedSnapshot) as JsonObject)!, x.ChangedAttributes,
            x.DecidedBy, x.DecidedBy is { } db2 ? names.GetValueOrDefault(db2) : null, x.DecidedAt, x.DecisionReason, open, x.RowVersion);
    }

    /// <summary>The transitions of the state table the CALLER may take now (the server decision the screens show).</summary>
    private async Task<IReadOnlyList<string>> AllowedForCallerAsync(PmSchedule p, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var t in Allowed(p.State))
        {
            var verb = t switch { "suspend" or "resume" => Actions.Suspend, "retire" => Actions.Administer, _ => Actions.Edit };
            if (!await AllTargetSitesAsync(p.Id, verb, ct)) continue;
            // PM3: a regulated PM is activated only by a scheduling.approve holder who is not its author (the same rule ActivateAsync enforces)
            if (t == "activate" && p.Regulated && (p.CreatedBy == Me || p.ProtectedEditors.Contains(Me) || !await AllTargetSitesAsync(p.Id, Actions.Approve, ct))) continue; // G4-A1
            result.Add(t);
        }

        return result;
    }

    private async Task<bool> AllTargetSitesAsync(Guid pmId, string action, CancellationToken ct)
    {
        try
        {
            await EnsureOnAllTargetSitesAsync(pmId, action, string.Empty, ct);
            return true;
        }
        catch (ForbiddenException)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> Allowed(string state) => state switch
    {
        PS.Draft => ["edit", "activate", "retire"],
        PS.Active => ["edit", "propose", "suspend", "retire"],
        PS.Suspended => ["edit", "propose", "resume", "retire"],
        _ => [],
    };

    private static string TriggerSummary(IReadOnlyList<PmTrigger> triggers) => string.Join("; ", triggers.Select(t =>
    {
        if (t.Kind == PmTriggerKinds.Meter) return $"Every {PmMeters.Text(PmMeters.Parse(t.Params).Interval)} on a meter";
        if (t.Kind == PmTriggerKinds.Event) return $"On event {(string?)JsonNode.Parse(t.Params)?[PmEventParams.EventCode]}";
        if (t.Kind != PmTriggerKinds.Calendar) return t.Kind;
        var c = JsonSerializer.Deserialize<CalendarTrigger>(t.Params, Json)!;
        return $"Every {c.IntervalN} {c.IntervalUnit} ({c.Mode})";
    }));

    private static CodedException Invalid(PmSchedule p) =>
        new(409, SchedulingCodes.InvalidTransition, $"A {p.State} PM schedule cannot do this.", new Dictionary<string, object?> { ["allowed"] = Allowed(p.State) });

    // ------------------------------------------------------------------------------------------------ access (site-scoped, 404 out of scope)

    private async Task<SiteSet?> SitesAsync(string action, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.Grants.TryGetValue($"{Areas.Scheduling}.{action}", out var s) ? s : new SiteSet(false, new HashSet<Guid>());
    }

    private static bool InScope(SiteSet? sites, Guid site) => sites is null || sites.AllSites || sites.SiteIds.Contains(site);

    private async Task<bool> HasAsync(string action, Guid site, CancellationToken ct) => InScope(await SitesAsync(action, ct), site);

    private async Task<PmSchedule> VisibleAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<PmSchedule>() : db.Set<PmSchedule>().AsNoTracking();
        var p = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await VisibleToAsync(p.Id, await SitesAsync(Actions.View, ct), ct)) throw new NotFoundException(Entity);
        return p;
    }

    private async Task<bool> VisibleToAsync(Guid pmId, SiteSet? sites, CancellationToken ct)
    {
        if (sites is null || sites.AllSites) return true;
        var targetSites = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId).Select(t => t.SiteId).Distinct().ToListAsync(ct);
        return targetSites.Any(sites.SiteIds.Contains);
    }

    private async Task EnsureOnAllTargetSitesAsync(Guid pmId, string action, string message, CancellationToken ct)
    {
        var sites = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null).Select(t => t.SiteId).Distinct().ToListAsync(ct);
        var mine = await SitesAsync(action, ct);
        if (mine is not null && !mine.AllSites && (mine.SiteIds.Count == 0 || sites.Any(s => !mine.SiteIds.Contains(s)))) throw new ForbiddenException(message);
    }

    /// <summary>
    /// Review fix round 1 F9 (RS), round 2 (G3, G4): the APPROVER of a proposal holds scheduling.approve at EVERY site of it: the PM's live target
    /// and stop sites (checked before this by EnsureOnAllTargetSitesAsync) AND every site the proposed snapshot names, resolved per entry type:
    /// an asset target or stop -> its location's site; a location target or stop -> its site; a class target -> the site it names. Approve only
    /// (G3; a rejection keeps the all-target-sites check). FAIL CLOSED (G4): an entry that resolves to no site (an asset or location the
    /// organization's query filters cannot find, a class target without its site, a stop naming neither, an unknown target type) refuses the
    /// approval like a site outside the approver's scope. Applies to import-made proposals alike. 403 pm_approve_site_scope; nothing is changed.
    /// The snapshot is not run through ValidateAsync here: a retire proposal is approved without re-validation (K33), and validation of the
    /// applied definition still follows on the approve path. An all-sites approver is not narrowed (validation refuses an unresolvable entry, 422).
    /// </summary>
    private async Task EnsureApproveAtProposalSitesAsync(PmChangeProposal x, CancellationToken ct)
    {
        var mine = await SitesAsync(Actions.Approve, ct);
        if (mine is null || mine.AllSites) return;
        var input = JsonSerializer.Deserialize<PmScheduleInput>(JsonNode.Parse(x.ProposedSnapshot)!["input"]!.ToJsonString(), Json)!;
        var sites = new List<Guid?>();
        foreach (var t in input.Targets ?? [])
        {
            sites.Add(t.TargetType switch
            {
                PmTargetTypes.Asset => t.AssetId is { } a ? await SiteOfAssetAsync(a, ct) : null,
                PmTargetTypes.Location => t.LocationId is { } l ? await SiteOfLocationAsync(l, ct) : null,
                PmTargetTypes.AssetClass or PmTargetTypes.PackFlag => t.SiteId,
                _ => null,
            });
        }

        foreach (var stop in input.Stops ?? [])
        {
            sites.Add(stop.AssetId is { } a ? await SiteOfAssetAsync(a, ct) : stop.LocationId is { } l ? await SiteOfLocationAsync(l, ct) : null);
        }

        if (sites.Any(s => s is not { } site || !mine.SiteIds.Contains(site)))
        {
            log.LogWarning("PM change proposal {ProposalId}: approval refused, {Count} snapshot entr(ies) outside the approver's sites or without a site", x.Id,
                sites.Count(s => s is not { } site || !mine.SiteIds.Contains(site)));
            throw new CodedException(403, SchedulingCodes.ApproveSiteScope, "You cannot approve this change: it applies at a site where you cannot approve PM changes.");
        }
    }

    private async Task<Guid?> SiteOfAssetAsync(Guid assetId, CancellationToken ct)
    {
        var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
        return location is { } l ? await SiteOfLocationAsync(l, ct) : null;
    }

    private async Task EnsureOnSitesAsync(IEnumerable<Guid> sites, string action, CancellationToken ct)
    {
        var mine = await SitesAsync(action, ct);
        if (mine is null || mine.AllSites) return;
        if (sites.Any(s => !mine.SiteIds.Contains(s))) throw new ForbiddenException("You cannot change PM schedules at one of the target sites.");
    }

    // ------------------------------------------------------------------------------------------------ small helpers

    private async Task EnsureNameFreeAsync(string name, Guid? self, CancellationToken ct)
    {
        var lower = name.ToLower();
        if (await db.Set<PmSchedule>().AnyAsync(p => p.State != PS.Retired && p.Name.ToLower() == lower && p.Id != self, ct))
        {
            throw new CodedException(409, SchedulingCodes.NameTaken, "Another PM schedule already has this name.");
        }
    }

    private Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) => PmShared.SiteOfLocationAsync(db, locationId, ct);

    private Task<DateOnly> OrgTodayAsync(CancellationToken ct) => BusinessDate.TodayAsync(db, ct);

    private Task<int> MaxIntervalAsync(CancellationToken ct) => rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.MaxIntervalCount, ct);

    private Task<bool> InListAsync(Guid valueId, string listName, CancellationToken ct)
    {
        var normalized = listName.ToLowerInvariant();
        return (from v in db.Set<ConfigListValue>()
                join l in db.Set<ConfigList>() on v.ListId equals l.Id
                where v.Id == valueId && v.Active && l.NameNormalized == normalized
                select v.Id).AnyAsync(ct);
    }

    private static T Rule<T>(Func<T> compute)
    {
        try
        {
            return compute();
        }
        catch (PmRuleException e)
        {
            throw new ValidationException(e.Field, e.Message);
        }
    }

    /// <summary>PMS-01 AC6: AI never sets or changes a PM (refused; logged without content).</summary>
    private void RefuseAi()
    {
        if (actor.ActorKind != ActorKind.Ai) return;
        log.LogWarning("An AI actor was refused a PM schedule change");
        throw new ForbiddenException("AI cannot create or change PM schedules.");
    }

    /// <summary>The audit actor vocabulary (created_actor_kind CHECK = ActorKinds.ToDb); 'import' while an import batch commits (K65).</summary>
    private string ActorKindOf() => _importBatchId is null ? ActorKinds.ToDb(actor.ActorKind) : ActorKinds.Import;

    /// <summary>K61: set while an import batch commits (created_actor_kind import, pm_schedule.import_batch_id, the batch in the audit payload).</summary>
    private Guid? _importBatchId;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
