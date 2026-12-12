using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4 (RS isolation and atomicity; spec 10): R4 adds no tenant table, so isolation is per endpoint group: Bravo's administrator and a
/// Plant 2-only coordinator get the unknown-id 404 body on every new route of Alpha's Plant 1 chain (exceedances, decisions, work orders,
/// confirm tasks, clock corrections and variant, extension requests and their entries), each paired with a negative control NC1_ (Alpha's own
/// person, 200) and NC2_ (Bravo on its own chain, 200). At the database floor the write-once source_ref unique index is per organization
/// (a Bravo row with Alpha's key inserts; a second Alpha row with the key raises 23505), probes rolled back. Every new write path audits in
/// its own unit: with its event refused the write leaves nothing (failing-audit rollback).
/// </summary>
public sealed class RefrigerantR4IsolationTests(TestDatabase fx)
{
    private sealed record Pair(Chain A, Chain B, R2Pack.Person Ravi, Guid ReqA, Guid ReqB);

    private static int _seq;

    /// <summary>
    /// QA H18 (disclosed set-up fix): a fresh pair of worlds per test (it was one shared static pair, so a write in one test, such as NC1_Writes
    /// creating an order or ISO_Requests' assertions on the shared request, depended on the order the tests ran). Keys are unique per call.
    /// </summary>
    private async Task<Pair> PairAsync()
    {
        var n = Interlocked.Increment(ref _seq);
        var a = await ChainWorldAsync(fx, $"iso4a{n}", alsoPlant2: true);
        Now = T(Date(3, 10), 9);
        var reqA = await RequestOkAsync(a.L.Dana, a.Record, Components);
        var b = await ChainWorldAsync(fx, $"iso4b{n}");
        Now = T(Date(3, 10), 9);
        var reqB = await RequestOkAsync(b.L.Dana, b.Record, Components);
        return new Pair(a, b, await RaviAsync(fx, a.L), reqA, reqB);
    }

    /// <summary>Both outsiders get the unknown-id body; the owner's call answers 2xx (NC1).</summary>
    private static async Task OutsidersAsync(Pair p, Func<ApiClient, Guid, Task<HttpResponseMessage>> call, Guid alphaId, string what)
    {
        foreach (var (who, client) in new[] { ("Nadia", p.B.L.Dana), ("Ravi", p.Ravi.Client) })
            await SameNotFoundAsync(() => call(client, Guid.CreateVersion7()), () => call(client, alphaId), $"{who}: {what}");
    }

    // ================================================================================================ exceedances

    [Fact] // RS: Bravo and a Plant 2-only coordinator read Alpha's exceedance: the unknown-id body; the list holds none of Alpha's rows
    public async Task ISO_Exceedances_GivenOutsiders_WhenReading_ThenSame404()
    {
        var p = await PairAsync();
        await OutsidersAsync(p, (c, id) => c.GetAsync(ExPath(id)), p.A.Record, "GET exceedance");
        Assert.DoesNotContain(await R9Calc.ListAsync(p.B.L.Dana, Exceedances), r => R9Calc.G(r, "id") == p.A.Record);
    }

    [Fact] // NC1_ negative control: Alpha's administrator reads the exceedance and lists it
    public async Task NC1_Exceedances_GivenOwner_WhenReading_Then200()
    {
        var p = await PairAsync();
        await DetailAsync(p.A.L.Dana, p.A.Record);
        Assert.Contains(await R9Calc.ListAsync(p.A.L.Dana, Exceedances), r => R9Calc.G(r, "id") == p.A.Record);
    }

    [Fact] // NC2_ negative control: Bravo reads its own exceedance
    public async Task NC2_Exceedances_GivenBravoOwnChain_WhenReading_Then200()
    {
        var p = await PairAsync();
        await DetailAsync(p.B.L.Dana, p.B.Record);
    }

    // ================================================================================================ decisions, work orders, corrections, variant

    [Fact] // RS: decisions, work orders from templates, clock corrections and the variant route on Alpha's chain: the unknown-id body for both outsiders, nothing written
    public async Task ISO_Writes_GivenOutsiders_WhenPosting_ThenSame404()
    {
        var p = await PairAsync();
        var orders = await OrderCountAsync(fx, p.A.L.Org);
        await OutsidersAsync(p, (c, id) => DecideExAsync(c, id, "shutdown_required", "approved", "Rack feeds the blast freezer"), p.A.Record, "decision");
        await OutsidersAsync(p, (c, id) => ExWorkOrderAsync(c, id, LeakInspectionTpl), p.A.Record, "work order");
        await OutsidersAsync(p, (c, id) => CorrectClockAsync(c, id, Date(2, 27), "Start moved after the weigh-in"), p.A.Repair.Id, "correction");
        await OutsidersAsync(p, (c, id) => VariantAsync(c, id, ShutdownVariant, "Rack feeds the blast freezer"), p.A.Repair.Id, "variant");
        Assert.Empty(await EntryRowsAsync(fx, p.A.L.Org, p.A.Record, "decision"));
        Assert.Empty(await CorrectionsAsync(fx, p.A.L.Org, p.A.Repair.Id));
        Assert.Equal(orders, await OrderCountAsync(fx, p.A.L.Org));
    }

    [Fact] // NC1_ negative control: Alpha's administrator creates a work order from the template on the chain
    public async Task NC1_Writes_GivenOwner_WhenCreatingOrder_Then200()
    {
        var p = await PairAsync();
        await R12Rec.CreatedAsync(await ExWorkOrderAsync(p.A.L.Dana, p.A.Record, LeakInspectionTpl), "Alpha creates the order");
    }

    [Fact] // NC2_ negative control: Bravo creates a work order on its own chain
    public async Task NC2_Writes_GivenBravoOwnChain_WhenCreatingOrder_Then200()
    {
        var p = await PairAsync();
        await R12Rec.CreatedAsync(await ExWorkOrderAsync(p.B.L.Dana, p.B.Record, LeakInspectionTpl), "Bravo creates its own order");
    }

    // ================================================================================================ confirm tasks

    [Fact] // RS: Bravo's confirm-task list holds none of Alpha's tasks; dismissing Alpha's task is the unknown-id body; NC1_ inline: Alpha lists its task
    public async Task ISO_ConfirmTasks_GivenBravo_WhenListingDismissing_ThenSame404()
    {
        var k = await CandidateWorldAsync(fx, "iso4c");
        var bravo = await BravoWorldAsync(fx, "iso4c");
        Assert.DoesNotContain(await ConfirmTasksAsync(bravo.Dana), t => R9Calc.G(t, "taskId") == k.Task || R9Calc.G(t, "id") == k.Task);
        await SameNotFoundAsync(() => DismissAsync(bravo.Dana, Guid.CreateVersion7(), "Not a real exceedance; typo in the log"),
            () => DismissAsync(bravo.Dana, k.Task, "Not a real exceedance; typo in the log"), "Bravo dismisses");
        Assert.Single(await TasksOfAsync(fx, k.L.Org, ConfirmTemplate));
        Assert.Contains(await ConfirmTasksAsync(k.L.Dana), t => R9Calc.G(t, "taskId") == k.Task || R9Calc.G(t, "id") == k.Task); // NC1_
    }

    [Fact] // NC2_ negative control (and REF-36 dismiss path): Alpha's approver dismisses its own task with a reason: 200, outcome not_applicable, confirm_dismissed, no record
    public async Task NC2_ConfirmTasks_GivenOwner_WhenDismissing_Then200()
    {
        var k = await CandidateWorldAsync(fx, "iso4d");
        await R9Calc.OkAsync(await DismissAsync(k.L.Dana, k.Task, "Not a real exceedance; the late entry was a duplicate of the 5 Jun sheet"), "dismiss");
        Assert.Contains("not_applicable", (await TasksOfAsync(fx, k.L.Org, ConfirmTemplate, string.Empty)).Single(), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, k.L.Org, ConfirmDismissed));
        Assert.Equal(0L, await ExCountAsync(fx, k.L.Org));
    }

    // ================================================================================================ extension requests

    [Fact] // RS: Alpha's extension request: read, delivery, estimate change and submission are the unknown-id body for both outsiders; creating a request on Alpha's exceedance too
    public async Task ISO_Requests_GivenOutsiders_WhenCalling_ThenSame404()
    {
        var p = await PairAsync();
        await OutsidersAsync(p, (c, id) => c.GetAsync(RequestPath(id)), p.ReqA, "read the request");
        await OutsidersAsync(p, (c, id) => DeliveryAsync(c, id, Date(5, 20), null), p.ReqA, "delivery");
        await OutsidersAsync(p, (c, id) => EstimateAsync(c, id, Date(7, 1)), p.ReqA, "estimate change");
        await OutsidersAsync(p, (c, id) => SubmitAsync(c, id, "request", Date(3, 10), Date(6, 15)), p.ReqA, "submission");
        await OutsidersAsync(p, (c, id) => RequestAsync(c, id, OtherLaw), p.A.Record, "create a request");
        Assert.Empty(await ExtensionsAsync(fx, p.A.L.Org, p.A.Repair.Id));
    }

    [Fact] // NC1_ negative control: Alpha reads its request
    public async Task NC1_Requests_GivenOwner_WhenReading_Then200()
    {
        var p = await PairAsync();
        await R9Calc.OkAsync(await p.A.L.Dana.GetAsync(RequestPath(p.ReqA)), "Alpha reads its request");
    }

    [Fact] // NC2_ negative control: Bravo reads its own request
    public async Task NC2_Requests_GivenBravoOwn_WhenReading_Then200()
    {
        var p = await PairAsync();
        await R9Calc.OkAsync(await p.B.L.Dana.GetAsync(RequestPath(p.ReqB)), "Bravo reads its own request");
    }

    // ================================================================================================ source_ref at the database floor (M250 of the spec)

    [Fact] // RS / REF-38-AC7: a Bravo pack_record row carrying Alpha's source_ref inserts under Bravo's context (the unique index is per organization), rolled back
    public async Task NC2_SourceRef_GivenBravoRowWithAlphaKey_WhenInserted_ThenAccepted()
    {
        var p = await PairAsync();
        var key = await SourceRefOfAsync(fx, p.A.L.Org, p.A.Record);
        Assert.StartsWith("exceedance:", key, StringComparison.Ordinal);
        var ex = await InsertCopyAsync(p.B.L.Org, p.B.Record, key);
        Assert.Null(ex);
    }

    [Fact] // RS / REF-38: a second Alpha row of the record type with Alpha's key raises 23505 (ux_pack_record_source_ref), rolled back
    public async Task ISO_SourceRef_GivenSecondAlphaRowWithKey_WhenInserted_Then23505()
    {
        var p = await PairAsync();
        var key = await SourceRefOfAsync(fx, p.A.L.Org, p.A.Record);
        var ex = await InsertCopyAsync(p.A.L.Org, p.A.Record, key);
        Assert.True(ex is { SqlState: "23505" }, $"a duplicate key is refused 23505: {ex?.SqlState} {ex?.MessageText}");
    }

    private async Task<PostgresException?> InsertCopyAsync(Guid context, Guid template, string key) =>
        await fx.AsAppAsync(context, c => R9Calc.TryAsync(c, """
            INSERT INTO app.pack_record (org_id, id, record_type_id, site_id, asset_id, title, status, fields, created_by, updated_by, source_ref)
            SELECT org_id, uuidv7(), record_type_id, site_id, asset_id, title, status, fields, created_by, updated_by, @k FROM app.pack_record WHERE id = @t
            """, ("k", key), ("t", template)));

    // ================================================================================================ failing-audit rollback (spec 10)

    // H20 (disclosed spec-accuracy edit): the as-built work order creation event is workorders.workorder.created (WorkOrderEvents.Created), the spec 7 name workorders.order.created does not exist
    [Fact] // RS audit: each new write path with its event refused leaves nothing: decision (decision_recorded), work order from a template (workorders.workorder.created), clock correction (start_corrected), variant (variant_changed), request (request_created), delivery (delivery_recorded), estimate change (estimate_changed), submission (submission_recorded)
    public async Task RS_FailingAudit_GivenEachWritePath_WhenEventRefused_ThenNothingWritten()
    {
        var c = await ChainWorldAsync(fx, "iso4fa");
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components);
        var orders = await OrderCountAsync(fx, c.L.Org);
        var calls = new (string Event, Func<Task<HttpResponseMessage>> Call, Func<Task<long>> Rows)[]
        {
            (DecisionRecorded, () => DecideExAsync(c.L.Dana, c.Record, "shutdown_required", "approved", "Rack feeds the blast freezer"),
                async () => (await EntryRowsAsync(fx, c.L.Org, c.Record, "decision")).Count),
            ("workorders.workorder.created", () => ExWorkOrderAsync(c.L.Dana, c.Record, LeakInspectionTpl), async () => await OrderCountAsync(fx, c.L.Org) - orders),
            (StartCorrected, () => CorrectClockAsync(c.L.Dana, c.Repair.Id, Date(2, 27), "Start moved after the weigh-in"), async () => (await CorrectionsAsync(fx, c.L.Org, c.Repair.Id)).Count),
            (VariantChanged, () => VariantAsync(c.L.Dana, c.Repair.Id, ShutdownVariant, "Rack feeds the blast freezer"), async () => (await CorrectionsAsync(fx, c.L.Org, c.Repair.Id)).Count),
            (RequestCreated, () => RequestAsync(c.L.Dana, c.Record, OtherLaw), async () => await fx.CountAsync(c.L.Org,
                "SELECT count(*) - 1 FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @t", ("t", RequestType))),
            (DeliveryRecorded, () => DeliveryAsync(c.L.Dana, req, Date(5, 20), null), async () => (await EntryRowsAsync(fx, c.L.Org, req, "delivery")).Count),
            (EstimateChanged, () => EstimateAsync(c.L.Dana, req, Date(7, 1)), async () => (await EntryRowsAsync(fx, c.L.Org, req, "estimate_change")).Count),
            (SubmissionRecorded, () => SubmitAsync(c.L.Dana, req, "request", Date(3, 10), Date(5, 30)), async () => (await EntryRowsAsync(fx, c.L.Org, req, "submission")).Count),
        };
        foreach (var (ev, call, rows) in calls)
        {
            var res = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, ev, call);
            Assert.False(res.IsSuccessStatusCode, $"{ev}: the write fails with its audit row: {(int)res.StatusCode}");
            Assert.Equal(0L, await rows());
        }

        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([c.Repair.Start, c.Repair.Due, string.Empty], [k.Start, k.Due, k.Variant]);
    }

    [Fact] // RS audit (QA H18 gap fill): the entry hook writes in the entry transaction: a held follow-up with followup_passed refused saves no entry and satisfies nothing; a failed follow-up with followup_failed refused saves no entry and leaves the leak repaired; an addition with addition_flagged refused (no held initial test yet) posts nothing
    public async Task RS_FailingAudit_GivenEntryHookAndWarning_WhenEventRefused_ThenNothingWritten()
    {
        var c = await ChainWorldAsync(fx, "iso4fc");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 5), 11);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 5));
        var txCount = await fx.CountAsync(c.L.Org, "SELECT count(*) FROM app.refrigerant_transaction");
        var warn = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, AdditionFlagged, () => PostAtAsync(c.L.Dana, AddBody(c.L.A, c.L.Type, "3.0000", T(Date(3, 6)))));
        Assert.False(warn.IsSuccessStatusCode, $"the post fails with the addition_flagged row: {(int)warn.StatusCode}");
        Assert.Equal(txCount, await fx.CountAsync(c.L.Org, "SELECT count(*) FROM app.refrigerant_transaction"));
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "addition_warning"));

        Now = T(Date(3, 21), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 21), leak);
        await Starter4Async(c.L.Org, T(Date(3, 21), 11));
        Now = T(Date(3, 24), 11);
        var held = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, FollowupPassed, () => TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak));
        Assert.False(held.IsSuccessStatusCode, $"the held follow-up fails with its followup_passed row: {(int)held.StatusCode}");
        var failed = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, FollowupFailed, () => TestAsync(c.L.Dana, c.Record, "followup_test", "failed", Date(3, 24), leak, minute: 50));
        Assert.False(failed.IsSuccessStatusCode, $"the failed follow-up fails with its followup_failed row: {(int)failed.StatusCode}");
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "followup_test"));
        Assert.Equal("repaired", (await EntryRowsAsync(fx, c.L.Org, c.Record, "leak")).Single().Split('|')[2]);
        Assert.Equal("running", (await ChainClockAsync(fx, c.L.Org, c.Record, Followup)).Status);
        Assert.Equal("running", (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Status);
    }

    [Fact] // RS audit (QA H18 gap fill): an on-time submission with clocks.extension.recorded refused leaves no recorded extension row, no submission entry and the due unmoved; the restatement job with start_record_changed refused flags nothing and opens no task (and runs clean once the refusal is gone); Elena's start_record_move (F1398) with clocks.clock.start_corrected refused writes no correction row and keeps the flag
    public async Task RS_FailingAudit_GivenRecordedExtensionJobAndPersonMove_WhenEventRefused_ThenNothingWritten()
    {
        var c = await ChainWorldAsync(fx, "iso4fd");
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        var sub = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, ExtensionRecorded, () => SubmitAsync(c.L.Dana, req, "request", Date(3, 10), Date(5, 30)));
        Assert.False(sub.IsSuccessStatusCode, $"the submission fails with its clocks.extension.recorded row: {(int)sub.StatusCode}");
        Assert.Empty(await ExtensionsAsync(fx, c.L.Org, c.Repair.Id));
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, req, "submission"));
        Assert.Equal(c.Repair.Due, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);

        var d = await ChainWorldAsync(fx, "iso4fe");
        Now = T(Date(3, 5), 9);
        await R9Calc.OkAsync(await CorrectAsync(d.L.Dana, d.Tx, "Quantity corrected after weigh-in", NewEntry(d.L.A, d.L.Type, "12.0000", T(Date(2, 25)))), "correct the date");
        await RecomputeAndNoticeAsync(d.L.Org);
        var openTasks = await fx.CountAsync(d.L.Org, "SELECT count(*) FROM app.review_task WHERE state = 'open'");
        await R9Calc.WithAuditRefusedAsync(fx, d.L.Org, StartRecordChanged, async () =>
        {
            try
            {
                await RestatementJobAsync(d.L.Org, T(Date(3, 5), 10));
            }
            catch (Exception)
            {
                // a job may surface the refused audit as an exception or log it; either way its unit must leave nothing
            }

            return true;
        });
        Assert.Equal(string.Empty, (await ChainClockAsync(fx, d.L.Org, d.Record, Repair)).ReviewSince);
        Assert.Equal(openTasks, await fx.CountAsync(d.L.Org, "SELECT count(*) FROM app.review_task WHERE state = 'open'"));
        await RestatementJobAsync(d.L.Org, T(Date(3, 5), 11));
        Assert.NotEqual(string.Empty, (await ChainClockAsync(fx, d.L.Org, d.Record, Repair)).ReviewSince); // the row was not consumed by the failed unit
        var elena = await ElenaAsync(fx, d.L);
        var move = await R9Calc.WithAuditRefusedAsync(fx, d.L.Org, StartCorrected,
            () => DecideExAsync(elena.Client, d.Record, "start_record_move", "approved", "Weigh ticket shows the addition on 25 Feb; apply the restated start"));
        Assert.False(move.IsSuccessStatusCode, $"the person's move fails with its start_corrected row: {(int)move.StatusCode}");
        var k = await ChainClockAsync(fx, d.L.Org, d.Record, Repair);
        Assert.Equal([d.Repair.Start, d.Repair.Due], [k.Start, k.Due]);
        Assert.NotEqual(string.Empty, k.ReviewSince);
        Assert.Empty(await CorrectionsAsync(fx, d.L.Org, k.Id));
    }

    [Fact] // RS audit: the confirm of a candidate with refrigerant.exceedance.created refused leaves no record, work order or clock and the task open; the dismiss with confirm_dismissed refused leaves the task open
    public async Task RS_FailingAudit_GivenConfirmAndDismiss_WhenEventRefused_ThenTaskOpen()
    {
        var k = await CandidateWorldAsync(fx, "iso4fb");
        var res = await R9Calc.WithAuditRefusedAsync(fx, k.L.Org, ExCreated, () => CreateExAsync(k.L.Dana, k.L.A, k.Root, k.Task));
        Assert.False(res.IsSuccessStatusCode, $"the confirm fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await ExCountAsync(fx, k.L.Org));
        Assert.Equal(0L, await OrderCountAsync(fx, k.L.Org));
        var dis = await R9Calc.WithAuditRefusedAsync(fx, k.L.Org, ConfirmDismissed, () => DismissAsync(k.L.Dana, k.Task, "Duplicate of the 5 Jun paper sheet"));
        Assert.False(dis.IsSuccessStatusCode, $"the dismiss fails with its audit row: {(int)dis.StatusCode}");
        Assert.Single(await TasksOfAsync(fx, k.L.Org, ConfirmTemplate));
    }
}
