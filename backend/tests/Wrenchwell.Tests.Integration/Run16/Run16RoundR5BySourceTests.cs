using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-47 (R7 frontend not built; REUSE, no server change): GET /api/v1/pack-records/by-source?kind=calibration&amp;id= lists the
/// records opened from a calibration record (title, recordTypeCode, recordTypeName, status, id), filtered by the caller's pack_records.view sites
/// and the role hidden-record-type mask (OR37-6, FoodActions.BySourceAsync) before the 200 cap. These are PINS of the read the calibration view now
/// mounts (ww-food-source-offers sourceKind="calibration", frontend cal-record-r16.spec.ts). World: R15f.CalWorldAsync (Alpha 2027-03-02, food on at
/// Plant 1), TH-42 at Plant 1 with an approved failed calibration ("C-1"), from which Tom (R15g recorder) drafts a corrective action through the
/// real draft-from route. Rosa holds only pack_records.view at Plant 1. Not red today (the server exists); they fail if the mount's contract moves.
/// </summary>
public sealed class Run16RoundR5BySourceTests(TestDatabase fx)
{
    private async Task<(E.W W, Guid Cal, Guid Draft)> OpenedAsync(string key)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        var th = await F6.InstrumentAsync(fx, w, "TH-42");
        var cal = await F6.RecordOkAsync(w.Priya, F6.FailBody(th.Id, w.PriyaId, ref01.Id), "record C-1 (fail)");
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal), "Dana approves C-1");
        var p = await PeopleAsync(fx, w);
        await R9Calc.OkAsync(await DraftFromAsync(p.Tom.Client, DraftBody("calibration", cal, CaType, key: "r5-bs-" + Hex(6))), "Tom drafts the corrective action from C-1");
        var draft = Assert.Single(await BySourceRefAsync(fx, w.Org, DraftRef("calibration", cal, CaType)));
        return (w, cal, draft);
    }

    [Fact] // FX16-47-AC1 (pin): Rosa (pack_records.view at Plant 1) lists the records opened from C-1: the draft with its title, type and status draft
    public async Task FX16_47_AC1_GivenDraftFromCalibration_WhenListed_ThenShownWithTitleTypeStatus()
    {
        var (w, cal, draft) = await OpenedAsync("r16-r5-bs1");
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosa", [w.Plant1], "pack_records.view");
        var item = Assert.Single(await BySourceOkAsync(rosa.Client, "calibration", cal));
        Assert.Equal(draft, R9Calc.Id(item));
        Assert.Equal(CaType, R9Calc.S(item, "recordTypeCode"));
        Assert.Equal("draft", R9Calc.S(item, "status"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "title")), "the item carries the record's title: " + item.ToJsonString());
    }

    [Fact] // FX16-47-AC2 (pin, OR37-6): a visible_only rule naming another role for the corrective action type: Rosa's list is empty; Cora (that role) still lists it
    public async Task FX16_47_AC2_GivenTypeHiddenFromRole_WhenListed_ThenNotListed()
    {
        var (w, cal, _) = await OpenedAsync("r16-r5-bs2");
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosa", [w.Plant1], "pack_records.view");
        Assert.Single(await BySourceOkAsync(rosa.Client, "calibration", cal)); // control before the rule
        var role = await Run2.CustodyQa.CustomRoleAsync(w.Priya, "Food records reviewer R5 " + Hex(4), "pack_records.view");
        var cora = await R2Pack.PersonAsync(fx, w.X, role, "Cora", w.Plant1);
        await R4P.RuleOkAsync(w.Priya, "record_type", CaType, null, role, "visible_only");
        Assert.Empty(await BySourceOkAsync(rosa.Client, "calibration", cal));
        Assert.Single(await BySourceOkAsync(cora.Client, "calibration", cal));
    }

    [Fact] // FX16-47-AC2 (pin, permission): Ivy (inventory.view and assets.view at Plant 1, no pack_records.view) is refused by the route (403), so the view mounts no panel for her
    public async Task FX16_47_AC2_GivenNoPackRecordsView_WhenListed_Then403()
    {
        var (w, cal, _) = await OpenedAsync("r16-r5-bs2p");
        var ivy = await R4P.PersonAsync(fx, w.X, "Ivy", [w.Plant1], "inventory.view", "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await BySourceAsync(ivy.Client, "calibration", cal)).StatusCode);
    }

    [Fact] // FX16-47-AC3 (pin, isolation): Nadia (Bravo) asks by-source for Alpha's C-1: an empty list (or the unknown-id 404), never Alpha's draft; control: Priya lists it
    public async Task FX16_47_AC3_GivenBravo_WhenListingAlphaCalibration_ThenEmpty()
    {
        var (w, cal, draft) = await OpenedAsync("r16-r5-bs3");
        var nadia = await E.BravoAsync(fx, "r16-r5-bs3");
        var res = await BySourceAsync(nadia.Priya, "calibration", cal);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.NotFound || (res.IsSuccessStatusCode && R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(body)?["items"]).Length == 0),
            $"Bravo sees nothing of Alpha's calibration: {(int)res.StatusCode} {body}");
        Assert.DoesNotContain(draft.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await BySourceOkAsync(w.Priya, "calibration", cal), r => R9Calc.Id(r) == draft);
    }
}
