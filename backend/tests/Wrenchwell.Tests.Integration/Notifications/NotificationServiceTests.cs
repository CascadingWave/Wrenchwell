using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Notifications;

/// <summary>PLT-27 notification service: inbox scope, quiet hours, escalation, template safety, push and SMS absent, isolation.</summary>
public sealed class NotificationServiceTests(TestDatabase fx)
{
    private static int Count(JsonObject page) => ((JsonArray)page["items"]!).Count;

    private static IEnumerable<JsonObject> Items(JsonObject page) => ((JsonArray)page["items"]!).Select(i => (JsonObject)i!);

    [Fact] // PLT-27 AC1: only A1's notifications appear for A1; opening the subject record applies A1's normal permissions
    public async Task PLT27_AC1_GivenNotificationsForTwoUsers_WhenEachOpensInbox_ThenOnlyOwnAppear()
    {
        var o = await R2.OrgAsync(fx, "ntf-inbox");
        await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.AdminId], new() { ["asset"] = "AST-ADMIN-1", ["from"] = "A", ["to"] = "B" });
        var techN = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-TECH-1", ["from"] = "A", ["to"] = "B" },
            "app_user", o.Org.AdminId);

        var admin = await fx.AdminAsync(o);
        var tech = await fx.TechAsync(o);
        var adminInbox = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/notifications"));
        var techInbox = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications"));
        Assert.Contains(Items(adminInbox), i => ((string)i["subject"]!).Contains("AST-ADMIN-1", StringComparison.Ordinal));
        Assert.DoesNotContain(Items(adminInbox), i => ((string)i["subject"]!).Contains("AST-TECH-1", StringComparison.Ordinal));
        Assert.Contains(Items(techInbox), i => ((string)i["subject"]!).Contains("AST-TECH-1", StringComparison.Ordinal));
        Assert.DoesNotContain(Items(techInbox), i => ((string)i["subject"]!).Contains("AST-ADMIN-1", StringComparison.Ordinal));
        Assert.True((int)techInbox["unread"]! >= 1);

        // another user's notification id is not found (no existence leak), for read, mark-read and acknowledge
        var techId = techN.Recipients[0].NotificationId;
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.GetAsync($"/api/v1/notifications/{techId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.PostAsync($"/api/v1/notifications/{techId}/read", null));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.PostAsync($"/api/v1/notifications/{techId}/acknowledge", null));
        // control: the recipient can open it; the subject record is a link only - the technician's own permissions still apply
        var mine = await R2.OkJsonAsync(await tech.GetAsync($"/api/v1/notifications/{techId}"));
        Assert.Equal("app_user", (string?)mine["subjectRecordType"]);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync($"/api/v1/users/{(string)mine["subjectRecordId"]!}"));
        var read = await R2.OkJsonAsync(await tech.PostAsync($"/api/v1/notifications/{techId}/read", null));
        Assert.NotNull(read["readAt"]);

        // unauthenticated (negative): 401
        var anon = new ApiClient(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/notifications"));
    }

    [Fact] // PLT-27 AC2: during quiet hours a normal notification is deferred; an emergency is delivered, pinned and cannot be switched off
    public async Task PLT27_AC2_GivenQuietHours_WhenNormalAndEmergencyDispatched_ThenNormalDeferredEmergencyPinned()
    {
        var o = await R2.OrgAsync(fx, "ntf-quiet");
        var tech = await fx.TechAsync(o);
        var prefs = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications/preferences"));
        var zone = (string)prefs["timeZone"]!;
        var now = await fx.LocalTimeAsync(zone);
        var save = new
        {
            types = new[] { new { typeCode = "audit_chain_break", inApp = false, email = false }, new { typeCode = "transfer_requested", inApp = true, email = true } },
            quietStart = now.AddHours(-1).ToString("HH:mm"), quietEnd = now.AddHours(1).ToString("HH:mm"), quietDays = Array.Empty<int>(), digest = "none",
            version = (int)prefs["version"]!,
        };
        var saved = await R2.OkJsonAsync(await tech.PutAsync("/api/v1/notifications/preferences", save));
        var emergencyRow = ((JsonArray)saved["types"]!).Select(t => (JsonObject)t!).Single(t => (string?)t["typeCode"] == "audit_chain_break");
        Assert.True((bool)emergencyRow["emergency"]!);
        Assert.True((bool)emergencyRow["inApp"]!); // switching an emergency type off had no effect

        var normal = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-QUIET", ["from"] = "A", ["to"] = "B" });
        var emergency = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.AuditChainBreak, [o.Org.TechId], new() { ["detail"] = "QA emergency." });
        Assert.True(normal.Recipients[0].InAppDeferred);
        Assert.False(emergency.Recipients[0].InAppDeferred);

        var inbox = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications"));
        var first = Items(inbox).First();
        Assert.Equal(emergency.Recipients[0].NotificationId.ToString(), (string?)first["id"]); // pinned at the top
        Assert.True((bool)first["emergency"]!);
        Assert.True((bool)first["requiresAcknowledgement"]!);
        Assert.DoesNotContain(Items(inbox), i => (string?)i["id"] == normal.Recipients[0].NotificationId.ToString());
        var deferred = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT outcome, channel FROM app.delivery_log_entry WHERE notification_id = @n ORDER BY channel", ("n", normal.Recipients[0].NotificationId)));
        Assert.Contains("deferred|in_app", deferred);

        // quiet hours end: the deferred in-app notification is delivered and appears
        await fx.MakeOutboxDueAsync(o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId);
        inbox = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications"));
        Assert.Contains(Items(inbox), i => (string?)i["id"] == normal.Recipients[0].NotificationId.ToString());

        // boundary: start without end is refused
        prefs = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications/preferences"));
        var bad = await tech.PutAsync("/api/v1/notifications/preferences", new { types = Array.Empty<object>(), quietStart = "22:00", quietEnd = (string?)null, version = (int)prefs["version"]! });
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, bad);
        // stale version: conflict
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await tech.PutAsync("/api/v1/notifications/preferences", save));
    }

    [Fact] // PLT-27 AC3: escalation to the named user up to the limit, logged; never reveals the record without permission; Acknowledge stops it
    public async Task PLT27_AC3_GivenEscalationRule_WhenNotAcknowledged_ThenEscalatesUpToLimitAndAcknowledgeStops()
    {
        var o = await R2.OrgAsync(fx, "ntf-escalate");
        var admin = await fx.AdminAsync(o);
        // rule 1: transfer_requested escalates to Bea (an administrator, can see users) after 1 minute, twice at most
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/notifications/escalation-rules",
            new { typeCode = "transfer_requested", waitMinutes = 1, targetKind = "user", targetId = o.Admin2Id, repeatLimit = 2 }));
        // rule 2: warranty_expiring escalates to the technician, who cannot see user records
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/notifications/escalation-rules",
            new { typeCode = "warranty_expiring", waitMinutes = 1, targetKind = "user", targetId = o.Org.TechId, repeatLimit = 1 }));
        // negative: invalid rule (no wait, unknown target)
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.PostAsync("/api/v1/notifications/escalation-rules",
            new { typeCode = "transfer_requested", waitMinutes = 0, targetKind = "user", targetId = Guid.NewGuid(), repeatLimit = 1 }));

        var root = (await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.AdminId], new() { ["asset"] = "AST-ESC", ["from"] = "A", ["to"] = "B" },
            "app_user", o.Org.TechId)).Recipients[0].NotificationId;
        var hidden = (await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.WarrantyExpiring, [o.Admin2Id], new() { ["asset"] = "SECRET-ASSET-NAME", ["date"] = "2026-12-01" },
            "app_user", o.Admin2Id)).Recipients[0].NotificationId;
        var acked = (await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-ACK", ["from"] = "A", ["to"] = "B" }))
            .Recipients[0].NotificationId;
        var tech = await fx.TechAsync(o);
        var ack = await R2.OkJsonAsync(await tech.PostAsync($"/api/v1/notifications/{acked}/acknowledge", null));
        Assert.NotNull(ack["acknowledgedAt"]);
        Assert.Equal("Theo Tech", (string?)ack["acknowledgedByName"]);

        // three wait periods pass
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.notification SET created_at = created_at - interval '3 minutes' WHERE org_id = @o AND id = ANY(@ids)",
            ("o", o.Org.OrgId), ("ids", new[] { root, hidden, acked }));
        var run = () => fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<EscalationService>().RunAsync());
        Assert.Equal(2, await run()); // level 1 to Bea (root) and level 1 to Theo (hidden)
        Assert.Equal(1, await run()); // level 2 to Bea
        Assert.Equal(0, await run()); // repeat limits reached

        var copies = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT recipient_user_id, subject_record_id IS NOT NULL, subject, dedupe_key FROM app.notification WHERE dedupe_key LIKE 'esc:%' ORDER BY created_at"));
        Assert.Equal(3, copies.Count);
        Assert.Equal(2, copies.Count(c => c.StartsWith($"{o.Admin2Id}|True|Escalation", StringComparison.Ordinal)));
        var techCopy = Assert.Single(copies, c => c.StartsWith($"{o.Org.TechId}|", StringComparison.Ordinal));
        Assert.StartsWith($"{o.Org.TechId}|False|Escalation 1: a Warranty expiring notification was not acknowledged", techCopy, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-ASSET-NAME", techCopy, StringComparison.Ordinal);
        Assert.DoesNotContain(copies, c => c.Contains($"esc:{acked:N}", StringComparison.Ordinal)); // acknowledged: never escalated

        var logged = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'notification.escalated'"));
        Assert.Equal(3, logged);
        var ackLogged = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'notification.acknowledged' AND entity_id = @n AND actor_id = @a", ("n", acked), ("a", o.Org.TechId)));
        Assert.Equal(1, ackLogged);
    }

    [Fact] // PLT-27 AC5: no mail server - in-app still works and the delivery screen says mail is not configured; no network call
    public async Task PLT27_AC5_GivenNoMailServer_WhenEmailNotificationSent_ThenInAppWorksAndLogSaysNotConfigured()
    {
        var o = await R2.OrgAsync(fx, "ntf-nomail");
        var r = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-NOMAIL", ["from"] = "A", ["to"] = "B" });
        Assert.Equal("not_configured", r.Recipients[0].EmailOutcome);
        var tech = await fx.TechAsync(o);
        var inbox = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications"));
        Assert.Contains(Items(inbox), i => ((string)i["subject"]!).Contains("AST-NOMAIL", StringComparison.Ordinal));
        var outbox = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'",
            ("n", r.Recipients[0].NotificationId)));
        Assert.Equal(0, outbox);
        var admin = await fx.AdminAsync(o);
        var log = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/notifications/delivery?channel=email"));
        Assert.False((bool)log["mailConfigured"]!);
        Assert.Contains(Items(log), e => (string?)e["failureReason"] == "Mail is not configured for this organization.");
    }

    [Fact] // PLT-27 AC6 + PLT-28 AC6: push is stated as unavailable and cannot be chosen; no SMS channel exists anywhere
    public async Task PLT27_AC6_PLT28_AC6_GivenChannelOptions_WhenInspected_ThenNoPushNoSms()
    {
        var o = await R2.OrgAsync(fx, "ntf-inbox");
        var tech = await fx.TechAsync(o);
        var prefs = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications/preferences"));
        Assert.Equal("Push notifications are not available in this version.", (string?)prefs["pushNote"]);
        foreach (var row in ((JsonArray)prefs["types"]!).Select(t => (JsonObject)t!))
        {
            // R4 K8-57(5): disclosed edit - WOM-33-R8 adds the per-type "push" choice to every preference row
            Assert.Equal(["defaultChannels", "email", "emergency", "inApp", "push", "typeCode", "typeName"], row.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        }

        var types = JsonNode.Parse(await (await tech.GetAsync("/api/v1/notifications/types")).Content.ReadAsStringAsync())!.AsArray();
        Assert.All(types, t => Assert.All(((JsonArray)t!["defaultChannels"]!).Select(c => (string)c!), c => Assert.Contains(c, Channels.All)));
        Assert.Equal(["email", "in_app", "push"], Channels.All.Order(StringComparer.Ordinal).ToArray()); // R4 K8-57(5): disclosed edit - K8-44 Channels.All gains Push
        // the database refuses any other channel
        foreach (var ch in new[] { "sms" }) // R4 K8-57(5): disclosed edit - M203 admits 'push' (K8-44); SMS stays refused
        {
            var err = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c,
                "INSERT INTO app.outbox_message (org_id, id, notification_id, channel, created_by, updated_by) VALUES (@o, @i, @i, @ch, @i, @i)",
                ("o", o.Org.OrgId), ("i", R3.NewId()), ("ch", ch)));
            Assert.Equal("23514", err.SqlState);
        }
    }

    [Fact] // PLT-27 AC7: a secret, a remote image or an outside link is refused; a preview shows a sample; the override is used and logged
    public async Task PLT27_AC7_GivenTemplateOverride_WhenSaved_ThenSecretsAndRemoteContentRefusedAndPreviewShown()
    {
        var o = await R2.OrgAsync(fx, "ntf-template");
        var admin = await fx.AdminAsync(o);
        string[] bad =
        [
            "Your password is {{password}}",
            "See https://tracker.example.test/pixel",
            "<img src=\"cid:x\"> {{asset}}",
            "Key: Zm9vYmFyYmF6cXV4cXV1eHF1dXhxdXV4cXV1eA",
            "Unknown {{favourite_colour}}",
        ];
        foreach (var body in bad)
        {
            var p = await R3.ProblemAsync(HttpStatusCode.UnprocessableEntity, await admin.PutAsync("/api/v1/notifications/templates/warranty_expiring",
                new { subject = "Warranty {{asset}}", body, note = "QA" }));
            Assert.NotNull(p["errors"]!["body"]);
        }

        var preview = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/notifications/templates/warranty_expiring/preview",
            new { subject = "Heads up: {{asset}}", body = "Warranty of {{asset}} ends {{date}}.", note = (string?)null }));
        Assert.Equal("Heads up: [asset]", (string?)preview["subject"]);
        Assert.Equal("Warranty of [asset] ends [date].", (string?)preview["body"]);

        var saved = await R2.OkJsonAsync(await admin.PutAsync("/api/v1/notifications/templates/warranty_expiring",
            new { subject = "Heads up: {{asset}}", body = "Warranty of {{asset}} ends {{date}}.", note = "QA wording" }));
        Assert.True((bool)saved["overridden"]!);
        var n = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.WarrantyExpiring, [o.Org.TechId], new() { ["asset"] = "AST-77", ["date"] = "2026-12-01" });
        var subject = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT subject FROM app.notification WHERE id = @n", ("n", n.Recipients[0].NotificationId)));
        Assert.Equal("Heads up: AST-77", subject);
        var changes = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.configuration_change WHERE item_type = 'notification_template'"));
        Assert.Equal(1, changes);

        var reverted = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/notifications/templates/warranty_expiring/revert", null));
        Assert.False((bool)reverted["overridden"]!);
        // negative: a technician cannot edit templates
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PutAsync("/api/v1/notifications/templates/warranty_expiring", new { subject = "x", body = "y" }));
    }

    [Fact] // PLT-27 AC8: B's delivery log entry, message and notification opened by A's admin by id answer 404; RLS negative control included
    public async Task PLT27_AC8_GivenOrgBDeliveryLog_WhenOrgAAdminOpensById_Then404()
    {
        var b = await fx.NotifyAsync(fx.Bravo.OrgId, NotificationTypes.TransferRequested, [fx.Bravo.TechId], new() { ["asset"] = "AST-BRAVO", ["from"] = "A", ["to"] = "B" });
        var bEntry = await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.delivery_log_entry WHERE notification_id = @n LIMIT 1",
            ("n", b.Recipients[0].NotificationId)));
        var aAdmin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var bAdmin = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.GetAsync($"/api/v1/notifications/delivery/{bEntry}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.GetAsync($"/api/v1/notifications/{b.Recipients[0].NotificationId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.PostAsync($"/api/v1/notifications/delivery/messages/{R3.NewId()}/retry", null));
        var aLog = await R2.OkJsonAsync(await aAdmin.GetAsync("/api/v1/notifications/delivery?pageSize=200"));
        Assert.DoesNotContain(Items(aLog), e => (string?)e["id"] == bEntry.ToString());
        // control: B's admin can open it
        await R2.OkJsonAsync(await bAdmin.GetAsync($"/api/v1/notifications/delivery/{bEntry}"));

        // preferences and notifications are invisible across organizations at the database floor (control: B's own context sees them)
        var bTech = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.TechEmail);
        var prefs = await R2.OkJsonAsync(await bTech.GetAsync("/api/v1/notifications/preferences"));
        await R2.OkJsonAsync(await bTech.PutAsync("/api/v1/notifications/preferences", new { types = new[] { new { typeCode = "warranty_expiring", inApp = true, email = false } },
            quietStart = (string?)null, quietEnd = (string?)null, digest = "daily", version = (int)prefs["version"]! }));
        const string q = "SELECT (SELECT count(*) FROM app.notification_preference WHERE user_id = @u) + (SELECT count(*) FROM app.notification WHERE recipient_user_id = @u)";
        Assert.Equal(0, await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.ScalarAsync<long>(c, q, ("u", fx.Bravo.TechId))));
        Assert.True(await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<long>(c, q, ("u", fx.Bravo.TechId))) > 0);
        // a technician (no notifications.view) cannot read the delivery log
        var aTech = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.TechEmail);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await aTech.GetAsync("/api/v1/notifications/delivery"));
    }

    [Fact] // PLT-27 (performance floor): the inbox of a user with 300 notifications answers a page within a stated threshold
    public async Task PLT27_GivenManyNotifications_WhenInboxListed_ThenPageWithinThreshold()
    {
        var o = await R2.OrgAsync(fx, "ntf-volume");
        await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var n = sp.GetRequiredService<INotifier>();
            for (var i = 0; i < 300; i++) await n.NotifyAsync(new NotifyRequest(NotificationTypes.ImportFinished, [o.Org.TechId], new Dictionary<string, string> { ["import"] = $"IMP-{i}", ["outcome"] = "ok" }));
            return 0;
        });
        var tech = await fx.TechAsync(o);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var page = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/notifications?pageSize=25"));
        sw.Stop();
        Assert.Equal(25, Count(page));
        Assert.True((int)page["total"]! >= 300);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"inbox page took {sw.ElapsedMilliseconds} ms (threshold 2000 ms)");
    }
}
