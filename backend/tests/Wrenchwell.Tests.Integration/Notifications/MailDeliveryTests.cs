using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Notifications;

/// <summary>PLT-28 mail through the licensee's own server and PLT-27 AC4 outbox retry and dead letter, against the in-process SMTP sink.</summary>
public sealed class MailDeliveryTests(TestDatabase fx)
{
    private static IEnumerable<JsonObject> Items(JsonObject page) => ((JsonArray)page["items"]!).Select(i => (JsonObject)i!);

    [Fact] // PLT-28 AC1: test send shows the outcome and writes a delivery log entry (sent, and failed with a reason)
    public async Task PLT28_AC1_GivenMailSettings_WhenTestSent_ThenOutcomeShownAndLogged()
    {
        var o = await R2.OrgAsync(fx, "mail-test");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        var settings = await R3.UseSinkAsync(admin, sink);
        Assert.True((bool)settings["configured"]!);

        var ok = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Equal("sent", (string?)ok["outcome"]);
        var msg = Assert.Single(sink.Messages);
        Assert.Equal(["ada.admin@example.test"], msg.To);
        Assert.Contains("Subject: Wrenchwell test email", msg.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", msg.Data, StringComparison.OrdinalIgnoreCase); // plain text: no remote images

        sink.RejectRecipients = true;
        var failed = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Equal("failed", (string?)failed["outcome"]);
        Assert.Contains("refused", (string)failed["reason"]!, StringComparison.Ordinal);

        var log = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/notifications/delivery"));
        var tests = Items(log).Where(e => (bool)e["isTestSend"]!).ToList();
        Assert.Contains(tests, e => (string?)e["outcome"] == "sent");
        Assert.Contains(tests, e => (string?)e["outcome"] == "failed" && ((string)e["failureReason"]!).Contains("refused", StringComparison.Ordinal));

        // negative: malformed recipient, missing body, and a technician without organization.edit
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.PostAsync("/api/v1/settings/mail/test", new { to = "not-an-address" }));
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.PostAsync("/api/v1/settings/mail/test", null));
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync("/api/v1/settings/mail/test", new { to = "x@example.test" }));
    }

    [Fact] // PLT-28 AC2: the saved secret is never shown and never appears in an export, log or audit value
    public async Task PLT28_AC2_GivenSavedSecret_WhenReopenedAndExported_ThenSecretNeverAppears()
    {
        const string secret = "QaMailSecret4471Zebra";
        var o = await R2.OrgAsync(fx, "mail-secret");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink, account: "relay-user", secret: secret);

        var res = await admin.GetAsync("/api/v1/settings/mail");
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        var view = await R2.OkJsonAsync(res);
        Assert.True((bool)view["secretSet"]!);
        Assert.False(view.ContainsKey("secret"));

        // the stored secret works (decrypted only to send): the sink saw it in AUTH
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Contains(sink.Logins, l => l.User == "relay-user" && l.Secret == secret);

        // at rest it is ciphertext; audit values never carry it
        var stored = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT encode(mail_secret_enc, 'escape') FROM app.tenant_configuration"));
        Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);
        var audit = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT coalesce(old_value::text, '') || coalesce(new_value::text, '') FROM audit.audit_event"));
        Assert.DoesNotContain(audit, a => a.Contains(secret, StringComparison.Ordinal));
        Assert.Contains(audit, a => a.Contains("credential_changed", StringComparison.Ordinal));

        // the complete organization export never includes it
        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(admin, exportId);
        Assert.DoesNotContain(files, f => Encoding.UTF8.GetString(f.Value).Contains(secret, StringComparison.Ordinal));
        Assert.Contains(files.Keys, k => k.Contains("tenant_configuration", StringComparison.Ordinal));
    }

    [Fact] // PLT-27 AC4: repeated failure retries with growing delay, then dead with last error, an admin alert, and Retry re-queues it
    public async Task PLT27_AC4_GivenFailingDelivery_WhenRetryLimitReached_ThenDeadAlertedAndRetryRequeues()
    {
        var o = await R2.OrgAsync(fx, "mail-dead");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink { RejectRecipients = true };
        await R3.UseSinkAsync(admin, sink);
        var n = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-DEAD", ["from"] = "A", ["to"] = "B" });
        Assert.Equal("queued", n.Recipients[0].EmailOutcome);
        var nid = n.Recipients[0].NotificationId;
        const string state = "SELECT status || '|' || attempts || '|' || coalesce(extract(epoch from (next_attempt_at - updated_at))::int::text, '-') FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'";

        var delays = new List<int>();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            if (attempt > 1) await fx.MakeOutboxDueAsync(o.Org.OrgId);
            await fx.DeliverAsync(o.Org.OrgId);
            var s = (await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, state, ("n", nid)))).Split('|');
            Assert.Equal(attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), s[1]);
            if (attempt < 5)
            {
                Assert.Equal("retrying", s[0]);
                delays.Add(int.Parse(s[2], System.Globalization.CultureInfo.InvariantCulture));
            }
            else Assert.Equal("dead", s[0]);
        }

        Assert.True(delays.Zip(delays.Skip(1)).All(p => p.Second > p.First), "the retry delay grows: " + string.Join(",", delays));
        var attempts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.delivery_log_entry WHERE notification_id = @n AND channel = 'email' AND outcome = 'failed'", ("n", nid)));
        Assert.Equal(5, attempts);

        // administrator alert (both administrators), and the failed delivery run is on the job monitor
        var alerts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT n.recipient_user_id FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'delivery_dead'"));
        Assert.Contains(o.Org.AdminId.ToString(), alerts);
        Assert.Contains(o.Admin2Id.ToString(), alerts);
        var jobs = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/jobs?status=failed&kind=notification_delivery"));
        Assert.Contains(Items(jobs), j => ((string)j["failureDetail"]!).Contains("dead", StringComparison.Ordinal) && (bool)j["alertRaised"]!);

        // the delivery screen shows it dead with its last error, retryable
        var dead = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/notifications/delivery?status=dead"));
        var row = Items(dead).Single(e => (bool)e["canRetry"]!);
        Assert.Equal("dead", (string?)row["outcome"]);
        Assert.Contains("Mailbox full", (string)row["failureReason"]!, StringComparison.Ordinal);
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/notifications/delivery/{(string)row["id"]!}"));
        Assert.Equal(5, ((JsonArray)detail["attempts"]!).Count);

        // an auditor-like reader (technician has no administer) cannot retry
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/notifications/delivery/messages/{(string)row["outboxMessageId"]!}/retry", null));
        // Retry dead message re-queues it; with the server now accepting, it is sent
        var retried = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/notifications/delivery/messages/{(string)row["outboxMessageId"]!}/retry", null));
        Assert.Equal("pending", (string?)retried["messageStatus"]);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/notifications/delivery/messages/{(string)row["outboxMessageId"]!}/retry", null));
        sink.RejectRecipients = false;
        await fx.DeliverAsync(o.Org.OrgId);
        Assert.StartsWith("sent|1|", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, state, ("n", nid))), StringComparison.Ordinal);
        Assert.Contains(sink.Messages, m => m.Unfold().Contains("AST-DEAD", StringComparison.Ordinal));
    }

    [Fact] // PLT-28 AC4: an invalid certificate under a TLS policy fails with a stated reason, nothing in plain text, and the retry path applies
    public async Task PLT28_AC4_GivenInvalidCertificateAndStartTls_WhenSending_ThenFailsWithReasonNoPlainText()
    {
        var o = await R2.OrgAsync(fx, "mail-tls");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink(offerStartTls: true);
        await R3.UseSinkAsync(admin, sink, security: "starttls");
        var n = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId], new() { ["asset"] = "AST-TLS", ["from"] = "A", ["to"] = "B" });
        var result = await fx.DeliverAsync(o.Org.OrgId);
        Assert.Equal(1, result.Retrying);
        Assert.Contains("TLS certificate", result.LastError, StringComparison.Ordinal);
        Assert.Equal(0, sink.MailCommands); // no MAIL FROM was ever sent: no plain-text fallback
        Assert.Empty(sink.Messages);
        var row = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT status || '|' || coalesce(last_error, '') FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'", ("n", n.Recipients[0].NotificationId)));
        Assert.StartsWith("retrying|The TLS certificate of 127.0.0.1:", row, StringComparison.Ordinal);
    }

    [Fact] // PLT-28 AC5 + AC3: organizations with different mail servers each use their own; A cannot read B's; only the configured host is contacted
    public async Task PLT28_AC5_GivenTwoOrganizationsWithOwnServers_WhenEachSends_ThenEachUsesItsOwn()
    {
        var a = await R2.OrgAsync(fx, "mail-a");
        var b = await R2.OrgAsync(fx, "mail-b");
        var aAdmin = await fx.AdminAsync(a);
        var bAdmin = await fx.AdminAsync(b);
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        await R3.UseSinkAsync(aAdmin, sinkA);
        await R3.UseSinkAsync(bAdmin, sinkB);
        await fx.NotifyAsync(a.Org.OrgId, NotificationTypes.TransferRequested, [a.Org.TechId], new() { ["asset"] = "FROM-ORG-A", ["from"] = "A", ["to"] = "B" });
        await fx.NotifyAsync(b.Org.OrgId, NotificationTypes.TransferRequested, [b.Org.TechId], new() { ["asset"] = "FROM-ORG-B", ["from"] = "A", ["to"] = "B" });
        await fx.DeliverAsync(a.Org.OrgId);
        await fx.DeliverAsync(b.Org.OrgId);
        Assert.All(sinkA.Messages, m => Assert.DoesNotContain("FROM-ORG-B", m.Unfold(), StringComparison.Ordinal));
        Assert.All(sinkB.Messages, m => Assert.DoesNotContain("FROM-ORG-A", m.Unfold(), StringComparison.Ordinal));
        Assert.Contains(sinkA.Messages, m => m.Unfold().Contains("FROM-ORG-A", StringComparison.Ordinal));
        Assert.Contains(sinkB.Messages, m => m.Unfold().Contains("FROM-ORG-B", StringComparison.Ordinal));
        var aView = await R2.OkJsonAsync(await aAdmin.GetAsync("/api/v1/settings/mail"));
        Assert.Equal(sinkA.Port, (int)aView["port"]!);
        // a technician cannot read mail settings; an unauthenticated caller is refused
        var aTech = await fx.TechAsync(a);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await aTech.GetAsync("/api/v1/settings/mail"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await new ApiClient(fx.Api).GetAsync("/api/v1/settings/mail"));
    }

    [Fact] // PLT-28 (validation): host, port, security and sender are checked; the maker's own domain is refused (PLT-04 AC5); stale version conflicts
    public async Task PLT28_GivenInvalidMailSettings_WhenSaved_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "mail-valid");
        var admin = await fx.AdminAsync(o);
        var v = (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings/mail")))["rowVersion"]!;
        var p = await R3.ProblemAsync(HttpStatusCode.UnprocessableEntity, await admin.PutAsync("/api/v1/settings/mail",
            new { host = "smtp.cascadingwave.com", port = 0, security = "ssl3", senderAddress = "nope", rowVersion = v }));
        var errors = (JsonObject)p["errors"]!;
        Assert.True(errors.ContainsKey("host") && errors.ContainsKey("port") && errors.ContainsKey("security") && errors.ContainsKey("senderAddress"));
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync("/api/v1/settings/mail",
            new { host = "mail.example.test", port = 587, security = "starttls", senderAddress = "noreply@example.test", rowVersion = v + 7 }));
        // without a server, test send is a conflict that names the cause
        var conflict = await R3.ProblemAsync(HttpStatusCode.Conflict, await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada@example.test" }));
        Assert.Contains("not configured", (string)conflict["detail"]!, StringComparison.Ordinal);
    }

    [Fact] // PLT-27 + D27: with a mail server configured, an invitation is also emailed and the one-time link is still returned to the admin
    public async Task PLT27_GivenMailConfigured_WhenUserInvited_ThenInvitationEmailedAndLinkReturned()
    {
        var o = await R2.OrgAsync(fx, "mail-invite");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var roleId = await fx.RoleIdAsync(o.Org.OrgId, Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var res = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Ivy Invitee", email = "ivy@mail-invite.test", roleId, allSites = true }));
        var path = (string)res["acceptPath"]!;
        await fx.DeliverAsync(o.Org.OrgId);
        var msg = Assert.Single(sink.Messages, m => m.To.Contains("ivy@mail-invite.test"));
        Assert.Contains(path.Split('.')[0], msg.Unfold(), StringComparison.Ordinal);
        Assert.Contains("Ivy Invitee", msg.Unfold(), StringComparison.Ordinal);

        // D44 (integrator, R3 merge): the one-time token reaches the email but is never stored readable in the
        // notification row, and the inbox would show a notice instead of it
        var token = path[(path.IndexOf('.') + 1)..];
        Assert.Contains(token, msg.Unfold(), StringComparison.Ordinal);
        var bodies = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT string_agg(n.body, '|') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'invitation'"));
        Assert.DoesNotContain(token, bodies, StringComparison.Ordinal);
        Assert.StartsWith("ww-protected:", bodies, StringComparison.Ordinal);
    }
}
