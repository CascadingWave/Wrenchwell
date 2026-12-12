using System.Net;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster G item 3 (QA25, red first; head 9ffcec86): work\fixitems_r5.txt item 3 (LOW Confirmed). A removal by another person
/// (SAF-40) rolls back entirely when the follow-up review template lockout_removed_by_other_review is missing, retired or lacks the pack_record
/// subject kind (IReviewTaskEngine.CreateRoleTaskAsync throws 409 / 422 after the exception entry and the device move). QA contract (each lives
/// here once; the Developer honours it or raises it):
/// G3a. Such a template is treated like a missing notification type: the removal still succeeds (200), the device is removed_by_other, the
///      removal_exception entry holds the facts, the notices go out, the device's status change is audited once - and NO review task is created
///      (no reviews.task.created naming the record). The three set-ups (set-up SQL, disclosed): the template retired (status retired, retired_at,
///      retired_by, retire_reason), its subject_kinds without pack_record, its code renamed (missing).
/// G3b. One trace of the skipped follow-up: exactly one log entry at Warning or above that names the template code
///      (lockout_removed_by_other_review) and carries no record content (not the contact efforts text). Read through a job-side provider with
///      captured logging (R12Rfgh.Services) calling LockoutRecordService.RemoveDeviceByOtherAsync as Dev (a person, source ui).
/// G3c. Siblings (guards, existing): with the template set up the task is created (R5RemovalByOtherTests SAF40_AC1); when the task's own
///      audit row cannot be written the whole removal rolls back (SAF40_AC5) - the skip covers only the template set-up, not a failing write.
///      Re-run as part of this cluster's guards. Plus here: the template retired in ANOTHER organization changes nothing for Alpha (task created).
/// G3d. Cross-organization: with Alpha's template retired, Bravo's administrator removing Alpha's device answers the unknown-id 404 and nothing
///      is written in Alpha (device applied, no exception entry, no audit row).
/// Synthetic data only; R12Lock world (exception defined on the header by Dev); fixed dates (2027-03-08 Chicago).
/// </summary>
public sealed class RFG3MissingReviewTemplateTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Rec, Guid L118);

    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key, exceptionDefined: true);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118");
        Now = Mar8(16, 40);
        return new Job(w, rec, l118);
    }

    public static TheoryData<string> Breaks() => new() { "retired", "no_subject_kind", "missing" };

    /// <summary>Set-up SQL (disclosed, never asserted): the organization's review template made retired, without pack_record, or renamed away.</summary>
    private async Task BreakAsync(Guid org, string how)
    {
        var sql = how switch
        {
            "retired" => "UPDATE app.review_task_template SET status = 'retired', retired_at = now(), retired_by = created_by, retire_reason = 'QA retired (set-up)' WHERE org_id = @o AND code = @c",
            "no_subject_kind" => "UPDATE app.review_task_template SET subject_kinds = array_remove(subject_kinds, 'pack_record') WHERE org_id = @o AND code = @c",
            _ => "UPDATE app.review_task_template SET code = code || '_qa_gone' WHERE org_id = @o AND code = @c",
        };
        Assert.True(await fx.SuperExecWithoutTriggersAsync(sql, ("o", org), ("c", RemovedByOtherReview)) == 1, $"set-up: the review template {how}");
    }

    private Task<long> TasksOnAsync(Guid org, Guid rec) => fx.CountAsync(org, "SELECT count(*) FROM app.review_task WHERE subject_kind = 'pack_record' AND subject_id = @r", ("r", rec));

    /// <summary>G3a: the removal stored in full without its follow-up task.</summary>
    private async Task RemovedWithoutTaskAsync(Job j, string what)
    {
        var device = await RowAsync(fx, j.W.Org, j.Rec, j.L118);
        Assert.True(device.Status == "removed_by_other" && device.StatusBy == j.W.Dev.Id, $"{what}: the device is removed_by_other by Dev: {device.Status} {device.StatusBy}");
        var exception = Assert.Single(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        Assert.Equal(j.L118, exception.Ref);
        Assert.Contains("Called mobile twice", exception.FieldsText, StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
        Assert.Equal([$"lockout_removed_by_other:{j.L118}"], await KeysAsync(fx, j.W.Org, RemovedByOtherType, j.W.Carla.Id));
        Assert.Equal(0L, await TasksOnAsync(j.W.Org, j.Rec));
        Assert.Equal(0L, await R12Insp.AuditNamingAsync(fx, j.W.Org, ReviewTaskCreated, j.Rec));
    }

    [Theory] // G3a (red): the review template retired / without pack_record / missing -> Dev's removal by another still succeeds (200), facts and notices stored, no review task (today 409 or 422 and everything rolled back)
    [MemberData(nameof(Breaks))]
    public async Task G3_GivenReviewTemplateNotUsable_WhenRemovedByOther_ThenRemovalStoredWithoutTask(string how)
    {
        var j = await JobAsync("rfg3" + how[..3]);
        await BreakAsync(j.W.Org, how);
        await R9Calc.OkAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), $"Dev removes L-118 with the template {how}");
        await RemovedWithoutTaskAsync(j, how);
    }

    [Fact] // G3b (red): the same removal through the service (template retired) logs exactly one Warning-or-above entry naming lockout_removed_by_other_review and no record content (today the call throws 409 and nothing is logged for the skip)
    public async Task G3_GivenRetiredTemplate_WhenRemovedByOtherThroughService_ThenOneWarningNamesTheTemplate()
    {
        var j = await JobAsync("rfg3log");
        await BreakAsync(j.W.Org, "retired");
        var mark = R12Rfgh.Logs.Count;
        var req = new RemoveLockoutDeviceByOther(new ApplierNotAtFacility("Plant manager L. Gray", Mar8(16, 20)),
            "Called mobile twice and left voicemail; spouse reached at 16:30, Ana is off site", "before_resuming", null);
        var ex = await R12Rfgh.AsAsync(j.W.Org, ActorKind.User, j.W.Dev.Id, "ui",
            sp => R12Rfgh.Service<LockoutRecordService>(sp).RemoveDeviceByOtherAsync(j.Rec, j.L118, req));
        Assert.True(ex is null, $"the removal through the service succeeds: {R12Rec.Show(ex)}");
        var warnings = R12Rfgh.Logs.Skip(mark).Where(l => l.Level >= LogLevel.Warning && l.Message.Contains(RemovedByOtherReview, StringComparison.Ordinal)).ToList();
        Assert.True(warnings.Count == 1, $"one warning naming the template, got {warnings.Count}: {string.Join(" || ", warnings.Select(w => w.Message))}");
        Assert.DoesNotContain("Called mobile twice", warnings[0].Message, StringComparison.Ordinal);
        await RemovedWithoutTaskAsync(j, "through the service");
    }

    [Fact] // G3c sibling (guard): Bravo's review template retired changes nothing for Alpha: Alpha's removal by another creates its open review task
    public async Task G3_Sibling_GivenOtherOrganizationTemplateRetired_WhenAlphaRemovesByOther_ThenTaskCreated()
    {
        var j = await JobAsync("rfg3s");
        var bravo = await BravoAsync(fx, "rfg3s");
        await R12Rec.ShippedOnAsync(fx, bravo);
        await BreakAsync(bravo.Org, "retired");
        await R9Calc.OkAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), "Dev removes L-118");
        Assert.StartsWith("open|", Assert.Single(await ReviewTasksAsync(fx, j.W.Org, j.Rec)), StringComparison.Ordinal);
    }

    [Fact] // G3d cross-org: Alpha's template retired; Bravo's administrator removing Alpha's L-118 -> the unknown-id 404; the device stays applied, no exception entry, no Alpha audit row
    public async Task G3_CrossOrg_GivenAlphaTemplateRetired_WhenBravoRemovesByOther_ThenNotFoundNothingWritten()
    {
        var j = await JobAsync("rfg3x");
        await BreakAsync(j.W.Org, "retired");
        var bravo = await BravoAsync(fx, "rfg3x");
        var seq = await R12Rec.SeqAsync(fx, j.W.Org);
        var res = await RemoveByOtherAsync(bravo.AdminA, j.Rec, j.L118, FactsBody(Mar8(16, 20)));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        Assert.Empty(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, j.W.Org, seq));
    }
}
