using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 QA helpers (QA17; equipment and operators: SAF-36, 09, 57 to 61, 05; Functional Spec Safety R4; Addendum S7, S9, S14, S19, S22,
/// S23, S27, S38; forks F501 to F505, F512, F528, F529, F540, F552), written red first on the SHIPPED Safety content (every file of
/// backend/src/Wrenchwell.Packs.Content/safety that carries R4 content is switched on at Plant 1 = x.South, beside energy control). Synthetic
/// data only. Reuses R12Pack / R12Rec (loader, switch, person-only seam, audit marks), R2Pack and R4P (people, records, qualifications, flags),
/// R5Ins / R4Pm (pre-use, inspections, sweeps), R6Q (orders, steps, limits), CustodyQa and R9Clk (ONE mutable clock). QA seams assumed (each
/// lives here once; the Developer honours them or raises them):
/// E1. Shipped shapes (structural Run12RoundR4Tests V6): content keys asset_classes [{code, name, parent_code?, identifier_required?,
///     citation}], checklist_templates [{code, name, kind checklist|inspection, inspection_tier?, asset_class, auto_attach?, starter, starter_label,
///     citation, steps[{label, step_type check, required, skippable, on_fail}]}], pm_definitions [{code, name, kind, asset_class, checklist_template,
///     active, regulated, hard_max_value?, hard_max_unit?, hard_max_action?, event_codes?, citation}], qualification_requirements whose
///     qualification_type carries max_validity_months, max_validity_citation and expiry_warn_lead_days (truck_operator: 36, 60), ruleSets
///     assets.idle_inspection (bands as data), record_types crane_component_certification (regulated, keep) and truck_operator_refresher_trigger
///     (keep). The organization rows are found by the manifest NAME of the item (app.asset_class, app.checklist_template and app.qualification_type
///     carry no code column today; a code column is the Developer's choice - then only <see cref="ClassAsync"/> and friends change).
/// E2. Pre-use (F528, SAF-57, SAF-58): the pre-use submit route is unchanged; a failed step whose template step has on_fail out_of_service
///     creates the one defect order and, in the same transaction, an out-of-service episode through the internal IOutOfServiceService (no work
///     order right needed): asset_status_event to_status out_of_service, source preuse, work_order_id = the defect order, reason
///     "Failed pre-use: &lt;label&gt;", created_by = the operator; audit assets.outofservice.set_by_check (entity asset, payload source, work order,
///     item label). Already out of service: the defect order is created and linked to the open episode, no second episode. A pass (no failed
///     item) on an out-of-service asset is 409 asset_out_of_service "OUT OF SERVICE: &lt;reason&gt;. This truck cannot be checked as passed until it
///     is returned to service." and writes nothing (no audit row). A second check of the same cycle (the same PM, asset and use day) keeps the
///     existing 409 ins_invalid_transition; the entry text "A check was already submitted for this use day" is the new message of that 409 when
///     the lines differ (QA reading of SAF-57-AC2; an identical retry stays 200, the PMS-23 double tap).
/// E3. Scan (SAF-58): GET /scan/resolve adds outOfServiceReason and outOfServiceSince (the open episode), null when in service.
/// E4. Idle (SAF-60): POST /assets/{id}/status takes idleSince (site-local date) on a move to standby or mothballed; required for those
///     moves when the caller is a person (default: the site-local today), refused 422 idle_since_in_future after today, stored on the status
///     event; audit assets.status.idle_recorded. A non-person actor (import, rule, AI) moving an asset to standby or mothballed is refused 403
///     regulated_action_person_only with one records.regulatedaction.refused row.
/// E5. Return to service out of standby or mothballed: POST /assets/{id}/status {status in_service} runs IReturnToServiceGate: the tiers of
///     assets.idle_inspection for the months idle (exactly 6 = complete, S38) need a sealed passed inspection instance whose PM checklist template
///     has that inspection_tier, performed on or after idle_since; else 409 return_to_service_inspection_required "A frequent inspection must be
///     recorded before this crane is returned to service" (the missing tiers listed in the body, missingTiers) and one
///     assets.returntoservice.refused row (own unit). A pass writes assets.returntoservice.gate_passed in the status change's transaction.
/// E6. GET /assets/{id}/return-readiness (assets.view) answers {assetId, status, idleSince, requiredTiers[], presentTiers[{tier,
///     inspectionId, performedOn}], missingTiers[], confirmations[{label, passed}], missingConfirmations[], ready}; 404 with the unknown-asset
///     body for another organization or an out-of-site caller.
/// E7. Inspection-driven out of service (SAF-61, SAF-05): a failed check step whose template on_fail is out_of_service, or a number step newly
///     out of range whose on_out_of_range is out_of_service, creates the follow-up order and sets the asset out of service in the step's
///     transaction (source inspection, resp. step_limit; reason "Failed inspection: &lt;label&gt;" resp. "Reading 5.1 mm outside 0 to 4.5 mm"; the
///     episode's work_order_id = the follow-up order); workorders.step.range_actioned keeps being written for the range case.
/// E8. Return of an out-of-service crane (SAF-61): POST /work-orders/{followUp}/return-to-service (existing D2a route) runs the gate: the shipped
///     crane_return_confirmation is auto-attached to crane orders, so the follow-up order carries its three steps; a step not passed (failed,
///     skipped or open) is 409 return_confirmation_incomplete naming it; every doer of the order (the Run 3 separation doer set: step recorders,
///     time entries, assignees) and the return signer must hold the requirement with mode block at signing (Designated person on class
///     overhead_crane) - else 409 qualification_required naming the person; both refusals write one assets.returntoservice.refused row. A
///     non-person caller is 403 regulated_action_person_only with one records.regulatedaction.refused row.
/// E9. Custody (SAF-36-AC3): CheckOutRequest adds acknowledgmentReason; a holder without a current qualification required with check_at
///     checkout for the asset's class gets 409 qualification_warning (body warnings) without a reason and 201 with one; one warning event
///     (assets.custody.operator_warned, or identity.qualificationwarning.shown with check point checkout per B-7: both are counted).
/// E10. Qualifications (SAF-36): SaveQualification adds evaluatedOn; under a type with max_validity_months the save needs evaluatedOn (422
///     evaluated_on_required), defaults expiresOn to evaluatedOn + months, and refuses a later expiry 422
///     qualification_validity_exceeds_maximum "Expiry cannot be later than 2030-02-10, 36 months after the evaluation" (nothing written, no audit
///     row). The expiry reminder lead of such a type is the pack's expiry_warn_lead_days (60) instead of the platform default.
/// E11. PM basis (SAF-05): PmScheduleInput adds basisKind and basisNote; required when a target asset (or an asset of a target class) holds a
///     protected flag the pack names as basis-requiring (process_critical) and the kind is an inspection kind; 422 basis_required /
///     basis_note_required (field errors or the code); the basis is stored on pm_schedule and in the pm_schedule_version snapshot. Setting that
///     flag on an asset with basis-less inspection PMs writes one scheduling.pmschedule.basis_missing_flagged (payload lists the PM ids) and
///     keeps the PMs active; a replay of the flag set with the same X-Client-Operation-Id writes none.
/// E12. Asset altered (SAF-59-AC3): POST /assets/{id}/altered {alteredOn, note} (assets.edit, X-Client-Operation-Id) answers 200 and writes
///     assets.asset.altered_recorded; the asset detail adds initialInspectionPending (true while an initial-tier instance is open).
/// E13. Assignment (SAF-09): the warning event of an acknowledged assignment is workorders.assignment.warning_acknowledged (or
///     identity.qualificationwarning.acknowledged per B-7: both counted) naming user, reason and requirement.
/// </summary>
public static class R12Eq
{
    public const string V1Api = "/api/v1";
    public const string Pm = V1Api + "/scheduling/pm";
    public const string AssetsApi = V1Api + "/assets";
    public const string WorkOrders = V1Api + "/work-orders";
    public const string CheckOut = V1Api + "/custody/check-out";

    // shipped codes (E1)
    public const string TruckClass = "powered_industrial_truck";
    public const string CraneClass = "overhead_crane";
    public const string HookClass = "crane_hook";
    public const string ChainClass = "crane_chain";
    public const string TruckStarter = "ww_safety.truck_preuse_starter";
    public const string PerShift = "ww_safety.truck_preuse_per_shift";
    public const string ReturnConfirmation = "ww_safety.crane_return_confirmation";
    public const string Certification = "crane_component_certification";
    public const string Refresher = "truck_operator_refresher_trigger";
    public const string TruckOperator = "truck_operator";
    public const string AuthorizedRepairer = "authorized_repairer";
    public const string DesignatedPerson = "designated_person";
    public const string RepairFlag = "safety.authorized_repair_only";
    public const string CriticalFlag = "safety.process_critical";
    public const string Evaluator = "truck_operator_evaluator";
    public const string Starter = "starter, review by your safety person";

    // events (spec 7; Developer aligns names, B-7)
    public const string OosByCheck = "assets.outofservice.set_by_check";
    public const string IdleRecorded = "assets.status.idle_recorded";
    public const string RtsRefused = "assets.returntoservice.refused";
    public const string RtsPassed = "assets.returntoservice.gate_passed";
    public const string Altered = "assets.asset.altered_recorded";
    public const string BasisMissing = "scheduling.pmschedule.basis_missing_flagged";
    public const string OperatorWarned = "assets.custody.operator_warned";
    public const string WarningShown = "identity.qualificationwarning.shown";
    public const string AssignAck = "workorders.assignment.warning_acknowledged";
    public const string WarningAck = "identity.qualificationwarning.acknowledged";
    public const string RangeActioned = "workorders.step.range_actioned";
    public const string PackFlagRefused = "assets.packflag.refused";
    // B18 fix (disclosed): a slot signature (POST /pack-records/{id}/signatures, RecordSigning) writes records.signature.signed
    // (RecordSigningEvents.Signed, Run 9 R3); records.packsignature.signed is the legacy record-level sign of PackRecordService, not this path
    public const string PackSigned = "records.signature.signed";

    // codes and texts (spec 5, E2-E11)
    public const string AssetOos = "asset_out_of_service";
    public const string InspectionRequired = "return_to_service_inspection_required";
    public const string InspectionRequiredText = "A frequent inspection must be recorded before this crane is returned to service";
    public const string ConfirmationIncomplete = "return_confirmation_incomplete";
    public const string QualificationRequired = "qualification_required";
    public const string QualificationWarning = "qualification_warning";
    public const string ExceedsMaximum = "qualification_validity_exceeds_maximum";
    public const string ExceedsText = "Expiry cannot be later than 2030-02-10, 36 months after the evaluation";
    public const string BasisRequired = "basis_required";
    public const string BasisNoteRequired = "basis_note_required";
    public const string UseDayText = "A check was already submitted for this use day";
    public const string OtherDayText = "This check was for another day; a missed day is never filled in later";

    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0) => R5.Chi(y, m, d, h, min);

    // ------------------------------------------------------------------------------------------- the shipped manifest (E1)

    private static IEnumerable<(string File, JsonElement Root)> ShippedFiles() =>
        Directory.EnumerateFiles(R12Pack.ShippedFolder, "*.pack.json").Select(f => (f, JsonDocument.Parse(File.ReadAllBytes(f)).RootElement.Clone()));

    private static IEnumerable<JsonElement> Items(JsonElement root, string key) =>
        root.TryGetProperty("content", out var c) && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The shipped item of <paramref name="key"/> with <paramref name="code"/> (asserted present).</summary>
    public static JsonElement Shipped(string key, string code)
    {
        var hit = ShippedFiles().SelectMany(f => Items(f.Root, key)).FirstOrDefault(i => Str(i, "code") == code);
        Assert.True(hit.ValueKind == JsonValueKind.Object, $"E1: the shipped Safety content carries {key} item {code}");
        return hit;
    }

    /// <summary>The qualification type (object) of the shipped requirement that names type <paramref name="typeCode"/>.</summary>
    public static JsonElement ShippedQualificationType(string typeCode)
    {
        var hit = ShippedFiles().SelectMany(f => Items(f.Root, "qualification_requirements"))
            .Select(r => r.TryGetProperty("qualification_type", out var q) ? q : default).FirstOrDefault(q => Str(q, "code") == typeCode);
        Assert.True(hit.ValueKind == JsonValueKind.Object, $"E1: a shipped qualification requirement names qualification type {typeCode}");
        return hit;
    }

    private static readonly string[] R4Keys = ["asset_classes", "checklist_templates", "pm_definitions"];

    /// <summary>The pack codes (and notice confirmations) of the shipped files carrying R4 content (E1), energy control excluded.</summary>
    public static List<(string Pack, object[] Confirmations)> R4Packs()
    {
        var packs = new List<(string, object[])>();
        foreach (var (_, root) in ShippedFiles())
        {
            var code = Str(root.GetProperty("pack"), "code")!;
            if (code == R12Rec.ShippedPack) continue;
            var r4 = R4Keys.Any(k => Items(root, k).Any()) || Items(root, "record_types").Any(t => Str(t, "code") is Certification or Refresher);
            if (!r4) continue;
            object[] confirmations = [.. Items(root, "notices").Select(n => R12Pack.Confirmation(Str(n, "code")!, n.GetProperty("version").GetInt32()))];
            packs.Add((code, confirmations));
        }

        Assert.True(packs.Count >= 1, "E1: a shipped Safety file carries the R4 content (asset_classes, checklist_templates, pm_definitions, the two record types)");
        return packs;
    }

    // ------------------------------------------------------------------------------------------- the world

    public sealed record Eq(R9Calc.Ctx X, Guid Truck, Guid Crane, Guid Hook, Guid Chain)
    {
        public Guid Org => X.Org;

        public Guid Site => X.South;
    }

    /// <summary>
    /// A fresh organization at <paramref name="at"/> (Now set first): the shipped energy control pack on at Plant 1 (x.South, Chicago) with its
    /// notices confirmed, then every R4 pack file switched on at Plant 1; the four shipped asset classes found by name (E1).
    /// </summary>
    public static async Task<Eq> WorldAsync(TestDatabase fx, string key, DateTimeOffset at)
    {
        var x = await R12Pack.OrgAsync(fx, "eq-" + key, at);
        await R12Rec.ShippedOnAsync(fx, x);
        foreach (var (pack, confirmations) in R4Packs())
        {
            var id = await R12Pack.PackIdAsync(fx, pack);
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "Plant 1 runs trucks and overhead cranes", confirmations), $"{pack} on at Plant 1");
        }

        return new Eq(x, await ClassAsync(fx, x.Org, TruckClass), await ClassAsync(fx, x.Org, CraneClass), await ClassAsync(fx, x.Org, HookClass), await ClassAsync(fx, x.Org, ChainClass));
    }

    /// <summary>The organization's asset class materialized from the shipped class <paramref name="code"/> (by its manifest name, E1).</summary>
    public static async Task<Guid> ClassAsync(TestDatabase fx, Guid org, string code)
    {
        var name = Str(Shipped("asset_classes", code), "name")!;
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_class WHERE name_normalized = lower(btrim(@n))", ("n", name)));
        Assert.True(ids.Count == 1, $"E1: the switch-on materialized asset class {code} (\"{name}\") once for the organization, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The organization's checklist template materialized from the shipped template <paramref name="code"/> (by name, E1).</summary>
    public static async Task<Guid> TemplateAsync(TestDatabase fx, Guid org, string code)
    {
        var name = Str(Shipped("checklist_templates", code), "name")!;
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.checklist_template WHERE lower(btrim(name)) = lower(btrim(@n))", ("n", name)));
        Assert.True(ids.Count == 1, $"E1: the switch-on materialized checklist template {code} (\"{name}\") once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The organization's crane tier template of <paramref name="tier"/> (inspection_tier column, the shipped crane template).</summary>
    public static async Task<Guid> TierTemplateAsync(TestDatabase fx, Guid org, string tier)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.checklist_template WHERE inspection_tier = @t ORDER BY created_at", ("t", tier)));
        Assert.True(ids.Count >= 1, $"E1: a {tier}-tier checklist template is materialized for the organization");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The organization's qualification type materialized from the shipped type <paramref name="code"/> (by name).</summary>
    public static async Task<Guid> QualTypeAsync(TestDatabase fx, Guid org, string code)
    {
        var name = Str(ShippedQualificationType(code), "name")!;
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(btrim(name)) = lower(btrim(@n))", ("n", name)));
        Assert.True(ids.Count == 1, $"E1: the qualification type {code} (\"{name}\") exists once for the organization, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>An asset of <paramref name="cls"/> at <paramref name="site"/> (default Plant 1) in a new location, made by administrator A.</summary>
    public static async Task<Guid> AssetAsync(TestDatabase fx, Eq e, Guid cls, string name, string tag, Guid? site = null, string? serial = null, Guid? parent = null, bool safety = false)
    {
        var loc = await fx.LocationAsync(e.Org, site ?? e.Site, "Bay " + Hex(4));
        return await R4Assets.CreateAssetAsync(e.X.AdminA, R4Assets.NewAsset(cls, loc, name, tag + "-" + Hex(4).ToUpperInvariant(), serial: serial, parent: parent, safety: safety,
            ack: parent is null ? null : ["parent_other_location"]));
    }

    public static Task<R2Pack.Person> OperatorAsync(TestDatabase fx, Eq e, string who, params Guid[] sites) =>
        R4P.BaselineAsync(fx, e.X, BaselineRoles.OperatorDriver, who, sites.Length == 0 ? [e.Site] : sites);

    public static Task<R2Pack.Person> BaselineAsync(TestDatabase fx, Eq e, string role, string who, params Guid[] sites) =>
        R4P.BaselineAsync(fx, e.X, role, who, sites.Length == 0 ? [e.Site] : sites);

    // ------------------------------------------------------------------------------------------- PMs, cycles and inspections

    public static async Task<Dictionary<string, object?>> PmInputAsync(TestDatabase fx, Eq e, string name, string kind, Guid template, Guid[] assets, DateOnly anchor,
        string unit = "days", int every = 1) => new()
    {
        ["name"] = name + " " + Hex(4), ["description"] = "QA PM (synthetic, Run 12 R4)", ["kind"] = kind,
        ["workOrderTypeId"] = await fx.ListValueAsync(e.Org, "Work order type", "routine_pm"), ["priorityId"] = await fx.ListValueAsync(e.Org, "Work order priority", "routine"),
        ["checklistTemplateId"] = template, ["workOrderTemplateId"] = null, ["procedureRevision"] = null, ["estimatedHours"] = null, ["assigneeTeamId"] = null,
        ["leadTimeDays"] = 0, ["autoApprove"] = null, ["openOrderPolicy"] = null, ["seasonMonths"] = null, ["activeFrom"] = null, ["activeTo"] = null,
        ["regulated"] = false, ["hardMaxValue"] = null, ["hardMaxUnit"] = null, ["earliestAllowedValue"] = null, ["earliestAllowedUnit"] = null, ["sourceCitation"] = null,
        ["intervalEffectiveDate"] = null, ["hardMaxAction"] = null, ["earlyCompletionRule"] = null,
        ["targets"] = assets.Select(a => R2Pm.AssetTarget(a, e.Site)).ToList(),
        ["triggers"] = new List<Dictionary<string, object?>> { R2Pm.Trigger(R2Pm.Cal(every, unit, "fixed", anchor)) },
    };

    public static Task<HttpResponseMessage> CreatePmAsync(ApiClient c, Dictionary<string, object?> input, Guid? id = null) =>
        c.PostAsync(Pm, new Dictionary<string, object?> { ["id"] = id ?? Guid.CreateVersion7(), ["schedule"] = input });

    /// <summary>Creates and activates the PM as administrator A; returns its id.</summary>
    public static async Task<Guid> ActivePmAsync(Eq e, Dictionary<string, object?> input)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, input), "create PM"));
        await R9Calc.OkAsync(await R2Pm.ActivateAsync(e.X.AdminA, id), "activate PM");
        return id;
    }

    /// <summary>A daily pre-use PM (kind inspection_preuse) of <paramref name="template"/> on <paramref name="truck"/> from <paramref name="day"/>.</summary>
    public static async Task<Guid> PreusePmAsync(TestDatabase fx, Eq e, Guid truck, Guid template, DateOnly day, string name = "Truck pre-use") =>
        await ActivePmAsync(e, await PmInputAsync(fx, e, name, R5Ins.KindPreuse, template, [truck], day));

    /// <summary>The pre-use cycle of <paramref name="pm"/> for the site-local <paramref name="day"/> (a forced sweep at 05:00 local that day first).</summary>
    public static async Task<Guid> CycleAsync(TestDatabase fx, Eq e, Guid pm, DateOnly day)
    {
        await R4Pm.SweepAsync(e.Org, Chi(day.Year, day.Month, day.Day, 5));
        var cycle = (await R5Ins.CycleRowsAsync(fx, e.Org, pm)).SingleOrDefault(c => R5Ins.S(c, "cycle_key") == Day(day));
        Assert.True(cycle is not null, $"the pre-use PM has a cycle for {Day(day)}");
        return R5Ins.Gid(cycle!, "id");
    }

    /// <summary>The pre-use submit body of the cycle as read by <paramref name="c"/>, failing the items named.</summary>
    public static async Task<Dictionary<string, object?>> PreuseBodyAsync(ApiClient c, Guid cycle, params string[] failing) =>
        R5Ins.PreuseBody(await R5Ins.PreuseCheckOkAsync(c, cycle), failing);

    public static Task<HttpResponseMessage> SubmitAsync(ApiClient c, Guid cycle, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{R5Ins.Ins}/preuse/{cycle}/submit", body, op);

    /// <summary>A periodic inspection PM (kind inspection_periodic) of <paramref name="template"/> on <paramref name="asset"/>, monthly from <paramref name="anchor"/>; its first instance after a sweep at the anchor.</summary>
    public static async Task<(Guid Pm, Guid Instance)> InspectionAsync(TestDatabase fx, Eq e, Guid asset, Guid template, DateOnly anchor, string name = "Crane inspection")
    {
        var pm = await ActivePmAsync(e, await PmInputAsync(fx, e, name, "inspection_periodic", template, [asset], anchor, "months"));
        await R4Pm.SweepAsync(e.Org, Chi(anchor.Year, anchor.Month, anchor.Day, 5));
        var instances = await R5Ins.InstancesOfPmAsync(fx, e.Org, pm);
        Assert.True(instances.Length >= 1, $"the inspection PM {name} has an instance after the sweep at {Day(anchor)}");
        return (pm, R5Ins.Gid(instances[0], "id"));
    }

    /// <summary>Administrator A records a pass performed on <paramref name="performed"/> and administrator B seals it (two persons).</summary>
    public static async Task PassAndSealAsync(Eq e, Guid instance, DateOnly performed)
    {
        await R5Ins.RecordOkAsync(e.X.AdminA, instance, R5Ins.ResultBody("pass", performed: performed));
        await R5Ins.SealOkAsync(e.X.AdminB, instance);
    }

    /// <summary>A sealed passed inspection of the shipped <paramref name="tier"/> template on <paramref name="asset"/> performed on <paramref name="performed"/> (Now moved there).</summary>
    public static async Task TierInspectionAsync(TestDatabase fx, Eq e, Guid asset, string tier, DateOnly performed)
    {
        var at = Chi(performed.Year, performed.Month, performed.Day, 10);
        if (at > Now) Now = at;
        // B18 set-up fix (disclosed): when Now is already past the performed date (the clock never runs back), a PM anchored on that earlier date
        // and activated today has its first due date a month later, so no instance exists yet; the PM is anchored on the site-local today
        // instead and the pass still records the performed date (the date the gate reads)
        var today = Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(Now, "America/Chicago");
        var (_, instance) = await InspectionAsync(fx, e, asset, await TierTemplateAsync(fx, e.Org, tier), performed < today ? today : performed, "Crane " + tier);
        await PassAndSealAsync(e, instance, performed);
    }

    // ------------------------------------------------------------------------------------------- asset status, scan, readiness

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid asset, string status, string? idleSince = null, string? reasonText = null, int? mothball = null) =>
        R5.StatusAsync(c, asset, new Dictionary<string, object?> { ["status"] = status, ["idleSince"] = idleSince, ["reasonText"] = reasonText, ["mothballIntervalDays"] = mothball });

    public static Task<HttpResponseMessage> ReadinessAsync(ApiClient c, Guid asset) => c.GetAsync($"{AssetsApi}/{asset}/return-readiness");

    public static async Task<string> AssetStatusAsync(TestDatabase fx, Guid org, Guid asset) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.asset WHERE id = @a", ("a", asset)));

    /// <summary>The status events of the asset as "to_status|source|work_order_id|reason_text|idle_since|created_by" in order.</summary>
    public static Task<List<string>> StatusEventsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT to_status, coalesce(source, ''), coalesce(work_order_id::text, ''), coalesce(reason_text, ''), coalesce(idle_since::text, ''), created_by::text
            FROM app.asset_status_event WHERE asset_id = @a ORDER BY effective_at, created_at, id
            """, ("a", asset)));

    public static Task<List<string>> OosEventsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(source, '') || '|' || coalesce(work_order_id::text, '') || '|' || coalesce(reason_text, '') || '|' || created_by::text
            FROM app.asset_status_event WHERE asset_id = @a AND to_status = 'out_of_service' ORDER BY effective_at, created_at, id
            """, ("a", asset)));

    public static async Task<string> ShortCodeAsync(ApiClient c, Guid asset) => (string)(await R4Assets.DetailAsync(c, asset))["shortCode"]!;

    public static async Task<HttpResponseMessage> ScanAsync(ApiClient c, ApiClient reader, Guid asset) => await R5.ScanAsync(c, await ShortCodeAsync(reader, asset));

    /// <summary>Superuser set-up (never asserted): the asset out of service since <paramref name="since"/> with <paramref name="reason"/> (an episode without an order).</summary>
    public static async Task OutOfServiceBySqlAsync(TestDatabase fx, Eq e, Guid asset, DateTimeOffset since, string reason)
    {
        var loc = await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, source, created_by, updated_by)
            VALUES (@o, @id, @a, 'in_service', 'out_of_service', @r, @t, @l, 'preuse', @u, @u)
            """, ("o", e.Org), ("id", Guid.CreateVersion7()), ("a", asset), ("r", reason), ("t", since), ("l", loc), ("u", e.X.AdminAId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'out_of_service', row_version = row_version + 1 WHERE id = @a", ("a", asset));
    }

    // ------------------------------------------------------------------------------------------- orders and steps (E7, E8)

    public static async Task<Guid> OrderAsync(TestDatabase fx, Eq e, Guid asset, string title = "Crane work (R4 QA)")
    {
        var loc = await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));
        var cls = await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT asset_class_id FROM app.asset WHERE id = @a", ("a", asset)));
        return await R6Q.OrderOnAsync(fx, e.X, [new R6Q.AssetRef(asset, loc, cls, "")], title: title);
    }

    /// <summary>The steps of the order as (id, label).</summary>
    public static async Task<List<(Guid Id, string Label)>> StepsAsync(TestDatabase fx, Guid org, Guid wo) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text, label FROM app.work_order_step WHERE work_order_id = @w ORDER BY sequence, id", ("w", wo))))
            .Select(r => r.Split('|', 2)).Select(p => (Guid.Parse(p[0]), p[1]))];

    public static async Task<Guid> StepAsync(TestDatabase fx, Guid org, Guid wo, string label)
    {
        var s = (await StepsAsync(fx, org, wo)).Where(x => x.Label == label).ToList();
        Assert.True(s.Count == 1, $"the order has one step \"{label}\", found {s.Count}");
        return s[0].Id;
    }

    /// <summary>The follow-up order created from <paramref name="wo"/> (app.work_order_origin_step), or null.</summary>
    public static async Task<Guid?> FollowUpAsync(TestDatabase fx, Guid org, Guid wo)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT o.work_order_id::text FROM app.work_order_origin_step o WHERE o.parent_work_order_id = @w ORDER BY o.created_at
            """, ("w", wo)));
        return rows.Count == 0 ? null : Guid.Parse(rows[0]);
    }

    public static Task<HttpResponseMessage> ReturnAsync(ApiClient c, Guid wo, Guid asset, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/return-to-service", new { assetId = asset, signature = R6aQa.Sig("Returned to service") }, op);

    // ------------------------------------------------------------------------------------------- qualifications, custody, flags

    public static Dictionary<string, object?> QualBody(Guid type, string? issued, string? evaluated, string? expires, Guid? assessor = null, string? scopeKind = null, Guid? scopeRef = null)
    {
        var b = R4P.QualBody(type, issued, expires, scopeKind: scopeKind, scopeRefId: scopeRef, assessor: assessor);
        b["evaluatedOn"] = evaluated;
        return b;
    }

    public static async Task<Guid> HoldsAsync(ApiClient admin, Guid user, Guid type, string issued, string? expires, string? evaluated = null) =>
        await R4P.AddQualOkAsync(admin, user, QualBody(type, issued, evaluated, expires), "grant the qualification");

    public static Task<HttpResponseMessage> CheckOutAsync(ApiClient c, Guid asset, Guid holder, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, CheckOut, new Dictionary<string, object?>
        {
            ["assetId"] = asset, ["holderUserId"] = holder, ["dueBackAt"] = null, ["conditionOut"] = null, ["conditionOutNote"] = null, ["acknowledgmentReason"] = reason,
        }, op);

    public static Task<HttpResponseMessage> FlagAsync(ApiClient c, Guid asset, string code, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{AssetsApi}/{asset}/flags", new Dictionary<string, object?> { ["code"] = code, ["note"] = "Set by the safety lead (QA)" }, op);

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    /// <summary>Audit rows of <paramref name="action"/> whose entity is <paramref name="id"/> or whose payload names it.</summary>
    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R12Insp.AuditNamingAsync(fx, org, action, id);

    /// <summary>Either name of a B-7 pair, naming <paramref name="id"/>.</summary>
    public static async Task<long> EitherAsync(TestDatabase fx, Guid org, string a, string b, Guid id) => await AuditNamingAsync(fx, org, a, id) + await AuditNamingAsync(fx, org, b, id);

    public static async Task<string> UnknownAssetBodyAsync(ApiClient c, Func<Guid, string> path) =>
        await R12Rec.NotFoundAsync(await c.GetAsync(path(Guid.CreateVersion7())), "unknown id");

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what) => await R12Rec.NotFoundAsync(res, what);

    /// <summary>A Bravo organization's administrator on the same mutable host (cross-organization caller).</summary>
    public static async Task<ApiClient> BravoAsync(TestDatabase fx, string key) => (await R12Pack.OrgAsync(fx, "eqb-" + key, Now)).AdminA;

    public static bool IsHttp(HttpResponseMessage r, HttpStatusCode s) => r.StatusCode == s;
}
