using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 4 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 4 (LOW-MEDIUM Confirmed, RS incident
/// privacy). PackRecordPrivacy.AssignedNoticeAsync sends the notify_on_assign notice (record title and site) to the user named in the user_ref
/// field without the visibility rule and pack_records.view at the record's site (CreatedNoticeAsync applies both). QA contract:
/// I4a. Dana names Sam (pack_records.view at Plant 2, no role the incident rule names) as investigator of INC-0007: the PATCH succeeds and Sam
///      gets NO safety_incident_assigned notice (red).
/// I4b. Sibling paths: Mo (Supervisor, the rule's role, but at Plant 1 only: no pack_records.view at Plant 2) gets none either (red); Lee
///      (Supervisor at Plant 2) gets exactly one, title and site only, no free text (guard).
/// I4c. Cross-organization: a Bravo user's id as investigator is refused (422, S5a: the user_ref names a person of the caller's organization)
///      and Bravo holds no notification about Alpha's record (guard).
/// Notices are read from app.notification by subject record and recipient, type code safety_incident_assigned (plain or safety.-prefixed).
/// </summary>
public sealed class RFI4AssignedNoticeTests(TestDatabase fx)
{
    private sealed record S(R12R6.World W, Guid Inc, R2Pack.Person Lee, R2Pack.Person Mo, R2Pack.Person Sam);

    private async Task<S> SetupAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        var mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.Plant1);
        var sam = await R4P.PersonAsync(fx, w.X, "Sam", [w.Plant2], "pack_records.view");
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 14, 9);
        return new S(w, inc, lee, mo, sam);
    }

    private Task<List<string>> AssignedAsync(Guid org, Guid record, Guid user) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT n.subject || ' ' || n.body FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.subject_record_id = @r AND n.recipient_user_id = @u AND t.code IN ('safety_incident_assigned', 'safety.safety_incident_assigned')
            """, ("r", record), ("u", user)));

    private static async Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid inc, Guid user) =>
        await R2Pack.PatchAsync(c, inc, new() { ["investigator"] = user.ToString() }, R2Pack.RowVersion(await R2Pack.GetAsync(c, inc)));

    // ================================================================================= I4a (red)

    [Fact] // I4a (red, RS privacy): Sam (no incident view) named investigator: the PATCH answers 200 and Sam gets no assigned notice
    public async Task I4_GivenAssigneeWithoutVisibility_WhenAssigned_ThenNoNotice()
    {
        var s = await SetupAsync("rfi4a");
        await R9Calc.OkAsync(await AssignAsync(s.W.Dana.Client, s.Inc, s.Sam.Id), "Dana names Sam");
        Assert.Empty(await AssignedAsync(s.W.Org, s.Inc, s.Sam.Id));
    }

    // ================================================================================= I4b sibling (red + guard)

    [Fact] // I4b (red): Mo (the rule's Supervisor role at Plant 1 only, no pack_records.view at Plant 2) named investigator: no notice
    public async Task I4_Sibling_GivenAssigneeOfAnotherSite_WhenAssigned_ThenNoNotice()
    {
        var s = await SetupAsync("rfi4b");
        await R9Calc.OkAsync(await AssignAsync(s.W.Dana.Client, s.Inc, s.Mo.Id), "Dana names Mo");
        Assert.Empty(await AssignedAsync(s.W.Org, s.Inc, s.Mo.Id));
    }

    [Fact] // I4b (guard): Lee (Supervisor at Plant 2) named investigator: exactly one notice naming the title, without free text
    public async Task I4_Sibling_GivenVisibleAssignee_WhenAssigned_ThenOneNotice()
    {
        var s = await SetupAsync("rfi4g");
        await R9Calc.OkAsync(await AssignAsync(s.W.Dana.Client, s.Inc, s.Lee.Id), "Dana names Lee");
        var n = Assert.Single(await AssignedAsync(s.W.Org, s.Inc, s.Lee.Id));
        Assert.Contains(R6Inc.Title7, n, StringComparison.Ordinal);
        foreach (var t in new[] { R6Inc.WhatHappened, R6Inc.ImmediateAction, R6Inc.PeopleInvolved }) Assert.DoesNotContain(t, n, StringComparison.Ordinal);
    }

    // ================================================================================= I4c cross-organization (guard)

    [Fact] // I4c cross-org: a Bravo user's id as investigator -> 422 (another organization's person), no notification in Bravo about Alpha's record
    public async Task I4_CrossOrg_GivenBravoUser_WhenAssigned_ThenRefusedNoNotice()
    {
        var s = await SetupAsync("rfi4x");
        var bravo = await R12R6.BravoAsync(fx, "rfi4x");
        var res = await AssignAsync(s.W.Dana.Client, s.Inc, bravo.AdminAId);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"a Bravo person as investigator: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.notification WHERE subject_record_id = @r", ("r", s.Inc)));
        Assert.Empty(await AssignedAsync(s.W.Org, s.Inc, bravo.AdminAId));
    }
}
