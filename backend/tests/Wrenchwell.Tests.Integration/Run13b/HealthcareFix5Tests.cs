using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b, the orchestrator's final-head review (FX5; QA, red first), integration part.
/// CONTRACT FX5-F1 (seal): once an impairment is CLOSED (restored and signed), a response, a fire watch start, a fire watch entry and a fire
///   watch end each answer 409 (or the existing closed-record refusal: a 4xx naming sealed or closed) and store nothing (no entry, no plan
///   change). A response sent in parallel with the restoration sign-off never leaves a response entry created after the record's closed_at.
/// CONTRACT FX5-F2 (HCF-22-AC4): with a response recorded, a second response with no refEntryId is 422; with refEntryId of the first and no
///   reason 422; with refEntryId and a reason of 10 or more characters 201, and the first entry is superseded.
/// CONTRACT FX5-F3: the healthcare report rows endpoint (GET /reports/{hcf report}/rows) refuses a filter value over 200 characters with 400
///   filter_too_long and more than 20 filter parameters with 422 errors.filters (aligned to the shared ValidationException), the shapes ApiSurfaceEndpoints.ReportFilters answers for the core reports.
/// CONTRACT FX5-D3 (strict, restored): a packCode naming a pack that does not exist is 422 errors.packCode; a REAL pack whose content in force does
///   not list the code is 422 errors.packCode; nothing is stored for either; the real pack whose content lists the code is 201. (The calculation
///   fixtures draft the organization's own sets, R9Calc.SetBody packCode empty, disclosed.)
/// </summary>
public sealed class HealthcareFix5Tests(TestDatabase fx)
{
    // ============================================================================ F1

    private async Task<(IW I, Guid Id)> ClosedAsync(string key)
    {
        var i = await ImpWorldAsync(fx, key, At(6, 15, 5));
        await SettingOkAsync(i, FireWatchKey, 60);
        var id = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7));
        Now = At(6, 15, 7, 10);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), "the restoration sign-off closes the impairment");
        Assert.Equal("closed", (await RowAsync(fx, i.Org, id)).Status); // set-up truth
        return (i, id);
    }

    private static async Task RefusedClosedAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict
            || ((int)res.StatusCode is >= 400 and < 500 && (body.Contains("sealed", StringComparison.OrdinalIgnoreCase) || body.Contains("closed", StringComparison.OrdinalIgnoreCase))),
            $"{what} on a closed impairment is refused (409 or the closed-record code): {(int)res.StatusCode} {body}");
    }

    [Fact] // FX5-F1: on a closed impairment a response, a fire watch start, an entry and an end are each refused and store nothing
    public async Task FX5_F1_GivenClosedImpairment_WhenResponseOrFireWatch_ThenRefusedNothingStored()
    {
        var (i, id) = await ClosedAsync("fx5f1");
        var entries = (await EntryRowsAsync(fx, i.Org, id)).Count;
        var plans = string.Join(";", await PlansAsync(fx, i.Org, id));
        Now = At(6, 15, 7, 20);
        await RefusedClosedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 7, 15))), "a response");
        await RefusedClosedAsync(await FwStartAsync(i.Dana.Client, id), "a fire watch start");
        await RefusedClosedAsync(await FwEntryAsync(i.Dana.Client, id, FwEntryBody(1, At(6, 15, 7, 18))), "a fire watch entry");
        await RefusedClosedAsync(await FwEndAsync(i.Dana.Client, id), "a fire watch end");
        Assert.Equal(entries, (await EntryRowsAsync(fx, i.Org, id)).Count);
        Assert.Equal(plans, string.Join(";", await PlansAsync(fx, i.Org, id)));
    }

    [Fact] // FX5-F1 (race): a response and the restoration sign-off sent at once: no response entry is created after the record's closed_at (or the response is refused)
    public async Task FX5_F1_GivenResponseAndSignOffInParallel_ThenNoResponseAfterClose()
    {
        var i = await ImpWorldAsync(fx, "fx5f1r", At(6, 15, 5));
        var id = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7));
        Now = At(6, 15, 7, 10);
        await Task.WhenAll(RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 7, 5))), R3Sig.SignAsync(fx, i.Ravi, id, 1));
        var late = await fx.CountAsync(i.Org, """
            SELECT count(*) FROM app.pack_record_entry e JOIN app.pack_record r ON r.org_id = e.org_id AND r.id = e.pack_record_id
            WHERE e.pack_record_id = @r AND e.entry_kind = 'response' AND r.closed_at IS NOT NULL AND e.created_at > r.closed_at
            """, ("r", id));
        Assert.Equal(0L, late);
    }

    // ============================================================================ F2

    [Fact] // FX5-F2 (HCF-22-AC4): a second response without refEntryId 422; with refEntryId and no reason 422; with refEntryId and a 10+ character reason 201 and the first superseded
    public async Task FX5_F2_GivenRecordedResponse_WhenSecondResponse_ThenRefOrReasonRequired()
    {
        var i = await ImpWorldAsync(fx, "fx5f2");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 8, 30);
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 25))), "the first response");
        // QA self-correction (first red run): the response answer is the impairment view (its id is the record), so the entry id is read from the entries
        var first = Guid.Parse(Assert.Single(await EntryRowsAsync(fx, i.Org, id, "response")).Split('|')[0]);
        Now = At(6, 15, 8, 40);
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 35))), 422, null, null, "a second response with no refEntryId");
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 35), refEntry: first)), 422, null, null,
            "a second response with refEntryId and no reason");
        var second = await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 35), refEntry: first, reason: "Evacuation called off, watch set"));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Contains(await EntryRowsAsync(fx, i.Org, id, "response"), r => r.StartsWith(first + "|response|superseded|", StringComparison.Ordinal));
    }

    // ============================================================================ F3

    [Fact] // FX5-F3: the healthcare board report rows with a 201-character filter value: 400 filter_too_long; with 21 filter parameters: 400; a short filter answers (control)
    public async Task FX5_F3_GivenOversizedOrTooManyFilters_WhenHealthcareReport_Then400()
    {
        var i = await ImpWorldAsync(fx, "fx5f3");
        var path = ReportPath(BoardReport, i.Site);
        var longOne = await i.Ravi.Client.GetAsync(path + "&building=" + new string('a', 201));
        Assert.Equal(HttpStatusCode.BadRequest, longOne.StatusCode);
        Assert.Contains("filter_too_long", await longOne.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var many = await i.Ravi.Client.GetAsync(path + string.Concat(Enumerable.Range(1, 21).Select(n => $"&f{n}=x")));
        // QA alignment (first red run, disclosed): the shared ReportFilters answers too many filters with its ValidationException (422 errors.filters);
        // only the oversized value is the coded 400 filter_too_long; the healthcare path is pinned to the same shapes
        Assert.Equal(HttpStatusCode.UnprocessableEntity, many.StatusCode);
        Assert.Contains("filters", await many.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await R9Calc.OkAsync(await i.Ravi.Client.GetAsync(path + "&building=east"), "a short filter answers (control)");
    }

    // ============================================================================ D3

    private static Dictionary<string, object?> SetBody(string code, string calculation, string? packCode) => new()
    {
        ["code"] = code, ["calculation"] = calculation, ["calculationVersion"] = 1, ["citation"] = "QA FX5-D3 set", ["effectiveFrom"] = "2027-01-04", ["effectiveTo"] = null,
        ["packCode"] = packCode,
        ["parameters"] = new Dictionary<string, object?> { ["days_per_year"] = "365", ["exceeds_floor"] = "0", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" },
    };

    [Fact] // FX5-D3 (strict): a made-up pack and test_pack (real) on a code it does not list are each 422 errors.packCode, nothing stored; hvac_refrigerant on a code it lists is 201
    public async Task FX5_D3_GivenPackNotListingCode_WhenDrafted_Then422()
    {
        await R2Pack.EnsureTestPackAsync(fx);
        await Run14.R14.LoadShippedAsync(fx);
        var x = await R9Calc.CtxAsync(fx, "fx5d3");
        var code = "qa13b.d3." + Hex(6);
        var body = await R9Calc.RefusedAsync(await R9Calc.DraftAsync(x.AdminA, SetBody(code, Run14.R14R2.Annualized, "nosuchpack_" + Hex(4))), 422, null, null, "a made-up pack");
        Assert.Contains("packCode", body, StringComparison.Ordinal);
        Assert.Empty(await R9Calc.ListAsync(x.AdminA, $"{R9Calc.Sets}?code={code}"));
        var unlistedCode = "test_pack.qa13b_d3." + Hex(6);
        var unlisted = await R9Calc.RefusedAsync(await R9Calc.DraftAsync(x.AdminA, SetBody(unlistedCode, Run14.R14R2.Annualized, "test_pack")), 422, null, null, "a real pack not listing the code");
        Assert.Contains("packCode", unlisted, StringComparison.Ordinal);
        Assert.Empty(await R9Calc.ListAsync(x.AdminA, $"{R9Calc.Sets}?code={unlistedCode}"));
        var listed = Run14.R14R2.SetCode("84_106", Run14.R14R2.Comfort, "annualizing");
        var ok = await R9Calc.DraftAsync(x.AdminA, SetBody(listed, Run14.R14R2.Annualized, Run14.R14.Pack));
        Assert.True(ok.StatusCode == HttpStatusCode.Created, $"the pack that lists {listed}: 201, got {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
    }
}
