using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-57 (pack-off): blocks_switch_off on the Food regulated types (an open corrective action blocks as open_regulated_record), the
/// new blocker OpenReviewTaskPackBlocker (kind open_review_task: an open review task of a Food template), a refusal is 409 pack_switch_blocked
/// with the list and one config.pack_switch.blocked row per request; closing or cancelling with a reason clears it (reassign is not a state,
/// PD29, RC8); after switch-off records stay readable and creation answers 404 (HR16). Red first. Contract: R15h H1, H11. Synthetic data only;
/// fixed dates (2027).
/// </summary>
public sealed class Run15R8PackOffTests(TestDatabase fx)
{
    private async Task<(E.W W, G7.People P, Guid Ca)> OpenCaAsync(string key, bool alsoPlant2 = false, bool atPlant2 = false)
    {
        var w = await E.WorldAsync(fx, key, alsoPlant2: alsoPlant2);
        var p = await G7.PeopleAsync(fx, w);
        var body = CaBody(w, "CA-12", Now.AddMinutes(-30));
        if (atPlant2) body["siteId"] = w.Plant2;
        var ca = await G7.CreateOkAsync(atPlant2 ? w.Priya : p.Tom.Client, body, "open corrective action CA-12");
        await G7.OpenAsync(atPlant2 ? w.Priya : p.Tom.Client, ca);
        return (w, p, ca);
    }

    [Fact] // FDA-57-AC1: Priya switches Food off at Plant 1 with the open corrective action CA-12: 409 pack_switch_blocked listing it (kind open_regulated_record), one config.pack_switch.blocked row with the reason, and the pack stays on
    public async Task FDA57_AC1_GivenOpenCorrectiveAction_WhenSwitchedOff_Then409WithList()
    {
        var (w, _, ca) = await OpenCaAsync("r8-57a1");
        var body = await R9Calc.RefusedAsync(await OffAsync(w.Priya, w, w.Plant1), 409, SwitchBlocked, null, "switch Food off with CA-12 open");
        Assert.Contains(OpenRegulatedRecord, BlockKinds(body));
        Assert.Contains(ca.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, SwitchBlockedEvent));
        Assert.Contains("Closing line 2", await E.AuditTextAsync(fx, w.Org, SwitchBlockedEvent), StringComparison.Ordinal);
        Assert.NotEmpty(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
    }

    [Fact] // FDA-57-AC2: with CA-12 closed its Food review task is still open: the switch-off is 409 listing the review task (new kind open_review_task); after the task is cancelled with a reason the switch-off succeeds
    public async Task FDA57_AC2_GivenOpenReviewTask_WhenSwitchedOffThenCancelled_Then409ThenOff()
    {
        var w = await E.WorldAsync(fx, "r8-57a2");
        var p = await G7.PeopleAsync(fx, w);
        await G7.ClosedCaAsync(fx, w, p.Lena, p.Rita, "CA-12");
        await StarterAsync(w.Org, Now);
        Assert.NotEmpty(await OpenFoodTasksAsync(fx, w));
        var body = await R9Calc.RefusedAsync(await OffAsync(w.Priya, w, w.Plant1), 409, SwitchBlocked, null, "switch Food off with an open review task");
        Assert.Contains(OpenReviewTask, BlockKinds(body));
        await CancelFoodTasksAsync(fx, w);
        await R9Calc.OkAsync(await OffAsync(w.Priya, w, w.Plant1), "switch Food off once nothing is open");
    }

    [Fact] // FDA-57-AC3: after the switch-off at Plant 1 the closed corrective action stays readable and printable; creating a new Food record there answers 404; an outside (non-regulated) record never blocked the switch
    public async Task FDA57_AC3_GivenSwitchedOff_WhenReadAndCreate_ThenReadableAndCreate404()
    {
        var w = await E.WorldAsync(fx, "r8-57a3");
        var p = await G7.PeopleAsync(fx, w);
        var ca = await G7.ClosedCaAsync(fx, w, p.Lena, p.Rita, "CA-12");
        await G7.CreateOkAsync(p.Tom.Client, R15g.Body(w, OutsideType, "Cooler log held by the lab", new()
        {
            ["location"] = "Lab LIMS, shelf 3", ["owner"] = "QA Lab", ["reference"] = "CCP-2027-0302",
        }), "an outside record");
        await StarterAsync(w.Org, Now);
        await CancelFoodTasksAsync(fx, w);
        await R9Calc.OkAsync(await OffAsync(w.Priya, w, w.Plant1), "switch Food off");
        await R9Calc.OkAsync(await p.Lena.Client.GetAsync($"{PackRecords}/{ca}"), "the closed record stays readable");
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{ca}/print"), "and printable");
        Assert.Equal(HttpStatusCode.NotFound, (await Run9.R2Pack.CreateAsync(p.Tom.Client, CaBody(w, "CA-13", Now.AddMinutes(-5)))).StatusCode);
    }

    [Fact] // FDA-57-AC4 (concurrency): two switch-off requests at the same instant with CA-12 open both answer 409 with one blocked row each; after CA-12 is closed by its signatures (and its review task cancelled with a reason) one request switches off and a repeat answers as built (already off), never 5xx
    public async Task FDA57_AC4_GivenTwoSimultaneousRequests_WhenOpenItem_ThenBoth409()
    {
        var w = await E.WorldAsync(fx, "r8-57a4");
        var p = await G7.PeopleAsync(fx, w);
        var ca = await G7.CreateOkAsync(p.Lena.Client, R15g.Body(w, G7.CaType, "CA-12", G7.CaFull(Now.AddHours(-2), p.Lena.Id)), "open corrective action CA-12");
        await G7.OpenAsync(p.Lena.Client, ca);
        var both = await Task.WhenAll(OffAsync(w.Priya, w, w.Plant1), OffAsync(w.Dana, w, w.Plant1));
        foreach (var r in both) await R9Calc.RefusedAsync(r, 409, SwitchBlocked, null, "a simultaneous switch-off");
        Assert.Equal(2L, await E.AuditAsync(fx, w.Org, SwitchBlockedEvent));
        await R9Calc.OkAsync(await G7.SignAsync(fx, p.Lena, ca, 1), "slot 1 decision");
        await R9Calc.OkAsync(await G7.SignAsync(fx, p.Rita, ca, 2), "slot 2 verification closes CA-12");
        await StarterAsync(w.Org, Now);
        await CancelFoodTasksAsync(fx, w);
        await R9Calc.OkAsync(await OffAsync(w.Priya, w, w.Plant1), "switch Food off");
        var repeat = await OffAsync(w.Dana, w, w.Plant1);
        Assert.True((int)repeat.StatusCode < 500, $"a repeat answers as built (already off), never 5xx: {(int)repeat.StatusCode}");
    }

    [Fact] // F1708 pin (negative control): an open review task of a Food template blocks switching Food off (open_review_task); the same open task once its template is not Food's (a core template, pack_code null) never blocks it and is left open
    public async Task F1708_GivenOpenReviewTaskOfAnotherTemplate_WhenFoodSwitchedOff_ThenNotBlocked()
    {
        var w = await E.WorldAsync(fx, "r8-f1708");
        var p = await G7.PeopleAsync(fx, w);
        await G7.ClosedCaAsync(fx, w, p.Lena, p.Rita, "CA-12");
        await StarterAsync(w.Org, Now);
        var tasks = await OpenFoodTasksAsync(fx, w);
        Assert.NotEmpty(tasks);

        // control: a Food template's open task blocks
        var body = await R9Calc.RefusedAsync(await OffAsync(w.Priya, w, w.Plant1), 409, SwitchBlocked, null, "control: an open Food review task blocks");
        Assert.Contains(OpenReviewTask, BlockKinds(body));

        // the same tasks under a core template (pack_code null; synthetic setup of another pack's template): the switch-off is not blocked by them
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.review_task_template SET pack_code = NULL
            WHERE org_id = @o AND id IN (SELECT template_id FROM app.review_task WHERE org_id = @o AND id = ANY(@ids))
            """, ("o", w.Org), ("ids", tasks.ToArray()));
        Assert.Empty(await OpenFoodTasksAsync(fx, w));
        // the task's own Food deadline clock is a separate blocker (open_regulated_clock, not F1708's scope), so the switch-off may still be
        // refused for it; what F1708 pins is that the open review task is no longer listed (the query scopes by the template's pack_code)
        var after = await OffAsync(w.Priya, w, w.Plant1);
        var text = await after.Content.ReadAsStringAsync();
        Assert.True(after.IsSuccessStatusCode || (int)after.StatusCode == 409, $"switch Food off: {(int)after.StatusCode} {text}");
        if (!after.IsSuccessStatusCode)
        {
            Assert.DoesNotContain(OpenReviewTask, BlockKinds(text));
        }

        Assert.Equal((long)tasks.Count, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.review_task WHERE id = ANY(@ids) AND state = 'open'", ("ids", tasks.ToArray())));
    }

    [Fact] // F1713 (found by the R8 regression, HCF-10-AC2): a Food review task (template opted in, blocks_switch_off true) still blocks the Food switch-off as open_review_task and the sentence names it; an open Healthcare review task (its templates do not opt in) never blocks switching Healthcare off
    public async Task F1713_GivenOptInReviewTemplates_WhenSwitchedOff_ThenOnlyOptedInPackBlocked()
    {
        // Food: the opted-in template's open task blocks, and the refusal sentence names it
        var w = await E.WorldAsync(fx, "r8-f1713");
        var p = await G7.PeopleAsync(fx, w);
        await G7.ClosedCaAsync(fx, w, p.Lena, p.Rita, "CA-12");
        await StarterAsync(w.Org, Now);
        Assert.NotEmpty(await OpenFoodTasksAsync(fx, w));
        var body = await R9Calc.RefusedAsync(await OffAsync(w.Priya, w, w.Plant1), 409, SwitchBlocked, null, "switch Food off with an open Food review task");
        Assert.Contains(OpenReviewTask, BlockKinds(body));
        Assert.Contains("open review task", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Food: .", body, StringComparison.Ordinal);

        // Healthcare: an open review task of a Healthcare template (not opted in) never blocks the Healthcare switch-off, and stays open
        var h = await Run13b.HR1.WorldAsync(fx, "r8-f1713h");
        var doc = await Run13b.HR1.DocumentAsync(fx, h, "CMS waiver letter");
        _ = await Run13b.HR1.RecordAsync(h.Ines, Run13b.HR1.Body(Run13b.HR1.RecordType(h, Run13b.HR1.Waiver), h.Plant1, "CMS waiver east wing",
            Run13b.HR1.WaiverFields(h.Plant1, doc, Run13b.HR1.Dy(12, 1))), "the waiver");
        const string openHcTasks = "SELECT count(*) FROM app.review_task k JOIN app.review_task_template t ON t.id = k.template_id WHERE k.state = 'open' AND t.pack_code = @p";
        var open = await fx.CountAsync(h.Org, openHcTasks, ("p", h.Code));
        Assert.True(open > 0, "control: the waiver opened a Healthcare review task");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(h.Ines, h.PackId, "off", h.Plant1, "Wing closed for refit"), "switch Healthcare off with its review task open");
        Assert.Equal(open, await fx.CountAsync(h.Org, openHcTasks, ("p", h.Code)));
    }

    [Fact] // FDA-57-AC5: an open corrective action at Plant 2 only does not block Plant 1 (site scope); Plant 2 is 409 with the item; Nadia (Bravo) switching Food off at Alpha's Plant 1 gets the unknown-site 404 body and Alpha is unchanged
    public async Task FDA57_AC5_GivenItemAtPlant2AndBravo_WhenSwitchedOff_ThenSiteScopedAndNotFound()
    {
        var (w, _, ca) = await OpenCaAsync("r8-57a5", alsoPlant2: true, atPlant2: true);
        var b = await E.BravoAsync(fx, "r8-57a5");
        await E.SameNotFoundAsync(() => OffAsync(b.Priya, b, Guid.CreateVersion7()), () => OffAsync(b.Priya, b, w.Plant1), "Nadia switches Food off at Alpha's Plant 1");
        await R9Calc.OkAsync(await OffAsync(w.Priya, w, w.Plant1), "Plant 1 switches off (the Plant 2 item does not block it)");
        var body = await R9Calc.RefusedAsync(await OffAsync(w.Priya, w, w.Plant2), 409, SwitchBlocked, null, "control: Plant 2 is blocked by its item");
        Assert.Contains(ca.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }
}
