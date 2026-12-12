using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Machine = Wrenchwell.Tests.Integration.Infrastructure.R6;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, RPT-13 (the overdue rule, schedule-compliance basis, downtime cost rate source and slow-mover days are settings): GET /settings
/// lists the four settings with the version in force (number, parameters, effective date and the formula text, which is the KPI's own
/// formula text, O7) and the pending draft; a change is a new version of the owning KPI drafted by one administrator through
/// POST /kpis/{code}/versions and approved by ANOTHER (contract 5: self-approval is 409 kpi_self_approval, over the AC's 403), effective from
/// a future date (never the past: 422 kpi_effective_date_past, over the AC's "effective_from_past"), audited with the old and the new value;
/// bounds come from rule data (grace 0-60, slow movers 30-730) and are refused as kpi_parameter_invalid naming the field. Values per the
/// digest R1.4 (RQ3). Each test owns its organization. Red until R1 exists.
/// </summary>
public sealed class R1KpiSettingsTests(TestDatabase fx)
{
    private static readonly (string Key, string Code, string Param, object Default)[] Defaults =
    [
        ("overdue_rule", Overdue, "grace_days", 0),
        ("schedule_compliance_basis", Compliance, "basis", "count"),
        ("downtime_cost_source", Downtime, "rate_source", "asset_rate"),
        ("slow_mover_days", SlowMovers, "no_issue_days", 180),
    ];

    private static string? Text(JsonNode? n) => n is JsonValue v ? v.ToString() : n?.ToJsonString();

    [Fact] // RPT-13-AC1: a fresh tenant lists the four settings at version 1 with the orchestrator defaults (grace 0, basis count, rate source asset_rate, slow movers 180), each with its effective date and the KPI's own formula text (O7), and no pending draft
    public async Task RPT13_AC1_GivenFreshTenant_WhenSettingsRead_ThenFourDefaultsAtVersionOne()
    {
        var c = await CtxAsync(fx, "set-fresh");
        var all = await SettingsAsync(c.Admin);
        Assert.Equal(Defaults.Length, all.Length);

        foreach (var (key, code, param, value) in Defaults)
        {
            var s = Setting(all, key);
            Assert.Equal(code, S(s, "kpiCode"));
            var inForce = s["inForce"] as JsonObject;
            Assert.True(inForce is not null && I(inForce, "versionNo") == 1, $"{key}: version 1 in force: {s.ToJsonString()}");
            Assert.Equal(value.ToString(), Text(inForce!["parameters"]?[param]));
            Assert.False(string.IsNullOrWhiteSpace(S(inForce, "effectiveFrom")), $"{key}: effective date");
            Assert.Equal(S(VersionOf(await KpiOkAsync(c.Admin, code), 1), "formulaText"), S(inForce, "text"));
            Assert.Null(s["pending"]);
        }
    }

    [Fact] // RPT-13-AC2: administrator A drafts grace 2 effective in 14 days through the owning KPI: the setting shows v1 in force and v2 pending by A; administrator B approves; drafted and approved are audited with the old (0) and new (2) value; v1 stays in force before the date (effective_to the day before) and v2 from it
    public async Task RPT13_AC2_GivenOverdueGrace_WhenDraftedByOneApprovedByAnother_ThenPendingThenEffectiveDated()
    {
        var c = await CtxAsync(fx, "set-grace");
        var eff = (await TodayAsync(fx, c.Org)).AddDays(14);
        var seq = await SeqAsync(fx, c.Org);

        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), eff);
        var pendingView = Setting(await SettingsAsync(c.Admin2), "overdue_rule");
        Assert.Equal(1, I(pendingView["inForce"], "versionNo"));
        Assert.Equal(2, I(pendingView["pending"], "versionNo"));
        Assert.Equal("2", Text(pendingView["pending"]?["parameters"]?["grace_days"]));

        await Inv.OkAsync(await ApproveAsync(c.Admin2, Overdue, 2), "B approves");

        var after = Setting(await SettingsAsync(c.Admin), "overdue_rule");
        Assert.Equal(1, I(after["inForce"], "versionNo")); // the date is in the future
        var rows = await VersionRowsAsync(fx, c.Org, Overdue);
        Assert.Equal(Day(eff.AddDays(-1)), rows[0].Split('|')[3]);
        Assert.Equal($"2|approved|{Day(eff)}|null|null", rows[1]);

        var drafted = await AuditTextAsync(fx, c.Org, VersionDrafted, seq);
        var approved = await AuditTextAsync(fx, c.Org, VersionApproved, seq);
        Assert.Contains("grace_days", drafted, StringComparison.Ordinal);
        Assert.Matches(@"grace_days""?\s*:\s*0", approved);
        Assert.Matches(@"grace_days""?\s*:\s*2", approved);
    }

    [Fact] // RPT-13-AC3: A's approval of A's own draft is 409 kpi_self_approval; a draft effective yesterday is 422 kpi_effective_date_past; grace 61 is 422 kpi_parameter_invalid naming parameters.grace_days (rule-data bound 60); nothing is stored by a refusal
    public async Task RPT13_AC3_GivenSamePersonPastDateAndBound_WhenSaved_ThenRefusedAndNothingStored()
    {
        var c = await CtxAsync(fx, "set-refuse");
        var today = await TodayAsync(fx, c.Org);

        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), today.AddDays(-1)), 422, EffectivePast, "effective yesterday");
        var bound = await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 61), today.AddDays(3)), 422, ParameterInvalid, "grace 61");
        Assert.True(bound["errors"]?["parameters.grace_days"] is not null, bound.ToJsonString());
        Assert.Contains("60", bound["errors"]!["parameters.grace_days"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await VersionCountAsync(fx, c.Org, Overdue));

        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 60), today.AddDays(3)); // the bound itself is valid
        await Inv.RefusedAsync(await ApproveAsync(c.Admin, Overdue, 2), 409, SelfApproval, "A approves A's draft");
        Assert.Equal(["1|approved", "2|draft"], (await VersionRowsAsync(fx, c.Org, Overdue)).Select(r => string.Join('|', r.Split('|').Take(2))).ToList());
        Assert.Equal(1, I(Setting(await SettingsAsync(c.Admin), "overdue_rule")["inForce"], "versionNo"));
    }

    [Fact] // RPT-13 (D8) the other three settings follow the same path: basis hours, rate source flat and slow movers 365 drafted by A (each future-dated) and approved by B are pending-then-approved versions of their KPIs; an unknown basis, slow movers 29 (bound 30) and grace -1 are 422 kpi_parameter_invalid
    public async Task RPT13_D8_GivenOtherSettings_WhenDraftedAndApproved_ThenVersionTwoAndBoundsRefused()
    {
        var c = await CtxAsync(fx, "set-others");
        var eff = (await TodayAsync(fx, c.Org)).AddDays(10);

        Assert.Equal(2, await DraftAndApproveAsync(c, Compliance, "basis", "hours", eff));
        Assert.Equal(2, await DraftAndApproveAsync(c, SlowMovers, "no_issue_days", 365, eff));
        var flat = await ParamsWithAsync(c.Admin, Downtime, "rate_source", "flat");
        flat["flat_usd_per_hour"] = 250;
        await DraftOkAsync(c.Admin, Downtime, flat, eff);
        await Inv.OkAsync(await ApproveAsync(c.Admin2, Downtime, 2), "B approves the flat rate source");
        foreach (var code in new[] { Compliance, SlowMovers, Downtime })
            Assert.Equal($"2|approved|{Day(eff)}|null|null", (await VersionRowsAsync(fx, c.Org, code))[1]);

        await Inv.RefusedAsync(await DraftAsync(c.Admin, Compliance, await ParamsWithAsync(c.Admin, Compliance, "basis", "minutes"), eff.AddDays(1)), 422, ParameterInvalid, "unknown basis");
        await Inv.RefusedAsync(await DraftAsync(c.Admin, SlowMovers, await ParamsWithAsync(c.Admin, SlowMovers, "no_issue_days", 29), eff.AddDays(1)), 422, ParameterInvalid, "slow movers 29");
        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", -1), eff.AddDays(1)), 422, ParameterInvalid, "grace -1");
    }

    [Fact] // RPT-13-AC9: an Auditor (reports.view + export) and a key with reports.view cannot draft a setting (403; the key reads the setting in force); organization B's settings never show A's pending draft and B's version rows are its own; nothing is stored
    public async Task RPT13_AC9_GivenViewerKeyAndOtherOrg_WhenDraftingOrReading_Then403AndIsolated()
    {
        var a = await CtxAsync(fx, "set-perm-a");
        var b = await CtxAsync(fx, "set-perm-b");
        var eff = (await TodayAsync(fx, a.Org)).AddDays(5);
        var two = await ParamsWithAsync(a.Admin, Overdue, "grace_days", 2);
        var auditor = await a.BaselineAsync(fx, "setaud", BaselineRoles.Auditor);

        Assert.Equal(HttpStatusCode.Forbidden, (await DraftAsync(auditor.Client, Overdue, two, eff)).StatusCode);
        var account = await Machine.ServiceAccountAsync(a.Admin, a.AdminId, "Settings reader " + Guid.NewGuid().ToString("N")[..6], "reports.view");
        var key = (string)(await Machine.KeyAsync(a.Admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "reports.view"))["key"]!;
        using var http = Machine.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(Settings)).StatusCode);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Kpis}/{Overdue}/versions")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { parameters = two, effectiveFrom = Day(eff), changeReason = "Key tries to draft (QA)" }),
        };
        req.Headers.Add(OpHeader, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(req)).StatusCode);
        Assert.Equal(1L, await VersionCountAsync(fx, a.Org, Overdue));

        await DraftOkAsync(a.Admin, Overdue, two, eff);
        Assert.NotNull(Setting(await SettingsAsync(a.Admin), "overdue_rule")["pending"]);
        Assert.Null(Setting(await SettingsAsync(b.Admin), "overdue_rule")["pending"]);
        var aVersion = (await VersionIdAsync(fx, a.Org, Overdue, 2)).ToString();
        Assert.DoesNotContain(aVersion, await (await KpiAsync(b.Admin, Overdue)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(aVersion, await (await b.Admin.GetAsync(Settings)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await VersionCountAsync(fx, b.Org, Overdue));
    }

    [Fact] // RPT-13-AC8 (regression): drafting and approving the reporting grace leaves the Run 4 PM KPI definitions (pm_kpi_definition) untouched: same rows before and after
    public async Task RPT13_AC8_GivenReportingGraceChanged_WhenPmKpiDefinitionsRead_ThenUnchanged()
    {
        var c = await CtxAsync(fx, "set-regress");
        var before = await Inv.OkAsync(await c.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions before");
        await DraftAndApproveAsync(c, Overdue, "grace_days", 2, (await TodayAsync(fx, c.Org)).AddDays(3));
        var after = await Inv.OkAsync(await c.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions after");
        Assert.Equal(before.ToJsonString(), after.ToJsonString());
    }
}
