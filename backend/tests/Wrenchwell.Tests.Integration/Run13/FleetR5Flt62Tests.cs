using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-62 (licensee-defined state or local inspections; REUSE: WOM-50 tracker, regulatory PM, PEN-42 derived validity). No code is
/// owed, so every test here is a GUARD (green on arrival is expected and labelled): the Fleet switch-on contributes no state or local program,
/// a licensee defines one with scheduling.create, and scheduling.view alone is refused. The structural half (the pack ships none, with a fixture
/// control) is Run13RoundR5Tests.FLT62_*; the end-of-month derivation (2027-03-10 + 12 months = 2028-03-31) is the unit FleetR5RulesTests.
/// AC4 (sealed entered certificate) and AC6 (PM audit) are the existing WOM-50 / Run 4 coverage (unchanged surfaces, no R5 test; contract item 11).
/// </summary>
public sealed class FleetR5Flt62Tests(TestDatabase fx)
{
    private async Task<(W W, Guid Trk14, Guid Template)> ProgramWorldAsync(string key)
    {
        var w = await WorldAsync(fx, "r5-62" + key, At(1, 11, 8));
        var trk = await VehicleAsync(fx, w, "TRK-14");
        // Run 13 R5 test set-up fix (H20, disclosed): the shipped periodic template is empty by design (FLT-10, 422 template_empty on use), so the
        // licensee's own program uses the licensee's own published inspection checklist (the AC: the licensee defines the program, not the pack)
        var own = (await Wrenchwell.Tests.Integration.Run3.R4aQa.PublishedAsync(w.X.AdminA, "State program X checklist " + Hex(4),
            [Wrenchwell.Tests.Integration.Run3.R4aQa.Step("check", "Program item 1 checked")], kind: "inspection")).Template;
        return (w, trk, own);
    }

    private static async Task<HttpResponseMessage> DefineAsync(TestDatabase fx, W w, ApiClient c, Guid template, Guid asset)
    {
        var e = new R12Eq.Eq(w.X, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty);
        var input = await R12Eq.PmInputAsync(fx, e, "State program X annual", "inspection_periodic", template, [asset], Date(3, 10), "months", 12);
        input["name"] = "State program X annual"; // Run 13 R5 test set-up fix (H20, disclosed): PmInputAsync suffixes the name; the assertions read the exact name
        return await R12Eq.CreatePmAsync(c, input);
    }

    [Fact] // FLT-62-AC1 (guard): after the Fleet switch-on no PM schedule or inspection item names a state or local program; Dana (scheduling.create) defines "State program X annual" on TRK-14 (2xx)
    public async Task FLT62_AC1_GivenFleetOn_WhenLicenseeDefinesProgram_ThenPackContributedNone()
    {
        var (w, trk, template) = await ProgramWorldAsync("a1");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule WHERE name ILIKE '%state%' OR name ILIKE '%local%'"));
        var res = await DefineAsync(fx, w, w.Dana, template, trk);
        Assert.True(res.IsSuccessStatusCode, $"the licensee defines the program: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule WHERE name = 'State program X annual'"));
    }

    [Fact] // FLT-62-AC3 (guard): Luis with scheduling.view only defines a state-program PM -> 403 and no row
    public async Task FLT62_AC3_GivenViewOnly_WhenDefining_Then403()
    {
        var (w, trk, template) = await ProgramWorldAsync("a3");
        var luis = await R4P.PersonAsync(fx, w.X, "Luis", [w.North], "scheduling.view", "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await DefineAsync(fx, w, luis.Client, template, trk)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule WHERE name = 'State program X annual'"));
    }

    [Fact] // FLT-62-AC5 (guard): Bravo's administrator sees no Alpha program row (organization context finds none of Alpha's PMs)
    public async Task FLT62_AC5_GivenBravo_WhenListing_ThenNoAlphaProgram()
    {
        var (w, trk, template) = await ProgramWorldAsync("a5");
        await R9Calc.OkAsync(await DefineAsync(fx, w, w.Dana, template, trk), "Alpha defines the program");
        var b = await BravoAsync(fx, "r5-62a5");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.pm_schedule WHERE name = 'State program X annual'"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule WHERE name = 'State program X annual'"));
    }
}
