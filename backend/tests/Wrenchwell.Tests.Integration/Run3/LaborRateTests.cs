using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, labour rate administration (WOM-18 AC2; Closeout spec 9.1 "a later rate change never changes a closed order"; contract F111).
/// Rates are append-only versions per role (a change is a new row, never an update); administer to add, view_costs to read; audited
/// workorders.laborrate.changed; a time entry snapshots the rate in force on its occurred-at date (R5a); a Closed order's frozen snapshot
/// never changes. Shapes: <see cref="R6bQa"/> H10; R6aQa H11.
/// </summary>
public sealed class LaborRateTests(TestDatabase fx)
{
    [Fact] // WOM-18-AC2: closed at 80.00 (40/h x 2 h); the administrator adds a 50/h version effective today: the closed order still shows 80.00; an entry occurred today on an open order takes 50, one occurred before today keeps 40; the change is a new row and is audited
    public async Task WOM18_AC2_GivenClosedAt80_WhenRateChanged_ThenClosedUnchangedAndOnlyLaterEntriesUseNewRate()
    {
        var c = await ClosedAsync(fx, "r6b-rate-ac2", hours: 2m, tecRate: 40m);
        var x = c.X;
        var role = await fx.RoleIdAsync(x.Org, WoQa.Roles("TEC"));
        Assert.Equal(80.00m, R6aQa.Num(await R6aQa.CostAsync(x.Admin, c.Wo), "totalCost", "totalUsd"));
        var rowsBefore = await RateRowsAsync(fx, x.Org, role);
        var oldRow = await fx.AsAppAsync(x.Org, conn => Sql.ScalarAsync<string>(conn,
            "SELECT string_agg(to_jsonb(r)::text, '|' ORDER BY id) FROM app.labor_rate r WHERE role_id = @r", ("r", role)));

        await R6aQa.OkOrCreatedAsync(await AddRateAsync(x.Admin, role, 50m, DateOnly.FromDateTime(DateTime.UtcNow)), "new rate version");

        Assert.Equal(rowsBefore + 1, await RateRowsAsync(fx, x.Org, role));
        Assert.Equal(oldRow, await fx.AsAppAsync(x.Org, conn => Sql.ScalarAsync<string>(conn,
            "SELECT string_agg(to_jsonb(r)::text, '|' ORDER BY id) FROM app.labor_rate r WHERE role_id = @r AND rate_per_hour_usd = 40", ("r", role))));
        Assert.Equal(80.00m, R6aQa.Num(await R6aQa.CostAsync(x.Admin, c.Wo), "totalCost", "totalUsd"));
        Assert.Equal(80.00m, (decimal?)(await R6aQa.OrderRowAsync(fx, x.Org, c.Wo))["labor_cost"]);
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", LaborRateChanged)) >= 1, "workorders.laborrate.changed");

        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rate2", x.O.Org.SiteId);
        var open = await R5aQa.InProgressAsync(fx, x, tec);
        var today = await R5aQa.AddTimeOkAsync(tec.Client, open, 1m);
        var earlier = await R5aQa.AddTimeOkAsync(tec.Client, open, 1m, DateTimeOffset.UtcNow.AddDays(-2), lateReason: "Entered after the shift");
        Assert.Equal(50m, await RateOfAsync(x.Org, today));
        Assert.Equal(40m, await RateOfAsync(x.Org, earlier));
    }

    [Fact] // F111 permissions: a planner (no administer) cannot add (403); a technician (no view_costs) cannot list (403); an auditor (view_costs) can list; organization B lists only its own rates; no update or delete route exists for a version
    public async Task WOM18_GivenRoles_WhenRatesReadOrAdded_ThenAdministerToAddViewCostsToRead()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-rate-perm");
        var b = await WoQa.SetupAsync(fx, "r6b-rate-perm-b");
        var role = await fx.RoleIdAsync(x.Org, WoQa.Roles("TEC"));
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "ratepln");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "ratetec", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "rateaud");

        await WoQa.RefusedAsync(await AddRateAsync(pln.Client, role, 45m, DateOnly.FromDateTime(DateTime.UtcNow)), HttpStatusCode.Forbidden, null, "planner adds a rate");
        await WoQa.RefusedAsync(await RatesAsync(tec.Client), HttpStatusCode.Forbidden, null, "technician lists rates");
        var made = WoQa.Id(await R6aQa.OkOrCreatedAsync(await AddRateAsync(x.Admin, role, 42.5m, DateOnly.FromDateTime(DateTime.UtcNow)), "admin adds a rate"));

        var listed = R5aQa.Items(await R5aQa.OkNodeAsync(await RatesAsync(aud.Client), "auditor lists rates"));
        Assert.Contains(listed, r => WoQa.Id(r) == made && R6aQa.Num(r, "ratePerHourUsd", "rate") == 42.5m);
        var bListed = R5aQa.Items(await R5aQa.OkNodeAsync(await RatesAsync(b.Admin), "org B lists rates"));
        Assert.DoesNotContain(bListed, r => WoQa.Id(r) == made);

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            var res = await x.Admin.SendAsync(method, $"{LaborRates}/{made}", new { ratePerHourUsd = 99m });
            Assert.True((int)res.StatusCode is 404 or 405, $"{method} on a rate version: {(int)res.StatusCode}");
        }
    }

    [Theory] // F111 negative floor: rate zero, negative or missing 422 "ratePerHourUsd"; no role 422 "roleId"; nothing stored
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData(null)]
    public async Task WOM18_GivenInvalidRate_WhenAdded_Then422AndNothingStored(string? rate)
    {
        var x = await WoQa.SetupAsync(fx, "r6b-rate-neg");
        var role = await fx.RoleIdAsync(x.Org, WoQa.Roles("SUP"));
        var before = await RateRowsAsync(fx, x.Org, role);
        decimal? value = rate is null ? null : decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture);

        await WoQa.FieldErrorAsync(await AddRateAsync(x.Admin, role, value, DateOnly.FromDateTime(DateTime.UtcNow)), "ratePerHourUsd", $"rate {rate}");
        await WoQa.FieldErrorAsync(await AddRateAsync(x.Admin, null, 40m, DateOnly.FromDateTime(DateTime.UtcNow)), "roleId", "no role");
        Assert.Equal(before, await RateRowsAsync(fx, x.Org, role));
    }

    private Task<decimal?> RateOfAsync(Guid org, Guid entry) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<decimal?>(c, "SELECT rate_snapshot_usd FROM app.time_entry WHERE id = @e", ("e", entry)));
}
