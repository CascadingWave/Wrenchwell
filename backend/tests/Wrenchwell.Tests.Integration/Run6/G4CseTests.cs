using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 Gate 4, Compliance/Security Engineer findings (Runs/Run6/work/cse_r6_report.md), red first: one test per finding (plus the sibling the
/// report names) stating the CORRECT behaviour of the report's suggested fix, with the Orchestrator's rulings where given (CSE-R6-02: the
/// computation stays per cycle's snapshotted PM KPI definition version, K307, and the displayed definition names every version applied with its
/// cycle count, the snapshot breakdown storing them; CSE-R6-03: regulated inspections only, the "Cancelled" sentence gone; CSE-R6-04: a lost
/// right or site makes the delivered file 404; CSE-R6-05: every webhook management action needs reports.administer AND
/// service_accounts.administer, C-09). Each test owns its organization. Setup the product forbids is done as the superuser with triggers off
/// (RQ7, setup only); raw ww_app UPDATEs bump row_version. Synthetic data only.
/// </summary>
public sealed class G4CseTests(TestDatabase fx)
{
    private static readonly SmtpSink Sink = new(); // the fixture organizations mail to it (K318: the email is enqueued)

    private static string Text(JsonNode? n) => n?.ToJsonString() ?? string.Empty;

    // ================================================================================================ CSE-R6-01 (K290)

    [Fact] // CSE-R6-01 / K290: an org-wide target of 25000 on cost.downtime: a caller without work_orders.view_costs reads the KPI library item with NO target (value never disclosed); a view_costs holder sees 25000 (positive control)
    public async Task CSE_R6_01_GivenCostKpiOrgWideTarget_WhenLibraryListedWithoutViewCosts_ThenNoTarget()
    {
        var c = await CtxAsync(fx, "g4-cse01");
        var today = await TodayAsync(fx, c.Org);
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Downtime, null, 25000m, today, "Downtime cost ceiling (QA)"), "org-wide cost target");
        var noCost = await c.PermsAsync(fx, "g4c01-nocost", [], "reports.view", "reports.export", "work_orders.view", "assets.view");
        var withCost = await c.PermsAsync(fx, "g4c01-cost", [], "reports.view", "reports.export", "work_orders.view", "assets.view", "work_orders.view_costs");

        var hidden = (await KpiListAsync(noCost.Client)).Single(k => S(k, "code") == Downtime);
        Assert.True(hidden["target"] is null, "no target (and no target value) without view_costs: " + Text(hidden));
        Assert.DoesNotContain("25000", Text(hidden), StringComparison.Ordinal);

        var shown = (await KpiListAsync(withCost.Client)).Single(k => S(k, "code") == Downtime);
        Assert.True(N(shown["target"], "value") == 25000m, "a view_costs holder sees the target: " + Text(shown));
    }

    // ================================================================================================ CSE-R6-02 (K307, ruling)

    private async Task<(Guid Schedule, Guid Instance)> PmAsync(Fx f)
    {
        var (asset, _) = await AssetAsync(fx, f, "PM pump (G4)");
        var schedule = Guid.CreateVersion7();
        var instance = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, 'Monthly pump service (QA G4)', 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", f.Org), ("id", schedule), ("num", "PM-" + Hex(8)), ("type", f.C.X.TypeRoutinePm), ("prio", f.C.X.PrioRoutine), ("a", f.C.AdminId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
            VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
            """, ("o", f.Org), ("id", instance), ("p", schedule), ("asset", asset), ("site", f.Site), ("a", f.C.AdminId));
        return (schedule, instance);
    }

    private async Task CycleAsync(Fx f, (Guid Schedule, Guid Instance) pm, DateOnly due, string outcome, int pmKpiVersion)
    {
        var done = outcome == "completed";
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, completed_at, completed_local_date, outcome,
                                      regulated, grace_days_applied, late_days, kpi_definition_version, site_tz_id, created_by, updated_by)
            VALUES (@o, @id, @i, @p, @key, 'calendar', @due, @cat, @cd, @out, false, 1, @late, @ver, 'America/Chicago', @a, @a)
            """, ("o", f.Org), ("id", Guid.CreateVersion7()), ("i", pm.Instance), ("p", pm.Schedule), ("key", "g4-" + Hex(10)), ("due", due),
            ("cat", done ? (object)Chi(due.Year, due.Month, due.Day, 12) : null), ("cd", done ? (object)due : null), ("out", outcome),
            ("late", done ? (object)0 : null), ("ver", pmKpiVersion), ("a", f.C.AdminId));
    }

    /// <summary>The PM KPI definition version 1 (created lazily by Scheduling) and a version 2 that counts skipped cycles as not completed, effective 2025-10-15.</summary>
    private async Task PmKpiV2Async(Fx f)
    {
        await Inv.OkAsync(await f.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions (creates version 1)");
        var n = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                               count_consolidated, effective_from, formula_text, reason, created_by, updated_by)
            SELECT org_id, uuidv7(), 2, grace_days_regulated, grace_days_nonregulated, count_cancelled, 'not_completed', count_suspended, count_consolidated,
                   DATE '2025-10-15', 'Version 2 (QA G4): skipped cycles counted as not completed.', 'Scheduling review (QA G4)', created_by, updated_by
            FROM app.pm_kpi_definition WHERE org_id = @o AND version = 1
            """, ("o", f.Org));
        Assert.Equal(1, n);
    }

    /// <summary>Everything the reader is shown for the period: the computed snapshot view, the month trend point (when served) and the library card.</summary>
    private async Task<string> DisplayedAsync(Fx f, JsonObject snap)
    {
        var sb = new StringBuilder(Text(snap));
        var trend = await TrendAsync(f.Admin, PmCompliance, f.Site, "month", 24);
        if (trend.StatusCode == HttpStatusCode.OK && JsonNode.Parse(await trend.Content.ReadAsStringAsync()) is JsonObject t && Point(t, Oct) is { } p) sb.Append(' ').Append(Text(p));
        return sb.ToString();
    }

    private Task<string> SnapshotBreakdownAsync(Fx f, JsonObject snap) =>
        fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(breakdown::text, '') FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(snap))));

    private static bool NamesVersion(string text, int v) => Regex.IsMatch(text, $@"(?i)\b(v|version\s*){v}\b");

    [Fact] // CSE-R6-02 / K307 (ruling): October has 2 on-time cycles under PM KPI v1 and 1 skipped cycle under v2 (skipped = not completed); the figure counts each cycle under its own version (2 of 3) and the DISPLAYED definition of the period names both versions applied with their cycle counts; the snapshot breakdown stores the applied versions: a figure labelled with one rule set while computed under two is impossible
    public async Task CSE_R6_02_GivenPmKpiV2WithDifferentSkipRule_WhenComplianceComputed_ThenDisplayedDefinitionNamesTheAppliedVersions()
    {
        var f = await FixtureAsync(fx, "g4-cse02-mixed");
        var pm = await PmAsync(f);
        await PmKpiV2Async(f);
        await CycleAsync(f, pm, Oct.AddDays(3), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(6), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(20), "skipped", 2);

        var snap = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);

        Value(snap, 2m, 3m, 66.7m, 1, "pm.compliance per cycle's own PM KPI definition version (K307)");
        var shown = await DisplayedAsync(f, snap);
        Assert.True(NamesVersion(shown, 1) && NamesVersion(shown, 2) && shown.Contains("cycle", StringComparison.OrdinalIgnoreCase),
            "the displayed definition of the period names PM KPI definition v1 and v2 with their cycle counts: " + shown);
        var breakdown = await SnapshotBreakdownAsync(f, snap);
        Assert.True(breakdown.Contains("version", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(breakdown, @"\b1\b") && Regex.IsMatch(breakdown, @"\b2\b"),
            "the snapshot breakdown stores the applied PM KPI definition versions (1 and 2): " + breakdown);
    }

    [Fact] // CSE-R6-02 sibling (ruling): a period whose cycles all snapshotted PM KPI v1 shows just that version (v1 named, v2 not), and the breakdown stores version 1 only
    public async Task CSE_R6_02_GivenSingleVersionPeriod_WhenComplianceComputed_ThenDisplayedDefinitionNamesOnlyThatVersion()
    {
        var f = await FixtureAsync(fx, "g4-cse02-single");
        var pm = await PmAsync(f);
        await PmKpiV2Async(f);
        await CycleAsync(f, pm, Oct.AddDays(3), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(6), "skipped", 1);

        var snap = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);

        Value(snap, 1m, 1m, 100.0m, 1, "skipped excluded under v1");
        var shown = await DisplayedAsync(f, snap);
        Assert.True(NamesVersion(shown, 1) && !NamesVersion(shown, 2), "the displayed definition names v1 only: " + shown);
        var breakdown = await SnapshotBreakdownAsync(f, snap);
        Assert.True(breakdown.Contains("version", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(breakdown, @"\b1\b") && !Regex.IsMatch(breakdown, @"\b2\b"),
            "the snapshot breakdown stores version 1 only: " + breakdown);
    }

    // ================================================================================================ CSE-R6-03 (ruling: regulated only)

    private async Task<Guid> PmScheduleAsync(Fx f, bool regulated)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, kind, regulated, hard_max_value, hard_max_unit, source_citation, interval_effective_date,
                                         missed_cycle_policy, open_order_policy, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, @name, 'active', 'inspection_periodic', @reg, @hm, @hu, @cit, @ied, @mcp, 'create_new', @type, @prio, 7,
                    'from_previous_due', @a, @a)
            """, ("o", f.Org), ("id", id), ("num", "PM-" + Hex(8)), ("name", "Vessel inspection (QA G4) " + Hex(6)), ("reg", regulated), ("hm", regulated ? (object)12 : null), ("hu", regulated ? "months" : null),
            ("cit", regulated ? "QA synthetic code section 1" : null), ("ied", regulated ? (object)new DateOnly(2025, 1, 1) : null),
            ("mcp", regulated ? "immediate_overdue" : "latest_only"), ("type", f.C.X.TypeRoutinePm), ("prio", f.C.X.PrioRoutine), ("a", f.C.AdminId));
        return id;
    }

    private async Task<string> OverdueInspectionAsync(Fx f, Guid asset, Guid schedule, DateOnly due)
    {
        var number = "INS-" + Hex(8);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.inspection_instance (org_id, id, number, tier, source, state, pm_schedule_id, pm_instance_id, pm_cycle_id, asset_id, site_id, due_local_date,
                site_tz_id, created_at, created_by, updated_by)
            VALUES (@o, @id, @num, 'periodic', 'generated', 'due', @p, @pi, @cy, @asset, @site, @due, 'America/Chicago', TIMESTAMPTZ '2025-09-01 12:00:00+00', @a, @a)
            """, ("o", f.Org), ("id", Guid.CreateVersion7()), ("num", number), ("p", schedule), ("pi", Guid.CreateVersion7()), ("cy", Guid.CreateVersion7()),
            ("asset", asset), ("site", f.Site), ("due", due), ("a", f.C.AdminId));
        return number;
    }

    [Fact] // CSE-R6-03 (ruling): one regulated and one non-regulated inspection overdue at the site in October: cmp.inspections_overdue counts 1 (regulated only), RW-CM-01 lists the regulated one and not the other, and the definition text no longer speaks of cancelled inspections
    public async Task CSE_R6_03_GivenNonRegulatedOverdueInspection_WhenInspectionsOverdueComputed_ThenNotCounted()
    {
        var f = await FixtureAsync(fx, "g4-cse03");
        var (asset, _) = await AssetAsync(fx, f, "Inspected vessel (G4)");
        var regulated = await OverdueInspectionAsync(f, asset, await PmScheduleAsync(f, true), Oct.AddDays(4));
        var plain = await OverdueInspectionAsync(f, asset, await PmScheduleAsync(f, false), Oct.AddDays(5));

        var snap = await ComputeAsync(f.Admin, "cmp.inspections_overdue", f.Site, Oct);
        Value(snap, null, null, 1m, 0, "regulated inspections overdue only");

        var run = R3Fix.RunRows(await R3Fix.RunOkAsync(f.Admin, "RW-CM-01", $"siteId={f.Site}")).Select(r => Text(r)).ToList();
        Assert.Contains(run, r => r.Contains(regulated, StringComparison.Ordinal));
        Assert.DoesNotContain(run, r => r.Contains(plain, StringComparison.Ordinal));

        var text = S(VersionOf(await KpiOkAsync(f.Admin, "cmp.inspections_overdue"), 1), "formulaText") ?? string.Empty;
        Assert.DoesNotContain("cancelled", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("regulated", text, StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================================================ CSE-R6-04 / CSE-R6-17 (delivered file)

    /// <summary>
    /// A user (email returned) holding <paramref name="main"/> on all sites, plus one extra role per (permissions, sites) assignment; a CSV schedule
    /// of a stock report with a cost column to that user, run once. Returns (user, email, delivery, extra role ids).
    /// </summary>
    private async Task<(Guid User, string Email, Guid Delivery, Guid[] Extra, string PartA, string PartB)> DeliveredAsync(Ctx c, string key, string[] main,
        params (string[] Perms, Guid[] Sites)[] extra)
    {
        var (pa, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        var (pb, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteB, 4m);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock on hand (QA G4) " + Hex(4), _spec?.Invoke(c) ?? R3Fix.Spec("ds_stock", ["part", "site", "on_hand", "average_unit_cost"]));
        await R3.UseSinkAsync(c.Admin, Sink);
        var email = $"{key}.{Hex(8)}@{c.W.I.Code}.test".ToLowerInvariant();
        var user = await fx.CreateUserWithRoleAsync(c.Org, "Recipient " + Hex(4), email, await RoleAsync(c.Admin, key + "-main", main));
        var roles = new List<Guid>();
        foreach (var (perms, sites) in extra)
        {
            var role = await RoleAsync(c.Admin, key + "-x" + roles.Count, perms);
            roles.Add(role);
            await Inv.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{user}/role-assignments",
                new { roleId = role, allSites = sites.Length == 0, siteIds = sites, reason = "Report recipient (QA G4)" }), "assign extra role");
        }

        var schedule = await R4Fix.ScheduleOkAsync(c.Admin, R4Fix.ScheduleBody("Weekly stock (QA G4) " + Hex(6), report, [user]));
        Assert.Equal(1, await R4Fix.MakeDueAsync(fx, c.Org, schedule));
        await R4Fix.RunScheduleJobAsync(fx, c.Org);
        var delivery = await R4Fix.CsvDeliveryAsync(fx, c.Org, schedule, user) ?? throw new Xunit.Sdk.XunitException("the recipient has a delivered csv_file");
        return (user, email, delivery, [.. roles], (string)(await Inv.GetPartAsync(c.Admin, pa))["partNumber"]!, (string)(await Inv.GetPartAsync(c.Admin, pb))["partNumber"]!);
    }

    private async Task RevokeAsync(Ctx c, Guid user, Guid role)
    {
        var assignment = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.role_assignment WHERE user_id = @u AND role_id = @r LIMIT 1", ("u", user), ("r", role)));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await c.Admin.PostAsync($"/api/v1/users/role-assignments/{assignment}/revoke", new { reason = "Moved to another team (QA G4)" }));
    }

    private static async Task<(HttpResponseMessage Res, string Text)> OpenAsync(ApiClient c, Guid delivery)
    {
        var res = await c.GetAsync($"{R4Fix.Deliveries}/{delivery}/file");
        return (res, new UTF8Encoding(false).GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('﻿'));
    }

    /// <summary>The saved report spec the next DeliveredAsync uses (null = the stock report with a cost column; one test instance per test).</summary>
    private Func<Ctx, Dictionary<string, object?>>? _spec;

    private static readonly string[] RecipientMain = ["reports.view", "reports.export", "inventory.view", "inventory.export"];

    [Fact] // CSE-R6-04 (K327, RPT-03): a delivered CSV with the cost column; the recipient then loses work_orders.view_costs (keeps reports.view/export and the source verbs): opening the file is 404 (the report's first suggestion); precondition: the delivery is stored cost_included true
    public async Task CSE_R6_04_GivenDeliveredCostCsv_WhenRecipientLosesViewCosts_ThenFile404()
    {
        var c = await CtxAsync(fx, "g4-cse04-cost");
        var d = await DeliveredAsync(c, "g4c04c", RecipientMain, (["work_orders.view_costs"], []));
        Assert.Equal("true", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT cost_included::text FROM app.report_delivery WHERE id = @d", ("d", d.Delivery))));

        await RevokeAsync(c, d.User, d.Extra[0]); // revoking ends the recipient's sessions: the first sign-in happens after it (a real user signing in again)

        var session = await fx.SessionAsync(c.W.I.Code, d.Email);
        Assert.Equal(HttpStatusCode.OK, (await AccessAsync(session)).StatusCode); // signed in and still a report reader
        var (after, body) = await OpenAsync(session, d.Delivery);
        Assert.True(after.StatusCode == HttpStatusCode.NotFound, $"the cost file is 404 once view_costs is gone, got {(int)after.StatusCode}: {body[..Math.Min(200, body.Length)]}");
    }

    [Fact] // CSE-R6-04 sibling: the file was delivered with Site A and Site B rows (inventory verbs at A and at B through two assignments); the Site B assignment is revoked: opening the file is 404 (the current site set is not a superset of the delivery-time set)
    public async Task CSE_R6_04_GivenDeliveredCsv_WhenRecipientLosesSite_ThenFile404()
    {
        var c = await CtxAsync(fx, "g4-cse04-site");
        var d = await DeliveredAsync(c, "g4c04s", ["reports.view", "reports.export"],
            (["inventory.view", "inventory.export"], [c.SiteA]), (["inventory.view", "inventory.export"], [c.SiteB]));
        await RevokeAsync(c, d.User, d.Extra[1]); // revoking ends the recipient's sessions: the first sign-in happens after it

        var session = await fx.SessionAsync(c.W.I.Code, d.Email);
        Assert.Equal(HttpStatusCode.OK, (await AccessAsync(session)).StatusCode); // signed in and still a report reader (inventory at Site A)
        var (after, body) = await OpenAsync(session, d.Delivery);
        Assert.True(after.StatusCode == HttpStatusCode.NotFound, $"the file holding Site B rows is 404 once Site B is gone, got {(int)after.StatusCode}: {body[..Math.Min(200, body.Length)]}");
    }

    [Fact] // CSE-R6-17: the delivered CSV download answers Cache-Control with private and no-store (as the other file routes do)
    public async Task CSE_R6_17_GivenDeliveryFile_WhenDownloaded_ThenPrivateNoStore()
    {
        var c = await CtxAsync(fx, "g4-cse17");
        var d = await DeliveredAsync(c, "g4c17", RecipientMain);
        var (res, _) = await OpenAsync(await fx.SessionAsync(c.W.I.Code, d.Email), d.Delivery);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cc = res.Headers.CacheControl;
        Assert.True(cc is not null && cc.NoStore && cc.Private, "Cache-Control: private, no-store; got " + (cc?.ToString() ?? "none"));
    }

    // ================================================================================================ CSE-R6-05 (C-09)

    [Fact] // CSE-R6-05 / C-09: a person with service_accounts.administer but NOT reports.administer is refused 403 on edit (widening types and sites), rotate-secret, pause, resume and revoke; the subscription is unchanged (types, sites, secret version, state); an administrator holding both may edit (positive control)
    public async Task CSE_R6_05_GivenOnlyServiceAccountsAdminister_WhenManagingWebhook_Then403AndUnchanged()
    {
        var c = await CtxAsync(fx, "g4-cse05");
        var (account, _, _) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        var type = await R4Fix.EventTypeAsync(c.Admin, "workordercreated");
        var all = (await R4Fix.EventTypesAsync(c.Admin)).Where(t => R4Fix.Letters(t).StartsWith("workorder", StringComparison.Ordinal)).ToArray();
        var sub = Inv.Id(await R4Fix.Ok2xxAsync(await R4Fix.SubscribeAsync(c.Admin, R4Fix.SubscriptionBody("QA hook " + Hex(6), account, [type], [c.SiteA], "https://bi.example.test/hook")), "subscribe"));
        var accountsOnly = await c.PermsAsync(fx, "g4c05-sa", [], "reports.view", "service_accounts.view", "service_accounts.administer", "work_orders.view");
        string Row() => $"SELECT event_types::text || '|' || coalesce(site_ids::text, 'all') || '|' || secret_version || '|' || state FROM app.webhook_subscription WHERE id = '{sub}'";
        var before = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, Row()));
        async Task<int> RvAsync() => I(await Inv.StatusAsync(await c.Admin.GetAsync($"{R4Fix.Webhooks}/{sub}"), HttpStatusCode.OK, "GET webhook"), "rowVersion") ?? 1;

        var edit = await R3Fix.PutOpAsync(accountsOnly.Client, $"{R4Fix.Webhooks}/{sub}", new { eventTypes = all, siteIds = Array.Empty<Guid>(), rowVersion = await RvAsync() });
        Assert.True(edit.StatusCode == HttpStatusCode.Forbidden, $"edit (widening) without reports.administer: 403, got {(int)edit.StatusCode}");
        foreach (var action in new[] { "rotate-secret", "pause", "resume", "revoke" })
        {
            var res = await WriteAsync(accountsOnly.Client, $"{R4Fix.Webhooks}/{sub}/{action}", new { reason = "Feed review (QA G4)", rowVersion = await RvAsync() });
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{action} without reports.administer: 403, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(before, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, Row())));
        var ok = await R3Fix.PutOpAsync(c.Admin, $"{R4Fix.Webhooks}/{sub}", new { siteIds = new[] { c.SiteA, c.SiteB }, rowVersion = await RvAsync() });
        Assert.True((int)ok.StatusCode is >= 200 and < 300, $"positive control: the administrator (both rights) edits, got {(int)ok.StatusCode}");
    }

    // ================================================================================================ CSE-R6-06 / 07 (bad actors)

    [Fact] // CSE-R6-06: asset.bad_actors with rank_by = cost in force: a live read by a caller without work_orders.view_costs is restricted (no items, no cost-ordered ranking; 403 also accepted); the administrator still gets the list (positive control)
    public async Task CSE_R6_06_GivenBadActorsRankByCost_WhenLiveReadWithoutViewCosts_ThenRestrictedNoItems()
    {
        var f = await FixtureAsync(fx, "g4-cse06");
        var today = await TodayAsync(fx, f.Org);
        await DraftAndApproveAsync(f.C, BadActors, "rank_by", "cost", today);
        var (asset, _) = await AssetAsync(fx, f, "Costly pump (G4)");
        var day = today.AddDays(-10);
        var start = Chi(day.Year, day.Month, day.Day, 10);
        await BreakdownAsync(fx, f, start.AddHours(1), null, Line(asset, start.AddMinutes(5)));
        await IntervalAsync(fx, f, asset, start, start.AddHours(5));
        var viewer = await f.C.PermsAsync(fx, "g4c06-view", [], "reports.view", "reports.export", "assets.view", "work_orders.view");

        var admin = await Inv.StatusAsync(await LiveAsync(f.Admin, BadActors, f.Site), HttpStatusCode.OK, "admin live");
        Assert.True(admin["items"] is JsonArray { Count: > 0 }, "positive control: the administrator gets the ranking: " + Text(admin));

        var res = await LiveAsync(viewer.Client, BadActors, f.Site);
        var body = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == HttpStatusCode.Forbidden) return;
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"live read: 200 restricted or 403, got {(int)res.StatusCode}: {body}");
        var live = JsonNode.Parse(body) as JsonObject ?? [];
        Assert.True(live["items"] is null or JsonArray { Count: 0 }, "no cost-ordered items without view_costs: " + body);
        Assert.True(live["value"] is null, "restricted: no value: " + body);
        Assert.DoesNotContain(asset.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // CSE-R6-07: top_n 2, three downtime assets at each of two sites: the all-sites live read merges, re-ranks and lists at most 2 items with value 2 (or refuses a live bad-actors read without a siteId); never the sum of each site's top 2 (4) without a list
    public async Task CSE_R6_07_GivenTwoSites_WhenBadActorsLiveAllSites_ThenAtMostTopNItemsAndValue()
    {
        var f = await FixtureAsync(fx, "g4-cse07");
        var today = await TodayAsync(fx, f.Org);
        await DraftAndApproveAsync(f.C, BadActors, "top_n", 2, today);
        var site2 = await fx.CreateSiteAsync(f.Org, "G4 Plant " + Hex(4), "G4" + Hex(4));
        var loc2 = await fx.LocationAsync(f.Org, site2, "Bay " + Hex(4));
        var day = today.AddDays(-10);
        var start = Chi(day.Year, day.Month, day.Day, 8);
        for (var i = 0; i < 6; i++)
        {
            var loc = i < 3 ? f.Loc : loc2;
            var (asset, _) = await AssetAsync(fx, f, $"Bad actor G4 {i}", loc);
            await IntervalAsync(fx, f, asset, start, start.AddHours(1 + i), location: loc);
        }

        var res = await LiveAsync(f.Admin, BadActors);
        var body = await res.Content.ReadAsStringAsync();
        if ((int)res.StatusCode is 400 or 422) return; // the alternative fix: refuse live bad actors without a siteId
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"live all sites: 200, got {(int)res.StatusCode}: {body}");
        var live = JsonNode.Parse(body) as JsonObject ?? [];
        Assert.True(live["items"] is JsonArray { Count: 2 }, "the merged, re-ranked top 2 is listed: " + body);
        Assert.True(N(live, "value") == 2m, "value = the number of assets listed (2), never the sum of each site's top N: " + body);
    }

    // ================================================================================================ CSE-R6-08 (RW-AS-01 vs cost.downtime)

    [Fact] // CSE-R6-08: cost.downtime v2 with rate_source flat 120.00 in force for November 2025, one 6 h interval of an asset without its own or class rate: the KPI is 720.00 and RW-AS-01's downtime_cost for that interval sums to the same 720.00 (one rule, one figure)
    public async Task CSE_R6_08_GivenFlatRate_WhenRwAs01SummedForClosedPeriod_ThenEqualsCostDowntimeSnapshot()
    {
        var f = await FixtureAsync(fx, "g4-cse08");
        var (asset, tag) = await AssetAsync(fx, f, "Unrated pump (G4)");
        await IntervalAsync(fx, f, asset, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 12));
        var v2 = await DraftOkAsync(f.Admin, CostDowntime, Merge(await ParamsAsync(f.Admin, CostDowntime), new JsonObject { ["rate_source"] = "flat", ["flat_usd_per_hour"] = 120.00m }),
            await TodayAsync(fx, f.Org));
        var no = I(v2, "versionNo")!.Value;
        await Inv.OkAsync(await ApproveAsync(f.C.Admin2, CostDowntime, no), "approve the flat rate");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-11-01' WHERE org_id = @o AND id = @v",
            ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, no)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-01-01', effective_to = DATE '2025-10-31' WHERE org_id = @o AND id = @v",
            ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, 1)));

        var kpi = await ComputeAsync(f.Admin, CostDowntime, f.Site, Nov);
        Value(kpi, null, null, 720.00m, 2, "cost.downtime at the flat rate (precondition)");

        var run = await R3Fix.RunOkAsync(f.Admin, "RW-AS-01", $"siteId={f.Site}&from=2025-11-01&to=2025-11-30");
        var rows = R3Fix.RunRows(run).Where(r => Text(r).Contains(tag, StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1, "RW-AS-01 lists the interval: " + Text(run));
        Assert.True(N(rows[0], "downtime_cost") == 720.00m, "RW-AS-01 downtime_cost equals the cost.downtime figure 720.00 under the same rate rule: " + Text(rows[0]));
    }

    // ================================================================================================ CSE-R6-09 (budget vs actual time basis)

    [Fact] // CSE-R6-09: budget labor 10000.00 for March 2026; 1000.00 frozen on 5 March: the 5 March day snapshot reads 10.0 percent; 2000.00 frozen on 6 March later; recomputing 5 March gives the same value (actuals bounded by the period end; a refusal of day grain is also accepted)
    public async Task CSE_R6_09_GivenCostFrozenDay6_WhenDay5Recomputed_ThenValueUnchanged()
    {
        var f = await FixtureAsync(fx, "g4-cse09");
        var march = new DateOnly(2026, 3, 1);
        await Inv.OkAsync(await WriteAsync(f.Admin, Budgets, new Dictionary<string, object?>
        {
            ["siteId"] = f.Site, ["periodStart"] = Day(march), ["category"] = "labor", ["amountUsd"] = 10000.00m, ["note"] = "Plant plan (QA G4)", ["reason"] = null,
        }), "set budget");
        var (a, _) = await AssetAsync(fx, f, "Budget pump (G4)");
        JsonObject Cost(DateTimeOffset at, decimal labor) => new()
        {
            ["labor_cost"] = labor, ["parts_cost"] = 0m, ["other_cost"] = 0m, ["total_cost"] = labor, ["cost_frozen_at"] = at, ["first_completed_at"] = at.AddHours(-1), ["first_closed_at"] = at,
        };
        await OrderAsync(fx, f, Cost(new DateTimeOffset(2026, 3, 5, 15, 0, 0, TimeSpan.Zero), 1000.00m), Line(a));
        var day5 = new DateOnly(2026, 3, 5);

        var first = await RecomputeAsync(f.Admin, BudgetVsActual, f.Site, day5, "QA day snapshot (G4)");
        if ((int)first.StatusCode is 400 or 422) return; // the alternative fix: this KPI is snapshotted at month grain only
        var before = await Inv.StatusAsync(first, HttpStatusCode.OK, "compute 5 March");
        Value(before, null, null, 10.0m, 1, "5 March: 1000 of 10000 frozen by the end of the day");

        await OrderAsync(fx, f, Cost(new DateTimeOffset(2026, 3, 6, 15, 0, 0, TimeSpan.Zero), 2000.00m), Line(a));
        var again = await Inv.StatusAsync(await RecomputeAsync(f.Admin, BudgetVsActual, f.Site, day5, "QA late recompute (G4)"), HttpStatusCode.OK, "recompute 5 March");
        Value(again, null, null, 10.0m, 1, "5 March recomputed after 6 March costs: unchanged (never month-to-date beyond the period)");
    }

    // ================================================================================================ CSE-R6-10 (roll-up after a site recompute)

    [Fact] // CSE-R6-10: planted day rows Site A 5, Site B 3 and roll-up 8; a site A recompute of that day: the all-sites trend point equals the recomputed Site A value plus Site B (the roll-up is re-run), never the stale 8
    public async Task CSE_R6_10_GivenOldSiteDayRecomputed_WhenTrendReadAllSites_ThenRollUpEqualsSiteRows()
    {
        var c = await CtxAsync(fx, "g4-cse10");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-20);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, day, 5m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteB, day, 3m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, null, day, 8m);

        var recomputed = await Inv.StatusAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, day, "Late closeout entered (QA G4)"), HttpStatusCode.OK, "recompute Site A");
        var siteA = N(recomputed, "value") ?? 0m;
        Assert.NotEqual(5m, siteA); // precondition: the recompute changed the Site A figure

        var point = Point(await TrendOkAsync(c.Admin, Backlog, null, "day", 31), day);
        Assert.True(point is not null && N(point, "value") == siteA + 3m, $"the roll-up equals the current site rows ({siteA} + 3), never the stale 8: {Text(point)}");
    }

    // ================================================================================================ CSE-R6-11 (packet audit trail)

    [Fact] // CSE-R6-11 / D14: a completed work order: every audit event keyed to its closeout rounds and part lines is in the packet's audit_trail.json (entity id and action); the order's own events still are
    public async Task CSE_R6_11_GivenClosedOutWorkOrder_WhenPacketBuilt_ThenTrailHoldsEveryCloseoutAndPartLineEvent()
    {
        var c = await CtxAsync(fx, "g4-cse11");
        var wo = await OrderAtAsync(fx, c, siteB: false, status: "completed");
        var children = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, """
            SELECT e.entity_id::text || '|' || e.action FROM audit.audit_event e
            WHERE e.entity_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w UNION ALL SELECT id FROM app.work_order_part_line WHERE work_order_id = @w)
            ORDER BY e.seq
            """, ("w", wo)));
        Assert.True(children.Count > 0, "precondition: the closeout wrote audit events keyed to its round");

        var id = Inv.Id(await R4Fix.Ok2xxAsync(await Inv.OpPostAsync(c.Admin, R4Fix.Exports, new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = "work_order", ["entityId"] = wo, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null,
        }), "request packet"));
        JsonObject? job = null;
        for (var i = 0; i < 10 && (job is null || !R4Fix.IsReady(job)); i++)
        {
            await R4Fix.RunQueuedAsync(fx, c.Org);
            job = await Inv.StatusAsync(await c.Admin.GetAsync($"{R4Fix.Exports}/{id}"), HttpStatusCode.OK, "GET packet");
        }

        Assert.True(job is not null && R4Fix.IsReady(job), "the packet is ready: " + Text(job));
        var zip = await R4Fix.UnzipAsync(await R4Fix.DownloadPacketAsync(c.Admin, id));
        var trail = Encoding.UTF8.GetString(zip.Single(e => e.Key.EndsWith("audit_trail.json", StringComparison.Ordinal)).Value);
        Assert.Contains(wo.ToString(), trail, StringComparison.OrdinalIgnoreCase);
        foreach (var row in children)
        {
            var parts = row.Split('|');
            Assert.True(trail.Contains(parts[0], StringComparison.OrdinalIgnoreCase) && trail.Contains(parts[1], StringComparison.Ordinal),
                $"the audit trail holds {parts[1]} of {parts[0]}");
        }
    }

    // ================================================================================================ CSE-R6-12 (alert audit payload)

    [Fact] // CSE-R6-12: an alert on cost.per_wo (needs cost) fires: the reporting.alert.fired audit row carries no value and no threshold (null or absent; the snapshot id may stay)
    public async Task CSE_R6_12_GivenCostKpiAlertFires_WhenAuditRead_ThenNoValue()
    {
        var f = await FixtureAsync(fx, "g4-cse12");
        await R3.UseSinkAsync(f.Admin, Sink);
        var (a, _) = await AssetAsync(fx, f, "Cost pump (G4)");
        var yesterday = (await TodayAsync(fx, f.Org)).AddDays(-1);
        var at = Chi(yesterday.Year, yesterday.Month, yesterday.Day, 12);
        await OrderAsync(fx, f, new JsonObject
        {
            ["labor_cost"] = 475.00m, ["parts_cost"] = 0m, ["other_cost"] = 0m, ["total_cost"] = 475.00m, ["cost_frozen_at"] = at, ["first_completed_at"] = at.AddHours(-1), ["first_closed_at"] = at,
        }, Line(a));
        var rule = Inv.Id(await Inv.OkAsync(await R3Fix.CreateAlertAsync(f.Admin, R3Fix.AlertBody(CostPerWo, f.Site, "above", 1m, [f.C.Admin2Id], name: "QA cost alert per order")), "create cost alert"));
        var seq = await SeqAsync(fx, f.Org);

        await RunSnapshotJobAsync(fx, f.Org);

        Assert.True(await R3Fix.FiringsAsync(fx, f.Org, rule) >= 1, "precondition: the cost alert fired");
        var payloads = await fx.AsAppAsync(f.Org, cn => Sql.RowsAsync(cn, "SELECT coalesce(new_value::text, '{}') FROM audit.audit_event WHERE action = @a AND seq > @s",
            ("a", R3Fix.AlertFired), ("s", seq)));
        Assert.NotEmpty(payloads);
        foreach (var p in payloads)
        {
            var json = JsonNode.Parse(p) as JsonObject ?? [];
            Assert.True(json["value"] is null && json["threshold"] is null, "a cost KPI firing audits no value and no threshold: " + p);
            // deterministic (test-only fix): the frozen cost 475 never appears as a JSON number anywhere in the payload (a substring check matched a random rule name)
            Assert.DoesNotContain(R3Fix.Objects(json).SelectMany(o => o.Select(kv => kv.Value)), v => v is JsonValue n && n.TryGetValue<decimal>(out var d) && d == 475m);
        }
    }

    // ================================================================================================ CSE-R6-14 (receipt view)

    [Fact] // CSE-R6-14: a 6000.00 USD held line over the 5000 administer band: a purchasing.view user who cannot see prices and cannot approve reads the receipt with decision.requiredLevel null (no band disclosed)
    public async Task CSE_R6_14_GivenNoPriceViewer_WhenReceiptRead_ThenRequiredLevelNull()
    {
        var x = await Inv.CtxAsync(fx, "g4-cse14");
        await Inv.OrgRulesAsync(fx, x, "purchasing.approval",
            ("rows", new object[] { new Dictionary<string, object?> { ["category"] = "any", ["over_amount_usd"] = 5000, ["required_level"] = "administer" } }),
            ("approval_always_required", true), ("split_window_hours", 24));
        var chain = await Inv.PoChainAsync(fx, x, 100m, 59m);
        var receiver = await Inv.ReceiverAsync(fx, x, "g4c14-receiver");
        await Inv.OkAsync(await Inv.PoReceiveAsync(receiver.Client, chain.Po, null, Inv.RcvLine(chain.PoLine, 100m, chain.Main, 60m)), "receive at a variance");
        var line = Assert.Single(await Inv.ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("held", S(line, "state"));
        var viewer = await x.RoleUserAsync(fx, "g4c14-viewer", "purchasing.view", "inventory.view");

        var view = await Inv.StatusAsync(await viewer.Client.GetAsync($"{Inv.Api}/purchasing/receipts/{S(line, "po_receipt_id")}"), HttpStatusCode.OK, "GET receipt as viewer");
        var lineView = Inv.Items(view["lines"]).Single(l => Inv.Id(l) == Inv.Id(line));
        var decision = lineView["decision"] as JsonObject ?? [];
        Assert.True(decision["requiredLevel"] is null, "no required level for a viewer without price or approve rights: " + Text(decision));
        Assert.DoesNotContain("administer", Text(lineView), StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================================================ CSE-R6-15 (retention_released free text)

    [Fact] // CSE-R6-15 / K279: restoring a spam request with a reason naming the submitter: requests.request.retention_released carries ids and counts only (no reason, no free text); the transition event keeps the reason
    public async Task CSE_R6_15_GivenSpamRestoredWithReason_WhenRetentionReleasedAudited_ThenNoFreeText()
    {
        var x = await Tq.SetupAsync(fx, "g4-cse15");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Junk (QA G4)" });
        var seq = await Inv.MaxSeqAsync(fx, x.Org);
        const string reason = "Called the submitter Jane Roe, a real leak (QA G4)";

        await Tq.ActOkAsync(x.Admin, id, "restore", new { reason });

        var rows = await fx.AsAppAsync(x.Org, cn => Sql.RowsAsync(cn, """
            SELECT coalesce(reason, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(old_value::text, '') FROM audit.audit_event WHERE action = @a AND seq > @s
            """, ("a", "requests.request.retention_released"), ("s", seq)));
        Assert.True(rows.Count == 1, "precondition: one retention_released event");
        Assert.DoesNotContain("Jane Roe", rows[0], StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.spam_restored' AND seq > @s AND reason LIKE '%Jane Roe%'", ("s", seq)));
    }

    // ================================================================================================ CSE-R6-16 (BI oracle)

    [Fact] // CSE-R6-16: reporting.bi_kpi_cost_free answers false for another organization's KPI to a login registered to A, and false to an unregistered ww_reporting member; the registered login still gets true for its own non-cost KPI (positive control)
    public async Task CSE_R6_16_GivenBiLogins_WhenCostFreeCalledForOtherOrganization_ThenFalse()
    {
        var a = await CtxAsync(fx, "g4-cse16-a");
        var b = await CtxAsync(fx, "g4-cse16-b");
        var ownKpi = await DefinitionIdAsync(fx, a.Org, Backlog);
        var otherKpi = await DefinitionIdAsync(fx, b.Org, Backlog);
        string l1 = $"qa_bi_g4a_{Hex(8).ToLowerInvariant()}", l3 = $"qa_bi_g4u_{Hex(8).ToLowerInvariant()}";
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        foreach (var r in new[] { l1, l3 }) await Sql.ExecAsync(su, $"CREATE ROLE {r} LOGIN IN ROLE ww_reporting");
        await Sql.ExecAsync(su, $"SELECT reporting.register_bi_login('{l1}', '{a.Org}'::uuid)");

        async Task<bool> CostFreeAs(string role, Guid org, Guid kpi)
        {
            await Sql.ExecAsync(su, $"SET LOCAL ROLE {role}");
            var v = await Sql.ScalarAsync<bool>(su, "SELECT reporting.bi_kpi_cost_free(@o, @k)", ("o", org), ("k", kpi));
            await Sql.ExecAsync(su, "RESET ROLE");
            return v;
        }

        Assert.True(await CostFreeAs(l1, a.Org, ownKpi), "positive control: the registered login's own non-cost KPI");
        Assert.False(await CostFreeAs(l1, b.Org, otherKpi), "a login registered to A learns nothing about B's KPI");
        Assert.False(await CostFreeAs(l3, b.Org, otherKpi), "an unregistered ww_reporting member fails closed");
        await tx.RollbackAsync();
    }

    // ================================================================================================ CSE-R6-24 (purge without a DELETE path)

    [Fact] // CSE-R6-24 / RS9: a purge policy for report_delivery, webhook_event or webhook_delivery_log (no DELETE grant, no owner-run purge path) is refused 422 at creation; nothing reaches an approvable draft
    public async Task CSE_R6_24_GivenNoDeletePath_WhenPurgePolicyCreatedForRun6AppendOnlyTables_Then422()
    {
        var c = await CtxAsync(fx, "g4-cse24");
        foreach (var code in new[] { "report_delivery", "webhook_event", "webhook_delivery_log" })
        {
            var type = await fx.RecordTypeIdAsync(c.Org, code);
            var res = await c.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = type });
            Assert.True((int)res.StatusCode == 422, $"{code}: purge policy refused 422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }
    }

    // ================================================================================================ CSE-R6-26 (needs_cost at the floor)

    [Fact] // CSE-R6-26: as ww_app in the organization's scope, UPDATE kpi_definition SET needs_cost = false on cost.planned_vs_reactive (a percent cost KPI) raises the guard (WW003); the flag stays true
    public async Task CSE_R6_26_GivenCostKpi_WhenNeedsCostFlippedToFalseAsApp_ThenWw003()
    {
        var c = await CtxAsync(fx, "g4-cse26");
        var ex = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn,
            "UPDATE app.kpi_definition SET needs_cost = false, row_version = row_version + 1 WHERE code = @c", ("c", CostPlannedVsReactive)));
        Assert.True(ex.SqlState == "WW003", $"expected WW003, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal("true", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT needs_cost::text FROM app.kpi_definition WHERE code = @c", ("c", CostPlannedVsReactive))));
    }

    // ================================================================================================ self-close /code-review items (CR_nn)

    [Fact] // CR_01 (WebhookFeed): two events, then the account loses work_orders.view: a poll of a page made only of withheld events advances the cursor past them (next >= the last examined seq); a repeat poll of the same range does not log the same withheld_scope rows again (the range is logged at most once)
    public async Task CR_01_GivenPageOfWithheldEvents_WhenPolledTwice_ThenCursorAdvancesAndRangeLoggedOnce()
    {
        var c = await CtxAsync(fx, "g4-cr01");
        var (account, key, _) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        var type = await R4Fix.EventTypeAsync(c.Admin, "workordercreated");
        var sub = Inv.Id(await R4Fix.Ok2xxAsync(await R4Fix.SubscribeAsync(c.Admin, R4Fix.SubscriptionBody("QA hook " + Hex(6), account, [type])), "subscribe"));
        for (var i = 0; i < 2; i++) await OrderAtAsync(fx, c, siteB: false);
        await R4Fix.RunWebhookJobAsync(fx, c.Org);
        var last = await fx.CountAsync(c.Org, "SELECT coalesce(max(seq), 0) FROM app.webhook_event WHERE subscription_id = @s", ("s", sub));
        Assert.True(last >= 2, "precondition: two events emitted");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.service_account SET permissions = '[\"reports.view\"]'::jsonb, row_version = row_version + 1 WHERE org_id = @o AND id = @a",
            ("o", c.Org), ("a", account)); // the key's account lost work_orders.view (setup)
        Task<long> WithheldAsync() => fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_delivery_log WHERE subscription_id = @s AND outcome = 'withheld_scope'", ("s", sub));
        using var http = R6.Machine(fx, key);

        var first = await R4Fix.PullAsync(http, 0);
        Assert.Empty(R4Fix.ItemsOf(first));
        var next = first["next"]?.GetValue<long>() ?? 0;
        Assert.True(next >= last, $"the cursor advances past the withheld events (next {next}, last examined {last}): {Text(first)}");
        var logged = await WithheldAsync();
        Assert.True(logged >= 1, "precondition: the withheld range is logged");

        await R4Fix.PullAsync(http, 0);
        Assert.Equal(logged, await WithheldAsync());
    }

    [Fact] // CR_02 (KpiApiReads.ValuesAsync): an API key reading /kpis/cost.downtime/values for Site A gets available false, reason "not available to API keys" and no value, even with work_orders.view_costs planted on its account and key (machine clients never get cost)
    public async Task CR_02_GivenKeyWithPlantedViewCosts_WhenCostKpiValuesRead_ThenNotAvailableToApiKeys()
    {
        var c = await CtxAsync(fx, "g4-cr02");
        var today = await TodayAsync(fx, c.Org);
        await PlantSnapshotAsync(fx, c.Org, Downtime, c.SiteA, today.AddDays(-2), 500m);
        var (account, key, keyId) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "QA cost feed", "reports.view", "work_orders.view", "assets.view");
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.service_account SET permissions = permissions || '["work_orders.view_costs"]'::jsonb, row_version = row_version + 1 WHERE org_id = @o AND id = @a
            """, ("o", c.Org), ("a", account));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.api_key SET scopes = array_append(scopes, 'work_orders.view_costs'), row_version = row_version + 1 WHERE org_id = @o AND id = @k",
            ("o", c.Org), ("k", keyId));
        using var http = R6.Machine(fx, key);

        var res = await http.GetAsync($"{R4Fix.KpisApi}/{Downtime}/values?siteId={c.SiteA}&from={Day(today.AddDays(-5))}&to={Day(today.AddDays(-1))}&grain=day");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"values: 200, got {(int)res.StatusCode}: {body}");
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        Assert.True(B(o, "available") == false && S(o, "reason") == "not available to API keys", "available false, not available to API keys: " + body);
        Assert.All(R4Fix.ItemsOf(o["values"]), v => Assert.True(v["value"] is null, "no value: " + Text(v)));
        // K8-142 (disclosed): the planted cost 500 must not appear as a VALUE anywhere in the body; string values (e.g. an asOf
        // timestamp "...22.250055...") are blanked first, because a clock time containing the digits 500 failed this check by
        // chance in the MR8-29 merged-tree run. Was: Assert.DoesNotContain("500", body, StringComparison.Ordinal);
        var numbersOnly = System.Text.RegularExpressions.Regex.Replace(body, "\"(?:[^\"\\\\]|\\\\.)*\"", "\"\"");
        Assert.DoesNotContain("500", numbersOnly, StringComparison.Ordinal);
    }

    [Fact] // CR_03 (pm.compliance text), AMENDED by review finding R3-2 (it supersedes the CR-3 wording "no v2"): October: 2 completed v1 cycles, 1 open v1 cycle (pending, counted nowhere) and 1 cancelled v2 cycle (v2 excludes cancelled): 2 of 2; the text names v1 with its 2 counted cycles AND v2 as excluded (an excluded-only version is named, as excluded); the open cycle is not counted
    public async Task CR_03_GivenPendingAndExcludedCycles_WhenComplianceComputed_ThenTextCountsDenominatorCyclesOnly()
    {
        var f = await FixtureAsync(fx, "g4-cr03");
        var pm = await PmAsync(f);
        await Inv.OkAsync(await f.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions (creates version 1)");
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                               count_consolidated, effective_from, formula_text, reason, created_by, updated_by)
            SELECT org_id, uuidv7(), 2, grace_days_regulated, grace_days_nonregulated, 'excluded', count_skipped, count_suspended, count_consolidated,
                   DATE '2025-10-15', 'Version 2 (QA G4): cancelled cycles excluded.', 'Scheduling review (QA G4)', created_by, updated_by
            FROM app.pm_kpi_definition WHERE org_id = @o AND version = 1
            """, ("o", f.Org)));
        await CycleAsync(f, pm, Oct.AddDays(3), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(6), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(9), "open", 1);
        await CycleAsync(f, pm, Oct.AddDays(20), "cancelled", 2);

        var snap = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);

        Value(snap, 2m, 2m, 100.0m, 1, "two on time of two counted");
        var shown = S(snap, "definitionText") ?? string.Empty;
        Assert.True(shown.Contains("v1 2 cycles", StringComparison.Ordinal) && !shown.Contains("v1 3", StringComparison.Ordinal),
            "v1 with its 2 counted cycles (the open cycle not counted): " + shown);
        Assert.True(NamesVersion(shown, 2) && shown.Contains("excluded", StringComparison.OrdinalIgnoreCase), "v2 named as excluded (R3-2): " + shown);
    }

    [Fact] // CR_04 (downtime dataset): cost.downtime v1 (asset rate 85.00) in force last month and v2 (flat 120.00) from this month: RW-AS-01 costs last month's 2 h interval at the v1 rule (170.00, equal to that month's cost.downtime snapshot) and this month's 2 h interval at the flat rate (240.00)
    public async Task CR_04_GivenRateSourceChangedThisMonth_WhenRwAs01Run_ThenEachIntervalCostsUnderTheVersionInForceAtItsStart()
    {
        var f = await FixtureAsync(fx, "g4-cr04");
        var today = await TodayAsync(fx, f.Org);
        // the v2 month: this month when today is past the 1st, else the previous month (both periods move one month back), so the "v2" interval on the
        // 1st of that month is always in the past and both periods are closed or at least started: never calendar-dependent or vacuous
        var thisMonth = today.Day > 1 ? new DateOnly(today.Year, today.Month, 1) : new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var lastMonth = thisMonth.AddMonths(-1);
        var (asset, tag) = await AssetAsync(fx, f, "Rated pump (G4)");
        await InsertAsync(fx, "downtime_cost_rate", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["applies_to"] = "asset", ["asset_id"] = asset, ["asset_class_id"] = null, ["rate_per_hour"] = 85.00m,
            ["effective_from"] = "2025-01-01", ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });
        await IntervalAsync(fx, f, asset, Chi(lastMonth.Year, lastMonth.Month, 10, 6), Chi(lastMonth.Year, lastMonth.Month, 10, 8));
        await IntervalAsync(fx, f, asset, Chi(thisMonth.Year, thisMonth.Month, 1, 6), Chi(thisMonth.Year, thisMonth.Month, 1, 8)); // before today in every case (see thisMonth)
        var v2 = await DraftOkAsync(f.Admin, CostDowntime, Merge(await ParamsAsync(f.Admin, CostDowntime), new JsonObject { ["rate_source"] = "flat", ["flat_usd_per_hour"] = 120.00m }), today);
        var no = I(v2, "versionNo")!.Value;
        await Inv.OkAsync(await ApproveAsync(f.C.Admin2, CostDowntime, no), "approve the flat rate");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f WHERE org_id = @o AND id = @v",
            ("f", thisMonth), ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, no)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-01-01', effective_to = @t WHERE org_id = @o AND id = @v",
            ("t", thisMonth.AddDays(-1)), ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, 1)));

        var kpi = await ComputeAsync(f.Admin, CostDowntime, f.Site, lastMonth);
        Value(kpi, null, null, 170.00m, 2, "last month's cost.downtime under v1 (precondition)");

        var run = await R3Fix.RunOkAsync(f.Admin, "RW-AS-01", $"siteId={f.Site}&from={Day(lastMonth)}&to={Day(today)}");
        var rows = R3Fix.RunRows(run).Where(r => Text(r).Contains(tag, StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 2, "both intervals listed: " + Text(run));
        var start = new DateTimeOffset(thisMonth.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        foreach (var r in rows)
        {
            var old = DateTimeOffset.Parse(S(r, "started_at")!, System.Globalization.CultureInfo.InvariantCulture) < start;
            Assert.True(N(r, "downtime_cost") == (old ? 170.00m : 240.00m), $"{(old ? "last month at v1 (170.00, = the snapshot)" : "this month at the flat rate (240.00)")}: {Text(r)}");
        }
    }

    [Fact] // CR_06 (delivered file sites): a saved report filtered to Site A delivered to recipients holding the export verbs at A and B: the file covers Site A only, so losing Site B keeps it openable (200), losing Site A makes it 404
    public async Task CR_06_GivenReportFilteredToSiteA_WhenRecipientLosesBThenA_Then200Then404()
    {
        var c = await CtxAsync(fx, "g4-cr06");
        _spec = x => R3Fix.Spec("ds_stock", ["part", "site", "on_hand"], [R3Fix.F("site", "eq", x.SiteA)]);
        string[] inv = ["inventory.view", "inventory.export"];
        var losesB = await DeliveredAsync(c, "g4cr06b", ["reports.view", "reports.export"], (inv, [c.SiteA]), (inv, [c.SiteB]));
        await RevokeAsync(c, losesB.User, losesB.Extra[1]);
        var (res, text) = await OpenAsync(await fx.SessionAsync(c.W.I.Code, losesB.Email), losesB.Delivery);
        Assert.True(res.StatusCode == HttpStatusCode.OK && text.Contains(losesB.PartA, StringComparison.Ordinal),
            $"the Site A file still opens after losing Site B, got {(int)res.StatusCode}: {text[..Math.Min(200, text.Length)]}");

        var losesA = await DeliveredAsync(c, "g4cr06a", ["reports.view", "reports.export"], (inv, [c.SiteA]), (inv, [c.SiteB]));
        await RevokeAsync(c, losesA.User, losesA.Extra[0]);
        var (gone, _) = await OpenAsync(await fx.SessionAsync(c.W.I.Code, losesA.Email), losesA.Delivery);
        Assert.True(gone.StatusCode == HttpStatusCode.NotFound, $"losing Site A makes the Site A file 404, got {(int)gone.StatusCode}");
    }

    [Fact] // CR_07 (MergeRanked): top_n 1, one asset per site with 10.004 h and 10.001 h of downtime: the all-sites live read lists the 10.004 h asset (ranked on the unrounded hours, never a rounded tie broken by tag)
    public async Task CR_07_GivenNearTieAcrossSites_WhenBadActorsLiveAllSites_ThenLongerDowntimeListed()
    {
        var f = await FixtureAsync(fx, "g4-cr07");
        var today = await TodayAsync(fx, f.Org);
        await DraftAndApproveAsync(f.C, BadActors, "top_n", 1, today);
        var site2 = await fx.CreateSiteAsync(f.Org, "G4 Plant " + Hex(4), "G4" + Hex(4));
        var loc2 = await fx.LocationAsync(f.Org, site2, "Bay " + Hex(4));
        async Task<Guid> TaggedAsync(string tag, Guid loc)
        {
            var id = await R4Assets.CreateAssetAsync(f.Admin, R4Assets.NewAsset(f.C.X.S.PumpClass, loc, "Near tie " + tag, tag));
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", id));
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_status_event SET effective_at = TIMESTAMPTZ '2025-01-01 06:00:00+00', created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND asset_id = @a",
                ("o", f.Org), ("a", id));
            return id;
        }

        var longer = await TaggedAsync("ZZ-" + Hex(8), loc2);   // sorts last by tag
        var shorter = await TaggedAsync("AA-" + Hex(8), f.Loc); // sorts first by tag
        var day = today.AddDays(-10);
        var start = Chi(day.Year, day.Month, day.Day, 6);
        await IntervalAsync(fx, f, longer, start, start.AddHours(10.004), location: loc2);
        await IntervalAsync(fx, f, shorter, start, start.AddHours(10.001));

        var live = await Inv.StatusAsync(await LiveAsync(f.Admin, BadActors), HttpStatusCode.OK, "live all sites");
        var item = Assert.Single(Inv.Items(live["items"]));
        Assert.True(S(item, "assetId") == longer.ToString(), $"the 10.004 h asset is the top 1 (not {shorter}): {Text(live)}");
    }

    [Fact] // CR_08 (site recompute roll-up): planted cost.downtime day rows A 100, B 50, roll-up 150; a Site A recompute supersedes the roll-up and writes reporting.snapshot.recomputed for the NEW roll-up snapshot, carrying no cost value (value, numerator, denominator null or absent)
    public async Task CR_08_GivenSiteRecomputeChangingRollUp_WhenAuditRead_ThenRollUpRecomputedAuditedWithoutCost()
    {
        var c = await CtxAsync(fx, "g4-cr08");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-20);
        await PlantSnapshotAsync(fx, c.Org, Downtime, c.SiteA, day, 100m);
        await PlantSnapshotAsync(fx, c.Org, Downtime, c.SiteB, day, 50m);
        var rollUp = await PlantSnapshotAsync(fx, c.Org, Downtime, null, day, 150m);

        await Inv.StatusAsync(await RecomputeAsync(c.Admin, Downtime, c.SiteA, day, "Late downtime entry (QA G4)"), HttpStatusCode.OK, "recompute Site A");

        var fresh = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid?>(cn, "SELECT id FROM app.kpi_snapshot WHERE supersedes_id = @r", ("r", rollUp)));
        Assert.True(fresh is not null, "precondition: the roll-up row was superseded (CSE-R6-10)");
        var payloads = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, "SELECT coalesce(new_value::text, '{}') FROM audit.audit_event WHERE action = @a AND entity_id = @e",
            ("a", SnapshotRecomputed), ("e", fresh!.Value)));
        Assert.True(payloads.Count == 1, $"one {SnapshotRecomputed} event for the new roll-up snapshot, got {payloads.Count}");
        var json = JsonNode.Parse(payloads[0]) as JsonObject ?? [];
        Assert.True(json["value"] is null && json["numerator"] is null && json["denominator"] is null, "no cost value for a cost KPI: " + payloads[0]);
    }

    // ================================================================================================ second self-review round (R2_nn)

    [Fact] // R2_01 (RecomputeAsync, live-only KPI): recomputing asset.bad_actors (a live list, never snapshotted) for Site A and a closed day is refused 422; no snapshot row and no roll-up is written
    public async Task R2_01_GivenLiveOnlyBadActors_WhenSiteRecomputed_Then422AndNothingStored()
    {
        var c = await CtxAsync(fx, "g4-r2-01");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-3);
        Task<long> RowsAsync() => fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id WHERE d.code = @c",
            ("c", BadActors));
        var before = await RowsAsync();

        var res = await RecomputeAsync(c.Admin, BadActors, c.SiteA, day, "Late downtime entry (QA G4)");

        Assert.True((int)res.StatusCode == 422, $"a live-only KPI is never recomputed: 422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await RowsAsync());
    }

    [Fact] // R2_02 (RW-AS-01/02): each downtime row carries the cost.downtime definition version that costed it (a version column, here 1), and both report descriptions state the rule: costed under the cost.downtime version in force on the interval's start day; a KPI period spanning a version change uses the version in force at the period end
    public async Task R2_02_GivenDowntimeReports_WhenRunAndListed_ThenVersionColumnAndRuleStated()
    {
        var f = await FixtureAsync(fx, "g4-r2-02");
        var (asset, tag) = await AssetAsync(fx, f, "Versioned pump (G4)");
        await IntervalAsync(fx, f, asset, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 8));

        var run = await R3Fix.RunOkAsync(f.Admin, "RW-AS-01", $"siteId={f.Site}&from=2025-11-01&to=2025-11-30");
        var row = R3Fix.RunRows(run).Single(r => Text(r).Contains(tag, StringComparison.Ordinal));
        var version = row.FirstOrDefault(kv => kv.Key.Contains("version", StringComparison.OrdinalIgnoreCase));
        Assert.True(version.Key is not null && version.Value?.ToString() == "1", "the row carries the cost.downtime version that costed it (1): " + Text(row));

        var catalog = await R3Fix.CatalogAsync(f.Admin);
        foreach (var code in new[] { "RW-AS-01", "RW-AS-02" })
        {
            var text = S(catalog.First(i => S(i, "code") == code), "description") ?? string.Empty;
            foreach (var phrase in new[] { "cost.downtime", "in force", "start", "period end" })
                Assert.True(text.Contains(phrase, StringComparison.OrdinalIgnoreCase), $"{code} description states '{phrase}': {text}");
        }
    }

    /// <summary>A PM schedule with one instance at <paramref name="site"/> (asset <paramref name="asset"/>); returns (schedule, instance).</summary>
    private async Task<(Guid Schedule, Guid Instance)> PmAtAsync(Ctx c, Guid site, Guid asset)
    {
        var schedule = Guid.CreateVersion7();
        var instance = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, @name, 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", c.Org), ("id", schedule), ("num", "PM-" + Hex(8)), ("name", "Overdue service (QA G4) " + Hex(6)), ("type", c.X.TypeRoutinePm), ("prio", c.X.PrioRoutine),
            ("a", c.AdminId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
            VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
            """, ("o", c.Org), ("id", instance), ("p", schedule), ("asset", asset), ("site", site), ("a", c.AdminId));
        return (schedule, instance);
    }

    /// <summary><paramref name="n"/> open (overdue) cycles due on <paramref name="due"/> of one PM instance, planted in one statement; returns the ids.</summary>
    private async Task<List<string>> OpenCyclesAsync(Ctx c, (Guid Schedule, Guid Instance) pm, DateOnly due, int n)
    {
        await using var su = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(su, "SET session_replication_role = replica");
        return await Sql.RowsAsync(su, """
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, outcome, regulated, grace_days_applied,
                                      kpi_definition_version, site_tz_id, created_by, updated_by)
            SELECT @o, uuidv7(), @i, @p, 'g4-' || @tag || '-' || g, 'calendar', @due, 'open', false, 1, 1, 'America/Chicago', @a, @a FROM generate_series(1, @n) g
            RETURNING id::text
            """, ("o", c.Org), ("i", pm.Instance), ("p", pm.Schedule), ("tag", Hex(8)), ("due", due), ("n", n), ("a", c.AdminId));
    }

    private async Task<(Guid Sub, Guid Account)> PmOverdueSubscriptionAsync(Ctx c, Guid[]? sites)
    {
        var (account, _, _) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "PM feed", "reports.view", "scheduling.view");
        var type = await R4Fix.EventTypeAsync(c.Admin, "pmoverdue");
        var sub = Inv.Id(await R4Fix.Ok2xxAsync(await R4Fix.SubscribeAsync(c.Admin, R4Fix.SubscriptionBody("QA PM hook " + Hex(6), account, [type], sites)), "subscribe pm.overdue"));
        return (sub, account);
    }

    private Task<long> EventsForAsync(Ctx c, Guid sub, string cycleId) =>
        fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_event WHERE subscription_id = @s AND subject_id = @c::uuid", ("s", sub), ("c", cycleId));

    [Fact] // R2_03 (OverdueCyclesAsync batch): 500 open overdue cycles already emitted (the batch size), then one newer overdue cycle: the next emit run writes the pm.overdue event for the newer cycle (the batch never starves on cycles already emitted)
    public async Task R2_03_GivenBatchOfOverdueCyclesAlreadyEmitted_WhenNewerCycleOverdue_ThenItsEventEmitted()
    {
        var c = await CtxAsync(fx, "g4-r2-03");
        var today = await TodayAsync(fx, c.Org);
        var (sub, _) = await PmOverdueSubscriptionAsync(c, null);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.webhook_subscription SET created_at = now() - interval '10 days', row_version = row_version + 1 WHERE org_id = @o AND id = @s",
            ("o", c.Org), ("s", sub)); // subscribed ten days ago (setup), so cycles due five days ago are in its window
        var pm = await PmAtAsync(c, c.SiteA, c.X.PlainAsset);
        await OpenCyclesAsync(c, pm, today.AddDays(-5), 500);
        await R4Fix.RunWebhookJobAsync(fx, c.Org);
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM app.webhook_event WHERE subscription_id = @s", ("s", sub)) >= 500, "precondition: the batch of 500 was emitted");

        var newer = Assert.Single(await OpenCyclesAsync(c, pm, today.AddDays(-1), 1));
        await R4Fix.RunWebhookJobAsync(fx, c.Org);

        Assert.Equal(1L, await EventsForAsync(c, sub, newer));
    }

    [Fact] // R2_04 (subjects of pm.overdue): a subscription narrowed to Site A gets the pm.overdue event for the overdue cycle at Site A and none for the one at Site B
    public async Task R2_04_GivenSiteNarrowedSubscription_WhenCyclesOverdueAtAAndB_ThenOnlySiteAEvent()
    {
        var c = await CtxAsync(fx, "g4-r2-04");
        var today = await TodayAsync(fx, c.Org);
        var (sub, _) = await PmOverdueSubscriptionAsync(c, [c.SiteA]);
        var atA = Assert.Single(await OpenCyclesAsync(c, await PmAtAsync(c, c.SiteA, c.X.PlainAsset), today.AddDays(-1), 1));
        var atB = Assert.Single(await OpenCyclesAsync(c, await PmAtAsync(c, c.SiteB, c.X.Site2Asset), today.AddDays(-1), 1));

        await R4Fix.RunWebhookJobAsync(fx, c.Org);

        Assert.Equal(1L, await EventsForAsync(c, sub, atA));
        Assert.Equal(0L, await EventsForAsync(c, sub, atB));
    }

    [Fact] // R2_05 (OpenAPI x-ww-key-allowed): a reports.create route (POST /reports/builder/run) is marked x-ww-key-allowed false (reports.create is not a machine scope)
    public async Task R2_05_GivenReportsCreateRoute_WhenOpenApiRead_ThenNotKeyAllowed()
    {
        var c = await CtxAsync(fx, "g4-r2-05");
        var res = await c.Admin.GetAsync(R4Fix.OpenApi);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"openapi.json: 200, got {(int)res.StatusCode}");
        var paths = (JsonNode.Parse(body) as JsonObject)?["paths"] as JsonObject ?? [];
        var route = paths.FirstOrDefault(p => p.Key.EndsWith("/reports/builder/run", StringComparison.Ordinal));
        Assert.True(route.Key is not null, "the builder route is documented");
        var post = route.Value?["post"] as JsonObject ?? [];
        Assert.True(post["x-ww-key-allowed"] is JsonValue v && v.TryGetValue<bool>(out var allowed) && !allowed, "x-ww-key-allowed false on a reports.create route: " + Text(post["x-ww-key-allowed"]));
    }

    [Fact] // R2_07 (site recompute audit order): a Site A recompute that also re-runs the roll-up audits the site row first: its reporting.snapshot.recomputed event has a lower seq than the roll-up's
    public async Task R2_07_GivenSiteRecomputeWithRollUp_WhenAuditRead_ThenSiteEventBeforeRollUpEvent()
    {
        var c = await CtxAsync(fx, "g4-r2-07");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-20);
        var siteRow = await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, day, 5m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteB, day, 3m);
        var rollUp = await PlantSnapshotAsync(fx, c.Org, Backlog, null, day, 8m);

        await Inv.StatusAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, day, "Late closeout entered (QA G4)"), HttpStatusCode.OK, "recompute Site A");

        Task<long> SeqOfAsync(Guid planted) => fx.CountAsync(c.Org, """
            SELECT coalesce(min(e.seq), -1) FROM audit.audit_event e WHERE e.action = @a AND e.entity_id = (SELECT id FROM app.kpi_snapshot WHERE supersedes_id = @p)
            """, ("a", SnapshotRecomputed), ("p", planted));
        var site = await SeqOfAsync(siteRow);
        var roll = await SeqOfAsync(rollUp);
        Assert.True(site > 0 && roll > 0, $"precondition: both rows audited (site {site}, roll-up {roll})");
        Assert.True(site < roll, $"the site row's event comes first (site seq {site}, roll-up seq {roll})");
    }

    // ================================================================================================ third self-review round (R3_nn)

    [Fact] // R3_01 (OpenAPI x-ww-key-allowed, any-of): the part-line issue route (RequiresAny work_orders execute OR edit; edit is a machine scope) is key-allowed true, as AnyPermissionFilter lets a key with edit through; a reports.create route stays false (R2_05)
    public async Task R3_01_GivenAnyOfRouteWithOneMachineVerb_WhenOpenApiRead_ThenKeyAllowed()
    {
        var c = await CtxAsync(fx, "g4-r3-01");
        var res = await c.Admin.GetAsync(R4Fix.OpenApi);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"openapi.json: 200, got {(int)res.StatusCode}");
        var paths = (JsonNode.Parse(body) as JsonObject)?["paths"] as JsonObject ?? [];
        static bool? Allowed(JsonObject paths, string suffix) =>
            paths.FirstOrDefault(p => p.Key.EndsWith(suffix, StringComparison.Ordinal)).Value?["post"]?["x-ww-key-allowed"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        Assert.True(Allowed(paths, "/part-lines/{lineId}/issue") == true, "an any-of route with one machine verb (work_orders.edit) is key-allowed true");
        Assert.True(Allowed(paths, "/reports/builder/run") == false, "a reports.create route stays false (R2_05)");
    }

    [Fact] // R3_02 (pm.compliance text, review finding R3-2): October: 3 completed v1 cycles, 2 skipped v2 cycles under a v2 rule that excludes skipped, 1 open v1 cycle: 3 of 3; the text names v1 with 3 counted cycles AND v2 with 2 excluded cycles; the open cycle is counted nowhere
    public async Task R3_02_GivenExcludedOnlyVersion_WhenComplianceComputed_ThenTextNamesItAsExcluded()
    {
        var f = await FixtureAsync(fx, "g4-r3-02");
        var pm = await PmAsync(f);
        await Inv.OkAsync(await f.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions (creates version 1)");
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_kpi_definition (org_id, id, version, grace_days_regulated, grace_days_nonregulated, count_cancelled, count_skipped, count_suspended,
                                               count_consolidated, effective_from, formula_text, reason, created_by, updated_by)
            SELECT org_id, uuidv7(), 2, grace_days_regulated, grace_days_nonregulated, 'excluded', 'excluded', count_suspended, count_consolidated,
                   DATE '2025-10-15', 'Version 2 (QA G4): skipped and cancelled cycles excluded.', 'Scheduling review (QA G4)', created_by, updated_by
            FROM app.pm_kpi_definition WHERE org_id = @o AND version = 1
            """, ("o", f.Org)));
        for (var i = 0; i < 3; i++) await CycleAsync(f, pm, Oct.AddDays(3 + i), "completed", 1);
        await CycleAsync(f, pm, Oct.AddDays(9), "open", 1);
        for (var i = 0; i < 2; i++) await CycleAsync(f, pm, Oct.AddDays(20 + i), "skipped", 2);

        var snap = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);

        Value(snap, 3m, 3m, 100.0m, 1, "three on time of three counted");
        var shown = S(snap, "definitionText") ?? string.Empty;
        Assert.True(Regex.IsMatch(shown, @"\bv1\D{0,3}3\b") && !Regex.IsMatch(shown, @"\bv1\D{0,3}4\b"), "v1 with 3 counted cycles (the open one not counted): " + shown);
        Assert.True(Regex.IsMatch(shown, @"\bv2\D{0,3}2\b") && shown.Contains("excluded", StringComparison.OrdinalIgnoreCase), "v2 with 2 excluded cycles: " + shown);
    }

    [Fact] // R3_03a (ruling: skipped, never an empty file): a saved report filtered to Site B scheduled to a recipient whose scope is Site A and Site C (not B): the run writes no csv_file delivery for that recipient and records it as not delivered (skipped or failed), never counted delivered
    public async Task R3_03a_GivenFilterOutsideRecipientScope_WhenScheduleRuns_ThenRecipientNotDelivered()
    {
        var c = await CtxAsync(fx, "g4-r3-03a");
        var siteC = await fx.CreateSiteAsync(c.Org, "G4 Site C " + Hex(4), "G4C" + Hex(3));
        await Inv.StockedAsync(fx, c.I, c.SiteB, 4m);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Site B stock (QA G4) " + Hex(4), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"], [R3Fix.F("site", "eq", c.SiteB)]));
        await R3.UseSinkAsync(c.Admin, Sink);
        var email = $"g4r303a.{Hex(8)}@{c.W.I.Code}.test".ToLowerInvariant();
        var user = await fx.CreateUserWithRoleAsync(c.Org, "Recipient " + Hex(4), email, await RoleAsync(c.Admin, "g4r303a-main", "reports.view", "reports.export"));
        foreach (var site in new[] { c.SiteA, siteC })
        {
            var role = await RoleAsync(c.Admin, "g4r303a-inv", "inventory.view", "inventory.export");
            await Inv.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{user}/role-assignments",
                new { roleId = role, allSites = false, siteIds = new[] { site }, reason = "Report recipient (QA G4)" }), "assign inventory at one site");
        }

        var schedule = await R4Fix.ScheduleOkAsync(c.Admin, R4Fix.ScheduleBody("Site B stock (QA G4) " + Hex(6), report, [user]));
        Assert.Equal(1, await R4Fix.MakeDueAsync(fx, c.Org, schedule));
        await R4Fix.RunScheduleJobAsync(fx, c.Org);

        Assert.Null(await R4Fix.CsvDeliveryAsync(fx, c.Org, schedule, user));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_delivery WHERE schedule_id = @s AND recipient_user_id = @u AND status = 'delivered'",
            ("s", schedule), ("u", user)));
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_delivery WHERE schedule_id = @s AND recipient_user_id = @u AND status <> 'delivered'",
            ("s", schedule), ("u", user)) >= 1, "the run records the recipient as skipped (or failed)");
    }

    // ================================================================================================ fourth self-review round (R4_nn)

    [Fact] // R4_01 (RW-AS-01): an interval starting on a day with NO approved cost.downtime version in force (the only version ended 2025-10-31): downtime_cost null and cost_definition_version null (no cost from the asset rate)
    public async Task R4_01_GivenNoVersionInForceOnStartDay_WhenRwAs01Run_ThenNoCostAndNoVersion()
    {
        var f = await FixtureAsync(fx, "g4-r4-01");
        var (asset, tag) = await AssetAsync(fx, f, "Rated pump (G4 R4)");
        await InsertAsync(fx, "downtime_cost_rate", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["applies_to"] = "asset", ["asset_id"] = asset, ["asset_class_id"] = null, ["rate_per_hour"] = 85.00m,
            ["effective_from"] = "2025-01-01", ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });
        await IntervalAsync(fx, f, asset, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 8));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-01-01', effective_to = DATE '2025-10-31' WHERE org_id = @o AND id = @v",
            ("o", f.Org), ("v", await VersionIdAsync(fx, f.Org, CostDowntime, 1))); // setup: the only version ended before the interval

        var run = await R3Fix.RunOkAsync(f.Admin, "RW-AS-01", $"siteId={f.Site}&from=2025-11-01&to=2025-11-30");
        var row = R3Fix.RunRows(run).Single(r => Text(r).Contains(tag, StringComparison.Ordinal));
        Assert.True(row["downtime_cost"] is null, "no cost.downtime version in force on the start day: no cost: " + Text(row));
        Assert.True(row["cost_definition_version"] is null, "and no costing version: " + Text(row));
    }

    [Fact] // R4_03 (sandbox reset after a failed replacement): a sandbox left by a failed reset (offboarded, seed state reset_failed: planted, no failure seam exists) can be reset again: 2xx, and a replacement sandbox is active and ready
    public async Task R4_03_GivenFailedReset_WhenResetAgain_ThenAllowedAndReplacementReady()
    {
        var op = await fx.AdminAsync();
        var template = Inv.Id(await R4Fix.Ok2xxAsync(await op.Client.PostAsync("/api/v1/operator/templates", new
        {
            name = $"QA sandbox template {Hex(6)}", kind = "sandbox",
            defaultConfig = """{"licensee_display_name": "QA Licensee", "diagnostics_opt_in": false}""", defaultPackSwitches = """{"core": "on"}""",
            defaultRoles = """["Administrator", "Technician"]""", firstAdminInvitation = """{"subject": "Welcome", "message": "Your sandbox is ready."}""",
        }), "create template"));
        var code = $"qa-sbr-{Guid.NewGuid().ToString("N")[..6]}";
        var id = Inv.Id(await R4Fix.Ok2xxAsync(await Inv.OpPostAsync(op.Client, R4Fix.Sandboxes, new Dictionary<string, object?>
        {
            ["name"] = "QA sandbox " + code, ["code"] = code, ["templateId"] = template, ["parentOrgId"] = null, ["defaultTimeZone"] = "America/Chicago", ["firstAdminEmail"] = $"admin@{code}.test",
        }), "create sandbox"));
        if (R4Fix.FindType("SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs") is not null) await R4Fix.RunJobAsync(fx, id, "SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs");
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET status = 'offboarded', sandbox_seed_state = 'reset_failed', row_version = row_version + 1 WHERE id = @o",
            ("o", id)); // the state a failed replacement leaves (ResetAsync catch path)
        await PlantOffboardStartedAsync(id, op.OperatorId); // RF2: only an original (with an offboard_started event) is retried

        var res = await Inv.OpPostAsync(op.Client, $"{R4Fix.Sandboxes}/{id}/reset", new Dictionary<string, object?> { ["reason"] = "Retry after a failed reset (QA G4)", ["confirmCode"] = code });
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"a failed reset can be retried, got {(int)res.StatusCode}: {body}");
        Assert.Equal("1", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.organization WHERE code LIKE @c AND status = 'active' AND sandbox_seed_state = 'ready'
            """, ("c", code + "-r%")));
    }

    [Fact] // R4_04 (held value without a price): a held receipt line with no received and no ordered price (planted) over the administer band rule: an approve-only person is refused 403 needs_administer (an unknown value needs the administer level, never the approve floor)
    public async Task R4_04_GivenHeldLineWithoutAnyPrice_WhenApproveOnlyApproves_Then403()
    {
        var x = await Inv.CtxAsync(fx, "g4-r4-04");
        await Inv.OrgRulesAsync(fx, x, "purchasing.approval",
            ("rows", new object[] { new Dictionary<string, object?> { ["category"] = "any", ["over_amount_usd"] = 5000, ["required_level"] = "administer" } }),
            ("approval_always_required", true), ("split_window_hours", 24));
        var chain = await Inv.PoChainAsync(fx, x, 100m, 59m);
        var receiver = await Inv.ReceiverAsync(fx, x, "g4r404-receiver");
        await Inv.OkAsync(await Inv.PoReceiveAsync(receiver.Client, chain.Po, null, Inv.RcvLine(chain.PoLine, 100m, chain.Main, 60m)), "receive at a variance");
        var line = Assert.Single(await Inv.ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("held", S(line, "state"));
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.po_receipt_line SET received_unit_price_usd = NULL, ordered_unit_price_usd = NULL, row_version = row_version + 1 WHERE org_id = @o AND id = @l
            """, ("o", x.Org), ("l", Inv.Id(line))); // setup: the price is unknown
        var approver = await x.RoleUserAsync(fx, "g4r404-approver", "purchasing.view", "purchasing.approve", "inventory.view");

        await R3Fix.RefusedCodeAsync(await Inv.ApproveHeldAsync(approver.Client, Inv.Id(line)), 403, "needs_administer", "approve-only on a held line without any price");
        Assert.Equal("held", S(await Inv.RowAsync(fx, x.Org, "po_receipt_line", Inv.Id(line)), "state"));
    }

    [Fact] // R4_05 (unknown site in a saved report filter): a saved report whose site filter names a site that does not exist in the organization (planted): the run is recorded FAILED for the schedule (not skipped_no_access per recipient) and the owner is told through a failure notice
    public async Task R4_05_GivenSavedReportFilterOnUnknownSite_WhenScheduleRuns_ThenRunFailedAndOwnerNotified()
    {
        var c = await CtxAsync(fx, "g4-r4-05");
        await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Site A stock (QA G4 R4) " + Hex(4), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"], [R3Fix.F("site", "eq", c.SiteA)]));
        var ghost = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.saved_report SET spec = replace(spec::text, @a, @g)::jsonb, row_version = row_version + 1 WHERE org_id = @o AND id = @r",
            ("a", c.SiteA.ToString()), ("g", ghost.ToString()), ("o", c.Org), ("r", report)); // setup: the filtered site no longer exists
        await R3.UseSinkAsync(c.Admin, Sink);
        var schedule = await R4Fix.ScheduleOkAsync(c.Admin, R4Fix.ScheduleBody("Unknown site (QA G4 R4) " + Hex(6), report, [c.Admin2Id]));
        Assert.Equal(1, await R4Fix.MakeDueAsync(fx, c.Org, schedule));
        var noticesBefore = await R4Fix.NoticesAsync(fx, c.Org, c.AdminId, "%fail%");

        await R4Fix.RunScheduleJobAsync(fx, c.Org);

        Assert.Equal("failed", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(max(status), 'none') FROM app.report_schedule_run WHERE schedule_id = @s", ("s", schedule))));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_delivery WHERE schedule_id = @s AND status = 'skipped_no_access'", ("s", schedule)));
        Assert.True(await R4Fix.NoticesAsync(fx, c.Org, c.AdminId, "%fail%") > noticesBefore, "the owner is notified of the failed run");
    }

    [Fact] // R4_06 (exec summary send): two recipients, one whose summary build throws 403 (reports.view and reports.export held only at a site that is no longer a site: planted): the send answers 200, that recipient is skipped and recorded, the other recipient is delivered
    public async Task R4_06_GivenOneRecipientBuildForbidden_WhenSummarySent_ThenOthersDeliveredAndThatOneSkipped()
    {
        var c = await CtxAsync(fx, "g4-r4-06");
        var siteC = await fx.CreateSiteAsync(c.Org, "G4 Site C " + Hex(4), "G4C" + Hex(3));
        var blind = await c.PermsAsync(fx, "g4r406-blind", [siteC], "reports.view", "reports.export");
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.site WHERE org_id = @o AND id = @s", ("o", c.Org), ("s", siteC)); // setup: the grant's only site is no longer a site
        var month = (await TodayAsync(fx, c.Org)).AddMonths(-1).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        Task<long> RowsAsync(Guid user, bool delivered) => fx.CountAsync(c.Org,
            "SELECT count(*) FROM app.report_delivery WHERE recipient_user_id = @u AND dashboard_id IS NOT NULL AND (status = 'delivered') = @d", ("u", user), ("d", delivered));

        var res = await WriteAsync(c.Admin, Base + "/exec-summary/send", new Dictionary<string, object?> { ["month"] = month, ["recipientIds"] = new[] { c.Admin2Id, blind.Id } });

        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the send answers 200, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.True(await RowsAsync(c.Admin2Id, true) >= 1, "the other recipient is delivered");
        Assert.True(await RowsAsync(blind.Id, false) >= 1, "the forbidden recipient is recorded as skipped");
        Assert.Equal(0L, await RowsAsync(blind.Id, true));
    }

    // ================================================================================================ review fix round 1 (RF1_nn: SandboxService.ResetAsync)

    /// <summary>A fresh sandbox created through the operator API (seed job run when one exists); returns (operator, id, code).</summary>
    private async Task<(OperatorSession Op, Guid Id, string Code)> NewSandboxAsync(string prefix)
    {
        var op = await fx.AdminAsync();
        var template = Inv.Id(await R4Fix.Ok2xxAsync(await op.Client.PostAsync("/api/v1/operator/templates", new
        {
            name = $"QA sandbox template {Hex(6)}", kind = "sandbox",
            defaultConfig = """{"licensee_display_name": "QA Licensee", "diagnostics_opt_in": false}""", defaultPackSwitches = """{"core": "on"}""",
            defaultRoles = """["Administrator", "Technician"]""", firstAdminInvitation = """{"subject": "Welcome", "message": "Your sandbox is ready."}""",
        }), "create template"));
        var code = $"{prefix}-{Guid.NewGuid().ToString("N")[..6]}";
        var id = Inv.Id(await R4Fix.Ok2xxAsync(await Inv.OpPostAsync(op.Client, R4Fix.Sandboxes, new Dictionary<string, object?>
        {
            ["name"] = "QA sandbox " + code, ["code"] = code, ["templateId"] = template, ["parentOrgId"] = null, ["defaultTimeZone"] = "America/Chicago", ["firstAdminEmail"] = $"admin@{code}.test",
        }), "create sandbox"));
        if (R4Fix.FindType("SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs") is not null) await R4Fix.RunJobAsync(fx, id, "SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs");
        return (op, id, code);
    }

    /// <summary>The state a failed reset of an ORIGINAL sandbox leaves: offboarded, reset_failed, and its offboard_started lifecycle event (RF2 retry predicate; setup only).</summary>
    private async Task PlantFailedResetAsync(Guid id, Guid operatorId)
    {
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET status = 'offboarded', sandbox_seed_state = 'reset_failed', row_version = row_version + 1 WHERE id = @o", ("o", id));
        await PlantOffboardStartedAsync(id, operatorId);
    }

    // Run 7 CO-R7-1 F3 ruling (disclosed test amendment): a genuine failed-reset original carries BOTH offboard_started and sandbox_reset
    // (ResetAsync writes them in the same save as the status change); a record with offboard_started only is a registry-offboarded sandbox,
    // which the ruling no longer lets a reset finish (Run7 SandboxResetConcurrencyTests AC6)
    private Task PlantOffboardStartedAsync(Guid id, Guid operatorId) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO platform.tenant_lifecycle_event (org_id, id, event_kind, operator_id, reason, created_by, updated_by)
            VALUES (@o, uuidv7(), 'offboard_started', @op, 'Reset for the next demo (QA G4, planted)', @op, @op),
                   (@o, uuidv7(), 'sandbox_reset', @op, 'Reset for the next demo (QA G4, planted)', @op, @op)
            """, ("o", id), ("op", operatorId));

    /// <summary>Takes every reset identity of <paramref name="code"/> (codes code-r1 .. code-r999, offboarded copies of the sandbox row; superuser, setup only).</summary>
    private async Task TakeAllResetCodesAsync(Guid id, string code)
    {
        string[] cols;
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            cols = [.. await Sql.RowsAsync(su, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'platform' AND table_name = 'organization' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position")];
        }
        var list = string.Join(", ", cols);
        var n = await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO platform.organization ({list})
            SELECT {list} FROM (
              SELECT (jsonb_populate_record(NULL::platform.organization, to_jsonb(o) || jsonb_build_object(
                'id', uuidv7(), 'code', @c || '-r' || g, 'name', 'QA taken ' || @c || ' ' || g, 'status', 'offboarded', 'sandbox_seed_state', 'ready'))).*
              FROM platform.organization o CROSS JOIN generate_series(1, 999) g WHERE o.id = @o) r
            """, ("c", code), ("o", id));
        Assert.Equal(999, n);
    }

    private Task FreeResetCodesAsync(string code) =>
        fx.SuperExecWithoutTriggersAsync("DELETE FROM platform.organization WHERE code LIKE @c AND name LIKE 'QA taken %'", ("c", code + "-r%"));

    private static Task<HttpResponseMessage> ResetAsync(OperatorSession op, Guid id, string code, string reason = "Reset for the next demo (QA G4 RF1)") =>
        Inv.OpPostAsync(op.Client, $"{R4Fix.Sandboxes}/{id}/reset", new Dictionary<string, object?> { ["reason"] = reason, ["confirmCode"] = code });

    private Task<string> StateAsync(Guid id) => R4Fix.SuperScalarAsync(fx, "SELECT status || '|' || coalesce(sandbox_seed_state, 'null') FROM platform.organization WHERE id = @o", ("o", id));

    [Fact] // RF1_F1a (retry path): a sandbox left offboarded + reset_failed whose next identity cannot be allocated (all 999 reset codes taken): the reset fails, the old record ends reset_failed (never left resetting), and a second reset is not refused sandbox_resetting
    public async Task RF1_F1a_GivenRetryWithoutFreeIdentity_WhenReset_ThenStaysResetFailedAndRetryNotRefusedResetting()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf1a");
        await PlantFailedResetAsync(id, op.OperatorId);
        await TakeAllResetCodesAsync(id, code);
        try
        {
            var first = await ResetAsync(op, id, code);
            Assert.False(first.IsSuccessStatusCode, "precondition: no identity is free, the reset fails");
            Assert.Equal("offboarded|reset_failed", await StateAsync(id));

            var second = await ResetAsync(op, id, code);
            var body = await second.Content.ReadAsStringAsync();
            Assert.False((int)second.StatusCode == 409 && R3Fix.HasCode(body, "sandbox_resetting"), "a second reset is not refused sandbox_resetting: " + body);
        }
        finally
        {
            await FreeResetCodesAsync(code);
        }
    }

    [Fact] // RF1_F1b (first-time path): an active sandbox's first reset fails for the same reason (no free identity): the old record ends offboarded + reset_failed (so the retry path applies), never resetting
    public async Task RF1_F1b_GivenFirstResetWithoutFreeIdentity_WhenReset_ThenOffboardedAndResetFailed()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf1b");
        Assert.StartsWith("active|", await StateAsync(id));
        await TakeAllResetCodesAsync(id, code);
        try
        {
            var res = await ResetAsync(op, id, code);
            Assert.False(res.IsSuccessStatusCode, "precondition: no identity is free, the reset fails");
            Assert.Equal("offboarded|reset_failed", await StateAsync(id));
        }
        finally
        {
            await FreeResetCodesAsync(code);
        }
    }

    [Fact] // RF1_F5: a retry (planted offboarded + reset_failed) writes the operator-action audit for the old organization: tenant.offboarding_started by the operator with the reason and sandbox_reset true (as the normal path)
    public async Task RF1_F5_GivenRetry_WhenReset_ThenOperatorActionAuditedForOldOrganization()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf1c");
        await PlantFailedResetAsync(id, op.OperatorId);
        const string reason = "Retry the failed reset (QA G4 RF1 F5)";

        var res = await ResetAsync(op, id, code, reason);

        var result = await R4Fix.Ok2xxAsync(res, "the retry succeeds");
        var replacement = Inv.Id(result);
        Assert.Equal("active|ready", await StateAsync(replacement));
        Assert.Equal("1", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.operator_action_log
            WHERE target_org_id = @o AND operator_id = @op AND action = 'tenant.offboarding_started'
              AND detail::jsonb ->> 'reason' = @r AND (detail::jsonb ->> 'sandbox_reset')::boolean AND detail::jsonb ->> 'retry' = 'true'
            """, ("o", id), ("op", op.OperatorId), ("r", reason)));
    }

    // ================================================================================================ review fix round 2 (RF2_nn: SandboxService.ResetAsync, fault-injecting seam)

    /// <summary>The real ITenantSideEffects of the test host with one call made to fail (or to cancel the caller's token and throw OperationCanceledException) before it runs.</summary>
    private sealed class FaultySideEffects(ITenantSideEffects inner, string failAt, CancellationTokenSource? cancel) : ITenantSideEffects
    {
        private Task Gate(string call)
        {
            if (call != failAt) return Task.CompletedTask;
            if (cancel is not null)
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }

            throw new InvalidOperationException($"QA fault injected at {call}");
        }

        public async Task<TenantProvisionOutcome> ProvisionAsync(Guid orgId, string organizationName, string firstAdminEmail, string firstAdminName, TemplateContent template, OperatorActor by,
            CancellationToken ct = default)
        {
            await Gate(nameof(ProvisionAsync));
            return await inner.ProvisionAsync(orgId, organizationName, firstAdminEmail, firstAdminName, template, by, ct);
        }

        public async Task RecordLifecycleAsync(Guid orgId, string action, string? reason, bool endSessions, OperatorActor by, CancellationToken ct = default)
        {
            await Gate(nameof(RecordLifecycleAsync));
            await inner.RecordLifecycleAsync(orgId, action, reason, endSessions, by, ct);
        }

        public Task RefreshUsageAsync(Guid orgId, CancellationToken ct = default) => inner.RefreshUsageAsync(orgId, ct);

        public Task<TenantExportStatus> RequestExportAsync(Guid orgId, OperatorActor by, CancellationToken ct = default) => inner.RequestExportAsync(orgId, by, ct);

        public Task<TenantExportStatus?> ExportStatusAsync(Guid orgId, Guid manifestId, CancellationToken ct = default) => inner.ExportStatusAsync(orgId, manifestId, ct);

        public Task<TenantExportStatus> RecordExportDeliveryAsync(Guid orgId, Guid manifestId, string deliveredTo, OperatorActor by, CancellationToken ct = default) =>
            inner.RecordExportDeliveryAsync(orgId, manifestId, deliveredTo, by, ct);

        public Task<IReadOnlyList<TenantPurgeOutcome>> PurgeAsync(Guid orgId, OperatorActor by, CancellationToken ct = default) => inner.PurgeAsync(orgId, by, ct);

        public async Task<SandboxSeedOutcome> SeedSandboxAsync(Guid orgId, string action, string? reason, Guid? replacesOrgId, OperatorActor by, CancellationToken ct = default)
        {
            await Gate(nameof(SeedSandboxAsync));
            return await inner.SeedSandboxAsync(orgId, action, reason, replacesOrgId, by, ct);
        }
    }

    /// <summary>ResetAsync on a SandboxService built from the test host's DI with <see cref="FaultySideEffects"/>; returns the exception it ended with (null = it succeeded).</summary>
    private async Task<Exception?> FaultyResetAsync(OperatorSession op, Guid id, string code, string failAt, bool cancel = false)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var ctx = sp.GetRequiredService<OperatorContext>();
        var now = DateTimeOffset.UtcNow;
        ctx.Set(new OperatorPrincipal(op.OperatorId, Guid.NewGuid(), "Olga Operator", op.Email, OperatorRoles.ConsoleAdministrator, now.AddHours(1), now.AddHours(8)));
        using var cts = new CancellationTokenSource();
        var svc = new SandboxService(sp.GetRequiredService<Wrenchwell.Data.PlatformDbContext>(), sp.GetRequiredService<IClock>(), ctx,
            new FaultySideEffects(sp.GetRequiredService<ITenantSideEffects>(), failAt, cancel ? cts : null), sp.GetRequiredService<Wrenchwell.Modules.Platform.TemplateService>());
        try
        {
            await svc.ResetAsync(id, new ResetSandboxRequest("Reset with an injected fault (QA G4 RF2)", code), cts.Token);
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>The half-built replacement of <paramref name="code"/> (codes code-r*, never the planted "QA taken" rows): (id, code, status|seed state).</summary>
    private async Task<(Guid Id, string Code, string State)?> HalfAsync(string code)
    {
        var row = await R4Fix.SuperScalarAsync(fx, """
            SELECT coalesce(min(id::text || '|' || code || '|' || status || '|' || coalesce(sandbox_seed_state, 'null')), '') FROM platform.organization
            WHERE code LIKE @c AND name NOT LIKE 'QA taken %'
            """, ("c", code + "-r%"));
        if (string.IsNullOrEmpty(row)) return null;
        var p = row.Split('|');
        return (Guid.Parse(p[0]), p[1], p[2] + "|" + p[3]);
    }

    private Task<string> ReadyReplacementsAsync(string code) =>
        R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code LIKE @c AND status = 'active' AND sandbox_seed_state = 'ready'", ("c", code + "-r%"));

    [Fact] // RF2_A (cancellation mid-reset, first-time path): the token is cancelled inside the replacement's provisioning: the old record ends offboarded|reset_failed (never resetting), the half-built replacement offboarded|reset_failed, and a later reset with the real side effects succeeds
    public async Task RF2_A_GivenCancellationDuringProvisioning_WhenReset_ThenBothResetFailedAndLaterResetSucceeds()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf2a");

        var ex = await FaultyResetAsync(op, id, code, nameof(ITenantSideEffects.ProvisionAsync), cancel: true);

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.Equal("offboarded|reset_failed", await StateAsync(id));
        var half = await HalfAsync(code);
        Assert.True(half is not null && half.Value.State == "offboarded|reset_failed", "the half-built replacement is retired: " + half);
        var res = await ResetAsync(op, id, code);
        Assert.True(res.IsSuccessStatusCode, $"a later reset succeeds, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("1", await ReadyReplacementsAsync(code));
    }

    [Fact] // RF2_B: a retired half-built replacement (produced by a ProvisionAsync failure) is not an original: a reset of IT answers 409 sandbox_resetting and builds nothing; the original can still be retried
    public async Task RF2_B_GivenRetiredHalfReplacement_WhenResetOnIt_Then409AndOriginalStillRetried()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf2b");
        Assert.NotNull(await FaultyResetAsync(op, id, code, nameof(ITenantSideEffects.ProvisionAsync)));
        var half = await HalfAsync(code) ?? throw new Xunit.Sdk.XunitException("precondition: a half-built replacement exists");
        Assert.Equal("offboarded|reset_failed", half.State);
        var orgs = await R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization");

        var onHalf = await ResetAsync(op, half.Id, half.Code);
        await R4Fix.RefusedAnyAsync(onHalf, 409, "reset of a retired half-built replacement", "sandbox_resetting");
        Assert.Equal(orgs, await R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization"));

        var original = await ResetAsync(op, id, code);
        Assert.True(original.IsSuccessStatusCode, $"the original can still be retried, got {(int)original.StatusCode}: {await original.Content.ReadAsStringAsync()}");
    }

    [Fact] // RF2_C (first-time path): RecordLifecycleAsync throws: the old record ends reset_failed (status offboarding) and is not stuck: a later reset with the real side effects succeeds (old offboarded, a ready replacement)
    public async Task RF2_C_GivenLifecycleRecordFails_WhenReset_ThenResetFailedAndLaterResetCompletes()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf2c");

        Assert.NotNull(await FaultyResetAsync(op, id, code, nameof(ITenantSideEffects.RecordLifecycleAsync)));
        Assert.Equal("offboarding|reset_failed", await StateAsync(id));

        var res = await ResetAsync(op, id, code);
        Assert.True(res.IsSuccessStatusCode, $"a later reset succeeds, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.StartsWith("offboarded|", await StateAsync(id));
        Assert.Equal("1", await ReadyReplacementsAsync(code));
    }

    [Fact] // RF2_F2 (behavioural sibling of RF1_F2): SeedSandboxAsync fails after the replacement was inserted: the half is offboarded|reset_failed with a tenant.offboarded operator entry (replacement_failed true), and the old record is reset_failed
    public async Task RF2_F2_GivenSeedFailsAfterInsert_WhenReset_ThenHalfRetiredAndAuditedAndOldResetFailed()
    {
        var (op, id, code) = await NewSandboxAsync("qa-rf2f");

        Assert.NotNull(await FaultyResetAsync(op, id, code, nameof(ITenantSideEffects.SeedSandboxAsync)));

        var half = await HalfAsync(code) ?? throw new Xunit.Sdk.XunitException("precondition: the replacement was inserted");
        Assert.Equal("offboarded|reset_failed", half.State);
        Assert.Equal("1", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.operator_action_log
            WHERE target_org_id = @o AND action = 'tenant.offboarded' AND (detail::jsonb ->> 'replacement_failed')::boolean
            """, ("o", half.Id)));
        Assert.EndsWith("|reset_failed", await StateAsync(id));
    }
}
