using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-31 (red first, REUSE; RR13): day counting is template data (start day 0, last day inclusive, roll none); the pure date cases
/// of REF-31-AC1 are unit tests (Tests.Unit Run14 RefrigerantR3ClockDateTests) and the counting parameters of every shipped item are a
/// structural test. Here: completion on the due date is on time and the day after breaches and stays open (REF-31-AC2, the breach job as
/// built; the follow-up's satisfaction of the repair clock is R4, H7), a convention change is a new version that never moves a running clock
/// (adopt, copy world), customer templates and the shipped one, isolation and replay.
/// </summary>
public sealed class RefrigerantR3Ref31Tests(TestDatabase fx)
{
    [Fact] // REF-31-AC2: a repair clock started 1 Mar is due 31 Mar: the breach job on 31 Mar late evening leaves it running; on 1 Apr it is breached, stays open and is listed on the panel (never auto-closed)
    public async Task REF31_AC2_GivenDueThirtyFirst_WhenBreachJobRuns_ThenOnTimeThenBreachedOpen()
    {
        var (l, _) = await ExWorldAsync(fx, "31a2");
        await ExceedAsync(l, T(Date(3, 1)));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        Assert.Equal(Ds(Date(3, 31)), (await OneClockAsync(fx, l.Org, Repair)).Due);
        await BreachJobAsync(l.Org, T(Date(3, 31), 23));
        Assert.Equal("running", (await OneClockAsync(fx, l.Org, Repair)).Status);
        await BreachJobAsync(l.Org, T(Date(4, 1), 6));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal("breached", k.Status);
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Breached, k.Id));
        var item = PanelItems(await PanelAsync(l.Dana, l.A)).FirstOrDefault(i => R9Calc.G(i, "clockId") == k.Id || R9Calc.G(i, "id") == k.Id);
        Assert.True(item is not null, "the breached clock stays on the panel");
        Assert.Equal("breached", R9Calc.S(item, "status"));
    }

    [Fact] // REF-31-AC4: a running clock with end_inclusive true; newer content sets end_inclusive false from 1 Jul; the adopt: the running clock keeps its due, a clock started 2 Jul uses the new convention (due the day before), audited as a new version
    public async Task REF31_AC4_GivenConventionChange_WhenAdopted_ThenRunningKeptNewClockNewConvention()
    {
        var (w, code) = await CopyWorldAsync(fx, "331a4", At(3, 1, 9));
        var running = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        var v2 = await NewerClockCopyAsync(fx, code, Repair, Dy(6, 20), i => { i["end_inclusive"] = false; i["effective_from"] = Dy(7, 1); });
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "the adopt");
        Assert.Equal(Dy(7, 15), (string?)(await ClockRowAsync(fx, w.Org, running))["due_local_date"]);
        var versions = await VersionsAsync(fx, w.Org, Repair);
        Assert.Equal("false", versions.Last().Split('|')[14]);
        Assert.Equal(1L, await AuditAsync(fx, w.Org, TemplateVersioned, await TemplateIdAsync(fx, w.Org, Repair)));
        Now = At(7, 2, 11);
        var later = await HandClockAsync(fx, w, Repair, At(7, 2, 10));
        var row = await ClockRowAsync(fx, w.Org, later);
        Assert.Equal(["2", Dy(7, 31)], [row["clock_template_version"]?.ToJsonString(), (string?)row["due_local_date"]]);
    }

    [Fact] // REF-31-AC5: a clocks.view-only user posting a customer template is 403; Bravo reading Alpha's template is 404; Dana (clocks.administer) creates a customer template 201 and the shipped ref84.repair stays at version 1 (NC1, NC2)
    public async Task REF31_AC5_GivenViewerBravoAndAdmin_WhenTemplatesWritten_ThenShippedUnchanged()
    {
        var w = await WorldAsync(fx, "331a5", At(3, 1, 9));
        var viewer = await WithVerbsAsync(fx, w, "Val", [w.Plant1], "clocks.view");
        var body = TemplateBody(Version(30).Also2(x => x["roll"] = "forward"));
        Is(await CreateTemplateAsync(viewer.Client, body), HttpStatusCode.Forbidden, "clocks.view only");
        var tid = await TemplateIdAsync(fx, w.Org, Repair);
        var bravo = await BravoAsync(fx, "331a5");
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync($"{Templates}/{Guid.CreateVersion7()}"), () => bravo.AdminA.GetAsync($"{Templates}/{tid}"), "Bravo reads Alpha's template");
        Is(await CreateTemplateAsync(w.Dana, TemplateBody(Version(30).Also2(x => x["roll"] = "forward"))), HttpStatusCode.Created, "NC1: a customer template");
        Assert.Single(await VersionsAsync(fx, w.Org, Repair)); // NC2: the shipped template is unchanged
    }

    [Fact] // REF-31-AC6: the same start event processed twice (cursor reset) gives one clock with one due date
    public async Task REF31_AC6_GivenEventProcessedTwice_WhenStarterRuns_ThenOneClockOneDue()
    {
        var (l, _) = await ExWorldAsync(fx, "31a6");
        await ExceedAsync(l, T(Date(5, 4)));
        await StartJobAsync(l.Org, T(Date(5, 5), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        await ResetCursorAsync(fx, l.Org);
        await StartJobAsync(l.Org, T(Date(5, 5), 10));
        var again = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([k.Id.ToString(), k.Due], [again.Id.ToString(), again.Due]);
        Assert.Equal(Ds(Date(6, 3)), again.Due);
    }
}

internal static class R14R3DictionaryExtensions
{
    public static Dictionary<string, object?> Also2(this Dictionary<string, object?> d, Action<Dictionary<string, object?>> change)
    {
        change(d);
        return d;
    }
}
