using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster K item 4 (QA29, red first; head 0f57d467): work\fixitems_r5c.txt item 4 (LOW). LockoutRecordService.SkippedAsync
/// selects the step entries in a UTC window widened by a day on each side, takes the newest 1000 and only then applies the exact site-local
/// range in memory, so more than 1000 skipped steps just OUTSIDE the site-local range (but inside the widened window) silently push the
/// in-range step out. QA contract (each lives here once; the Developer honours it or raises it):
/// K4a. GET /lockout-records/skipped-steps?siteId=&amp;from=2027-03-08&amp;to=2027-03-08 at Plant 1 (America/Chicago) with the real skipped step on
///      2027-03-08 07:30 local and 1001 newer skipped steps on 2027-03-09 10:00 local (16:00Z, inside the widened window, outside the range)
///      either lists the real step's entry id (per-site bounds applied in SQL) OR answers an object with "truncated": true (the flag variant);
///      never a silent drop. Within 10 s (performance floor).
/// K4b. (sibling, guard) below the cap (5 such steps on 2027-03-09) the real step is listed and none of the 2027-03-09 copies is.
/// K4c. Cross-organization: with Alpha over the cap, Bravo's skipped list carries none of Alpha's entries; Alpha's Plant 1 as siteId is 404.
/// Volume set-up (DISCLOSED): the extra skipped steps are copies of the real step entry written by set-up SQL (superuser, triggers off for that
/// session only): new UUIDv7 ids, seq after the real one, occurred_at 2027-03-09 16:00Z plus n seconds. Set-up only, never asserted.
/// The merged XML doc summaries of the same item (PackNotices.cs:197, WorkOrderStepService.PackStepNotSkippableAsync) are doc-only: no test
/// (nothing behavioural to pin). Synthetic data only; R12Lock world (Plant 1 = x.South, America/Chicago).
/// </summary>
public sealed class RFK4SkippedStepsBoundsTests(TestDatabase fx)
{
    private const int Cap = 1000;
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset NextDay = new(2027, 3, 9, 16, 0, 0, TimeSpan.Zero); // 10:00 CST on 2027-03-09

    private sealed record Job(W W, Guid Rec, Guid Step);

    /// <summary>WO-1042 pinned; Ana opens the lockout record at 07:10 and skips stored_energy_relieved at 07:30 (2027-03-08 Chicago) with a reason.</summary>
    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 30);
        await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: "Vented at source (QA volume)"), "a skipped step");
        var step = Assert.Single(await StepsAsync(fx, w.Org, rec, "stored_energy_relieved"));
        Now = Mar9(12);
        return new Job(w, rec, step.Id);
    }

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> copies of the real skipped step at 2027-03-09 16:00Z plus n seconds.</summary>
    private async Task SeedNextDayAsync(Job j, int n)
    {
        var ids = Enumerable.Range(0, n).Select(_ => Guid.CreateVersion7()).ToArray();
        var written = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record_entry
            SELECT (jsonb_populate_record(NULL::app.pack_record_entry, to_jsonb(e) || jsonb_build_object(
                     'id', u.id, 'seq', e.seq + u.n,
                     'occurred_at', @at::timestamptz + make_interval(secs => u.n::double precision)))).*
            FROM app.pack_record_entry e, unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n)
            WHERE e.org_id = @o AND e.id = @e
            """, ("ids", ids), ("at", NextDay), ("o", j.W.Org), ("e", j.Step));
        Assert.True(written == n, $"set-up: {n} seeded skipped steps, wrote {written}");
    }

    private static string Path(Guid site) => $"{Lockouts}/skipped-steps?siteId={site}&from=2027-03-08&to=2027-03-08";

    private static bool Truncated(string text) =>
        JsonNode.Parse(text) is JsonObject o && o["truncated"] is JsonValue v && v.TryGetValue<bool>(out var t) && t;

    // ================================================================================= K4a (red)

    [Fact] // K4a (red): 1001 newer skipped steps outside the site-local range -> the in-range step is listed (or truncated: true), within 10 s (today silently dropped)
    public async Task K4_GivenMoreThanCapStepsJustOutsideRange_WhenSkippedListRead_ThenInRangeStepListedOrTruncatedFlag()
    {
        var j = await JobAsync("rfk4a");
        await SeedNextDayAsync(j, Cap + 1);
        var sw = Stopwatch.StartNew();
        var res = await j.W.Carla.Client.GetAsync(Path(j.W.Site));
        var took = sw.Elapsed;
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the skipped list: {(int)res.StatusCode} {text}");
        Assert.True(text.Contains(j.Step.ToString(), StringComparison.Ordinal) || Truncated(text),
            "the in-range skipped step is listed, or the answer says it was truncated (never a silent drop)");
        Assert.True(took < Threshold, $"the skipped list answers within {Threshold.TotalSeconds} s: {took}");
    }

    // ================================================================================= K4b sibling (guard)

    [Fact] // K4b sibling (guard): 5 skipped steps on 2027-03-09 -> the in-range step listed, none of the copies
    public async Task K4_Sibling_GivenFewStepsOutsideRange_WhenSkippedListRead_ThenOnlyInRangeStep()
    {
        var j = await JobAsync("rfk4b");
        await SeedNextDayAsync(j, 5);
        var res = await j.W.Carla.Client.GetAsync(Path(j.W.Site));
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the skipped list: {(int)res.StatusCode} {text}");
        Assert.Equal([j.Step], await ItemIdsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) }, "the skipped list", "entryId"));
    }

    // ================================================================================= K4c cross-organization

    [Fact] // K4c cross-org: Alpha over the cap; Bravo's list carries none of Alpha's entries; Alpha's Plant 1 as siteId is the unknown-site 404
    public async Task K4_CrossOrg_GivenAlphaOverTheCap_WhenBravoReadsSkippedList_ThenNothingOfAlpha()
    {
        var j = await JobAsync("rfk4x");
        await SeedNextDayAsync(j, Cap + 1);
        var bravo = await BravoAsync(fx, "rfk4x");
        await R12Rec.ShippedOnAsync(fx, bravo);
        var res = await SkippedAsync(bravo.AdminA);
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"Bravo's list: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(j.Step.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(j.Rec.ToString(), text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.AdminA.GetAsync(Path(j.W.Site))).StatusCode);
    }
}
