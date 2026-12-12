using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 12 R2 (F508; spec R2 section 2.2 "Manifest"; S1, S33): the dashboard_tiles and report_definitions handlers land with the first round
/// that ships entries (R2: the permit_board tile and the cmp_permit_register report). In this release both are a content-held registry: the
/// content version carries each item's code, label and source (the item shapes are checked here; nothing is written at load time, the catalog
/// has no organization); R6 builds the dashboard reader and the tile and report registry consumers that read them from the content version in force.
/// </summary>
public static partial class PackReportingItems
{
    // Run 12 R3 (F541): a pack tile or report code may carry the pack family prefix (safety.inspections_overdue)
    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,79}(\.[a-z][a-z0-9_]{0,79})?$")] // Run 12 RF D (r3 item 6): the family dot escaped
    private static partial Regex CodePattern();

    public const string ReportDefinitionInvalid = "report_definition_invalid";
    public const string SourceNotRegistered = "The report source is not registered.";

    private const int MaxText = 200;

    /// <summary>Every item is an object with a lower-case code (unique in the list) and a label (or name) of 1 to 200 characters.</summary>
    internal static IEnumerable<PackProblem> Check(string fileName, string path, JsonElement value, string labelKey)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list"));
            return problems;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            var code = item.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (code is null || !CodePattern().IsMatch(code)) problems.Add(new PackProblem(fileName, at + ".code", "must be a lower-case code"));
            else if (!codes.Add(code)) problems.Add(new PackProblem(fileName, at + ".code", $"{code} is given twice"));
            var label = item.TryGetProperty(labelKey, out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            if (string.IsNullOrWhiteSpace(label) || label.Length > MaxText) problems.Add(new PackProblem(fileName, $"{at}.{labelKey}", $"is required (1 to {MaxText} characters)"));
        }

        return problems;
    }
}

/// <summary>Run 12 R2 (F508): manifest key dashboard_tiles, items {code, label, source, family?, citation?} (R2 ships permit_board).</summary>
public sealed class DashboardTilesPackHandler : IPackContentHandler
{
    public string Key => "dashboard_tiles";

    public int Order => 100;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => PackReportingItems.Check(fileName, path, value, "label");

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Run 12 R2 (F508): manifest key report_definitions, items {code, name, source, family?, citation?} (R2 ships cmp_permit_register).</summary>
public sealed class ReportDefinitionsPackHandler : IPackContentHandler
{
    public string Key => "report_definitions";

    public int Order => 110;

    /// <summary>
    /// Run 12 R3 (SAF-33-AC6): besides the shape, each item's source must be a registered report source (the pack report sources the
    /// compliance catalog serves, or a dataset of the allow-list): refused report_definition_invalid, nothing registered.
    /// </summary>
    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        var problems = PackReportingItems.Check(fileName, path, value, "name").ToList();
        if (value.ValueKind != JsonValueKind.Array) return problems;
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object) continue;
            var source = item.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (source is null || !PackReportSources.IsRegistered(source))
                problems.Add(new PackProblem(fileName, at + ".source", $"{PackReportingItems.ReportDefinitionInvalid}: {PackReportingItems.SourceNotRegistered}"));
        }

        return problems;
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 12 R3 (S25, F535): the report sources a pack's report_definitions may name: the pack sources the compliance catalog serves (permits:
/// the permit register, R2; pack_review_register: the lockout inspection register RPT-16, R3) and the datasets of the allow-list.
/// </summary>
public static class PackReportSources
{
    public const string Permits = "permits";
    public const string PackReviewRegister = "pack_review_register";

    /// <summary>Run 13 R2 (FLT-29 AC6): the certifications of a pack certification type by certifier and group (pack_certifications).</summary>
    public const string PackCertifications = "pack_certifications";

    /// <summary>Run 13 R3 (FLT-18): the schedule completeness of the pack's classes (a live read of the PM and asset tables).</summary>
    public const string PackPmCoverage = "pack_pm_coverage";

    /// <summary>Run 13 R3 (FLT-40): the signed outside reports with no copy on file (layouts with an outside_copy block).</summary>
    public const string PackOutsideCopies = "pack_outside_copies";

    /// <summary>Run 13 R4 (FLT-52, contract 8): one row per live vehicle of the declaring class within the caller's sites, the pack's board_columns.</summary>
    public const string PackFleetBoard = "pack_fleet_board";

    /// <summary>Run 13 R4 (FLT-51, contract 8): one row per disposed vehicle and record type (count, earliest review date, on hold, waiting).</summary>
    public const string PackFilesInRetention = "pack_files_in_retention";

    /// <summary>Run 14 R1 (REF-07, RC12): the refrigerant appliance register (completeness and the late rule), rows from the module (IPackRowSource).</summary>
    public const string PackRefrigerantAppliances = "pack_refrigerant_appliances";

    /// <summary>Run 14 R1 (REF-03, RC12): the open provisional clocks (the daily admin list), rows from the module (IPackRowSource).</summary>
    public const string PackProvisionalClocks = "pack_provisional_clocks";

    /// <summary>Run 14 R4 (REF-37, REF-41, REF-43, REF-47; spec R4 4.5): the exceedance board sources, rows from the refrigerant module (IPackRowSource).</summary>
    public const string PackClockBoard = "pack_clock_board";

    public const string PackRefrigerantExceedances = "pack_refrigerant_exceedances";

    public const string PackOriginalPeriodExceptions = "pack_original_period_exceptions";

    /// <summary>Run 14 R5 (REF-50-AC2, REF-55): the ALD advisory (information only) and the chronic-leaker results, rows from the refrigerant module (IPackRowSource).</summary>
    public const string PackAldAdvisory = "pack_ald_advisory";

    public const string PackChronicLeakers = "pack_chronic_leakers";

    /// <summary>Run 14 R6 (REF-61, spec 6.1): the open assignments saved with a qualification warning, rows from the identity module (IPackRowSource).</summary>
    public const string PackAssignmentWarnings = "pack_assignment_warnings";

    /// <summary>Run 14 R7 (REF-67, REF-68; spec R7 4.3): the appliance rates, the inspections due, the additions and the derived data-quality list, rows from the refrigerant module (IPackRowSource).</summary>
    public const string PackApplianceRates = "pack_appliance_rates";

    public const string PackInspectionsDue = "pack_inspections_due";

    public const string PackRefrigerantAdditions = "pack_refrigerant_additions";

    public const string PackDataQuality = "pack_data_quality";

    /// <summary>Run 13b R1 (HCF-09, 10, 11, 12; RC3): the code editions in force, the waivers, the life-safety assets without their flag and the emergency supply markings, rows from the Healthcare module (IPackRowSource).</summary>
    public const string PackCodesOnFile = "pack_code_editions";

    public const string PackWaivers = "pack_waivers";

    public const string PackLifeSafetyUnflagged = "pack_life_safety_unflagged";

    /// <summary>Run 13b R3 (HCF-32): the door exceptions of a pack (a pack row source).</summary>
    public const string PackDoorExceptions = "pack_door_exceptions";

    public const string PackEmergencySupply = "pack_emergency_supply";

    /// <summary>Run 13b R2 (HCF-26, HCF-28): the impairment board and history and the dismissed prompts, rows from the Healthcare module (IPackRowSource).</summary>
    public const string PackImpairmentBoard = "pack_hcf_impairment_board";

    public const string PackImpairmentHistory = "pack_hcf_impairment_history";

    public const string PackPromptDismissals = "pack_hcf_prompt_dismissals";

    /// <summary>Run 15 R3 (REC-40, spec 4.7): the signed pack records by signer, meaning and date (PackSignaturesSource, IPackRowSource).</summary>
    public const string PackSignatures = "pack_signatures";

    /// <summary>Run 15 R4 (REC-57, spec Pack D R4 4.8): the regulated_records report sources (RegulatedRecordsReportRows.cs, IPackRowSource).</summary>
    public const string PackAwaitingSignature = "pack_awaiting_signature";

    public const string PackSigners = "pack_signers";

    public const string PackFailedSignings = "pack_failed_signings";

    public const string PackCredentialEvents = "pack_credential_events";

    public const string PackAccessReviews = "pack_access_reviews";

    public const string PackVerificationRuns = "pack_verification_runs";

    public const string PackInspectionCopies = "pack_inspection_copies";

    public static readonly IReadOnlyList<string> Served =
        [Permits, PackReviewRegister, PackCertifications, PackPmCoverage, PackOutsideCopies, PackFleetBoard, PackFilesInRetention, PackRefrigerantAppliances, PackProvisionalClocks,
         PackClockBoard, PackRefrigerantExceedances, PackOriginalPeriodExceptions, PackAldAdvisory, PackChronicLeakers, PackAssignmentWarnings,
         PackApplianceRates, PackInspectionsDue, PackRefrigerantAdditions, PackDataQuality, PackCodesOnFile, PackWaivers, PackLifeSafetyUnflagged, PackEmergencySupply,
         PackImpairmentBoard, PackImpairmentHistory, PackPromptDismissals, PackDoorExceptions, PackSignatures, PackAwaitingSignature, PackSigners, PackFailedSignings,
         PackCredentialEvents, PackAccessReviews, PackVerificationRuns, PackInspectionCopies,
         PackFoodUnclassified, PackFoodPartWarnings, PackFoodPartApprovals,
         PackFoodReleaseSkips, PackFoodFacilityRepairs, PackFoodInstrumentsNoSchedule,
         PackFoodSanitationVsDue, PackFoodCorrectiveActions, PackFoodReviewTasks];

    /// <summary>Run 15 R8 (FDA-54; spec Pack D R8 3.6 reports 3 to 5; F1612): the Food R8 report sources, rows from the Food module.</summary>
    public const string PackFoodSanitationVsDue = "pack_food_sanitation_vs_due";

    public const string PackFoodCorrectiveActions = "pack_food_corrective_actions";

    public const string PackFoodReviewTasks = "pack_food_review_tasks";

    /// <summary>Run 15 R6 (FDA-14, FDA-21, FDA-24; spec Pack D R6 4.1, 4.5, 4.6; F1612): the Food R6 report sources, rows from the Food module.</summary>
    public const string PackFoodReleaseSkips = "pack_food_release_skips";

    public const string PackFoodFacilityRepairs = "pack_food_facility_repairs";

    public const string PackFoodInstrumentsNoSchedule = "pack_food_instruments_no_schedule";

    /// <summary>Run 15 R5 (FDA-05, FDA-08, FDA-10; spec Pack D R5 4.8; F1612): the Food report sources, rows from the Food module (IPackRowSource).</summary>
    public const string PackFoodUnclassified = "pack_food_unclassified";

    public const string PackFoodPartWarnings = "pack_food_part_warnings";

    public const string PackFoodPartApprovals = "pack_food_part_approvals";

    public static bool IsRegistered(string source) =>
        Served.Contains(source, StringComparer.Ordinal) || ReportDatasets.All.Any(d => string.Equals(d.Code, source, StringComparison.Ordinal));
}

/// <summary>
/// Run 14 R7 (REF-69; spec R7 7): manifest key import_templates, items {code (the template kind), label, help_text, starter, starter_label,
/// citation}: the help a pack gives one of its import templates (read by the template from the content version in force). Content-held: the
/// item shapes are checked here, nothing is written at load time.
/// </summary>
public sealed class ImportTemplatesPackHandler : IPackContentHandler
{
    public string Key => "import_templates";

    public int Order => 120;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => PackReportingItems.Check(fileName, path, value, "label");

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
