using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a public intake (WRQ-02 AC1-AC4, WRQ-04 AC1-AC3, WRQ-12 AC5 server half, MOB-03 AC2; spec 4.4 T1/T4, 7.1-7.6;
/// contract F21, F22, F25, F27, F29 and section 3). Synthetic data only; tokens are never printed.
/// Not here: rate limits (IntakeRateLimitTests), attachments (AnonymousAttachmentTests), link lifecycle (IntakeLinkTests).
/// Expired form token: the lifetime is rule data of at least 5 minutes, so expiry is proven at unit level (FormTokenTests);
/// here a tampered token stands for "not a valid token" (same code form_token_invalid).
/// Spam and withdrawn-before-confirm status misses (F29) need transitions of later rounds (T17, T19/T20 job) and are not
/// set up here (persisted edge state is Database Engineer data setup).
/// </summary>
public sealed class PublicIntakeTests(TestDatabase fx)
{
    // ============================================================================ AC1: form, submit, confirm, status

    [Fact] // WRQ-02-AC1 / R-2 (7.1, 7.2): the form answer before submit carries the notice, in-scope location labels and a form token, and no tenant or site name
    public async Task WRQ02_AC1_GivenEnabledLink_WhenFormLoaded_ThenNoticeScopeLabelsTokenAndNoTenantData()
    {
        var x = await SetupAsync(fx, "r2a-pub-form");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);

        var res = await GetFormAsync(PublicClient(fx), link.Token);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET form: {(int)res.StatusCode} {text}");
        var form = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal("open", (string?)form["status"]);
        Assert.Contains("not for emergencies", (string?)form["emergencyNotice"] ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace((string?)form["formToken"]));
        Assert.Null(form["siteName"]); // show_site_name is off by default
        var labels = form["locations"]!.AsArray().Select(l => (string?)l!["label"] ?? string.Empty).ToList();
        Assert.Contains(labels, l => l.Contains("Room 1", StringComparison.Ordinal));
        Assert.Contains(labels, l => l.Contains("Room 2", StringComparison.Ordinal));
        Assert.All(form["locations"]!.AsArray(), l => Assert.True(Guid.TryParse((string?)l!["id"], out _)));
        NoTenantData(text, x, "GET form", "Main Plant", "Transfer pump", "Boiler feed");
        Assert.DoesNotContain(x.S.Site2Room.ToString(), text, StringComparison.Ordinal);
    }

    [Fact] // WRQ-02-AC1 (show_site_name): the site name is shown only when the link says so
    public async Task WRQ02_AC1_GivenShowSiteName_WhenFormLoaded_ThenSiteNamePresent()
    {
        var x = await SetupAsync(fx, "r2a-pub-site");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, showSiteName: true));
        var form = await FormAsync(PublicClient(fx), link.Token);
        Assert.Equal("Main Plant", (string?)form.Json["siteName"]);
        NoTenantData(form.Json.ToJsonString(), x, "GET form with site name");
    }

    [Fact] // WRQ-02-AC1 / T1 / T4 / F25 / F29: submit -> 201 {referenceCode} only, Awaiting confirmation, confirmation email without the description; confirm -> New; status link works
    public async Task WRQ02_AC1_GivenValidSubmission_WhenSubmittedAndConfirmed_ThenAwaitingThenNewWithAuditAndStatusLink()
    {
        var x = await SetupAsync(fx, "r2a-pub-ac1");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, hold: false));
        var email = Email("ac1");
        var description = $"Grinding noise from the hand dryer {Guid.NewGuid():N}"[..44];
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var res = await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1, email: email.ToUpperInvariant(), description: description, urgency: "urgent"));

        var text = await res.Content.ReadAsStringAsync();
        var code = await SubmittedAsync(res);
        var answer = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal(["referenceCode"], answer.Select(p => p.Key).ToArray()); // 201 returns the reference code only
        var id = await fx.RequestIdAsync(x.Org, code);
        Assert.Equal("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal("link", await fx.RequestColumnAsync(x.Org, id, "source"));
        Assert.Equal(description, await fx.RequestColumnAsync(x.Org, id, "submitted_description"));
        Assert.Equal("urgent", await fx.RequestColumnAsync(x.Org, id, "suggested_urgency"));
        Assert.Equal(link.Id.ToString(), await fx.RequestColumnAsync(x.Org, id, "intake_link_id"));
        Assert.Equal(x.Site.ToString(), await fx.RequestColumnAsync(x.Org, id, "site_id"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_contact WHERE contact_email = @e", ("e", email))); // stored lower-cased
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.submitted", id));
        var audit = await fx.AuditTextAsync(x.Org, "requests.request.submitted", id);
        Assert.DoesNotContain(email, audit, StringComparison.OrdinalIgnoreCase); // never the email in clear (4.5)
        Assert.DoesNotContain(link.Token, audit, StringComparison.Ordinal);

        var mails = await fx.MailsToAsync(x.Org, sink, email);
        var confirmMail = Assert.Single(mails);
        var confirmToken = ConfirmTokenIn(confirmMail);
        Assert.False(string.IsNullOrEmpty(confirmToken), "the confirmation email carries /r/confirm#t=<token>");
        Assert.DoesNotContain(description, confirmMail, StringComparison.Ordinal); // email bodies never contain the description (F25)
        Assert.DoesNotContain("/r/confirm/", confirmMail, StringComparison.Ordinal); // the token only in the fragment
        // F25: the confirm token is stored only as its SHA-256 hash (no column of the request or contact rows holds it in clear)
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_contact rc WHERE row_to_json(rc)::text LIKE '%' || @t || '%'", ("t", confirmToken!)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request wr WHERE row_to_json(wr)::text LIKE '%' || @t || '%'", ("t", confirmToken!)));

        var confirmed = await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), confirmToken!), "confirm");
        Assert.Equal(code, (string?)confirmed["referenceCode"]);
        Assert.Equal("received", (string?)confirmed["status"]);
        Assert.False((bool?)confirmed["alreadyConfirmed"] ?? true);
        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.confirmed", id));

        // after confirm the contact gets the status link (code + token in the fragment); the status view answers
        var statusMail = (await fx.MailsToAsync(x.Org, sink, email)).Select(StatusLinkIn).FirstOrDefault(s => s is not null);
        Assert.True(statusMail is not null, "a status link /r/status?c=<code>#t=<token> was emailed after confirmation");
        Assert.Equal(Bare(code), Bare(statusMail!.Value.Code));
        var status = await StatusAsync(PublicClient(fx), code, statusMail.Value.Token);
        var statusText = await status.Content.ReadAsStringAsync();
        Assert.True(status.StatusCode == HttpStatusCode.OK, $"status lookup: {(int)status.StatusCode} {statusText}");
        Assert.Contains(code, statusText, StringComparison.Ordinal);
        Assert.Matches("Received|Under review", statusText); // spec 11: New -> Received / Under review
        Assert.Contains("Room 1", statusText, StringComparison.Ordinal);
        Assert.DoesNotContain(email, statusText, StringComparison.OrdinalIgnoreCase);
        NoTenantData(statusText, x, "status view");
    }

    [Fact] // WRQ-12-AC2 second half / T4 held: an unknown contact on a link that holds unknown contacts lands in Held on confirmation (held_reason unknown_contact)
    public async Task WRQ12_AC2_GivenHoldUnknownContacts_WhenUnknownContactConfirms_ThenHeldWithAudit()
    {
        var x = await SetupAsync(fx, "r2a-pub-held");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, hold: true));
        var email = Email("held");
        var (code, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, email);
        var id = await fx.RequestIdAsync(x.Org, code);

        var confirmed = await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(x.Org, sink, email)), "confirm held");
        Assert.Equal("held", (string?)confirmed["status"]);
        Assert.Equal("held", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal("unknown_contact", await fx.RequestColumnAsync(x.Org, id, "held_reason"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.confirmed", id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.held", id));
    }

    [Fact] // T1 safety: a safety-flagged anonymous submission skips Awaiting confirmation and is New at once (R-13), still asked to confirm by email
    public async Task WRQ02_T1_GivenSafetyFlag_WhenSubmitted_ThenNewAtOnceAndConfirmationStillSent()
    {
        var x = await SetupAsync(fx, "r2a-pub-safety");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var email = Email("safety");
        var (code, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, email, safety: true);
        var id = await fx.RequestIdAsync(x.Org, code);
        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal("true", await fx.RequestColumnAsync(x.Org, id, "safety_flag"));
        Assert.False(string.IsNullOrEmpty(await fx.ConfirmTokenAsync(x.Org, sink, email)));
    }

    // ============================================================================ AC2: phone alone

    [Theory] // WRQ-02-AC2 (D8): a phone number alone (email missing or blank) is refused with contact_email_required; nothing stored, nothing mailed
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WRQ02_AC2_GivenPhoneOnly_WhenSubmitted_ThenContactEmailRequiredAndNothingStored(string? email)
    {
        var x = await SetupAsync(fx, "r2a-pub-ac2");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var before = await fx.RequestCountAsync(x.Org);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var body = Submission(f, x.S.Room1, phone: "+1 555 0100");
        body["contactEmail"] = email;

        var res = await SubmitAsync(c, link.Token, f, body);

        var json = await WoQa.RefusedAsync(res, (HttpStatusCode)422, "contact_email_required", "phone alone");
        Assert.Matches("(?i)email", json!.ToJsonString());
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
        await fx.MakeOutboxDueAsync(x.Org);
        await fx.DeliverAsync(x.Org);
        Assert.DoesNotContain(sink.Messages, m => m.Data.Contains("/r/confirm", StringComparison.Ordinal));
    }

    [Theory] // checklist floor (spec 4.1, 4.3): missing or malformed fields are field errors (422) and nothing is stored
    [InlineData("description", "")]
    [InlineData("description", "   ")]
    [InlineData("description", "2001")]
    [InlineData("contactName", "")]
    [InlineData("contactName", "101")]
    [InlineData("contactEmail", "not-an-email")]
    [InlineData("locationId", null)]
    [InlineData("suggestedUrgency", "critical")]
    public async Task WRQ02_Validation_GivenBadField_WhenSubmitted_Then422AndNothingStored(string field, string? value)
    {
        var x = await SetupAsync(fx, "r2a-pub-valid");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var before = await fx.RequestCountAsync(x.Org);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var body = Submission(f, x.S.Room1);
        body[field] = value switch
        {
            "2001" => new string('a', 2001),
            "101" => new string('n', 101),
            _ => value,
        };

        var res = await SubmitAsync(c, link.Token, f, body);

        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"{field}={value}: expected 422, got {(int)res.StatusCode}: {text}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // checklist floor: a malformed (non-JSON) submission is refused (400/415/422) and nothing stored
    public async Task WRQ02_Validation_GivenMalformedPayload_WhenSubmitted_ThenRefusedAndNothingStored()
    {
        var x = await SetupAsync(fx, "r2a-pub-valid");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var before = await fx.RequestCountAsync(x.Org);
        var res = await PublicClient(fx).SendAsync(HttpMethod.Post, $"{Public}/intake/{link.Token}/requests", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        Assert.True((int)res.StatusCode is 400 or 415 or 422, $"malformed body: {(int)res.StatusCode}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // ============================================================================ AC3: confirm twice

    [Fact] // WRQ-02-AC3: the confirmation link used twice says already confirmed, same reference, no second request, one confirmed audit
    public async Task WRQ02_AC3_GivenConfirmedRequest_WhenLinkUsedAgain_ThenAlreadyConfirmedAndNothingNew()
    {
        var x = await SetupAsync(fx, "r2a-pub-ac3");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, hold: false));
        var email = Email("twice");
        var (code, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, email);
        var id = await fx.RequestIdAsync(x.Org, code);
        var token = await fx.ConfirmTokenAsync(x.Org, sink, email);
        await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), token), "first confirm");
        var count = await fx.RequestCountAsync(x.Org);

        var again = await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), token), "second confirm");

        Assert.True((bool?)again["alreadyConfirmed"] == true, again.ToJsonString());
        Assert.Equal(code, (string?)again["referenceCode"]);
        Assert.Equal(count, await fx.RequestCountAsync(x.Org));
        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.confirmed", id));
    }

    [Fact] // T4 guard: an unknown or tampered confirmation token changes nothing and answers a generic 404 (no hint which part was wrong)
    public async Task WRQ02_AC3_GivenUnknownConfirmToken_WhenPosted_ThenGeneric404()
    {
        var res = await ConfirmAsync(PublicClient(fx), "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    // ============================================================================ AC4: status lookup discloses nothing

    [Fact] // WRQ-02-AC4 / F29 / spec 20.2: unknown code, valid code with a wrong token, valid code with another org's token, valid code with no token -> one identical 404 not_found (traceId aside)
    public async Task WRQ02_AC4_GivenStatusMisses_WhenLookedUp_ThenOneIdenticalGenericAnswer()
    {
        var a = await SetupAsync(fx, "r2a-pub-ac4a");
        var b = await SetupAsync(fx, "r2a-pub-ac4b");
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        var linkA = await EnabledLinkAsync(a, sinkA, NewLink(a, hold: false));
        var linkB = await EnabledLinkAsync(b, sinkB, NewLink(b, hold: false));
        var emailA = Email("ac4a");
        var emailB = Email("ac4b");
        var (codeA, _) = await SubmitOkAsync(fx, linkA.Token, a.S.Room1, emailA);
        var (codeB, _) = await SubmitOkAsync(fx, linkB.Token, b.S.Room1, emailB);
        await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(a.Org, sinkA, emailA)), "confirm A");
        await WoQa.OkAsync(await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(b.Org, sinkB, emailB)), "confirm B");
        var statusA = (await fx.MailsToAsync(a.Org, sinkA, emailA)).Select(StatusLinkIn).First(s => s is not null)!.Value;
        var statusB = (await fx.MailsToAsync(b.Org, sinkB, emailB)).Select(StatusLinkIn).First(s => s is not null)!.Value;

        // control: the right pair answers
        Assert.Equal(HttpStatusCode.OK, (await StatusAsync(PublicClient(fx), codeA, statusA.Token)).StatusCode);

        var misses = new (string What, string Code, string Token)[]
        {
            ("unknown code", "ZZZZ-ZZZZ", statusA.Token),
            ("wrong token", codeA, statusA.Token[..^4] + (statusA.Token.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA")),
            ("other organization's token", codeA, statusB.Token),
            ("other organization's code with this token", codeB, statusA.Token),
            ("no token", codeA, string.Empty),
        };
        var bodies = new List<string>();
        var times = new List<long>();
        foreach (var (what, code, token) in misses)
        {
            var sw = Stopwatch.StartNew();
            var res = await StatusAsync(PublicClient(fx), code, token);
            times.Add(sw.ElapsedMilliseconds);
            var body = await NeutralBodyAsync(res);
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{what}: expected 404, got {(int)res.StatusCode}: {body}");
            Assert.Contains("not_found", body, StringComparison.Ordinal);
            Assert.Contains(NotFoundText, body, StringComparison.Ordinal);
            NoTenantData(body, a, what);
            bodies.Add(body);
        }

        Assert.All(bodies, body => Assert.Equal(bodies[0], body)); // byte-identical apart from traceId
        Assert.True(times.Max() - times.Min() < 750, $"the generic answers come after the same fixed delay: {string.Join(", ", times)} ms");
    }

    // ============================================================================ bot controls (7.4, F22)

    [Fact] // F22 / MOB-08 (7.5): the same form token submitted twice returns the same 201 body (same reference), one request, one confirmation email
    public async Task WRQ12_F22_GivenSameFormToken_WhenSubmittedTwice_ThenSameAnswerOneRequestOneEmail()
    {
        var x = await SetupAsync(fx, "r2a-pub-replay");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var email = Email("replay");
        var before = await fx.RequestCountAsync(x.Org);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var body = Submission(f, x.S.Room1, email);

        var first = await SubmitAsync(c, link.Token, f, body);
        var firstText = await first.Content.ReadAsStringAsync();
        var second = await SubmitAsync(c, link.Token, f, body);
        var secondText = await second.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(firstText, secondText);
        Assert.Equal(before + 1, await fx.RequestCountAsync(x.Org));
        Assert.Single(await fx.MailsToAsync(x.Org, sink, email), m => ConfirmTokenIn(m) is not null);
    }

    [Theory] // WRQ-12-AC5 / 7.4: honeypot filled, too fast, a token of another link, or a tampered token -> 422 form_token_invalid (one code for every bot signal); nothing stored
    [InlineData("honeypot")]
    [InlineData("too fast")]
    [InlineData("other link")]
    [InlineData("tampered")]
    public async Task WRQ12_AC5_GivenBotSignal_WhenSubmitted_ThenFormTokenInvalidAndNothingStored(string signal)
    {
        var x = await SetupAsync(fx, "r2a-pub-bot");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var other = signal == "other link" ? await EnabledLinkAsync(x, sink) : null;
        var before = await fx.RequestCountAsync(x.Org);
        var c = PublicClient(fx);
        var f = await FormAsync(c, other?.Token ?? link.Token);
        var body = Submission(f, x.S.Room1);
        if (signal == "honeypot") body["website"] = "http://spam.example.test";
        if (signal == "tampered") body["formToken"] = f.FormToken[..^3] + (f.FormToken.EndsWith("abc", StringComparison.Ordinal) ? "xyz" : "abc");

        var res = await SubmitAsync(c, link.Token, f, body, wait: signal != "too fast");

        var json = await WoQa.RefusedAsync(res, (HttpStatusCode)422, "form_token_invalid", signal);
        Assert.DoesNotContain("honeypot", json!.ToJsonString(), StringComparison.OrdinalIgnoreCase); // the refusal does not say which bot control fired
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // WRQ-12-AC5 "without data loss": a too-fast post is refused, and the same form token sent again after the minimum time succeeds (assumption: a refusal does not use the token up)
    public async Task WRQ12_AC5_GivenTooFastPost_WhenRetriedAfterMinimumTime_ThenAccepted()
    {
        var x = await SetupAsync(fx, "r2a-pub-fast");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var body = Submission(f, x.S.Room1);
        await WoQa.RefusedAsync(await SubmitAsync(c, link.Token, f, body, wait: false), (HttpStatusCode)422, "form_token_invalid", "too fast");
        await SubmittedAsync(await SubmitAsync(c, link.Token, f, body));
    }

    // ============================================================================ neutral page (MOB-03-AC2, WRQ-12-AC1)

    [Fact] // MOB-03-AC2 / 5.3 / spec 20.1: an unknown, a disabled and a rotated (retired) token answer the identical neutral 404 on GET form and on submit; nothing stored
    public async Task MOB03_AC2_GivenUnknownDisabledRetiredTokens_WhenOpenedOrPosted_ThenIdenticalNeutralAnswerAndNothingStored()
    {
        var x = await SetupAsync(fx, "r2a-pub-neutral");
        await using var sink = new SmtpSink();
        var disabled = await CreateLinkAsync(x.Admin, NewLink(x)); // created disabled (L1)
        var rotated = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx);
        var oldForm = await FormAsync(c, rotated.Token); // a form token issued before the rotation
        var rot = await ActAsync(x.Admin, rotated.Id, "rotate", new() { ["reason"] = "Poster photographed" });
        Assert.True(rot.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate: {(int)rot.StatusCode} {await rot.Content.ReadAsStringAsync()}");
        var before = await fx.RequestCountAsync(x.Org);

        var bodies = new List<string>();
        foreach (var (what, token) in new[] { ("unknown", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_')), ("disabled", disabled.Token), ("retired", rotated.Token) })
        {
            var get = await GetFormAsync(PublicClient(fx), token);
            var body = await NeutralAsync(get, $"GET form {what}");
            NoTenantData(body, x, what, "Main Plant");
            bodies.Add(body);
            var post = await SubmitAsync(c, token, oldForm, Submission(oldForm, x.S.Room1));
            bodies.Add(await NeutralAsync(post, $"submit {what}"));
        }

        Assert.All(bodies, b => Assert.Equal(bodies[0], b));
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // ============================================================================ WRQ-04 scope and asset codes

    [Fact] // WRQ-04-AC2 (R-2): a link scoped to Room 1 lists only Room 1; a post with Room 2 or another site's room is refused and nothing stored
    public async Task WRQ04_AC2_GivenScopedLink_WhenOutOfScopeLocationPosted_ThenOnlyScopeListedAndPostRefused()
    {
        var x = await SetupAsync(fx, "r2a-pub-scope");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, scope: x.S.Room1));
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var labels = f.Json["locations"]!.AsArray().Select(l => (string?)l!["label"] ?? string.Empty).ToList();
        Assert.Contains(labels, l => l.Contains("Room 1", StringComparison.Ordinal));
        Assert.DoesNotContain(labels, l => l.Contains("Room 2", StringComparison.Ordinal));
        Assert.DoesNotContain(x.S.Room2.ToString(), f.Json.ToJsonString(), StringComparison.Ordinal);
        var before = await fx.RequestCountAsync(x.Org);

        foreach (var loc in new[] { x.S.Room2, x.S.Site2Room, Guid.NewGuid() })
        {
            var cc = PublicClient(fx);
            var ff = await FormAsync(cc, link.Token);
            var res = await SubmitAsync(cc, link.Token, ff, Submission(ff, loc));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True((int)res.StatusCode is 422 or 404, $"out-of-scope location: expected 422, got {(int)res.StatusCode}: {text}");
            NoTenantData(text, x, "out-of-scope refusal", "Room 2");
        }

        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // SF-19 (Developer ruling on QA finding 2): short codes repeat across tenants, so the asset lookup is scoped by the link token:
    // GET /public/intake/{token}/assets/{code} (short code or tag) -> {assetId, label, locationId} only when the asset is inside
    // the link's scope and not retired; otherwise 404 {code:"not_found"} with one identical body for unknown, retired, out of
    // scope and other-organization codes. The old GET /public/assets/{shortCode}/report-link is dropped.

    private static Task<HttpResponseMessage> AssetLookupAsync(ApiClient c, string token, string code) =>
        c.GetAsync($"{Public}/intake/{token}/assets/{Uri.EscapeDataString(code)}");

    [Theory] // WRQ-04-AC1 / SF-19: an in-scope asset found by short code or by tag answers exactly {assetId, label, locationId}; a typed code is stored on the request
    [InlineData("shortCode")]
    [InlineData("tag")]
    public async Task WRQ04_AC1_GivenInScopeAssetCode_WhenLookedUpThroughLink_ThenAssetFieldsOnlyAndStoredOnSubmit(string field)
    {
        var x = await SetupAsync(fx, "r2a-pub-asset");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var code = (string)(await R4Assets.DetailAsync(x.Admin, x.W.PlainAsset))[field]!;

        var json = await WoQa.OkAsync(await AssetLookupAsync(PublicClient(fx), link.Token, code), "asset lookup");
        Assert.Equal(["assetId", "label", "locationId"], json.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(x.W.PlainAsset.ToString(), (string?)json["assetId"]);
        Assert.Equal(x.S.Room1.ToString(), (string?)json["locationId"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)json["label"]));
        NoTenantData(json.ToJsonString(), x, "asset lookup");

        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var reference = await SubmittedAsync(await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1, assetCode: code)));
        Assert.Equal(x.W.PlainAsset.ToString(), await fx.RequestColumnAsync(x.Org, await fx.RequestIdAsync(x.Org, reference), "asset_id"));
    }

    [Fact] // WRQ-04-AC3 / R-2 / SF-19: unknown, retired, out-of-scope (other room, other site) and another organization's asset codes all answer one identical 404 not_found; nothing about the asset, site or tenant
    public async Task WRQ04_AC3_GivenUnknownRetiredOutOfScopeOrForeignCode_WhenLookedUp_ThenOneIdenticalNotFound()
    {
        var x = await SetupAsync(fx, "r2a-pub-asset-miss");
        var b = await SetupAsync(fx, "r2a-pub-asset-miss-b");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink, NewLink(x, scope: x.S.Room1)); // scope: Room 1 only
        var room2 = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room2, "Room two blower", WoQa.Tag("R")));
        var retired = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, "Old dryer", WoQa.Tag("O")));
        var retireReason = await R4Assets.ListValueAsync(fx, x.Org, "Retirement reason", "scrapped");
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{retired}/retire",
            new { reasonValueId = retireReason, reasonText = "Scrapped", effectiveAt = (DateTimeOffset?)null, backdateReason = (string?)null, children = (string?)null, rowVersion = await R4Assets.RowVersionAsync(x.Admin, retired) }));

        async Task<string> TagOf(ApiClient admin, Guid asset) => (string)(await R4Assets.DetailAsync(admin, asset))["tag"]!;
        var cases = new (string What, string Code)[]
        {
            ("unknown", "NO-SUCH-TAG-9"),
            ("retired", await TagOf(x.Admin, retired)),
            ("out of scope room", await TagOf(x.Admin, room2)),
            ("other site", await TagOf(x.Admin, x.W.Site2Asset)),
            ("other organization", await TagOf(b.Admin, b.W.PlainAsset)),
        };
        var bodies = new List<string>();
        foreach (var (what, code) in cases)
        {
            var res = await AssetLookupAsync(PublicClient(fx), link.Token, code);
            var body = await NeutralBodyAsync(res);
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{what}: expected 404, got {(int)res.StatusCode}: {body}");
            Assert.Contains("not_found", body, StringComparison.Ordinal);
            NoTenantData(body, x, what, "Room two blower", "Old dryer", "Depot compressor", b.O.Org.Name);
            bodies.Add(body);
        }

        Assert.All(bodies, body => Assert.Equal(bodies[0], body));
    }

    [Fact] // SF-19: the asset lookup on a disabled or unknown link answers the neutral unavailable page (no asset resolved without an enabled link)
    public async Task WRQ04_GivenDisabledLink_WhenAssetLookedUp_ThenNeutral()
    {
        var x = await SetupAsync(fx, "r2a-pub-asset-off");
        var disabled = await CreateLinkAsync(x.Admin, NewLink(x));
        var code = (string)(await R4Assets.DetailAsync(x.Admin, x.W.PlainAsset))["shortCode"]!;
        var res = await AssetLookupAsync(PublicClient(fx), disabled.Token, code);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.DoesNotContain("Transfer pump", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
