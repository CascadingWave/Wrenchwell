using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5 QA helpers (QA H23; Pack C round R5: REF-48 to REF-58; Functional Spec Refrigerant R5 sections 2 to 9; Addendum RR18 to RR22,
/// RR12; rulings F1398/F1402 a regulated date moves only by a person's act, F1352 jobs open tasks and never write on a regulated record, F1410
/// no role widening, F1412 entry fields only under masked fields, R4-3 fail closed on legal deadlines). Written red first against e7b1c92c (R4
/// plus review fixes): every new route is JSON over HTTP, every new column is read through to_jsonb(row)->>'name' (a missing column reads
/// null, never a 42703), every new type is found by name, so the classes compile before the round exists. Synthetic data only. Builds on R14
/// (worlds, people, attributes), R14R2 (leak world, posts, runs), R14R3 (clock rows, mothball) and R14R4 (exceedance chain, entries, jobs).
/// QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// V1. Time: R14.Date(month, day, yearOffset) of the scenario year Y (the entries' "2027" is Y, "2026" is Y - 1, "2028" is Y + 1). The R4 chain
///     starts with an exceeding addition on 1 Mar, so the entries' follow-up pass "2027-01-10" is the R4 follow-up date F = Date(3, 24) and
///     every entry date is shifted by the same offset (first due F + 12 months = Date(3, 24, 1)); dates that are not anchored on the follow-up
///     test (inspection, release, ALD, plan, chronic, retirement) keep the entry's month and day unless the test says so. Signing instants are
///     Now = T(d, 9..11) (America/Chicago) through the R9Clk mutable clock; legal timestamps are the database clock (spec 8 RS clock integrity).
/// V2. Records (spec 2.3, 2.4): the twelve R5 record types are pack record types of hvac_refrigerant, created with the existing POST
///     /pack-records {recordTypeCode, siteId, title, fields, assetId} (R2Pack.RecordBody) and signed slot by slot through the existing POST
///     /pack-records/{id}/signatures {slotNo, recordVersion, password} (R3Sig.SignAsync; the spec's ".../sign" is the R2 single-signature route,
///     the slot route is the one on disk). Header fields live in app.pack_record.fields; source_ref (M236, write-once) carries the spec 2.4 keys
///     inspection_start:&lt;follow-up entry id&gt;, inspection_release:&lt;instance id&gt;, chronic:&lt;appliance id&gt;:&lt;year&gt;. Field codes are the spec 2.4
///     codes (exceedance_record, follow_up_entry, follow_up_test_date, band, suggested_band, band_override_reason, late_entry, late_reason,
///     schedule_start_record, evidence, attestation, release_reason, inspection_date, technician, inspected_all_visible_accessible,
///     performed_on, performed_by, appliance, alert_at, location, source, option, required_date, plan_date, authorized_official,
///     signature_mode, signed_copy, leaks_repaired_commitment, plan_record, request_number, late_flag, year, calc_run_id, notice_kind,
///     source_record, submitted_on, submitted_by, channel, where_text, epa_reference, submission_copy, within_request_clock,
///     circuit_unusable_date, no_removal_reason). Entries use the existing POST /pack-records/{id}/entries {entryKind, fields, occurredAt}
///     with kinds method {value}, leak_found {location, component}, part_not_inspected {category, note, ald_asset}, resolution, plan_trigger
///     {trigger_kind, trigger_date}, completion {completed_on}, epa_response {reason, document_id}, removal {transaction_id}.
/// V3. PM instances (spec 2.3, 4): the inspection PMs are pm_schedule rows provisioned at switch-on whose completion_sources name
///     leak_inspection, told apart by hard_max_value (3 quarterly, 12 annual); the ALD PMs by completion_sources ald_audit_record or
///     ald_calibration_record. app.pm_instance (activated_local_date, next_due_local_date, hard_max_due_local_date, state, last_completion_local_date)
///     is database truth; an ended instance is state 'retired' (history kept) and the end reason is in the audit payload ('restarted',
///     'released'). Flags are app.asset_pack_flag rows of platform.pack_flag_definition code ref_inspect_quarterly / ref_inspect_annual, live
///     while cleared_at IS NULL.
/// V4. Clocks are review-task clocks (R3 T7, R4 U3) whose task subject is the R5 record (or the exceedance for ref84.plan); R14R4.ChainAsync
///     reads them by subject. R5 starts them through R3's IReviewClockStarter with the spec keys (ald_alert:&lt;id&gt;, plan:&lt;exceedance id&gt;,
///     plan_completion:&lt;plan id&gt;, relief:&lt;plan id&gt;, second_request:&lt;exceedance id&gt;, chronic:&lt;root run id&gt;); ref82.plan_completion
///     and ref82.chronic_report are new R5 templates (ref82.plan_completion carries cap_months 13 and a second input).
/// V5. Routes (spec 5): GET /assets/{id}/inspection-schedule; POST /ald-alerts/{recordId}/resolve {closeReason, calcRunId, repairWorkOrderId,
///     note}; GET /refrigerant/chronic-leakers?siteId&amp;year; POST /refrigerant/chronic-leakers/runs {siteId, year, mode}; GET
///     /pack-record-types/{code}/eligible-signers?siteId; GET /assets/{id}/retire-blockers; POST /exports {kind record_packet, entityType
///     data_package, packetKind data_package, entityId = packRecordId = the record}; existing POST /assets/{id}/retire and
///     /assets/{id}/disposal-decisions {blockerKind, blockerId, decision, reason, forAction}. Every POST carries X-Client-Operation-Id.
/// V6. Person-only (spec 8): non-persons are refused 403 regulated_action_person_only through the services found by name with
///     R12Rec.InvokeAsync (PackRecordService.SignLockedAsync for signing, AldAlertService.ResolveAsync, ChronicLeakerBatchService.RunAsync);
///     the ALD alert alone may be created by a service account (actor kind recorded, source 'api').
/// V7. Migrations (spec 2.2): written by H22 from M243 (the spec's M260 is superseded): app.asset_disposal_decision CHECKs relaxed to
///     blocker_kind 'pm_cycle' and decision 'kept_open', plus a for_action column ('retire' | 'dispose'); nothing else needs a table.
/// V8. Content: pack and content version 1.0.4 (R5; the spec's 1.0.5 counts one version per round from 1.0.1, but R4 shipped 1.0.3, so R5 is 1.0.4).
/// </summary>
public static class R14R5
{
    public const string ContentVersionR5 = "1.0.6"; // Run 14 R6 (H29, disclosed): the cumulative shipped file is 1.0.5 from R6 (RC1); Run 14 R7 (H32, disclosed): 1.0.6 from R7

    // ------------------------------------------------------------------------------------------- routes (V5)

    public static string SchedulePath(Guid asset) => $"{R14.Assets}/{asset}/inspection-schedule";

    public static string ResolvePath(Guid alert) => $"{R14.V1}/ald-alerts/{alert}/resolve";

    public const string Chronic = Refr + "/chronic-leakers";
    public const string ChronicRuns = Chronic + "/runs";

    public static string EligiblePath(string type, Guid site) => $"{R14.V1}/pack-record-types/{type}/eligible-signers?siteId={site}";

    public static string BlockersPath(Guid asset) => $"{R14.Assets}/{asset}/retire-blockers";

    public static string RetirePath(Guid asset) => $"{R14.Assets}/{asset}/retire";

    public static string DecisionsOf(Guid asset) => $"{R14.Assets}/{asset}/disposal-decisions";

    public const string Inspections = R14.V1 + "/scheduling/inspections";
    public const string SignOnly = R14.V1 + "/sign-only-accounts";

    // ------------------------------------------------------------------------------------------- content codes (spec 2.3)

    public const string StartType = "inspection_schedule_start";
    public const string ReleaseType = "inspection_schedule_release";
    public const string InspectionRecType = "leak_inspection";
    public const string AldAuditType = "ald_audit_record";
    public const string AldCalibrationType = "ald_calibration_record";
    public const string AlertType = "ald_alert";
    public const string PlanType = "retrofit_retirement_plan";
    public const string ReliefType = "plan_relief_request";
    public const string ScheduleExtType = "schedule_extension_request";
    public const string StatementType = "chronic_leaker_report_statement";
    public const string SubmissionType = "epa_submission";
    public const string RetirementType = "appliance_retirement_disposal";

    public static readonly string[] R5Types =
        [StartType, ReleaseType, InspectionRecType, AldAuditType, AldCalibrationType, AlertType, PlanType, ReliefType, ScheduleExtType, StatementType, SubmissionType, RetirementType];

    public const string Quarterly = "quarterly";
    public const string Annual = "annual";
    public const string FlagQuarterly = "ref_inspect_quarterly";
    public const string FlagAnnual = "ref_inspect_annual";
    public const string PmQuarterly = "ref_inspection_quarterly";
    public const string PmAnnual = "ref_inspection_annual";
    public const string PmAldAudit = "ref_ald_audit";
    public const string PmAldCalibration = "ref_ald_calibration";
    public const string AldClass = "refrigerant_ald";
    public const string AldType = "ald_type";
    public const string AldInstallDate = "ald_install_date";
    public const string SourceRetireDate = "source_retire_date";
    public const string AldChecklist = "ref_ald_sensor_checklist";
    public const string OfficialTemplate = "authorized_company_official";
    public const string ReleaseVerb = "refrigerant.release_schedule";
    public const string ChronicCalc = "chronic_leaker_annual";
    public const string ChronicCalcShadow = "chronic_leaker_annual_shadow";
    public const string ChronicFlaggedEvent = "chronic_leaker_flagged";
    public const string Plan82Completion = "ref82.plan_completion";
    public const string Chronic82Report = "ref82.chronic_report";
    public const string AdvisorySource = "pack_ald_advisory";
    public const string ChronicSource = "pack_chronic_leakers";
    public const string AdvisoryReport = "ref_ald_advisory";
    public const string ChronicReport84Set = "refrigerant.84_106.chronic_leaker";
    public const string ChronicReport82Set = "refrigerant.82_157.chronic_leaker";
    public const string ChronicTile = "refrigerant.chronic_due";
    public const string DataPackage = "data_package";

    // lists (spec 2.3)
    public const string MethodsList = "ref_inspection_methods";
    public const string PartsList5 = "ref_parts_not_inspected_categories";
    public const string AldTypesList = "ref_ald_types";
    public const string CouplingKindsList = "ref_ald_coupling_kinds";
    public const string CloseReasonsList = "ref_alert_close_reasons";
    public const string TriggerKindsList = "ref_plan_trigger_kinds";
    public const string NoticeKindsList = "ref_epa_notice_kinds";
    public const string ChannelsList = "ref_submission_channels";
    public const string RetireReasonsList = "ref_retire_reasons";

    // notification types (spec 2.3)
    public const string FollowupPassedNotice = "ref_followup_passed_start_schedule";
    public const string InspectionDueNotice = "ref_inspection_due";
    public const string AldOverdueNotice = "ref_ald_overdue";
    public const string ChronicRunDueNotice = "ref_chronic_run_due";

    // ------------------------------------------------------------------------------------------- events (spec 7)

    public const string ScheduleStarted = "records.inspectionschedule.started";
    public const string ScheduleReleased = "records.inspectionschedule.released";
    public const string EffectApplied = "records.packeffect.applied";
    public const string AlertResolved = "records.aldalert.resolved";
    public const string SubmissionRecorded5 = "records.epasubmission.recorded";
    public const string ChronicBatchRun = "calculations.chronicleaker.batch_run";
    public const string RetireBlocked = "assets.retire.blocked";

    public static readonly string[] R5Events = [ScheduleStarted, ScheduleReleased, EffectApplied, AlertResolved, SubmissionRecorded5, ChronicBatchRun, RetireBlocked];

    public const string SignatureRefused = "records.signature.refused";
    public const string FlagTargetApplied = "scheduling.pminstance.flag_target_applied";
    public const string CycleCompletedByRecord = "scheduling.pmcycle.completed_by_record";
    public const string AddendumAdded = "records.packrecord.addendum_added";
    public const string DecisionRecorded5 = "assets.disposal.decision_recorded";
    public const string AssetRetired = "asset.retired";
    public const string PacketCreated = "reporting.packet.created";
    public const string CouplingStarted = "assets.coupling.started";

    // error codes (spec 5)
    public const string NoPassingFollowup = "no_passing_followup_test";
    public const string WindowNotMet = "release_window_not_met";
    public const string HasExceedance = "release_has_exceedance";
    public const string ResultsUnknown = "release_results_unknown";
    public const string AldNotCurrent = "ald_not_current";
    public const string ScheduleActive = "schedule_already_active";
    public const string MustBeTrue = "must_be_true";
    public const string RequiredField = "required_field";
    public const string UserRefVerb = "user_ref_requires_verb";
    public const string PerformedFuture = "pm_performed_date_in_future";
    public const string MethodsWarning = "methods_do_not_locate";
    public const string RunNotForAppliance = "run_not_for_appliance";
    public const string RunBeforeAlert = "run_before_alert";
    public const string NoteRequired = "note_required";
    public const string YearNotClosed = "year_not_closed";
    public const string NoEpaLayout = "no_epa_package_layout";
    public const string RetireBlockedCode = "retire_blocked";
    public const string DecisionNotAllowed = "decision_not_allowed";

    // ------------------------------------------------------------------------------------------- people

    /// <summary>Tanya Okafor: a technician at Plant 1 (refrigerant view and create, pack_records view, create and sign: the slot signer of her own inspection).</summary>
    public static Task<R2Pack.Person> TanyaAsync(TestDatabase fx, LW l, string who = "Tanya", Guid? site = null) =>
        WithVerbsAsync(fx, l.W, who, [site ?? l.W.Plant1], "refrigerant.view", "refrigerant.create", "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit",
            "pack_records.sign", "calculations.view");

    /// <summary>Marcus Bell: the coordinator who starts and (with <paramref name="release"/>) releases a schedule at Plant 1 (R4 Elena verbs plus pack_records.sign).</summary>
    public static Task<R2Pack.Person> CoordAsync(TestDatabase fx, LW l, string who = "MarcusB", bool release = true, Guid? site = null) =>
        WithVerbsAsync(fx, l.W, who, [site ?? l.W.Plant1],
            [.. CoordinatorVerbs, "clocks.view", "clocks.administer", "work_orders.view", "work_orders.create", "pack_records.sign", "calculations.view", "calculations.create",
             .. release ? new[] { ReleaseVerb } : []]);

    /// <summary>A person holding pack_records.sign and refrigerant view at <paramref name="site"/> who is then ASSIGNED the role template authorized_company_official there by Dana (RR20).</summary>
    public static async Task<R2Pack.Person> OfficialAsync(TestDatabase fx, LW l, string who = "Olivia", Guid? site = null)
    {
        var at = site ?? l.W.Plant1;
        var p = await WithVerbsAsync(fx, l.W, who, [at], "refrigerant.view", "pack_records.view", "pack_records.sign", "assets.view");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(l.Dana, OfficialTemplate, p.Id, at, "Named authorized official by the site director"), $"assign {OfficialTemplate} to {who}");
        return p;
    }

    // ------------------------------------------------------------------------------------------- records (V2)

    public static Task<HttpResponseMessage> NewRecAsync(ApiClient c, string type, Guid site, Guid? asset, Dictionary<string, object?> fields, string? title = null, string? op = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(type, site, title ?? type + " " + Hex(4), fields, asset), op);

    public static async Task<Guid> NewRecOkAsync(ApiClient c, string type, Guid site, Guid? asset, Dictionary<string, object?> fields, string? what = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await NewRecAsync(c, type, site, asset, fields), what ?? $"create a {type} draft"));

    /// <summary>The person signs <paramref name="slot"/> (password factor, the record version read first; <paramref name="op"/> replays).</summary>
    public static Task<HttpResponseMessage> SignRecAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot = 1, string? op = null) =>
        R3Sig.SignAsync(fx, p, record, slot, R3Sig.F.Password, op: op);

    public static async Task<JsonObject> SignRecOkAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot = 1, string? what = null) =>
        await R9Calc.OkAsync(await SignRecAsync(fx, p, record, slot), what ?? $"{p.Name} signs slot {slot} of {record}");

    /// <summary>"id|source_ref|fields json|status|asset" of the organization's records of <paramref name="type"/>, oldest first (database truth, V2).</summary>
    public static Task<List<string>> RecRowsAsync(TestDatabase fx, Guid org, string type, Guid? asset = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.id::text, coalesce(to_jsonb(r)->>'source_ref', ''), r.fields::text, r.status, coalesce(r.asset_id::text, '')
            FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.code = @t AND (@a::uuid IS NULL OR r.asset_id = @a) ORDER BY r.created_at, r.id
            """, ("t", type), ("a", (object?)asset ?? DBNull.Value)));

    public static async Task<long> RecCountAsync(TestDatabase fx, Guid org, string type, Guid? asset = null) => (await RecRowsAsync(fx, org, type, asset)).Count;

    public static Task<string> StatusOfAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT status FROM app.pack_record WHERE id = @r), '')", ("r", record)));

    /// <summary>"true" when the record is locked (locked_at set).</summary>
    public static Task<long> LockedAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record WHERE id = @r AND to_jsonb(pack_record)->>'locked_at' IS NOT NULL", ("r", record));

    /// <summary>A refusal code test: the status and the code in the body.</summary>
    public static Task Refused(HttpResponseMessage res, int status, string code, string what) => IsCodeAsync(res, status, code, what);

    /// <summary>F1427 (Developer decision, disclosed by H25): a replayed final signature is 409 record_locked or the slot route's signature_already_signed (SAF-18 AC7).</summary>
    public static async Task ReplayRefusedAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && (body.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || body.Contains(R12Rec.AlreadySigned, StringComparison.Ordinal)),
            $"{what}: 409 record_locked or signature_already_signed, got {(int)res.StatusCode}: {body}");
    }

    /// <summary>The audit rows of <paramref name="action"/> naming <paramref name="id"/> anywhere (entity or payload).</summary>
    public static Task<long> AuditNamingAsync5(TestDatabase fx, Guid org, string action, Guid id) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @i OR coalesce(new_value::text, '') LIKE '%' || @t || '%')",
            ("a", action), ("i", id), ("t", id.ToString()));

    // ------------------------------------------------------------------------------------------- schedule world (REF-48, 49, 51)

    /// <summary>The R5 schedule world: an R4 chain with a held follow-up test on F (the entries' "2027-01-10", V1); the follow-up entry id.</summary>
    public sealed record Sched(LW L, Guid Ex, Guid Leak, Guid FollowUp, DateOnly F)
    {
        public Guid Org => L.Org;

        public Guid A => L.A;
    }

    public static DateOnly F => Date(3, 24);

    /// <summary>
    /// The leak world of <paramref name="category"/> and <paramref name="charge"/> with an exceeding addition on 1 Mar (<paramref name="lb"/>, 12 lb on a
    /// 100 lb comfort-cooling charge exceeds; 130 lb on a 620 lb commercial charge exceeds), a leak on 2 Mar repaired 10 Mar, a held initial test 10 Mar,
    /// the starter job, and a held follow-up test on <paramref name="followUp"/> (default F = 24 Mar) by Dana.
    /// </summary>
    public static async Task<Sched> SchedWorldAsync(TestDatabase fx, string key, string category = Comfort, string charge = "100.000", string lb = "12.0000", bool alsoPlant2 = false,
        DateOnly? followUp = null, string ruleSet = "rule_84_106")
    {
        var l = await LeakWorldAsync(fx, "5" + key, category: category, charge: charge, ruleSet: ruleSet, alsoPlant2: alsoPlant2);
        var tx = await PostExceedingAsync(l, Date(3, 1), lb: lb);
        _ = tx;
        var ex = await OneExAsync(fx, l.Org, l.A);
        var leak = await LeakOkAsync(l.Dana, ex, Date(3, 2));
        Now = T(Date(3, 10), 10);
        await RepairedOkAsync(l.Dana, fx, l.Org, ex, leak, Date(3, 10));
        await TestOkAsync(l.Dana, ex, "initial_test", "held", Date(3, 10), leak);
        await Starter4Async(l.Org, T(Date(3, 10), 11));
        var f = followUp ?? F;
        Now = T(f, 11);
        var fu = await TestOkAsync(l.Dana, ex, "followup_test", "held", f, leak);
        return new Sched(l, ex, leak, fu, f);
    }

    /// <summary>The quarterly world of REF-48 AC3 to AC6 (RC-204: commercial refrigeration, 620 lb; 130 lb exceeds).</summary>
    public static Task<Sched> QuarterlyWorldAsync(TestDatabase fx, string key, bool alsoPlant2 = false) =>
        SchedWorldAsync(fx, key, Commercial, "620.000", "130.0000", alsoPlant2);

    public static Dictionary<string, object?> StartFields(Sched s, string band, string? overrideReason = null, string? lateReason = null, Guid? followUp = null) => new()
    {
        ["exceedance_record"] = s.Ex.ToString(), ["follow_up_entry"] = (followUp ?? s.FollowUp).ToString(), ["band"] = band, ["band_override_reason"] = overrideReason,
        ["late_reason"] = lateReason, ["appliance"] = s.A.ToString(),
    };

    public static Task<HttpResponseMessage> NewStartAsync(ApiClient c, Sched s, string band, string? overrideReason = null, string? lateReason = null, Guid? followUp = null) =>
        NewRecAsync(c, StartType, s.L.W.Plant1, s.A, StartFields(s, band, overrideReason, lateReason, followUp), "Inspection schedule start");

    /// <summary>The coordinator creates the start draft and signs it on <paramref name="on"/>; the record id.</summary>
    public static async Task<Guid> StartedAsync(TestDatabase fx, Sched s, R2Pack.Person coord, string band, DateOnly on, string? overrideReason = null, string? lateReason = null)
    {
        Now = T(on, 9);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await NewStartAsync(coord.Client, s, band, overrideReason, lateReason), "the start draft"));
        await SignRecOkAsync(fx, coord, rec, 1, "the coordinator signs the start");
        return rec;
    }

    public static Dictionary<string, object?> ReleaseFields(Guid start, bool attest = true, string? reason = "Four quarters reviewed with no exceeding result") => new()
    {
        ["schedule_start_record"] = start.ToString(), ["attestation"] = attest, ["release_reason"] = reason,
    };

    public static Task<HttpResponseMessage> NewReleaseAsync(ApiClient c, Sched s, Guid start, bool attest = true, string? reason = "Four quarters reviewed with no exceeding result") =>
        NewRecAsync(c, ReleaseType, s.L.W.Plant1, s.A, ReleaseFields(start, attest, reason), "Inspection schedule release");

    /// <summary>The release draft created and signed on <paramref name="on"/>; the raw sign answer and the record id.</summary>
    public static async Task<(HttpResponseMessage Res, Guid Record)> ReleaseAsync(TestDatabase fx, Sched s, R2Pack.Person coord, Guid start, DateOnly on, bool attest = true)
    {
        Now = T(on, 9);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await NewReleaseAsync(coord.Client, s, start, attest), "the release draft"));
        return (await SignRecAsync(fx, coord, rec), rec);
    }

    // ------------------------------------------------------------------------------------------- leak inspection (REF-49)

    public static Dictionary<string, object?> InspectionFields(Guid appliance, Guid technician, DateOnly on, bool certified = true, string? lateReason = null) => new()
    {
        ["appliance"] = appliance.ToString(), ["inspection_date"] = Ds(on), ["technician"] = technician.ToString(), ["inspected_all_visible_accessible"] = certified,
        ["late_reason"] = lateReason,
    };

    /// <summary>A leak inspection draft by <paramref name="c"/> with the methods as entries (default electronic detector); the record id.</summary>
    public static async Task<Guid> InspectionDraftAsync(ApiClient c, Guid site, Guid appliance, Guid technician, DateOnly on, bool certified = true, string[]? methods = null,
        string? lateReason = null)
    {
        var rec = await NewRecOkAsync(c, InspectionRecType, site, appliance, InspectionFields(appliance, technician, on, certified, lateReason), "the leak inspection draft");
        foreach (var m in methods ?? ["electronic_detector"]) await R12Rec.CreatedAsync(await MethodAsync(c, rec, m, on), $"method {m}");
        return rec;
    }

    public static Task<HttpResponseMessage> MethodAsync(ApiClient c, Guid record, string method, DateOnly on) =>
        R12Rec.EntryAsync(c, record, R12Rec.EntryBody("method", new() { ["value"] = method }, T(on, 9)));

    public static Task<HttpResponseMessage> PartNotInspectedAsync(ApiClient c, Guid record, string part, string category, DateOnly on, Guid? ald = null) =>
        R12Rec.EntryAsync(c, record, R12Rec.EntryBody("part_not_inspected", new() { ["note"] = part, ["category"] = category, ["ald_asset"] = ald?.ToString() }, T(on, 9)));

    /// <summary>Tanya creates and signs an inspection of <paramref name="appliance"/> on <paramref name="on"/> (Now = on 15:00); the record id.</summary>
    public static async Task<Guid> InspectedAsync(TestDatabase fx, LW l, R2Pack.Person tech, Guid appliance, DateOnly on)
    {
        Now = T(on, 15);
        var rec = await InspectionDraftAsync(tech.Client, l.W.Plant1, appliance, tech.Id, on);
        await SignRecOkAsync(fx, tech, rec, 1, $"{tech.Name} signs the inspection of {Ds(on)}");
        return rec;
    }

    // ------------------------------------------------------------------------------------------- PM instances and flags (V3)

    public sealed record Inst(Guid Id, string State, string Activated, string Next, string HardMax, string LastCompletion);

    /// <summary>The instances of <paramref name="asset"/> under the PMs whose completion_sources name <paramref name="sourceType"/> (and hard max <paramref name="hardMax"/>), oldest first.</summary>
    public static async Task<List<Inst>> InstancesAsync(TestDatabase fx, Guid org, Guid asset, string sourceType, int? hardMax = null)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT i.id::text, i.state, i.activated_local_date::text, coalesce(i.next_due_local_date::text, ''), coalesce(i.hard_max_due_local_date::text, ''),
                   coalesce(i.last_completion_local_date::text, '')
            FROM app.pm_instance i JOIN app.pm_schedule p ON p.org_id = i.org_id AND p.id = i.pm_schedule_id
            WHERE i.asset_id = @a AND coalesce(to_jsonb(p)->>'completion_sources', '') LIKE '%' || @t || '%'
              AND (@h::int IS NULL OR (to_jsonb(p)->>'hard_max_value')::numeric = @h) ORDER BY i.created_at, i.id
            """, ("a", asset), ("t", sourceType), ("h", (object?)hardMax ?? DBNull.Value)));
        return [.. rows.Select(r => r.Split('|')).Select(p => new Inst(Guid.Parse(p[0]), p[1], p[2], p[3], p[4], p[5]))];
    }

    public static async Task<List<Inst>> BandInstancesAsync(TestDatabase fx, Guid org, Guid asset, string band) =>
        await InstancesAsync(fx, org, asset, InspectionRecType, band == Quarterly ? 3 : 12);

    /// <summary>The one live (not retired) instance of the band (asserted one).</summary>
    public static async Task<Inst> LiveInstanceAsync(TestDatabase fx, Guid org, Guid asset, string band)
    {
        var all = await BandInstancesAsync(fx, org, asset, band);
        var live = all.Where(i => i.State != "retired").ToList();
        Assert.True(live.Count == 1, $"V3: one live {band} inspection instance on the appliance, found {live.Count}: {string.Join(" || ", all)}");
        return live[0];
    }

    public static Task<long> LiveFlagAsync(TestDatabase fx, Guid org, Guid asset, string flag) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.asset_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id
            WHERE f.asset_id = @a AND d.code = @c AND f.cleared_at IS NULL
            """, ("a", asset), ("c", flag));

    public static Task<long> FlagRowsAsync(TestDatabase fx, Guid org, Guid asset, string flag) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.asset_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id WHERE f.asset_id = @a AND d.code = @c
            """, ("a", asset), ("c", flag));

    public static Task<long> CompletedCyclesAsync(TestDatabase fx, Guid org, Guid instance) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_cycle WHERE instance_id = @i AND outcome = 'completed'", ("i", instance));

    /// <summary>GET /assets/{id}/inspection-schedule (V5).</summary>
    public static async Task<JsonObject> ScheduleReadAsync(ApiClient c, Guid asset) => await R9Calc.OkAsync(await c.GetAsync(SchedulePath(asset)), "GET the inspection schedule");

    // ------------------------------------------------------------------------------------------- ALD (REF-50, 51, 52)

    /// <summary>The organization's ALD class (pack_item_code refrigerant_ald, provisioned at switch-on; asserted one).</summary>
    public static async Task<Guid> AldClassAsync(TestDatabase fx, Guid org)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_class WHERE pack_item_code = @c", ("c", AldClass)));
        Assert.True(ids.Count == 1, $"spec 2.3: the switch-on provisioned the class {AldClass} once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The first value id of a pack config list (by pack item code, list code or name) whose code is <paramref name="code"/> (any value when null). H25 disclosed: app.config_list holds the pack list code in column code (M-R6b), not pack_item_code.</summary>
    public static async Task<Guid> ListValueIdAsync(TestDatabase fx, Guid org, string list, string? code = null)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.id::text FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE (coalesce(to_jsonb(l)->>'pack_item_code', '') = @l OR coalesce(to_jsonb(l)->>'code', '') = @l OR l.name_normalized = @l) AND (@c = '' OR v.code = @c) ORDER BY v.code
            """, ("l", list), ("c", code ?? string.Empty)));
        Assert.True(ids.Count > 0, $"spec 2.3: the pack list {list} has a value {code ?? "(any)"}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>An ALD asset (class refrigerant_ald) at a fresh location of the site, with type and install date (null leaves the date unset); the raw answer.</summary>
    public static async Task<HttpResponseMessage> NewAldAsync(TestDatabase fx, W w, string name, string? installDate, Guid? site = null, ApiClient? c = null, string type = "detects_refrigerant_in_air")
    {
        var loc = await RoomAsync(fx, w, site, "ALD room");
        var attrs = new List<object> { Attr(AldType, type, installDate ?? Ds(Date(1, 2))) };
        if (installDate is not null) attrs.Add(Attr(AldInstallDate, installDate, installDate));
        var body = ApplianceBody(w, loc, name, null, attributes: [.. attrs]);
        body["classId"] = await AldClassAsync(fx, w.Org);
        body["tag"] = "ALD-" + Hex(6).ToUpperInvariant();
        return await CreateAsync(c ?? w.Dana, body);
    }

    public static async Task<Guid> AldAsync(TestDatabase fx, W w, string name, string? installDate, Guid? site = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await NewAldAsync(fx, w, name, installDate, site), $"register the ALD {name}"));

    /// <summary>A coupling of the ALD to the appliance from <paramref name="from"/> (kind from ref_ald_coupling_kinds, note the covered portion).</summary>
    public static async Task<HttpResponseMessage> CoverAsync(TestDatabase fx, ApiClient c, Guid org, Guid ald, Guid appliance, string from, string? to = null, string note = "evaporator section only") =>
        await R9Calc.OpPostAsync(c, $"{R14.Assets}/{ald}/couplings", new Dictionary<string, object?>
        {
            ["partnerAssetId"] = appliance, ["startedOn"] = from, ["endedOn"] = to, ["couplingKindValueId"] = await ListValueIdAsync(fx, org, CouplingKindsList), ["note"] = note,
        });

    public static Dictionary<string, object?> AldRecordFields(Guid ald, Guid performer, DateOnly on) => new()
    {
        ["performed_on"] = Ds(on), ["performed_by"] = performer.ToString(), ["method_note"] = "Bump test with reference gas (QA)", ["asset"] = ald.ToString(),
    };

    /// <summary>The technician signs an ALD audit or calibration record dated <paramref name="on"/> (Now = <paramref name="now"/> or on 15:00); the record id.</summary>
    public static async Task<Guid> AldRecordAsync(TestDatabase fx, W w, R2Pack.Person tech, Guid ald, string type, DateOnly on, DateTimeOffset? now = null)
    {
        Now = now ?? T(on, 15);
        var rec = await NewRecOkAsync(tech.Client, type, w.Plant1, ald, AldRecordFields(ald, tech.Id, on), $"the {type} draft");
        await SignRecOkAsync(fx, tech, rec, 1, $"{tech.Name} signs the {type}");
        return rec;
    }

    public static Dictionary<string, object?> AlertFields(Guid appliance, DateTimeOffset at, string location = "Machine room, east wall sensor 2") => new()
    {
        ["appliance"] = appliance.ToString(), ["alert_at"] = Iso(at), ["location"] = location,
    };

    public static Task<HttpResponseMessage> ResolveAsync(ApiClient c, Guid alert, string reason, Guid? run = null, Guid? repair = null, string? note = null, string? op = null) =>
        R9Calc.OpPostAsync(c, ResolvePath(alert), new Dictionary<string, object?> { ["closeReason"] = reason, ["calcRunId"] = run, ["repairWorkOrderId"] = repair, ["note"] = note }, op);

    // ------------------------------------------------------------------------------------------- plan and requests (REF-53, 54, 57)

    public static Dictionary<string, object?> PlanFields(Guid ex, Guid appliance, Guid official, string option = "retrofit", DateOnly? required = null, string mode = "in_product",
        Guid? signedCopy = null, bool commitment = true) => new()
    {
        ["exceedance_record"] = ex.ToString(), ["appliance"] = appliance.ToString(), ["option"] = option, ["required_date"] = required is { } r ? Ds(r) : null,
        ["new_refrigerant_type"] = option == "retrofit" ? "R-448A" : null, ["new_full_charge_lb"] = option == "retrofit" ? "95.000" : null,
        ["recovered_refrigerant_plan"] = "Recover to a certified reclaimer cylinder", ["retired_appliance_plan"] = option == "retire" ? "Dismantle and recycle the condensing unit" : null,
        ["completion_target_date"] = null, ["leaks_repaired_commitment"] = commitment, ["authorized_official"] = official.ToString(), ["signature_mode"] = mode,
        ["signed_copy"] = signedCopy?.ToString(),
    };

    /// <summary>The plan_trigger entry on the exceedance (kind from ref_plan_trigger_kinds, date) by <paramref name="c"/>.</summary>
    public static Task<HttpResponseMessage> PlanTriggerAsync(ApiClient c, Guid ex, string kind, DateOnly on, string? op = null) =>
        R12Rec.EntryAsync(c, ex, R12Rec.EntryBody("plan_trigger", new() { ["trigger_kind"] = kind, ["trigger_date"] = Ds(on) }, T(on, 9)), op);

    /// <summary>A procedure step entry on the plan draft.</summary>
    public static Task<HttpResponseMessage> StepAsync(ApiClient c, Guid plan, string text, DateOnly on) =>
        R12Rec.EntryAsync(c, plan, R12Rec.EntryBody("procedure_step", new() { ["text"] = text }, T(on, 9)));

    // ------------------------------------------------------------------------------------------- chronic leakers (REF-55)

    public static Task<HttpResponseMessage> ChronicRunAsync(ApiClient c, Guid site, int year, string mode = "record", string? op = null) =>
        R9Calc.OpPostAsync(c, ChronicRuns, new Dictionary<string, object?> { ["siteId"] = site, ["year"] = year, ["mode"] = mode }, op);

    public static async Task<JsonObject[]> ChronicRowsAsync(ApiClient c, Guid site, int year) => await R9Calc.ListAsync(c, $"{Chronic}?siteId={site}&year={year}");

    // ------------------------------------------------------------------------------------------- data package (REF-56)

    public static Dictionary<string, object?> PackageBody(Guid record) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = DataPackage, ["packetKind"] = DataPackage, ["entityId"] = record, ["packRecordId"] = record,
        ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null, ["cover"] = true,
    };

    public static Task<HttpResponseMessage> PackageAsync(ApiClient c, Guid record, string? op = null) => R9Calc.OpPostAsync(c, R2Pack.Exports, PackageBody(record), op);

    /// <summary>Requests the data package, runs the export queue (bounded) and answers the job and the ZIP entries (null when it did not get ready).</summary>
    public static async Task<(Guid Id, JsonObject Job, Dictionary<string, byte[]>? Zip)> PackageZipAsync(Guid org, ApiClient c, Guid record)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await PackageAsync(c, record), "request the data package"));
        JsonObject job = [];
        for (var i = 0; i < 6; i++)
        {
            await R7.RunQueueAsync(org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{R2Pack.Exports}/{id}"), "GET the data package job");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        if (!Run6.R4Fix.IsReady(job)) return (id, job, null);
        var res = await c.GetAsync($"{R2Pack.Exports}/{id}/file");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the data package file: 200, got {(int)res.StatusCode}");
        return (id, job, await Run6.R4Fix.UnzipAsync(await res.Content.ReadAsByteArrayAsync()));
    }

    public static string ZipText(Dictionary<string, byte[]> zip) => string.Join("\n", zip.Select(z => Encoding.UTF8.GetString(z.Value)));

    // ------------------------------------------------------------------------------------------- retire (REF-58)

    public static async Task<int> RowVersionOfAsync(ApiClient c, Guid asset) => (int)(await R9Calc.OkAsync(await c.GetAsync($"{R14.Assets}/{asset}"), "GET the asset"))["rowVersion"]!;

    public static async Task<HttpResponseMessage> RetireAssetAsync(ApiClient c, Guid asset, string? children = null, string reason = "Circuit replaced by the new rack") =>
        await R9Calc.OpPostAsync(c, RetirePath(asset), new Dictionary<string, object?>
        {
            ["reasonText"] = reason, ["children"] = children, ["rowVersion"] = await RowVersionOfAsync(c, asset), ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        });

    public static Task<HttpResponseMessage> DecideBlockerAsync(ApiClient c, Guid asset, string kind, Guid blocker, string decision, string? reason = "Closed by the owner at retirement", string forAction = "retire") =>
        R9Calc.OpPostAsync(c, DecisionsOf(asset), new Dictionary<string, object?> { ["blockerKind"] = kind, ["blockerId"] = blocker, ["decision"] = decision, ["reason"] = reason, ["forAction"] = forAction });

    public static async Task<JsonObject[]> BlockersAsync(ApiClient c, Guid asset)
    {
        var j = await R9Calc.OkAsync(await c.GetAsync(BlockersPath(asset)), "GET the retire blockers");
        return Arr(j, "blockers");
    }

    // ------------------------------------------------------------------------------------------- non-persons

    /// <summary>An API key with the widest scopes a key may hold sends <paramref name="method"/> <paramref name="path"/>; the raw answer.</summary>
    public static async Task<HttpResponseMessage> KeySend5Async(TestDatabase fx, LW l, HttpMethod method, string path, object? body = null)
    {
        var http = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "refrigerant.edit", "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit",
            "calculations.view");
        var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await http.SendAsync(req);
    }

    /// <summary>
    /// F1430 (= F1105, Developer refinement: a person behind a refused source meets visibility first, a non-person kind the guard first): each non-person calls <paramref name="type"/>.<paramref name="method"/>
    /// on an existing record: the rule, AI and API-key sources are 403 regulated_action_person_only; the refused import and sync sources, which
    /// cannot see the record, get the unknown 404 first (NotFoundException or a coded 404). Callers assert that nothing was written.
    /// </summary>
    /// <remarks>Run 14 R6 (F1463, disclosed): <paramref name="granted"/>, when given, is the actor id of the non-user-backed kinds (a user holding grants at
    /// the record's site), so they see the record and reach the person-only refusal; the user-backed import and sync keep an id with no grant.</remarks>
    public static async Task NonPersonsRefusedOrHiddenAsync(Guid org, string type, string method, object? request, Guid[] ids, string what, Guid? granted = null,
        ActorKind? skip = null)
    {
        // Run 14 R7 (QA H30, FXR6-6, disclosed test-support change): the status route loads the record under visibility FIRST for every actor kind
        // (F1064 order, PackRecordService.ChangeStatusAsync), so a non-person whose id holds no grant at the record's site meets the unknown 404, not
        // the person-only 403; a forgotten granted argument would silently turn the asserted 403 into a 404. For ChangeStatusAsync it is required.
        Assert.False(method == "ChangeStatusAsync" && granted is null,
            $"{what}: FXR6-6: NonPersonsRefusedOrHiddenAsync on the status route needs the granted actor id (a user with grants at the record's site)");
        foreach (var (kind, source) in new[]
                 {
                     (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.ServiceAccount, "api"), (ActorKind.SystemJob, "import_batch"), (ActorKind.User, "import_batch"),
                     (ActorKind.User, "sync"),
                 })
        {
            if (skip == kind) continue; // H27 (F1463): a caller proves this actor kind its own way (a real service account through its key)
            var userBacked = kind == ActorKind.User && source is "import_batch" or "sync";
            var ex = await R12Rec.InvokeAsync(org, kind, !userBacked && granted is { } g ? g : Guid.CreateVersion7(), source, type, method, request, ids);
            // F1430 applies to the user-backed import and sync replays (a user id with no grant at the record's site); a system-job import is person-only 403
            if (kind == ActorKind.User && source is "import_batch" or "sync")
                Assert.True(IsHidden(ex), $"{what}: {kind}/{source} cannot see the record: the unknown 404 first (F1430): {R12Rec.Show(ex)}");
            else
                Assert.True(Is403(ex, PersonOnly), $"{what}: {kind}/{source} is refused regulated_action_person_only: {R12Rec.Show(ex)}");
        }
    }

    public static bool IsHidden(Exception? ex) => ex is NotFoundException || ex is CodedException { Status: 404 };

    public static string Y0 => Date(1, 1).Year.ToString(CultureInfo.InvariantCulture);
}
