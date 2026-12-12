using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-61 (QA H27, red first): warn, never block, when leak work is assigned to a person with no active certification of ANY
/// type (the any-of group ref_any_certification over Types I, II, III and Universal, Z6); suspended, expired and revoked named with the group
/// precedence; a block only at signing by a customer setting; the report source pack_assignment_warnings (GET /reports/compliance/
/// ref_assignment_warnings, R4 U11 pattern) limited to the caller's sites; replay, the existing assignment concurrency rule and rollback.
/// </summary>
public sealed class RefrigerantR6Ref61Tests(TestDatabase fx)
{
    private sealed record Aw(Chain C, R2Pack.Person Hannah, R2Pack.Person Planner, Guid Wo)
    {
        public LW L => C.L;

        public Guid Org => C.L.Org;
    }

    /// <summary>The R4 chain (exceedance on 1 Mar), WO-3301 from template ref_leak_inspection, Hannah and the planner; the clock at <paramref name="at"/>.</summary>
    private async Task<Aw> AssignWorldAsync(string key, DateOnly? at = null, bool alsoPlant2 = false)
    {
        var c = await ChainWorldAsync(fx, "6" + key, alsoPlant2: alsoPlant2);
        var wo = await LeakOrderAsync(c.L.Dana, c.Record);
        var a = new Aw(c, await HannahAsync(fx, c.L.W), await PlannerAsync(fx, c.L.W), wo);
        Now = T(at ?? Date(6, 2), 9);
        return a;
    }

    private async Task<string[]> CodesAsync(Aw a, Guid user) => CheckCodes(await R9Calc.OkAsync(await CheckAsync(a.Planner.Client, a.Wo, user), $"assignment check for {user}"));

    [Fact] // REF-61-AC1: Marcus with no certification: the check warns qualification_group_missing naming the four types; the assignment with a reason is saved with warning_codes and the reason; qualification.warning_overridden is written; the report lists WO-3301 with Marcus
    public async Task REF61_AC1_GivenNoCertification_WhenCheckedAndAssigned_ThenWarnedSavedAndListed()
    {
        var a = await AssignWorldAsync("61a1");
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        var check = await R9Calc.OkAsync(await CheckAsync(a.Planner.Client, a.Wo, marcus.Id), "the check");
        Assert.Contains(GroupMissing, CheckCodes(check));
        var text = check.ToJsonString();
        foreach (var t in new[] { "Type I", "Type II", "Type III", "Universal" }) Assert.Contains(t, text, StringComparison.Ordinal);
        await R9Calc.OkAsync(await AssignAsync(a.Planner.Client, a.Wo, marcus.Id), "assign with the override reason");
        var rows = await AssignmentRowsAsync(fx, a.Org, a.Wo);
        Assert.Contains(rows, r => r.Contains(GroupMissing, StringComparison.Ordinal) && r.EndsWith("|No other technician on shift", StringComparison.Ordinal));
        Assert.True(await R9Calc.AuditAsync(fx, a.Org, WarningOverridden) >= 1, "qualification.warning_overridden is written");
        var report = await ComplianceRowsAsync(a.Planner.Client, AssignmentReport);
        Assert.Contains(a.Wo.ToString(), report, StringComparison.Ordinal);
        Assert.Contains(marcus.Id.ToString(), report, StringComparison.Ordinal);
    }

    [Fact] // REF-61-AC2: Priya (Universal), Lena (Type I) and Dana (Type II), each active: no warning for any of them
    public async Task REF61_AC2_GivenAnySingleType_WhenChecked_ThenGroupSatisfied()
    {
        var a = await AssignWorldAsync("61a2");
        foreach (var (who, type) in new[] { ("Priya", Universal), ("Lena", TypeI), ("DanaW", TypeII) })
        {
            var p = await TechAsync(fx, a.L.W, who);
            await CertOkAsync(fx, a.Org, a.Hannah.Client, p.Id, type, $"N-{R9Calc.Hex(5).ToUpperInvariant()}", Date(1, 5, -2));
            var codes = await CodesAsync(a, p.Id);
            Assert.False(codes.Any(c => c.StartsWith("qualification_group_", StringComparison.Ordinal) || c.StartsWith("qualification_", StringComparison.Ordinal)),
                $"{who} ({type}) satisfies the any-of group: {string.Join(",", codes)}");
        }
    }

    [Fact] // REF-61-AC3: on 2027-06-02 Tom (only Type I suspended 2027-05-10), Ines (only Type II expired 2027-04-30) and Marcus (only Type I revoked) get group_suspended, group_expired, group_revoked; a holder of a suspended and a revoked type gets group_suspended (precedence); each may still be assigned with a reason
    public async Task REF61_AC3_GivenSuspendedExpiredRevoked_WhenChecked_ThenNamedWithPrecedence()
    {
        var a = await AssignWorldAsync("61a3", Date(5, 10));
        var tom = await TechAsync(fx, a.L.W, "TomK");
        var tq = await CertOkAsync(fx, a.Org, a.Hannah.Client, tom.Id, TypeI, "T1-00101", Date(5, 2, -3));
        await R9Calc.OkAsync(await SuspendAsync(a.Hannah.Client, tq, Date(5, 10), "Program notice received"), "suspend Tom's Type I");
        var ines = await TechAsync(fx, a.L.W, "InesW");
        await CertOkAsync(fx, a.Org, a.Hannah.Client, ines.Id, TypeII, "T2-00102", Date(5, 2, -3), expires: Date(4, 30));
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        var mq = await CertOkAsync(fx, a.Org, a.Hannah.Client, marcus.Id, TypeI, "T1-00103", Date(5, 2, -3));
        await R9Calc.OkAsync(await RevokeAsync(a.Hannah.Client, mq), "revoke Marcus's Type I");
        var both = await TechAsync(fx, a.L.W, "Bo");
        var b1 = await CertOkAsync(fx, a.Org, a.Hannah.Client, both.Id, TypeI, "T1-00104", Date(5, 2, -3));
        var b2 = await CertOkAsync(fx, a.Org, a.Hannah.Client, both.Id, TypeII, "T2-00105", Date(5, 2, -3));
        await R9Calc.OkAsync(await SuspendAsync(a.Hannah.Client, b1, Date(5, 10), "Program notice received"), "suspend Bo's Type I");
        await R9Calc.OkAsync(await RevokeAsync(a.Hannah.Client, b2), "revoke Bo's Type II");
        Now = T(Date(6, 2), 9);
        foreach (var (p, code) in new[] { (tom, GroupSuspended), (ines, GroupExpired), (marcus, GroupRevoked), (both, GroupSuspended) })
        {
            var codes = await CodesAsync(a, p.Id);
            Assert.True(codes.Contains(code) && codes.Count(c => c.StartsWith("qualification_group_", StringComparison.Ordinal)) == 1,
                $"{p.Name}: exactly the group code {code}: {string.Join(",", codes)}");
        }

        await R9Calc.OkAsync(await AssignAsync(a.Planner.Client, a.Wo, tom.Id, "Supervisor on site, Tom observes only"), "Tom is still assignable with a reason");
    }

    [Fact] // REF-61-AC4: Alpha (shipped check_at assignment) assigns, saves and closes a leak inspection for Marcus with the warning and flags; Bravo whose administrator set leak_inspection to check_at signing: assignment and save succeed, only the signature is refused and the record stays draft
    public async Task REF61_AC4_GivenShippedWarnAndCustomerSigningBlock_WhenAssignedSavedSigned_ThenOnlyBravoSignatureRefused()
    {
        var a = await AssignWorldAsync("61a4");
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        await R9Calc.OkAsync(await AssignAsync(a.Planner.Client, a.Wo, marcus.Id), "Alpha assigns");
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await NewInspectionAsync(marcus.Client, a.L, marcus.Id, Date(6, 2)), "Alpha saves the inspection"));
        Assert.Contains(NoCert, FlagsOf(await RecStampAsync(fx, a.Org, rec)));
        await R12Rec.CreatedAsync(await R14R5.MethodAsync(marcus.Client, rec, "electronic_detector", Date(6, 2)), "method");
        await R14R5.SignRecOkAsync(fx, marcus, rec, 1, "Alpha's Marcus signs (warn only)");

        var bl = await LeakWorldAsync(fx, "6b61a4");
        var bType = await RefTypeAsync(fx, bl.Org, TypeII);
        await R4P.ReqOkAsync(bl.Dana, R4P.ReqBody("record_type", null, R14R5.InspectionRecType, bType, enforcement: "block", checkAt: ["signing"], reason: "Site rule: sign-off waits"),
            "Bravo sets the signing block");
        var bm = await TechAsync(fx, bl.W, "MarcusB2");
        Now = T(Date(6, 2), 9);
        var brec = R9Calc.Id(await R12Rec.CreatedAsync(await NewInspectionAsync(bm.Client, bl, bm.Id, Date(6, 2)), "Bravo saves the inspection"));
        await R12Rec.CreatedAsync(await R14R5.MethodAsync(bm.Client, brec, "electronic_detector", Date(6, 2)), "method");
        var sign = await R14R5.SignRecAsync(fx, bm, brec);
        Assert.False(sign.IsSuccessStatusCode, $"Bravo's signature is refused by the signing gate: {(int)sign.StatusCode}");
        Assert.Equal("draft", await R14R5.StatusOfAsync(fx, bl.Org, brec));
    }

    [Fact] // REF-61-AC5: a Bravo planner checking WO-3301 gets the unknown 404; a planner with reports.view at Plant 2 only sees no Plant 1 rows; NC1 the Plant 1 planner sees WO-3301; NC2 the Bravo planner checks a Bravo work order (200)
    public async Task REF61_AC5_GivenOtherOrgAndOtherSite_WhenCheckedAndReported_ThenHiddenAndControls()
    {
        var a = await AssignWorldAsync("61a5", alsoPlant2: true);
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        await R9Calc.OkAsync(await AssignAsync(a.Planner.Client, a.Wo, marcus.Id), "assign");
        var bc = await ChainWorldAsync(fx, "6b61a5");
        var bWo = await LeakOrderAsync(bc.L.Dana, bc.Record);
        var bPlanner = await PlannerAsync(fx, bc.L.W, "BravoPlan");
        Now = T(Date(6, 2), 9);
        await SameNotFoundAsync(() => CheckAsync(bPlanner.Client, Guid.CreateVersion7(), bPlanner.Id), () => CheckAsync(bPlanner.Client, a.Wo, bPlanner.Id), "Bravo checks WO-3301");
        var p2 = await PlannerAsync(fx, a.L.W, "Plant2Only", a.L.W.Plant2);
        Assert.DoesNotContain(a.Wo.ToString(), await ComplianceRowsAsync(p2.Client, AssignmentReport), StringComparison.Ordinal);
        Assert.Contains(a.Wo.ToString(), await ComplianceRowsAsync(a.Planner.Client, AssignmentReport), StringComparison.Ordinal); // NC1
        await R9Calc.OkAsync(await CheckAsync(bPlanner.Client, bWo, bPlanner.Id), "NC2: Bravo checks its own order");
    }

    [Fact] // REF-61-AC6: OP-4 five times gives one assignment and one override row; two planners assigning two people at once follow the existing rule (one wins, the other the existing 409) with a warning row only for the saved one; a failing audit writer rolls the assignment back
    public async Task REF61_AC6_GivenReplayRaceAndFailingAudit_WhenAssigned_ThenOneRuleAndRollback()
    {
        var a = await AssignWorldAsync("61a6");
        var marcus = await TechAsync(fx, a.L.W, "MarcusO");
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 5; i++) Assert.True((await AssignAsync(a.Planner.Client, a.Wo, marcus.Id, op: op)).IsSuccessStatusCode, "assign with OP-4");
        Assert.Single(await AssignmentRowsAsync(fx, a.Org, a.Wo));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, a.Org, WarningOverridden));

        var c2 = await LeakOrderAsync(a.L.Dana, a.C.Record, "ref_leak_repair");
        var other = await PlannerAsync(fx, a.L.W, "Pete");
        var tess = await TechAsync(fx, a.L.W, "Tess");
        var race = await Task.WhenAll(AssignAsync(a.Planner.Client, c2, marcus.Id), AssignAsync(other.Client, c2, tess.Id));
        var saved = await AssignmentRowsAsync(fx, a.Org, c2);
        Assert.True(race.Count(r => r.IsSuccessStatusCode) >= 1, "at least one assignment wins: " + string.Join(",", race.Select(r => (int)r.StatusCode)));
        Assert.All(race.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(race.Count(r => r.IsSuccessStatusCode), saved.Count(r => r.Contains(GroupMissing, StringComparison.Ordinal)));

        var c3 = await LeakOrderAsync(a.L.Dana, a.C.Record, "ref_initial_test");
        var res = await R9Calc.WithAuditRefusedAsync(fx, a.Org, WarningOverridden, () => AssignAsync(a.Planner.Client, c3, marcus.Id));
        Assert.False(res.IsSuccessStatusCode, $"the assignment fails with its override audit row: {(int)res.StatusCode}");
        Assert.Empty(await AssignmentRowsAsync(fx, a.Org, c3));
    }
}
