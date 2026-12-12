using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5b fix slice (QA24, red first): the R5 runtime validation defects (dev_scratch\r5\runtime_validation_r5.md) on the SHIPPED energy
/// control layout (R12Lock.WorldAsync, Plant 1 = x.South). Synthetic data only. Each scenario has a sibling-path and a cross-org test.
/// P1. R5-D1 / F868 (RS identity, conservative): GET /lockout-records/{id}/people (a read; pack_records.view, the record visible to the caller)
///     answers 200 { items: [{ id, name }] } - the ACTIVE people at the record's site, each item exactly the two keys id and name (display
///     name); no email, no roles, no other field. A caller who cannot view the record (another organization, another site, or no
///     pack_records.view) gets exactly what an unknown id gets (the unknown-id 404 for other org / other site). Inactive people and people of
///     other sites only are absent. No users.view grant to any template.
/// P2. R5-D4: a refused close (409 close_requirements_open) names the release items in words - the screen's own step names (core/strings
///     safety.ts stepCodes: "Verification continues", "Work area inspected", "Employees positioned", "Affected employees told after release"),
///     whether they come from layout step labels or close rule messages - and no item of items[] and no part of the detail carries a step
///     code (snake_case). The device rule's "Device {code} is still applied." is unchanged (sibling). Other fields of the body (a separate code
///     list, if the Developer keeps one so SAF39_AC4's "area_inspected" check stays green) are not asserted here.
/// P3. Observation O-1: GET /reviews/tasks and GET /reviews/tasks/{id} carry recordLabel for a pack_record task = the record's title
///     (app.pack_record.title, "Lockout record WO-...: ..."), so the queue shows the record, not an id fragment. ReviewTaskView has no
///     recordLabel today (backend change needed; the frontend already prefers recordLabel - models.ts recordText).
/// </summary>
public sealed class R5bFixTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Wo, Guid Rec, Guid L118, R9Calc.Ctx Bravo);

    private async Task<Job> JobAsync(string key, bool exceptionDefined = false)
    {
        var w = await WorldAsync(fx, key, exceptionDefined: exceptionDefined);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118");
        return new Job(w, wo, rec, l118, await BravoAsync(fx, key));
    }

    private static string PeoplePath(Guid rec) => $"{RecordPath(rec)}/people";

    private static Task<HttpResponseMessage> PeopleAsync(ApiClient c, Guid rec) => c.GetAsync(PeoplePath(rec));

    private static async Task<(int Status, string Body)> AnswerAsync(HttpResponseMessage r) =>
        ((int)r.StatusCode, Regex.Replace(await r.Content.ReadAsStringAsync(), "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"\""));

    /// <summary>The refusal is the unknown-id 404 of that caller (same body).</summary>
    private static async Task SameAsUnknownAsync(Func<Guid, Task<HttpResponseMessage>> call, Guid real, string what)
    {
        var unknown = await NotFoundAsync(await call(Guid.CreateVersion7()), what + " (unknown id)");
        Assert.Equal(unknown, await NotFoundAsync(await call(real), what));
    }

    private static IEnumerable<(ApiClient C, string Who)> Outsiders(Job j) => [(j.Bravo.AdminA, "Bravo administrator"), (j.W.X.OutOfSite, "Alpha user at Main Plant only")];

    // ============================================================================ P1 R5-D1 / F868 people of the record

    /// <summary>Ina (a Plant 1 technician, deactivated) and Mo (a technician of Main Plant only), next to the world's Plant 1 people.</summary>
    private async Task<(Guid Ina, string InaName, Guid Mo, string MoName)> OthersAsync(Job j)
    {
        var tech = await fx.RoleIdAsync(j.W.Org, BaselineRoles.Technician);
        var inaName = $"Ina {Hex(4)}";
        var ina = await fx.CreateUserWithRoleAsync(j.W.Org, inaName, $"ina.{Hex(8)}@{j.W.X.O.Org.Code}.test", tech, [j.W.Site]);
        await R3bQa.DeactivateAsync(j.W.X.AdminA, ina, "Left the company (QA)");
        var moName = $"Mo {Hex(4)}";
        var mo = await fx.CreateUserWithRoleAsync(j.W.Org, moName, $"mo.{Hex(8)}@{j.W.X.O.Org.Code}.test", tech, [j.W.X.O.Org.SiteId]);
        return (ina, inaName, mo, moName);
    }

    [Fact] // F868: Ana (Technician + Authorized Employee, no users.view) reads the record's people: the active Plant 1 people with id and name only; the deactivated Ina and Main Plant's Mo are absent; no email, no roles
    public async Task R5B_D1_GivenAuthorizedEmployee_WhenReadingTheRecordsPeople_ThenActiveSitePeopleWithIdAndNameOnly()
    {
        var j = await JobAsync("d1a");
        var (ina, inaName, mo, moName) = await OthersAsync(j);
        Assert.Equal(HttpStatusCode.Forbidden, (await j.W.Ana.Client.GetAsync($"{R12Lock.V1}/users?status=active")).StatusCode); // the R5-D1 premise: Ana cannot read /users

        var res = await PeopleAsync(j.W.Ana.Client, j.Rec);
        var body = await R9Calc.OkAsync(res, "Ana reads the record's people");
        var items = R9Calc.Items(body);
        Assert.NotEmpty(items);
        foreach (var it in items)
            Assert.Equal(["id", "name"], it.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        var byId = items.ToDictionary(i => R9Calc.Id(i), i => R9Calc.S(i, "name"));
        foreach (var p in new[] { j.W.Ana, j.W.Ben, j.W.Carla, j.W.Dev })
        {
            Assert.True(byId.ContainsKey(p.Id), $"{p.Name} (active at Plant 1) is listed");
            Assert.Equal(p.Name, byId[p.Id]);
        }

        Assert.False(byId.ContainsKey(ina), $"the deactivated {inaName} is absent");
        Assert.False(byId.ContainsKey(mo), $"{moName} of Main Plant only is absent");
        var text = await BodyAsync(await PeopleAsync(j.W.Ana.Client, j.Rec));
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        foreach (var p in new[] { j.W.Ana, j.W.Ben, j.W.Carla, j.W.Dev }) Assert.DoesNotContain(p.Email, text, StringComparison.OrdinalIgnoreCase);
        foreach (var word in new[] { "email", "role", "status", "site", "phone" }) Assert.DoesNotContain($"\"{word}", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F868 sibling paths: Carla (Supervisor + Authorized Employee) gets the same people; the route is lockout-only - a procedure exchange's id answers as an unknown id; the route writes nothing
    public async Task R5B_D1_SIBLING_GivenOtherViewerAndOtherRecordType_WhenReadingPeople_ThenSameListAndExchangeIdIsUnknown()
    {
        var j = await JobAsync("d1s");
        var ana = R9Calc.Items(await R9Calc.OkAsync(await PeopleAsync(j.W.Ana.Client, j.Rec), "Ana")).Select(i => R9Calc.Id(i)).OrderBy(g => g).ToList();
        var carla = R9Calc.Items(await R9Calc.OkAsync(await PeopleAsync(j.W.Carla.Client, j.Rec), "Carla")).Select(i => R9Calc.Id(i)).OrderBy(g => g).ToList();
        Assert.Equal(ana, carla);

        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await CreateExchangeAsync(j.W.Dev.Client, ExchangeBody(j.Wo)), "Dev records the exchange"));
        await SameAsUnknownAsync(id => PeopleAsync(j.W.Dev.Client, id), ex, "people of a procedure exchange (not a lockout record)");

        var seq = await R12Rec.SeqAsync(fx, j.W.Org);
        await R9Calc.OkAsync(await PeopleAsync(j.W.Ana.Client, j.Rec), "read again");
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, j.W.Org, seq));
    }

    [Fact] // F868 cross-org and other site: Bravo's administrator and the Main Plant-only user get the unknown-id 404 (same body) and no name leaks
    public async Task R5B_D1_GivenOtherOrgOrSite_WhenReadingPeople_ThenUnknownIdNotFound()
    {
        var j = await JobAsync("d1x");
        foreach (var (c, who) in Outsiders(j))
        {
            await SameAsUnknownAsync(id => PeopleAsync(c, id), j.Rec, who + " reads the people");
            var text = await BodyAsync(await PeopleAsync(c, j.Rec));
            foreach (var p in new[] { j.W.Ana, j.W.Ben, j.W.Carla, j.W.Dev }) Assert.DoesNotContain(p.Name, text, StringComparison.Ordinal);
        }

        // Bravo's own people never appear on an Alpha record's list
        var alpha = await BodyAsync(await PeopleAsync(j.W.Ana.Client, j.Rec));
        foreach (var id in await fx.AsAppAsync(j.Bravo.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.app_user")))
            Assert.DoesNotContain(id, alpha, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F868: a Plant 1 person without pack_records.view (a baseline Requester, no template) gets exactly the unknown-id answer, never the list
    public async Task R5B_D1_GivenNoPackRecordsView_WhenReadingPeople_ThenSameAsUnknownId()
    {
        var j = await JobAsync("d1v");
        var req = await R2Pack.BaselinePersonAsync(fx, j.W.X, BaselineRoles.Requester, "Rae", j.W.Site);
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(req.Client, j.Rec)).StatusCode); // set-up premise: Rae cannot view the record
        var real = await AnswerAsync(await PeopleAsync(req.Client, j.Rec));
        var unknown = await AnswerAsync(await PeopleAsync(req.Client, Guid.CreateVersion7()));
        Assert.NotEqual(200, real.Status);
        Assert.Equal(unknown, real);
        foreach (var p in new[] { j.W.Ana, j.W.Ben }) Assert.DoesNotContain(p.Name, real.Body, StringComparison.Ordinal);
    }

    // ============================================================================ P2 R5-D4 close refusal in words

    private static readonly string[] StepCodes =
    [
        "energy_hazard_knowledge", "shutdown", "isolation", "device_application", "stored_energy_relieved", "verification_of_isolation", "verification_continues",
        "area_inspected", "employees_positioned", "affected_notified_after",
    ];

    [Fact] // R5-D4: open verification continues, no release steps, no after notice, T-044 applied: Carla's close is 409 close_requirements_open whose items name each step in words (never its code); the device item is unchanged (sibling path)
    public async Task R5B_D4_GivenOpenReleaseItems_WhenCloseRefused_ThenItemsAreStepNamesNotCodes()
    {
        var j = await JobAsync("d4a");
        Now = Mar8(7, 20);
        await AppliedAsync(j.W.Ben.Client, j.Rec, "T-044", "tag", "Air supply valve", "pneumatic");
        Now = Mar8(7, 30);
        await R12Rec.CreatedAsync(await StepAsync(j.W.Ana.Client, j.Rec, "verification_continues", "open"), "verification continues (open)");
        Now = Mar8(11, 50);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), "Ana removes L-118");

        var res = await CloseAsync(j.W.Carla.Client, j.Rec);
        var body = await R9Calc.RefusedAsync(res, 409, CloseOpen, null, "close with open items");
        var json = JsonNode.Parse(body) as JsonObject;
        var items = (json?["items"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? string.Empty).ToList() ?? [];
        Assert.True(items.Count > 0, $"items[] is present: {body}");

        foreach (var name in new[] { "Verification continues", "Work area inspected", "Employees positioned", "Affected employees told after release" })
            Assert.True(items.Any(i => i.Contains(name, StringComparison.OrdinalIgnoreCase)), $"an item names \"{name}\": {string.Join(" | ", items)}");
        Assert.Contains("Device T-044 is still applied.", items);
        Assert.DoesNotContain(items, i => i.Contains("L-118", StringComparison.Ordinal));

        foreach (var code in StepCodes)
        {
            Assert.DoesNotContain(items, i => i.Contains(code, StringComparison.Ordinal));
            Assert.DoesNotContain(code, (string?)json?["detail"] ?? string.Empty, StringComparison.Ordinal);
        }

        Assert.Equal("open", await RecordStatusAsync(fx, j.W.Org, j.Rec));
    }

    [Fact] // R5-D4 sibling path: with only the after notice missing (release steps done, no device applied, no open continues) the single item is the step name, and once the notice is recorded the close succeeds
    public async Task R5B_D4_SIBLING_GivenOnlyTheAfterNoticeMissing_WhenCloseRefused_ThenOneNamedItemThenClosed()
    {
        var j = await JobAsync("d4s");
        Now = Mar8(11, 40);
        await StepOkAsync(j.W.Ana.Client, j.Rec, "area_inspected");
        await StepOkAsync(j.W.Ana.Client, j.Rec, "employees_positioned");
        Now = Mar8(11, 50);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), "Ana removes L-118");

        var body = await R9Calc.RefusedAsync(await CloseAsync(j.W.Carla.Client, j.Rec), 409, CloseOpen, null, "close without the after notice");
        var items = ((JsonNode.Parse(body) as JsonObject)?["items"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? string.Empty).ToList() ?? [];
        var only = Assert.Single(items);
        Assert.Contains("Affected employees told after release", only, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("affected_notified_after", only, StringComparison.Ordinal);

        await R12Rec.CreatedAsync(await NoticeAsync(j.W.Ana.Client, j.Rec, "after", [j.W.Ben.Id]), "the after notice");
        await R9Calc.OkAsync(await CloseAsync(j.W.Carla.Client, j.Rec), "close after the notice");
    }

    [Fact] // R5-D4 cross-org and other site: the close from Bravo or the Main Plant-only user is the unknown-id 404 (same body): no item names, the record stays open
    public async Task R5B_D4_GivenOtherOrgOrSite_WhenClosing_ThenUnknownIdNotFoundAndNoItems()
    {
        var j = await JobAsync("d4x");
        foreach (var (c, who) in Outsiders(j))
        {
            await SameAsUnknownAsync(id => CloseAsync(c, id), j.Rec, who + " closes");
            var text = await BodyAsync(await CloseAsync(c, j.Rec));
            Assert.DoesNotContain("L-118", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Work area inspected", text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal("open", await RecordStatusAsync(fx, j.W.Org, j.Rec));
    }

    // ============================================================================ P3 O-1 review queue names the record

    private async Task<(Job J, Guid Task, string Title)> RemovalReviewAsync(string key)
    {
        var j = await JobAsync(key, exceptionDefined: true);
        Now = Mar8(16, 40);
        await R9Calc.OkAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), "Dev removes L-118 by another person");
        var task = await fx.AsAppAsync(j.W.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT t.id FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code = @c AND t.subject_kind = 'pack_record' AND t.subject_id = @r
            """, ("c", RemovedByOtherReview), ("r", j.Rec)));
        var title = await fx.AsAppAsync(j.W.Org, c => Sql.ScalarAsync<string>(c, "SELECT title FROM app.pack_record WHERE id = @r", ("r", j.Rec)));
        Assert.StartsWith("Lockout record ", title, StringComparison.Ordinal); // set-up truth: LockoutRecordService titles the record
        return (j, task, title);
    }

    [Fact] // O-1: the open queue lists the removal review task with recordLabel = the record's title (not an id fragment)
    public async Task R5B_O1_GivenRemovalReviewTask_WhenListingTheQueue_ThenRecordLabelIsTheRecordTitle()
    {
        var (j, task, title) = await RemovalReviewAsync("o1a");
        var items = R9Calc.Items(await R9Calc.OkAsync(await j.W.X.AdminA.GetAsync($"{R12Lock.V1}/reviews/tasks?state=open"), "the open queue"));
        var row = items.SingleOrDefault(i => R9Calc.Id(i) == task);
        Assert.True(row is not null, "the removal review task is on the open queue");
        Assert.Equal(title, R9Calc.S(row, "recordLabel"));
    }

    [Fact] // O-1 sibling path: the task detail carries the same recordLabel
    public async Task R5B_O1_SIBLING_GivenRemovalReviewTask_WhenReadingTheTask_ThenSameRecordLabel()
    {
        var (j, task, title) = await RemovalReviewAsync("o1s");
        var view = await R9Calc.OkAsync(await j.W.X.AdminA.GetAsync($"{R12Lock.V1}/reviews/tasks/{task}"), "the task detail");
        Assert.Equal(title, R9Calc.S(view, "recordLabel"));
    }

    [Fact] // O-1 cross-org: Bravo's administrator does not see the task (not on the queue, the detail is the unknown-id 404) and the title never appears
    public async Task R5B_O1_GivenOtherOrg_WhenReadingTheQueue_ThenNoTaskAndNoTitle()
    {
        var (j, task, title) = await RemovalReviewAsync("o1x");
        var queue = await BodyAsync(await j.Bravo.AdminA.GetAsync($"{R12Lock.V1}/reviews/tasks?state=open"));
        Assert.DoesNotContain(task.ToString(), queue, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(title, queue, StringComparison.Ordinal);
        await SameAsUnknownAsync(id => j.Bravo.AdminA.GetAsync($"{R12Lock.V1}/reviews/tasks/{id}"), task, "Bravo reads the task");
    }
}
