using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-16 (red first, NET-NEW): the disposition event of a cylinder (held, returned_to_supplier, sent_to_reclaimer, destroyed,
/// sold, other) with its field rules (recipient, reclaimer answer, acknowledgement of refrigerant_disposition_notice for a sale to a
/// non-reclaimer, date, pounds, note), its effect on the expected balance, the audit payload notice_code and notice_acknowledged, reversal
/// once, replay x5 and isolation. The content side (no legal claim, counsel to confirm) is Run14RoundR2Tests.REF16_AC4.
/// </summary>
public sealed class RefrigerantR2Ref16Tests(TestDatabase fx)
{
    private async Task<(LW L, Guid Cyl)> RecoveredAsync(string key, string onHand = "14.0000")
    {
        var l = await LeakWorldAsync(fx, key);
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-" + Hex(4).ToUpperInvariant(), l.Type, condition: "recovered");
        await EventOkAsync(l.Dana, cyl, EventBody("receive", T(D(100)), quantity: onHand), "recovered refrigerant in");
        return (l, cyl);
    }

    private static Dictionary<string, object?> Sold(DateOnly d, string? recipient, bool? reclaimer, bool? ack, string lb = "14.0000") =>
        EventBody("disposition", T(d), quantity: lb, disposition: "sold", recipient: recipient, reclaimer: reclaimer, disposedOn: Ds(d), acknowledged: ack);

    [Fact] // REF-16-AC1: sold 14 lb without a recipient is 422 on recipientName, to a non-reclaimer without the acknowledgement 422 on noticeAcknowledged, with it stored; the balance drops by 14.0000; the audit row carries notice_code and notice_acknowledged true
    public async Task REF16_AC1_GivenSale_WhenRecorded_ThenRecipientAndAcknowledgementRequired()
    {
        var (l, cyl) = await RecoveredAsync("16a1");
        var e1 = await F13.ErrorsAsync(await EventAsync(l.Dana, cyl, Sold(D(110), null, false, true)), "sold without a recipient");
        Assert.True(e1.ContainsKey("recipientName"), "the 422 names recipientName: " + string.Join(", ", e1.Keys));
        var e2 = await F13.ErrorsAsync(await EventAsync(l.Dana, cyl, Sold(D(110), "Gulf Refrigerants", false, null)), "sold without the acknowledgement");
        Assert.True(e2.ContainsKey("noticeAcknowledged"), "the 422 names noticeAcknowledged: " + string.Join(", ", e2.Keys));
        Assert.Equal(1L, await EventRowsAsync(fx, l.Org, cyl));
        var ev = await EventOkAsync(l.Dana, cyl, Sold(D(110), "Gulf Refrigerants", false, true), "sold with the acknowledgement");
        Assert.Equal("0.0000", await OnHandAsync(l.Dana, cyl));
        var audit = await AuditTextAsync(fx, l.Org, CylEvent, ev);
        Assert.Contains("refrigerant_disposition_notice", audit, StringComparison.Ordinal);
        Assert.Contains("notice_acknowledged", audit, StringComparison.Ordinal);
        Assert.Equal("true", await EventColumnAsync(fx, l.Org, ev, "notice_acknowledged"));
    }

    [Fact] // REF-16-AC2: sent_to_reclaimer 6 lb to Delta Reclaim with its date and held with no pounds are both stored; only the first changes the balance; the reclaimer row needs the recipient and the date
    public async Task REF16_AC2_GivenReclaimerAndHeld_WhenRecorded_ThenStoredAndOnlyFirstCounts()
    {
        var (l, cyl) = await RecoveredAsync("16a2");
        var d = D(121);
        var noDate = await F13.ErrorsAsync(await EventAsync(l.Dana, cyl, EventBody("disposition", T(d), quantity: "6.0000", disposition: "sent_to_reclaimer", recipient: "Delta Reclaim")), "no date");
        Assert.True(noDate.ContainsKey("disposedOn"), "the 422 names disposedOn: " + string.Join(", ", noDate.Keys));
        var noRecipient = await F13.ErrorsAsync(await EventAsync(l.Dana, cyl, EventBody("disposition", T(d), quantity: "6.0000", disposition: "sent_to_reclaimer", disposedOn: Ds(d))), "no recipient");
        Assert.True(noRecipient.ContainsKey("recipientName"), "the 422 names recipientName: " + string.Join(", ", noRecipient.Keys));
        await EventOkAsync(l.Dana, cyl, EventBody("disposition", T(d), quantity: "6.0000", disposition: "sent_to_reclaimer", recipient: "Delta Reclaim", disposedOn: Ds(d)), "to the reclaimer");
        Assert.Equal("8.0000", await OnHandAsync(l.Dana, cyl));
        var held = await EventOkAsync(l.Dana, cyl, EventBody("disposition", T(d.AddDays(1)), disposition: "held"), "held");
        Assert.Equal("8.0000", await OnHandAsync(l.Dana, cyl));
        Assert.Equal("null", await EventColumnAsync(fx, l.Org, held, "quantity_lb"));
        Assert.Equal("null", await EventColumnAsync(fx, l.Org, held, "disposed_on"));
    }

    [Fact] // REF-16-AC3: other without a note (422 note), destroyed with 0 lb (422 quantityLb) and sold with the reclaimer answer missing (422 recipientIsReclaimer): no row; a direct insert of a disposition with no code is refused by the CHECK
    public async Task REF16_AC3_GivenBadFields_WhenRecorded_Then422AndCheck()
    {
        var (l, cyl) = await RecoveredAsync("16a3");
        var d = D(121);
        foreach (var (body, field) in new[]
        {
            (EventBody("disposition", T(d), quantity: "1.0000", disposition: "other", disposedOn: Ds(d)), "note"),
            (EventBody("disposition", T(d), quantity: "0.0000", disposition: "destroyed", disposedOn: Ds(d)), "quantityLb"),
            (Sold(d, "Gulf Refrigerants", null, true), "recipientIsReclaimer"),
        })
        {
            var errors = await F13.ErrorsAsync(await EventAsync(l.Dana, cyl, body), field);
            Assert.True(errors.ContainsKey(field), $"the 422 names {field}: {string.Join(", ", errors.Keys)}");
        }

        Assert.Equal(1L, await EventRowsAsync(fx, l.Org, cyl));
        var ok = await EventOkAsync(l.Dana, cyl, EventBody("disposition", T(d), disposition: "held"), "held");
        var copy = await R9Calc.RowCopyAsync(fx, l.Org, "refrigerant_cylinder_event", o => { o["disposition_code"] = null; o["operation_key"] = Guid.NewGuid().ToString(); }, "id = @e", ("e", ok));
        var insert = await R9Calc.InsertCopySqlAsync(fx, "refrigerant_cylinder_event");
        var ex = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, insert, ("j", copy)));
        Assert.True(ex?.SqlState == "23514", $"a disposition with no code is refused by the CHECK: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // REF-16-AC5: K6 five times gives one event row and one audit row; two persons reversing the sale at once: one succeeds, one 409; the balance returns by 14.0000 once
    public async Task REF16_AC5_GivenReplayAndRacingReversals_WhenRecorded_ThenOnce()
    {
        var (l, cyl) = await RecoveredAsync("16a5");
        var op = Guid.NewGuid().ToString();
        var ev = R9Calc.Id(await R12Rec.CreatedAsync(await EventAsync(l.Dana, cyl, Sold(D(110), "Gulf Refrigerants", false, true), op), "K6"));
        for (var i = 0; i < 4; i++) Is(await EventAsync(l.Dana, cyl, Sold(D(110), "Gulf Refrigerants", false, true), op), HttpStatusCode.OK, "a K6 replay");
        Assert.Equal(2L, await EventRowsAsync(fx, l.Org, cyl));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, CylEvent, ev));
        var leo = await LeoAsync(fx, l.W);
        var race = await Task.WhenAll(EventReverseAsync(l.Dana, cyl, ev), EventReverseAsync(leo.Client, cyl, ev));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], race.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        Assert.Equal("14.0000", await OnHandAsync(l.Dana, cyl));
    }

    [Fact] // REF-16-AC6: Bravo and Lena (out of site) recording a disposition or reading the event list get the unknown-id 404; nothing written
    public async Task REF16_AC6_GivenOtherOrgAndOutOfSite_WhenDisposing_Then404()
    {
        var (l, cyl) = await RecoveredAsync("16a6");
        var bravo = await BravoAsync(fx, "16a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (l.W.Lena, "Lena") })
        {
            await SameNotFoundAsync(() => EventAsync(c, Guid.CreateVersion7(), Sold(D(110), "Gulf Refrigerants", true, null)), () => EventAsync(c, cyl, Sold(D(110), "Gulf Refrigerants", true, null)), $"{who} disposes");
            await SameNotFoundAsync(() => c.GetAsync($"{Cylinders}/{Guid.CreateVersion7()}/events"), () => c.GetAsync($"{Cylinders}/{cyl}/events"), $"{who} reads the events");
        }

        Assert.Equal(1L, await EventRowsAsync(fx, l.Org, cyl));
    }

    [Fact] // REF-16-AC6 NC1/NC2: Dana reads the events (200) and records a held disposition (201)
    public async Task NC2_REF16_AC6_GivenOwnCylinder_WhenReadAndHeld_ThenServed()
    {
        var (l, cyl) = await RecoveredAsync("16a6n");
        await R9Calc.OkAsync(await l.Dana.GetAsync($"{Cylinders}/{cyl}/events"), "NC1");
        Is(await EventAsync(l.Dana, cyl, EventBody("disposition", T(D(110)), disposition: "held")), HttpStatusCode.Created, "NC2");
    }
}
