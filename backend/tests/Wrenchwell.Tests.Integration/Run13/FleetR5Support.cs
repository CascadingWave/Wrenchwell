using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5 QA helpers (Pack B Fleet guardrails and carried fixes: FLT-54, 55, 58, 59, 60, 62, FX13-2, FX13-4, fork F1288 and the
/// effective-vehicle reads of R4 contract item 9; Functional Spec Fleet R5 v1; rulings RS-19 to RS-22; build contract r5_contract.md, which
/// wins over the entries and the spec), written red first before the round exists: every new route field is JSON over HTTP and every new column
/// is SQL text read through to_jsonb (so a missing column reads null, never a compile error). Builds on F13 / F2 / F3 / F4. Synthetic data only.
/// QA seams (each lives here once; the Developer builds to them or raises them at Gate 4):
/// H1. Time: scenario year Y (R5.Y) through F13.At / D / Date; database-clock checks (disposal, F1288) use real dates from ServerToday().
/// H2. Vehicle correction (FLT-58, contract 3): POST /pack-records/{id}/addenda {fieldCode "vehicle", newValue "&lt;asset id&gt;", reason}
///     (X-Client-Operation-Id). The existing layout key "immutable" (PackRecordSnapshots.ImmutableFields: a snapshot frozen to EDIT, corrected
///     BY addendum; the DVIR vehicle carries it) keeps its meaning; the R5 flag that refuses an ADDENDUM is the new layout key "no_addendum"
///     (SA-56), refused 422 with code addendum_field_locked naming the field. The corrected-to vehicle must exist in the organization and be
///     visible to the corrector (404 as an unknown vehicle otherwise).
/// H3. Effective vehicle (contract 4): the latest field_change addendum on "vehicle" wins over app.pack_record.asset_id for GET
///     /pack-records/{id}/effective (fields.vehicle), GET /assets/{id}/validity, the vehicle packet and the fleet board.
/// H4. Notices (FLT-59, contract 5): platform.notification_type codes fleet_certification_pending, fleet_inspection_due, fleet_bus_test_due,
///     fleet_offline_unverified (new), fleet_dvir_defect (audience shop_lead,fleet_manager), fleet_dvir_late_after_use (= the entry's
///     fleet_late_entry_open_hold, F1220). Event records.packnotice.sent per notice raised (payload record type, notice code, audience_count,
///     fallback true/false; no recipient names), records.packnotice.acknowledged when the certification acknowledges the pending notice.
/// H5. Escalation rules (contract 6): the existing POST /notifications/escalation-rules {typeCode, waitMinutes, targetKind, targetId,
///     repeatLimit} (there is no PUT, SA-58); waitMinutes 5 to 10080 (422 naming waitMinutes, "wait must be 5 to 10080 minutes"). The job is
///     EscalationService.RunAsync in the organization's unit.
/// H6. Offline flag (FLT-60, contract 7): POST /fleet/dvir accepts clientCapturedAt and holdCheckAsOf (ISO UTC); the answer carries
///     offlineUnverified; app.pack_record gains offline_unverified and client_hold_as_of; event records.packrecord.offline_flagged.
/// H7. Legal flag (FX13-4 CSE-21, RS-20, contract 9): 409 legal_flag_second_person_required, event workorders.legalflag.changed.
/// </summary>
public static class F5
{
    // ------------------------------------------------------------------------------------------- routes
    public const string EscalationRules = F13.V1 + "/notifications/escalation-rules";
    public const string Exports = F13.V1 + "/exports";

    public static string CostPath(Guid asset) => $"{F13.Assets}/{asset}/cost";

    public static string DisposalPath(Guid asset) => $"{F13.Assets}/{asset}/disposal";

    public static string AddendaPath(Guid record) => $"{R2Pack.PackRecords}/{record}/addenda";

    public static string EffectivePath(Guid record) => $"{R2Pack.PackRecords}/{record}/effective";

    // ------------------------------------------------------------------------------------------- codes, events, notices (H2, H4, H6, H7)
    public const string VehicleField = "vehicle";
    public const string NoAddendumKey = "no_addendum";
    public const string AddendumFieldLocked = "addendum_field_locked";
    public const string FieldsInvalid = "fields_invalid";
    public const string NotAField = "is not a field of this record type";
    public const string LockedText = "This record is signed and locked. Add an addendum with a reason instead of editing it.";

    public const string PackNoticeSent = "records.packnotice.sent";
    public const string PackNoticeAcknowledged = "records.packnotice.acknowledged";
    public const string OfflineFlagged = "records.packrecord.offline_flagged";
    public const string LegalFlagChanged = "workorders.legalflag.changed";
    public static readonly string[] R5Events = [PackNoticeSent, PackNoticeAcknowledged, OfflineFlagged, LegalFlagChanged];

    public const string RegulatedRefused = R12Rec.RegulatedRefused;
    public const string PersonOnly = R12Rec.PersonOnly;

    public const string CertPendingNotice = "fleet_certification_pending";
    public const string InspectionDueNotice = "fleet_inspection_due";
    public const string BusTestDueNotice = "fleet_bus_test_due";
    public const string OfflineNotice = "fleet_offline_unverified";
    public const string DefectNotice = F2.DefectNotice;
    public const string LateEntryOpenHoldNotice = F2.LateAfterUseNotice; // F1220: fleet_late_entry_open_hold is fleet_dvir_late_after_use
    public static readonly string[] SixNotices = [DefectNotice, CertPendingNotice, LateEntryOpenHoldNotice, InspectionDueNotice, BusTestDueNotice, OfflineNotice];

    public const string PhoneSentence = "Do not rely on a phone being checked; confirm in person for a held vehicle.";
    public const string NoEscalationText = "no escalation time set";
    public const string WaitRangeText = "wait must be 5 to 10080 minutes";
    public const string HeldText = "This vehicle is held: defect awaiting certification.";

    public const string LegalSecondPerson = "legal_flag_second_person_required";
    public const string LegalSecondPersonText = "A second person with approval rights must change this flag.";

    // ------------------------------------------------------------------------------------------- money (FX13-2)

    /// <summary>True when no key at any depth of <paramref name="json"/> is a money key by CostFields.IsMoneyKey (the omission rule).</summary>
    public static bool NoMoneyKeys(string json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return true;
        }

        return !HasMoney(node);
    }

    private static bool HasMoney(JsonNode? n) => n switch
    {
        JsonObject o => o.Any(kv => CostFields.IsMoneyKey(kv.Key) || HasMoney(kv.Value)),
        JsonArray a => a.Any(HasMoney),
        _ => false,
    };

    // ------------------------------------------------------------------------------------------- disposal (F1288)

    public static async Task<HttpResponseMessage> CorrectDisposalAsync(ApiClient c, Guid asset, string date, string reason, int rowVersionDelta = 0)
    {
        var rv = await R4Assets.RowVersionAsync(c, asset) + rowVersionDelta;
        return await c.SendAsync(HttpMethod.Patch, DisposalPath(asset), new Dictionary<string, object?> { ["disposalDate"] = date, ["reason"] = reason, ["rowVersion"] = rv });
    }

    // ------------------------------------------------------------------------------------------- addenda (H2, H3)

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, Guid record, string? field, string? value, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, AddendaPath(record), new Dictionary<string, object?> { ["fieldCode"] = field, ["newValue"] = value, ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> CorrectVehicleAsync(ApiClient c, Guid record, Guid vehicle, string reason = "Driver scanned the next bay's code", string? op = null) =>
        AddendumAsync(c, record, VehicleField, vehicle.ToString(), reason, op);

    /// <summary>"kind|field_code|old_value|new_value|reason|created_by" of the addenda of a record (oldest first).</summary>
    public static Task<List<string>> AddendumRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT kind, coalesce(field_code, ''), coalesce(old_value::text, ''), coalesce(new_value::text, ''), coalesce(reason, ''), coalesce(created_by::text, '')
            FROM app.pack_record_addendum WHERE pack_record_id = @r ORDER BY created_at, id
            """, ("r", record)));

    public static async Task<long> AddendaCountAsync(TestDatabase fx, Guid org, Guid record) => (await AddendumRowsAsync(fx, org, record)).Count;

    /// <summary>The effective value of the record's "vehicle" field (GET /pack-records/{id}/effective; fields.vehicle or vehicle).</summary>
    public static async Task<string?> EffectiveVehicleAsync(ApiClient c, Guid record)
    {
        var view = await R2Pack.EffectiveAsync(c, record);
        return R9Calc.S(view["fields"] ?? view, VehicleField) ?? R9Calc.S(view["effective"], VehicleField);
    }

    /// <summary>"asset_id|locked" of the record row (the column never changes, H2).</summary>
    public static Task<string> RecordAssetAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(asset_id::text, '') || '|' || (locked_at IS NOT NULL)::text FROM app.pack_record WHERE id = @r", ("r", record)));

    // ------------------------------------------------------------------------------------------- offline (H6)

    public static Dictionary<string, object?> OfflineDvir(Guid asset, DateTimeOffset capturedAt, DateTimeOffset? holdCheckAsOf, F2.Df[]? defects, string pin,
        Action<Dictionary<string, object?>>? change = null) =>
        F2.DvirBody(asset, capturedAt, defects, pin, change: b =>
        {
            b["clientCapturedAt"] = Iso(capturedAt);
            b["holdCheckAsOf"] = holdCheckAsOf is { } h ? Iso(h) : null;
            change?.Invoke(b);
        });

    /// <summary>"offline_unverified|client_hold_as_of" of a pack record (to_jsonb: null text when the column does not exist yet).</summary>
    public static Task<string> OfflineRowAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(to_jsonb(p) ->> 'offline_unverified', 'null') || '|' || coalesce(to_jsonb(p) ->> 'client_hold_as_of', 'null') FROM app.pack_record p WHERE id = @r
            """, ("r", record)));

    public static async Task SetStalenessAsync(ApiClient admin, int minutes) => await R9Calc.OkAsync(await R7.PutStalenessAsync(admin, minutes), $"staleness limit {minutes} minutes");

    // ------------------------------------------------------------------------------------------- notices and escalation (H4, H5)

    /// <summary>Codes of the shipped Fleet notification_types (manifest data).</summary>
    public static string[] ShippedNoticeCodes() => [.. Items(FleetRoot(), "notification_types").Select(n => (string?)n["code"] ?? string.Empty)];

    public static JsonObject? ShippedNotice(string code) => Items(FleetRoot(), "notification_types").FirstOrDefault(n => (string?)n["code"] == code);

    /// <summary>"audience_role|template_key" of the catalog row of <paramref name="code"/> (platform catalog, read as owner).</summary>
    public static async Task<string?> CatalogAudienceAsync(TestDatabase fx, string code)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var rows = await Sql.RowsAsync(owner, "SELECT coalesce(to_jsonb(t) ->> 'audience_role', '') || '|' || coalesce(to_jsonb(t) ->> 'template_key', '') FROM platform.notification_type t WHERE code = @c", ("c", code));
        return rows.Count == 0 ? null : rows[0];
    }

    public static Task<HttpResponseMessage> EscalationRuleAsync(ApiClient c, string typeCode, int waitMinutes, string targetKind, Guid targetId, int repeatLimit) =>
        R9Calc.OpPostAsync(c, EscalationRules, new Dictionary<string, object?>
        {
            ["typeCode"] = typeCode, ["waitMinutes"] = waitMinutes, ["targetKind"] = targetKind, ["targetId"] = targetId, ["repeatLimit"] = repeatLimit,
        });

    public static Task RunEscalationAsync(Guid org) =>
        JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp => sp.GetRequiredService<EscalationService>().RunAsync());

    /// <summary>Notifications (any type) of a recipient whose type code is <paramref name="type"/>, not yet acknowledged.</summary>
    public static Task<long> OpenNoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND coalesce(to_jsonb(n) ->> 'acknowledged_at', '') = ''
            """, ("t", type), ("u", recipient));

    public static Task<long> EscalationsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'notification.escalated'");

    public static Task<string> NoticeTextAsync(TestDatabase fx, Guid org, string type, Guid recipient) => F4.NoticeTextAsync(fx, org, type, recipient);

    // ------------------------------------------------------------------------------------------- audit

    /// <summary>Payload text of the audit rows of <paramref name="action"/> in the organization (one string).</summary>
    public static Task<string> AuditPayloadsAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(coalesce(actor_kind, '') || ' ' || coalesce(source, '') || ' ' || coalesce(new_value::text, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event WHERE action = @a",
            ("a", action)));

    public static Task<long> ActionCountAsync(TestDatabase fx, Guid org, string action) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    /// <summary>Refusal rows (records.regulatedaction.refused) of the organization naming <paramref name="about"/>, with the actor kind given.</summary>
    public static Task<long> RegulatedRefusalsAsync(TestDatabase fx, Guid org, string actorKind, Guid? about = null) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = @k AND (@e::uuid IS NULL OR entity_id = @e::uuid OR new_value::text LIKE '%' || @t || '%')
            """, ("a", RegulatedRefused), ("k", actorKind), ("e", (object?)about ?? DBNull.Value), ("t", about?.ToString() ?? "-"));

    /// <summary>The id of a role instantiated from the role template <paramref name="template"/> (app.role.template_code), the newest one.</summary>
    public static async Task<Guid> TemplateRoleIdAsync(TestDatabase fx, Guid org, string template)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.role WHERE template_code = @t ORDER BY created_at DESC", ("t", template)));
        Assert.True(ids.Count >= 1, $"a role of the template {template} exists in the organization");
        return Guid.Parse(ids[0]);
    }

    public static bool Is404(HttpResponseMessage r) => r.StatusCode == HttpStatusCode.NotFound;
}
