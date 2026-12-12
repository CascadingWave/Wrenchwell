using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 PEN-38 (mothballed status and idle-since; D17, SAF-38a..c), red first. Contract: R5Support.cs T9. The entries' instants run on the
/// mutable clock (America/Chicago sites). Synthetic data only.
/// </summary>
public sealed class R5AssetStatusTests(TestDatabase fx)
{
    private static Dictionary<string, object?> Mothball(int? days, string reason = "Seasonal shutdown") =>
        new() { ["status"] = "mothballed", ["reasonText"] = reason, ["mothballIntervalDays"] = days };

    // ============================================================================ AC1

    [Fact] // PEN-38-AC1: RTU-07 mothballed on 2026-12-01 with 90 days and "Seasonal shutdown": status mothballed, review date 2027-03-01, the status event stores 90, December downtime 0; the existing asset.status_changed row carries mothballed and the interval
    public async Task PEN38_AC1_GivenInServiceAsset_WhenMothballed_ThenReviewDateAndNoDowntime()
    {
        var x = await CtxAsync(fx, "p38-ac1", ChiY(12, 1, 8));
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        Now = ChiY(12, 1, 9);
        var view = await R9Calc.OkAsync(await StatusAsync(x.AdminA, rtu, Mothball(90)), "mothball RTU-07");
        Assert.Equal("mothballed", R9Calc.S(view, "status"));
        Assert.Equal(Iso(DateY(12, 1).AddDays(90)), R9Calc.S(view, "mothballReviewOn")); // FX13-1: leap-safe (29 Feb when Y+1 is a leap year)
        Assert.Equal(["90"], await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT mothball_interval_days::text FROM app.asset_status_event WHERE asset_id = @a AND to_status = 'mothballed'", ("a", rtu))));
        Now = ChiY(1, 2, 9, yearOffset: 1);
        Assert.Equal(0m, (decimal)(await R4Assets.DetailAsync(x.AdminA, rtu))["totalDowntimeHours"]!);
        var text = await AuditTextAsync(fx, x.Org, AssetStatusChanged, rtu);
        Assert.Contains("mothballed", text, StringComparison.Ordinal);
        Assert.Contains("90", text, StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Fact] // PEN-38-AC2: mothballed with no interval is 422 mothball_interval_required; mothballed to out of service is refused asset_status_transition_not_allowed; no event row is written by either
    public async Task PEN38_AC2_GivenNoIntervalAndOutOfServiceFromMothballed_ThenRefusedNoEvent()
    {
        var x = await CtxAsync(fx, "p38-ac2", ChiY(12, 1, 8));
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        var events = await StatusEventsAsync(fx, x.Org, rtu);
        await R9Calc.RefusedAsync(await StatusAsync(x.AdminA, rtu, Mothball(null)), 422, IntervalRequired, null, "mothball without an interval");
        Assert.Equal(events, await StatusEventsAsync(fx, x.Org, rtu));
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, rtu, Mothball(90)), "mothball");
        var breakdown = await fx.ListValueAsync(x.Org, "Out-of-service reason", "breakdown");
        var res = await StatusAsync(x.AdminA, rtu, new() { ["status"] = "out_of_service", ["reasonValueId"] = breakdown });
        var body = await TextAsync(res);
        Assert.True((int)res.StatusCode is 409 or 422 && body.Contains(TransitionNotAllowed, StringComparison.Ordinal), $"mothballed -> out of service: {(int)res.StatusCode} {body}");
        Assert.Equal(events + 1, await StatusEventsAsync(fx, x.Org, rtu));
        Assert.Equal("mothballed", (string?)(await R4Assets.DetailAsync(x.AdminA, rtu))["status"]);
    }

    [Theory] // PEN-38 boundary: an interval of 0 or below is refused 422 (the CHECK > 0), nothing written
    [InlineData(0)]
    [InlineData(-5)]
    public async Task PEN38_Boundary_GivenNonPositiveInterval_ThenRefused(int days)
    {
        var x = await CtxAsync(fx, "p38-b" + (days < 0 ? "n" : "0"), ChiY(12, 1, 8));
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        var events = await StatusEventsAsync(fx, x.Org, rtu);
        var res = await StatusAsync(x.AdminA, rtu, Mothball(days));
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains("mothballIntervalDays", StringComparison.Ordinal), $"interval {days}: a field error on mothballIntervalDays: {(int)res.StatusCode} {body}");
        Assert.Equal(events, await StatusEventsAsync(fx, x.Org, rtu));
    }

    // ============================================================================ AC3

    // Run 12 Gate 4 (disclosed amendment, F1116): the scenario's fake "now" was 2026-11-20 08:00 Chicago - a fixed date that became earlier than
    // the real database clock on the run date, so set-up rows effective from their real (database-clock) creation time were not yet in force at
    // the earlier application time (403 on the first asset). Root cause fixed in the test: the whole scenario moves one year forward to fixed
    // future dates (2027-11-20 / 2027-12-01 / 2027-12-15, the same weekday-free arithmetic: no DST change between them, 25 and 14 days); the
    // assertions are unchanged apart from the year.
    [Fact] // PEN-38-AC3: PMP-03 standby on 2027-11-20 and RTU-07 mothballed 2027-12-01: GET /assets/idle for the site on 2027-12-15 local lists PMP-03 since 2027-11-20 (25 days) and RTU-07 since 2027-12-01 (14 days), not an in-service asset; the detail carries idleSince and idleDays
    public async Task PEN38_AC3_GivenStandbyAndMothballed_WhenIdleListed_ThenSinceAndDays()
    {
        var x = await CtxAsync(fx, "p38-ac3", ChiY(11, 20, 8, yearOffset: 1));
        var pmp = await R2Pack.AssetAsync(fx, x, x.South, "PMP-03", "PMP");
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        var live = await R2Pack.AssetAsync(fx, x, x.South, "AHU-01", "AHU");
        Now = ChiY(11, 20, 9, yearOffset: 1);
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, pmp, new() { ["status"] = "standby" }), "standby");
        Now = ChiY(12, 1, 9, yearOffset: 1);
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, rtu, Mothball(90)), "mothball");
        Now = ChiY(12, 15, 10, yearOffset: 1);
        var list = await R9Calc.ListAsync(x.AdminA, $"{ApiV1}/assets/idle?siteId={x.South}");
        var p = list.Single(r => R9Calc.G(r, "assetId") == pmp);
        var r7 = list.Single(r => R9Calc.G(r, "assetId") == rtu);
        Assert.Equal(("standby", DY(11, 20, yearOffset: 1), 25), (R9Calc.S(p, "status"), R9Calc.S(p, "idleSince"), (int)p["idleDays"]!));
        Assert.Equal(("mothballed", DY(12, 1, yearOffset: 1), 14), (R9Calc.S(r7, "status"), R9Calc.S(r7, "idleSince"), (int)r7["idleDays"]!));
        Assert.DoesNotContain(list, r => R9Calc.G(r, "assetId") == live);
        Assert.Equal(new[] { rtu }, (await R9Calc.ListAsync(x.AdminA, $"{ApiV1}/assets/idle?siteId={x.South}&status=mothballed")).Select(r => R9Calc.G(r, "assetId") ?? Guid.Empty).ToArray());
        var detail = await R4Assets.DetailAsync(x.AdminA, pmp);
        Assert.Equal((DY(11, 20, yearOffset: 1), 25), (R9Calc.S(detail, "idleSince"), (int)detail["idleDays"]!));
    }

    // ============================================================================ AC4 (API part; the enumeration scan is structural)

    [Fact] // PEN-38-AC4: the asset list filtered to in_service never includes a mothballed asset; the mothballed filter lists it as its own status
    public async Task PEN38_AC4_GivenMothballedAsset_WhenListsFiltered_ThenOwnStatus()
    {
        var x = await CtxAsync(fx, "p38-ac4", ChiY(12, 1, 8));
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        var ahu = await R2Pack.AssetAsync(fx, x, x.South, "AHU-01", "AHU");
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, rtu, Mothball(90)), "mothball");
        var inService = await TextAsync(await x.AdminA.GetAsync($"{ApiV1}/assets?status=in_service&pageSize=200"));
        Assert.Contains(ahu.ToString(), inService, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(rtu.ToString(), inService, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(rtu.ToString(), await TextAsync(await x.AdminA.GetAsync($"{ApiV1}/assets?status=mothballed&pageSize=200")), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ AC5

    [Fact] // PEN-38-AC5: a mothball whose audit row cannot be written rolls back (no event, status unchanged); on success the existing status-change row carries to mothballed and the interval
    public async Task PEN38_AC5_GivenAuditFailure_WhenMothballing_ThenRolledBack()
    {
        var x = await CtxAsync(fx, "p38-ac5", ChiY(12, 1, 8));
        var rtu = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
        var events = await StatusEventsAsync(fx, x.Org, rtu);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, AssetStatusChanged, () => StatusAsync(x.AdminA, rtu, Mothball(90)));
        Assert.False(res.IsSuccessStatusCode, "the change fails with its audit row");
        Assert.Equal(events, await StatusEventsAsync(fx, x.Org, rtu));
        Assert.Equal("in_service", (string?)(await R4Assets.DetailAsync(x.AdminA, rtu))["status"]);
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, rtu, Mothball(90)), "mothball");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND new_value::text LIKE '%mothballed%' AND new_value::text LIKE '%90%'",
            ("a", AssetStatusChanged), ("e", rtu)));
    }

    // ============================================================================ AC6

    [Fact] // PEN-38-AC6: a mothballed appliance returns to in service with no return-to-service sign-off; another retires from mothballed and its own retire event anchors its retention stamp (PEN-16); neither opens downtime
    public async Task PEN38_AC6_GivenMothballedAppliances_WhenReturnedAndRetired_ThenRulesKept()
    {
        var x = await CtxAsync(fx, "p38-ac6", ChiY(12, 1, 8));
        var assetType = await R2Pack.TypeIdAsync(fx, x.Org, "asset");
        var proposed = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(x.AdminA, R2Pack.ProposalBody(assetType, 3, "year", effectiveFrom: DY(1, 1, yearOffset: -6))), "asset policy 3 years"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(x.AdminB, proposed), "B approves");
        var a1 = await R2Pack.AssetAsync(fx, x, x.South, "Walk-in cooler 1", "WIC");
        var a2 = await R2Pack.AssetAsync(fx, x, x.South, "Walk-in cooler 2", "WIC");
        Now = ChiY(12, 1, 9);
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, a1, Mothball(120)), "mothball 1");
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, a2, Mothball(120)), "mothball 2");
        Now = ChiY(3, 1, 9, yearOffset: 1);
        var back = await R9Calc.OkAsync(await StatusAsync(x.AdminA, a1, new() { ["status"] = "in_service", ["reasonText"] = "Season starts" }), "return to service");
        Assert.Equal(0m, (decimal)back["totalDowntimeHours"]!);
        var scrapped = await fx.ListValueAsync(x.Org, "Retirement reason", "scrapped");
        Now = ChiY(5, 4, 10, yearOffset: 1);
        var retired = await R9Calc.OkAsync(await x.AdminA.PostAsync($"{ApiV1}/assets/{a2}/retire", new { reasonValueId = scrapped, rowVersion = await R4Assets.RowVersionAsync(x.AdminA, a2) }), "retire from mothballed");
        Assert.Equal("retired", R9Calc.S(retired, "status"));
        Assert.Equal(0m, (decimal)retired["totalDowntimeHours"]!);
        Assert.Equal([$"{DY(5, 4, yearOffset: 1)}|{Iso(DateY(5, 4, yearOffset: 1).AddYears(3))}"], await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT to_char(trigger_occurred_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD'), to_char(retain_until, 'YYYY-MM-DD') FROM rules.retention_stamp WHERE record_id = @a", ("a", a2))));
    }
}
