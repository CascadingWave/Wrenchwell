using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster L item 3 (QA29, red first; head 0f57d467): work\fixitems_r5b.txt item 3 (LOW Confirmed) under ruling F1036. The
/// people reads order by name and Take(1000) silently: past the cap the answer drops people with no sign, including the people already named on
/// the record. QA contract (each lives here once; the Developer honours it or raises it):
/// L3a. (red) With more than 1000 active people at Plant 1 whose names sort before the world's people, GET /lockout-records/{id}/people and
///      GET /pack-records/{id}/people answer a top-level boolean "truncated": true next to items, and items always include the people already
///      named on the record (Ana: she opened it and applied L-118; Ben: the before-application notice names him) - the cap never hides them.
///      GET /pack-records/people?siteId=&amp;recordType= (no record) answers "truncated": true.
/// L3b. (guard-or-red, sibling) Below the cap all three answer "truncated": false (a missing flag is red: the flag is part of the contract)
///      and list every active Plant 1 person.
/// L3c. (guard, cross-org) Bravo's administrator gets the unknown-id 404 for Alpha's record (both record routes); no filler name leaks.
/// Volume set-up (DISCLOSED): 1001 filler people "Aaa QA filler nnnn" written by set-up SQL (superuser, triggers off for that session only):
/// app_user rows (active, new UUIDv7 ids, synthetic emails) and one role_assignment each copied from Ben's live Technician assignment (same
/// role and site scope). Set-up only, never asserted. Performance floor (role file): each read answers within 10 s at that volume.
/// Synthetic data only; R12Lock world (Plant 1 = x.South), fixed instants (Mar8).
/// </summary>
public sealed class RFL3PeopleCapTests(TestDatabase fx)
{
    private const int Cap = 1000;
    private const string Filler = "Aaa QA filler";
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(10);

    private sealed record Job(W W, Guid Rec);

    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 11);
        await R12Rec.CreatedAsync(await NoticeAsync(w.Ana.Client, rec, "before", [w.Ben.Id]), "the before-application notice names Ben");
        Now = Mar8(7, 12);
        await AppliedAsync(w.Ana.Client, rec, "L-118");
        return new Job(w, rec);
    }

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> active filler people at Plant 1 (Ben's Technician assignment copied).</summary>
    private async Task SeedAsync(Job j, int n)
    {
        var users = Enumerable.Range(0, n).Select(_ => Guid.CreateVersion7()).ToArray();
        var grants = Enumerable.Range(0, n).Select(_ => Guid.CreateVersion7()).ToArray();
        var written = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.app_user (org_id, id, full_name, email, status, created_by, updated_by)
            SELECT @o, u.id, @f || ' ' || lpad(u.n::text, 4, '0'), 'filler.' || u.n || '.' || replace(u.id::text, '-', '') || '@qa.test', 'active', @b, @b
            FROM unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n)
            """, ("o", j.W.Org), ("f", Filler), ("b", j.W.Ben.Id), ("ids", users));
        Assert.True(written == n, $"set-up: {n} filler people, wrote {written}");
        var granted = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_assignment (org_id, id, user_id, role_id, site_scope_id, effective_from, granted_by, grant_reason, created_by, updated_by)
            SELECT ra.org_id, u.gid, u.id, ra.role_id, ra.site_scope_id, ra.effective_from, ra.granted_by, 'QA filler', ra.created_by, ra.updated_by
            FROM unnest(@ids::uuid[], @gids::uuid[]) AS u(id, gid)
            CROSS JOIN LATERAL (
                SELECT a.* FROM app.role_assignment a JOIN app.role r ON r.org_id = a.org_id AND r.id = a.role_id
                WHERE a.org_id = @o AND a.user_id = @b AND a.effective_to IS NULL AND r.template_code IS NULL
                ORDER BY a.created_at LIMIT 1) ra
            """, ("o", j.W.Org), ("b", j.W.Ben.Id), ("ids", users), ("gids", grants));
        Assert.True(granted == n, $"set-up: {n} filler role assignments, wrote {granted}");
    }

    private static string SitePeople(Guid site) => $"{R12Lock.V1}/pack-records/people?siteId={site}&recordType={R12Lock.Type}";

    private static string[] Routes(Job j) => [$"{RecordPath(j.Rec)}/people", $"{R12Lock.V1}/pack-records/{j.Rec}/people", SitePeople(j.W.Site)];

    private static async Task<(JsonObject Body, TimeSpan Took)> ReadAsync(ApiClient c, string path)
    {
        var sw = Stopwatch.StartNew();
        var res = await c.GetAsync(path);
        var took = sw.Elapsed;
        return (await R9Calc.OkAsync(res, "GET " + path), took);
    }

    private static bool? Truncated(JsonObject body) => body["truncated"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    // ================================================================================= L3a (red)

    [Fact] // L3a (red): 1001 fillers sorting first -> every read says truncated true; both record reads still list Ana and Ben (named on the record); each within 10 s (today: no flag and Ana and Ben cut off)
    public async Task L3_GivenMoreThanCapPeople_WhenReadingPeople_ThenTruncatedAndNamedPeopleIncluded()
    {
        var j = await JobAsync("rfl3a");
        await SeedAsync(j, Cap + 1);
        var routes = Routes(j);
        foreach (var r in routes)
        {
            var (body, took) = await ReadAsync(j.W.Ana.Client, r);
            Assert.True(Truncated(body) == true, $"{r}: truncated true past the cap: {body.ToJsonString()[..Math.Min(300, body.ToJsonString().Length)]}");
            Assert.True(R9Calc.Items(body).Length <= Cap + 2, $"{r}: at most the cap plus the named people");
            Assert.True(took < Threshold, $"{r} answers within {Threshold.TotalSeconds} s: {took}");
        }

        foreach (var r in routes[..2])
        {
            var ids = R9Calc.Items((await ReadAsync(j.W.Ana.Client, r)).Body).Select(i => R9Calc.Id(i)).ToHashSet();
            Assert.True(ids.Contains(j.W.Ana.Id), $"{r}: Ana (opened the record, applied L-118) is always listed");
            Assert.True(ids.Contains(j.W.Ben.Id), $"{r}: Ben (named by the notice) is always listed");
        }
    }

    // ================================================================================= L3b sibling

    [Fact] // L3b (red while the flag is missing, then a guard): below the cap every read says truncated false and lists every world person at Plant 1
    public async Task L3_Sibling_GivenFewPeople_WhenReadingPeople_ThenNotTruncatedAndComplete()
    {
        var j = await JobAsync("rfl3s");
        foreach (var r in Routes(j))
        {
            var (body, _) = await ReadAsync(j.W.Ana.Client, r);
            Assert.True(Truncated(body) == false, $"{r}: truncated false below the cap: {body.ToJsonString()}");
            var ids = R9Calc.Items(body).Select(i => R9Calc.Id(i)).ToHashSet();
            foreach (var p in new[] { j.W.Ana, j.W.Ben, j.W.Carla, j.W.Dev }) Assert.True(ids.Contains(p.Id), $"{r}: {p.Name} listed");
        }
    }

    // ================================================================================= L3c cross-org (guard)

    [Fact] // L3c (guard, cross-org): with Alpha past the cap, Bravo's administrator gets the unknown-id 404 on both record routes; no filler name
    public async Task L3_CrossOrg_GivenAlphaPastTheCap_WhenBravoReadsAlphaRecordPeople_ThenUnknownId()
    {
        var j = await JobAsync("rfl3x");
        await SeedAsync(j, Cap + 1);
        var bravo = await BravoAsync(fx, "rfl3x");
        foreach (var path in new Func<Guid, string>[] { id => $"{RecordPath(id)}/people", id => $"{R12Lock.V1}/pack-records/{id}/people" })
        {
            var unknown = await NotFoundAsync(await bravo.AdminA.GetAsync(path(Guid.CreateVersion7())), "Bravo: unknown id");
            var res = await bravo.AdminA.GetAsync(path(j.Rec));
            var text = await BodyAsync(res);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            Assert.DoesNotContain(Filler, text, StringComparison.Ordinal);
            Assert.Equal(unknown, await NotFoundAsync(await bravo.AdminA.GetAsync(path(j.Rec)), "Bravo: Alpha's record"));
        }
    }
}
