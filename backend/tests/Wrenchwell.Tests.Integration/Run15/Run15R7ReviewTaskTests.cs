using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-36 (records review task: created by the event creator for a corrective action, a correction or an approved calibration
/// record, due 7 WORKING days at the site calendar from the record's occurred-at (start day not counted, end day included; DATA labelled
/// unverified, PD27), in the role queue unassigned; completed ONLY by a signed fda_record_review record (the generic complete refused 409
/// review_completed_by_record); a finding offers a draft and creates nothing; a reviewer without the qualification is warned and not blocked (D6);
/// replay and isolation). Red first. Contract: R15g G1, G2, G6. Fixed dates through the site calendar only (Plant 1 works Monday to Saturday,
/// 2027-07-05 closed). Synthetic data only.
/// </summary>
public sealed class Run15R7ReviewTaskTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Monday = E.At(6, 28, 8);

    private async Task<(E.W W, People P)> CalendarWorldAsync(string key)
    {
        var w = await E.WorldAsync(fx, key, E.At(6, 28, 9));
        await R5Ins.PatternAsync(w.Priya, w.Plant1, [1, 2, 3, 4, 5, 6]);
        await R5Ins.ClosedDayAsync(w.Priya, w.Plant1, new DateOnly(2027, 7, 5));
        return (w, await PeopleAsync(fx, w));
    }

    /// <summary>A corrective action found Monday 2027-06-28 08:00 and the event creator run; the one review task on it.</summary>
    private async Task<(Guid Record, Guid Task)> RecordWithTaskAsync(E.W w, People p, string title = "CA-0201")
    {
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, title, CaFields(Monday)), "Lena's corrective action");
        await StarterTwiceAsync(w.Org, Now);
        return (id, await TaskAsync(fx, w.Org, id, E.C(w, ReviewCa)));
    }

    [Fact] // FDA-36-AC1: one open food.review_corrective_action task on the record in the role queue, unassigned, due Wednesday 2027-07-07 (7 working days, Sunday and the closed Monday skipped); a justified extension of 10+ characters is stored on the extension row
    public async Task FDA36_AC1_GivenMondayToSaturdaySite_WhenEventCreatorRuns_ThenDueSevenWorkingDaysLater()
    {
        var (w, p) = await CalendarWorldAsync("36a1");
        var (_, task) = await RecordWithTaskAsync(w, p);
        var view = await R9Calc.OkAsync(await GetTaskAsync(p.Rita.Client, task), "Rita reads the task");
        Assert.Equal("open", R9Calc.S(view, "state"));
        Assert.Null(R9Calc.G(view, "assigneeUserId"));
        Assert.Null(R9Calc.G(view, "claimedBy"));
        Assert.Equal("2027-07-07", R9Calc.S(view, "dueLocalDate"));
        Assert.Equal(E.C(w, ReviewerTemplate), R9Calc.S(view, "assigneeRoleTemplate"));

        var ext = await R9Calc.OpPostAsync(w.Priya, $"{ReviewTasksApi}/{task}/extensions", new Dictionary<string, object?> { ["newDueLocalDate"] = "2027-07-09", ["reason"] = "Reviewer on leave this week" });
        var extText = await ext.Content.ReadAsStringAsync();
        Assert.True(E.Is2xx(ext), $"a justified extension is accepted: {(int)ext.StatusCode} {extText}");
        Assert.Contains("Reviewer on leave this week", extText, StringComparison.Ordinal);
    }

    [Fact] // FDA-36-AC2: the generic complete is 409 review_completed_by_record and the task stays open; the review record (POST /food/review-tasks/{id}/record) signed slot 1 with result reviewed completes the task ONCE with outcome "reviewed", food.review.completed audited
    public async Task FDA36_AC2_GivenOpenTask_WhenGenericCompleteThenSignedReview_ThenOnlyTheRecordCompletes()
    {
        var (w, p) = await CalendarWorldAsync("36a2");
        var (record, task) = await RecordWithTaskAsync(w, p);
        await R9Calc.RefusedAsync(await GenericCompleteAsync(p.Rita.Client, task), 409, CompletedByRecord, "This review is completed by its signed review record, not by hand.", "the generic complete");
        Assert.Equal("open", R9Calc.S(await TaskRowAsync(fx, w.Org, task), "state"));

        var review = R9Calc.Id(await R12Rec.CreatedAsync(await ReviewRecordAsync(p.Rita.Client, task), "Rita opens the review record"));
        Assert.Equal(review, Assert.Single(await BySourceRefAsync(fx, w.Org, "review_task:" + task)));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, review, "pack_record", record));
        await R9Calc.OkAsync(await PatchFreshAsync(p.Rita.Client, review, new Dictionary<string, object?> { ["result"] = "reviewed" }), "result reviewed");
        await R9Calc.OkAsync(await SignAsync(fx, p.Rita, review, 1), "Rita signs the review");
        var row = await TaskRowAsync(fx, w.Org, task);
        Assert.Equal("done", R9Calc.S(row, "state"));
        Assert.Equal("reviewed", R9Calc.S(row, "outcome"));
        Assert.Equal(p.Rita.Id, R9Calc.G(row, "completed_by"));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, ReviewCompleted));
        Assert.Equal("reviewed", await StatusOfAsync(fx, w.Org, review));
    }

    [Fact] // FDA-36-AC2 (negative): an empty finding text with result finding is 422 finding_text_required; reviewed_by set to another person is 422; the review signed by a person without the qualified-individual qualification answers with the warning and is not blocked (D6)
    public async Task FDA36_AC2_GivenFindingAndQualification_WhenSigned_ThenTextRequiredAndWarnedNotBlocked()
    {
        var (w, p) = await CalendarWorldAsync("36a2q");
        var (_, task) = await RecordWithTaskAsync(w, p);
        var review = R9Calc.Id(await R12Rec.CreatedAsync(await ReviewRecordAsync(p.Rita.Client, task), "review record"));
        await R9Calc.RefusedAsync(await PatchFreshAsync(p.Rita.Client, review, new Dictionary<string, object?> { ["result"] = "finding", ["finding_text"] = "" }), 422, "finding_text_required", null,
            "a finding without text");
        await R9Calc.RefusedAsync(await PatchFreshAsync(p.Rita.Client, review, new Dictionary<string, object?> { ["reviewed_by"] = p.Lena.Id.ToString() }), 422, null, null, "reviewed_by another person");
        await R9Calc.OkAsync(await PatchFreshAsync(p.Rita.Client, review, new Dictionary<string, object?> { ["result"] = "finding", ["finding_text"] = "Decision field names the wrong lot" }),
            "a finding with text");
        var signed = await SignAsync(fx, p.Rita, review, 1);
        var text = await signed.Content.ReadAsStringAsync();
        Assert.True(signed.IsSuccessStatusCode, $"D6: the unqualified reviewer is not blocked: {(int)signed.StatusCode} {text}");
        Assert.Contains("warning", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("finding recorded", R9Calc.S(await TaskRowAsync(fx, w.Org, task), "outcome"));
    }

    [Theory] // FDA-36-AC2 (negative): an AI, rule, import, sync, API key or job caller of the review-record route and of the generic complete is refused with one audit row; the task stays open
    [MemberData(nameof(NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA36_AC2_GivenNonPersonActor_WhenRecordingOrCompleting_ThenRefused(string key)
    {
        var (kind, source, dbKind) = NonPerson(key);
        var (w, p) = await CalendarWorldAsync("36n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        var (_, task) = await RecordWithTaskAsync(w, p);
        var type = R3Sig.TypeNamed("FoodReviewService")
                   ?? AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
                       .SelectMany(a => { try { return a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); } })
                       .FirstOrDefault(t => t.IsClass && t.Name.Contains("Review", StringComparison.Ordinal) && t.GetMethod("RecordReviewAsync") is not null);
        Assert.True(type is not null, "G6: the food review-record service exists (a class named *Review* with RecordReviewAsync(Guid taskId, ...))");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R15d.ActAsync(w.Org, kind, ActorOf(kind, p.Rita.Id), source, type!.Name, "RecordReviewAsync", new { }, [task]);
        Assert.True(ex is CodedException { Status: 403 }, $"{key} record: {R12Rec.Show(ex)}");
        var rows = await R12Rec.AuditSinceAsync(fx, w.Org, seq);
        Assert.True(rows.Count(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)) == 1, $"{key}: one refusal row: {string.Join(" || ", rows)}");
        var ex2 = await R15d.ActAsync(w.Org, kind, ActorOf(kind, p.Rita.Id), source, "ReviewTaskService", "CompleteAsync", new { outcome = "machine" }, [task]);
        Assert.True(ex2 is CodedException { Status: 403 or 409 } or ForbiddenException, $"{key} complete refused: {R12Rec.Show(ex2)}");
        Assert.Equal("open", R9Calc.S(await TaskRowAsync(fx, w.Org, task), "state"));
        Assert.Empty(await BySourceRefAsync(fx, w.Org, "review_task:" + task));
        _ = dbKind;
    }

    [Fact] // FDA-36-AC3: an approved calibration record creates ONE food.review_calibration task (calibration_record subject); Rita's review-record call five times (two at once) gives ONE record (source_ref review_task:<id>); a signed finding offers a correction or corrective action and creates nothing; Nadia gets the unknown-id 404 for the task and the calibration record
    public async Task FDA36_AC3_GivenApprovedCalibration_WhenReviewedWithFinding_ThenOneTaskOneRecordOfferOnlyAndIsolated()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-36a3");
        var p = await PeopleAsync(fx, w);
        var th = await F6.InstrumentAsync(fx, w, "TH-36");
        var cal = await F6.RecordOkAsync(w.Priya, F6.PassBody(th.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal), "Lena (Dana) approves");
        await StarterTwiceAsync(w.Org, Now);
        var task = await TaskAsync(fx, w.Org, cal, E.C(w, ReviewCalibration));
        Assert.Equal("calibration_record", R9Calc.S(await TaskRowAsync(fx, w.Org, task), "subject_kind"));

        var raced = await Task.WhenAll(ReviewRecordAsync(p.Rita.Client, task), ReviewRecordAsync(p.Rita.Client.Clone(Host(fx)), task));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced record call answers 2xx or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(E.Is2xx(await ReviewRecordAsync(p.Rita.Client, task)), "a replay answers the same record");
        var review = Assert.Single(await BySourceRefAsync(fx, w.Org, "review_task:" + task));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, review, "calibration_record", cal));

        await R9Calc.OkAsync(await PatchFreshAsync(p.Rita.Client, review, new Dictionary<string, object?> { ["result"] = "finding", ["finding_text"] = "Reference standard certificate not attached" }),
            "a finding");
        await R9Calc.OkAsync(await SignAsync(fx, p.Rita, review, 1), "Rita signs the finding");
        Assert.Equal(0L, await RecordsOfAsync(fx, w, CaType) + await RecordsOfAsync(fx, w, CorrectionType));
        var view = (await R2Pack.GetAsync(p.Rita.Client, review)).ToJsonString();
        Assert.Contains(E.C(w, CaType), view, StringComparison.Ordinal);
        Assert.Contains(E.C(w, CorrectionType), view, StringComparison.Ordinal);
        await StarterTwiceAsync(w.Org, Now);
        Assert.Single(await TasksAsync(fx, w.Org, cal, E.C(w, ReviewCalibration)));

        var b = await E.BravoAsync(fx, "36a3");
        await E.SameNotFoundAsync(() => GetTaskAsync(b.Priya, Guid.CreateVersion7()), () => GetTaskAsync(b.Priya, task), "Nadia opens the task");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{Calibration}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{Calibration}/{cal}"), "Nadia opens the calibration record");
        await E.SameNotFoundAsync(() => ReviewRecordAsync(b.Priya, Guid.CreateVersion7()), () => ReviewRecordAsync(b.Priya, task), "Nadia records a review");
        Assert.Single(await BySourceRefAsync(fx, w.Org, "review_task:" + task));
    }

    [Fact] // FDA-36 spec 4.6 (holder check): Tom (no food_record_reviewer role) calling the review-record route answers the unknown-id 404 and creates nothing; control: Rita 201
    public async Task FDA36_Holder_GivenNonHolder_WhenRecording_ThenNotFound()
    {
        var (w, p) = await CalendarWorldAsync("36h");
        var (_, task) = await RecordWithTaskAsync(w, p);
        await E.SameNotFoundAsync(() => ReviewRecordAsync(p.Tom.Client, Guid.CreateVersion7()), () => ReviewRecordAsync(p.Tom.Client, task), "Tom records a review");
        Assert.Empty(await BySourceRefAsync(fx, w.Org, "review_task:" + task));
        await R12Rec.CreatedAsync(await ReviewRecordAsync(p.Rita.Client, task), "control: Rita opens the review record");
    }
}
