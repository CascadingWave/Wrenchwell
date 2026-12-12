using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-49 (red first, PARTIAL; RR18, RR20, Run 12 S22/S42, Run 13 FL15; spec 2.4, 3.2): the leak_inspection record: the
/// certification must be true at signing, at least one method entry, a self-scope warning methods_do_not_locate when every method has
/// locates_leak false (stored, never blocking), parts not inspected categorised from ref_parts_not_inspected_categories, the named
/// technician (user_ref_requires_verb refrigerant.create) signs, lock on signing, addenda only, and the PM completion through
/// completion_sources. Date mapping (R14R5 V1): the stand-alone inspections keep the entry's 4 Mar of Y; with an active schedule (started
/// F + 2 = 26 Mar) the entries' "2027-03-04/05/14" are 4, 5 and 14 Apr of Y. QA seams beyond the R14R5 header: method codes electronic_detector
/// and sight_glass, part category codes under_ice and covered_by_ald (list item codes of spec 2.3), the leak_found entry {location, component},
/// the stored warning readable in the record JSON (GET /pack-records/{id}) before and after signing. The certification stamp
/// (technician_cert_stamp, prefill performer_qualification) is R6 (REF-60/61): R5 asserts only that the field reads blank, never an error.
/// </summary>
public sealed class RefrigerantR5Ref49Tests(TestDatabase fx)
{
    /// <summary>records.packsignature.signed rows of <paramref name="record"/>: the event is written on the signature id, its payload names pack_record_id (QA H23 seam fix).</summary>
    private Task<long> SignedRowsOfAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (new_value->>'pack_record_id' = @r OR entity_id = @g)",
            ("a", R2Pack.PackSignatureSigned), ("r", record.ToString()), ("g", record));

    private Task<string> SignedTextOfAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(new_value::text, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event
            WHERE action = @a AND (new_value->>'pack_record_id' = @r OR entity_id = @g)
            """, ("a", R2Pack.PackSignatureSigned), ("r", record.ToString()), ("g", record)));

    private static readonly DateOnly On = Date(3, 4);

    private async Task<(LW L, R2Pack.Person Tanya)> WorldAsync(string key)
    {
        var l = await LeakWorldAsync(fx, "5" + key);
        Now = T(On, 15);
        return (l, await TanyaAsync(fx, l));
    }

    [Fact] // REF-49-AC1: an unticked certification is 422 must_be_true naming inspected_all_visible_accessible and nothing locks; ticked, the signature succeeds, the record locks and records.packsignature.signed is written
    public async Task REF49_AC1_GivenUntickedCertification_WhenSigned_ThenRefusedThenLocked()
    {
        var (l, tanya) = await WorldAsync("49a1");
        var rec = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On, certified: false);
        var res = await SignRecAsync(fx, tanya, rec);
        await IsCodeAsync(res, 422, MustBeTrue, "the unticked certification");
        Assert.Contains("inspected_all_visible_accessible", await BodyAsync(res), StringComparison.Ordinal);
        Assert.Equal(0L, await LockedAsync(fx, l.Org, rec));
        var row = await R2Pack.GetAsync(tanya.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(tanya.Client, rec, new() { ["inspected_all_visible_accessible"] = true }, R2Pack.RowVersion(row)), "tick the certification");
        await SignRecOkAsync(fx, tanya, rec, 1, "Tanya signs the ticked inspection");
        Assert.Equal(1L, await LockedAsync(fx, l.Org, rec));
        Assert.Equal("final", await StatusOfAsync(fx, l.Org, rec));
        // QA H23 (disclosed seam fix, Developer relay): records.packsignature.signed is audited on the SIGNATURE id; the row is found by its payload pack_record_id
        Assert.True(await SignedRowsOfAsync(l.Org, rec) >= 1, "records.packsignature.signed naming the record in its payload pack_record_id");
        Assert.True(string.IsNullOrEmpty(await FieldAsync(fx, l.Org, rec, "technician_cert_stamp")), "R6 owns the stamp: blank (not stamped) in R5, never an error");
    }

    [Fact] // REF-49-AC2: only sight glass (locates_leak false): the warning methods_do_not_locate shows on the draft and is stored in the signed payload, the signature is allowed; with electronic detector added the warning is gone
    public async Task REF49_AC2_GivenSightGlassOnly_WhenShownAndSigned_ThenWarningStoredNotBlocking()
    {
        var (l, tanya) = await WorldAsync("49a2");
        var rec = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On, methods: ["sight_glass"]);
        Assert.Contains(MethodsWarning, (await R2Pack.GetAsync(tanya.Client, rec)).ToJsonString(), StringComparison.Ordinal);
        await SignRecOkAsync(fx, tanya, rec, 1, "the sight-glass-only inspection signs (warning only)");
        var signed = await R2Pack.GetAsync(tanya.Client, rec);
        var stored = signed.ToJsonString() + await SignedTextOfAsync(l.Org, rec) + await AuditTextAsync(fx, l.Org, R12Rec.Locked, rec); // QA H23: the signed row by payload pack_record_id (same seam as AC1)
        Assert.Contains(MethodsWarning, stored, StringComparison.Ordinal);

        var both = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On, methods: ["sight_glass", "electronic_detector"]);
        Assert.DoesNotContain(MethodsWarning, (await R2Pack.GetAsync(tanya.Client, both)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-49-AC3: a part "evaporator coil" under ice is accepted; a part with category "too heavy" (not in ref_parts_not_inspected_categories) is 422; the record with only the listed category signs
    public async Task REF49_AC3_GivenPartCategories_WhenSigned_ThenOnlyListedAccepted()
    {
        var (l, tanya) = await WorldAsync("49a3");
        var bad = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On);
        await R12Rec.CreatedAsync(await PartNotInspectedAsync(tanya.Client, bad, "evaporator coil", "under_ice", On), "under ice is in the list");
        var heavy = await PartNotInspectedAsync(tanya.Client, bad, "compressor base", "too_heavy", On);
        if (heavy.IsSuccessStatusCode)
        {
            var res = await SignRecAsync(fx, tanya, bad);
            Assert.True((int)res.StatusCode == 422 && (await BodyAsync(res)).Contains("category", StringComparison.Ordinal), $"the unlisted category is 422 at signing: {(int)res.StatusCode} {await BodyAsync(res)}");
            Assert.Equal(0L, await LockedAsync(fx, l.Org, bad));
        }
        else
        {
            Assert.Equal(422, (int)heavy.StatusCode);
            Assert.Contains("category", await BodyAsync(heavy), StringComparison.Ordinal);
        }

        var good = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On);
        await R12Rec.CreatedAsync(await PartNotInspectedAsync(tanya.Client, good, "evaporator coil", "under_ice", On), "under ice");
        await SignRecOkAsync(fx, tanya, good, 1, "the listed category signs");
    }

    [Fact] // REF-49-AC4: with an active schedule, an inspection dated tomorrow signed today is 422 pm_performed_date_in_future, the record stays draft, the PM cycle is unchanged and no completion event exists
    public async Task REF49_AC4_GivenFutureDate_WhenSigned_ThenRefusedNothingHalfSaved()
    {
        var s = await SchedWorldAsync(fx, "49a4");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        await StartedAsync(fx, s, marcus, Annual, s.F.AddDays(2));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        Now = T(Date(4, 5), 8);
        var rec = await InspectionDraftAsync(tanya.Client, s.L.W.Plant1, s.A, tanya.Id, Date(4, 5));
        Now = T(Date(4, 4), 15);
        await IsCodeAsync(await SignRecAsync(fx, tanya, rec), 422, PerformedFuture, "an inspection dated tomorrow");
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(inst, await LiveInstanceAsync(fx, s.Org, s.A, Annual));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, s.Org, inst.Id));
        Assert.Equal(0L, await AuditAsync(fx, s.Org, CycleCompletedByRecord));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, s.Org, rec));
    }

    [Fact] // REF-49-AC5: on the signed inspection an edit and a coordinator's reopen are 409 record_locked; an addendum with reason "location mislabelled" is accepted and dated, the original stays, the addendum event is written
    public async Task REF49_AC5_GivenLockedInspection_WhenEditedReopenedAmended_ThenAddendaOnly()
    {
        var (l, tanya) = await WorldAsync("49a5");
        // QA H23 (Developer decision list 15:10, REF49 AC5): reopen is an administrator's act on disk (POST /pack-records/{id}/reopen Requires
        // pack_records.administer) and the AC asserts the lock (409 record_locked), so the coordinator holds pack_records.administer (test role, F1410)
        var coord = await WithVerbsAsync(fx, l.W, "CoordAdm", [l.W.Plant1], [.. CoordinatorVerbs, "pack_records.administer"]);
        var rec = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On);
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(tanya.Client, rec, R12Rec.EntryBody("leak_found", new() { ["location"] = "Condenser coil row 3", ["component"] = "condenser" }, T(On, 10))),
            "a leak found");
        await SignRecOkAsync(fx, tanya, rec, 1, "Tanya signs");
        var row = await R2Pack.GetAsync(tanya.Client, rec);
        await IsCodeAsync(await R2Pack.PatchAsync(tanya.Client, rec, new() { ["inspection_date"] = Ds(On.AddDays(-1)) }, R2Pack.RowVersion(row)), 409, R12Rec.RecordLocked, "edit the locked inspection");
        // Developer (disclosed, F1445): a regulated sealed record keeps its established reopen answer record_sealed_regulated; either 409 lock code is
        // the lock the AC asserts (the record stays as it is: checked below)
        var reopen = await R2Pack.ReopenAsync(coord.Client, rec);
        var reopenBody = await reopen.Content.ReadAsStringAsync();
        Assert.True((int)reopen.StatusCode == 409 && (reopenBody.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || reopenBody.Contains("record_sealed_regulated", StringComparison.Ordinal)),
            "the coordinator reopens it: expected 409 record_locked or record_sealed_regulated, got " + (int)reopen.StatusCode + ": " + reopenBody);
        var add = await R2Pack.AddendumAsync(tanya.Client, rec, null, "Leak was on condenser coil row 4", "location mislabelled");
        Assert.True(add.IsSuccessStatusCode, $"the addendum is accepted: {(int)add.StatusCode} {await BodyAsync(add)}");
        Assert.Equal(Ds(On), await FieldAsync(fx, l.Org, rec, "inspection_date"));
        Assert.Contains("Condenser coil row 3", string.Join(" ", await EntryRowsAsync(fx, l.Org, rec, "leak_found")), StringComparison.Ordinal);
        // spec 3.2 names records.packrecord.addendum_added; the Run 9 event on disk is records.packaddendum.added (either, finding)
        // QA H23 (disclosed seam fix, as AC1): the addendum event is audited on the addendum row; it is found by the record id in its payload
        Assert.True(await AuditNamingAsync5(fx, l.Org, AddendumAdded, rec) + await AuditNamingAsync5(fx, l.Org, R2Pack.PackAddendumAdded, rec) >= 1, "the addendum event naming the record");
    }

    [Fact] // REF-49-AC6: a draft naming Pat (no refrigerant.create) as technician is 422 user_ref_requires_verb; an AI source signing is 403 regulated_action_person_only with records.regulatedaction.refused; Bravo gets the unknown-id 404; NC1 Tanya reads 200, NC2 Tanya signs a valid draft 200
    public async Task REF49_AC6_GivenWrongSignerAiAndBravo_WhenSavingSigningOpening_ThenRefused()
    {
        var (l, tanya) = await WorldAsync("49a6");
        var pat = await WithVerbsAsync(fx, l.W, "Pat", [l.W.Plant1], "refrigerant.view", "assets.view", "pack_records.view", "pack_records.sign");
        await IsCodeAsync(await NewRecAsync(tanya.Client, InspectionRecType, l.W.Plant1, l.A, InspectionFields(l.A, pat.Id, On)), 422, UserRefVerb, "Pat named as the technician");

        var rec = await InspectionDraftAsync(tanya.Client, l.W.Plant1, l.A, tanya.Id, On);
        var before = await AuditAsync(fx, l.Org, RegulatedRefused);
        var ex = await R12Rec.InvokeAsync(l.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RecordSignatureService", "SignAsync", new { slotNo = 1, password = "not-used" }, [rec]);
        Assert.True(Is403(ex, PersonOnly), "the AI source is refused regulated_action_person_only: " + R12Rec.Show(ex));
        Assert.Equal(before + 1, await AuditAsync(fx, l.Org, RegulatedRefused));
        Assert.Equal(0L, await LockedAsync(fx, l.Org, rec));

        var bravo = await BravoWorldAsync(fx, "49a6");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{rec}"), "Bravo opens the inspection");

        await R2Pack.GetAsync(tanya.Client, rec); // NC1
        await SignRecOkAsync(fx, tanya, rec, 1, "NC2: Tanya signs the valid draft");
    }

    [Fact] // REF-49-AC7: a draft dated 4 Apr recorded by the coordinator on 14 Apr (past the late margin, with a reason), Tanya's sign sent five times: one locked record, one completed_by_record, replays 409, late_entry true, the next due from 4 Apr
    public async Task REF49_AC7_GivenLateDraft_WhenSignSentFiveTimes_ThenOneCompletion()
    {
        var s = await SchedWorldAsync(fx, "49a7");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        await StartedAsync(fx, s, marcus, Annual, s.F.AddDays(2));
        Now = T(Date(4, 14), 9);
        var rec = await InspectionDraftAsync(marcus.Client, s.L.W.Plant1, s.A, tanya.Id, Date(4, 4), lateReason: "Paper inspection sheet handed in late by the contractor");
        Now = T(Date(4, 14), 15);
        await R9Calc.OkAsync(await SignRecAsync(fx, tanya, rec), "the first sign");
        for (var i = 0; i < 4; i++)
        {
            var again = await SignRecAsync(fx, tanya, rec);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        Assert.Equal(1L, await LockedAsync(fx, s.Org, rec));
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, CycleCompletedByRecord, rec));
        Assert.Equal("true", await FieldAsync(fx, s.Org, rec, "late_entry"));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        Assert.Equal([Ds(Date(4, 4)), Ds(Date(4, 4).AddMonths(12))], [inst.LastCompletion, inst.HardMax]);
        Assert.Equal(1L, await CompletedCyclesAsync(fx, s.Org, inst.Id));
    }
}
