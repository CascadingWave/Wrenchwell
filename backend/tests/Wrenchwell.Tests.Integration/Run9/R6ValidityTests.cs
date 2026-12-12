using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-42 (derived valid-through date feeding the reminder claim; D6, D19, D30), red first. Contract: R6Support.cs T1, T3. The fixture
/// pack test_pack_validity (record type test_pack_annual_inspection) and its rule set assets.validity.test_pack_annual_inspection
/// (end_of_month_plus_months, 12, all passed, leads 30/14/7/0) are on; asset V-17 at South (America/Chicago). AC6 runs on the real-clock Run 4
/// inspection world. Isolation (AC5) is in Run9R6IsolationTests. Synthetic data only.
/// </summary>
public sealed class R6ValidityTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, AssetRef V17)> SetupAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, "r6v-" + key);
        await ValiditySetupAsync(fx, x);
        Now = Mar(15, 16);
        return (x, await AssetAsync(fx, x, x.South, "Van V-17", "V-17"));
    }

    [Fact] // PEN-42-AC1: a closed annual inspection performed 2027-03-15 with all 12 components passed: one current row valid through 2028-03-31, shown on the asset ("Annual inspection", 2028-03-31); the same rule on a record performed 2027-02-10 gives 2028-02-29 (calendar month end, leap year)
    public async Task PEN42_AC1_GivenAllPassed_WhenClosed_ThenValidThroughEndOfMonthTwelveMonthsLater()
    {
        var (x, v17) = await SetupAsync("ac1");
        var record = await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        Assert.Equal([$"2028-03-31|current|{record}|false"], await ValidityRowsAsync(fx, x.Org, v17.Id));
        var row = Assert.Single(await ValidityAsync(x.AdminA, v17.Id));
        Assert.Equal("2028-03-31", R9Calc.S(row, "validThrough"));
        Assert.Equal("Annual inspection", R9Calc.S(row, "recordTypeLabel"));
        Assert.Equal(record, R9Calc.G(row, "sourceRecordId"));
        Assert.Equal("end_of_month_plus_months", R9Calc.S(row, "derivationCode"));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, ValidityDerived, record));

        var v18 = await AssetAsync(fx, x, x.South, "Van V-18", "V-18");
        Now = Chi(2027, 2, 10, 16);
        await ClosedInspectionAsync(x, v18.Id, x.South, "2027-02-10");
        Assert.Equal("2028-02-29", R9Calc.S(Assert.Single(await ValidityAsync(x.AdminA, v18.Id)), "validThrough"));
    }

    [Fact] // PEN-42-AC2: V-17 valid through 2028-03-31; a new inspection on 2028-03-01 with one component failed writes no row and no derived event; the old row stays current and shown
    public async Task PEN42_AC2_GivenFailedComponent_WhenClosed_ThenNoNewRowAndEarlierDateStays()
    {
        var (x, v17) = await SetupAsync("ac2");
        await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        Now = Chi(2028, 3, 1, 16);
        var failed = await ClosedInspectionAsync(x, v17.Id, x.South, "2028-03-01", failed: 1);
        Assert.Single(await ValidityRowsAsync(fx, x.Org, v17.Id));
        Assert.Equal("2028-03-31", R9Calc.S(Assert.Single(await ValidityAsync(x.AdminA, v17.Id)), "validThrough"));
        Assert.Equal(0L, await AuditNamingAsync(fx, x.Org, ValidityDerived, failed));
    }

    [Fact] // PEN-42-AC3: valid through 2028-03-31, leads 30/14/7/0: the job on 2028-03-01 claims d30 (due 2028-03-31) and notifies the South supervisor once; 20 minutes later nothing more (dedupe); on 2028-03-17 d14; each claim wrote assets.validity.reminded
    public async Task PEN42_AC3_GivenValidThrough_WhenJobRuns_ThenOneClaimPerThreshold()
    {
        var (x, v17) = await SetupAsync("ac3");
        var (sup, _) = await SupervisorAsync(fx, x, x.South);
        await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 1, 8));
        Assert.Equal(["d30|2028-03-31"], await ClaimsAsync(fx, x.Org, "derived_validity"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 1, 8, 20));
        Assert.Equal(["d30|2028-03-31"], await ClaimsAsync(fx, x.Org, "derived_validity"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 17, 8));
        Assert.Equal(["d14|2028-03-31", "d30|2028-03-31"], await ClaimsAsync(fx, x.Org, "derived_validity"));
        Assert.Equal(2L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, ValidityReminded));
    }

    [Fact] // PEN-42-AC3 (dedupe across Worker instances, D6): two concurrent job runs on 2028-03-01 claim d30 once and notify once
    public async Task PEN42_AC3_GivenTwoWorkers_WhenJobRunsConcurrently_ThenOneClaimOneNotice()
    {
        var (x, v17) = await SetupAsync("ac3c");
        var (sup, _) = await SupervisorAsync(fx, x, x.South);
        await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 1, 8), times: 2);
        Assert.Equal(["d30|2028-03-31"], await ClaimsAsync(fx, x.Org, "derived_validity"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
    }

    [Fact] // PEN-42-AC4: an addendum correcting performed_on to 2027-02-27 (reason "wrong date copied from the paper form") adds a current row valid through 2028-02-29 and supersedes the old one (superseded_by_id set); an UPDATE of valid_through on either row fails WW003; superseded and derived written
    public async Task PEN42_AC4_GivenAddendum_WhenPerformedDateCorrected_ThenNewRowSupersedesNeverEdits()
    {
        var (x, v17) = await SetupAsync("ac4");
        var record = await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        Now = Mar(16, 10);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, record, "performed_on", "2027-02-27", "wrong date copied from the paper form"), "addendum of the performed date");
        var rows = await ValidityRowsAsync(fx, x.Org, v17.Id);
        Assert.Equal([$"2028-03-31|superseded|{record}|true", $"2028-02-29|current|{record}|false"], rows);
        Assert.Equal("2028-02-29", R9Calc.S(Assert.Single(await ValidityAsync(x.AdminA, v17.Id)), "validThrough"));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, ValiditySuperseded, record));
        Assert.Equal(2L, await AuditNamingAsync(fx, x.Org, ValidityDerived, record));
        foreach (var state in new[] { "current", "superseded" })
        {
            var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.derived_validity SET valid_through = valid_through + 1 WHERE asset_id = @a AND state = @s", ("a", v17.Id), ("s", state)));
            Assert.True(ex is not null && ex.MessageText.Contains("WW003", StringComparison.Ordinal) || ex?.SqlState == "WW003", $"{state} row: valid_through frozen (WW003), got {ex?.SqlState} {ex?.MessageText}");
        }
    }

    [Fact] // PEN-42 D30: valid_through is derived only: no route sets it (a PUT on the validity route is not offered) and a DELETE of a row is refused 42501 (no grant)
    public async Task PEN42_GivenDerivedRow_WhenWrittenDirectly_ThenNoRouteAndNoDelete()
    {
        var (x, v17) = await SetupAsync("ro");
        await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        var put = await x.AdminA.PutAsync($"{AssetsApi}/{v17.Id}/validity", new { validThrough = "2030-12-31" });
        Assert.True((int)put.StatusCode is 404 or 405, $"no write route: {(int)put.StatusCode}");
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.derived_validity WHERE asset_id = @a", ("a", v17.Id)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"DELETE refused 42501, got {ex?.SqlState}");
        Assert.Equal("2028-03-31", R9Calc.S(Assert.Single(await ValidityAsync(x.AdminA, v17.Id)), "validThrough"));
    }

    [Fact] // PEN-42-AC6 (real-clock Run 4 world): an inspection instance sealed with a certificate expiring before the hard maximum keeps valid_through_local_date (the earlier date) and a derived row inspection_hard_max shows the same date on the asset
    public async Task PEN42_AC6_GivenInspectionSealed_WhenRead_ThenUnchangedDateAndDerivedRowOnAsset()
    {
        var c = await R3Pm.CtxAsync(fx, "r9r6-val-ins");
        var asset = await R3Pm.NewAssetAsync(c);
        var pm = await R5Ins.RegulatoryAsync(fx, c, [asset]);
        var row = (await R5Ins.InstancesOfPmAsync(fx, c.Org, pm))[0];
        var id = R5Ins.Gid(row, "id");
        var expiry = R5Ins.T.AddMonths(6);
        var file = await R5Ins.CertificateFileAsync(c.Admin, R5Ins.Gid(row, "work_order_id"));
        var sealedView = await R5Ins.PassAndSealAsync(fx, c, c.Admin, id, R5Ins.PassBody(expiry, "QA-CERT-R6", file));
        Assert.Equal(Iso(expiry), (string?)sealedView["validThroughLocalDate"]);
        var items = await ValidityAsync(c.Admin, asset);
        var derived = Assert.Single(items, i => R9Calc.S(i, "derivationCode") == "inspection_hard_max");
        Assert.Equal(Iso(expiry), R9Calc.S(derived, "validThrough"));
        Assert.Equal(id, R9Calc.G(derived, "sourceRecordId"));
    }
}
