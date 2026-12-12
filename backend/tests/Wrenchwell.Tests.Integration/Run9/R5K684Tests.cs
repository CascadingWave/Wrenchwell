using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 K684 (orchestrator ruling; QA, red first): a hold is downtime ONLY when marked counts_as_downtime (PEN-37, D17) and a mothballed
/// asset is none (PEN-38); the reporting KPIs that derive downtime (DowntimeFacts.ComputeAsync of KpiCompute.cs: asset.downtime_hours,
/// asset.availability_pct and through them MTBF and MTTR; cost.downtime of CostKpis.cs) must merge a marked hold with the out-of-service
/// intervals (an overlap counted once) and leave mothballed time out (scheduled hours are in service or out of service only). The Run 6 R2
/// fixture is reused (R6R2Support R2Q2/R2Q3: November 2025, the 721-hour America/Chicago month, an own site per organization, figures read through
/// POST /kpis/{code}/snapshots/recompute). Holds and the mothball interval are planted by set-up SQL (superuser, triggers off; persisted
/// edge-state set-up, the R2Fix.IntervalAsync pattern): a cleared hold with started_at, restored_at = cleared_at, its reason a value of the
/// organization's "Hold reason" list. The third named path, DataQualityComplianceKpis.cs:86, is the calibration compliance denominator (in
/// service only): a mothballed instrument already leaves it as not_in_service like a standby one; it computes no downtime and is not re-tested
/// here.
/// </summary>
public sealed class R5K684Tests(TestDatabase fx)
{
    private static async Task<(Guid Id, string Code)> ReasonAsync(TestDatabase fx, Fx f)
    {
        const string code = "body_shop";
        var have = await fx.CountAsync(f.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = 'hold reason' AND v.code = @c
            """, ("c", code));
        if (have == 0)
        {
            var lists = R9Calc.Items(JsonNode.Parse(await (await f.Admin.GetAsync("/api/v1/config/lists")).Content.ReadAsStringAsync()));
            var list = lists.Single(l => string.Equals((string?)l["name"], "Hold reason", StringComparison.OrdinalIgnoreCase));
            await R9Calc.OkAsync(await f.Admin.PostAsync($"/api/v1/config/lists/{(string)list["id"]!}/values", new { code, label = "Body shop check", sortOrder = (int?)null, note = "QA" }), "hold reason");
        }

        return (await R4Assets.ListValueAsync(fx, f.Org, "Hold reason", code), code);
    }

    /// <summary>A cleared hold on <paramref name="asset"/> from <paramref name="start"/> to <paramref name="end"/> (set-up SQL).</summary>
    private async Task HoldAsync(Fx f, Guid asset, DateTimeOffset start, DateTimeOffset end, bool marked)
    {
        var (reason, code) = await ReasonAsync(fx, f);
        await InsertAsync(fx, "hold", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["target_kind"] = "asset", ["target_id"] = asset, ["site_id"] = f.Site, ["reason_value_id"] = reason, ["reason_code"] = code,
            ["reason_note"] = "K684 fixture hold (QA)", ["source"] = "manual", ["counts_as_downtime"] = marked, ["state"] = "cleared", ["started_at"] = start, ["restored_at"] = end,
            ["restored_by"] = f.C.AdminId, ["cleared_at"] = end, ["cleared_by"] = f.C.AdminId, ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId, ["created_at"] = start,
        });
    }

    /// <summary>The asset mothballed from <paramref name="start"/> to <paramref name="end"/> (two status events, set-up SQL).</summary>
    private async Task MothballAsync(Fx f, Guid asset, DateTimeOffset start, DateTimeOffset end)
    {
        foreach (var (from, to, at) in new[] { ("in_service", "mothballed", start), ("mothballed", "in_service", end) })
        {
            await InsertAsync(fx, "asset_status_event", new JsonObject
            {
                ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["asset_id"] = asset, ["from_status"] = from, ["to_status"] = to, ["reason_text"] = "Seasonal shutdown (QA)",
                ["effective_at"] = at, ["location_id_at_time"] = f.Loc, ["source"] = "manual", ["mothball_interval_days"] = to == "mothballed" ? 30 : null,
                ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId, ["created_at"] = at,
            });
        }
    }

    /// <summary>One pump with out-of-service 10:00-14:00 on 6 November 2025 and a marked hold 08:00-12:00 the same day (union 6 h).</summary>
    private async Task<(Fx F, Guid Asset)> OverlapAsync(string key)
    {
        var f = await FixtureAsync(fx, key);
        var (a, _) = await AssetAsync(fx, f, "Held pump K1");
        await IntervalAsync(fx, f, a, Chi(2025, 11, 6, 10), Chi(2025, 11, 6, 14));
        await HoldAsync(f, a, Chi(2025, 11, 6, 8), Chi(2025, 11, 6, 12), marked: true);
        return (f, a);
    }

    // ============================================================================ asset.downtime_hours

    [Fact] // K684 (KpiCompute DowntimeFacts): out of service 10-14 and a marked hold 08-12 on one asset: downtime hours 6.0 (the union once), not 4 and not 8
    public async Task K684_GivenMarkedHoldOverlappingOutOfService_WhenDowntimeHoursComputed_ThenUnionOnce()
    {
        var (f, _) = await OverlapAsync("k684-dh");
        Value(await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov), 6m, null, 6.0m, 1, "downtime hours (union of 08-14)");
    }

    [Fact] // K684 guard: an UNMARKED hold 08-12 beside out of service 10-14 adds nothing: downtime hours 4.0
    public async Task K684_GivenUnmarkedHold_WhenDowntimeHoursComputed_ThenNothingAdded()
    {
        var f = await FixtureAsync(fx, "k684-dhu");
        var (a, _) = await AssetAsync(fx, f, "Held pump K2");
        await IntervalAsync(fx, f, a, Chi(2025, 11, 6, 10), Chi(2025, 11, 6, 14));
        await HoldAsync(f, a, Chi(2025, 11, 6, 8), Chi(2025, 11, 6, 12), marked: false);
        Value(await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov), 4m, null, 4.0m, 1, "downtime hours (the unmarked hold adds nothing)");
    }

    [Fact] // K684 guard: a mothballed day (8 Nov 06:00 to 9 Nov 06:00) beside a 2-hour out-of-service interval on another asset: downtime hours 2.0
    public async Task K684_GivenMothballedInterval_WhenDowntimeHoursComputed_ThenNothingAdded()
    {
        var f = await FixtureAsync(fx, "k684-dhm");
        var (m, _) = await AssetAsync(fx, f, "Mothballed chiller K3");
        var (b, _) = await AssetAsync(fx, f, "Broken pump K4");
        await MothballAsync(f, m, Chi(2025, 11, 8, 6), Chi(2025, 11, 9, 6));
        await IntervalAsync(fx, f, b, Chi(2025, 11, 10, 8), Chi(2025, 11, 10, 10));
        Value(await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov), 2m, null, 2.0m, 1, "downtime hours (mothballed time is none)");
    }

    // ============================================================================ asset.availability_pct

    [Fact] // K684 (availability): the overlap asset alone: scheduled 721 h, downtime 6 h (union): availability 715 / 721 = 99.2 percent
    public async Task K684_GivenMarkedHoldOverlap_WhenAvailabilityComputed_ThenUnionInDowntime()
    {
        var (f, _) = await OverlapAsync("k684-av");
        Value(await ComputeAsync(f.Admin, Availability, f.Site, Nov), 715m, 721m, 99.2m, 1, "availability with the marked hold merged");
    }

    [Fact] // K684 guard (availability): an asset mothballed for 24 h of the month and never down: scheduled 697 h (mothballed time is not scheduled), availability 100.0
    public async Task K684_GivenMothballedDay_WhenAvailabilityComputed_ThenMothballedTimeLeftOut()
    {
        var f = await FixtureAsync(fx, "k684-avm");
        var (m, _) = await AssetAsync(fx, f, "Mothballed chiller K5");
        await MothballAsync(f, m, Chi(2025, 11, 8, 6), Chi(2025, 11, 9, 6));
        Value(await ComputeAsync(f.Admin, Availability, f.Site, Nov), 697m, 697m, 100.0m, 1, "availability (24 mothballed hours not scheduled)");
    }

    // ============================================================================ cost.downtime (CostKpis)

    [Fact] // K684 (CostKpis DowntimeCostCalculator): the overlap asset at an asset rate of 10.00 per hour: downtime cost 60.00 (6 h of the union), not 40.00
    public async Task K684_GivenMarkedHoldOverlap_WhenDowntimeCostComputed_ThenUnionCosted()
    {
        var (f, a) = await OverlapAsync("k684-cost");
        await InsertAsync(fx, "downtime_cost_rate", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["applies_to"] = "asset", ["asset_id"] = a, ["asset_class_id"] = null, ["rate_per_hour"] = 10.00m,
            ["effective_from"] = "2025-01-01", ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });
        Value(await ComputeAsync(f.Admin, CostDowntime, f.Site, Nov), null, null, 60.00m, 2, "downtime cost of the union");
    }

    // ============================================================================ asset detail and KPI agree

    [Fact] // K684: on the same data the asset detail (AssetService.DeriveDowntime, PEN-37-AC5) and the downtime KPI give the same hours: 6
    public async Task K684_GivenSameData_WhenDetailAndKpiRead_ThenAgree()
    {
        var (f, a) = await OverlapAsync("k684-agree");
        var detail = await R4Assets.DetailAsync(f.Admin, a);
        var kpi = await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov);
        Assert.Equal(6m, (decimal)detail["totalDowntimeHours"]!);
        Assert.True(N(kpi, "value") == (decimal)detail["totalDowntimeHours"]!, $"KPI {kpi["value"]?.ToJsonString()} and detail {detail["totalDowntimeHours"]?.ToJsonString()} agree");
    }
}
