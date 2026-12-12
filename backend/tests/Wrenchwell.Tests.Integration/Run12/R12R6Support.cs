using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 QA helpers (QA26; PPE, SDS, incidents, retention, audit packet, dashboard, no automation: SAF-07, 62, 64, 11, 65 to 71; Functional
/// Spec Safety R6; Addendum S20 to S27, S34, S39, S41, S42; forks F501 to F504, F508, F527, F530 to F532, F538, F541 to F545, F548; brief_r6
/// overrides), written red first on the SHIPPED Safety content (every *.pack.json of Wrenchwell.Packs.Content/safety switched on at the sites
/// of the world, so the R6 file names are the builder's choice). Synthetic data only. Reuses R12Pack (loader, switch), R12Rec (links, the
/// person-only seam, role templates, refusal rows), R12Lock (templated people), R2Pack (records, persons, assets, addenda, status), R3Sig (slot
/// signing), R9Calc and R9Clk (ONE mutable clock). QA seams assumed (each lives here once; the Developer honours them or raises them; the area
/// seams K10 onward are listed after the general ones and are written next to the tests that use them):
/// K1. Packs (assumption A1/A2 of qa26_assumptions.md): the R6 content ships as pack files whose pack codes are the entries' family codes:
///     safety_ppe (record types ppe_hazard_assessment, ppe_training) and safety_incidents (safety_incident, its config_lists incident_type and
///     incident_severity, its visibility_rules, follow_ups, the SAF-70 tiles and report definitions may live in any shipped file). Tests switch
///     on EVERY shipped file at the world's sites with each file's notices confirmed (<see cref="ShippedOnAsync"/>), and find record types,
///     lists, tiles and templates by code, never by file name.
/// K2. Records ride the R1/R2 generic pack record routes: POST /pack-records {recordTypeCode, siteId, assetId?, locationNodeId?, title, fields}
///     (X-Client-Operation-Id; 201, 200 on replay with the same id); GET /pack-records/{id}; GET /pack-records?type=; PATCH /pack-records/{id}
///     {fields, rowVersion}; POST .../status {toStatus, reason?}; POST .../addenda {fieldCode, newValue, reason}; POST .../reopen; slot signing
///     POST .../signatures (R3Sig). Field values are JSON strings (R1 E3). A regulated type locks on the final required slot (F501: status
///     locked, the layout labels it Certified / Recorded); edit of a locked record 409 record_locked (R12Rec.RecordLocked), reopen 409
///     record_sealed_regulated, missing required at the final signature 422 required_fields_missing (F503), format errors 422 fields_invalid.
/// K3. Person-only (F502, F522, S27): every non-person attempt (AI, rule, service account, system job, import, sync) to create, sign, approve,
///     change status of or close a regulated pack record (the PPE types, safety_incident), and to convert a request to an incident, answers
///     403 regulated_action_person_only (R12Rec.PersonOnlyText) with exactly ONE records.regulatedaction.refused row (R12Rec.OneRefusalAsync)
///     and no other row; driven at the service seam with R12Rec.InvokeAsync (PackRecordService.CreateAsync and the R6 services named in each
///     area seam). Never human_only, documents.revision.refused or permits.permit.refused (F502 overrides the entries).
/// K4. Isolation (O1): Bruno = a Bravo administrator (another organization; the R6 packs NOT on unless an AC says so) and x.OutOfSite (an Alpha
///     administrator limited to Main Plant) get 404 with the SAME body as an unknown id (R12Rec.UnknownRecordAsync / Inv.NotFoundBodyAsync,
///     traceId removed) and nothing is written; lists show no row and no count; NC1_ (the in-site reader is served) and NC2_ (the in-site writer
///     reaches the write) in the same test.
/// K5. ATX: R9Calc.WithAuditRefusedAsync(fx, org, action, work) refuses the named audit action: the request fails (5xx or the existing failure
///     answer) and nothing the request would write exists. IDEM: the same X-Client-Operation-Id twice answers 201 then 200 with the same id; one
///     row, one audit row.
/// K6. Time (L9): R9Clk.Now drives the API at the entries' fixed dates; Plant 1 = x.South (America/Chicago), Plant 2 = a site "Plant 2" set to
///     America/New_York (R1b.SetSiteZoneSqlAsync, set-up only); regulated timestamps are the database clock (R12Rec.IsDbClock).
/// K7. People (S22, F537, F538): baseline roles never gain an R6 verb; every Safety right comes from a role template instantiated by
///     administrator A at one site (R12Lock.TemplatedAsync). Dana Ortiz = Technician baseline + safety_coordinator at Plant 1 and Plant 2;
///     Alex Chen = x.AdminA (Administrator, no template); further people per area.
/// Area seams (condensed here; the full text sits in the doc comment of each area helper class named in brackets):
/// K-PPE1..8 [R6Ppe, R6PpeTests.cs]. ppe_hazard_assessment fields assessed_on (date, required at certify), assessed_through, workplace_note,
///     attached_document (document_ref), reassess_by (computed); slot 1 meaning certified; ppe_training fields employee (user_ref), trained_on,
///     ppe_required, when_required, wear_and_care, limitations, understanding_demonstrated (bool, must_be_true -> 422 required_fields_missing),
///     slot 1 recorded; both lock on signing (F501). Reassessment: org rule value safety.ppe / ppe_reassess_months (basis company_policy,
///     citation "customer policy"), one review task template ppe_reassessment due assessed_through (else assessed_on) + months, site-local,
///     30-day reminder notification; unset -> no task and "No reassessment interval set (customer policy)". GET /pack-records/{id}/retention
///     {text, retainUntil}: "No period stated by the source; kept until you set one", null. POST /reviews/tasks gains templateCode
///     (ppe_retraining), triggerCode, reason (10..500); closing without a newer training 409 retraining_record_required; unknown or hidden
///     subject 404 same body.
/// K-INC1..6 / K-PRV1..6 [R6Inc, R6IncidentTests.cs, R6IncidentPrivacyTests.cs]. safety_incident fields incident_type, severity (kind list),
///     occurred_at (ISO with offset), what_happened (2000), immediate_action (1000), people_involved (500), investigator (user_ref), findings
///     (4000); free text detail_only; statuses open, investigating, closed. Lists seeded at switch-on in app.config_list, found by their value
///     codes (GET /config/lists; add POST /config/lists/{id}/values; deactivate POST /config/values/{id}/deactivate); inactive code 422
///     fields_invalid "incident_type must be one of the active values"; 2001 chars "what_happened allows up to 2000 characters". RPT-20 leadership
///     page: "Open incidents" n for viewers, stopgap "Safety concerns open" (no count) for others, old stopgap title gone. Visibility: shipped
///     visible_only rule naming safety_coordinator and the site Supervisor, owner visible; others the unknown-id 404 with identical audit rows;
///     lists, search, counts exclude. Non-owner detail read writes one records.packrecord.viewed (via ui|export|packet) in the same transaction,
///     500 without body when it cannot; owner, refused and list reads none. Notification safety_incident_reported without free text. Manifest
///     visibility_rules {record_type, effect, roles[labels], owner_visible}: unknown role label refuses the file naming it.
/// K-INV1..6 [R6Inv, R6InvestigationTests.cs, R6FieldReportTests.cs]. Investigation: investigator by PATCH (notice without free text); approval
///     slot 1 (approved, pack_records.approve); close without it 409 status_clearance_required (or the shipped close_requirements_open naming the
///     approval); closed incident seals (409 record_sealed, reopen record_sealed_regulated). POST /pack-records/{id}/corrective-work-orders
///     {title, description, priorityId, assetId, dueOn} -> 201 {workOrderId, linkId}, replay 200, CreateCorrectiveAsync source follow_up, one
///     work_order link. Follow-ups at create, link add and status change, idempotent, one records.packfollowup.created each: permit-space entry
///     with a permit -> permit once on the site's permit_program_review (link kind permit, listed because incident); near_miss on a truck -> one
///     *truck_operator_refresher task; claim warning = the SAF-18 string dated by occurred_at site-local. POST /requests/{id}/convert-to-incident
///     {incidentType, severity?, occurredAt?} (requests.triage + pack_records.create, person only) -> 201 {requestId, incidentId}; occurred_at
///     defaults to submitted_at; request converted_to_incident with converted_pack_record_id, text/history/attachments kept; 422
///     request_not_safety_concern; 409 request_already_converted both ways.
/// K-SDS1..8 [R6Sds, R6SdsTests.cs]. part_attachment.revision_label (1..40), received_on; part.sds_use_area_ids. PATCH
///     /parts/{id}/attachments/{attId}/sds-details -> 200 {id, revisionLabel, receivedOn}, inventory.sds.updated; PUT /parts/{id}/sds-use-areas
///     (foreign or unknown node: the same 422 fields_invalid; unchanged set writes none); GET /work-orders/{id}/safety/sds items with the current
///     sheet only and the no-sheet text; .../sds/{attId}/content audits inventory.sds.opened (surface safety_panel) before streaming, fails closed;
///     the parts content route also audits (surface parts_panel); GET /inventory/sds/areas/{id} and POST .../print (inventory.sds.list_printed);
///     report rw_sds_access through /reports/{code}/rows and export.csv; Operator and Driver 403 on the panel read (recorded gap, C-20).
/// K-RET1..8 [R6Ret, R6RetentionTests.cs, R6NoAutomationTests.cs]. Stamps in the R2 fixture permit world (database clock cancel). POST
///     /records/retention/acknowledgments {recordTypeId, periodValue, periodUnit, reason} by a retention.acknowledge_floor holder -> 201 pending,
///     records.retentionfloor.acknowledged; non-holder 403 retention_acknowledge_forbidden; a shorter proposal with a reason and no holder
///     acknowledgment 409 retention_acknowledgment_required, nothing written; approval applies forward only. GET
///     /records/retention/status/{recordId} {retainUntil, status, text}. Holds accept permit and pack record ids. Loader v3 lowering ->
///     retention_floor_lowered naming cse_entry. Matrix SAF71-M1: one record per registered regulated Safety type made by a person, then each
///     operation (create, edit, status, sign) x (ai, rule, service_account, import) refused 403 regulated_action_person_only with one row;
///     rules proven at the evaluator seam (AutomationEvaluator), protected flags keep protected_attribute_person_only / assets.packflag.refused.
/// K-RPT1..9 [R6Rpt, R6Dash; R6PacketTests.cs, R6DashboardTests.cs]. POST /exports {kind record_packet, entityType procedure | pack_record |
///     permit | certification | asset_safety} -> 202; records.export at the record's site + reports.export (F531); out of site, unknown, other
///     org the same 404, no job; 422 packet_record_unsupported naming the eight kinds; reporting.packet.created at request in the job's
///     transaction; requester-only download; incident part absent (no id, no word) without the incident view. GET /reports/dashboards/home ->
///     safety_compliance for a safety_coordinator holder only; eleven tiles in the K-RPT7 order, "Not set up" with no value, verb-less tile
///     omitted; registration events once per code, org and content version at switch-on.
/// </summary>
public static class R12R6
{
    public const string V1 = R2Pack.V1;
    public const string PackRecords = R2Pack.PackRecords;

    // ------------------------------------------------------------------------------------------- codes of the shipped R6 content (K1)

    public const string PpePack = "safety_ppe";
    public const string IncidentsPack = "safety_incidents";
    public const string PpeAssessment = "ppe_hazard_assessment";
    public const string PpeTraining = "ppe_training";
    public const string Incident = "safety_incident";
    // Run 12 R6 (Developer ruling F908): app.config_list gains a nullable code; the incident lists are coded as the entries name them
    public const string IncidentTypeList = "safety_incident_type";
    public const string SeverityList = "safety_incident_severity";

    public const string SafetyCoordinator = "safety_coordinator";
    public const string AuthorizedEmployee = "authorized_employee";
    public const string EntrySupervisor = "entry_supervisor";

    // ------------------------------------------------------------------------------------------- events (spec 7; F500, F502, F504)

    public const string PackCreated = "records.packrecord.created";
    public const string PackUpdated = "records.packrecord.updated";
    public const string PackClosed = "records.packrecord.closed";
    public const string PackLocked = R12Rec.Locked;
    public const string PackStatusChanged = "records.packrecord.status_changed";
    public const string PackViewed = "records.packrecord.viewed";
    // Run 12 R6 (B28 fix, disclosed, as B18 in R12EquipSupport): a slot signature (POST /pack-records/{id}/signatures, RecordSigning) writes
    // records.signature.signed (RecordSigningEvents.Signed, Run 9 R3); records.packsignature.signed is the legacy record-level sign of
    // PackRecordService, not the slot path every R6 type uses
    public const string SignatureSigned = "records.signature.signed";
    public const string AddendumAdded = "records.packaddendum.added";
    public const string FollowUpCreated = "records.packfollowup.created";
    public const string LinkAdded = R12Rec.LinkAdded;
    public const string RegulatedRefused = R12Rec.RegulatedRefused;
    public const string SdsOpened = "inventory.sds.opened";
    public const string SdsListPrinted = "inventory.sds.list_printed";
    public const string SdsUpdated = "inventory.sds.updated";
    public const string ConvertedToIncident = "requests.request.converted_to_incident";
    public const string TileRegistered = "reporting.dashboardtile.registered";
    public const string ReportDefinitionRegistered = "reporting.reportdefinition.registered";
    public const string PacketCreated = "reporting.packet.created";
    public const string FloorAcknowledged = "records.retentionfloor.acknowledged";
    public const string VisibilityRuleCreated = "access.visibilityrule.created";

    // ------------------------------------------------------------------------------------------- answers

    public const string PersonOnly = R12Rec.PersonOnly;
    public const string PersonOnlyText = R12Rec.PersonOnlyText;
    public const string RecordLocked = R12Rec.RecordLocked;
    public const string SealedRegulated = "record_sealed_regulated";
    public const string RequiredMissing = R12Rec.RequiredMissing;
    public const string FieldsInvalid = "fields_invalid";

    // ------------------------------------------------------------------------------------------- time (K6)

    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0) => R5.Chi(y, m, d, h, min);

    /// <summary>America/New_York resolved through the product's zone resolver (IANA id on Windows too).</summary>
    public static readonly TimeZoneInfo NewYork = SiteDateMath.ResolveZone("America/New_York");

    /// <summary>h:min local New York (Plant 2) on the date, as a UTC instant.</summary>
    public static DateTimeOffset Nyc(int y, int m, int d, int h, int min = 0)
    {
        var zone = NewYork;
        var local = new DateTime(y, m, d, h, min, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime(); // UTC: the mutable API clock must carry offset zero
    }

    /// <summary>The entries' switch-on date (2027-01-04 09:00 Chicago): set-up instant before every test instant (REG-R12-04).</summary>
    public static readonly DateTimeOffset SwitchOn = Chi(2027, 1, 4, 9);

    // ------------------------------------------------------------------------------------------- the world (K1, K6, K7)

    public sealed record World(R9Calc.Ctx X, Guid Plant2, R2Pack.Person Dana)
    {
        public Guid Org => X.Org;

        /// <summary>Plant 1 (America/Chicago).</summary>
        public Guid Plant1 => X.South;

        /// <summary>Alex Chen, administrator A of Alpha (no template).</summary>
        public ApiClient Alex => X.AdminA;
    }

    /// <summary>
    /// A fresh organization (Alpha) with Now = <paramref name="at"/> (default 2027-01-04 09:00 Chicago): site "Plant 2" (America/New_York) added
    /// next to Plant 1 (x.South, Chicago), every shipped Safety pack file switched on at both plants with its notices confirmed, and Dana Ortiz
    /// (baseline Technician) holding the safety_coordinator template at Plant 1 and Plant 2.
    /// </summary>
    public static async Task<World> WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null, bool packsOn = true)
    {
        Now = at ?? SwitchOn;
        var x = await R12Pack.OrgAsync(fx, "r6-" + key, Now);
        var plant2 = await fx.CreateSiteAsync(x.Org, "Plant 2", "P2" + Hex(3).ToUpperInvariant());
        await R1b.SetSiteZoneSqlAsync(fx, plant2, "America/New_York");
        if (packsOn) await ShippedOnAsync(fx, x, x.South, plant2);
        var dana = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Dana", x.South, plant2);
        // Run 12 R6 (QA set-up fix, B29d): a role template is read from the content of the packs on (R1 RoleTemplates), so with packsOn false
        // there is no template to instantiate (404); Dana then keeps her baseline role only (the one packsOn false world, SAF70_AC6, never uses her)
        if (packsOn) await GrantAsync(x, dana, SafetyCoordinator, x.South, plant2);
        return new World(x, plant2, dana);
    }

    /// <summary>Instantiates <paramref name="template"/> for <paramref name="p"/> at each of <paramref name="sites"/> (administrator A, E6).</summary>
    public static async Task GrantAsync(R9Calc.Ctx x, R2Pack.Person p, string template, params Guid[] sites)
    {
        foreach (var s in sites)
            await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(x.AdminA, template, p.Id, s, $"{template} at the site (QA26)"), $"{p.Name} gets {template}");
    }

    /// <summary>A person of <paramref name="baseline"/> at <paramref name="sites"/> with <paramref name="template"/> (when given) at each of them.</summary>
    public static async Task<R2Pack.Person> PersonAsync(TestDatabase fx, World w, string who, string baseline, string? template, params Guid[] sites)
    {
        var p = await R2Pack.BaselinePersonAsync(fx, w.X, baseline, who, sites);
        if (template is not null) await GrantAsync(w.X, p, template, sites);
        return p;
    }

    /// <summary>The shipped Safety folder loaded (every file loaded or unchanged).</summary>
    public static async Task ShippedLoadedAsync()
    {
        var report = await R12Pack.Loader().LoadFolderAsync(R12Pack.ShippedFolder);
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped Safety content loads: " + R12Pack.Show(f)));
    }

    /// <summary>The pack codes of every shipped Safety file (K1).</summary>
    public static IReadOnlyList<string> ShippedPackCodes() =>
        [.. ShippedFiles().Select(f => f.GetProperty("pack").GetProperty("code").GetString()!)];

    public static IEnumerable<JsonElement> ShippedFiles() =>
        Directory.EnumerateFiles(R12Pack.ShippedFolder, "*.pack.json").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => JsonDocument.Parse(File.ReadAllBytes(f)).RootElement.Clone());

    /// <summary>The shipped items of manifest key <paramref name="key"/> across every Safety file.</summary>
    public static IEnumerable<JsonElement> Shipped(string key) =>
        ShippedFiles().SelectMany(f => f.GetProperty("content").TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : []);

    public static JsonElement? ShippedItem(string key, string code, string codeProperty = "code") =>
        Shipped(key).Cast<JsonElement?>().FirstOrDefault(e => e!.Value.TryGetProperty(codeProperty, out var c) && c.GetString() == code);

    /// <summary>Every shipped Safety file switched on at <paramref name="sites"/> with its notices confirmed (K1).</summary>
    public static async Task ShippedOnAsync(TestDatabase fx, R9Calc.Ctx x, params Guid[] sites)
    {
        await ShippedLoadedAsync();
        foreach (var file in ShippedFiles())
        {
            var code = file.GetProperty("pack").GetProperty("code").GetString()!;
            object[] confirmations = file.GetProperty("content").TryGetProperty("notices", out var n)
                ? [.. n.EnumerateArray().Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32()))]
                : [];
            var id = await R12Pack.PackIdAsync(fx, code);
            foreach (var site in sites.Length == 0 ? [x.South] : sites)
                await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", site, $"{code} in use at the site (QA26)", confirmations), $"{code} on");
        }
    }

    /// <summary>Bruno: a Bravo administrator (another organization) with no Safety pack on (K4).</summary>
    public static Task<R9Calc.Ctx> BravoAsync(TestDatabase fx, string key) => R12Pack.OrgAsync(fx, "r6b-" + key, Now);

    // ------------------------------------------------------------------------------------------- records (K2)

    public static Dictionary<string, object?> Body(string type, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null, Guid? location = null) =>
        R2Pack.RecordBody(type, site, title, fields, asset, location);

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R2Pack.CreateAsync(c, body, op);

    public static async Task<Guid> CreatedIdAsync(ApiClient c, Dictionary<string, object?> body, string what, string? op = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(c, body, op), what));

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{PackRecords}/{id}");

    public static Task<JsonObject[]> ListAsync(ApiClient c, string type) => R9Calc.ListAsync(c, $"{PackRecords}?type={type}");

    /// <summary>The body of an answer (traceId removed when it is a 404).</summary>
    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    /// <summary>K4: the answer is a 404 whose body equals the unknown-id body of <paramref name="c"/>.</summary>
    public static async Task SameAsUnknownAsync(ApiClient c, HttpResponseMessage res, string what) =>
        Assert.Equal(await R12Rec.UnknownRecordAsync(c), await R12Rec.NotFoundAsync(res, what));

    // ------------------------------------------------------------------------------------------- rows

    public static Task<long> RecordsOfTypeAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @t", ("t", type));

    public static Task<long> AuditCountAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    /// <summary>The audit rows (action|actor_kind|entity_id) written after <paramref name="seq"/>.</summary>
    public static Task<List<string>> AuditSinceAsync(TestDatabase fx, Guid org, long seq) => R12Rec.AuditSinceAsync(fx, org, seq);

    public static Task<long> SeqAsync(TestDatabase fx, Guid org) => R12Rec.SeqAsync(fx, org);

    public static bool Is(HttpResponseMessage res, HttpStatusCode code) => res.StatusCode == code;
}
