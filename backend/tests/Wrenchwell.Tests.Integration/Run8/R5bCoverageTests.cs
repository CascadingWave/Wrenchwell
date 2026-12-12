using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R5b MR8-24-AC1 (QA Engineer): the cells the coverage audit found genuinely missing in the Run 8 integration
/// tests (audit table: Runs/Run8/work/mr8_24_coverage.md). Every other area/cell (auth, download, quarantine,
/// conflicts, push; sync happy and cross-tenant) is already held by a named test elsewhere in this folder.
///  - version: an explicit happy path (an app AT the organization's minimum passes the gate), a permission negative
///    (a Technician cannot draft the mobile.app_version rule, and the gate is unchanged) and a cross-tenant negative
///    (organization A's minimum never gates organization B's device).
///  - sync: an explicit permission negative on the credential kind (a fully privileged Administrator on the web
///    cookie path is not a device: reconcile and run reports answer 401 and nothing is recorded). MR8-12-AC2 (another
///    user's op answers unknown) stays the own-ops scope negative.
/// Reuses R8 (R8Support.cs) and R2.OrgAsync; synthetic data only. NOT RUN at authoring time (the test database is
/// shared with other runs): compiled only, with a side artifacts path.
/// </summary>
public sealed class R5bCoverageTests(TestDatabase fx)
{
    private const string ConfigPath = "/api/v1/mobile/config";

    // ============================================================================ version (MOB-28)

    [Fact] // MOB-28 happy path: an app exactly AT the minimum passes the gate; one patch below is the control (426)
    public async Task MOB28_Happy_GivenMinimum120_WhenAppAt120_ThenServedAndBelowIs426()
    {
        var o = await R2.OrgAsync(fx, "r8-r5b-ver-ok");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "vok");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8.SetMinVersionAsync(fx, o, R8.Platform, "1.2.0");

        var at = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "1.2.0");
        Assert.True(at.StatusCode == HttpStatusCode.OK, $"an app at the minimum is served ({(int)at.StatusCode}: {await at.Content.ReadAsStringAsync()})");
        var above = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "1.10.0");
        Assert.True(above.StatusCode == HttpStatusCode.OK, $"1.10.0 is above 1.2.0 (numeric, not text, comparison) ({(int)above.StatusCode})");

        var below = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "1.1.9");
        Assert.Equal((HttpStatusCode)426, below.StatusCode); // the detector control: the minimum really is in force
    }

    [Fact] // MOB-28 permission negative: a Technician (bearer) cannot draft the minimum-version rule; the gate is unchanged
    public async Task MOB28_Permission_GivenTechnician_WhenDraftingMinimumVersion_Then403AndGateUnchanged()
    {
        var o = await R2.OrgAsync(fx, "r8-r5b-ver-perm");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "vperm");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, "/api/v1/rules/drafts", new
        {
            name = "mobile.app_version",
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA technician probe",
            values = new[] { new { key = "min_" + R8.Platform, text = "50.0.0" } },
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);

        var drafts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM rules.rule_set WHERE name = 'mobile.app_version' AND source_citation = 'QA technician probe'"));
        Assert.Equal(0L, drafts);
        var still = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "2.0.0");
        Assert.True(still.StatusCode == HttpStatusCode.OK, $"no minimum was raised by the refused draft ({(int)still.StatusCode})");
    }

    [Fact] // MOB-28 cross-tenant negative: organization A's minimum gates A's devices only, never organization B's
    public async Task MOB28_CrossTenant_GivenOrgAMinimum9_WhenOrgBDeviceAt2_ThenBServedAndA426()
    {
        var a = await R2.OrgAsync(fx, "r8-r5b-ver-xa");
        var b = await R2.OrgAsync(fx, "r8-r5b-ver-xb");
        var ua = await R8.EnrolledUserAsync(fx, a.Org.OrgId, a.Org.Code, "vxa");
        var ub = await R8.EnrolledUserAsync(fx, b.Org.OrgId, b.Org.Code, "vxb");
        var sa = await R8.MobileSignInAsync(fx, a.Org.Code, ua);
        var sb = await R8.MobileSignInAsync(fx, b.Org.Code, ub);
        await R8.SetMinVersionAsync(fx, a, R8.Platform, "9.0.0");

        var resB = await R8.BearerAsync(fx, sb.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "2.0.0");
        Assert.True(resB.StatusCode == HttpStatusCode.OK, $"organization B is not gated by A's minimum ({(int)resB.StatusCode}: {await resB.Content.ReadAsStringAsync()})");
        Assert.DoesNotContain("9.0.0", await resB.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var resA = await R8.BearerAsync(fx, sa.AccessToken, HttpMethod.Get, ConfigPath, appVersion: "2.0.0");
        Assert.Equal((HttpStatusCode)426, resA.StatusCode); // the control: A's own device at the same version is gated
    }

    // ============================================================================ sync (MR8-12) - permission on the credential kind

    [Fact] // MR8-12 permission negative: an Administrator's web cookie session is not a device - reconcile and runs are 401, nothing recorded
    public async Task MR812_Permission_GivenAdminCookieSession_WhenReconcilingOrReportingRun_Then401AndNoRunRow()
    {
        var o = await R2.OrgAsync(fx, "r8-r5b-sync-perm");
        var admin = await fx.AdminAsync(o);
        var before = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run"));

        var reconcile = await admin.PostAsync("/api/v1/mobile/sync/reconcile", new { opIds = new[] { Guid.CreateVersion7() } });
        Assert.Equal(HttpStatusCode.Unauthorized, reconcile.StatusCode);
        var run = await admin.PostAsync("/api/v1/mobile/sync/runs",
            new { applied = 1, conflicts = 0, rejected = 0, quarantined = 0, withdrawn = 0, unsyncedAfter = 0, appVersion = R8.AppVersion, result = "completed" });
        Assert.Equal(HttpStatusCode.Unauthorized, run.StatusCode);

        var after = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run"));
        Assert.Equal(before, after);
    }
}
