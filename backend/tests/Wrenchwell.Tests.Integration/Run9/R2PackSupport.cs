using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R2 QA helpers (records, retention, corrections: PEN-13 to PEN-18, AM-11, AM-12, AM-15, AM-16, AM-17, AM-21), written red first:
/// routes are JSON over HTTP, new tables SQL text, new seams found by name. Synthetic data only. Reuses R9Clk (K1: ONE mutable clock shared by
/// an API host and the job services; sessions kept to 2099) and R9Calc (C3-C6: bodies, refusal matching, forced audit failure). QA seams
/// assumed (each lives here once; the Developer honours them or raises them):
/// P1. The fixture pack (K511, D30): a platform.pack row "test_pack" (status installed) and a platform.pack_content_version "1" effective
///     2027-01-04 are inserted as ww_owner; the pack content is then registered as ww_owner through
///     SystemSeeder.RegisterPackContentAsync(NpgsqlConnection ownerConn, string manifestJson, Guid actor, CancellationToken) when it exists
///     (found by reflection), else through the existing SystemSeeder.RegisterRecordTypesAsync(conn, recordTypesJson, actor) with the
///     record_types array of the manifest (<see cref="Manifest"/>). The registration call gains the keys pack_code, fields_schema,
///     status_list, signature_level and a retention object (pack_default policy row, org_id null, with period, basis, citation, floor and
///     anchor columns). Transaction types and attribute definitions are tenant rows materialized from the registered content when an
///     organization switches test_pack on (PUT through the existing POST /packs/{packId}/switch, D1); a switch-on also writes the approved
///     tenant signature-level row of each type at the switch-on date (PEN-14 design).
/// P2. Dates: the clock of these classes is R9Clk.Now; R2 date logic (retention "today", acknowledged_at, the pending-anchor pass, signature
///     level on the signing date, attribute and zone edits) reads IClock, never DateTimeOffset.UtcNow (BusinessDate.TodayAsync reads the real
///     time today: an R2 path that keeps it fails these tests by design). A second-factor code is the TOTP of R9Clk.Now; a code step is never
///     replayed (<see cref="Code"/> refuses a reused step: move Now first).
/// P3. Pack record bodies (camelCase): create {recordTypeCode, siteId, assetId, locationNodeId, title, fields{}} (X-Client-Operation-Id);
///     PATCH {fields{}, rowVersion}; status {toStatus, reason}; sign {meaning, password, secondFactorCode} (also sent as credential and
///     secondFactor, the existing SignRequest names); reopen {reason}; addendum {fieldCode, newValue, reason}. The record view carries id,
///     recordTypeCode, siteId, assetId, title, status, fields, recordVersion, rowVersion, closedAt, sealedRegulated, addenda[], signatures[]
///     (signature: id, recordVersion, level, authMethod, hashAlg, meaning, signedAt). Field values are JSON strings (decimals with their scale,
///     dates yyyy-MM-dd, D3).
/// P4. Refusals carry the snake code in the body (top-level "code" or the problem type, R9Calc.RefusedAsync) and the entry's message text.
///     Not found answers the problem type urn:wrenchwell:problem:not-found; parity is compared with the traceId removed (Inv.NotFoundBodyAsync).
/// P6. Run 9 R3 (QA, additive): the manifest also carries the R3 record types (test_pack_slotted_action, _attested_action, _extension_request,
///     _periodic_inspection, _safety_meeting, _toolbox_talk, _vehicle_hold) and the keys signature_meanings, identity_verification_methods,
///     certification_types, signature_slot_rules and status_clearance_rules, materialized as tenant rows at switch-on (D1); see R3SigSupport.cs
///     Q1. The R2 types are unchanged (no slot rule names them), so the R2 signing path and its tests are not affected.
/// P7. Run 9 R4 (QA, additive): the manifest also carries test_pack_safety_incident (fields injured_party_name, severity; statuses open,
///     investigating, closed) for the visibility rules of PEN-32 and the external-account scope of PEN-33; no slot rule names it.
/// P5. Fixture calculation: the entries' "test_leak_rate" is read as the R1 core calculation ratio_annualized v1 over a 365-day period, so
///     rate_percent = added / charge x 100 (3.10 / 25.00 = 12.40; 3.10 / 22.50 = 13.78); a run that takes an input from an attribute names it
///     in inputSources {inputName: {kind: "attribute", subjectKind, subjectId, attributeCode, asOf}} (PEN-17 structured reference, K500+ fork).
/// </summary>
public static class R2Pack
{
    public const string V1 = "/api/v1";
    public const string PackRecords = V1 + "/pack-records";
    public const string PackTypes = PackRecords + "/types";
    public const string RecordTypes = V1 + "/records/record-types";
    public const string Proposals = V1 + "/records/proposals";
    public const string Acknowledgments = V1 + "/records/retention/acknowledgments";
    public const string PendingAnchors = V1 + "/records/retention/pending-anchors";
    public const string EligibilityRun = V1 + "/records/eligibility/run";
    public const string Holds = V1 + "/records/holds";
    public const string Exports = V1 + "/exports";
    public const string TransactionTypes = V1 + "/inventory/transaction-types";
    public const string StockIssue = V1 + "/inventory/stock/issue";
    public const string Problem404 = "urn:wrenchwell:problem:not-found";

    public const string PackCode = "test_pack";
    public const string CorrectiveAction = "test_pack_corrective_action";
    public const string VehicleService = "test_pack_vehicle_service";
    public const string InspectionLog = "test_pack_inspection_log";
    public const string LeakRepair = "test_pack_leak_repair";
    public const string AddToAppliance = "test_pack_add_to_appliance";
    public const string RecoverFromAppliance = "test_pack_recover_from_appliance";
    public const string ChargeCorrection = "test_pack_charge_correction";
    public const string FullCharge = "full_charge";
    public const string RefrigerantType = "refrigerant_type";

    // spec section 7 (with K515, K516): the 17 new events
    public const string PackRecordCreated = "records.packrecord.created";
    public const string PackRecordUpdated = "records.packrecord.updated";
    public const string PackRecordStatusChanged = "records.packrecord.status_changed";
    public const string PackRecordClosed = "records.packrecord.closed";
    public const string PackRecordReopened = "records.packrecord.reopened";
    public const string PackAddendumAdded = "records.packaddendum.added";
    public const string PackSignatureSigned = "records.packsignature.signed";
    public const string LevelSet = "records.signaturelevel.set";
    public const string LevelProposed = "records.signaturelevel.proposed";
    public const string LevelApproved = "records.signaturelevel.approved";
    public const string FloorAcknowledged = "records.retentionfloor.acknowledged";
    public const string StampAnchored = "records.retentionstamp.anchored";
    public const string AttributeChanged = "records.attribute.changed";
    public const string AttributeCorrected = "records.attribute.corrected";
    public const string AttributeRecomputed = "records.attribute.recomputed";
    public const string ZoneCorrected = "scheduling.sitetimezone.corrected";
    public const string ZoneChanged = "scheduling.sitetimezone.changed";
    public const string PackPosted = "inventory.stock.packposted";
    public const string StockReversed = "inventory.stock.reversed";

    /// <summary>The instant test_pack is switched on (2027-01-04 09:00 Chicago).</summary>
    public static readonly DateTimeOffset PackOn = R9Clk.Utc(2027, 1, 4, 15);

    // ------------------------------------------------------------------------------------------- the fixture pack (P1)

    /// <summary>The fixture pack content version 1 (AM-12-AC2): record types with fields, statuses, level and a pack_default retention policy; transaction types; attribute definitions.</summary>
    public const string Manifest = """
        {
          "pack_code": "test_pack", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack)",
          "record_types": [
            { "code": "test_pack_corrective_action", "name": "Corrective action (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": true, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [
                { "code": "cause", "label": "Cause", "kind": "text", "required": true, "max_length": 500 },
                { "code": "due", "label": "Due", "kind": "date", "required": false },
                { "code": "cost", "label": "Cost", "kind": "decimal", "scale": 2, "required": false } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "in_review", "label": "In review", "closing": false },
                               { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": { "period_value": 1, "period_unit": "year", "basis": "regulation", "citation": "Test source 4.2(b)", "floor_value": 1, "floor_unit": "year",
                             "effective_from": "2020-01-01", "anchor_kind": "own_event" } },
            { "code": "test_pack_vehicle_service", "name": "Vehicle service (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "service", "label": "Service done", "kind": "text", "required": true, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": { "period_value": 6, "period_unit": "month", "basis": "regulation", "citation": "Test source 9.1", "effective_from": "2020-01-01",
                             "anchor_kind": "linked_record_event", "anchor_event": "asset.disposed", "anchor_link_relation": "pack_record.asset" } },
            { "code": "test_pack_inspection_log", "name": "Inspection log (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "finding", "label": "Finding", "kind": "text", "required": true, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": { "period_value": 2, "period_unit": "year", "basis": "regulation", "citation": "Test source 7.3", "effective_from": "2020-01-01",
                             "anchor_kind": "later_of", "anchor_event": "pack_record.closed", "anchor_event_b": "pack_record.signed" } },
            { "code": "test_pack_leak_repair", "name": "Leak repair (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": true, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "leak_point", "label": "Leak point", "kind": "text", "required": true, "max_length": 200 },
                                 { "code": "refrigerant_added", "label": "Refrigerant added (lb)", "kind": "decimal", "scale": 2, "required": false } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": { "period_value": 3, "period_unit": "year", "basis": "regulation", "citation": "Test source 82.166", "effective_from": "2020-01-01",
                             "anchor_kind": "own_event" } },
            { "code": "test_pack_slotted_action", "name": "Slotted corrective action (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "root_cause", "label": "Root cause", "kind": "text", "required": true, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_attested_action", "name": "Attested action (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "root_cause", "label": "Root cause", "kind": "text", "required": true, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_extension_request", "name": "Extension request (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "reason", "label": "Reason", "kind": "text", "required": true, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_periodic_inspection", "name": "Periodic inspection (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "procedure_ref", "label": "Procedure", "kind": "text", "required": true, "max_length": 100 },
                                 { "code": "finding", "label": "Finding", "kind": "text", "required": false, "max_length": 500 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_safety_meeting", "name": "Safety meeting (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "topic", "label": "Topic", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_toolbox_talk", "name": "Toolbox talk (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "topic", "label": "Topic", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_vehicle_hold", "name": "Vehicle hold (test pack, R3)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "template", "label": "Template", "kind": "choice", "choices": ["standard", "yard_move", "road"], "required": true },
                                 { "code": "defect", "label": "Defect", "kind": "text", "required": false, "max_length": 500 } ],
              "status_list": [ { "code": "held", "label": "Held", "closing": false }, { "code": "released", "label": "Released", "closing": false },
                               { "code": "closed", "label": "Closed", "closing": true } ] },
            { "code": "test_pack_safety_incident", "name": "Safety incident (test pack, R4)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack", "signature_level": "simple",
              "fields_schema": [ { "code": "injured_party_name", "label": "Injured party", "kind": "text", "required": false, "max_length": 200 },
                                 { "code": "severity", "label": "Severity", "kind": "choice", "choices": ["minor", "serious"], "required": true } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "investigating", "label": "Investigating", "closing": false },
                               { "code": "closed", "label": "Closed", "closing": true } ] }
          ],
          "signature_meanings": [ { "code": "reviewed", "label": "Reviewed" }, { "code": "responsible", "label": "Responsible" }, { "code": "authored", "label": "Authored" } ],
          "identity_verification_methods": [ { "code": "in_person_photo_id", "label": "In person, photo ID" } ],
          "certification_types": [ { "code": "repair_certification", "label": "Repair certification" } ],
          "signature_slot_rules": [
            { "record_type": "test_pack_slotted_action", "slot_no": 1, "label": "Author", "meaning": "authored", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_slotted_action", "slot_no": 2, "label": "Reviewer", "meaning": "reviewed", "signer_role": "verifier", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_slotted_action", "slot_no": 3, "label": "Approver", "meaning": "approved", "signer_role": "approver", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_attested_action", "slot_no": 1, "label": "Responsible person", "meaning": "responsible", "signer_role": "approver", "required": true, "signer_mode": "single",
              "excluded_sets": [], "require_identity_attestation": true },
            { "record_type": "test_pack_extension_request", "slot_no": 1, "label": "Requester", "meaning": "authored", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_extension_request", "slot_no": 2, "label": "Company official", "meaning": "approved", "signer_role": "approver", "required": true, "signer_mode": "single",
              "excluded_sets": [], "sign_only_max_days": 7 },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 1, "label": "Performer", "meaning": "completed", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 2, "label": "Inspector", "meaning": "inspected", "signer_role": "inspector", "required": true, "signer_mode": "single",
              "excluded_sets": ["procedure_user", "performer"], "procedure_ref_field": "procedure_ref" },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 3, "label": "Second review", "meaning": "reviewed", "signer_role": "verifier", "required": false, "signer_mode": "single",
              "excluded_sets": ["earlier_signer"] },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 4, "label": "Shift verification", "meaning": "verified", "signer_role": "verifier", "required": false, "signer_mode": "single",
              "excluded_sets": ["procedure_user"], "procedure_ref_field": "procedure_ref", "allow_override": true, "override_notice_role": "Supervisor/Approver" },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 5, "label": "Release", "meaning": "approved", "signer_role": "approver", "required": false, "signer_mode": "single",
              "excluded_sets": ["procedure_user"], "procedure_ref_field": "procedure_ref", "allow_override": false },
            { "record_type": "test_pack_periodic_inspection", "slot_no": 6, "label": "Filing", "meaning": "acknowledged", "signer_role": "acknowledger", "required": false, "signer_mode": "single",
              "excluded_sets": [] },
            { "record_type": "test_pack_safety_meeting", "slot_no": 1, "label": "Attendees", "meaning": "acknowledged", "signer_role": "acknowledger", "required": true, "signer_mode": "group", "excluded_sets": [] },
            { "record_type": "test_pack_safety_meeting", "slot_no": 2, "label": "Supervisor review", "meaning": "reviewed", "signer_role": "verifier", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_toolbox_talk", "slot_no": 1, "label": "Attendees", "meaning": "acknowledged", "signer_role": "acknowledger", "required": true, "signer_mode": "group",
              "min_signers": 2, "excluded_sets": [] },
            { "record_type": "test_pack_vehicle_hold", "slot_no": 1, "label": "Hold placed by", "meaning": "authored", "signer_role": "completer", "required": false, "signer_mode": "single", "excluded_sets": [] }
          ],
          "status_clearance_rules": [
            { "record_type": "test_pack_vehicle_hold", "status_code": "released", "certification_type": "repair_certification", "template_code": null, "allow_override": false },
            { "record_type": "test_pack_vehicle_hold", "status_code": "released", "certification_type": "repair_certification", "template_code": "yard_move", "allow_override": true },
            { "record_type": "test_pack_vehicle_hold", "status_code": "released", "certification_type": "repair_certification", "template_code": "road", "allow_override": false }
          ],
          "transaction_types": [
            { "code": "test_pack_add_to_appliance", "label": "Add to appliance", "base_kind": "issue", "target_kind": "asset", "requires_reason": true,
              "reversal_allowed": true, "reversal_verb": "adjust", "allow_import": false },
            { "code": "test_pack_recover_from_appliance", "label": "Recover from appliance", "base_kind": "receive", "target_kind": "asset", "requires_reason": true,
              "reversal_allowed": false, "reversal_verb": "adjust", "allow_import": false },
            { "code": "test_pack_charge_correction", "label": "Charge correction", "base_kind": "adjust", "target_kind": "bin", "requires_reason": true,
              "reversal_allowed": true, "reversal_verb": "adjust", "allow_import": false }
          ],
          "attribute_definitions": [
            { "code": "full_charge", "subject_kind": "asset", "label": "Full charge (lb)", "value_type": "decimal", "scale": 2, "protected": false, "effective_dated": true },
            { "code": "refrigerant_type", "subject_kind": "asset", "label": "Refrigerant type", "value_type": "choice", "choices": ["R-410A", "R-22", "R-454B"],
              "protected": true, "effective_dated": true }
          ]
        }
        """;

    public static JsonArray RecordTypesOfManifest() => (JsonNode.Parse(Manifest)!["record_types"] as JsonArray)!;

    private static readonly SemaphoreSlim PackGate = new(1, 1);
    private static bool _registered;

    /// <summary>P1: the fixture pack row, its content version and its registered content (idempotent; once per test database).</summary>
    public static async Task EnsureTestPackAsync(TestDatabase fx)
    {
        await PackGate.WaitAsync();
        try
        {
            if (_registered) return;
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
                SELECT uuidv7(), 'test_pack', 'Test pack (QA fixture)', '1', 'installed', @a, @a WHERE NOT EXISTS (SELECT 1 FROM platform.pack WHERE code = 'test_pack')
                """, ("a", SystemActor.Id));
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.pack_content_version (id, pack_id, version, source_citation, effective_from, released_on, status, contents_summary, created_by, updated_by)
                SELECT uuidv7(), p.id, '1', 'Test source (QA fixture pack)', DATE '2027-01-04', DATE '2027-01-04', 'available',
                       'Record types, retention floors, transaction types and attribute definitions of the QA fixture pack', @a, @a
                FROM platform.pack p WHERE p.code = 'test_pack'
                  AND NOT EXISTS (SELECT 1 FROM platform.pack_content_version v WHERE v.pack_id = p.id AND v.version = '1')
                """, ("a", SystemActor.Id));

            var content = typeof(SystemSeeder).GetMethod("RegisterPackContentAsync", BindingFlags.Public | BindingFlags.Static,
                [typeof(NpgsqlConnection), typeof(string), typeof(Guid), typeof(CancellationToken)]);
            if (content is not null) await (Task)content.Invoke(null, [owner, Manifest, SystemActor.Id, CancellationToken.None])!;
            else await SystemSeeder.RegisterRecordTypesAsync(owner, RecordTypesOfManifest().ToJsonString(), SystemActor.Id);
            _registered = true;
        }
        finally
        {
            PackGate.Release();
        }
    }

    /// <summary>The test_pack id of the switch list (GET /packs/switches).</summary>
    public static async Task<string> PackIdAsync(ApiClient admin)
    {
        var list = await R9Calc.ListAsync(admin, V1 + "/packs/switches");
        var p = list.SingleOrDefault(x => (string?)x["code"] == PackCode);
        Assert.True(p is not null, "test_pack is listed by GET /packs/switches (fixture pack row, P1)");
        return (string)p!["packId"]!;
    }

    /// <summary>Switches test_pack on (organization scope, or one site) at <see cref="R9Clk.Now"/> through the existing pack switch route.</summary>
    public static async Task SwitchAsync(ApiClient admin, string state = "on", Guid? site = null, string reason = "Test pack programme starts (QA)")
    {
        var id = await PackIdAsync(admin);
        await R9Calc.OkAsync(await admin.PostAsync($"{V1}/packs/{id}/switch",
            new { scope = site is null ? "organization" : "site", siteId = site, state, reason }), $"switch test_pack {state}");
    }

    // ------------------------------------------------------------------------------------------- contexts

    /// <summary>A person signed in on the mutable-clock host whose authenticator secret is kept (P2).</summary>
    public sealed class Person(Guid id, string email, string name, ApiClient client, byte[] secret, long step)
    {
        public Guid Id { get; } = id;

        public string Email { get; } = email;

        public string Name { get; } = name;

        public ApiClient Client { get; } = client;

        public byte[] Secret { get; } = secret;

        public long LastStep { get; set; } = step;
    }

    /// <summary>A user of the role (by id) at <paramref name="sites"/> (none = all sites), signed in on the mutable host, secret kept, sessions kept.</summary>
    public static async Task<Person> PersonAsync(TestDatabase fx, R9Calc.Ctx x, Guid roleId, string who, params Guid[] sites)
    {
        var email = $"{who}.{R9Clk.Hex(8)}@{x.O.Org.Code}.test";
        var name = $"{who} {R9Clk.Hex(4)}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, roleId, sites.Length == 0 ? null : sites);
        var client = new ApiClient(R9Clk.Host(fx));
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email, password = fx.Password });
        var body = await ApiClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK && (string?)body["status"] == "mfa_enrolment_required", $"sign-in {email}: {(int)res.StatusCode} {body.ToJsonString()}");
        var ticket = (string)body["ticket"]!;
        var start = await ApiClient.JsonAsync(await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var step = Totp.StepAt(R9Clk.Now);
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, step) });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/confirm {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await R9Clk.KeepSessionsAsync(fx, x.Org);
        return new Person(id, email, name, client, secret, step);
    }

    public static async Task<Person> BaselinePersonAsync(TestDatabase fx, R9Calc.Ctx x, string baselineRole, string who, params Guid[] sites) =>
        await PersonAsync(fx, x, await fx.RoleIdAsync(x.Org, baselineRole), who, sites);

    /// <summary>P2: the second-factor code of the person at <see cref="R9Clk.Now"/>; a step already used is refused here (move Now first).</summary>
    public static string Code(Person p)
    {
        var step = Totp.StepAt(R9Clk.Now);
        Assert.True(step > p.LastStep, $"test set-up: a TOTP step is used once per person; move R9Clk.Now past {p.LastStep} first");
        p.LastStep = step;
        return Totp.Code(p.Secret, step);
    }

    /// <summary>
    /// The R2 organization (R9Clk ctx at <paramref name="at"/>, default the pack switch-on instant): test_pack registered (P1) and, unless
    /// <paramref name="packOn"/> is false, switched on for the organization at that instant. Site "Plant 1" of the entries is x.South.
    /// </summary>
    public static async Task<R9Calc.Ctx> OrgAsync(TestDatabase fx, string key, bool packOn = true, DateTimeOffset? at = null)
    {
        await EnsureTestPackAsync(fx);
        var x = await R9Clk.CtxAsync(fx, key, at ?? PackOn);
        if (packOn) await SwitchAsync(x.AdminA);
        return x;
    }

    /// <summary>A custom role "Records clerk" with the pack_records verbs (K525 area) and a person holding it at <paramref name="sites"/>.</summary>
    public static async Task<Person> ClerkAsync(TestDatabase fx, R9Calc.Ctx x, string who, Guid[] sites, params string[] verbs)
    {
        var perms = (verbs.Length == 0 ? ["view", "create", "edit", "sign"] : verbs).Select(v => "pack_records." + v).ToArray();
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Records clerk", perms);
        return await PersonAsync(fx, x, role, who, sites);
    }

    // ------------------------------------------------------------------------------------------- pack records (P3)

    public static Dictionary<string, object?> RecordBody(string typeCode, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null, Guid? location = null) => new()
    {
        ["recordTypeCode"] = typeCode, ["siteId"] = site, ["assetId"] = asset, ["locationNodeId"] = location, ["title"] = title, ["fields"] = fields,
    };

    public static Dictionary<string, object?> CaFields(string cause = "Seal worn", string? due = "2027-03-15", string? cost = null)
    {
        var f = new Dictionary<string, object?> { ["cause"] = cause, ["due"] = due };
        if (cost is not null) f["cost"] = cost;
        return f;
    }

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, PackRecords, body, op);

    public static async Task<JsonObject> CreateOkAsync(ApiClient c, Dictionary<string, object?> body, string what = "create pack record") => await R9Calc.OkAsync(await CreateAsync(c, body), what);

    /// <summary>"CA-nnnn" of the entries: a corrective action at x.South (Plant 1) created by <paramref name="c"/>.</summary>
    public static Task<JsonObject> CorrectiveActionAsync(ApiClient c, R9Calc.Ctx x, string title = "CA-0001", Dictionary<string, object?>? fields = null) =>
        CreateOkAsync(c, RecordBody(CorrectiveAction, x.South, title, fields ?? CaFields()), $"create {title}");

    public static async Task<JsonObject> GetAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"{PackRecords}/{id}"), $"GET pack record {id}");

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid id, Dictionary<string, object?> fields, int rowVersion) =>
        c.SendAsync(HttpMethod.Patch, $"{PackRecords}/{id}", new Dictionary<string, object?> { ["fields"] = fields, ["rowVersion"] = rowVersion });

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid id, string toStatus, string? reason = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{id}/status", new Dictionary<string, object?> { ["toStatus"] = toStatus, ["reason"] = reason });

    public static async Task<JsonObject> StatusOkAsync(ApiClient c, Guid id, string toStatus) => await R9Calc.OkAsync(await StatusAsync(c, id, toStatus), $"move {id} to {toStatus}");

    public static Dictionary<string, object?> SignBody(string meaning, string? password, string? code) => new()
    {
        ["meaning"] = meaning, ["password"] = password, ["secondFactorCode"] = code, ["credential"] = password, ["secondFactor"] = code,
    };

    public static Task<HttpResponseMessage> SignAsync(ApiClient c, Guid id, string meaning, string? password, string? code = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{id}/sign", SignBody(meaning, password, code));

    public static Task<HttpResponseMessage> ReopenAsync(ApiClient c, Guid id, string? reason = "Reopened to complete the root cause (QA)") =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{id}/reopen", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, Guid id, string? fieldCode, string? newValue, string? reason) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{id}/addenda", new Dictionary<string, object?> { ["fieldCode"] = fieldCode, ["newValue"] = newValue, ["reason"] = reason });

    public static async Task<JsonObject> EffectiveAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"{PackRecords}/{id}/effective"), "GET effective");

    public static string? Field(JsonObject record, string code) => R9Calc.S(record["fields"], code);

    public static int RowVersion(JsonObject record) => (int)record["rowVersion"]!;

    /// <summary>The 404 body (traceId removed) of an unknown pack record id.</summary>
    public static async Task<string> UnknownRecordBodyAsync(ApiClient c)
    {
        var body = await Inv.NotFoundBodyAsync(await c.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), "unknown pack record id");
        Assert.Contains(Problem404, body, StringComparison.Ordinal);
        return body;
    }

    /// <summary>The 404 body (traceId removed) of a create naming an unknown record type code.</summary>
    public static async Task<string> UnknownTypeCreateBodyAsync(ApiClient c, Guid site) =>
        await Inv.NotFoundBodyAsync(await CreateAsync(c, RecordBody("test_pack_no_such_type", site, "CA-X", CaFields())), "create with an unknown type");

    // ------------------------------------------------------------------------------------------- signature levels (PEN-14)

    public static string LevelsPath(string typeCode) => $"{RecordTypes}/{typeCode}/signature-levels";

    public static Task<HttpResponseMessage> SaveLevelAsync(ApiClient c, string typeCode, string level, string effectiveFrom, string? reason = "Customer audit asked for Part 11 style signing (QA)") =>
        R9Calc.OpPostAsync(c, LevelsPath(typeCode), new Dictionary<string, object?> { ["level"] = level, ["effectiveFrom"] = effectiveFrom, ["reason"] = reason });

    public static Task<HttpResponseMessage> ApproveLevelAsync(ApiClient c, string typeCode, Guid id) => R9Calc.OpPostAsync(c, $"{LevelsPath(typeCode)}/{id}/approve", new { });

    // ------------------------------------------------------------------------------------------- retention (PEN-15, PEN-16)

    public static Task<Guid> TypeIdAsync(TestDatabase fx, Guid org, string code) => fx.RecordTypeIdAsync(org, code);

    /// <summary>The existing propose route with the optional acknowledgment {reason} (PEN-15) and the anchor columns (PEN-16).</summary>
    public static Dictionary<string, object?> ProposalBody(Guid typeId, int value, string unit, string? ackReason = null, string? effectiveFrom = null, string basis = "company_policy",
        string? anchorKind = null, string? anchorEvent = null, string? anchorEventB = null, string? relation = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["recordTypeId"] = typeId, ["periodValue"] = value, ["periodUnit"] = unit, ["basis"] = basis, ["sourceCitation"] = "Customer retention policy (QA)",
            ["effectiveFrom"] = effectiveFrom, ["anchorKind"] = anchorKind, ["anchorEvent"] = anchorEvent, ["anchorEventB"] = anchorEventB, ["anchorLinkRelation"] = relation,
        };
        if (ackReason is not null) body["acknowledgment"] = new Dictionary<string, object?> { ["reason"] = ackReason };
        return body;
    }

    public static Task<HttpResponseMessage> ProposeAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Proposals, body, op);

    public static Task<HttpResponseMessage> ApproveProposalAsync(ApiClient c, Guid proposal) => R9Calc.OpPostAsync(c, $"{Proposals}/{proposal}/approve", null);

    /// <summary>The daily retention pass (the existing eligibility run, extended to resolve pending anchors, P2): <paramref name="times"/> concurrent calls.</summary>
    public static async Task PassAsync(ApiClient admin, DateTimeOffset at, int times = 1)
    {
        R9Clk.Now = at;
        var results = await Task.WhenAll(Enumerable.Range(0, times).Select(_ => admin.PostAsync(EligibilityRun, null)));
        foreach (var r in results) Assert.True(r.IsSuccessStatusCode, $"retention pass: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
    }

    /// <summary>(retain_until yyyy-MM-dd or null, status or null) of the record's one stamp.</summary>
    public static async Task<(string? Until, string? Status, long Count)> StampAsync(TestDatabase fx, Guid org, Guid record)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT to_char(retain_until, 'YYYY-MM-DD'), status FROM rules.retention_stamp WHERE record_id = @r", ("r", record)));
        return rows.Count == 0 ? (null, null, 0) : (rows[0].Split('|')[0], rows[0].Split('|')[1], rows.Count);
    }

    // ------------------------------------------------------------------------------------------- assets and attributes (PEN-17)

    /// <summary>An asset at <paramref name="site"/> (its own class and location), created through the API by the administrator.</summary>
    public static async Task<Guid> AssetAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string name, string tag, Guid? parent = null)
    {
        // Run 12 Gate 4 (flaky test fixed at root cause, F1096): 4 hex characters (65,536 names) collided on uq_asset_class_name when one
        // organization made several assets (R3InspectionRecordTests.SAF28_AC2 in b33_f_r12a); 12 hex characters make a collision negligible.
        var cls = await fx.ClassAsync(x.Org, "Appliance " + R9Clk.Hex(12));
        var loc = await fx.LocationAsync(x.Org, site, "Roof " + R9Clk.Hex(12));
        // Run 9 R2 (QA test fix): a child gets its own location, so the parent-location warning is acknowledged as the existing asset tests do
        // (AssetRecordTests: ack parent_other_location)
        // Run 15 R4 (disclosed amendment, F1672): 4 hex characters collided once among 25 assets of one organization (Run12 SAF17_Perf, tag already used); 8 make it negligible
        return await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, loc, name, tag + "-" + R9Clk.Hex(8).ToUpperInvariant(), parent: parent,
            ack: parent is null ? null : ["parent_other_location"]));
    }

    public static string AttributePath(Guid asset, string code) => $"{V1}/assets/{asset}/attributes/{code}";

    public static Task<HttpResponseMessage> PostAttributeAsync(ApiClient c, Guid asset, string code, string? value, string effectiveFrom, string editKind, string? reason = null, Guid? supersedesId = null) =>
        R9Calc.OpPostAsync(c, AttributePath(asset, code), new Dictionary<string, object?> { ["value"] = value, ["effectiveFrom"] = effectiveFrom, ["editKind"] = editKind, ["reason"] = reason, ["supersedesId"] = supersedesId });

    public static Task<JsonObject[]> HistoryAsync(ApiClient c, Guid asset, string code) => R9Calc.ListAsync(c, AttributePath(asset, code) + "/history");

    /// <summary>The value in force of <paramref name="code"/> on <paramref name="asOf"/> (GET /assets/{id}/attributes?asOf=).</summary>
    public static async Task<string?> ValueAtAsync(ApiClient c, Guid asset, string code, string asOf)
    {
        var rows = await R9Calc.ListAsync(c, $"{V1}/assets/{asset}/attributes?asOf={asOf}");
        var row = rows.SingleOrDefault(r => (string?)r["code"] == code || (string?)r["attributeCode"] == code);
        return row is null ? null : R9Calc.S(row, "value");
    }

    // ------------------------------------------------------------------------------------------- jobs and database

    /// <summary>The queued background jobs of the organization (the attribute.recompute kind, K518), run once on the mutable-clock job services.</summary>
    public static async Task RunQueuedAsync(Guid org, DateTimeOffset at)
    {
        R9Clk.Now = at;
        var sp = R9Clk.JobServices;
        var jobs = sp.GetService<OrganizationJobs>() ?? ActivatorUtilities.CreateInstance<OrganizationJobs>(sp);
        await jobs.RunQueuedAsync(org, CancellationToken.None);
    }

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) => fx.CountAsync(org, sql, p);

    /// <summary>An INSERT of every non-generated column of <paramref name="schema"/>.<paramref name="table"/> from a jsonb row (@j).</summary>
    public static async Task<string> InsertCopySqlAsync(TestDatabase fx, string schema, string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("s", schema), ("t", table));
        Assert.True(cols.Count > 0, $"{schema}.{table} exists");
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO {schema}.{table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::{schema}.{table}, @j::jsonb)";
    }

    /// <summary>A copy (new UUIDv7 id, then <paramref name="change"/>) of one row of <paramref name="schema"/>.<paramref name="table"/> of <paramref name="org"/>, read as the superuser.</summary>
    public static async Task<string> RowCopyAsync(TestDatabase fx, Guid org, string schema, string table, Action<JsonObject>? change = null, string where = "true",
        params (string Name, object? Value)[] p)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM {schema}.{table} t WHERE org_id = @o AND ({where}) LIMIT 1", [("o", org), .. p]);
        Assert.False(string.IsNullOrEmpty(text), $"a seeded row in {schema}.{table}");
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        change?.Invoke(o);
        return o.ToJsonString();
    }

    /// <summary>The audit rows of <paramref name="action"/> about <paramref name="entity"/>, old and new values and reason as one text.</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || coalesce(actor_id::text, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND (@e::uuid IS NULL OR entity_id = @e::uuid)
            """, ("a", action), ("e", entity)));
}
