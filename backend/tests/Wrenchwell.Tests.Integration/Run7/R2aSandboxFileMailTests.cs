using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-10 (rulings register rows CO-R7-10 / CSE-R6-18 and / CSE-R6-19; Gate 3 decisions), red first:
/// CSE-R6-18 the six generated file answers (security events CSV, records export ZIP, import template, import error file, import source-file
///   echo, diagnostic bundle ZIP) are named SANDBOX-&lt;name&gt; and answer X-Ww-Environment: sandbox in a sandbox organization; the bytes are
///   the bytes a production organization gets (the test downloads each answer in production, switches the same organization to sandbox, and
///   downloads again: the stored files and the deterministic CSVs must be byte-identical). Production: plain name, no header. The answers
///   that already watermark (CSV stream, packet file) carry the prefix exactly once.
/// CSE-R6-19 a sandbox sends NO email: the mail settings test send answers 200 outcome "suppressed" with the ruled reason text and never
///   opens a connection to the mail server (the SmtpSink connection count is the transport counter), the delivery log row is outcome failed
///   with a reason beginning "Suppressed:", the notification.test_send audit row has outcome suppressed; ContactMailer answers "suppressed"
///   (before the not-configured branch) and the contact mail outbox row ends failed with last_error_class mail.suppressed after ONE attempt
///   (terminal, never retried), audited requests.contactmail.failed with error_class mail.suppressed and no address.
/// Sandbox switch: R4Fix.MarkSandboxAsync (superuser, triggers off; setup only, the R4SandboxTests way). Each test owns its organization.
/// Synthetic data only. The delivery file answer (ReportingEndpointsR4Delivery) is not driven here (schedule fixture); its watermark call is
/// pinned by the structural scan (Run7RoundR2aTests CO_R7_10_AC3).
/// </summary>
public sealed class R2aSandboxFileMailTests(TestDatabase fx)
{
    private const string Prefix = "SANDBOX-";
    private const string EnvHeader = "X-Ww-Environment";
    private const string SuppressedText = "This is a sandbox organization; no email is sent.";

    private static string Hex() => Guid.NewGuid().ToString("N")[..6];

    // ================================================================================================ file answers (AC1, AC2)

    private sealed record Answer(string What, HttpStatusCode Status, string Name, string? Env, byte[] Bytes, string Body);

    private static async Task<Answer> AnswerAsync(string what, HttpResponseMessage res)
    {
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var cd = res.Content.Headers.ContentDisposition;
        var name = (cd?.FileNameStar ?? cd?.FileName ?? string.Empty).Trim('"');
        string? env = res.Headers.TryGetValues(EnvHeader, out var v) ? v.Single()
            : res.Content.Headers.TryGetValues(EnvHeader, out var cv) ? cv.Single() : null;
        return new Answer(what, res.StatusCode, name, env, bytes, Encoding.UTF8.GetString(bytes.Take(400).ToArray()));
    }

    /// <summary>An organization with: a committed import with bad rows skipped (error file and source file), a single-record export and a diagnostic bundle.</summary>
    private sealed record FileFx(ApprovalOrg O, ApiClient Admin, Guid Batch, Guid Export, Guid Bundle);

    private async Task<FileFx> FilesAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key + "-" + Hex());
        var admin = await fx.AdminAsync(o);
        var cls = "Pumps " + key;
        await fx.LocationsAsync(o, admin, "A");
        await fx.ClassAsync(o.Org.OrgId, cls);
        var batch = R5Imports.Id(await R5Imports.StageAsync(admin, "assets", R5Imports.AssetsCsv("WM", cls, "LOC-A-1", 5, 2)));
        var done = await R5Imports.CommitAsync(admin, batch, skip: true);
        Assert.Equal("committed", (string)done["status"]!);
        var export = await R2.ExportUserAsync(admin, o.Org.TechId);
        var bundle = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/diagnostics/bundles", null));
        return new FileFx(o, admin, batch, export, Guid.Parse((string)bundle["id"]!));
    }

    /// <summary>The six generated file answers named by CSE-R6-18, in the AC1 order.</summary>
    private static async Task<List<Answer>> SixAsync(FileFx f) =>
    [
        await AnswerAsync("security events CSV", await f.Admin.PostAsync("/api/v1/audit/security/export?from=2026-01-01&to=2026-01-07", null)),
        await AnswerAsync("records export ZIP", await f.Admin.GetAsync($"/api/v1/exports/{f.Export}/download")),
        await AnswerAsync("import template", await f.Admin.GetAsync("/api/v1/imports/templates/assets/csv")),
        await AnswerAsync("import error file", await f.Admin.GetAsync($"/api/v1/imports/{f.Batch}/error-file")),
        await AnswerAsync("import source file", await f.Admin.GetAsync($"/api/v1/imports/{f.Batch}/source-file")),
        await AnswerAsync("diagnostic bundle", await f.Admin.GetAsync($"/api/v1/diagnostics/bundles/{f.Bundle}/download")),
    ];

    private static void AssertProduction(Answer a)
    {
        Assert.True(a.Status == HttpStatusCode.OK, $"{a.What}: 200, got {(int)a.Status}: {a.Body}");
        Assert.False(string.IsNullOrEmpty(a.Name), $"{a.What}: a file name");
        Assert.DoesNotContain("SANDBOX", a.Name, StringComparison.OrdinalIgnoreCase);
        Assert.True(a.Env is null, $"{a.What}: no {EnvHeader} header in production, got {a.Env}");
    }

    [Fact] // CO-R7-10-AC1: in a sandbox the six generated file answers (security CSV, records export ZIP, import template, error file, source file, diagnostic bundle) are named SANDBOX-<name>, carry X-Ww-Environment: sandbox, and their bytes equal the production answer for the same call (red on main for all six: plain name, no header)
    public async Task CO_R7_10_AC1_GivenSandbox_WhenSixFileAnswersDownloaded_ThenPrefixHeaderAndSameBytes()
    {
        var f = await FilesAsync("r2a-wm1");
        var production = await SixAsync(f);
        Assert.All(production, AssertProduction);

        await R4Fix.MarkSandboxAsync(fx, f.O.Org.OrgId);
        var sandbox = await SixAsync(f);

        var failures = new List<string>();
        for (var i = 0; i < sandbox.Count; i++)
        {
            var (p, s) = (production[i], sandbox[i]);
            Assert.True(s.Status == HttpStatusCode.OK, $"{s.What} (sandbox): 200, got {(int)s.Status}: {s.Body}");
            if (s.Name != Prefix + p.Name) failures.Add($"{s.What}: name '{s.Name}', expected '{Prefix + p.Name}'");
            if (s.Env != "sandbox") failures.Add($"{s.What}: {EnvHeader} '{s.Env ?? "(absent)"}', expected 'sandbox'");
            if (!s.Bytes.AsSpan().SequenceEqual(p.Bytes)) failures.Add($"{s.What}: bytes differ from the production answer (cells must never be altered)");
        }

        Assert.True(failures.Count == 0, "sandbox file answers:\n" + string.Join("\n", failures));
    }

    [Fact] // CO-R7-10-AC2: a production organization gets the plain name and no header on the six answers and on the CSV stream export; in a sandbox the already-watermarked CSV stream and packet file carry SANDBOX- exactly once (never SANDBOX-SANDBOX-)
    public async Task CO_R7_10_AC2_GivenProductionAndExistingWatermarks_WhenDownloaded_ThenNoPrefixInProductionAndPrefixOnceInSandbox()
    {
        // production: the six (never switched) and the CSV stream
        var f = await FilesAsync("r2a-wm2");
        Assert.All(await SixAsync(f), AssertProduction);
        var csv = await AnswerAsync("CSV stream (production)", await f.Admin.GetAsync(R3Fix.ExportPath("RW-WO-01")));
        AssertProduction(csv);

        // sandbox: the CSV stream export and the record packet file
        var c = await Rpt.CtxAsync(fx, "r2awp" + Hex());
        var wo = await Rpt.OrderAtAsync(fx, c, siteB: false, status: "in_progress");
        await R4Fix.MarkSandboxAsync(fx, c.Org);

        var stream = await AnswerAsync("CSV stream (sandbox)", await c.Admin.GetAsync(R3Fix.ExportPath("RW-WO-01")));
        Assert.True(stream.Status == HttpStatusCode.OK, $"CSV stream: 200, got {(int)stream.Status}: {stream.Body}");
        Assert.StartsWith(Prefix, stream.Name, StringComparison.Ordinal);
        Assert.False(stream.Name.StartsWith(Prefix + Prefix, StringComparison.Ordinal), "prefix once: " + stream.Name);
        Assert.Equal("sandbox", stream.Env);

        var id = Inv.Id(await R4Fix.Ok2xxAsync(await Inv.OpPostAsync(c.Admin, R4Fix.Exports, new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = "work_order", ["entityId"] = wo, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null,
        }), "request packet"));
        JsonObject? job = null;
        for (var i = 0; i < 10 && (job is null || !R4Fix.IsReady(job)); i++)
        {
            await R4Fix.RunQueuedAsync(fx, c.Org);
            job = await Inv.StatusAsync(await c.Admin.GetAsync($"{R4Fix.Exports}/{id}"), HttpStatusCode.OK, "GET packet");
            Assert.False(R4Fix.IsFailed(job), "the packet did not fail: " + job.ToJsonString());
        }

        Assert.True(job is not null && R4Fix.IsReady(job), "the packet is ready: " + job?.ToJsonString());
        var packet = await AnswerAsync("packet file (sandbox)", await c.Admin.GetAsync($"{R4Fix.Exports}/{id}/file"));
        Assert.True(packet.Status == HttpStatusCode.OK, $"packet: 200, got {(int)packet.Status}: {packet.Body}");
        Assert.StartsWith(Prefix, packet.Name, StringComparison.Ordinal);
        Assert.False(packet.Name.StartsWith(Prefix + Prefix, StringComparison.Ordinal), "prefix once: " + packet.Name);
        Assert.Equal("sandbox", packet.Env);
    }

    // ================================================================================================ test send (AC4, AC6)

    private static Task<HttpResponseMessage> TestSendAsync(ApiClient admin) => admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" });

    [Fact] // CO-R7-10-AC4: a sandbox with saved mail settings: the test send never reaches the transport (sink connections unchanged), answers 200 outcome suppressed with the reason text, writes one delivery log row (is_test_send, outcome failed, reason "Suppressed:...") and one notification.test_send audit row with outcome suppressed (red on main: the email is sent)
    public async Task CO_R7_10_AC4_GivenSandboxWithMailSettings_WhenTestSent_ThenNothingSentAndSuppressedLogged()
    {
        var (org, admin) = await R4Fix.FreshOrgAsync(fx, "r2a-tsend");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        await R4Fix.MarkSandboxAsync(fx, org.OrgId);
        var connections = sink.Connections;

        var res = await TestSendAsync(admin);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"test send in a sandbox: 200, got {(int)res.StatusCode}: {body}");
        var json = (JsonNode.Parse(body) as JsonObject)!;

        Assert.Equal(connections, sink.Connections); // the transport was never called
        Assert.Empty(sink.Messages);
        Assert.Equal("suppressed", (string?)json["outcome"]);
        Assert.Equal(SuppressedText, (string?)json["reason"]);

        var entry = Guid.Parse((string)json["deliveryLogEntryId"]!);
        var row = await fx.AsAppAsync(org.OrgId, c => Sql.RowsAsync(c,
            "SELECT is_test_send::text || '|' || outcome || '|' || coalesce(failure_reason, '') FROM app.delivery_log_entry WHERE id = @i", ("i", entry)));
        var only = Assert.Single(row);
        var parts = only.Split('|', 3);
        Assert.Equal("true", parts[0]);
        Assert.Equal("failed", parts[1]); // M007 CHECK allows sent, deferred, failed, bounced (no migration)
        Assert.StartsWith("Suppressed:", parts[2], StringComparison.Ordinal);

        Assert.Equal(1L, await fx.CountAsync(org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'notification.test_send' AND entity_id = @i AND new_value->>'outcome' = 'suppressed'", ("i", entry)));
    }

    [Fact] // CO-R7-10-AC6 (test send): production with mail settings sends once (outcome sent, one connection); production without mail settings answers 409 "Mail is not configured", unchanged
    public async Task CO_R7_10_AC6_GivenProduction_WhenTestSent_ThenSentOrNotConfiguredAsBefore()
    {
        var (_, admin) = await R4Fix.FreshOrgAsync(fx, "r2a-tsprd");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var ok = await R2.OkJsonAsync(await TestSendAsync(admin));
        Assert.Equal("sent", (string?)ok["outcome"]);
        Assert.Single(sink.Messages);

        var (_, bare) = await R4Fix.FreshOrgAsync(fx, "r2a-tsnone");
        var res = await TestSendAsync(bare);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"no mail settings: 409, got {(int)res.StatusCode}: {text}");
        Assert.Contains("Mail is not configured", text, StringComparison.Ordinal);
    }

    // ================================================================================================ contact mail (AC5, AC6)

    private const string OutboxRow = """
        SELECT coalesce(last_error_class, '') || '|' || attempts::text || '|' || (failed_at IS NOT NULL)::text || '|' || (sent_at IS NOT NULL)::text
        FROM app.contact_mail_outbox WHERE request_id = @r AND kind = @k
        """;

    [Fact] // CO-R7-10-AC5: a sandbox organization, an anonymous request confirmed through the intake link, then an info request to the requester: the contact mail job runs twice; the transport is never reached, the row is failed with error class mail.suppressed after the first run and attempts stays 1, one requests.contactmail.failed row carries that class and no address (red on main: the mail is sent)
    public async Task CO_R7_10_AC5_GivenSandbox_WhenContactMailJobRunsTwice_ThenSuppressedTerminalNotRetried()
    {
        var x = await Tq.SetupAsync(fx, "r2acs" + Hex());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link); // confirmed while production (the confirm and status mails need a real send)
        await R4Fix.MarkSandboxAsync(fx, x.Org);
        await Tq.ActOkAsync(x.Admin, k.Id, "ask", new { question = "Which window is it?" });
        Assert.Equal(1L, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id, "info_requested"));
        var connections = sink.Connections;
        var mailsBefore = sink.Messages.Count;

        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await Tq.RunContactMailAsync(fx, x.Org);
        var first = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, OutboxRow, ("r", k.Id), ("k", "info_requested")));
        Assert.Equal("mail.suppressed|1|true|false", first);

        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await Tq.RunContactMailAsync(fx, x.Org);
        Assert.Equal("mail.suppressed|1|true|false", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, OutboxRow, ("r", k.Id), ("k", "info_requested"))));

        Assert.Equal(connections, sink.Connections); // the transport was never called
        Assert.Equal(mailsBefore, sink.Messages.Count);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event e JOIN app.contact_mail_outbox m ON m.id = e.entity_id
            WHERE e.action = 'requests.contactmail.failed' AND m.request_id = @r AND m.kind = 'info_requested' AND e.new_value->>'error_class' = 'mail.suppressed'
            """, ("r", k.Id)));
        Assert.Equal(0L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'requests.contactmail.%' AND (coalesce(old_value::text,'') || coalesce(new_value::text,'') || coalesce(reason,'')) ILIKE '%' || @e || '%'",
            ("e", k.Email)));
    }

    private async Task<(string Outcome, IReadOnlyList<string> Lines)> SendDirectAsync(Guid org, string to)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        var outcome = await fx.RunAsync(org, sp => ActivatorUtilities.CreateInstance<ContactMailer>(sp, factory.CreateLogger<ContactMailer>())
            .SendAsync(new ContactMail(to, "Sam Requester", "Your report", "Hello Sam, we received your report."), CancellationToken.None));
        return (outcome, logs.Lines);
    }

    [Fact] // CO-R7-10-AC5 (ContactMailer): in a sandbox ContactMailer.SendAsync answers "suppressed" without reaching the transport, both with and without mail settings (the sandbox check precedes the not-configured branch); the log line carries the organization id and never the address (red on main: "sent" and "not_configured")
    public async Task CO_R7_10_AC5_GivenSandbox_WhenContactMailerSends_ThenSuppressedBeforeServerAndLogsOrgOnly()
    {
        var (withMail, admin) = await R4Fix.FreshOrgAsync(fx, "r2a-cm-dir");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        await R4Fix.MarkSandboxAsync(fx, withMail.OrgId);
        var (noMail, _) = await R4Fix.FreshOrgAsync(fx, "r2a-cm-dir0");
        await R4Fix.MarkSandboxAsync(fx, noMail.OrgId);
        var to = $"sam.requester.{Hex()}@example.test";
        var connections = sink.Connections;

        foreach (var org in new[] { withMail.OrgId, noMail.OrgId })
        {
            var (outcome, lines) = await SendDirectAsync(org, to);
            Assert.Equal("suppressed", outcome);
            Assert.Contains(lines, l => l.Contains(org.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains(to, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("Sam Requester", StringComparison.Ordinal));
        }

        Assert.Equal(connections, sink.Connections);
        Assert.Empty(sink.Messages);
    }

    [Fact] // CO-R7-10-AC6 (contact mail): production with mail settings: ContactMailer sends once (sent); production without mail settings: the contact mail row records mail.not_configured (retried, not terminal), unchanged from main
    public async Task CO_R7_10_AC6_GivenProduction_WhenContactMailSent_ThenSentOrNotConfiguredAsBefore()
    {
        var (prd, admin) = await R4Fix.FreshOrgAsync(fx, "r2a-cm-prd");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var to = $"sam.prd.{Hex()}@example.test";
        var (outcome, _) = await SendDirectAsync(prd.OrgId, to);
        Assert.Equal("sent", outcome);
        Assert.Contains(sink.Messages, m => m.To.Any(t => string.Equals(t, to, StringComparison.OrdinalIgnoreCase)));

        var x = await Tq.SetupAsync(fx, "r2acn" + Hex());
        await using var sink2 = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink2);
        var k = await Tq.PublicRequestAsync(fx, x, sink2, link, confirm: false);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.tenant_configuration SET mail_host = NULL WHERE org_id = @o", ("o", x.Org)); // mail not configured
        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await Tq.RunContactMailAsync(fx, x.Org);
        Assert.Equal("mail.not_configured|1|false|false", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, OutboxRow, ("r", k.Id), ("k", "confirm"))));
    }

    // CO-R7-10-AC7 (Notifier suppression unchanged): the regression net is Run6.R4SandboxTests.PLT32_AC5_GivenSandbox_WhenEmailNotified_ThenOutboxSuppressedNothingSent
    // (outbox rows 'suppressed', nothing handed to mail); invitations and password resets go through the same INotifier path (spec-accuracy, entry Open question 2).
}
