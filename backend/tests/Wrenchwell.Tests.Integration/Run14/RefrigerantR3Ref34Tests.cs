using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-34 (red first, PARTIAL; RR12, spec 2.4, F1335, T8): mothballing the appliance (status mothballed with the class
/// status_confirmations code evacuated_atmospheric, else 422 status_confirmation_required) pauses the review-task repair clock hanging from its
/// exceedance record (the pause resolver reaches review-task clocks through the record's asset), keeping the days left; a refrigerant
/// addition to THAT appliance resumes it (resume date + days left); other status changes pause nothing; the panel names what did not pause
/// ("leak inspection schedule: not paused", content text; the regulated inspection PM itself is R5, RR18); permissions; replay; occurred order.
/// AC2's "out of service" is exercised as standby and in service (the out-of-service transition is the WOM-47 episode route, not /status).
/// </summary>
public sealed class RefrigerantR3Ref34Tests(TestDatabase fx)
{
    /// <summary>A repair clock started 14 May (due 13 Jun) on the world's appliance.</summary>
    private async Task<(LW L, Guid Record, ClockRow Clock)> RunningAsync(string key)
    {
        var (l, record) = await ExWorldAsync(fx, key);
        await ExceedAsync(l, T(Date(5, 14)));
        await StartJobAsync(l.Org, T(Date(5, 15), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal(Ds(Date(6, 13)), k.Due);
        return (l, record, k);
    }

    [Fact] // REF-34-AC1: Hannah mothballs on 1 Jun with the confirmation (12 days left); Luis adds refrigerant on 1 Sep: paused 1 Jun, resumed 1 Sep, due 13 Sep; the pause history lists both dates and the days kept
    public async Task REF34_AC1_GivenMothballThenAddition_WhenStarterRuns_ThenPausedResumedDaysKept()
    {
        var (l, _, k) = await RunningAsync("34a1");
        var hannah = await CoordinatorAsync(fx, l.W, "Hannah");
        Now = T(Date(6, 1), 9);
        await MothballOkAsync(hannah.Client, l.A);
        await StartJobAsync(l.Org, T(Date(6, 1), 10));
        Assert.Equal("paused", (await OneClockAsync(fx, l.Org, Repair)).Status);
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Paused, k.Id));
        var luis = await TomasAsync(fx, l.W, "Luis");
        await SmallAddAsync(l, T(Date(9, 1)), c: luis.Client);
        await StartJobAsync(l.Org, T(Date(9, 1), 11));
        var after = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal(["running", Ds(Date(9, 13))], [after.Status, after.Due]);
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Resumed, k.Id));
        var pause = Assert.Single(await PausesAsync(fx, l.Org, k.Id)).Split('|');
        Assert.Contains(Ds(Date(6, 1)), pause[0], StringComparison.Ordinal);
        Assert.Contains(Ds(Date(9, 1)), pause[1], StringComparison.Ordinal);
        var item = PanelItems(await PanelAsync(l.Dana, l.A)).Single(i => R9Calc.G(i, "clockId") == k.Id || R9Calc.G(i, "id") == k.Id);
        Assert.Contains(Ds(Date(6, 1)), item.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Ds(Date(9, 1)), item.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-34-AC2: standby, then in service, pause nothing (no workorders.clock.paused); then mothballed pauses the clock
    public async Task REF34_AC2_GivenOtherStatuses_WhenChanged_ThenOnlyMothballPauses()
    {
        var (l, _, k) = await RunningAsync("34a2");
        Now = T(Date(5, 20), 9);
        Assert.True((await StatusAsync(l.Dana, l.A, StatusBody("standby", "Waiting for parts"))).IsSuccessStatusCode, "standby");
        Now = T(Date(5, 21), 9);
        Assert.True((await StatusAsync(l.Dana, l.A, StatusBody("in_service", "Back on"))).IsSuccessStatusCode, "in service");
        await StartJobAsync(l.Org, T(Date(5, 21), 10));
        Assert.Equal(0L, await ClockAuditAsync(fx, l.Org, Paused, k.Id));
        Assert.Equal("running", (await OneClockAsync(fx, l.Org, Repair)).Status);
        Now = T(Date(5, 22), 9);
        await MothballOkAsync(l.Dana, l.A);
        await StartJobAsync(l.Org, T(Date(5, 22), 10));
        Assert.Equal("paused", (await OneClockAsync(fx, l.Org, Repair)).Status);
    }

    [Fact] // REF-34-AC3: mothballed without confirmations is 422 status_confirmation_required and nothing changes; with evacuated_atmospheric it succeeds, the status event stores the confirmation, and the clock pauses
    public async Task REF34_AC3_GivenNoConfirmation_WhenMothballed_Then422ThenStoredAndPaused()
    {
        var (l, _, _) = await RunningAsync("34a3");
        Now = T(Date(6, 1), 9);
        var events = await R5.StatusEventsAsync(fx, l.Org, l.A);
        await R9Calc.RefusedAsync(await StatusAsync(l.Dana, l.A, StatusBody("mothballed")), 422, ConfirmationRequired, null, "mothball without the confirmation");
        Assert.Equal(events, await R5.StatusEventsAsync(fx, l.Org, l.A));
        await MothballOkAsync(l.Dana, l.A);
        Assert.Equal(events + 1, await R5.StatusEventsAsync(fx, l.Org, l.A));
        Assert.Contains(Evacuated, await AuditTextAsync(fx, l.Org, AssetStatusChanged, l.A), StringComparison.Ordinal);
        await StartJobAsync(l.Org, T(Date(6, 1), 10));
        Assert.Equal("paused", (await OneClockAsync(fx, l.Org, Repair)).Status);
    }

    [Fact] // REF-34-AC4 (R3 half): mothballing pauses the repair clock and the panel lists the leak inspection schedule as not paused (content text, counsel to confirm)
    public async Task REF34_AC4_GivenMothball_WhenPanelRead_ThenInspectionNotPausedListed()
    {
        var (l, _, _) = await RunningAsync("34a4");
        Now = T(Date(6, 1), 9);
        await MothballOkAsync(l.Dana, l.A);
        await StartJobAsync(l.Org, T(Date(6, 1), 10));
        var panel = await PanelAsync(l.Dana, l.A);
        var notPaused = string.Join(" ", R9Calc.Items(panel["notPaused"]).Select(x => x.ToJsonString())) + (panel["notPaused"]?.ToJsonString() ?? string.Empty);
        Assert.Contains("leak inspection schedule", notPaused, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not paused", notPaused, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-34-AC5: two mothballed appliances with paused clocks; an addition to the first resumes only the first
    public async Task REF34_AC5_GivenTwoPaused_WhenFirstGetsAddition_ThenOnlyFirstResumes()
    {
        var (l, _, k1) = await RunningAsync("34a5");
        var a2 = await OtherApplianceAsync(fx, l, "WALKIN-4 circuit 1");
        await StandInAsync(fx, l.W, a2);
        await ExceedAsync(l, T(Date(5, 14), 11), a2);
        await StartJobAsync(l.Org, T(Date(5, 15), 10));
        var k2 = (await ClocksAsync(fx, l.Org)).Single(k => k.Code == Repair && k.Id != k1.Id);
        Now = T(Date(6, 1), 9);
        await MothballOkAsync(l.Dana, l.A);
        await MothballOkAsync(l.Dana, a2);
        await StartJobAsync(l.Org, T(Date(6, 1), 10));
        await SmallAddAsync(l, T(Date(9, 1)));
        await StartJobAsync(l.Org, T(Date(9, 1), 11));
        var rows = await ClocksAsync(fx, l.Org);
        Assert.Equal("running", rows.Single(r => r.Id == k1.Id).Status);
        Assert.Equal("paused", rows.Single(r => r.Id == k2.Id).Status);
    }

    [Fact] // REF-34-AC6: a user without assets.edit and a user with assets.edit but without the class verb (refrigerant.edit) get 403; a rule's status change pauses nothing; Bravo gets 404; Hannah (assets.edit and the verb) succeeds (NC1, NC2)
    public async Task REF34_AC6_GivenPermissionsRuleAndBravo_WhenMothballing_ThenRefusedOrNoPause()
    {
        var (l, _, k) = await RunningAsync("34a6");
        Now = T(Date(6, 1), 9);
        var tomas = await TomasAsync(fx, l.W);
        Is(await StatusAsync(tomas.Client, l.A, StatusBody("mothballed", confirmations: [Evacuated])), HttpStatusCode.Forbidden, "no assets.edit");
        var noVerb = await WithVerbsAsync(fx, l.W, "Ned", [l.W.Plant1], "assets.view", "assets.edit", "refrigerant.view");
        Is(await StatusAsync(noVerb.Client, l.A, StatusBody("mothballed", confirmations: [Evacuated])), HttpStatusCode.Forbidden, "no class verb");
        var ex = await R12Rec.InvokeAsync(l.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "AssetService", "ChangeStatusAsync",
            new { status = "mothballed", reasonText = "Rule mothball", confirmations = new[] { Evacuated }, mothballIntervalDays = 90 }, [l.A]);
        await StartJobAsync(l.Org, T(Date(6, 1), 10));
        Assert.True(ex is not null || await ClockAuditAsync(fx, l.Org, Paused, k.Id) == 0, "a rule's mothball pauses no regulated clock: " + R12Rec.Show(ex));
        Assert.Equal(0L, await ClockAuditAsync(fx, l.Org, Paused, k.Id));
        var bravo = await BravoAsync(fx, "334a6");
        Is(await R9Calc.OpPostAsync(bravo.AdminA, $"{R14.Assets}/{l.A}/status", StatusBody("mothballed", confirmations: [Evacuated])), HttpStatusCode.NotFound, "Bravo mothballs Alpha's appliance");
        var hannah = await CoordinatorAsync(fx, l.W, "Hannah");
        await MothballOkAsync(hannah.Client, l.A); // NC1, NC2
    }

    [Fact] // REF-34-AC7: the mothball sent twice with one operation id: one status event and one pause; an addition dated BEFORE the mothball (arriving with it) resumes nothing; a resume with no open pause is a no-op
    public async Task REF34_AC7_GivenReplayAndEarlierAddition_WhenProcessed_ThenOnePauseNoResume()
    {
        var (l, _, k) = await RunningAsync("34a7");
        Now = T(Date(6, 1), 9);
        var events = await R5.StatusEventsAsync(fx, l.Org, l.A);
        var op = Guid.NewGuid().ToString();
        // H12 disclosed fix: a replay sends the SAME body (the row version read once); reading it again between the two sends made a different body
        var replayBody = StatusBody("mothballed", confirmations: [Evacuated]);
        replayBody["rowVersion"] = await R4Assets.RowVersionAsync(l.Dana, l.A);
        Assert.True((await R9Calc.OpPostAsync(l.Dana, $"{R14.Assets}/{l.A}/status", replayBody, op)).IsSuccessStatusCode, "first");
        Assert.True((await R9Calc.OpPostAsync(l.Dana, $"{R14.Assets}/{l.A}/status", replayBody, op)).IsSuccessStatusCode, "replay");
        Assert.Equal(events + 1, await R5.StatusEventsAsync(fx, l.Org, l.A));
        Now = T(Date(6, 1), 9, 1);
        await PostAsync(l.Dana, AddBody(l.A, l.Type, "0.1000", T(Date(5, 31), 16), lateReason: "Entered after the mothball"));
        await StartJobAsync(l.Org, T(Date(6, 1), 10), times: 2);
        Assert.Single(await PausesAsync(fx, l.Org, k.Id));
        Assert.Equal("paused", (await OneClockAsync(fx, l.Org, Repair)).Status);
        Assert.Equal(0L, await ClockAuditAsync(fx, l.Org, Resumed, k.Id));
        var (l2, _, k2) = await RunningAsync("34a7b");
        await SmallAddAsync(l2, T(Date(6, 2)));
        await StartJobAsync(l2.Org, T(Date(6, 2), 11));
        Assert.Equal("running", (await OneClockAsync(fx, l2.Org, Repair)).Status);
        Assert.Equal(0L, await ClockAuditAsync(fx, l2.Org, Resumed, k2.Id));
    }
}
