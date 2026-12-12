using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-14 (Run 3 public intake Lows CSE-17 to CSE-23; rulings register rows CO-R7-14/CSE-18 and /CSE-20), red first.
/// Gate 3 scope applied: CSE-17 pin only; CSE-18 the three anonymous routes (submit, confirm, status resend) fail closed outside
/// Development when Notifications:PublicBaseUrl is unset (a Production-environment host is built explicitly here; the default test host
/// runs in Development, so the existing Run 3 intake suites keep the fallback); CSE-19 the form token hash is of the decoded bytes;
/// CSE-20 ONLY the per-link ceiling on unsubmitted uploads (the retention purge half of AC4 and AC5 is CARRIED, not tested);
/// CSE-21 control characters never reach the requester mail (checked on the composed message the transport receives);
/// CSE-22 the IPv6 /64 rate key (RequestLimits.AddressKey, reached by reflection so this file compiles before it exists).
/// QA seams assumed (Developer confirms or rules at Gate 4):
/// - 503 problem code <c>public_base_url_not_configured</c>; nothing stored, no contact mail row queued.
/// - Rule keys (rule set requests.intake) <c>intake.max_unsubmitted_photos_per_link</c> and <c>intake.max_unsubmitted_mb_per_link</c>;
///   over the ceiling the upload answers 429 with code <c>intake_upload_limit</c> and stores no file_object.
/// - <c>RequestLimits.AddressKey(IPAddress?)</c> public or internal static, returns "unknown" for null, the IPv4 text, the mapped IPv4
///   text for an IPv4-mapped IPv6 address, else the /64 prefix (low 8 bytes zeroed, IPAddress text) followed by "/64".
/// - A contact name's CR/LF become one space in the emailed greeting (AC6 wording "Hello Sam Click https://evil.example/pay now,").
///   NUL (U+0000) of the AC example cannot be stored by PostgreSQL text, so BEL (U+0007) and ESC (U+001B) stand in for it.
/// Synthetic data only; tokens are never printed.
/// </summary>
public sealed class R2aPublicIntakeTests(TestDatabase fx)
{
    private const string NotConfiguredCode = "public_base_url_not_configured";
    private const string UploadLimitCode = "intake_upload_limit";
    private const string ConfiguredBase = "https://intake.example.test";
    private const string EvilHost = "evil.example";
    private const string PhotosRule = "intake.max_unsubmitted_photos_per_link";
    private const string MegabytesRule = "intake.max_unsubmitted_mb_per_link";

    // ================================================================================================ hosts

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _prodNoBase;
    private static WebApplicationFactory<Program>? _prodWithBase;
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>A Production-environment API host (simulated client address), with or without Notifications:PublicBaseUrl.</summary>
    private WebApplicationFactory<Program> ProdHost(bool withBase)
    {
        lock (HostGate)
        {
            _ = fx.Api;
            if (withBase)
            {
                return _prodWithBase ??= fx.Api.WithWebHostBuilder(b =>
                {
                    b.UseEnvironment("Production");
                    b.UseSetting("Notifications:PublicBaseUrl", ConfiguredBase);
                    b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Notifications:PublicBaseUrl"] = ConfiguredBase }));
                    b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
                });
            }

            return _prodNoBase ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    /// <summary>The Development host with the holding scanner (photos accepted) and simulated client addresses.</summary>
    private WebApplicationFactory<Program> HoldHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    /// <summary>The production host without the setting really is Production with no public base (no false green from an inherited value).</summary>
    private void AssertProductionWithoutBase(WebApplicationFactory<Program> host)
    {
        var env = host.Services.GetRequiredService<IHostEnvironment>();
        Assert.Equal("Production", env.EnvironmentName);
        Assert.True(string.IsNullOrEmpty(host.Services.GetRequiredService<IConfiguration>()["Notifications:PublicBaseUrl"]),
            "the fail-closed host must not carry Notifications:PublicBaseUrl (check the WW_Notifications__PublicBaseUrl environment variable)");
    }

    private ApiClient EvilClient(WebApplicationFactory<Program> host)
    {
        var c = RqQa.PublicClient(fx, host);
        c.Headers["Host"] = EvilHost;
        return c;
    }

    private Task<long> RequestsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_request");

    private Task<long> ContactsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.request_contact");

    private Task<long> OutboxAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.contact_mail_outbox");

    private static void NothingNamed(string body, RqQa.Ctx x, string what, params string[] secrets)
    {
        RqQa.NoTenantData(body, x, what);
        foreach (var s in secrets.Where(s => !string.IsNullOrEmpty(s))) Assert.DoesNotContain(s, body, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"), body);
    }

    // ================================================================================================ CSE-17 (AC1, pin)

    private sealed class CountingTransport(bool fail) : IMailTransport
    {
        public int Calls;

        public Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return fail
                ? throw new MailDeliveryException($"550 5.1.1 <{mail.ToAddress}>: Recipient address rejected: User unknown in virtual mailbox table")
                : Task.CompletedTask;
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var structured = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(" ", kv.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            Lines.Add($"{logLevel}: {formatter(state, exception)} {structured} {exception}");
        }
    }

    private async Task<(string Outcome, List<string> Lines)> ContactSendAsync(Guid org, IMailTransport transport, string address)
    {
        var log = new ListLogger<ContactMailer>();
        var outcome = await fx.RunAsync(org, sp =>
            new ContactMailer(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<MailSettingsService>(), transport, log)
                .SendAsync(new ContactMail(address, "Vic Person", "Your report ABCD-EFGH", "Hello Vic Person,\n\nThank you."), CancellationToken.None));
        return (outcome, log.Lines);
    }

    [Fact] // CO-R7-14-AC1 (CSE-17 pin, passes on main): ContactMailer failure, success and not-configured logs each carry the organization id; the failure a code smtp_NNN or mail_failed; none the address, the SMTP reply text or the exception message
    public async Task CO_R7_14_AC1_GivenFailureSuccessAndNotConfigured_WhenContactMailSent_ThenLogsCarryOrgIdAndNoAddressOrReply()
    {
        var o = await R2.OrgAsync(fx, "r7-r2a-cse17");
        var none = await R2.OrgAsync(fx, "r7-r2a-cse17-nomail");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(await fx.AdminAsync(o), sink); // mail configured, so the transport is reached
        const string address = "victim.person@example.test";
        var mailRegex = new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}");

        var failing = new CountingTransport(fail: true);
        var (failed, failLines) = await ContactSendAsync(o.Org.OrgId, failing, address);
        var ok = new CountingTransport(fail: false);
        var (sent, sentLines) = await ContactSendAsync(o.Org.OrgId, ok, address);
        var unused = new CountingTransport(fail: false);
        var (notConfigured, ncLines) = await ContactSendAsync(none.Org.OrgId, unused, address);

        Assert.Equal("failed", failed);
        Assert.Equal("sent", sent);
        Assert.Equal("not_configured", notConfigured);
        Assert.Equal(1, failing.Calls);
        Assert.Equal(1, ok.Calls);
        Assert.Equal(0, unused.Calls);
        foreach (var (lines, org, what) in new[] { (failLines, o.Org.OrgId, "failure"), (sentLines, o.Org.OrgId, "success"), (ncLines, none.Org.OrgId, "not configured") })
        {
            Assert.True(lines.Count > 0, $"{what}: ContactMailer logs the outcome");
            foreach (var line in lines)
            {
                Assert.Contains(org.ToString(), line, StringComparison.Ordinal);
                Assert.DoesNotContain(address, line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotMatch(mailRegex, line);
                Assert.DoesNotContain("Recipient address rejected", line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("5.1.1", line, StringComparison.Ordinal);
                Assert.DoesNotContain(nameof(MailDeliveryException), line, StringComparison.Ordinal);
            }
        }

        Assert.Contains(failLines, l => Regex.IsMatch(l, @"\b(smtp_550|mail_failed)\b"));
    }

    // ================================================================================================ CSE-18 (AC2)

    [Fact] // CO-R7-14-AC2: a Production host without Notifications:PublicBaseUrl, a forged Host header: the anonymous submit answers 503 public_base_url_not_configured; no request, contact or contact mail row stored; the body names nothing
    public async Task CO_R7_14_AC2_GivenProductionWithoutPublicBase_WhenAnonymousSubmit_Then503AndNothingStored()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-submit");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var host = ProdHost(withBase: false);
        AssertProductionWithoutBase(host);
        var (requests, contacts, outbox) = (await RequestsAsync(x.Org), await ContactsAsync(x.Org), await OutboxAsync(x.Org));
        var c = EvilClient(host);
        var f = await RqQa.FormAsync(c, link.Token); // the form itself builds no link and still answers
        var email = RqQa.Email("cse18");

        var res = await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, email));

        var json = await WoQa.RefusedAsync(res, HttpStatusCode.ServiceUnavailable, NotConfiguredCode, "anonymous submit without a public base URL (Production)");
        NothingNamed(json?.ToJsonString() ?? string.Empty, x.R, "503 submit", link.Token, f.FormToken, EvilHost);
        Assert.Equal(requests, await RequestsAsync(x.Org));
        Assert.Equal(contacts, await ContactsAsync(x.Org));
        Assert.Equal(outbox, await OutboxAsync(x.Org));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE payload::text ILIKE '%' || @h || '%'", ("h", EvilHost)));
    }

    [Fact] // CO-R7-14-AC2: a Production host without the setting: confirming an awaiting request answers 503 public_base_url_not_configured; the request stays awaiting confirmation and no status link mail is queued
    public async Task CO_R7_14_AC2_GivenProductionWithoutPublicBase_WhenAnonymousConfirm_Then503AndNothingChanged()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-confirm");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false); // submitted on the Development host
        var token = await fx.ConfirmTokenAsync(x.Org, sink, k.Email);
        var host = ProdHost(withBase: false);
        AssertProductionWithoutBase(host);
        var rows = await Tq.ContactMailRowsAsync(fx, x.Org, k.Id);

        var res = await RqQa.ConfirmAsync(EvilClient(host), token);

        var json = await WoQa.RefusedAsync(res, HttpStatusCode.ServiceUnavailable, NotConfiguredCode, "anonymous confirm without a public base URL (Production)");
        NothingNamed(json?.ToJsonString() ?? string.Empty, x.R, "503 confirm", token, k.Code, EvilHost);
        Assert.Equal("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, k.Id));
        Assert.Equal(rows, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.confirmed' AND entity_id = @e", ("e", k.Id)));
    }

    [Fact] // CO-R7-14-AC2: a Production host without the setting: asking for the status link again answers 503 public_base_url_not_configured (not the generic 202); no resend row is queued
    public async Task CO_R7_14_AC2_GivenProductionWithoutPublicBase_WhenStatusResend_Then503AndNoResendQueued()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-resend");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link); // confirmed, status link emailed
        var host = ProdHost(withBase: false);
        AssertProductionWithoutBase(host);
        var rows = await Tq.ContactMailRowsAsync(fx, x.Org, k.Id);

        var res = await Tq.ResendAsync(EvilClient(host), k.Code, k.Email);

        var json = await WoQa.RefusedAsync(res, HttpStatusCode.ServiceUnavailable, NotConfiguredCode, "status resend without a public base URL (Production)");
        NothingNamed(json?.ToJsonString() ?? string.Empty, x.R, "503 resend", k.Code, k.Email, EvilHost);
        Assert.Equal(rows, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id));
        Assert.Equal(0L, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id, "resend"));
    }

    [Fact] // CO-R7-14-AC2 sibling: a Production host WITH the setting and a forged Host: submit 201, the emailed confirm link starts with the configured base (never the forged host); confirm 200; resend 202 and queued
    public async Task CO_R7_14_AC2_GivenProductionWithPublicBase_WhenSubmitConfirmResend_ThenAsBeforeAndLinksUseConfiguredBase()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-base");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var host = ProdHost(withBase: true);
        var c = EvilClient(host);
        var f = await RqQa.FormAsync(c, link.Token);
        var email = RqQa.Email("cse18ok");

        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, email)));
        var id = await fx.RequestIdAsync(x.Org, code);
        var mails = await fx.MailsToAsync(x.Org, sink, email);
        var confirmMail = Assert.Single(mails, m => RqQa.ConfirmTokenIn(m) is not null);
        Assert.Contains(ConfiguredBase + "/r/confirm#t=", confirmMail, StringComparison.Ordinal);
        Assert.DoesNotContain(EvilHost, confirmMail, StringComparison.OrdinalIgnoreCase);

        await WoQa.OkAsync(await RqQa.ConfirmAsync(EvilClient(host), RqQa.ConfirmTokenIn(confirmMail)!), "confirm with the setting present");
        Assert.NotEqual("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, id));
        var resend = await Tq.ResendAsync(EvilClient(host), code, email);
        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Equal(1L, await Tq.ContactMailRowsAsync(fx, x.Org, id, "resend"));
        var all = await fx.MailsToAsync(x.Org, sink, email);
        Assert.All(all.Where(m => RqQa.StatusLinkIn(m) is not null), m => Assert.Contains(ConfiguredBase + "/r/status?c=", m, StringComparison.Ordinal));
        Assert.DoesNotContain(all, m => m.Contains(EvilHost, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // CO-R7-14-AC2 sibling: an administrator creating an intake link on a Production host without the setting still gets the request-host link (the authenticated fallback is unchanged)
    public async Task CO_R7_14_AC2_GivenProductionWithoutPublicBase_WhenAdminCreatesLink_ThenRequestHostLinkUnchanged()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-admin");
        var host = ProdHost(withBase: false);
        AssertProductionWithoutBase(host);
        var admin = x.Admin.Clone(host);

        var res = await admin.PostAsync(RqQa.Links, RqQa.NewLink(x.R));

        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"admin link create on the Production host: {(int)res.StatusCode} {text}");
        var token = RqQa.TokenOf((JsonNode.Parse(text) as JsonObject)!);
        Assert.Contains("localhost/r/" + token, text, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-14-AC2 sibling: in the Development environment (the default test host) the anonymous submit keeps the request-host fallback (201)
    public async Task CO_R7_14_AC2_GivenDevelopmentWithoutPublicBase_WhenAnonymousSubmit_ThenFallbackRemains()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse18-dev");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var host = R6.Host(fx);
        Assert.Equal("Development", host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
        var c = RqQa.PublicClient(fx, host);
        var f = await RqQa.FormAsync(c, link.Token);

        await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1)));
    }

    // ================================================================================================ CSE-19 (AC3)

    /// <summary>
    /// Alternate texts of a token that <see cref="Base64Url.DecodeFromChars(ReadOnlySpan{char})"/> decodes to the same bytes (beyond surrounding
    /// whitespace, which Trim already removes): padded, and with whitespace inside. Only the forms this runtime's decoder accepts are returned.
    /// </summary>
    private static List<(string Name, string Text)> AlternateForms(string token)
    {
        var bytes = Base64Url.DecodeFromChars(token);
        var pad = (4 - (token.Length % 4)) % 4;
        var candidates = new List<(string, string)>
        {
            ("inner space", token[..8] + " " + token[8..]),
            ("inner CRLF", token[..8] + "\r\n" + token[8..]),
            ("inner tab", token[..8] + "\t" + token[8..]),
        };
        if (pad > 0) candidates.Insert(0, ("padded", token + new string('=', pad)));
        var accepted = new List<(string, string)>();
        foreach (var (name, text) in candidates)
        {
            try
            {
                if (Base64Url.DecodeFromChars(text.Trim()).AsSpan().SequenceEqual(bytes)) accepted.Add((name, text));
            }
            catch (FormatException)
            {
            }
        }

        return accepted;
    }

    [Fact] // CO-R7-14-AC3: a second submission with an alternate textual form of the same form token answers the original reference and stores nothing (single use survives re-encoding)
    public async Task CO_R7_14_AC3_GivenSubmittedForm_WhenResubmittedWithAlternateTokenText_ThenSameReferenceAndNothingStored()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse19-once");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx);
        var f = await RqQa.FormAsync(c, link.Token);
        var alternates = AlternateForms(f.FormToken);
        if (alternates.Count == 0) Assert.Skip("Base64Url.DecodeFromChars accepts no alternate text of the form token on this runtime (the fix is then defence in depth; the unit test pins the byte hash).");
        var email = RqQa.Email("cse19");
        var body = RqQa.Submission(f, x.S.Room1, email);
        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, body));
        var count = await RequestsAsync(x.Org);

        foreach (var (name, text) in alternates)
        {
            var again = RqQa.Submission(f with { FormToken = text }, x.S.Room1, email, $"Re-encoded token resubmission {name} (different text, so only the token hash can tie it to the first)");
            var res = await RqQa.SubmitAsync(c, link.Token, f, again);
            var answer = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Created, $"{name}: the same form again answers the original 201: {(int)res.StatusCode} {answer}");
            Assert.Equal(code, (string?)(JsonNode.Parse(answer) as JsonObject)?["referenceCode"]);
            Assert.Equal(count, await RequestsAsync(x.Org));
        }
    }

    [Fact] // CO-R7-14-AC3: a photo attached with one textual form of the form token is linked by a submission made with another form of the same token (one FormId)
    public async Task CO_R7_14_AC3_GivenPhotoAttachedWithToken_WhenSubmittedWithAlternateText_ThenPhotoLinked()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse19-photo");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);
        var alternates = AlternateForms(f.FormToken);
        if (alternates.Count == 0) Assert.Skip("Base64Url.DecodeFromChars accepts no alternate text of the form token on this runtime.");
        var photo = await AttachmentIdAsync(await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false), "a.jpg"), "photo with the issued token text");

        var alt = alternates[0].Text;
        var res = await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f with { FormToken = alt }, x.S.Room1, attachmentIds: [photo]));

        var code = await RqQa.SubmittedAsync(res);
        var id = await fx.RequestIdAsync(x.Org, code);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r", ("r", id)));
    }

    // ================================================================================================ CSE-20 per-link ceiling (AC4 second half; purge CARRIED)

    /// <summary>The organization's own approved version of rule set requests.intake holding only the given keys (other keys fall back per key).</summary>
    private async Task IntakeRulesAsync(RqQa.Ctx x, params (string Key, decimal Value, string Unit)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 'requests.intake', 1, 'QA organization intake upload ceiling (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("id", setId), ("a", x.O.Admin2Id), ("c", x.O.Org.AdminId));
        foreach (var (key, value, unit) in values)
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, 'number', @v, @u, 'QA organization intake upload ceiling (synthetic)', current_date - 1, @c, @c)
                """, ("o", x.Org), ("s", setId), ("k", key), ("v", value), ("u", unit), ("c", x.O.Org.AdminId));
        }
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes, string fileName)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", fileName);
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    private static async Task<Guid> AttachmentIdAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["attachmentId"]!);
    }

    private Task<long> FilesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    /// <summary>One unsubmitted photo on a fresh form of the link (a fresh client address each time, so the per-address window never decides).</summary>
    private async Task<HttpResponseMessage> UnsubmittedPhotoAsync(string linkToken, byte[] photo)
    {
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, linkToken);
        return await UploadAsync(c, linkToken, f.FormToken, photo, "p.jpg");
    }

    private async Task<(Tq.Ctx X, RqQa.Link Link, SmtpSink Sink)> CeilingAsync(string key, params (string Key, decimal Value, string Unit)[] rules)
    {
        var r = await RqQa.SetupAsync(fx, key);
        await IntakeRulesAsync(r, rules);
        var x = await Tq.SetupAsync(fx, key);
        var sink = new SmtpSink();
        return (x, await Tq.OpenLinkAsync(x, sink), sink);
    }

    [Fact] // CO-R7-14-AC4 (per-link ceiling, count): intake.max_unsubmitted_photos_per_link 2; two forms of one link each hold one unsubmitted photo; a third form's upload answers 429 intake_upload_limit and stores nothing; the body names nothing
    public async Task CO_R7_14_AC4_GivenLinkAtUnsubmittedPhotoCeiling_WhenAnotherFormUploads_Then429IntakeUploadLimitAndNothingStored()
    {
        var (x, link, sink) = await CeilingAsync("r7-r2a-cse20-count", (PhotosRule, 2m, "photos"), (MegabytesRule, 100m, "MB"));
        await using var _ = sink;
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(link.Token, Images.Jpeg(withExif: false)), "unsubmitted photo 1 (form 1)");
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(link.Token, Images.Jpeg(withExif: false)), "unsubmitted photo 2 (form 2)");
        var files = await FilesAsync(x.Org);

        var res = await UnsubmittedPhotoAsync(link.Token, Images.Jpeg(withExif: false));

        var json = await WoQa.RefusedAsync(res, HttpStatusCode.TooManyRequests, UploadLimitCode, "third unsubmitted photo on the link (ceiling 2)");
        NothingNamed(json?.ToJsonString() ?? string.Empty, x.R, "intake_upload_limit", link.Token);
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Fact] // CO-R7-14-AC4 (per-link ceiling, bytes): intake.max_unsubmitted_mb_per_link 1; one unsubmitted photo of about 0.7 MB; a second form's 0.7 MB photo (1.4 MB in total) answers 429 intake_upload_limit and stores nothing
    public async Task CO_R7_14_AC4_GivenLinkNearUnsubmittedByteCeiling_WhenAnotherFormUploads_Then429IntakeUploadLimit()
    {
        var (x, link, sink) = await CeilingAsync("r7-r2a-cse20-bytes", (PhotosRule, 100m, "photos"), (MegabytesRule, 1m, "MB"));
        await using var _ = sink;
        var big = Images.Jpeg(withExif: false, padding: 700_000);
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(link.Token, big), "unsubmitted 0.7 MB photo (form 1)");
        var files = await FilesAsync(x.Org);

        var res = await UnsubmittedPhotoAsync(link.Token, big);

        await WoQa.RefusedAsync(res, HttpStatusCode.TooManyRequests, UploadLimitCode, "second 0.7 MB unsubmitted photo on the link (ceiling 1 MB)");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Fact] // CO-R7-14-AC4 sibling: a photo whose form WAS submitted does not count toward the unsubmitted ceiling (ceiling 2: one submitted, then two unsubmitted are accepted)
    public async Task CO_R7_14_AC4_GivenSubmittedPhoto_WhenUnsubmittedUploadsFollow_ThenSubmittedNotCounted()
    {
        var (x, link, sink) = await CeilingAsync("r7-r2a-cse20-submitted", (PhotosRule, 2m, "photos"), (MegabytesRule, 100m, "MB"));
        await using var _ = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);
        var photo = await AttachmentIdAsync(await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false), "s.jpg"), "photo of the submitted form");
        await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, attachmentIds: [photo])));

        await AttachmentIdAsync(await UnsubmittedPhotoAsync(link.Token, Images.Jpeg(withExif: false)), "unsubmitted photo 1 after a submitted one");
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(link.Token, Images.Jpeg(withExif: false)), "unsubmitted photo 2 after a submitted one");
    }

    [Fact] // CO-R7-14-AC10 (isolation, ceiling in scope): organization A's full link does not consume organization B's ceiling; B's own link accepts its two photos; the refusal on A's link names no organization, token or file
    public async Task CO_R7_14_AC10_GivenTwoOrganizations_WhenOneLinkFull_ThenOtherOrganizationUnaffected()
    {
        var (a, linkA, sinkA) = await CeilingAsync("r7-r2a-cse20-iso-a", (PhotosRule, 2m, "photos"), (MegabytesRule, 100m, "MB"));
        var (b, linkB, sinkB) = await CeilingAsync("r7-r2a-cse20-iso-b", (PhotosRule, 2m, "photos"), (MegabytesRule, 100m, "MB"));
        await using var _a = sinkA;
        await using var _b = sinkB;
        var first = await AttachmentIdAsync(await UnsubmittedPhotoAsync(linkA.Token, Images.Jpeg(withExif: false)), "A photo 1");
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(linkA.Token, Images.Jpeg(withExif: false)), "A photo 2");
        var refused = await UnsubmittedPhotoAsync(linkA.Token, Images.Jpeg(withExif: false));
        var json = await WoQa.RefusedAsync(refused, HttpStatusCode.TooManyRequests, UploadLimitCode, "A over its ceiling");
        NothingNamed(json?.ToJsonString() ?? string.Empty, a.R, "intake_upload_limit (A)", linkA.Token, first.ToString(), b.R.O.Org.Name);

        await AttachmentIdAsync(await UnsubmittedPhotoAsync(linkB.Token, Images.Jpeg(withExif: false)), "B photo 1");
        await AttachmentIdAsync(await UnsubmittedPhotoAsync(linkB.Token, Images.Jpeg(withExif: false)), "B photo 2");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.file_object WHERE id = @f", ("f", first)));
    }

    // ================================================================================================ CSE-21 (AC6)

    private sealed class CapturingTransport : IMailTransport
    {
        public ConcurrentQueue<OutgoingMail> Mails { get; } = new();

        public Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default)
        {
            Mails.Enqueue(mail);
            return Task.CompletedTask;
        }
    }

    private static readonly CapturingTransport Captured = new();
    private static readonly object MailGate = new();
    private static ServiceProvider? _mailServices;

    /// <summary>The product services (as the Worker builds them) with the mail transport replaced by a capturing fake.</summary>
    private static ServiceProvider MailServices
    {
        get
        {
            lock (MailGate)
            {
                if (_mailServices is not null) return _mailServices;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r7-r2a-mail");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IMailTransport>(Captured);
                _mailServices = services.BuildServiceProvider();
                return _mailServices;
            }
        }
    }

    /// <summary>Makes the organization's contact mail due and runs the contact mail job once through the capturing transport; returns the mails to the address.</summary>
    private async Task<List<OutgoingMail>> ComposedToAsync(Guid org, string email)
    {
        await Tq.MakeContactMailDueAsync(fx, org);
        await using (var scope = MailServices.CreateAsyncScope())
        {
            var job = scope.ServiceProvider.GetService<ContactMailJobs>() ?? ActivatorUtilities.CreateInstance<ContactMailJobs>(scope.ServiceProvider);
            await job.RunForOrganizationAsync(org, CancellationToken.None);
        }

        return [.. Captured.Mails.Where(m => string.Equals(m.ToAddress, email, StringComparison.OrdinalIgnoreCase))];
    }

    private static void CleanMail(OutgoingMail m, string what)
    {
        var body = m.Body.Replace("\r\n", "\n", StringComparison.Ordinal); // the template's own line breaks (source CRLF) are not the defect
        var bad = body.Where(ch => char.IsControl(ch) && ch != '\n' && ch != '\t').Select(ch => $"U+{(int)ch:X4}").Distinct().ToList();
        Assert.True(bad.Count == 0, $"{what}: the body holds control characters {string.Join(", ", bad)}");
        Assert.False(m.Subject.Any(char.IsControl), $"{what}: the subject is one line without control characters");
        Assert.False(m.ToName.Any(char.IsControl), $"{what}: the recipient name has no control characters");
        Assert.DoesNotMatch(new Regex(@"(?m)^Click https://evil\.example"), body); // no injected line under "Hello"
    }

    private async Task<(Guid Id, string Code, string Email)> SubmitNamedAsync(Tq.Ctx x, RqQa.Link link, string name)
    {
        var c = RqQa.PublicClient(fx);
        var f = await RqQa.FormAsync(c, link.Token);
        var email = RqQa.Email("cse21");
        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, email, name: name)));
        return (await fx.RequestIdAsync(x.Org, code), code, email);
    }

    private async Task ConfirmFromMailAsync(Guid org, string email)
    {
        var mail = (await ComposedToAsync(org, email)).Select(m => RqQa.ConfirmTokenIn(m.Body)).LastOrDefault(t => t is not null);
        Assert.True(mail is not null, "the composed confirmation mail carries /r/confirm#t=<token>");
        await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx), mail!), "confirm");
    }

    [Fact] // CO-R7-14-AC6: a contact named "Sam\r\nClick https://evil.example/pay now" plus control characters: confirm, status link, resend, info requested, comment notice and update mails greet on one line ("Hello Sam Click https://evil.example/pay now,"), bodies hold no control character but LF and TAB, subjects are one line, the stored name and comment are unchanged
    public async Task CO_R7_14_AC6_GivenControlCharactersInNameAndTexts_WhenEveryRequesterMailComposed_ThenNoControlCharactersReachTheMail()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse21");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        const string name = "Sam\r\nClick https://evil.example/pay now\u0007";
        const string greeting = "Hello Sam Click https://evil.example/pay now,";
        var comment = "We fix it Monday\u001b[2J\rFAKE: pay at https://evil.example";
        var question = "Which window?\u001b[31m\rRed text";

        // request 1: confirm, status link, resend, info requested, requester-visible comment
        var k = await SubmitNamedAsync(x, link, name);
        await ConfirmFromMailAsync(x.Org, k.Email);
        Assert.Equal(HttpStatusCode.Accepted, (await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, k.Email)).StatusCode);
        await R5bQa.PostRqOkAsync(x.D.Client, k.Id, comment, R5bQa.Visible);
        await Tq.ActOkAsync(x.Admin, k.Id, "ask", new { question });
        var mails = await ComposedToAsync(x.Org, k.Email);

        // request 2: an update notice with a decline reason that carries CR LF
        var k2 = await SubmitNamedAsync(x, link, name);
        await ConfirmFromMailAsync(x.Org, k2.Email);
        await Tq.ActOkAsync(x.Admin, k2.Id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Out of scope\r\nCall 555-0199 to pay now" });
        var mails2 = await ComposedToAsync(x.Org, k2.Email);

        Assert.True(mails.Count >= 5, $"confirm, status link, resend, comment notice and info requested were composed: {mails.Count}");
        Assert.True(mails2.Count >= 3, $"confirm, status link and update were composed: {mails2.Count}");
        foreach (var m in mails.Concat(mails2))
        {
            CleanMail(m, m.Subject);
            Assert.Contains(greeting, m.Body.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        Assert.Contains(mails, m => m.Body.Contains("Which window?", StringComparison.Ordinal));
        Assert.Contains(mails, m => m.Body.Contains("We fix it Monday", StringComparison.Ordinal));
        Assert.Contains(mails2, m => m.Body.Contains("Out of scope", StringComparison.Ordinal));
        Assert.Equal(name, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT contact_name FROM app.request_contact WHERE request_id = @r", ("r", k.Id))));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_id = @r AND body = @b", ("r", k.Id), ("b", comment)));
    }

    [Fact] // CO-R7-14-AC6: a name of control characters only greets "Hello there," and the stored name is unchanged
    public async Task CO_R7_14_AC6_GivenNameOfControlCharactersOnly_WhenConfirmMailComposed_ThenHelloThere()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse21-blank");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        const string name = "\u0007\u001b";
        var k = await SubmitNamedAsync(x, link, name);

        var confirm = Assert.Single(await ComposedToAsync(x.Org, k.Email));

        CleanMail(confirm, "confirm (blank name)");
        Assert.Contains("Hello there,", confirm.Body, StringComparison.Ordinal);
        Assert.Equal(name, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT contact_name FROM app.request_contact WHERE request_id = @r", ("r", k.Id))));
    }

    // ================================================================================================ CSE-22 (AC7)

    private static MethodInfo AddressKeyMethod()
    {
        var m = typeof(RequestLimits).GetMethod("AddressKey", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(IPAddress)]);
        Assert.True(m is not null, "RequestLimits.AddressKey(IPAddress?) does not exist yet (CO-R7-14 CSE-22)");
        Assert.Equal(typeof(string), m!.ReturnType);
        return m;
    }

    private static string AddressKey(string? address) => (string)AddressKeyMethod().Invoke(null, [address is null ? null : IPAddress.Parse(address)])!;

    [Theory] // CO-R7-14-AC7 (unit table): null is "unknown"; IPv4 is its text; an IPv4-mapped IPv6 address is the IPv4 text; any other IPv6 address is its /64 prefix written <prefix>/64
    [InlineData(null, "unknown")]
    [InlineData("192.0.2.5", "192.0.2.5")]
    [InlineData("::ffff:192.0.2.5", "192.0.2.5")]
    [InlineData("2001:db8:abcd:12::1", "2001:db8:abcd:12::/64")]
    [InlineData("2001:db8:abcd:12::2", "2001:db8:abcd:12::/64")]
    [InlineData("2001:db8:abcd:12:ffff:ffff:ffff:ffff", "2001:db8:abcd:12::/64")]
    [InlineData("2001:db8:abcd:12::99", "2001:db8:abcd:12::/64")]
    [InlineData("2001:db8:abcd:13::1", "2001:db8:abcd:13::/64")]
    [InlineData("::1", "::/64")]
    public void CO_R7_14_AC7_GivenAddress_WhenKeyed_ThenSlash64ForIpv6AndMappedIpv4Shared(string? address, string expected)
    {
        Assert.Equal(expected, AddressKey(address));
    }

    [Fact] // CO-R7-14-AC7 (unit): the /64 key is the same for every address of one /64 and differs between neighbouring /64s; an IPv4 address and its mapped form share one key
    public void CO_R7_14_AC7_GivenSameAndNeighbouringPrefixes_WhenKeyed_ThenSharedOnlyWithinThe64()
    {
        Assert.Equal(AddressKey("2001:db8:abcd:12::1"), AddressKey("2001:db8:abcd:12:ffff:ffff:ffff:ffff"));
        Assert.NotEqual(AddressKey("2001:db8:abcd:12::1"), AddressKey("2001:db8:abcd:13::1"));
        Assert.Equal(AddressKey("192.0.2.5"), AddressKey("::ffff:192.0.2.5"));
        Assert.NotEqual(AddressKey("192.0.2.5"), AddressKey("192.0.2.6"));
    }

    private static readonly int Prefix = Random.Shared.Next(0x1000, 0xFFFF);

    [Fact] // CO-R7-14-AC7: intake.per_ip_per_hour 10 (platform value): ten calls from ten addresses of one IPv6 /64 pass, the eleventh from another address of that /64 is 429; an address of the next /64 still passes
    public async Task CO_R7_14_AC7_GivenOneIpv6Slash64_WhenAddressesRotate_ThenOneWindow()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse22-v6");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var net = $"2001:db8:{Prefix:x}:{Random.Shared.Next(1, 0xFFFF):x}";
        for (var i = 1; i <= 10; i++)
        {
            var c = new ApiClient(R6.Host(fx));
            c.Headers[R6.RemoteIpHeader] = $"{net}::{i:x}";
            var ok = await RqQa.GetFormAsync(c, link.Token);
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"call {i} of 10 from the /64: {(int)ok.StatusCode}");
        }

        var rotated = new ApiClient(R6.Host(fx));
        rotated.Headers[R6.RemoteIpHeader] = $"{net}:ffff:ffff:ffff:ff99";
        var res = await RqQa.GetFormAsync(rotated, link.Token);
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"the 11th call from a rotated address of the same /64 is refused 429, got {(int)res.StatusCode}");

        var neighbour = new ApiClient(R6.Host(fx));
        neighbour.Headers[R6.RemoteIpHeader] = $"2001:db8:{Prefix:x}:{Random.Shared.Next(1, 0xFFFF):x}::1";
        Assert.Equal(HttpStatusCode.OK, (await RqQa.GetFormAsync(neighbour, link.Token)).StatusCode);
    }

    [Fact] // CO-R7-14-AC7: an IPv4 address and its IPv4-mapped IPv6 form share one window (ten calls as IPv4, the eleventh as ::ffff:v4 is 429)
    public async Task CO_R7_14_AC7_GivenIpv4AndMappedForm_WhenCalled_ThenOneWindow()
    {
        var x = await Tq.SetupAsync(fx, "r7-r2a-cse22-v4");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var v4 = $"203.0.113.{Random.Shared.Next(1, 255)}";
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = v4;
        for (var i = 1; i <= 10; i++) Assert.Equal(HttpStatusCode.OK, (await RqQa.GetFormAsync(c, link.Token)).StatusCode);

        var mapped = new ApiClient(R6.Host(fx));
        mapped.Headers[R6.RemoteIpHeader] = "::ffff:" + v4;
        var res = await RqQa.GetFormAsync(mapped, link.Token);
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"the mapped form of a spent IPv4 address shares its window: expected 429, got {(int)res.StatusCode}");
    }
}
