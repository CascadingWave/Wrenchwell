using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4, event triggers (PMS-05; spec 5.3; Addendum D8; forks K59, K63). The sweep reads audit rows of the allow-listed names
/// (<see cref="PmEventCodes.AuditEventOf"/>) since the org's event cursor and makes one cycle per audit row for PMs whose event trigger
/// matches the row's asset. Assumptions G1-G6, B1-B5, R1-R5; also:
/// V1. The event used is work_order_completed (audit workorders.workorder.completed on the order; the asset resolved through the order's
///     asset line): an ordinary routine order on the asset is driven to In progress and completed through the closeout route.
/// V2. The cycle key of an event cycle is "e:" + the audit row id; trigger_kind event; the generated order has source pm.
/// V3. The PM is activated and swept once BEFORE the event (the cursor exists), so the event is "since the cursor".
/// V4. Loop guard (K59): an audit row of an order whose source is pm never triggers, whichever PM made that order.
/// Not covered individually (stated): asset_status_changed (an out-of-service change also suspends the PM's own instance, PMS-14 AC2),
/// checklist_step_failed and request_converted share the same sweep path; the condition seam is structural (Run4RoundR4Tests).
/// Red until the round exists.
/// </summary>
public sealed class PmEventTriggerTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private const string Completed = "workorders.workorder.completed";

    /// <summary>An active event PM (work_order_completed) on the asset, swept once (V3).</summary>
    private async Task<Guid> EventPmAsync(R2Pm.Ctx c, Guid asset, Guid? site = null)
    {
        var view = await ActivateAsync(fx, c, R4Pm.BodyWith(c, asset, [R4Pm.EventTrigger(PmEventCodes.WorkOrderCompleted)], site: site));
        await R4Pm.SweepAsync(c.Org);
        return R1b.Id(view);
    }

    /// <summary>V1: an ordinary (non-PM) routine order on the asset, worked and completed by a technician; returns the order id.</summary>
    private async Task<Guid> OrdinaryCompletedAsync(R2Pm.Ctx c, Guid asset, string who, Guid? site = null)
    {
        var tec = await R6aQa.SignerAsync(fx, c.X, "TEC", who, site ?? c.Site);
        Guid wo;
        if (site is null)
        {
            wo = await R6aQa.InProgressAsync(fx, c.X, tec, c.X.TypeRoutinePm, [asset]);
        }
        else
        {
            // Developer data fix (R4): an order on a Site B asset is located at Site B (R6aQa's body is at Site A's room: 422 "every asset at the order's site")
            var body = WoQa.NewWo(c.X, type: c.X.TypeRoutinePm, location: c.X.S.Site2Room, assets: [asset], description: "Seal leaking at drive end");
            (wo, _) = await WoQa.OrderInAsync(fx, c.X, "approved", body);
            await R3bQa.AssignOkAsync(c.X.Admin, wo, [tec.Id], ack: true, reason: "QA set-up");
            await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start as the technician");
        }

        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @w", ("a", Completed), ("w", wo)));
        return wo;
    }

    [Fact] // PMS-05-AC1 / AC2 / V2: an event PM on asset A: an ordinary order completed on A makes ONE cycle keyed e:&lt;audit row id&gt; (trigger_kind event) and one order with source pm, pmcycle.generated audited once; the same audit row seen by later sweeps, two concurrent sweeps and a restart makes nothing more; a completion on another asset makes nothing for this PM
    public async Task PMS05_AC1_GivenEventPm_WhenEventOccursAndIsSeenAgain_ThenExactlyOneCycleAndOrder()
    {
        var c = await CtxAsync(fx, "r4r4-evt-once");
        var asset = await NewAssetAsync(c);
        var pm = await EventPmAsync(c, asset);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        var wo = await OrdinaryCompletedAsync(c, asset, "evtonce");
        var auditId = await R4Pm.AuditRowIdAsync(fx, c.Org, Completed, wo);
        await R4Pm.SweepAsync(c.Org);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal("e:" + auditId, S(cycle, "cycle_key"));
        Assert.Equal("event", S(cycle, "trigger_kind"));
        var order = Assert.Single(await OrdersAsync(fx, c.Org, pm));
        Assert.Equal("pm", S(order, "source"));
        Assert.Equal(S(cycle, "work_order_id"), S(order, "id"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.CycleGenerated, pm));

        await R4Pm.SweepAsync(c.Org);
        await R4Pm.SweepConcurrentlyAsync(c.Org);
        await SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await OrdersAsync(fx, c.Org, pm));

        await OrdinaryCompletedAsync(c, await NewAssetAsync(c), "evtother");
        await R4Pm.SweepAsync(c.Org);
        Assert.Single(await CyclesAsync(fx, c.Org, pm));
    }

    [Fact] // PMS-05-AC4 / K63 (allow-list): an event code not on the allow-list, a missing event code and a "condition" trigger kind are refused 422 (params.eventCode naming the allowed events; kind); nothing saved; control: every allow-listed code saves
    public async Task PMS05_AC4_GivenEventOutsideAllowList_WhenSaved_Then422NamingAllowedEvents()
    {
        var c = await CtxAsync(fx, "r4r4-evt-allow");
        var asset = await NewAssetAsync(c);

        var bad = R4Pm.BodyWith(c, asset, [R4Pm.EventTrigger("work_order_exploded")]);
        var text = await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, bad), "event code outside the allow-list", "params." + R4Pm.PEventCode, R4Pm.PEventCode);
        Assert.Contains(PmEventCodes.WorkOrderCompleted, text, StringComparison.Ordinal);
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)bad["name"]!));

        var missing = R4Pm.EventTrigger(PmEventCodes.WorkOrderCompleted);
        ((Dictionary<string, object?>)missing["params"]!).Remove(R4Pm.PEventCode);
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, R4Pm.BodyWith(c, asset, [missing])), "event trigger without a code", "params." + R4Pm.PEventCode, R4Pm.PEventCode);

        var condition = R4Pm.EventTrigger(PmEventCodes.WorkOrderCompleted);
        condition["kind"] = "condition";
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, R4Pm.BodyWith(c, asset, [condition])), "condition trigger kind", "kind");

        foreach (var code in PmEventCodes.AuditEventOf.Keys)
        {
            var view = await R2Pm.CreateOkAsync(c.Admin, R4Pm.BodyWith(c, asset, [R4Pm.EventTrigger(code)]));
            Assert.Equal(code, (string?)R2Pm.TriggersOf(view).Single()["params"]![R4Pm.PEventCode]);
        }
    }

    [Fact] // PMS-05-AC3 (retired asset): an event on an asset retired before the sweep makes no order; its cycle is recorded suppressed; the same sweep still generates for another asset's event PM (no error stops the run)
    public async Task PMS05_AC3_GivenEventOnRetiredAsset_WhenSwept_ThenSuppressedAndOthersStillGenerate()
    {
        var c = await CtxAsync(fx, "r4r4-evt-retired");
        var retiredAsset = await NewAssetAsync(c);
        var liveAsset = await NewAssetAsync(c);
        var onRetired = await EventPmAsync(c, retiredAsset);
        var onLive = await EventPmAsync(c, liveAsset);
        var wo = await OrdinaryCompletedAsync(c, retiredAsset, "evtret");
        await OrdinaryCompletedAsync(c, liveAsset, "evtlive");
        var auditId = await R4Pm.AuditRowIdAsync(fx, c.Org, Completed, wo);
        await R2Pm.AssetStatusAsync(fx, retiredAsset, "retired");

        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await OrdersAsync(fx, c.Org, onRetired));
        var suppressed = Assert.Single(await CyclesAsync(fx, c.Org, onRetired));
        Assert.Equal(PmCycleOutcomes.Suppressed, S(suppressed, "outcome"));
        Assert.Equal("e:" + auditId, S(suppressed, "cycle_key"));
        Assert.Null(suppressed["work_order_id"]);
        Assert.Single(await OrdersAsync(fx, c.Org, onLive));
    }

    [Fact] // PMS-05-AC4 / K59 / V4 (loop guard): completing a PM-generated order (another PM's, then the event PM's own) never triggers the event PM; control: an ordinary order's completion triggers it exactly once
    public async Task PMS05_AC4_GivenPmGeneratedOrderCompleted_WhenSwept_ThenNoPmOnPmLoop()
    {
        var c = await CtxAsync(fx, "r4r4-evt-loop");
        var asset = await NewAssetAsync(c);
        var calendar = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14)));
        var eventPm = await EventPmAsync(c, asset);
        var pmOrder = Gid(Assert.Single(await OrdersAsync(fx, c.Org, calendar)), "id");

        await CompleteOkAsync(c.Admin, pmOrder);
        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await CyclesAsync(fx, c.Org, eventPm));

        await OrdinaryCompletedAsync(c, asset, "evtloop");
        await R4Pm.SweepAsync(c.Org);
        var own = Gid(Assert.Single(await OrdersAsync(fx, c.Org, eventPm)), "id");

        await CompleteOkAsync(c.Admin, own);
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, eventPm));
        Assert.Single(await OrdersAsync(fx, c.Org, eventPm));
    }

    [Fact] // PMS-05-AC6: an event in organization A is never seen by organization B's sweep (A's PM still has no cycle until A's own sweep); an event PM at Site B: a Site-A-only Planner gets 404 on the PM, sees none of its facts, and gets 404 on its cycle id (skip-group route); another organization gets 404 on the PM
    public async Task PMS05_AC6_GivenOtherOrgAndOtherSite_WhenSweptAndRead_ThenIsolatedAnd404()
    {
        var c = await CtxAsync(fx, "r4r4-evt-scope");
        var other = await CtxAsync(fx, "r4r4-evt-scope-b");
        var asset = await NewAssetAsync(c);
        var pm = await EventPmAsync(c, asset);
        var otherPm = await EventPmAsync(other, await NewAssetAsync(other));
        await OrdinaryCompletedAsync(c, asset, "evtscope");

        await R4Pm.SweepAsync(other.Org);

        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.Empty(await CyclesAsync(fx, other.Org, otherPm));

        await R4Pm.SweepAsync(c.Org);
        Assert.Single(await CyclesAsync(fx, c.Org, pm));

        var siteBPm = await EventPmAsync(c, c.X.Site2Asset, c.Site2);
        await OrdinaryCompletedAsync(c, c.X.Site2Asset, "evtsiteb", c.Site2);
        await R4Pm.SweepAsync(c.Org);
        var cycle = Gid(Assert.Single(await CyclesAsync(fx, c.Org, siteBPm)), "id");
        var siteA = await R2Pm.UserAsync(fx, c, "PLN", "evtsitea", c.Site);

        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(siteA.Client, siteBPm), "Site A user reads a Site B event PM");
        var facts = await FactsAsync(siteA.Client, siteBPm);
        if (facts.IsSuccessStatusCode) Assert.Empty(R1b.Items(JsonNode.Parse(await facts.Content.ReadAsStringAsync())));
        else Assert.Equal(System.Net.HttpStatusCode.NotFound, facts.StatusCode);
        await R2Pm.NotFoundAsync(await R4Pm.SkipGroupAsync(siteA.Client, cycle, "Out of scope (synthetic)"), "Site A user names a Site B cycle");
        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(other.Admin, siteBPm), "other organization reads the PM");
    }
}
