using System.Diagnostics;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 final-head fix round, item FR-1 (QA, red first; head 1bf9ec85): work\fixitems_final.txt item 1 (MEDIUM Confirmed).
/// ProcedureRetrainingService.ListAsync (Identity/ProcedureTraining.cs 61-66) orders the organization's retraining tasks oldest first and takes
/// ListMax = 1000 BEFORE the site filter and the documentId filter (both applied in memory after the cap), so once an organization holds more
/// than 1000 tasks a site-limited reader, or a documentId filter, can get an EMPTY list while open tasks exist. QA contract (each lives here
/// once; the Developer honours it or raises it):
/// FR1a. (red) Eva, qualifications.view at Plant 1 (x.South) only, lists GET /retraining-tasks (no filter) and ?documentId= with 1001 OLDER tasks
///       at Main Plant (x.Main, a site she cannot see): she gets the three open tasks of LOTO-PRESS-3 revision 3 (Luis, Ana, Tom), within 10 s.
/// FR1b. (red) Ida, qualifications.view at BOTH sites, lists ?documentId=LOTO-PRESS-3 with the same 1001 older tasks (all of them about
///       LOTO-PRESS-4, visible to her): she gets the three LOTO-PRESS-3 tasks, within 10 s.
/// FR1c. (guard, sibling) below the cap (10 seeded tasks) both answers are the same three tasks (green today).
/// FR1d. (guard, cross-org) with the 1001 seeded tasks Bravo's administrator lists none of Alpha's tasks, with and without documentId.
/// Volume set-up (DISCLOSED): the extra tasks are copies of Luis's real retraining task written by set-up SQL (superuser, triggers off for that
/// session only): new UUIDv7 ids, site_id = Main Plant, subject_id = the header of LOTO-PRESS-4 revision 1 (a second approved procedure of the
/// organization), state cancelled with cancel_reason "QA seeded (volume)" (the open-task unique index allows one open task per header and
/// person), created_at and updated_at n minutes BEFORE the real task (so oldest-first takes them first). Set-up only, never asserted. The
/// state of the seeded rows does not change the defect (the list does not filter on state). Synthetic data only; fixed 2027 dates (Chicago).
/// </summary>
public sealed class FR1RetrainingListCapTests(TestDatabase fx)
{
    private const int OverCap = 1001;
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);
    private static readonly DateTimeOffset Mar2 = R5.Chi(2027, 3, 2, 9);

    private sealed record Vol(Lib L, Guid Doc, Guid OtherHeader, Guid Header3, Guid[] Users, R2Pack.Person Eva, R2Pack.Person Ida);

    /// <summary>
    /// LOTO-PRESS-3 revisions 1 and 2 approved and LOTO-PRESS-4 revision 1 approved; Luis and Ana authorized, Tom affected (revision 2); revision 3
    /// drafted 2027-04-10 and approved by Dana 2027-04-12 (three open tasks at Plant 1); Eva (Plant 1 only) and Ida (both sites) hold qualifications.view.
    /// </summary>
    private async Task<Vol> SetupAsync(string key)
    {
        var l = await LibAsync(fx, "fr1" + key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1);
        var (_, otherHeaders) = await ApprovedAsync(fx, l, "LOTO-PRESS-4", Mar2);
        var ana = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Ana", l.X.South);
        var tom = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Tom", l.X.South);
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "qualifications.create", "pack_records.view", "pack_records.create", "documents.view");
        var ida = await R4P.PersonAsync(fx, l.X, "Ida", [l.X.South, l.X.Main], "qualifications.view", "documents.view");
        await ScopedAsync(fx, l, l.Luis.Id, doc, 2, "authorized");
        await ScopedAsync(fx, l, ana.Id, doc, 2, "authorized");
        await ScopedAsync(fx, l, tom.Id, doc, 2, "affected");
        Now = Apr10;
        var (_, header3) = await DraftAsync(l, doc, "Added IP-3 air drop");
        Now = Apr12;
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 3), "Dana approves revision 3");
        Assert.Equal(3L, await TasksAsync(fx, l.X.Org, header3)); // set-up premise
        return new Vol(l, doc, otherHeaders[0], header3, [l.Luis.Id, ana.Id, tom.Id], eva, ida);
    }

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> cancelled copies of Luis's task at Main Plant about LOTO-PRESS-4, each older than the real tasks.</summary>
    private async Task SeedAsync(Vol v, int n)
    {
        var source = await fx.AsAppAsync(v.L.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.review_task WHERE subject_id = @h AND assignee_user_id = @u",
            ("h", v.Header3), ("u", v.L.Luis.Id)));
        var ids = Enumerable.Range(0, n).Select(_ => Guid.CreateVersion7()).ToArray();
        var written = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.review_task
            SELECT (jsonb_populate_record(NULL::app.review_task, to_jsonb(r) || jsonb_build_object(
                     'id', u.id, 'site_id', @site, 'subject_id', @subject, 'state', 'cancelled', 'cancel_reason', 'QA seeded (volume)',
                     'created_at', r.created_at - make_interval(mins => (u.n)::int),
                     'updated_at', r.created_at - make_interval(mins => (u.n)::int)))).*
            FROM app.review_task r, unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n)
            WHERE r.org_id = @o AND r.id = @r
            """, ("ids", ids), ("site", v.L.X.Main), ("subject", v.OtherHeader), ("o", v.L.X.Org), ("r", source));
        Assert.True(written == n, $"set-up: {n} seeded retraining tasks, wrote {written}");
    }

    private static async Task<(JsonObject[] Items, TimeSpan Took)> TimedListAsync(ApiClient c, string path)
    {
        var sw = Stopwatch.StartNew();
        var items = await R9Calc.ListAsync(c, path);
        return (items, sw.Elapsed);
    }

    /// <summary>The answer holds exactly the three open revision 3 tasks of LOTO-PRESS-3 (Luis, Ana, Tom).</summary>
    private static void ThreeOpenTasks(Vol v, JsonObject[] items, string what)
    {
        var mine = items.Where(x => R9Calc.G(x, "documentId") == v.Doc && (int?)x["revisionNo"] == 3 && R9Calc.S(x, "state") == "open").ToList();
        Assert.True(mine.Count == 3, $"{what}: the three open LOTO-PRESS-3 revision 3 tasks are listed, got {mine.Count} of {items.Length}");
        Assert.Equal(v.Users.Order(), mine.Select(x => R9Calc.G(x, "userId")!.Value).Order());
    }

    private static string All => Retraining;

    private static string OfDoc(Guid doc) => $"{Retraining}?documentId={doc}";

    // ================================================================================= FR1a (red)

    [Fact] // FR1a (red): 1001 older tasks at Main Plant; Eva (Plant 1 only) lists without a filter and with documentId -> her three open tasks, within 10 s (today both empty: the oldest 1000 are all at Main Plant and the site filter runs after the cap)
    public async Task FR1_GivenOverCapTasksAtAnotherSite_WhenSiteLimitedReaderLists_ThenOwnOpenTasks()
    {
        var v = await SetupAsync("a");
        await SeedAsync(v, OverCap);
        var (all, took) = await TimedListAsync(v.Eva.Client, All);
        ThreeOpenTasks(v, all, "Eva, no filter, 1001 older tasks at Main Plant");
        Assert.True(took < Threshold, $"the list answers within {Threshold.TotalSeconds} s at that volume: {took.TotalSeconds:0.0} s");
        var (ofDoc, took2) = await TimedListAsync(v.Eva.Client, OfDoc(v.Doc));
        ThreeOpenTasks(v, ofDoc, "Eva, documentId = LOTO-PRESS-3");
        Assert.True(took2 < Threshold, $"the filtered list answers within {Threshold.TotalSeconds} s: {took2.TotalSeconds:0.0} s");
    }

    // ================================================================================= FR1b (red)

    [Fact] // FR1b (red): the same 1001 older tasks (about LOTO-PRESS-4, visible to Ida); Ida (both sites) lists documentId = LOTO-PRESS-3 -> the three tasks, within 10 s (today empty: the documentId filter runs after the cap)
    public async Task FR1_GivenOverCapTasksOfAnotherProcedure_WhenDocumentFiltered_ThenThatProceduresTasks()
    {
        var v = await SetupAsync("b");
        await SeedAsync(v, OverCap);
        var (ofDoc, took) = await TimedListAsync(v.Ida.Client, OfDoc(v.Doc));
        ThreeOpenTasks(v, ofDoc, "Ida, documentId = LOTO-PRESS-3, 1001 older LOTO-PRESS-4 tasks");
        Assert.DoesNotContain(ofDoc, x => R9Calc.G(x, "documentId") != v.Doc);
        Assert.True(took < Threshold, $"the filtered list answers within {Threshold.TotalSeconds} s: {took.TotalSeconds:0.0} s");
    }

    // ================================================================================= FR1c (guard, sibling)

    [Fact] // FR1c (guard, sibling): 10 seeded tasks (below the cap) -> Eva and Ida get the same three LOTO-PRESS-3 tasks; Eva sees no Main Plant task
    public async Task FR1_Sibling_GivenBelowCap_WhenListed_ThenUnchanged()
    {
        var v = await SetupAsync("c");
        await SeedAsync(v, 10);
        var eva = await R9Calc.ListAsync(v.Eva.Client, All);
        ThreeOpenTasks(v, eva, "Eva, no filter, below the cap");
        Assert.Equal(3, eva.Length);
        ThreeOpenTasks(v, await R9Calc.ListAsync(v.Eva.Client, OfDoc(v.Doc)), "Eva, documentId, below the cap");
        var ida = await R9Calc.ListAsync(v.Ida.Client, OfDoc(v.Doc));
        ThreeOpenTasks(v, ida, "Ida, documentId, below the cap");
        Assert.Equal(3, ida.Length);
    }

    // ================================================================================= FR1d (guard, cross-org)

    [Fact] // FR1d (guard, cross-org): with 1001 seeded tasks Bravo's administrator lists no Alpha task, without and with documentId; NC: Eva still answers 200
    public async Task FR1_CrossOrg_GivenAlphaOverCap_WhenBravoLists_ThenNone()
    {
        var b = await R12Pack.OrgAsync(fx, "fr1-d-b", Apr12);
        var v = await SetupAsync("d");
        await SeedAsync(v, OverCap);
        Assert.Empty(await R9Calc.ListAsync(b.AdminA, All));
        Assert.Empty(await R9Calc.ListAsync(b.AdminA, OfDoc(v.Doc)));
        await R9Calc.ListAsync(v.Eva.Client, All); // NC: the same route answers 200 for Alpha
    }
}
