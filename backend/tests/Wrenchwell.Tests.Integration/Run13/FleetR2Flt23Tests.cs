using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-23 (red first): the DVIR record, one signed report per vehicle operated (contract 1, 7, 8; D1, D2). Record type "dvir"
/// (F1212), signed and locked at post with the driver's own PIN on a badge session, id snapshot as of occurred-at, defect entries open,
/// records.dvir.reported in the same transaction, idempotent by X-Client-Operation-Id. Dates are the scenario year (DY / At).
/// </summary>
public sealed class FleetR2Flt23Tests(TestDatabase fx)
{
    [Fact] // FLT-23-AC1: Jamal (badge, Operator and Driver only) posts at 18:20 for T-114 occurred 18:05, tires defect, meter 182455, own PIN: one dvir record signed and locked, layout version stamped, driver Jamal, recordedAt the server time, id snapshot (company number, owner), one open defect entry, a pin signature, records.dvir.reported
    public async Task FLT23_AC1_GivenBadgeDriver_WhenPostingOneDefectWithPin_ThenSignedLockedSnapshotAndAudited()
    {
        var d = await DvirWorldAsync(fx, "23a1");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var answer = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 5), [TireBulge], d.Jamal.Pin, meter: "182455"), "Jamal posts the DVIR");
        var id = IdOf(answer);

        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
        var row = (await RecordRowAsync(fx, d.Org, id)).Split('|');
        Assert.Equal("signed", row[0]);
        Assert.Equal(d.Jamal.Id.ToString(), row[3]);
        Assert.Equal("true", row[4]); // closed (signed is a closing status) and locked
        var (_, lockedAt, _, closed, _) = await R12Rec.LockRowAsync(fx, d.Org, id);
        Assert.True(lockedAt is not null && closed, "the report is locked on signing");
        Assert.Equal(At(3, 8, 18, 5), await OccurredAtAsync(fx, d.Org, id));
        Assert.Equal(Iso(At(3, 8, 18, 20)), Iso(R5.At(answer["recordedAt"])));

        var fields = await StoredFieldsAsync(fx, d.Org, id);
        Assert.Contains("AF-114", fields.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("Alpha Freight LLC", fields.ToJsonString(), StringComparison.Ordinal);
        // Run 13 R5 (H20, disclosed existing-test change): Fleet content 1.0.6 adds DVIR layout_version 2 (check_kind no_addendum, FLT-58-AC4), the
        // layout in force for a new report; the report keeps the layout it was made under (asserted on the version in force)
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r AND layout_version = 2", ("r", id)));

        var defects = await DefectRowsAsync(fx, d.Org, id);
        Assert.Single(defects);
        Assert.Equal("open", defects[0].Split('|')[1]);
        Assert.Equal(["pin|" + d.Jamal.Id + "|driver_report"], await SignatureRowsAsync(fx, d.Org, id));
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, Reported, id));
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, PackSignatureSigned, id));
        Assert.Contains("pin", await PayloadAsync(fx, d.Org, PackSignatureSigned, id), StringComparison.Ordinal);
        foreach (var t in new[] { "occurred_at", "recorded_at", "check_kind", "defects_found" })
            Assert.Contains(t, await PayloadAsync(fx, d.Org, Reported, id), StringComparison.Ordinal);
    }

    [Fact] // FLT-23-AC2: the start screen lists exactly the eleven groups plus "other" from pack data, each with the Fleet starter label (F1216); an "other" defect with an empty description is 422 fleet_dvir_other_description_required and writes no record
    public async Task FLT23_AC2_GivenFleetPack_WhenOpenedAndOtherWithoutDescription_ThenTwelveGroupsAnd422()
    {
        var d = await DvirWorldAsync(fx, "23a2");
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        var start = await StartAsync(d.Jamal.Client, d.T114);
        var groups = R9Calc.Items(start["groups"]);
        Assert.Equal(GroupCodes, groups.Select(g => R9Calc.S(g, "code") ?? string.Empty).ToArray());
        Assert.All(groups, g => Assert.Equal(StarterLabel, R9Calc.S(g, "starterLabel")));
        Assert.Equal(StarterSteps, groups.Select(g => (R9Calc.S(g, "label") ?? string.Empty).ToLowerInvariant()).ToArray()); // the R1 starter step labels, case aside

        var res = await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [new Df("other", "Other", "")], d.Jamal.Pin));
        await R9Calc.RefusedAsync(res, 422, OtherDescription, null, "other without a description");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
    }

    [Fact] // FLT-23-AC3 (negative): a wrong PIN answers 403 with the signature refusal body; no pack_record, entry, link or hold row; records.signature.refused is audited
    public async Task FLT23_AC3_GivenWrongPin_WhenPosting_Then403NothingWrittenAndRefusalAudited()
    {
        var d = await DvirWorldAsync(fx, "23a3");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], "0000")), 403, PinInvalid, null, "wrong PIN");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_entry"));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_link"));
        Assert.Empty(await HoldRowsAsync(fx, d.Org, d.T114));
        Assert.True(await AuditNamingAsync(fx, d.Org, SignatureRefused, d.Jamal.Id) + await R9Calc.AuditAsync(fx, d.Org, SignatureRefused) >= 1, "records.signature.refused is audited");
    }

    [Fact] // FLT-23-AC3 (negative, second half): a PIN sent for a slot whose data has no allow_pin (the Q8 test pack slot) is refused 422 pin_not_allowed and nothing is signed
    public async Task FLT23_AC3_GivenSlotWithoutAllowPin_WhenSignedWithPin_Then422PinNotAllowed()
    {
        var w = await WorldAsync(fx, "r223a3b", At(3, 1, 8));
        var p = await TestPackAsync(fx, w);
        var t = await TruckAsync(fx, w, "T-114");
        var hannah = await HannahAsync(fx, w);
        await MoveAsync(fx, w, At(3, 8, 9));
        var rec = R9Calc.Id(await NoteOkAsync(hannah.Client, p, w.North, t, "NOTE-1", NoteFields(At(3, 8, 8, 30))));
        var body = R3Sig.SigBody(1, 1, null, null, "reported");
        body["pin"] = JamalPin;
        await R9Calc.RefusedAsync(await R3Sig.PostSigAsync(hannah.Client, rec, body), 422, PinNotAllowed, null, "PIN on a slot without allow_pin");
        Assert.Empty(await SignatureRowsAsync(fx, w.Org, rec));
    }

    [Fact] // FLT-23-AC4: Bravo's driver Colin and an Alpha driver at Depot South only reading GET /fleet/dvir/{id} and posting for T-114 get the unknown-id 404 body and see no row
    public async Task FLT23_AC4_GivenBravoAndOutOfSiteDrivers_WhenReadingAndPosting_ThenSame404()
    {
        var d = await DvirWorldAsync(fx, "23a4", alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        var bravo = await BravoFleetAsync(fx, d.W, "23a4");
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        var south = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        foreach (var who in new[] { colin, south })
        {
            await SameNotFoundAsync(() => who.Client.GetAsync(ReportPath(Guid.CreateVersion7())), () => who.Client.GetAsync(ReportPath(id)), who.Name + " reads the report");
            await SameNotFoundAsync(() => PostAsync(who.Client, DvirBody(Guid.CreateVersion7(), Now, [TireBulge], who.Pin)), () => PostAsync(who.Client, DvirBody(d.T114, Now, [TireBulge], who.Pin)),
                who.Name + " posts for T-114");
        }

        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(0L, await DvirCountAsync(fx, bravo.Org));
    }

    [Fact] // FLT-23-AC4 NC1/NC2: Jamal reads his own report (200) and posts a report for T-114 (201)
    public async Task NC1_FLT23_AC4_GivenJamal_WhenReadingOwnAndPosting_Then200And201()
    {
        var d = await DvirWorldAsync(fx, "23a4n");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge)); // NC2
        var read = await R9Calc.OkAsync(await d.Jamal.Client.GetAsync(ReportPath(id)), "NC1: Jamal reads his report");
        Assert.Equal(id, IdOf(read));
    }

    [Fact] // FLT-23-AC5: PATCH of the signed report (a person with pack_records.edit) answers 409 (record_locked / record_sealed), the stored record is unchanged, and a dated addendum with a reason is accepted
    public async Task FLT23_AC5_GivenSignedReport_WhenPatched_Then409AndAddendumOnly()
    {
        var d = await DvirWorldAsync(fx, "23a5");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        var before = (await StoredFieldsAsync(fx, d.Org, id)).ToJsonString();
        var hannah = await HannahAsync(fx, d.W);
        var rec = await R2Pack.GetAsync(hannah.Client, id);
        var res = await R2Pack.PatchAsync(hannah.Client, id, new() { ["meter_reading"] = "182456" }, R2Pack.RowVersion(rec));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && (text.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || text.Contains("record_sealed", StringComparison.Ordinal)),
            $"the signed report refuses an edit: {(int)res.StatusCode} {text}");
        Assert.Equal(before, (await StoredFieldsAsync(fx, d.Org, id)).ToJsonString());
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(hannah.Client, id, null, null, "Odometer read wrong at the yard; correct value 182456"), "a dated addendum with a reason");
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, AddendumAdded, id));
    }

    [Fact] // FLT-23-AC6: the same post sent twice with X-Client-Operation-Id 7c9e6679-...: both answers name the same record, one dvir row and one records.dvir.reported event
    public async Task FLT23_AC6_GivenSameOperationId_WhenPostedTwice_ThenOneRecordOneEvent()
    {
        var d = await DvirWorldAsync(fx, "23a6");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var op = Guid.NewGuid().ToString(); // the entry's 7c9e6679-... id, fresh per run so the shared test database never replays another run
        var body = DvirBody(d.T114, At(3, 8, 18, 5), [TireBulge], d.Jamal.Pin, meter: "182455");
        var first = IdOf(await PostedAsync(d.Jamal.Client, body, "first post", op));
        var second = IdOf(await PostedAsync(d.Jamal.Client, body, "the retried post", op));
        Assert.Equal(first, second);
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, Reported, first));
        Assert.Single(await DefectRowsAsync(fx, d.Org, first));
    }
}
