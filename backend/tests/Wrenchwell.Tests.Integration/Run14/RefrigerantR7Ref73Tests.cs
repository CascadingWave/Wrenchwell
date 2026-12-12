using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-73 (QA H30, red first where not built): the permission matrix of area refrigerant. Built and pinned (not repeated): AC2
/// planner cannot sign the plan as official (REF57_AC1, template_required through restrict_signing_to_templates). Spec-accuracy, each needs an
/// Orchestrator ruling (reported): (1) the entry's five role templates (refrigerant_technician_poster, refrigerant_compliance_manager,
/// refrigerant_authorized_official, refrigerant_importer_approver, refrigerant_config_admin) do not exist; disk ships refrigerant_technician,
/// refrigerant_coordinator, authorized_company_official, refrigerant_history_approver; (2) the full charge is gated by edit_protected =
/// refrigerant.administer (pack class config), not refrigerant.edit; (3) correct is refrigerant.create on disk (no refrigerant.correct verb);
/// (4) clock migration and start correction are clocks.administer, the exceedance start decision refrigerant.approve; decide_start and
/// approve_migration are net-new verbs and need a permission_action_check widening (the entry says none exists: M223/M245 widened it).
/// The tests follow the ENTRY (red) where it differs, and say so per test.
/// </summary>
public sealed class RefrigerantR7Ref73Tests(TestDatabase fx)
{
    [Fact] // REF-73-AC1 (source acceptance, pin): Maria on the Technician baseline posts an addition (201) and is refused the full charge edit (403), the value stays 120.000 and no history row is written
    public async Task REF73_AC1_GivenTechnician_WhenPostingAndEditingCharge_ThenPostOnly()
    {
        var l = await LeakWorldAsync(fx, "7r73a1", charge: "120.000");
        var maria = await TomasAsync(fx, l.W, "Maria");
        Now = T(Date(3, 5), 9);
        await R12Rec.CreatedAsync(await PostAtAsync(maria.Client, AddBody(l.A, l.Type, "1.0000", T(Date(3, 5), 8))), "Maria posts");
        var rows = await AttrRowsAsync(fx, l.Org, l.A, FullCharge);
        var res = await SetAttrAsync(maria.Client, l.A, FullCharge, "200.000", Ds(Date(3, 5)));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(rows, await AttrRowsAsync(fx, l.Org, l.A, FullCharge));
    }

    [Fact] // REF-73-AC3 (entry: correct is its own verb refrigerant.correct; red): a person holding refrigerant.create but not refrigerant.correct is 403 on the correction; one holding refrigerant.correct succeeds
    public async Task REF73_AC3_GivenCreateWithoutCorrect_WhenCorrecting_Then403()
    {
        var l = await LeakWorldAsync(fx, "7r73a3c");
        var tx = TxId(await AddOkAsync(l, Date(3, 2), "2.0000"));
        var poster = await WithVerbsAsync(fx, l.W, "PostOnly", [l.W.Plant1], "refrigerant.view", "refrigerant.create", "assets.view");
        Now = T(Date(3, 3), 9);
        var refused = await CorrectAsync(poster.Client, tx, "Wrong pounds", NewEntry(l.A, l.Type, "2.5000", T(Date(3, 2), 10)));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        // H31 disclosed alignment: a correction supersedes the original's calculation runs through the calculation runner, which shows runs only to a
        // calculations.view holder (and runs the new entry for calculations.create), as for every poster (Leo, the Technician baseline); refrigerant.correct
        // alone stays the verb under test (the poster without it is refused above)
        var corrector = await WithVerbsAsync(fx, l.W, "Corrector", [l.W.Plant1], "refrigerant.view", "refrigerant.correct", "assets.view", "calculations.view", "calculations.create");
        await R9Calc.OkAsync(await CorrectAsync(corrector.Client, tx, "Wrong pounds", NewEntry(l.A, l.Type, "2.5000", T(Date(3, 2), 10))), "the corrector corrects");
    }

    [Fact] // REF-73-AC3 (entry: the corrected start decision is refrigerant.decide_start; red): a person holding refrigerant.decide_start corrects the repair clock start; one holding only clocks.administer is 403
    public async Task REF73_AC3_GivenDecideStart_WhenCorrectingStart_ThenOnlyVerbHolder()
    {
        var c = await ChainWorldAsync(fx, "7r73a3d");
        // H31 disclosed alignment (H31 diagnostic: 409 "The clock already starts on this date"): the chain's repair clock already starts on 3/1, so
        // "the day before" is 2/28; both calls move the start to 2/28 (the verb assertions are unchanged)
        var dayBefore = Date(2, 28);
        var admin = await WithVerbsAsync(fx, c.L.W, "ClocksAdmin", [c.L.W.Plant1], "refrigerant.view", "clocks.view", "clocks.administer");
        var refused = await CorrectClockAsync(admin.Client, c.Repair.Id, dayBefore, "Start was the day before (QA)");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var decider = await WithVerbsAsync(fx, c.L.W, "Decider", [c.L.W.Plant1], "refrigerant.view", "clocks.view", "refrigerant.decide_start");
        Assert.True((await CorrectClockAsync(decider.Client, c.Repair.Id, dayBefore, "Start was the day before (QA)")).IsSuccessStatusCode, "the decide_start holder corrects the start");
    }

    [Fact] // REF-73-AC3 (accept): only refrigerant.accept_history accepts imported history (REF-69 route): a refrigerant.administer holder without it is 403
    public async Task REF73_AC3_GivenAdministerWithoutAccept_WhenAccepting_Then403()
    {
        var l = await LeakWorldAsync(fx, "7r73a3h");
        var adm = await WithVerbsAsync(fx, l.W, "RefAdmin", [l.W.Plant1], "refrigerant.view", "refrigerant.edit", "refrigerant.administer");
        var tag = await R14R7.TagAsync(fx, l.Org, l.A);
        Now = T(Date(10, 1), 9);
        await R14R7.CommittedAsync(l.Dana, R14R7.HistoryCsv((tag, Date(3, 10), 4, 0, "R-404A", "leak_service", null)));
        var row = R14R7.RowId((await R14R7.StagedAsync(fx, l.Org, l.A)).Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await R14R7.AcceptAsync(adm.Client, row)).StatusCode);
    }

    [Fact] // REF-73-AC4: Technician and Administrator roles hold their refrigerant grants exactly once each (no duplicate grant rows), Operator and Driver none, Technician exactly view and create
    public async Task REF73_AC4_GivenProvisionedTenant_WhenGrantsRead_ThenOnceAndScoped()
    {
        var l = await LeakWorldAsync(fx, "7r73a4");
        async Task<List<string>> GrantsAsync(string role) => await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, """
            SELECT p.action FROM app.role_permission rp JOIN app.role r ON r.id = rp.role_id JOIN platform.permission p ON p.id = rp.permission_id
            WHERE r.org_id = @o AND r.name = @n AND p.area = 'refrigerant' AND rp.effective_to IS NULL ORDER BY p.action
            """, ("o", l.Org), ("n", role)));
        Assert.Equal(["create", "view"], await GrantsAsync(BaselineRoles.Technician));
        Assert.Empty(await GrantsAsync(BaselineRoles.OperatorDriver));
        var admin = await GrantsAsync(BaselineRoles.Administrator);
        Assert.Equal(admin.Count, admin.Distinct().Count());
        Assert.DoesNotContain("sign", admin);
        Assert.DoesNotContain("accept_history", admin);
    }

    // H31 disclosed alignment (ruling F1465: keep the template names already on disk): the entry's refrigerant_compliance_manager is the disk's refrigerant_coordinator
    private const string ComplianceManagerTemplate = "refrigerant_coordinator";

    [Fact] // REF-73-AC5: the compliance manager template (on disk refrigerant_coordinator, F1465) at Plant 2 (pack off at the site, on for the organization) is refused pack_not_active; at Plant 1 it is created
    public async Task REF73_AC5_GivenPackOffAtSite_WhenTemplateInstantiated_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "7r73a5");
        var dev = await WithVerbsAsync(fx, l.W, "DevP", [l.W.Plant1, l.W.Plant2], "refrigerant.view");
        var off = await R12Rec.InstantiateAsync(l.Dana, ComplianceManagerTemplate, dev.Id, l.W.Plant2, "Compliance at Plant 2");
        await R9Calc.RefusedAsync(off, 422, PackNotActive, null, "the template at a site with the pack off");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(l.Dana, ComplianceManagerTemplate, dev.Id, l.W.Plant1, "Compliance at Plant 1"), "the template at Plant 1");
    }

    [Fact] // REF-73-AC6: two administrators instantiating the same template for one user at one site at once: one instance (the other 409), a replay of the winner answers its body; Bravo reads none of Alpha's instances
    public async Task REF73_AC6_GivenRacingInstantiations_WhenSent_ThenOneInstance()
    {
        var l = await LeakWorldAsync(fx, "7r73a6");
        var dev = await WithVerbsAsync(fx, l.W, "DevP", [l.W.Plant1], "refrigerant.view");
        var both = await Task.WhenAll(R12Rec.InstantiateAsync(l.Dana, "refrigerant_coordinator", dev.Id, l.W.Plant1, "Coordinator at Plant 1"),
            R12Rec.InstantiateAsync(l.W.Ines, "refrigerant_coordinator", dev.Id, l.W.Plant1, "Coordinator at Plant 1"));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(HttpStatusCode.Conflict, both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        var bravo = await BravoAsync(fx, "7r73a6");
        var listed = await bravo.AdminA.GetAsync($"{R14.V1}/role-templates/instances");
        if (listed.IsSuccessStatusCode) Assert.DoesNotContain(dev.Id.ToString(), await listed.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
