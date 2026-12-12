using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-46 (R7 frontend not built; spec R5 4.15, 5; grounding correction SA-R16-27: FoodActions.SourceAsync's calibration case does not
/// check that Food is on, so the new route adds the Food-on and the site checks). Contract (exact, the Developer builds to it):
///     GET /api/v1/pack-records/offers?kind=&amp;id=   .Requires(Areas.PackRecords, Actions.View)
///     200 { items: [{ recordTypeCode, label, draftFromUrl }] }   (the StepOfferView shape; draftFromUrl "/api/v1/pack-records/draft-from")
/// decided by the SAME rule as draft-from (FoodActions.SourceAsync; no second rule): an APPROVED calibration with result fail or adjusted offers the
/// Food action types (fda_corrective_action, fda_correction); a pass, a draft record, or Food off at the source's site answers an empty list.
/// pack_records.view at the source's site is required: a caller without it there, an unknown id and another organization's id answer the SAME
/// unknown-id 404 body. The read creates nothing. World: R15f.CalWorldAsync (Alpha 2027-03-02, shipped food on at Plant 1, REF-01), TH-42 an
/// instrument at Plant 1. Red first: every 200 case (the route does not exist: 404 today); the 404 cases are red only by body shape and pin the rule.
/// </summary>
public sealed class Run16RoundR5CalibrationOffersTests(TestDatabase fx)
{
    private const string DraftUrl = "/api/v1/pack-records/draft-from";

    private async Task<(E.W W, Guid Ref01, Guid Th)> WorldAsync(string key, string tag = "TH-42")
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        return (w, ref01.Id, (await F6.InstrumentAsync(fx, w, tag)).Id);
    }

    private static async Task<Guid> ApprovedFailAsync(E.W w, Guid th, Guid ref01)
    {
        var id = await F6.RecordOkAsync(w.Priya, F6.FailBody(th, w.PriyaId, ref01), "record the failed calibration");
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, id), "Dana approves the failed calibration");
        return id;
    }

    private static async Task<JsonObject[]> OffersOkAsync(ApiClient c, Guid id) =>
        R5Cal.OfferItems(await R9Calc.OkAsync(await R5Cal.OffersAsync(c, "calibration", id), "GET the offers of the calibration"));

    private Task<long> FoodRecordsAsync(E.W w) => fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record");

    [Fact] // FX16-46-AC1 (red first: the route does not exist): an approved failed calibration at Plant 1 (Food on) read by Priya: the corrective action type is offered with its label and the draft-from route; no record was created
    public async Task FX16_46_AC1_GivenApprovedFail_WhenOffersRead_ThenCorrectiveActionOffered()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of1");
        var cal = await ApprovedFailAsync(w, th, ref01);
        var before = await FoodRecordsAsync(w);
        var items = await OffersOkAsync(w.Priya, cal);
        var ca = items.SingleOrDefault(o => R9Calc.S(o, "recordTypeCode") == CaType);
        Assert.True(ca is not null, "the corrective action type is offered: " + string.Join(", ", items.Select(i => i.ToJsonString())));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(ca, "label")), "the offer carries the type's label");
        Assert.Equal(DraftUrl, R9Calc.S(ca, "draftFromUrl"));
        Assert.All(items, o => Assert.True(R9Calc.S(o, "recordTypeCode") is CaType or CorrectionType, "only the Food action types are offered: " + o.ToJsonString()));
        Assert.Equal(before, await FoodRecordsAsync(w));
    }

    [Fact] // FX16-46-AC1 (adjusted): an approved adjusted calibration offers too (fail or adjusted, the SourceAsync rule)
    public async Task FX16_46_AC1_GivenApprovedAdjusted_WhenOffersRead_ThenOffered()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of1a");
        var id = await F6.RecordOkAsync(w.Priya, F6.Body(th, w.PriyaId, F6.Ext(F6.Recently, ref01, adjusted: true), points: F6.AdjustedPoint()), "record the adjusted calibration");
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, id), "Dana approves the adjusted calibration");
        Assert.Contains(await OffersOkAsync(w.Priya, id), o => R9Calc.S(o, "recordTypeCode") == CaType);
    }

    [Fact] // FX16-46-AC2 (red first: 404 today): an approved pass and a draft (not yet approved) fail answer 200 with an empty list
    public async Task FX16_46_AC2_GivenPassOrDraft_WhenOffersRead_ThenEmpty()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of2");
        var pass = await F6.RecordOkAsync(w.Priya, F6.PassBody(th, w.PriyaId, ref01), "record a pass");
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, pass), "approve the pass");
        Assert.Empty(await OffersOkAsync(w.Priya, pass));
        var th2 = (await F6.InstrumentAsync(fx, w, "TH-43")).Id;
        var draft = await F6.RecordOkAsync(w.Priya, F6.FailBody(th2, w.PriyaId, ref01), "a failed calibration left in draft");
        Assert.Empty(await OffersOkAsync(w.Priya, draft));
    }

    [Fact] // FX16-46-AC2 (SA-R16-27, red first): the approved failed calibration after Food is switched off at Plant 1: 200 and an empty list (the new route checks Food on at the source's site)
    public async Task FX16_46_AC2_GivenFoodOff_WhenOffersRead_ThenEmpty()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of2f");
        var cal = await ApprovedFailAsync(w, th, ref01);
        Assert.NotEmpty(await OffersOkAsync(w.Priya, cal)); // control while Food is on
        await H.CancelFoodTasksAsync(fx, w);
        await R9Calc.OkAsync(await H.OffAsync(w.Priya, w, w.Plant1), "switch Food off at Plant 1");
        Assert.Empty(await OffersOkAsync(w.Priya, cal));
    }

    [Fact] // FX16-46-AC3 (isolation): Ravi (pack_records.view at Plant 2 only) and Nadia (Bravo) asking for Alpha's Plant 1 record: the unknown-id 404 body, the same as a random id; control: Priya 200
    public async Task FX16_46_AC3_GivenOtherSiteOrOrg_WhenOffersRead_Then404()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of3");
        var cal = await ApprovedFailAsync(w, th, ref01);
        await E.SameNotFoundAsync(() => R5Cal.OffersAsync(w.Ravi, "calibration", Guid.CreateVersion7()), () => R5Cal.OffersAsync(w.Ravi, "calibration", cal), "Ravi asks for Plant 1's offers");
        var nadia = await E.BravoAsync(fx, "r16-r5-of3");
        await E.SameNotFoundAsync(() => R5Cal.OffersAsync(nadia.Priya, "calibration", Guid.CreateVersion7()), () => R5Cal.OffersAsync(nadia.Priya, "calibration", cal), "Nadia asks for Alpha's offers");
        Assert.NotEmpty(await OffersOkAsync(w.Priya, cal));
    }

    [Fact] // FX16-46 (negative, malformed): an unknown kind or a missing id is refused 4xx (400, 404 or 422), never a 500 and never a list
    public async Task FX16_46_GivenBadQuery_WhenOffersRead_ThenRefused()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of5");
        var cal = await ApprovedFailAsync(w, th, ref01);
        foreach (var path in new[] { $"{R5Cal.Offers}?kind=bogus&id={cal}", $"{R5Cal.Offers}?kind=calibration", $"{R5Cal.Offers}?kind=calibration&id=not-a-guid" })
        {
            var r = await w.Priya.GetAsync(path);
            Assert.True((int)r.StatusCode is 400 or 404 or 422, $"{path}: refused 4xx: {await R5Cal.ShowAsync(r)}");
        }
    }

    [Fact] // FX16-46 (unauthorized): the route requires a signed-in caller (401 without a session)
    public async Task FX16_46_GivenNoSession_WhenOffersRead_Then401()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of6");
        var cal = await ApprovedFailAsync(w, th, ref01);
        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await R5Cal.OffersAsync(anon, "calibration", cal)).StatusCode);
    }

    [Fact] // FX16-46-AC4 (confirm path replay, pin): Tom confirms the corrective action twice with the same operation id: one draft linked to the calibration; it then shows in by-source
    public async Task FX16_46_AC4_GivenConfirmReplayed_WhenDrafted_ThenOneDraft()
    {
        var (w, ref01, th) = await WorldAsync("r16-r5-of4");
        var cal = await ApprovedFailAsync(w, th, ref01);
        var p = await PeopleAsync(fx, w);
        var op = Guid.NewGuid().ToString();
        var body = DraftBody("calibration", cal, CaType, key: "r5-of4-" + Hex(6));
        var first = await DraftFromAsync(p.Tom.Client, body, op);
        var second = await DraftFromAsync(p.Tom.Client, body, op);
        Assert.True(first.IsSuccessStatusCode && second.IsSuccessStatusCode, $"both answer the one draft: {await R5Cal.ShowAsync(first)} / {await R5Cal.ShowAsync(second)}");
        var id = Assert.Single(await BySourceRefAsync(fx, w.Org, DraftRef("calibration", cal, CaType)));
        Assert.Contains(await BySourceOkAsync(p.Tom.Client, "calibration", cal), r => R9Calc.Id(r) == id);
    }
}
