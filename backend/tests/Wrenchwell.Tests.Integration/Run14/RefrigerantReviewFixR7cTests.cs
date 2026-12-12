using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7 review fixes c (QA H30, red first against 8fb699c4; the Orchestrator's review of 8fb699c4). Test code only; set-up SQL is disclosed
/// and never asserted. S1 (authorization, calculation integrity): a pack-owned parameter-set code (a code with a row carrying a PackCode) is never
/// drafted outside its pack, and approving a set of a pack-owned code needs the pack's approver_verb (refrigerant.administer) even when the drafted
/// row has no PackCode. D1: a line repeated in one file is the friendly row error "Duplicate of line M of this file", never 23505 or the generic
/// error. H1: the confirm-task routes follow EnsureVisibleAsync (pack off at the site: the unknown 404). C1, B1 and H2 are structural
/// (Run14RoundR7Tests).
/// </summary>
public sealed class RefrigerantReviewFixR7cTests(TestDatabase fx)
{
    private static string PackSet => SetCode("84_106", Comfort, "annualizing");

    private static readonly string[] CalcEditor = ["calculations.view", "calculations.edit"];

    private static readonly string[] CalcApprover = ["calculations.view", "calculations.edit", "calculations.approve"];

    private static async Task<Dictionary<string, object?>> NextVersionBodyAsync(LW l, string? packCode, DateOnly from)
    {
        var current = (await PackSetsAsync(l.Dana, "approved")).FirstOrDefault(s => R9Calc.S(s, "code") == PackSet);
        Assert.True(current is not null, $"set-up: {PackSet} is approved");
        return new Dictionary<string, object?>
        {
            ["code"] = PackSet, ["calculation"] = R9Calc.S(current, "calculation"), ["calculationVersion"] = 1,
            ["parameters"] = (current!["parameters"] as JsonObject ?? []).ToDictionary(p => p.Key, p => (object?)(string?)p.Value),
            ["citation"] = R9Calc.S(current, "citation"), ["effectiveFrom"] = Ds(from), ["effectiveTo"] = null, ["packCode"] = packCode,
        };
    }

    private Task<long> DraftsOfAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_parameter_set WHERE code = @c AND status = 'draft'", ("c", PackSet));

    private static bool Refused(HttpResponseMessage r) => (int)r.StatusCode is 403 or 422;

    [Theory] // FXR7C-S1a (Tier-1 candidate): a calculations.edit holder drafting a new version of the pack-owned code with packCode null or another pack is refused (coded 403 or 422) and nothing is stored
    [InlineData(null)]
    [InlineData("qa_other_pack")]
    public async Task FXR7C_S1a_GivenPackOwnedCode_WhenDraftedOutsideThePack_ThenRefused(string? packCode)
    {
        var l = await LeakWorldAsync(fx, "7c1a" + (packCode is null ? "n" : "o"));
        var editor = await WithVerbsAsync(fx, l.W, "CalcEd", [], CalcEditor);
        var drafts = await DraftsOfAsync(l.Org);
        var res = await R9Calc.DraftAsync(editor.Client, await NextVersionBodyAsync(l, packCode, Date(6, 1)));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(Refused(res), $"FXR7C-S1: a pack-owned code drafted with packCode {packCode ?? "null"} is refused: {(int)res.StatusCode} {body}");
        Assert.Contains("\"code\"", body, StringComparison.Ordinal);
        Assert.Equal(drafts, await DraftsOfAsync(l.Org));
    }

    [Fact] // FXR7C-S1b: a draft of the pack-owned code WITHOUT a PackCode (set-up SQL, as a pre-fix draft would be) approved by a calculations.approve holder without refrigerant.administer is refused 403 and stays draft; NC Ines (administrator, holds it) approves 200
    public async Task FXR7C_S1b_GivenDraftWithoutPackCode_WhenApprovedWithoutApproverVerb_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "7c1b");
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(l.Dana, await NextVersionBodyAsync(l, Pack, Date(6, 1))), "Dana drafts the next version (pack)"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.calc_parameter_set SET pack_code = NULL WHERE id = @s", ("s", draft)); // set-up (disclosed)
        var approver = await WithVerbsAsync(fx, l.W, "CalcAppr", [], CalcApprover);
        var res = await R9Calc.ApproveAsync(approver.Client, draft);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"FXR7C-S1: approving a pack-owned code without refrigerant.administer is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("draft", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.calc_parameter_set WHERE id = @s", ("s", draft))));
        // H30 alignment (disclosed, ruling F1474, conservative): a pack-owned code's draft WITHOUT its PackCode is refused for everyone, Ines (holder of
        // the approver verb) included; the negative control is Ines approving a properly pack-coded draft
        var ines = await R9Calc.ApproveAsync(l.Ines, draft);
        Assert.True((int)ines.StatusCode is 403 or 409 or 422, $"F1474: the null-PackCode draft is refused for Ines too: {(int)ines.StatusCode} {await ines.Content.ReadAsStringAsync()}");
        Assert.Equal("draft", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.calc_parameter_set WHERE id = @s", ("s", draft))));
        var proper = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(l.Dana, await NextVersionBodyAsync(l, Pack, Date(7, 1))), "Dana drafts a pack-coded version"));
        await R9Calc.OkAsync(await R9Calc.ApproveAsync(l.Ines, proper), "NC: Ines (holds the approver verb) approves the pack-coded draft");
    }

    [Fact] // FXR7C-S1c: a Bravo administrator approving or reading Alpha's draft gets the unknown 404; the approval replayed with one operation id answers the first body and writes one approval row
    public async Task FXR7C_S1c_GivenOtherOrgAndReplay_WhenApproving_ThenHiddenAndOnce()
    {
        var l = await LeakWorldAsync(fx, "7c1c");
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(l.Dana, await NextVersionBodyAsync(l, Pack, Date(6, 1))), "Dana drafts the next version"));
        var bravo = await BravoAsync(fx, "7c1c");
        await SameNotFoundAsync(() => R9Calc.ApproveAsync(bravo.AdminA, Guid.CreateVersion7()), () => R9Calc.ApproveAsync(bravo.AdminA, draft), "Bravo approves Alpha's draft");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.AdminA.GetAsync($"{SetsApi}/{draft}")).StatusCode);
        var op = Guid.NewGuid().ToString();
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var first = await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.Ines, $"{SetsApi}/{draft}/approve", new { }, op), "Ines approves");
        for (var i = 0; i < 4; i++)
        {
            var again = await R9Calc.OpPostAsync(l.Ines, $"{SetsApi}/{draft}/approve", new { }, op);
            Assert.True(again.IsSuccessStatusCode, $"replay {i}: the first answer, got {(int)again.StatusCode} {await again.Content.ReadAsStringAsync()}");
            Assert.Equal(R9Calc.Id(first), R9Calc.Id(JsonNode.Parse(await again.Content.ReadAsStringAsync())!.AsObject()));
        }

        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", SetApproved)));
    }

    // ------------------------------------------------------------------------------------------- D1

    [Fact] // FXR7C-D1: the same line twice in one file: the dry run and the commit give file row 3 the row error "Duplicate of line 2 of this file" (rows numbered as every import row error, header row 1) (never 23505 or the generic error); one row is staged
    public async Task FXR7C_D1_GivenRepeatedLineInOneFile_WhenDryRunAndCommit_ThenFriendlyRowError()
    {
        var l = await LeakWorldAsync(fx, "7cd1", charge: "120.000");
        Now = T(Date(10, 1), 9);
        var tag = await TagAsync(fx, l.Org, l.A);
        var line = (tag, Date(3, 10), 4, 0, "R-404A", "leak_service", (string?)"invoice 88");
        var batch = await StageHistoryAsync(l.Dana, HistoryCsv(line, line));
        foreach (var step in new[] { "dry-run", "commit" })
        {
            var res = step == "commit" ? await R5Imports.RunAsync(l.Dana, batch, step, skipBadRows: true) : await StepAsync(l.Dana, batch, step);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"FXR7C-D1: the {step} answers 200: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            // H30 alignment (disclosed): after a commit with bad rows skipped, the refused line is listed with its message under its own outcome
            // (skipped, not error); every row that is not created is read
            var errors = (await R5Imports.RowsAsync(l.Dana, batch)).Where(r => (string?)r["outcome"] is not ("created" or "updated" or "valid" or "ok")).ToList();
            var text = string.Join("\n", errors.Select(e => e.ToJsonString()));
            // H30 alignment (disclosed): lines are numbered by the file rowNumber as every import row error is (the header is row 1), so the repeated
            // data line is row 3 and names row 2
            Assert.True(errors.Count == 1 && (int?)errors[0]["rowNumber"] == 3 && text.Contains("Duplicate of line 2 of this file", StringComparison.Ordinal),
                $"FXR7C-D1 ({step}): row 3 is the friendly duplicate row error: {text}");
            Assert.DoesNotContain("23505", text, StringComparison.Ordinal);
            Assert.DoesNotContain("went wrong", text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Single(await StagedAsync(fx, l.Org, l.A));
    }

    // ------------------------------------------------------------------------------------------- T1

    [Fact] // FXR7C-T1 (from F1472): an accept that restates later results opens one review task (no clock) that a person completes: 200, no 409, one reviews.task.completed row, still no clock; the task is not an exceedance confirm task (not on GET /refrigerant/confirm-tasks)
    public async Task FXR7C_T1_GivenRestatingAccept_WhenReviewTaskCompleted_ThenDoneOnceWithoutClock()
    {
        var l = await LeakWorldAsync(fx, "7ct1", charge: "120.000");
        var sam = await WithVerbsAsync(fx, l.W, "SamR", [l.W.Plant1], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create");
        await AddOkAsync(l, Date(9, 2), "6.0000");
        Now = T(Date(10, 1), 9);
        await CommittedAsync(l.Dana, HistoryCsv((await TagAsync(fx, l.Org, l.A), Date(3, 10), 18, 0, "R-404A", "leak_service", "invoice 4471")));
        var row = RowId((await StagedAsync(fx, l.Org, l.A)).Single());
        await R9Calc.OkAsync(await AcceptAsync(sam.Client, row), "a second person accepts (restates the Y-09-02 result)");
        await RecomputeAsync(l.Org);
        var run = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(calc_run_id::text, '') FROM app.imported_history_row WHERE id = @r", ("r", row)));
        Assert.False(string.IsNullOrEmpty(run), "set-up: the accepted row has its run");
        var tasks = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT id::text || '|' || coalesce(clock_id::text, '') FROM app.review_task WHERE subject_kind = 'calc_run' AND subject_id = @s::uuid", ("s", run)));
        Assert.True(tasks.Count == 1, $"FXR7C-T1: one review task for the restating run, found {tasks.Count}");
        var task = Guid.Parse(tasks[0].Split('|')[0]);
        Assert.Equal(string.Empty, tasks[0].Split('|')[1]); // no clock
        var coord = await TemplatePersonAsync(fx, l.W, "CoordT1", "refrigerant_coordinator", "refrigerant.view", "reviews.view", "reviews.approve"); // the template's review role (assignee_role_template)
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        await R9Calc.OpPostAsync(coord.Client, $"{ReviewTasks}/{task}/claim", new { }); // claim when the engine asks for it (its answer is not asserted)
        var done = await R9Calc.OpPostAsync(coord.Client, $"{ReviewTasks}/{task}/complete", new { outcome = "accepted" });
        Assert.True(done.IsSuccessStatusCode, $"FXR7C-T1: a person completes the import review task (no 409): {(int)done.StatusCode} {await done.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'reviews.task.completed'", ("s", seq)));
        Assert.Equal("|", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT '|' || coalesce(clock_id::text, '') FROM app.review_task WHERE id = @t", ("t", task))));
        Assert.DoesNotContain(await ConfirmTasksAsync(l.Dana), t => R9Calc.G(t, "taskId") == task || R9Calc.G(t, "id") == task);
    }

    // ------------------------------------------------------------------------------------------- H1

    [Fact] // FXR7C-H1: with the pack off at the site (the switch ended, set-up SQL) a refrigerant.view and approve holder no longer lists the site's confirm task and its dismiss is the unknown 404 (the EnsureVisibleAsync rule); NC while the pack is on the task is listed
    public async Task FXR7C_H1_GivenPackOffAtSite_WhenConfirmTasksUsed_ThenHidden()
    {
        var c = await CandidateWorldAsync(fx, "7ch1");
        var listed = await ConfirmTasksAsync(c.L.Dana);
        Assert.Contains(listed, t => R9Calc.G(t, "taskId") == c.Task || R9Calc.G(t, "id") == c.Task); // NC (premise)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET effective_to = effective_from + interval '1 minute' WHERE org_id = @o AND pack_id = @p AND effective_to IS NULL",
            ("o", c.L.Org), ("p", c.L.W.PackId)); // set-up (disclosed): the pack is off at the site
        var after = await ConfirmTasksAsync(c.L.Dana);
        Assert.DoesNotContain(after, t => R9Calc.G(t, "taskId") == c.Task || R9Calc.G(t, "id") == c.Task);
        await SameNotFoundAsync(() => DismissAsync(c.L.Dana, Guid.CreateVersion7(), "Not an exceedance (QA)"), () => DismissAsync(c.L.Dana, c.Task, "Not an exceedance (QA)"),
            "dismiss a confirm task where the pack is off");
    }
}
