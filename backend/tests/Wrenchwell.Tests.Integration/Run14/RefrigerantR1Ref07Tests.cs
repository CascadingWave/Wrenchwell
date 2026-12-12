using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-07 (red first): the completeness list (ApplianceCompletenessService through GET /refrigerant/appliances), the late rule from
/// the content date (due = max(install date, full_charge_determination_date); late when no charge is in force and due is before the site-local
/// today of the API clock, Q4), the incomplete report and tile, the missing_field data-quality item of a quick create. Time (Q1): the entry's
/// 2026 scenario is played two years after Y (the shipped determination date is earlier than every scenario date, so the install date
/// decides); AC2's "installed before the content date" uses a far-scenario rule-set version 901 (Q3, set-up SQL) whose determination date is
/// 30 June of Y+8.
/// </summary>
public sealed class RefrigerantR1Ref07Tests(TestDatabase fx)
{
    private static JsonObject? Row(JsonObject[] rows, Guid id) => RowOf(rows, id);

    private static string? Late(JsonObject? row) => R9Calc.S(row, "late");

    [Fact] // REF-07-AC1: installed 1 March, rule set rule_84_106, no charge: on 2 March the row is on ?incomplete&late with missing [full_charge, charge_method, category] and late true (due 1 March); on 28 February late is false
    public async Task REF07_AC1_GivenInstalledWithoutCharge_WhenListReadAroundInstallDate_ThenLateFromDue()
    {
        var w = await WorldAsync(fx, "07a1", At(2, 1, 9, yearOffset: 2));
        var (rtu, loc) = await EquipmentAsync(fx, w, "RTU-9");
        var a = await ApplianceAsync(fx, w, "RTU-9 circuit A", rtu, location: loc, install: Date(3, 1, 2));
        await SetAttrOkAsync(w.Dana, a, RuleSet, "rule_84_106", Dy(2, 1, 2), reason: "Counsel confirmed the rule set");

        Now = At(2, 28, 9, yearOffset: 2);
        var feb = await AppliancesAsync(w.Dana, "?incomplete=true");
        Assert.True(Late(Row(feb, a)) == "false", "late false on 28 February: " + string.Join(" ", feb.Select(r => r.ToJsonString())));
        Now = At(3, 2, 9, yearOffset: 2);
        var row = Row(await AppliancesAsync(w.Dana, "?incomplete=true&late=true"), a);
        Assert.True(row is not null, "the appliance is on the late incomplete list");
        Assert.Equal(["full_charge", "charge_method", "category"], Missing(row).Where(m => m is "full_charge" or "charge_method" or "category").ToArray());
        Assert.DoesNotContain("install_date", Missing(row));
        Assert.DoesNotContain("rule_set", Missing(row));
        Assert.Equal("true", Late(row));
    }

    [Fact] // REF-07-AC2: installed before the content date: due on the content date (a content version with determination date 30 June): late false on 29 June and true on 1 July
    public async Task REF07_AC2_GivenInstalledBeforeContentDate_WhenListRead_ThenDueOnContentDate()
    {
        await RuleVersionAsync(fx, Rule84, 901, Date(1, 1, 8), Date(3, 1), "full_charge_determination_date", date: Date(6, 30, 8));
        var w = await WorldAsync(fx, "07a2", At(1, 2, 9, yearOffset: 8));
        var (rtu, loc) = await EquipmentAsync(fx, w, "RTU-2");
        var a = await ApplianceAsync(fx, w, "RTU-2 circuit A", rtu, location: loc, install: Date(6, 1, 7));
        await SetAttrOkAsync(w.Dana, a, RuleSet, "rule_84_106", Dy(1, 2, 8), reason: "Counsel confirmed the rule set");
        Now = At(6, 29, 9, yearOffset: 8);
        var june = await AppliancesAsync(w.Dana, "?incomplete=true");
        Assert.True(Late(Row(june, a)) == "false", "late false on 29 June: " + string.Join(" ", june.Select(r => r.ToJsonString())));
        Now = At(7, 1, 9, yearOffset: 8);
        Assert.Equal("true", Late(Row(await AppliancesAsync(w.Dana, "?incomplete=true"), a)));
    }

    [Fact] // REF-07-AC3: three incomplete appliances at Plant 1 and one at Plant 2: Dana (Plant 1) runs and exports refrigerant_incomplete_register with three rows, the auditor's export has four, the tile shows 3 for Dana; a user with neither refrigerant.view nor reports.view is 403
    public async Task REF07_AC3_GivenTwoSites_WhenReportRunAndExported_ThenSiteGrantObeyed()
    {
        var w = await WorldAsync(fx, "07a3", At(3, 1, 9), alsoPlant2: true);
        var tag = Hex(4);
        var names = new List<string>();
        foreach (var (site, n) in new[] { (w.Plant1, 1), (w.Plant1, 2), (w.Plant1, 3), (w.Plant2, 4) })
        {
            var (eq, loc) = await EquipmentAsync(fx, w, $"EQ{n}", site);
            var name = $"QA {tag} circuit {n}";
            await ApplianceAsync(fx, w, name, eq, location: loc);
            names.Add(name);
        }

        // QA fix after run 1: the pack tile reaches the home page through a role template's default page, so Dana holds refrigerant_coordinator at Plant 1
        var dana = await TemplatePersonAsync(fx, w, "Dana", "refrigerant_coordinator", "refrigerant.view", "assets.view", "reports.view", "reports.export");
        var auditor = await R4P.BaselineAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor, "Audrey");
        var nobody = await R4P.PersonAsync(fx, w.X, "Nobody", [w.Plant1], "assets.view");

        var rows = await F3RowsAsync(dana.Client, IncompleteReport);
        Assert.Equal(3, names.Take(3).Count(n => rows.Contains(n, StringComparison.Ordinal)));
        Assert.DoesNotContain(names[3], rows, StringComparison.Ordinal);
        var csv = await TextAsync(await dana.Client.GetAsync($"{ReportsBase}/{IncompleteReport}/export.csv"));
        Assert.Equal(3, names.Count(n => csv.Contains(n, StringComparison.Ordinal)));
        var all = await TextAsync(await auditor.Client.GetAsync($"{ReportsBase}/{IncompleteReport}/export.csv"));
        Assert.Equal(4, names.Count(n => all.Contains(n, StringComparison.Ordinal)));
        R6Dash.Figure(await R6Dash.HomeAsync(dana.Client, "Dana"), IncompleteTile, 3m);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Client.GetAsync($"{Compliance}/{IncompleteReport}?page=1&pageSize=200")).StatusCode);
    }

    private static async Task<string> F3RowsAsync(ApiClient c, string code) =>
        (await R9Calc.OkAsync(await c.GetAsync($"{Compliance}/{code}?page=1&pageSize=200"), $"run {code}")).ToJsonString();

    [Fact] // REF-07-AC4: a quick-created appliance lists five missing items with needsCompletion and an open missing_field item; after Dana completes the values and marks it complete it leaves the list and the item is resolved; rule set none is on no list unless includeNone=true
    public async Task REF07_AC4_GivenQuickCreate_WhenCompleted_ThenLeavesListAndItemResolved()
    {
        var w = await WorldAsync(fx, "07a4", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-2");
        var tomas = await TomasAsync(fx, w);
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc, c: tomas.Client, location: loc, quick: true);
        var row = Row(await AppliancesAsync(w.Dana, "?incomplete=true"), a);
        foreach (var m in new[] { "full_charge", "charge_method", "category", "install_date", "rule_set" }) Assert.Contains(m, Missing(row));
        Assert.Equal("true", R9Calc.S(row, "needsCompletion")?.ToLowerInvariant());
        const string Dq = "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @a AND status = @s";
        Assert.Equal(1L, await fx.CountAsync(w.Org, Dq, ("a", a), ("s", "open")));

        await R9Calc.OkAsync(await BatchAsync(w.Dana, a, BatchBody(Dy(1, 1), "changed", "Completed from the site survey",
            (FullCharge, "40"), (ChargeMethod, "nameplate"), (Category, "commercial_refrigeration"), (RuleSet, "rule_84_106"))), "the values");
        var fw = new F13.W(w.X, w.PackId, w.ApplianceClass);
        await R9Calc.OkAsync(await F13.EditAsync(fw, w.Dana, a, b =>
        {
            b["installDate"] = "2024-05-01";
            b["markComplete"] = true;
        }), "install date and mark complete");
        Assert.Null(Row(await AppliancesAsync(w.Dana, "?incomplete=true"), a));
        Assert.Equal(0L, await fx.CountAsync(w.Org, Dq, ("a", a), ("s", "open")));

        var none = await ApplianceAsync(fx, w, "WC-3 circuit 1", wc, location: loc);
        await SetAttrOkAsync(w.Dana, none, RuleSet, "none", Dy(1, 1), reason: "Counsel says no rule set covers it");
        Assert.Null(Row(await AppliancesAsync(w.Dana, "?incomplete=true"), none));
        Assert.NotNull(Row(await AppliancesAsync(w.Dana, "?incomplete=true&includeNone=true"), none));
    }

    [Fact] // REF-07-AC5: rule set undetermined, no charge, no GWP and a blend: the full charge reads unknown (never 0), late is null with "rule set not chosen", and the row names the verdict insufficient_data
    public async Task REF07_AC5_GivenUndeterminedBlend_WhenListRead_ThenUnknownAndNoLate()
    {
        var w = await WorldAsync(fx, "07a5", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-5");
        var a = await ApplianceAsync(fx, w, "WC-5 circuit 1", wc, location: loc);
        await SetAttrOkAsync(w.Dana, a, SubstanceClass, "blend_or_mixed", Dy(1, 1));
        var row = Row(await AppliancesAsync(w.Dana, "?incomplete=true"), a);
        Assert.Equal("unknown|null", StateValue(row?["fullCharge"]));
        Assert.Null(Late(row));
        Assert.Contains("rule set not chosen", row?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("insufficient_data", row?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("unknown|null", StateValue(SummaryAttr(await SummaryOkAsync(w.Dana, a), FullCharge)));
    }

    [Fact] // REF-07-AC6: Bravo sees none of Alpha's rows; Dana's list for Plant 2 (pack off) is 404; the quick create replayed five times with one client id gives one asset and one missing_field item
    public async Task REF07_AC6_GivenOtherOrgPackOffAndReplay_WhenListAndCreate_ThenIsolatedAndOne()
    {
        var w = await WorldAsync(fx, "07a6", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-2");
        var tomas = await TomasAsync(fx, w);
        var id = Guid.CreateVersion7();
        var body = ApplianceBody(w, loc, "WC-2 circuit 1", wc, quick: true, id: id);
        for (var i = 0; i < 5; i++) await R12Rec.CreatedAsync(await CreateAsync(tomas.Client, body), "a replay of the quick create");
        Assert.Equal(1L, await AppliancesNamedAsync(fx, w.Org, "WC-2 circuit 1"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @a", ("a", id)));

        var bravo = await BravoWorldAsync(fx, "07a6");
        var theirs = await AppliancesAsync(bravo.Dana, "?incomplete=true");
        Assert.Null(Row(theirs, id));
        Assert.Equal(HttpStatusCode.NotFound, (await w.Dana.GetAsync($"{Appliances}?siteId={w.Plant2}")).StatusCode);
    }

    [Fact] // REF-07-AC6 NC1/NC2: Dana reads Plant 1 (200, her row listed); a Bravo user reads Bravo's own list (200)
    public async Task NC1_REF07_AC6_GivenOwnSiteAndOwnOrg_WhenListRead_ThenServed()
    {
        var w = await WorldAsync(fx, "07a6n", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-2");
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc, location: loc);
        Assert.NotNull(Row(await AppliancesAsync(w.Dana, $"?siteId={w.Plant1}"), a));
        var b = await BravoWorldAsync(fx, "07a6n");
        await AppliancesAsync(b.Dana); // NC2
    }
}
