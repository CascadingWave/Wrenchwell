using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using R7Rules = Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-70 (QA H30, red first where not built; most halves are REUSE guards that may be green on arrival): rules may notify, never
/// set a clock field or create a clock; non-person sources refused on the refrigerant write routes with a person control; AI and rules never run
/// a leak-rate calculation; the full charge is never set by import, rule or AI; replay and a person-vs-rule race. The ai_draft key, the AI
/// registry scan and the features/refrigerant draft-control scan are structural (Run14RoundR7Tests). Grounding: AC4 is BUILT and pinned
/// (CalculationServices.cs:777-781, R3Ref24 AC6); AC5 is pinned for category (REF08_AC2) and here for full charge.
/// RULING NEEDED (reported): the AC1 positive control (a notify rule on an overdue refrigerant clock) needs a refrigerant trigger event, which
/// Run13RoundR5Tests.cs:130 pins as absent (FL23: no pack-record trigger); the trigger code refrigerant.clock.overdue is a QA seam.
/// </summary>
public sealed class RefrigerantR7Ref70Tests(TestDatabase fx)
{
    private const string OverdueTrigger = "refrigerant.clock.overdue";

    [Theory] // REF-70-AC1 (guard): a rule with "set field repair_due_date" and one with "create clock" are 422, nothing stored
    [InlineData("set_field", "repair_due_date")]
    [InlineData("create_clock", null)]
    public async Task REF70_AC1_GivenClockTargetingRule_WhenSaved_Then422(string kind, string? field)
    {
        var l = await LeakWorldAsync(fx, "7r70a1" + kind[..3]);
        var p = new Dictionary<string, object?>();
        if (field is not null) { p["field"] = field; p["value"] = Ds(Date(12, 31)); }
        else p["templateCode"] = Repair;
        var before = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.automation_rule");
        var res = await R7Rules.CreateRuleAsync(l.Dana, R7Rules.Rule(R7Rules.Unique("Move the repair date"), R7Rules.EvCreated, null, [R7Rules.Act(kind, p)], [l.W.Plant1]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(before, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.automation_rule"));
    }

    [Fact] // REF-70-AC1 positive control (red, ruling): "notify compliance managers when a refrigerant clock is overdue" is accepted
    public async Task REF70_AC1_GivenNotifyOnOverdueClock_WhenSaved_ThenAccepted()
    {
        var l = await LeakWorldAsync(fx, "7r70a1n");
        var role = await fx.RoleIdAsync(l.Org, BaselineRoles.Administrator);
        var res = await R7Rules.CreateRuleAsync(l.Dana, R7Rules.Rule(R7Rules.Unique("Overdue refrigerant clock"), OverdueTrigger, null, [R7Rules.NotifyRole(role, "A refrigerant clock is overdue (QA)")], [l.W.Plant1]));
        Assert.True(res.IsSuccessStatusCode, $"REF-70-AC1: a notify-only rule on an overdue refrigerant clock is accepted: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // REF-70-AC3 (table-driven over the refrigerant write routes, API key half): an organization API key with the widest scopes it may hold is 403 regulated_action_person_only on each route and nothing changes; NC1 the person with the verb succeeds on the post; NC2 a person without the verb is 403 not person-only
    public async Task REF70_AC3_GivenApiKey_WhenEachWriteRoute_ThenPersonOnly()
    {
        var c = await ChainWorldAsync(fx, "7r70a3");
        var tx = c.Tx.ToString();
        var chargeRows = await AttrRowsAsync(fx, c.L.Org, c.L.A, FullCharge);
        var routes = new (string Path, object Body)[]
        {
            (Transactions, AddBody(c.L.A, c.L.Type, "1.0000", T(Date(3, 20), 10))),
            (CorrectPath(Guid.Parse(tx)), new Dictionary<string, object?> { ["reason"] = "Gateway correction", ["new"] = NewEntry(c.L.A, c.L.Type, "1.0000", T(Date(3, 20), 10)) }),
            (ReversePath(Guid.Parse(tx)), new { reason = "Gateway reversal" }),
            (AttrPath(c.L.A, FullCharge), new { value = "200.000", effectiveFrom = Ds(Date(3, 20)), editKind = "changed", reason = "Gateway" }),
            (DecisionsPath(c.Record), new { kind = "start", decision = "keep", reason = "Gateway" }),
            (R14R7.AcceptPath(Guid.CreateVersion7()), new { reason = "Gateway" }),
        };
        var rows = await TxCountAsync(fx, c.L.Org, c.L.A);
        var key = await KeyClientAsync(fx, c.L.W, "refrigerant.view", "refrigerant.create", "refrigerant.edit", "assets.view", "assets.edit");
        foreach (var (path, body) in routes)
        {
            var res = await KeySendAsync(key, HttpMethod.Post, path, body);
            var text = await res.Content.ReadAsStringAsync();
            // disclosed: the attribute route refuses a machine with its own person-only codes (R1: attribute_protected_actor, protected_attribute_person_only)
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden && new[] { PersonOnly, ProtectedActor, AttrPersonOnly }.Any(x => text.Contains(x, StringComparison.Ordinal)), $"REF-70-AC3: the API key on {path}: 403 {PersonOnly}, got {(int)res.StatusCode} {text}");
        }

        Assert.Equal(rows, await TxCountAsync(fx, c.L.Org, c.L.A));
        Assert.Equal(chargeRows, await AttrRowsAsync(fx, c.L.Org, c.L.A, FullCharge));
        var omar = await OmarAsync(fx, c.L.W);
        var nc2 = await PostAsync(omar.Client, AddBody(c.L.A, c.L.Type, "1.0000", T(Date(3, 20), 10)));
        Assert.Equal(HttpStatusCode.Forbidden, nc2.StatusCode);
        Assert.DoesNotContain(PersonOnly, await nc2.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await R12Rec.CreatedAsync(await PostAtAsync(c.L.Dana, AddBody(c.L.A, c.L.Type, "1.0000", T(Date(3, 20), 10))), "NC1: the person posts");
    }

    [Fact] // REF-70-AC5: import batch, rule and AI setting ref_full_charge to 200.000 are each refused and audited; the value stays 120.000 with no new history row; Dev (refrigerant.administer, edit_protected as built) changes it with a reason
    public async Task REF70_AC5_GivenNonPersons_WhenSettingFullCharge_ThenRefusedAndPersonChanges()
    {
        var l = await LeakWorldAsync(fx, "7r70a5", charge: "120.000");
        var rows = await AttrRowsAsync(fx, l.Org, l.A, FullCharge);
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        foreach (var (kind, source) in new[] { (ActorKind.SystemJob, "import_batch"), (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai") })
        {
            var ex = await AttrAsActorAsync(l.Org, kind, l.W.DanaId, source, l.A, FullCharge, "200.000", Ds(Date(3, 20)));
            Assert.True(ex is CodedException { Status: 403 }, $"REF-70-AC5: {kind}/{source} on the full charge is refused: {R12Rec.Show(ex)}");
        }

        Assert.True(await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action IN (@a, @b, @c)", ("s", seq), ("a", ProtectedRefused), ("b", RegulatedRefused), ("c", AttrPersonOnly)) >= 3,
            "each refusal is audited");
        Assert.Equal(rows, await AttrRowsAsync(fx, l.Org, l.A, FullCharge));
        Now = T(Date(3, 21), 9);
        await SetAttrOkAsync(l.Dana, l.A, FullCharge, "130.000", Ds(Date(3, 21)), "changed", "Nameplate re-read after the retrofit");
        Assert.Equal(rows.Count + 1, (await AttrRowsAsync(fx, l.Org, l.A, FullCharge)).Count);
    }

    [Fact] // REF-70-AC6: a refused rule write replayed five times under one id writes one refusal per distinct request id (five distinct ids: five rows); a person edit racing a rule action on the full charge: the person wins or conflicts, the rule never wins
    public async Task REF70_AC6_GivenRuleRaceAndReplays_WhenRun_ThenRuleNeverWins()
    {
        var l = await LeakWorldAsync(fx, "7r70a6", charge: "120.000");
        Now = T(Date(3, 21), 9);
        var person = SetAttrAsync(l.Dana, l.A, FullCharge, "130.000", Ds(Date(3, 21)), "changed", "Nameplate re-read");
        var rule = AttrAsActorAsync(l.Org, ActorKind.Rule, l.W.DanaId, "rule", l.A, FullCharge, "200.000", Ds(Date(3, 21)));
        await Task.WhenAll(person, rule);
        Assert.True(Is403(await rule) || await rule is CodedException { Status: 403 }, $"the rule is refused: {R12Rec.Show(await rule)}");
        var values = await AttrRowsAsync(fx, l.Org, l.A, FullCharge);
        Assert.DoesNotContain(values, v => v.StartsWith("200", StringComparison.Ordinal));
        Assert.True((await person).IsSuccessStatusCode || (int)(await person).StatusCode == 409, $"the person edit succeeds or conflicts: {(int)(await person).StatusCode}");
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        for (var i = 0; i < 5; i++) await AttrAsActorAsync(l.Org, ActorKind.Ai, l.W.DanaId, "ai", l.A, FullCharge, "200.000", Ds(Date(3, 21)));
        Assert.Equal(5L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action IN (@a, @b)", ("s", seq), ("a", ProtectedRefused), ("b", RegulatedRefused)));
    }
}
