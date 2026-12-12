using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a contact mail outbox (contract F40, fixing R2a deviation 1; spec 10, 7.6 re-send; R-8). app.contact_mail_outbox
/// (org_id, id, request_id, contact_id, kind confirm|status_link|notice|info_requested|resend, payload WITHOUT the description or
/// internal text, attempts, next_attempt_at, sent_at, failed_at, last_error_class) is filled in the request's transaction and
/// sent by the ContactMailJobs Worker job (Tq A7) with retry and backoff from rule data (requests.contact_mail_max_attempts 5,
/// requests.contact_mail_backoff_minutes 5); the address is read from request_contact at send time. A daily cap per request
/// (intake.notices_per_request_per_day 5) collapses further status notices into one digest row (never dropped).
/// Resend: POST /public/requests/status/resend {code, email} (R3b carry-in: code AND the contact email): generic 202 always (rate limited per address); for an open request with a
/// verified contact a new status_link row is queued, a new status token issued and the old one revoked.
/// </summary>
public sealed class ContactMailOutboxTests(TestDatabase fx)
{
    // ============================================================================ enqueue in the transaction, worker sends

    [Fact] // F40: a public submit enqueues one confirm row in the same transaction (nothing sent yet); the job sends it (sent_at set, attempts 1) and the contact receives the confirmation link; requests.contactmail.sent audited without the address
    public async Task F40_GivenSubmit_WhenJobRuns_ThenConfirmRowSentAndAuditedWithoutAddress()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-send");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false);

        Assert.Equal(1L, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id, "confirm"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND sent_at IS NULL", ("r", k.Id)));
        Assert.DoesNotContain(sink.Messages, m => m.To.Any(t => string.Equals(t, k.Email, StringComparison.OrdinalIgnoreCase))); // not sent at commit any more

        var mails = await Tq.MailsToAsync(fx, x.Org, sink, k.Email);

        Assert.Contains(mails, m => RqQa.ConfirmTokenIn(m) is not null);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm' AND sent_at IS NOT NULL AND attempts = 1", ("r", k.Id)));
        Assert.True(await fx.AuditAnyAsync(x.Org, "requests.contactmail.sent") >= 1);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'requests.contactmail.%' AND (coalesce(old_value::text,'') || coalesce(new_value::text,'') || coalesce(reason,'')) ILIKE '%' || @e || '%'", ("e", k.Email)));
    }

    [Fact] // F40 / R-8: no outbox payload carries the description, the internal comment or the address in clear
    public async Task F40_GivenPayloads_WhenRead_ThenNoDescriptionInternalTextOrAddress()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-payload");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var description = $"Leaking radiator valve under window {Guid.NewGuid():N}"[..44];
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, description: description);
        var secret = $"Internal: owner is difficult {Guid.NewGuid():N}"[..36];
        await Tq.CommentOkAsync(x.Admin, k.Id, secret, "internal");
        await Tq.ActOkAsync(x.Admin, k.Id, "ask", new { question = "Which window?" });

        foreach (var needle in new[] { description, secret, k.Email })
        {
            Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND row_to_json(contact_mail_outbox)::text ILIKE '%' || @n || '%'",
                ("r", k.Id), ("n", needle)));
        }

        Assert.Equal(1L, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id, "info_requested"));
        var mails = await Tq.MailsToAsync(fx, x.Org, sink, k.Email);
        Assert.Contains(mails, m => m.Contains("Which window?", StringComparison.Ordinal)); // the question is requester-visible
        Assert.DoesNotContain(mails, m => m.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(mails, m => m.Contains(description, StringComparison.Ordinal));
    }

    [Fact] // F40: the address is read from request_contact at send time (a changed address before sending receives the mail; the old one does not)
    public async Task F40_GivenAddressChangedBeforeSend_WhenJobRuns_ThenNewAddressUsed()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-addr");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false);
        var moved = RqQa.Email("moved");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.request_contact SET contact_email = @e WHERE request_id = @r", ("e", moved), ("r", k.Id));

        var toMoved = await Tq.MailsToAsync(fx, x.Org, sink, moved);
        Assert.Contains(toMoved, m => RqQa.ConfirmTokenIn(m) is not null);
        Assert.DoesNotContain(sink.Messages, m => m.To.Any(t => string.Equals(t, k.Email, StringComparison.OrdinalIgnoreCase)));
    }

    // ============================================================================ retry and backoff

    [Fact] // F40: with mail failing (the sink refuses every recipient), each run counts an attempt, sets next_attempt_at at least the backoff ahead and a last_error_class (no address, no text); after the 5th attempt the row is failed (failed_at) and requests.contactmail.failed is audited; no further attempts
    public async Task F40_GivenSmtpDown_WhenJobRunsRepeatedly_ThenBackoffThenFailedAfterMaxAttempts()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-retry");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false);
        sink.RejectRecipients = true; // every RCPT refused 550: the send fails and is retried

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await Tq.MakeContactMailDueAsync(fx, x.Org);
            await Tq.RunContactMailAsync(fx, x.Org);
            Assert.Equal((long)attempt, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<long>(c, "SELECT attempts FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm'", ("r", k.Id))));
            if (attempt < 5)
            {
                Assert.Equal(1L, await fx.CountAsync(x.Org, """
                    SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm' AND sent_at IS NULL AND failed_at IS NULL
                      AND next_attempt_at >= now() + interval '4 minutes' AND last_error_class IS NOT NULL
                    """, ("r", k.Id)));
            }
        }

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm' AND failed_at IS NOT NULL AND sent_at IS NULL", ("r", k.Id)));
        Assert.True(await fx.AuditAnyAsync(x.Org, "requests.contactmail.failed") >= 1);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND last_error_class ILIKE '%@%'", ("r", k.Id)));

        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await Tq.RunContactMailAsync(fx, x.Org);
        Assert.Equal(5L, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<long>(c, "SELECT attempts FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm'", ("r", k.Id))));
    }

    // ============================================================================ daily cap -> digest

    [Fact] // F40 / WRQ-08 decision: past intake.notices_per_request_per_day (5) further status notices of the day collapse into one digest row; never dropped (the last state is in the digest)
    public async Task F40_GivenManyStatusChanges_WhenCapReached_ThenOneDigestRowNotDropped()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-cap");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var reason = await Tq.DeclineReasonAsync(fx, x.Org);

        // 4 rounds of decline / reopen = 8 requester-visible changes in one day
        for (var i = 0; i < 4; i++)
        {
            await Tq.ActOkAsync(x.Admin, k.Id, "decline", new { reasonId = reason, text = $"Declined round {i}" });
            await Tq.ActOkAsync(x.Admin, k.Id, "reopen", new { reason = $"Reopened round {i}" });
        }

        var notices = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'notice'", ("r", k.Id));
        Assert.True(notices <= 6, $"at most the daily cap plus one digest row: {notices}");
        Assert.True(notices >= 5, $"nothing dropped below the cap: {notices}");
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND (kind = 'digest' OR payload::text ILIKE '%digest%')", ("r", k.Id)) >= 1,
            "the extra notices collapsed into a digest row");
    }

    // ============================================================================ resend

    [Fact] // F40 / F45 resend: a known code -> 202, a new status_link row, a new token by mail; the old token now answers the generic 404 and the new one works; resend audited with actor contact
    public async Task F40_GivenKnownCode_WhenResend_ThenNewTokenAndOldRevoked()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-resend");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind IN ('status_link','resend')", ("r", k.Id));

        var res = await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, k.Email); // R3b disclosed edit: {code, email}
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        Assert.Equal(before + 1, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind IN ('status_link','resend')", ("r", k.Id)));

        var fresh = await Tq.StatusLinkAsync(fx, x.Org, sink, k.Email);
        Assert.True(fresh is not null && fresh.Value.Token != k.Token, "a new status token was emailed");
        Assert.Equal(HttpStatusCode.NotFound, (await Tq.StatusAsync(RqQa.PublicClient(fx), k.Code, k.Token)).StatusCode); // old token revoked
        Assert.Equal(HttpStatusCode.OK, (await Tq.StatusAsync(RqQa.PublicClient(fx), k.Code, fresh!.Value.Token)).StatusCode);
    }

    [Fact] // F40: unknown code, other organization's code, spam request, a malformed code and (R3b) a known code with another email: the same 202 body as a hit; nothing queued
    public async Task F40_GivenMissesOnResend_WhenPosted_ThenIdentical202AndNothingQueued()
    {
        var a = await Tq.SetupAsync(fx, "r3a-cmo-rsmiss");
        var b = await Tq.SetupAsync(fx, "r3a-cmo-rsmissb");
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        var ka = await Tq.PublicRequestAsync(fx, a, sinkA, await Tq.OpenLinkAsync(a, sinkA));
        var spam = await Tq.PublicRequestAsync(fx, a, sinkA, await Tq.OpenLinkAsync(a, sinkA));
        var kb = await Tq.PublicRequestAsync(fx, b, sinkB, await Tq.OpenLinkAsync(b, sinkB));
        await Tq.ActOkAsync(a.Admin, spam.Id, "spam", new { reason = "Junk" });
        var queuedA = await fx.CountAsync(a.Org, "SELECT count(*) FROM app.contact_mail_outbox");
        const string SpamRows = "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r";
        var spamBefore = await fx.CountAsync(a.Org, SpamRows, ("r", spam.Id));

        // R3b disclosed edit: every resend carries an email; the misses use the contact's own email where one exists, and a known code
        // with another email is a miss too (resolver: code AND email)
        var hit = await RqQa.NeutralBodyAsync(await Tq.ResendAsync(RqQa.PublicClient(fx), ka.Code, ka.Email));
        foreach (var (code, email) in new[] { ("ZZZZ-ZZZZ", ka.Email), (spam.Code, spam.Email), ("not a code", ka.Email), (string.Empty, ka.Email), (ka.Code, "not.the.contact@example.test") })
        {
            var res = await Tq.ResendAsync(RqQa.PublicClient(fx), code, email);
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
            Assert.Equal(hit, await RqQa.NeutralBodyAsync(res));
        }

        var other = await Tq.ResendAsync(RqQa.PublicClient(fx), kb.Code, kb.Email); // other organization: answered like any other (B's own request; nothing queued in A)
        Assert.Equal(HttpStatusCode.Accepted, other.StatusCode);
        Assert.Equal(queuedA + 1, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.contact_mail_outbox")); // only the hit queued in A
        Assert.Equal(spamBefore, await fx.CountAsync(a.Org, SpamRows, ("r", spam.Id))); // R3a disclosed fix: nothing queued for the spam request by the resend calls (before vs after)
    }

    [Fact] // F40: resend is rate limited per address: twelve resends of one code all answer 202 but queue fewer than twelve rows
    public async Task F40_GivenManyResends_WhenPosted_ThenAll202AndRateLimited()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cmo-rsrate");
        await using var sink = new SmtpSink();
        var k = await Tq.PublicRequestAsync(fx, x, sink, await Tq.OpenLinkAsync(x, sink));
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r", ("r", k.Id));

        for (var i = 0; i < 12; i++) Assert.Equal(HttpStatusCode.Accepted, (await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, k.Email)).StatusCode); // R3b disclosed edit: {code, email}

        var queued = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r", ("r", k.Id)) - before;
        Assert.True(queued is >= 1 and < 12, $"resend rows queued: {queued}");
    }
}
