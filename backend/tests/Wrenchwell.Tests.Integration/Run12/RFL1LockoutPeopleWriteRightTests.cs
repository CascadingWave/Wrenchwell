using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster L item 1 (QA29, red first; head 0f57d467): work\fixitems_r5b.txt item 1 under ruling DR-11 (orchestrator, RS
/// identity and roles, conservative). GET /lockout-records/{id}/people lists the active people of the record's site to ANY holder of
/// pack_records.view today. QA contract (each lives here once; the Developer honours it or raises it):
/// L1a. (red) A person holding pack_records.view at the record's site and no write right (no pack_records.edit, create or sign; the record
///      itself is readable to them - set-up premise GET 200) gets exactly the unknown-id answer (same status, same body apart from traceId; not
///      200) and no person's name.
/// L1b. (guard, sibling) A holder of pack_records.edit at the site (custom role view + edit, no template) and an Authorized Employee (template:
///      view, create, edit, sign) get 200 with items of exactly the keys id and name; the record's single-record visibility is kept (the
///      Authorized Employee of Main Plant only gets the unknown-id answer).
/// L1d. (red, QA finding beyond the fix item's wording) GET /pack-records/{id}/people (R6b F1017, the record's detail rule) answers the same
///      people for a lockout record's id; the same view-only person gets the unknown-id answer there too, else DR-11 is bypassed. If the
///      orchestrator rules the generic route out of DR-11's scope, the Developer raises it and this test is withdrawn (disclosed).
/// L1c. (guard, cross-org) Bravo's administrator gets the unknown-id answer for Alpha's record; no Alpha name in the body.
/// Synthetic data only; R12Lock world (Plant 1 = x.South, America/Chicago), fixed instants (Mar8).
/// </summary>
public sealed class RFL1LockoutPeopleWriteRightTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Rec);

    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        await AppliedAsync(w.Ana.Client, rec, "L-118");
        return new Job(w, rec);
    }

    private static Task<HttpResponseMessage> PeopleAsync(ApiClient c, Guid rec) => c.GetAsync($"{RecordPath(rec)}/people");

    private static async Task<(int Status, string Body)> AnswerAsync(HttpResponseMessage r) =>
        ((int)r.StatusCode, Regex.Replace(await r.Content.ReadAsStringAsync(), "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"\""));

    private static async Task SameAsUnknownAsync(ApiClient c, Guid rec, IEnumerable<string> names, string who)
    {
        var real = await AnswerAsync(await PeopleAsync(c, rec));
        var unknown = await AnswerAsync(await PeopleAsync(c, Guid.CreateVersion7()));
        Assert.True(real.Status != 200, $"{who}: the record's people must be refused like an unknown id, got 200: {real.Body}");
        Assert.Equal(unknown, real);
        foreach (var n in names) Assert.DoesNotContain(n, real.Body, StringComparison.Ordinal);
    }

    private static string[] Names(Job j) => [j.W.Ana.Name, j.W.Ben.Name, j.W.Carla.Name, j.W.Dev.Name];

    // ================================================================================= L1a (red)

    [Fact] // L1a (red): Vic (pack_records.view at Plant 1, no write right; reads the record) gets the unknown-id answer for the record's people (today 200 with the names)
    public async Task L1_GivenViewOnlyPerson_WhenReadingLockoutPeople_ThenSameAsUnknownId()
    {
        var j = await JobAsync("rfl1a");
        var vic = await R4P.PersonAsync(fx, j.W.X, "Vic", [j.W.Site], "pack_records.view", "work_orders.view", "documents.view");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(vic.Client, j.Rec)).StatusCode); // set-up premise: Vic can read the record itself
        await SameAsUnknownAsync(vic.Client, j.Rec, Names(j), "Vic (view only)");
    }

    [Fact] // L1d (red, QA finding): the generic GET /pack-records/{id}/people answers the same list for the lockout record's id - Vic (view only) must get the unknown-id answer there too, or DR-11 is bypassed
    public async Task L1_GivenViewOnlyPerson_WhenReadingLockoutRecordThroughGenericPeopleRoute_ThenSameAsUnknownId()
    {
        var j = await JobAsync("rfl1g");
        var vic = await R4P.PersonAsync(fx, j.W.X, "Vic", [j.W.Site], "pack_records.view", "work_orders.view", "documents.view");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(vic.Client, j.Rec)).StatusCode); // set-up premise
        var real = await AnswerAsync(await vic.Client.GetAsync($"{R12Lock.V1}/pack-records/{j.Rec}/people"));
        var unknown = await AnswerAsync(await vic.Client.GetAsync($"{R12Lock.V1}/pack-records/{Guid.CreateVersion7()}/people"));
        Assert.True(real.Status != 200, $"Vic (view only) reads the lockout record's people through the generic route: {real.Body}");
        Assert.Equal(unknown, real);
    }

    // ================================================================================= L1b sibling (guard)

    [Fact] // L1b (guard): Eda (custom role pack_records.view + edit at Plant 1) and Ana (Authorized Employee) get 200, items exactly {id, name}, the same list
    public async Task L1_Sibling_GivenEditHolders_WhenReadingLockoutPeople_ThenIdAndNameOnly()
    {
        var j = await JobAsync("rfl1s");
        var eda = await R4P.PersonAsync(fx, j.W.X, "Eda", [j.W.Site], "pack_records.view", "pack_records.edit", "work_orders.view", "documents.view");
        var lists = new List<List<Guid>>();
        foreach (var (c, who) in new[] { (eda.Client, "Eda (edit)"), (j.W.Ana.Client, "Ana (Authorized Employee)") })
        {
            var items = R9Calc.Items(await R9Calc.OkAsync(await PeopleAsync(c, j.Rec), who));
            Assert.NotEmpty(items);
            foreach (var it in items) Assert.Equal(["id", "name"], it.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Contains(j.W.Ben.Id, items.Select(i => R9Calc.Id(i)));
            lists.Add([.. items.Select(i => R9Calc.Id(i)).Order()]);
        }

        Assert.Equal(lists[0], lists[1]);
    }

    [Fact] // L1b (guard): single-record visibility kept - an Authorized Employee of Main Plant only (edit there, not at Plant 1) gets the unknown-id answer
    public async Task L1_Sibling_GivenEditHolderAtAnotherSite_WhenReadingLockoutPeople_ThenSameAsUnknownId()
    {
        var j = await JobAsync("rfl1o");
        var mia = await AuthorizedAsync(fx, j.W, "Mia", j.W.X.Main);
        await SameAsUnknownAsync(mia.Client, j.Rec, Names(j), "Mia (Authorized Employee at Main Plant only)");
    }

    // ================================================================================= L1c cross-org (guard)

    [Fact] // L1c (guard, cross-org): Bravo's administrator gets the unknown-id answer for Alpha's record people; no Alpha name
    public async Task L1_CrossOrg_GivenBravoAdministrator_WhenReadingAlphaLockoutPeople_ThenSameAsUnknownId()
    {
        var j = await JobAsync("rfl1x");
        var bravo = await BravoAsync(fx, "rfl1x");
        await SameAsUnknownAsync(bravo.AdminA, j.Rec, Names(j), "Bravo administrator");
    }
}
