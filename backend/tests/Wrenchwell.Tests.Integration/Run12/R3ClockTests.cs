using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-25 the annual clock per procedure (Functional Spec Safety R3 3.1, 4; Addendum S11, S40; forks F509, F504).
/// Contract: R12InspSupport.cs I1, I2, I4, I9. Dates moved one year (I1). Red today: no allow-list code for the revision approval, no pack
/// review task templates or clock template (no handler), no successor, no inspection record type.
/// </summary>
public sealed class R3ClockTests(TestDatabase fx)
{
    [Fact] // SAF-25-AC1 (I1: 2026-03-02 -> 2027-03-02): the first approval starts ONE regulated inspection task due approval + 12 months, records.inspectionclock.started; revision 2 adds none
    public async Task SAF25_AC1_GivenFirstApproval_WhenStarterRuns_ThenOneRegulatedTaskDuePlus12Months()
    {
        var w = await WorldAsync(fx, "c-ac1", Chi(2027, 3, 2, 10, 15));
        var t = await OneTaskAsync(fx, w.Org, w.Headers);
        Assert.Equal("2028-03-02", t[2]);
        Assert.Equal("true", t[5]);
        var task = Guid.Parse(t[0]);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ClockStarted, task));
        var view = await TaskViewAsync(w.Priti.Client, task);
        Assert.Equal(FirstTemplate, R9Calc.S(view, "templateCode"));
        Assert.Equal("2028-03-02", R9Calc.S(view, "dueLocalDate"));

        Now = Chi(2027, 8, 19, 9);
        var (no, _) = await R12Proc.DraftAsync(w.L, w.Doc, "Revision 2: guard on the platen (QA)");
        Now = Chi(2027, 8, 20, 9);
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, w.L.Dana.Client, w.Doc, no), "Dana approves revision 2");
        await StarterAsync(w.Org, Now);
        var headers = w.Headers.Append(await R12Proc.HeaderAsync(w.L.Marcus.Client, w.Doc, no)).ToArray();
        Assert.Single(await TasksAsync(fx, w.Org, headers));
        Assert.Equal(1L, await AuditCountAsync(fx, w.Org, ClockStarted));
    }

    [Fact] // SAF-25-AC2 / S40 (I1: inspection 2027-03-31 -> successor due 2028-03-31): not overdue at 2028-03-31 23:59 CDT, overdue at 2028-04-01 00:00 CDT; the breach is recorded once; the coordinator is told
    public async Task SAF25_AC2_GivenSuccessorDue_WhenAnniversaryPasses_ThenOverdueOnceAndNotified()
    {
        var w = await WorldAsync(fx, "c-ac2");
        var rec = await CertifiedAsync(fx, w, Chi(2027, 3, 31, 10));
        Assert.Single(await TasksAsync(fx, w.Org, w.Headers), r => r.Split('|')[1] == "done");
        var s = await OneTaskAsync(fx, w.Org, w.Headers);
        Assert.Equal("2028-03-31", s[2]);
        var task = Guid.Parse(s[0]);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ClockRenewed, task));
        Assert.True(rec != Guid.Empty);

        await DailyBreachAsync(w.Org, new DateTimeOffset(2028, 4, 1, 4, 59, 0, TimeSpan.Zero));
        Assert.Equal("false", R9Calc.S(await TaskViewAsync(w.Priti.Client, task), "late"));
        await DailyBreachAsync(w.Org, new DateTimeOffset(2028, 4, 1, 5, 0, 0, TimeSpan.Zero));
        await DailyBreachAsync(w.Org, new DateTimeOffset(2028, 4, 1, 6, 0, 0, TimeSpan.Zero));
        var view = await TaskViewAsync(w.Priti.Client, task);
        Assert.Equal("true", R9Calc.S(view, "late"));
        var clock = R9Calc.G(view, "clockId")!.Value;
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, Breached, clock));
        await JobAsync("ReminderJobs", w.Org, new DateTimeOffset(2028, 4, 1, 13, 0, 0, TimeSpan.Zero));
        if (JobType("InspectionEarlyWarningJob") is not null) await JobAsync("InspectionEarlyWarningJob", w.Org, new DateTimeOffset(2028, 4, 1, 13, 0, 0, TimeSpan.Zero));
        Assert.True(await NoticesAsync(fx, w.Org, "inspection_overdue", w.Priti.Id) >= 1, "the overdue notice reaches the Safety Coordinator");
    }

    [Fact] // SAF-25-AC3: the maximum cannot move: not a board item (404), an extension is refused (extension_max_count 0); the due date is unchanged
    public async Task SAF25_AC3_GivenOpenTask_WhenBoardMoveOrExtension_ThenRefusedAndDueUnchanged()
    {
        var w = await WorldAsync(fx, "c-ac3");
        var task = Guid.Parse((await OneTaskAsync(fx, w.Org, w.Headers))[0]);
        var move = await w.X.AdminA.PostAsync($"{R2Pack.V1}/scheduling/work-orders/{task}/schedule", new { scheduledStart = "2028-05-10T13:00:00Z", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, move.StatusCode);
        var ext = await R9Calc.OpPostAsync(w.Priti.Client, $"{ReviewTasks}/{task}/extensions",
            new Dictionary<string, object?> { ["newDueLocalDate"] = "2028-02-04", ["reason"] = "Inspector on leave until February (QA)" });
        await R9Calc.RefusedAsync(ext, 422, null, "allows no extensions", "extension of a regulated inspection clock");
        Assert.Equal("2028-01-05", (await OneTaskAsync(fx, w.Org, w.Headers))[2]);
    }

    [Fact] // SAF-25-AC3: a pack content load with a regulated clock template without a hard maximum is refused (clock_template_invalid, the entry text) and registers nothing; control: with the maximum it loads
    public async Task SAF25_AC3_GivenRegulatedClockWithoutMaximum_WhenLoaded_ThenRefusedNothingRegistered()
    {
        var pack = R12Pack.NewCode();
        var o = await R12Pack.LoadAsync("r3_clock_no_max.pack.json", pack);
        var text = R12Pack.Show(o);
        Assert.True(o.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Refused, "refused: " + text);
        Assert.Contains("A regulated clock needs a hard maximum, a citation and an effective date.", text, StringComparison.Ordinal);
        Assert.True(o.Code == "clock_template_invalid" || text.Contains("clock_template_invalid", StringComparison.Ordinal), "code clock_template_invalid: " + text);
        Assert.Equal(0L, await R12Pack.ContentVersionsAsync(fx, pack));

        var ok = R12Pack.NewCode();
        await R12Pack.LoadedAsync("r3_clock_ok.pack.json", ok);
    }

    [Fact] // SAF-25-AC4: GET /reviews/tasks/{id} as Bravo's administrator and as an Alpha user outside Plant 1 answers 404 with the unknown-id body; NC1 the coordinator at Plant 1 reads it
    public async Task SAF25_AC4_GivenOtherOrgOrSite_WhenTaskRead_Then404SameBody()
    {
        var w = await WorldAsync(fx, "c-ac4");
        var task = Guid.Parse((await OneTaskAsync(fx, w.Org, w.Headers))[0]);
        var bravo = await R12Pack.OrgAsync(fx, "c-ac4-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
            Assert.Equal(await UnknownBodyAsync(c, id => $"{ReviewTasks}/{id}"), await R12Rec.NotFoundAsync(await c.GetAsync($"{ReviewTasks}/{task}"), "someone else's task"));
        await TaskViewAsync(w.Priti.Client, task);
    }

    [Fact] // SAF-25-AC5: the approval event delivered twice (two concurrent starters, then a replay after a cursor reset) makes one task and one started row
    public async Task SAF25_AC5_GivenDuplicateDelivery_WhenStarterRunsTwice_ThenOneTask()
    {
        var l = await R12Proc.LibAsync(fx, "i-c-ac5", Jan5);
        var (doc, headers) = await R12Proc.ApprovedAsync(fx, l, "ECP-014", Jan5);
        await StarterAsync(l.X.Org, Now, times: 2);
        await ResetCursorAsync(fx, l.X.Org);
        await StarterAsync(l.X.Org, Now);
        Assert.Single(await TasksAsync(fx, l.X.Org, headers));
        Assert.Equal(1L, await AuditCountAsync(fx, l.X.Org, ClockStarted));
        Assert.True(doc != Guid.Empty);
    }

    [Fact] // SAF-25-AC5: when records.inspectionclock.started cannot be written the task is not created (same transaction)
    public async Task SAF25_AC5_GivenAuditFailure_WhenStarterRuns_ThenNoTask()
    {
        var l = await R12Proc.LibAsync(fx, "i-c-ac5f", Jan5);
        var (_, headers) = await R12Proc.ApprovedAsync(fx, l, "ECP-014", Jan5);
        await R9Calc.WithAuditRefusedAsync(fx, l.X.Org, ClockStarted, async () =>
        {
            await StarterAsync(l.X.Org, Now);
            return 0;
        });
        Assert.Empty(await TasksAsync(fx, l.X.Org, headers));
        Assert.Equal(0L, await AuditCountAsync(fx, l.X.Org, ClockStarted));
        // the control: once the audit can be written the event is still there to create the task (not consumed by the failed attempt)
        await ResetCursorAsync(fx, l.X.Org);
        await StarterAsync(l.X.Org, Now);
        Assert.Single(await TasksAsync(fx, l.X.Org, headers));
    }
}
