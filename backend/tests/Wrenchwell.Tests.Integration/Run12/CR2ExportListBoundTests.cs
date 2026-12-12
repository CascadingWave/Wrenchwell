using System.Diagnostics;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json finding 2 under the Developer
/// disposition CR2-2 (push the site/requester predicate into SQL and cap the pages scanned). Re-read on disk at the head: ExportService.ListAsync
/// (ExportService.cs:556-580) pages through every manifest the coarse SQL filter keeps (for a site-limited caller: every single-record export of
/// the organization) and calls VisibleAsync per row - for an asset export SiteScopeAllowsAsync runs the asset and location queries and the grant
/// read - until 200 rows are visible or the table ends: a caller who sees few rows makes one request scan the whole table. QA contract (each
/// lives here once; the Developer honours it or raises it):
/// E2a. (red, performance; the QA performance-coverage case) Alex requested 5,000 single-record asset exports of a Plant 1 ("South") asset
///      (set-up SQL, newer than Ivy's); Ivy (records.view and records.export at Main Plant only) requested 3 asset exports of a Main Plant asset
///      (set-up SQL, the oldest rows). GET /exports by Ivy answers 200 within 1,500 ms (one warm-up request first) and lists exactly her 3
///      exports - today about 5,000 VisibleAsync calls in the request (measured at the head: 2,005 ms for 2,000 rows, about 1 ms per row).
/// E2b. (guard, sibling: correctness the bound must keep) the same world plus one export by Alex of the Main Plant asset (newest): Ivy's list
///      holds it and her own 3 (a visible colleague's export is still listed), and no South export. A cap on the pages scanned alone (without the
///      predicate in SQL) would lose Ivy's oldest rows behind the 5,000 invisible ones; this case pins that it may not.
/// E2c. (guard, cross-org) Bravo's administrator (all sites) lists none of Alpha's exports.
/// The structural half (a bound on the pages scanned in ListAsync) is Wrenchwell.Tests.Structural/Run12RoundCR2Tests S2a.
/// Assumption: the 1,500 ms bound is the stated threshold for this list (a test database on the developer machine); the rows are seeded directly
/// (export_manifest has no trigger that a set-up insert would bypass in a way the list reads). Synthetic data only; R12Pack.OrgAsync at
/// 2027-03-01 (R9Clk).
/// </summary>
public sealed class CR2ExportListBoundTests(TestDatabase fx)
{
    private const int Invisible = 5000;
    private const int BoundMs = 1500;

    private sealed record W(R9Calc.Ctx X, R2Pack.Person Ivy, Guid SouthAsset, Guid MainAsset, List<Guid> Ivys);

    private Task SeedAsync(Guid org, Guid requester, Guid asset, int count, int secondsBack, int step = 1) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO audit.export_manifest (org_id, id, export_kind, scope, requested_by, requested_at, schema_version, formats, created_by, updated_by)
            SELECT @o, uuidv7(), 'single_record', jsonb_build_object('entity_type', 'asset', 'entity_id', @a::text), @r,
                   clock_timestamp() - make_interval(secs => @s + g * @st), '1.0', ARRAY['electronic'], @r, @r
            FROM generate_series(1, @n) g
            """, ("o", org), ("a", asset), ("r", requester), ("s", secondsBack), ("st", step), ("n", count));

    private Task<List<Guid>> IdsAsync(Guid org, Guid requester, Guid asset) =>
        fx.AsAppAsync(org, async c => (await Sql.RowsAsync(c, "SELECT id::text FROM audit.export_manifest WHERE requested_by = @r AND scope->>'entity_id' = @a::text",
            ("r", requester), ("a", asset))).Select(Guid.Parse).ToList());

    private async Task<W> WorldAsync(string key)
    {
        var x = await R12Pack.OrgAsync(fx, "cr22" + key, R12Rec.Mar1);
        var south = await R2Pack.AssetAsync(fx, x, x.South, "Pump P-1 (QA32)", "PP");
        var main = await R2Pack.AssetAsync(fx, x, x.Main, "Fan F-2 (QA32)", "FF");
        var ivy = await R4P.PersonAsync(fx, x, "Ivy", [x.Main], "records.view", "records.export");
        await SeedAsync(x.Org, ivy.Id, main, 3, 864000);            // Ivy's own 3: ten days back, the oldest rows
        await SeedAsync(x.Org, x.AdminAId, south, Invisible, 60);   // Alex's 5,000 South exports: newer
        return new W(x, ivy, south, main, await IdsAsync(x.Org, ivy.Id, main));
    }

    private static async Task<string> ListTextAsync(ApiClient c, string who)
    {
        var res = await c.GetAsync(R2Pack.Exports);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{who}: GET /exports answers 200: {(int)res.StatusCode} {text}");
        return text;
    }

    [Fact] // E2a (red, performance): Ivy (Main Plant only) lists her 3 exports behind 5,000 invisible South exports within 1,500 ms (today one VisibleAsync per row)
    public async Task CR2_2_GivenManyInvisibleManifests_WhenSiteLimitedUserLists_ThenOwnRowsWithinBound()
    {
        var w = await WorldAsync("a");
        Assert.Equal(3, w.Ivys.Count); // premise
        await w.Ivy.Client.GetAsync($"{R2Pack.Exports}?kind=tenant_full"); // warm-up (sign-in, grants, JIT), filtered out in SQL for a site-limited caller
        var watch = Stopwatch.StartNew();
        var text = await ListTextAsync(w.Ivy.Client, "Ivy");
        watch.Stop();
        foreach (var id in w.Ivys) Assert.Contains(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(w.SouthAsset.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.True(watch.ElapsedMilliseconds <= BoundMs,
            $"E2a (CR2-2): GET /exports for a site-limited caller behind {Invisible} invisible manifests took {watch.ElapsedMilliseconds} ms (bound {BoundMs} ms)");
    }

    [Fact] // E2b (guard, sibling): a visible colleague's export (Alex, Main Plant asset) and Ivy's own 3 are listed; no South export
    public async Task CR2_2_Sibling_GivenVisibleColleagueExport_WhenSiteLimitedUserLists_ThenListedWithOwn()
    {
        var w = await WorldAsync("b");
        await SeedAsync(w.X.Org, w.X.AdminAId, w.MainAsset, 1, 0);
        var colleague = Assert.Single(await IdsAsync(w.X.Org, w.X.AdminAId, w.MainAsset));
        var text = await ListTextAsync(w.Ivy.Client, "Ivy");
        Assert.Contains(colleague.ToString(), text, StringComparison.OrdinalIgnoreCase);
        foreach (var id in w.Ivys) Assert.Contains(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(w.SouthAsset.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // E2c (guard, cross-org): Bravo's administrator lists none of Alpha's exports
    public async Task CR2_2_CrossOrg_GivenAlphaManifests_WhenBravoLists_ThenNone()
    {
        var w = await WorldAsync("x");
        var b = await R12Pack.OrgAsync(fx, "cr22x-b", R12Rec.Mar1);
        var text = await ListTextAsync(b.AdminA, "Bravo");
        foreach (var id in w.Ivys) Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(w.SouthAsset.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(w.MainAsset.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }
}
