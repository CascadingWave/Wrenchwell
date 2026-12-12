using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4 QA helpers (Pack B Fleet: inspector qualification FLT-44 to FLT-47, official out-of-service order FLT-48, roadside inspection
/// FLT-49, vehicle file packet FLT-50 and FLT-51, fleet board FLT-52; Functional Spec Fleet R4 v1; Addendum FL6, FL20 to FL22, FL31 to FL35;
/// build contract r4_contract.md items 1 to 11, which win over the entries and the spec), written red first before the round exists: every new
/// route field is JSON over HTTP and every new column is SQL text, so the classes compile against today's code plus F13 / F2 / F3. Synthetic
/// data only. QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// G1. Time: scenario year Y (R5.Y); the entries' 2027 is Y, 2028 is Y+1, 2025/2026 are Y-2/Y-1 (F13.At / D / Date with yearOffset). The shipped
///     content is in force from 15 January of the file's year, so a world is never switched on before 16 January of Y (default 1 February).
///     Dates the database clock checks (disposal) are set by set-up SQL only, never asserted.
/// G2. Content (contract 1 to 4, 8): fleet.pack.json content 1.0.4 (effectiveFrom unchanged) carries the record types
///     periodic_inspector_evidence, brake_inspector_evidence, out_of_service_order, roadside_inspection with their layouts v1 (field codes as the
///     entries), the qualification_requirements items whose qualification_type carries code periodic_vehicle_inspector / brake_inspector, name,
///     requires_evidence, ends_on_deactivation and basis_schema (found here by the item's qualification_type.code, then by name in
///     app.qualification_type), the requirement rows (record_type periodic_inspection_report at signing, slot 1, warn; checklist_template
///     fleet_periodic_inspection at assignment, warn; checklist_template fleet_brake_inspection at assignment, type brake_inspector, warn), the
///     clock templates (roadside copy delivery in hours, roadside certification in days), the review task template, the notification types
///     fleet_qualification_signing_override and fleet_roadside_clock_due (F1220), the work-order custom field responsible_brake_inspector (found
///     by pack_item_code or label), the config list value "official order" in the out-of-service reason list, the vehicle class key
///     return_blocking_record_types, the report definitions of the board and of the files in retention (found by code containing "board" /
///     "files_in_retention" in GET /reports/compliance; sources pack_fleet_board and pack_files_in_retention) and the dashboard tiles.
/// G3. Qualification save (FLT-44, 45): POST /users/{id}/qualifications multipart (form field "data" = the existing SaveQualification JSON, form
///     field "file" = the evidence). basis = {basis, experience_kind?, assessor_name, assessed_on} (named scalars; the assessor of an
///     employee's record is named, never a login: FL20), attestations = [{code, text, ticked}]. A missing item is 422
///     qualification_basis_incomplete naming it ("Choose a basis", "Tick: ...", "Name who assessed", "Attach the evidence document"); no row.
/// G4. Evidence records: POST /pack-records {recordTypeCode, siteId, assetId null, title, fields} then the slot route (R3Sig, slot 1, any
///     person with pack_records.sign at the site); a missing required item at signing is 422 required_fields_missing naming the field (F1222);
///     the employee's record links to the qualification row with POST /pack-records/{id}/links {linkKind qualification, targetId}.
/// G5. Signing check (FLT-46): the slot route takes the existing qualificationAckReason; the supervisor notice goes to holders of the baseline
///     Supervisor/Approver role at the record's site (type fleet_qualification_signing_override); identity.qualification.override_notice_sent
///     names the override audit id. A brake work order is an order whose step comes from the brake checklist template (set-up SQL inserts one
///     step sourced from the organization's fleet_brake_inspection template: the template is empty by design, R1); the periodic inspection
///     order likewise from fleet_periodic_inspection.
/// G6. Responsible brake inspector (FLT-45): the custom field value of the order (definition found as G2) is stored as the user id text; a person
///     changes it with PATCH /work-orders/{id} {customValues {definitionId: userId}, rowVersion, acknowledgeWarnings, reason}
///     (X-Client-Operation-Id replays); the default is applied at assignment when the assignee holds a current brake_inspector qualification.
/// G7. Official order (FLT-48): the create is POST /pack-records (type out_of_service_order; fields ordered_at ISO UTC, issuing_agency,
///     issuing_person, inspection_report_ref, vehicle, sticker_applied) and sets the vehicle out of service in the same transaction (asset
///     status event source official_order, reason "official order"; an open episode is reused, payload episode_reused). Repairs are entries
///     required_repair {description}; each gets its work order through POST /pack-records/{id}/corrective-work-orders with the additive field
///     entryId (the entry's fields gain work_order_id). Completion is PATCH /pack-records/{id}/entries/{entryId}/status {status completed,
///     fields {completion_note}?}. Sticker ticks are entries sticker_event {kind applied|removed}. Close is the slot route slot 1 (meaning
///     order cleared). The return-to-service sign-off of an order-opened episode is the existing WOM-28 route POST
///     /work-orders/{wo}/return-to-service {assetId, signature} on one of the order's repair work orders (R6aQa H9).
/// G8. Roadside (FLT-49): fields inspected_at (ISO UTC; the layout occurrence.field, F1215), driver, vehicle, report_number, arrival_within_24h,
///     copy_received_on, certified_by_name, certified_title, certified_on, report_document; entries violation {description}; statuses noted,
///     copy_on_file, certified. Clock instances are app.work_order_clock rows on review tasks of the record (Developer fix F1283: review task subject the
///     record, the clock on the task; started by the clock event starter job, R9Clk.StarterAsync); a clock created already past its due carries deadline_status breached and late_entry
///     true (started_late).
/// G9. Packet (FLT-50, 51): POST /exports {kind record_packet, entityType vehicle, entityId, formats, cover, includeTamperCheck}
///     (X-Client-Operation-Id required: 400 operation_id_required without it); the job runs on the queue (R7.RunQueueAsync); the ZIP keeps the
///     RPT-17 layout (manifest.json, index.html, records/&lt;section&gt;.json); the cover is cover.json {items [{item_code, status, ...}], ...}
///     or the cover object of manifest.json; texts asserted on the joined text of cover, manifest and index.
/// G10. Board (FLT-52): the run of the board definition answers rows {vehicle (tag), maintained_site, periodic_valid_through, periodic_status,
///     holds_awaiting_certification, bus_test_due_on, bus_test_status, open_out_of_service_orders, roadside_certification_due_on,
///     outside_copy_missing, no_scheduled_operation, late_dvir_count_month} (snake_case or camelCase keys both read).
/// </summary>
public static class F4
{
    // ------------------------------------------------------------------------------------------- routes
    public const string Users = F13.V1 + "/users";
    public const string Notifications = F13.V1 + "/notifications";
    public const string AuditVerify = F13.V1 + "/audit/verify";
    public const string Stamps = F13.V1 + "/records/stamps";

    public static string WoQualPath(Guid wo) => $"{F3.WorkOrders}/{wo}/qualification-requirements";

    public static string CorrectivePath(Guid record) => $"{R2Pack.PackRecords}/{record}/corrective-work-orders";

    public static string PendingPath(Guid record) => $"{R2Pack.PendingAnchors}?recordId={record}";

    public static string StampsOfAsset(Guid asset) => $"{Stamps}?assetId={asset}";

    public static string QualPath(Guid id) => $"{R4P.Quals}/{id}";

    // ------------------------------------------------------------------------------------------- content (G2)
    public const string ContentR4 = "1.0.7"; // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): R5 raises the shipped content to 1.0.6; // Developer fix (contract item 12, R4 copy-in): the R3 close shipped 1.0.4, so R4 raises the content to 1.0.5 (1.0.4 never changed in place)
    public const string PeriodicEvidence = "periodic_inspector_evidence";
    public const string BrakeEvidence = "brake_inspector_evidence";
    public const string OosOrder = "out_of_service_order";
    public const string RoadsideType = "roadside_inspection";
    public static readonly string[] R4RecordTypes = [PeriodicEvidence, BrakeEvidence, OosOrder, RoadsideType];
    public const string PeriodicType = "periodic_vehicle_inspector";
    public const string BrakeType = "brake_inspector";
    public const string ResponsibleField = "responsible_brake_inspector";
    public const string OfficialOrderSource = "official_order";
    public const string OfficialOrderLabel = "official order";
    public const string OverrideNotice = "fleet_qualification_signing_override";
    public const string RoadsideNotice = "fleet_roadside_clock_due";
    public const string PacketKind = "vehicle";
    public const string BoardSource = "pack_fleet_board";
    public const string FilesSource = "pack_files_in_retention";

    // ------------------------------------------------------------------------------------------- events (contract 5, spec 7, F1221)
    public const string EndedByDeactivation = "identity.qualification.ended_by_deactivation";
    public const string OverrideNoticeSent = "identity.qualification.override_notice_sent";
    public const string BrakeInspectorSet = "workorders.workorder.brake_inspector_set";
    public const string SetByOrder = "assets.outofservice.set_by_order";
    public const string ReturnRefusedOrder = "assets.outofservice.return_refused_order";
    public const string RepairCompleted = "records.oosorder.repair_completed";
    public const string StickerRecorded = "records.oosorder.sticker_recorded";
    public const string ClockStartedLate = "records.roadside.clock_started_late";
    public const string TamperIncluded = "reporting.packet.tamper_result_included";

    public static readonly string[] R4Events =
    [
        EndedByDeactivation, OverrideNoticeSent, BrakeInspectorSet, SetByOrder, ReturnRefusedOrder, RepairCompleted, StickerRecorded, ClockStartedLate, TamperIncluded,
    ];

    // reused events
    public const string QualCreated = "qualification.added"; // Developer fix (R4 green run, spec-accuracy): the existing qualification create event is qualification.added; identity.qualification.created does not exist (spec 7 reuse list)
    public const string QualEnded = R4P.QualEnded;
    public const string SigningOverridden = R4P.SigningOverridden;
    public const string SigningBlocked = R4P.SigningBlocked;
    public const string WarningOverridden = R4P.WarningOverridden;
    public const string PacketCreated = Wrenchwell.Tests.Integration.Run9.R7.PacketCreated;
    public const string CoverBuilt = Wrenchwell.Tests.Integration.Run9.R7.CoverBuilt;
    public const string StatusChanged = R2Pack.PackRecordStatusChanged;
    public const string LinkAdded = R12Rec.LinkAdded;
    public const string UserDeactivated = R4P.UserDeactivated;

    // ------------------------------------------------------------------------------------------- codes and texts (contract 5, entries)
    public const string BasisIncomplete = "qualification_basis_incomplete";
    public const string QualWarning = R4P.QualWarning;
    public const string QualRequired = R4P.QualRequired;
    public const string OfficialOrderOpen = "official_order_open";
    public const string SignoffRequired = "signoff_required";
    public const string ClearanceRequired = R3Sig.ClearanceRequired;
    public const string RepairWoOpen = "repair_work_order_not_completed";
    public const string PeriodShortened = "retention_period_shortened";
    public const string OperationIdRequired = "operation_id_required";
    public const string ChooseBasis = "Choose a basis";
    public const string TickMastered = "Tick: has mastered the methods, procedures, tools and equipment";
    public const string NameAssessor = "Name who assessed";
    public const string AttachEvidence = "Attach the evidence document";
    public const string NoCheckOnRecord = "no check on record";
    public const string Footer = "It is a list of facts. It is not a statement that any requirement is met.";
    public const string NotSetUp = "Not set up";
    public const string Assessor = "Rene Gautreaux";

    // ------------------------------------------------------------------------------------------- time and the world (G1)

    /// <summary>The R4 world: the R3 world (Fleet on at Depot North, Luis the periodic inspector, TRK-101) from <paramref name="at"/> (default 1 February of Y).</summary>
    public static Task<F3.Pi> R4WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool alsoSouth = false) =>
        F3.InspectionWorldAsync(fx, "r4" + key, at ?? At(2, 1, 8), alsoSouth);


    // ------------------------------------------------------------------------------------------- people

    public static readonly string[] GinaVerbs =
    [
        "assets.view", "assets.edit", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "work_orders.view", "work_orders.create",
        "work_orders.edit", "reports.view", "reports.export", "records.view", "records.export", "documents.view", "meters.view",
        "fleet.view", // Developer fix (R4 green run, FLT-51-AC1): the fleet manager reads GET /fleet/vehicles, which needs fleet.view (Run 13 R1 route)
    ];

    /// <summary>Gina Broussard, the fleet manager of the order, packet and board scenarios: <see cref="GinaVerbs"/> at <paramref name="sites"/> (default Depot North).</summary>
    public static Task<R2Pack.Person> GinaAsync(TestDatabase fx, W w, params Guid[] sites) =>
        R4P.PersonAsync(fx, w.X, "Gina", sites.Length == 0 ? [w.North] : sites, GinaVerbs);

    /// <summary>A holder of the baseline Supervisor/Approver role at <paramref name="site"/> (the supervisor notice recipient, G5).</summary>
    public static Task<R2Pack.Person> SupervisorAsync(TestDatabase fx, W w, string who, Guid site) => R4P.BaselineAsync(fx, w.X, BaselineRoles.Supervisor, who, site);

    /// <summary>A planner who assigns and edits work orders at Depot North.</summary>
    public static Task<R2Pack.Person> AssignerAsync(TestDatabase fx, W w, string who = "Hector", params Guid[] sites) =>
        R4P.PersonAsync(fx, w.X, who, sites.Length == 0 ? [w.North] : sites, "assets.view", "work_orders.view", "work_orders.edit", "work_orders.assign", "scheduling.view",
            "qualifications.view");

    /// <summary>A technician who may be assigned (work orders view and execute) at Depot North.</summary>
    public static Task<R2Pack.Person> TechAsync(TestDatabase fx, W w, string who) =>
        R4P.PersonAsync(fx, w.X, who, [w.North], "assets.view", "work_orders.view", "work_orders.execute");

    /// <summary>A records clerk at Depot North (the qualification and evidence verbs).</summary>
    public static Task<R2Pack.Person> ClerkAsync(TestDatabase fx, W w, string who = "Colette", params Guid[] sites) =>
        R4P.PersonAsync(fx, w.X, who, sites.Length == 0 ? [w.North] : sites, "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign",
            "qualifications.view", "qualifications.create", "qualifications.edit", "records.view", "documents.view", "work_orders.view", "work_orders.create");

    // ------------------------------------------------------------------------------------------- qualifications (G3)

    /// <summary>The qualification_requirements item of the shipped file whose qualification_type.code is <paramref name="code"/>.</summary>
    public static JsonObject QualItem(string code)
    {
        var hit = Items(FleetRoot(), "qualification_requirements").FirstOrDefault(i => (string?)i["qualification_type"]?["code"] == code);
        Assert.True(hit is not null, $"G2: the shipped Fleet file carries a qualification_requirements item of type {code}");
        return hit!;
    }

    /// <summary>The organization's qualification type of pack type <paramref name="code"/> (by the shipped name, G2).</summary>
    public static async Task<Guid> QualTypeIdAsync(TestDatabase fx, Guid org, string code)
    {
        var name = (string?)QualItem(code)["qualification_type"]?["name"] ?? string.Empty;
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(btrim(name)) = lower(btrim(@n))", ("n", name)));
        Assert.True(ids.Count == 1, $"G2: the switch-on provisioned the qualification type {code} (\"{name}\") once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static string TypeName(string code) => (string?)QualItem(code)["qualification_type"]?["name"] ?? code;

    public static object Tick(string code, string text, bool ticked = true) => new Dictionary<string, object?> { ["code"] = code, ["text"] = text, ["ticked"] = ticked };

    public static object[] PeriodicTicks(bool understands = true, bool mastered = true) =>
    [
        Tick("understands_criteria", "Understands the inspection criteria and can identify defective components", understands),
        Tick("mastered_methods", "Has mastered the methods, procedures, tools and equipment", mastered),
    ];

    public static object[] BrakeTicks(bool understands = true, bool mastered = true) =>
    [
        Tick("understands_task", "Understands the brake inspection task and can perform it", understands),
        Tick("mastered_methods", "Has mastered the methods, procedures, tools and equipment", mastered),
    ];

    public static Dictionary<string, object?> Basis(string? basis, string? kind = null, string? assessor = Assessor, string? assessedOn = null)
    {
        var b = new Dictionary<string, object?>();
        if (basis is not null) b["basis"] = basis;
        if (kind is not null) b["experience_kind"] = kind;
        if (assessor is not null) b["assessor_name"] = assessor;
        b["assessed_on"] = assessedOn ?? D(2, 5);
        return b;
    }

    /// <summary>The SaveQualification JSON (R4P.QualBody) of a basis save.</summary>
    public static Dictionary<string, object?> QualData(Guid type, Dictionary<string, object?> basis, object[] ticks, string? issued = null, string? endedOn = null) =>
        R4P.QualBody(type, issued ?? D(2, 5), null, basis: basis, attestations: ticks, endedOn: endedOn);

    /// <summary>POST /users/{id}/qualifications as multipart (G3): "data" the JSON, "file" the evidence PDF unless <paramref name="withFile"/> is false.</summary>
    public static async Task<HttpResponseMessage> SaveQualAsync(ApiClient c, Guid user, Dictionary<string, object?> data, bool withFile = true, string? op = null)
    {
        var form = R5Records.Form(withFile ? "evidence.pdf" : null, withFile ? "application/pdf" : null, withFile ? R5Records.Pdf("QA inspector evidence " + Hex(6)) : null,
            new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(data) });
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Guid.NewGuid().ToString(), R9Calc.OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.PostAsync($"{Users}/{user}/qualifications", form);
        }
    }

    /// <summary>A complete qualification of pack type <paramref name="code"/> for <paramref name="user"/> saved by <paramref name="c"/> (default Dana); its id.</summary>
    public static async Task<Guid> QualifyAsync(TestDatabase fx, W w, Guid user, string code = PeriodicType, ApiClient? c = null)
    {
        var type = await QualTypeIdAsync(fx, w.Org, code);
        var data = code == BrakeType
            ? QualData(type, Basis("cdl_air_brake_tests_passed"), BrakeTicks())
            : QualData(type, Basis("training_or_experience", "carrier_or_provider_maintenance"), PeriodicTicks());
        return R9Calc.Id(await R12Rec.CreatedAsync(await SaveQualAsync(c ?? w.Dana, user, data), $"qualify {user} as {code}"));
    }

    public static Task<long> QualRowsAsync(TestDatabase fx, Guid org, Guid user) => fx.CountAsync(org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", user));

    /// <summary>"ended_on|status" of a qualification row ("" when no ended date).</summary>
    public static Task<string> QualRowAsync(TestDatabase fx, Guid org, Guid qual) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(ended_on::text, '') || '|' || status FROM app.qualification WHERE id = @q", ("q", qual)));

    /// <summary>The status a person sees on GET /qualifications/{id} (current, expiring, expired, ended, revoked).</summary>
    public static async Task<string?> QualStatusAsync(ApiClient c, Guid qual) => R9Calc.S(await R9Calc.OkAsync(await c.GetAsync(QualPath(qual)), "GET qualification"), "status");

    // ------------------------------------------------------------------------------------------- evidence records (G4)

    public static Dictionary<string, object?> EvidenceFields(string personKind, Guid? employee, string? outsideName, string? outsideEntity, string basis, Guid? document,
        string? experienceKind = null, string? summary = null, bool attestUnderstands = true, bool attestMastered = true, string? assessor = Assessor, string? assessedOn = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["person_kind"] = personKind, ["basis"] = basis, ["attest_understands"] = attestUnderstands ? "true" : "false", ["attest_mastered"] = attestMastered ? "true" : "false",
            ["assessor_name"] = assessor, ["assessed_on"] = assessedOn ?? D(2, 5), ["evidence_document"] = document?.ToString(),
        };
        if (employee is { } e) f["employee"] = e.ToString();
        if (outsideName is not null) f["outside_name"] = outsideName;
        if (outsideEntity is not null) f["outside_entity"] = outsideEntity;
        if (experienceKind is not null) f["experience_kind"] = experienceKind;
        if (summary is not null) f["experience_summary"] = summary;
        return f;
    }

    public static Task<HttpResponseMessage> CreateRecordAsync(ApiClient c, string type, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null, string? op = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(type, site, title, fields, asset), op);

    public static async Task<Guid> RecordAsync(ApiClient c, string type, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(c, type, site, title, fields, asset), $"create {type} {title}"));

    /// <summary>An evidence document (a document id the layout's document_ref takes) on <paramref name="asset"/>.</summary>
    public static Task<Guid> DocAsync(TestDatabase fx, W w, Guid asset, string title = "inspector-evidence.pdf") => R5.DocumentAsync(fx, w.X, asset, title);

    /// <summary>The slot route (slot 1) with the optional qualificationAckReason (G5).</summary>
    public static async Task<HttpResponseMessage> SignSlotAsync(TestDatabase fx, R2Pack.Person p, Guid record, string? ackReason = null, int slot = 1, string? op = null)
    {
        var body = R3Sig.SigBody(slot, await R3Sig.VersionAsync(p.Client, record), fx.Password, null);
        if (ackReason is not null) body["qualificationAckReason"] = ackReason;
        return await R3Sig.PostSigAsync(p.Client, record, body, op);
    }

    /// <summary>R3Sig.VersionAsync fails on a 404; this reads the version as 1 when the caller cannot see the record.</summary>
    public static Task<HttpResponseMessage> SignBlindAsync(TestDatabase fx, ApiClient c, Guid record) => R3Sig.PostSigAsync(c, record, R3Sig.SigBody(1, 1, fx.Password, null));

    // ------------------------------------------------------------------------------------------- work orders with a pack checklist step (G5, G6)

    /// <summary>A draft order on <paramref name="asset"/> of the core type <paramref name="typeCode"/>, approved (so it can be assigned).</summary>
    public static async Task<Guid> ApprovedOrderAsync(TestDatabase fx, W w, Guid asset, string title, string typeCode = "corrective", Guid? typeValue = null)
    {
        var wo = await F3.OrderAsync(fx, w, asset, typeValue ?? await F3.TypeAsync(fx, w.Org, typeCode), title);
        await Wrenchwell.Tests.Integration.Run4.R6a.ApprovedAsync(w.Dana, wo);
        return wo;
    }

    /// <summary>Set-up SQL (never asserted): one step of the order sourced from the organization's checklist template <paramref name="templateCode"/> (G5).</summary>
    public static async Task StepFromTemplateAsync(TestDatabase fx, W w, Guid wo, string templateCode)
    {
        var template = await ChecklistAsync(fx, w.Org, templateCode);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, created_by, updated_by)
            SELECT t.org_id, uuidv7(), @w, coalesce((SELECT max(sequence) FROM app.work_order_step WHERE work_order_id = @w), 0) + 1, t.id, coalesce(t.current_version_id, uuidv7()),
                   uuidv7(), 'check', 'Brake and inspection step (QA set-up)', @u, @u
            FROM app.checklist_template t WHERE t.id = @t
            """, ("w", wo), ("t", template), ("u", w.X.AdminAId));
    }

    /// <summary>A brake work order (G5): the core type mapped to the responsible_brake_inspector field (else corrective), approved, with a brake template step.</summary>
    public static async Task<Guid> BrakeOrderAsync(TestDatabase fx, W w, Guid asset, string title = "WO-2027-0412 Brake chamber")
    {
        var mapped = await BrakeTypeCodeAsync(fx, w.Org);
        var wo = await ApprovedOrderAsync(fx, w, asset, title, mapped ?? "corrective");
        await StepFromTemplateAsync(fx, w, wo, BrakeTemplate);
        return wo;
    }

    /// <summary>The organization's work-order custom field responsible_brake_inspector (G2): its definition id.</summary>
    public static async Task<Guid> ResponsibleFieldAsync(TestDatabase fx, Guid org)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT d.id::text FROM app.custom_field_definition d WHERE d.applies_to = 'work_order'
            AND (to_jsonb(d) ->> 'pack_item_code' = 'responsible_brake_inspector' OR d.label_normalized = 'responsible brake inspector')
            """));
        Assert.True(ids.Count == 1, $"G2: the switch-on provisioned the work order custom field responsible_brake_inspector once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The code of the core work order type the field is mapped to (FL7 mapping by type), or null when none.</summary>
    public static async Task<string?> BrakeTypeCodeAsync(TestDatabase fx, Guid org)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.code FROM app.custom_field_type_requirement r JOIN app.config_list_value v ON v.org_id = r.org_id AND v.id = r.type_value_id
            JOIN app.custom_field_definition d ON d.org_id = r.org_id AND d.id = r.definition_id
            WHERE (to_jsonb(d) ->> 'pack_item_code' = 'responsible_brake_inspector' OR d.label_normalized = 'responsible brake inspector') AND r.active ORDER BY v.code
            """));
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>The stored value of the field on the order (the whole value row as JSON text, "" when none).</summary>
    public static Task<string> FieldValueAsync(TestDatabase fx, Guid org, Guid field, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT to_jsonb(v)::text FROM app.custom_field_value v WHERE definition_id = @d AND record_type = 'work_order' AND record_id = @w), '')
            """, ("d", field), ("w", wo)));

    /// <summary>PATCH /work-orders/{id} naming <paramref name="user"/> in the field (G6), with an operation id.</summary>
    public static async Task<HttpResponseMessage> NameInspectorAsync(ApiClient c, Guid wo, Guid field, Guid user, bool ack, string? reason, string? op = null, int? rowVersion = null)
    {
        var rv = rowVersion ?? (int)(await WoQa.ViewAsync(c, wo))["rowVersion"]!;
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Guid.NewGuid().ToString(), R9Calc.OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Patch, $"{F3.WorkOrders}/{wo}", new Dictionary<string, object?>
            {
                ["customValues"] = new Dictionary<string, object?> { [field.ToString()] = user.ToString() }, ["rowVersion"] = rv, ["acknowledgeWarnings"] = ack, ["reason"] = reason,
            });
        }
    }

    // ------------------------------------------------------------------------------------------- the official order (G7)

    public static Dictionary<string, object?> OrderFields(Guid vehicle, DateTimeOffset orderedAt, string? agency = "State Highway Patrol", string? person = null, string? reportRef = "RI-2027-0310",
        bool sticker = true) => new()
    {
        ["ordered_at"] = Iso(orderedAt), ["issuing_agency"] = agency, ["issuing_person"] = person, ["inspection_report_ref"] = reportRef, ["vehicle"] = vehicle.ToString(),
        ["sticker_applied"] = sticker ? "true" : "false",
    };

    public sealed record Oos(Guid Record, Guid[] Repairs, Guid[] Orders);

    public const string Chamber = "Replace left front brake chamber";
    public const string AirLine = "Repair air line leak at gladhand";

    /// <summary>An order on <paramref name="vehicle"/> by <paramref name="c"/> with <paramref name="repairs"/> as required_repair entries, each with its corrective work order (G7).</summary>
    public static async Task<Oos> OrderWithRepairsAsync(TestDatabase fx, W w, ApiClient c, Guid vehicle, DateTimeOffset orderedAt, string title = "OOS-0001", params string[] repairs)
    {
        var rec = await RecordAsync(c, OosOrder, w.North, title, OrderFields(vehicle, orderedAt), vehicle);
        var entries = new List<Guid>();
        var orders = new List<Guid>();
        foreach (var r in repairs.Length == 0 ? [Chamber, AirLine] : repairs)
        {
            var entry = R9Calc.Id(await R12Rec.CreatedAsync(await R12Rec.EntryAsync(c, rec, R12Rec.EntryBody("required_repair", new Dictionary<string, object?> { ["description"] = r })),
                $"repair entry {r}"));
            entries.Add(entry);
            var made = await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(c, CorrectivePath(rec), new Dictionary<string, object?>
            {
                ["title"] = r, ["description"] = "Repair required by the out-of-service order (QA)", ["priorityId"] = await fx.ListValueAsync(w.Org, "Work order priority", "routine"),
                ["assetId"] = vehicle, ["dueOn"] = null, ["entryId"] = entry,
            }), $"work order of {r}");
            orders.Add(R9Calc.G(made, "workOrderId") ?? R9Calc.Id(made));
        }

        return new Oos(rec, [.. entries], [.. orders]);
    }

    public static Task<HttpResponseMessage> CompleteRepairAsync(ApiClient c, Guid record, Guid entry, string? note = null) =>
        R12Rec.EntryStatusAsync(c, record, entry, new Dictionary<string, object?>
        {
            ["status"] = "completed", ["reason"] = null, ["occurredAt"] = null,
            ["fields"] = note is null ? null : new Dictionary<string, object?> { ["completion_note"] = note },
        });

    public static Task<HttpResponseMessage> StickerAsync(ApiClient c, Guid record, string kind, DateTimeOffset? at = null) =>
        R12Rec.EntryAsync(c, record, R12Rec.EntryBody("sticker_event", new Dictionary<string, object?> { ["kind"] = kind }, at));

    /// <summary>"to_status|source|reason_text|reason label" of the newest status event of the asset.</summary>
    public static Task<string> LastStatusEventAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT e.to_status || '|' || coalesce(e.source, '') || '|' || coalesce(e.reason_text, '') || '|' || coalesce(v.label, '')
                             FROM app.asset_status_event e LEFT JOIN app.config_list_value v ON v.org_id = e.org_id AND v.id = e.reason_value_id
                             WHERE e.asset_id = @a ORDER BY e.effective_at DESC, e.created_at DESC, e.id DESC LIMIT 1), '')
            """, ("a", asset)));

    /// <summary>Out-of-service episodes opened on the asset (a status event into out_of_service from another status).</summary>
    public static Task<long> EpisodesAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND to_status = 'out_of_service' AND coalesce(from_status, '') <> 'out_of_service'", ("a", asset));

    /// <summary>"status|fields|status_reason|created_by" of an entry.</summary>
    /// <remarks>Developer fix (R4 green run, seam G7): an entry's fields are immutable in the database (M113 tg_pack_record_entry_guard), so a repair's
    /// completion note is its status reason and its work order is the record's link of role entry_&lt;seq&gt;; the seam reads the status reason too.</remarks>
    public static Task<string> EntryRowAsync(TestDatabase fx, Guid org, Guid entry) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status || '|' || coalesce(fields::text, '{}') || '|' || coalesce(status_reason, '') || '|' || coalesce(created_by::text, '') FROM app.pack_record_entry WHERE id = @e", ("e", entry)));

    public static Task<HttpResponseMessage> ReturnAsync(ApiClient c, Guid asset, string? reason) =>
        R5.StatusAsync(c, asset, new Dictionary<string, object?> { ["status"] = "in_service", ["reasonText"] = reason, ["overrideReason"] = reason });

    // ------------------------------------------------------------------------------------------- roadside (G8)

    public static Dictionary<string, object?> RoadsideFields(Guid vehicle, DateTimeOffset inspectedAt, Guid? driver, string report = "TX-RI-2027-0310", bool arrival = false,
        Guid? document = null) => new()
    {
        ["inspected_at"] = Iso(inspectedAt), ["driver"] = driver?.ToString(), ["vehicle"] = vehicle.ToString(), ["report_number"] = report, ["arrival_within_24h"] = arrival ? "true" : "false",
        ["report_document"] = document?.ToString(),
    };

    public static async Task<Guid> ViolationAsync(ApiClient c, Guid record, string description) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await R12Rec.EntryAsync(c, record, R12Rec.EntryBody("violation", new Dictionary<string, object?> { ["description"] = description })),
            $"violation {description}"));

    public static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid record, Guid entry) =>
        R12Rec.EntryStatusAsync(c, record, entry, new { status = "corrected", reason = "Corrected through the DVIR repair (QA)" });

    /// <summary>"template code|due_at UTC|due_local_date|deadline_status|late_entry|stopped" of the clock instances of a pack record (G8).</summary>
    public static Task<List<string>> ClocksOfAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(t.code, ''), coalesce(to_char(k.due_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), ''), coalesce(k.due_local_date::text, ''),
                   coalesce(k.deadline_status, ''), k.late_entry::text, (k.stopped_at IS NOT NULL OR k.deadline_status IN ('satisfied', 'closed'))::text
            FROM app.review_task r JOIN app.work_order_clock k ON k.org_id = r.org_id AND k.id = r.clock_id
            LEFT JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            WHERE r.subject_kind = 'pack_record' AND r.subject_id = @r ORDER BY t.code
            """, ("r", record))); // Developer fix (F1283, fork B1: Run 12 R3 clock-subject design kept): the clocks are read through app.review_task (subject the roadside record), never subject_kind pack_record

    public static string[]? Clock(List<string> rows, string part) => rows.Select(r => r.Split('|')).FirstOrDefault(p => p[0].Contains(part, StringComparison.Ordinal));

    /// <summary>"state|due_local_date of its clock" of the review tasks of a pack record.</summary>
    public static Task<List<string>> ReviewTasksOfAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.state, coalesce(k.due_local_date::text, '') FROM app.review_task r LEFT JOIN app.work_order_clock k ON k.org_id = r.org_id AND k.id = r.clock_id
            WHERE r.subject_kind = 'pack_record' AND r.subject_id = @r ORDER BY r.created_at
            """, ("r", record)));

    // ------------------------------------------------------------------------------------------- packets (G9)

    public static Dictionary<string, object?> PacketBody(Guid vehicle, bool? tamper = true, bool? cover = true)
    {
        var b = new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = PacketKind, ["entityId"] = vehicle, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null, ["cover"] = cover,
        };
        if (tamper is not null) b["includeTamperCheck"] = tamper;
        return b;
    }

    public static Task<HttpResponseMessage> RequestPacketAsync(ApiClient c, Guid vehicle, string? op = null, bool? tamper = true) =>
        R9Calc.OpPostAsync(c, R2Pack.Exports, PacketBody(vehicle, tamper), op);

    public sealed record Pk(Guid Id, TimeSpan Elapsed, JsonObject Job, Dictionary<string, byte[]>? Zip)
    {
        /// <summary>The cover, manifest and index text joined (G9).</summary>
        public string Text => Zip is null ? string.Empty : string.Join("\n", Zip.Where(z => z.Key is "cover.json" or "manifest.json" or "index.html" || z.Key.StartsWith("cover", StringComparison.Ordinal))
            .Select(z => System.Text.Encoding.UTF8.GetString(z.Value)));

        public string All => Zip is null ? string.Empty : string.Join("\n", Zip.Select(z => System.Text.Encoding.UTF8.GetString(z.Value)));
    }

    /// <summary>Requests the vehicle packet, runs the queue (bounded) and answers the job and the ZIP (null when it did not get ready).</summary>
    public static async Task<Pk> PacketAsync(R9Calc.Ctx x, ApiClient c, Guid vehicle, bool tamper = true, string? op = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var id = R9Calc.Id(await R9Calc.OkAsync(await RequestPacketAsync(c, vehicle, op, tamper), "request the vehicle packet"));
        JsonObject job = [];
        for (var i = 0; i < 8; i++)
        {
            await Wrenchwell.Tests.Integration.Run9.R7.RunQueueAsync(x.Org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{R2Pack.Exports}/{id}"), "GET packet");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        watch.Stop();
        if (!Run6.R4Fix.IsReady(job)) return new Pk(id, watch.Elapsed, job, null);
        var res = await c.GetAsync($"{R2Pack.Exports}/{id}/file");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"packet file: 200, got {(int)res.StatusCode}");
        return new Pk(id, watch.Elapsed, job, await Run6.R4Fix.UnzipAsync(await res.Content.ReadAsByteArrayAsync()));
    }

    public static Pk Ready(Pk p)
    {
        Assert.True(p.Zip is not null, "the vehicle packet job completed: " + p.Job.ToJsonString());
        return p;
    }

    /// <summary>The cover items (cover.json items, else manifest.json cover.items) by item_code.</summary>
    public static JsonObject? CoverItem(Pk p, string partOfCode)
    {
        foreach (var name in new[] { "cover.json", "manifest.json" })
        {
            var json = p.Zip is not null && p.Zip.TryGetValue(name, out var b) ? JsonNode.Parse(System.Text.Encoding.UTF8.GetString(b)) as JsonObject : null;
            var items = (json?["items"] as JsonArray) ?? (json?["cover"]?["items"] as JsonArray);
            var hit = items?.OfType<JsonObject>().FirstOrDefault(i => (R9Calc.S(i, "item_code") ?? R9Calc.S(i, "itemCode") ?? string.Empty).Contains(partOfCode, StringComparison.Ordinal));
            if (hit is not null) return hit;
        }

        return null;
    }

    public static string? Status(JsonObject? item) => R9Calc.S(item, "status");

    public static Task<long> PacketJobsAsync(TestDatabase fx, Guid org, Guid vehicle) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet' AND related_id = @e", ("e", vehicle));

    // ------------------------------------------------------------------------------------------- reports and the board (G10)

    /// <summary>The code of the pack report definition whose code contains every part (GET /reports/compliance, G2).</summary>
    public static async Task<string> ReportOfAsync(ApiClient c, params string[] parts)
    {
        var list = await R9Calc.ListAsync(c, F3.Compliance);
        var item = list.FirstOrDefault(i => parts.All(p => (R9Calc.S(i, "code") ?? string.Empty).Contains(p, StringComparison.OrdinalIgnoreCase)));
        Assert.True(item is not null, $"G2: a pack report definition with code containing {string.Join("+", parts)}: {string.Join(", ", list.Select(i => R9Calc.S(i, "code")))}");
        return R9Calc.S(item, "code")!;
    }

    public static Task<string> BoardCodeAsync(ApiClient c) => ReportOfAsync(c, "fleet", "board");

    public static Task<string> FilesCodeAsync(ApiClient c) => ReportOfAsync(c, "files_in_retention");

    /// <summary>A column of a board row, snake_case or camelCase (G10).</summary>
    public static string? Col(JsonObject? row, string snake)
    {
        if (row is null) return null;
        var camel = string.Concat(snake.Split('_').Select((s, i) => i == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]));
        return R9Calc.S(row, snake) ?? R9Calc.S(row, camel);
    }

    public static JsonObject? RowOf(JsonObject[] rows, string tag) =>
        F3.RowOfTag(rows, tag) ?? rows.FirstOrDefault(r => Col(r, "vehicle") == tag || (Col(r, "vehicle") ?? string.Empty).Contains(tag, StringComparison.Ordinal));

    // ------------------------------------------------------------------------------------------- DVIRs for the packet and board

    /// <summary>Set-up SQL (never asserted): <paramref name="n"/> copies of the DVIR <paramref name="dvir"/>, one per site-local day from <paramref name="first"/>, late when asked.</summary>
    public static Task<int> CopyDvirsAsync(TestDatabase fx, Guid dvir, DateOnly first, int n, bool late = false) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record
            SELECT (jsonb_populate_record(NULL::app.pack_record, to_jsonb(p) || jsonb_build_object(
                'id', uuidv7(), 'title', p.title || '-' || g.i, 'occurred_at', ((@f::date + g.i) + time '12:00') AT TIME ZONE 'America/Chicago', 'late_entry', @l,
                'late_reason', CASE WHEN @l THEN 'Keyed after the trip (QA)' ELSE NULL END))).*
            FROM app.pack_record p CROSS JOIN generate_series(0, @n - 1) AS g(i) WHERE p.id = @d
            """, ("d", dvir), ("f", first), ("n", n), ("l", late));

    /// <summary>Set-up SQL: the DVIR's occurred-at moved to <paramref name="at"/> and its late flag set.</summary>
    public static Task<int> DvirAtAsync(TestDatabase fx, Guid dvir, DateTimeOffset at, bool late) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET occurred_at = @t, late_entry = @l, late_reason = CASE WHEN @l THEN 'Keyed after the trip (QA)' ELSE NULL END WHERE id = @d",
            ("t", at), ("l", late), ("d", dvir));

    /// <summary>A badge driver of Depot North (R2 F2) who posts DVIRs.</summary>
    public static Task<F2.Driver> DriverOfAsync(TestDatabase fx, W w, string who = "Jamal", string pin = F2.JamalPin) => F2.BadgeDriverAsync(fx, w.X, w.Dana, who, w.North, pin);

    // ------------------------------------------------------------------------------------------- misc

    /// <summary>Set-up SQL (never asserted): the vehicle's instance of <paramref name="pm"/> retired (FLT-18 "no scheduled operation").</summary>
    public static Task<int> RetirePmInstanceAsync(TestDatabase fx, Guid pm, Guid asset) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_instance SET state = 'retired', row_version = row_version + 1 WHERE pm_schedule_id = @p AND asset_id = @a", ("p", pm), ("a", asset));

    public static async Task<int> UserRowVersionAsync(ApiClient c, Guid user) => (int)(await R9Calc.OkAsync(await c.GetAsync($"{Users}/{user}"), "GET user"))["rowVersion"]!;

    public static async Task<HttpResponseMessage> DeactivateAsync(ApiClient admin, Guid user, string reason = "Left the company (QA)") =>
        await admin.PostAsync($"{Users}/{user}/deactivate", new { reason, rowVersion = await UserRowVersionAsync(admin, user) });

    /// <summary>The notification ids of <paramref name="type"/> to <paramref name="recipient"/>.</summary>
    public static async Task<Guid[]> NoticeIdsAsync(TestDatabase fx, Guid org, string type, Guid recipient) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT n.id::text FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t AND n.recipient_user_id = @u ORDER BY n.created_at
            """, ("t", type), ("u", recipient)))).Select(Guid.Parse)];

    /// <summary>"subject body" of the notifications of <paramref name="type"/> to <paramref name="recipient"/>, one string.</summary>
    public static Task<string> NoticeTextAsync(TestDatabase fx, Guid org, string type, Guid recipient) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(n.subject, '') || ' ' || coalesce(n.body, ''), ' | '), '') FROM app.notification n
            JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t AND n.recipient_user_id = @u
            """, ("t", type), ("u", recipient)));

    /// <summary>True when no response text, cover or tile carries a claim word.</summary>
    public static void NoClaim(string text, string what)
    {
        foreach (var w in new[] { "compliant", "compliance status", "qualified", "certified as meeting" })
            Assert.False(text.Contains(w, StringComparison.OrdinalIgnoreCase), $"{what}: no \"{w}\" in the text");
    }

    public static string DayText(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
