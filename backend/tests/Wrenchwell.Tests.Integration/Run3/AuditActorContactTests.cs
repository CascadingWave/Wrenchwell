using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a audit actor of public actions (SF-20; contract F46; spec 4.6 actor note). M035 widens the audit_event actor_kind
/// CHECK with 'contact' and the source CHECK with 'public' (additive). Public actions T1 submit, T4 confirm, T9 reply, T19
/// withdraw and the status link re-send are written with actor_kind 'contact', source 'public', actor_id NULL (Tq A10; note:
/// actor_id is NOT NULL in M005, so M035 must relax it - see the QA report), entity = the request. Staff actions keep
/// actor_kind 'user'.
/// </summary>
public sealed class AuditActorContactTests(TestDatabase fx)
{
    private Task<long> ContactRowsAsync(Guid org, string action, Guid request) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event
            WHERE action = @a AND entity_id = @e AND actor_kind = 'contact' AND source = 'public' AND actor_id IS NULL
            """, ("a", action), ("e", request));

    [Fact] // SF-20: submit (T1), confirm (T4), reply (T9), withdraw (T19) by the contact are audited as actor contact, source public, no actor id, on the request
    public async Task SF20_GivenPublicActions_WhenAudited_ThenActorContactSourcePublic()
    {
        var x = await Tq.SetupAsync(fx, "r3a-aud-contact");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        await Tq.ActOkAsync(x.Admin, k.Id, "ask", new { question = "Which floor?" });
        await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, "Second floor");
        await Tq.WithdrawAsync(RqQa.PublicClient(fx), k.Code, k.Token);

        Assert.Equal(1L, await ContactRowsAsync(x.Org, "requests.request.submitted", k.Id));
        Assert.Equal(1L, await ContactRowsAsync(x.Org, "requests.request.confirmed", k.Id));
        Assert.Equal(1L, await ContactRowsAsync(x.Org, "requests.request.info_provided", k.Id));
        Assert.Equal(1L, await ContactRowsAsync(x.Org, "requests.request.withdrawn", k.Id));
        // staff actions stay user actions
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.info_requested' AND entity_id = @e AND actor_kind = 'user' AND source <> 'public'", ("e", k.Id)));
        // never the address in clear in any row of the request (4.5)
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND (coalesce(old_value::text,'') || coalesce(new_value::text,'') || coalesce(reason,'') || actor_name) ILIKE '%' || @m || '%'",
            ("e", k.Id), ("m", k.Email)));
    }

    [Fact] // SF-20: a status link re-send is audited on the request as actor contact, source public
    public async Task SF20_GivenResend_WhenAudited_ThenActorContact()
    {
        var x = await Tq.SetupAsync(fx, "r3a-aud-resend");
        await using var sink = new SmtpSink();
        var k = await Tq.PublicRequestAsync(fx, x, sink, await Tq.OpenLinkAsync(x, sink));

        await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, k.Email); // R3b carry-in (disclosed edit): the body carries the contact email

        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND actor_kind = 'contact' AND source = 'public' AND action LIKE 'requests.%resen%'", ("e", k.Id)) >= 1,
            "the re-send is audited (actor contact, source public)");
    }

    [Fact] // F46: the widened CHECKs accept contact/public and keep every earlier value (additive), and actor_id accepts NULL
    public async Task SF20_GivenAuditChecks_WhenProbed_ThenContactAndPublicAllowedOthersRefused()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var defs = string.Join(" ", await Sql.RowsAsync(c, """
            SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'audit.audit_event'::regclass AND contype = 'c'
            """));
        Assert.Contains("'contact'", defs, StringComparison.Ordinal);
        Assert.Contains("'public'", defs, StringComparison.Ordinal);
        foreach (var kept in new[] { "'user'", "'service_account'", "'system_job'", "'operator'", "'ai'", "'ui'", "'api'", "'import_batch'", "'migration'", "'job'" })
        {
            Assert.Contains(kept, defs, StringComparison.Ordinal); // additive: every earlier value stays
        }

        Assert.DoesNotContain("'anonymous'", defs, StringComparison.Ordinal);
        var nullable = await Sql.ScalarAsync<string>(c, "SELECT is_nullable FROM information_schema.columns WHERE table_schema = 'audit' AND table_name = 'audit_event' AND column_name = 'actor_id'");
        Assert.Equal("YES", nullable);
    }
}
