using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, fork F1288 (red first; dev_status R4 "check owed"): PATCH /assets/{id}/disposal (FLT-51-AC6 correction of a disposed vehicle's
/// disposal date) checks "not in the future" against the APPLICATION clock (AssetService.Status.cs CorrectDisposalDateAsync:
/// BusinessDate.DateOfAsync(db, clock.UtcNow)), while the R1 dispose check uses the DATABASE clock (BusinessDate.TodayAsync). The fork rules the
/// database clock for both. The scenario clock (R9Clk.Now) of these tests is in the scenario year Y (the real year plus one), so a real date a
/// few days ahead is "past" to the application clock and "future" to the database clock: that is the red. Real dates come from ServerToday()
/// (the database business date), never a literal year. Set-up SQL disposes the vehicle (never asserted). Contract r5_contract.md item 12.
/// </summary>
public sealed class FleetR5F1288Tests(TestDatabase fx)
{
    private sealed record Dz(W W, Guid T207);

    private async Task<Dz> DisposedAsync(string key)
    {
        var w = await WorldAsync(fx, "r5f88" + key, At(2, 1, 8));
        var t207 = await F2.TruckAsync(fx, w, "T-207", company: "AF-207");
        await F3.DisposedOnAsync(fx, t207, ServerToday().AddDays(-30));
        await F2.MoveAsync(fx, w, At(3, 15, 12));
        return new Dz(w, t207);
    }

    [Fact] // F1288 (red: the application clock in Y accepts it): a correction to a real date 3 days after the database business date is refused 422 naming disposalDate ("cannot be in the future") and the date is unchanged
    public async Task F1288_GivenRealFutureDate_WhenDisposalDateCorrected_ThenRefusedByDatabaseClock()
    {
        var d = await DisposedAsync("a");
        var before = await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date");
        var res = await CorrectDisposalAsync(d.W.Dana, d.T207, R5.Iso(ServerToday().AddDays(3)), "Bill of sale dated later than recorded");
        var errors = await ErrorsAsync(res, "a real future disposal date");
        Assert.True(errors.ContainsKey("disposalDate"), "the refusal names disposalDate: " + string.Join(", ", errors.Keys));
        Assert.Contains("future", string.Join(" ", errors["disposalDate"]), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date"));
        Assert.DoesNotContain(R5.Iso(ServerToday().AddDays(3)), await AuditTextAsync(fx, d.W.Org, ProtectedChanged, d.T207), StringComparison.Ordinal);
    }

    [Fact] // F1288 control (green guard): a correction to a real past date (10 days before the database business date) is accepted and audited with the old and the new date
    public async Task F1288_GivenRealPastDate_WhenDisposalDateCorrected_ThenAccepted()
    {
        var d = await DisposedAsync("b");
        var to = R5.Iso(ServerToday().AddDays(-10));
        await R9Calc.OkAsync(await CorrectDisposalAsync(d.W.Dana, d.T207, to, "Bill of sale dated the earlier day"), "a real past disposal date");
        Assert.Equal(to, await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date"));
        var audit = await AuditTextAsync(fx, d.W.Org, ProtectedChanged, d.T207);
        Assert.Contains(to, audit, StringComparison.Ordinal);
        Assert.Contains(R5.Iso(ServerToday().AddDays(-30)), audit, StringComparison.Ordinal);
    }

    [Fact] // F1288 boundary (red: the database business date itself is "today", accepted; the day after is refused): today accepted, today + 1 refused
    public async Task F1288_GivenDatabaseTodayAndTomorrow_WhenCorrected_ThenTodayOnly()
    {
        var d = await DisposedAsync("c");
        await ErrorsAsync(await CorrectDisposalAsync(d.W.Dana, d.T207, R5.Iso(ServerToday().AddDays(1)), "Bill of sale dated tomorrow by mistake"), "tomorrow (database clock)");
        await R9Calc.OkAsync(await CorrectDisposalAsync(d.W.Dana, d.T207, R5.Iso(ServerToday()), "Bill of sale dated today"), "today (database clock)");
    }

    [Fact] // F1288 concurrency (guard): a correction with a stale rowVersion answers 412 and changes nothing (concurrency answers are 412)
    public async Task F1288_GivenStaleRowVersion_WhenCorrected_Then412()
    {
        var d = await DisposedAsync("d");
        var before = await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date");
        var res = await CorrectDisposalAsync(d.W.Dana, d.T207, R5.Iso(ServerToday().AddDays(-5)), "Bill of sale dated five days ago", rowVersionDelta: -1);
        Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
        Assert.Equal(before, await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date"));
    }

    [Fact] // F1288 cross-org (guard): Bravo's administrator correcting Alpha's vehicle gets the unknown-asset 404 body and the date is unchanged
    public async Task F1288_GivenBravo_WhenCorrected_ThenUnknownId()
    {
        var d = await DisposedAsync("x");
        var b = await BravoAsync(fx, "r5f88x");
        var before = await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date");
        var unknown = await NotFoundAsync(await b.AdminA.SendAsync(HttpMethod.Patch, DisposalPath(Guid.CreateVersion7()),
            new Dictionary<string, object?> { ["disposalDate"] = R5.Iso(ServerToday().AddDays(-5)), ["reason"] = "Bravo tries", ["rowVersion"] = 1 }), "unknown asset");
        var actual = await NotFoundAsync(await b.AdminA.SendAsync(HttpMethod.Patch, DisposalPath(d.T207),
            new Dictionary<string, object?> { ["disposalDate"] = R5.Iso(ServerToday().AddDays(-5)), ["reason"] = "Bravo tries", ["rowVersion"] = 1 }), "Bravo corrects Alpha's vehicle");
        Assert.Equal(unknown, actual);
        Assert.Equal(before, await AssetColumnAsync(fx, d.W.Org, d.T207, "disposal_date"));
    }
}
