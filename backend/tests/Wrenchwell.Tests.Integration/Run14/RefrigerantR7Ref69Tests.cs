using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-69 (QA H30, red first): imported history staged in app.imported_history_row (V2), "not yet accepted for calculation" until a
/// person holding refrigerant.accept_history accepts it, then one recompute request and superseding results; dry run equals commit; non-person
/// sources refused; permission; concurrent decisions and replay; a restatement never creates an exceedance (RR11); isolation and KPI exclusion.
/// Dates (disclosed, H30 red run 1): the entries' 2026 is moved into Y after the switch-on date B, because a post dated before the pack was on is refused (403). The R7-Q1 default (the committer may accept when holding the verb) is asserted as the default only.
/// </summary>
public sealed class RefrigerantR7Ref69Tests(TestDatabase fx)
{
    private sealed record Iw(LW L, R2Pack.Person Sam, string Tag);

    private async Task<Iw> ImportWorldAsync(string key, bool alsoPlant2 = false)
    {
        var l = await LeakWorldAsync(fx, "7" + key, method: "rolling_average", charge: "120.000", alsoPlant2: alsoPlant2);
        // H32 (disclosed, ruling F1472): the earlier calculations.create grant to Sam is reverted; the accept runs no calculation (the recompute job does)
        var sam = await WithVerbsAsync(fx, l.W, "SamR", [l.W.Plant1], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create");
        Now = T(Date(10, 1), 9); // H30 red run 1 (disclosed): the history dates are in Y after the switch-on (B), and in the past of the clock
        return new Iw(l, sam, await TagAsync(fx, l.Org, l.A));
    }

    private static string OneRow(Iw w, DateOnly on, int lb = 18) => HistoryCsv((w.Tag, on, lb, 0, "R-404A", "leak_service", "invoice 4471"));

    [Fact] // REF-69-AC1 (source acceptance): RTU-4 has a posted 6 lb on Y-1-09-02; Dev commits 18 lb on Y-1-03-10: listed "not yet accepted for calculation", the 09-02 result unchanged; Sam accepts: one recompute request, the later results superseded by results that include the 18 lb, refrigerant.import.accepted written
    public async Task REF69_AC1_GivenImportedAddition_WhenAccepted_ThenRestatedOnce()
    {
        var w = await ImportWorldAsync("r69a1");
        var posted = await AddOkAsync(w.L, Date(9, 2), "6.0000");
        var before = await SeriesAsync(w.L.Dana, w.L.A);
        var batch = await CommittedAsync(w.L.Dana, OneRow(w, Date(3, 10)));
        var listed = await R9Calc.OkAsync(await ListHistoryAsync(w.L.Dana, batch), "list the batch");
        Assert.Contains(NotYetAccepted, listed.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before.Length, (await SeriesAsync(w.L.Dana, w.L.A)).Length);
        var row = RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single());
        var requests = await RecomputeRequestsAsync(fx, w.L.Org, w.L.A);
        var seq = await R12Rec.SeqAsync(fx, w.L.Org);
        await R9Calc.OkAsync(await AcceptAsync(w.Sam.Client, row, "Matches invoice 4471"), "Sam accepts the row");
        Assert.Equal(requests + 1, await RecomputeRequestsAsync(fx, w.L.Org, w.L.A));
        Assert.Equal(1L, await fx.CountAsync(w.L.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", ImportAccepted)));
        await RecomputeAsync(w.L.Org);
        var after = await SeriesAsync(w.L.Dana, w.L.A);
        Assert.Contains(after, r => (bool?)r["superseded"] == true);
        var inputs = await InputsAsync(fx, w.L.Org, R9Calc.G(after.First(r => (bool?)r["superseded"] != true), "runId")!.Value);
        // H32 (disclosed alignment): calc_run.inputs holds strings only (CalcSupport.Write, D3), so the flag is the text "true"
        var flat = inputs.ToJsonString().Replace(" ", string.Empty);
        Assert.True(flat.Contains("\"imported\":true", StringComparison.Ordinal) || flat.Contains("\"imported\":\"true\"", StringComparison.Ordinal), flat);
        _ = posted;
    }

    [Fact] // REF-69-AC2: a 40-row file for 6 appliances with an unknown appliance and a duplicate of an earlier import: the dry run lists both errors with line numbers and pounds by appliance against the previous batch and writes nothing; the commit stages the valid rows pending, the duplicate refused by row_hash; counts agree
    public async Task REF69_AC2_GivenFileWithErrors_WhenDryRunThenCommit_ThenSamePathAndComparison()
    {
        var w = await ImportWorldAsync("r69a2");
        var tags = new List<string> { w.Tag };
        for (var i = 0; i < 5; i++) tags.Add(await TagAsync(fx, w.L.Org, await LeakApplianceAsync(fx, w.L.W, $"IMP{i}-1 circuit")));
        await CommittedAsync(w.L.Dana, OneRow(w, Date(1, 5), 3)); // the previous batch
        var rows = new List<(string, DateOnly, int, int, string, string, string?)>();
        for (var i = 0; i < 38; i++) rows.Add((tags[i % 6], Date(1, 10).AddDays(i), 1 + (i % 3), 0, "R-404A", "leak_service", "row " + i));
        rows.Add(("NO-SUCH-APPLIANCE", Date(2, 20), 2, 0, "R-404A", "leak_service", "unknown"));
        rows.Add((w.Tag, Date(1, 5), 3, 0, "R-404A", "leak_service", "invoice 4471")); // duplicate of the previous batch
        var csv = HistoryCsv([.. rows]);
        var batch = await StageHistoryAsync(w.L.Dana, csv);
        var stagedBefore = await StagedCountAsync(fx, w.L.Org);
        var dry = await R9Calc.OkAsync(await StepAsync(w.L.Dana, batch, "dry-run"), "dry run");
        Assert.Equal(stagedBefore, await StagedCountAsync(fx, w.L.Org));
        var text = dry.ToJsonString();
        Assert.Contains("NO-SUCH-APPLIANCE", (await R5Imports.RowsAsync(w.L.Dana, batch, "error")).Select(r => r.ToJsonString()).Aggregate(string.Empty, (a, b) => a + b), StringComparison.Ordinal);
        Assert.Equal(2, (await R5Imports.RowsAsync(w.L.Dana, batch, "error")).Count);
        Assert.True(text.Contains("previous", StringComparison.OrdinalIgnoreCase) && text.Contains(w.Tag, StringComparison.Ordinal), $"the dry run carries pounds by appliance against the previous batch: {text[..Math.Min(500, text.Length)]}");
        var dryCounts = dry["counts"]?.ToJsonString();
        var commit = await R9Calc.OkAsync(await R5Imports.RunAsync(w.L.Dana, batch, "commit", skipBadRows: true), "commit with the bad rows skipped");
        Assert.Equal(stagedBefore + 38, await StagedCountAsync(fx, w.L.Org));
        Assert.Equal(38, (int)(commit["counts"]?["created"] ?? commit["counts"]?["staged"] ?? -1));
        // H32 (disclosed alignment): the framework counts a bad row as an error in the dry run and as skipped in a skip-bad-rows commit
        // (ImportService, every template); the counts agree as created and as errors plus skipped
        _ = dryCounts;
        int C(System.Text.Json.Nodes.JsonObject j, string k) => (int?)j["counts"]?[k] ?? 0;
        Assert.Equal(C(dry, "created"), C(commit, "created"));
        Assert.Equal(C(dry, "errors") + C(dry, "skipped"), C(commit, "errors") + C(commit, "skipped"));
    }

    [Fact] // REF-69-AC3: an organization API key, a rule, a sync replay and an AI actor accepting the pending row: 403 regulated_action_person_only each with one refusal row, the row stays pending, no recompute request
    public async Task REF69_AC3_GivenNonPersonSources_WhenAccepting_ThenRefusedAndPending()
    {
        var w = await ImportWorldAsync("r69a3");
        await CommittedAsync(w.L.Dana, OneRow(w, Date(3, 10)));
        var row = RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single());
        var requests = await RecomputeRequestsAsync(fx, w.L.Org, w.L.A);
        var seq = await R12Rec.SeqAsync(fx, w.L.Org);
        var key = await KeyClientAsync(fx, w.L.W, "refrigerant.view", "refrigerant.create", "refrigerant.edit");
        var res = await KeySendAsync(key, HttpMethod.Post, AcceptPath(row), new { reason = "Gateway accept" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains(PersonOnly, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.User, "sync") })
        {
            var ex = await R12Rec.InvokeAsync(w.L.Org, kind, w.Sam.Id, source, "ImportedHistoryService", "AcceptAsync", new { reason = "Auto accept (QA)" }, [row]);
            Assert.True(Is403(ex, PersonOnly), $"REF-69-AC3: {kind}/{source} is the person-only 403: {R12Rec.Show(ex)}");
        }

        Assert.Equal(4L, await fx.CountAsync(w.L.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RegulatedRefused)));
        Assert.Contains("|pending|", (await StagedAsync(fx, w.L.Org, w.L.A)).Single(), StringComparison.Ordinal);
        Assert.Equal(requests, await RecomputeRequestsAsync(fx, w.L.Org, w.L.A));
    }

    [Fact] // REF-69-AC4: Maria (technician baseline) and Hannah (planner) are 403 without refrigerant.accept_history; Dev who committed the file accepts when holding the verb (R7-Q1 default) and both ids are in the audit row
    public async Task REF69_AC4_GivenNoVerbAndCommitter_WhenAccepting_ThenForbiddenAndSelfAcceptAllowed()
    {
        var w = await ImportWorldAsync("r69a4");
        var dev = await WithVerbsAsync(fx, w.L.W, "DevP", [w.L.W.Plant1], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create");
        await CommittedAsync(dev.Client, OneRow(w, Date(3, 10)));
        var row = RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single());
        var maria = await TomasAsync(fx, w.L.W, "Maria");
        var hannah = await WithVerbsAsync(fx, w.L.W, "HannahP", [w.L.W.Plant1], "work_orders.view", "work_orders.create", "reports.view", "refrigerant.view", "assets.view");
        foreach (var p in new[] { maria, hannah })
        {
            var r = await AcceptAsync(p.Client, row);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.DoesNotContain(PersonOnly, await r.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // H32 (disclosed alignment, ruling F1468 RS, replaces the R7-Q1 default): the importer cannot accept their own batch (403
        // import_second_person_required, the row stays pending); a second person holding the verb accepts and both ids are in the audit row
        var self = await AcceptAsync(dev.Client, row);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Contains("import_second_person_required", await self.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("|pending|", (await StagedAsync(fx, w.L.Org, w.L.A)).Single(), StringComparison.Ordinal);
        await R9Calc.OkAsync(await AcceptAsync(w.Sam.Client, row), "a second person accepts (F1468)");
        var audit = await AuditTextAsync(fx, w.L.Org, ImportAccepted, row);
        Assert.Contains(dev.Id.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(w.Sam.Id.ToString(), audit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-69-AC5: accept and reject at the same moment: one decision, the loser 409 import_row_decided, one audit row, one recompute request; five replays of the accept with one operation id answer the first body and queue nothing more
    public async Task REF69_AC5_GivenRacingDecisionsAndReplay_WhenSent_ThenOneDecision()
    {
        var w = await ImportWorldAsync("r69a5");
        var other = await WithVerbsAsync(fx, w.L.W, "SamR2", [w.L.W.Plant1], "refrigerant.view", AcceptVerb);
        await CommittedAsync(w.L.Dana, OneRow(w, Date(3, 10)));
        var row = RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single());
        var seq = await R12Rec.SeqAsync(fx, w.L.Org);
        var requests = await RecomputeRequestsAsync(fx, w.L.Org, w.L.A);
        var op = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(AcceptAsync(w.Sam.Client, row, op: op), RejectAsync(other.Client, row));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await IsCodeAsync(loser, 409, RowDecided, "the losing decision");
        Assert.Equal(1L, await fx.CountAsync(w.L.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action IN (@a, @b)", ("s", seq), ("a", ImportAccepted), ("b", ImportRejected)));
        var accepted = results[0].IsSuccessStatusCode;
        Assert.Equal(requests + (accepted ? 1 : 0), await RecomputeRequestsAsync(fx, w.L.Org, w.L.A));
        if (accepted)
        {
            var first = await results[0].Content.ReadAsStringAsync();
            for (var i = 0; i < 5; i++)
            {
                var replay = await AcceptAsync(w.Sam.Client, row, op: op);
                Assert.True(replay.IsSuccessStatusCode, $"replay {i}: {(int)replay.StatusCode}");
                Assert.Equal(R9Calc.Id(JsonNode.Parse(first)!.AsObject()), R9Calc.Id(JsonNode.Parse(await replay.Content.ReadAsStringAsync())!.AsObject()));
            }

            Assert.Equal(requests + 1, await RecomputeRequestsAsync(fx, w.L.Org, w.L.A));
        }
    }

    [Fact] // REF-69-AC6 (RR11): an accepted row that makes the Y-1-09-02 result newly exceed creates no exceedance, clock or work order on recompute; a review task and an exceedance_found_by_recompute data-quality item appear
    public async Task REF69_AC6_GivenRestatementExceeds_WhenRecomputed_ThenTaskNotExceedance()
    {
        var w = await ImportWorldAsync("r69a6");
        await AddOkAsync(w.L, Date(9, 2), "2.0000");
        var ex = await ExCountAsync(fx, w.L.Org, w.L.A);
        var orders = await OrderCountAsync(fx, w.L.Org);
        var clocks = await ClockRowCountAsync(fx, w.L.Org);
        await CommittedAsync(w.L.Dana, OneRow(w, Date(8, 20), 40));
        await R9Calc.OkAsync(await AcceptAsync(w.Sam.Client, RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single())), "accept the 40 lb row");
        await RecomputeAsync(w.L.Org);
        await RecomputeAndNoticeAsync(w.L.Org);
        Assert.Equal(ex, await ExCountAsync(fx, w.L.Org, w.L.A));
        Assert.Equal(orders, await OrderCountAsync(fx, w.L.Org));
        Assert.Equal(clocks, await ClockRowCountAsync(fx, w.L.Org));
        Assert.True(await fx.CountAsync(w.L.Org, "SELECT count(*) FROM app.review_task t WHERE to_jsonb(t)::text ILIKE '%' || @a || '%'", ("a", w.L.A.ToString())) >= 1,
            "RR11: a review task for a person");
        Assert.Contains(RowsNaming(await RunOkAsync(w.L.Dana, DataQuality, w.L.W.Plant1), w.L.A), r => Cell(r, "kind") == "exceedance_found_by_recompute");
    }

    [Fact] // REF-69-AC7: Bravo (every refrigerant verb in Bravo) lists, accepts or compares Alpha's batch: 404 with the unknown body; a Plant 2 only approver gets 404 on the Plant 1 row; totals of ref.additions_by_period exclude imported rows by default; NC1 Plant 1 approver accepts 200, NC2 Alpha admin lists 200
    public async Task REF69_AC7_GivenBravoAndOtherSite_WhenActing_ThenHiddenAndKpiExcluded()
    {
        var w = await ImportWorldAsync("r69a7", alsoPlant2: true);
        var batch = await CommittedAsync(w.L.Dana, OneRow(w, Date(3, 10)));
        var row = RowId((await StagedAsync(fx, w.L.Org, w.L.A)).Single());
        var bravo = await BravoWorldAsync(fx, "7r69a7");
        var bAdmin = bravo.Dana;
        await SameNotFoundAsync(() => ListHistoryAsync(bAdmin, Guid.CreateVersion7()), () => ListHistoryAsync(bAdmin, batch), "Bravo lists Alpha's batch");
        await SameNotFoundAsync(() => AcceptAsync(bAdmin, Guid.CreateVersion7()), () => AcceptAsync(bAdmin, row), "Bravo accepts Alpha's row");
        var p2 = await WithVerbsAsync(fx, w.L.W, "P2Approver", [w.L.W.Plant2], "refrigerant.view", AcceptVerb);
        Assert.Equal(HttpStatusCode.NotFound, (await AcceptAsync(p2.Client, row)).StatusCode);
        Assert.Contains("|pending|", (await StagedAsync(fx, w.L.Org, w.L.A)).Single(), StringComparison.Ordinal);
        await R9Calc.OkAsync(await ListHistoryAsync(w.L.Dana, batch), "NC2: the Alpha admin lists");
        var run = await RunOkAsync(w.L.Dana, AdditionsByPeriod, w.L.W.Plant1);
        Assert.All(RowsNaming(run, w.L.A).Where(r => Cell(r, "state") != NotYetAccepted), r => Assert.NotEqual("true", Cell(r, "includes_imported")));
        await R9Calc.OkAsync(await AcceptAsync(w.Sam.Client, row), "NC1: the Plant 1 approver accepts");
    }
}
