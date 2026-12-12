using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-20 signature slots and order (AC1 to AC7) and PEN-26 separation of duties as data (AC1 to AC6), red first. Slot rules are pack
/// data (R2Pack.Manifest P6 / R3Sig Q1), materialized at switch-on into app.signature_slot_rule. Signing: R3Sig Q2. People are signers holding
/// the pack_records verbs at South; "Eli", "Sam", "Dana" of the entries carry a random suffix (their printed name is asserted by value).
/// QA readings: the 20 repetitions of the concurrency scenarios use 20 fresh records in one organization (each repetition independent); the
/// slot-rule list is GET /signing/slot-rules?recordType= (pack_records.view).
/// </summary>
public sealed class R3SlotsTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Eli, R2Pack.Person Sam)> TeamAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        return (x, await SignerAsync(fx, x, "Dana"), await SignerAsync(fx, x, "Eli"), await SignerAsync(fx, x, "Sam"));
    }

    // ============================================================================ PEN-20

    [Fact] // PEN-20-AC1: Eli signs slot 2 of an unsigned record at 10:05: 409 signature_slot_out_of_order "Slot 1 (Author, authored) must be signed first.", no row, a records.signature.refused row carrying the slot number
    public async Task PEN20_AC1_GivenNoSignatures_WhenSlot2Signed_Then409NamingSlot1()
    {
        var (x, dana, eli, _) = await TeamAsync("p20-ac1");
        var rec = await SlottedAsync(dana.Client, x);
        Now = Day16(10, 5);
        await R9Calc.RefusedAsync(await SignAsync(fx, eli, rec, 2), 409, OutOfOrder, Slot1First, "slot 2 first");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
        Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, Refused, rec));
        var text = await AuditTextAboutAsync(fx, x.Org, Refused, rec);
        Assert.Contains(OutOfOrder, text, StringComparison.Ordinal);
        Assert.Matches("\"slot(No|_no)\"\\s*:\\s*2", text);
    }

    [Fact] // PEN-20-AC2: Dana signs slot 1 at 10:12, Eli slot 2 at 10:20 (stored slot 2, meaning reviewed); on a second record Dana slot 1 then Sam slot 3 is refused naming slot 2
    public async Task PEN20_AC2_GivenSlot1Signed_WhenSlot2ThenSkippingSlot2_ThenStoredThenRefused()
    {
        var (x, dana, eli, sam) = await TeamAsync("p20-ac2");
        var rec = await SlottedAsync(dana.Client, x, "CA-A");
        var other = await SlottedAsync(dana.Client, x, "CA-B");
        Now = Day16(10, 12);
        await SignOkAsync(fx, dana, rec, 1);
        Now = Day16(10, 20);
        var s2 = await SignOkAsync(fx, eli, rec, 2);
        Assert.Equal(2, (int?)s2["slotNo"]);
        Assert.Equal("reviewed", R9Calc.S(s2, "meaning"));
        Assert.Contains(await SigRowsAsync(fx, x.Org, rec), r => r.StartsWith($"2|{eli.Id}|", StringComparison.Ordinal));

        await SignOkAsync(fx, dana, other, 1);
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, other, 3), 409, OutOfOrder, "Slot 2 (Reviewer, reviewed) must be signed first.", "slot 3 skipping slot 2");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, other, 3));
    }

    [Fact] // PEN-20-AC3: the meaning list holds the six system values plus reviewed, responsible, authored after switch-on; a slot-2 signature naming "approved" is 422 signature_meaning_not_allowed and stores nothing
    public async Task PEN20_AC3_GivenPackMeanings_WhenRequestNamesOtherMeaning_Then422()
    {
        var (x, dana, eli, _) = await TeamAsync("p20-ac3");
        var codes = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT v.code FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id WHERE l.name = 'Signature meaning' ORDER BY v.code
            """));
        foreach (var code in new[] { "completed", "inspected", "verified", "approved", "acknowledged", "returned_to_service", "reviewed", "responsible", "authored" }) Assert.Contains(code, codes);
        var rec = await SlottedAsync(dana.Client, x);
        await SignOkAsync(fx, dana, rec, 1);
        await R9Calc.RefusedAsync(await SignAsync(fx, eli, rec, 2, meaning: "approved"), 422, MeaningNotAllowed, null, "meaning other than the slot's");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 2));
    }

    private const string BadManifest = """
        {
          "pack_code": "test_pack_badslots", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, invalid slots)",
          "record_types": [
            { "code": "test_pack_badslots_note", "name": "Bad slots note (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "test_pack_badslots", "signature_level": "simple",
              "fields_schema": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] }
          ],
          "signature_slot_rules": [
            { "record_type": "test_pack_badslots_note", "slot_no": 1, "label": "Author", "meaning": "no_such_meaning", "signer_role": "completer", "required": true, "signer_mode": "single", "excluded_sets": [] },
            { "record_type": "test_pack_badslots_note", "slot_no": 3, "label": "Approver", "meaning": "approved", "signer_role": "approver", "required": true, "signer_mode": "single", "excluded_sets": [] }
          ]
        }
        """;

    [Fact] // PEN-20-AC3: a pack whose slot rules name a meaning missing from the list and slots 1 and 3 without 2 is refused (registration, or switch-on 422 slot_rule_invalid) and stores no slot rule
    public async Task PEN20_AC3_GivenInvalidSlotRules_WhenRegisteredOrSwitchedOn_ThenSlotRuleInvalidAndNothingStored()
    {
        var x = await OrgAsync(fx, "p20-ac3bad");
        var registered = await ExtraPackAsync(fx, "test_pack_badslots", BadManifest);
        if (registered)
        {
            var res = await SwitchPackAsync(x.AdminA, "test_pack_badslots", "on");
            await R9Calc.RefusedAsync(res, 422, SlotRuleInvalid, null, "switch on a pack with invalid slot rules");
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = 'test_pack_badslots_note'
            """));
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.signature_slot_rule") >= 3, "control: test_pack's valid slot rules were stored for this organization");
    }

    [Fact] // PEN-20-AC4: a B user lists slot rules (only B's rows) and reads A's record slots (same 404 as a random id); B's signing attempt on A's record stores nothing
    public async Task PEN20_AC4_GivenOtherOrganization_WhenListingAndSigning_ThenOwnRowsAnd404()
    {
        var (a, dana, _, _) = await TeamAsync("p20-ac4a");
        var rec = await SlottedAsync(dana.Client, a);
        var b = await OrgAsync(fx, "p20-ac4b");
        var bUser = await SignerAsync(fx, b, "Bert");
        var aIds = (await fx.AsAppAsync(a.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.signature_slot_rule"))).ToHashSet();
        var listed = await R9Calc.ListAsync(bUser.Client, $"{SlotRules}?recordType={Slotted}");
        Assert.Equal(3, listed.Length);
        Assert.DoesNotContain(listed, r => aIds.Contains(R9Calc.S(r, "id") ?? string.Empty));
        var unknown = await Inv.NotFoundBodyAsync(await bUser.Client.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/signature-slots"), "unknown record slots");
        Assert.Contains(Problem404, unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await bUser.Client.GetAsync($"{PackRecords}/{rec}/signature-slots"), "B reads A's slots"));
        Assert.Equal(HttpStatusCode.NotFound, (await SignAsync(fx, bUser, rec, 1, version: 1)).StatusCode);
        Assert.Equal(0L, await SigCountAsync(fx, a.Org, rec));
    }

    [Fact] // NC1 (PEN-20-AC4): A's user sees A's three slots of the record (Author, Reviewer, Approver), all open or blocked by order
    public async Task NC1_PEN20_AC4_GivenOwnUser_WhenReadingSlots_ThenThreeSlots()
    {
        var (a, dana, _, _) = await TeamAsync("p20-ac4nc");
        var rec = await SlottedAsync(dana.Client, a);
        var slots = await SlotsAsync(dana.Client, rec);
        Assert.Equal(["Author", "Reviewer", "Approver"], slots.OrderBy(s => (int)s["slotNo"]!).Select(s => R9Calc.S(s, "label")).ToArray());
        Assert.Equal(["authored", "reviewed", "approved"], slots.OrderBy(s => (int)s["slotNo"]!).Select(s => R9Calc.S(s, "meaning")).ToArray());
    }

    [Fact] // PEN-20-AC5: the switch-on wrote one records.slotrule.registered per rule (3 for the slotted type, ids not text); the AC1 refusal row is in the refusal's transaction and carries ids and the code, no person text
    public async Task PEN20_AC5_GivenSwitchOn_WhenAuditRead_ThenOneRegisteredRowPerRule()
    {
        var (x, dana, eli, _) = await TeamAsync("p20-ac5");
        var rules = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT s.id::text FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = @t", ("t", Slotted)));
        Assert.Equal(3, rules.Count);
        foreach (var id in rules) Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, SlotRuleRegistered, Guid.Parse(id)));
        var rec = await SlottedAsync(dana.Client, x);
        await R9Calc.RefusedAsync(await SignAsync(fx, eli, rec, 2), 409, OutOfOrder, null, "refusal");
        var text = await AuditTextAboutAsync(fx, x.Org, Refused, rec);
        Assert.DoesNotContain(eli.Name, text, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Password, text, StringComparison.Ordinal);
    }

    [Fact] // PEN-20-AC5 / RS audit: with records.signature.refused refused at the database, the refusal still answers 409 but no refused row is left half-written; with records.signature.signed refused, a signing stores no signature (same transaction)
    public async Task PEN20_AC5_GivenForcedAuditFailure_WhenSigning_ThenNoSignatureRow()
    {
        var (x, dana, _, _) = await TeamAsync("p20-ac5f");
        var rec = await SlottedAsync(dana.Client, x);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Signed, () => SignAsync(fx, dana, rec, 1));
        Assert.False(res.IsSuccessStatusCode, $"signing with the signed audit refused must fail: {(int)res.StatusCode}");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
        Now = Now.AddMinutes(1);
        await SignOkAsync(fx, dana, rec, 1, what: "control: signing succeeds once the audit write is allowed");
    }

    [Fact] // PEN-20-AC6: slot 1 (Dana) and slot 2 (Eli) submitted at the same instant on 20 fresh records: slot 2 is stored only when slot 1 committed first (else 409 out of order); no record ends with slot 2 signed and slot 1 empty
    public async Task PEN20_AC6_GivenParallelSlot1AndSlot2_WhenRepeated20Times_ThenNeverSlot2WithoutSlot1()
    {
        var (x, dana, eli, _) = await TeamAsync("p20-ac6");
        for (var i = 0; i < 20; i++)
        {
            var rec = await SlottedAsync(dana.Client, x, $"CA-RACE-{i:00}");
            var v = await VersionAsync(dana.Client, rec);
            var b1 = SigBody(1, v, fx.Password, null);
            var b2 = SigBody(2, v, fx.Password, null);
            var results = await Task.WhenAll(PostSigAsync(dana.Client, rec, b1), PostSigAsync(eli.Client, rec, b2));
            Assert.True(results[0].IsSuccessStatusCode, $"run {i}: slot 1 is always accepted: {(int)results[0].StatusCode}");
            Assert.True(results[1].IsSuccessStatusCode || (int)results[1].StatusCode == 409, $"run {i}: slot 2 stored or 409: {(int)results[1].StatusCode}");
            var rows = await SigRowsAsync(fx, x.Org, rec);
            Assert.False(rows.Any(r => r.StartsWith("2|", StringComparison.Ordinal)) && !rows.Any(r => r.StartsWith("1|", StringComparison.Ordinal)), $"run {i}: slot 2 without slot 1");
            Assert.True(rows.Count == (results[1].IsSuccessStatusCode ? 2 : 1), $"run {i}: rows {string.Join(";", rows)}");
        }
    }

    [Fact] // PEN-20-AC7: an owner-context UPDATE of a rule in force (meaning_id) is refused WW001; the existing signature keeps its slot_rule_id
    public async Task PEN20_AC7_GivenRuleInForce_WhenOwnerUpdatesMeaning_ThenWW001AndSignatureKeepsRule()
    {
        var (x, dana, _, _) = await TeamAsync("p20-ac7");
        var rec = await SlottedAsync(dana.Client, x);
        await SignOkAsync(fx, dana, rec, 1);
        var rule = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT slot_rule_id FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        // the probe runs as ww_app in the organization's context inside a transaction (rolled back): ww_app holds UPDATE and the policy
        // admits the row, so the WW001 freeze trigger is what refuses (the owner role sees no row under FORCE RLS, and a savepoint needs a
        // transaction); the meaning really changes (to an unknown id: the BEFORE trigger answers before the foreign key is checked)
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.signature_slot_rule SET meaning_id = uuidv7() WHERE id = @i", ("i", rule)));
        Assert.True(ex?.SqlState == "WW001", $"a rule in force is frozen: {ex?.SqlState} {ex?.MessageText}");
        Assert.Equal(rule, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT slot_rule_id FROM app.record_signature WHERE pack_record_id = @r", ("r", rec))));
    }

    // ============================================================================ PEN-26

    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Eli, R2Pack.Person Sam, Guid Rec)> InspectionAsync(string key, string procedure = "SOP-114")
    {
        var (x, dana, eli, sam) = await TeamAsync(key);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ProcAuth, new { procedureRef = procedure, userId = sam.Id, basis = "authorized", effectiveFrom = "2027-01-01" }), "authorize Sam on " + procedure);
        var rec = await RecordAsync(dana.Client, x, Periodic, "PI-0114", new() { ["procedure_ref"] = procedure });
        return (x, dana, eli, sam, rec);
    }

    [Fact] // PEN-26-AC1: Sam, authorized on SOP-114, signs the Inspector slot: 403 signature_separation_of_duties with the fixed text, nothing stored, refused audit with reason procedure_user; Eli (not authorized, not the performer) signs it
    public async Task PEN26_AC1_GivenProcedureUser_WhenSigningInspectorSlot_Then403AndEliSigns()
    {
        var (x, dana, eli, sam, rec) = await InspectionAsync("p26-ac1");
        Now = Day16(10);
        await SignOkAsync(fx, dana, rec, 1);
        Now = Day16(10, 20);
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 2), 403, SoD, "You are authorized on this procedure and cannot sign this inspection.", "procedure user on slot 2");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 2));
        Assert.Contains("procedure_user", await AuditTextAboutAsync(fx, x.Org, Refused, rec), StringComparison.Ordinal);
        await SignOkAsync(fx, eli, rec, 2, what: "Eli signs slot 2");
    }

    [Fact] // PEN-26-AC2: Dana (signed slot 1, the performer) is refused slot 2 (performer) and slot 3 (earlier_signer) with the matching reason codes; Sam's colleague in neither set signs slot 3; Dana signs slot 6 (empty set)
    public async Task PEN26_AC2_GivenPerformerAndEarlierSigner_WhenSigning_ThenRefusedByReason()
    {
        var (x, dana, eli, _, rec) = await InspectionAsync("p26-ac2");
        var tara = await SignerAsync(fx, x, "Tara");
        await SignOkAsync(fx, dana, rec, 1);
        var p2 = await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 2), 403, SoD, null, "performer on slot 2");
        Assert.Contains("performer", p2, StringComparison.Ordinal);
        await SignOkAsync(fx, eli, rec, 2);
        var p3 = await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 3), 403, SoD, null, "earlier signer on slot 3");
        Assert.Contains("earlier_signer", p3, StringComparison.Ordinal);
        await SignOkAsync(fx, tara, rec, 3, what: "a user in neither set signs slot 3");
        await SignOkAsync(fx, dana, rec, 6, what: "a slot with an empty set allows Dana");
    }

    [Fact] // PEN-26-AC3 (refusals): Sam blocked on slot 4 without a reason (403 signature_separation_of_duties); a reason under 10 characters is 422 signature_override_reason_required; nothing stored, no notice
    public async Task PEN26_AC3_GivenBlockedSigner_WhenNoOrShortReason_ThenRefusedAndNoNotice()
    {
        var (x, dana, eli, sam, rec) = await InspectionAsync("p26-ac3");
        var supervisor = await fx.CreateUserAsync(x.Org, "Sue Supervisor", $"sue.{Hex(8)}@{x.O.Org.Code}.test", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Supervisor, [x.South]);
        await SignOkAsync(fx, dana, rec, 1);
        await SignOkAsync(fx, eli, rec, 2);
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 4), 403, SoD, null, "blocked on slot 4");
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 4, overrideReason: "Too short"), 422, OverrideReasonRequired, null, "reason under 10 characters");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 4));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, "signature.sod_override", supervisor));
    }

    [Fact] // PEN-26-AC3: with a 10+ character reason slot 4 (override allowed, notice Supervisor) is signed: reason stored, records.separation.overridden, one notice to the Supervisor (not repeated by a second attempt); slot 5 (no override) stays 403 signature_override_not_allowed
    public async Task PEN26_AC3_GivenAllowedOverride_WhenReasonGiven_ThenSignedAuditedAndOneNotice()
    {
        var (x, dana, eli, sam, rec) = await InspectionAsync("p26-ac3b");
        var supervisor = await fx.CreateUserAsync(x.Org, "Sue Supervisor", $"sue.{Hex(8)}@{x.O.Org.Code}.test", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Supervisor, [x.South]);
        await SignOkAsync(fx, dana, rec, 1);
        await SignOkAsync(fx, eli, rec, 2);
        const string reason = "Only qualified inspector on shift";
        var signed = await R9Calc.OkAsync(await SignAsync(fx, sam, rec, 4, overrideReason: reason), "override slot 4");
        Assert.Equal(reason, R9Calc.S(signed, "overrideReason"));
        Assert.Equal(reason, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT override_reason FROM app.record_signature WHERE pack_record_id = @r AND slot_no = 4", ("r", rec))));
        Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, SodOverridden, rec));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "signature.sod_override", supervisor));
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 4, overrideReason: reason), 409, AlreadySigned, null, "second attempt on slot 4");
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "signature.sod_override", supervisor));

        await R9Calc.RefusedAsync(await SignAsync(fx, sam, rec, 5, overrideReason: reason), 403, OverrideNotAllowed, null, "slot 5 has no override");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 5));
    }

    [Fact] // PEN-26-AC4: a work order whose completer tries to verify is refused wo_separation_of_duties as before, and no slot rule is read for the work order (no rule rows exist for work-order record types)
    public async Task PEN26_AC4_GivenWorkOrderCompleterVerifying_WhenCloseout_ThenWom29Unchanged()
    {
        var x = await OrgAsync(fx, "p26-ac4");
        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code LIKE 'work_order%'
            """));
        // the WOM-29 refusal itself is covered unchanged by Run 3 R4 VerificationTests (Gate 4 regression); here: the closeout service never names a slot rule
        var src = RepoFile("backend", "src", "Wrenchwell.Modules.Work", "CloseoutService.cs");
        Assert.DoesNotContain("signature_slot_rule", src, StringComparison.Ordinal);
        Assert.DoesNotContain("SeparationRules", src, StringComparison.Ordinal);
        Assert.Contains("wo_separation_of_duties", RepoFile("backend", "src", "Wrenchwell.Modules.Work.Contracts", "CloseoutContracts.cs"), StringComparison.Ordinal);
    }

    [Fact] // PEN-26-AC5: B's rule uses only B's authorizations (A's Sam authorization never blocks B's user on SOP-114); A's authorization id answers 404 for B on read and end; NC: Sam in A is still blocked
    public async Task PEN26_AC5_GivenOtherOrganizationAuthorizations_WhenSigning_ThenOwnDataOnly()
    {
        var (a, adana, aeli, asam, arec) = await InspectionAsync("p26-ac5a");
        var aAuth = R9Calc.Id((await R9Calc.ListAsync(a.AdminA, $"{ProcAuth}?procedureRef=SOP-114")).Single(r => R9Calc.G(r, "userId") == asam.Id));
        var (b, bdana, beli, bsam, brec) = await InspectionAsync("p26-ac5b");
        var bOther = await SignerAsync(fx, b, "Bo");
        await SignOkAsync(fx, bdana, brec, 1);
        await SignOkAsync(fx, bOther, brec, 2, what: "B's user, not authorized in B, signs slot 2 (A's data never blocks)");
        Assert.DoesNotContain(await R9Calc.ListAsync(b.AdminA, $"{ProcAuth}?procedureRef=SOP-114"), r => R9Calc.G(r, "id") == aAuth);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(b.AdminA, $"{ProcAuth}/{aAuth}/end", new { effectiveTo = "2027-02-01" })).StatusCode);
        await SignOkAsync(fx, adana, arec, 1);
        await R9Calc.RefusedAsync(await SignAsync(fx, asam, arec, 2), 403, SoD, null, "NC: Sam in A is still blocked");
        _ = (aeli, beli, bsam);
    }

    [Fact] // PEN-26-AC6: two parallel override submissions by Sam for slot 4 and a replay of one: one signature (the other 409 signature_already_signed), exactly one notice, the replay returns the stored signature
    public async Task PEN26_AC6_GivenParallelOverrides_WhenSubmitted_ThenOneSignatureOneNoticeReplayStored()
    {
        var (x, dana, eli, sam, rec) = await InspectionAsync("p26-ac6");
        var supervisor = await fx.CreateUserAsync(x.Org, "Sue Supervisor", $"sue.{Hex(8)}@{x.O.Org.Code}.test", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Supervisor, [x.South]);
        await SignOkAsync(fx, dana, rec, 1);
        await SignOkAsync(fx, eli, rec, 2);
        var v = await VersionAsync(sam.Client, rec);
        var body = SigBody(4, v, fx.Password, null, overrideReason: "Only qualified inspector on shift");
        var op1 = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(PostSigAsync(sam.Client, rec, body, op1), PostSigAsync(sam.Client, rec, body, Guid.NewGuid().ToString()));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, results.Count(r => (int)r.StatusCode == 409));
        Assert.Equal(1L, await SigCountAsync(fx, x.Org, rec, 4));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "signature.sod_override", supervisor));
        var stored = await SigIdAsync(fx, x.Org, rec, 4);
        if (results[0].IsSuccessStatusCode)
        {
            var replay = await R9Calc.OkAsync(await PostSigAsync(sam.Client, rec, body, op1), "replay");
            Assert.Equal(stored, R9Calc.Id(replay));
        }

        Assert.Equal(1L, await SigCountAsync(fx, x.Org, rec, 4));
    }
}
