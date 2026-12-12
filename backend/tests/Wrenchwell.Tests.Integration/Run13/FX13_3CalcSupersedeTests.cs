using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// FX13-3 (complete security read, red first; STAGED, not in the repo): defect FX13-3-C1. POST /calculations/runs/{id}/supersede takes the
/// client's asOfDate as is (CalculationServices.cs:488, `asOf = request.AsOfDate ?? ...`) and selects the parameter set in force on that date
/// (:489), never checking it against the event time. A person with calculations.create at the site can move a correction onto a looser set
/// that was not in force at the event: the result is compared with the wrong limit and limit_exceeded (the clock-starting event) is not emitted.
/// Fix-agnostic assertion: either the request is refused (422 on asOfDate) or the stored run's as-of date is the event's site date and its set is
/// the one in force then (set B, limit 20.00), with limit_exceeded emitted.
/// Set-up (R9Calc, PEN-06): set A of test_pack.leak.default limit "50.00" from 2026-01-01 to 2027-01-01, set B limit "20.00" from 2027-01-01; the
/// leak run 25.00 % occurred 2027-03-16 at South on set B (emits limit_exceeded). Synthetic data only.
/// NC1 (control): a supersede that moves occurredAt alone (R-FIX2 CR-b) still re-selects the set from the event's date.
/// </summary>
public sealed class FX13_3CalcSupersedeTests(TestDatabase fx)
{
    private async Task<(Ctx X, Guid SetA, Guid SetB, Guid Run)> SetsAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        var setA = await ApprovedSetAsync(x, SetBody(LeakCode, Ratio, 1, LeakParams("50.00"), "2026-01-01", "2027-01-01"));
        var setB = await LeakSetAsync(x); // limit 20.00 from 2027-01-01
        var run = await LeakRunAsync(x);
        Assert.Equal(setB, G(run, "parameterSetId")); // premise
        Assert.Contains(run["emittedEvents"]?.AsArray().Select(e => (string?)e) ?? [], e => e is not null && e.Contains("limit_exceeded", StringComparison.Ordinal));
        return (x, setA, setB, Id(run));
    }

    private static Task<HttpResponseMessage> SupersedeWithAsync(ApiClient c, Guid run, Dictionary<string, object?> extra)
    {
        var body = new Dictionary<string, object?> { ["inputs"] = new Dictionary<string, object?>(), ["reason"] = "Charge re-weighed at the shop (synthetic)" };
        foreach (var kv in extra) body[kv.Key] = kv.Value;
        return OpPostAsync(c, $"{Runs}/{run}/supersede", body);
    }

    [Fact] // FX13-3-C1 (red): a correction with asOfDate 2026-06-01 (event 2027-03-16) is refused, or lands on set B with as-of 2027-03-16 and limit_exceeded (today: 2xx on set A, limit 50.00, no event)
    public async Task FX13_3_C1_GivenRunOnSetB_WhenSupersededWithForeignAsOfDate_ThenRefusedOrAsOfFollowsEvent()
    {
        // Run 13 Gate 4 (relay item 8, disclosed existing-test change): the fix is ruled (CalculationServices refuses a different asOfDate), so
        // the fix-agnostic branches are replaced by the exact answer: 422 naming asOfDate (was: 422 or 400, else a 2xx on set B); the run is unchanged
        var (x, setA, _, run) = await SetsAsync("fx3c1");
        var res = await SupersedeWithAsync(x.AdminA, run, new() { ["asOfDate"] = "2026-06-01" });
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("asOfDate", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(setA.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // Run 13 Gate 4 (relay item 8): an asOfDate equal to the event's site date (2027-03-16) is accepted: the correction stays on set B, as-of 2027-03-16, limit_exceeded
    public async Task FX13_3_C1_GivenMatchingAsOfDate_WhenSuperseded_ThenAcceptedOnTheEventSet()
    {
        var (x, _, setB, run) = await SetsAsync("fx3c1m");
        var created = await OkAsync(await SupersedeWithAsync(x.AdminA, run, new() { ["asOfDate"] = "2027-03-16" }), "supersede with the event's own as-of date");
        Assert.Equal(setB, G(created, "parameterSetId"));
        Assert.Equal("2027-03-16", S(created, "asOfDate"));
        Assert.Contains(created["emittedEvents"]?.AsArray().Select(e => (string?)e) ?? [], e => e is not null && e.Contains("limit_exceeded", StringComparison.Ordinal));
    }

    [Fact] // Run 13 Gate 4 (relay item 8): an asOfDate sent without occurredAt that differs from the as-of date recomputed from the event (one day later, 2027-03-17) is refused 422 on asOfDate
    public async Task FX13_3_C1_GivenAsOfDateWithoutOccurredAt_WhenItDiffersFromTheEvent_Then422()
    {
        var (x, _, _, run) = await SetsAsync("fx3c1d");
        var res = await SupersedeWithAsync(x.AdminA, run, new() { ["asOfDate"] = "2027-03-17" });
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("asOfDate", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX13-3-C1 NC1 (control, R-FIX2 CR-b): moving occurredAt alone to 2026-06-01 re-selects set A from the event's own date (the as-of date follows the event)
    public async Task FX13_3_C1_NC1_GivenRunOnSetB_WhenOccurredAtMovedIntoSetA_ThenSetAFromTheEventDate()
    {
        var (x, setA, _, run) = await SetsAsync("fx3c1n");
        var created = await OkAsync(await SupersedeWithAsync(x.AdminA, run, new() { ["occurredAt"] = On(2026, 6, 1) }), "supersede with a new event time");
        Assert.Equal(setA, G(created, "parameterSetId"));
        Assert.Equal("2026-06-01", S(created, "asOfDate"));
    }
}
