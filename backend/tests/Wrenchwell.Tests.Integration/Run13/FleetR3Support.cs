using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3 QA helpers (Pack B Fleet, maintenance program, retention and periodic inspection: FLT-18 to FLT-22, FLT-35 to FLT-42; Functional
/// Spec Fleet R3 v1; Addendum FL6, FL7, FL15 to FL19, FL36; build contract r3_contract.md items 1 to 13, which win over the entries and the
/// spec), written red first before the round exists: every new route is JSON over HTTP, every new column or table is SQL text, so the classes
/// compile against today's code. Builds on F13 (FleetR1Support.cs) and F2 (FleetR2Support.cs). Synthetic data only. QA seams (each lives here
/// once; the Developer builds to them or raises them at Gate 4):
/// P1. Time: scenario year Y (R5.Y). The entries' 2027 is Y, 2028 is Y+1, 2029 is Y+2 (F13.At / D / Date with yearOffset). The shipped content is
///     in force from 15 January of the content file's year, so a world is never switched on before 16 January of Y. Dates the database clock
///     checks (disposal) are set by set-up SQL only (never asserted). The PM sweep and the reminder job run through R4Pm.SweepAsync and
///     R3Pm.RemindAsync at the scenario instant.
/// P2. Content (contract items 1, 6, 7, 11): fleet.pack.json content 1.0.3 (effectiveFrom unchanged) carries record types
///     periodic_inspection_report, bus_exit_test and state_program_inspection with their layouts v1 (field codes as the entries; the component
///     entry kind "component" {component_key, component_label, result pass|fail, note}, min_at_certify 1, empty_allowed, zero template items),
///     the slot rules (report slot 1 certified when own, slot 2 recorded when outside; bus test slot 1 performed), two pm_definitions (the
///     periodic inspection on class vehicle and the bus test on the flag fleet_bus, F1214) whose PM rows are found by their completion_sources
///     (app.pm_schedule.completion_sources jsonb names the record type), the custom field "nature" (manifest key custom_fields, label Nature),
///     the retention policies, the two ruleSets, the two report definitions (titles "Schedule completeness" and "Outside inspection copy
///     missing") and the notification type fleet_return_with_overdue (F1220 snake_case; the spec's fleet.return_with_overdue is superseded).
/// P3. People: Luis Ortega (inspector) holds assets.view and pack_records view, create, edit, sign at Depot North and the fleet_periodic_inspector
///     template there. Dana Whitfield is administrator A. A planner holds scheduling view, edit and assets.view at Depot North.
/// P4. Reports (spec 5): POST /pack-records {recordTypeCode, siteId, assetId, title, fields} (X-Client-Operation-Id); components are entries
///     POST /pack-records/{id}/entries {entryKind component, fields {component_key, component_label, result}}; the inspector signs slot 1 through
///     POST /pack-records/{id}/signatures (R3Sig, the slot route as built); the recorder of an outside report signs slot 2. A missing item at
///     signing is 422 required_fields_missing naming the field (contract 3; the entries' certify_incomplete is superseded); "component" is named
///     when no component entry exists. A second signature of the same slot is 409 (slot_already_completed per the entry, or the existing
///     signature_already_signed: both accepted, raised at Gate 4); a person who is not the slot signer is 409 not_slot_signer.
/// P5. PM state is database truth: app.pm_instance (last_completion_local_date, next_due_local_date, hard_max_due_local_date, state) of the
///     vehicle's instance of the PM; the instance is created by the PM sweep (R4Pm.SweepAsync). The tracker instance is app.inspection_instance
///     of that PM instance.
/// P6. Retention (contract 4, 5): one slot stamp per (record, clock_slot) in rules.retention_anchor_stamp (the spec's default table: the Run 9
///     rules.retention_stamp is unique per record and cannot hold two slots); the pass is POST /records/eligibility/run (R2Pack.PassAsync). The
///     read of one work order is GET /work-orders/{id}/retention and of one pack record GET /pack-records/{id}/retention; both answer the
///     effective end in retainUntil (null while an anchor is missing: "no end date") and gain slots [{clockSlot, anchorEvent, anchorDate,
///     endDate}]. A work order's slot 1 anchor (closed) is its first_closed_at, site-local; slot 2 (asset.disposed) is the vehicle's
///     disposal_date. Events: records.retentionstamp.anchored (contract 2) and records.retentionpolicy.core_policy_added; the spec's
///     records.retention.default_loaded is the existing records.retentionpolicy.pack_version_added (spec 7 "reuse if equivalent").
/// P7. Work orders: POST /work-orders (the existing body, type by the core list code); the nature value is the custom field value of the
///     organization's field labelled "Nature" (or with pack_item_code nature); a person sets it with PATCH /work-orders/{id} {customValues
///     {definitionId: value}, rowVersion}. The closeout refusal is the existing 409 wo_closeout_missing whose missing[] carries an item of code
///     custom_field naming the field (its code or label) (contract 7).
/// P8. Validity: GET /assets/{id}/validity keeps items[] (ValidityView) and adds the state not_passed for a record type whose latest set has a
///     failed component (the text "not_passed" in the answer); app.derived_validity rows are database truth (derivation_code
///     earliest_component_plus_months for the periodic report).
/// P9. Return to service (contract 8): POST /assets/{id}/status and POST /work-orders/{id}/return-to-service take an optional
///     overdueRegulatedReason; GET /assets/{id}/return-readiness adds overdueRegulated[{kind, name, dueLocalDate, hardMaxLocalDate, daysOverdue,
///     refId, pastHardMax}]; GET /work-orders/{id}/closeout adds the same list as overdueRegulated[] and overdueRegulatedPm no longer reads "Not
///     available yet".
/// P10. Print (FLT-38): GET /pack-records/{id}/print and /summary answer JSON {kind, recordId, inspectionDate, followUpDates[], entityName,
///     entityAddress, companyNumber, serialNumber, statement, validThrough, signed, qrSvg, note} (a page model the lazy screen renders).
/// </summary>
public static class F3
{
    // ------------------------------------------------------------------------------------------- routes
    public const string WorkOrders = F13.V1 + "/work-orders";
    public const string Compliance = F13.V1 + "/reports/compliance";
    public const string ReportsBase = F13.V1 + "/reports";
    public const string Policies = F13.V1 + "/records/policies";
    public const string PurgePolicies = F13.V1 + "/records/purge-policies";
    public const string Timeline = F13.V1 + "/timeline/assets";

    public static string PrintPath(Guid record) => $"{R2Pack.PackRecords}/{record}/print";

    public static string SummaryPath(Guid record) => $"{R2Pack.PackRecords}/{record}/summary";

    public static string ValidityPath(Guid asset) => $"{F13.Assets}/{asset}/validity";

    public static string ReadinessPath(Guid asset) => $"{F13.Assets}/{asset}/return-readiness";

    public static string WoRetentionPath(Guid wo) => $"{WorkOrders}/{wo}/retention";

    public static string RecordRetentionPath(Guid record) => $"{R2Pack.PackRecords}/{record}/retention";

    public static string AssetPmPath(Guid asset) => $"{F13.V1}/scheduling/assets/{asset}/pm";

    public static string TrackerPath(Guid instance) => $"{F13.V1}/scheduling/inspections/{instance}";

    // ------------------------------------------------------------------------------------------- content (P2)
    public const string ContentR3 = "1.0.7"; // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): R5 raises the shipped content to 1.0.6; // Developer fix (R4, contract item 12): R4 raises the shipped content to 1.0.5; // Developer fix (R3 close): the R3 close changes (F1280 template edit, F1281 asset_record_types) raise the content to 1.0.4, never changed in place under 1.0.3;
    public const string Report = "periodic_inspection_report";
    public const string BusTest = "bus_exit_test";
    public const string StateProgram = "state_program_inspection";
    public const string Dvir = "dvir";
    public const string Roadside = "roadside_inspection";
    public const string InspectorTemplate = "fleet_periodic_inspector";
    public const string NatureLabel = "Nature";
    public const string CoverageTitle = "Schedule completeness";
    public const string OutsideTitle = "Outside inspection copy missing";
    public const string OverdueNotice = "fleet_return_with_overdue";
    public const string Carrier = "Alpha Freight Co.";

    // ------------------------------------------------------------------------------------------- events (contract 2, spec 7)
    public const string NatureAssigned = "workorders.nature.assigned";
    public const string FieldProvisioned = "config.customfield.provisioned";
    public const string FlagTargetApplied = "scheduling.pminstance.flag_target_applied";
    public const string CompletedByRecord = "scheduling.pmcycle.completed_by_record";
    public const string CorePolicyAdded = "records.retentionpolicy.core_policy_added";
    public const string PeriodicCertified = "records.periodic.certified";
    public const string FailureOrders = "records.periodic.failure_orders_created";
    public const string FollowupLinked = "records.periodic.followup_linked";
    public const string OutsideRecorded = "records.periodic.outside_recorded";
    public const string Printed = "records.packrecord.printed";
    public const string RtsWarned = "assets.returntoservice.warned";

    public static readonly string[] R3Events =
    [
        NatureAssigned, FieldProvisioned, FlagTargetApplied, CompletedByRecord, CorePolicyAdded, PeriodicCertified, FailureOrders, FollowupLinked, OutsideRecorded, Printed,
        RtsWarned,
    ];

    // reused events
    public const string StampAnchored = R2Pack.StampAnchored;
    public const string FloorAcknowledged = R2Pack.FloorAcknowledged;
    public const string DefaultLoaded = "records.retentionpolicy.pack_version_added";
    public const string ValidityDerived = "assets.validity.derived";
    public const string ValiditySuperseded = "assets.validity.superseded";
    public const string ValidityReminded = "assets.validity.reminded";
    public const string RtsRefused = "assets.returntoservice.refused";
    public const string RtsPassed = "assets.returntoservice.gate_passed";
    public const string Locked = R12Rec.Locked;
    public const string Signed = R2Pack.PackSignatureSigned;
    public const string PackClosed = R2Pack.PackRecordClosed;
    public const string Created = R2Pack.PackRecordCreated;
    public const string SignatureRefused = "records.signature.refused";
    public const string RegulatedRefused = R12Rec.RegulatedRefused;
    public const string ExportCreated = "reporting.export.created";

    // ------------------------------------------------------------------------------------------- codes (contract 3, entries)
    public const string RequiredMissing = R12Rec.RequiredMissing;
    public const string NotSlotSigner = R12Rec.NotSlotSigner;
    public static readonly string[] SlotDone = ["slot_already_completed", R12Rec.AlreadySigned];
    public const string SealedRegulated = "record_sealed_regulated";
    public static readonly string[] LockedCodes = [RecordLocked, SealedRegulated, "record_partially_signed"];
    public const string PmCompletionByRecord = "pm_completion_by_record";
    public const string ComponentNotInOriginal = "component_not_in_original";
    public const string SummaryRequiresSigned = "summary_requires_signed_report";
    public const string SummaryRequiresAllPass = "summary_requires_all_pass";
    public const string OverdueReasonRequired = "overdue_regulated_reason_required";
    public const string ReturnBlocked = "return_blocked_overdue_regulated";
    public const string FieldsInvalid = "fields_invalid";
    public static readonly string[] BelowFloor = [R6Ret.BelowFloor, "retention_period_below_floor", "below_floor"];
    public const string AnchorRelationRequired = "anchor_relation_required";
    public const string AnchorSourceUnavailable = "anchor_source_unavailable";
    public const string CloseoutMissing = "wo_closeout_missing";
    public const string HardMaxBlocked = "schedule_hard_max_blocked";
    public const string PersonOnly = R12Rec.PersonOnly;
    public const string ReportNotFound = R2Pack.Problem404;

    // ------------------------------------------------------------------------------------------- time (P1)

    /// <summary>Moves the scenario clock and keeps every session of the organization open.</summary>
    public static Task MoveAsync(TestDatabase fx, W w, DateTimeOffset to) => F2.MoveAsync(fx, w, to);

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- the world (P3)

    /// <summary>The R3 world: Fleet on at Depot North (and Depot South when asked) from <paramref name="at"/> (default 16 January of Y), Luis and TRK-101.</summary>
    public sealed record Pi(W W, R2Pack.Person Luis, Guid Trk101)
    {
        public Guid Org => W.Org;

        public Guid North => W.North;

        public Guid South => W.South;

        public ApiClient Dana => W.Dana;

        public R9Calc.Ctx X => W.X;
    }

    public static async Task<Pi> InspectionWorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool alsoSouth = false)
    {
        var w = await WorldAsync(fx, "r3" + key, at ?? At(1, 16, 8), alsoSouth);
        var luis = await InspectorAsync(fx, w, "Luis");
        // Developer fix (Run 13 R4, QA-listed existing-test change): Luis, the R3 world's inspector, holds the inspector qualification the
        // 1.0.5 content requires at the periodic report's slot 1 (set-up SQL; R3's signing scenarios are about the report, not the warning)
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.qualification (org_id, id, user_id, qualification_type_id, status, issued_on, created_by, updated_by)
            SELECT DISTINCT ON (q.qualification_type_id) q.org_id, uuidv7(), @u, q.qualification_type_id, 'valid', DATE '2000-01-01', @u, @u
            FROM app.qualification_requirement q WHERE q.org_id = @o AND q.subject_kind = 'record_type' AND q.retired_at IS NULL AND 'signing' = ANY(q.check_at)
            """, ("u", luis.Id), ("o", w.Org));
        var trk = await VehicleAsync(fx, w, "TRK-101", attributes: Complete(marked: true, company: "T-101"));
        return new Pi(w, luis, trk);
    }

    /// <summary>The inspector's verbs as person verbs (for a person who records reports WITHOUT the template: Dana in FLT-37 and FLT-40); unchanged.</summary>
    public static readonly string[] InspectorVerbs = ["assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "work_orders.view"];

    /// <summary>
    /// Developer decision F1280 (R3-Q1, RS roles; Run 13 R3 close): the person verbs of the template holder. pack_records.edit is no longer
    /// given directly: the fleet_periodic_inspector template (fleet.pack.json 1.0.3) now grants it, so Luis records components through the
    /// template alone (before F1280 the direct edit grant hid the template's gap). The other verbs stay as they were.
    /// </summary>
    public static readonly string[] InspectorPersonVerbs = [.. InspectorVerbs.Where(v => v != "pack_records.edit")];

    /// <summary>An inspector at <paramref name="site"/> (default Depot North): the pack record verbs and the fleet_periodic_inspector template there.</summary>
    public static Task<R2Pack.Person> InspectorAsync(TestDatabase fx, W w, string who, Guid? site = null) =>
        // Developer decision F1280: InspectorPersonVerbs (no direct pack_records.edit; the template carries it), was InspectorVerbs
        F2.TemplatePersonAsync(fx, w, who, InspectorTemplate, site ?? w.North, InspectorPersonVerbs);

    public static Task<R2Pack.Person> PlannerAsync(TestDatabase fx, W w, string who = "Pat", params Guid[] sites) =>
        // Developer fix after green run 2: the board's schedule command requires scheduling.move (PlanningEndpoints, Run 4 R6a); the planner holds it
        R4P.PersonAsync(fx, w.X, who, sites.Length == 0 ? [w.North] : sites, "assets.view", "scheduling.view", "scheduling.edit", "scheduling.move", "work_orders.view", "work_orders.edit");

    public static Task<R2Pack.Person> ApproverAsync(TestDatabase fx, W w, string who = "Quinn") =>
        R4P.PersonAsync(fx, w.X, who, [w.North], "assets.view", "scheduling.view", "scheduling.edit", "scheduling.approve", "work_orders.view");

    public static Task<R2Pack.Person> TechnicianAsync(TestDatabase fx, W w, string who = "Tess") =>
        R4P.BaselineAsync(fx, w.X, BaselineRoles.Technician, who, w.North);

    // ------------------------------------------------------------------------------------------- periodic reports (P4)

    public static Dictionary<string, object?> ReportFields(Guid? inspector, DateOnly? date, Guid vehicle, string? carrier = Carrier, string kind = "own", string reportKind = "full",
        bool? ack = true)
    {
        var f = new Dictionary<string, object?>
        {
            ["inspection_date"] = date is { } d ? Day(d) : null, ["inspector_user"] = inspector?.ToString(), ["carrier_name"] = carrier, ["vehicle"] = vehicle.ToString(),
            ["performed_by_kind"] = kind, ["report_kind"] = reportKind, ["certification_statement_ack"] = ack is { } a ? (a ? "true" : "false") : null,
        };
        return f;
    }

    /// <summary>The outside fields (FLT-40) of a report entered by <paramref name="recorder"/>.</summary>
    public static Dictionary<string, object?> OutsideFields(Guid recorder, DateOnly date, Guid vehicle, string? entity = "Pelican Truck Repair", string? address = "77 Dock St",
        string? inspector = "R. Landry", bool copy = false, Guid? scan = null)
    {
        var f = ReportFields(null, date, vehicle, kind: "outside", ack: null);
        f.Remove("inspector_user");
        f.Remove("certification_statement_ack");
        f["entity_name"] = entity;
        f["entity_address"] = address;
        f["inspector_name"] = inspector;
        f["recorded_by"] = recorder.ToString();
        f["copy_on_file"] = copy ? "true" : "false";
        if (scan is { } s) f["scan"] = s.ToString();
        return f;
    }

    public static Task<HttpResponseMessage> CreateReportAsync(ApiClient c, Guid site, Guid asset, Dictionary<string, object?> fields, string title = "PIR-0001", string type = Report) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(type, site, title, fields, asset));

    public static async Task<Guid> ReportAsync(ApiClient c, Guid site, Guid asset, Dictionary<string, object?> fields, string title = "PIR-0001", string type = Report) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateReportAsync(c, site, asset, fields, title, type), $"create {type} {title}"));

    public static Dictionary<string, object?> ComponentBody(string key, string? result, string? label = null) =>
        R12Rec.EntryBody("component", new Dictionary<string, object?> { ["component_key"] = key, ["component_label"] = label ?? key, ["result"] = result });

    public static Task<HttpResponseMessage> ComponentAsync(ApiClient c, Guid record, string key, string? result) => R12Rec.EntryAsync(c, record, ComponentBody(key, result));

    public static async Task ComponentsAsync(ApiClient c, Guid record, params (string Key, string Result)[] components)
    {
        foreach (var (key, result) in components) await R12Rec.CreatedAsync(await ComponentAsync(c, record, key, result), $"component {key} {result}");
    }

    public static readonly (string, string)[] FourPass = [("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "pass"), ("Lighting", "pass")];

    public static readonly (string, string)[] TiresFail = [("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "fail"), ("Lighting", "pass")];

    public static async Task<HttpResponseMessage> SignAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot = 1, string? op = null)
    {
        await QualifiedForSlotAsync(fx, p, record, slot); // Developer fix (Run 13 R4, QA-listed): requirement 1 warns at signing from content 1.0.5
        return await R3Sig.SignAsync(fx, p, record, slot, op: op);
    }

    /// <summary>
    /// Developer fix (Run 13 R4, QA-listed existing-test change): from Fleet content 1.0.5 the periodic report's slot 1 carries the inspector
    /// qualification requirement (FLT-46, warn at signing), so the R3 signing helpers give the signer a current qualification of each type the
    /// record type requires at that slot first (set-up SQL, never asserted; a signer who already holds one gets none). The R4 tests that check the
    /// warning sign through F4.SignSlotAsync, which does not do this.
    /// </summary>
    public static Task<int> QualifiedForSlotAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.qualification (org_id, id, user_id, qualification_type_id, status, issued_on, created_by, updated_by)
            SELECT g.org_id, uuidv7(), @u, g.qualification_type_id, 'valid', DATE '2000-01-01', @u, @u
            FROM (SELECT DISTINCT r.org_id, q.qualification_type_id
                  FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
                  JOIN app.qualification_requirement q ON q.org_id = r.org_id AND q.subject_kind = 'record_type' AND q.subject_code = t.code AND q.retired_at IS NULL
                       AND 'signing' = ANY(q.check_at) AND (q.slot_code IS NULL OR q.slot_code = @s)
                  WHERE r.id = @r) g
            WHERE NOT EXISTS (SELECT 1 FROM app.qualification x WHERE x.org_id = g.org_id AND x.user_id = @u AND x.qualification_type_id = g.qualification_type_id
                              AND x.status <> 'revoked' AND x.ended_on IS NULL)
            """, ("u", p.Id), ("r", record), ("s", slot.ToString(CultureInfo.InvariantCulture)));

    public static async Task<JsonObject> SignOkAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot = 1, string? what = null) =>
        await R9Calc.OkAsync(await SignAsync(fx, p, record, slot), what ?? $"{p.Name} signs slot {slot}");

    /// <summary>An own-shop report on <paramref name="asset"/> dated <paramref name="date"/> with <paramref name="components"/>, created and signed by <paramref name="p"/> (the clock at 14:00 of the date when it is earlier).</summary>
    public static async Task<Guid> SignedReportAsync(TestDatabase fx, Pi pi, DateOnly date, (string, string)[] components, R2Pack.Person? p = null, Guid? asset = null, string title = "PIR-0001")
    {
        var who = p ?? pi.Luis;
        var at = R5.Chi(date.Year, date.Month, date.Day, 14);
        if (Now < at) await MoveAsync(fx, pi.W, at);
        var rec = await ReportAsync(who.Client, pi.North, asset ?? pi.Trk101, ReportFields(who.Id, date, asset ?? pi.Trk101), title);
        await ComponentsAsync(who.Client, rec, components);
        await SignOkAsync(fx, who, rec, 1, $"{who.Name} signs {title}");
        return rec;
    }

    /// <summary>A follow-up report of <paramref name="original"/> (report_kind follow_up) linked role follow_up_of, with <paramref name="components"/>; unsigned.</summary>
    public static async Task<Guid> FollowUpAsync(TestDatabase fx, Pi pi, Guid original, DateOnly date, (string, string)[] components, R2Pack.Person? p = null, string title = "PIR-0001-F1")
    {
        var who = p ?? pi.Luis;
        var at = R5.Chi(date.Year, date.Month, date.Day, 14);
        if (Now < at) await MoveAsync(fx, pi.W, at);
        var rec = await ReportAsync(who.Client, pi.North, pi.Trk101, ReportFields(who.Id, date, pi.Trk101, reportKind: "follow_up"), title);
        await R12Rec.CreatedAsync(await LinkFollowUpAsync(who.Client, rec, original), "link the follow-up to the original");
        await ComponentsAsync(who.Client, rec, components);
        return rec;
    }

    public static Task<HttpResponseMessage> LinkFollowUpAsync(ApiClient c, Guid followUp, Guid original) =>
        R12Rec.LinkAsync(c, followUp, "pack_record", original, role: "follow_up_of");

    // ------------------------------------------------------------------------------------------- database truth: records

    /// <summary>"status|locked|closed" of a pack record.</summary>
    public static async Task<string> RecordStateAsync(TestDatabase fx, Guid org, Guid record)
    {
        var r = await R12Rec.LockRowAsync(fx, org, record);
        return $"{r.Status}|{(r.LockedAt is not null).ToString().ToLowerInvariant()}|{r.Closed.ToString().ToLowerInvariant()}";
    }

    public static Task<long> SignaturesAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    public static Task<long> RecordsOfTypeAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @t", ("t", type));

    /// <summary>"component_key|result" of the component entries of a record, in entry order.</summary>
    public static Task<List<string>> ComponentRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(fields->>'component_key', ''), coalesce(fields->>'result', '') FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'component' ORDER BY seq
            """, ("r", record)));

    /// <summary>The work orders linked to a record (role corrective or link kind work_order, not ended).</summary>
    public static Task<Guid[]> OrdersOfAsync(TestDatabase fx, Guid org, Guid record) => F2.WorkOrdersOfAsync(fx, org, record);

    public static Task<List<string>> StepLabelsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT label FROM app.work_order_step WHERE work_order_id = @w ORDER BY sequence", ("w", wo)));

    // ------------------------------------------------------------------------------------------- PM (P5)

    private static async Task<Guid> PmByRecordTypeAsync(TestDatabase fx, Guid org, string type)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT id::text FROM app.pm_schedule WHERE state = 'active' AND coalesce(to_jsonb(pm_schedule) ->> 'completion_sources', '') LIKE '%' || @t || '%'", ("t", type)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned one active PM whose completion_sources name {type} (contract 6), found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static Task<Guid> PeriodicPmAsync(TestDatabase fx, Guid org) => PmByRecordTypeAsync(fx, org, Report);

    public static Task<Guid> BusPmAsync(TestDatabase fx, Guid org) => PmByRecordTypeAsync(fx, org, BusTest);

    /// <summary>The PM sweep (generation pass) of the organization at <paramref name="at"/>.</summary>
    public static Task SweepAsync(Guid org, DateTimeOffset at) => R4Pm.SweepAsync(org, at);

    /// <summary>The reminder job (PMS-22) of the organization at <paramref name="at"/>.</summary>
    public static Task RemindAsync(Guid org, DateTimeOffset at) => R3Pm.RemindAsync(org, at);

    public sealed record Inst(Guid Id, string State, string LastCompletion, string NextDue, string HardMax, string EffectiveDue);

    /// <summary>The vehicle's instance of <paramref name="pm"/> (P5), or null.</summary>
    public static async Task<Inst?> InstanceAsync(TestDatabase fx, Guid org, Guid pm, Guid asset)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, state, coalesce(last_completion_local_date::text, ''), coalesce(next_due_local_date::text, ''), coalesce(hard_max_due_local_date::text, ''),
                   coalesce(effective_due_local_date::text, '')
            FROM app.pm_instance WHERE pm_schedule_id = @p AND asset_id = @a
            """, ("p", pm), ("a", asset)));
        if (rows.Count == 0) return null;
        Assert.True(rows.Count == 1, $"one instance of the PM for the vehicle, found {rows.Count}");
        var p = rows[0].Split('|');
        return new Inst(Guid.Parse(p[0]), p[1], p[2], p[3], p[4], p[5]);
    }

    public static async Task<Inst> InstanceOkAsync(TestDatabase fx, Guid org, Guid pm, Guid asset) =>
        await InstanceAsync(fx, org, pm, asset) ?? throw new Xunit.Sdk.XunitException("the PM sweep created the vehicle's instance of the PM");

    public static Task<long> CompletedCyclesAsync(TestDatabase fx, Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.pm_cycle c JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
            WHERE c.pm_schedule_id = @p AND i.asset_id = @a AND c.outcome = 'completed'
            """, ("p", pm), ("a", asset));

    /// <summary>The tracker instance (app.inspection_instance) of the PM instance, open first; null when none.</summary>
    public static async Task<Guid?> TrackerAsync(TestDatabase fx, Guid org, Guid pmInstance)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT id::text FROM app.inspection_instance WHERE pm_instance_id = @i ORDER BY (state IN ('sealed','failed')), created_at DESC", ("i", pmInstance)));
        return rows.Count == 0 ? null : Guid.Parse(rows[0]);
    }

    /// <summary>Set-up SQL (never asserted): the vehicle's instance reads due, hard maximum and effective due on <paramref name="due"/>.</summary>
    public static Task<int> InstanceDueAsync(TestDatabase fx, Guid instance, DateOnly due) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET next_due_local_date = @d, hard_max_due_local_date = @d, effective_due_local_date = @d, row_version = row_version + 1 WHERE id = @i
            """, ("d", due), ("i", instance));

    /// <summary>The work order of the latest cycle of the PM instance that has one (generated by the sweep), or null.</summary>
    public static async Task<Guid?> CycleOrderAsync(TestDatabase fx, Guid org, Guid pmInstance)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT work_order_id::text FROM app.pm_cycle WHERE instance_id = @i AND work_order_id IS NOT NULL ORDER BY due_local_date DESC, created_at DESC", ("i", pmInstance)));
        return rows.Count == 0 ? null : Guid.Parse(rows[0]);
    }

    /// <summary>The generated order of the instance (sweep at <paramref name="sweepAt"/>), approved so the board can move it.</summary>
    public static async Task<Guid> GeneratedOrderAsync(TestDatabase fx, Pi pi, Guid pmInstance, DateTimeOffset sweepAt)
    {
        await SweepAsync(pi.Org, sweepAt);
        var wo = await CycleOrderAsync(fx, pi.Org, pmInstance);
        Assert.True(wo is not null, "the sweep generated the order of the next cycle (inside the lead time)");
        await R6a.ApprovedAsync(pi.Dana, wo!.Value);
        return wo.Value;
    }

    /// <summary>A board drag of the order to 09:00 site-local on <paramref name="day"/> (the existing schedule command, move kind drag).</summary>
    public static Task<HttpResponseMessage> DragAsync(ApiClient c, Guid wo, DateOnly day, ApiClient? reader = null) =>
        R6a.ScheduleAtAsync(c, wo, R5.Chi(day.Year, day.Month, day.Day, 9), duration: 2m, moveKind: "drag", reader: reader);

    // ------------------------------------------------------------------------------------------- the bus flag

    public static Task<HttpResponseMessage> FlagAsync(ApiClient c, Guid asset, string code, string? reason = "Vehicle carries passengers on the school route") =>
        R9Calc.OpPostAsync(c, $"{F13.Assets}/{asset}/flags", new { code, note = reason, reason });

    public static async Task<Guid> BusAsync(TestDatabase fx, W w, string tag, Guid? site = null)
    {
        var bus = await VehicleAsync(fx, w, tag, site: site);
        await R9Calc.OkAsync(await FlagAsync(w.Dana, bus, BusFlag), $"{tag}: flag {BusFlag} set by a person");
        return bus;
    }

    public static Dictionary<string, object?> BusFields(Guid tester, DateTimeOffset occurred, string? windows = "pass", string? doors = "pass", string? lights = "pass") => new()
    {
        ["occurred_at"] = Iso(occurred), ["tester"] = tester.ToString(), ["result_pushout_windows"] = windows, ["result_emergency_doors"] = doors, ["result_door_marking_lights"] = lights,
    };

    public static async Task<Guid> SignedBusTestAsync(TestDatabase fx, Pi pi, Guid bus, DateTimeOffset occurred, R2Pack.Person? tester = null, string title = "BET-0001")
    {
        var who = tester ?? pi.Luis;
        if (Now < occurred.AddHours(1)) await MoveAsync(fx, pi.W, occurred.AddHours(1));
        var rec = await ReportAsync(who.Client, pi.North, bus, BusFields(who.Id, occurred), title, BusTest);
        await SignOkAsync(fx, who, rec, 1, $"{who.Name} signs the bus test {title}");
        return rec;
    }

    // ------------------------------------------------------------------------------------------- retention (P6)

    /// <summary>"clock_slot|anchor_event|anchor_date" of the slot stamps of a record (oldest first).</summary>
    public static Task<List<string>> SlotStampsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT clock_slot::text, coalesce(anchor_event, ''), anchor_date::text FROM rules.retention_anchor_stamp WHERE record_id = @r ORDER BY clock_slot, stamped_at
            """, ("r", record)));

    public static Task<HttpResponseMessage> PassAsync(ApiClient admin, DateTimeOffset at) =>
        PassOnceAsync(admin, at);

    private static async Task<HttpResponseMessage> PassOnceAsync(ApiClient admin, DateTimeOffset at)
    {
        Now = at;
        var r = await admin.PostAsync(R2Pack.EligibilityRun, null);
        Assert.True(r.IsSuccessStatusCode, $"retention pass: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        return r;
    }

    public static async Task<JsonObject> WoRetentionAsync(ApiClient c, Guid wo) => await R9Calc.OkAsync(await c.GetAsync(WoRetentionPath(wo)), "GET work order retention");

    public static async Task<JsonObject> RecordRetentionAsync(ApiClient c, Guid record) => await R9Calc.OkAsync(await c.GetAsync(RecordRetentionPath(record)), "GET record retention");

    /// <summary>"clockSlot|endDate" of the slots of a retention answer (P6), ordered by slot.</summary>
    public static List<string> Slots(JsonObject view) =>
        [.. R9Calc.Items(view["slots"]).Select(s => $"{R9Calc.S(s, "clockSlot")}|{R9Calc.S(s, "endDate") ?? string.Empty}").Order(StringComparer.Ordinal)];

    public static string? RetainUntil(JsonObject view) => R9Calc.S(view, "retainUntil") is { } s && s != "null" ? s : null;

    /// <summary>Set-up SQL (never asserted): the order is closed at <paramref name="closedAt"/> (status closed, first and last closed stamps).</summary>
    public static Task<int> ClosedAtAsync(TestDatabase fx, Guid wo, DateTimeOffset closedAt) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.work_order SET status = 'closed', first_completed_at = coalesce(first_completed_at, @t), last_completed_at = @t, first_closed_at = @t, last_closed_at = @t,
                   row_version = row_version + 1 WHERE id = @w
            """, ("t", closedAt), ("w", wo));

    /// <summary>Set-up SQL (never asserted; the disposal date is checked against the database clock): the vehicle disposed on <paramref name="on"/>.</summary>
    public static Task<int> DisposedOnAsync(TestDatabase fx, Guid asset, DateOnly on) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.asset SET status = 'disposed', disposal_date = @d, retired_at = coalesce(retired_at, @t), row_version = row_version + 1 WHERE id = @a
            """, ("d", on), ("t", R5.Chi(on.Year, on.Month, on.Day, 12)), ("a", asset));

    /// <summary>"scope|period_value|period_unit|clock_slot|class|citation|floor" of the policies of a record type code (organization context).</summary>
    public static Task<List<string>> PolicyRowsAsync(TestDatabase fx, Guid org, string type) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.scope, p.period_value::text, p.period_unit, coalesce(to_jsonb(p) ->> 'clock_slot', '1'), coalesce(to_jsonb(p) ->> 'applies_to_class_code', ''),
                   coalesce(p.source_citation, ''), coalesce(p.source_floor_value::text, '') || ' ' || coalesce(p.source_floor_unit, '')
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @t AND p.effective_to IS NULL
            ORDER BY p.scope, 4, p.version
            """, ("t", type)));

    public static Task<HttpResponseMessage> HoldRecordAsync(ApiClient c, Guid record, string reason = "Litigation hold on the vehicle file (QA)") => R6Ret.HoldAsync(c, record, reason);

    public static Task<HttpResponseMessage> PurgePolicyAsync(ApiClient c, Guid typeId) =>
        R9Calc.OpPostAsync(c, PurgePolicies, new Dictionary<string, object?> { ["recordTypeId"] = typeId, ["name"] = "QA purge " + Hex(4), ["reason"] = "Clear old vehicle files (QA)" });

    // ------------------------------------------------------------------------------------------- work orders (P7)

    public static async Task<Guid> LocationOfAsync(TestDatabase fx, Guid org, Guid asset) =>
        Guid.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT location_id::text FROM app.asset WHERE id = @a", ("a", asset))));

    public static async Task<Dictionary<string, object?>> OrderBodyAsync(TestDatabase fx, W w, Guid asset, Guid typeValue, string title, object? customValues = null) => new()
    {
        ["id"] = null, ["title"] = title, ["description"] = "Synthetic QA order (Run 13 R3)", ["typeId"] = typeValue,
        ["priorityId"] = await fx.ListValueAsync(w.Org, "Work order priority", "routine"), ["locationId"] = await LocationOfAsync(fx, w.Org, asset), ["assetIds"] = new[] { asset },
        ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null, ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        ["customValues"] = customValues,
    };

    public static async Task<HttpResponseMessage> CreateOrderAsync(TestDatabase fx, W w, ApiClient c, Guid asset, Guid typeValue, string title = "WO (R3 QA)", object? customValues = null) =>
        await R9Calc.OpPostAsync(c, WorkOrders, await OrderBodyAsync(fx, w, asset, typeValue, title, customValues));

    public static async Task<Guid> OrderAsync(TestDatabase fx, W w, Guid asset, Guid typeValue, string title = "WO (R3 QA)", ApiClient? c = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await CreateOrderAsync(fx, w, c ?? w.Dana, asset, typeValue, title), $"create work order {title}"));

    public static Task<Guid> TypeAsync(TestDatabase fx, Guid org, string code) => fx.ListValueAsync(org, "Work order type", code);

    /// <summary>The organization's custom field "nature" (P7): its definition id.</summary>
    public static async Task<Guid> NatureFieldAsync(TestDatabase fx, Guid org)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT d.id::text FROM app.custom_field_definition d WHERE d.applies_to = 'work_order' AND (to_jsonb(d) ->> 'pack_item_code' = 'nature' OR d.label_normalized = 'nature')
            """));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the work order custom field nature once (manifest key custom_fields), found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>"type code|default_value|asset_class_code|required_at" of the requirement rows of the nature field (the per-type mapping, FLT-19 design).</summary>
    public static Task<List<string>> NatureMappingAsync(TestDatabase fx, Guid org, Guid field) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.code, coalesce(to_jsonb(r) ->> 'default_value', ''), coalesce(to_jsonb(r) ->> 'asset_class_code', ''), r.required_at
            FROM app.custom_field_type_requirement r JOIN app.config_list_value v ON v.org_id = r.org_id AND v.id = r.type_value_id
            WHERE r.definition_id = @d AND r.active ORDER BY v.code
            """, ("d", field)));

    /// <summary>The stored nature value of a work order ("" when none).</summary>
    public static Task<string> NatureOfAsync(TestDatabase fx, Guid org, Guid field, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT value_text FROM app.custom_field_value WHERE definition_id = @d AND record_type = 'work_order' AND record_id = @w), '')
            """, ("d", field), ("w", wo)));

    public static async Task<HttpResponseMessage> SetCustomValueAsync(ApiClient c, Guid wo, Guid field, string? value)
    {
        var view = await WoQa.ViewAsync(c, wo);
        return await c.SendAsync(HttpMethod.Patch, $"{WorkOrders}/{wo}", new Dictionary<string, object?>
        {
            ["customValues"] = new Dictionary<string, object?> { [field.ToString()] = value }, ["rowVersion"] = (int)view["rowVersion"]!,
        });
    }

    /// <summary>Approve and start the order (administrator A).</summary>
    public static Task StartAsync(ApiClient c, Guid wo) => R6Q.StartAsync(c, wo);

    public static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid wo, DateTimeOffset? occurredAt = null) => R6aQa.CompleteViaCloseoutAsync(c, wo, occurredAt: occurredAt);

    // ------------------------------------------------------------------------------------------- reports (FLT-18, FLT-40)

    public static async Task<string> ReportCodeAsync(ApiClient c, string title)
    {
        var list = await R9Calc.ListAsync(c, Compliance);
        var item = list.FirstOrDefault(i => R9Calc.S(i, "title") == title);
        Assert.True(item is not null, $"\"{title}\" is listed by GET /reports/compliance (pack report definition): {string.Join(", ", list.Select(i => R9Calc.S(i, "title")))}");
        return R9Calc.S(item, "code")!;
    }

    public static Task<HttpResponseMessage> RunAsync(ApiClient c, string code, Guid? site = null) =>
        c.GetAsync($"{Compliance}/{code}?page=1&pageSize=200" + (site is { } s ? $"&siteId={s}" : string.Empty));

    public static async Task<JsonObject[]> RowsAsync(ApiClient c, string code, Guid? site = null)
    {
        var run = await R9Calc.OkAsync(await RunAsync(c, code, site), $"run {code}");
        return run["rows"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];
    }

    public static JsonObject? RowOfTag(JsonObject[] rows, string tag) =>
        rows.FirstOrDefault(r => string.Equals(R9Calc.S(r, "assetNumber") ?? R9Calc.S(r, "assetTag") ?? R9Calc.S(r, "tag"), tag, StringComparison.Ordinal));

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, string code, Guid? site = null) =>
        c.GetAsync($"{ReportsBase}/{code}/export.csv" + (site is { } s ? $"?siteId={s}" : string.Empty));

    // ------------------------------------------------------------------------------------------- validity (P8)

    public static async Task<JsonObject> ValidityViewAsync(ApiClient c, Guid asset) => await R9Calc.OkAsync(await c.GetAsync(ValidityPath(asset)), "GET validity");

    /// <summary>"valid_through|state|record_id|derivation_code" rows of app.derived_validity of an asset and record type, oldest first.</summary>
    public static Task<List<string>> ValidityRowsAsync(TestDatabase fx, Guid org, Guid asset, string type) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT valid_through::text, state, record_id::text, derivation_code FROM app.derived_validity WHERE asset_id = @a AND record_type = @t ORDER BY derived_at, id
            """, ("a", asset), ("t", type)));

    public static async Task<List<string>> CurrentValidityAsync(TestDatabase fx, Guid org, Guid asset, string type) =>
        [.. (await ValidityRowsAsync(fx, org, asset, type)).Where(r => r.Split('|')[1] == "current").Select(r => r.Split('|')[0])];

    // ------------------------------------------------------------------------------------------- return to service (P9)

    public static async Task<HttpResponseMessage> ReturnByStatusAsync(TestDatabase fx, ApiClient c, Guid asset, string? reason) =>
        await R5.StatusAsync(c, asset, new Dictionary<string, object?> { ["status"] = "in_service", ["overdueRegulatedReason"] = reason });

    public static async Task<JsonObject> ReadinessAsync(ApiClient c, Guid asset) => await R9Calc.OkAsync(await c.GetAsync(ReadinessPath(asset)), "GET return-readiness");

    public static JsonObject[] Overdue(JsonObject view) => R9Calc.Items(view["overdueRegulated"]);

    public static Task<string> AssetStatusAsync(TestDatabase fx, Guid org, Guid asset) => AssetColumnAsync(fx, org, asset, "status");

    /// <summary>The vehicle out of service from <paramref name="since"/> (set by Dana through the status route at that instant).</summary>
    public static async Task OutOfServiceSinceAsync(TestDatabase fx, W w, Guid asset, DateTimeOffset since)
    {
        await MoveAsync(fx, w, since);
        await OutOfServiceAsync(fx, w, asset);
    }

    // ------------------------------------------------------------------------------------------- misc

    public static Task<long> AuditAboutAsync(TestDatabase fx, Guid org, string action, Guid id) => AuditNamingAsync(fx, org, action, id);

    public static Task<string> PayloadAsync(TestDatabase fx, Guid org, string action, Guid id) => F2.PayloadAsync(fx, org, action, id);

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    public static Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> actual, string what) => F2.SameNotFoundAsync(unknown, actual, what);

    /// <summary>A refusal with <paramref name="status"/> whose body carries one of <paramref name="codes"/> (and every text of <paramref name="names"/>); the body.</summary>
    public static async Task<string> RefusedAnyAsync(HttpResponseMessage res, int status, string[] codes, string what, params string[] names)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
        Assert.True(codes.Any(c => text.Contains(c, StringComparison.Ordinal)), $"{what}: one of {string.Join(", ", codes)} in the answer: {text}");
        foreach (var n in names) Assert.True(text.Contains(n, StringComparison.Ordinal), $"{what}: the answer names {n}: {text}");
        return text;
    }

    public static Task<string> RefusedAsync(HttpResponseMessage res, int status, string code, string what, params string[] names) => RefusedAnyAsync(res, status, [code], what, names);

    public static bool Ok(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;

    /// <summary>Runs <paramref name="work"/> while audit rows of <paramref name="action"/> cannot be written (C6 forced audit failure).</summary>
    public static Task<T> WithAuditRefusedAsync<T>(TestDatabase fx, Guid org, string action, Func<Task<T>> work) => R9Calc.WithAuditRefusedAsync(fx, org, action, work);

    /// <summary>A scan document of the asset (a document id the layout's document_ref takes).</summary>
    public static Task<Guid> ScanAsync(TestDatabase fx, W w, Guid asset, string title = "pelican-2027-02-15.pdf") => R5.DocumentAsync(fx, w.X, asset, title);
}
