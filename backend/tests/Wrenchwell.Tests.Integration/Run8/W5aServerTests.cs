using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run4.R6b;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 WIRING ROUND W5a, SERVER side (QA Engineer, red first; K8-100, K8-85 audit items 14 and 15, K8-89, K8-83/K8-86).
/// Every fact reaches the routes by URL, so this file compiles today and fails at runtime for the reason named on it.
/// CONTRACTS pinned here for the implementer (the Developer rules on a name difference and updates THIS header only):
///  W1. MR8-14-AC1 (document scope). GET /api/v1/documents/offline-marked AND manifest.documents list a live mark only when
///      the caller may view the site of the document's asset (work_orders.view at that site, the same site test as the
///      download scope D28); another site's document and another organization's are absent. Today both lists are
///      org-wide (OfflineDocumentMarkService.ListAsync; MobileSyncService.ManifestAsync "every LIVE offline mark").
///  W2. MOB-05-AC2 / D25 / R8-31 / OfflineSync spec 8 (permit_expired_offline). A closeout (POST /work-orders/{id}/closeout)
///      replayed on the mobile bearer path for a permit-required order whose current permit EXPIRED before the closeout's
///      occurredAt is APPLIED (never blocked, never discarded) and FLAGGED: exactly one audit event with action
///      `workorders.permit.expired_offline`, entity_type `work_order_permit`, entity_id = the permit id, new_value carrying
///      work_order_id, expires_at and occurred_at (the auditor's surface is the audit trail; no new column is needed). A
///      closeout inside the permit's validity writes no such event. Today the server has no such flag anywhere (the
///      MOB-05 resolution claim was false - audit item 15).
///  W3. PlanningMyDay (K8-89): an open non-PM order assigned to the caller, due TODAY (site-local) with NO scheduled start, is
///      in GET /scheduling/my-day. Spec 7.9 / D18 / K122 say "today's orders plus overdue"; no ruling excludes a due-today
///      order, and the code lists the same order when it is due yesterday (overdue) but drops it on its due day
///      (PlanningMyDay.cs 58-66: only past due dates or PM orders inside the lead window pass).
///  W4. MOB-06-AC3 (Download more; K8-100 ruling). GET /mobile/sync/manifest?horizonDays=N and
///      GET /mobile/sync/changes?collection=work_order&amp;horizonDays=N WIDEN the horizon above the org rule (default 7) up
///      to the rule maximum 30 when the device asks; never beyond 30 (manifest.horizonDays is min(N, 30)). Without the
///      parameter the org rule applies. Today the parameter only narrows (ScopedOrdersAsync Math.Min(asked, orgHorizon))
///      and /changes ignores it.
///  W5. MR8-11-AC5 (damaged store counted). PUT /api/v1/mobile/devices/{id} (UpdateOwnDeviceRequest, the route the device
///      report uses: mobile/src/device/report.ts) accepts `storeDamaged: true`; each such report adds one to the device's
///      damaged-store count (proposed column app.mobile_device.store_damaged_count, plus last_store_damaged_at), and the
///      admin list GET /api/v1/devices row carries `storeDamagedCount`. A report without the flag adds nothing.
/// NOT RUN against the live stack: run from a side artifacts path, never the default bin. Synthetic data only.
/// </summary>
public sealed class W5aServerTests(TestDatabase fx)
{
    private const string ExpiredOffline = "workorders.permit.expired_offline";

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec", params Guid[] sites)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"), sites.Length == 0 ? null : sites);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private async Task<Guid> MarkedDocumentAsync(WoQa.Ctx x, Guid asset, string title)
    {
        var category = await fx.CategoryAsync(x.Org);
        var created = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(x.Admin, asset, category, title, "manual.pdf", "application/pdf", R5Records.Pdf(title)));
        var doc = WoQa.Id(created);
        var mark = await x.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { });
        Assert.True(mark.IsSuccessStatusCode, $"the mark is created ({(int)mark.StatusCode})");
        return doc;
    }

    private static async Task<string> OkTextAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return text;
    }

    // ============================================================================ W1 MR8-14-AC1 document scope

    [Fact] // MR8-14-AC1 / K8-100 / audit 14: a site-1 technician's offline-marked list and manifest hold the site-1 manual (control) but NOT the site-2 manual nor organization B's
    public async Task MR814_AC1_GivenMarksOnTwoSitesAndAnotherOrg_WhenSiteLimitedTechLists_ThenOnlyOwnSiteDocument()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-w5a-docs");
        var t = await TechAsync("r8-w5a-docs", "tecd1", x0.O.Org.SiteId);
        _ = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W5a order on the site 1 asset"); // the site-1 asset is in scope both ways
        var own = await MarkedDocumentAsync(t.X, t.X.PlainAsset, "Site 1 pump manual W5a");
        var otherSite = await MarkedDocumentAsync(t.X, t.X.Site2Asset, "Site 2 compressor manual W5a");
        var b = await WoQa.SetupAsync(fx, "r8-w5a-docs-b");
        var otherOrg = await MarkedDocumentAsync(b, b.PlainAsset, "Org B pump manual W5a");

        var listed = await OkTextAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/documents/offline-marked"), "offline-marked list");
        Assert.Contains(own.ToString(), listed, StringComparison.Ordinal); // control: the detector sees an in-scope mark
        Assert.DoesNotContain(otherOrg.ToString(), listed, StringComparison.Ordinal);
        Assert.DoesNotContain(otherSite.ToString(), listed, StringComparison.Ordinal); // RED today: the list is org-wide

        var manifest = await OkTextAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest"), "manifest");
        Assert.Contains(own.ToString(), manifest, StringComparison.Ordinal);
        Assert.DoesNotContain(otherOrg.ToString(), manifest, StringComparison.Ordinal);
        Assert.DoesNotContain(otherSite.ToString(), manifest, StringComparison.Ordinal); // RED today
    }

    // ============================================================================ W2 MOB-05-AC2 permit_expired_offline

    /// <summary>An In-progress permit-required order (hard permit on its safety panel) assigned to and started by the technician with a valid permit; returns (order, permit).</summary>
    private async Task<(Guid Wo, Guid Permit)> PermitStartedAsync(Tech t, string title)
    {
        var (pt, name) = await R4bQa.PermitTemplateAsync(t.X.Admin, "Hot work permit W5a", legallyRequired: true);
        var (wo, _) = await WoQa.OrderInAsync(fx, t.X, "approved", WoQa.NewWo(t.X, title: title, type: t.X.TypeCorrective, description: "Seal leaking at drive end"));
        await WoQa.OkAsync(await R4bQa.PutSafetyItemsAsync(t.X.Admin, wo, [R4aQa.Safety("permit", name, permitTemplate: pt)]), "permit on the safety panel");
        await R3bQa.AssignOkAsync(t.X.Admin, wo, [t.U.Id], ack: true, reason: "QA set-up");
        await R4bQa.AckOkAsync(t.Web.Client, wo);
        var permit = await R4bQa.PermitAsync(t.Web.Client, wo, pt, "HW-W5A-" + Guid.NewGuid().ToString("N")[..4], DateTimeOffset.UtcNow.AddHours(6));
        await WoQa.OkAsync(await R4bQa.StartAsync(t.Web.Client, wo), "start with the valid permit (the device's cached permit was valid)");
        return (wo, permit);
    }

    private async Task<HttpResponseMessage> BearerCloseoutAsync(Tech t, Guid wo, DateTimeOffset occurredAt)
    {
        var body = await R6aQa.CloseoutBodyForAsync(t.Web.Client, wo, occurredAt: occurredAt);
        body["signature"] = new { meaning = "Completed" };
        return await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, $"/api/v1/work-orders/{wo}/closeout", body, operationId: Guid.CreateVersion7().ToString());
    }

    [Fact] // MOB-05-AC2 / D25 / R8-31 / audit 15: the permit expired while the technician worked offline; the closeout syncs, APPLIES and is FLAGGED permit_expired_offline once (control: a closeout inside validity is not flagged)
    public async Task MOB05_AC2_GivenPermitExpiredBeforeOfflineCloseout_WhenSynced_ThenAppliedAndFlaggedPermitExpiredOffline()
    {
        var t = await TechAsync("r8-w5a-permit");

        // control: permit still valid at the closeout -> applied, no flag
        var (okWo, _) = await PermitStartedAsync(t, "W5a permit valid at closeout");
        var ok = await BearerCloseoutAsync(t, okWo, DateTimeOffset.UtcNow.AddMinutes(-2));
        Assert.True(ok.IsSuccessStatusCode, $"control closeout applies ({(int)ok.StatusCode}: {await ok.Content.ReadAsStringAsync()})");
        Assert.Equal(0L, await R4bQa.AuditAsync(fx, t.X.Org, ExpiredOffline, okWo));

        // the case: the cached permit expired at now-30 min (validity times may be corrected while current, M038), closed at now-5 min offline
        var (wo, permit) = await PermitStartedAsync(t, "W5a permit expired offline");
        await fx.AsAppAsync(t.X.Org, c => Sql.ExecAsync(c,
            "UPDATE app.work_order_permit SET issued_at = now() - interval '4 hours', expires_at = now() - interval '30 minutes', row_version = row_version + 1 WHERE id = @p", ("p", permit)), commit: true);
        var res = await BearerCloseoutAsync(t, wo, DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.True(res.IsSuccessStatusCode, $"closing is never blocked by the expired permit (D25) ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        Assert.Equal("completed", await fx.DbStatusAsync(t.X.Org, wo));

        Assert.Equal(1L, await R4bQa.AuditAsync(fx, t.X.Org, ExpiredOffline, wo)); // RED today: no permit_expired_offline flag exists on the server
        var payload = await R4bQa.AuditTextAsync(fx, t.X.Org, ExpiredOffline, wo);
        Assert.Contains(permit.ToString(), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires_at", payload, StringComparison.Ordinal);
        Assert.Contains("occurred_at", payload, StringComparison.Ordinal);
    }

    // ============================================================================ W3 PlanningMyDay due today

    [Fact] // K8-89 / K8-100 / spec 7.9 "today's orders": a non-PM order assigned to me, due TODAY with no scheduled start, is in My day (control: an order scheduled today is)
    public async Task PLN07_GivenUnscheduledOrderDueToday_WhenMyDayRead_ThenListed()
    {
        var c = await R6a.CtxAsync(fx, "r8-w5a-myday");
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);

        var scheduled = await OrderAsync(c, hours: 1m, title: "Scheduled today (QA W5a)");
        await BackdateAsync(fx, scheduled, 2);
        await R6a.ScheduleOkAsync(c.Admin, scheduled, R6a.At(R6a.Today(), 10), assignee: tec.Id);

        var dueToday = WoQa.Id(await WoQa.CreateOkAsync(c.Admin,
            WoQa.NewWo(c.X, title: "Due today, not scheduled (QA W5a)", type: c.X.TypeCorrective, dueDate: R6a.Today())));
        await R6a.ApprovedAsync(c.Admin, dueToday);
        await R3bQa.AssignOkAsync(c.Admin, dueToday, [tec.Id], ack: true, reason: "QA");

        var ids = MyDayIds(await MyDayOkAsync(tec.Client, "time"));
        Assert.Contains(scheduled, ids); // control
        Assert.Contains(dueToday, ids);  // RED today: PlanningMyDay drops an unscheduled non-PM order on its due day
    }

    // ============================================================================ W4 MOB-06-AC3 Download more

    [Fact] // MOB-06-AC3 / K8-100 ruling / K8-86: horizonDays above the org rule (7) widens the manifest and /changes up to 30, never beyond (control: no parameter keeps 7)
    public async Task MOB06_AC3_GivenDownloadMore_WhenHorizonAskedAboveOrgRule_ThenWidenedUpToThirty()
    {
        var t = await TechAsync("r8-w5a-horizon");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<Guid> DueAsync(int days, string title)
        {
            var (wo, _) = await WoQa.OrderInAsync(fx, t.X, "approved", WoQa.NewWo(t.X, title: title, type: t.X.TypeCorrective, dueDate: today.AddDays(days)));
            await R3bQa.AssignOkAsync(t.X.Admin, wo, [t.U.Id], ack: true, reason: "QA set-up");
            return wo;
        }

        var in20 = await DueAsync(20, "W5a due in 20 days");
        var in40 = await DueAsync(40, "W5a due in 40 days");

        var plain = await OkTextAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest"), "manifest");
        Assert.DoesNotContain(in20.ToString(), plain, StringComparison.Ordinal); // control: the org rule (7 days) applies without the ask

        var wider = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest?horizonDays=25"));
        Assert.Equal(25, (int?)wider["horizonDays"]); // RED today: 7 (the ask only narrows)
        Assert.Contains(in20.ToString(), wider.ToJsonString(), StringComparison.Ordinal);

        var capped = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest?horizonDays=60"));
        Assert.Equal(30, (int?)capped["horizonDays"]); // never beyond the rule maximum
        Assert.Contains(in20.ToString(), capped.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(in40.ToString(), capped.ToJsonString(), StringComparison.Ordinal);

        var changes = await OkTextAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order&horizonDays=25"), "changes");
        Assert.Contains(in20.ToString(), changes, StringComparison.Ordinal); // RED today: /changes ignores horizonDays
        Assert.DoesNotContain(in40.ToString(), changes, StringComparison.Ordinal);
    }

    // ============================================================================ W5 MR8-11-AC5 damaged store counted

    [Fact] // MR8-11-AC5 / K8-100: the device report carries storeDamaged; each one is counted on the device row and shown in the admin list (a report without it adds nothing)
    public async Task MR811_AC5_GivenDamagedStoreReports_WhenAdminListsDevices_ThenCountShown()
    {
        var t = await TechAsync("r8-w5a-damaged");
        string Url() => $"/api/v1/mobile/devices/{t.S.DeviceId}";
        object Report(bool? damaged) => new { deviceName = "QA Pixel W5a", osVersion = "15", appVersion = R8.AppVersion, build = "9900", unsyncedCount = 0, storeDamaged = damaged };

        async Task<int?> ListedCountAsync()
        {
            var list = await R2.OkJsonAsync(await t.X.Admin.GetAsync("/api/v1/devices"));
            var row = (list["items"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(r => string.Equals((string?)r["id"], t.S.DeviceId.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(row);
            return (int?)row!["storeDamagedCount"];
        }

        foreach (var damaged in new bool?[] { true, true, null })
        {
            var put = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Put, Url(), Report(damaged));
            Assert.True((int)put.StatusCode < 300, $"report accepted ({(int)put.StatusCode}: {await put.Content.ReadAsStringAsync()})");
        }

        Assert.Equal(2, await ListedCountAsync()); // RED today: the report has no storeDamaged member and the row no storeDamagedCount
        Assert.Equal(2, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT store_damaged_count FROM app.mobile_device WHERE id = @d", ("d", t.S.DeviceId))));
    }
}
