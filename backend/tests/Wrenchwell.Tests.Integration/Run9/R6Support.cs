using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R6 QA helpers (coupling, checklists, instruments, hooks: PEN-41 to PEN-47, AM-18, AM-19, AM-20, AM-24; RS-19; addendum D18, D19,
/// D28 to D30; R6 schema in migrations M100 to M109 per K658, M001 to M099 frozen), written red first: routes are JSON over HTTP, new tables SQL
/// text, new services and jobs found by name. Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions kept to 2099), R9Calc (bodies,
/// refusal matching, forced audit failure, row copies), R2Pack (test_pack on 2027-01-04, pack records), R3Sig (extra fixture packs), R4P (people
/// of custom roles, pack flags, storerooms), R5 (Chicago instants, statuses), the Run 3 checklist harness (R4aQa: templates, steps, follow-up,
/// closeout) and the Run 5 inventory harness (Inv: parts, storerooms, receipts, issues, transfers, calibration). The binding contract the
/// Developer builds to (each seam lives here once; a difference is raised at Gate 4, never silently changed):
/// T1. Time and world. Every R6 entry date of March 2026 runs in March 2027 on the mutable-clock host (same month and day, one year later; test_pack
///     is on from 2027-01-04); the Baton Rouge site of the entries is x.South (America/Chicago), Shreveport is x.Main. <see cref="R5.Chi"/> converts a
///     Chicago wall time with DST (CST until 2027-03-14 02:00, CDT after). PEN-47-AC4 (the DST night 2026-03-08) runs on 2027-03-14, the US change
///     night of 2027. PEN-42 keeps its own calendar: performed 2027-03-15 gives 2028-03-31; the leap case performed 2027-02-10 gives 2028-02-29;
///     the AC4 correction to 2027-02-27 gives 2028-02-29 (the entry's 2027-02-28, one year later, is a leap month). PEN-42-AC6 (the inspection
///     path) runs on the real-clock Run 4 world (R3Pm, R5Ins), unchanged.
/// T2. Couplings (PEN-41, Assets module; no extension: the pair guard is a constraint trigger ctrg_asset_coupling_no_overlap with an advisory lock
///     raising 23P01, the M053 precedent, K5 A3). POST /assets/{id}/couplings {partnerAssetId, startedOn, endedOn, couplingKindValueId, note}
///     (X-Client-Operation-Id) answers 201 {id, assetId, partnerAssetId, partnerTag, startedOn, endedOn, note, rowVersion}; GET /assets/{id}/couplings
///     answers {items:[the same]} (either asset of the pair reads it); PUT /assets/{id}/couplings/{couplingId}/end {endedOn, reason, rowVersion};
///     PUT /assets/{id}/couplings/{couplingId} {startedOn, endedOn, note, reason, rowVersion} (correction, reason required). Refusals: 409
///     coupling_overlap "These assets are already coupled from yyyy-MM-dd; end that coupling first.", 422 coupling_self "An asset cannot be coupled
///     to itself.", 422 asset_not_couplable "A retired or disposed asset cannot be coupled.", 422 (code coupling_range_invalid) "The end date cannot
///     be before the start date.", 422 coupling_start_in_future "The start date cannot be in the future.", 404 asset_not_found (the unknown-asset
///     body). The coupled history is the EXISTING route GET /timeline/assets/{id}?includeCoupled=true (K5 A8): the partner's items whose site-local
///     occurred date lies in [startedOn, endedOn or today] are added with viaCoupling = the partner's tag (own items carry viaCoupling null). The
///     coupled events of these tests are meter readings (DetailRef "meter_day:{meterId}:{yyyy-MM-dd}"): the coupled read applies to every source.
/// T3. Valid-through (PEN-42). The fixture pack test_pack_validity (<see cref="ValidityManifest"/>) carries the record type
///     test_pack_annual_inspection (field performed_on date, fields comp_01 to comp_12 choice pass|fail, statuses open and closed (closing)); the
///     pack rule set assets.validity.test_pack_annual_inspection is organization rule data (approved, effective 2026-01-01; keys derivation (text),
///     months (number), requires_all_passed (bool), lead_days (json array)) read through the existing rules lookup. The performed date of a pack
///     record is its performed_on field; requires_all_passed means every choice field with a "pass" option holds "pass". Closing the record (the
///     existing status route to the closing status) derives in the same transaction; an addendum of performed_on (the existing pack record
///     addendum route) supersedes. GET /assets/{id}/validity (assets.view) answers {items:[{id, recordType, recordTypeLabel, validThrough,
///     daysLeft, sourceRecordId, derivationCode}]} (current rows only). Worker job DerivedValidityJobs (Hosting, static RunInScopeAsync, one line in
///     OrganizationJobs) claims app.reminder_log (item_type derived_validity, item_id the derived row id, threshold d30|d14|d7|d0|expired,
///     due_local_date the valid-through date, site_id the asset's site) and sends one derived_validity_due notice per claim to each user holding the
///     Supervisor/Approver baseline role at the asset's site.
/// T4. Attach by flag (PEN-43). A template attachment rule {targetKind "pack_flag", targetId (the platform.pack_flag_definition id), autoAttach}
///     on the existing template create and PUT routes; an unknown definition id answers 422 flag_definition_not_found "That asset flag does not
///     exist." and nothing is stored. The fixture flag food_contact (test_pack, applies_to any: an asset or a storeroom) is inserted as the superuser
///     (<see cref="EnsureFoodContactAsync"/>). Creation writes workorders.checklist.attached_by_flag (entity the work order or the payload naming it).
///     The completion refusal of a pending required step is the BUILT one (K: SAF-43a, pinned): 409 or 422 naming the step's label.
/// T5. Limit sets (PEN-44; area checklists, verb administer). GET /checklists/limit-sets answers {items:[{id, sourceKind, assetClassId, packCode,
///     limitKey, minValue, maxValue, unitValueId, effectiveFrom, retiredAt, citation, rowVersion}]} plus the note "A change applies to work orders
///     created after the change."; GET /checklists/limit-sets/{id}; POST /checklists/limit-sets {sourceKind asset_class|pack, assetClassId,
///     packCode, limitKey, minValue, maxValue, unitValueId, effectiveFrom, citation} 201; PUT /checklists/limit-sets/{id} {minValue, maxValue,
///     unitValueId, effectiveFrom, citation, rowVersion} answers 200 with the NEW row (the old row retired); POST .../{id}/retire {reason}. Refusals:
///     422 limit_range_invalid "Give a minimum, a maximum, or both; the minimum cannot be above the maximum.", 422 limit_unit_mismatch "The unit
///     does not match the step's unit." (checked against the published template steps naming the key), 404 limit_set_not_found. A template step
///     gains limitKey and onOutOfRange none|notify|follow_up|follow_up_and_notify (default none); the step view gains limitKey, onOutOfRange,
///     minValue, maxValue (the snapshot). Out of range on a number step: result stays done, outOfTolerance true; notify sends the existing
///     checklist_step_failed notice to the step's notifyUserIds; follow_up uses the existing follow-up (followUpWorkOrderId on the step view);
///     workorders.step.range_actioned (entity the step id).
/// T6. Instruments (PEN-45). The step record body (PUT /work-orders/{id}/steps/{stepId}, K5 A7) gains instrumentAssetId and instrumentReason; the
///     step view gains instrumentAssetId, instrumentReason. Refusals: 404 asset_not_found (unknown body), 422 not_a_measuring_instrument "This asset
///     is not marked as a measuring instrument.", 422 instrument_reason_required "This instrument is overdue for calibration or out of service. Give
///     a reason to use it.", 422 step_not_a_reading "Only reading steps can name an instrument.". GET /instruments/{assetId}/readings?from=&amp;to=
///     &amp;page= answers {items:[{readingId, source work_order_step|inspection_reading, workOrderId, workOrderNumber, stepName, value, unit,
///     occurredAtLocal ("yyyy-MM-dd HH:mm" in the order's site zone), inTolerance, performerName, instrumentReason, amended}]}; 422 range_too_long
///     (over 366 days), 422 range_invalid (from after to). The calibration view (GET /inventory/calibration/{id}) of an out-of-tolerance record
///     lists in impactedWorkOrders the orders whose readings named the instrument between the last good calibration and this one; impactNote no
///     longer says "not listed on the order is not shown". A closed order's instrument is corrected only by the existing addendum route POST
///     /work-orders/{id}/addenda {reason, targetKind "work_order_step", targetId the step, fieldName "instrument_asset_id", newValue the instrument id}.
/// T7. Part checks (PEN-46; RS-19: food_grade is a plain part attribute, editable through the part editor). The part body and view gain foodGrade
///     (true|false|null). Administration (area inventory, verb administer): GET /inventory/part-checks {items:[{id, packCode, partAttribute,
///     requiredValue, targetFlagCode, appliesTo, onEvents, message, active, retiredAt, rowVersion}]}; GET /inventory/part-checks/{id}; POST
///     /inventory/part-checks {packCode, partAttribute food_grade, requiredValue, targetFlagCode, appliesTo asset|storeroom, onEvents [issue|receipt],
///     message} 201; PUT /{id}; POST /{id}/retire {reason}. Refusals 404 part_check_not_found, 422 check_attribute_unknown. The issue body (POST
///     /work-orders/{id}/part-lines/{lineId}/issue), the stock receive body (POST /inventory/stock/receive), the purchase receipt body (POST
///     /purchasing/orders/{id}/receipts) and the transfer receive body (POST /inventory/transfers/{id}/receive) gain warningReason; a warning
///     without a reason of 3+ characters answers 422 warning_reason_required with the warning texts ("warnings":[{checkId, message}]) and no
///     movement. The issue target is every asset line of the order (the line's own asset when set); the receipt target is the storeroom that holds
///     the receiving bin. A food_grade null warns with "Food-grade is not recorded for this part and the storeroom holds food-contact material."
///     (the check's own message otherwise). The warning row is app.part_check_warning (one per movement and check; unique on the client operation id).
/// T8. Timed entries (PEN-47; parent kinds work_order and pack_record; edit right of the parent). POST /records/{kind}/{id}/timed-plans {planKey,
///     startedAt, intervalMinutes, slotCount, graceMinutes, remindUserId} 201 {id, state running, slots:[{slotNo, dueAt, dueLocal "HH:mm"}]};
///     GET /records/{kind}/{id}/timed-entries answers {plans:[{id, planKey, state, slots:[{slotNo, dueAt, dueLocal, status open|on_time|late|missed}],
///     entries:[{id, slotNo, dueAt, occurredAt, recordedAt, timeliness, isAddendum, addendumReason, note}]}]}; POST .../timed-plans/{planId}/entries
///     {slotNo (null = next open slot), occurredAt, note} 201 the entry; POST .../timed-plans/{planId}/entries/addendum {slotNo, occurredAt, note,
///     reason} 201; POST .../timed-plans/{planId}/end {reason}. Refusals: 409 timed_plan_running, 409 timed_entry_slot_taken (body carries the
///     stored entry id), 422 record_closed_addendum_only "This record is closed. Add an addendum with a reason.", 422 addendum_reason_required
///     "Give a reason of at least 3 characters.", 422 record_open_no_addendum, 404 timed_plan_not_found. Worker job TimedEntryReminderJobs claims
///     app.reminder_log (item_type timed_entry, item_id the plan id, threshold "slot-n", due_local_date the slot's site-local date, site_id the
///     parent's site) and sends one timed_entry_missed notice to remindUserId or the site supervisors; records.timedentry.missed once per slot.
///     The retention fork (K5 A11, polymorphic parent): the developer chooses (for example a nullable work_order_id beside parent_kind/parent_id);
///     the tests read only parent_kind and parent_id.
/// T9. Events (three segments): <see cref="AllEvents"/>; existing two-segment names kept (checklists.template.updated, inventory.part.updated).
/// T10. Sweep and visibility: every new GET route answers an external caller of either kind (sign_only, external_read) with none of the R6 data
///     (R6SweepTests); a caller without the site answers the unknown-id 404 (Run9R6IsolationTests).
/// </summary>
public static class R6Q
{
    public const string ApiV1 = "/api/v1";
    public const string AssetsApi = ApiV1 + "/assets";
    public const string Timeline = ApiV1 + "/timeline/assets";
    public const string LimitSets = ApiV1 + "/checklists/limit-sets";
    public const string Instruments = ApiV1 + "/instruments";
    public const string PartChecks = ApiV1 + "/inventory/part-checks";
    public const string RecordsApi = ApiV1 + "/records";
    public const string WoApi = ApiV1 + "/work-orders";
    public const string Problem404 = R2Pack.Problem404;

    // ------------------------------------------------------------------------------------------- events (T9)
    public const string CouplingStarted = "assets.coupling.started";
    public const string CouplingEnded = "assets.coupling.ended";
    public const string CouplingCorrected = "assets.coupling.corrected";
    public const string ValidityDerived = "assets.validity.derived";
    public const string ValiditySuperseded = "assets.validity.superseded";
    public const string ValidityReminded = "assets.validity.reminded";
    public const string AttachedByFlag = "workorders.checklist.attached_by_flag";
    public const string LimitSetCreated = "checklists.limitset.created";
    public const string LimitSetUpdated = "checklists.limitset.updated";
    public const string LimitSetRetired = "checklists.limitset.retired";
    public const string RangeActioned = "workorders.step.range_actioned";
    public const string InstrumentNamed = "workorders.reading.instrument_named";
    public const string PartCheckCreated = "inventory.partcheck.created";
    public const string PartCheckUpdated = "inventory.partcheck.updated";
    public const string PartCheckRetired = "inventory.partcheck.retired";
    public const string PartCheckWarned = "inventory.partcheck.warned";
    public const string PlanStarted = "records.timedentryplan.started";
    public const string EntryRecorded = "records.timedentry.recorded";
    public const string EntryAddended = "records.timedentry.addended";
    public const string EntryMissed = "records.timedentry.missed";
    public const string PlanEnded = "records.timedentryplan.ended";

    public static readonly string[] AllEvents =
    [
        CouplingStarted, CouplingEnded, CouplingCorrected, ValidityDerived, ValiditySuperseded, ValidityReminded, AttachedByFlag, LimitSetCreated, LimitSetUpdated,
        LimitSetRetired, RangeActioned, InstrumentNamed, PartCheckCreated, PartCheckUpdated, PartCheckRetired, PartCheckWarned, PlanStarted, EntryRecorded, EntryAddended,
        EntryMissed, PlanEnded,
    ];

    // ------------------------------------------------------------------------------------------- codes and texts
    public const string CouplingOverlap = "coupling_overlap";
    public const string CouplingSelf = "coupling_self";
    public const string NotCouplable = "asset_not_couplable";
    public const string StartInFuture = "coupling_start_in_future";
    public const string AssetNotFound = "asset_not_found";
    public const string SelfText = "An asset cannot be coupled to itself.";
    public const string NotCouplableText = "A retired or disposed asset cannot be coupled.";
    public const string EndBeforeStartText = "The end date cannot be before the start date.";
    public const string FutureText = "The start date cannot be in the future.";
    public static string OverlapText(string from) => $"These assets are already coupled from {from}; end that coupling first.";

    public const string FlagDefinitionNotFound = "flag_definition_not_found";
    public const string FlagDefinitionNotFoundText = "That asset flag does not exist.";

    public const string LimitRangeInvalid = "limit_range_invalid";
    public const string LimitUnitMismatch = "limit_unit_mismatch";
    public const string LimitSetNotFound = "limit_set_not_found";
    public const string LimitRangeText = "Give a minimum, a maximum, or both; the minimum cannot be above the maximum.";
    public const string LimitUnitText = "The unit does not match the step's unit.";
    public const string LimitChangeNote = "A change applies to work orders created after the change.";

    public const string NotAnInstrument = "not_a_measuring_instrument";
    public const string ReasonRequiredCode = "instrument_reason_required";
    public const string NotAReading = "step_not_a_reading";
    public const string NotAnInstrumentText = "This asset is not marked as a measuring instrument.";
    public const string ReasonRequiredText = "This instrument is overdue for calibration or out of service. Give a reason to use it.";
    public const string NotAReadingText = "Only reading steps can name an instrument.";
    public const string RangeTooLong = "range_too_long";
    public const string RangeInvalid = "range_invalid";
    public const string OldImpactLimitation = "not listed on the order is not shown";

    public const string WarningReasonRequired = "warning_reason_required";
    public const string PartCheckNotFound = "part_check_not_found";
    public const string CheckAttributeUnknown = "check_attribute_unknown";
    public const string FoodGradeUnknownText = "Food-grade is not recorded for this part and the storeroom holds food-contact material.";

    public const string PlanRunning = "timed_plan_running";
    public const string SlotTaken = "timed_entry_slot_taken";
    public const string ClosedAddendumOnly = "record_closed_addendum_only";
    public const string AddendumReasonRequired = "addendum_reason_required";
    public const string OpenNoAddendum = "record_open_no_addendum";
    public const string PlanNotFound = "timed_plan_not_found";
    public const string ClosedText = "This record is closed. Add an addendum with a reason.";
    public const string AddendumReasonText = "Give a reason of at least 3 characters.";

    public const string ValidityNotice = "derived_validity_due";
    public const string MissedNotice = "timed_entry_missed";
    public const string StepFailedNotice = "checklist_step_failed";

    // fixture codes
    public const string FoodContact = "food_contact";
    public const string ValidityPack = "test_pack_validity";
    public const string AnnualInspection = "test_pack_annual_inspection";
    public const string ValiditySet = "assets.validity." + AnnualInspection;

    // ------------------------------------------------------------------------------------------- time (T1)

    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0) => R5.Chi(y, m, d, h, min);

    public static DateTimeOffset Mar(int day, int hour, int minute = 0, int year = 2027) => R5.Chi(year, 3, day, hour, minute);

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- generic

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid id) => R5.AuditTextAsync(fx, org, action, id);

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what) => await Inv.NotFoundBodyAsync(res, what);

    /// <summary>The unknown-id body of <paramref name="unknownPath"/> equals the body of <paramref name="path"/> (the same 404, no oracle).</summary>
    public static async Task SameAsUnknownAsync(ApiClient c, string path, string unknownPath, string what) =>
        Assert.Equal(await NotFoundAsync(await c.GetAsync(unknownPath), "unknown " + what), await NotFoundAsync(await c.GetAsync(path), what));

    public static Task<long> RowsAsync(TestDatabase fx, Guid org, string table, string where = "true", params (string Name, object? Value)[] p) =>
        fx.CountAsync(org, $"SELECT count(*) FROM app.{table} WHERE {where}", p);

    /// <summary>A Supervisor/Approver of <paramref name="site"/> (the "site supervisors" of PEN-42 and PEN-47), signed in on the mutable host.</summary>
    public static Task<(Guid Id, ApiClient Client)> SupervisorAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string who = "Sam") =>
        UserAsync(fx, x, BaselineRoles.Supervisor, who, site);

    // ------------------------------------------------------------------------------------------- assets

    public sealed record AssetRef(Guid Id, Guid Location, Guid Class, string Tag);

    /// <summary>An asset of class <paramref name="cls"/> (a fresh class when null) in a fresh location at <paramref name="site"/>.</summary>
    public static async Task<AssetRef> AssetAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string name, string tag, Guid? cls = null)
    {
        var klass = cls ?? await fx.ClassAsync(x.Org, "R6 class " + Hex(4));
        var loc = await fx.LocationAsync(x.Org, site, "R6 area " + Hex(4));
        var fullTag = tag + "-" + Hex(4).ToUpperInvariant();
        var id = await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(klass, loc, name, fullTag));
        return new AssetRef(id, loc, klass, fullTag);
    }

    public static async Task RetireAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset) =>
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{AssetsApi}/{asset}/retire", new
        {
            reasonValueId = await fx.ListValueAsync(x.Org, "Retirement reason", "end_of_life"), reasonText = (string?)null, effectiveAt = (DateTimeOffset?)null,
            backdateReason = (string?)null, children = (string?)null, rowVersion = await R4Assets.RowVersionAsync(x.AdminA, asset),
        }), "retire the asset");

    /// <summary>A meter on <paramref name="asset"/> and one reading at <paramref name="at"/> (a timeline event dated by its site-local day).</summary>
    public static async Task<Guid> MeterReadingAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset, decimal value, DateTimeOffset at, Guid? meter = null)
    {
        var m = meter ?? await R5Meters.CreateMeterAsync(x.AdminA, asset, R5Meters.Meter("Odometer " + Hex(4), await fx.ListValueAsync(x.Org, "Meter unit", "miles")));
        await R5Meters.ReadAsync(x.AdminA, m, value, at);
        return m;
    }

    // ------------------------------------------------------------------------------------------- couplings (T2)

    public static Dictionary<string, object?> CouplingBody(Guid partner, string startedOn, string? endedOn = null, string? note = "Tractor and trailer (QA)") => new()
    {
        ["partnerAssetId"] = partner, ["startedOn"] = startedOn, ["endedOn"] = endedOn, ["couplingKindValueId"] = null, ["note"] = note,
    };

    public static Task<HttpResponseMessage> CoupleAsync(ApiClient c, Guid asset, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/couplings", body, op);

    public static async Task<Guid> CoupleOkAsync(ApiClient c, Guid asset, Guid partner, string startedOn, string? endedOn = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await CoupleAsync(c, asset, CouplingBody(partner, startedOn, endedOn)), $"couple {asset} with {partner} from {startedOn}"));

    public static Task<JsonObject[]> CouplingsAsync(ApiClient c, Guid asset) => R9Calc.ListAsync(c, $"{AssetsApi}/{asset}/couplings");

    public static async Task<int> CouplingRvAsync(TestDatabase fx, Guid org, Guid coupling) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.asset_coupling WHERE id = @i", ("i", coupling)));

    public static async Task<HttpResponseMessage> EndCouplingAsync(TestDatabase fx, R9Calc.Ctx x, ApiClient c, Guid asset, Guid coupling, string endedOn, int? rowVersion = null) =>
        await c.PutAsync($"{AssetsApi}/{asset}/couplings/{coupling}/end", new { endedOn, reason = "Trailer dropped at the yard (QA)", rowVersion = rowVersion ?? await CouplingRvAsync(fx, x.Org, coupling) });

    public static async Task<HttpResponseMessage> CorrectCouplingAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset, Guid coupling, string startedOn, string? endedOn, string? reason) =>
        await x.AdminA.PutAsync($"{AssetsApi}/{asset}/couplings/{coupling}",
            new { startedOn, endedOn, note = "Tractor and trailer (QA)", reason, rowVersion = await CouplingRvAsync(fx, x.Org, coupling) });

    public static Task<long> CouplingRowsAsync(TestDatabase fx, Guid org, Guid a, Guid b) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_coupling WHERE (asset_lo_id = @a AND asset_hi_id = @b) OR (asset_lo_id = @b AND asset_hi_id = @a)", ("a", a), ("b", b));

    /// <summary>The timeline items of <paramref name="asset"/> (coupled history on or off).</summary>
    public static async Task<JsonObject[]> TimelineAsync(ApiClient c, Guid asset, bool coupled) =>
        R9Calc.Items((await R9Calc.OkAsync(await c.GetAsync($"{Timeline}/{asset}?includeCoupled={(coupled ? "true" : "false")}&pageSize=200"), "GET timeline"))["items"]);

    public static JsonObject? MeterDay(JsonObject[] items, Guid meter, string day) =>
        items.FirstOrDefault(i => (string?)i["detailRef"] == $"meter_day:{meter}:{day}");

    // ------------------------------------------------------------------------------------------- validity (T3)

    private static string Components()
    {
        var parts = Enumerable.Range(1, 12).Select(i =>
            $$"""{ "code": "comp_{{i:00}}", "label": "Component {{i}}", "kind": "choice", "choices": ["pass", "fail"], "required": true }""");
        return string.Join(",\n                ", parts);
    }

    public static readonly string ValidityManifest = $$"""
        {
          "pack_code": "test_pack_validity", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, validity)",
          "record_types": [
            { "code": "test_pack_annual_inspection", "name": "Annual inspection", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack_validity", "signature_level": "simple",
              "fields_schema": [
                { "code": "performed_on", "label": "Performed on", "kind": "date", "required": true },
                {{Components()}} ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] }
          ]
        }
        """;

    /// <summary>The validity fixture pack registered and switched on, and its rule set (derivation, months, all passed, leads) as organization rule data.</summary>
    public static async Task ValiditySetupAsync(TestDatabase fx, R9Calc.Ctx x, string derivation = "end_of_month_plus_months", int months = 12)
    {
        Assert.True(await R3Sig.ExtraPackAsync(fx, ValidityPack, ValidityManifest), "the validity fixture pack content is accepted (record type with a date and twelve pass/fail components)");
        await R9Calc.OkAsync(await R3Sig.SwitchPackAsync(x.AdminA, ValidityPack, "on"), "switch test_pack_validity on");
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            SELECT @o, uuidv7(), @n, 1, 'Test source (QA fixture pack, validity)', DATE '2026-01-01', 'approved', @a, now(), @c, @c
            WHERE NOT EXISTS (SELECT 1 FROM rules.rule_set WHERE org_id = @o AND name = @n)
            """, ("o", x.Org), ("n", ValiditySet), ("a", x.O.Admin2Id), ("c", x.AdminAId));
        foreach (var (key, kind, column, value) in new (string, string, string, object)[]
                 {
                     ("derivation", "text", "value_text", derivation), ("months", "number", "value_number", (decimal)months), ("requires_all_passed", "bool", "value_bool", true),
                     ("lead_days", "json", "value_json", "[30, 14, 7, 0]"),
                 })
        {
            var cast = kind == "json" ? "@v::jsonb" : "@v";
            await fx.SuperExecAsync($"""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, {column}, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, @kind, {cast}, 'Test source (QA fixture pack, validity)', DATE '2026-01-01', @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
                  AND NOT EXISTS (SELECT 1 FROM rules.rule_value v WHERE v.rule_set_id = s.id AND v.rule_key = @k)
                """, ("o", x.Org), ("k", key), ("kind", kind), ("v", value), ("c", x.AdminAId), ("n", ValiditySet));
        }
    }

    public static Dictionary<string, object?> InspectionFields(string performedOn, int failed = 0)
    {
        var f = new Dictionary<string, object?> { ["performed_on"] = performedOn };
        for (var i = 1; i <= 12; i++) f[$"comp_{i:00}"] = i <= failed ? "fail" : "pass";
        return f;
    }

    /// <summary>A closed annual inspection pack record on <paramref name="asset"/> performed on <paramref name="performedOn"/>; its id.</summary>
    public static async Task<Guid> ClosedInspectionAsync(R9Calc.Ctx x, Guid asset, Guid site, string performedOn, int failed = 0)
    {
        var made = await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody(AnnualInspection, site, "Annual inspection " + Hex(4), InspectionFields(performedOn, failed), asset: asset),
            "create the annual inspection record");
        var id = R9Calc.Id(made);
        await R2Pack.StatusOkAsync(x.AdminA, id, "closed");
        return id;
    }

    public static Task<JsonObject[]> ValidityAsync(ApiClient c, Guid asset) => R9Calc.ListAsync(c, $"{AssetsApi}/{asset}/validity");

    /// <summary>"valid_through|state|record_id|superseded_by set" rows of app.derived_validity for an asset, oldest first (database truth).</summary>
    public static Task<List<string>> ValidityRowsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT valid_through::text || '|' || state || '|' || record_id::text || '|' || (superseded_by_id IS NOT NULL)::text
            FROM app.derived_validity WHERE asset_id = @a ORDER BY derived_at, id
            """, ("a", asset)));

    public static Task DerivedValidityJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("DerivedValidityJobs", org, at, times);

    public static Task<List<string>> ClaimsAsync(TestDatabase fx, Guid org, string itemType) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT threshold || '|' || due_local_date::text FROM app.reminder_log WHERE item_type = @t ORDER BY threshold", ("t", itemType)));

    // ------------------------------------------------------------------------------------------- pack flags (T4)

    private static readonly SemaphoreSlim FlagGate = new(1, 1);
    private static bool _flag;

    /// <summary>The fixture flag food_contact of test_pack (applies to an asset or a storeroom), inserted as the superuser (pack content as data, D1).</summary>
    public static async Task EnsureFoodContactAsync(TestDatabase fx)
    {
        await R2Pack.EnsureTestPackAsync(fx);
        await FlagGate.WaitAsync();
        try
        {
            if (_flag) return;
            await fx.EnsurePackFlagAsync(R2Pack.PackCode, FoodContact, "Food-contact equipment or store");
            await fx.SuperExecAsync("UPDATE platform.pack_flag_definition SET applies_to = 'any', row_version = row_version + 1 WHERE code = 'food_contact' AND applies_to <> 'any'");
            _flag = true;
        }
        finally
        {
            FlagGate.Release();
        }
    }

    public static async Task<Guid> FlagDefinitionIdAsync(TestDatabase fx, string code = FoodContact)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<Guid>(super, "SELECT id FROM platform.pack_flag_definition WHERE code = @c", ("c", code));
    }

    public static async Task FlagAssetAsync(ApiClient c, Guid asset, string code = FoodContact) =>
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(c, asset, code), $"flag {code} on the asset");

    public static async Task FlagStoreroomAsync(ApiClient c, Guid storeroom, string code = FoodContact) =>
        await R9Calc.OkAsync(await R4P.FlagAsync(c, R4P.StockLocationsApi, storeroom, code), $"flag {code} on the storeroom");

    // ------------------------------------------------------------------------------------------- work orders and checklists

    /// <summary>A corrective work order on <paramref name="assets"/> (location = the first asset's) created by <paramref name="c"/> (default administrator A); its id.</summary>
    public static async Task<Guid> OrderOnAsync(TestDatabase fx, R9Calc.Ctx x, AssetRef[] assets, ApiClient? c = null, string? op = null, string type = "corrective",
        string title = "Corrective work (R6 QA)") =>
        R9Calc.Id(await R9Calc.OkAsync(await CreateOrderAsync(fx, x, assets, c, op, type, title), "create work order"));

    public static async Task<HttpResponseMessage> CreateOrderAsync(TestDatabase fx, R9Calc.Ctx x, AssetRef[] assets, ApiClient? c = null, string? op = null, string type = "corrective",
        string title = "Corrective work (R6 QA)") =>
        await R9Calc.OpPostAsync(c ?? x.AdminA, WoApi, await OrderBodyAsync(fx, x, assets, type, title), op);

    public static async Task<Dictionary<string, object?>> OrderBodyAsync(TestDatabase fx, R9Calc.Ctx x, AssetRef[] assets, string type = "corrective", string title = "Corrective work (R6 QA)") => new()
    {
        ["id"] = null, ["title"] = title, ["description"] = "Synthetic QA order (Run 9 R6)",
        ["typeId"] = await fx.ListValueAsync(x.Org, "Work order type", type), ["priorityId"] = await fx.ListValueAsync(x.Org, "Work order priority", "routine"),
        ["locationId"] = assets[0].Location, ["assetIds"] = assets.Select(a => a.Id).ToArray(), ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
        ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
    };

    /// <summary>Approve and start (In progress) with the administrator.</summary>
    public static async Task StartAsync(ApiClient c, Guid wo)
    {
        await WoQa.StepAsync(c, wo, "approve");
        await WoQa.StepAsync(c, wo, "start");
    }

    /// <summary>Superuser set-up (never asserted): the order is closed (Closed is locked; the close path is the Run 3 closeout, out of R6 scope).</summary>
    public static Task CloseBySqlAsync(TestDatabase fx, Guid wo) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w", ("w", wo));

    /// <summary>"Degrees C" and "Kilograms" of the organization's Meter unit list (added once through the config list API).</summary>
    public static async Task<(Guid DegC, Guid Kg)> UnitsAsync(TestDatabase fx, R9Calc.Ctx x) =>
        (await R5.ListValueAsync(fx, x, "Meter unit", "degc", "degrees C"), await R5.ListValueAsync(fx, x, "Meter unit", "kg", "Kilograms"));

    public static Dictionary<string, object?> NumberStep(string label, Guid unit, string? limitKey = null, string onOutOfRange = "none", decimal? min = null, decimal? max = null,
        Guid[]? notifyUsers = null)
    {
        var s = R4aQa.Step("number", label, unit: unit, min: min, max: max, notifyUsers: notifyUsers);
        s["limitKey"] = limitKey;
        s["onOutOfRange"] = onOutOfRange;
        return s;
    }

    public static Task<HttpResponseMessage> RecordStepAsync(ApiClient c, Guid wo, Guid step, string result, string? value = null, Guid? instrument = null, string? instrumentReason = null,
        string? skipReason = null, string? op = null) =>
        R4aQa.WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), async () => await c.PutAsync($"{WoApi}/{wo}/steps/{step}", new
        {
            result, value, choiceValue = (string?)null, photoIds = Array.Empty<Guid>(), note = (string?)null, skipReason, occurredAt = (DateTimeOffset?)null,
            lateReason = (string?)null, rowVersion = await R4aQa.StepRvAsync(c, wo, step), instrumentAssetId = instrument, instrumentReason,
        }));

    public static async Task<JsonObject> StepDbRowAsync(TestDatabase fx, Guid org, Guid step) =>
        await R6aQa.RowAsync(fx, org, "SELECT to_jsonb(s)::text FROM app.work_order_step s WHERE id = @id", step);

    /// <summary>Steps with <paramref name="label"/> on the order (database truth: one per template copy).</summary>
    public static Task<long> StepsLabelledAsync(TestDatabase fx, Guid org, Guid wo, string label) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w AND label = @l", ("w", wo), ("l", label));

    // ------------------------------------------------------------------------------------------- limit sets (T5)

    public static Dictionary<string, object?> LimitBody(Guid cls, string key, decimal? min, decimal? max, Guid? unit, string effectiveFrom = "2027-01-01") => new()
    {
        ["sourceKind"] = "asset_class", ["assetClassId"] = cls, ["packCode"] = null, ["limitKey"] = key, ["minValue"] = min, ["maxValue"] = max, ["unitValueId"] = unit,
        ["effectiveFrom"] = effectiveFrom, ["citation"] = null,
    };

    public static Task<HttpResponseMessage> CreateLimitAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, LimitSets, body);

    public static async Task<Guid> LimitOkAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.Id(await R9Calc.OkAsync(await CreateLimitAsync(c, body), "create limit set"));

    public static async Task<HttpResponseMessage> UpdateLimitAsync(TestDatabase fx, R9Calc.Ctx x, Guid set, decimal? min, decimal? max, Guid? unit, string effectiveFrom) =>
        await x.AdminA.PutAsync($"{LimitSets}/{set}", new
        {
            minValue = min, maxValue = max, unitValueId = unit, effectiveFrom, citation = (string?)null,
            rowVersion = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.checklist_limit_set WHERE id = @i", ("i", set))),
        });

    // ------------------------------------------------------------------------------------------- instruments (T6)

    /// <summary>A measuring instrument at <paramref name="site"/> with an approved in-tolerance calibration performed <paramref name="performedOn"/>, next due <paramref name="nextDue"/>.</summary>
    public static async Task<AssetRef> InstrumentAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string tag, DateOnly performedOn, DateOnly nextDue)
    {
        var a = await AssetAsync(fx, x, site, "Thermometer " + tag, tag);
        await R9Calc.OkAsync(await Inv.SetInstrumentAsync(x.AdminA, a.Id), "mark measuring instrument");
        await CalibrateAsync(x, a.Id, performedOn, nextDue, 10.00m);
        return a;
    }

    /// <summary>An approved calibration (recorded by A, approved by B) of one point; as-found <paramref name="asFound"/> (10.00 in tolerance, 10.20 out).</summary>
    public static async Task<Guid> CalibrateAsync(R9Calc.Ctx x, Guid asset, DateOnly performedOn, DateOnly? nextDue, decimal asFound)
    {
        var at = Now;
        Now = R5.Chi(performedOn.Year, performedOn.Month, performedOn.Day, 16);
        try
        {
            var made = await R9Calc.OkAsync(await Inv.RecordCalAsync(x.AdminA, Inv.CalBody(asset, null, performedOn, nextDue, nextDue is null, Inv.CalPoint(asFound, 10.00m))), "record calibration");
            var id = R9Calc.Id(made);
            await R9Calc.OkAsync(await Inv.ApproveCalAsync(x.AdminB, id), "approve calibration");
            return id;
        }
        finally
        {
            Now = at;
        }
    }

    public static Task<HttpResponseMessage> ReadingsAsync(ApiClient c, Guid instrument, string from, string to) =>
        c.GetAsync($"{Instruments}/{instrument}/readings?from={from}&to={to}");

    public static async Task<JsonObject[]> ReadingsOkAsync(ApiClient c, Guid instrument, string from, string to) =>
        R9Calc.Items(await R9Calc.OkAsync(await ReadingsAsync(c, instrument, from, to), "GET instrument readings"));

    // ------------------------------------------------------------------------------------------- part checks (T7)

    /// <summary>The Run 5 inventory context built on the R6 organization (its own units), so the Inv helpers run on the mutable host.</summary>
    public static async Task<Inv.Ctx> InvAsync(R9Calc.Ctx x) => new()
    {
        O = x.O, SiteA = x.South, SiteB = x.Main, Admin = x.AdminA, Admin2 = x.AdminB,
        Each = await Inv.UnitAsync(x.AdminA, "Each (QA R6)", "count", 0), Lb = await Inv.UnitAsync(x.AdminA, "Litre (QA R6)", "volume", 3),
        Case = await Inv.UnitAsync(x.AdminA, "Case (QA R6)", "count", 0),
    };

    /// <summary>A part (food grade <paramref name="foodGrade"/>) in base unit <paramref name="unit"/>; its id. The part body carries foodGrade (T7).</summary>
    public static async Task<Guid> PartAsync(ApiClient c, Guid unit, string description, bool? foodGrade)
    {
        var body = Inv.PartBody(unit, description: description);
        body["foodGrade"] = foodGrade;
        return R9Calc.Id(await R9Calc.OkAsync(await Inv.CreatePartAsync(c, body), "create part " + description));
    }

    public static Dictionary<string, object?> CheckBody(string appliesTo, string[] events, string message = "This part is not food grade and the equipment is food-contact.",
        string attribute = "food_grade") => new()
    {
        ["packCode"] = R2Pack.PackCode, ["partAttribute"] = attribute, ["requiredValue"] = true, ["targetFlagCode"] = FoodContact, ["appliesTo"] = appliesTo,
        ["onEvents"] = events, ["message"] = message,
    };

    public static Task<HttpResponseMessage> CreateCheckAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, PartChecks, body);

    public static async Task<Guid> CheckOkAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.Id(await R9Calc.OkAsync(await CreateCheckAsync(c, body), "create part check"));

    public static Task<HttpResponseMessage> IssueAsync(ApiClient c, Guid wo, Guid line, Guid bin, decimal quantity, string? reason, string? op = null) =>
        Inv.LineActionAsync(c, wo, line, "issue", new Dictionary<string, object?> { ["binId"] = bin, ["quantity"] = quantity, ["unitId"] = null, ["override"] = null, ["warningReason"] = reason }, op);

    public static Task<HttpResponseMessage> StockReceiveAsync(ApiClient c, Guid part, Guid bin, decimal quantity, Guid unit, string? reason, string? op = null)
    {
        var body = Inv.ReceiveBody(part, bin, quantity, unit, 2.5m);
        body["warningReason"] = reason;
        return Inv.ReceiveAsync(c, body, op);
    }

    public static Task<long> WarningRowsAsync(TestDatabase fx, Guid org, Guid part) => RowsAsync(fx, org, "part_check_warning", "part_id = @p", ("p", part));

    public static Task<long> MovementsAsync(TestDatabase fx, Guid org, Guid part) => RowsAsync(fx, org, "stock_transaction", "part_id = @p", ("p", part));

    // ------------------------------------------------------------------------------------------- timed entries (T8)

    public static string PlanPath(string kind, Guid parent) => $"{RecordsApi}/{kind}/{parent}/timed-plans";

    public static Dictionary<string, object?> PlanBody(DateTimeOffset startedAt, int interval, int slots, int grace = 5, string key = "fire_watch", Guid? remind = null) => new()
    {
        ["planKey"] = key, ["startedAt"] = startedAt, ["intervalMinutes"] = interval, ["slotCount"] = slots, ["graceMinutes"] = grace, ["remindUserId"] = remind,
    };

    public static Task<HttpResponseMessage> StartPlanAsync(ApiClient c, string kind, Guid parent, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, PlanPath(kind, parent), body, op);

    public static async Task<JsonObject> PlanOkAsync(ApiClient c, string kind, Guid parent, Dictionary<string, object?> body) =>
        await R9Calc.OkAsync(await StartPlanAsync(c, kind, parent, body), "start a timed entry plan");

    public static Task<HttpResponseMessage> EntryAsync(ApiClient c, string kind, Guid parent, Guid plan, int? slot, string note = "no smoldering, checked west dock", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PlanPath(kind, parent)}/{plan}/entries", new { slotNo = slot, occurredAt = (DateTimeOffset?)null, note }, op);

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, string kind, Guid parent, Guid plan, int? slot, string? reason, string note = "fire watch log sheet entry") =>
        R9Calc.OpPostAsync(c, $"{PlanPath(kind, parent)}/{plan}/entries/addendum", new { slotNo = slot, occurredAt = (DateTimeOffset?)null, note, reason });

    public static async Task<JsonObject> EntriesAsync(ApiClient c, string kind, Guid parent) =>
        await R9Calc.OkAsync(await c.GetAsync($"{RecordsApi}/{kind}/{parent}/timed-entries"), "GET timed entries");

    public static JsonObject PlanOf(JsonObject view, Guid plan) =>
        R9Calc.Items(view["plans"]).SingleOrDefault(p => R9Calc.Id(p) == plan) ?? throw new InvalidOperationException($"plan {plan} in {view.ToJsonString()}");

    public static Task TimedEntryJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("TimedEntryReminderJobs", org, at, times);

    /// <summary>"slot_no|timeliness|is_addendum|recorded_at = due or later" rows of a plan (database truth).</summary>
    public static Task<List<string>> EntryRowsAsync(TestDatabase fx, Guid org, Guid plan) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(slot_no::text, '') || '|' || timeliness || '|' || is_addendum::text FROM app.record_timed_entry WHERE plan_id = @p ORDER BY slot_no NULLS LAST, recorded_at
            """, ("p", plan)));

    public static Task<string> PlanStateAsync(TestDatabase fx, Guid org, Guid plan) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.timed_entry_plan WHERE id = @p", ("p", plan)));

    /// <summary>An open inspection log pack record at <paramref name="site"/> (a pack_record parent; its closing status "closed").</summary>
    public static async Task<Guid> LogRecordAsync(R9Calc.Ctx x, Guid site) =>
        R9Calc.Id(await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody(R2Pack.InspectionLog, site, "Fire watch log " + Hex(4),
            new Dictionary<string, object?> { ["finding"] = "Hot work at the west dock" }), "create the log record"));

    public static bool IsStatus(HttpResponseMessage r, params HttpStatusCode[] s) => s.Contains(r.StatusCode);
}
