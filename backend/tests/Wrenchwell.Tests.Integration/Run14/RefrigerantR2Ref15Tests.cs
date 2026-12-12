using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-15 (red first, NET-NEW): the cylinder register app.refrigerant_cylinder and the append-only app.refrigerant_cylinder_event
/// (receive, count with the expected snapshot and the strict tolerance compare refrigerant.cylinder_tolerance_oz / 16, variance note,
/// reversal once), the transaction's cylinder_id, expected on hand = received + recovered in - added out - disposed out, register rules,
/// retirement, replay x5, the cylinder lock, isolation and the failing audit writer per write path.
/// </summary>
public sealed class RefrigerantR2Ref15Tests(TestDatabase fx)
{
    private static string Code() => "CYL-" + Hex(4).ToUpperInvariant();

    private async Task<(LW L, Guid Cyl, Guid B)> CylinderWorldAsync(string key, string receive = "30.0000")
    {
        var l = await LeakWorldAsync(fx, key);
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, Code(), l.Type);
        if (receive != "0") await EventOkAsync(l.Dana, cyl, EventBody("receive", T(D(89)), quantity: receive, supplier: "Gulf Refrigerants", invoice: "INV-7731"), "receive");
        return (l, cyl, await LeakApplianceAsync(fx, l.W, "RTU-12 circuit B"));
    }

    private static Task<HttpResponseMessage> CountAsync(LW l, Guid cyl, DateOnly d, string net, string? op = null) =>
        EventAsync(l.Dana, cyl, EventBody("count", T(d), net: net), op);

    [Fact] // REF-15-AC1: 30 lb received, 12 lb 8 oz and 7 lb added out: on hand 10.5000; a count of net 8.0000 (gross 16, tare 8) stores expected 10.5000, counted 8.0000, variance -2.5000, tolerance 0.5000, flagged; variance_found once; listed until a variance note
    public async Task REF15_AC1_GivenReceiveAndAdditions_WhenCounted_ThenSnapshotAndFlag()
    {
        var (l, cyl, b) = await CylinderWorldAsync("15a1");
        var body = AddBody(l.A, l.Type, "0", T(D(90)), cylinder: cyl);
        body["quantityPounds"] = null;
        body["enteredPounds"] = "12";
        body["enteredOunces"] = "8";
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body), "12 lb 8 oz from the cylinder"));
        Assert.Equal(cyl.ToString(), await TxColumnAsync(fx, l.Org, tx, "cylinder_id"));
        await AddOkAsync(l, D(91), "7.0000", appliance: b, cylinder: cyl);
        Assert.Equal("10.5000", await OnHandAsync(l.Dana, cyl));
        var count = await EventOkAsync(l.Dana, cyl, EventBody("count", T(D(98)), gross: "16.0000", tare: "8.0000", net: "8.0000"), "the count");
        Assert.Equal("10.5000", Lb4(await EventColumnAsync(fx, l.Org, count, "expected_net_lb")));
        Assert.Equal("8.0000", Lb4(await EventColumnAsync(fx, l.Org, count, "counted_net_lb")));
        Assert.Equal("-2.5000", Lb4(await EventColumnAsync(fx, l.Org, count, "variance_lb")));
        Assert.Equal("0.5000", Lb4(await EventColumnAsync(fx, l.Org, count, "tolerance_lb")));
        Assert.Equal("true", await EventColumnAsync(fx, l.Org, count, "variance_flag"));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, VarianceFound, count));
        Assert.True(Lists(await VariancesAsync(l.Dana, l.W.Plant1), count), "the flagged count is on the variance list");
        await EventOkAsync(l.Dana, cyl, EventBody("variance_note", T(D(99)), note: "Valve leaked during storage, logged", varianceOf: count), "the variance note");
        Assert.False(Lists(await VariancesAsync(l.Dana, l.W.Plant1), count), "the explained count leaves the list");
    }

    [Theory] // REF-15-AC2: expected 10.5000, tolerance 0.5000 (8 oz): 10.0000 (-0.5000) and 11.0000 (+0.5000) are not flagged, 9.9375 (-0.5625) is; every count stored
    [InlineData("10.0000", "false")]
    [InlineData("9.9375", "true")]
    [InlineData("11.0000", "false")]
    public async Task REF15_AC2_GivenToleranceEdge_WhenCounted_ThenStrictCompare(string net, string flag)
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a2" + net.Replace(".", string.Empty, StringComparison.Ordinal), "10.5000");
        var ev = R9Calc.Id(await R12Rec.CreatedAsync(await CountAsync(l, cyl, D(95), net), $"count {net}"));
        Assert.Equal(flag, await EventColumnAsync(fx, l.Org, ev, "variance_flag"));
        Assert.Equal("10.5000", Lb4(await EventColumnAsync(fx, l.Org, ev, "expected_net_lb")));
    }

    [Fact] // REF-15-AC3: a receive of 25 lb from Gulf Refrigerants (invoice INV-7731) and an addition of 6 lb citing the cylinder: both rows, no stock transaction, on hand 19.0000, the transaction carries cylinder_id
    public async Task REF15_AC3_GivenOwnPurchase_WhenReceivedAndAdded_ThenBothRecordedNoStock()
    {
        var l = await LeakWorldAsync(fx, "15a3");
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, Code(), l.Type, size: "25.0000");
        var stock = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.stock_transaction");
        var rec = await EventOkAsync(l.Dana, cyl, EventBody("receive", T(D(60)), quantity: "25.0000", supplier: "Gulf Refrigerants", invoice: "INV-7731"), "the receive");
        var tx = TxId(await AddOkAsync(l, D(61), "6.0000", cylinder: cyl));
        Assert.Equal("19.0000", await OnHandAsync(l.Dana, cyl));
        Assert.Equal("Gulf Refrigerants", await EventColumnAsync(fx, l.Org, rec, "supplier_name"));
        Assert.Equal("null", await EventColumnAsync(fx, l.Org, rec, "stock_transaction_id"));
        Assert.Equal(cyl.ToString(), await TxColumnAsync(fx, l.Org, tx, "cylinder_id"));
        Assert.Equal(stock, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.stock_transaction"));
    }

    [Fact] // REF-15-AC4: registering the code again in lower case is 409 cylinder_code_exists; changing the refrigerant type is 422; a retired cylinder on a post is 409 cylinder_retired; an R-404A cylinder on an R-410A addition is 422 cylinder_type_mismatch; nothing written
    public async Task REF15_AC4_GivenRegisterRules_WhenBroken_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "15a4");
        var code = Code();
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, code, l.Type);
        await R9Calc.RefusedAsync(await RegisterAsync(l.Dana, CylBody(l.W.Plant1, code.ToLowerInvariant(), l.Type)), 409, CylinderCodeExists, null, "the code in lower case");
        var view = await R9Calc.OkAsync(await CylGetAsync(l.Dana, cyl), "read the cylinder");
        var patch = await PatchAsync(l.Dana, $"{Cylinders}/{cyl}", new Dictionary<string, object?> { ["rowVersion"] = R9Calc.S(view, "rowVersion"), ["refrigerantType"] = TypeChoice("410A") });
        Assert.Equal(422, (int)patch.StatusCode);
        Assert.Equal(l.Type, await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT refrigerant_type FROM app.refrigerant_cylinder WHERE id = @c", ("c", cyl))));
        var retired = await CylinderOkAsync(l.Dana, l.W.Plant1, Code(), l.Type);
        await RetireOkAsync(l.Dana, retired);
        await R9Calc.RefusedAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "6.0000", T(D(30)), cylinder: retired)), 409, CylinderRetired, null, "a retired cylinder");
        await R9Calc.RefusedAsync(await EventAsync(l.Dana, retired, EventBody("receive", T(D(30)), quantity: "5.0000")), 409, CylinderRetired, null, "an event on a retired cylinder");
        await R9Calc.RefusedAsync(await PostAtAsync(l.Dana, AddBody(l.A, TypeChoice("410A"), "6.0000", T(D(30)), cylinder: cyl)), 422, CylinderTypeMismatch, null, "another refrigerant type");
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_cylinder WHERE lower(cylinder_code) = lower(@c)", ("c", code)));
    }

    [Fact] // REF-15-AC5: Leo (edit) reverses the 30 lb receive: on hand drops by 30.0000 and shows overdrawn; again is 409; Tomas (create only) is 403
    public async Task REF15_AC5_GivenReceive_WhenReversed_ThenCancelledOnceAndEditOnly()
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a5");
        await AddOkAsync(l, D(90), "2.0000", cylinder: cyl);
        Assert.Equal("28.0000", await OnHandAsync(l.Dana, cyl));
        var receive = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.refrigerant_cylinder_event WHERE cylinder_id = @c AND event_kind = 'receive'", ("c", cyl)));
        var tomas = await TomasAsync(fx, l.W);
        Assert.Equal(HttpStatusCode.Forbidden, (await EventReverseAsync(tomas.Client, cyl, receive)).StatusCode);
        var leo = await LeoAsync(fx, l.W);
        Is(await EventReverseAsync(leo.Client, cyl, receive), HttpStatusCode.Created, "Leo reverses the receive");
        Assert.Equal("-2.0000", await OnHandAsync(l.Dana, cyl));
        var view = await R9Calc.OkAsync(await CylGetAsync(l.Dana, cyl), "the overdrawn cylinder");
        Assert.Equal("true", R9Calc.S(view["balance"], "overdrawn"));
        await R9Calc.RefusedAsync(await EventReverseAsync(leo.Client, cyl, receive), 409, AlreadyReversed, null, "reverse again");
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, CylEventReversed, receive));
    }

    [Fact] // REF-15-AC6: K5 five times gives one count row and one audit row (200 on repeats); two counts racing are both stored, each with its expected balance, and the variance list shows the unresolved ones
    public async Task REF15_AC6_GivenReplayAndRace_WhenCounted_ThenOneAndBoth()
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a6");
        var op = Guid.NewGuid().ToString();
        var first = R9Calc.Id(await R12Rec.CreatedAsync(await CountAsync(l, cyl, D(95), "25.0000", op), "K5"));
        for (var i = 0; i < 4; i++) Is(await EventAsync(l.Dana, cyl, EventBody("count", T(D(95)), net: "25.0000"), op), HttpStatusCode.OK, "a K5 replay");
        Assert.Equal(2L, await EventRowsAsync(fx, l.Org, cyl));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, CylEvent, first));
        var tomas = await TomasAsync(fx, l.W);
        Now = T(D(96), 10, 5);
        var race = await Task.WhenAll(EventAsync(l.Dana, cyl, EventBody("count", T(D(96)), net: "20.0000"), keepClock: true),
            EventAsync(tomas.Client, cyl, EventBody("count", T(D(96), 10, 1), net: "21.0000"), keepClock: true));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing count"));
        Assert.Equal(4L, await EventRowsAsync(fx, l.Org, cyl));
        var rows = await VariancesAsync(l.Dana, l.W.Plant1);
        foreach (var r in race)
        {
            var id = R9Calc.Id(await R9Calc.OkAsync(r, "race"));
            Assert.Equal("30.0000", Lb4(await EventColumnAsync(fx, l.Org, id, "expected_net_lb")));
            Assert.True(Lists(rows, id), "each racing flagged count is listed");
        }
    }

    [Fact] // REF-15-AC7: Bravo and Lena (out of site) get the unknown-id 404 on the cylinder read and an event; Lena's variance list of Plant 1 is empty; a Bravo cylinder on an Alpha post is 404; an API key is 403 with an audited refusal
    public async Task REF15_AC7_GivenOtherOrgOutOfSiteAndApiKey_WhenUsingCylinder_Then404AndRefused()
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a7");
        await CountAsync(l, cyl, D(95), "20.0000");
        var bravo = await BravoWorldAsync(fx, "15a7");
        foreach (var (c, who) in new[] { (bravo.Dana, "Bravo"), (l.W.Lena, "Lena") })
        {
            await SameNotFoundAsync(() => CylGetAsync(c, Guid.CreateVersion7()), () => CylGetAsync(c, cyl), $"{who} reads the cylinder");
            await SameNotFoundAsync(() => EventAsync(c, Guid.CreateVersion7(), EventBody("receive", T(D(96)), quantity: "1.0000")), () => EventAsync(c, cyl, EventBody("receive", T(D(96)), quantity: "1.0000")), $"{who} records an event");
        }

        await SameNotFoundAsync(() => l.W.Lena.GetAsync($"{Variances}?siteId={Guid.CreateVersion7()}"), () => l.W.Lena.GetAsync($"{Variances}?siteId={l.W.Plant1}"), "Lena lists Plant 1 variances"); // QA fix after r2_int1: spec 5/9 (an out-of-site site id is the unknown 404) wins over the AC wording "the list is empty"
        var bcyl = await CylinderOkAsync(bravo.Dana, bravo.Plant1, Code(), l.Type);
        await SameNotFoundAsync(() => PostAtAsync(l.Dana, AddBody(l.A, l.Type, "1.0000", T(D(97)), cylinder: Guid.CreateVersion7())), () => PostAtAsync(l.Dana, AddBody(l.A, l.Type, "1.0000", T(D(97)), cylinder: bcyl)), "a Bravo cylinder on an Alpha post");
        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create");
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, $"{Cylinders}/{cyl}/events", EventBody("receive", T(D(97)), quantity: "1.0000")), 403, PersonOnly, null, "an API key records an event");
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, l.Org, seq), r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal));
        Assert.Equal(2L, await EventRowsAsync(fx, l.Org, cyl));
    }

    [Fact] // REF-15-AC7 NC1/NC2: Dana reads the cylinder (200) and records an event (201)
    public async Task NC2_REF15_AC7_GivenOwnCylinder_WhenReadAndEvent_ThenServed()
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a7n");
        await R9Calc.OkAsync(await CylGetAsync(l.Dana, cyl), "NC1");
        Is(await EventAsync(l.Dana, cyl, EventBody("weigh_out", T(D(95)), gross: "38.0000", tare: "8.0000", net: "30.0000")), HttpStatusCode.Created, "NC2");
    }

    [Fact] // REF-15-AC8: with each audit action refused in turn, register, update, retire, event and event reversal roll back (no row without its refrigerant.cylinder.* row); healthy, each write has exactly one row
    public async Task REF15_AC8_GivenFailingAudit_WhenEachCylinderWrite_ThenRolledBack()
    {
        var (l, cyl, _) = await CylinderWorldAsync("15a8");
        var code = Code();
        var reg = await R9Calc.WithAuditRefusedAsync(fx, l.Org, CylRegistered, () => RegisterAsync(l.Dana, CylBody(l.W.Plant1, code, l.Type)));
        Assert.False(reg.IsSuccessStatusCode, "register fails with its audit row");
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_cylinder WHERE cylinder_code = @c", ("c", code)));

        var view = await R9Calc.OkAsync(await CylGetAsync(l.Dana, cyl), "read");
        var upd = await R9Calc.WithAuditRefusedAsync(fx, l.Org, CylUpdated,
            () => PatchAsync(l.Dana, $"{Cylinders}/{cyl}", new Dictionary<string, object?> { ["rowVersion"] = R9Calc.S(view, "rowVersion"), ["notes"] = "Valve cap replaced" }));
        Assert.False(upd.IsSuccessStatusCode, "update fails with its audit row");
        Assert.Equal("null", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(notes, 'null') FROM app.refrigerant_cylinder WHERE id = @c", ("c", cyl))));

        var ret = await R9Calc.WithAuditRefusedAsync(fx, l.Org, CylRetired, () => RetireAsync(l.Dana, cyl));
        Assert.False(ret.IsSuccessStatusCode, "retire fails with its audit row");
        Assert.Equal("active", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.refrigerant_cylinder WHERE id = @c", ("c", cyl))));

        var ev = await R9Calc.WithAuditRefusedAsync(fx, l.Org, CylEvent, () => CountAsync(l, cyl, D(95), "29.0000"));
        Assert.False(ev.IsSuccessStatusCode, "an event fails with its audit row");
        Assert.Equal(1L, await EventRowsAsync(fx, l.Org, cyl));

        var receive = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.refrigerant_cylinder_event WHERE cylinder_id = @c", ("c", cyl)));
        var rev = await R9Calc.WithAuditRefusedAsync(fx, l.Org, CylEventReversed, () => EventReverseAsync(l.Dana, cyl, receive));
        Assert.False(rev.IsSuccessStatusCode, "an event reversal fails with its audit row");
        Assert.Equal(1L, await EventRowsAsync(fx, l.Org, cyl));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, CylRegistered, cyl));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, CylEvent, receive));
    }
}
