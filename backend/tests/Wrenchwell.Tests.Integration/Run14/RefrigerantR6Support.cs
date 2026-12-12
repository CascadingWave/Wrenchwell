using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6 QA helpers (QA H27; Pack C round R6: REF-59 to REF-66; Functional Spec Refrigerant R6 sections 2 to 10; Addendum RR22 to RR24;
/// rulings F1398/F1402 a regulated date moves only by a person's act, F1352 jobs open tasks and never write on a regulated record, F1410/F1418/
/// F1426/F1451 no role widening, F1412 entry fields only under masked fields, F1417 retention anchors only move later, F1430 (= F1105) a person
/// via a refused source meets visibility first (404) and a non-person the guard first (403), F1444 the slot sign route needs the sign verb,
/// F1445 a regulated sealed record keeps record_sealed_regulated, F1344 tiles are refrigerant.* so the R6 tile is refrigerant.cert_warnings,
/// F1340 the appliance packet needs the core verbs AND refrigerant.export, F1317 the stamp columns are R1's M226). Written red first against
/// 3b3475a2 (the R5 close): every new route is JSON over HTTP, every new column is read through to_jsonb(row)->>'name' (a missing column reads
/// null, never a 42703), every new type is found by name, so the classes compile before the round exists. Synthetic data only.
/// QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// Z1. Time: R14.Date(month, day, yearOffset) of scenario year Y: the entries' "2027" is Y, "2026" Y - 1, "2025" Y - 2, "2024" Y - 3, "2028" Y + 1.
///     Now (America/Chicago) through the R9Clk mutable clock; recorded_at is the DATABASE clock (spec 2.2), so "recordedAt after effectiveOn" is
///     asserted on dates, never on the mutable clock.
/// Z2. Qualification types (spec 8): provisioned at switch-on BY NAME (Refrigerant technician Type I, Type II, Type III, Universal, Apprentice
///     (supervised)); found in app.qualification_type by lower(btrim(name)); person_only read through to_jsonb(row)->>'person_only'.
/// Z3. Status history (spec 2.2, M246+ by H26, the spec's M270 to M273 superseded): app.qualification_status_history (qualification_id,
///     user_id, qualification_type_id, change_kind, status, certificate_number, issuer, issued_on, expires_on, effective_on, reason, recorded_at,
///     recorded_by, seq); app.qualification.status admits 'suspended'; app.qualification_type.person_only.
/// Z4. Routes (spec 6): POST /qualifications/{id}/suspend and /reinstate {effectiveOn, reason} with X-Client-Operation-Id (replay answers the
///     first body); GET /qualifications/{id}/status-history (rows {changeKind, status, certificateNumber, issuer, effectiveOn, recordedAt,
///     recordedBy, reason}, oldest first, or {items}); GET /users/{id}/certification-as-at?on=&amp;siteId= (the stamp JSON object); existing
///     POST /users/{id}/qualifications, PUT /qualifications/{id}, POST /qualifications/{id}/revoke and /end; GET /work-orders/{id}/assignment-check
///     ?userId= and POST /work-orders/{id}/assignments {userIds, acknowledgeWarnings, reason}; GET /pack-records/people?siteId=&amp;recordType= and
///     GET /users (each person row gains certification {state, types[]}, never a number).
/// Z5. The stamp (spec 2.6): ONE stamper for pack records and the pack-own transaction table. Pack records carry it in header fields
///     performer (user_ref), performer_cert (kind stamp: the canonical JSON object or its text), supervisor (user_ref), supervisor_cert; the
///     transaction row in the M226 columns performer_user_id, performer_cert, supervisor_user_id, supervisor_cert, stamp_flags. The post body of
///     POST /refrigerant/transactions gains supervisorUserId (additive; performedByUserId is the performer as built). The stamp JSON keys are
///     the spec's {v, as_of, basis, role, performer {user_id, name, certs [{type, number, issuer, status, effective_on, expires_on}]},
///     supervisor, flags, stamped_at}; flags are also the stamp_flags column (pack-own) or the stamp's flags (pack records). Save answers carry
///     stampWarnings [{code, message, userId}] (top level or under transaction).
/// Z6. Requirements (spec 8): the shipped qualification_requirements rows (subject work_order_template, any_of_group ref_any_certification,
///     check_at assignment) are provisioned at switch-on; the assignment check answers warnings [{code, message, ...}] (or items/codes) with the
///     group codes qualification_group_missing|suspended|expired|revoked.
/// Z7. Retention (spec 3): slot stamps in rules.retention_anchor_stamp (record_id = the asset id for the app.asset target; clock_slot,
///     anchor_event, anchor_date) and the end in rules.retention_stamp.retain_until; the pass is POST /records/eligibility/run; the anchor event
///     text names asset.attribute:source_retire_date.
/// Z8. Packet (spec 4.5, 8.1): POST /exports {kind record_packet, entityType appliance, packetKind appliance, entityId appliance, formats
///     [readable, electronic]}; the ZIP carries index.html (readable) and one JSON per section or a manifest naming the 16 section codes; F1340
///     rights: records.export, assets.view and refrigerant.export at the appliance's site.
/// Z9. Content: pack and content version 1.0.5 (R5 shipped 1.0.4; one bump per round).
/// </summary>
public static class R14R6
{
    public const string ContentVersionR6 = "1.0.6"; // Run 14 R7 (H32, disclosed): the cumulative shipped file is 1.0.6 from R7 (RC1)

    // ------------------------------------------------------------------------------------------- routes (Z4)

    public const string Quals = R4P.Quals;
    public const string Users = R14.V1 + "/users";
    public const string People = R2Pack.PackRecords + "/people";

    public static string QualPath(Guid q) => $"{Quals}/{q}";

    public static string SuspendPath(Guid q) => $"{Quals}/{q}/suspend";

    public static string ReinstatePath(Guid q) => $"{Quals}/{q}/reinstate";

    public static string StatusHistoryPath(Guid q) => $"{Quals}/{q}/status-history";

    public static string RevokePath(Guid q) => $"{Quals}/{q}/revoke";

    public static string AsAtPath(Guid user, DateOnly on, Guid site) => $"{Users}/{user}/certification-as-at?on={Ds(on)}&siteId={site}";

    public static string CheckPath(Guid wo, Guid user) => $"{R14.V1}/work-orders/{wo}/assignment-check?userId={user}";

    public static string AssignPath(Guid wo) => $"{R14.V1}/work-orders/{wo}/assignments";

    // ------------------------------------------------------------------------------------------- content (spec 8)

    public const string TypeI = "Refrigerant technician Type I";
    public const string TypeII = "Refrigerant technician Type II";
    public const string TypeIII = "Refrigerant technician Type III";
    public const string Universal = "Refrigerant technician Universal";
    public const string Apprentice = "Apprentice (supervised)";
    public static readonly string[] FiveTypes = [TypeI, TypeII, TypeIII, Universal, Apprentice];
    public const string AnyGroup = "ref_any_certification";
    public static readonly string[] LeakTemplates = ["ref_leak_inspection", "ref_initial_test", "ref_followup_test", "ref_leak_repair"];
    public const string PressureFamily = "ref_pressure_class";
    public const string AssignmentSource = "pack_assignment_warnings";
    public const string AssignmentReport = "ref_assignment_warnings";
    public const string CertTile = "refrigerant.cert_warnings"; // F1344 (the spec's ref_cert_warnings is superseded)
    public const string ApplianceKind = "appliance";
    public const string ExportVerb = "refrigerant.export"; // F1340

    public static readonly string[] Sections =
    [
        "appliance", "revisions", "transactions", "rate_results", "restatements", "clocks", "extensions_submissions", "leaks_tests", "inspections", "plans", "ald_records",
        "certification_stamps", "retirement_disposal", "retention", "holds_and_flags", "audit_trail",
    ];

    // ------------------------------------------------------------------------------------------- events (spec 7)

    public const string Suspended = "identity.qualification.suspended";
    public const string Reinstated = "identity.qualification.reinstated";
    public const string QualRefused = "identity.qualification.refused";
    public const string Restamped = "records.performerstamp.restamped";
    public static readonly string[] R6Events = [Suspended, Reinstated, QualRefused, Restamped];
    public const string QualAdded = "qualification.added";
    public const string QualUpdated = "qualification.updated";
    public const string QualRevoked = "qualification.revoked";
    public const string WarningOverridden = "qualification.warning_overridden";
    public const string Anchored = "records.retentionstamp.anchored";
    public const string PacketCreated = "reporting.packet.created";
    public const string PacketViewed = "records.packrecord.viewed";

    // ------------------------------------------------------------------------------------------- codes (spec 4, 5, 6)

    public const string StatusConflict = "qualification_status_conflict";
    public const string EndedOutOfRange = "ended_on_out_of_range";
    public const string StampDerived = "stamp_derived";
    public const string GroupMissing = "qualification_group_missing";
    public const string GroupSuspended = "qualification_group_suspended";
    public const string GroupExpired = "qualification_group_expired";
    public const string GroupRevoked = "qualification_group_revoked";
    public const string FamilyConflict = "flag_family_conflict";
    public const string BelowFloor = "period_below_floor";
    public const string UseAddendumRec = "record_closed_use_addendum";
    public const string SealedRegulated = "record_sealed_regulated"; // F1445
    public const string UseAddendumWo = "use_addendum";

    // stamp flags (spec 2.6)
    public const string NoCert = "no_certification";
    public const string CertSuspended = "certification_suspended";
    public const string CertRevoked = "certification_revoked";
    public const string CertExpired = "certification_expired";
    public const string TypeMismatch = "type_mismatch";
    public const string NoSupervisor = "apprentice_no_supervisor";
    public const string SupervisorNotCertified = "supervisor_not_certified";
    public const string SupervisorIsPerformer = "supervisor_is_performer";
    public const string External = "performer_external";
    public const string Unavailable = "stamp_unavailable";

    // ------------------------------------------------------------------------------------------- people

    public static readonly string[] AdministerVerbs =
        ["qualifications.view", "qualifications.create", "qualifications.edit", "qualifications.administer", "users.view", "assets.view", "refrigerant.view"];

    public static readonly string[] TechVerbs =
        ["refrigerant.view", "refrigerant.create", "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "work_orders.view"];

    public static readonly string[] PlannerVerbs =
        ["work_orders.view", "work_orders.create", "work_orders.assign", "reports.view", "refrigerant.view", "assets.view", "qualifications.view", "users.view"];

    /// <summary>Hannah Pruitt: qualifications.administer (and view, create, edit) at <paramref name="sites"/> (default Plant 1).</summary>
    public static Task<R2Pack.Person> HannahAsync(TestDatabase fx, W w, string who = "Hannah", params Guid[] sites) =>
        WithVerbsAsync(fx, w, who, sites.Length == 0 ? [w.Plant1] : sites, AdministerVerbs);

    /// <summary>A technician (refrigerant view and create, pack records view, create, edit and sign) at Plant 1.</summary>
    public static Task<R2Pack.Person> TechAsync(TestDatabase fx, W w, string who, Guid? site = null) => WithVerbsAsync(fx, w, who, [site ?? w.Plant1], TechVerbs);

    public static Task<R2Pack.Person> PlannerAsync(TestDatabase fx, W w, string who = "Paula", params Guid[] sites) =>
        WithVerbsAsync(fx, w, who, sites.Length == 0 ? [w.Plant1] : sites, PlannerVerbs);

    // ------------------------------------------------------------------------------------------- qualifications (Z2, Z3)

    /// <summary>The organization's qualification type named <paramref name="name"/> (provisioned at switch-on; asserted one).</summary>
    public static async Task<Guid> RefTypeAsync(TestDatabase fx, Guid org, string name)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(btrim(name)) = lower(btrim(@n))", ("n", name)));
        Assert.True(ids.Count == 1, $"spec 8 / Z2: the switch-on provisioned the qualification type \"{name}\" once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static Dictionary<string, object?> CertBody(Guid type, string? number, DateOnly issued, DateOnly? expires = null, string issuer = "Program A", string? endedOn = null)
    {
        var b = R4P.QualBody(type, Ds(issued), expires is { } e ? Ds(e) : null, endedOn: endedOn, verified: false);
        b["certificateNumber"] = number;
        b["issuer"] = issuer;
        return b;
    }

    public static Task<HttpResponseMessage> AddCertAsync(ApiClient c, Guid user, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Users}/{user}/qualifications", body, op);

    /// <summary><paramref name="c"/> adds a certification of type <paramref name="typeName"/> for <paramref name="user"/>; the qualification id.</summary>
    public static async Task<Guid> CertOkAsync(TestDatabase fx, Guid org, ApiClient c, Guid user, string typeName, string? number, DateOnly issued, DateOnly? expires = null)
    {
        var type = await RefTypeAsync(fx, org, typeName);
        return R9Calc.Id(await R12Rec.CreatedAsync(await AddCertAsync(c, user, CertBody(type, number, issued, expires)), $"add {typeName} {number} for {user}"));
    }

    public static Task<HttpResponseMessage> SuspendAsync(ApiClient c, Guid q, DateOnly? effectiveOn, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, SuspendPath(q), new Dictionary<string, object?> { ["effectiveOn"] = effectiveOn is { } d ? Ds(d) : null, ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> ReinstateAsync(ApiClient c, Guid q, DateOnly? effectiveOn, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, ReinstatePath(q), new Dictionary<string, object?> { ["effectiveOn"] = effectiveOn is { } d ? Ds(d) : null, ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> RevokeAsync(ApiClient c, Guid q, string reason = "Program notice: certificate revoked") =>
        R9Calc.OpPostAsync(c, RevokePath(q), new Dictionary<string, object?> { ["reason"] = reason });

    /// <summary>The stored app.qualification.status.</summary>
    public static Task<string> QualStatusDbAsync(TestDatabase fx, Guid org, Guid q) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT status FROM app.qualification WHERE id = @q), '')", ("q", q)));

    /// <summary>"change_kind|status|certificate_number|effective_on|recorded_at date|reason" of the history rows of <paramref name="q"/>, in order (Z3).</summary>
    public static Task<List<string>> HistoryDbAsync(TestDatabase fx, Guid org, Guid q) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(j->>'change_kind', ''), coalesce(j->>'status', ''), coalesce(j->>'certificate_number', ''), coalesce(j->>'effective_on', ''),
                   coalesce(left(j->>'recorded_at', 10), ''), coalesce(j->>'reason', '')
            FROM (SELECT to_jsonb(h) j FROM app.qualification_status_history h WHERE h.qualification_id = @q) x
            ORDER BY j->>'effective_on', (j->>'seq')::bigint
            """, ("q", q)));

    /// <summary>The history rows of <paramref name="q"/> as the route answers them (an array or {items}).</summary>
    public static async Task<JsonObject[]> HistoryApiAsync(ApiClient c, Guid q) => await R9Calc.ListAsync(c, StatusHistoryPath(q));

    public static async Task<JsonObject> AsAtAsync(ApiClient c, Guid user, DateOnly on, Guid site) =>
        await R9Calc.OkAsync(await c.GetAsync(AsAtPath(user, on, site)), $"GET certification-as-at {Ds(on)}");

    // ------------------------------------------------------------------------------------------- the stamp (Z5)

    /// <summary>A stamp value: a JSON object, or JSON text of one, or null.</summary>
    public static JsonObject? StampOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "null") return null;
        try
        {
            var n = JsonNode.Parse(text);
            if (n is JsonValue v && v.TryGetValue<string>(out var inner)) n = JsonNode.Parse(inner);
            return n as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The certs of the stamp's performer (or supervisor).</summary>
    public static JsonObject[] CertsOf(JsonObject? stamp, string who = "performer") => stamp?[who]?["certs"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static string[] FlagsOf(JsonObject? stamp) => stamp?["flags"] is JsonArray a ? [.. a.Select(x => (string?)x ?? string.Empty)] : [];

    /// <summary>The certification of type <paramref name="typeName"/> in the stamp (asserted present).</summary>
    public static JsonObject CertOf(JsonObject? stamp, string typeName, string who = "performer")
    {
        var hit = CertsOf(stamp, who).FirstOrDefault(c => R9Calc.S(c, "type") == typeName);
        Assert.True(hit is not null, $"Z5: the stamp's {who} lists {typeName}: {stamp?.ToJsonString()}");
        return hit!;
    }

    /// <summary>The transaction's stamp columns (Z5): performer_cert, supervisor_cert and stamp_flags as text.</summary>
    public static async Task<(JsonObject? Performer, JsonObject? Supervisor, string Flags)> TxStampAsync(TestDatabase fx, Guid org, Guid tx)
    {
        var row = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT coalesce(j->>'performer_cert', '') || E'\u001f' || coalesce(j->>'supervisor_cert', '') || E'\u001f' || coalesce(j->>'stamp_flags', '')
                             FROM (SELECT to_jsonb(t) j FROM app.refrigerant_transaction t WHERE t.id = @t) x), '')
            """, ("t", tx)));
        var p = (row ?? string.Empty).Split('\u001f');
        return (StampOf(p.ElementAtOrDefault(0)), StampOf(p.ElementAtOrDefault(1)), p.ElementAtOrDefault(2) ?? string.Empty);
    }

    public static async Task<JsonObject?> RecStampAsync(TestDatabase fx, Guid org, Guid record, string field = "performer_cert") => StampOf(await FieldAsync(fx, org, record, field));

    /// <summary>The stampWarnings codes of a save answer (top level or under transaction).</summary>
    public static string[] StampWarnings(JsonObject answer)
    {
        var a = answer["stampWarnings"] as JsonArray ?? answer["transaction"]?["stampWarnings"] as JsonArray ?? answer["record"]?["stampWarnings"] as JsonArray;
        return a is null ? [] : [.. a.Select(x => x is JsonObject o ? R9Calc.S(o, "code") ?? string.Empty : (string?)x ?? string.Empty)];
    }

    /// <summary>An addition of <paramref name="lb"/> on the appliance at <paramref name="at"/> performed by <paramref name="performer"/> (supervisor when named).</summary>
    public static Dictionary<string, object?> StampedBody(LW l, DateTimeOffset at, Guid? performer, Guid? supervisor = null, string lb = "4.5000", string? lateReason = null,
        Guid? appliance = null)
    {
        var b = AddBody(appliance ?? l.A, l.Type, lb, at, lateReason: lateReason);
        b["performedByUserId"] = performer;
        b["supervisorUserId"] = supervisor;
        return b;
    }

    /// <summary><paramref name="c"/> posts the stamped addition with the clock at <paramref name="now"/> (default occurred-at + 5 minutes).</summary>
    public static Task<HttpResponseMessage> PostStampedAsync(ApiClient c, Dictionary<string, object?> body, DateTimeOffset? now = null, string? op = null)
    {
        if (now is { } n)
        {
            Now = n;
            return PostAsync(c, body, op);
        }

        return PostAtAsync(c, body, op);
    }

    /// <summary>The leak inspection header (R5) with the R6 performer and supervisor fields (Z5).</summary>
    public static Dictionary<string, object?> InspectionR6(Guid appliance, Guid performer, DateOnly on, Guid? supervisor = null) => new()
    {
        ["appliance"] = appliance.ToString(), ["inspection_date"] = Ds(on), ["technician"] = performer.ToString(), ["performer"] = performer.ToString(),
        ["supervisor"] = supervisor?.ToString(), ["inspected_all_visible_accessible"] = true, ["occurred_at"] = Iso(T(on, 9)),
    };

    public static Task<HttpResponseMessage> NewInspectionAsync(ApiClient c, LW l, Guid performer, DateOnly on, Guid? supervisor = null, string? op = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(R14R5.InspectionRecType, l.W.Plant1, "Leak inspection " + R9Calc.Hex(4), InspectionR6(l.A, performer, on, supervisor), l.A), op);

    // ------------------------------------------------------------------------------------------- assignment (Z6)

    public static Task<HttpResponseMessage> CheckAsync(ApiClient c, Guid wo, Guid user) => c.GetAsync(CheckPath(wo, user));

    /// <summary>The warning codes of an assignment check answer (warnings, items or codes; nested qualification warnings flattened).</summary>
    public static string[] CheckCodes(JsonNode? answer)
    {
        // as built (Run 9 PEN-30) a warning is {typeName, status, message} with no code: such a warning reads as qualification_<status>; R6 adds
        // the group codes (qualification_group_*) as "code"
        var text = answer?.ToJsonString() ?? string.Empty;
        var coded = System.Text.RegularExpressions.Regex.Matches(text, "\"code\"\\s*:\\s*\"([a-z_]+)\"").Select(m => m.Groups[1].Value);
        var plain = (answer?["warnings"] as JsonArray ?? []).OfType<JsonObject>().Where(w => w["code"] is null && R9Calc.S(w, "status") is { } s && s.Length > 0)
            .Select(w => "qualification_" + R9Calc.S(w, "status"));
        return [.. coded.Concat(plain).Distinct()];
    }

    public static Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid wo, Guid user, string? reason = "No other technician on shift", string? op = null) =>
        R9Calc.OpPostAsync(c, AssignPath(wo), new Dictionary<string, object?> { ["userIds"] = new[] { user }, ["teamId"] = null, ["acknowledgeWarnings"] = true, ["reason"] = reason }, op);

    /// <summary>A leak work order of <paramref name="template"/> from the exceedance record (R4 route); its id.</summary>
    public static async Task<Guid> LeakOrderAsync(ApiClient c, Guid exceedance, string template = "ref_leak_inspection")
    {
        var j = await R12Rec.CreatedAsync(await ExWorkOrderAsync(c, exceedance, template), $"the {template} work order");
        var id = R9Calc.G(j, "workOrderId") ?? R9Calc.G(j["workOrder"], "id") ?? R9Calc.G(j, "id");
        Assert.True(id is not null, $"the {template} work order answer names its id: {j.ToJsonString()}");
        return id!.Value;
    }

    /// <summary>"warning_codes|reason" of the assignments of the work order (database truth).</summary>
    public static Task<List<string>> AssignmentRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(j->>'warning_codes', ''), coalesce(j->>'warning_override_reason', '') FROM (SELECT to_jsonb(a) j FROM app.work_order_assignment a WHERE a.work_order_id = @w) x
            """, ("w", wo)));

    // ------------------------------------------------------------------------------------------- retention (Z7)

    /// <summary>"clock_slot|anchor_event|anchor_date" of the slot stamps of a record or asset (oldest first).</summary>
    public static Task<List<string>> SlotRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT clock_slot::text, coalesce(anchor_event, ''), anchor_date::text FROM rules.retention_anchor_stamp WHERE record_id = @r ORDER BY clock_slot, stamped_at
            """, ("r", record)));

    /// <summary>The retain_until of the record's retention stamp ("" when none: "no end date").</summary>
    public static Task<string> RetainUntilAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT max(retain_until)::text FROM rules.retention_stamp WHERE record_id = @r), '')", ("r", record)));

    public static async Task PassAsync(ApiClient admin, DateTimeOffset at)
    {
        Now = at;
        var r = await admin.PostAsync(R2Pack.EligibilityRun, null);
        Assert.True(r.IsSuccessStatusCode, $"retention pass: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
    }

    /// <summary>A person sets the source-retire date of the appliance (attribute API, direct path of spec 3.1).</summary>
    public static Task<HttpResponseMessage> SourceRetireAsync(ApiClient c, Guid appliance, DateOnly on, string kind = "changed", string reason = "Retired circuit, date from the work log") =>
        SetAttrAsync(c, appliance, R14R5.SourceRetireDate, Ds(on), Ds(on), kind, reason);

    // ------------------------------------------------------------------------------------------- packet (Z8)

    public static Dictionary<string, object?> PacketBody(Guid appliance) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = ApplianceKind, ["packetKind"] = ApplianceKind, ["entityId"] = appliance, ["formats"] = new[] { "readable", "electronic" },
        ["deliveredTo"] = null, ["cover"] = true,
    };

    public static Task<HttpResponseMessage> PacketAsync(ApiClient c, Guid appliance, string? op = null) => R9Calc.OpPostAsync(c, R2Pack.Exports, PacketBody(appliance), op);

    public sealed record Pk(Guid Id, TimeSpan Elapsed, JsonObject Job, Dictionary<string, byte[]>? Zip)
    {
        public string All => Zip is null ? string.Empty : string.Join("\n", Zip.Select(z => Encoding.UTF8.GetString(z.Value)));

        /// <summary>The readable text (every .html entry).</summary>
        public string Readable => Zip is null ? string.Empty : string.Join("\n", Zip.Where(z => z.Key.EndsWith(".html", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)));

        /// <summary>The electronic text (every .json and .csv entry).</summary>
        public string Electronic => Zip is null ? string.Empty
            : string.Join("\n", Zip.Where(z => z.Key.EndsWith(".json", StringComparison.Ordinal) || z.Key.EndsWith(".csv", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)));
    }

    /// <summary>Requests the appliance packet, runs the export queue (bounded) and answers the job and the ZIP (null when it did not get ready).</summary>
    public static async Task<Pk> PacketZipAsync(Guid org, ApiClient c, Guid appliance, string? op = null)
    {
        var watch = Stopwatch.StartNew();
        var id = R9Calc.Id(await R9Calc.OkAsync(await PacketAsync(c, appliance, op), "request the appliance packet"));
        JsonObject job = [];
        for (var i = 0; i < 8; i++)
        {
            await R7.RunQueueAsync(org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{R2Pack.Exports}/{id}"), "GET the appliance packet job");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        watch.Stop();
        if (!Run6.R4Fix.IsReady(job)) return new Pk(id, watch.Elapsed, job, null);
        var res = await c.GetAsync($"{R2Pack.Exports}/{id}/file");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the appliance packet file: 200, got {(int)res.StatusCode}");
        return new Pk(id, watch.Elapsed, job, await Run6.R4Fix.UnzipAsync(await res.Content.ReadAsByteArrayAsync()));
    }

    /// <summary>A packet person at <paramref name="site"/>: records.export, assets.view, refrigerant.view and refrigerant.export (F1340) and record views.</summary>
    /// QA set-up (disclosed): the existing packet route refuses records.export limited to named sites (403 packet-needs-all-sites), so the default
    /// exporter holds its verbs on ALL sites; a named <paramref name="site"/> keeps the spec's site-scoped case (finding: spec 4.5 says "at the site").
    public static Task<R2Pack.Person> ExporterAsync(TestDatabase fx, W w, string who, Guid? site = null, bool export = true) =>
        WithVerbsAsync(fx, w, who, site is { } s ? [s] : [],
            [.. new[] { "assets.view", "refrigerant.view", "pack_records.view", "records.view", "calculations.view", "clocks.view", "work_orders.view" },
             .. export ? new[] { "records.export", "reports.export", ExportVerb } : []]);

    /// <summary>The section codes the packet ZIP names, in the order they first appear in the electronic manifest (or the ZIP entry names).</summary>
    public static List<string> SectionsIn(Pk p)
    {
        var text = p.Electronic + "\n" + string.Join("\n", p.Zip is null ? new List<string>() : p.Zip.Keys.ToList());
        return [.. Sections.Select(s => (s, i: IndexOfCode(text, s))).Where(x => x.i >= 0).OrderBy(x => x.i).Select(x => x.s)];
    }

    private static int IndexOfCode(string text, string code)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, $"(\"|/|\\b){System.Text.RegularExpressions.Regex.Escape(code)}(\"|\\.json|\\.csv|\\b)");
        return m.Success ? m.Index : -1;
    }

    // ------------------------------------------------------------------------------------------- shared assertions

    /// <summary>An answer that is a refusal with <paramref name="code"/> at <paramref name="status"/>.</summary>
    public static Task Code(HttpResponseMessage res, int status, string code, string what) => IsCodeAsync(res, status, code, what);

    public static async Task<long> RowsOfAsync(TestDatabase fx, Guid org, string table, string where, params (string Name, object? Value)[] p) =>
        await fx.CountAsync(org, $"SELECT count(*) FROM {table} WHERE {where}", p);
}
