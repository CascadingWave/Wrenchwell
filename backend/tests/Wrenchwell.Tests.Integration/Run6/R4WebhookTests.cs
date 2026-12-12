using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, PLT-30 (signed event outbox and pull feed; r4_contract.md section 0 PLT-30, digest R4.6, C-09, A9): a subscription needs
/// reports.administer AND service_accounts.administer; the secret is shown once and stored only protected; events are thin (no cost, no names,
/// no free text) and signed HMAC-SHA256 over "t.payloadSha256.seq"; GET /events?after= pages by cursor and a repeat of after=0 answers the same
/// events (retry by poll), each pull logged "served" without payload; a paused subscription writes no new served event and a revoked one serves
/// nothing; webhook_event and webhook_delivery_log are append-only for ww_app; another organization's key sees none of A's events; the A9 event
/// types are offered. No HttpClient and the disabled push seam are structural (Run6RoundR4Tests). R4Q1, R4Q4, R4Q5. Red until R4.
/// </summary>
public sealed class R4WebhookTests(TestDatabase fx)
{
    private Task<Ctx> CAsync() => CtxAsync(fx, "r6r4-wh");

    private static readonly string[] A9 = ["workorderclosed", "requestcreated", "pmoverdue", "kpialert", "workordercreated", "workorderstatuschanged"];

    /// <summary>A "BI feed" account and key (reports.view + work_orders.view) and an Active subscription to <paramref name="letters"/>; returns (subscription, secret, key, account).</summary>
    private async Task<(Guid Sub, string Secret, string Key, Guid Account)> SubscribedAsync(Ctx c, string letters, Guid[]? sites = null)
    {
        var (account, key, _) = await KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        var type = await EventTypeAsync(c.Admin, letters);
        var created = await Ok2xxAsync(await SubscribeAsync(c.Admin, SubscriptionBody("QA hook " + Hex(6), account, [type], sites, "https://bi.example.test/hook")), "subscribe");
        var secret = S(created, "secret") ?? throw new Xunit.Sdk.XunitException("the create answer shows the secret once: " + created.ToJsonString());
        return (Inv.Id(created), secret, key, account);
    }

    [Fact] // A9 / digest R4.6: GET /webhooks/event-types offers the six types (work order closed, request created, PM overdue, KPI alert, workorder.created, workorder.status_changed)
    public async Task PLT30_A9_GivenEventTypes_WhenListed_ThenSixTypesOffered()
    {
        var c = await CAsync();
        var offered = (await EventTypesAsync(c.Admin)).Select(Letters).ToHashSet();
        var missing = A9.Where(t => !offered.Contains(t)).ToList();
        Assert.True(missing.Count == 0, "event types missing: " + string.Join(", ", missing) + " (offered: " + string.Join(", ", offered) + ")");
    }

    [Fact] // PLT-30-AC1: created by an administrator: Active, 201 with the secret once; GET and the stored row never hold it; reporting.webhook.subscribed audited without the secret; the target URL is stored
    public async Task PLT30_AC1_GivenAdministrator_WhenSubscribing_ThenSecretShownOnceNeverStoredOrAudited()
    {
        var c = await CAsync();
        var (sub, secret, _, _) = await SubscribedAsync(c, "workordercreated");
        Assert.StartsWith("whsec_", secret, StringComparison.Ordinal);

        var view = await c.Admin.GetAsync($"{Webhooks}/{sub}");
        var viewText = await view.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, view.StatusCode);
        Assert.DoesNotContain(secret, viewText, StringComparison.Ordinal);
        Assert.Contains("active", viewText, StringComparison.OrdinalIgnoreCase);
        var row = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(s)::text FROM app.webhook_subscription s WHERE id = @id", ("id", sub)));
        Assert.DoesNotContain(secret, row, StringComparison.Ordinal);
        Assert.DoesNotContain(secret["whsec_".Length..], row, StringComparison.Ordinal);
        Assert.Contains("bi.example.test", row, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org, WebhookSubscribed, sub));
        var audit = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", WebhookSubscribed), ("e", sub)));
        Assert.DoesNotContain(secret["whsec_".Length..], audit, StringComparison.Ordinal);
    }

    [Fact] // C-09: reports.administer alone (with views) and service_accounts.administer alone are both refused 403; nothing is created
    public async Task PLT30_C09_GivenOnlyOneOfTheTwoVerbs_WhenSubscribing_Then403()
    {
        var c = await CAsync();
        var (account, _, _) = await KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        var type = await EventTypeAsync(c.Admin, "workordercreated");
        var reportsOnly = await c.PermsAsync(fx, "r6r4-wh-rep", [], "reports.view", "reports.administer", "service_accounts.view", "work_orders.view");
        var accountsOnly = await c.PermsAsync(fx, "r6r4-wh-sa", [], "reports.view", "service_accounts.view", "service_accounts.administer", "work_orders.view");
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_subscription");
        foreach (var u in new[] { reportsOnly, accountsOnly })
            Assert.Equal(HttpStatusCode.Forbidden, (await SubscribeAsync(u.Client, SubscriptionBody("QA hook " + Hex(6), account, [type]))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_subscription"));
    }

    [Fact] // PLT-30-AC1 negative: an account without the source verb (no work_orders.view) is refused 422 (account_lacks_source_access per entry; account_not_eligible per digest)
    public async Task PLT30_AC1_GivenAccountWithoutSourceVerb_WhenSubscribing_Then422()
    {
        var c = await CAsync();
        var (account, _, _) = await KeyAsync(c.Admin, c.AdminId, "No source", "reports.view", "assets.view");
        var type = await EventTypeAsync(c.Admin, "workordercreated");
        await RefusedAnyAsync(await SubscribeAsync(c.Admin, SubscriptionBody("QA hook " + Hex(6), account, [type])), 422, "account without work_orders.view",
            "account_lacks_source_access", "account_not_eligible");
    }

    [Fact] // PLT-30-AC2: a work order created after subscribing gives one event: thin payload (no cost, name or free text), payloadSha256 over the payload, and a signature that verifies with the secret
    public async Task PLT30_AC2_GivenSubscription_WhenOrderCreatedAndJobRuns_ThenThinSignedEvent()
    {
        var c = await CAsync();
        var (_, secret, key, _) = await SubscribedAsync(c, "workordercreated");
        await OrderAtAsync(fx, c, siteB: false);
        await RunWebhookJobAsync(fx, c.Org);

        using var http = R6.Machine(fx, key);
        var page = await PullAsync(http, 0);
        var items = ItemsOf(page);
        Assert.True(items.Length == 1, "one event for the one order: " + page.ToJsonString());
        var e = items[0];
        Assert.True(Verifies(e, secret), "the signature verifies with the shown secret: " + e.ToJsonString());
        Assert.Empty(FatKeys(e["payload"]));
        Assert.True(Verifies(e, secret) && !Verifies(e, secret + "x"), "a wrong secret does not verify (control)");
    }

    [Fact] // PLT-30-AC3: three events; after=0&limit=2 gives seq 1-2 in order, after=<second> gives the third, a repeat of after=0 gives the same two (retry by poll); three served log rows hold no payload
    public async Task PLT30_AC3_GivenThreeEvents_WhenPulledByCursor_ThenPagesAndRetryByPoll()
    {
        var c = await CAsync();
        var (sub, _, key, _) = await SubscribedAsync(c, "workordercreated");
        for (var i = 0; i < 3; i++) await OrderAtAsync(fx, c, siteB: false);
        await RunWebhookJobAsync(fx, c.Org);
        using var http = R6.Machine(fx, key);
        var servedBefore = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_delivery_log l WHERE l.subscription_id = @s AND l.outcome = 'served'", ("s", sub));

        var first = ItemsOf(await PullAsync(http, 0, 2));
        Assert.Equal(2, first.Length);
        Assert.True(Seq(first[0]) < Seq(first[1]), "ascending seq");
        var second = ItemsOf(await PullAsync(http, Seq(first[1]), 2));
        Assert.Single(second);
        Assert.True(Seq(second[0]) > Seq(first[1]));
        var again = ItemsOf(await PullAsync(http, 0, 2));
        Assert.Equal(first.Select(Seq), again.Select(Seq));

        var served = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_delivery_log l WHERE l.subscription_id = @s AND l.outcome = 'served'", ("s", sub));
        Assert.True(served >= servedBefore + 3, $"served log rows recorded ({servedBefore} -> {served})");
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var logCols = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'webhook_delivery_log'");
        Assert.DoesNotContain(logCols, col => System.Text.RegularExpressions.Regex.IsMatch(col, @"(?i)payload|url|(^|_)ip(_|$)|ip_address|remote_addr")); // no payload, URL or client address column
    }

    [Fact] // PLT-30-AC4: an account limited to Site A gets no event for a Site B order (nothing about Site B in the feed)
    public async Task PLT30_AC4_GivenSiteASubscription_WhenSiteBOrderCreated_ThenNoEvent()
    {
        var c = await CAsync();
        var (_, _, key, _) = await SubscribedAsync(c, "workordercreated", [c.SiteA]);
        await OrderAtAsync(fx, c, siteB: true);
        await RunWebhookJobAsync(fx, c.Org);
        using var http = R6.Machine(fx, key);
        var page = await PullAsync(http, 0);
        Assert.Empty(ItemsOf(page));
        Assert.DoesNotContain(c.SiteB.ToString(), page.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLT-30-AC6: paused, a new order is not served; revoked (audited with the reason), the key's pull serves nothing (409 webhook_subscription_revoked or an empty page)
    public async Task PLT30_AC6_GivenPausedThenRevoked_WhenPulled_ThenNothingNewServed()
    {
        var c = await CAsync();
        var (sub, _, key, _) = await SubscribedAsync(c, "workordercreated");
        async Task<int> RvAsync() => I(await Inv.StatusAsync(await c.Admin.GetAsync($"{Webhooks}/{sub}"), HttpStatusCode.OK, "GET webhook"), "rowVersion") ?? 1;
        await Ok2xxAsync(await WriteAsync(c.Admin, $"{Webhooks}/{sub}/pause", new { reason = "Consumer maintenance window (QA)", rowVersion = await RvAsync() }), "pause");
        await OrderAtAsync(fx, c, siteB: false);
        await RunWebhookJobAsync(fx, c.Org);
        using var http = R6.Machine(fx, key);
        Assert.Empty(ItemsOf(await PullAsync(http, 0)));

        await Ok2xxAsync(await WriteAsync(c.Admin, $"{Webhooks}/{sub}/revoke", new { reason = "Consumer retired (QA)", rowVersion = await RvAsync() }), "revoke");
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org, WebhookRevoked, sub));
        Assert.Contains("Consumer retired (QA)", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(reason, '') || coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", WebhookRevoked), ("e", sub))), StringComparison.Ordinal);
        var res = await http.GetAsync($"{Events}?after=0");
        if (res.StatusCode == HttpStatusCode.OK) Assert.Empty(ItemsOf(await JsonOfAsync(res)));
        else await RefusedAnyAsync(res, 409, "pull after revoke", "webhook_subscription_revoked", "no_subscription");
    }

    [Fact] // PLT-30-AC6: webhook_event and webhook_delivery_log are append-only: ww_app holds no UPDATE and no DELETE; an UPDATE in the owner's context is 42501
    public async Task PLT30_AC6_GivenEventTables_WhenWritten_ThenAppendOnly()
    {
        var c = await CAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        foreach (var t in new[] { "webhook_event", "webhook_delivery_log" })
        {
            Assert.Equal("true|false|false", await Sql.ScalarAsync<string>(owner,
                $"SELECT has_table_privilege('ww_app', 'app.{t}', 'INSERT') || '|' || has_table_privilege('ww_app', 'app.{t}', 'UPDATE') || '|' || has_table_privilege('ww_app', 'app.{t}', 'DELETE')"));
            var ex = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, $"UPDATE app.{t} SET org_id = org_id"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }
    }

    [Fact] // PLT-30-AC5: organization B's key (its own subscription) never sees organization A's events; a second subscription of A never sees the first one's events
    public async Task PLT30_AC5_GivenOtherOrgAndOtherSubscription_WhenPulled_ThenNoCrossEvents()
    {
        var a = await CAsync();
        var b = await CtxAsync(fx, "r6r4-wh-b");
        var (_, _, keyA, _) = await SubscribedAsync(a, "workordercreated");
        var (_, _, keyA2, _) = await SubscribedAsync(a, "workorderstatuschanged");
        var (_, _, keyB, _) = await SubscribedAsync(b, "workordercreated");
        var order = await OrderAtAsync(fx, a, siteB: false);
        await RunWebhookJobAsync(fx, a.Org);
        await RunWebhookJobAsync(fx, b.Org);

        using (var http = R6.Machine(fx, keyA)) Assert.Contains(order.ToString(), (await PullAsync(http, 0)).ToJsonString(), StringComparison.OrdinalIgnoreCase); // control
        using (var http = R6.Machine(fx, keyB)) Assert.DoesNotContain(order.ToString(), (await PullAsync(http, 0)).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        using (var http = R6.Machine(fx, keyA2))
            Assert.DoesNotContain(ItemsOf(await PullAsync(http, 0)), e => Letters(S(e, "type") ?? string.Empty) == "workordercreated");
    }

    [Fact] // digest R4.6 E-14: webhook administration by a key is refused 403 (person_only)
    public async Task PLT30_GivenKey_WhenAdministeringWebhooks_Then403()
    {
        var c = await CAsync();
        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        using var http = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(Webhooks)).StatusCode);
    }
}
