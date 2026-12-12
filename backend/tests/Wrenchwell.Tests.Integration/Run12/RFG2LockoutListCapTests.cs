using System.Diagnostics;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster G item 2 (QA25, red first; head 9ffcec86): work\fixitems_r5.txt item 2 (MEDIUM Confirmed). LockoutRecordService
/// RecordsAsync orders the lockout records by created_at ASCENDING and takes 1000, and SkippedAsync applies the date range after that cap, so once
/// an organization holds more than 1000 lockout records the open list and the skipped-steps list drop the NEWEST. QA contract (each lives here
/// once; the Developer honours it or raises it):
/// G2a. GET /lockout-records/open (and with siteId) lists the newest open record when more than 1000 older open lockout records exist.
/// G2b. GET /lockout-records/skipped-steps?siteId=&amp;from=&amp;to= lists the newest record's skipped step when more than 1000 older lockout records
///      exist; and with 1000 OLDER plus 1000 NEWER records (none of them with a step in the range) the step in the range is still listed - the
///      date range is applied before any cap (the fix item: select the step entries directly), so neither "oldest first" nor "newest first, range
///      after the cap" passes.
/// G2c. (guard) the open/closed filter already runs before the cap: 1000 NEWER CLOSED records never hide an older open one.
/// G2d. Cross-organization: Bravo's lists never show Alpha's records; Alpha's site as siteId is Bravo's unknown-site 404.
/// Volume set-up (DISCLOSED): the 1000+ extra lockout records are copies of the real record written by set-up SQL (superuser, triggers off for
/// that session only): new UUIDv7 ids, titles "QA seeded lockout n", created_at shifted by n minutes before (older) or after (newer) the real
/// record, closed rows with closed_at/closed_by set (sealed_regulated false); no entries, no links. Set-up only, never asserted. Performance
/// floor (role file): each list answers within 10 s at that volume. Synthetic data only; R12Lock world (Plant 1 = x.South, America/Chicago).
/// </summary>
public sealed class RFG2LockoutListCapTests(TestDatabase fx)
{
    private const int Cap = 1000;
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(10);

    private sealed record Job(W W, Guid Rec);

    /// <summary>WO-1042 pinned; Ana opens the lockout record at 07:10 and (when <paramref name="skip"/>) skips stored_energy_relieved at 07:30 with a reason.</summary>
    private async Task<Job> JobAsync(string key, bool skip)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        if (skip)
        {
            Now = Mar8(7, 30);
            await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: "Vented at source (QA volume)"), "a skipped step");
        }

        Now = Mar8(9);
        return new Job(w, rec);
    }

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> copies of the record, created n minutes before (direction -1) or after (+1) it, closed when asked.</summary>
    private async Task SeedAsync(Job j, int n, int direction, bool closed)
    {
        var ids = Enumerable.Range(0, n).Select(_ => Guid.CreateVersion7()).ToArray();
        var written = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record
            SELECT (jsonb_populate_record(NULL::app.pack_record, to_jsonb(r) || jsonb_build_object(
                     'id', u.id, 'title', 'QA seeded lockout ' || u.n,
                     'created_at', r.created_at + make_interval(mins => (@dir * u.n)::int),
                     'closed_at', CASE WHEN @closed THEN r.created_at + make_interval(mins => (@dir * u.n)::int) + interval '1 minute' ELSE NULL END,
                     'closed_by', CASE WHEN @closed THEN r.created_by ELSE NULL END,
                     'sealed_regulated', false))).*
            FROM app.pack_record r, unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n)
            WHERE r.org_id = @o AND r.id = @r
            """, ("ids", ids), ("dir", direction), ("closed", closed), ("o", j.W.Org), ("r", j.Rec));
        Assert.True(written == n, $"set-up: {n} seeded lockout records, wrote {written}");
    }

    private static async Task<(HttpResponseMessage Res, TimeSpan Took)> TimedAsync(Func<Task<HttpResponseMessage>> call)
    {
        var sw = Stopwatch.StartNew();
        var res = await call();
        return (res, sw.Elapsed);
    }

    private static string SkippedPath(Guid site, string from = "2027-03-08", string to = "2027-03-08") => $"{Lockouts}/skipped-steps?siteId={site}&from={from}&to={to}";

    // ================================================================================= G2a (red)

    [Fact] // G2a (red): 1001 older open lockout records + the real one (newest) -> the open list (all sites and siteId) contains the newest record, within 10 s (today it is cut off: oldest 1000)
    public async Task G2_GivenMoreThanCapOlderOpenRecords_WhenOpenListRead_ThenNewestListed()
    {
        var j = await JobAsync("rfg2a", skip: false);
        await SeedAsync(j, Cap + 1, -1, closed: false);
        foreach (var site in new Guid?[] { null, j.W.Site })
        {
            var (res, took) = await TimedAsync(() => OpenListAsync(j.W.Carla.Client, site));
            Assert.Contains(j.Rec, await ItemIdsAsync(res, "Carla's open list" + (site is null ? string.Empty : " at Plant 1")));
            Assert.True(took < Threshold, $"the open list answers within {Threshold.TotalSeconds} s at {Cap + 2} records: {took}");
        }
    }

    // ================================================================================= G2b (red)

    [Fact] // G2b (red): 1001 older lockout records + the real one (newest) with a skipped step on 2027-03-08 -> the skipped-steps list for 2027-03-08 contains it (today the record is cut off)
    public async Task G2_GivenMoreThanCapOlderRecords_WhenSkippedListRead_ThenNewestStepListed()
    {
        var j = await JobAsync("rfg2b", skip: true);
        await SeedAsync(j, Cap + 1, -1, closed: false);
        var (res, took) = await TimedAsync(() => j.W.Carla.Client.GetAsync(SkippedPath(j.W.Site)));
        await R9Calc.OkAsync(res, "skipped list");
        Assert.Contains(j.Rec.ToString(), await BodyAsync(res), StringComparison.Ordinal);
        Assert.True(took < Threshold, $"the skipped list answers within {Threshold.TotalSeconds} s: {took}");
    }

    [Fact] // G2b (red): 1000 older AND 1000 newer lockout records without steps + the real one with a skipped step on 2027-03-08 -> listed for 2027-03-08 (the range is applied before any cap; today cut off)
    public async Task G2_GivenCapOlderAndCapNewerRecords_WhenSkippedListReadForRange_ThenStepInRangeListed()
    {
        var j = await JobAsync("rfg2r", skip: true);
        await SeedAsync(j, Cap, -1, closed: false);
        await SeedAsync(j, Cap, +1, closed: true);
        var res = await j.W.Carla.Client.GetAsync(SkippedPath(j.W.Site));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(j.Rec.ToString(), await BodyAsync(res), StringComparison.Ordinal);
    }

    // ================================================================================= G2c sibling (guard)

    [Fact] // G2c sibling (guard): 1001 NEWER CLOSED lockout records + the real open one -> the open list contains the real one and none of the closed copies
    public async Task G2_Sibling_GivenManyNewerClosedRecords_WhenOpenListRead_ThenOpenOneListed()
    {
        var j = await JobAsync("rfg2s", skip: false);
        await SeedAsync(j, Cap + 1, +1, closed: true);
        var ids = await ItemIdsAsync(await OpenListAsync(j.W.Carla.Client, j.W.Site), "Carla's open list");
        Assert.Equal([j.Rec], ids);
    }

    [Fact] // G2b sibling (guard): below the cap a step outside the range is not listed (2027-03-09 only) and inside it is (2027-03-01 to 2027-03-31)
    public async Task G2_Sibling_GivenFewRecords_WhenSkippedListReadOutsideAndInsideRange_ThenOnlyInsideListed()
    {
        var j = await JobAsync("rfg2d", skip: true);
        var outside = await j.W.Carla.Client.GetAsync(SkippedPath(j.W.Site, "2027-03-09", "2027-03-09"));
        await R9Calc.OkAsync(outside, "outside the range");
        Assert.DoesNotContain(j.Rec.ToString(), await BodyAsync(outside), StringComparison.Ordinal);
        Assert.Contains(j.Rec.ToString(), await BodyAsync(await SkippedAsync(j.W.Carla.Client, j.W.Site)), StringComparison.Ordinal);
    }

    // ================================================================================= G2d cross-organization

    [Fact] // G2d cross-org: with Alpha over the cap, Bravo's administrator reads both lists: none of Alpha's records; Alpha's Plant 1 as siteId is the unknown-site 404
    public async Task G2_CrossOrg_GivenAlphaOverTheCap_WhenBravoReadsLists_ThenNothingOfAlpha()
    {
        var j = await JobAsync("rfg2x", skip: true);
        await SeedAsync(j, Cap + 1, -1, closed: false);
        var bravo = await BravoAsync(fx, "rfg2x");
        await R12Rec.ShippedOnAsync(fx, bravo);
        foreach (var res in new[] { await OpenListAsync(bravo.AdminA), await SkippedAsync(bravo.AdminA) })
        {
            var text = await BodyAsync(res);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"Bravo's list: {(int)res.StatusCode} {text}");
            Assert.DoesNotContain(j.Rec.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotContain("QA seeded lockout", text, StringComparison.Ordinal);
        }

        var unknown = await NotFoundAsync(await OpenListAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo: an unknown site");
        Assert.Equal(unknown, await NotFoundAsync(await OpenListAsync(bravo.AdminA, j.W.Site), "Bravo: Alpha's Plant 1"));
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.AdminA.GetAsync(SkippedPath(j.W.Site))).StatusCode);
    }
}
