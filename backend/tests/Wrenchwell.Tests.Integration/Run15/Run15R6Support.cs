using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R6 QA helpers (Pack D Food F2: FDA-13..18, 21, 24..28; Functional Spec PackD R6; rc_R6; Addendum PD23, PD26, RC4), written red
/// first: every new route is JSON over HTTP, every new column is read through to_jsonb (so a missing column fails an assertion, not the SQL), every
/// new service is found by name, so the project compiles before the round exists. Synthetic data only; fixed calendar dates only (2027, the R9Clk
/// mutable clock). The Developer's G3.2/G3.3 forks win over the R6 spec where they differ: F1601 (placement), F1607 (ONE food file, version read from
/// the file), F1609 (Areas.Food), F1612 (report SOURCES use the pack_food_* prefix; report CODES stay food.*), F1616 (the calibration return gate on
/// all FIVE return paths), F1625 (the skip notice type is read from the pack step item), SA27-SA29, SA32. Reuses R15e (world, flags, steps, notices,
/// reports), R9Calc, R4aQa / R6aQa / R5aQa (steps, closeout, downtime), R2Pm / R4Pm (PMs, sweep), Inv (calibration), R12Eq (status, return,
/// custody), R4P (machine keys). QA contracts (each lives here once; the Developer honours them or raises them at Gate 4):
/// F1. World: R15e.WorldAsync (Alpha at 2027-03-02 09:00 America/Chicago; Plant 1 = x.South with the shipped food pack on; Plant 2 = x.Main, pack
///     off unless said). Priya = administrator A (records, plans), Dana = administrator B (approves, executes), Ravi = Plant 2 only, Amara = holder of
///     the role NAMED food_safety (R15e.FoodSafetyAsync; the audience of food_step_skipped and food_calibration_out_of_tolerance). Nadia = Bravo.
/// F2. Content (F1607): R6 adds to food/food.pack.json (next content version, read from the file): checklist_templates food.clean_release
///     (release_gate true, attach_flags [food.food_contact_surface], four required skippable steps with notify_on_skip = the notice type, F1625) and
///     food.sanitation_record (kind inspection); work_order_types food_sanitation, food_facility_repair; custom_fields food.safety_relevance;
///     notification_types food_calibration_out_of_tolerance; calibration_profile food.instrument_calibration; calculation_parameter_sets
///     food.calibration.tolerance_compare; report_definitions food.skipped_release_steps, food.facility_repairs, food.instruments_no_schedule on the
///     sources pack_food_release_skips, pack_food_facility_repairs, pack_food_instruments_no_schedule (F1612 over the spec's pack_fda_*). Step labels
///     and the template name are READ FROM THE FILE (never retyped here).
/// F3. Calibration body at a profile site: the Run 5 body (Inv.CalBody, performedOn = the site-local date of occurredAt) plus
///     extension {recordKind, occurredAt, lateReason, procedureDocumentRevisionId, procedureText, standardAssetId, standardCertExpiry, environmentText,
///     adjustmentMade, correctionReason, sourceWorkOrderId}; each point {nominalValue, unit, asFoundValue, asLeftValue (JSON numbers),
///     toleranceMode (text), toleranceValue (TEXT, e.g. "0.500000"), span (JSON number or null)}. The profile lists as_left for kind calibration, so a
///     pass or a fail point carries an as-left; "fail" here = as-found and as-left both outside with adjustmentMade false.
/// F4. The calibration view (GET /inventory/calibration/{id}) gains extension {...} and per point toleranceMode, toleranceInput, span, foundLimit,
///     leftLimit, foundRunId, leftRunId and the run's formula text (any key containing "formula"); the approve answer gains outOfTolerance,
///     statusEventId, pmCycleId. Late entry is judged against the server instant of the save (the IClock that also stamps the recorded-at in
///     production; the harness pins it at 2027), never against a client field: a body recordedAt is ignored.
/// F5. Profile read: GET /inventory/calibration/profile?assetId= {applies, profileCode, kinds, requiredFields, environmentRequired, toleranceModes,
///     roundingSet {code, status, compareRounding, roundingScale}, returnRequiresPass}; a foreign or invisible asset is the unknown-id 404 body.
/// F6. The tolerance parameter set: drafted by the switch-on (app.calc_parameter_set code food.calibration.tolerance_compare, status draft, ONE row);
///     approved by Dana through POST /calculations/parameter-sets/{id}/approve before a calibration point is saved (P17).
/// F7. PM link: PmScheduleInput gains completesCalibrationKind ("calibration" | "accuracy_check" | null); POST /scheduling/pm {id, schedule}. The
///     cycle completed by an approval is app.pm_cycle outcome completed; calibration_record.pm_cycle_id is set; audit
///     scheduling.pmcycle.completed_by_record names the record.
/// F8. Food settings (F1605 pattern, the healthcare/fleet routes): PUT /api/v1/food/settings/{key} {siteId, value, reason, effectiveFrom} then POST
///     /api/v1/food/settings/{id}/approve by a SECOND administrator. Key food.release_verification_required (boolean, default false).
/// F9. Return paths (F1616): (1) POST /assets/{id}/status {status in_service}; (2) POST /assets/{id}/reactivate (a retired instrument); (3) POST
///     /work-orders/{wo}/downtime {down false} without a sign-off; (4) POST /work-orders/{wo}/return-to-service (sign-off); (5) the verify-and-close
///     of a work order holding the episode (CloseoutOutOfService). Each refusal is 409 return_requires_calibration and one
///     assets.returntoservice.refused row naming the asset, and the status stays out_of_service.
/// F10. Out of tolerance: asset_status_event source calibration with reason_key out_of_calibration (read through to_jsonb) and the record number in
///     reason_text; one food_calibration_out_of_tolerance notice per audience person; one inventory.calibration.out_of_service_set row; the Run 5
///     follow-up corrective order (work_order.source = 'calibration') once.
/// </summary>
public static class R15f
{
    public const string V1 = "/api/v1";
    public const string Calibration = V1 + "/inventory/calibration";
    public const string Profile = Calibration + "/profile";
    public const string FoodSettings = V1 + "/food/settings";
    public const string Runs = V1 + "/calculations/runs";
    public const string Sets = V1 + "/calculations/parameter-sets";
    public const string Pm = V1 + "/scheduling/pm";
    public const string AssetsApi = V1 + "/assets";
    public const string WorkOrders = V1 + "/work-orders";

    // content (F2)
    public const string ReleaseTemplate = "food.clean_release";
    public const string SanitationTemplate = "food.sanitation_record";
    public const string SanitationType = "food_sanitation";
    public const string FacilityType = "food_facility_repair";
    public const string RelevanceField = "food.safety_relevance";
    public const string OotNotice = "food_calibration_out_of_tolerance";
    public const string ToleranceSet = "food.calibration.tolerance_compare";
    public const string ProfileCode = "food.instrument_calibration";
    public const string VerificationSetting = "food.release_verification_required";
    public const string InstrumentClass = "Food monitoring instrument";

    // reports (F2)
    public const string RepSkips = "food.skipped_release_steps";
    public const string RepRepairs = "food.facility_repairs";
    public const string RepNoSchedule = "food.instruments_no_schedule";

    // codes
    public const string ReturnRequiresCalibration = "return_requires_calibration";
    public const string InvalidTransition = "calibration_invalid_transition";
    public const string Sealed = "calibration_sealed";
    public const string ApproverIsPerformer = "approver_is_performer";
    public const string NotAnInstrument = "not_an_instrument";
    public const string ModeRequired = "tolerance_mode_required";
    public const string NoParameterSet = "calc_no_parameter_set";
    public const string NoParameterSetText = "The calibration tolerance rule has not been approved yet";
    public const string LateReasonRequired = "late_reason_required";
    public const string CorrectionReasonRequired = "correction_reason_required";
    public const string AdjustmentChoiceRequired = "adjustment_choice_required";
    public const string RequiresInstrument = "completes_record_requires_instrument";
    public const string CycleNotForInstrument = "pm_cycle_not_for_instrument";
    public const string SeparationOfDuties = "wo_separation_of_duties";
    public const string ConfirmationIncomplete = "return_confirmation_incomplete";
    public const string StepNotSkippable = "step_not_skippable";
    public const string CalcActorNotAllowed = "calculation_actor_not_allowed";

    // events
    public const string OosSet = "inventory.calibration.out_of_service_set";
    public const string Approved = Inv.CalibrationApprovedEv;
    public const string RtsRefused = "assets.returntoservice.refused";
    public const string CompletedByRecord = "scheduling.pmcycle.completed_by_record";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string SkipNoticed = R15e.SkipNoticed;
    public const string AttachedByFlag = R15e.AttachedByFlag;

    // ------------------------------------------------------------------------------------------- content (F2)

    public static JsonObject ReleaseItem() => R15e.Item(R15e.Root(), "checklist_templates", ReleaseTemplate);

    public static JsonObject[] Steps(JsonObject template) => template["steps"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    /// <summary>The four step labels of the shipped clean-and-release shell, in file order (F2: read, never retyped).</summary>
    public static string[] ReleaseLabels()
    {
        var labels = Steps(ReleaseItem()).Select(s => (string?)s["label"] ?? string.Empty).ToArray();
        Assert.True(labels.Length == 4, $"FDA-13 (spec 3.1): the clean-and-release shell ships four prompt steps, found {labels.Length}");
        return labels;
    }

    public static string ReleaseName() => (string?)ReleaseItem()["name"] ?? ReleaseTemplate;

    public static JsonObject SanitationItem() => R15e.Item(R15e.Root(), "checklist_templates", SanitationTemplate);

    // ------------------------------------------------------------------------------------------- assets, flags, orders

    /// <summary>FILL-04: an asset at Plant 1 carrying food.food_contact_surface.</summary>
    public static async Task<R6Q.AssetRef> FlaggedAsync(TestDatabase fx, R15e.W w, string name = "Filler pump", string tag = "FILL-04", Guid? site = null)
    {
        var a = await R15e.AssetAsync(fx, w, name, tag, site);
        await R15e.FlagOkAsync(w.Priya, a.Id, R15e.C(w, R15e.FlagContact));
        return a;
    }

    /// <summary>The lubricant step answered "None used" and the accounted-for step skipped with a reason (R5 shells on a contact asset).</summary>
    public static async Task AnswerLubeAsync(R15e.W w, Guid wo)
    {
        var step = await R4aQa.StepAsync(w.Dana, wo, R15e.LubeStep);
        await R9Calc.OkAsync(await R4aQa.RecordAsync(w.Dana, wo, R9Calc.Id(step), "done", choice: R15e.ChoiceValue(step, R15e.NoneUsed)), "answer the lubricant step");
        await R9Calc.OkAsync(await R15e.SkipAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, R15e.AccountedStep), "Nothing removed on this job"), "skip the accounted-for step");
    }

    /// <summary>The release steps of <paramref name="wo"/> passed, except the zero-based indexes in <paramref name="leave"/>.</summary>
    public static async Task PassReleaseAsync(R15e.W w, Guid wo, params int[] leave)
    {
        var labels = ReleaseLabels();
        for (var i = 0; i < labels.Length; i++)
        {
            if (leave.Contains(i)) continue;
            await R4aQa.RecordOkAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, labels[i]), "passed");
        }
    }

    public static Task<long> ReleaseCopiesAsync(TestDatabase fx, R15e.W w, Guid wo) => R15e.StepsLabelledAsync(fx, w, wo, ReleaseLabels()[0]);

    public static Task<string> AssetStatusAsync(TestDatabase fx, Guid org, Guid asset) => R12Eq.AssetStatusAsync(fx, org, asset);

    // ------------------------------------------------------------------------------------------- settings (F8)

    public static Task<HttpResponseMessage> DraftSettingAsync(ApiClient c, string key, Guid? site, object? value, string? reason = "Food safety plan section 4 (synthetic)") =>
        c.PutAsync($"{FoodSettings}/{key}", new Dictionary<string, object?>
        {
            ["siteId"] = site, ["value"] = value, ["reason"] = reason,
            ["effectiveFrom"] = Day(Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(Now, Chicago)),
        }, ApiClient.Op(Guid.NewGuid().ToString(), R9Calc.OpHeader));

    /// <summary>Priya drafts <paramref name="key"/> at <paramref name="site"/>, Dana (a second administrator) approves.</summary>
    public static async Task SettingOkAsync(R15e.W w, string key, object value, Guid site)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftSettingAsync(w.Priya, key, site, value), $"draft {key}"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, $"{FoodSettings}/{id}/approve", new { }), $"approve {key}");
    }

    // ------------------------------------------------------------------------------------------- instruments and the parameter set (F6)

    /// <summary>A measuring instrument at <paramref name="site"/> (default Plant 1) flagged by Priya.</summary>
    public static async Task<R6Q.AssetRef> InstrumentAsync(TestDatabase fx, R15e.W w, string tag, Guid? site = null, string name = "Probe thermometer")
    {
        var a = await R15e.AssetAsync(fx, w, name, tag, site);
        await R9Calc.OkAsync(await Inv.SetInstrumentAsync(w.Priya, a.Id), "flag the measuring instrument " + tag);
        return a;
    }

    public static async Task<Guid> ToleranceSetIdAsync(TestDatabase fx, R15e.W w, string status = "draft")
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.calc_parameter_set WHERE code = @c AND status = @s ORDER BY set_version DESC",
            ("c", R15e.C(w, ToleranceSet)), ("s", status)));
        Assert.True(ids.Count >= 1, $"F6 (spec 3.1, P17): the switch-on drafted the parameter set {R15e.C(w, ToleranceSet)} ({status}), found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>F6: Dana approves the drafted tolerance parameter set (a person; the product never approves its own values).</summary>
    public static async Task ApproveSetAsync(TestDatabase fx, R15e.W w) =>
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, $"{Sets}/{await ToleranceSetIdAsync(fx, w)}/approve", new { }), "approve the tolerance parameter set");

    /// <summary>A world with the tolerance set approved and the reference standard REF-01 (a flagged instrument) at Plant 1.</summary>
    public static async Task<(R15e.W W, R6Q.AssetRef Ref01)> CalWorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null)
    {
        var w = await R15e.WorldAsync(fx, key, at);
        await ApproveSetAsync(fx, w);
        return (w, await InstrumentAsync(fx, w, "REF-01", name: "Reference thermometer"));
    }

    // ------------------------------------------------------------------------------------------- calibration bodies (F3)

    private static decimal Dec(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>A profile point: readings as JSON numbers, toleranceValue as text (F3).</summary>
    public static Dictionary<string, object?> Point(string asFound, string? asLeft, string nominal = "100.000000", string? mode = "absolute", string? value = "0.500000",
        string? span = null, string unit = "degC") => new()
    {
        ["nominalValue"] = Dec(nominal), ["unit"] = unit, ["asFoundValue"] = Dec(asFound), ["asLeftValue"] = asLeft is null ? null : Dec(asLeft),
        ["toleranceMode"] = mode, ["toleranceValue"] = value, ["span"] = span is null ? null : Dec(span),
    };

    /// <summary>An in-tolerance point (100.200000 found and left against 100 +/- 0.5 absolute).</summary>
    public static Dictionary<string, object?> PassPoint() => Point("100.200000", "100.200000");

    /// <summary>An out-of-tolerance point left out (101.200000 found and left against 100 +/- 0.5): result fail with adjustmentMade false.</summary>
    public static Dictionary<string, object?> FailPoint() => Point("101.200000", "101.200000");

    /// <summary>Found out, left in (101.200000 then 100.100000): result adjusted with adjustmentMade true.</summary>
    public static Dictionary<string, object?> AdjustedPoint() => Point("101.200000", "100.100000");

    public static Dictionary<string, object?> Ext(DateTimeOffset occurredAt, Guid? standard, string? procedure = "CAL-01 rev 3", bool? adjusted = false, string kind = "calibration",
        string? lateReason = null, string? certExpiry = "2027-09-30", string? correctionReason = null, Guid? sourceWorkOrder = null, string? environment = null) => new()
    {
        ["recordKind"] = kind, ["occurredAt"] = occurredAt, ["lateReason"] = lateReason, ["procedureDocumentRevisionId"] = null, ["procedureText"] = procedure,
        ["standardAssetId"] = standard, ["standardCertExpiry"] = certExpiry, ["environmentText"] = environment, ["adjustmentMade"] = adjusted,
        ["correctionReason"] = correctionReason, ["sourceWorkOrderId"] = sourceWorkOrder,
    };

    /// <summary>
    /// A profile-site body (F3) for <paramref name="asset"/>: performer <paramref name="performer"/> (null = an outside provider), occurred
    /// <paramref name="occurredAt"/> (default 5 minutes before now), next due 2027-08-27 unless <paramref name="noNextDue"/>.
    /// </summary>
    public static Dictionary<string, object?> Body(Guid asset, Guid? performer, Dictionary<string, object?> ext, bool noNextDue = false, string nextDue = "2027-08-27",
        params Dictionary<string, object?>[] points)
    {
        var occurred = (DateTimeOffset)ext["occurredAt"]!;
        var day = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(occurred, Chicago);
        var body = Inv.CalBody(asset, performer, day, DateOnly.ParseExact(nextDue, "yyyy-MM-dd", CultureInfo.InvariantCulture), noNextDue, points);
        body["extension"] = ext;
        return body;
    }

    public static DateTimeOffset Recently => Now.AddMinutes(-5);

    /// <summary>A pass body (adjustment no) for <paramref name="asset"/> with REF-01 as the standard.</summary>
    public static Dictionary<string, object?> PassBody(Guid asset, Guid? performer, Guid ref01, DateTimeOffset? occurredAt = null, string kind = "calibration") =>
        Body(asset, performer, Ext(occurredAt ?? Recently, ref01, kind: kind), points: PassPoint());

    /// <summary>A fail body (found and left out, adjustment no, no next due).</summary>
    public static Dictionary<string, object?> FailBody(Guid asset, Guid? performer, Guid ref01, DateTimeOffset? occurredAt = null) =>
        Body(asset, performer, Ext(occurredAt ?? Recently, ref01), noNextDue: true, points: FailPoint());

    public static Task<HttpResponseMessage> RecordAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => Inv.RecordCalAsync(c, body, op);

    public static async Task<Guid> RecordOkAsync(ApiClient c, Dictionary<string, object?> body, string what = "record the calibration") =>
        R9Calc.Id(await R9Calc.OkAsync(await RecordAsync(c, body), what));

    public static Task<HttpResponseMessage> ApproveAsync(ApiClient c, Guid record, string? op = null) => Inv.ApproveCalAsync(c, record, op);

    public static Task<HttpResponseMessage> ViewAsync(ApiClient c, Guid record) => c.GetAsync($"{Calibration}/{record}");

    public static async Task<JsonObject> ViewOkAsync(ApiClient c, Guid record) => await R9Calc.OkAsync(await ViewAsync(c, record), "GET calibration record");

    /// <summary>PUT the draft with <paramref name="body"/> and the record's current rowVersion (only the recorder edits).</summary>
    public static async Task<HttpResponseMessage> EditAsync(ApiClient c, Guid record, Dictionary<string, object?> body)
    {
        var copy = new Dictionary<string, object?>(body) { ["rowVersion"] = (int?)(await ViewOkAsync(c, record))["rowVersion"] };
        // Run 15 R6 (Developer F1688): PUT /inventory/calibration/{id} requires the X-Client-Operation-Id header (existing core) - send it
        return await c.PutAsync($"{Calibration}/{record}", copy, new Dictionary<string, string> { [R9Calc.OpHeader] = Guid.NewGuid().ToString() });
    }

    /// <summary>The record row (to_jsonb, so new columns read null before they exist).</summary>
    public static Task<JsonObject> RecordRowAsync(TestDatabase fx, Guid org, Guid record) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(r)::text FROM app.calibration_record r WHERE id = @id", record);

    public static async Task<JsonObject[]> PointRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT to_jsonb(p)::text FROM app.calibration_point p WHERE record_id = @r ORDER BY point_no", ("r", record))))
            .Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<long> RecordsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calibration_record WHERE asset_id = @a", ("a", asset));

    public static Task<long> FollowUpsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE source = 'calibration'");

    /// <summary>The out-of-service status events of <paramref name="asset"/> as "source|reason_key|reason_text" (F10; reason_key read through to_jsonb).</summary>
    public static Task<List<string>> OosEventsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(e.source, '') || '|' || coalesce(to_jsonb(e) ->> 'reason_key', '') || '|' || coalesce(e.reason_text, '')
            FROM app.asset_status_event e WHERE e.asset_id = @a AND e.to_status = 'out_of_service' ORDER BY e.effective_at, e.created_at, e.id
            """, ("a", asset)));

    // ------------------------------------------------------------------------------------------- PMs (F7)

    /// <summary>A published plain checklist (the PM's job plan; a pack shell cannot be pinned).</summary>
    public static async Task<Guid> JobPlanAsync(R15e.W w, string name = "Calibration method") =>
        (await R4aQa.PublishedAsync(w.Priya, R4aQa.Unique(name), [R4aQa.Step("check", "Method followed")])).Template;

    /// <summary>A PM definition (F7) on <paramref name="assets"/> at Plant 1: type <paramref name="type"/>, every 6 months anchored 2027-03-01.</summary>
    public static async Task<Dictionary<string, object?>> PmInputAsync(TestDatabase fx, R15e.W w, Guid jobPlan, Guid[] assets, string? completesKind, string name = "TH-12 calibration",
        string type = "routine_pm", int months = 6, Guid? typeId = null)
    {
        var input = new Dictionary<string, object?>
        {
            ["name"] = name + " " + Hex(4), ["description"] = "QA calibration schedule (synthetic)", ["kind"] = "maintenance",
            ["workOrderTypeId"] = typeId ?? await fx.ListValueAsync(w.Org, "Work order type", type), ["priorityId"] = await fx.ListValueAsync(w.Org, "Work order priority", "routine"),
            ["checklistTemplateId"] = jobPlan, ["workOrderTemplateId"] = null, ["procedureRevision"] = "CAL-01 rev 3", ["estimatedHours"] = 1.0m, ["assigneeTeamId"] = null,
            ["leadTimeDays"] = null, ["autoApprove"] = null, ["openOrderPolicy"] = null, ["seasonMonths"] = null, ["activeFrom"] = null, ["activeTo"] = null,
            ["regulated"] = false, ["hardMaxValue"] = null, ["hardMaxUnit"] = null, ["earliestAllowedValue"] = null, ["earliestAllowedUnit"] = null, ["sourceCitation"] = null,
            ["intervalEffectiveDate"] = null, ["hardMaxAction"] = null, ["earlyCompletionRule"] = null,
            ["targets"] = assets.Select(a => R2Pm.AssetTarget(a, w.Plant1)).ToList(),
            ["triggers"] = new List<Dictionary<string, object?>> { R2Pm.Trigger(R2Pm.Cal(months, "months", "fixed", new DateOnly(2027, 3, 1))) },
            ["completesCalibrationKind"] = completesKind,
        };
        return input;
    }

    public static Task<HttpResponseMessage> CreatePmAsync(ApiClient c, Dictionary<string, object?> input) => R2Pm.CreateAsync(c, input);

    /// <summary>Creates the PM as Priya and activates it (Dana activates when regulated); its id.</summary>
    public static async Task<Guid> ActivePmAsync(R15e.W w, Dictionary<string, object?> input)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(w.Priya, input), "create the PM"));
        var activator = (bool?)input["regulated"] == true ? w.Dana : w.Priya;
        await R9Calc.OkAsync(await R2Pm.ActivateAsync(activator, id, w.Priya), "activate the PM");
        return id;
    }

    /// <summary>The PM sweep at now, then the instance of <paramref name="pm"/> for <paramref name="asset"/> (id), its due set to <paramref name="due"/> (set-up SQL).</summary>
    public static async Task<Guid> InstanceAsync(TestDatabase fx, R15e.W w, Guid pm, Guid asset, DateOnly due)
    {
        await R4Pm.SweepAsync(w.Org, Now);
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.pm_instance WHERE pm_schedule_id = @p AND asset_id = @a", ("p", pm), ("a", asset)));
        Assert.True(ids.Count == 1, $"the PM sweep created one instance of the PM for the instrument, found {ids.Count}");
        var id = Guid.Parse(ids[0]);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET next_due_local_date = @d, hard_max_due_local_date = NULL, effective_due_local_date = @d, row_version = row_version + 1 WHERE id = @i
            """, ("d", due), ("i", id));
        return id;
    }

    public static Task<long> CompletedCyclesAsync(TestDatabase fx, Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.pm_cycle c JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
            WHERE c.pm_schedule_id = @p AND i.asset_id = @a AND c.outcome = 'completed'
            """, ("p", pm), ("a", asset));

    // ------------------------------------------------------------------------------------------- return paths (F9)

    public static async Task<HttpResponseMessage> StatusRouteAsync(ApiClient c, Guid asset, string status = "in_service", string? reasonText = null, Guid? reasonId = null) =>
        await R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/status", new Dictionary<string, object?>
        {
            ["status"] = status, ["reasonValueId"] = reasonId, ["reasonText"] = reasonText, ["effectiveAt"] = null, ["backdateReason"] = null,
            ["rowVersion"] = await R4Assets.RowVersionAsync(c, asset),
        });

    public static async Task<HttpResponseMessage> ReactivateAsync(ApiClient c, Guid asset) =>
        await R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/reactivate", new Dictionary<string, object?>
        {
            ["reason"] = "Back from the bench (QA)", ["newTag"] = null, ["rowVersion"] = await R4Assets.RowVersionAsync(c, asset),
        });

    public static Task<HttpResponseMessage> DowntimeUpAsync(ApiClient c, Guid wo, Guid asset) => R5aQa.DowntimeAsync(c, wo, asset, down: false);

    public static Task<HttpResponseMessage> WorkOrderReturnAsync(ApiClient c, Guid wo, Guid asset) => R12Eq.ReturnAsync(c, wo, asset);

    public static Task<long> RefusalsAsync(TestDatabase fx, Guid org, Guid asset) => R15e.AuditAsync(fx, org, RtsRefused, asset);

    // ------------------------------------------------------------------------------------------- misc

    public static async Task<(HttpResponseMessage A, HttpResponseMessage B)> TogetherAsync(Func<Task<HttpResponseMessage>> a, Func<Task<HttpResponseMessage>> b)
    {
        var both = await Task.WhenAll(Task.Run(a), Task.Run(b));
        return (both[0], both[1]);
    }

    public static int Ok(params HttpResponseMessage[] r) => r.Count(x => x.IsSuccessStatusCode);

    /// <summary>Every string value under keys containing <paramref name="part"/> anywhere in <paramref name="n"/>.</summary>
    public static List<string> ValuesUnder(JsonNode? n, string part)
    {
        var hits = new List<string>();
        void Walk(JsonNode? x)
        {
            switch (x)
            {
                case JsonObject o:
                    foreach (var p in o)
                    {
                        if (p.Key.Contains(part, StringComparison.OrdinalIgnoreCase) && p.Value is JsonValue v) hits.Add(v.ToString());
                        Walk(p.Value);
                    }

                    break;
                case JsonArray a:
                    foreach (var e in a) Walk(e);
                    break;
            }
        }

        Walk(n);
        return hits;
    }

    public static bool IsStatus(HttpResponseMessage r, HttpStatusCode s) => r.StatusCode == s;
}
