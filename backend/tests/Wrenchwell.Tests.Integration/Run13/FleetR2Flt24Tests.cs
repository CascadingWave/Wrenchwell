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
/// Run 13 R2, FLT-24 (red first): driver access without widening the Operator and Driver role (FL8, contract 7 and 8). The driver acts only
/// through the checklists.execute fleet routes; a badge session (shared device) needs the signer's own PIN on every signature, a wrong PIN counts
/// toward the badge lockout, the PIN reset stays users.administer; pack off means no entry point (404).
/// </summary>
public sealed class FleetR2Flt24Tests(TestDatabase fx)
{
    [Fact] // FLT-24-AC1: at 06:10 Jamal's start read of T-114 answers 200 with the vehicle name, the group list, no hold and the last report summary
    public async Task FLT24_AC1_GivenBadgeDriver_WhenStartingT114_ThenVehicleGroupsNoHoldLastReport()
    {
        var d = await DvirWorldAsync(fx, "24a1");
        await MoveAsync(fx, d.W, At(3, 7, 17));
        var earlier = IdOf(await NoDefectReportAsync(d.Jamal, d.T114));
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        var start = await StartAsync(d.Jamal.Client, d.T114);
        Assert.Contains("T-114", start["vehicle"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(GroupCodes.Length, R9Calc.Items(start["groups"]).Length);
        Assert.Empty(R9Calc.Items(start["holds"]));
        Assert.Equal(earlier, R9Calc.G(start["lastReport"], "id"));
    }

    [Fact] // FLT-24-AC2: on a shared tablet Jamal signs report 1 with PIN 4821, report 2 with no PIN is 403 pin_required and writes nothing; Amara signed in on the same tablet cannot sign with Jamal's PIN (403) and signs with her own
    public async Task FLT24_AC2_GivenSharedTablet_WhenSigningTwiceAndSecondDriver_ThenEverySignatureNeedsOwnPin()
    {
        var d = await DvirWorldAsync(fx, "24a2");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        await DefectReportAsync(d.Jamal, d.T114, TireBulge);
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(t120, Now, [MarkerLamp], null)), 403, PinRequired, null, "report 2 without a PIN");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org, t120));

        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin, device: d.Jamal.Device);
        await R9Calc.RefusedAsync(await PostAsync(amara.Client, DvirBody(t120, Now, [MarkerLamp], JamalPin)), 403, PinInvalid, null, "Amara with Jamal's PIN");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org, t120));
        var mine = IdOf(await DefectReportAsync(amara, t120, MarkerLamp));
        Assert.Equal(amara.Id.ToString(), (await RecordRowAsync(fx, d.Org, mine)).Split('|')[3]);
    }

    [Fact] // FLT-24-AC3 (negative): Jamal's POST /pack-records for type dvir, POST /pack-records/{id}/sign, POST /holds/{id}/clear and POST /fleet/dvir/{id}/certifications each answer 403 and write nothing; the role's own actions through /fleet/dvir succeed
    public async Task FLT24_AC3_GivenOperatorDriver_WhenCallingOtherRoutes_Then403AndFleetRoutesWork()
    {
        var d = await DvirWorldAsync(fx, "24a3");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var report = await DefectReportAsync(d.Jamal, d.T114, TireBulge); // the role's action succeeds
        var id = IdOf(report);
        var hold = Guid.Parse((await HoldRowsAsync(fx, d.Org, d.T114)).Single().Split('|')[0]);
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var records = await DvirCountAsync(fx, d.Org);
        var seq = await R12Rec.SeqAsync(fx, d.Org);

        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.CreateAsync(d.Jamal.Client, R2Pack.RecordBody(Rt, d.North, "DVIR-JR", new() { ["occurred_at"] = Iso(Now) }, d.T114))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.SignAsync(d.Jamal.Client, id, "driver_report", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R5.ClearAsync(d.Jamal.Client, hold)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CertifyAsync(d.Jamal.Client, id, CertBody("repair_unnecessary", [defect], "Bulge was mud on the sidewall"))).StatusCode);

        Assert.Equal(records, await DvirCountAsync(fx, d.Org));
        Assert.Equal("active", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Equal(0L, await CertCountAsync(fx, d.Org));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, d.Org, seq), r => r.StartsWith(CertificationRecorded + "|", StringComparison.Ordinal) || r.StartsWith(HoldCleared + "|", StringComparison.Ordinal));
        await R9Calc.OkAsync(await d.Jamal.Client.GetAsync(StartPath(d.T114)), "start read");
        await R9Calc.OkAsync(await d.Jamal.Client.GetAsync(MinePath(d.North, D(3, 8))), "own reports of the day");
    }

    [Fact] // FLT-24-AC4: wrong PINs on a report until the badge locks (lockout_threshold of the organization): the start text says "Ask an administrator to reset your PIN"; the Supervisor's PIN reset is 403 and the lock stays; the administrator's reset succeeds and is audited (badge.pin_reset)
    public async Task FLT24_AC4_GivenWrongPinsUntilLocked_WhenSupervisorThenAdministratorResets_Then403ThenReset()
    {
        var d = await DvirWorldAsync(fx, "24a4");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var threshold = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold::int FROM app.tenant_configuration"));
        for (var i = 0; i < threshold; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], "0000"))).StatusCode);
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        Assert.True(await fx.CountAsync(d.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND locked_until IS NOT NULL", ("u", d.Jamal.Id)) == 1,
            "the wrong signature PINs count toward the badge lockout");
        var locked = await (await d.Jamal.Client.GetAsync(StartPath(d.T114))).Content.ReadAsStringAsync();
        Assert.Contains(AskAdministrator, locked, StringComparison.Ordinal);

        var sofia = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.Supervisor, "SofiaSup", d.North);
        var reset = $"{F13.V1}/users/{d.Jamal.Id}/badge/pin";
        // Developer fix after green run 3: the badge PIN policy refuses a PIN of one repeated digit ("5555" answered 422); the reset uses 5285
        Assert.Equal(HttpStatusCode.Forbidden, (await sofia.Client.PostAsync(reset, new { pin = "5285", reason = "Shift reset" })).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND locked_until IS NOT NULL", ("u", d.Jamal.Id)));
        await R9Calc.OkAsync(await d.Dana.PostAsync(reset, new { pin = "5285", reason = "Driver locked out at the start of shift" }), "Harriet resets the PIN");
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, PinReset, d.Jamal.Id));
    }

    [Fact] // FLT-24-AC5: Bravo's badge driver and an Alpha driver at Depot South only get the unknown-id 404 body on GET /fleet/dvir/start/{T-114}, with no vehicle name
    public async Task FLT24_AC5_GivenBravoAndOutOfSiteDrivers_WhenStarting_ThenSame404NoName()
    {
        var d = await DvirWorldAsync(fx, "24a5", alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        var bravo = await BravoFleetAsync(fx, d.W, "24a5");
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        var south = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        foreach (var who in new[] { colin, south })
        {
            await SameNotFoundAsync(() => who.Client.GetAsync(StartPath(Guid.CreateVersion7())), () => who.Client.GetAsync(StartPath(d.T114)), who.Name + " starts T-114");
            Assert.DoesNotContain("T-114", await (await who.Client.GetAsync(StartPath(d.T114))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact] // FLT-24-AC5 NC1/NC2: Jamal at Depot North starts T-114 (200) and posts (201)
    public async Task NC2_FLT24_AC5_GivenJamal_WhenStartingAndPosting_Then200And201()
    {
        var d = await DvirWorldAsync(fx, "24a5n");
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        await StartAsync(d.Jamal.Client, d.T114); // NC1
        await NoDefectReportAsync(d.Jamal, d.T114); // NC2
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-24-AC6: with Fleet switched off at Depot North and a signed report kept, the start read and the post answer 404 (the unknown body), and the report stays readable by a person with pack_records.view
    public async Task FLT24_AC6_GivenPackOff_WhenStartingAndPosting_Then404AndReportStillReadable()
    {
        var d = await DvirWorldAsync(fx, "24a6");
        await MoveAsync(fx, d.W, At(3, 8, 6, 10));
        var kept = IdOf(await NoDefectReportAsync(d.Jamal, d.T114));
        await MoveAsync(fx, d.W, At(3, 9, 9));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(d.Dana, d.W.PackId, "off", d.North, "Depot North no longer runs trucks", Confirmations(FleetRoot())), "fleet off at Depot North");
        await SameNotFoundAsync(() => d.Jamal.Client.GetAsync(StartPath(Guid.CreateVersion7())), () => d.Jamal.Client.GetAsync(StartPath(d.T114)), "start with the pack off");
        await SameNotFoundAsync(() => PostAsync(d.Jamal.Client, DvirBody(Guid.CreateVersion7(), Now, null, d.Jamal.Pin)), () => PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, null, d.Jamal.Pin)),
            "post with the pack off");
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
        var hannah = await HannahAsync(fx, d.W);
        await R2Pack.GetAsync(hannah.Client, kept);
    }
}
