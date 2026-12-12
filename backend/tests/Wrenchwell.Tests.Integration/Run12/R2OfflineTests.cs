using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2c (QA, red first): SAF-52 permit offline behaviour, the server half (Addendum S17 (m), S28, S26; forks F510, F534; D25): GET
/// /permits/status items add offlineAllowed and stalenessMinutes; the mobile feed's order detail carries every open permit of the order's
/// closure (own, asset and location subject permits) with status, template code, hardStop, offlineAllowed, offlineStalenessMinutes and syncedAt;
/// a start applied from the device on its cached permit list (permitCachedAt) writes workorders.permit.started_on_cache per permit and notifies
/// the site supervisors (permit_offline_start), and when the permit was cancelled or expired after the cache time or the cache was older than the
/// version's limit also workorders.permit.offline_start_flagged and permit_offline_start_invalid; the start is applied at its occurred time and
/// nothing is discarded. The device gate itself is the mobile Jest suite (mobile/src/domain/__tests__/permits-r12.test.ts). Contract:
/// R12PermitR2cSupport.cs N1, N7 to N9. Synthetic data only; IClock is the database clock (N1). Red today: no permitCachedAt handling, no new
/// status or feed fields, the feed carries the order's own current permit only.
/// </summary>
public sealed class R2OfflineTests(TestDatabase fx)
{
    /// <summary>cse_entry v2 published from v1 with offline starts allowed (120 minutes, with the recorded reason S17m requires on a hard stop).</summary>
    private static async Task<Guid> OfflineVersionAsync(TestDatabase fx, World w, int minutes = 120)
    {
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var v1 = await VersionIdAsync(fx, w.X.Org, template, 1);
        var body = DraftBodyFrom(await VersionViewAsync(w.X.AdminA, v1), b =>
        {
            b["offlineStartAllowed"] = true;
            b["offlineStalenessMinutes"] = minutes;
            b["offlineReason"] = R12Prc.Basement;
        });
        var v2 = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, body), "draft cse_entry v2 with offline starts allowed"));
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, v2, Day(Now)), "publish v2");
        return v2;
    }

    /// <summary>A current work-order permit of <paramref name="version"/> on <paramref name="wo"/> issued 180 minutes ago, ending in 60 (database clock).</summary>
    private static async Task<Guid> OrderPermitAsync(TestDatabase fx, World w, Guid wo, Guid version, string number)
    {
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, version, number, CseValues(w), 240), $"work-order permit {number}"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), $"Dana signs {number}");
        await DbTimesAsync(fx, w.X.Org, p, -180, 60);
        return p;
    }

    /// <summary>A current subject permit on Tank T-4 issued 180 minutes ago, ending in 60.</summary>
    private static async Task<Guid> TankPermitAsync(TestDatabase fx, World w, Guid version, string number)
    {
        var p = await CurrentCseAsync(fx, w, version, number);
        await DbTimesAsync(fx, w.X.Org, p, -180, 60);
        return p;
    }

    private static async Task AppliedAtAsync(TestDatabase fx, Guid org, Guid wo, DateTimeOffset occurred)
    {
        Assert.Equal("in_progress", await R12Prc.OrderStatusAsync(fx, org, wo));
        var at = await fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTime>(c, "SELECT occurred_at FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start'", ("w", wo)));
        Assert.True(Math.Abs((new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) - occurred).TotalSeconds) < 1, $"the start is applied at its occurred time {occurred:O}: {at:O}");
    }

    // ============================================================================ server contract: status and feed

    [Fact] // SAF-52 design (N9): GET /permits/status of the order lists P-0050 (v1 hard stop, no offline start) with hardStop true and offlineAllowed false, and P-0052 (v2, offline allowed 120 minutes) with offlineAllowed true and stalenessMinutes 120
    public async Task SAF52_Status_GivenVersions_WhenStatusRead_ThenOfflineFields()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-st");
        var v1 = await PublishedAsync(fx, w, Cse);
        var v2 = await OfflineVersionAsync(fx, w);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        var p52 = await OrderPermitAsync(fx, w, wo, v2, "P-0052");

        var status = await R9Calc.OkAsync(await w.Pat.Client.GetAsync($"{R12Prc.StatusPath}?workOrderId={wo}"), "GET /permits/status");
        var items = (status["items"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        var i50 = items.FirstOrDefault(i => R9Calc.G(i, "permitId") == p50);
        var i52 = items.FirstOrDefault(i => R9Calc.G(i, "permitId") == p52);
        Assert.True(i50 is not null && i52 is not null, $"both permits are listed: {status.ToJsonString()}");
        Assert.Equal("true", R9Calc.S(i50, "hardStop"));
        Assert.Equal("false", R9Calc.S(i50, "offlineAllowed"));
        Assert.Equal("true", R9Calc.S(i52, "offlineAllowed"));
        Assert.Equal(120, (int?)i52!["stalenessMinutes"]);
    }

    [Fact] // SAF-52-AC2 (template save, S17m): allowing offline starts on the hard-stop cse_entry without a recorded reason is 422 offline_reason_required and drafts nothing; with the reason it saves and the version answers the offline fields (may pass early: R2b version columns)
    public async Task SAF52_AC2_GivenNoReason_WhenOfflineAllowedSaved_Then422()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac2");
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var v1 = await VersionIdAsync(fx, w.X.Org, template, 1);
        var view = await VersionViewAsync(w.X.AdminA, v1);
        var noReason = DraftBodyFrom(view, b =>
        {
            b["offlineStartAllowed"] = true;
            b["offlineStalenessMinutes"] = 120;
            b["offlineReason"] = null;
        });
        await R9Calc.RefusedAsync(await DraftAsync(w.X.AdminA, template, noReason), 422, "offline_reason_required", null, "offline allowed without a reason");
        var v2 = await OfflineVersionAsync(fx, w);
        var saved = await VersionViewAsync(w.X.AdminA, v2);
        Assert.Equal("true", R9Calc.S(saved, "offlineStartAllowed"));
        Assert.Equal(120, (int?)saved["offlineStalenessMinutes"]);
        Assert.Equal(R12Prc.Basement, R9Calc.S(saved, "offlineReason"));
    }

    [Fact] // SAF-52-AC5 / F534 (N8): the technician's feed detail of the order carries permits[] with the order's own permit P-0050 and the Tank T-4 subject permit P-0051 (status, templateCode, hardStop, offlineAllowed, offlineStalenessMinutes, syncedAt, subjectKind); a cancelled permit is not carried; the legacy permit carries the new fields too; Bravo's feed of Alpha's order is empty
    public async Task SAF52_AC5_GivenOrderAndAssetPermits_WhenFeedRead_ThenClosurePermitsWithOfflineFields()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-feed");
        var v1 = await PublishedAsync(fx, w, Cse);
        var v2 = await OfflineVersionAsync(fx, w);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        var p51 = await TankPermitAsync(fx, w, v2, "P-0051");
        var gone = await TankPermitAsync(fx, w, v1, "P-0053");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, gone, "Work complete"), "cancel P-0053");

        var feed = await R12Prc.FeedAsync(w.X.Org, w.Pat.Id, wo);
        var permits = R12Prc.FeedPermits(feed, wo);
        var f50 = R12Prc.RowOf(permits, p50);
        var f51 = R12Prc.RowOf(permits, p51);
        Assert.True(f50 is not null && f51 is not null, $"the order's own and the asset's permit are carried (F534): {new JsonArray([.. permits.Select(p => p.DeepClone())]).ToJsonString()}");
        Assert.Null(R12Prc.RowOf(permits, gone));
        Assert.Equal("current", R9Calc.S(f50, "status"));
        Assert.Equal(Cse, R9Calc.S(f50, "templateCode"));
        Assert.Equal("true", R9Calc.S(f50, "hardStop"));
        Assert.Equal("false", R9Calc.S(f50, "offlineAllowed"));
        Assert.Equal("work_order", R9Calc.S(f50, "subjectKind"));
        Assert.Equal("asset", R9Calc.S(f51, "subjectKind"));
        Assert.Equal("true", R9Calc.S(f51, "offlineAllowed"));
        Assert.Equal(120, (int?)f51!["offlineStalenessMinutes"]);
        Assert.NotNull(R9Calc.S(f51, "syncedAt"));
        Assert.Equal("P-0051", R9Calc.S(f51, "number"));

        var legacy = feed[wo.ToString()]!["permit"] as JsonObject;
        Assert.True(legacy is not null, "the order's current permit is still carried (Run 8 K8-67)");
        Assert.NotNull(R9Calc.S(legacy, "templateCode"));
        Assert.NotNull(R9Calc.S(legacy, "syncedAt"));

        var bravo = await BravoAsync(fx, "o-feed");
        Assert.Null((await R12Prc.FeedAsync(bravo.Org, bravo.AdminAId, wo))[wo.ToString()]);
    }

    // ============================================================================ AC3 cancelled meanwhile

    [Fact] // SAF-52-AC3: the device cached P-0050 two hours ago and queued the start 30 minutes ago; Dana cancelled P-0050 after the cache; at sync the start is applied at its occurred time, the audit has one started_on_cache and one offline_start_flagged naming P-0050, and the site Supervisor (Mei) gets permit_offline_start_invalid about P-0050; nothing discarded
    public async Task SAF52_AC3_GivenPermitCancelledAfterCache_WhenStartSyncs_ThenAppliedFlaggedSupervisorTold()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac3");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        var cachedAt = (await DbNowAsync(fx)).AddMinutes(-120);
        var occurred = (await DbNowAsync(fx)).AddMinutes(-30);
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p50, "Work stopped by the supervisor"), "Dana cancels P-0050 online");

        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, occurred, cachedAt), "the queued start syncs");
        await AppliedAtAsync(fx, w.X.Org, wo, occurred);
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p50));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, sup.Id, R12Prc.OfflineStartInvalid));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, w.Pat.Id, R12Prc.OfflineStartInvalid));
    }

    [Fact] // SAF-52 design (1): a start on a fresh cache of a still-current permit writes started_on_cache and the supervisor notice permit_offline_start, but no flag and no invalid notice; an online start (no permitCachedAt) writes neither
    public async Task SAF52_AC3_GivenFreshCache_WhenStartSyncs_ThenStartedOnCacheOnly_OnlineNone()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-fresh");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, (await DbNowAsync(fx)).AddMinutes(-10), (await DbNowAsync(fx)).AddMinutes(-40)), "start on a fresh cache");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50));
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p50));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, sup.Id, R12Prc.OfflineStart));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, sup.Id, R12Prc.OfflineStartInvalid));

        var online = await OrderAsync(fx, w, w.Tank, "Check the agitator bearing");
        var p54 = await OrderPermitAsync(fx, w, online, v1, "P-0054");
        await R12Prc.ReadyAsync(w, online, w.Pat);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, online, Now, null), "an online start");
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p54));
    }

    [Fact] // SAF-52-AC2 server half (N7): v2 allows offline starts for 120 minutes; a start judged on a cache 170 minutes old (permit still current) is flagged (staleness exceeded) and the supervisor told; a start on a 70-minute cache of another order is not flagged
    public async Task SAF52_AC2_GivenStaleCache_WhenStartSyncs_ThenFlaggedOnlyBeyondLimit()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-stale");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        await PublishedAsync(fx, w, Cse);
        var v2 = await OfflineVersionAsync(fx, w);
        var stale = await OrderAsync(fx, w, w.Tank);
        var p52 = await OrderPermitAsync(fx, w, stale, v2, "P-0052");
        await R12Prc.ReadyAsync(w, stale, w.Pat);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, stale, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-200)), "a start on a 170-minute cache");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p52));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p52));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p52, sup.Id, R12Prc.OfflineStartInvalid));

        var fresh = await OrderAsync(fx, w, w.Tank, "Check the agitator bearing");
        var p56 = await OrderPermitAsync(fx, w, fresh, v2, "P-0056");
        await R12Prc.ReadyAsync(w, fresh, w.Pat);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, fresh, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-100)), "a start on a 70-minute cache");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p56));
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p56));
    }

    // ============================================================================ AC4 subject permit

    [Fact] // SAF-52-AC4: a permit on Tank T-4 only (no work order of its own) reached through the order's closure is flagged too: started_on_cache and offline_start_flagged name P-0051 after it was cancelled following the cache
    public async Task SAF52_AC4_GivenSubjectPermit_WhenStartSyncs_ThenSameEvents()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac4");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var p51 = await TankPermitAsync(fx, w, v1, "P-0051");
        var wo = await OrderAsync(fx, w, w.Tank);
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p51, "Space closed"), "Dana cancels the Tank T-4 permit");
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-120)), "the queued start syncs");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p51));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p51));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p51, sup.Id, R12Prc.OfflineStartInvalid));
    }

    // ============================================================================ AC5 isolation

    [Fact] // SAF-52-AC5: Bravo's administrator asking for P-0050 gets 404 (same body as unknown) and cannot apply a start to Alpha's order (404, nothing written); NC1 Pat reads P-0050 (200); NC2 Pat applies the start from cache (2xx)
    public async Task SAF52_AC5_GivenBravo_WhenPermitReadAndStartApplied_Then404_NC()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac5");
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        var bravo = await BravoAsync(fx, "o-ac5");

        Assert.Equal(await UnknownPermitBodyAsync(bravo.AdminA), await R5.NotFoundAsync(await bravo.AdminA.GetAsync($"{Permits}/{p50}"), "Bravo reads P-0050"));
        var foreign = await R12Prc.PostStartAsync(bravo.AdminA, wo, R12Prc.StartBody(5, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-120)));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50));
        Assert.NotEqual("in_progress", await R12Prc.OrderStatusAsync(fx, w.X.Org, wo));

        await GetAsync(w.Pat.Client, p50); // NC1
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-60)), "NC2: Pat applies the start");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50));
    }

    // ============================================================================ AC6 atomicity

    [Fact] // SAF-52-AC6: while started_on_cache cannot be written for P-0050 the queued start is refused (the device keeps it for retry): the order is not started, no flag, no notice
    public async Task SAF52_AC6_GivenAuditFails_WhenStartSyncs_ThenNoStartNoFlag()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac6");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p50, "Work stopped by the supervisor"), "Dana cancels P-0050");
        var before = await R12Prc.OrderStatusAsync(fx, w.X.Org, wo);

        var res = await WithAuditRefusedForAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50,
            async () => await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-120)));
        Assert.False(res.IsSuccessStatusCode, $"the start fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(before, await R12Prc.OrderStatusAsync(fx, w.X.Org, wo));
        Assert.Equal(0L, await R12Prc.StartsAsync(fx, w.X.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, R12Prc.OfflineStartFlagged, p50));
        Assert.Equal(0L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, sup.Id));
    }

    // ============================================================================ AC7 replay and concurrency

    [Fact] // SAF-52-AC7: the same queued start replayed with one operation id applies once (one start event, one started_on_cache, one permit_offline_start notice to the supervisor); two devices syncing the same start at once apply it once
    public async Task SAF52_AC7_GivenReplay_WhenStartSyncsAgain_ThenOneOfEach()
    {
        var w = await R12Prc.NowWorldAsync(fx, "o-ac7");
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p50 = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        var rv = (int)(await R12Proc.ViewAsync(w.Pat.Client, wo))["rowVersion"]!;
        var body = R12Prc.StartBody(rv, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-60));
        var op = Guid.NewGuid().ToString();

        await R9Calc.OkAsync(await R12Prc.PostStartAsync(w.Pat.Client, wo, body, op), "the queued start");
        var again = await R12Prc.PostStartAsync(w.Pat.Client, wo, body, op);
        Assert.True(again.IsSuccessStatusCode, $"a replay answers the first result: {(int)again.StatusCode}");
        Assert.Equal(1L, await R12Prc.StartsAsync(fx, w.X.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p50));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p50, sup.Id, R12Prc.OfflineStart));

        var other = await OrderAsync(fx, w, w.Tank, "Check the agitator bearing");
        var p57 = await OrderPermitAsync(fx, w, other, v1, "P-0057");
        await R12Prc.ReadyAsync(w, other, w.Pat, w.Sam);
        var rv2 = (int)(await R12Proc.ViewAsync(w.Pat.Client, other))["rowVersion"]!;
        var body2 = R12Prc.StartBody(rv2, (await DbNowAsync(fx)).AddMinutes(-30), (await DbNowAsync(fx)).AddMinutes(-60));
        // two devices (Pat and Sam) sync the same start of the same row version at the same moment: one applies, the other is a version conflict
        var both = await Task.WhenAll(R12Prc.PostStartAsync(w.Pat.Client, other, body2), R12Prc.PostStartAsync(w.Sam.Client, other, body2));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1L, await R12Prc.StartsAsync(fx, w.X.Org, other));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p57));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p57, sup.Id, R12Prc.OfflineStart));
    }
}
