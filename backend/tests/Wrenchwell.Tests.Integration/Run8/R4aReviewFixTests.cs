using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a REVIEW FIX round (review code_review_f681729.json, verification verify_f681729.md, rulings K8-61). RED FIRST
/// against f681729: each test names the K8-61 item it pins and fails today for the reviewed reason.
/// Routes are the R4a contract (<see cref="R8Push"/>) plus the existing GET /api/v1/mobile/preuse (K8-58) and
/// POST /api/v1/mobile/auth/sign-out.
/// NOT tested (no honest observation point): K8-61 (10)+S7 "the org push setting is read once per NotifyAsync / per batch" -
/// the reads are static PushState/OrgEnvironment helpers over AppDbContext and the fixture container is already built, so a
/// counting decorator cannot be inserted without changing production composition. K8-61 (5) "a transient READ failure" is
/// exercised through the honest fault available: a cancellation (S1, worker stop) while the job is blocked reading the
/// notification (a superuser holds a lock on app.notification); no read can be made to throw without a fault hook.
/// (2) and (9) are NO CHANGE rulings: nothing to pin.
/// </summary>
public sealed class R4aReviewFixTests(TestDatabase fx)
{
    // ============================================================================ K8-61 (1)

    [Fact] // K8-61 (1): a second pending draft for the same device-settings rule set is refused 409 and creates no draft; after approval a new change is accepted again
    public async Task K861_1_GivenPendingSettingsDraft_WhenSecondSaved_Then409AndNoDraft()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-drafts");
        var ada = await fx.AdminAsync(o);
        var drafts = () => fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM rules.rule_set WHERE name = 'mobile.sync' AND org_id IS NOT NULL AND status = 'draft'"));
        var first = await R2.OkJsonAsync(await ada.PutAsync(R8Push.DeviceSettings, new { horizonDays = 14 }));
        Assert.Equal(1L, await drafts());

        var second = await ada.PutAsync(R8Push.DeviceSettings, new { storageLimitMb = 1000 });
        Assert.True(second.StatusCode == HttpStatusCode.Conflict, $"second pending draft refused ({(int)second.StatusCode}: {await second.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await drafts());
        // a different administrator is refused too: the rule is per rule set, not per person
        Assert.Equal(HttpStatusCode.Conflict, (await (await fx.Admin2Async(o)).PutAsync(R8Push.DeviceSettings, new { horizonDays = 21 })).StatusCode);

        // control: once the waiting draft is approved, the next change is accepted (the 409 is the pending rule, not a dead route)
        var ok = await (await fx.Admin2Async(o)).PostAsync($"/api/v1/rules/versions/{(string)first["versionId"]!}/approve", new { reason = "QA approve" });
        Assert.True((int)ok.StatusCode < 300, $"approve ({(int)ok.StatusCode})");
        Assert.Equal(HttpStatusCode.OK, (await ada.PutAsync(R8Push.DeviceSettings, new { storageLimitMb = 1000 })).StatusCode);
    }

    // ============================================================================ K8-61 (3) + S6

    [Fact] // K8-61 (3): "wipe now" (finalSync false) ends the device's sessions at the request - the bearer is refused at once and the refresh token is dead
    public async Task K861_3_GivenWipeNow_WhenRequested_ThenBearerAndRefreshDeadImmediately()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rw1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode); // control
        Assert.Equal(HttpStatusCode.OK, (await (await fx.AdminAsync(o)).PostAsync($"/api/v1/devices/{s.DeviceId}/wipe", new { finalSync = false, reason = "Stolen phone" })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.session WHERE mobile_device_id = @d AND ended_at IS NULL", ("d", s.DeviceId))));
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_refresh_token WHERE device_id = @d AND revoked_at IS NULL", ("d", s.DeviceId))));
        // the device still learns of the wipe through the secret poll (the wipe is not lost)
        Assert.Equal("wipe_requested", (string?)(await R2.OkJsonAsync(await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret)))["status"]);
    }

    [Fact] // K8-61 (3): a final-sync wipe keeps the bearer only inside requested_at + the sync window (120 s); after the window it is refused
    public async Task K861_3_GivenFinalSyncWipe_WhenWindowPasses_ThenBearerRefused()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rw2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.Equal(HttpStatusCode.OK, (await (await fx.AdminAsync(o)).PostAsync($"/api/v1/devices/{s.DeviceId}/wipe", new { finalSync = true, reason = "Leaver" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode); // inside the window

        // the window passes (the test stands in for the clock: requested 10 minutes ago, house row_version idiom)
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.mobile_device SET wipe_requested_at = now() - interval '10 minutes', row_version = row_version + 1 WHERE id = @d", ("d", s.DeviceId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
    }

    [Theory] // K8-61 (3)+S6: revoke on a wipe_requested or wipe_acknowledged device answers 2xx, cuts bearer, refresh and push registrations, and KEEPS the wipe status
    [InlineData("wipe_requested")]
    [InlineData("wipe_acknowledged")]
    public async Task K861_3_S6_GivenWipeInProgress_WhenRevoked_ThenCredentialsCutAndWipeStatusKept(string state)
    {
        var o = await R2.OrgAsync(fx, "r8-rf-wipe-revoke");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rv-" + state[5..8]);
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8Push.RegisterAsync(fx, s, R8Push.Token());
        var admin = await fx.AdminAsync(o);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/devices/{s.DeviceId}/wipe", new { finalSync = true, reason = "Lost on site" })).StatusCode);
        if (state == "wipe_acknowledged") Assert.True((int)(await R8Push.StatusReportAsync(fx, s.DeviceId, s.DeviceSecret, "wipe_acknowledged", 2)).StatusCode < 300);

        var revoke = await admin.PostAsync($"/api/v1/devices/{s.DeviceId}/revoke", new { reason = "Cut it off now" });
        Assert.True((int)revoke.StatusCode < 300, $"revoke during a wipe is allowed ({(int)revoke.StatusCode}: {await revoke.Content.ReadAsStringAsync()})");
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.session WHERE mobile_device_id = @d AND ended_at IS NULL", ("d", s.DeviceId))));
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE device_id = @d AND {R8Push.Db.InvalidColumn} IS NULL", ("d", s.DeviceId))));
        Assert.Equal(state, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.mobile_device WHERE id = @d", ("d", s.DeviceId))));
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.revoked", s.DeviceId));
    }

    // ============================================================================ K8-61 (4)

    [Fact] // K8-61 (4): scheduling.view at site A + checklists.execute only at site B - the WEB list shows A's check and NOT B's; /mobile/preuse shows both
    public async Task K861_4_GivenSplitSiteGrants_WhenListed_ThenWebIsViewSitesOnlyAndMobileIsTheUnion()
    {
        var c = await Run4.R3Pm.CtxAsync(fx, "r8-rf-preuse");
        await Run4.R5Ins.AllDaysWorkingAsync(c.Admin, c.Site);
        await Run4.R5Ins.AllDaysWorkingAsync(c.Admin, c.Site2);
        var checklist = await Run4.R5Ins.PreuseChecklistAsync(c);
        var assetA = await Run4.R3Pm.NewAssetAsync(c);
        var assetB = await Run4.R3Pm.NewAssetAsync(c, c.X.S.Site2Room);
        await Run4.R5Ins.PreusePmAsync(c, assetA, checklist);
        await Run4.R5Ins.PreusePmAsync(c, assetB, checklist, c.Site2);
        await Run4.R3Pm.SweepAsync(c.Org);
        var all = await Run4.R5Ins.PreuseListOkAsync(c.Admin); // control: both checks exist
        Assert.Contains(all, x => (string?)x["assetId"] == assetA.ToString());
        Assert.Contains(all, x => (string?)x["assetId"] == assetB.ToString());

        var view = await RoleAsync(c.Admin, "QA pre-use viewer", "scheduling.view");
        var exec = await RoleAsync(c.Admin, "QA pre-use doer", "checklists.execute");
        var (userId, web, mobile) = await SplitUserAsync(c.X.O, view, c.Site, exec, c.Site2);
        Assert.NotEqual(Guid.Empty, userId);

        var webRes = await web.GetAsync("/api/v1/scheduling/inspections/preuse");
        var webText = await webRes.Content.ReadAsStringAsync();
        Assert.True(webRes.StatusCode == HttpStatusCode.OK, $"web list ({(int)webRes.StatusCode}: {webText})");
        Assert.Contains(assetA.ToString(), webText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(assetB.ToString(), webText, StringComparison.OrdinalIgnoreCase);

        var mobRes = await R8.BearerAsync(fx, mobile.AccessToken, HttpMethod.Get, "/api/v1/mobile/preuse");
        var mobText = await mobRes.Content.ReadAsStringAsync();
        Assert.True(mobRes.StatusCode == HttpStatusCode.OK, $"mobile list ({(int)mobRes.StatusCode}: {mobText})");
        Assert.Contains(assetA.ToString(), mobText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(assetB.ToString(), mobText, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<Guid> RoleAsync(ApiClient admin, string name, string permission)
    {
        var res = await admin.PostAsync("/api/v1/roles", new { name = $"{name} {Guid.NewGuid():N}"[..30], description = "QA split grant", sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { permission }, rowVersion = (int?)null });
        return Guid.Parse((string)(await R2.OkJsonAsync(res))["id"]!);
    }

    /// <summary>A person holding role A at site A and role B at site B only, with a web session and a mobile bearer session.</summary>
    private async Task<(Guid Id, ApiClient Web, R8.MobileSession Mobile)> SplitUserAsync(ApprovalOrg o, Guid roleA, Guid siteA, Guid roleB, Guid siteB)
    {
        var email = $"split-{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Sam Split", email, roleA, [siteA]);
        var admin = await fx.AdminAsync(o);
        var assign = await admin.PostAsync($"/api/v1/users/{id}/role-assignments", new { roleId = roleB, allSites = false, siteIds = new[] { siteB }, reason = "QA split grant" });
        Assert.True((int)assign.StatusCode < 300, $"second role at site B ({(int)assign.StatusCode}: {await assign.Content.ReadAsStringAsync()})");

        // enrol the authenticator through the web flow (the R8.EnrolledUserAsync steps, for a custom role)
        var web = new ApiClient(fx.Api);
        var res = await web.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password });
        var body = await ApiClient.JsonAsync(res);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await ApiClient.JsonAsync(await web.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, step) })).StatusCode);
        // a TOTP step is accepted once: wait for the next step before the mobile sign-in uses one
        while (Totp.StepAt(DateTimeOffset.UtcNow) == step) await Task.Delay(TimeSpan.FromSeconds(1));
        var user = new R8.MobileUser(id, email, secret, web);
        return (id, web, await R8.MobileSignInAsync(fx, o.Org.Code, user));
    }

    // ============================================================================ K8-61 (5) + S1 + S2

    [Fact] // K8-61 (5)+S1: the job is stopped (cancelled) while it waits to read the notice, before any provider call - the row stays PENDING (not stranded 'sending') and the next run sends it once
    public async Task K861_5_S1_GivenStopBeforeProviderCall_WhenNextRun_ThenRowPendingThenSentOnce()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-stop");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "rs1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_emergency", u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)); // detector

        await using (var locker = await fx.OpenAsync(DbRole.Super))
        {
            await using var hold = await locker.BeginTransactionAsync();
            await Sql.ExecAsync(locker, "LOCK TABLE app.notification IN ACCESS EXCLUSIVE MODE"); // every read of the notice now waits
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)); // the worker is stopped while it waits
            try
            {
                await RunPushJobAsync(o.Org.OrgId, cts.Token);
            }
            catch (Exception)
            {
                // a cancelled run may surface its cancellation; what matters is the row state below
            }

            await hold.RollbackAsync();
        }

        var row = (await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)).Single();
        Assert.True(row.StartsWith("pending|", StringComparison.Ordinal) || row.StartsWith("retrying|", StringComparison.Ordinal), $"the row is due again, not stranded: {row}");
        Assert.Empty(R8Push.SentFor(fx, n));

        await R8Push.MakePushDueAsync(fx, o.Org.OrgId);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, n));
    }

    [Fact] // K8-61 (5)+S2: a row left 'sending' past its lease becomes DEAD "outcome unknown", gets a failed push log entry and the delivery_dead admin alert - and is never sent again
    public async Task K861_5_S2_GivenSendingPastLease_WhenJobRuns_ThenDeadOutcomeUnknownAlertedNoResend()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-dead");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "rd1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_assigned", u.Id);
        var outbox = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.outbox_message WHERE notification_id = @n AND channel = 'push'", ("n", n)));
        Assert.NotEqual(Guid.Empty, outbox);
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.outbox_message SET status = 'sending', locked_by = 'qa-stopped-worker', locked_until = now() - interval '10 minutes', attempts = 1, row_version = row_version + 1 WHERE id = @m",
            ("m", outbox));

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        var state = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT status, coalesce(last_error, '') FROM app.outbox_message WHERE id = @m", ("m", outbox)));
        Assert.StartsWith("dead|", state.Single(), StringComparison.Ordinal);
        Assert.Contains("outcome unknown", state.Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("failed|push", await R8Push.LogRowsAsync(fx, o.Org.OrgId, n));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification a JOIN platform.notification_type t ON t.id = a.notification_type_id
            WHERE t.code = 'delivery_dead' AND a.subject_record_id = @m AND a.recipient_user_id = @admin
            """, ("m", outbox), ("admin", o.Org.AdminId))));
        Assert.Empty(R8Push.SentFor(fx, n));

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId); // a later run neither sends nor alerts again
        Assert.Empty(R8Push.SentFor(fx, n));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification a JOIN platform.notification_type t ON t.id = a.notification_type_id
            WHERE t.code = 'delivery_dead' AND a.subject_record_id = @m AND a.recipient_user_id = @admin
            """, ("m", outbox), ("admin", o.Org.AdminId))));
    }

    private Task RunPushJobAsync(Guid org, CancellationToken ct) =>
        fx.RunAsync(org, async sp =>
        {
            var type = R8Push.FindType("PushDispatchJob")!;
            var job = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.GetServiceOrCreateInstance(sp, type);
            var run = type.GetMethods().First(m => m.Name == "RunAsync" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(CancellationToken));
            await (Task)run.Invoke(job, [ct])!;
            return true;
        });

    // ============================================================================ K8-61 (6) + S5

    [Fact] // K8-61 (6)+S5: push=true on a type outside the five WOM-33-R8 types is refused 422; nothing is saved
    public async Task K861_6_S5_GivenPushOnOtherType_WhenSaved_Then422()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-pref-types");
        await R8Push.EnablePushAsync(fx, o);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rt1");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        var res = await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new[] { new { typeCode = "transfer_requested", inApp = true, email = true, push = true } },
            quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.notification_preference p JOIN platform.notification_type t ON t.id = p.notification_type_id
            WHERE p.user_id = @u AND t.code = 'transfer_requested' AND 'push' = ANY(p.channels)
            """, ("u", u.Id))));
        // control: a WOM-33-R8 type takes push
        prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        Assert.Equal(HttpStatusCode.OK, (await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new[] { new { typeCode = "work_order_status_changed", inApp = true, email = true, push = true } },
            quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        })).StatusCode);
    }

    [Fact] // K8-61 (6)+S5 (D17): a stored push preference on another type queues NO push row; a purchasing notice carrying "number" never yields a push number; a work order notice in wo_number mode still does
    public async Task K861_6_GivenOtherTypesAndNonWorkOrderSubjects_WhenNotified_ThenNoPushOrNoNumber()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-types");
        await R8Push.EnablePushAsync(fx, o, payloadMode: "wo_number");
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "rn1");
        // a stored preference (written before the rule, or by hand) says push on two outside types
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        await R2.OkJsonAsync(await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new[]
            {
                new { typeCode = "transfer_requested", inApp = true, email = true, push = false },
                new { typeCode = "purchasing.requisition_submitted", inApp = true, email = true, push = false },
            },
            quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        }));
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.notification_preference p SET channels = ARRAY['in_app','email','push'], row_version = p.row_version + 1 /* Developer fix: qualified (the join made it ambiguous) */
            FROM platform.notification_type t
            WHERE t.id = p.notification_type_id AND p.user_id = @u AND t.code IN ('transfer_requested', 'purchasing.requisition_submitted')
            """, ("u", u.Id));

        var transfer = (await fx.NotifyAsync(o.Org.OrgId, "transfer_requested", [u.Id], new() { ["asset"] = "AST-1", ["from"] = "A", ["to"] = "B" })).Recipients[0].NotificationId;
        Assert.Empty(await R8Push.PushRowsAsync(fx, o.Org.OrgId, transfer));

        var req = (await fx.NotifyAsync(o.Org.OrgId, "purchasing.requisition_submitted", [u.Id], new() { ["number"] = "REQ-2026-0042", ["title"] = "Gaskets" },
            "purchase_requisition", Guid.CreateVersion7())).Recipients[0].NotificationId;
        Assert.Empty(await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT id FROM app.outbox_message WHERE notification_id = @n AND channel = 'push' AND push_number IS NOT NULL", ("n", req))));
        await R8Push.MakePushDueAsync(fx, o.Org.OrgId);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.All(R8Push.SentFor(fx, req), m => Assert.DoesNotContain("REQ-2026-0042", m.ToJsonString(), StringComparison.Ordinal));

        // a WOM-33-R8 type whose SUBJECT is not a work order: no number either (push_number only for a work order subject)
        var odd = (await fx.NotifyAsync(o.Org.OrgId, "work_order_assigned", [u.Id], R8Push.Ac2Data("REQ-2026-0099"), "purchase_requisition", Guid.CreateVersion7()))
            .Recipients[0].NotificationId;
        Assert.Empty(await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT id FROM app.outbox_message WHERE notification_id = @n AND channel = 'push' AND push_number IS NOT NULL", ("n", odd))));

        // control: a work order notice in wo_number mode still carries its number
        var wo = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_assigned", u.Id);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Equal("WO-2026-001482", (string?)R8Push.Payload(R8Push.SentFor(fx, wo).Single())["number"]);
    }

    // ============================================================================ K8-61 (7) + S3 + S4

    private Task<long> LiveRegistrationsAsync(Guid org, Guid device, Guid? user = null) =>
        fx.AsAppAsync(org, c => user is { } u
            ? Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE device_id = @d AND user_id = @u AND {R8Push.Db.InvalidColumn} IS NULL", ("d", device), ("u", u))
            : Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE device_id = @d AND {R8Push.Db.InvalidColumn} IS NULL", ("d", device)));

    [Fact] // K8-61 (7): the user's mobile sign-out invalidates their push registration on THAT device; their registration on another device stays live
    public async Task K861_7_GivenSignOut_WhenSignedOut_ThenThatDevicesRegistrationInvalidated()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-out");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ro1");
        var s1 = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var s2 = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8Push.RegisterAsync(fx, s1, R8Push.Token());
        await R8Push.RegisterAsync(fx, s2, R8Push.Token());

        var res = await R8.BearerAsync(fx, s1.AccessToken, HttpMethod.Post, "/api/v1/mobile/auth/sign-out", new { refreshToken = s1.RefreshToken });
        Assert.True((int)res.StatusCode < 300, $"sign-out ({(int)res.StatusCode})");
        Assert.Equal(0L, await LiveRegistrationsAsync(o.Org.OrgId, s1.DeviceId));
        Assert.Equal(1L, await LiveRegistrationsAsync(o.Org.OrgId, s2.DeviceId));
    }

    [Fact] // K8-61 (7)+S3: refresh-token reuse (family revoked) invalidates the device's push registration
    public async Task K861_7_S3_GivenRefreshReuse_WhenFamilyRevoked_ThenRegistrationInvalidated()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-reuse");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rr1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8Push.RegisterAsync(fx, s, R8Push.Token());
        Assert.Equal(HttpStatusCode.OK, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode); // rotation
        await R8.AgeRotationAsync(fx, 12);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode); // reuse beyond the grace
        Assert.Equal(0L, await LiveRegistrationsAsync(o.Org.OrgId, s.DeviceId));
    }

    [Fact] // K8-61 (7)+S4: a DIFFERENT user's session on the same (workstation) device invalidates the previous user's registration there; the new user's own registrations stay live
    public async Task K861_7_S4_GivenBadgeSwitchOnWorkstation_WhenNextUserSignsIn_ThenPreviousUsersRegistrationInvalidated()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-push-switch");
        await R8Push.EnablePushAsync(fx, o);
        var admin = await fx.AdminAsync(o);
        var a = await fx.OperatorAsync(o.Org.OrgId, "Ann Operator", $"ann@{o.Org.Code}.test");
        var b = await fx.OperatorAsync(o.Org.OrgId, "Ben Operator", $"ben@{o.Org.Code}.test");
        var codeA = await R5Labels.IssueBadgeAsync(admin, a, "2580");
        var codeB = await R5Labels.IssueBadgeAsync(admin, b, "1470");
        var station = Guid.CreateVersion7();
        var http = R8.Raw(fx);

        static async Task<JsonObject> TokensAsync(HttpResponseMessage res)
        {
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"badge sign-in ({(int)res.StatusCode}: {text})");
            return (JsonNode.Parse(text)!["tokens"] as JsonObject)!;
        }

        // Ben's own phone first (a registration that must survive the switch)
        var benPhone = await TokensAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, codeB, "1470"));
        var benPhoneDevice = Guid.Parse((string)benPhone["deviceId"]!);
        await R8Push.RegisterAsync(fx, new R8.MobileSession((string)benPhone["accessToken"]!, (string)benPhone["refreshToken"]!, benPhoneDevice, null, Guid.Empty, benPhone), R8Push.Token());

        // Ann on the shared station, which the administrator flags as a workstation (DR-7)
        var ann = await TokensAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, codeA, "2580", station));
        var stationDevice = Guid.Parse((string)ann["deviceId"]!);
        Assert.True((int)(await admin.PutAsync($"/api/v1/devices/{stationDevice}/mode", new { mode = "workstation" })).StatusCode < 300);
        await R8Push.RegisterAsync(fx, new R8.MobileSession((string)ann["accessToken"]!, (string)ann["refreshToken"]!, stationDevice, null, station, ann), R8Push.Token());
        Assert.Equal(1L, await LiveRegistrationsAsync(o.Org.OrgId, stationDevice, a)); // detector

        // Ben signs in on the station: Ann's registration there dies at once (before Ben registers anything)
        await TokensAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, codeB, "1470", station));
        Assert.Equal(0L, await LiveRegistrationsAsync(o.Org.OrgId, stationDevice, a));
        Assert.Equal(1L, await LiveRegistrationsAsync(o.Org.OrgId, benPhoneDevice, b)); // the new user's own registration elsewhere stays live
    }

    // ============================================================================ K8-61 (8)

    [Fact] // K8-61 (8): push=true is refused 422 while the organization has push disabled; once enabled the same save succeeds
    public async Task K861_8_GivenOrgPushDisabled_WhenPushPreferenceSaved_Then422ThenOkOnceEnabled()
    {
        var o = await R2.OrgAsync(fx, "r8-rf-pref-off");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rp1");
        async Task<HttpResponseMessage> SaveAsync()
        {
            var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
            return await u.Web.PutAsync("/api/v1/notifications/preferences", new
            {
                types = new[] { new { typeCode = "work_order_assigned", inApp = false, email = false, push = true } },
                quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
            });
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SaveAsync()).StatusCode);
        await R8Push.EnablePushAsync(fx, o);
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync()).StatusCode);
    }
}
