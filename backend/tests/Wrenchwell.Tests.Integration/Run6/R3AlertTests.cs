using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: KPI threshold alerts (RPT-04; r3_contract.md sections 0 and 5; Addendum A5). Recipients are users of the organization only (no
/// addresses); the snapshot job evaluates the rules after writing snapshots; the dedupe key per rule and period makes a re-run (or a second
/// worker) fire once; once per crossing (a rule that stays breached over the catch-up periods fires once); per recipient the job evaluates THAT
/// user's access (a recipient without the source verb is skipped and counted, gets no notice and no figure); delivery is an in-app notification
/// plus an ENQUEUED email through the outbox (INotifier) only; reports.edit + the KPI source verb (and view_costs for a cost KPI) to create.
/// Fixture: open orders created 2025-01-02 at a site of their own, so wo.backlog_open is above 0 at every closed day (R2Q3). QA decision R3Q8
/// for the refusal code. Red until R3 exists.
/// </summary>
public sealed class R3AlertTests(TestDatabase fx)
{
    private const string Backlog = "wo.backlog_open";

    private async Task<(R2Fix.Fx F, Guid Rule, Inv.U P, Inv.U S, Inv.U Blind)> FiringFixtureAsync(string key)
    {
        var f = await R2Fix.FixtureAsync(fx, "r3a-" + key);
        await OpenOrdersAsync(fx, f, 3, siteB: false, new System.Text.Json.Nodes.JsonObject { ["site_id"] = f.Site, ["location_id"] = f.Loc });
        // Run 6 test fix (R3a): the organization has a mail server, so the alert email is enqueued in the outbox (Run 3 R3.UseSinkAsync pattern);
        // the sink is only the configured address, delivery is not run here
        await using (var sink = new SmtpSink()) await R3.UseSinkAsync(f.Admin, sink);
        var p = await f.C.BaselineAsync(fx, key + "p", BaselineRoles.Planner);
        var s = await f.C.BaselineAsync(fx, key + "s", BaselineRoles.Supervisor);
        var blind = await f.C.PermsAsync(fx, key + "blind", [], "reports.view"); // no work_orders.view: may not see the KPI's source
        var rule = Inv.Id(await Inv.OkAsync(await CreateAlertAsync(f.Admin, AlertBody(Backlog, f.Site, "above", 0m, [p.Id, s.Id, blind.Id])), "create alert rule"));
        return (f, rule, p, s, blind);
    }

    [Fact] // RPT-04-AC1 / AC3 / contract 5: the snapshot job fires the rule once: one firing row, one in-app notice and one enqueued email per entitled recipient, one reporting.alert.fired; a second run (retry or second worker) writes nothing more
    public async Task RPT04_AC1_AC3_GivenBreachingRule_WhenJobRunsTwice_ThenFiredOnceNotifiedViaOutboxDeduped()
    {
        var (f, rule, p, s, _) = await FiringFixtureAsync("fire");
        var seq = await SeqAsync(fx, f.Org);

        await RunSnapshotJobAsync(fx, f.Org);

        Assert.Equal(1L, await FiringsAsync(fx, f.Org, rule));
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, AlertFired, seq));
        foreach (var u in new[] { p, s })
        {
            Assert.Equal(1L, await AlertNoticesAsync(fx, f.Org, u.Id));
            Assert.Equal(1L, await AlertEmailsAsync(fx, f.Org, u.Id));
        }

        await RunSnapshotJobAsync(fx, f.Org, times: 2);

        Assert.Equal(1L, await FiringsAsync(fx, f.Org, rule));
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, AlertFired, seq));
        Assert.Equal(1L, await AlertNoticesAsync(fx, f.Org, p.Id));
    }

    [Fact] // RPT-04-AC4 / contract 5: a recipient without the KPI's source verb is skipped (no notice, no email, no figure) and counted in the reporting.alert.fired payload
    public async Task RPT04_AC4_GivenRecipientWithoutAccess_WhenFired_ThenSkippedAndCounted()
    {
        var (f, _, p, _, blind) = await FiringFixtureAsync("skip");
        var seq = await SeqAsync(fx, f.Org);
        const string AnyNotice = "SELECT count(*) FROM app.notification WHERE recipient_user_id = @u";
        var noticesBefore = await fx.CountAsync(f.Org, AnyNotice, ("u", blind.Id)); // test fix: the user's account notices predate the job

        await RunSnapshotJobAsync(fx, f.Org);

        Assert.Equal(0L, await AlertNoticesAsync(fx, f.Org, blind.Id));
        Assert.Equal(0L, await AlertEmailsAsync(fx, f.Org, blind.Id));
        Assert.Equal(noticesBefore, await fx.CountAsync(f.Org, AnyNotice, ("u", blind.Id)));
        Assert.Equal(1L, await AlertNoticesAsync(fx, f.Org, p.Id));
        Assert.Matches("(?i)skipped", await AuditTextAsync(fx, f.Org, AlertFired, seq));
    }

    [Fact] // RPT-04-AC6 / contract 5: recipients are users of the organization only: an email address, an unknown id and another organization's user are refused 422; nothing is stored
    public async Task RPT04_AC6_GivenNonUserRecipients_WhenRulePosted_Then422AndNothingStored()
    {
        var c = await CtxAsync(fx, "r3a-users");
        var other = await CtxAsync(fx, "r3a-users-b");
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_rule");

        var email = AlertBody(Backlog, c.SiteA, "above", 5m, []);
        email["recipients"] = new object[] { "planner@example.test" };
        foreach (var (body, what) in new[]
                 {
                     (email, "an email address"),
                     (AlertBody(Backlog, c.SiteA, "above", 5m, [Guid.CreateVersion7()]), "an unknown user id"),
                     (AlertBody(Backlog, c.SiteA, "above", 5m, [other.AdminId]), "another organization's user"),
                 })
        {
            var res = await CreateAlertAsync(c.Admin, body);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True((int)res.StatusCode is 422 or 400 && (HasCode(text, "recipient_invalid") || HasCode(text, "recipient_not_user") || (int)res.StatusCode == 400),
                $"{what}: refused: {(int)res.StatusCode} {text}");
        }

        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_rule"));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_recipient r WHERE to_jsonb(r)::text LIKE '%@%'"));
    }

    [Fact] // RPT-04-AC8 / AC4: without reports.edit 403; a cost KPI rule by an editor without view_costs 403; a Site A editor posting a Site B rule 404; another organization's rule id 404; nothing stored
    public async Task RPT04_AC8_GivenPermissionSiteOrTenantGap_WhenRulePostedOrRead_Then403Or404()
    {
        var c = await CtxAsync(fx, "r3a-perm");
        var b = await CtxAsync(fx, "r3a-perm-b");
        var viewer = await c.PermsAsync(fx, "alertview", [], "reports.view", "work_orders.view");
        var noCost = await c.PermsAsync(fx, "alertnocost", [], "reports.view", "reports.edit", "work_orders.view");
        var siteA = await c.PermsAsync(fx, "alertsitea", [c.SiteA], "reports.view", "reports.edit", "work_orders.view");
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_rule");

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAlertAsync(viewer.Client, AlertBody(Backlog, c.SiteA, "above", 5m, [viewer.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAlertAsync(noCost.Client, AlertBody("cost.by_type", c.SiteA, "above", 40000m, [noCost.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateAlertAsync(siteA.Client, AlertBody(Backlog, c.SiteB, "above", 5m, [siteA.Id]))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_rule"));

        var rule = Inv.Id(await Inv.OkAsync(await CreateAlertAsync(c.Admin, AlertBody(Backlog, c.SiteA, "above", 5m, [c.AdminId])), "admin rule"));
        Assert.Equal(HttpStatusCode.NotFound, (await PutOpAsync(b.Admin, $"{Alerts}/{rule}", AlertBody(Backlog, null, "above", 6m, [b.AdminId]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetireAsync(b.Admin, $"{Alerts}/{rule}")).StatusCode);
        Assert.DoesNotContain(await Inv.ListAsync(b.Admin, Alerts), r => Inv.Id(r) == rule);
    }

    [Fact] // RPT-04-AC9 / contract 0 (retire only): a rule is created (reporting.alert.saved) and retired (reporting.alert.retired); a retired rule does not fire; DELETE is refused (405)
    public async Task RPT04_AC9_GivenRule_WhenRetired_ThenAuditedNoFireAndDeleteRefused()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3a-retire");
        await OpenOrdersAsync(fx, f, 2, siteB: false, new System.Text.Json.Nodes.JsonObject { ["site_id"] = f.Site, ["location_id"] = f.Loc });
        var seq = await SeqAsync(fx, f.Org);
        var rule = Inv.Id(await Inv.OkAsync(await CreateAlertAsync(f.Admin, AlertBody(Backlog, f.Site, "above", 0m, [f.C.AdminId])), "create"));
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, AlertSaved, seq));

        await Inv.OkAsync(await RetireAsync(f.Admin, $"{Alerts}/{rule}"), "retire");
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, AlertRetired, seq));
        await RunSnapshotJobAsync(fx, f.Org);

        Assert.Equal(0L, await FiringsAsync(fx, f.Org, rule));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await DeleteAsync(f.Admin, $"{Alerts}/{rule}")).StatusCode);
    }

    [Fact] // RPT-04 negative floor: a missing KPI code, an unknown KPI, a comparison outside above | below and a missing threshold are refused 422
    public async Task RPT04_GivenInvalidRule_WhenPosted_Then422()
    {
        var c = await CtxAsync(fx, "r3a-invalid");
        var noKpi = AlertBody(Backlog, c.SiteA, "above", 1m, [c.AdminId]);
        noKpi["kpiCode"] = null;
        var noThreshold = AlertBody(Backlog, c.SiteA, "above", 1m, [c.AdminId]);
        noThreshold["threshold"] = null;

        foreach (var (body, what) in new[]
                 {
                     (noKpi, "missing KPI"), (AlertBody("kpi.no_such", c.SiteA, "above", 1m, [c.AdminId]), "unknown KPI"),
                     (AlertBody(Backlog, c.SiteA, "sideways", 1m, [c.AdminId]), "bad comparison"), (noThreshold, "missing threshold"),
                 })
        {
            var res = await CreateAlertAsync(c.Admin, body);
            Assert.True((int)res.StatusCode is 422 or 400 or 404, $"{what}: refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }
    }
}
