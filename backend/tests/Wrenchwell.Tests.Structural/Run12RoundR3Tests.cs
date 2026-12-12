using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R3 (QA, red first): structural checks of periodic inspection (SAF-25 to SAF-33; Functional Spec Safety R3 sections 2, 4, 7, 9;
/// Addendum S1, S11, S12, S13, S25, S36; forks F504, F509, F535, F541, F552; B_name_reconciliation 3.11 to 3.15). QA decisions (each lives
/// here once; the Developer honours them or raises them):
/// Z1. PEN07 extended (spec 4, F509): document_revision_approved, work_order_pinned and lockout_record_opened are keys of BOTH
///     ClockEventCodes.AuditEventOf and PmEventCodes.AuditEventOf, mapped to the same three-segment audit action.
/// Z2. RPT-15 left join (S11, F535) in the three places: ComplianceReports cmp_clock_breaches, ReportDatasets ds_clock_breaches and the
///     ClockBreachesCalculator. Between "FROM app.work_order_clock k" and its WHERE no join to app.work_order is an inner join, the query
///     reaches app.pack_record (the review-task subject label and site) and scopes the site with coalesce(..site_id..).
/// Z3. WOM-48 is not forked (S13, SAF-28-AC3): WorkOrderInspections.cs carries no "pack" (guard, green before the build, must stay green).
/// Z4. S12: the new R3 services (InspectionEligibilityService, InspectionCertificationService, InspectionEarlyWarningJob, DeviationService,
///     spec 4) exist in backend/src and none reads procedure_authorization (constant, table or entity).
/// Z5. Events (spec 7 after S41 / B 3.11-3.15 and F504: the deviation events fold into records.packentry.*, records.packlink.added): each
///     kept R3 event is a Contracts constant and a backticked row of docs/audit/event-catalog.md.
/// Z6. Shipped structure (spec 2 "pack data shipped by this round", F552): the Safety content folder carries the lockout_inspection and
///     procedure_inspection_marker layouts (lockout_inspection lock_on_signing, its record type regulated with retention keep anchored at
///     pack_record.closed), the clock template safety.proc_inspection (regulated, hard_max_months 12, extension_max_count 0, warn_lead_days
///     [60, 30, 7], a citation and an effective date), the three review task templates (safety.proc_inspection_first and
///     safety.proc_inspection_use with renews_on_complete true on the first), the lockout_inspection slot rules (1 group review with
///     allow_after_lock true; 2 single certify with excluded_sets procedure_user and performer and allow_override false), the inspector
///     qualification requirement (check_at signing, mode block), the four tiles (safety.inspections_overdue, safety.inspections_due_soon,
///     safety.open_deviations, safety.reviews_pending), the RPT-16 report definition named "Lockout inspection certificates" with source
///     pack_review_register, and the three notification types (codes ending inspection_due, inspection_overdue, no_eligible_inspector;
///     B-19 plain style or the spec's safety. prefix).
/// </summary>
public sealed class Run12RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- Z1 PEN07 extended

    public static TheoryData<string> NewCodes => new() { "document_revision_approved", "work_order_pinned", "lockout_record_opened" };

    [Theory] // spec 9 / F509: the three codes are in both allow-lists with one audit action each
    [MemberData(nameof(NewCodes))]
    public void Z1_GivenNewClockCode_WhenBothDictionariesRead_ThenSameAction(string code)
    {
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue(code, out var clock), $"ClockEventCodes.AuditEventOf has {code}");
        Assert.True(PmEventCodes.AuditEventOf.TryGetValue(code, out var pm), $"PmEventCodes.AuditEventOf has {code}");
        Assert.Equal(pm, clock);
        Assert.Matches(@"^[a-z_]+\.[a-z_]+\.[a-z_]+$", pm!);
    }

    // ------------------------------------------------------------------------------------------- Z2 RPT-15 left join

    public static TheoryData<string, string> ClockBreachPlaces => new()
    {
        { Path.Combine("Wrenchwell.Modules.Reporting", "ComplianceReports.cs"), "[ClockBreaches] = new(" },
        { Path.Combine("Wrenchwell.Modules.Reporting", "ReportDatasets.cs"), "new(ClockBreaches," },
        { Path.Combine("Wrenchwell.Modules.Reporting", "Calculators", "DataQualityComplianceKpis.cs"), "class ClockBreachesCalculator" },
    };

    /// <summary>The main FROM of the breach query (alias k; not the work_order_clock_extension subquery).</summary>
    private static readonly Regex ClockFrom = new(@"FROM\s+app\.work_order_clock\s+k\b");

    private static string QueryOf(string file, string anchor)
    {
        var text = File.ReadAllText(Path.Combine(Src, file));
        var at = text.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{file} still defines the clock breach query ({anchor})");
        var fm = ClockFrom.Match(text, at);
        var from = fm.Success ? fm.Index : -1;
        Assert.True(from > at && from - at < 4000, $"{file}: the clock breach query reads FROM app.work_order_clock after {anchor}");
        var where = text.IndexOf("WHERE", from, StringComparison.Ordinal);
        Assert.True(where > from, $"{file}: the clock breach query has a WHERE");
        return text[at..(where + 400 < text.Length ? where + 400 : text.Length)];
    }

    [Theory] // SAF-33-AC2 / S11 / F535: no INNER JOIN app.work_order in cmp_clock_breaches (all three places), pack_record reached, site coalesced
    [MemberData(nameof(ClockBreachPlaces))]
    public void Z2_GivenClockBreachQuery_WhenScanned_ThenLeftJoinWithSiteCoalesce(string file, string anchor)
    {
        var q = QueryOf(file, anchor);
        var fromAt = ClockFrom.Match(q).Index;
        var joins = q[fromAt..q.IndexOf("WHERE", fromAt, StringComparison.Ordinal)];
        var inner = Regex.Matches(joins, @"(?<!LEFT\s+(OUTER\s+)?)\b(INNER\s+)?JOIN\s+app\.work_order\b(?!_)", RegexOptions.IgnoreCase);
        Assert.True(inner.Count == 0, $"{file}: cmp_clock_breaches joins app.work_order with an inner join: {string.Join(" | ", inner.Select(m => m.Value))}");
        Assert.Matches(new Regex(@"LEFT\s+JOIN\s+app\.work_order\b(?!_)", RegexOptions.IgnoreCase), joins);
        Assert.Contains("app.pack_record", q, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"coalesce\(\s*\w+\.site_id\s*,\s*\w+\.site_id\s*\)", RegexOptions.IgnoreCase), q);
    }

    // ------------------------------------------------------------------------------------------- Z3 WOM-48 not forked

    [Fact] // SAF-28-AC3 / S13: no pack reference in WorkOrderInspections.cs (guard)
    public void Z3_GivenWorkOrderInspections_WhenScanned_ThenNoPackReference()
    {
        var text = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work", "WorkOrderInspections.cs")));
        Assert.DoesNotContain("pack", text, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------- Z4 S12 the old store

    public static TheoryData<string> NewServices => new() { "InspectionEligibilityService", "InspectionCertificationService", "InspectionEarlyWarningJob", "DeviationService" };

    [Theory] // spec 4 / S12: the R3 services exist and none reads procedure_authorization
    [MemberData(nameof(NewServices))]
    public void Z4_GivenR3Service_WhenScanned_ThenExistsAndNoProcedureAuthorization(string name)
    {
        var decl = new Regex($@"\bclass\s+{name}\b");
        var files = Files(Src, "*.cs").Where(f => decl.IsMatch(File.ReadAllText(f))).ToList();
        Assert.True(files.Count >= 1, $"the R3 service {name} is declared in backend/src (spec 4)");
        foreach (var f in files)
        {
            var text = StripComments(File.ReadAllText(f));
            Assert.False(Regex.IsMatch(text, @"procedure_authorization|ProcedureAuthorization"), $"{Path.GetRelativePath(Src, f)} reads the old procedure_authorization store (S12)");
        }
    }

    // ------------------------------------------------------------------------------------------- Z5 events

    public static readonly string[] Events =
    [
        "records.inspectionclock.started", "records.inspectionclock.use_triggered", "records.inspectionclock.renewed", "records.inspectionmarker.activated",
        "records.inspectionmarker.ended", "records.inspection.no_eligible_inspector", "records.inspection.certified", "records.inspection.certificate_printed",
        "records.inspection.reviewed", "records.inspection.inspector_refused",
    ];

    private static string ContractsText() =>
        string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d).EndsWith(".Contracts", StringComparison.Ordinal) || Path.GetFileName(d) == "Wrenchwell.SharedKernel")
            .SelectMany(d => Files(d, "*.cs")).Select(f => StripComments(File.ReadAllText(f))));

    [Fact] // spec 7 / Z5: each kept R3 event (10) is a Contracts constant and a backticked catalog row
    public void Z5_GivenR3Events_WhenScanned_ThenConstantsAndCatalogRows()
    {
        var contracts = ContractsText();
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var missing = new List<string>();
        foreach (var e in Events)
        {
            if (!Regex.IsMatch(contracts, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(e)}""")) missing.Add(e + " (no Contracts constant)");
            if (!catalog.Contains($"`{e}`", StringComparison.Ordinal)) missing.Add(e + " (no event-catalog row)");
        }

        Assert.True(missing.Count == 0, "R3 events: " + string.Join(", ", missing));
    }

    [Fact] // F504 / B-6: the deviation events fold into the generic entry and link events; the spec's kind-specific names are not added
    public void Z5_GivenDeviationEvents_WhenScanned_ThenFoldedIntoGenericEvents()
    {
        var contracts = ContractsText();
        foreach (var e in new[] { "records.inspection.deviation_recorded", "records.inspection.deviation_followup_created", "records.inspection.deviation_resolved" })
            Assert.False(Regex.IsMatch(contracts, $@"""{Regex.Escape(e)}"""), $"{e} is folded into records.packentry.* / records.packlink.added (F504), not a new constant");
    }

    // ------------------------------------------------------------------------------------------- Z6 shipped structure

    private static List<JsonElement> ShippedItems(string key)
    {
        var folder = Path.Combine(Src, "Wrenchwell.Packs.Content", "safety");
        var items = new List<JsonElement>();
        foreach (var f in Directory.EnumerateFiles(folder, "*.pack.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
            if (doc.RootElement.TryGetProperty("content", out var c) && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
                items.AddRange(a.EnumerateArray().Select(x => x.Clone()));
        }

        return items;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

    [Fact] // spec 2: lockout_inspection (regulated, lock on signing, keep from pack_record.closed) and procedure_inspection_marker (not regulated, keep from created)
    public void Z6_GivenShippedContent_WhenRead_ThenInspectionTypesAndLayouts()
    {
        var types = ShippedItems("record_types");
        var insp = types.SingleOrDefault(t => Str(t, "code") == "lockout_inspection");
        var marker = types.SingleOrDefault(t => Str(t, "code") == "procedure_inspection_marker");
        Assert.True(insp.ValueKind == JsonValueKind.Object, "record type lockout_inspection is shipped");
        Assert.True(marker.ValueKind == JsonValueKind.Object, "record type procedure_inspection_marker is shipped");
        Assert.True(True(insp, "regulated"), "lockout_inspection is regulated");
        Assert.False(True(marker, "regulated"), "procedure_inspection_marker is not regulated");
        Assert.Contains("pack_record.closed", insp.GetProperty("retention").GetRawText(), StringComparison.Ordinal);
        Assert.Contains("pack_record.created", marker.GetProperty("retention").GetRawText(), StringComparison.Ordinal);

        var layouts = ShippedItems("record_layouts");
        var il = layouts.Where(l => Str(l, "record_type_code") == "lockout_inspection").ToList();
        Assert.True(il.Count >= 1 && il.All(l => True(l, "lock_on_signing")), "the lockout_inspection layout locks on signing (S5f)");
        var fields = il[^1].GetProperty("fields").EnumerateArray().Select(f => Str(f, "code")).ToHashSet();
        foreach (var c in new[] { "procedure", "occurred_at", "performed_by", "method", "method_note", "deviations_found", "result", "uses_tagout", "full_protection_prompt",
                     "tag_topic_a", "tag_topic_b", "tag_topic_c", "tag_topic_d", "tag_topic_e", "tag_topic_f", "full_protection_doc" })
            Assert.True(fields.Contains(c), $"lockout_inspection layout field {c} (spec 2)");
        var kinds = il[^1].GetProperty("entry_kinds").EnumerateArray().ToList();
        var dev = kinds.SingleOrDefault(k => Str(k, "code") == "deviation");
        Assert.True(dev.ValueKind == JsonValueKind.Object && True(dev, "post_lock"), "entry kind deviation is shipped and post_lock (S5c, SAF-31)");
        Assert.Contains(layouts, l => Str(l, "record_type_code") == "procedure_inspection_marker");
    }

    [Fact] // spec 2 / SAF-25: clock template safety.proc_inspection, regulated with its 12-month hard maximum
    public void Z6_GivenShippedContent_WhenRead_ThenRegulatedClockTemplate()
    {
        var c = ShippedItems("clock_templates").SingleOrDefault(t => Str(t, "code") == "safety.proc_inspection");
        Assert.True(c.ValueKind == JsonValueKind.Object, "clock template safety.proc_inspection is shipped");
        Assert.True(True(c, "regulated"), "regulated");
        Assert.Equal(12, Int(c, "hard_max_months"));
        Assert.Equal(0, Int(c, "extension_max_count"));
        Assert.Equal([60, 30, 7], c.GetProperty("warn_lead_days").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        Assert.False(string.IsNullOrWhiteSpace(Str(c, "citation")), "a citation");
        Assert.False(string.IsNullOrWhiteSpace(Str(c, "effective_from")), "an effective date");
    }

    [Fact] // spec 2 / SAF-25, 26, 31: the three review task templates on the clock, the first renewing on completion
    public void Z6_GivenShippedContent_WhenRead_ThenReviewTaskTemplates()
    {
        var t = ShippedItems("review_task_templates");
        foreach (var code in new[] { "safety.proc_inspection_first", "safety.proc_inspection_use", "safety.deviation_retraining" })
            Assert.True(t.Any(x => Str(x, "code") == code), $"review task template {code} is shipped");
        var first = t.Single(x => Str(x, "code") == "safety.proc_inspection_first");
        Assert.True(True(first, "renews_on_complete"), "the first-inspection template renews on completion (successor clock)");
        Assert.Equal("safety.proc_inspection", Str(first, "clock_template_code"));
        Assert.Equal("document_revision_approved", Str(first, "create_on_event_code"));
        Assert.Equal("safety.proc_inspection", Str(t.Single(x => Str(x, "code") == "safety.proc_inspection_use"), "clock_template_code"));
    }

    [Fact] // spec 2 / SAF-27, 29, 32, S36: the lockout_inspection slots and the inspector requirement
    public void Z6_GivenShippedContent_WhenRead_ThenSlotsAndInspectorRequirement()
    {
        var slots = ShippedItems("signature_slot_rules").Where(s => Str(s, "record_type") == "lockout_inspection").ToList();
        var s1 = slots.SingleOrDefault(s => Int(s, "slot_no") == 1);
        var s2 = slots.SingleOrDefault(s => Int(s, "slot_no") == 2);
        Assert.True(s1.ValueKind == JsonValueKind.Object && Str(s1, "signer_mode") == "group" && True(s1, "allow_after_lock"), "slot 1 is a group review slot with allow_after_lock (S36)");
        Assert.True(s2.ValueKind == JsonValueKind.Object && Str(s2, "signer_mode") == "single", "slot 2 is the single certify slot");
        Assert.Contains("procedure_user", Strings(s2, "excluded_sets"));
        Assert.Contains("performer", Strings(s2, "excluded_sets"));
        Assert.False(True(s2, "allow_override"), "slot 2 has no override (SFD1)");
        Assert.Contains(ShippedItems("signature_slot_rules"), s => Str(s, "record_type") == "procedure_inspection_marker" && Int(s, "slot_no") == 1);

        var req = ShippedItems("qualification_requirements").Where(q => Str(q, "subject_kind") == "record_type" && Str(q, "subject_ref") == "lockout_inspection").ToList();
        Assert.True(req.Count == 1, "one inspector qualification requirement on lockout_inspection");
        Assert.Equal("block", Str(req[0], "mode"));
        Assert.Contains("signing", Strings(req[0], "check_at"));
        Assert.Equal("authorized", Str(req[0], "role_code"));
    }

    [Fact] // spec 2 / SAF-33, F541: four tiles, RPT-16 over pack_review_register, three notification types
    public void Z6_GivenShippedContent_WhenRead_ThenTilesReportAndNotifications()
    {
        var tiles = ShippedItems("dashboard_tiles").Select(t => Str(t, "code")).ToHashSet();
        foreach (var code in new[] { "safety.inspections_overdue", "safety.inspections_due_soon", "safety.open_deviations", "safety.reviews_pending" })
            Assert.True(tiles.Contains(code), $"tile {code} is registered");
        var rpt = ShippedItems("report_definitions").SingleOrDefault(r => Str(r, "name") == "Lockout inspection certificates");
        Assert.True(rpt.ValueKind == JsonValueKind.Object, "RPT-16 \"Lockout inspection certificates\" is shipped");
        Assert.Equal("pack_review_register", Str(rpt, "source"));
        var types = ShippedItems("notification_types").Select(n => Str(n, "code") ?? string.Empty).ToList();
        foreach (var n in new[] { "inspection_due", "inspection_overdue", "no_eligible_inspector" })
            Assert.True(types.Any(t => t == n || t == "safety." + n), $"notification type {n} is shipped");
    }
}
