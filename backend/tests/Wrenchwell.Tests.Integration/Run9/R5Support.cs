using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R5 QA helpers (permits, documents, holds: PEN-34 to PEN-38, AM-06, AM-07, AM-08, PEN-31-AC8/AC9, AM-15-AC2; forks K532 to K545,
/// addendum D15 to D17, all R5 schema in ONE migration M099 per K658), written red first: routes are JSON over HTTP, new tables SQL text, new
/// services and jobs found by name. Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions kept to 2099), R9Calc (bodies, refusal
/// matching, forced audit failure), R2Pack (test_pack fixture), R3Sig (people, signing factors, certifications), R4P (people of custom roles,
/// actor-kind invocation) and the Run 3 permit and start-gate helpers (R4aQa, R4bQa, WoQa). The binding contract the Developer builds to
/// (each seam lives here once; a difference is raised at Gate 4, never silently changed):
/// T1. Time. The entries' own instants run on R9Clk (R9Clk.CtxAsync at the entry instant; <see cref="Chi"/> converts an America/Chicago wall
///     time with DST, so 2027-03-13 22:00 is 04:00Z and 2027-03-14 07:00 CDT is 12:00Z). Holds that need a certification run on R2Pack.OrgAsync
///     (test_pack on from 2027-01-04, its repair_certification type and the fixture clearance rules): the entries' December 2026 runs in February
///     2027 (R4P.Feb, same day numbers, Chicago UTC-6 in both). The start gate (PEN-34-AC2) runs on the real-clock Run 3 world (WoQa, R4bQa:
///     an Approved order whose checklist template carries the permit safety item; 409 wo_gate_blocked naming the permit).
/// T2. Permit template versions (D15; area checklists, verb administer; QA routes under the existing /checklists prefix):
///     POST /checklists/permit-templates/{id}/versions {fieldsSchema:[{key,label,type text|number|date|choice,required}], signerSlots:[{slotNo,
///     meaning, signerRole, required}], maxDurationMinutes, minWaitMinutes, earlyClose block|reason, cancelRequiresSignature,
///     reminderLeadMinutes:[int], retentionMonths} answers 201 {id, permitTemplateId, versionNo, state draft, hardStop, ..., rowVersion};
///     GET|PUT /checklists/permit-template-versions/{id} (PUT = the body plus rowVersion; a published or retired version answers 409
///     permit_template_version_frozen and nothing changes); POST .../{id}/publish {} (state published, hardStop copied from the template's
///     legallyRequired); POST .../{id}/retire {reason}. The existing PUT /checklists/permit-templates/{id} keeps name, active and
///     legallyRequired; a legallyRequired change by a person writes checklists.permittemplate.hard_stop_changed (old and new value in the row);
///     WorkOrderTemplateService.UpdatePermitAsync run as an AI, automation, import or service actor is refused 403 protected_attribute_person_only
///     (ProtectedAttributeGuard.EnsurePerson) and nothing changes.
/// T3. Permits (D15, K532, K533, K545). POST /work-orders/{id}/permits gains permitTemplateVersionId and fieldValues{}; POST /permits
///     {permitTemplateVersionId, subjectKind asset|location_node, subjectId, permitNumber, fieldValues} (no work order) answers 201. A version with
///     a required slot makes the permit pending (issuedAt and expiresAt null); without one the permit is current at once with issuedAt = now and
///     expiresAt = issuedAt + maxDurationMinutes. GET /permits/{id} answers {id, status pending|current|expired|cancelled, permitTemplateId,
///     permitTemplateVersionId, versionNo, maxDurationMinutes, fieldsSchema, signerSlots, slots:[{slotNo, meaning, required, signedByUserId,
///     signedAt}], fieldValues, issuedAt, expiresAt, expiredAt, workOrderId, subjectKind, subjectId, hardStop, links:[{id, targetKind, targetId,
///     endedAt}], rowVersion}. POST /permits/{id}/slots/{n}/sign {password, secondFactorCode, credential, secondFactor} (X-Client-Operation-Id)
///     signs through the R3 record signature path (an app.record_signature row naming the permit, same transaction as
///     workorders.permit.slot_signed); a slot before an unsigned earlier required slot answers 409 permit_slot_order naming "Slot 1"; a second
///     signing of a signed slot answers 409 permit_slot_already_signed. The last required slot activates (workorders.permit.activated once).
///     POST /permits/{id}/cancel {reason} (QA route for a permit with no work order; the order route PUT /work-orders/{id}/permits/{permitId}
///     {status cancelled} keeps working): before the minimum wait ends, early_close block answers 409 permit_minimum_wait_not_reached with the
///     earliest site-local time ("10:00") in the body; early_close reason refuses a blank reason (4xx, nothing changes) and with a reason
///     cancels and writes workorders.permit.cancelled_early. Links: POST /permits/{id}/links {targetKind work_order|permit, targetId, linkKind}
///     201 {id}; POST /permits/{id}/links/{linkId}/end {}. Permits of a work order are read through work_order_id OR an open link (gate, view).
/// T4. Jobs: PermitExpiryJobs (existing, stamps expired_at once, workorders.permit.expired once) and PermitReminderJobs (new, Wrenchwell.Hosting,
///     static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)); a reminder is a claim in app.reminder_log (item_type
///     work_order_permit, threshold = the lead minutes as text, ON CONFLICT DO NOTHING) to the person who added the permit, one
///     work_order_permit_expiring notice per claim and one workorders.permit.reminder_sent row per lead time. ControlledDocumentReminderJobs (new,
///     same shape) claims item_type controlled_document (threshold = the lead days as text) to the owner, notice
///     controlled_document_review_due, event assets.controlleddocument.review_reminder_sent per lead time. K536: the claim's site is the
///     register row's site, else the owner's primary site, else the organization's first site.
/// T5. Cached status (PD4): GET /permits/status?workOrderId=|subjectKind=&amp;subjectId= (work_orders.view) answers {asOf, verifiedUntil,
///     stalenessMinutes, items:[{permitId, status, expiresAt, hardStop, current}]}; verifiedUntil = asOf + platform.offline_status
///     permit_status_staleness_minutes (default 60). Another organization's or another site's subject answers 404.
/// T6. Documents (D16, K537). GET /documents/{id} (documents.view; QA route) answers {id, title, ownerKind, approvalRequired, currentRevisionNo,
///     revisions:[{revisionNo, state draft|approved|superseded, approvedByUserId, approvedByName ("approver not recorded" for legacy rows when
///     null is shown as text by the screen), approvedAt, effectiveDate, supersededAt, fileObjectId}], rowVersion}. The existing multipart POST
///     /documents/{id}/revisions (documents.edit, K537) creates an approved revision when approvalRequired is false and a draft otherwise;
///     POST /documents/{id}/revisions/{n}/approve {} (documents.approve) answers 200; the uploader answers 403 or 409
///     document_approver_must_differ; a second approval 409 document_revision_already_approved. PUT /documents/{id}/approval {approvalRequired,
///     reason, rowVersion} (documents.edit; QA route) writes assets.document.approval_setting_changed. Links: POST /documents/{id}/links
///     {targetKind asset|location_node|asset_class, targetId} 201 {id}; POST /documents/{id}/links/{linkId}/end {}; GET /documents/{id}/links;
///     GET /assets/{id}/documents lists linked documents too; GET /locations/{id}/documents (QA route) lists a location's linked documents.
///     Pins: POST /work-orders/{id}/documents {documentId} 201 {id, documentRevisionId, revisionNo}; GET /work-orders/{id}/documents answers
///     {items:[{pinId, documentId, revisionNo, fileObjectId, approverName, effectiveDate, latestApprovedRevisionNo, newerRevisionExists}]};
///     POST /document-pins/{id}/release {reason}. tg_document_revision_frozen raises WW001.
/// T7. Controlled register (PEN-36): POST /controlled-documents {title, documentTypeValueId, siteId (null = organization wide), ownerUserId,
///     reviewIntervalMonths, reviewDueOn} plus the multipart file of revision 1 (form fields of the same names) answers 201 {id, documentId,
///     ownerUserId, reviewDueOn, status}; a missing owner 422 controlled_document_owner_required. GET /controlled-documents[?overdue=true],
///     GET /controlled-documents/{id}, POST /{id}/review {reviewedOn}, POST /{id}/retire {reason}, PUT /{id}/owner {ownerUserId, rowVersion}.
///     The type list is the config list "Controlled document type" (values added by the administrator).
/// T8. Holds (D17, K535, A13). POST /holds {targetKind asset|location_node, targetId, reasonValueId, reasonNote, source, sourceRefId,
///     expectedEndOn, countsAsDowntime} (X-Client-Operation-Id) answers 201 {id, state active, targetKind, targetId, reasonLabel, startedAt,
///     countsAsDowntime, rowVersion}; GET /holds/{id}; GET /holds?state=&amp;siteId= answers {items:[{id, state, targetKind, targetId,
///     reasonLabel, restoredAt, ageMinutes}]}; PUT /holds/{id} {countsAsDowntime, expectedEndOn, reasonNote, rowVersion} (marking writes
///     assets.hold.downtime_marked); POST /holds/{id}/restore {}; POST /holds/{id}/clear {certificationId, overrideReason} (assets.approve,
///     K535); POST /holds/{id}/acknowledge {} (X-Client-Operation-Id; a person only: a service account 403 person_only). Refusals
///     hold_target_not_found 404, hold_clearance_certification_required 409, hold_already_cleared 409. The reason list is the config list
///     "Hold reason" (values added by the administrator; the value code is the clearance rule's template_code). A clearance rule is pack content:
///     the fixture pack test_pack_holds (<see cref="HoldsManifest"/>) carries status_clearance_rules on the core record type "hold", status
///     "cleared", template_code "brake_defect" (no override) and "yard_check" (override allowed); a certification names subjectType "hold".
///     The asset detail, GET /locations/{id} and GET /scan/resolve gain holds:[{id, state, reasonLabel, startedAt}] (location detail also
///     childHolds for holds on child nodes) and asOf. A hold never writes app.asset_status_event nor changes app.asset.status; a marked hold
///     is a read-side downtime interval merged with out-of-service intervals (the asset detail's downtime and totalDowntimeHours).
/// T9. Mothballed (PEN-38): POST /assets/{id}/status {status mothballed, reasonText, mothballIntervalDays, effectiveAt, backdateReason,
///     rowVersion}; the detail gains mothballReviewOn (yyyy-MM-dd), idleSince, idleDays; GET /assets/idle?siteId=&amp;status= answers
///     {items:[{assetId, status, idleSince, idleDays}]} (assets.view). Refusals: 422 mothball_interval_required, 409 or 422
///     asset_status_transition_not_allowed (mothballed to out of service).
/// T10. Operator and Driver (PEN-31-AC8/AC9): a person of the baseline role "Operator and Driver" signed in by password (the badge sign-in is
///     the Run 3 device path; the server read is the same) reads the asset and its scan with holds, never a cost or rate field.
/// </summary>
public static class R5
{
    public const string ApiV1 = "/api/v1";
    public const string PermitTemplates = ApiV1 + "/checklists/permit-templates";
    public const string PermitVersions = ApiV1 + "/checklists/permit-template-versions";
    public const string Permits = ApiV1 + "/permits";
    public const string PermitStatus = Permits + "/status";
    public const string Documents = ApiV1 + "/documents";
    public const string Pins = ApiV1 + "/document-pins";
    public const string Controlled = ApiV1 + "/controlled-documents";
    public const string Holds = ApiV1 + "/holds";
    public const string Problem404 = R2Pack.Problem404;

    // events (three segments; existing two-segment names kept)
    public const string VersionDrafted = "checklists.permittemplateversion.drafted";
    public const string VersionPublished = "checklists.permittemplateversion.published";
    public const string VersionRetired = "checklists.permittemplateversion.retired";
    public const string HardStopChanged = "checklists.permittemplate.hard_stop_changed";
    public const string PermitUpdated = "workorders.permit.updated";
    public const string SlotSigned = "workorders.permit.slot_signed";
    public const string Activated = "workorders.permit.activated";
    public const string Linked = "workorders.permit.linked";
    public const string LinkEnded = "workorders.permit.link_ended";
    public const string CancelledEarly = "workorders.permit.cancelled_early";
    public const string ReminderSent = "workorders.permit.reminder_sent";
    public const string PermitAdded = "workorders.permit.added";
    public const string PermitCancelled = "workorders.permit.cancelled";
    public const string PermitExpired = "workorders.permit.expired";
    public const string RevDrafted = "assets.documentrevision.drafted";
    public const string RevApproved = "assets.documentrevision.approved";
    public const string RevSuperseded = "assets.documentrevision.superseded";
    public const string LinkAdded = "assets.documentlink.added";
    public const string DocLinkEnded = "assets.documentlink.ended";
    public const string PinCreated = "assets.documentpin.created";
    public const string PinReleased = "assets.documentpin.released";
    public const string ApprovalSettingChanged = "assets.document.approval_setting_changed";
    public const string CdRegistered = "assets.controlleddocument.registered";
    public const string CdReviewed = "assets.controlleddocument.reviewed";
    public const string CdRetired = "assets.controlleddocument.retired";
    public const string CdReminderSent = "assets.controlleddocument.review_reminder_sent";
    public const string HoldPlaced = "assets.hold.placed";
    public const string HoldUpdated = "assets.hold.updated";
    public const string HoldRestored = "assets.hold.restored";
    public const string HoldCleared = "assets.hold.cleared";
    public const string HoldClearedOverride = "assets.hold.cleared_with_override";
    public const string HoldDowntimeMarked = "assets.hold.downtime_marked";
    public const string HoldAcknowledged = "assets.hold.review_acknowledged";
    public const string AssetStatusChanged = "asset.status_changed";

    public static readonly string[] AllEvents =
    [
        VersionDrafted, VersionPublished, VersionRetired, HardStopChanged, PermitUpdated, SlotSigned, Activated, Linked, LinkEnded, CancelledEarly, ReminderSent,
        RevDrafted, RevApproved, RevSuperseded, LinkAdded, DocLinkEnded, PinCreated, PinReleased, ApprovalSettingChanged, CdRegistered, CdReviewed, CdRetired,
        CdReminderSent, HoldPlaced, HoldUpdated, HoldRestored, HoldCleared, HoldClearedOverride, HoldDowntimeMarked, HoldAcknowledged,
    ];

    // codes
    public const string VersionFrozen = "permit_template_version_frozen";
    public const string SlotOrder = "permit_slot_order";
    public const string SlotAlreadySigned = "permit_slot_already_signed";
    public const string MinWait = "permit_minimum_wait_not_reached";
    public const string GateBlocked = "wo_gate_blocked";
    public const string GateUnavailable = "Cannot confirm the permit, try again";
    public const string ApproverMustDiffer = "document_approver_must_differ";
    public const string AlreadyApproved = "document_revision_already_approved";
    public const string OwnerRequired = "controlled_document_owner_required";
    public const string HoldTargetNotFound = "hold_target_not_found";
    public const string CertRequired = "hold_clearance_certification_required";
    public const string AlreadyCleared = "hold_already_cleared";
    public const string IntervalRequired = "mothball_interval_required";
    public const string TransitionNotAllowed = "asset_status_transition_not_allowed";
    public const string PersonOnly = "person_only";
    public const string ProtectedPersonOnly = "protected_attribute_person_only";
    public const string ReminderNotice = "work_order_permit_expiring";
    public const string ReviewNotice = "controlled_document_review_due";

    // fixture codes
    public const string HoldsPack = "test_pack_holds";
    public const string BrakeDefect = "brake_defect";
    public const string YardCheck = "yard_check";
    public const string Sprinkler = "sprinkler_impairment";

    public const string HoldsManifest = """
        {
          "pack_code": "test_pack_holds", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, holds)",
          "record_types": [],
          "status_clearance_rules": [
            { "record_type": "hold", "status_code": "cleared", "certification_type": "repair_certification", "template_code": "brake_defect", "allow_override": false },
            { "record_type": "hold", "status_code": "cleared", "certification_type": "repair_certification", "template_code": "yard_check", "allow_override": true }
          ]
        }
        """;

    // ------------------------------------------------------------------------------------------- time (T1)

    private static readonly Lazy<TimeZoneInfo> ZoneOf = new(() => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveZone(Chicago));

    /// <summary>An America/Chicago wall-clock instant (DST applied) as UTC.</summary>
    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0)
    {
        var local = new DateTime(y, m, d, h, min, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, ZoneOf.Value.GetUtcOffset(local)).ToUniversalTime();
    }

    // Run 13 FX13-1 (F1121, disclosed): the scenario year. Tests set up rows effective from the real database clock and then run on the mutable
    // fake clock, so every scenario instant must lie after the real date; a fixed calendar year turns red once real time passes it. Y is the
    // America/Chicago year of the run plus one (the same call R9Clk.ServerToday uses), static so one run uses one year. WW_TEST_CHI_YEAR
    // overrides it (FX13-1-AC2: a second run proves the expectations with another, leap-shaped year; it must be after the real year).
    public static readonly int Y = ResolveScenarioYear();

    private static int ResolveScenarioYear()
    {
        var real = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(DateTimeOffset.UtcNow, Chicago).Year;
        var env = Environment.GetEnvironmentVariable("WW_TEST_CHI_YEAR");
        if (int.TryParse(env, NumberStyles.Integer, CultureInfo.InvariantCulture, out var forced))
            return forced > real ? forced : throw new InvalidOperationException($"WW_TEST_CHI_YEAR {forced} must be after the real year {real}");
        return real + 1;
    }

    /// <summary>A Chicago wall-clock instant in scenario year <see cref="Y"/> plus <paramref name="yearOffset"/> (FX13-1).</summary>
    public static DateTimeOffset ChiY(int month, int day, int h, int min = 0, int yearOffset = 0) => Chi(Y + yearOffset, month, day, h, min);

    /// <summary>A scenario-year calendar date (FX13-1).</summary>
    public static DateOnly DateY(int month, int day, int yearOffset = 0) => new(Y + yearOffset, month, day);

    /// <summary>A scenario-year calendar date as yyyy-MM-dd (FX13-1).</summary>
    public static string DY(int month, int day, int yearOffset = 0) => Iso(DateY(month, day, yearOffset));

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The US daylight-saving start (second Sunday of March) of scenario year Y plus <paramref name="yearOffset"/> (FX13-1, for DST scenarios).</summary>
    public static DateOnly DstStartY(int yearOffset = 0)
    {
        var d = new DateOnly(Y + yearOffset, 3, 1);
        while (d.DayOfWeek != DayOfWeek.Sunday) d = d.AddDays(1);
        return d.AddDays(7);
    }

    public static DateTimeOffset At(JsonNode? n) => DateTimeOffset.Parse((string)n!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    // ------------------------------------------------------------------------------------------- people

    /// <summary>A person holding the work-order verbs a permit signer needs (view, execute, edit, sign) at South, signed in on the mutable host.</summary>
    public static Task<R2Pack.Person> PermitSignerAsync(TestDatabase fx, R9Calc.Ctx x, string who) =>
        R4P.PersonAsync(fx, x, who, [x.South], "work_orders.view", "work_orders.execute", "work_orders.edit", "work_orders.sign");

    /// <summary>A config list value (code, label) of <paramref name="listName"/> added by the administrator (idempotent); its id.</summary>
    public static async Task<Guid> ListValueAsync(TestDatabase fx, R9Calc.Ctx x, string listName, string code, string label)
    {
        var have = await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = @n AND v.code = @c
            """, ("n", listName.ToLowerInvariant()), ("c", code));
        if (have == 0)
        {
            var lists = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(await (await x.AdminA.GetAsync(ApiV1 + "/config/lists")).Content.ReadAsStringAsync()));
            var list = lists.SingleOrDefault(l => string.Equals((string?)l["name"], listName, StringComparison.OrdinalIgnoreCase));
            Assert.True(list is not null, $"the configuration list \"{listName}\" exists for the organization (R5 seed, T7/T8)");
            await R9Calc.OkAsync(await x.AdminA.PostAsync($"{ApiV1}/config/lists/{(string)list!["id"]!}/values", new { code, label, sortOrder = (int?)null, note = "QA value (Run 9 R5)" }), $"add {listName} {code}");
        }

        return await R4Assets.ListValueAsync(fx, x.Org, listName, code);
    }

    /// <summary>An organization rule value (number) in rule set <paramref name="set"/> (approved, effective yesterday by the real date; set-up SQL, the R4bQa pattern).</summary>
    public static async Task RuleNumberAsync(TestDatabase fx, R9Calc.Ctx x, string set, string key, decimal value, string unit)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            SELECT @o, uuidv7(), @n, 1, 'QA organization rule (Run 9 R5)', DATE '2026-01-01', 'approved', @a, now(), @c, @c
            WHERE NOT EXISTS (SELECT 1 FROM rules.rule_set WHERE org_id = @o AND name = @n)
            """, ("o", x.Org), ("n", set), ("a", x.O.Admin2Id), ("c", x.AdminAId));
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'number', @v, @u, 'QA organization rule (Run 9 R5)', DATE '2026-01-01', @c, @c
            FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
            """, ("o", x.Org), ("k", key), ("v", value), ("u", unit), ("c", x.AdminAId), ("n", set));
    }

    // ------------------------------------------------------------------------------------------- permit templates and versions (T2)

    public static async Task<(Guid Id, string Name)> TemplateAsync(ApiClient admin, string name, bool hardStop = true)
    {
        var unique = R4aQa.Unique(name);
        var made = await R3.CreatedJsonAsync(await admin.PostAsync(PermitTemplates, R4aQa.NewPermitTemplate(unique, hardStop)));
        return (R9Calc.Id(made), unique);
    }

    public static object Slot(int no, string meaning, string role, bool required = true) => new { slotNo = no, meaning, signerRole = role, required };

    public static Dictionary<string, object?> VersionBody(int maxMinutes, object[]? slots = null, int? minWait = null, string? earlyClose = null, int[]? leads = null,
        bool cancelSignature = false, object[]? fields = null, int? retentionMonths = null) => new()
    {
        ["fieldsSchema"] = fields ?? new object[] { new { key = "location_detail", label = "Work location", type = "text", required = true } },
        ["signerSlots"] = slots ?? Array.Empty<object>(), ["maxDurationMinutes"] = maxMinutes, ["minWaitMinutes"] = minWait, ["earlyClose"] = earlyClose,
        ["cancelRequiresSignature"] = cancelSignature, ["reminderLeadMinutes"] = leads ?? Array.Empty<int>(), ["retentionMonths"] = retentionMonths,
    };

    public static Task<HttpResponseMessage> DraftVersionAsync(ApiClient admin, Guid template, Dictionary<string, object?> body) => R9Calc.OpPostAsync(admin, $"{PermitTemplates}/{template}/versions", body);

    public static Task<HttpResponseMessage> PublishVersionAsync(ApiClient admin, Guid version) => R9Calc.OpPostAsync(admin, $"{PermitVersions}/{version}/publish", new { });

    /// <summary>A published version of <paramref name="template"/>; its id.</summary>
    public static async Task<Guid> PublishedVersionAsync(ApiClient admin, Guid template, Dictionary<string, object?> body)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftVersionAsync(admin, template, body), "draft a permit template version"));
        await R9Calc.OkAsync(await PublishVersionAsync(admin, id), "publish the permit template version");
        return id;
    }

    public static async Task<JsonObject> VersionAsync(ApiClient c, Guid version) => await R9Calc.OkAsync(await c.GetAsync($"{PermitVersions}/{version}"), "GET permit template version");

    // ------------------------------------------------------------------------------------------- permits (T3)

    public static Dictionary<string, object?> WoPermitBody(Guid template, Guid? version, string number, Dictionary<string, object?>? values = null) => new()
    {
        ["id"] = null, ["permitTemplateId"] = template, ["permitTemplateVersionId"] = version, ["permitNumber"] = number, ["issuedAt"] = null, ["expiresAt"] = null,
        ["fieldValues"] = values ?? new Dictionary<string, object?> { ["location_detail"] = "Mezzanine rail, grid C4" },
    };

    public static Task<HttpResponseMessage> AddWoPermitAsync(ApiClient c, Guid wo, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, $"{ApiV1}/work-orders/{wo}/permits", body);

    public static async Task<Guid> WoPermitAsync(ApiClient c, Guid wo, Guid template, Guid? version, string number) =>
        R9Calc.Id(await R9Calc.OkAsync(await AddWoPermitAsync(c, wo, WoPermitBody(template, version, number)), $"add permit {number}"));

    public static Task<HttpResponseMessage> SubjectPermitAsync(ApiClient c, Guid version, string kind, Guid subject, string number) =>
        R9Calc.OpPostAsync(c, Permits, new Dictionary<string, object?>
        {
            ["permitTemplateVersionId"] = version, ["subjectKind"] = kind, ["subjectId"] = subject, ["permitNumber"] = number,
            ["fieldValues"] = new Dictionary<string, object?> { ["location_detail"] = "Pump skid, east side" },
        });

    public static async Task<JsonObject> PermitAsync(ApiClient c, Guid permit) => await R9Calc.OkAsync(await c.GetAsync($"{Permits}/{permit}"), "GET permit");

    public static async Task<HttpResponseMessage> SignSlotAsync(TestDatabase fx, R2Pack.Person p, Guid permit, int slot, string? op = null)
    {
        // Run 9 Gate 4 K769 (disclosed): rowVersion now required on permit slot signing (review R1-2)
        // the signer's own read of the permit detail; a signer who cannot read it (another site, an external account) is refused before the version matters
        var read = await p.Client.GetAsync($"{Permits}/{permit}");
        int? rowVersion = read.IsSuccessStatusCode ? (int?)JsonNode.Parse(await read.Content.ReadAsStringAsync())?["rowVersion"] : null;
        var code = R3Sig.CodeOf(p);
        return await R9Calc.OpPostAsync(p.Client, $"{Permits}/{permit}/slots/{slot}/sign",
            new { password = fx.Password, secondFactorCode = code, credential = fx.Password, secondFactor = code, rowVersion }, op);
    }

    public static Task<HttpResponseMessage> CancelAsync(ApiClient c, Guid permit, string? reason) => R9Calc.OpPostAsync(c, $"{Permits}/{permit}/cancel", new { reason });

    public static Task<string> PermitRowAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(p)::text FROM app.work_order_permit p WHERE id = @p", ("p", permit)));

    public static async Task<string?> PermitColumnAsync(TestDatabase fx, Guid org, Guid permit, string column) =>
        (string?)JsonNode.Parse(await PermitRowAsync(fx, org, permit))![column];

    /// <summary>app.record_signature rows naming the permit (any column).</summary>
    public static Task<long> PermitSignaturesAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature r WHERE to_jsonb(r)::text LIKE '%' || @p || '%'", ("p", permit.ToString()));

    public static Task PermitExpiryAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("PermitExpiryJobs", org, at, times);

    public static Task PermitReminderAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("PermitReminderJobs", org, at, times);

    public static Task ControlledReminderAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("ControlledDocumentReminderJobs", org, at, times);

    /// <summary>"threshold" values of the reminder claims of an item (sorted).</summary>
    public static Task<List<string>> ClaimsAsync(TestDatabase fx, Guid org, string itemType, Guid item) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT threshold FROM app.reminder_log WHERE item_type = @t AND item_id = @i ORDER BY threshold", ("t", itemType), ("i", item)));

    // ------------------------------------------------------------------------------------------- documents (T6, T7)

    /// <summary>A document on <paramref name="asset"/> with revisions 1 to <paramref name="revisions"/> (each at <see cref="R9Clk.Now"/>, approved by default); its id.</summary>
    public static async Task<Guid> DocumentAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset, string title, int revisions = 1, ApiClient? by = null)
    {
        var c = by ?? x.AdminA;
        var id = R9Calc.Id(await R5Records.AddDocumentAsync(c, asset, await fx.CategoryAsync(x.Org), title, "rev 1 " + Hex(6)));
        for (var n = 2; n <= revisions; n++) await ReviseOkAsync(fx, x, c, id, $"rev {n} {Hex(6)}");
        return id;
    }

    public static Task<int> DocRowVersionAsync(TestDatabase fx, Guid org, Guid doc) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.document WHERE id = @d", ("d", doc)));

    public static async Task<HttpResponseMessage> ReviseAsync(TestDatabase fx, R9Calc.Ctx x, ApiClient c, Guid doc, string text, string? effectiveDate = null)
    {
        var rv = await DocRowVersionAsync(fx, x.Org, doc);
        return await c.PostAsync($"{Documents}/{doc}/revisions", R5Records.Form("rev.pdf", "application/pdf", R5Records.Pdf(text), new Dictionary<string, string?>
        {
            ["rowVersion"] = rv.ToString(CultureInfo.InvariantCulture), ["revisionNote"] = "QA revision", ["effectiveDate"] = effectiveDate,
        }));
    }

    public static async Task ReviseOkAsync(TestDatabase fx, R9Calc.Ctx x, ApiClient c, Guid doc, string text, string? effectiveDate = null) =>
        await R9Calc.OkAsync(await ReviseAsync(fx, x, c, doc, text, effectiveDate), "add a revision");

    public static Task<HttpResponseMessage> ApproveAsync(ApiClient c, Guid doc, int revision, string? op = null) => R9Calc.OpPostAsync(c, $"{Documents}/{doc}/revisions/{revision}/approve", new { }, op);

    public static async Task<JsonObject> DocAsync(ApiClient c, Guid doc) => await R9Calc.OkAsync(await c.GetAsync($"{Documents}/{doc}"), "GET document");

    public static JsonObject Rev(JsonObject doc, int n) =>
        (doc["revisions"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(r => (int?)r["revisionNo"] == n) ?? throw new InvalidOperationException($"revision {n} in {doc.ToJsonString()}");

    /// <summary>"revision_no|state|approved_by|file_object_id|effective_date|superseded" rows of a document (database truth).</summary>
    public static Task<List<string>> RevRowsAsync(TestDatabase fx, Guid org, Guid doc) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.revision_no::text, coalesce(to_jsonb(r)->>'state', ''), coalesce(to_jsonb(r)->>'approved_by', ''), r.file_object_id::text,
                   coalesce(r.effective_date::text, ''), (r.superseded_at IS NOT NULL)::text
            FROM app.document_revision r WHERE r.document_id = @d ORDER BY r.revision_no
            """, ("d", doc)));

    public static Task<HttpResponseMessage> SetApprovalAsync(TestDatabase fx, R9Calc.Ctx x, Guid doc, bool required) =>
        Task.Run(async () => await x.AdminA.PutAsync($"{Documents}/{doc}/approval",
            new { approvalRequired = required, reason = "Controlled procedure (QA)", rowVersion = await DocRowVersionAsync(fx, x.Org, doc) }));

    public static Task<HttpResponseMessage> LinkAsync(ApiClient c, Guid doc, string kind, Guid target) => R9Calc.OpPostAsync(c, $"{Documents}/{doc}/links", new { targetKind = kind, targetId = target });

    public static Task<HttpResponseMessage> PinAsync(ApiClient c, Guid wo, Guid doc) => R9Calc.OpPostAsync(c, $"{ApiV1}/work-orders/{wo}/documents", new { documentId = doc });

    public static async Task<JsonObject> PinViewAsync(ApiClient c, Guid wo, Guid doc)
    {
        var items = await R9Calc.ListAsync(c, $"{ApiV1}/work-orders/{wo}/documents");
        return items.SingleOrDefault(i => R9Calc.G(i, "documentId") == doc) ?? throw new InvalidOperationException($"the pin of {doc} on {wo}");
    }

    /// <summary>True when an answer lists <paramref name="doc"/> (documents of an asset or a location).</summary>
    public static async Task<bool> ListsDocAsync(ApiClient c, string path, Guid doc)
    {
        var res = await c.GetAsync(path);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: {(int)res.StatusCode} {body}");
        return body.Contains(doc.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public static MultipartFormDataContent RegisterForm(string title, Guid type, Guid? site, Guid? owner, int interval, string due) =>
        R5Records.Form("plan.pdf", "application/pdf", R5Records.Pdf("plan " + Hex(6)), new Dictionary<string, string?>
        {
            ["title"] = title, ["documentTypeValueId"] = type.ToString(), ["siteId"] = site?.ToString(), ["ownerUserId"] = owner?.ToString(),
            ["reviewIntervalMonths"] = interval.ToString(CultureInfo.InvariantCulture), ["reviewDueOn"] = due,
        });

    public static Task<HttpResponseMessage> RegisterAsync(ApiClient c, MultipartFormDataContent form) => c.PostAsync(Controlled, form);

    // ------------------------------------------------------------------------------------------- holds (T8)

    /// <summary>T8: the holds fixture pack (clearance rules on the core record type "hold") registered and switched on for the organization.</summary>
    public static async Task HoldsPackAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        Assert.True(await R3Sig.ExtraPackAsync(fx, HoldsPack, HoldsManifest), "the holds fixture pack content is accepted (status_clearance_rules on the record type hold, M099 seed)");
        await R9Calc.OkAsync(await R3Sig.SwitchPackAsync(x.AdminA, HoldsPack, "on"), "switch test_pack_holds on");
    }

    public static Dictionary<string, object?> HoldBody(string kind, Guid target, Guid reason, string note, string source = "manual", bool downtime = false, string? expectedEnd = null) => new()
    {
        ["targetKind"] = kind, ["targetId"] = target, ["reasonValueId"] = reason, ["reasonNote"] = note, ["source"] = source, ["sourceRefId"] = null,
        ["expectedEndOn"] = expectedEnd, ["countsAsDowntime"] = downtime,
    };

    public static Task<HttpResponseMessage> PlaceAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Holds, body, op);

    public static async Task<Guid> HoldAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.Id(await R9Calc.OkAsync(await PlaceAsync(c, body), "place a hold"));

    public static async Task<JsonObject> GetHoldAsync(ApiClient c, Guid hold) => await R9Calc.OkAsync(await c.GetAsync($"{Holds}/{hold}"), "GET hold");

    public static Task<HttpResponseMessage> RestoreAsync(ApiClient c, Guid hold) => R9Calc.OpPostAsync(c, $"{Holds}/{hold}/restore", new { });

    public static Task<HttpResponseMessage> ClearAsync(ApiClient c, Guid hold, Guid? certification = null, string? overrideReason = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Holds}/{hold}/clear", new { certificationId = certification, overrideReason }, op);

    public static Task<string> HoldStateAsync(TestDatabase fx, Guid org, Guid hold) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.hold WHERE id = @h", ("h", hold)));

    public static Task<long> StatusEventsAsync(TestDatabase fx, Guid org, Guid asset) => fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));

    /// <summary>The ids of the holds an answer carries in <paramref name="key"/> (holds or childHolds).</summary>
    public static Guid[] HoldIds(JsonNode? view, string key = "holds") => (view?[key] as JsonArray)?.OfType<JsonObject>().Select(R9Calc.Id).ToArray() ?? [];

    public static async Task<string> ShortCodeAsync(ApiClient c, Guid asset) => (string)(await R4Assets.DetailAsync(c, asset))["shortCode"]!;

    public static Task<HttpResponseMessage> ScanAsync(ApiClient c, string code) => c.GetAsync($"{ApiV1}/scan/resolve?code={Uri.EscapeDataString(code)}");

    /// <summary>An asset status change through the existing route; the raw answer.</summary>
    public static async Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid asset, Dictionary<string, object?> body)
    {
        body["rowVersion"] = await R4Assets.RowVersionAsync(c, asset);
        return await c.PostAsync($"{ApiV1}/assets/{asset}/status", body);
    }

    /// <summary>An asset in a NEW location under <paramref name="parent"/> (a site or a location) created by the administrator.</summary>
    public static async Task<Guid> AssetInAsync(TestDatabase fx, R9Calc.Ctx x, Guid location, string name, string tag)
    {
        var cls = await fx.ClassAsync(x.Org, "Fleet " + Hex(4));
        return await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, location, name, tag + "-" + Hex(4).ToUpperInvariant()));
    }

    // ------------------------------------------------------------------------------------------- misc

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    /// <summary>Audit rows of <paramref name="action"/> whose entity or new value names <paramref name="id"/>.</summary>
    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' -> ' || coalesce(new_value::text, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event
            WHERE action = @a AND (entity_id = @i OR new_value::text LIKE '%' || @t || '%')
            """, ("a", action), ("i", id), ("t", id.ToString())));

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what) => await Inv.NotFoundBodyAsync(res, what);

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
