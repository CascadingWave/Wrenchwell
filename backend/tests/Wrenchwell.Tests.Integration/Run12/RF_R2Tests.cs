using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster B (QA, red first; head 624e66b0): work\fixitems_r2.txt items 1 and 3 to 8 (item 2 is the mobile Jest test
/// mobile/src/screens-tests/rf-r2-status-permits.test.tsx; item 1's red half is the frontend unit test
/// frontend/src/app/features/permits/permits-rf-r2.spec.ts; item 9 has no test: behaviour unchanged, the board tests cover it). Each item has a
/// red-first test, a sibling-path test and a cross-org test (another organization's id answers the same 404 body as an unknown id). Synthetic
/// data only. Worlds: R12Prm (2027 IClock dates) and R12Prc (IClock = database clock + 30 minutes, N1). QA contract (each lives here once):
/// RR1 (item 1, HIGH). The body the permit screen sends for a location (subjectKind <c>location_node</c>, the client record id, subjectId the
///     location node) creates a permit (201, subjectKind location_node); subjectKind "location" stays 422 (the API value is location_node).
/// RR3 (item 3). PermitProgramReviewJobs does not suppress a permit for good when nobody holds the Safety Coordinator role: after a sweep with no
///     coordinator at the site, the next sweep (the same day) once a coordinator is assigned sends the permit_program_review_due notice to that
///     coordinator with one workorders.permit.review_reminder_sent; a further sweep the same day sends nothing more.
/// RR4 (item 4). The board orders in SQL (rank, expires_at, id) before its page cap and pages in SQL: with more open permits at a site than the
///     board's internal cap (500) the most overdue permit is the first row of page 1 and following nextCursor answers every open permit exactly
///     once. The review sweep and list have no cap: with more than 2000 (Max * ScanFactor) due permits every one is claimed and listed.
/// RR5 (item 5). A start whose permitCachedAt is after its occurredAt, or after the database clock now, is 422 <c>permit_cached_at_invalid</c>
///     (QA code) and nothing is written (no start, no started_on_cache, no notice); permitCachedAt equal to occurredAt is accepted.
/// RR6 (item 6). An at-cancel entry of the version's anchor field when the anchor is already recorded, or a cancel body carrying the anchor
///     twice, is 409 <c>anchor_already_set</c> (the AddEntryAsync rule) and nothing persists (no entry, no clock, the permit stays current).
/// RR7 (item 7). A cancel whose childDecisions name the same ChildPermitId twice (same or different action) is 422
///     <c>child_decision_duplicate</c> (QA code) and nothing persists.
/// RR8 (item 8). PermitService reads no host clock (Run 9 K749, "the database clock"): no clock.UtcNow, DateTimeOffset.UtcNow or DateTime.UtcNow
///     in PermitService.cs (today ResolveVersionAsync's "today" and EndLinkAsync's ended_at). Structural (robust against data): a behavioural
///     test would need IClock and the database clock on different days. QA NOTE for the Developer: the R2b worlds run IClock on 2027 dates while
///     the database clock is the run day; a version published "effective from" the 2027 IClock day is in the future by the database clock, so
///     moving ResolveVersionAsync to the database day changes what those tests see (they may need a disclosed set-up amendment).
/// </summary>
public sealed class RF_R2Tests(TestDatabase fx)
{
    private const string CachedAtInvalid = "permit_cached_at_invalid";
    private const string DecisionDuplicate = "child_decision_duplicate";

    // ================================================================================= RR1 (item 1): a location permit through the body the UI sends

    private static Dictionary<string, object?> UiBody(Guid version, string kind, Guid subject, string number, Dictionary<string, object?> values)
    {
        var body = PermitBody(version, kind, subject, number, values, 240);
        body["id"] = Guid.CreateVersion7(); // the screen's client record id
        return body;
    }

    [Fact] // item 1: the screen's body for a location (subjectKind location_node, the location of Tank T-4) creates a cse_entry permit (201) answered with subjectKind location_node and the subject; "location" is 422 and creates nothing
    public async Task RR1_GivenLocationBodyAsTheScreenSendsIt_WhenPosted_Then201()
    {
        var w = await WorldAsync(fx, "rf-r1");
        var v = await PublishedAsync(fx, w, Cse);
        var loc = await R12Prc.LocationOfAsync(fx, w.X.Org, w.Tank);

        var made = await R9Calc.OkAsync(await CreateAsync(w.Luis.Client, UiBody(v, "location_node", loc, "P-0060", CseValues(w))), "a location permit as the screen sends it");
        Assert.Equal("location_node", R9Calc.S(made, "subjectKind"));
        Assert.Equal(loc, R9Calc.G(made, "subjectId"));
        Assert.Equal(1L, await PermitsNumberedAsync(fx, w.X.Org, "P-0060"));

        await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, UiBody(v, "location", loc, "P-0061", CseValues(w))), 422, null, null,
            "subjectKind location (the value the screen sent, item 1)");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-0061"));
    }

    [Fact] // item 1 sibling: the asset body is unchanged (201, subjectKind asset)
    public async Task RR1_Sibling_GivenAssetBody_WhenPosted_Then201()
    {
        var w = await WorldAsync(fx, "rf-r1s");
        var v = await PublishedAsync(fx, w, Cse);
        var made = await R9Calc.OkAsync(await CreateAsync(w.Luis.Client, UiBody(v, "asset", w.Tank, "P-0062", CseValues(w))), "an asset permit");
        Assert.Equal("asset", R9Calc.S(made, "subjectKind"));
    }

    [Fact] // item 1 cross-org: Bravo's planner creating a location permit on Alpha's location gets the same 404 body as a random location id; nothing is created
    public async Task RR1_CrossOrg_GivenAlphaLocation_WhenBravoCreates_ThenUnknownId404()
    {
        var a = await WorldAsync(fx, "rf-r1-a");
        var b = await WorldAsync(fx, "rf-r1-b");
        var vb = await PublishedAsync(fx, b, Cse);
        var alphaLoc = await R12Prc.LocationOfAsync(fx, a.X.Org, a.Tank);
        var unknown = await R5.NotFoundAsync(await CreateAsync(b.Luis.Client, UiBody(vb, "location_node", Guid.CreateVersion7(), "P-0063", CseValues(b))), "a random location");
        Assert.Equal(unknown, await R5.NotFoundAsync(await CreateAsync(b.Luis.Client, UiBody(vb, "location_node", alphaLoc, "P-0064", CseValues(b))), "Alpha's location"));
        Assert.Equal(0L, await PermitsNumberedAsync(fx, b.X.Org, "P-0064"));
        Assert.Equal(0L, await PermitsNumberedAsync(fx, a.X.Org, "P-0064"));
    }

    // ================================================================================= RR3 (item 3): no permanent suppression without a coordinator

    /// <summary>Set-up SQL (triggers off): every Safety Coordinator role-template assignment of <paramref name="user"/> is ended (effective_to one second after its start, ck_role_assignment_range; nobody holds the role).</summary>
    private Task EndCoordinatorAsync(Guid user) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.role_assignment SET effective_to = effective_from + interval '1 second'
            WHERE user_id = @u AND effective_to IS NULL AND role_id IN (SELECT id FROM app.role WHERE template_code = 'safety_coordinator')
            """, ("u", user));

    private Task<long> SentClaimsAsync(Guid org, Guid permit) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = @t AND item_id = @p AND state = 'sent'", ("t", R12Prc.ItemProgramReview), ("p", permit));

    [Fact] // item 3 (red): P-0021 issued 13 months ago is due; the first sweep runs with no Safety Coordinator at Plant 1 (no notice); Ines is then made coordinator and the next sweep the same day reminds her once (item 3: the claim was suppressed for good); a third sweep sends nothing more
    public async Task RR3_GivenNoCoordinatorThenOne_WhenSweptTwice_ThenRemindedOnTheSecondSweep()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "rf-r3");
        var p = await R12Prc.CancelledAsync(fx, r, "P-0021", null);
        await R12Prc.AgeAsync(fx, p, 13);
        await EndCoordinatorAsync(r.Ines.Id);

        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now);
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, r.X.Org, R12Prc.ReviewReminderSent));

        await HoldRoleAsync(r.X, r.Ines, R12Prc.SafetyCoordinator, r.X.South);
        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now.AddHours(1));
        Assert.True(await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id) == 1,
            "the coordinator assigned after a sweep without one is reminded on the next sweep (item 3)");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, R12Prc.ReviewReminderSent));
        Assert.Equal(1L, await SentClaimsAsync(r.X.Org, p));

        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now.AddHours(2));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, R12Prc.ReviewReminderSent));
    }

    [Fact] // item 3 sibling: with the coordinator in place from the start the first sweep reminds once and a second sweep the same day adds nothing (the SAF-49-AC4 rule unchanged)
    public async Task RR3_Sibling_GivenCoordinator_WhenSweptTwice_ThenOneNotice()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "rf-r3s");
        var p = await R12Prc.CancelledAsync(fx, r, "P-0021", null);
        await R12Prc.AgeAsync(fx, p, 13);
        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now);
        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now.AddHours(1));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
        Assert.Equal(1L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, p));
    }

    [Fact] // item 3 cross-org: Alpha has no coordinator, Bravo's Ines is one at Bravo's Plant 1: Alpha's sweeps never notify Bravo's Ines, Bravo's sweep never claims Alpha's permit; once Alpha assigns its own coordinator only she is reminded
    public async Task RR3_CrossOrg_GivenBravoCoordinator_WhenAlphaSweeps_ThenNoNoticeAcross()
    {
        var a = await R12Prc.ReviewWorldAsync(fx, "rf-r3-a");
        var b = await R12Prc.ReviewWorldAsync(fx, "rf-r3-b");
        var p = await R12Prc.CancelledAsync(fx, a, "P-0021", null);
        await R12Prc.AgeAsync(fx, p, 13);
        await EndCoordinatorAsync(a.Ines.Id);
        await R12Prc.ProgramReviewJobAsync(a.X.Org, Now);
        await R12Prc.ProgramReviewJobAsync(b.X.Org, Now);
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, b.X.Org, R12Prc.ProgramReviewDue, b.Ines.Id));
        Assert.Equal(0L, await R12Prc.ReviewClaimsAsync(fx, b.X.Org));
        await HoldRoleAsync(a.X, a.Ines, R12Prc.SafetyCoordinator, a.X.South);
        await R12Prc.ProgramReviewJobAsync(a.X.Org, Now.AddHours(1));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, a.X.Org, R12Prc.ProgramReviewDue, a.Ines.Id));
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, b.X.Org, R12Prc.ProgramReviewDue, b.Ines.Id));
    }

    // ================================================================================= RR4 (item 4): board and review sweep beyond the caps

    /// <summary>
    /// Data setup (superuser, triggers off, the K765 pattern): <paramref name="n"/> copies of permit <paramref name="source"/> (new UUIDv7 ids, numbers
    /// <paramref name="prefix"/>00001...); with <paramref name="expiresFromMinutes"/> the copy g expires at the database clock + that + g minutes.
    /// The copies are appended to the table after the source (heap order), the order an unordered read meets them.
    /// </summary>
    private async Task<int> CopiesAsync(Guid source, int n, string prefix, int? expiresFromMinutes)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'work_order_permit' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """);
        Assert.NotEmpty(cols);
        var list = string.Join(", ", cols);
        var picked = string.Join(", ", cols.Select(c => "r." + c));
        var expires = expiresFromMinutes is null ? string.Empty : ", 'expires_at', clock_timestamp() + make_interval(mins => @e + g)";
        return await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.work_order_permit ({list})
            SELECT {picked}
            FROM (SELECT to_jsonb(t) AS j FROM app.work_order_permit t WHERE t.id = @s) src
            CROSS JOIN generate_series(1, @n) g
            CROSS JOIN LATERAL jsonb_populate_record(NULL::app.work_order_permit,
                src.j || jsonb_build_object('id', uuidv7(), 'permit_number', @x || lpad(g::text, 5, '0'){expires})) r
            ORDER BY g
            """, ("s", source), ("n", n), ("x", prefix), ("e", expiresFromMinutes ?? 0));
    }

    private const int OverBoardCap = 600; // the board read Take(500) before ordering

    /// <summary>Every row of the board at South following nextCursor (at most 50 pages).</summary>
    private static async Task<List<JsonObject>> AllPagesAsync(ApiClient c, Guid site)
    {
        var all = new List<JsonObject>();
        string? cursor = null;
        for (var i = 0; i < 50; i++)
        {
            var body = await R9Calc.OkAsync(await R12Prc.BoardAsync(c, $"siteId={site}" + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}")), $"board page {i + 1}");
            all.AddRange(((body["items"] as JsonArray) ?? []).OfType<JsonObject>());
            cursor = R9Calc.S(body, "nextCursor");
            if (string.IsNullOrEmpty(cursor) || cursor == "null") return all;
        }

        Assert.Fail("the board answered more than 50 pages");
        return all;
    }

    [Fact] // item 4 (red): 601 current permits at Plant 1 ending in 17 to 27 hours, then P-0999 past its end by 5 hours (written last): page 1 of the board starts with P-0999 (an ordering guard: at 624e66b0 the unordered read happened to include it) and the pages answer all 602 open permits exactly once (red at 624e66b0: 500, the Take(500) cap)
    public async Task RR4_GivenMoreOpenPermitsThanTheCap_WhenBoardPaged_ThenMostOverdueFirstAndEveryRowOnce()
    {
        var w = await R12Prc.NowWorldAsync(fx, "rf-r4");
        var v = await PublishedAsync(fx, w, Cse);
        var first = await CurrentCseAsync(fx, w, v, "P-0100");
        await DbTimesAsync(fx, w.X.Org, first, -60, 2000);
        Assert.Equal(OverBoardCap, await CopiesAsync(first, OverBoardCap, "BULK-", 1000));
        var overdue = await CurrentCseAsync(fx, w, v, "P-0999");
        await DbTimesAsync(fx, w.X.Org, overdue, -600, -300);

        var page1 = await R12Prc.BoardRowsAsync(w.X.AdminA, $"siteId={w.X.South}");
        Assert.NotEmpty(page1);
        Assert.True(R9Calc.G(page1[0], "id") == overdue, $"the most overdue permit P-0999 is the first row of page 1 (item 4); first row: {page1[0].ToJsonString()}");

        var all = await AllPagesAsync(w.X.AdminA, w.X.South);
        var ids = all.Select(r => R9Calc.G(r, "id") ?? Guid.Empty).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(OverBoardCap + 2, ids.Count);
        Assert.Contains(first, ids);
        Assert.Contains(overdue, ids);
    }

    [Fact] // item 4 sibling: a small board (three permits) keeps its order: past end first, then the least time left, one page with no nextCursor
    public async Task RR4_Sibling_GivenFewPermits_WhenBoardRead_ThenOrderUnchanged()
    {
        var w = await R12Prc.NowWorldAsync(fx, "rf-r4s");
        var v = await PublishedAsync(fx, w, Cse);
        var later = await CurrentCseAsync(fx, w, v, "P-0201");
        await DbTimesAsync(fx, w.X.Org, later, -60, 600);
        var sooner = await CurrentCseAsync(fx, w, v, "P-0202");
        await DbTimesAsync(fx, w.X.Org, sooner, -60, 120);
        var past = await CurrentCseAsync(fx, w, v, "P-0203");
        await DbTimesAsync(fx, w.X.Org, past, -300, -30);
        var body = await R9Calc.OkAsync(await R12Prc.BoardAsync(w.X.AdminA, $"siteId={w.X.South}"), "board");
        var ids = ((body["items"] as JsonArray) ?? []).OfType<JsonObject>().Select(r => R9Calc.G(r, "id")).ToList();
        Assert.Equal(new Guid?[] { past, sooner, later }, ids.Where(i => i == past || i == sooner || i == later).ToArray());
        Assert.True(string.IsNullOrEmpty(R9Calc.S(body, "nextCursor")) || R9Calc.S(body, "nextCursor") == "null", $"one page: {body["nextCursor"]}");
    }

    private const int OverReviewCap = 2001; // the review facts read Take(500 * 4) before the sweep

    [Fact] // item 4 (red): 2003 permits of the shipped cse_entry issued 13 months ago at Plant 1 (P-0021, 2001 copies, then P-9999 written last) are all due: the review list answers all 2003 and the sweep claims every one, P-9999 included (item 4: the read stopped at 2000 rows)
    public async Task RR4_GivenMoreDuePermitsThanTheReviewCap_WhenSweptAndListed_ThenEveryPermit()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "rf-r4r");
        var p = await R12Prc.CancelledAsync(fx, r, "P-0021", null);
        await R12Prc.AgeAsync(fx, p, 13);
        Assert.Equal(OverReviewCap, await CopiesAsync(p, OverReviewCap, "RV-", null));
        var last = await R12Prc.CancelledAsync(fx, r, "P-9999", null);
        await R12Prc.AgeAsync(fx, last, 13);

        var listed = await R12Prc.ReviewRowsAsync(r.Ines.Client, $"siteId={r.X.South}");
        Assert.True(listed.Length == OverReviewCap + 2, $"the review list answers every permit (item 4): {listed.Length}");
        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now);
        Assert.Equal(1L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, last));
        Assert.Equal((long)OverReviewCap + 2, await R12Prc.ReviewClaimsAsync(fx, r.X.Org));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
    }

    [Fact] // item 4 cross-org: Bravo's administrator asking for the board of Alpha's Plant 1 gets the same 404 body as a random site id; Bravo's own board (no filter) lists no Alpha permit
    public async Task RR4_CrossOrg_GivenAlphaPermits_WhenBravoReadsBoard_ThenUnknownId404()
    {
        var w = await R12Prc.NowWorldAsync(fx, "rf-r4-a");
        var v = await PublishedAsync(fx, w, Cse);
        var alpha = await CurrentCseAsync(fx, w, v, "P-0300");
        var b = await BravoAsync(fx, "rf-r4-b");
        var unknown = await R5.NotFoundAsync(await R12Prc.BoardAsync(b.AdminA, $"siteId={Guid.CreateVersion7()}"), "random site");
        Assert.Equal(unknown, await R5.NotFoundAsync(await R12Prc.BoardAsync(b.AdminA, $"siteId={w.X.South}"), "Bravo reads Alpha's board"));
        Assert.Null(R12Prc.RowOf(await R12Prc.BoardRowsAsync(b.AdminA), alpha));
    }

    // ================================================================================= RR5 (item 5): permitCachedAt is validated

    private static async Task<Guid> OrderPermitAsync(TestDatabase fx, World w, Guid wo, Guid version, string number)
    {
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, version, number, CseValues(w), 240), $"work-order permit {number}"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), $"Dana signs {number}");
        await DbTimesAsync(fx, w.X.Org, p, -180, 60);
        return p;
    }

    private async Task<(World W, Guid Wo, Guid Permit, R2Pack.Person Sup)> OfflineAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = await OrderPermitAsync(fx, w, wo, v1, "P-0050");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        return (w, wo, p, sup);
    }

    private async Task NotStartedAsync(World w, Guid wo, Guid permit, Guid sup, string what)
    {
        Assert.True(await R12Prc.StartsAsync(fx, w.X.Org, wo) == 0, $"{what}: no start event");
        Assert.NotEqual("in_progress", await R12Prc.OrderStatusAsync(fx, w.X.Org, wo));
        Assert.True(await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, permit) == 0, $"{what}: no started_on_cache");
        Assert.True(await R12Prc.NoticesAboutAsync(fx, w.X.Org, permit, sup) == 0, $"{what}: no supervisor notice");
    }

    [Fact] // item 5 (red): a start queued 30 minutes ago whose permitCachedAt is 10 minutes AFTER its occurredAt is 422 permit_cached_at_invalid (item 5: accepted, so the cache checks ran on a forged age); nothing is written
    public async Task RR5_GivenCachedAtAfterOccurredAt_WhenStartSyncs_Then422AndNothingWritten()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-r5a");
        var db = await DbNowAsync(fx);
        await R9Calc.RefusedAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, db.AddMinutes(-30), db.AddMinutes(-20)), 422, CachedAtInvalid, null,
            "permitCachedAt after occurredAt");
        await NotStartedAsync(w, wo, p, sup.Id, "cache after the start");
    }

    [Fact] // item 5 (red): a start at the database clock + 10 minutes (within IClock) whose permitCachedAt is the database clock + 5 minutes (in the future by the database clock, before occurredAt) is 422 permit_cached_at_invalid; nothing is written
    public async Task RR5_GivenCachedAtAfterTheDatabaseClock_WhenStartSyncs_Then422AndNothingWritten()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-r5b");
        var db = await DbNowAsync(fx);
        await R9Calc.RefusedAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, db.AddMinutes(10), db.AddMinutes(5)), 422, CachedAtInvalid, null,
            "permitCachedAt in the future of the database clock");
        await NotStartedAsync(w, wo, p, sup.Id, "cache in the future");
    }

    [Fact] // item 5 sibling (boundary): permitCachedAt equal to occurredAt (30 minutes ago) is accepted: the start applies with one started_on_cache and the supervisor notice permit_offline_start
    public async Task RR5_Sibling_GivenCachedAtEqualToOccurredAt_WhenStartSyncs_ThenApplied()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-r5s");
        var at = (await DbNowAsync(fx)).AddMinutes(-30);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, at, at), "cache time equal to the start time");
        Assert.Equal(1L, await R12Prc.StartsAsync(fx, w.X.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, sup.Id, R12Prc.OfflineStart));
    }

    [Fact] // item 5 cross-org: Bravo's administrator posting a start with an invalid permitCachedAt to Alpha's order gets the same 404 body as a random order id (never the 422); nothing is written
    public async Task RR5_CrossOrg_GivenAlphaOrder_WhenBravoPostsBadCache_ThenUnknownId404()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-r5-iso");
        var bravo = await BravoAsync(fx, "rf-r5-b");
        var db = await DbNowAsync(fx);
        var body = R12Prc.StartBody(5, db.AddMinutes(-30), db.AddMinutes(-20));
        var unknown = await R5.NotFoundAsync(await R12Prc.PostStartAsync(bravo.AdminA, Guid.CreateVersion7(), body), "random order");
        Assert.Equal(unknown, await R5.NotFoundAsync(await R12Prc.PostStartAsync(bravo.AdminA, wo, body), "Bravo starts Alpha's order"));
        await NotStartedAsync(w, wo, p, sup.Id, "Bravo");
    }

    // ================================================================================= RR6 (item 6): the anchor is written once at cancel too

    private sealed record Hot(World W, Guid Covered, Guid Pump);

    /// <summary>hot_work_covered published; "Reactor feed pump P-101" flagged covered (2027-04-06 Chicago, the R2HotWorkTests set-up).</summary>
    private async Task<Hot> HotAsync(string key)
    {
        var w = await WorldAsync(fx, key, R5.Chi(2027, 4, 6, 6));
        var covered = await PublishedAsync(fx, w, HotCovered);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA)"), "flag P-101 covered");
        return new Hot(w, covered, pump);
    }

    private static object AnchorAt(DateTimeOffset at) => EntryBody("work_ended_at", Iso(at));

    private async Task UnchangedAsync(Hot h, Guid p, long anchors, int clocks, string what)
    {
        Assert.True(await StatusAsync(fx, h.W.X.Org, p) == "current", $"{what}: the permit stays current");
        Assert.True(await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at") == anchors, $"{what}: {anchors} work_ended_at entries");
        Assert.True((await ClocksAsync(fx, h.W.X.Org, p)).Count == clocks, $"{what}: {clocks} clock rows");
        Assert.True(await AuditNamingAsync(fx, h.W.X.Org, Cancelled, p) == 0, $"{what}: no cancelled row");
    }

    [Fact] // item 6 (red): P-0030 has work_ended_at (40 minutes ago, one clock); Ivan's cancel carrying another work_ended_at (35 minutes ago) is 409 anchor_already_set (item 6: the at-cancel entry bypassed the write-once rule) and nothing persists
    public async Task RR6_GivenAnchorRecorded_WhenCancelCarriesAnother_Then409AndNothingPersisted()
    {
        var h = await HotAsync("rf-r6a");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-40)), "work ended 40 minutes ago");
        await R9Calc.RefusedAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete", [AnchorAt((await DbNowAsync(fx)).AddMinutes(-35))]), 409, AnchorSet, null,
            "a second anchor at cancel");
        await UnchangedAsync(h, p, 1, 1, "second anchor at cancel");
    }

    [Fact] // item 6 (red): P-0031 has no work_ended_at; Ivan's cancel carrying work_ended_at twice (45 and 40 minutes ago) is 409 anchor_already_set and nothing persists (no entry, no clock)
    public async Task RR6_GivenTwoAnchorsInOneCancel_WhenCancelled_Then409AndNothingPersisted()
    {
        var h = await HotAsync("rf-r6b");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0031");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        var db = await DbNowAsync(fx);
        await R9Calc.RefusedAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete", [AnchorAt(db.AddMinutes(-45)), AnchorAt(db.AddMinutes(-40))]), 409, AnchorSet, null,
            "two anchors in one cancel");
        await UnchangedAsync(h, p, 0, 0, "two anchors in one cancel");
    }

    [Fact] // item 6 sibling: P-0032 has no work_ended_at; Ivan's cancel carrying ONE work_ended_at 40 minutes ago (the wait passed) cancels it with that one entry
    public async Task RR6_Sibling_GivenOneAnchorAtCancel_WhenCancelled_ThenCancelledWithOneEntry()
    {
        var h = await HotAsync("rf-r6s");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0032");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R9Calc.OkAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete", [AnchorAt((await DbNowAsync(fx)).AddMinutes(-40))]), "cancel with the anchor");
        Assert.Equal("cancelled", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
    }

    [Fact] // item 6 cross-org: Bravo's administrator cancelling Alpha's P-0030 with two anchors gets the same 404 body as a random permit id; nothing persists
    public async Task RR6_CrossOrg_GivenAlphaPermit_WhenBravoCancels_ThenUnknownId404()
    {
        var h = await HotAsync("rf-r6-iso");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        var b = await BravoAsync(fx, "rf-r6-b");
        var db = await DbNowAsync(fx);
        object[] two = [AnchorAt(db.AddMinutes(-45)), AnchorAt(db.AddMinutes(-40))];
        var unknown = await R5.NotFoundAsync(await CancelAsync(b.AdminA, Guid.CreateVersion7(), "Weld complete", two), "random permit");
        Assert.Equal(unknown, await R5.NotFoundAsync(await CancelAsync(b.AdminA, p, "Weld complete", two), "Bravo cancels Alpha's permit"));
        await UnchangedAsync(h, p, 0, 0, "Bravo");
    }

    // ================================================================================= RR7 (item 7): a child decided twice is refused

    private sealed record Family(World W, Guid Parent, Guid Child1, Guid Child2);

    /// <summary>The R2LinkedPermitTests family: P-0040 (cse_entry, current) depends on P-0041 and P-0042 (hot work internal on the bench, no wait); Dana holds issuer.</summary>
    private async Task<Family> FamilyAsync(string key)
    {
        var w = await WorldAsync(fx, key, R5.Chi(2027, 5, 11, 7));
        await HoldRoleAsync(w.X, w.Dana, RoleIssuer, w.X.South);
        var cse = await PublishedAsync(fx, w, Cse);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        var parent = await CurrentCseAsync(fx, w, cse, "P-0040");
        var child1 = await CurrentHotAsync(fx, w, internalV, bench, "P-0041", basis: null);
        var child2 = await CurrentHotAsync(fx, w, internalV, bench, "P-0042", basis: null);
        await R12Rec.CreatedAsync(await DependsOnAsync(w.Dana.Client, parent, child1), "P-0040 depends on P-0041");
        await R12Rec.CreatedAsync(await DependsOnAsync(w.Dana.Client, parent, child2), "P-0040 depends on P-0042");
        return new Family(w, parent, child1, child2);
    }

    private async Task FamilyUnchangedAsync(Family f, string what)
    {
        foreach (var p in new[] { f.Parent, f.Child1, f.Child2 }) Assert.True(await StatusAsync(fx, f.W.X.Org, p) == "current", $"{what}: {p} stays current");
        Assert.True(await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Cancelled)) == 0, $"{what}: no cancelled row");
        Assert.True(await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", ChildKept)) == 0, $"{what}: no child_kept row");
        Assert.True(await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = ANY(@ids)", ("ids", new[] { f.Parent, f.Child1, f.Child2 })) == 0,
            $"{what}: no retention stamp");
    }

    [Fact] // item 7 (red): decisions P-0041 cancel, P-0041 cancel, P-0042 keep: 422 child_decision_duplicate naming P-0041 (item 7: P-0041 cancelled twice, two audit rows and two stamps); nothing persists
    public async Task RR7_GivenChildCancelledTwice_WhenCancelled_Then422AndNothingPersisted()
    {
        var f = await FamilyAsync("rf-r7a");
        var body = await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete",
            decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]), 422, DecisionDuplicate, null,
            "a child decided twice");
        Assert.Contains(f.Child1.ToString(), body, StringComparison.OrdinalIgnoreCase);
        await FamilyUnchangedAsync(f, "cancel twice");
    }

    [Fact] // item 7 (red): decisions P-0041 keep, P-0041 cancel, P-0042 keep (order dependent today) are 422 child_decision_duplicate; nothing persists
    public async Task RR7_GivenChildKeptAndCancelled_WhenCancelled_Then422AndNothingPersisted()
    {
        var f = await FamilyAsync("rf-r7b");
        await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete",
            decisions: [Decision(f.Child1, "keep"), Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]), 422, DecisionDuplicate, null, "keep and cancel of one child");
        await FamilyUnchangedAsync(f, "keep and cancel");
    }

    [Fact] // item 7 sibling: one decision per child (P-0041 cancel, P-0042 keep) still cancels the parent and P-0041 and keeps P-0042 (SAF-51-AC2 unchanged)
    public async Task RR7_Sibling_GivenOneDecisionPerChild_WhenCancelled_ThenCancelAndKeep()
    {
        var f = await FamilyAsync("rf-r7s");
        await R9Calc.OkAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]),
            "one decision per child");
        Assert.Equal("cancelled", await StatusAsync(fx, f.W.X.Org, f.Parent));
        Assert.Equal("cancelled", await StatusAsync(fx, f.W.X.Org, f.Child1));
        Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, f.Child2));
        Assert.Equal(1L, await AuditNamingAsync(fx, f.W.X.Org, Cancelled, f.Child1));
    }

    [Fact] // item 7 cross-org: Bravo's administrator cancelling Alpha's P-0040 with a duplicate decision gets the same 404 body as a random permit id; nothing persists
    public async Task RR7_CrossOrg_GivenAlphaFamily_WhenBravoCancels_ThenUnknownId404()
    {
        var f = await FamilyAsync("rf-r7-iso");
        var b = await BravoAsync(fx, "rf-r7-b");
        object[] dup = [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")];
        var unknown = await R5.NotFoundAsync(await CancelAsync(b.AdminA, Guid.CreateVersion7(), "Entry complete", decisions: dup), "random permit");
        Assert.Equal(unknown, await R5.NotFoundAsync(await CancelAsync(b.AdminA, f.Parent, "Entry complete", decisions: dup), "Bravo cancels Alpha's parent"));
        await FamilyUnchangedAsync(f, "Bravo");
    }

    // ================================================================================= RR8 (item 8): no host clock in PermitService

    private static string BackendRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
            if (File.Exists(Path.Combine(dir.FullName, "backend", "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "backend");
        }

        throw new InvalidOperationException("backend root (Wrenchwell.sln) not found from " + AppContext.BaseDirectory);
    }

    [Fact] // item 8 (red, structural): PermitService.cs reads no host clock (clock.UtcNow at ResolveVersionAsync's "today" and EndLinkAsync's ended_at today); the database clock (NowAsync / DbClock.NowAsync) is used instead
    public void RR8_GivenPermitService_WhenScanned_ThenNoHostClock()
    {
        var file = Path.Combine(BackendRoot(), "src", "Wrenchwell.Modules.Work", "PermitService.cs");
        var lines = File.ReadAllLines(file);
        string[] banned = ["clock.UtcNow", "DateTimeOffset.UtcNow", "DateTime.UtcNow"];
        // Run 12 RF (disclosed amendment, F735): the in-force version resolution (ResolveVersionAsync) is a business-date decision on the site-local
        // day of IClock (F557, the clock engine); exactly that line carries the product marker and is excluded, at most one such line
        const string BusinessDate = "business date (F557, F735)";
        Assert.True(lines.Count(l => l.Contains(BusinessDate, StringComparison.Ordinal)) <= 1, "at most one business-date line (F735)");
        var hits = lines.Select((l, i) => (Line: i + 1, Text: l.Trim())).Where(x => !x.Text.StartsWith("//", StringComparison.Ordinal) && !x.Text.StartsWith("///", StringComparison.Ordinal)
            && !(x.Text.Contains(BusinessDate, StringComparison.Ordinal) && x.Text.Contains("LocalDateAsync", StringComparison.Ordinal))
            && banned.Any(b => x.Text.Contains(b, StringComparison.Ordinal))).Select(x => $"{x.Line}: {x.Text}").ToList();
        Assert.True(hits.Count == 0, "PermitService reads the database clock only (K749, item 8); host clock reads: " + string.Join(" | ", hits));
        Assert.Contains("DbClock.NowAsync", File.ReadAllText(file), StringComparison.Ordinal); // detector control: the scan reads the real file
    }

    [Fact] // item 8 sibling (behaviour kept): ending a permit link stamps ended_at by the database clock (within a minute of clock_timestamp()), never the 2027 IClock day
    public async Task RR8_Sibling_GivenLinkEnded_WhenRead_ThenEndedAtIsTheDatabaseClock()
    {
        var f = await FamilyAsync("rf-r8s");
        var link = await fx.AsAppAsync(f.W.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.permit_link WHERE permit_id = @p AND target_permit_id = @c", ("p", f.Parent), ("c", f.Child2)));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(f.W.Dana.Client, $"{Permits}/{f.Parent}/links/{link}/end", new { }), "Dana ends the link to P-0042");
        var drift = await fx.AsAppAsync(f.W.X.Org, c => Sql.ScalarAsync<double>(c,
            "SELECT abs(extract(epoch FROM (ended_at - clock_timestamp()))) FROM app.permit_link WHERE id = @l", ("l", link)));
        Assert.True(drift < 60, $"ended_at is the database clock (item 8: the 2027 IClock instant); seconds from clock_timestamp(): {drift}");
    }

    [Fact] // item 8 cross-org: Bravo's administrator ending Alpha's permit link gets the same 404 body as a random permit id; the link stays open
    public async Task RR8_CrossOrg_GivenAlphaLink_WhenBravoEnds_ThenUnknownId404()
    {
        var f = await FamilyAsync("rf-r8-iso");
        var b = await BravoAsync(fx, "rf-r8-b");
        var link = await fx.AsAppAsync(f.W.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.permit_link WHERE permit_id = @p AND target_permit_id = @c", ("p", f.Parent), ("c", f.Child2)));
        var unknown = await R5.NotFoundAsync(await R9Calc.OpPostAsync(b.AdminA, $"{Permits}/{Guid.CreateVersion7()}/links/{link}/end", new { }), "random permit");
        Assert.Equal(unknown, await R5.NotFoundAsync(await R9Calc.OpPostAsync(b.AdminA, $"{Permits}/{f.Parent}/links/{link}/end", new { }), "Bravo ends Alpha's link"));
        Assert.Equal(1L, await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM app.permit_link WHERE id = @l AND ended_at IS NULL", ("l", link)));
    }
}
