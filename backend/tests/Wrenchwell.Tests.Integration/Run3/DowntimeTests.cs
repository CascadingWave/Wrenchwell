using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, downtime from the work order (WOM-19 AC1-AC5, WOM-12 AC3; WorkOrders spec 7.5; D14; contract F69). Downtime is
/// app.asset_status_event rows (source work_order + the order id) written through the asset status path; no second table; the order
/// view merges overlapping intervals so an hour never counts twice. F69 permission choice: a technician without the asset status
/// permission (TEC has assets view/create only) records downtime through this path with work_orders.execute, never through
/// POST /assets/{id}/status. Routes: <see cref="R5aQa"/> E8.
/// </summary>
public sealed class DowntimeTests(TestDatabase fx)
{
    private static DateTimeOffset Hour(double hoursAgo)
    {
        var t = DateTimeOffset.UtcNow.AddHours(-hoursAgo);
        return new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero);
    }

    [Fact] // WOM-19-AC1 / F69: down then up from the order writes asset_status_event rows with source work_order and the order id, no other downtime table, one downtime.recorded per record; the asset is back in service
    public async Task WOM19_AC1_GivenInProgressOrder_WhenRecordingDownAndUp_ThenAssetStatusEventsWithSourceWorkOrder()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-record");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "dwn", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Downtime pump");
        var wo = await InProgressAsync(fx, x, tec, [asset]);
        var reason = await ReasonAsync(fx, x.Org);
        var down = Hour(3);
        var up = Hour(1);

        await DowntimeOkAsync(tec.Client, wo, asset, true, down, reason, "Entered after the repair");
        await DowntimeOkAsync(tec.Client, wo, asset, false, up, lateReason: "Entered after the repair");

        Assert.Equal(2L, await WoStatusEventsAsync(fx, x.Org, wo, asset));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, DowntimeRecorded, wo));
        Assert.Equal("in_service", (string?)(await R4Assets.DetailAsync(x.Admin, asset))["status"]);
        var tables = await fx.CountAsync(x.Org, "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'app' AND table_name LIKE '%downtime%' AND table_name <> 'downtime_cost_rate'");
        Assert.Equal(0L, tables); // D14: no second downtime table

        var interval = Assert.Single(await IntervalsAsync(x.Admin, wo, asset));
        Assert.Equal(down, interval.Start);
        Assert.Equal(up, interval.End);
        Assert.Contains("work_order", interval.Sources);
    }

    [Fact] // WOM-19-AC2 (SME edge): an out-of-service interval already open from the asset screen (manual) overlapped by the order's entry merges into one interval covering the union; both sources listed; the counted hours are the union, never the sum
    public async Task WOM19_AC2_GivenExistingOutOfService_WhenOrderEntryOverlaps_ThenMergedUnionBothSources()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-merge");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "mrg", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Merge pump");
        var reason = await ReasonAsync(fx, x.Org);
        var manualStart = Hour(4);
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{asset}/status", new
        {
            status = "out_of_service", reasonValueId = reason, effectiveAt = manualStart, backdateReason = "Entered after the shift", rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset),
        }));
        var wo = await InProgressAsync(fx, x, tec, [asset]);

        await DowntimeOkAsync(tec.Client, wo, asset, true, Hour(3), await ReasonAsync(fx, x.Org, "awaiting_parts"), "Overlaps the breakdown");
        await DowntimeOkAsync(tec.Client, wo, asset, false, Hour(1), lateReason: "Back after the repair");

        var merged = Assert.Single(await IntervalsAsync(x.Admin, wo, asset));
        Assert.Equal(manualStart, merged.Start);
        Assert.Equal(Hour(1), merged.End);
        Assert.Contains("manual", merged.Sources);
        Assert.Contains("work_order", merged.Sources);
        var counted = (merged.End!.Value - merged.Start).TotalHours;
        Assert.Equal(3d, counted, 3); // 4 h ago to 1 h ago, not 3 h + 2 h
        var existing = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND (source IS NULL OR source = 'manual')", ("a", asset));
        Assert.Equal(1L, existing); // the earlier row stays as it was (null or manual source)
    }

    [Fact] // WOM-12-AC3: downtime on two of the assets: each asset shows its own interval and the order lists them per asset; no combined total on the header
    public async Task WOM12_AC3_GivenDowntimeOnTwoAssets_WhenViewed_ThenPerAssetIntervalsAndNoHeaderTotal()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-perasset");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "pas", x.O.Org.SiteId);
        var (a1, _) = await R4aQa.AssetAsync(x, "Round pump A");
        var (a2, _) = await R4aQa.AssetAsync(x, "Round pump B");
        var (a3, _) = await R4aQa.AssetAsync(x, "Round pump C");
        var wo = await InProgressAsync(fx, x, tec, [a1, a2, a3]);
        var reason = await ReasonAsync(fx, x.Org);

        await DowntimeOkAsync(tec.Client, wo, a1, true, Hour(5), reason, "Round entry");
        await DowntimeOkAsync(tec.Client, wo, a1, false, Hour(4), lateReason: "Round entry");
        await DowntimeOkAsync(tec.Client, wo, a2, true, Hour(2), reason, "Round entry");

        Assert.Single(await IntervalsAsync(x.Admin, wo, a1));
        var open = Assert.Single(await IntervalsAsync(x.Admin, wo, a2));
        Assert.Null(open.End); // still down
        Assert.Empty(await IntervalsAsync(x.Admin, wo, a3));
        var view = await WoQa.ViewAsync(x.Admin, wo);
        Assert.DoesNotMatch("(?i)\"[a-z]*downtime[a-z]*\"\\s*:\\s*[0-9]", view.ToJsonString()); // no combined total stored on the header
    }

    [Fact] // WOM-19-AC4 / F69: the auditor and a user with only work_orders.view are refused (403); org B gets 404; the technician cannot use the asset status route directly (403) but can record through the order; nothing written by the refusals
    public async Task WOM19_AC4_GivenNoPermissionOrOtherOrg_WhenRecordingDowntime_ThenRefusedAndNothingWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-perm");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prm", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var viewer = await R3bQa.RoleUserAsync(fx, x, "dtview", "work_orders.view");
        var (asset, _) = await R4aQa.AssetAsync(x, "Permission pump");
        var wo = await InProgressAsync(fx, x, tec, [asset]);
        var reason = await ReasonAsync(fx, x.Org);
        var before = await AssetEventsAsync(fx, x.Org, asset);

        await WoQa.RefusedAsync(await DowntimeAsync(aud.Client, wo, asset, true, reasonId: reason), HttpStatusCode.Forbidden, null, "auditor");
        await WoQa.RefusedAsync(await DowntimeAsync(viewer.Client, wo, asset, true, reasonId: reason), HttpStatusCode.Forbidden, null, "view only");
        var other = await WoQa.SetupAsync(fx, "r5a-dt-perm-b");
        await WoQa.RefusedAsync(await DowntimeAsync(other.Admin, wo, asset, true, reasonId: reason), HttpStatusCode.NotFound, null, "org B write");
        await WoQa.RefusedAsync(await other.Admin.GetAsync($"{Base}/{wo}/downtime"), HttpStatusCode.NotFound, null, "org B read");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Base}/{wo}/downtime")).StatusCode);

        var direct = await tec.Client.PostAsync($"/api/v1/assets/{asset}/status", new { status = "out_of_service", reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset) });
        Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode); // F69: the work order permission authorizes only this path
        Assert.Equal(before, await AssetEventsAsync(fx, x.Org, asset));

        await DowntimeOkAsync(tec.Client, wo, asset, true, reasonId: reason);
        Assert.Equal(before + 1, await AssetEventsAsync(fx, x.Org, asset));
    }

    [Fact] // E8 negatives (checklist floor): down without a reason 422 reasonId; an asset not on the order 404; a site-limited technician's order at another site 404; nothing written
    public async Task WOM19_GivenMissingReasonOrForeignAsset_WhenRecording_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-neg");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "neg", x.O.Org.SiteId);
        var far = await R3bQa.UserAsync(fx, x, "TEC", "far", x.S.Site2);
        var (asset, _) = await R4aQa.AssetAsync(x, "Negative pump");
        var wo = await InProgressAsync(fx, x, tec, [asset]);
        var reason = await ReasonAsync(fx, x.Org);
        var before = await AssetEventsAsync(fx, x.Org, asset);
        var safetyBefore = await AssetEventsAsync(fx, x.Org, x.SafetyAsset);

        await WoQa.FieldErrorAsync(await DowntimeAsync(tec.Client, wo, asset, true), "reasonId", "down without a reason");
        await WoQa.RefusedAsync(await DowntimeAsync(tec.Client, wo, x.SafetyAsset, true, reasonId: reason), HttpStatusCode.NotFound, null, "asset not on the order");
        await WoQa.RefusedAsync(await DowntimeAsync(far.Client, wo, asset, true, reasonId: reason), HttpStatusCode.NotFound, null, "other site technician");
        Assert.Equal(before, await AssetEventsAsync(fx, x.Org, asset));
        Assert.Equal(safetyBefore, await AssetEventsAsync(fx, x.Org, x.SafetyAsset));
    }

    [Fact] // WOM-19-AC5: a retried "Asset is down" with the same client operation id creates one interval (one event)
    public async Task WOM19_AC5_GivenRetryWithSameOperationId_WhenRecordingDown_ThenOneEvent()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-dt-retry");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "dtr", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Retry pump");
        var wo = await InProgressAsync(fx, x, tec, [asset]);
        var reason = await ReasonAsync(fx, x.Org);
        var op = Op();

        await CreatedOrOkAsync(await DowntimeAsync(tec.Client, wo, asset, true, reasonId: reason, op: op), "down");
        await CreatedOrOkAsync(await DowntimeAsync(tec.Client, wo, asset, true, reasonId: reason, op: op), "retry");
        Assert.Equal(1L, await WoStatusEventsAsync(fx, x.Org, wo, asset));
        Assert.Single(await IntervalsAsync(tec.Client, wo, asset));
    }
}
