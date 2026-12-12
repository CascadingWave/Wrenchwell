using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-06 (red first): the refrigerant_retrofit pack record (POST /pack-records, layout fields of spec 5.4) writes the attribute
/// batch from its retrofit date in the same unit (IPackRecordTypeRules), a bad value rolls everything back, a back-dated retrofit is a
/// correction, person only and refrigerant.administer, isolation, replay and concurrency. Transaction snapshots keep the type in force on their
/// service date.
/// </summary>
public sealed class RefrigerantR1Ref06Tests(TestDatabase fx)
{
    private static Dictionary<string, object?> RetrofitBody(W w, Guid appliance, string date, string from, string to, string? gwp = "1387", string? category = null,
        string kind = "changed", string? reason = "GWP 1387 from the manufacturer data sheet", Guid? site = null) =>
        R2Pack.RecordBody(RetrofitType, site ?? w.Plant1, "Retrofit " + Hex(4), new Dictionary<string, object?>
        {
            ["appliance"] = appliance.ToString(), ["retrofit_date"] = date, ["from_refrigerant"] = from, ["to_refrigerant"] = to, ["to_gwp"] = gwp, ["to_category"] = category,
            ["edit_kind"] = kind, ["reason"] = reason,
        }, appliance);

    private static async Task<string> Body422Async(HttpResponseMessage res, string what)
    {
        // QA fix after run 2: the parity is the point (the Plant 2 administrator meets the site rule first, 404): status and body without the trace id
        Assert.False(res.IsSuccessStatusCode, $"{what}: refused: {(int)res.StatusCode}");
        var body = System.Text.Json.Nodes.JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();
        body["status"] = (int)res.StatusCode;
        body.Remove("traceId");
        return body.ToJsonString();
    }

    private Task<long> RetrofitsAsync(W w, Guid appliance) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @t AND p.asset_id = @a", ("t", RetrofitType), ("a", appliance));

    private async Task<(W W, Guid A, string R404, string R448)> TypedAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(3, 1, 9));
        var (wc, _) = await EquipmentAsync(fx, w, "WC-2");
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc);
        var r404 = TypeChoice("404A");
        await SetAttrOkAsync(w.Dana, a, RefType, r404, Dy(1, 1));
        return (w, a, r404, TypeChoice("448A"));
    }

    [Fact] // REF-06-AC1: a retrofit on 1 May from R-404A to R-448A (GWP 1387): the summary reads R-404A on 30 April and R-448A with GWP 1387 on 2 May; the late April addition's snapshot keeps R-404A, the 2 May one R-448A
    public async Task REF06_AC1_GivenRetrofit_WhenSummaryAndSnapshotsRead_ThenTypeFromRetrofitDate()
    {
        var (w, a, r404, r448) = await TypedAsync("06a1");
        Now = At(5, 1, 10);
        await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448)), "the retrofit record");
        Assert.Equal(r404, R9Calc.S(SummaryAttr(await SummaryOkAsync(w.Dana, a, Dy(4, 30)), RefType), "value"));
        var may = await SummaryOkAsync(w.Dana, a, Dy(5, 2));
        Assert.Equal(r448, R9Calc.S(SummaryAttr(may, RefType), "value"));
        Assert.Equal(1387m, decimal.Parse(R9Calc.S(SummaryAttr(may, Gwp), "value")!, System.Globalization.CultureInfo.InvariantCulture));

        var tomas = await TomasAsync(fx, w);
        Now = At(5, 2, 10);
        var april = TxId(await PostedAsync(tomas.Client, TxBody(a, r404, pounds: "3", occurredAt: At(4, 20, 9), lateReason: "Paper log entered after the visit"), "the late April addition"));
        var mayTx = TxId(await PostedAsync(tomas.Client, TxBody(a, r448, pounds: "2", occurredAt: At(5, 2, 9, 30)), "the 2 May addition")); // QA fix after run 2: within the late margin
        var aprilSnap = await TxColumnAsync(fx, w.Org, april, "appliance_snapshot");
        var maySnap = await TxColumnAsync(fx, w.Org, mayTx, "appliance_snapshot");
        Assert.Contains(r404, aprilSnap, StringComparison.Ordinal);
        Assert.DoesNotContain(r448, aprilSnap, StringComparison.Ordinal);
        Assert.Contains(r448, maySnap, StringComparison.Ordinal);
        Now = At(5, 3, 10);
        await SetAttrOkAsync(w.Dana, a, Gwp, "1390", Dy(5, 3));
        Assert.Equal(aprilSnap, await TxColumnAsync(fx, w.Org, april, "appliance_snapshot")); // stored snapshots never change
    }

    [Fact] // REF-06-AC2: to_category "walk in" is 422 with neither the record nor any attribute row; a valid retrofit writes the record and one attribute row per changed attribute with packrecord.created, attribute.changed per row and retrofit.applied; with retrofit.applied refused all of it rolls back
    public async Task REF06_AC2_GivenRetrofit_WhenBadValueThenValidThenFailingAudit_ThenOneUnit()
    {
        var (w, a, r404, r448) = await TypedAsync("06a2");
        Now = At(5, 1, 10);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448, category: "walk in")), 422, null, null, "a free-text category");
        Assert.Equal(0L, await RetrofitsAsync(w, a));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, RefType));

        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, RetrofitApplied, () => R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448, category: "commercial_refrigeration")));
        Assert.False(res.IsSuccessStatusCode, $"the retrofit fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await RetrofitsAsync(w, a));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, RefType));
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, Category));

        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448, category: "commercial_refrigeration")), "the valid retrofit");
        Assert.Equal(1L, await RetrofitsAsync(w, a));
        Assert.Equal(2, (await AttrRowsAsync(fx, w.Org, a, RefType)).Count);
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, Gwp));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, Category));
        var since = await R12Rec.AuditSinceAsync(fx, w.Org, seq);
        Assert.Contains(since, r => r.StartsWith(PackRecordCreated + "|", StringComparison.Ordinal));
        Assert.Equal(3, since.Count(r => r.StartsWith(AttrChanged + "|", StringComparison.Ordinal)));
        Assert.Contains(since, r => r.StartsWith(RetrofitApplied + "|", StringComparison.Ordinal));
    }

    [Fact] // REF-06-AC3: a type change already recorded from 1 June: a retrofit dated 1 May "changed" is 422 pointing to correction; a correction with a 4-character reason is 422; a correction with a 20-character reason creates the record and the correction rows, the old values still visible
    public async Task REF06_AC3_GivenLaterTypeChange_WhenBackDatedRetrofit_ThenCorrectionOnly()
    {
        var (w, a, r404, r448) = await TypedAsync("06a3");
        Now = At(6, 2, 10);
        await SetAttrOkAsync(w.Dana, a, RefType, TypeChoice("407C"), Dy(6, 1));
        var changed = await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448)), 422, null, null, "a back-dated changed retrofit");
        Assert.Contains("correction", changed, StringComparison.OrdinalIgnoreCase);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448, kind: "correction", reason: "Late")), 422, null, null, "a 4-character reason");
        Assert.Equal(0L, await RetrofitsAsync(w, a));

        // Ruling F1368 (conservative, RS integrity; REF-05-AC4 and Run 13 CS13-3): a correction dated where no value starts is refused, so the
        // entry's third step (a correction retrofit dated 1 May, created) is refused; spec-accuracy finding: REF-06-AC3 conflicts with REF-05-AC4
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448, kind: "correction", reason: "Retrofit invoice INV-2207")), 422, null,
            NoRowStartsText, "the correction retrofit where no value starts (F1368)");
        Assert.Equal(0L, await RetrofitsAsync(w, a));
        var rows = await AttrRowsAsync(fx, w.Org, a, RefType);
        Assert.Equal(2, rows.Count); // nothing written: the 1 January and 1 June values only
        Assert.DoesNotContain(rows, r => r.Contains("|correction|", StringComparison.Ordinal));
    }

    [Fact] // REF-06-AC4: Tomas 403; a coordinator without pack_records.create 403; an API key 403 regulated_action_person_only with a refusal row; a rule set_field on the type refused and audited; nothing written by any of them
    public async Task REF06_AC4_GivenNonAdministersAndNonPersons_WhenRetrofitOrWrite_ThenRefusedNothingWritten()
    {
        var (w, a, r404, r448) = await TypedAsync("06a4");
        Now = At(5, 1, 10);
        var tomas = await TomasAsync(fx, w);
        var noRecords = await R4P.PersonAsync(fx, w.X, "Noel", [w.Plant1], "refrigerant.view", "refrigerant.create", "refrigerant.administer", "assets.view", "assets.edit", "pack_records.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.CreateAsync(tomas.Client, RetrofitBody(w, a, Dy(5, 1), r404, r448))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.CreateAsync(noRecords.Client, RetrofitBody(w, a, Dy(5, 1), r404, r448))).StatusCode);
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit", "pack_records.view", "pack_records.create", "refrigerant.view", "refrigerant.create"); // QA fix after run 1: a service account cannot hold administer
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, R2Pack.PackRecords, RetrofitBody(w, a, Dy(5, 1), r404, r448)), 403, PersonOnly, null, "the API key");
        var refusals = await AuditNamingAsync(fx, w.Org, RegulatedRefused, a) + await AuditNamingAsync(fx, w.Org, ProtectedRefused, a)
            + await AuditAsync(fx, w.Org, RegulatedRefused);
        Assert.True(refusals >= 1, "the API key refusal is audited");

        var before = await AuditNamingAsync(fx, w.Org, ProtectedRefused, a);
        var rule = await AttrAsActorAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", a, RefType, r448, Dy(5, 1));
        Assert.True(Is403(rule), "the rule set_field is refused: " + R12Rec.Show(rule));
        Assert.Equal(before + 1, await AuditNamingAsync(fx, w.Org, ProtectedRefused, a));
        Assert.Equal(0L, await RetrofitsAsync(w, a));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, RefType));
    }

    [Fact] // REF-06-AC5: a Bravo administrator and an Alpha user at Plant 2 only creating a retrofit for the Alpha appliance get the same answer as an unknown appliance id. QA fix after run 1 (Developer ruling, spec-accuracy finding): the built PackRecordService answers 422 "Choose an asset of this site." for a foreign or unknown asset, not the entry's 404; the parity (no oracle) is asserted
    public async Task REF06_AC5_GivenOtherOrgOrOutOfSite_WhenRetrofitCreated_Then404()
    {
        var (w, a, r404, r448) = await TypedAsync("06a5");
        Now = At(5, 1, 10);
        var bravo = await BravoWorldAsync(fx, "06a5");
        foreach (var (c, site, who) in new[] { (bravo.Dana, bravo.Plant1, "Bravo"), (w.Lena, w.Plant2, "Plant 2 administrator") })
        {
            var unknown = await Body422Async(await R2Pack.CreateAsync(c, RetrofitBody(w, Guid.CreateVersion7(), Dy(5, 1), r404, r448, site: site)), who + " unknown appliance");
            Assert.Equal(unknown, await Body422Async(await R2Pack.CreateAsync(c, RetrofitBody(w, a, Dy(5, 1), r404, r448, site: site)), who + " the Alpha appliance"));
            if (c == bravo.Dana) Assert.Contains("Choose an asset of this site.", unknown, StringComparison.Ordinal);
        }

        Assert.Equal(0L, await RetrofitsAsync(w, a));
    }

    [Fact] // REF-06-AC5 NC1/NC2: Dana creates (201); a Bravo coordinator creates for a Bravo appliance (201)
    public async Task NC2_REF06_AC5_GivenOwnOrg_WhenRetrofitCreated_ThenCreated()
    {
        var (w, a, r404, r448) = await TypedAsync("06a5n");
        Now = At(5, 1, 10);
        await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.Dana, RetrofitBody(w, a, Dy(5, 1), r404, r448)), "NC1");
        var b = await BravoWorldAsync(fx, "06a5n");
        var (bwc, _) = await EquipmentAsync(fx, b, "WC-1");
        var ba = await ApplianceAsync(fx, b, "WC-1 circuit 1", bwc);
        await SetAttrOkAsync(b.Dana, ba, RefType, r404, Dy(1, 1));
        var coord = await CoordinatorAsync(fx, b);
        await R12Rec.CreatedAsync(await R2Pack.CreateAsync(coord.Client, RetrofitBody(b, ba, Dy(5, 1), r404, r448)), "NC2");
    }

    [Fact] // REF-06-AC6: five creates with one operation id give one record and one attribute set (200 after the first); two coordinators creating a retrofit for the same appliance and date at once: one wins, the other 409 attribute_effective_date_taken with nothing written for it
    public async Task REF06_AC6_GivenReplayAndRace_WhenRetrofitCreated_ThenOneRecordOneSet()
    {
        var (w, a, r404, r448) = await TypedAsync("06a6");
        Now = At(5, 1, 10);
        var op = Guid.NewGuid().ToString();
        var body = RetrofitBody(w, a, Dy(5, 1), r404, r448);
        var first = await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.Dana, body, op), "the first create");
        for (var i = 0; i < 4; i++)
        {
            var again = await R2Pack.CreateAsync(w.Dana, body, op);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(again, "a resend")));
        }

        Assert.Equal(1L, await RetrofitsAsync(w, a));
        Assert.Equal(2, (await AttrRowsAsync(fx, w.Org, a, RefType)).Count);

        var (w2, a2, s404, s448) = await TypedAsync("06a6r");
        Now = At(5, 1, 10);
        var c1 = await CoordinatorAsync(fx, w2, "CoordA");
        var c2 = await CoordinatorAsync(fx, w2, "CoordB");
        var both = await Task.WhenAll(R2Pack.CreateAsync(c1.Client, RetrofitBody(w2, a2, Dy(5, 1), s404, s448)), R2Pack.CreateAsync(c2.Client, RetrofitBody(w2, a2, Dy(5, 1), s404, s448)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, DateTaken, null, "the second retrofit");
        Assert.Equal(1L, await RetrofitsAsync(w2, a2));
        Assert.Equal(2, (await AttrRowsAsync(fx, w2.Org, a2, RefType)).Count);
    }
}
