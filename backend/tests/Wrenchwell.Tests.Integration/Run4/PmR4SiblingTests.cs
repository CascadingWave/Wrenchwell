using System.Globalization;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4 (Developer, sibling paths of the K50 change in the Run 3 addendum service): the new order field "completedAt" of an addendum on a
/// closed ORDINARY (non-PM) order records the old value read from the record and leaves the sealed order untouched (no PM effect); a value that
/// is not an ISO 8601 instant, or a time in the future, is refused 422 on newValue and nothing is recorded.
/// </summary>
public sealed class PmR4SiblingTests(TestDatabase fx)
{
    private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>An ordinary routine order on a low-risk asset, completed by a technician and closed by the second administrator.</summary>
    private async Task<(R2Pm.Ctx C, Guid Wo)> ClosedOrdinaryAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var asset = await R6aQa.LowRiskAssetAsync(fx, c.X, "Sibling low-risk fan");
        var tec = await R6aQa.SignerAsync(fx, c.X, "TEC", "r4sib", c.Site);
        var wo = await R6aQa.InProgressAsync(fx, c.X, tec, c.X.TypeRoutinePm, [asset]);
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        await WoQa.OkAsync(await R6aQa.CloseAsync(await R2Pm.Admin2Async(fx, c), wo), "close the ordinary order");
        Assert.Equal("closed", await fx.DbStatusAsync(c.Org, wo));
        return (c, wo);
    }

    private static Dictionary<string, object?> CompletedAt(string value) =>
        R6bQa.Addendum(reason: "Completion time recorded late (synthetic)", targetKind: "field", fieldName: R4Pm.CompletionField, newValue: value, body: null);

    [Fact] // K50 sibling: completedAt addendum on a closed non-PM order: recorded with the old value from the record; the order's completion instant and row version are unchanged
    public async Task K50_GivenClosedOrdinaryOrder_WhenCompletedAtCorrected_ThenAddendumRecordedAndOrderUntouched()
    {
        var (c, wo) = await ClosedOrdinaryAsync("r4r4-sib-completedat");
        await RF1.BackdateCreatedAndStartAsync(fx, wo, 1); // review fix round 1 F5 (disclosed edit, set-up only): now - 3 h must lie after the creation and the first start
        var before = await fx.AsAppAsync(c.Org, conn => Sql.ScalarAsync<string>(conn,
            "SELECT last_completed_at::text || '|' || row_version::text FROM app.work_order WHERE id = @w", ("w", wo)));

        var view = await R6bQa.AddAddendumOkAsync(c.Admin, wo, CompletedAt(Iso(DateTimeOffset.UtcNow.AddHours(-3))));

        Assert.False(string.IsNullOrWhiteSpace((string?)view["oldValue"]), $"the old value is read from the record: {view.ToJsonString()}");
        Assert.Equal(R4Pm.CompletionField, (string?)view["fieldName"]);
        Assert.Equal(before, await fx.AsAppAsync(c.Org, conn => Sql.ScalarAsync<string>(conn,
            "SELECT last_completed_at::text || '|' || row_version::text FROM app.work_order WHERE id = @w", ("w", wo))));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", wo)));
    }

    [Fact] // K50 sibling negative: a completedAt that is not an instant, or lies in the future, answers 422 on newValue and records nothing
    public async Task K50_GivenInvalidCompletedAt_WhenAddendumFiled_Then422AndNothingRecorded()
    {
        var (c, wo) = await ClosedOrdinaryAsync("r4r4-sib-completedat-bad");

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(c.Admin, wo, CompletedAt("yesterday afternoon")), "completedAt not an instant", "newValue");
        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(c.Admin, wo, CompletedAt(Iso(DateTimeOffset.UtcNow.AddDays(2)))), "completedAt in the future", "newValue");

        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", wo)));
    }
}
