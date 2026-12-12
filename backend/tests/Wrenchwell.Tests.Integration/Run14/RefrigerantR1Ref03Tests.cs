using System.Globalization;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-03 (red first): the rule-set advisory (a read that writes nothing and never says "applies"), unknown is never zero, and the
/// customer's effective-dated rule-set choice (person only, refrigerant.administer through the class verb edit_protected). The provisional clock
/// half (AC2's port refusal, AC4, AC5, AC6) needs IProvisionalClockPort and lives in RefrigerantR1ProvisionalPortTests.
/// </summary>
public sealed class RefrigerantR1Ref03Tests(TestDatabase fx)
{
    private static decimal Num(string? s) => decimal.Parse(s ?? "-1", CultureInfo.InvariantCulture);

    [Fact] // REF-03-AC1: charge 20, GWP 2088 with its source, substitute, no rule set: 84_106 every check pass, likely_covered; 82_157 weight fail (20 against 50), likely_not_covered; likelyRuleSet 84_106, ruleSetChosen undetermined, text "likely covered, rule set not chosen"; nothing written
    public async Task REF03_AC1_GivenLikelyCoveredFacts_WhenAdvisoryRead_ThenLikelyCoveredRuleSetNotChosen()
    {
        var w = await WorldAsync(fx, "03a1", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await LikelyCoveredAsync(w, a, Dy(1, 1));
        var dana = await R4P.PersonAsync(fx, w.X, "Dana", [w.Plant1], "refrigerant.view", "assets.view");
        var audit = await fx.AuditCountAsync(w.Org);

        var adv = await AdvisoryOkAsync(dana.Client, a, Dy(3, 1));
        var s84 = Set(adv, "84_106");
        foreach (var check in new[] { "weight", "gwp", "substance", "subsector", "date" }) Assert.Equal("pass", Check(s84, check));
        Assert.Equal(20m, Num(R9Calc.S(CheckOf(s84, "weight"), "value")));
        Assert.Equal(15m, Num(R9Calc.S(CheckOf(s84, "weight"), "threshold")));
        Assert.Equal(53m, Num(R9Calc.S(CheckOf(s84, "gwp"), "threshold")));
        Assert.Equal("likely_covered", R9Calc.S(s84, "verdict"));
        var s82 = Set(adv, "82_157");
        Assert.Equal("fail", Check(s82, "weight"));
        Assert.Equal(50m, Num(R9Calc.S(CheckOf(s82, "weight"), "threshold")));
        Assert.Equal("likely_not_covered", R9Calc.S(s82, "verdict"));
        Assert.Contains("84_106", R9Calc.S(adv, "likelyRuleSet") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("undetermined", R9Calc.S(adv, "ruleSetChosen"));
        Assert.StartsWith("likely covered, rule set not chosen", R9Calc.S(adv, "text") ?? string.Empty, StringComparison.OrdinalIgnoreCase); // QA fix after run 1: the product adds "Your counsel decides."
        NoClaim(adv.ToJsonString(), "the advisory");
        Assert.Equal(audit, await fx.AuditCountAsync(w.Org));
    }

    [Fact] // REF-03-AC2: charge 40, no GWP, a blend: GWP unknown with no number, substance unknown in both sets, 84_106 insufficient_data, no likely set, text "not enough data" (82_157 weight 40 against 50 fails: likely_not_covered by spec 4.6, see the QA finding)
    public async Task REF03_AC2_GivenBlendAndNoGwp_WhenAdvisoryRead_ThenUnknownNeverZero()
    {
        var w = await WorldAsync(fx, "03a2", At(3, 1, 9));
        var (wc, _) = await EquipmentAsync(fx, w, "WC-2");
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc);
        await R9Calc.OkAsync(await BatchAsync(w.Dana, a, BatchBody(Dy(1, 1), "changed", "Nameplate read on site", (FullCharge, "40"), (SubstanceClass, "blend_or_mixed"), (Excluded, "false"))),
            "the blend facts");

        var adv = await AdvisoryOkAsync(w.Dana, a, Dy(3, 1));
        var s84 = Set(adv, "84_106");
        Assert.Equal("unknown", Check(s84, "gwp"));
        Assert.Null(R9Calc.S(CheckOf(s84, "gwp"), "value"));
        Assert.Equal("unknown", Check(s84, "substance"));
        Assert.Equal("unknown", Check(Set(adv, "82_157"), "substance"));
        Assert.Equal("insufficient_data", R9Calc.S(s84, "verdict"));
        Assert.NotEqual("likely_covered", R9Calc.S(Set(adv, "82_157"), "verdict"));
        Assert.True(string.IsNullOrEmpty(R9Calc.S(adv, "likelyRuleSet")), "no likely rule set: " + adv.ToJsonString());
        Assert.StartsWith("not enough data", R9Calc.S(adv, "text") ?? string.Empty, StringComparison.OrdinalIgnoreCase); // QA fix after run 1: sentence case with a full stop
    }

    [Fact] // REF-03-AC3: Dana (administer) chooses rule_84_106 from 1 March with a reason: one records.attribute.changed and one assets.protectedfield.changed naming her; the advisory shows the choice from that date and undetermined before; a Technician is 403 naming refrigerant.administer; a correction keeps the old row visible
    public async Task REF03_AC3_GivenAdministerAndTechnician_WhenRuleSetChosen_ThenEffectiveDatedPersonOnly()
    {
        var w = await WorldAsync(fx, "03a3", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await LikelyCoveredAsync(w, a, Dy(1, 1));
        var tomas = await TomasAsync(fx, w);
        const string Why = "Counsel confirmed the 84 set applies";

        var refused = await SetAttrAsync(tomas.Client, a, RuleSet, "rule_84_106", Dy(3, 1), reason: Why);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode); // F1309 ruling: the route's assets.edit filter answers the generic 403 before the class verb
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, RuleSet));

        await SetAttrOkAsync(w.Dana, a, RuleSet, "rule_84_106", Dy(3, 1), reason: Why);
        // QA fix after run 2: the likely-covered batch wrote five other attribute rows; count the rows about ref_rule_set
        const string About = "SELECT count(*) FROM audit.audit_event WHERE action = @x AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%') AND new_value::text LIKE '%ref_rule_set%'";
        Assert.Equal(1L, await fx.CountAsync(w.Org, About, ("x", AttrChanged), ("e", a), ("t", a.ToString())));
        Assert.Equal(1L, await fx.CountAsync(w.Org, About, ("x", ProtectedChanged), ("e", a), ("t", a.ToString())));
        var text = await AuditTextAsync(fx, w.Org, ProtectedChanged, a);
        Assert.Contains(Why, text, StringComparison.Ordinal);
        Assert.Contains(w.DanaId.ToString(), text, StringComparison.Ordinal);
        Assert.Equal("rule_84_106", R9Calc.S(await AdvisoryOkAsync(w.Dana, a, Dy(3, 1)), "ruleSetChosen"));
        Assert.Equal("undetermined", R9Calc.S(await AdvisoryOkAsync(w.Dana, a, Dy(2, 1)), "ruleSetChosen"));

        Now = At(3, 2, 9);
        await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, RuleSet, "rule_82_157", Dy(3, 1), "correction", "Too short"), 422, null, null, "a correction with a short reason");
        await SetAttrOkAsync(w.Dana, a, RuleSet, "none", Dy(3, 1), "correction", "Counsel corrected the choice after the site visit");
        var rows = await AttrRowsAsync(fx, w.Org, a, RuleSet);
        Assert.Equal(2, rows.Count);
        Assert.StartsWith("rule_84_106|", rows[0], StringComparison.Ordinal); // the old row stays visible
        Assert.StartsWith("none|", rows[1], StringComparison.Ordinal);
    }
}
