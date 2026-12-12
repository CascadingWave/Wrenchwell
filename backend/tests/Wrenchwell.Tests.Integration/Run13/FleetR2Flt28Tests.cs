using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-28 (red first): the certification of a DVIR defect (contract 4; D5). POST /fleet/dvir/{id}/certifications needs
/// pack_records.sign at the site AND an active fleet_dvir_certifier instance there (403 otherwise); "certified" needs every linked work order
/// Completed (409 certification_work_order_not_completed naming the order and its status); a reason only for repair_unnecessary (422
/// reason_required); the certification clears the hold in the same transaction (clear_on_certification); irreversible (409
/// certification_irreversible); concurrency one certification per hold (409 hold_already_cleared). Refusals write
/// records.dvir.certification_refused.
/// </summary>
public sealed class FleetR2Flt28Tests(TestDatabase fx)
{
    private const string LensOnly = "Marker lamp lens cover only; bulb and wiring checked, lamp works";

    private sealed record Rep(Dv D, Guid Report, Guid Defect, Guid Hold, Guid Wo);

    /// <summary>A signed report on T-114 (8 March 18:20) with one defect of <paramref name="defect"/>, its hold and its work order.</summary>
    private async Task<Rep> ReportAsync(string key, Df? defect = null, bool safety = false)
    {
        var d = await DvirWorldAsync(fx, key, safety: safety);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, defect ?? MarkerLamp));
        var e = (await DefectIdsAsync(fx, d.Org, id)).Single();
        return new Rep(d, id, e, await HoldOfDefectAsync(fx, d.Org, e), (await WorkOrdersOfAsync(fx, d.Org, id)).Single());
    }

    [Fact] // FLT-28-AC1: WO in progress; Sofia (certifier at Depot North) posts certified with the order at 20:15: 409 certification_work_order_not_completed naming the order and its status; no certification row; the hold stays active; records.dvir.certification_refused
    public async Task FLT28_AC1_GivenOrderInProgress_WhenCertified_Then409AndRefusalAudited()
    {
        var r = await ReportAsync("28a1");
        var sofia = await SofiaAsync(fx, r.D.W);
        await OrderStatusAsync(fx, r.Wo, "in_progress");
        await MoveAsync(fx, r.D.W, At(3, 8, 20, 15));
        var number = (await WorkOrderRowAsync(fx, r.D.Org, r.Wo)).Split('|')[5];
        var text = await R9Calc.RefusedAsync(await CertifyAsync(sofia.Client, r.Report, CertBody("certified", [r.Defect], workOrder: r.Wo)), 409, WoNotCompleted, null, "certified while in progress");
        Assert.True(text.Contains(number, StringComparison.Ordinal) || text.Contains(r.Wo.ToString(), StringComparison.OrdinalIgnoreCase), $"the refusal names the order: {text}");
        Assert.Contains("in_progress", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
        Assert.Equal(1L, await AuditAboutAsync(fx, r.D.Org, CertificationRefused, r.Report));
        Assert.Contains("work_order_not_completed", await PayloadAsync(fx, r.D.Org, CertificationRefused, r.Report), StringComparison.Ordinal);
    }

    [Fact] // FLT-28-AC2 (negative): repair_unnecessary with an empty reason is 422 reason_required and writes nothing; with the reason one certification, the defect becomes repair_unnecessary and the hold is cleared in the same transaction
    public async Task FLT28_AC2_GivenRepairUnnecessary_WhenNoReasonThenReason_Then422ThenClearedAtOnce()
    {
        var r = await ReportAsync("28a2");
        var sofia = await SofiaAsync(fx, r.D.W);
        await MoveAsync(fx, r.D.W, At(3, 8, 20, 15));
        await R9Calc.RefusedAsync(await CertifyAsync(sofia.Client, r.Report, CertBody("repair_unnecessary", [r.Defect], "")), 422, ReasonRequired, null, "no reason");
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        await CertifiedAsync(sofia.Client, r.Report, CertBody("repair_unnecessary", [r.Defect], LensOnly), "with the reason");
        var cert = Assert.Single(await CertRowsAsync(fx, r.D.Org)).Split('|');
        Assert.Equal(("repair_unnecessary", sofia.Id.ToString(), LensOnly), (cert[1], cert[2], cert[4]));
        Assert.Equal("repair_unnecessary", (await DefectRowsAsync(fx, r.D.Org, r.Report)).Single().Split('|')[1]);
        var hold = (await HoldRowsAsync(fx, r.D.Org, r.D.T114)).Single().Split('|');
        Assert.Equal(("cleared", cert[0]), (hold[1], hold[5]));
    }

    /// <summary>Developer fix (F1265-M): the database clock (UTC) as the test reads it, for a certified_at window.</summary>
    private static async Task<DateTimeOffset> DbNowAsync(TestDatabase fx, Guid org) =>
        DateTimeOffset.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')")),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);

    [Fact] // FLT-28-AC3: the work order Completed on 9 March 14:30; Sofia posts certified ("Repaired"): stored with certifier, server time (Developer fix F1265-M: the database clock), meaning and the order; the defect repaired; the hold cleared by the certification (clear_certification_id); records.certification.recorded and assets.hold.cleared
    public async Task FLT28_AC3_GivenCompletedOrder_WhenCertified_ThenRepairedAndHoldCleared()
    {
        var r = await ReportAsync("28a3");
        var sofia = await SofiaAsync(fx, r.D.W);
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 30));
        await OrderStatusAsync(fx, r.Wo, "completed");
        await MoveAsync(fx, r.D.W, At(3, 9, 14, 40));
        // Developer fix (finding F1265-M, R2 review nit): certified_at is the database clock of the certifier's transaction (was: the scenario
        // clock, 9 March 14:40), so the check is a database-clock window around the call
        var dbBefore = await DbNowAsync(fx, r.D.Org);
        await CertifiedAsync(sofia.Client, r.Report, CertBody("certified", [r.Defect], workOrder: r.Wo), "Sofia certifies repaired");
        var dbAfter = await DbNowAsync(fx, r.D.Org);
        var cert = Assert.Single(await CertRowsAsync(fx, r.D.Org)).Split('|');
        Assert.Equal(("certified", sofia.Id.ToString(), r.Wo.ToString()), (cert[1], cert[2], cert[3]));
        var certifiedAt = DateTimeOffset.Parse(await fx.AsAppAsync(r.D.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(certified_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"') FROM app.certification WHERE id = @i", ("i", Guid.Parse(cert[0])))),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
        Assert.InRange(certifiedAt, dbBefore.AddSeconds(-1), dbAfter.AddSeconds(1));
        Assert.Equal("repaired", (await DefectRowsAsync(fx, r.D.Org, r.Report)).Single().Split('|')[1]);
        var hold = (await HoldRowsAsync(fx, r.D.Org, r.D.T114)).Single().Split('|');
        Assert.Equal(("cleared", cert[0]), (hold[1], hold[5]));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.D.Org, CertificationRecorded, Guid.Parse(cert[0])));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.D.Org, HoldCleared, r.Hold));
        Assert.Equal(1L, await AuditAboutAsync(fx, r.D.Org, DefectCertified, r.Defect));
    }

    [Fact] // FLT-28-AC4: Ravi (pack_records.sign, no certifier template) and Sofia (template at Depot South only, person verbs at both depots) are 403 for Depot North's report and nothing is written; later Sofia (template at Depot North) trying to supersede the clearing certification is 409 certification_irreversible
    public async Task FLT28_AC4_GivenNoTemplateAtSite_WhenCertifying_Then403AndReversal409()
    {
        var r = await ReportAsync("28a4");
        // Developer fix after green run 3: a Fleet role template instantiates only where Fleet is on (F1248); Depot South is switched on first
        await SwitchOnAsync(r.D.W.X, r.D.W.PackId, r.D.South);
        var ravi = await R4P.PersonAsync(fx, r.D.W.X, "Ravi", [r.D.North], "assets.view", "work_orders.view", "pack_records.view", "pack_records.sign");
        var sofiaSouth = await CertifierAsync(fx, r.D.W, "SofiaS", [r.D.North, r.D.South], [r.D.South]);
        await MoveAsync(fx, r.D.W, At(3, 8, 20, 15));
        foreach (var c in new[] { ravi.Client, sofiaSouth.Client })
            Assert.Equal(HttpStatusCode.Forbidden, (await CertifyAsync(c, r.Report, CertBody("repair_unnecessary", [r.Defect], LensOnly))).StatusCode);
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));

        var sofia = await SofiaAsync(fx, r.D.W);
        await CertifiedAsync(sofia.Client, r.Report, CertBody("repair_unnecessary", [r.Defect], LensOnly), "the clearing certification");
        var first = Guid.Parse((await CertRowsAsync(fx, r.D.Org)).Single().Split('|')[0]);
        await R9Calc.RefusedAsync(await CertifyAsync(sofia.Client, r.Report, CertBody("not_certified", [r.Defect], "Reversed: lamp still out", supersedes: first)), 409, Irreversible, null,
            "supersede through the fleet route");
        await R9Calc.RefusedAsync(await R3Sig.CertifyAsync(sofia.Client, R3Sig.CertBody("not_certified", "asset", r.D.T114, "Reversed: lamp still out", null, null, first, CertType)), 409, Irreversible,
            null, "supersede through the generic certification route");
        Assert.Single(await CertRowsAsync(fx, r.D.Org));
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
    }

    [Fact] // FLT-28-AC5: Bravo's certifier and an Alpha certifier at Depot South only posting a certification for Alpha's Depot North report get the unknown-id 404 body; no certification row
    public async Task FLT28_AC5_GivenBravoAndOutOfSiteCertifiers_WhenCertifying_ThenSame404()
    {
        var r = await ReportAsync("28a5");
        // Developer fix after green run 3: a Fleet role template instantiates only where Fleet is on (F1248); Depot South is switched on first
        await SwitchOnAsync(r.D.W.X, r.D.W.PackId, r.D.South);
        var bravo = await BravoFleetAsync(fx, r.D.W, "28a5");
        var bravoCert = await R4P.PersonAsync(fx, bravo, "BravoCert", [], "assets.view", "work_orders.view", "pack_records.view", "pack_records.sign");
        await R12Rec.CreatedAsync(await InstantiateAsync(bravo.AdminA, CertifierTemplate, bravoCert.Id, bravo.South, "Certifies at Bravo"), "Bravo certifier template");
        var south = await CertifierAsync(fx, r.D.W, "SouthCert", [r.D.South], [r.D.South]);
        await MoveAsync(fx, r.D.W, At(3, 8, 20, 15));
        foreach (var c in new[] { bravoCert.Client, south.Client })
            await SameNotFoundAsync(() => CertifyAsync(c, Guid.CreateVersion7(), CertBody("repair_unnecessary", [r.Defect], LensOnly)),
                () => CertifyAsync(c, r.Report, CertBody("repair_unnecessary", [r.Defect], LensOnly)), "certify Alpha's report");
        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal(0L, await CertCountAsync(fx, bravo.Org));
    }

    [Fact] // FLT-28-AC5 NC1/NC2: Sofia at Depot North certifies (201) and then reads the report and sees the hold cleared
    public async Task NC2_FLT28_AC5_GivenSofia_WhenCertifyingAndReading_ThenServedAndCleared()
    {
        var r = await ReportAsync("28a5n");
        var sofia = await SofiaAsync(fx, r.D.W);
        await MoveAsync(fx, r.D.W, At(3, 8, 20, 15));
        await CertifiedAsync(sofia.Client, r.Report, CertBody("repair_unnecessary", [r.Defect], LensOnly), "NC1: Sofia certifies");
        await R2Pack.GetAsync(sofia.Client, r.Report); // NC2
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, r.D.Org, r.Hold));
    }

    [Fact] // FLT-28-AC6: a report with two defects (two holds); Sofia certifies the whole report while Tomasz certifies the first defect at the same moment: one certification per hold at most, the loser 409 hold_already_cleared, no hold half-cleared (state cleared exactly when a certification clears it)
    public async Task FLT28_AC6_GivenTwoHolds_WhenReportAndDefectCertifiedAtOnce_ThenOnePerHoldAndLoser409()
    {
        var d = await DvirWorldAsync(fx, "28a6");
        var sofia = await SofiaAsync(fx, d.W);
        var tomasz = await CertifierAsync(fx, d.W, "Tomasz", [d.North], [d.North]);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp, HornDead));
        var defects = await DefectIdsAsync(fx, d.Org, id);
        await MoveAsync(fx, d.W, At(3, 8, 20, 15));
        var both = await Task.WhenAll(
            CertifyAsync(sofia.Client.Clone(Host(fx)), id, CertBody("repair_unnecessary", defects, LensOnly, scope: "report")),
            CertifyAsync(tomasz.Client.Clone(Host(fx)), id, CertBody("repair_unnecessary", [defects[0]], "Lamp works after the lens was reseated")));
        Assert.Equal(1, both.Count(x => x.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(x => !x.IsSuccessStatusCode), 409, HoldAlreadyCleared, null, "the losing certification");
        foreach (var e in defects)
        {
            var hold = await HoldOfDefectAsync(fx, d.Org, e);
            var certs = await fx.CountAsync(d.Org, "SELECT count(*) FROM app.hold h JOIN app.certification c ON c.id = h.clear_certification_id WHERE h.id = @h", ("h", hold));
            Assert.True(certs <= 1, "one clearing certification per hold at most");
            Assert.Equal(certs == 1 ? "cleared" : "active", await R5.HoldStateAsync(fx, d.Org, hold));
        }

        Assert.True(await CertCountAsync(fx, d.Org) is 1 or 2, "the winner's certifications only");
    }
}
