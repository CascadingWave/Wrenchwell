using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-41 (red first, PARTIAL; RR11, RR15, D5; spec 2.1, 2.2, 4.1, 4.9): the exceedance record with its header, one unassigned
/// repair work order from the pack template ref_leak_repair due on the clock's date; later work orders from pack templates keep the clock date;
/// regulated closeout (A9) and the pack custom field at closeout; types and templates provisioned once as pack data (U4); person-only;
/// replay and open duplicates; isolation.
/// </summary>
public sealed class RefrigerantR4Ref41Tests(TestDatabase fx)
{
    [Fact] // REF-41-AC1: the posting commits one record (appliance, run, rate, threshold, exceedance date, rule set, chain open), one ref_repair work order from ref_leak_repair, unassigned, due 31 Mar, linked role repair; ref_exceedance_created notified; nobody assigned
    public async Task REF41_AC1_GivenExceedingPost_WhenCommitted_ThenRecordAndUnassignedRepairOrder()
    {
        var c = await ChainWorldAsync(fx, "41a1");
        var run = RunOf(await OneCurrentAsync(fx, c.L.Org, c.L.A, c.Tx, Annualized));
        Assert.Equal(c.L.A.ToString(), await FieldAsync(fx, c.L.Org, c.Record, "appliance"));
        Assert.Equal(run.ToString(), await FieldAsync(fx, c.L.Org, c.Record, "calc_run_id"));
        Assert.Equal(c.Tx.ToString(), await FieldAsync(fx, c.L.Org, c.Record, "transaction_id"));
        Assert.Equal(Ds(Date(3, 1)), await FieldAsync(fx, c.L.Org, c.Record, "exceedance_date"));
        Assert.Equal("rule_84_106", await FieldAsync(fx, c.L.Org, c.Record, "rule_set"));
        Assert.Equal("open", await FieldAsync(fx, c.L.Org, c.Record, "chain_state"));
        Assert.False(string.IsNullOrEmpty(await FieldAsync(fx, c.L.Org, c.Record, "rate_percent_exact")), "the exact rate is copied from the R3 result");
        Assert.False(string.IsNullOrEmpty(await FieldAsync(fx, c.L.Org, c.Record, "threshold")), "the threshold is copied from the R3 result");
        var o = (await OrdersAsync(fx, c.L.Org, c.Record)).Single().Split('|');
        Assert.Equal([RepairType, LeakRepairTpl, Ds(Date(3, 31)), "0", "repair"], [o[1], o[2], o[4], o[5], o[6]]);
        await OneNoticePerRecipientAsync(fx, c.L.Org, CreatedNotice);
    }

    [Fact] // REF-41-AC2: on 9 Mar Tom creates a work order from ref_leak_inspection through the exceedance: type ref_inspection, unassigned, due 31 Mar (the clock's date), link role leak_inspection
    public async Task REF41_AC2_GivenLaterLeakInspection_WhenCreated_ThenClockDateUnassigned()
    {
        var c = await ChainWorldAsync(fx, "41a2");
        var tom = await TomAsync(fx, c.L);
        Now = T(Date(3, 9), 9);
        var j = await R12Rec.CreatedAsync(await ExWorkOrderAsync(tom.Client, c.Record, LeakInspectionTpl), "Tom creates the leak inspection order");
        var id = R9Calc.G(j, "id") ?? R9Calc.G(j, "workOrderId");
        var row = (await OrdersAsync(fx, c.L.Org, c.Record)).Single(r => r.StartsWith(id.ToString()!, StringComparison.Ordinal)).Split('|');
        Assert.Equal([InspectionType, LeakInspectionTpl, Ds(Date(3, 31)), "0", "leak_inspection"], [row[1], row[2], row[4], row[5], row[6]]);
        Assert.Equal("regulated_inspection", await fx.AsAppAsync(c.L.Org, x => Sql.ScalarAsync<string>(x,
            "SELECT coalesce((SELECT closeout_level FROM app.work_order_type_setting WHERE to_jsonb(work_order_type_setting)->>'pack_item_code' = @c), '')", ("c", InspectionType))));
    }

    [Fact] // REF-41-AC3: a ref_followup_test order closed through the regulated closeout is sealed (a second closeout is refused 409); the ref_leak_repair order closed without ref_failed_component is 422 at closeout
    public async Task REF41_AC3_GivenRegulatedOrders_WhenClosed_ThenSealedAndCustomFieldRequired()
    {
        var c = await ChainWorldAsync(fx, "41a3");
        var marcus = await MarcusAsync(fx, c.L);
        Now = T(Date(3, 20), 9);
        var fu = R9Calc.G(await R12Rec.CreatedAsync(await ExWorkOrderAsync(c.L.Dana, c.Record, FollowupTestTpl), "the follow-up test order"), "id")!.Value;
        await R6Q.StartAsync(c.L.Dana, fu); // QA H18 (disclosed set-up fix): a Draft order cannot be closed out; approve and start it first (Run 9 R6Q)
        var closed = await R6aQa.CompleteViaCloseoutAsync(c.L.Dana, fu);
        Assert.True(closed.IsSuccessStatusCode, $"the regulated-level order closes: {(int)closed.StatusCode} {await BodyAsync(closed)}");
        var again = await R6aQa.CompleteViaCloseoutAsync(marcus.Client, fu);
        Assert.True(again.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Forbidden, $"A9: the sealed order takes addenda only: {(int)again.StatusCode}");
        var repair = Guid.Parse(await FieldAsync(fx, c.L.Org, c.Record, "repair_work_order_id"));
        await R6Q.StartAsync(c.L.Dana, repair); // QA H18: the same, so the 422 is the missing ref_failed_component and not the Draft status
        var res = await R6aQa.CompleteViaCloseoutAsync(c.L.Dana, repair);
        // Developer (F1408, Orchestrator ruling 22:40, RS, disclosed): the closeout keeps the Run 3 convention 409 wo_closeout_missing (REF-41 AC3 amended)
        await IsCodeAsync(res, 409, "wo_closeout_missing", "closeout without ref_failed_component");
        Assert.Contains("ref_failed_component", await BodyAsync(res), StringComparison.Ordinal);
    }

    // QA H18: the copy carries the R4 work order keys only: no record_types or record_layouts (a copy under its own pack code cannot carry
    // hvac_refrigerant record types: record_type_other_pack) and no notification_types (their audience roles need the file's role templates,
    // whose registration under a second pack code conflicts: 40001); the provisioners under test read work_order_types, work_order_templates and
    // checklist_templates
    private static readonly string[] R4CopyKeys = [.. CopyKeys, "work_order_types", "work_order_templates", "checklist_templates"];

    [Fact] // REF-41-AC4: switch-on at two sites and an adopt of a content version that changes only ref_leak_repair's description, each twice: two types and four templates, codes not overwritten, the change is a new template version (old orders keep theirs), each step audited; a template code not in the pack is 422
    public async Task REF41_AC4_GivenSwitchOnAndAdopt_WhenRunTwice_ThenProvisionedOnce()
    {
        _ = await LoadShippedAsync(fx);
        var code = NewCode();
        var o = await CopyAsync(code, "1.0.1", R4CopyKeys);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"the copy with the R4 work order keys loads: {R12Pack.Show(o)}");
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r14c-41a4", T(B, 9));
        var root = HvacRoot();
        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        await SwitchOnAsync(x, packId, x.South, root);
        await SwitchOnAsync(x, packId, x.Main, root);
        var w = new W(x, packId, await ApplianceClassAsync(fx, x.Org));
        const string Types = "SELECT count(*) FROM app.work_order_type_setting WHERE to_jsonb(work_order_type_setting)->>'pack_item_code' IN ('ref_repair','ref_inspection')";
        const string Tpls = "SELECT count(*) FROM app.work_order_template WHERE to_jsonb(work_order_template)->>'pack_item_code' IN ('ref_leak_repair','ref_leak_inspection','ref_initial_test','ref_followup_test')";
        Assert.Equal(2L, await fx.CountAsync(x.Org, Types));
        Assert.Equal(4L, await fx.CountAsync(x.Org, Tpls));
        var v2 = await CopyAsync(code, "1.0.2", [.. R4CopyKeys.Where(k => k != "notices")], r => Item(r, "work_order_templates", LeakRepairTpl)["description"] = "Repair the leak and record the failed component (v2)",
            Ds(B.AddDays(20)));
        Assert.True(v2.Outcome == PackFileOutcome.Loaded, $"the newer copy loads: {R12Pack.Show(v2)}");
        Now = T(B.AddDays(21), 9);
        Assert.True((await AdoptVersionAsync(w, await R12Pack.ContentVersionIdAsync(fx, code, "1.0.2"))).IsSuccessStatusCode, "the adopt");
        await RepeatAdoptAsync(w, await R12Pack.ContentVersionIdAsync(fx, code, "1.0.2"));
        Assert.Equal(2L, await fx.CountAsync(x.Org, Types));
        Assert.Equal(4L, await fx.CountAsync(x.Org, Tpls));
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'workorders.template.%' OR action LIKE 'workorders.type%'") >= 6,
            "spec 4.9: each provisioning step (two types, four templates, one new version) is audited");
        Assert.Contains("(v2)", await fx.AsAppAsync(x.Org, q => Sql.ScalarAsync<string>(q, """
            SELECT coalesce(string_agg(coalesce(description, ''), ' | '), '') FROM app.work_order_template WHERE to_jsonb(work_order_template)->>'pack_item_code' = 'ref_leak_repair'
            """)) + await fx.AsAppAsync(x.Org, q => Sql.ScalarAsync<string>(q, "SELECT coalesce((SELECT string_agg(new_value::text, ' | ') FROM audit.audit_event WHERE new_value::text LIKE '%(v2)%'), '')")),
            StringComparison.Ordinal);
        var c = await ChainWorldAsync(fx, "41a4b");
        await IsCodeAsync(await ExWorkOrderAsync(c.L.Dana, c.Record, "ref_not_in_pack"), 422, "template", "a template code not in the pack");
    }

    [Fact] // REF-41-AC5: a user without work_orders.create at Harbor gets 403; an API key and an import batch calling the route or the create service are refused regulated_action_person_only; no work order is added
    public async Task REF41_AC5_GivenNoVerbKeyAndImport_WhenCreatingOrder_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "41a5");
        var before = await OrderCountAsync(fx, c.L.Org);
        var nora = await WithVerbsAsync(fx, c.L.W, "Nora", [c.L.W.Plant1], "refrigerant.view", "refrigerant.create", "work_orders.view");
        Is(await ExWorkOrderAsync(nora.Client, c.Record, LeakInspectionTpl), HttpStatusCode.Forbidden, "no work_orders.create");
        await KeyRefusedAsync(fx, c.L, ExWorkOrdersPath(c.Record), new { templateCode = LeakInspectionTpl }, "the work-orders route");
        await NonPersonsRefusedAsync(c.L.Org, "ExceedanceService", "CreateWorkOrderAsync", new { templateCode = LeakInspectionTpl }, [c.Record], "create a work order from the template");
        Assert.Equal(before, await OrderCountAsync(fx, c.L.Org));
    }

    [Fact] // REF-41-AC6: Tom's ref_initial_test request sent twice with the same id answers one order (second 200 replayed); a second request without id for the same leak and role while the first is open is 409 open_duplicate naming the first; one link for that role and leak
    public async Task REF41_AC6_GivenSameIdAndOpenDuplicate_WhenCreating_ThenOneOrder()
    {
        var c = await ChainWorldAsync(fx, "41a6");
        var tom = await TomAsync(fx, c.L);
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        var id = Guid.CreateVersion7();
        var first = await R12Rec.CreatedAsync(await ExWorkOrderAsync(tom.Client, c.Record, InitialTestTpl, id, leak), "the first request");
        Assert.Equal(id, R9Calc.G(first, "id") ?? R9Calc.G(first, "workOrderId"));
        Is(await ExWorkOrderAsync(tom.Client, c.Record, InitialTestTpl, id, leak), HttpStatusCode.OK, "the same id replays");
        var dup = await ExWorkOrderAsync(tom.Client, c.Record, InitialTestTpl, null, leak);
        await IsCodeAsync(dup, 409, OpenDuplicate, "an open order for the same leak and role");
        Assert.Contains(id.ToString(), await BodyAsync(dup), StringComparison.Ordinal);
        Assert.Equal(1L, await LinkCountAsync(fx, c.L.Org, c.Record, "verification"));
    }

    [Fact] // REF-41-AC7: Ravi (Depot South only) and Nadia (Bravo) listing the exceedance, creating an order from it or reading the repair order get the same 404 body; NC1 Tom at Harbor creates the order 200; NC2 Marcus reads the exceedance 200
    public async Task REF41_AC7_GivenOtherSiteAndOrg_WhenListingCreatingReading_ThenSame404()
    {
        var c = await ChainWorldAsync(fx, "41a7", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "41a7");
        var repair = Guid.Parse(await FieldAsync(fx, c.L.Org, c.Record, "repair_work_order_id"));
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
        {
            await SameNotFoundAsync(() => client.GetAsync(ExPath(Guid.CreateVersion7())), () => client.GetAsync(ExPath(c.Record)), $"{who} reads the exceedance");
            await SameNotFoundAsync(() => ExWorkOrderAsync(client, Guid.CreateVersion7(), LeakInspectionTpl), () => ExWorkOrderAsync(client, c.Record, LeakInspectionTpl), $"{who} creates an order");
            await SameNotFoundAsync(() => client.GetAsync($"{Wo}/{Guid.CreateVersion7()}"), () => client.GetAsync($"{Wo}/{repair}"), $"{who} reads the repair order");
            Assert.DoesNotContain(await R9Calc.ListAsync(client, Exceedances), r => R9Calc.G(r, "id") == c.Record);
        }

        var tom = await TomAsync(fx, c.L);
        await R12Rec.CreatedAsync(await ExWorkOrderAsync(tom.Client, c.Record, LeakInspectionTpl), "NC1: Tom at Harbor creates the order");
        var marcus = await MarcusAsync(fx, c.L);
        await DetailAsync(marcus.Client, c.Record); // NC2
    }
}
