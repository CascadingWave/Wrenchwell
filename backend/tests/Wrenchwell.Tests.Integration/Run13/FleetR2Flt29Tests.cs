using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-29 (red first): certifier separation (FL12, FL35, FLD6): never the reporting driver (no override, whatever the small-fleet
/// setting); the repairing technician on a safety-critical vehicle only with an approver role (assets.approve), on a low-risk vehicle with an
/// override reason of 10 or more characters (records.separation.overridden); a second person for repair_unnecessary on a review-first group when
/// fleet.dvir.second_certifier_review_first is on (default); the small-fleet exception lets one certifier clear with an override reason and a
/// fleet-manager notice; the report fleet_repair_unnecessary_by_certifier counts per certifier and group.
/// </summary>
public sealed class FleetR2Flt29Tests(TestDatabase fx)
{
    private const string LooseFitting = "Leak was a loose fitting, tightened, test holds 120 psi";

    [Fact] // FLT-29-AC1: a service-brake defect (review first, setting on by default): after Sofia's repair_unnecessary the hold stays active and the defect shows awaiting second certifier; Sofia again is 409 certification_separation; after Tomasz's the hold is cleared
    public async Task FLT29_AC1_GivenReviewFirstDefect_WhenTwoCertifiers_ThenClearedOnlyAfterSecondPerson()
    {
        var d = await DvirWorldAsync(fx, "29a1");
        var sofia = await SofiaAsync(fx, d.W);
        var tomasz = await CertifierAsync(fx, d.W, "Tomasz", [d.North], [d.North]);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, BrakeLeak));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var hold = await HoldOfDefectAsync(fx, d.Org, defect);
        await MoveAsync(fx, d.W, At(3, 8, 20));
        await CertifiedAsync(sofia.Client, id, CertBody("repair_unnecessary", [defect], LooseFitting), "Sofia, the first certifier");
        Assert.Equal("active", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Equal("open", (await DefectRowsAsync(fx, d.Org, id)).Single().Split('|')[1]);
        var list = await (await sofia.Client.GetAsync(ShopListPath(d.North))).Content.ReadAsStringAsync();
        Assert.True(list.Contains("\"awaitingSecondCertifier\":true", StringComparison.Ordinal) || list.Contains("awaiting_second_certifier", StringComparison.Ordinal),
            $"the shop list shows awaiting second certifier: {list}");

        await R9Calc.RefusedAsync(await CertifyAsync(sofia.Client, id, CertBody("repair_unnecessary", [defect], LooseFitting)), 409, Separation, null, "Sofia a second time");
        await CertifiedAsync(tomasz.Client, id, CertBody("repair_unnecessary", [defect], "Re-tested the chamber: no leak at 120 psi"), "Tomasz, the second person");
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Equal("repair_unnecessary", (await DefectRowsAsync(fx, d.Org, id)).Single().Split('|')[1]);
        Assert.Equal(2, (await CertRowsAsync(fx, d.Org)).Count);
    }

    [Fact] // FLT-29-AC2 (negative): Jamal also holds the certifier template at Depot North and small_fleet_exception is true: his certification of his own report is 403 certification_separation, no row, records.dvir.certification_refused
    public async Task FLT29_AC2_GivenReportingDriverIsCertifier_WhenCertifyingOwn_Then403EvenWithException()
    {
        var w = await WorldAsync(fx, "r229a2", At(3, 1, 8));
        var t114 = await TruckAsync(fx, w, "T-114");
        // the badge sign-in needs the Operator and Driver role only; a driver with a template instance signs in with a password and confirms (contract 8)
        var jamal = await R4P.BaselineAsync(fx, w.X, BaselineRoles.OperatorDriver, "Jamal", w.North);
        await R12Rec.CreatedAsync(await InstantiateAsync(w.Dana, CertifierTemplate, jamal.Id, w.North, "One-person shift at Depot North"), "Jamal also certifies");
        await SettingAsync(w, SmallFleet, true, w.North);
        await MoveAsync(fx, w, At(3, 8, 18, 20));
        var id = IdOf(await PostedAsync(jamal.Client, DvirBody(t114, Now, [MarkerLamp], null), "Jamal reports (password session, confirm)"));
        var defect = (await DefectIdsAsync(fx, w.Org, id)).Single();
        await R9Calc.RefusedAsync(await CertifyAsync(jamal.Client, id, CertBody("repair_unnecessary", [defect], "Lens only", overrideReason: "Only certifier on site today")), 403, Separation, null,
            "the reporting driver certifies");
        Assert.Equal(0L, await CertCountAsync(fx, w.Org));
        Assert.Equal(1L, await AuditAboutAsync(fx, w.Org, CertificationRefused, id));
        Assert.Contains("separation", await PayloadAsync(fx, w.Org, CertificationRefused, id), StringComparison.Ordinal);
    }

    [Fact] // FLT-29-AC3: T-114 safety-critical, the order's steps recorded by Ravi (certifier, no approver role): Ravi's certified is 403 certification_separation; Sofia (assets.approve and the template) certifies; on a low-risk vehicle Ravi may certify with a reason of 10 or more characters and records.separation.overridden
    public async Task FLT29_AC3_GivenRepairingTechnician_WhenCertifyingSafetyCriticalAndLowRisk_ThenRefusedThenOverride()
    {
        var d = await DvirWorldAsync(fx, "29a3", safety: true);
        var ravi = await CertifierAsync(fx, d.W, "Ravi", [d.North], [d.North]);
        var sofia = await SofiaAsync(fx, d.W, "assets.approve");
        var t200 = await TruckAsync(fx, d.W, "T-200", company: "AF-200");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var low = IdOf(await DefectReportAsync(d.Jamal, t200, MarkerLamp));
        foreach (var rec in new[] { id, low })
        {
            var wo = (await WorkOrdersOfAsync(fx, d.Org, rec)).Single();
            await StepsDoneByAsync(fx, wo, ravi.Id);
            await OrderStatusAsync(fx, wo, "completed");
        }

        await MoveAsync(fx, d.W, At(3, 9, 10));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var wo114 = (await WorkOrdersOfAsync(fx, d.Org, id)).Single();
        await R9Calc.RefusedAsync(await CertifyAsync(ravi.Client, id, CertBody("certified", [defect], workOrder: wo114)), 403, Separation, null, "Ravi on the safety-critical T-114");
        await CertifiedAsync(sofia.Client, id, CertBody("certified", [defect], workOrder: wo114), "Sofia with the approver role");

        var lowDefect = (await DefectIdsAsync(fx, d.Org, low)).Single();
        var wo200 = (await WorkOrdersOfAsync(fx, d.Org, low)).Single();
        await R9Calc.RefusedAsync(await CertifyAsync(ravi.Client, low, CertBody("certified", [lowDefect], workOrder: wo200)), 403, Separation, null, "Ravi on T-200 without an override reason");
        var shortReason = await CertifyAsync(ravi.Client, low, CertBody("certified", [lowDefect], workOrder: wo200, overrideReason: "too short"));
        Assert.True((int)shortReason.StatusCode is 403 or 422, $"an override reason of 9 characters is refused: {(int)shortReason.StatusCode}");
        Assert.Equal(1L, await CertCountAsync(fx, d.Org));
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        await CertifiedAsync(ravi.Client, low, CertBody("certified", [lowDefect], workOrder: wo200, overrideReason: "Only technician on shift; lamp verified working"), "Ravi on the low-risk T-200");
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, d.Org, seq), r => r.StartsWith(SeparationOverridden + "|", StringComparison.Ordinal));
    }

    [Fact] // FLT-29-AC4: small_fleet_exception approved true (reason "One shop person; decision 2027-03-01") by a second administrator: Sofia alone certifies repair_unnecessary on a review-first defect with an override reason: the hold clears at once, records.separation.overridden, Harriet (fleet manager) is notified, and the report row carries the exception mark
    public async Task FLT29_AC4_GivenSmallFleetException_WhenOneCertifierClears_ThenOverriddenNotifiedAndMarked()
    {
        var d = await DvirWorldAsync(fx, "29a4");
        var sofia = await SofiaAsync(fx, d.W);
        var harriet = await FleetManagerAsync(fx, d.W, "Harriet");
        await SettingAsync(d.W, SmallFleet, true, d.North, reason: "One shop person; decision 2027-03-01");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var hold = await HoldOfDefectAsync(fx, d.Org, defect);
        await MoveAsync(fx, d.W, At(3, 8, 20));
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        await CertifiedAsync(sofia.Client, id, CertBody("repair_unnecessary", [defect], "Bulge was mud packed on the sidewall", overrideReason: "Only certifier on site, checked with fleet manager by phone"),
            "Sofia alone under the exception");
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, d.Org, seq), r => r.StartsWith(SeparationOverridden + "|", StringComparison.Ordinal));
        Assert.Equal(1L, await NoticesAsync(fx, d.Org, SmallFleetNotice, harriet.Id));
        var rows = await (await harriet.Client.GetAsync($"{F13.V1}/reports/fleet_repair_unnecessary_by_certifier/rows?siteId={d.North}&from={D(3, 1)}&to={D(3, 31)}")).Content.ReadAsStringAsync();
        Assert.Contains("exception", rows, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-29-AC5: Sofia's wrong repair_unnecessary on 8 March: superseding it with not_certified is 409 certification_irreversible; her dated addendum "Certified in error; vehicle re-inspected" is stored; the original certification is unchanged and readable; the hold stays cleared
    public async Task FLT29_AC5_GivenWrongCertification_WhenSupersededThenAddendum_Then409AndAddendumKept()
    {
        var d = await DvirWorldAsync(fx, "29a5");
        var sofia = await SofiaAsync(fx, d.W, "pack_records.edit");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, HornDead));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var hold = await HoldOfDefectAsync(fx, d.Org, defect);
        await MoveAsync(fx, d.W, At(3, 8, 20));
        await CertifiedAsync(sofia.Client, id, CertBody("repair_unnecessary", [defect], "Horn works when tested"), "the wrong certification");
        var original = (await CertRowsAsync(fx, d.Org)).Single();
        await R9Calc.RefusedAsync(await CertifyAsync(sofia.Client, id, CertBody("not_certified", [defect], "Horn fails intermittently", supersedes: Guid.Parse(original.Split('|')[0]))), 409,
            Irreversible, null, "supersede");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(sofia.Client, id, null, null, "Certified in error; vehicle re-inspected"), "the dated addendum");
        Assert.Equal([original], await CertRowsAsync(fx, d.Org));
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Contains("Certified in error; vehicle re-inspected", (await R2Pack.EffectiveAsync(sofia.Client, id)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-29-AC6 (Developer fix F1265-M: the report window is the database-clock date of the certifications): during March Sofia 3 repair_unnecessary on tires and 1 on service brakes, Tomasz 2 on tires: Harriet's report for Depot North (1 to 31 March) reads Sofia tires 3, Sofia service brakes 1, Tomasz tires 2; the export has the same rows; Bravo's user and a Depot South user get the 404 for Depot North
    public async Task FLT29_AC6_GivenMarchCertifications_WhenReportRun_ThenCountsPerCertifierAndGroupAndIsolated()
    {
        var d = await DvirWorldAsync(fx, "29a6", alsoSouth: true);
        var sofia = await SofiaAsync(fx, d.W);
        var tomasz = await CertifierAsync(fx, d.W, "Tomasz", [d.North], [d.North]);
        var harriet = await FleetManagerAsync(fx, d.W, "Harriet");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge, new Df("tires", "Right rear tire", "cut in the tread"), new Df("tires", "Left rear tire", "tread worn"), BrakeLeak));
        var defects = await DefectIdsAsync(fx, d.Org, id);
        await MoveAsync(fx, d.W, At(3, 9, 9));
        foreach (var e in defects) await CertifiedAsync(sofia.Client, id, CertBody("repair_unnecessary", [e], "Checked on the shop floor; within limits"), "Sofia");
        foreach (var e in defects.Take(2)) await CertifiedAsync(tomasz.Client, id, CertBody("repair_unnecessary", [e], "Second check on the shop floor; within limits"), "Tomasz");

        // Developer fix (finding F1265-M, R2 review nit): certified_at is the database clock of the certifier's transaction (was the scenario clock,
        // 9 March), so the report window is the database-clock date of the call, one day either side (was 1 to 31 March of the scenario year)
        var dbToday = DateOnly.Parse(await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD')")),
            System.Globalization.CultureInfo.InvariantCulture);
        var from = dbToday.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var to = dbToday.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var path = $"{F13.V1}/reports/fleet_repair_unnecessary_by_certifier/rows?siteId={d.North}&from={from}&to={to}";
        var rows = await R9Calc.ListAsync(harriet.Client, path); // NC1
        Assert.Equal(3, rows.Length);
        string Cell(string who, string group) => rows.Where(r => r.ToJsonString().Contains(who, StringComparison.Ordinal) && r.ToJsonString().Contains(group, StringComparison.Ordinal))
            .Select(r => R9Calc.S(r, "count") ?? string.Empty).SingleOrDefault() ?? "none";
        Assert.Equal(("3", "1", "2"), (Cell(sofia.Name, "tires"), Cell(sofia.Name, "service_brakes"), Cell(tomasz.Name, "tires")));
        var csv = await (await harriet.Client.GetAsync($"{F13.V1}/reports/fleet_repair_unnecessary_by_certifier/export.csv?siteId={d.North}&from={from}&to={to}")).Content.ReadAsStringAsync();
        Assert.Equal(3, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1); // NC2: header plus the same three rows

        var bravo = await BravoFleetAsync(fx, d.W, "29a6");
        var bravoUser = await R4P.PersonAsync(fx, bravo, "BravoRep", [], "reports.view", "assets.view");
        var southUser = await R4P.PersonAsync(fx, d.W.X, "SouthRep", [d.South], "reports.view", "assets.view");
        foreach (var c in new[] { bravoUser.Client, southUser.Client })
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(path)).StatusCode);
    }
}
