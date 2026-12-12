using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Retention;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3-FIX (QA, red first): the extra R2 items X1, X2, X4 and the folded-in items Y1 to Y4 (r3fix_items.md), on the mutable-clock host
/// (R9Clk K1, R2Pack P1 to P5). Synthetic data only. X3 is the disclosed amendment K620 of Run 3 RetentionAnchorTests (PEN16_AC2); X5 is the
/// frontend spec stk-pack-r9fix.spec.ts; X6 and Y5 have no behaviour test. QA readings (stated):
/// X1. "Site B" is the organization's Main Plant (x.Main), "site A" South: a run at South naming a Main Plant asset in inputSources is 422;
///     the same run naming a South asset is the control.
/// X2. Found on disk: the client-operation middleware already replays a request that carries X-Client-Operation-Id (the replay asserts stay as
///     controls); the defect is that sign and addenda accept a request WITHOUT it, so a retry signs again. RequiresOperationId answers 400
///     operation_id_required (Pipeline OperationIdFilter) and nothing is stored. The pack-detail screen half (sending the id) is not tested here.
/// X4. With test_pack switched off at South, the attribute History and Set of a test_pack definition on a South asset answer the 404 body of an
///     unknown attribute code (traceId removed).
/// Y2. PackRecordService.ListAsync is driven directly (the route already clamps pageSize): size 0 or negative is read as 1.
/// Y3. South changes from America/Chicago to Asia/Tokyo from 2027-03-11 (recorded 03-10); a supersede on 2027-04-10 that moves the event to
///     2027-03-05T03:00Z (Chicago 03-04 21:00, Tokyo 03-05 12:00) takes the as-of date in the zone in force at the event: 2027-03-04.
/// Y4. A run read full_charge as of 2027-04-10; on 2027-08-20 a changed value effective 2027-06-01 (after that as-of date, no later row) is
///     accepted; one effective 2027-03-01 (on or before the run's as-of date) stays refused (control).
/// </summary>
public sealed class R3FixRecordsTests(TestDatabase fx)
{
    private static readonly DateTimeOffset RunDay = R9Clk.Utc(2027, 4, 10, 16);

    private static Dictionary<string, object?> AttributeSource(Guid asset, string asOf = "2027-04-10") => new()
    {
        ["charge"] = new Dictionary<string, object?> { ["kind"] = "attribute", ["subjectKind"] = "asset", ["subjectId"] = asset, ["attributeCode"] = FullCharge, ["asOf"] = asOf },
    };

    private static Dictionary<string, object?> LeakBody(R9Calc.Ctx x, Guid asset)
    {
        var body = R9Calc.RunBody(R9Calc.Ratio, new Dictionary<string, object?>
        {
            ["quantity_added"] = "3.100", ["charge"] = "25.000", ["period_start"] = "2026-04-10", ["period_end"] = "2027-04-10",
        }, R9Clk.Utc(2027, 4, 10), x.South, R9Calc.LeakCode);
        body["inputSources"] = AttributeSource(asset);
        return body;
    }

    // ============================================================================ X1 (Medium, RS isolation within the org)

    [Fact] // R3FIX X1: a South run whose inputSources name a Main Plant asset is 422 and stores no run; control: the same run naming a South asset is stored
    public async Task R3FIX_X1_GivenRunNamingAssetOfAnotherSite_WhenStored_Then422()
    {
        var x = await OrgAsync(fx, "r3f-x1");
        var southAsset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        var mainAsset = await AssetAsync(fx, x, x.Main, "Rooftop unit 9", "RTU-9");
        R9Clk.Now = RunDay;
        await R9Calc.LeakSetAsync(x);
        var runs = await R9Calc.RunRowsAsync(fx, x.Org);
        await R9Calc.RefusedAsync(await R9Calc.PostRunAsync(x.AdminA, LeakBody(x, mainAsset)), 422, null, null, "a South run naming a Main Plant asset");
        Assert.Equal(runs, await R9Calc.RunRowsAsync(fx, x.Org));
        await R9Calc.RunOkAsync(x.AdminA, LeakBody(x, southAsset), "control: a South asset");
    }

    // ============================================================================ X2 (Medium, RS audit): sign and addenda are idempotent

    [Fact] // R3FIX X2: the R2 sign route posted twice with one operation id: one signature row, one records.packsignature.signed row, the replay answers the same signature
    public async Task R3FIX_X2_GivenSameOperationId_WhenSigningTwice_ThenOneSignatureAndReplay()
    {
        var x = await OrgAsync(fx, "r3f-x2s");
        var clerk = await ClerkAsync(fx, x, "signer", [x.South]);
        R9Clk.Now = R9Clk.Utc(2027, 3, 10, 16);
        var record = R9Calc.Id(await CorrectiveActionAsync(clerk.Client, x, "CA-X2"));
        var op = Guid.NewGuid().ToString();
        var path = $"{PackRecords}/{record}/sign";
        var first = await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, path, SignBody("reviewed", fx.Password, null), op), "sign");
        var second = await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, path, SignBody("reviewed", fx.Password, null), op), "the retry with the same operation id");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record)));
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(second)); // control: the replay with the header (the client-operation middleware)

        // a retry without the operation id would sign again: the route requires it (400 operation_id_required), nothing stored
        await R9Calc.RefusedAsync(await clerk.Client.PostAsync(path, SignBody("reviewed", fx.Password, null)), 400, "operation_id_required", null, "sign without X-Client-Operation-Id");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, PackSignatureSigned));
    }

    [Fact] // R3FIX X2: an addendum posted twice with one operation id: one addendum row, one records.packaddendum.added row, the replay answers the same addendum
    public async Task R3FIX_X2_GivenSameOperationId_WhenAddingAddendumTwice_ThenOneAddendumAndReplay()
    {
        var x = await OrgAsync(fx, "r3f-x2a");
        var clerk = await ClerkAsync(fx, x, "clerk", [x.South]);
        R9Clk.Now = R9Clk.Utc(2027, 3, 10, 16);
        var record = R9Calc.Id(await CorrectiveActionAsync(clerk.Client, x, "CA-X2A"));
        await StatusOkAsync(clerk.Client, record, "in_review");
        await StatusOkAsync(clerk.Client, record, "closed");
        var op = Guid.NewGuid().ToString();
        var path = $"{PackRecords}/{record}/addenda";
        var body = new Dictionary<string, object?> { ["fieldCode"] = "cause", ["newValue"] = "Seal worn and cracked", ["reason"] = "Inspector found the crack after closing (QA)" };
        var first = await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, path, body, op), "addendum");
        var second = await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, path, body, op), "the retry with the same operation id");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", record)));
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(second)); // control: the replay with the header (the client-operation middleware)

        // a retry without the operation id would add a second addendum: the route requires it (400 operation_id_required), nothing stored
        await R9Calc.RefusedAsync(await clerk.Client.PostAsync(path, body), 400, "operation_id_required", null, "addendum without X-Client-Operation-Id");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", record)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, PackAddendumAdded));
    }

    // ============================================================================ X4 (Low): attribute History and Set follow the pack switch

    [Fact] // R3FIX X4: test_pack switched off at South: History and Set of full_charge on a South asset answer the unknown-attribute 404 body and store nothing; control: both worked while on
    public async Task R3FIX_X4_GivenPackOffAtSite_WhenHistoryOrSet_Then404LikeUnknownAttribute()
    {
        var x = await OrgAsync(fx, "r3f-x4");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "25.00", "2027-01-01", "changed"), "control: set while the pack is on");
        Assert.NotEmpty(await HistoryAsync(x.AdminA, asset, FullCharge)); // control
        R9Clk.Now = R9Clk.Utc(2027, 1, 6);
        await SwitchAsync(x.AdminA, "off", x.South, "Test pack stopped at South (QA)");
        var rows = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s", ("s", asset));

        var unknownHistory = await Inv.NotFoundBodyAsync(await x.AdminA.GetAsync(AttributePath(asset, "no_such_attribute") + "/history"), "unknown attribute history");
        Assert.Equal(unknownHistory, await Inv.NotFoundBodyAsync(await x.AdminA.GetAsync(AttributePath(asset, FullCharge) + "/history"), "history with the pack off at the site"));
        var unknownSet = await Inv.NotFoundBodyAsync(await PostAttributeAsync(x.AdminA, asset, "no_such_attribute", "30.00", "2027-02-01", "changed"), "unknown attribute set");
        Assert.Equal(unknownSet, await Inv.NotFoundBodyAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "30.00", "2027-02-01", "changed"), "set with the pack off at the site"));
        Assert.Equal(rows, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s", ("s", asset)));
    }

    // ============================================================================ Y1 (RS retention): no banner for a future-dated override

    [Fact] // R3FIX Y1: an acknowledged 6-month override effective tomorrow (proposed 02-01, approved 03-01, effective 03-02): no banner on 03-01; control: the banner on 03-02
    public async Task R3FIX_Y1_GivenAcknowledgedOverrideEffectiveTomorrow_WhenTypesReadToday_ThenNoBanner()
    {
        var x = await OrgAsync(fx, "r3f-y1");
        var type = await TypeIdAsync(fx, x.Org, CorrectiveAction);
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA,
            ProposalBody(type, 6, "month", "Records are also kept in the customer's archive system", effectiveFrom: "2027-03-02")), "6 months from 03-02, acknowledged"));
        R9Clk.Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "approve");
        async Task<string?> BannerAsync() => (string?)(await R9Calc.ListAsync(x.AdminA, RecordTypes)).Single(t => (string?)t["code"] == CorrectiveAction)["floorBanner"];

        var today = await BannerAsync();
        Assert.True(today is null, $"no override is in force on 03-01, so no banner: {today}");
        R9Clk.Now = R9Clk.Utc(2027, 3, 2, 18);
        Assert.StartsWith("Shorter than the source floor", await BannerAsync() ?? string.Empty, StringComparison.Ordinal); // control: in force from 03-02
    }

    // ============================================================================ Y2: list page size clamped

    [Theory] // R3FIX Y2: PackRecordService.ListAsync with page size 0 or negative answers one record (clamped to 1..ListMax), never none and never an error
    [InlineData(0)]
    [InlineData(-5)]
    public async Task R3FIX_Y2_GivenPageSizeZeroOrNegative_WhenListed_ThenClampedToOne(int size)
    {
        var x = await OrgAsync(fx, "r3f-y2" + (size < 0 ? "n" : "z"));
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        await CorrectiveActionAsync(x.AdminA, x, "CA-Y21");
        await CorrectiveActionAsync(x.AdminA, x, "CA-Y22");
        int? count = null;
        var thrown = await Record.ExceptionAsync(() => R9Clk.JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.User;
            actor.ActorId = x.AdminAId;
            actor.ActorName = "QA administrator";
            actor.Source = "api";
            var svc = sp.GetService<PackRecordService>() ?? ActivatorUtilities.CreateInstance<PackRecordService>(sp);
            count = (await svc.ListAsync(null, null, null, 1, size, CancellationToken.None)).Count;
            return 0;
        }));
        Assert.True(thrown is null, $"page size {size}: no error: {thrown}");
        Assert.True(count == 1, $"page size {size} is read as 1: {count} rows");
    }

    // ============================================================================ Y3: the supersede's as-of date uses the zone in force at the event

    [Fact] // R3FIX Y3: South Chicago until 2027-03-10, Tokyo from 03-11; on 04-10 a supersede moves the event to 2027-03-05T03:00Z: as-of 2027-03-04 (Chicago, the zone in force at the event)
    public async Task R3FIX_Y3_GivenZoneChangedAfterEvent_WhenSupersedeMovesEvent_ThenAsOfInZoneAtEvent()
    {
        var x = await OrgAsync(fx, "r3f-y3");
        R9Clk.Now = R9Clk.Utc(2027, 3, 10, 16);
        var view = await R9Calc.OkAsync(await x.AdminA.GetAsync($"/api/v1/scheduling/sites/{x.South}/time-zone"), "GET site zone");
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"/api/v1/scheduling/sites/{x.South}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = "Asia/Tokyo", ["reason"] = "Site record moved to the Tokyo office calendar (QA)", ["effectiveFrom"] = null, ["rowVersion"] = (int)view["rowVersion"]!,
            ["effectiveDate"] = "2027-03-11", ["editKind"] = "changed",
        }), "Tokyo from 2027-03-11");
        R9Clk.Now = RunDay;
        await R9Calc.LeakSetAsync(x);
        var run = R9Calc.Id(await R9Calc.RunOkAsync(x.AdminA, R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(), R9Clk.Utc(2027, 4, 1), x.South, R9Calc.LeakCode), "run on 04-01"));
        var moved = await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{R9Calc.Runs}/{run}/supersede", new Dictionary<string, object?>
        {
            ["inputs"] = new Dictionary<string, object?> { ["quantity_added"] = "6.500" }, ["reason"] = "The reading was taken on 03-04 local (QA)",
            ["occurredAt"] = new DateTimeOffset(2027, 3, 5, 3, 0, 0, TimeSpan.Zero),
        }), "supersede moving the event");
        Assert.Equal("2027-03-04", R9Calc.S(moved, "asOfDate"));
    }

    // ============================================================================ Y4: a past changed value after the runs' as-of date

    [Fact] // R3FIX Y4: a run read full_charge as of 2027-04-10; on 08-20 a changed value effective 06-01 is accepted; control: one effective 03-01 is refused
    public async Task R3FIX_Y4_GivenRunAsOfBeforeNewEffectiveDate_WhenChangedValueInThePast_ThenAccepted()
    {
        var x = await OrgAsync(fx, "r3f-y4");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "25.00", "2027-01-01", "changed"), "full_charge from 01-01");
        R9Clk.Now = RunDay;
        await R9Calc.LeakSetAsync(x);
        await R9Calc.RunOkAsync(x.AdminA, LeakBody(x, asset), "a run reading full_charge as of 04-10");

        R9Clk.Now = R9Clk.Utc(2027, 8, 20, 16);
        await R9Calc.RefusedAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "27.00", "2027-03-01", "changed"), 422, null, null,
            "control: a changed value before the run's as-of date");
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "30.00", "2027-06-01", "changed"), "a changed value after the run's as-of date");
        Assert.Equal("30.00", await ValueAtAsync(x.AdminA, asset, FullCharge, "2027-06-01"));
    }
}
