using System.Net;
using System.Text.Json.Nodes;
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
/// Run 14 R5, REF-51 (red first, PARTIAL; RR19; spec 2.4 leak_inspection, 4 SignPreconditions): a part_not_inspected entry of category
/// covered_by_ald naming an ALD is checked at the final signature by the layout precondition entry_requires_current: a coupling active on the
/// INSPECTION date (as-of read) whose units include the named ALD, and every PM of the content relief_requires (shipped audit and
/// calibration) not past its hard-maximum due on that date (read from history, not today). Refusals are 422 ald_not_current (naming the
/// lapsed PM and its date) or ald_not_linked_on_date, audited records.signature.refused in their own unit; acceptance lists the ALD and the
/// currency dates in the signed payload (records.packsignature.signed). QA seams beyond the R14R5 header: the covered_by_ald category code is
/// covered_by_ald; the ALD history is built by signed audit and calibration records whose performed dates are before the scenario day (late
/// entries carry late_reason). Dates: install Y-2-11-01, coupling from Y-1-05-01 (V1).
/// </summary>
public sealed class RefrigerantR5Ref51Tests(TestDatabase fx)
{
    private const string Covered = "covered_by_ald";
    private const string LateReason = "Entered from the paper service log";

    private sealed record Relief(LW L, Guid Ald, R2Pack.Person Tanya);

    private async Task<Guid> AldRecAsync(Relief r, string type, DateOnly on, DateTimeOffset now)
    {
        Now = now;
        var fields = AldRecordFields(r.Ald, r.Tanya.Id, on);
        fields["late_reason"] = LateReason;
        var rec = await NewRecOkAsync(r.Tanya.Client, type, r.L.W.Plant1, r.Ald, fields, $"the {type} of {Ds(on)}");
        await SignRecOkAsync(fx, r.Tanya, rec, 1, $"{r.Tanya.Name} signs the {type} of {Ds(on)}");
        return rec;
    }

    /// <summary>The world: RC-204 (the leak world appliance), ALD-7 installed Y-2-11-01 coupled to RC-204 from Y-1-05-01, audit and calibration signed on the given dates.</summary>
    private async Task<Relief> ReliefWorldAsync(string key, DateOnly audit, DateOnly calibration, string? couplingTo = null, bool alsoPlant2 = false)
    {
        var l = await LeakWorldAsync(fx, "5" + key, alsoPlant2: alsoPlant2);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        await R12Rec.CreatedAsync(await CoverAsync(fx, l.Dana, l.Org, ald, l.A, Ds(Date(5, 1, -1)), couplingTo), "ALD-7 covers RC-204");
        var r = new Relief(l, ald, await TanyaAsync(fx, l));
        var first = audit < calibration ? (AldAuditType, audit) : (AldCalibrationType, calibration);
        var second = audit < calibration ? (AldCalibrationType, calibration) : (AldAuditType, audit);
        await AldRecAsync(r, first.Item1, first.Item2, T(Max(first.Item2, Date(1, 3)), 15));
        await AldRecAsync(r, second.Item1, second.Item2, T(Max(second.Item2, Date(1, 3)), 16));
        return r;
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    /// <summary>Tanya's inspection draft of RC-204 dated <paramref name="on"/> (Now = <paramref name="now"/>) with a covered-by-ALD part naming <paramref name="ald"/>.</summary>
    private async Task<Guid> ReliefDraftAsync(Relief r, DateOnly on, DateTimeOffset now, Guid? ald = null, string? lateReason = null)
    {
        Now = now;
        var rec = await InspectionDraftAsync(r.Tanya.Client, r.L.W.Plant1, r.L.A, r.Tanya.Id, on, lateReason: lateReason);
        await R12Rec.CreatedAsync(await PartNotInspectedAsync(r.Tanya.Client, rec, "evaporator section", Covered, on, ald ?? r.Ald), "the covered-by-ALD part");
        return rec;
    }

    private Task<string> SignedTextAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(new_value::text, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')
            """, ("a", R2Pack.PackSignatureSigned), ("r", record), ("t", record.ToString())));

    [Fact] // REF-51-AC1: RC-204 coupled to ALD-7 from 2026-05-01, audit 2027-02-01, calibration 2027-02-10, inspection 2027-03-04 with "evaporator section" covered by ALD naming ALD-7: the signature succeeds, the signed payload lists ALD-7 with both currency dates, the appliance's own inspection schedule is unchanged
    public async Task REF51_AC1_GivenBothCurrent_WhenSigned_ThenReliefAccepted()
    {
        var r = await ReliefWorldAsync("1a1", Date(2, 1), Date(2, 10));
        var instances = (await BandInstancesAsync(fx, r.L.Org, r.L.A, Quarterly)).Count + (await BandInstancesAsync(fx, r.L.Org, r.L.A, Annual)).Count;
        var rec = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 15));
        await SignRecOkAsync(fx, r.Tanya, rec, 1, "Tanya signs the inspection with relief");
        Assert.Equal(1L, await LockedAsync(fx, r.L.Org, rec));
        var text = await SignedTextAsync(r.L.Org, rec);
        Assert.Contains(r.Ald.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(2, 1)), text, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(2, 10)), text, StringComparison.Ordinal);
        Assert.Equal(instances, (await BandInstancesAsync(fx, r.L.Org, r.L.A, Quarterly)).Count + (await BandInstancesAsync(fx, r.L.Org, r.L.A, Annual)).Count);
        Assert.Equal(0L, await LiveFlagAsync(fx, r.L.Org, r.L.A, FlagQuarterly) + await LiveFlagAsync(fx, r.L.Org, r.L.A, FlagAnnual));
    }

    [Fact] // REF-51-AC2: the last calibration 2026-02-09 (hard max passed 2027-02-09), audit current, inspection 2027-03-04: 422 ald_not_current names "calibration overdue since 2027-02-09", the record stays draft, one records.signature.refused row; re-listed as "otherwise inaccessible" the signature succeeds
    public async Task REF51_AC2_GivenCalibrationLapsed_WhenSigned_ThenRefusedThenRelisted()
    {
        var r = await ReliefWorldAsync("1a2", Date(2, 1), Date(2, 9, -1));
        var rec = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 15));
        var before = await AuditAsync(fx, r.L.Org, SignatureRefused);
        var res = await SignRecAsync(fx, r.Tanya, rec);
        await IsCodeAsync(res, 422, AldNotCurrent, "a lapsed calibration");
        var body = await BodyAsync(res);
        Assert.Contains("calibration", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Ds(Date(2, 9)), body, StringComparison.Ordinal);
        Assert.Equal("draft", await StatusOfAsync(fx, r.L.Org, rec));
        Assert.Equal(0L, await LockedAsync(fx, r.L.Org, rec));
        Assert.Equal(before + 1, await AuditAsync(fx, r.L.Org, SignatureRefused));

        // the technician re-lists the part as otherwise inaccessible on a fresh draft of the same date (entries are append-only; the refused draft stays draft)
        Now = T(Date(3, 4), 16);
        rec = await InspectionDraftAsync(r.Tanya.Client, r.L.W.Plant1, r.L.A, r.Tanya.Id, Date(3, 4));
        await R12Rec.CreatedAsync(await PartNotInspectedAsync(r.Tanya.Client, rec, "evaporator section", "otherwise_inaccessible", Date(3, 4)), "the re-listed part");
        await SignRecOkAsync(fx, r.Tanya, rec, 1, "the re-listed inspection signs");
    }

    [Fact] // REF-51-AC3: calibration current and the last audit 2026-02-01: 422 ald_not_current names the audit (the shipped relief_requires is audit AND calibration); the later content version setting ["audit"] is a content-adopt case that cannot be built with a hvac copy (record types cannot be copied under another pack code, R4 H18), so this test pins the shipped list and the refusal and leaves the adopt half owed
    public async Task REF51_AC3_GivenAuditLapsed_WhenSigned_ThenStricterReadingRefuses()
    {
        // H25 disclosed: a ruleSets item holds values as a list of {key, kind, value, citation} (the pack validator requires the list)
        var relief = (Items(HvacRoot(), "ruleSets").FirstOrDefault(s => (string?)s["name"] == "refrigerant.rule.84_106.ald")?["values"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(v => (string?)v["key"] == "relief_requires")?["value"] as JsonArray;
        Assert.True(relief is not null, "spec 2.3: relief_requires ships in refrigerant.rule.84_106.ald");
        Assert.Equal(["audit", "calibration"], relief!.Select(v => (string?)v).ToArray());
        var r = await ReliefWorldAsync("1a3", Date(2, 1, -1), Date(2, 10));
        var rec = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 15));
        var res = await SignRecAsync(fx, r.Tanya, rec);
        await IsCodeAsync(res, 422, AldNotCurrent, "a lapsed audit");
        Assert.Contains("audit", await BodyAsync(res), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await LockedAsync(fx, r.L.Org, rec));
    }

    [Fact] // REF-51-AC4: the lapsed calibration renewed by a record performed 2027-03-10; a late inspection dated 2027-03-04 signed 2027-03-12 is still refused (overdue on the inspection date); an inspection dated 2027-03-11 signed the same day is accepted
    public async Task REF51_AC4_GivenRenewedLater_WhenLateInspectionSigned_ThenJudgedOnInspectionDate()
    {
        var r = await ReliefWorldAsync("1a4", Date(2, 1), Date(2, 9, -1));
        await AldRecAsync(r, AldCalibrationType, Date(3, 10), T(Date(3, 10), 15));
        var late = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 12), 9), lateReason: "Paper sheet handed in late");
        await IsCodeAsync(await SignRecAsync(fx, r.Tanya, late), 422, AldNotCurrent, "judged on 4 Mar, not on 12 Mar");
        var onTime = await ReliefDraftAsync(r, Date(3, 11), T(Date(3, 12), 10), lateReason: "Recorded the next morning");
        await SignRecOkAsync(fx, r.Tanya, onTime, 1, "the 11 Mar inspection with current relief");
    }

    [Fact] // REF-51-AC5: the coupling ended 2027-02-28: an inspection of RC-204 dated 2027-03-04 naming ALD-7 is 422 ald_not_linked_on_date; one naming ALD-9 (coupled to another appliance) is 422 ald_not_linked_on_date; naming a Bravo ALD is the unknown-id 404
    public async Task REF51_AC5_GivenCouplingEndedOrOtherUnit_WhenSigned_ThenNotLinked()
    {
        var r = await ReliefWorldAsync("1a5", Date(2, 1), Date(2, 10), couplingTo: Ds(Date(2, 28)));
        var first = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 15));
        await IsCodeAsync(await SignRecAsync(fx, r.Tanya, first), 422, "ald_not_linked_on_date", "the coupling ended before the inspection");

        var other = await OtherApplianceAsync(fx, r.L, "RC-300 circuit");
        var ald9 = await AldAsync(fx, r.L.W, "ALD-9", Ds(Date(11, 1, -2)));
        await R12Rec.CreatedAsync(await CoverAsync(fx, r.L.Dana, r.L.Org, ald9, other, Ds(Date(5, 1, -1))), "ALD-9 covers RC-300");
        var second = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 16), ald9);
        await IsCodeAsync(await SignRecAsync(fx, r.Tanya, second), 422, "ald_not_linked_on_date", "ALD-9 is not a coupled unit of RC-204");

        var bravo = await BravoWorldAsync(fx, "51a5");
        var bravoAld = await AldAsync(fx, bravo, "ALD-B", Ds(Date(11, 1, -2)));
        Now = T(Date(3, 4), 17);
        var third = await InspectionDraftAsync(r.Tanya.Client, r.L.W.Plant1, r.L.A, r.Tanya.Id, Date(3, 4));
        var unknown = await PartNotInspectedAsync(r.Tanya.Client, third, "evaporator section", Covered, Date(3, 4), Guid.CreateVersion7());
        var foreign = await PartNotInspectedAsync(r.Tanya.Client, third, "evaporator section", Covered, Date(3, 4), bravoAld);
        if (unknown.IsSuccessStatusCode || foreign.IsSuccessStatusCode)
        {
            // the entry saved: the signature is where the ALD is resolved, and a foreign id answers like an unknown one
            var res = await SignRecAsync(fx, r.Tanya, third);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
        else
        {
            Assert.Equal(await NotFoundAsync(unknown, "an unknown ALD id"), await NotFoundAsync(foreign, "a Bravo ALD id"));
        }

        Assert.Equal(0L, await LockedAsync(fx, r.L.Org, third));
    }

    [Fact] // REF-51-AC6: a valid relief draft signed five times: one locked record, the replays 409 record_locked; a calibration signed at the same moment as a relief inspection on the day the calibration lapsed: the outcome follows the commit order and each answer cites the currency read; NC1 Alpha reads the inspection 200, NC2 Bravo reads it 404
    public async Task REF51_AC6_GivenReplayAndRace_WhenSigned_ThenOneLockAndCommitOrder()
    {
        var r = await ReliefWorldAsync("1a6", Date(2, 1), Date(2, 10));
        var rec = await ReliefDraftAsync(r, Date(3, 4), T(Date(3, 4), 15));
        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++) answers.Add(await SignRecAsync(fx, r.Tanya, rec));
        Assert.Equal(1, answers.Count(a => a.IsSuccessStatusCode));
        // F1427 (Developer decision, disclosed by H25): the slot route answers signature_already_signed first (SAF-18 AC7); either 409 code is the replay, as REF48_AC8 accepts
        foreach (var a in answers.Where(a => !a.IsSuccessStatusCode))
        {
            var body = await BodyAsync(a);
            Assert.True(a.StatusCode == HttpStatusCode.Conflict && (body.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || body.Contains(R12Rec.AlreadySigned, StringComparison.Ordinal)),
                $"a replayed signature: 409 record_locked or signature_already_signed: {(int)a.StatusCode} {body}");
        }
        Assert.Equal(1L, await AuditNamingAsync5(fx, r.L.Org, R12Rec.Locked, rec));

        // the race (AC2 world: calibration lapsed since Y-02-09): on 4 Mar a renewed calibration and a relief inspection of that date sign at once;
        // calibration first -> the inspection reads it current and is accepted citing it; inspection first -> 422 ald_not_current naming the calibration
        var r2 = await ReliefWorldAsync("1a6b", Date(2, 1), Date(2, 9, -1));
        var day = Date(3, 4);
        Now = T(day, 14);
        var cal = await NewRecOkAsync(r2.Tanya.Client, AldCalibrationType, r2.L.W.Plant1, r2.Ald, AldRecordFields(r2.Ald, r2.Tanya.Id, day), "the renewed calibration");
        var raced = await InspectionDraftAsync(r2.Tanya.Client, r2.L.W.Plant1, r2.L.A, r2.Tanya.Id, day);
        await R12Rec.CreatedAsync(await PartNotInspectedAsync(r2.Tanya.Client, raced, "evaporator section", Covered, day, r2.Ald), "the relief part");
        var both = await Task.WhenAll(SignRecAsync(fx, r2.Tanya, cal), SignRecAsync(fx, r2.Tanya, raced));
        Assert.True(both[0].IsSuccessStatusCode, "the calibration signs: " + await BodyAsync(both[0]));
        if (both[1].IsSuccessStatusCode)
        {
            var text = await SignedTextAsync(r2.L.Org, raced);
            Assert.Contains(r2.Ald.ToString(), text, StringComparison.Ordinal);
            Assert.Contains(Ds(day), text, StringComparison.Ordinal);
        }
        else
        {
            await IsCodeAsync(both[1], 422, AldNotCurrent, "the inspection committed before the calibration");
            Assert.Contains("calibration", await BodyAsync(both[1]), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0L, await LockedAsync(fx, r2.L.Org, raced));
        }

        await R2Pack.GetAsync(r.Tanya.Client, rec); // NC1
        var bravo = await BravoWorldAsync(fx, "51a6");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{rec}")).StatusCode); // NC2
    }
}
