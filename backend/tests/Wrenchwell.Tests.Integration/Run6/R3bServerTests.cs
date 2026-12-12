using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3b server gaps (decision register K320; K317 for the access flags). The recipient and audience pickers (/reports/people id and name
/// only, active users of the organization; /reports/audiences roles holding reports.view), the access flags operations / create / alerts,
/// the print mode of a catalog run (run?print=true, rule reporting.print max_rows, truncated with a notice, no export audit), DeleteGuard on
/// alert rules, and server-owned links that start with a route the frontend declares. QA decisions: a flag is read wherever the key appears in
/// the access answer; a link field is any string under a key containing "link", "href" or "route" (case-insensitive). Red until R3b exists.
/// </summary>
public sealed class R3bServerTests(TestDatabase fx)
{
    private const string People = Base + "/people";
    private const string Audiences = Base + "/audiences";

    private static bool? Flag(JsonNode? n, string key)
    {
        foreach (var o in Objects(n))
        foreach (var (k, v) in o)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonValue jv && jv.TryGetValue<bool>(out var b))
                return b;
        return null;
    }

    private static JsonObject[] RowsOf(string text) => Inv.Items(JsonNode.Parse(text));

    [Fact] // K320 (1): /reports/people lists active users of the caller's organization as { id, name } only (never an email), a deactivated user and another organization's user never; 403 without reports.create or reports.edit
    public async Task K320_GivenPeoplePicker_WhenSearched_ThenActiveOwnUsersIdAndNameOnly()
    {
        var c = await CtxAsync(fx, "r3b-people");
        var b = await CtxAsync(fx, "r3b-people-b");
        var tag = "Pick" + R2Fix.Hex(4);
        var active = await c.PermsAsync(fx, tag.ToLowerInvariant() + "a", [], "reports.view");
        var gone = await c.PermsAsync(fx, tag.ToLowerInvariant() + "g", [], "reports.view");
        var other = await b.PermsAsync(fx, tag.ToLowerInvariant() + "o", [], "reports.view");
        var user = await Inv.StatusAsync(await c.Admin.GetAsync($"/api/v1/users/{gone.Id}"), HttpStatusCode.OK, "GET user");
        await Inv.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{gone.Id}/deactivate", new { reason = "Left the company (QA)", rowVersion = I(user, "rowVersion") ?? 1 }), "deactivate");
        var viewer = await c.PermsAsync(fx, "peopleview", [], "reports.view", "work_orders.view");

        var res = await c.Admin.GetAsync($"{People}?q={Uri.EscapeDataString(tag.ToLowerInvariant())}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"people: {(int)res.StatusCode} {text}");
        var rows = RowsOf(text);

        Assert.Contains(rows, r => S(r, "id") == active.Id.ToString());
        Assert.DoesNotContain(rows, r => S(r, "id") == gone.Id.ToString());
        Assert.DoesNotContain(rows, r => S(r, "id") == other.Id.ToString());
        Assert.All(rows, r => Assert.Equal(new[] { "id", "name" }, r.Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray()));
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        Assert.DoesNotContain(active.Email, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"{People}?q=a")).StatusCode);
    }

    [Fact] // K320 (2): /reports/audiences lists the roles holding reports.view (never the Requester or Operator and Driver); 403 without reports.create
    public async Task K320_GivenAudiencePicker_WhenRead_ThenRolesHoldingReportsViewOnly()
    {
        var c = await CtxAsync(fx, "r3b-aud");
        var viewer = await c.PermsAsync(fx, "audview", [], "reports.view", "work_orders.view");
        var noReports = await RoleAsync(c.Admin, "audnone", "assets.view");

        var rows = await Inv.ListAsync(c.Admin, Audiences);
        var ids = rows.Select(r => S(r, "id")).ToHashSet();

        foreach (var role in new[] { BaselineRoles.Administrator, BaselineRoles.Supervisor, BaselineRoles.Planner, BaselineRoles.Technician, BaselineRoles.Auditor, BaselineRoles.Storeroom })
            Assert.Contains((await RoleIdAsync(fx, c.Org, role)).ToString(), ids);
        Assert.DoesNotContain((await RoleIdAsync(fx, c.Org, BaselineRoles.Requester)).ToString(), ids);
        Assert.DoesNotContain((await RoleIdAsync(fx, c.Org, BaselineRoles.OperatorDriver)).ToString(), ids);
        Assert.DoesNotContain(noReports.ToString(), ids);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(Audiences)).StatusCode);
    }

    [Fact] // K320 (3) / K317: /reports/access flags operations / create / alerts: Administrator true/true/true, baseline Technician false/false/false, Supervisor/Approver true/true/false (ops page for reports.view holders except Technician and Storeroom; reports.create; no reports.edit)
    public async Task K320_GivenThreeCallers_WhenAccessRead_ThenFlagsMatch()
    {
        var c = await CtxAsync(fx, "r3b-flags");
        var tech = await c.BaselineAsync(fx, "flagtech", BaselineRoles.Technician);
        var sup = await c.BaselineAsync(fx, "flagsup", BaselineRoles.Supervisor);

        foreach (var (client, who, expected) in new[] { (c.Admin, "Administrator", (true, true, true)), (tech.Client, "Technician", (false, false, false)), (sup.Client, "Supervisor", (true, true, false)) })
        {
            var access = await AccessOkAsync(client);
            Assert.True(Flag(access, "operations") == expected.Item1, $"{who} operations {expected.Item1}: {access.ToJsonString()}");
            Assert.True(Flag(access, "create") == expected.Item2, $"{who} create {expected.Item2}: {access.ToJsonString()}");
            Assert.True(Flag(access, "alerts") == expected.Item3, $"{who} alerts {expected.Item3}: {access.ToJsonString()}");
        }
    }

    [Fact] // K320 (4) / RPT-23-AC6: run?print=true with reporting.print max_rows 2 and 3 rows answers 2 rows in one response, truncated with a notice; no export audit event
    public async Task K320_GivenPrintCapTwo_WhenPrintRun_ThenTwoRowsTruncatedNoticeAndNoExportEvent()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3b-print", ownSite: false);
        await OpenOrdersAsync(fx, f, 3, siteB: false);
        await RulesAsync(fx, f.C, "reporting.print", ("max_rows", 2));
        var seq = await SeqAsync(fx, f.Org);

        var run = await RunOkAsync(f.Admin, "RW-WO-01", "print=true");

        Assert.Equal(2, RunRows(run).Length);
        Assert.True(B(run, "truncated") == true, $"truncated past the print cap: {run.ToJsonString()}");
        Assert.True(I(run, "total") == 3 || run.ToJsonString().Contains('3', StringComparison.Ordinal), "the total is stated");
        Assert.True(Objects(run).SelectMany(o => o).Any(kv => kv.Key.Contains("notice", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0),
            $"a print notice is stated: {run.ToJsonString()}");
        Assert.Equal(0L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
    }

    [Fact] // K320 (5) / RPT-04-AC9: DELETE /reports/alerts/{id} answers 405 with the record-specific refusal and one security.delete_denied; another organization's DELETE is 404
    public async Task K320_GivenAlertRule_WhenDeleteSent_Then405RecordSpecificAndOtherOrg404()
    {
        var c = await CtxAsync(fx, "r3b-adel");
        var b = await CtxAsync(fx, "r3b-adel-b");
        var rule = Inv.Id(await Inv.OkAsync(await CreateAlertAsync(c.Admin, AlertBody(Backlog, c.SiteA, "above", 5m, [c.AdminId])), "create alert rule"));

        await DeleteRefusedAsync(fx, c.Org, c.Admin, $"{Alerts}/{rule}", rule, "DELETE alert rule");

        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(b.Admin, $"{Alerts}/{rule}")).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", DeleteDenied)));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_alert_rule WHERE id = @r", ("r", rule)));
    }

    private static readonly Regex Declared = new(
        @"^/(reports/catalog/|reports/dashboards/|reports/kpi/[^/]+/trend|reports/kpi/[^/]+/versions|reports/saved/|work-orders|scheduling/|parts/|purchasing/|work/my|account|assets/)",
        RegexOptions.Compiled);

    private static IEnumerable<(string Key, string Value)> Links(JsonNode? n) =>
        Objects(n).SelectMany(o => o).Where(kv => Regex.IsMatch(kv.Key, "link|href|route", RegexOptions.IgnoreCase) && kv.Value is JsonValue v && v.TryGetValue<string>(out _))
            .Select(kv => (kv.Key, kv.Value!.GetValue<string>()));

    // test fix: /reports/dashboards/:id is a declared frontend route (dashboards.spec.ts, menu-run6-r3.spec.ts) missing from the K320 brief's list
    [Fact] // K320 (6): every link field in catalog items, saved-report views and dashboard tiles starts with a route the frontend declares
    public async Task K320_GivenServerLinks_WhenScanned_ThenEveryOneStartsWithADeclaredRoute()
    {
        var c = await CtxAsync(fx, "r3b-links");
        var saved = await SaveOkAsync(c.Admin, "Links (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number", "status"]));
        var dash = await DashboardOkAsync(c.Admin, "Links (QA) " + R2Fix.Hex(4), Tile("kpi", Backlog), Tile("report", "RW-WO-01"));

        var sources = new List<(string What, JsonNode? Node)>
        {
            ("catalog", JsonNode.Parse(await (await c.Admin.GetAsync(Catalog)).Content.ReadAsStringAsync())),
            ("saved list", JsonNode.Parse(await (await c.Admin.GetAsync(Saved)).Content.ReadAsStringAsync())),
            ("saved view", await Inv.StatusAsync(await c.Admin.GetAsync($"{Saved}/{saved}"), HttpStatusCode.OK, "saved view")),
            ("dashboard", await DashboardViewAsync(c.Admin, dash)),
            ("home", await Inv.StatusAsync(await c.Admin.GetAsync(Home), HttpStatusCode.OK, "home")),
        };

        var all = sources.SelectMany(s => Links(s.Node).Select(l => (s.What, l.Key, l.Value))).ToList();
        Assert.True(all.Count >= 3, $"links are served ({all.Count})");
        var bad = all.Where(l => !Declared.IsMatch(l.Value)).Select(l => $"{l.What}.{l.Key}={l.Value}").Distinct().ToList();
        Assert.True(bad.Count == 0, "links outside the declared frontend routes: " + string.Join("; ", bad.Take(10)));
        Assert.False(Declared.IsMatch("/api/v1/reports/catalog/RW-WO-01"), "control: an API address is not a frontend route");
    }
}
