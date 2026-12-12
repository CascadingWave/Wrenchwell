using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12R6;
using static Wrenchwell.Tests.Integration.Run12.R6Ppe;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster J item 5 (QA29, red first; head 0f57d467): work\fixitems_r6a.txt item 5 (LOW Plausible, dormant).
/// (1) PackFollowUpReminders (PackFollowUps.cs:135) skips a follow-up task whose AssigneeRoleTemplate is null - a task made from a template that
///     names a role by id (AssigneeRoleId; ReviewTaskService.CreateFollowUpTaskAsync copies the role id and leaves the role template null).
/// (2) PackClockReviewTemplateProvisioner.ReviewAsync (PackClockReviewTemplates.cs:219) silently skips a pack review template whose code an
///     ORGANIZATION-created template already has (pack_code null), so the pack's follow-up then runs on the organization's template.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// J5a. With ppe_reassessment naming role R by id (assignee_role_id, no role template), the 30-day lead on 2027-12-28 claims a reminder
///      (app.reminder_log item_type pack_follow_up) for Rita (role R at Plant 1) and NOT for Omar (role R at Plant 2 only, another site).
/// J5b. (sibling, guard) the shipped role-template path: Dana (safety_coordinator at Plant 1) gets the reminder claim on 2027-12-28.
/// J5c. Cross-organization: the reminder job for Bravo claims nothing; Alpha's claims name Alpha's role holder only.
/// J5d. An organization template holding the pack template's code (pack_code null, assignee by role id) makes the safety_ppe switch-on at
///      Plant 1 FAIL LOUDLY: a non-2xx answer whose body names the code ppe_reassessment (assumption J5-1: the exact status/code is the
///      Developer's; the switch is not silently accepted). The organization template is not changed.
/// J5e. (sibling, guard) switching safety_ppe off and on again with the pack's OWN template (pack_code safety_ppe) is accepted and keeps one
///      ppe_reassessment template.
/// J5f. Cross-organization: Alpha's colliding organization template never blocks Bravo: Bravo's switch-on succeeds and Bravo gets its own
///      ppe_reassessment template with pack_code safety_ppe; Alpha's template unchanged.
/// Set-up (disclosed): the template's assignee and pack code are changed by set-up SQL (superuser, triggers off for that statement only) - the
/// state an organization edit or an organization-created template would leave; never asserted. Synthetic data only; PPE world of R6PpeTests.
/// </summary>
public sealed class RFJ5LeadReminderRoleTests(TestDatabase fx)
{
    private const string Ppe = "safety_ppe";

    private Task<long> ClaimsAsync(Guid org, Guid? recipient = null) =>
        recipient is { } r
            ? fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'pack_follow_up' AND recipient_user_id = @u", ("u", r))
            : fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'pack_follow_up'");

    /// <summary>ppe_reassessment of the organization assigned to role <paramref name="role"/> by id (no role template); optionally made organization-owned (pack_code null).</summary>
    private async Task AssignByRoleAsync(Guid org, Guid role, bool orgOwned)
    {
        var n = await fx.SuperExecWithoutTriggersAsync($"""
            UPDATE app.review_task_template SET assignee_role_id = @r, assignee_role_template = NULL{(orgOwned ? ", pack_code = NULL" : string.Empty)}
            WHERE org_id = @o AND code = @c
            """, ("r", role), ("o", org), ("c", ReassessTemplate));
        Assert.True(n == 1, $"set-up: one {ReassessTemplate} template changed, {n}");
    }

    private Task<List<string>> TemplateRowsAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(pack_code, '') || '|' || coalesce(assignee_role_id::text, '') || '|' || coalesce(assignee_role_template, '') FROM app.review_task_template WHERE code = @c",
            ("c", ReassessTemplate)));

    private static async Task<HttpResponseMessage> SwitchPpeAsync(TestDatabase fx, R9Calc.Ctx x, string state, Guid site)
    {
        var file = ShippedFiles().Single(f => f.GetProperty("pack").GetProperty("code").GetString() == Ppe);
        object[] confirmations = state == "on" && file.GetProperty("content").TryGetProperty("notices", out var n)
            ? [.. n.EnumerateArray().Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32()))]
            : [];
        return await R12Pack.SwitchAsync(x.AdminA, await R12Pack.PackIdAsync(fx, Ppe), state, site, $"{Ppe} {state} at the site (QA29)", confirmations);
    }

    // ================================================================================= J5a-c lead reminder by role id

    [Fact] // J5a (red): ppe_reassessment assigned to role R by id; certified 2027-02-01 with 12 months -> on 2027-12-28 Rita (R at Plant 1) gets a pack_follow_up claim, Omar (R at Plant 2 only) none (today: nobody, the task has no role template)
    public async Task RFJ5_GivenTaskAssignedByRoleId_WhenLeadCrossed_ThenSiteHolderReminded()
    {
        var p = await PpeWorldAsync(fx, "rfj5a");
        await ReassessMonthsAsync(p.W, 12);
        var role = await R4P.RoleAsync(p.W.X, "reviews.view");
        var rita = await R2Pack.PersonAsync(fx, p.W.X, role, "Rita", p.W.Plant1);
        var omar = await R2Pack.PersonAsync(fx, p.W.X, role, "Omar", p.W.Plant2);
        await AssignByRoleAsync(p.W.Org, role, orgOwned: false);
        var rec = await CertifiedAsync(fx, p);
        Assert.Single(await TasksAsync(fx, p.W.Org, rec, ReassessTemplate));

        await R9Clk.JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 28, 12));
        Assert.True(await ClaimsAsync(p.W.Org, rita.Id) == 1, "Rita (role R at Plant 1) is reminded once on 2027-12-28");
        Assert.Equal(0L, await ClaimsAsync(p.W.Org, omar.Id));
    }

    [Fact] // J5b sibling (guard): the shipped role-template path - Dana (safety_coordinator at Plant 1) gets the pack_follow_up claim on 2027-12-28, none on 2027-12-27
    public async Task RFJ5_Sibling_GivenRoleTemplateTask_WhenLeadCrossed_ThenTemplateHolderReminded()
    {
        var p = await PpeWorldAsync(fx, "rfj5b");
        await ReassessMonthsAsync(p.W, 12);
        await CertifiedAsync(fx, p);
        await R9Clk.JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 27, 12));
        Assert.Equal(0L, await ClaimsAsync(p.W.Org));
        await R9Clk.JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 28, 12));
        Assert.Equal(1L, await ClaimsAsync(p.W.Org, p.W.Dana.Id));
    }

    [Fact] // J5c cross-org: Alpha's task assigned by role id; the Bravo job claims nothing for Bravo; Alpha's claims are Rita's only (red today: Rita is not reminded)
    public async Task RFJ5_CrossOrg_GivenAlphaRoleIdTask_WhenBravoAndAlphaJobsRun_ThenOnlyAlphaHolder()
    {
        var p = await PpeWorldAsync(fx, "rfj5x");
        await ReassessMonthsAsync(p.W, 12);
        var role = await R4P.RoleAsync(p.W.X, "reviews.view");
        var rita = await R2Pack.PersonAsync(fx, p.W.X, role, "Rita", p.W.Plant1);
        await AssignByRoleAsync(p.W.Org, role, orgOwned: false);
        await CertifiedAsync(fx, p);
        var bravo = await BravoAsync(fx, "rfj5x");
        await R9Clk.JobAsync("ReminderJobs", bravo.Org, Chi(2027, 12, 28, 12));
        Assert.Equal(0L, await ClaimsAsync(bravo.Org));
        await R9Clk.JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 28, 12));
        Assert.Equal(1L, await ClaimsAsync(p.W.Org, rita.Id));
        Assert.Equal(1L, await ClaimsAsync(p.W.Org));
    }

    // ================================================================================= J5d-f seeding collision

    [Fact] // J5d (red): an organization-owned ppe_reassessment (pack_code null, role by id) -> switching safety_ppe off and on at Plant 1 fails loudly naming ppe_reassessment; the organization template is unchanged (today: the on-switch is 200 and the collision silently skipped)
    public async Task RFJ5_GivenOrgTemplateWithPackCode_WhenPackSwitchedOn_ThenFailsLoudly()
    {
        var p = await PpeWorldAsync(fx, "rfj5d");
        var role = await R4P.RoleAsync(p.W.X, "reviews.view");
        await AssignByRoleAsync(p.W.Org, role, orgOwned: true);
        var before = await TemplateRowsAsync(p.W.Org);
        await R9Calc.OkAsync(await SwitchPpeAsync(fx, p.W.X, "off", p.W.Plant1), "safety_ppe off at Plant 1");
        var on = await SwitchPpeAsync(fx, p.W.X, "on", p.W.Plant1);
        var body = await on.Content.ReadAsStringAsync();
        Assert.False(on.IsSuccessStatusCode, $"the switch-on with a colliding organization template must fail loudly, got {(int)on.StatusCode}: {body}");
        Assert.Contains(ReassessTemplate, body, StringComparison.Ordinal);
        Assert.Equal(before, await TemplateRowsAsync(p.W.Org));
    }

    [Fact] // J5e sibling (guard): the pack's own ppe_reassessment (pack_code safety_ppe): off and on again at Plant 1 -> 2xx, one template, unchanged
    public async Task RFJ5_Sibling_GivenPackOwnTemplate_WhenSwitchedOffAndOn_ThenIdempotent()
    {
        var p = await PpeWorldAsync(fx, "rfj5e");
        var before = await TemplateRowsAsync(p.W.Org);
        Assert.Equal($"{Ppe}||safety_coordinator", Assert.Single(before));
        await R9Calc.OkAsync(await SwitchPpeAsync(fx, p.W.X, "off", p.W.Plant1), "safety_ppe off at Plant 1");
        await R9Calc.OkAsync(await SwitchPpeAsync(fx, p.W.X, "on", p.W.Plant1), "safety_ppe on again at Plant 1");
        Assert.Equal(before, await TemplateRowsAsync(p.W.Org));
    }

    [Fact] // J5f cross-org (guard): Alpha holds a colliding organization template; Bravo switches the Safety packs on -> 2xx and Bravo's own ppe_reassessment has pack_code safety_ppe; Alpha's template unchanged
    public async Task RFJ5_CrossOrg_GivenAlphaCollision_WhenBravoSwitchesOn_ThenBravoUnaffected()
    {
        var p = await PpeWorldAsync(fx, "rfj5f");
        var role = await R4P.RoleAsync(p.W.X, "reviews.view");
        await AssignByRoleAsync(p.W.Org, role, orgOwned: true);
        var alpha = await TemplateRowsAsync(p.W.Org);
        var bravo = await BravoAsync(fx, "rfj5f");
        await ShippedOnAsync(fx, bravo, bravo.South);
        Assert.Equal($"{Ppe}||safety_coordinator", Assert.Single(await TemplateRowsAsync(bravo.Org)));
        Assert.Equal(alpha, await TemplateRowsAsync(p.W.Org));
    }
}
