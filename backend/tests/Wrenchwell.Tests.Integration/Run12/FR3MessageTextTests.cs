using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using P = Wrenchwell.Tests.Integration.Run12.R12Proc;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 final-head fix round, item FR-3 (QA, red first; head 1bf9ec85): work\fixitems_final.txt item 3 (LOW, two message texts). QA contract
/// (each lives here once; the Developer honours it or raises it):
/// FR3a. (red) PermitService.EnsureAnchorWindowAsync (PermitService.cs:1008): work_ended_at 3 minutes before the stored issue answers 422
///       work_ended_at_invalid whose message states the 2-minute allowance before the issue ("2 minutes"), and no longer says it "cannot be
///       before the permit was issued" (F1114 accepts up to 2 minutes before). Today: "... must be between the permit's issue and now; it cannot
///       be before the permit was issued or in the future."
/// FR3b. (guard, sibling) work_ended_at 90 minutes after the database now is still 422 work_ended_at_invalid with nothing written (the message
///       wording of the future side is the Developer's; only the code is pinned).
/// FR3c. (red) ProcedureRetrainingService.CompleteAsync (ProcedureTraining.cs:125): completing Ana's revision 3 task with revisionNo 2 answers
///       422 training_revision_mismatch whose message names BOTH the task's revision ("revision 3") and the supplied one ("revision 2").
///       Today: "This task is about revision 3; the training is recorded on revision 3." (the supplied revision never named).
/// FR3d. (guard, sibling) the same completion without revisionNo (or with 3) still answers 200 (the mismatch check unchanged otherwise).
/// Cross-organization: n/a (message texts on paths whose cross-org answers are pinned in CSEPermitTests C3h and R1RetrainingTests AC5).
/// Worlds: CSEPermitTests HotAsync (R12Prc.NowWorldAsync, IClock = the database clock + 30 minutes, N1) and the R1RetrainingTests set-up
/// (fixed 2027 dates, Chicago). Synthetic data only.
/// </summary>
public sealed class FR3MessageTextTests(TestDatabase fx)
{
    private const string WorkEndedInvalid = "work_ended_at_invalid";

    // ------------------------------------------------------------------------------------------- permits (FR3a, FR3b)

    /// <summary>A current covered hot work permit on P-101 (flagged covered), issued at the database now; its stored issued_at.</summary>
    private async Task<(World W, Guid Permit, DateTimeOffset Issued)> IssuedNowAsync(string key, string number)
    {
        var w = await R12Prc.NowWorldAsync(fx, "fr3-" + key);
        var covered = await PublishedAsync(fx, w, HotCovered);
        await PublishedAsync(fx, w, HotInternal);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA FR3)"), "flag P-101 covered");
        var p = await CurrentHotAsync(fx, w, covered, pump, number);
        await DbTimesAsync(fx, w.X.Org, p, 0, 360);
        var issued = await fx.AsAppAsync(w.X.Org, async c => new DateTimeOffset(DateTime.SpecifyKind(
            await Sql.ScalarAsync<DateTime>(c, "SELECT issued_at FROM app.work_order_permit WHERE id = @p", ("p", p)), DateTimeKind.Utc)));
        return (w, p, issued);
    }

    [Fact] // FR3a (red): work_ended_at 3 minutes before the stored issue -> 422 work_ended_at_invalid naming the 2-minute allowance before the issue (today "cannot be before the permit was issued")
    public async Task FR3_GivenAnchorBeyondToleranceBeforeIssue_WhenEntered_ThenMessageStatesTwoMinuteAllowance()
    {
        var (w, p, issued) = await IssuedNowAsync("a", "P-3101");
        var body = await R9Calc.RefusedAsync(await WorkEndedAsync(w.Ivan.Client, p, issued.AddMinutes(-3)), 422, WorkEndedInvalid, null, "work ended 3 minutes before the issue");
        Assert.True(body.Contains("2 minutes", StringComparison.Ordinal), $"FR3a: the message states the 2-minute allowance before the issue: {body}");
        Assert.False(body.Contains("cannot be before the permit was issued", StringComparison.Ordinal),
            $"FR3a: the message no longer says the end cannot be before the issue (up to 2 minutes before is accepted, F1114): {body}");
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p, "work_ended_at"));
    }

    [Fact] // FR3b (guard, sibling): work_ended_at 90 minutes after the database now -> still 422 work_ended_at_invalid; no entry, no clock
    public async Task FR3_Sibling_GivenAnchorInFuture_WhenEntered_ThenStill422()
    {
        var (w, p, _) = await IssuedNowAsync("b", "P-3102");
        await R9Calc.RefusedAsync(await WorkEndedAsync(w.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(90)), 422, WorkEndedInvalid, null, "work ended 90 minutes in the future");
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p, "work_ended_at"));
        Assert.Empty(await ClocksAsync(fx, w.X.Org, p));
    }

    // ------------------------------------------------------------------------------------------- retraining (FR3c, FR3d)

    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    /// <summary>The R1RetrainingTests world with revision 3 approved by Dana on 2027-04-12: Eva (qualifications.create at Plant 1) and Ana's open task; Now 2027-04-20.</summary>
    private async Task<(R2Pack.Person Eva, Guid AnaTask)> AnaTaskAsync(string key)
    {
        var l = await P.LibAsync(fx, "fr3" + key, Feb15);
        var (doc, _) = await P.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, P.Mar1);
        var ana = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Ana", l.X.South);
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "qualifications.create", "pack_records.view", "pack_records.create", "documents.view");
        await P.ScopedAsync(fx, l, ana.Id, doc, 2, "authorized");
        Now = P.Apr10;
        await P.DraftAsync(l, doc, "Added IP-3 air drop");
        Now = P.Apr12;
        await R9Calc.OkAsync(await P.ApproveAsync(fx, l.Dana.Client, doc, 3), "Dana approves revision 3");
        var task = R9Calc.Id((await P.TasksApiAsync(eva.Client, doc)).Single(x => R9Calc.G(x, "userId") == ana.Id));
        Now = P.Apr20;
        return (eva, task);
    }

    [Fact] // FR3c (red): Ana's revision 3 task completed with revisionNo 2 -> 422 training_revision_mismatch naming revision 3 (the task's) and revision 2 (the supplied one) (today revision 3 twice)
    public async Task FR3_GivenMismatchedRevision_WhenCompleted_ThenMessageNamesSuppliedRevision()
    {
        var (eva, task) = await AnaTaskAsync("c");
        var body = await R9Calc.RefusedAsync(await P.CompleteTaskAsync(eva.Client, task, eva.Id, "2027-04-20", revision: 2), 422, P.TrainingMismatch, null, "Ana's task completed for revision 2");
        Assert.True(body.Contains("revision 3", StringComparison.Ordinal), $"FR3c: the message names the task's revision 3: {body}");
        Assert.True(body.Contains("revision 2", StringComparison.Ordinal), $"FR3c: the message names the supplied revision 2: {body}");
    }

    [Fact] // FR3d (guard, sibling): the same task completed with revisionNo 3 -> 200 (the training record written)
    public async Task FR3_Sibling_GivenMatchingRevision_WhenCompleted_Then200()
    {
        var (eva, task) = await AnaTaskAsync("d");
        await R9Calc.OkAsync(await P.CompleteTaskAsync(eva.Client, task, eva.Id, "2027-04-20", revision: 3), "Ana's task completed for revision 3");
    }
}
