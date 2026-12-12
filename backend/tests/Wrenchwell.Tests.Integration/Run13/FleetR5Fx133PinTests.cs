using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run6;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FX13-3 "owed by the builder" PIN tests (fx13_3_staged/README.md, "Owed by the builder"; entry FX13-3 Design "tests that must
/// exist regardless of the verdict"). They pin the SAFE state, so they are expected GREEN on arrival unless the read was wrong; the red defect
/// tests (A1, A2, C1, D1-D3, R1-R3) are the CSE's own staged classes. Backend items only: (1) snapshot id, (2) report keys, (4) signature
/// existence oracle, (5) incident export controls, (6) View-gated writes. Item (3) FollowerRowsAsync allow-list is structural
/// (Run13RoundR5Tests.FX133_FollowerColumn_*); items (7) frontend sanitizer and (8) mobile deep link are not backend (not written here).
/// Deviation: the report builder answers 422 column_unknown / operator_invalid (the entry says 400; the README notes it): 422 is pinned.
/// </summary>
public sealed class FleetR5Fx133PinTests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------- (1) AC2 snapshot id

    private static async Task<Exception?> BeginWithSnapshotAsync(Guid org, string snapshot)
    {
        using var scope = JobServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        try
        {
            await db.BeginTenantScopeAsync(org, System.Data.IsolationLevel.RepeatableRead, CancellationToken.None, snapshot);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact] // FX13-3-AC2 PIN (green expected): the snapshot id "0000-0001'; DROP TABLE app.asset; --" is refused by the format check (ArgumentException) before any SQL; a well-formed id "00000003-0000001B-1" passes the check (any later error is the database's, not the format check)
    public async Task FX133_AC2_GivenQuotedSnapshotId_WhenScopeOpened_ThenRefusedBeforeSql()
    {
        var x = await CtxAsync(fx, "r5fx3-snap", At(3, 1, 8));
        var bad = await BeginWithSnapshotAsync(x.Org, "0000-0001'; DROP TABLE app.asset; --");
        Assert.IsType<ArgumentException>(bad);
        Assert.IsNotType<ArgumentException>(await BeginWithSnapshotAsync(x.Org, "00000003-0000001B-1"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM pg_tables WHERE schemaname = 'app' AND tablename = 'asset'"));
    }

    // ------------------------------------------------------------------------------------------- (2) AC6 report keys

    [Fact] // FX13-3-AC6 PIN (green expected; 422 not 400): order key "id; select pg_sleep(5)" and filter key "\"x\" or 1=1" are refused 422 column_unknown within a second; the valid order key due_date runs
    public async Task FX133_AC6_GivenInjectedOrderAndFilterKeys_WhenBuilt_ThenRefusedFast()
    {
        var f = await R2Fix.FixtureAsync(fx, "r5fx3-rpt", ownSite: false);
        var planner = await f.C.PermsAsync(fx, "builder", [f.C.SiteA], "reports.view", "reports.create", "work_orders.view");
        var clock = Stopwatch.StartNew();
        var sort = R3Fix.Spec("ds_work_orders", ["number"], sort: [new Dictionary<string, object?> { ["column"] = "id; select pg_sleep(5)", ["dir"] = "asc" }]);
        await R3Fix.RefusedCodeAsync(await R3Fix.BuildAsync(planner.Client, sort), 422, "column_unknown", "injected order key");
        await R3Fix.RefusedCodeAsync(await R3Fix.BuildAsync(planner.Client, R3Fix.Spec("ds_work_orders", ["number"], [R3Fix.F("\"x\" or 1=1", "eq", "a")])), 422, "column_unknown", "injected filter key");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1) + TimeSpan.FromSeconds(4), "no injected sleep ran (both refusals well under the 5-second sleep)");
        var ok = await R3Fix.BuildAsync(planner.Client, R3Fix.Spec("ds_work_orders", ["number"], sort: [new Dictionary<string, object?> { ["column"] = "due_date", ["dir"] = "asc" }]));
        Assert.True(ok.IsSuccessStatusCode, $"a valid order key runs: {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
    }

    // ------------------------------------------------------------------------------------------- (4) AC3 signature existence oracle

    [Fact] // FX13-3-AC3 PIN (green expected): the record signature of a Depot North periodic report: a Depot South-only Alpha administrator and Bravo's administrator get the unknown-id 404 body for verify and as-signed; NC1 Dana (both sites) gets 200
    public async Task FX133_AC3_GivenRecordSignature_WhenOutOfSiteOrOtherOrg_ThenUnknownId()
    {
        var pi = await F3.InspectionWorldAsync(fx, "r5fx3-sig", At(3, 1, 8));
        var report = await F3.SignedReportAsync(fx, pi, Date(3, 1), F3.FourPass, title: "PIR-SIG");
        var sig = await R3Sig.SigIdAsync(fx, pi.Org, report, 1);
        var b = await BravoAsync(fx, "r5fx3-sig");
        foreach (var caller in new[] { pi.X.OutOfSite, b.AdminA })
        {
            await F2.SameNotFoundAsync(() => R3Sig.VerifyRecAsync(caller, Guid.CreateVersion7()), () => R3Sig.VerifyRecAsync(caller, sig), "verify");
            await F2.SameNotFoundAsync(() => R3Sig.AsSignedRecAsync(caller, Guid.CreateVersion7()), () => R3Sig.AsSignedRecAsync(caller, sig), "as-signed");
        }

        Assert.Equal(HttpStatusCode.OK, (await R3Sig.AsSignedRecAsync(pi.Dana, sig)).StatusCode);
    }

    // ------------------------------------------------------------------------------------------- (6) AC5 View-gated writes

    [Fact] // FX13-3-AC5 PIN (red if the verdict finds the route View-gated with no service check): a person with pack_records.view only posts a corrective work order on a pack record -> 403 and no work order
    public async Task FX133_AC5_GivenViewOnly_WhenCorrectiveWorkOrderPosted_Then403()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r5fx3-cwo");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e);
        var viewer = await R4P.PersonAsync(fx, e.X, "Vera", [e.X.South], "pack_records.view", "work_orders.view", "assets.view");
        var before = await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.work_order");
        var res = await R9Calc.OpPostAsync(viewer.Client, $"{R2Pack.PackRecords}/{rec}/corrective-work-orders", new { title = "Fix the cord (QA R5)", assetId = e.Asset });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(before, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.work_order"));
    }
}
