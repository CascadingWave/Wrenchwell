using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-60 (QA H27, red first): the certification stamp on each record as it was that day (spec 2.6): pack records (the leak
/// inspection header, Z5) and the pack-own transaction table through ONE stamper; history-based as-at reads, renumbering, late entries, the
/// immutable stamp with the restamp addendum, unknown and foreign performers, replay, rollback and the stamp_unavailable path.
/// </summary>
public sealed class RefrigerantR6Ref60Tests(TestDatabase fx)
{
    internal sealed record Sw(LW L, R2Pack.Person Hannah, R2Pack.Person Dana, Guid TypeII);

    /// <summary>The leak world, Hannah and Dana Whitfield (technician) holding Type II T2-00417 since 2025-02-03; the clock at <paramref name="at"/>.</summary>
    internal static async Task<Sw> StampWorldAsync(TestDatabase fx, string key, DateOnly at)
    {
        var l = await LeakWorldAsync(fx, "6" + key);
        var hannah = await HannahAsync(fx, l.W);
        var dana = await TechAsync(fx, l.W, "DanaW");
        var q = await CertOkAsync(fx, l.Org, hannah.Client, dana.Id, TypeII, "T2-00417", Date(2, 3, -2));
        Now = T(at, 9);
        return new Sw(l, hannah, dana, q);
    }

    private static async Task<Guid> InspectionOkAsync(ApiClient c, LW l, Guid performer, DateOnly on, Guid? supervisor = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await NewInspectionAsync(c, l, performer, on, supervisor), $"a leak inspection on {Ds(on)}"));

    private static async Task<Guid> TxOkAsync(Sw s, DateTimeOffset at, Guid? performer, DateTimeOffset? now = null, string? lateReason = null, Guid? supervisor = null) =>
        TxId(await R12Rec.CreatedAsync(await PostStampedAsync(s.Dana.Client, StampedBody(s.L, at, performer, supervisor, lateReason: lateReason), now), $"the addition of {at:yyyy-MM-dd}"));

    [Fact] // REF-60-AC1: the April inspection keeps Type II T2-00417 active as-at 2027-04-12 with no flags after the 1 June revocation; an inspection occurring 2027-06-01 saved on 2027-06-02 reads revoked with certification_revoked and is saved
    public async Task REF60_AC1_GivenRevokedInJune_WhenAprilRecordRead_ThenStampAsThatDay()
    {
        var s = await StampWorldAsync(fx, "60a1", Date(4, 12));
        var april = await InspectionOkAsync(s.Dana.Client, s.L, s.Dana.Id, Date(4, 12));
        Now = T(Date(6, 1), 8);
        await R9Calc.OkAsync(await RevokeAsync(s.Hannah.Client, s.TypeII), "revoke the Type II on 1 June");
        Now = T(Date(6, 2), 9);
        var a = await RecStampAsync(fx, s.L.Org, april);
        Assert.Equal(Ds(Date(4, 12)), R9Calc.S(a, "as_of"));
        Assert.Equal("history", R9Calc.S(a, "basis"));
        var cert = CertOf(a, TypeII);
        Assert.Equal(["T2-00417", "active"], new[] { R9Calc.S(cert, "number"), R9Calc.S(cert, "status") });
        Assert.Empty(FlagsOf(a));
        var june = await InspectionOkAsync(s.Dana.Client, s.L, s.Dana.Id, Date(6, 1));
        var j = await RecStampAsync(fx, s.L.Org, june);
        Assert.Equal("revoked", R9Calc.S(CertOf(j, TypeII), "status"));
        Assert.Contains(CertRevoked, FlagsOf(j));
    }

    [Fact] // REF-60-AC2: the March transaction keeps T2-00417 after Hannah renumbers to T2-00999 on 2027-04-20; the April transaction shows T2-00999; the history has an 'updated' row effective 2027-04-20 with the new number
    public async Task REF60_AC2_GivenRenumbered_WhenOldAndNewTransactionsRead_ThenNumbersAsThatDay()
    {
        var s = await StampWorldAsync(fx, "60a2", Date(3, 15));
        var march = await TxOkAsync(s, T(Date(3, 15), 10), s.Dana.Id);
        Now = T(Date(4, 20), 9);
        var view = await R4P.QualAsync(s.Hannah.Client, s.TypeII);
        var body = CertBody(await RefTypeAsync(fx, s.L.Org, TypeII), "T2-00999", Date(2, 3, -2));
        body["rowVersion"] = (int)view["rowVersion"]!;
        await R9Calc.OkAsync(await s.Hannah.Client.PutAsync(QualPath(s.TypeII), body), "renumber to T2-00999");
        var aprilTx = await TxOkAsync(s, T(Date(4, 21), 10), s.Dana.Id);
        Assert.Equal("T2-00417", R9Calc.S(CertOf((await TxStampAsync(fx, s.L.Org, march)).Performer, TypeII), "number"));
        Assert.Equal("T2-00999", R9Calc.S(CertOf((await TxStampAsync(fx, s.L.Org, aprilTx)).Performer, TypeII), "number"));
        Assert.Contains(await HistoryDbAsync(fx, s.L.Org, s.TypeII), r => r.StartsWith($"updated|valid|T2-00999|{Ds(Date(4, 20))}|", StringComparison.Ordinal));
    }

    [Fact] // REF-60-AC3: revoked effective 2027-06-01; a transaction occurring 2027-05-10 entered 2027-06-04 with a late reason is stamped as-at 2027-05-10, active, no certification flag, basis history; certification-as-at on 2027-05-10 says the same
    public async Task REF60_AC3_GivenLateEntry_WhenStamped_ThenHistoryAsAtOccurredAt()
    {
        var s = await StampWorldAsync(fx, "60a3", Date(6, 1));
        await R9Calc.OkAsync(await RevokeAsync(s.Hannah.Client, s.TypeII), "revoke on 1 June");
        var tx = await TxOkAsync(s, T(Date(5, 10), 10), s.Dana.Id, now: T(Date(6, 4), 9), lateReason: "Paper sheet found in the van");
        var (p, _, flags) = await TxStampAsync(fx, s.L.Org, tx);
        Assert.Equal(Ds(Date(5, 10)), R9Calc.S(p, "as_of"));
        Assert.Equal("history", R9Calc.S(p, "basis"));
        Assert.Equal("active", R9Calc.S(CertOf(p, TypeII), "status"));
        Assert.DoesNotContain("certification_", flags, StringComparison.Ordinal);
        var asAt = await AsAtAsync(s.Hannah.Client, s.Dana.Id, Date(5, 10), s.L.W.Plant1);
        Assert.Equal("active", R9Calc.S(CertOf(asAt, TypeII), "status"));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, s.L.Org, "identity.qualification.as_at_read")); // the read writes nothing
    }

    [Fact] // REF-60-AC4: on a closed inspection a direct addendum on performer_cert is 422 stamp_derived, a SQL update of the stamp is refused, and an addendum changing performer to Priya stores a new stamp as-at the original date beside S1 with records.performerstamp.restamped
    public async Task REF60_AC4_GivenClosedRecord_WhenStampEditedOrPerformerCorrected_ThenDerivedAndRestamp()
    {
        var s = await StampWorldAsync(fx, "60a4", Date(4, 12));
        var priya = await TechAsync(fx, s.L.W, "Priya");
        await CertOkAsync(fx, s.L.Org, s.Hannah.Client, priya.Id, Universal, "U-00321", Date(1, 5, -2));
        var rec = await InspectionOkAsync(s.Dana.Client, s.L, s.Dana.Id, Date(4, 12));
        await R12Rec.CreatedAsync(await R14R5.MethodAsync(s.Dana.Client, rec, "electronic_detector", Date(4, 12)), "method");
        await R14R5.SignRecOkAsync(fx, s.Dana, rec, 1, "Dana signs the inspection");
        var s1 = await FieldAsync(fx, s.L.Org, rec, "performer_cert");
        Assert.False(string.IsNullOrWhiteSpace(s1), "Z5: the closed record carries stamp S1");
        Now = T(Date(4, 20), 9);
        await Code(await R2Pack.AddendumAsync(s.L.Dana, rec, "performer_cert", "{\"v\":1}", "Wrong card"), 422, StampDerived, "a direct addendum on the stamp");
        var sql = await Record.ExceptionAsync(() => fx.AsAppAsync(s.L.Org,
            c => Sql.ExecAsync(c, "UPDATE app.pack_record SET fields = jsonb_set(fields, '{performer_cert}', '\"tampered\"') WHERE id = @r", ("r", rec)), commit: true));
        Assert.True(sql is not null, "the SQL update of a closed regulated stamp is refused by the guard trigger");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(s.L.Dana, rec, "performer", priya.Id.ToString(), "Entered under the wrong technician"), "the performer correction");
        Assert.Equal(s1, await FieldAsync(fx, s.L.Org, rec, "performer_cert")); // the original stays
        var addenda = await fx.AsAppAsync(s.L.Org, c => Sql.RowsAsync(c, "SELECT coalesce(field_code, '') || '|' || coalesce(to_jsonb(a)->>'new_value', '') FROM app.pack_record_addendum a WHERE pack_record_id = @r ORDER BY seq", ("r", rec)));
        var restamp = addenda.FirstOrDefault(a => a.StartsWith("performer_cert|", StringComparison.Ordinal));
        Assert.True(restamp is not null, $"spec 2.6: the restamp is an addendum on performer_cert: {string.Join(" || ", addenda)}");
        var s2 = StampOf(restamp![(restamp.IndexOf('|') + 1)..]);
        Assert.Equal(Ds(Date(4, 12)), R9Calc.S(s2, "as_of"));
        Assert.Equal(priya.Id.ToString(), R9Calc.S(s2?["performer"], "user_id"));
        Assert.Equal(1L, await R14R5.AuditNamingAsync5(fx, s.L.Org, Restamped, rec));
    }

    [Fact] // REF-60-AC5: a record naming a Bravo user and one naming a random id are the same 404 with nothing saved; NC1 naming Dana (201); NC2 a contractor transaction is saved with role external and flag performer_external
    public async Task REF60_AC5_GivenForeignOrUnknownPerformer_WhenRecordCreated_ThenSame404AndControls()
    {
        var s = await StampWorldAsync(fx, "60a5", Date(4, 12));
        var bravo = await BravoWorldAsync(fx, "60a5");
        var zoe = await TechAsync(fx, bravo, "Zoe");
        var before = await R14R5.RecCountAsync(fx, s.L.Org, R14R5.InspectionRecType);
        await SameNotFoundAsync(() => NewInspectionAsync(s.Dana.Client, s.L, Guid.CreateVersion7(), Date(4, 12)), () => NewInspectionAsync(s.Dana.Client, s.L, zoe.Id, Date(4, 12)),
            "a Bravo performer on a record");
        await SameNotFoundAsync(() => PostStampedAsync(s.Dana.Client, StampedBody(s.L, T(Date(4, 12), 10), Guid.CreateVersion7())),
            () => PostStampedAsync(s.Dana.Client, StampedBody(s.L, T(Date(4, 12), 10), zoe.Id)), "a Bravo performer on a transaction");
        Assert.Equal(before, await R14R5.RecCountAsync(fx, s.L.Org, R14R5.InspectionRecType));
        Assert.Equal(0L, await TxCountAsync(fx, s.L.Org, s.L.A));
        await InspectionOkAsync(s.Dana.Client, s.L, s.Dana.Id, Date(4, 12)); // NC1
        var contractor = TxId(await R12Rec.CreatedAsync(await PostAtAsync(s.Dana.Client, Contractor(AddBody(s.L.A, s.L.Type, "3.0000", T(Date(4, 12), 11)))), "NC2: a contractor service"));
        var (p, _, flags) = await TxStampAsync(fx, s.L.Org, contractor);
        Assert.Equal("external", R9Calc.S(p, "role"));
        Assert.Contains(External, flags, StringComparison.Ordinal);
    }

    [Fact] // REF-60-AC6: OP-9 five times gives one row with one stamp in the pack-own columns; a failing audit writer leaves no row; an unreadable history still saves the record with flag stamp_unavailable
    public async Task REF60_AC6_GivenReplayFailingAuditAndUnreadableHistory_WhenPosted_ThenOneRowRollbackAndUnavailable()
    {
        var s = await StampWorldAsync(fx, "60a6", Date(4, 12));
        var body = StampedBody(s.L, T(Date(4, 12), 10), s.Dana.Id);
        var op = Guid.NewGuid().ToString();
        var first = TxId(await R12Rec.CreatedAsync(await PostStampedAsync(s.Dana.Client, body, op: op), "the first post"));
        for (var i = 0; i < 4; i++) Assert.Equal(first, TxId(await R9Calc.OkAsync(await PostStampedAsync(s.Dana.Client, body, op: op), "a replay")));
        Assert.Equal(1L, await TxCountAsync(fx, s.L.Org, s.L.A));
        var (p, _, _) = await TxStampAsync(fx, s.L.Org, first);
        Assert.Equal("T2-00417", R9Calc.S(CertOf(p, TypeII), "number"));

        var res = await R9Calc.WithAuditRefusedAsync(fx, s.L.Org, Posted, () => PostStampedAsync(s.Dana.Client, StampedBody(s.L, T(Date(4, 12), 11), s.Dana.Id)));
        Assert.False(res.IsSuccessStatusCode, $"the post fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(1L, await TxCountAsync(fx, s.L.Org, s.L.A));

        var fn = "qa_r6_hist_fail_" + R9Calc.Hex(8);
        await fx.SuperExecAsync($"CREATE FUNCTION public.{fn}(o uuid) RETURNS boolean LANGUAGE plpgsql AS $$ BEGIN IF o = '{s.L.Org}'::uuid THEN RAISE EXCEPTION 'qa: history unavailable'; END IF; RETURN true; END $$");
        await fx.SuperExecAsync($"GRANT EXECUTE ON FUNCTION public.{fn}(uuid) TO ww_app");
        try
        {
            await fx.SuperExecAsync($"CREATE POLICY {fn} ON app.qualification_status_history AS RESTRICTIVE FOR SELECT TO ww_app USING (public.{fn}(org_id))");
            var saved = TxId(await R12Rec.CreatedAsync(await PostStampedAsync(s.Dana.Client, StampedBody(s.L, T(Date(4, 12), 12), s.Dana.Id)), "the post with the history unreadable"));
            Assert.Contains(Unavailable, (await TxStampAsync(fx, s.L.Org, saved)).Flags, StringComparison.Ordinal);
        }
        finally
        {
            await fx.SuperExecAsync($"DROP POLICY IF EXISTS {fn} ON app.qualification_status_history");
            await fx.SuperExecAsync($"DROP FUNCTION IF EXISTS public.{fn}(uuid)");
        }
    }
}
