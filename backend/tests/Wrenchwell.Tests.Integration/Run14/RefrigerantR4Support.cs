using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4 QA helpers (QA H17; Pack C round R4: REF-36 to REF-47; Functional Spec Refrigerant R4 sections 2 to 11; R3 hand-off H1 to H7;
/// Addendum RR11, RR12, RR14 to RR17, RC1, RC6 to RC8, RC12, RC14, RC16), written red first before the round exists: every new route is JSON
/// over HTTP, every new column is read through to_jsonb(row)->>'name' (so a missing column reads null, never a 42703), every new type is found
/// by name, so the classes compile against the R3 head b9ca1702. Synthetic data only. Builds on R14 (worlds, people, clock, posts), R14R2
/// (leak-rate world, posts, corrections, runs) and R14R3 (clock rows, review tasks, mothball, notices). QA seams (each lives here once; the
/// Developer builds to them or raises them at Gate 4):
/// U1. Time: R14.Date(month, day) of the scenario year Y (the entries' "2027" is Y, "2026" is Y - 1, "2028" is Y + 1); posts at T(date) (10:00
///     America/Chicago) with the clock five minutes later (R14R2.PostAtAsync). The world is R14R2.LeakWorldAsync (annualizing, comfort cooling,
///     full charge 100.000, rule set 84.106, the 84 set approved): an addition of 12 lb on first use is 12.00 percent and exceeds (R3), 3 lb does
///     not. NO stand-in record and NO test locator: R4's real IExceedanceRecordLocator answers (R3 T6 is retired for R4 classes).
/// U2. The exceedance record (spec 2.2, M-numbers from M236, RC16; H16 writes them in parallel): a pack record of record type
///     refrigerant_exceedance whose new column app.pack_record.source_ref is 'exceedance:&lt;appliance id&gt;:&lt;root run id&gt;' (H3, write-once).
///     Header fields in app.pack_record.fields: appliance, calc_run_id, root_run_id, transaction_id, rate_percent_exact, rate_display, threshold,
///     exceedance_date, rule_set, late_discovered, shutdown_required, repair_work_order_id, chain_state. Entries are app.pack_record_entry kinds
///     leak, initial_test, followup_test, addition_warning, decision, outcome, plan_trigger (R5 layout v2) with the spec 2.2 fields.
/// U3. The chain's clocks are review-task clocks whose task subject is the exceedance record (R3 T7 ClocksAsync, Subject = the task's subject);
///     new clock columns (M-numbers per U2) variant, late_discovered, closed_reason_kind, start_record_review_since, second_input_local_date;
///     clock correction rows app.work_order_clock_correction gain kind and cause; extension rows app.work_order_clock_extension gain status
///     recorded, source_pack_record_id, submitted_on, request_clock_id. Tables named by the spec, no new table (spec 2.4).
/// U4. Work orders (RR15): app.work_order of the repair id pre-allocated on the record; its type is the work_order_type_setting whose new
///     pack_item_code is ref_repair or ref_inspection (M256 of the spec), its template app.work_order_template with pack_item_code
///     ref_leak_repair, ref_leak_inspection, ref_initial_test or ref_followup_test; no app.work_order_assignment row (D5, unassigned).
/// U5. Routes (spec 5): POST/GET /refrigerant/exceedances, GET /refrigerant/exceedances/{id} (U7), POST .../{id}/decisions {decisionKind,
///     decision (approved | rejected), reason, clockIds?}, POST .../{id}/work-orders {templateCode, id?, leakEntryId?}, GET /refrigerant/confirm-
///     tasks {items:[{taskId, applianceId, runId, rootRunId, text}]}, POST /refrigerant/confirm-tasks/{taskId}/dismiss {reason}, POST /clocks/
///     instances/{id}/corrections {newStartLocalDate, reason}, POST /clocks/instances/{id}/variant {variant, reason}, POST .../{id}/extension-
///     requests {condition, estimatedCompletionOn?, reasons?}, GET /refrigerant/extension-requests/{id}, POST .../{id}/delivery {promisedOn?,
///     deliveredOn?}, .../estimate-changes {newEstimateOn, reason}, .../submissions {submissionKind, submittedOn, channel, epaNoticeOn?, note?,
///     estimatedCompletionOn?}. Every POST carries X-Client-Operation-Id (RequiresOperationId().ReplayCreatedAsOk(): 201 then 200 replayed).
///     Leak and test entries use the existing POST /pack-records/{id}/entries {entryKind, fields, occurredAt, refEntryId} and PATCH
///     .../entries/{entryId}/status {status, reason, rowVersion, fields}. The core extension of a review-task clock is the as-built
///     POST /reviews/tasks/{taskId}/extensions (the entries' "POST /clocks/instances/{id}/extensions" does not exist on disk, finding).
/// U6. Person-only (spec 10): the services are found by name through R12Rec.InvokeAsync: ExceedanceService.GetOrCreateAsync, DecideAsync,
///     CreateWorkOrderAsync and DismissConfirmTaskAsync; ClockCorrectionService.CorrectSubjectClockAsync; ClockVariantService.ChangeVariantAsync;
///     ExtensionRequestService.RecordSubmissionAsync. A non-person is refused 403 regulated_action_person_only and
///     refrigerant.exceedance.action_refused survives the rolled-back unit (own transaction).
/// U7. The detail read GET /refrigerant/exceedances/{id}: {id, applianceId, calcRunId, rootRunId, transactionId, exceedanceDate, lateDiscovered,
///     shutdownRequired, repairWorkOrderId, chainState, sourceRef, leaks[], tests[], warnings[], clocks[{clockId, templateCode, status,
///     startLocalDate, dueLocalDate, originalDueLocalDate, siteTzId, daysLeft, variant, startEvent, contentVersion, citation, effectiveFrom,
///     length, pauses[], extensions[], changes[{kind, actorKind, actorId, at, reason, oldValue, newValue}], links{calculationRunId,
///     transactionId}}], workOrders[{id, role, templateCode, assigneeId}], outcome{state, anchor, asOf, decidedBy}, originalPeriodExceptions
///     [{leakEntryId, kind, originalDue, missedOn}], extensionRequests[], decisions[], restoreGap}. The list GET /refrigerant/exceedances
///     answers {items:[{id, applianceId, outcome, overdue, lateDiscovered}]}.
/// U8. Jobs (spec 4.2, 4.7): Worker types found by name with a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken) whose name
///     contains ExceedanceRestatement, ExceedanceCandidate or OverdueClock (any suffix), run on R4's own job services (AddWrenchwell plus the
///     R9Clk mutable clock, the REAL locator).
/// U9. Reminder claims (spec 4.7): app.reminder_log rows item_type 'clock', item_id = the clock, threshold 'overdue:&lt;n&gt;' (the spec's key
///     overdue:&lt;clock id&gt;:&lt;n&gt; does not fit the 40-character threshold CHECK, so the clock id is item_id; finding).
/// U10. Content (RC1): pack and content version 1.0.3 (R4; the spec's 1.0.4 is superseded by RC1). Lengths and caps in tests come from the
///     shipped file (30 and 120 days, cap 180 and 270, 30 days after delivery, 12 months), never typed as a literal source number.
/// U11. F1398 (QA H18, ruling 2026-11-24): app.work_order_clock_correction.corrected_by stays NOT NULL (a correction of a regulated start or
///     due is always a person's act). The restatement job never moves a clock: in case (a) it flags the chain (start_record_review_since),
///     opens one task for the roles, notifies ref_clock_under_review and writes start_record_changed (case a); a person with refrigerant.approve
///     then posts decisionKind start_record_move (decision approved, reason 10 to 500) on POST .../{id}/decisions, which moves every open clock
///     of the chain through CorrectSubjectClockAsync (kind start_record, cause restatement:&lt;refrigerant_restatement id&gt;, corrected_by the
///     person), clears the flag, writes clocks.clock.start_corrected naming the person and notifies ref_clock_start_corrected; a second
///     start_record_move is 409 already_decided. The decision_kind list of spec 2.2 gains start_record_move (seam S1, Gate 4).
/// </summary>
public static class R14R4
{
    public const string ContentVersionR4 = "1.0.6"; // Run 14 R5 (H25, disclosed): the cumulative shipped file is 1.0.4 from R5 (RC1); Run 14 R6 (H29, disclosed): 1.0.5 from R6; Run 14 R7 (H32, disclosed): 1.0.6 from R7

    // ------------------------------------------------------------------------------------------- routes (U5)

    public const string Exceedances = Refr + "/exceedances";
    public const string ConfirmTasks = Refr + "/confirm-tasks";
    public const string Requests = Refr + "/extension-requests";

    public static string ExPath(Guid id) => $"{Exceedances}/{id}";

    public static string DecisionsPath(Guid id) => $"{ExPath(id)}/decisions";

    public static string ExWorkOrdersPath(Guid id) => $"{ExPath(id)}/work-orders";

    public static string ExRequestsPath(Guid id) => $"{ExPath(id)}/extension-requests";

    public static string DismissPath(Guid task) => $"{ConfirmTasks}/{task}/dismiss";

    public static string RequestPath(Guid id) => $"{Requests}/{id}";

    public static string CorrectionsPath(Guid clock) => $"{Instances}/{clock}/corrections";

    public static string VariantPath(Guid clock) => $"{Instances}/{clock}/variant";

    public static string ReviewExtensionPath(Guid task) => $"{ReviewTasks}/{task}/extensions";

    // ------------------------------------------------------------------------------------------- content codes (spec 2.1)

    public const string ExceedanceType = "refrigerant_exceedance";
    public const string RequestType = "refrigerant_extension_request";
    public const string ConfirmTemplate = "ref.exceedance_confirm";
    public const string RepairType = "ref_repair";
    public const string InspectionType = "ref_inspection";
    public const string LeakRepairTpl = "ref_leak_repair";
    public const string LeakInspectionTpl = "ref_leak_inspection";
    public const string InitialTestTpl = "ref_initial_test";
    public const string FollowupTestTpl = "ref_followup_test";
    public const string ShutdownVariant = "industrial_process_shutdown";
    public const string OverdueHoursKey = "refrigerant.overdue_repeat_hours";
    public const string Components = "components_unavailable";
    public const string OtherLaw = "other_law_makes_repair_impossible";

    // notification types (spec 2.1)
    public const string CreatedNotice = "ref_exceedance_created";
    public const string ConfirmNotice = "ref_confirm_exceedance";
    public const string StartCorrectedNotice = "ref_clock_start_corrected";
    public const string UnderReviewNotice = "ref_clock_under_review";
    public const string OverdueNotice = "ref_clock_overdue";
    public const string OutcomeFailedNotice = "ref_outcome_failed";
    public const string AddedBeforeTestNotice = "ref_addition_before_test";

    // tiles and sources (spec 2.1, 4.5)
    public const string OverdueTile = "refrigerant.overdue_clocks";
    public const string AddedBeforeTestTile = "refrigerant.added_before_test";
    public const string OriginalPeriodTile = "refrigerant.original_period_exceptions";
    public const string ClockBoard = "pack_clock_board";
    public const string ExceedanceSource = "pack_refrigerant_exceedances";
    public const string OriginalPeriodSource = "pack_original_period_exceptions";

    // ------------------------------------------------------------------------------------------- events (spec 7)

    public const string ExCreated = "refrigerant.exceedance.created";
    public const string ConfirmTaskOpened = "refrigerant.exceedance.confirm_task_opened";
    public const string ConfirmDismissed = "refrigerant.exceedance.confirm_dismissed";
    public const string StartRecordChanged = "refrigerant.exceedance.start_record_changed";
    public const string DecisionRecorded = "refrigerant.exceedance.decision_recorded";
    public const string AdditionFlagged = "refrigerant.exceedance.addition_flagged";
    public const string FollowupPassed = "refrigerant.exceedance.followup_passed";
    public const string FollowupFailed = "refrigerant.exceedance.followup_failed";
    public const string OutcomeFailed = "refrigerant.exceedance.outcome_failed";
    public const string ActionRefused = "refrigerant.exceedance.action_refused";
    public const string RequestCreated = "refrigerant.extension.request_created";
    public const string DeliveryRecorded = "refrigerant.extension.delivery_recorded";
    public const string EstimateChanged = "refrigerant.extension.estimate_changed";
    public const string SubmissionRecorded = "refrigerant.extension.submission_recorded";
    public const string ExtensionRecorded = "clocks.extension.recorded";
    public const string StartCorrected = "clocks.clock.start_corrected";
    public const string StartUnderReview = "clocks.clock.start_under_review";
    public const string StartReviewCleared = "clocks.clock.start_review_cleared";
    public const string NotApplicable = "clocks.clock.not_applicable";
    public const string VariantChanged = "clocks.clock.variant_changed";
    public const string PlanTriggerRecorded = "refrigerant.exceedance.plan_trigger_recorded";

    public static readonly string[] R4Events =
    [
        ExCreated, ConfirmTaskOpened, ConfirmDismissed, StartRecordChanged, DecisionRecorded, AdditionFlagged, FollowupPassed, FollowupFailed, OutcomeFailed, ActionRefused,
        RequestCreated, DeliveryRecorded, EstimateChanged, SubmissionRecorded, ExtensionRecorded, StartCorrected, StartUnderReview, StartReviewCleared, NotApplicable,
        VariantChanged, PlanTriggerRecorded,
    ];

    // error codes (spec 5)
    public const string RunNotExceeds = "run_not_exceeds";
    public const string AlreadyDecidedCode = "already_decided";
    public const string OpenDuplicate = "open_duplicate";
    public const string NoVariantOnVersion = "no_variant_on_version";
    public const string BeyondCap = "beyond_cap";
    public const string DuplicateSubmission = "duplicate_submission";
    public const string LeaksUnresolved = "leaks_unresolved";
    public const string NoEpaNotice = "no EPA notice recorded";

    // ------------------------------------------------------------------------------------------- world and people (U1)

    /// <summary>The R4 world: the R2 leak world (key prefixed "4") with Plant 2 switched on when asked (Ravi's site).</summary>
    public static Task<LW> WorldR4Async(TestDatabase fx, string key, bool alsoPlant2 = false, string[]? approve = null, string ruleSet = "rule_84_106") =>
        LeakWorldAsync(fx, "4" + key, alsoPlant2: alsoPlant2, approve: approve, ruleSet: ruleSet);

    /// <summary>Marcus Reyes: the Technician baseline at Plant 1 (refrigerant view and create, RR27).</summary>
    public static Task<R2Pack.Person> MarcusAsync(TestDatabase fx, LW l, string who = "Marcus") => TomasAsync(fx, l.W, who);

    /// <summary>Tom Becker: a planner at Plant 1 with work_orders.create, pack_records.sign and refrigerant view and create, NO refrigerant.approve or edit.</summary>
    public static Task<R2Pack.Person> TomAsync(TestDatabase fx, LW l) =>
        WithVerbsAsync(fx, l.W, "Tom", [l.W.Plant1], "refrigerant.view", "refrigerant.create", "work_orders.view", "work_orders.create", "pack_records.view", "pack_records.create",
            "pack_records.edit", "pack_records.sign", "assets.view", "clocks.view");

    /// <summary>Elena Marsh: a coordinator at Plant 1 with every refrigerant verb plus clocks view and administer and work order create.</summary>
    public static Task<R2Pack.Person> ElenaAsync(TestDatabase fx, LW l, string who = "Elena") =>
        WithVerbsAsync(fx, l.W, who, [l.W.Plant1], [.. CoordinatorVerbs, "clocks.view", "clocks.administer", "work_orders.view", "work_orders.create", "pack_records.sign"]);

    /// <summary>Ravi Shah: the same verbs as Elena but only at Plant 2 (the world must switch Plant 2 on).</summary>
    public static Task<R2Pack.Person> RaviAsync(TestDatabase fx, LW l) =>
        WithVerbsAsync(fx, l.W, "Ravi", [l.W.Plant2], [.. CoordinatorVerbs, "clocks.view", "clocks.administer", "work_orders.view", "work_orders.create"]);

    // ------------------------------------------------------------------------------------------- exceedance (U2)

    public static string SourceRef(Guid appliance, Guid root) => $"exceedance:{appliance:D}:{root:D}";

    /// <summary>An exceeding addition (12 lb, R3 ExceedAsync) on <paramref name="d"/>; the transaction id.</summary>
    public static async Task<Guid> PostExceedingAsync(LW l, DateOnly d, ApiClient? c = null, string? op = null, Guid? appliance = null, string lb = "12.0000", int hour = 10) =>
        TxId(await ExceedAsync(l, T(d, hour), appliance, lb, c, op));

    /// <summary>"id|source_ref|fields json|status" of the organization's exceedance records (database truth, U2), oldest first.</summary>
    public static Task<List<string>> ExRowsAsync(TestDatabase fx, Guid org, Guid? appliance = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.id::text, coalesce(to_jsonb(r)->>'source_ref', ''), r.fields::text, r.status
            FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.code = @t AND (@a::uuid IS NULL OR r.asset_id = @a OR r.fields->>'appliance' = @a::text) ORDER BY r.created_at, r.id
            """, ("t", ExceedanceType), ("a", (object?)appliance ?? DBNull.Value)));

    public static async Task<long> ExCountAsync(TestDatabase fx, Guid org, Guid? appliance = null) => (await ExRowsAsync(fx, org, appliance)).Count;

    /// <summary>The one exceedance record of <paramref name="appliance"/> (asserted one).</summary>
    public static async Task<Guid> OneExAsync(TestDatabase fx, Guid org, Guid appliance)
    {
        var rows = await ExRowsAsync(fx, org, appliance);
        Assert.True(rows.Count == 1, $"spec 3.1 / REF-38: one refrigerant_exceedance record for the appliance, found {rows.Count}");
        return Guid.Parse(rows[0].Split('|')[0]);
    }

    /// <summary>A header field of the record (app.pack_record.fields).</summary>
    public static Task<string> FieldAsync(TestDatabase fx, Guid org, Guid record, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT fields->>@f FROM app.pack_record WHERE id = @r), '')", ("f", code), ("r", record)));

    public static Task<string> SourceRefOfAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT to_jsonb(r)->>'source_ref' FROM app.pack_record r WHERE id = @r), '')", ("r", record)));

    /// <summary>The root run id of the current exceeding run of <paramref name="tx"/> (R2 P4; the root of a first run is itself).</summary>
    public static async Task<Guid> RootOfAsync(TestDatabase fx, Guid org, Guid appliance, Guid tx)
    {
        var run = RunOf(await OneCurrentAsync(fx, org, appliance, tx, Annualized));
        return await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT coalesce((SELECT coalesce(to_jsonb(r)->>'root_run_id', r.id::text)::uuid FROM app.calc_run r WHERE r.id = @r), @r)", ("r", run)));
    }

    // ------------------------------------------------------------------------------------------- clocks (U3)

    public sealed record XClock(Guid Id, string Code, string Status, string Start, string Due, string Variant, bool LateDiscovered, string ClosedReasonKind, string ReviewSince,
        string SecondInput, Guid Task, string Subject);

    /// <summary>The review-task clocks whose task subject is <paramref name="record"/> (or every ref8 clock when null), with the R4 columns (to_jsonb, U3).</summary>
    public static async Task<List<XClock>> ChainAsync(TestDatabase fx, Guid org, Guid? record = null)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT k.id::text, t.code, coalesce(k.deadline_status, ''), coalesce(k.start_local_date::text, ''), coalesce(k.due_local_date::text, ''),
                   coalesce(to_jsonb(k)->>'variant', ''), coalesce(to_jsonb(k)->>'late_discovered', 'false'), coalesce(to_jsonb(k)->>'closed_reason_kind', ''),
                   coalesce(to_jsonb(k)->>'start_record_review_since', ''), coalesce(to_jsonb(k)->>'second_input_local_date', ''), coalesce(r.id::text, '00000000-0000-0000-0000-000000000000'),
                   coalesce(r.subject_id::text, k.subject_id::text, '')
            FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            LEFT JOIN app.review_task r ON r.org_id = k.org_id AND r.clock_id = k.id
            WHERE k.rule_type = 'deadline' AND t.code LIKE 'ref8%' AND (@rec::uuid IS NULL OR r.subject_id = @rec) ORDER BY k.created_at, k.id
            """, ("rec", (object?)record ?? DBNull.Value)));
        return [.. rows.Select(r => r.Split('|', 12)).Select(p => new XClock(Guid.Parse(p[0]), p[1], p[2], p[3], p[4], p[5], p[6] == "true", p[7], p[8], p[9], Guid.Parse(p[10]), p[11]))];
    }

    public static async Task<XClock> ChainClockAsync(TestDatabase fx, Guid org, Guid record, string code)
    {
        var all = await ChainAsync(fx, org, record);
        var hit = all.Where(k => k.Code == code).ToList();
        Assert.True(hit.Count == 1, $"one {code} clock on the exceedance record, found {hit.Count}: {string.Join(" || ", all.Select(k => $"{k.Code} {k.Status} {k.Start}->{k.Due}"))}");
        return hit[0];
    }

    public static Task<long> ClockRowCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock");

    /// <summary>"kind|old start|old due|new start|new due|cause|reason|actor|old variant|new variant" of a clock's correction rows (U3; M240 typed
    /// old_variant and new_variant, QA H18), oldest first. The actor is corrected_by, always a person (F1398).</summary>
    public static Task<List<string>> CorrectionsAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(to_jsonb(x)->>'kind', 'start'), x.old_start_local_date::text, x.old_due_local_date::text, x.new_start_local_date::text, x.new_due_local_date::text,
                   coalesce(to_jsonb(x)->>'cause', ''), x.reason, x.corrected_by::text, coalesce(to_jsonb(x)->>'old_variant', ''), coalesce(to_jsonb(x)->>'new_variant', '')
            FROM app.work_order_clock_correction x WHERE x.clock_id = @k ORDER BY x.recorded_at, x.id
            """, ("k", clock)));

    /// <summary>"status|new due|source record|submitted_on|decided_by|cap_local_date|request_clock_id" of a clock's extension rows (U3; M239, QA H18).</summary>
    public static Task<List<string>> ExtensionsAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT e.status, e.new_due_local_date::text, coalesce(to_jsonb(e)->>'source_pack_record_id', ''), coalesce(to_jsonb(e)->>'submitted_on', ''), coalesce(e.decided_by::text, ''),
                   coalesce(to_jsonb(e)->>'cap_local_date', ''), coalesce(to_jsonb(e)->>'request_clock_id', '')
            FROM app.work_order_clock_extension e WHERE e.clock_id = @k ORDER BY e.created_at
            """, ("k", clock)));

    /// <summary>"state|outcome" of the review task that hosts <paramref name="clock"/>.</summary>
    public static Task<string> TaskStateAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT state || '|' || coalesce(outcome, '') FROM app.review_task WHERE clock_id = @k), '')", ("k", clock)));

    /// <summary>The open review tasks of the template <paramref name="code"/> (database truth).</summary>
    public static Task<List<string>> TasksOfAsync(TestDatabase fx, Guid org, string code, string state = "open") =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.id::text, r.subject_kind, coalesce(r.subject_id::text, ''), coalesce(r.outcome, '') FROM app.review_task r JOIN app.review_task_template t ON t.org_id = r.org_id AND t.id = r.template_id
            WHERE t.code = @c AND (@s = '' OR r.state = @s) ORDER BY r.created_at
            """, ("c", code), ("s", state)));

    /// <summary>The clock's paused_total_days (database truth; 0 when absent).</summary>
    public static Task<long> PausedTotalAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.CountAsync(org, "SELECT coalesce((SELECT coalesce((to_jsonb(k)->>'paused_total_days')::bigint, 0) FROM app.work_order_clock k WHERE k.id = @k), 0)", ("k", clock));

    // ------------------------------------------------------------------------------------------- work orders (U4)

    /// <summary>"id|type pack item|template pack item|status|due|assignments|source" of the work orders the record links (any role) or of <paramref name="ids"/>.</summary>
    public static Task<List<string>> OrdersAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT w.id::text, coalesce(to_jsonb(s)->>'pack_item_code', ''), coalesce(to_jsonb(tp)->>'pack_item_code', ''), w.status, coalesce(w.due_date::text, ''),
                   (SELECT count(*) FROM app.work_order_assignment a WHERE a.org_id = w.org_id AND a.work_order_id = w.id)::text, coalesce(l.role, '')
            FROM app.pack_record_link l JOIN app.work_order w ON w.org_id = l.org_id AND w.id = l.target_id
            LEFT JOIN app.work_order_type_setting s ON s.org_id = w.org_id AND s.type_value_id = w.type_id
            LEFT JOIN app.work_order_template tp ON tp.org_id = w.org_id AND tp.id = w.work_order_template_id
            WHERE l.pack_record_id = @r AND l.link_kind = 'work_order' AND l.ended_at IS NULL ORDER BY w.created_at
            """, ("r", record)));

    public static Task<long> OrderCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order");

    public static Task<long> LinkCountAsync(TestDatabase fx, Guid org, Guid record, string? role = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND ended_at IS NULL AND (@role = '' OR role = @role)", ("r", record), ("role", role ?? string.Empty));

    // ------------------------------------------------------------------------------------------- entries (spec 2.2)

    public static Dictionary<string, object?> LeakFields(string? location = "Condenser coil, row 3 return bend", string? component = "condenser", DateOnly? identified = null,
        bool significant = false, bool noMoreTime = false, string? failureCode = null) => new()
    {
        ["location"] = location, ["component"] = component, ["failure_code"] = failureCode, ["identified_on"] = identified is { } d ? Ds(d) : null,
        ["significant_contributor"] = significant, ["no_more_time_needed"] = noMoreTime,
    };

    public static Task<HttpResponseMessage> LeakAsync(ApiClient c, Guid record, Dictionary<string, object?> fields, DateOnly on, string? op = null) =>
        R12Rec.EntryAsync(c, record, R12Rec.EntryBody("leak", fields, T(on, 9)), op);

    public static async Task<Guid> LeakOkAsync(ApiClient c, Guid record, DateOnly on, Dictionary<string, object?>? fields = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await LeakAsync(c, record, fields ?? LeakFields(identified: on), on), "add a leak entry"));

    /// <summary>A test entry (initial_test or followup_test) on <paramref name="on"/> at <paramref name="hour"/> site time; the raw answer.</summary>
    public static Task<HttpResponseMessage> TestAsync(ApiClient c, Guid record, string kind, string status, DateOnly on, Guid? leak = null, string method = "electronic_detector",
        bool? normal = null, string? notNormalReason = null, string? lateReason = null, string? op = null, int hour = 9, int minute = 40)
    {
        var fields = new Dictionary<string, object?>
        {
            ["status"] = status, ["leak_entry_id"] = leak?.ToString(), ["test_method"] = method, ["late_reason"] = lateReason,
        };
        if (kind == "followup_test")
        {
            fields["normal_operating_conditions"] = normal ?? true;
            fields["not_normal_reason"] = notNormalReason;
        }

        var body = R12Rec.EntryBody(kind, fields, T(on, hour, minute), leak);
        body["status"] = status;
        return R12Rec.EntryAsync(c, record, body, op);
    }

    public static async Task<Guid> TestOkAsync(ApiClient c, Guid record, string kind, string status, DateOnly on, Guid? leak = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await TestAsync(c, record, kind, status, on, leak), $"{kind} {status} on {Ds(on)}"));

    /// <summary>PATCH the entry status with its row version and status fields (repaired_on, not_repaired_reason).</summary>
    public static async Task<HttpResponseMessage> LeakStatusAsync(ApiClient c, TestDatabase fx, Guid org, Guid record, Guid entry, string status, string? reason,
        Dictionary<string, object?>? fields = null, int? rowVersion = null)
    {
        var rv = rowVersion ?? (int)await fx.CountAsync(org, "SELECT row_version FROM app.pack_record_entry WHERE id = @e", ("e", entry));
        return await R12Rec.EntryStatusAsync(c, record, entry, new Dictionary<string, object?> { ["status"] = status, ["reason"] = reason, ["rowVersion"] = rv, ["fields"] = fields });
    }

    public static async Task RepairedOkAsync(ApiClient c, TestDatabase fx, Guid org, Guid record, Guid entry, DateOnly on) =>
        await R9Calc.OkAsync(await LeakStatusAsync(c, fx, org, record, entry, "repaired", "Brazed the return bend and pressure tested",
            new Dictionary<string, object?> { ["repaired_on"] = Ds(on) }), "leak repaired");

    /// <summary>"id|kind|status|fields json|seq|status_reason" of the record's entries in seq order.</summary>
    public static Task<List<string>> EntryRowsAsync(TestDatabase fx, Guid org, Guid record, string? kind = null) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, entry_kind, status, fields::text, seq::text, coalesce(status_reason, '') FROM app.pack_record_entry
            WHERE pack_record_id = @r AND (@k = '' OR entry_kind = @k) ORDER BY seq
            """, ("r", record), ("k", kind ?? string.Empty)));

    public static Task<long> StatusHistoryAsync(TestDatabase fx, Guid org, Guid entry) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @e OR new_value->>'entry_id' = @t)", ("a", R12Rec.EntryStatusChanged), ("e", entry), ("t", entry.ToString()));

    // ------------------------------------------------------------------------------------------- calls (U5)

    public static Task<HttpResponseMessage> DecideExAsync(ApiClient c, Guid record, string kind, string decision, string? reason, Guid[]? clocks = null, string? op = null) =>
        R9Calc.OpPostAsync(c, DecisionsPath(record), new Dictionary<string, object?> { ["decisionKind"] = kind, ["decision"] = decision, ["reason"] = reason, ["clockIds"] = clocks }, op);

    public static Task<HttpResponseMessage> CorrectClockAsync(ApiClient c, Guid clock, DateOnly newStart, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, CorrectionsPath(clock), new Dictionary<string, object?> { ["newStartLocalDate"] = Ds(newStart), ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> VariantAsync(ApiClient c, Guid clock, string? variant, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, VariantPath(clock), new Dictionary<string, object?> { ["variant"] = variant, ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> ExWorkOrderAsync(ApiClient c, Guid record, string template, Guid? id = null, Guid? leak = null, string? op = null) =>
        R9Calc.OpPostAsync(c, ExWorkOrdersPath(record), new Dictionary<string, object?> { ["templateCode"] = template, ["id"] = id, ["leakEntryId"] = leak }, op);

    public static Task<HttpResponseMessage> CreateExAsync(ApiClient c, Guid appliance, Guid root, Guid? confirmTask = null, string? op = null) =>
        R9Calc.OpPostAsync(c, Exceedances, new Dictionary<string, object?> { ["applianceId"] = appliance, ["rootRunId"] = root, ["confirmTaskId"] = confirmTask }, op);

    public static Task<HttpResponseMessage> DismissAsync(ApiClient c, Guid task, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, DismissPath(task), new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> RequestAsync(ApiClient c, Guid record, string condition, DateOnly? estimate = null, string? op = null) =>
        R9Calc.OpPostAsync(c, ExRequestsPath(record), new Dictionary<string, object?>
        {
            ["condition"] = condition, ["estimatedCompletionOn"] = estimate is { } e ? Ds(e) : null, ["reasons"] = "Compressor valve plate on back order from the manufacturer",
        }, op);

    public static async Task<Guid> RequestOkAsync(ApiClient c, Guid record, string condition, DateOnly? estimate = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(c, record, condition, estimate), $"extension request {condition}"));

    public static Task<HttpResponseMessage> DeliveryAsync(ApiClient c, Guid request, DateOnly? promised, DateOnly? delivered, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RequestPath(request)}/delivery", new Dictionary<string, object?>
        {
            ["promisedOn"] = promised is { } p ? Ds(p) : null, ["deliveredOn"] = delivered is { } d ? Ds(d) : null,
        }, op);

    public static Task<HttpResponseMessage> EstimateAsync(ApiClient c, Guid request, DateOnly newEstimate, string? reason = "Supplier moved the delivery", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RequestPath(request)}/estimate-changes", new Dictionary<string, object?> { ["newEstimateOn"] = Ds(newEstimate), ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> SubmitAsync(ApiClient c, Guid request, string kind, DateOnly submittedOn, DateOnly? estimate, string channel = "Submitted through the EPA reporting portal",
        string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RequestPath(request)}/submissions", new Dictionary<string, object?>
        {
            ["submissionKind"] = kind, ["submittedOn"] = Ds(submittedOn), ["channel"] = channel, ["epaNoticeOn"] = null, ["note"] = null,
            ["estimatedCompletionOn"] = estimate is { } e ? Ds(e) : null,
        }, op);

    public static async Task<JsonObject> DetailAsync(ApiClient c, Guid record) => await R9Calc.OkAsync(await c.GetAsync(ExPath(record)), $"GET the exceedance {record}");

    public static JsonObject[] Arr(JsonNode? node, string key) => node?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static JsonObject? ClockOf(JsonObject detail, string code) => Arr(detail, "clocks").FirstOrDefault(k => R9Calc.S(k, "templateCode") == code);

    public static async Task<JsonObject[]> ConfirmTasksAsync(ApiClient c) => await R9Calc.ListAsync(c, ConfirmTasks);

    /// <summary>The error code of a refusal body ("code" or "error" or the problem's extension).</summary>
    public static async Task<string> CodeAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        try
        {
            var j = JsonNode.Parse(text);
            return R9Calc.S(j, "code") ?? R9Calc.S(j, "error") ?? R9Calc.S(j?["extensions"], "code") ?? text;
        }
        catch (System.Text.Json.JsonException)
        {
            return text;
        }
    }

    public static async Task IsCodeAsync(HttpResponseMessage res, int status, string code, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status && text.Contains(code, StringComparison.Ordinal), $"{what}: expected {status} {code}, got {(int)res.StatusCode}: {text}");
    }

    // ------------------------------------------------------------------------------------------- a chain in one call

    public sealed record Chain(LW L, Guid Tx, Guid Record, XClock Repair);

    /// <summary>The R4 world plus an exceeding addition on <paramref name="start"/> by Dana: the record and its repair clock (asserted, spec 3.1 and 3.2).</summary>
    public static async Task<Chain> ChainWorldAsync(TestDatabase fx, string key, DateOnly? start = null, bool alsoPlant2 = false)
    {
        var l = await WorldR4Async(fx, key, alsoPlant2);
        var tx = await PostExceedingAsync(l, start ?? Date(3, 1));
        var record = await OneExAsync(fx, l.Org, l.A);
        var repair = await ChainClockAsync(fx, l.Org, record, Repair);
        return new Chain(l, tx, record, repair);
    }

    // ------------------------------------------------------------------------------------------- jobs (U8)

    private static readonly object Gate = new();
    private static ServiceProvider? _jobs;

    /// <summary>U8: the R4 job services: the Wrenchwell registrations and the R9Clk mutable clock; the REAL exceedance locator (no proxy).</summary>
    public static ServiceProvider Jobs4
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run14-r4");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton(R9Clk.JobServices.GetRequiredService<IClock>());
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    private static readonly string[] JobAssemblies = ["Wrenchwell.Hosting", "Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Calculations"];

    /// <summary>
    /// The job type of <paramref name="part"/>. QA H18 (disclosed seam fix): an exact name match wins over a contains match, because the
    /// contains match took the first type in load order (PermitReminderJobs sorts before ReminderJobs, so "ReminderJobs" ran the wrong job).
    /// </summary>
    public static Type? R4JobType(string part)
    {
        var jobs = JobAssemblies.Select(n =>
        {
            try
            {
                return Assembly.Load(n);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }).OfType<Assembly>().SelectMany(a => a.GetTypes()).Where(t => t.IsClass
            && t.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]) is not null).ToList();
        return jobs.FirstOrDefault(t => t.Name == part) ?? jobs.FirstOrDefault(t => t.Name.Contains(part, StringComparison.Ordinal));
    }

    /// <summary>Runs the per-organization job named like <paramref name="part"/> on <see cref="Jobs4"/> at <paramref name="at"/> (<paramref name="times"/> at once).</summary>
    public static async Task Run4Async(string part, Guid org, DateTimeOffset? at = null, int times = 1)
    {
        var type = R4JobType(part);
        Assert.True(type is not null, $"spec 4 / U8: a per-organization job *{part}* with a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken) exists");
        if (at is { } t) Now = t;
        var run = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)])!;
        var scopes = Jobs4.GetRequiredService<IServiceScopeFactory>();
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)run.Invoke(null, [scopes, org, CancellationToken.None])!)));
    }

    public static Task RestatementJobAsync(Guid org, DateTimeOffset? at = null, int times = 1) => Run4Async("ExceedanceRestatement", org, at, times);

    public static Task CandidateJobAsync(Guid org, DateTimeOffset? at = null, int times = 1) => Run4Async("ExceedanceCandidate", org, at, times);

    public static Task OverdueJobAsync(Guid org, DateTimeOffset at, int times = 1) => Run4Async("OverdueClock", org, at, times);

    /// <summary>The R3 pieces of a restatement on R4 services: the recompute queue, then R3's restatement notice job.</summary>
    public static async Task RecomputeAndNoticeAsync(Guid org)
    {
        await Run4Async("CalculationRecompute", org);
        await Run4Async("RestatementNotice", org);
    }

    public static Task BreachAsync(Guid org, DateTimeOffset at) => Run4Async("WorkOrderClock", org, at);

    /// <summary>The Run 9 clock event starter on R4 services (R3 H4 and H6 engine starts: the follow-up clock from a held initial test).</summary>
    public static Task Starter4Async(Guid org, DateTimeOffset at, int times = 1) => Run4Async("ClockEventStarter", org, at, times);

    // ------------------------------------------------------------------------------------------- case (b): a recompute-found exceedance (R3 H5)

    public sealed record Candidate(LW L, Guid Tx, Guid Task, Guid Root);

    /// <summary>
    /// A recompute-found exceedance with no record (spec 3.1 row 3, R3 H5): 8 lb on 5 Jun (first use, 8 percent, does not exceed), then a late
    /// 1 lb on 10 Apr posted on 10 Jun (does not exceed itself) makes the 5 Jun run exceed on recompute (8 lb over 56 days). The recompute
    /// and R3's notice job run, then R4's candidate job opens ref.exceedance_confirm (subject the new run); the open task (asserted one).
    /// </summary>
    public static async Task<Candidate> CandidateWorldAsync(TestDatabase fx, string key, bool alsoPlant2 = false)
    {
        var l = await WorldR4Async(fx, key, alsoPlant2);
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "8.0000", T(Date(6, 5)))), "8 lb on 5 Jun"));
        Assert.Equal(0L, await ExCountAsync(fx, l.Org, l.A));
        Now = T(Date(6, 10), 9);
        await R12Rec.CreatedAsync(await PostAsync(l.Dana, AddBody(l.A, l.Type, "1.0000", T(Date(4, 10)), lateReason: "Found on the paper log")), "late 1 lb on 10 Apr");
        await RecomputeAndNoticeAsync(l.Org);
        await CandidateJobAsync(l.Org, T(Date(6, 10), 10));
        var tasks = await TasksOfAsync(fx, l.Org, ConfirmTemplate);
        Assert.True(tasks.Count == 1, $"spec 4.2: one open {ConfirmTemplate} task for the recompute-found exceedance, found {tasks.Count}");
        var p = tasks[0].Split('|');
        Assert.Equal("calc_run", p[1]);
        var root = await RootOfAsync(fx, l.Org, l.A, tx);
        return new Candidate(l, tx, Guid.Parse(p[0]), root);
    }

    // ------------------------------------------------------------------------------------------- reminders (U9)

    /// <summary>"threshold|recipient" of the reminder claims of <paramref name="clock"/> whose threshold starts overdue.</summary>
    public static Task<List<string>> OverdueClaimsAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT threshold, recipient_user_id::text FROM app.reminder_log WHERE item_type = 'clock' AND item_id = @k AND threshold LIKE 'overdue%' ORDER BY claimed_at, threshold
            """, ("k", clock)));

    // ------------------------------------------------------------------------------------------- non-persons (U6)

    /// <summary>Calls the R4 service <paramref name="type"/>.<paramref name="method"/> as each non-person (rule, AI, API key service account, import batch, sync as import) and asserts each is the person-only 403.</summary>
    public static async Task NonPersonsRefusedAsync(Guid org, string type, string method, object? request, Guid[] ids, string what)
    {
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.ServiceAccount, "api"), (ActorKind.SystemJob, "import_batch"), (ActorKind.User, "sync") })
        {
            var ex = await R12Rec.InvokeAsync(org, kind, Guid.CreateVersion7(), source, type, method, request, ids);
            Assert.True(Is403(ex, PersonOnly), $"{what}: {kind}/{source} is refused regulated_action_person_only: {R12Rec.Show(ex)}");
        }
    }

    /// <summary>An API key with every refrigerant and clocks scope, calling <paramref name="path"/> with POST (the person-only refusal is 403).</summary>
    public static async Task KeyRefusedAsync(TestDatabase fx, LW l, string path, object body, string what)
    {
        // a service account can hold no approve or administer scope (R1 QA fixes), so the key carries the widest scopes it may hold
        var http = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "refrigerant.edit", "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit");
        var res = await http.SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{what}: the API key is refused 403, got {(int)res.StatusCode}: {text}");
    }

    public static Task<long> NoticesOfAsync(TestDatabase fx, Guid org, string type) => NotificationsOfAsync(fx, org, type);

    /// <summary>The return-to-service reader (Scheduling IOverdueRegulatedReader.ForAssetAsync, spec 4.7) of <paramref name="asset"/> read as the user <paramref name="actor"/>; its JSON.</summary>
    public static async Task<string> OverdueReaderAsync(Guid org, Guid actor, Guid asset)
    {
        var text = string.Empty;
        var ex = await AsActorAsync(org, ActorKind.User, actor, "ui", async sp =>
        {
            var reader = sp.GetRequiredService<Wrenchwell.Modules.Scheduling.Contracts.IOverdueRegulatedReader>();
            text = System.Text.Json.JsonSerializer.Serialize(await reader.ForAssetAsync(asset));
        });
        Assert.True(ex is null, "the return-to-service reader answers: " + R12Rec.Show(ex));
        return text;
    }

    /// <summary>
    /// The R2 port IFollowUpTestDateSource (found by name in any loaded Wrenchwell assembly; R4 ships the real one, spec 4.4) asked for
    /// <paramref name="appliance"/> in a unit of work as the user: the first method whose Guid parameters take (org,) appliance; the answer as
    /// yyyy-MM-dd (null when none).
    /// </summary>
    public static async Task<string?> FollowUpDateAsync(Guid org, Guid actor, Guid appliance)
    {
        var iface = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>().ToArray(); } })
            .FirstOrDefault(t => t.IsInterface && t.Name == "IFollowUpTestDateSource");
        Assert.True(iface is not null, "spec 4.4 / R2: the port IFollowUpTestDateSource exists (R4 implements it; it is not on disk at b9ca1702)");
        string? answer = null;
        var ex = await AsActorAsync(org, ActorKind.User, actor, "ui", async sp =>
        {
            var svc = sp.GetRequiredService(iface!);
            var m = iface!.GetMethods().First();
            var ids = new Queue<Guid>(m.GetParameters().Count(p => p.ParameterType == typeof(Guid)) >= 2 ? new[] { org, appliance } : new[] { appliance });
            var args = m.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? ids.Dequeue() : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            var task = (Task)m.Invoke(svc, args)!;
            await task;
            var v = task.GetType().GetProperty("Result")?.GetValue(task);
            answer = v switch { DateOnly d => Ds(d), null => null, _ => v.ToString() };
        });
        Assert.True(ex is null, "the date source answers: " + R12Rec.Show(ex));
        return answer;
    }

    /// <summary>The compliance report rows of <paramref name="code"/> (GET /reports/compliance/{code}) as JSON text.</summary>
    public static async Task<string> ComplianceRowsAsync(ApiClient c, string code, Guid? site = null) =>
        (await R9Calc.OkAsync(await c.GetAsync($"{Compliance}/{code}?page=1&pageSize=200" + (site is { } s ? "&siteId=" + s : string.Empty)), $"run {code}")).ToJsonString();

    /// <summary>A shipped content number of a clock template item (U10: tests read lengths from the shipped file).</summary>
    public static int ContentInt(string code, string key)
    {
        var item = Item(HvacRoot(), "clock_templates", code);
        Assert.True(item[key] is JsonValue v && v.TryGetValue<int>(out _), $"spec 2.1: the shipped {code} carries {key}: {item.ToJsonString()}");
        return (int)item[key]!;
    }

    public static Task<long> Audit4Async(TestDatabase fx, Guid org, string action) => AuditAsync(fx, org, action);

    public static string D2(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
