using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4 QA helpers (Pack B2 Healthcare facilities, round R4: HCF-34, HCF-35, HCF-37 to HCF-42; Functional Spec Healthcare R4 sections 2 to
/// 8; Addendum HR22 to HR28; Gate 3 forks F1501 (SA-3: the plan checklist type is hcf_plan_check, RC3 wins over the spec's hcf_plan_checklist),
/// F1512 (RC14a: no trigger-less draft PM, the starter is a read-only line), F1515 (SA-12: external accounts always need a factor, no M310
/// column), F1516 (SA-13: progress jsonb on background_job_record), F1523, F1524), written red first before the round exists: every new route
/// is JSON over HTTP, every new column is read through to_jsonb(row), every new service is found by name, so the classes compile against R3
/// (2f1d63e7). Synthetic data only, English, USD, no patient data. Reuses HR1 (worlds, the shipped content, assets, documents, pack records),
/// HR2 (non-person invocation, refusal rows), R12Proc (the document-kind procedure route), R3Sig (slot signing), R4P (people, external
/// accounts), R2Pack (retention proposals, holds), R7 (export queue), Run6.R4Fix (ZIP).
/// CONTRACT (the Developer builds to these; a difference is raised at Gate 4, never silently changed):
/// L1. Content 1.0.3 of healthcare/healthcare.pack.json (F1502). document_kinds item hcf_fire_control_plan (controlled, approval_required,
///     regulated true, signature_level simple, form attached) whose header record type is the same code hcf_fire_control_plan with layout fields
///     author (user_ref), approver (user_ref), effective_date (date), reason_for_change (text), sites_covered (text: the site names the plan
///     covers), review_date (date). Record types hcf_plan_check, hcf_agency_inspection, hcf_agency_finding: regulated true, purge false,
///     retention.require_source true (record type key "retention": {"require_source": true}, or the flat key "retention.require_source": true).
///     NO retention_policies item names any hcf type. Role template hcf_auditor holds view verbs only.
/// L2. Plan: POST /procedures {title, identifier, kind hcf_fire_control_plan, form attached, siteId} as multipart with the file part "file" (the
///     R12 P1 route; the kind decides the header type); revisions POST /procedures/{doc}/revisions {revisionNote}; approval POST
///     /documents/{doc}/revisions/{n}/approve {meaning, password, credential} (the R12 P3 signing ceremony; the uploader is 409
///     document_approver_must_differ; a second approval 409 document_revision_already_approved or revision_not_pending). The revision's
///     effective date is the header's effective_date when it is later than the approval date. GET /procedures/{doc}?on=yyyy-MM-dd answers
///     currentRevisionNo for that date (revision n stays current until the next one's effective date).
/// L3. Plan checklist: POST /pack-records {recordTypeCode hcf_plan_check, siteId, title, fields{plan_document_id, plan_revision_no,
///     addressed_in_section_reporting, _extinguishing, _protection, _evacuation, _cooperation, reviewer, reviewed_on}}; slot 1 signed through
///     POST /pack-records/{id}/signatures (R3Sig) seals it (closing status). A missing element is 422 required_fields_missing naming the field.
///     The layout banner (layout key banner, or a field of kind text with the words) reads "Checklist of topics only".
/// L4. Agency inspection: POST /pack-records hcf_agency_inspection fields{authority, requirement_label, inspection_date, inspector,
///     certificate_number, valid_through, certificate_file (document_ref), licensee_frequency_source}; filing is POST /pack-records/{id}/status
///     {toStatus filed} (closing; licensee_frequency_source is required at filing: 422 required_fields_missing naming it). A certificate
///     replacement on a filed record is POST /pack-records/{id}/addenda {fieldCode certificate_file, newValue <document id>, reason} (the reason is
///     the replacement reason; the original value stays in fields). A document id of another organization is 422 naming certificate_file.
/// L5. Agency finding: hcf_agency_finding fields{agency_words, licensee_due_date, closing_note}; links: POST /pack-records/{id}/links {linkKind
///     work_order, targetId} and {linkKind pack_record, targetId parent, role agency_record}. The closing note is saved by PATCH /pack-records/{id}
///     before the close. Close is POST /pack-records/{id}/status {toStatus closed}: when the linked order has no closeout (status alone is not
///     enough) or the note is outside 10..2000 characters, 422 close_precondition_failed with "precondition" naming linked_order_closed_with_closeout
///     or closing_note, the record stays open, ONE records.packrecord.close_refused row (own unit), nothing else written.
/// L6. Retention: POST /records/proposals with a blank sourceCitation for an hcf type is 422 errors.sourceCitation "Type the source of this
///     period." for every basis (other types keep the regulation-only rule).
/// L7. Packet: POST /exports {kind record_packet, entityType site_file, entityId <site id>, from, to, formats [readable, electronic], cover true}
///     with X-Client-Operation-Id answers 200 or 202 {id}; GET /exports/{id} adds sectionsDone and sectionsTotal (from
///     background_job_record.progress, M263); the ZIP carries the section codes in the spec's fixed order (ending audit_trail), cover.json with the
///     fourth status overdue (counts.overdue), and the title "Site file: ... records on file". records.export at the site is required (403
///     otherwise, reports.export not needed); a foreign, unknown or out-of-scope site is the unknown-id 404 with one body; over the size cap 422
///     packet_too_large plus one reporting.packet.refused row; one reporting.packet.created per operation id.
/// L8. Auditor: GET /external-accounts/{id}/access-log (users.administer) answers {items[{recordType, recordId, at, kind}]} and writes ONE
///     identity.externalaccount.accesslog.read row; a foreign or unknown account id is the unknown-id 404.
/// L9. Non-persons (HR28): rule, import_batch, sync, ai, system and an API key are 403 regulated_action_person_only with exactly ONE
///     records.regulatedaction.refused row on every R4 regulated act (sign, close or file, addendum, plan approval).
/// </summary>
public static class HR4
{
    // ------------------------------------------------------------------------------------------- content (L1)

    public const string ContentVersionR4 = "1.0.3";
    public const string PlanKind = "hcf_fire_control_plan";
    public const string PlanCheck = "hcf_plan_check";
    public const string AgencyInspection = "hcf_agency_inspection";
    public const string AgencyFinding = "hcf_agency_finding";
    public const string AuditorTemplate = "hcf_auditor";
    public const string SiteFile = "site_file";
    public const string Banner = "Checklist of topics only";
    public const string StarterAuthority = "State or local fire control agency";

    public static readonly string[] Elements =
    [
        "addressed_in_section_reporting", "addressed_in_section_extinguishing", "addressed_in_section_protection", "addressed_in_section_evacuation",
        "addressed_in_section_cooperation",
    ];

    public static readonly string[] Sections =
    [
        "plan", "plan_checklists", "agency_inspections", "agency_findings", "impairments", "life_safety_tests", "door_rounds", "door_exceptions",
        "editions_and_waivers", "outside_party_reports", "retention", "holds_and_flags", "audit_trail",
    ];

    public static readonly string[] R4Types = [PlanCheck, AgencyInspection, AgencyFinding];

    // ------------------------------------------------------------------------------------------- routes

    public const string Procedures = HR1.V1 + "/procedures";
    public const string Documents = HR1.V1 + "/documents";
    public const string Exports = HR1.V1 + "/exports";
    public const string External = HR1.V1 + "/external-accounts";
    public const string Proposals = HR1.V1 + "/records/proposals";
    public const string Holds = HR1.V1 + "/records/holds";
    public const string Stamps = HR1.V1 + "/records/stamps";

    // ------------------------------------------------------------------------------------------- events and codes

    public const string CloseRefused = "records.packrecord.close_refused";
    public const string PacketCreated = "reporting.packet.created";
    public const string PacketRefused = "reporting.packet.refused";
    public const string AccessLogRead = "identity.externalaccount.accesslog.read";
    public const string Viewed = "records.packrecord.viewed";
    public const string PreconditionFailed = "close_precondition_failed";
    public const string TooLarge = "packet_too_large";
    public const string RequiredMissing = "required_fields_missing";
    public const string ApproverMustDiffer = "document_approver_must_differ";
    public const string SourceText = "Type the source of this period.";

    // ------------------------------------------------------------------------------------------- the world

    /// <summary>
    /// The R4 world: W (the shipped pack on at Plant 1 = Main Hospital, also at Plant 2 = North Annex), Hannah Pruitt (all R4 verbs at Main
    /// Hospital), Dana Whitfield (author and reviewer at Main Hospital), Omar Haddad (the same verbs at North Annex only).
    /// </summary>
    public sealed record R4W(W W, R2Pack.Person Hannah, R2Pack.Person Dana, R2Pack.Person Omar)
    {
        public Guid Org => W.Org;

        public Guid Main => W.Plant1;

        public Guid Annex => W.Plant2;

        public ApiClient Admin => W.Dana;
    }

    public static readonly string[] StaffVerbs =
    [
        "documents.view", "documents.create", "documents.edit", "documents.approve", "pack_records.view", "pack_records.create", "pack_records.edit",
        "pack_records.sign", "records.view", "records.export", "assets.view", "work_orders.view", "work_orders.edit", "reports.view", "healthcare.view",
    ];

    public static async Task<R4W> R4WorldAsync(TestDatabase fx, string key, DateTimeOffset? at = null)
    {
        var w = await WorldAsync(fx, "r4" + key, at ?? At(11, 2, 9), alsoPlant2: true);
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.Plant1], StaffVerbs);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaW", [w.Plant1], StaffVerbs);
        var omar = await R4P.PersonAsync(fx, w.X, "Omar", [w.Plant2], StaffVerbs);
        return new R4W(w, hannah, dana, omar);
    }

    /// <summary>A Bravo R4 world (cross-organization caller); Now is kept.</summary>
    public static async Task<R4W> BravoR4Async(TestDatabase fx, string key)
    {
        var keep = Now;
        var b = await R4WorldAsync(fx, "b" + key, keep);
        Now = keep;
        return b;
    }

    public static Guid ActorIdFor(ActorKind kind, R2Pack.Person p) => kind == ActorKind.User ? p.Id : Guid.CreateVersion7();

    public static IEnumerable<object[]> ServiceNonPersons() => HR2.NonPersons().Where(p => (ActorKind)p[0] != ActorKind.ServiceAccount);

    // ------------------------------------------------------------------------------------------- the fire control plan (L2)

    public sealed record Plan(Guid Doc, Guid Header);

    public static async Task<HttpResponseMessage> CreatePlanAsync(ApiClient c, Guid site, string identifier, string? op = null)
    {
        var form = R5Records.Form("fire-control-plan.pdf", "application/pdf", R5Records.Pdf(identifier + " fire control plan (synthetic) " + Hex(6)), new Dictionary<string, string?>
        {
            ["title"] = identifier + " fire control plan", ["identifier"] = identifier, ["kind"] = PlanKind, ["form"] = "attached", ["siteId"] = site.ToString(),
        });
        return await c.SendAsync(HttpMethod.Post, Procedures, form, true, ApiClient.Op(op ?? Guid.NewGuid().ToString(), R9Calc.OpHeader));
    }

    public static async Task<Plan> PlanAsync(ApiClient c, Guid site, string identifier = "FCP-MAIN")
    {
        var made = await R12Rec.CreatedAsync(await CreatePlanAsync(c, site, identifier + "-" + Hex(4).ToUpperInvariant()), "register the fire control plan");
        var doc = R9Calc.Id(made);
        return new Plan(doc, R9Calc.G(made, "headerRecordId") ?? await R12Proc.HeaderAsync(c, doc, 1));
    }

    public static Dictionary<string, object?> PlanHeader(Guid author, Guid approver, string effective, string? reason, string sites = "Main Hospital", string? review = null) => new()
    {
        ["author"] = author.ToString(), ["approver"] = approver.ToString(), ["effective_date"] = effective, ["reason_for_change"] = reason, ["sites_covered"] = sites,
        ["review_date"] = review ?? Dy(2, 1, 1),
    };

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid record, Dictionary<string, object?> fields) => R12Proc.PatchHeaderAsync(c, record, fields);

    public static Task<HttpResponseMessage> ApprovePlanAsync(TestDatabase fx, ApiClient c, Guid doc, int n, string? op = null) => R12Proc.ApproveAsync(fx, c, doc, n, op: op);

    public static async Task<(int No, Guid Header)> NewRevisionAsync(ApiClient c, Guid doc, string note = "Added north annex")
    {
        var made = await R12Rec.CreatedAsync(await R12Proc.NewRevisionAsync(c, doc, note), "draft the next plan revision");
        var no = (int?)made["revisionNo"] ?? R12Proc.Revisions(await R12Proc.ProcAsync(c, doc)).Max(r => (int)r["revisionNo"]!);
        return (no, R9Calc.G(made, "headerRecordId") ?? await R12Proc.HeaderAsync(c, doc, no));
    }

    public static async Task<int?> CurrentOnAsync(ApiClient c, Guid doc, string on)
    {
        var view = await R9Calc.OkAsync(await c.GetAsync($"{Procedures}/{doc}?on={on}"), $"GET the plan on {on}");
        return (int?)view["currentRevisionNo"];
    }

    // ------------------------------------------------------------------------------------------- pack records (L3, L4, L5)

    public static Dictionary<string, object?> CheckFields(Guid plan, int revision, Guid reviewer, string? evacuation = "Section 5.1") => new()
    {
        ["plan_document_id"] = plan.ToString(), ["plan_revision_no"] = revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["addressed_in_section_reporting"] = "Section 3.2", ["addressed_in_section_extinguishing"] = "Section 4.1", ["addressed_in_section_protection"] = "Section 4.4",
        ["addressed_in_section_evacuation"] = evacuation, ["addressed_in_section_cooperation"] = "Section 6.3", ["reviewer"] = reviewer.ToString(), ["reviewed_on"] = Dy(11, 28),
    };

    public static Dictionary<string, object?> AgencyFields(Guid? certificate, string? source = "Facility policy FP-12 (typed)", string number = "AGY-2026-0113") => new()
    {
        ["authority"] = "State Fire Marshal's Office, Region 4", ["requirement_label"] = "Evidence of agency inspection and approval", ["inspection_date"] = Dy(10, 12),
        ["inspector"] = "Inspector R. Vale (synthetic)", ["certificate_number"] = number, ["valid_through"] = Dy(10, 31, 1), ["certificate_file"] = certificate?.ToString(),
        ["licensee_frequency_source"] = source,
    };

    public static Dictionary<string, object?> FindingFields(string due = "", string? note = null) => new()
    {
        ["agency_words"] = "Exit sign light out, third floor east", ["licensee_due_date"] = due.Length == 0 ? Dy(12, 5) : due, ["closing_note"] = note,
    };

    public static async Task<Guid> RecordOkAsync(ApiClient c, string type, Guid site, string title, Dictionary<string, object?> fields) =>
        await RecordAsync(c, Body(type, site, title, fields), "create " + type + " " + title);

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid record, string to, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/status", new Dictionary<string, object?> { ["toStatus"] = to, ["reason"] = "Status change (QA R4)" }, op);

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, Guid record, string field, string? value, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/addenda", new Dictionary<string, object?> { ["fieldCode"] = field, ["newValue"] = value, ["reason"] = reason }, op);

    /// <summary>A filed agency inspection at Main Hospital by Hannah with the certificate document <paramref name="certificate"/>.</summary>
    public static async Task<Guid> FiledAgencyAsync(TestDatabase fx, R4W r, Guid certificate)
    {
        var id = await RecordOkAsync(r.Hannah.Client, AgencyInspection, r.Main, "Agency inspection AGY-2026-0113", AgencyFields(certificate));
        await R9Calc.OkAsync(await StatusAsync(r.Hannah.Client, id, "filed"), "Hannah files the agency record");
        return id;
    }

    public static Task<Guid> CertificateAsync(TestDatabase fx, W w, string title = "Agency certificate scan") => DocumentAsync(fx, w, title + " " + Hex(4));

    public static Task<string> StatusOfAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.pack_record WHERE id = @r", ("r", record)));

    public static async Task<JsonObject> FieldsOfAsync(TestDatabase fx, Guid org, Guid record) =>
        (JsonNode.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT fields::text FROM app.pack_record WHERE id = @r", ("r", record)))) as JsonObject)!;

    /// <summary>
    /// The records.packaddendum.added rows of <paramref name="record"/>. QA alignment (R4 review, disclosed): the built row's entity is the ADDENDUM
    /// (PackRecordService, entity type addendum, Run 9 behaviour), so the rows are counted by the payload naming the record id, not by entity_id.
    /// </summary>
    public static Task<long> AddendumAuditsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')", ("a", AddendumAdded), ("r", record), ("t", record.ToString()));

    public static Task<long> AddendaAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_addendum a WHERE to_jsonb(a)->>'pack_record_id' = @r", ("r", record.ToString()));

    /// <summary>A started corrective work order at Main Hospital (Hannah's world administrator), for the finding's link.</summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, R4W r, string title = "WO-4412 exit sign lamp")
    {
        var room = await RoomAsync(fx, r.W, "Third floor east");
        var asset = await R2Pack.AssetAsync(fx, r.W.X, r.Main, "Exit sign 3E " + Hex(3), "EX" + Hex(4).ToUpperInvariant());
        var body = new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = title + " " + Hex(3), ["description"] = "Synthetic QA order (Run 13b R4)",
            ["typeId"] = await fx.ListValueAsync(r.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(r.Org, "Work order priority", "routine"),
            ["locationId"] = room, ["assetIds"] = new[] { asset }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
            ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        };
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(r.Admin, HR2.WorkOrders, body), "create the follow-up order"));
        await R9Calc.OkAsync(await HR2.StartOrderAsync(r.Admin, wo), "start the order");
        return wo;
    }

    /// <summary>The order completed through its closeout (POST /closeout, R6aQa) and moved to closed by set-up SQL (the close transition's rules are not under test).</summary>
    public static async Task CloseWithCloseoutAsync(TestDatabase fx, R4W r, Guid wo)
    {
        var done = await Run3.R6aQa.CompleteViaCloseoutAsync(r.Admin, wo);
        Assert.True(done.IsSuccessStatusCode, $"the order completes through its closeout: {(int)done.StatusCode} {await done.Content.ReadAsStringAsync()}");
        await Run3.R5bQa.CloseInDbAsync(fx, r.Org, wo);
    }

    /// <summary>An open finding at Main Hospital linked to <paramref name="wo"/> and to the agency record <paramref name="parent"/> (when given).</summary>
    public static async Task<Guid> FindingAsync(R4W r, Guid wo, Guid? parent = null, ApiClient? c = null)
    {
        var by = c ?? r.Hannah.Client;
        var id = await RecordOkAsync(by, AgencyFinding, r.Main, "F-1 exit sign", FindingFields());
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(by, id, "work_order", wo), "link the finding to its order");
        if (parent is { } p) await R12Rec.CreatedAsync(await R12Rec.LinkAsync(by, id, "pack_record", p, role: "agency_record"), "link the finding to its agency record");
        return id;
    }

    public static Task<HttpResponseMessage> NoteAsync(ApiClient c, Guid finding, string? note) => PatchAsync(c, finding, new() { ["closing_note"] = note });

    // ------------------------------------------------------------------------------------------- packet (L7)

    public static Dictionary<string, object?> PacketBody(Guid site, string from, string to) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = SiteFile, ["packetKind"] = SiteFile, ["entityId"] = site, ["from"] = from, ["to"] = to,
        ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null, ["cover"] = true,
    };

    public static Task<HttpResponseMessage> PacketAsync(ApiClient c, Guid site, string? from = null, string? to = null, string? op = null) =>
        R9Calc.OpPostAsync(c, Exports, PacketBody(site, from ?? RealDay(-400), to ?? Dy(11, 27)), op);

    // QA self-correction (Gate 4, the packet builder's finding; disclosed): records made through the API carry created_at from the DATABASE clock
    // (the real date) and no occurred_at, while the scenario clock runs a year ahead; the default packet range therefore starts a year before the real
    // date and ends on the scenario 11-27, so it covers both clocks (before this, the HCF-40 and CSE packet tests read no record rows at all)

    public sealed record Pk(Guid Id, TimeSpan Elapsed, JsonObject Job, Dictionary<string, byte[]>? Zip)
    {
        public string All => Zip is null ? string.Empty : string.Join("\n", Zip.Select(z => Encoding.UTF8.GetString(z.Value)));

        public string Readable => Zip is null ? string.Empty : string.Join("\n", Zip.Where(z => z.Key.EndsWith(".html", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)));

        public string Electronic => Zip is null ? string.Empty
            : string.Join("\n", Zip.Where(z => z.Key.EndsWith(".json", StringComparison.Ordinal) || z.Key.EndsWith(".csv", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)));

        public JsonObject? Cover => Zip is { } z && z.FirstOrDefault(e => e.Key.EndsWith("cover.json", StringComparison.Ordinal)) is { Value: { } b } ? JsonNode.Parse(b) as JsonObject : null;
    }

    public static async Task<Pk> PacketZipAsync(Guid org, ApiClient c, Guid site, string? from = null, string? to = null, string? op = null)
    {
        var watch = Stopwatch.StartNew();
        var res = await PacketAsync(c, site, from, to, op);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"the site packet request: 200 or 202, got {(int)res.StatusCode}: {text}");
        var id = R9Calc.Id(JsonNode.Parse(text));
        JsonObject job = [];
        for (var i = 0; i < 10; i++)
        {
            await R7.RunQueueAsync(org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{Exports}/{id}"), "GET the site packet job");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        watch.Stop();
        if (!Run6.R4Fix.IsReady(job)) return new Pk(id, watch.Elapsed, job, null);
        var file = await c.GetAsync($"{Exports}/{id}/file");
        Assert.True(file.StatusCode == HttpStatusCode.OK, $"the site packet file: 200, got {(int)file.StatusCode}");
        return new Pk(id, watch.Elapsed, job, await Run6.R4Fix.UnzipAsync(await file.Content.ReadAsByteArrayAsync()));
    }

    public static Pk Ready(Pk p)
    {
        Assert.True(p.Zip is not null, "the site packet is ready: " + p.Job.ToJsonString());
        return p;
    }

    /// <summary>The section codes the ZIP names, in the order they first appear in the electronic text (or the entry names).</summary>
    public static List<string> SectionsIn(Pk p)
    {
        var text = p.Electronic + "\n" + string.Join("\n", p.Zip is null ? new List<string>() : p.Zip.Keys.ToList());
        return [.. Sections.Select(s => (s, i: IndexOfCode(text, s))).Where(x => x.i >= 0).OrderBy(x => x.i).Select(x => x.s)];
    }

    private static int IndexOfCode(string text, string code)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, $"(\"|/){System.Text.RegularExpressions.Regex.Escape(code)}(\"|\\.json|\\.csv|/)");
        return m.Success ? m.Index : -1;
    }

    public static JsonObject[] CoverItems(Pk p) => R9Calc.Items(p.Cover?["items"]);

    public static Task<long> PacketJobsAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet' AND related_id = @e", ("e", site));

    public static Task<R2Pack.Person> ExporterAsync(TestDatabase fx, R4W r, string who, Guid[] sites, bool export = true) =>
        R4P.PersonAsync(fx, r.W.X, who, sites,
            [.. new[] { "assets.view", "pack_records.view", "records.view", "documents.view", "work_orders.view", "healthcare.view" }, .. export ? new[] { "records.export" } : []]);

    // ------------------------------------------------------------------------------------------- auditor (L8)

    public static Task<Guid> ViewRoleAsync(R9Calc.Ctx x) => R3Sig.RoleAsync(x, "view");

    public static Task<(Guid Account, R2Pack.Person P)> AuditorAsync(TestDatabase fx, R4W r, string who = "LeePark", string? expires = null) =>
        AuditorWithRoleAsync(fx, r, who, expires);

    private static async Task<(Guid Account, R2Pack.Person P)> AuditorWithRoleAsync(TestDatabase fx, R4W r, string who, string? expires) =>
        await R4P.ExternalPersonAsync(fx, r.W.X, who, await ViewRoleAsync(r.W.X), [r.Main], R4Types, RealDay(-400), RealDay(1), expires ?? Dy(12, 4));

    /// <summary>
    /// QA alignment (R4 review, disclosed; test-side): the external_read record date range is compared with pack_record.created_at, which is the
    /// DATABASE clock (PackRecordService.cs:1512 and :1537-1543), while the scenario clock R9Clk.Now runs a year ahead; the range is therefore taken
    /// around the real UTC date (the R4ExternalAccountTests precedent, 2026-01-01..2026-11-30), never the scenario year.
    /// </summary>
    public static string RealDay(int offsetDays) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(offsetDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static Task<HttpResponseMessage> AccessLogAsync(ApiClient c, Guid account) => c.GetAsync($"{External}/{account}/access-log");

    // ------------------------------------------------------------------------------------------- misc

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static bool NamesError(string body, string field) =>
        (JsonNode.Parse(body)?["errors"] as JsonObject)?.Any(p => string.Equals(p.Key, field, StringComparison.OrdinalIgnoreCase)) == true
        || body.Contains(field, StringComparison.Ordinal);

    public static Task<long> AlphaWritesAsync(TestDatabase fx, Guid org, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action <> 'security.access_denied'", ("s", seq));
}
