using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R5 (QA22, red first): structural checks of the per-job lockout record (SAF-37 to SAF-44; Functional Spec Safety R5 sections 2, 4, 6, 7,
/// 9 "Structural"; Addendum S5c, S16, S39, S41; forks F504/B-6, F514, F532, F552; B-3, B-31; D_R2R6_regrounding topic 5). QA decisions (each
/// lives here once; the Developer honours them or raises them):
/// Y1. D4 / SAF-44-AC6 (guard, green before the build and must stay green): CloseoutService.cs, the other Closeout*.cs files,
///     WorkOrderCloseoutSupport.cs, WorkOrderService.cs (the work order state code) and Work.Contracts/WorkOrderStateTable.cs carry no "lockout"
///     (any case) outside comments.
/// Y2. S39: PackRecordService.cs evaluates close requirements (close_requires / PackCloseRequirements) and stays generic (no "lockout" in the
///     file).
/// Y3. S39 / F532: EscalationService.RecordAreas maps "pack_record" (area pack_records) and the escalation file consults IRecordVisibility.
/// Y4. Spec 4: OrganizationJobs.cs runs OpenLockoutJobs and LockoutShiftJobs, one line each.
/// Y5. F504 / B-6: no records.lockoutentry.* string anywhere (source or event catalog); the two job events (LockoutEvents) are backticked rows of
///     docs/audit/event-catalog.md and string constants of a *.Contracts project; records.lockoutrecord.opened / records.procedureexchange.opened
///     are not added (the create is records.packrecord.created of the type, R3 F509 / F739m).
/// Y6. S5c / B-31: no migration attaches tg_work_order_child_sealed to app.pack_record_entry (guard).
/// Y7. Shipped content (spec 2.3, 2.4; S1, S22, S26; F552 structure only) in Wrenchwell.Packs.Content/safety/*.pack.json:
///     record_types lockout_record (regulated, status_list open / closed closing, retention given) and procedure_exchange (regulated, open /
///     acknowledged closing); record_layouts: lockout_record fields group_mode bool, work_description text max 300, no_procedure_reason text
///     max 500; entry_kinds device (applied -> removed | removed_by_other, both closing without transitions), step (done, skipped, open; open ->
///     done), notification (recorded), participant (active -> left), responsible (current -> transferred), handover_ack (recorded),
///     removal_exception (recorded); close_requires data with an all_in_status device requirement (removed, removed_by_other); procedure_exchange
///     fields exchange_kind choice [lockout, confined_space], contractor_company, contractor_contact, employer_informed_contractor bool,
///     contractor_informed_employer bool, exchange_date date, procedures_covered text; close_requires slots_signed [1, 2]; neither layout locks
///     on signing (the record seals on its closing status, B-31). signature_slot_rules: lockout_record 1 single, 2 group, 3 group, all required
///     false; procedure_exchange 1 single and 2 single, both required. notification_types lockout_open_at_completion, lockout_no_responsible,
///     lockout_removed_by_other (plain or safety.-prefixed, I9 of R3). review_task_templates lockout_removed_by_other_review (subject_kinds
///     pack_record, assignee_role_template safety_coordinator) and a use template listening to lockout_record_opened on clock template
///     safety.proc_inspection (F739m). The energy_control_procedure header's newest layout carries removal_exception_defined (bool).
/// Y8. F514: the lazy safety route tree carries lockout/:id, lockout/skipped and lockout/exchange (no records/lockout route anywhere).
/// </summary>
public sealed class Run12RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- Y1 D4

    public static TheoryData<string> WorkOrderStateFiles()
    {
        var work = Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Work");
        var data = new TheoryData<string>();
        foreach (var f in Directory.EnumerateFiles(work, "Closeout*.cs")) data.Add(Path.GetRelativePath(Path.Combine(RepoPaths.Backend, "src"), f));
        data.Add(Path.Combine("Wrenchwell.Modules.Work", "WorkOrderCloseoutSupport.cs"));
        data.Add(Path.Combine("Wrenchwell.Modules.Work", "WorkOrderService.cs"));
        data.Add(Path.Combine("Wrenchwell.Modules.Work.Contracts", "WorkOrderStateTable.cs"));
        return data;
    }

    [Theory] // SAF-44-AC6 / D4 (guard): closeout and the work order state code never reference lockout records, the sweep or the open list
    [MemberData(nameof(WorkOrderStateFiles))]
    public void Y1_GivenCloseoutOrStateCode_WhenScanned_ThenNoLockoutReference(string file)
    {
        var path = Path.Combine(Src, file);
        Assert.True(File.Exists(path), $"{file} exists");
        var code = StripComments(File.ReadAllText(path));
        Assert.DoesNotMatch(new Regex("lockout", RegexOptions.IgnoreCase), code);
    }

    // ------------------------------------------------------------------------------------------- Y2 generic close_requires

    [Fact] // S39: ChangeStatusAsync evaluates the layout's close_requires (data driven) and PackRecordService has no lockout branch
    public void Y2_GivenPackRecordService_WhenScanned_ThenGenericCloseRequires()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention", "PackRecordService.cs")));
        var at = code.IndexOf("Task<PackRecordView> ChangeStatusAsync", StringComparison.Ordinal);
        Assert.True(at >= 0, "PackRecordService.ChangeStatusAsync exists");
        var next = code.IndexOf("\n    public ", at + 10, StringComparison.Ordinal);
        var body = code[at..(next > at ? next : code.Length)];
        Assert.Matches(new Regex("close_?requires|CloseRequire", RegexOptions.IgnoreCase), body);
        Assert.DoesNotMatch(new Regex("lockout", RegexOptions.IgnoreCase), code);
    }

    // ------------------------------------------------------------------------------------------- Y3 escalation area

    [Fact] // S39 / F532: pack_record is an escalation record area (pack_records) and the escalation checks record visibility before revealing
    public void Y3_GivenEscalationService_WhenScanned_ThenPackRecordAreaWithVisibility()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Notifications", "TemplateAndEscalationServices.cs")));
        Assert.Matches(new Regex(@"\[""pack_record""\]\s*=\s*Areas\.PackRecords"), code);
        Assert.Contains("IRecordVisibility", code, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y4 Worker lines

    [Theory] // spec 4: each sweep is one line of OrganizationJobs.cs
    [InlineData("OpenLockoutJobs")]
    [InlineData("LockoutShiftJobs")]
    public void Y4_GivenOrganizationJobs_WhenScanned_ThenOneLinePerLockoutSweep(string job)
    {
        var code = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs")));
        Assert.Single(Regex.Matches(code, $@"\b{job}\.RunInScopeAsync\(scopes, org, ct\)"));
    }

    // ------------------------------------------------------------------------------------------- Y5 events

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    [Fact] // F504 / B-6: the ten records.lockoutentry.* events are folded into records.packentry.*: the string appears nowhere
    public void Y5_GivenSourceAndCatalog_WhenScanned_ThenNoLockoutEntryEvents()
    {
        foreach (var f in Files(Src, "*.cs"))
            Assert.DoesNotContain("records.lockoutentry.", StripComments(File.ReadAllText(f)), StringComparison.Ordinal);
        Assert.DoesNotContain("records.lockoutentry.", Catalog, StringComparison.Ordinal);
    }

    [Theory] // spec 7 / F504: the kept job events are Contracts constants and backticked catalog rows
    [InlineData("records.lockoutrecord.open_at_completion")]
    [InlineData("records.lockoutrecord.shift_end_alerted")]
    public void Y5_GivenJobEvent_WhenScanned_ThenConstantAndCatalogRow(string action)
    {
        var contracts = string.Join("\n", Files(Src, "*.cs").Where(f => f.Contains(".Contracts", StringComparison.Ordinal)).Select(File.ReadAllText));
        Assert.Contains($"\"{action}\"", contracts, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\|\s*`" + Regex.Escape(action) + @"`\s*\|"), Catalog);
    }

    [Theory] // F509 / F739m: the create is records.packrecord.created of the type; no separate opened events are added
    [InlineData("records.lockoutrecord.opened")]
    [InlineData("records.procedureexchange.opened")]
    public void Y5_GivenCreateEvent_WhenScanned_ThenNotAdded(string action)
    {
        foreach (var f in Files(Src, "*.cs"))
            Assert.DoesNotContain($"\"{action}\"", File.ReadAllText(f), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y6 no work order child seal

    [Fact] // S5c / B-31 (guard): the entry table never takes the work order child seal (removal after the order is Closed, SAF-44-AC2)
    public void Y6_GivenMigrations_WhenScanned_ThenEntryTableHasNoChildSeal()
    {
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "*.sql"))
        {
            var sql = File.ReadAllText(f);
            Assert.DoesNotMatch(new Regex(@"ON\s+app\.pack_record_entry\b[^;]*tg_work_order_child_sealed", RegexOptions.IgnoreCase | RegexOptions.Singleline), sql);
        }
    }

    // ------------------------------------------------------------------------------------------- Y7 shipped content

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

    private static JsonElement[] Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];

    /// <summary>The newest layout (highest layout_version) of the record type.</summary>
    private static JsonElement Layout(string type)
    {
        var all = ShippedItems("record_layouts").Where(l => Str(l, "record_type_code") == type).OrderBy(l => Int(l, "layout_version") ?? 0).ToList();
        Assert.True(all.Count >= 1, $"a record layout for {type} is shipped (spec 2.3)");
        return all[^1];
    }

    private static JsonElement Field(JsonElement layout, string code)
    {
        var f = Array(layout, "fields").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(f.ValueKind == JsonValueKind.Object, $"layout field {code} is shipped");
        return f;
    }

    private static JsonElement Kind(JsonElement layout, string code)
    {
        var k = Array(layout, "entry_kinds").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(k.ValueKind == JsonValueKind.Object, $"entry kind {code} is shipped (spec 2.2)");
        return k;
    }

    /// <summary>The status of an entry kind and its transitions (asserting the status is listed).</summary>
    private static (bool Closing, string[] Transitions) Status(JsonElement kind, string code)
    {
        var s = Array(kind, "statuses").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(s.ValueKind == JsonValueKind.Object, $"entry kind {Str(kind, "code")} lists status {code}");
        return (True(s, "closing"), Strings(s, "transitions"));
    }

    [Theory] // spec 2.3: the two record types are regulated with their statuses
    [InlineData("lockout_record", "open", "closed")]
    [InlineData("procedure_exchange", "open", "acknowledged")]
    public void Y7_GivenShippedContent_WhenRead_ThenRecordType(string code, string open, string closing)
    {
        var t = ShippedItems("record_types").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(t.ValueKind == JsonValueKind.Object, $"record type {code} is shipped");
        Assert.True(True(t, "regulated"), $"{code} is regulated");
        var statuses = Array(t, "status_list");
        Assert.Contains(statuses, s => Str(s, "code") == open && !True(s, "closing"));
        Assert.Contains(statuses, s => Str(s, "code") == closing && True(s, "closing"));
        Assert.True(t.TryGetProperty("retention", out _), $"{code} names its retention (SAF-68 default; none stated)");
        Assert.False(True(Layout(code), "lock_on_signing"), $"{code} seals on its closing status, it does not lock on signing (B-31)");
    }

    [Fact] // spec 2.3: lockout_record fields set at create
    public void Y7_GivenLockoutLayout_WhenRead_ThenCreateFields()
    {
        var l = Layout("lockout_record");
        Assert.Equal("bool", Str(Field(l, "group_mode"), "kind"));
        var desc = Field(l, "work_description");
        Assert.Equal("text", Str(desc, "kind"));
        Assert.Equal(300, Int(desc, "max_length"));
        var reason = Field(l, "no_procedure_reason");
        Assert.Equal("text", Str(reason, "kind"));
        Assert.Equal(500, Int(reason, "max_length"));
    }

    [Fact] // spec 2.2 / F504: the entry kinds and their forward-only statuses are layout data
    public void Y7_GivenLockoutLayout_WhenRead_ThenEntryKindsAndTransitions()
    {
        var l = Layout("lockout_record");
        var device = Kind(l, "device");
        var applied = Status(device, "applied");
        Assert.False(applied.Closing);
        Assert.Equal(["removed", "removed_by_other"], applied.Transitions.Order(StringComparer.Ordinal));
        foreach (var end in new[] { "removed", "removed_by_other" })
        {
            var s = Status(device, end);
            Assert.True(s.Closing && s.Transitions.Length == 0, $"device {end} is final (forward only)");
        }

        var step = Kind(l, "step");
        Assert.Contains("done", Status(step, "open").Transitions);
        _ = Status(step, "done");
        _ = Status(step, "skipped");
        Assert.Equal(["left"], Status(Kind(l, "participant"), "active").Transitions);
        Assert.Equal(["transferred"], Status(Kind(l, "responsible"), "current").Transitions);
        _ = Status(Kind(l, "notification"), "recorded");
        _ = Status(Kind(l, "handover_ack"), "recorded");
        _ = Status(Kind(l, "removal_exception"), "recorded");
    }

    [Fact] // S39: close_requires is layout data; the device requirement lists removed and removed_by_other
    public void Y7_GivenLockoutLayout_WhenRead_ThenCloseRequiresData()
    {
        var reqs = Array(Layout("lockout_record"), "close_requires");
        Assert.NotEmpty(reqs);
        Assert.Contains(reqs, r => Str(r, "kind") == "all_in_status" && Str(r, "entry_kind") == "device"
                                   && Strings(r, "statuses").Order(StringComparer.Ordinal).SequenceEqual(["removed", "removed_by_other"]));
        Assert.Contains(reqs, r => Str(r, "entry_kind") == "step");
    }

    [Fact] // spec 2.3 / SAF-43: procedure_exchange fields and slots_signed [1, 2]
    public void Y7_GivenExchangeLayout_WhenRead_ThenFieldsAndCloseRequires()
    {
        var l = Layout("procedure_exchange");
        Assert.Equal(["confined_space", "lockout"], Strings(Field(l, "exchange_kind"), "choices").Order(StringComparer.Ordinal));
        _ = Field(l, "contractor_company");
        _ = Field(l, "contractor_contact");
        Assert.Equal("bool", Str(Field(l, "employer_informed_contractor"), "kind"));
        Assert.Equal("bool", Str(Field(l, "contractor_informed_employer"), "kind"));
        Assert.Equal("date", Str(Field(l, "exchange_date"), "kind"));
        Assert.Equal("text", Str(Field(l, "procedures_covered"), "kind"));
        var reqs = Array(l, "close_requires");
        Assert.Contains(reqs, r => Str(r, "kind") == "slots_signed" && Array(r, "slots").Select(x => x.GetInt32()).SequenceEqual([1, 2]));
    }

    [Fact] // spec 2.3 / SAF-41, SAF-43: the slot rules
    public void Y7_GivenShippedContent_WhenRead_ThenSlotRules()
    {
        var rules = ShippedItems("signature_slot_rules");
        JsonElement Slot(string type, int n)
        {
            var r = rules.SingleOrDefault(x => Str(x, "record_type") == type && Int(x, "slot_no") == n);
            Assert.True(r.ValueKind == JsonValueKind.Object, $"slot {n} of {type} is shipped");
            return r;
        }

        Assert.Equal("single", Str(Slot("lockout_record", 1), "signer_mode"));
        Assert.Equal("group", Str(Slot("lockout_record", 2), "signer_mode"));
        Assert.Equal("group", Str(Slot("lockout_record", 3), "signer_mode"));
        foreach (var n in new[] { 1, 2, 3 }) Assert.False(True(Slot("lockout_record", n), "required"), $"lockout_record slot {n} is not required");
        foreach (var n in new[] { 1, 2 })
        {
            Assert.Equal("single", Str(Slot("procedure_exchange", n), "signer_mode"));
            Assert.True(True(Slot("procedure_exchange", n), "required"), $"procedure_exchange slot {n} is required");
        }
    }

    [Theory] // spec 2.4 / S26: the three notification types
    [InlineData("lockout_open_at_completion")]
    [InlineData("lockout_no_responsible")]
    [InlineData("lockout_removed_by_other")]
    public void Y7_GivenShippedContent_WhenRead_ThenNotificationType(string code) =>
        Assert.Contains(ShippedItems("notification_types"), t => Str(t, "code") == code || Str(t, "code") == "safety." + code);

    [Fact] // spec 2.4: the review task template of removal by another person (Safety Coordinator) and the R3 use listener for lockout_record_opened (F739m)
    public void Y7_GivenShippedContent_WhenRead_ThenReviewTemplates()
    {
        var templates = ShippedItems("review_task_templates");
        var review = templates.SingleOrDefault(t => Str(t, "code") == "lockout_removed_by_other_review");
        Assert.True(review.ValueKind == JsonValueKind.Object, "review task template lockout_removed_by_other_review is shipped");
        Assert.Contains("pack_record", Strings(review, "subject_kinds"));
        Assert.Equal("safety_coordinator", Str(review, "assignee_role_template"));
        Assert.Contains(templates, t => Str(t, "create_on_event_code") == "lockout_record_opened" && Str(t, "clock_template_code") == "safety.proc_inspection");
    }

    [Fact] // S16 / SAF-40: the procedure header's newest layout carries removal_exception_defined (bool, structure only)
    public void Y7_GivenProcedureHeader_WhenRead_ThenRemovalExceptionFlag() =>
        Assert.Equal("bool", Str(Field(Layout("energy_control_procedure"), "removal_exception_defined"), "kind"));

    // ------------------------------------------------------------------------------------------- Y8 routes

    [Fact] // F514: the lockout screens live under the lazy safety tree (detail, skipped steps, procedure exchange); no records/lockout route
    public void Y8_GivenFrontendRoutes_WhenScanned_ThenLockoutUnderSafety()
    {
        var app = Path.Combine(RepoRoot, "frontend", "src", "app");
        var routes = File.ReadAllText(Path.Combine(app, "features", "safety", "safety.routes.ts"));
        foreach (var p in new[] { "lockout/:id", "lockout/skipped", "lockout/exchange" })
            Assert.Matches(new Regex(@"path\s*:\s*'" + Regex.Escape(p) + "'"), routes);
        foreach (var f in Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories))
            Assert.DoesNotContain("records/lockout", File.ReadAllText(f), StringComparison.Ordinal);
    }
}
