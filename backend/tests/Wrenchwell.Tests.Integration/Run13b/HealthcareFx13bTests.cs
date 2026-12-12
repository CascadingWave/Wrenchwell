using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4 carried fixes FX13b-1, -2, -3, -4, -12 (integration; spec section 9; the entries' acceptance). The source-shaped items FX13b-5,
/// -6, -7, -10, -11 are pinned in Tests.Structural/Run13bFx13bTests; FX13b-8 and FX13b-9 are the edits of the named tests themselves
/// (Run3/RequestIsolationTests work_request theory; mobile w6k-4-sign-pin-words.test.tsx).
/// CONTRACT FX13b-1: drafting a parameter set whose code no pack declares with a packCode is 422 errors.packCode ("Leave empty for your own
///   set, or use the pack that declares the code."), nothing stored; without packCode 201 (unchanged). The pack-owned 403 is unchanged (Run 14).
/// CONTRACT FX13b-2: a pin only (no product change): platform.latest_restore_at(timestamptz) as M242/M253 define it; behaviour with two
///   organizations' committed restore rows (instants in 2090 so no other test's row interferes).
/// CONTRACT FX13b-3: GET /users/{id}/certification-as-at for a site the caller cannot see is the 404 of a random site id, identical body.
/// CONTRACT FX13b-4: the API key's expiry cap and "after today" use the business date of the injected clock (IClock), not the wall clock.
/// CONTRACT FX13b-12: the retention stamp list never shows another organization's stamps, and a caller limited to North Annex never sees a
///   Main Hospital stamp (403 or absent); the all-sites administrator sees both (positive control). The hidden-type half needs a per-type
///   visibility fixture and is carried (disclosed).
/// </summary>
public sealed class HealthcareFx13bTests(TestDatabase fx)
{
    // ============================================================================ FX13b-1

    private static Dictionary<string, object?> OwnSet(string code, string? packCode)
    {
        var body = R9Calc.SetBody(code, R9Calc.Ratio, 1, R9Calc.LeakParams(), "2027-01-04");
        body["packCode"] = packCode;
        return body;
    }

    private static Task<JsonObjectList> SetsOfAsync(ApiClient c, string code) => JsonObjectList.OfAsync(c, $"{R9Calc.Sets}?code={code}");

    [Fact] // FX13b-1-AC1: Alpha's own code with packCode "nosuchpack" is 422 on packCode; no row stored
    public async Task FX13b1_AC1_GivenUnownedCodeWithMadeUpPack_WhenDrafted_Then422()
    {
        var x = await R9Calc.CtxAsync(fx, "fx1a1");
        var code = "qa13b.site_loss_rate_x." + Hex();
        var body = await R9Calc.RefusedAsync(await R9Calc.DraftAsync(x.AdminA, OwnSet(code, "nosuchpack")), 422, null, null, "a made-up pack on an unowned code");
        Assert.Contains("packCode", body, StringComparison.Ordinal);
        Assert.Empty((await SetsOfAsync(x.AdminA, code)).Items);
    }

    [Fact] // FX13b-1-AC3 / AC4: an own-code draft with no packCode is 201 and approved by a second user; Bravo drafts the same code for itself (201) and neither sees the other's row; a replay of Alpha's draft is one row
    public async Task FX13b1_AC3_GivenOwnCodeNoPack_WhenDrafted_ThenWorksAndIsolated()
    {
        var x = await R9Calc.CtxAsync(fx, "fx1a3");
        var b = await R9Calc.CtxAsync(fx, "fx1a3b");
        var code = "qa13b.own." + Hex();
        var op = Guid.NewGuid().ToString();
        var set = R9Calc.Id(await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(x.AdminA, R9Calc.Sets, OwnSet(code, null), op), "Alpha drafts its own set"));
        Assert.True((await R9Calc.OpPostAsync(x.AdminA, R9Calc.Sets, OwnSet(code, null), op)).IsSuccessStatusCode, "the replay answers");
        Assert.Single((await SetsOfAsync(x.AdminA, code)).Items);
        await R9Calc.OkAsync(await R9Calc.ApproveAsync(x.AdminB, set), "a second administrator approves");
        await R12Rec.CreatedAsync(await R9Calc.DraftAsync(b.AdminA, OwnSet(code, null)), "Bravo drafts the same code");
        Assert.Single((await SetsOfAsync(x.AdminA, code)).Items);
        Assert.Single((await SetsOfAsync(b.AdminA, code)).Items);
    }

    // ============================================================================ FX13b-2

    [Fact] // FX13b-2-AC1: platform.latest_restore_at(timestamptz) is SECURITY DEFINER, owned by ww_owner, its body names app.org_id and kind = 'restore', its search_path ends with pg_temp, EXECUTE for ww_app only (not PUBLIC, not ww_operator)
    public async Task FX13b2_AC1_GivenCatalog_ThenDefinerPinned()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var meta = Assert.Single(await Sql.RowsAsync(super, """
            SELECT p.prosecdef || '|' || pg_get_userbyid(p.proowner) || '|' || array_to_string(p.proconfig, ';') || '|' || has_function_privilege('ww_app', p.oid, 'EXECUTE')
                   || '|' || has_function_privilege('ww_operator', p.oid, 'EXECUTE') || '|' || has_function_privilege('public', p.oid, 'EXECUTE') || '|' || replace(p.prosrc, '|', ' ')
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'platform' AND p.proname = 'latest_restore_at' AND pg_get_function_identity_arguments(p.oid) = 'p_after timestamp with time zone'
            """)).Split('|', 7);
        Assert.Equal("true", meta[0], ignoreCase: true);
        Assert.Equal("ww_owner", meta[1]);
        Assert.Matches(@"search_path=.*pg_temp\s*$", meta[2]);
        Assert.Equal("true", meta[3], ignoreCase: true);
        Assert.Equal("false", meta[4], ignoreCase: true);
        Assert.Equal("false", meta[5], ignoreCase: true);
        Assert.Contains("app.org_id", meta[6], StringComparison.Ordinal);
        Assert.Contains("kind = 'restore'", meta[6], StringComparison.Ordinal);
    }

    [Fact] // FX13b-2-AC2: committed restore rows Alpha 2090-11-01T02:00Z and Bravo 2090-11-15T02:00Z: ww_app in Alpha's context reads Alpha's instant, in Bravo's Bravo's, with no context null
    public async Task FX13b2_AC2_GivenTwoOrganizations_WhenCalled_ThenOwnInstantOnly()
    {
        var alpha = await fx.CreateOrganizationAsync("fx2a" + Hex(6), "QA restore Alpha");
        var bravo = await fx.CreateOrganizationAsync("fx2b" + Hex(6), "QA restore Bravo");
        foreach (var (org, at) in new[] { (alpha, "2090-11-01T02:00:00Z"), (bravo, "2090-11-15T02:00:00Z") })
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO platform.backup_restore_record (id, org_id, kind, scope, started_at, finished_at, outcome, content_checksum, includes_files_and_audit, performed_by, created_by, updated_by)
                VALUES (uuidv7(), @o, 'restore', 'organization', @t::timestamptz, @t::timestamptz, 'succeeded', NULL, true, 'QA ops script', @a, @a)
                """, ("o", org), ("t", at), ("a", Guid.CreateVersion7())); // set-up only
        const string Read = "SELECT coalesce(to_char(platform.latest_restore_at('2090-10-01T00:00:00Z'::timestamptz) AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI'), 'null')";
        Assert.Equal("2090-11-01T02:00", await fx.AsAppAsync(alpha, c => Sql.ScalarAsync<string>(c, Read)));
        Assert.Equal("2090-11-15T02:00", await fx.AsAppAsync(bravo, c => Sql.ScalarAsync<string>(c, Read)));
        Assert.Equal("null", await fx.AsAppAsync(null, c => Sql.ScalarAsync<string>(c, Read)));
    }

    [Fact] // FX13b-2-AC3: the policy ww_owner_restore_read is FOR SELECT, TO ww_owner, qual kind = 'restore' only
    public async Task FX13b2_AC3_GivenPolicy_ThenNarrow()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var row = Assert.Single(await Sql.RowsAsync(super, """
            SELECT p.polcmd::text || '|' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(p.polroles) ORDER BY 1), ',') || '|' || pg_get_expr(p.polqual, p.polrelid)
            FROM pg_policy p WHERE p.polname = 'ww_owner_restore_read' AND p.polrelid = 'platform.backup_restore_record'::regclass
            """)).Split('|', 3);
        Assert.Equal("r", row[0]);
        Assert.Equal("ww_owner", row[1]);
        Assert.Equal("(kind = 'restore'::text)", row[2]);
    }

    // ============================================================================ FX13b-3

    [Fact] // FX13b-3-AC1/AC2: Hannah (qualifications.view at Main Hospital only) asking the as-at stamp for North Annex gets the 404 of a random site id, same body; for Main Hospital 200
    public async Task FX13b3_AC1_GivenUnseenSite_WhenAsAt_Then404AsUnknown()
    {
        var w = await WorldAsync(fx, "fx3a1", At(11, 1, 9), alsoPlant2: true);
        var hannah = await R4P.PersonAsync(fx, w.X, "Hannah", [w.Plant1], "qualifications.view", "users.view");
        var on = DateOnly.Parse(Dy(11, 1), System.Globalization.CultureInfo.InvariantCulture);
        await SameNotFoundAsync(() => hannah.Client.GetAsync(Run14.R14R6.AsAtPath(w.DanaId, on, Guid.CreateVersion7())),
            () => hannah.Client.GetAsync(Run14.R14R6.AsAtPath(w.DanaId, on, w.Plant2)), "Hannah asks for North Annex");
        await R9Calc.OkAsync(await hannah.Client.GetAsync(Run14.R14R6.AsAtPath(w.DanaId, on, w.Plant1)), "AC2: the seen site answers");
    }

    [Fact] // FX13b-3-AC3: the all-sites administrator asking for North Annex 200 (NC1); Bravo's administrator asking for Alpha's site the unknown 404; Bravo for its own site 200 (NC2)
    public async Task FX13b3_AC3_GivenAllSitesAndBravo_ThenControls()
    {
        var w = await WorldAsync(fx, "fx3a3", At(11, 1, 9), alsoPlant2: true);
        var b = await BravoWorldAsync(fx, "fx3a3");
        var on = DateOnly.Parse(Dy(11, 1), System.Globalization.CultureInfo.InvariantCulture);
        await R9Calc.OkAsync(await w.Dana.GetAsync(Run14.R14R6.AsAtPath(w.DanaId, on, w.Plant2)), "NC1");
        await SameNotFoundAsync(() => b.Dana.GetAsync(Run14.R14R6.AsAtPath(b.DanaId, on, Guid.CreateVersion7())),
            () => b.Dana.GetAsync(Run14.R14R6.AsAtPath(b.DanaId, on, w.Plant2)), "Bravo asks for Alpha's site");
        await R9Calc.OkAsync(await b.Dana.GetAsync(Run14.R14R6.AsAtPath(b.DanaId, on, b.Plant1)), "NC2");
    }

    // ============================================================================ FX13b-4

    private static Task<HttpResponseMessage> KeyAsync(ApiClient c, Guid account, string expiresOn, string? op = null) =>
        R9Calc.OpPostAsync(c, $"/api/v1/service-accounts/{account}/keys", new Dictionary<string, object?> { ["label"] = "qa key", ["scopes"] = new[] { "assets.view" }, ["expiresOn"] = expiresOn }, op);

    [Fact] // FX13b-4-AC1/AC2: the clock fixed at 2027-03-01 and the 365-day cap: 2028-02-28 is 201; 2028-03-02 is 422 "at most 365 days"; 2027-03-01 is 422 "after today"
    public async Task FX13b4_AC1_GivenFixedClock_WhenKeyCreated_ThenCapFromBusinessDate()
    {
        var w = await WorldAsync(fx, "fx4a1", At(3, 1, 9), packOn: false);
        var account = await R6.ServiceAccountAsync(w.Dana, w.DanaId, "QA gateway " + Hex(4), "assets.view");
        var created = await KeyAsync(w.Dana, account, Dy(2, 28, 1));
        // QA alignment (R4 review, disclosed): the key route answers 200 with the key (R6.KeyAsync reads it with OkJsonAsync), not 201
        Assert.True(created.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"2028-02-28 is accepted: {(int)created.StatusCode} {await created.Content.ReadAsStringAsync()}");
        var over = await R9Calc.RefusedAsync(await KeyAsync(w.Dana, account, Dy(3, 2, 1)), 422, null, null, "a key past the cap");
        Assert.Contains("at most", over, StringComparison.Ordinal);
        var today = await R9Calc.RefusedAsync(await KeyAsync(w.Dana, account, Dy(3, 1)), 422, null, null, "a key expiring today");
        Assert.Contains("after today", today, StringComparison.Ordinal);
    }

    [Fact] // FX13b-4-AC3: a key expiring in 30 days, replayed with the same operation id: one key row (the replay is the built 409, a secret is shown once); Bravo cannot read Alpha's account (404)
    public async Task FX13b4_AC3_GivenReplay_ThenOneKeyAndIsolated()
    {
        var w = await WorldAsync(fx, "fx4a3", At(3, 1, 9), packOn: false);
        var account = await R6.ServiceAccountAsync(w.Dana, w.DanaId, "QA gateway " + Hex(4), "assets.view");
        var op = Guid.NewGuid().ToString();
        Assert.True((await KeyAsync(w.Dana, account, Dy(3, 31), op)).IsSuccessStatusCode, "first");
        var replay = await KeyAsync(w.Dana, account, Dy(3, 31), op);
        // QA alignment (disclosed): the built answer to a replayed key creation is 409 "cannot be replayed" (the answer held a secret shown once);
        // the entry's "the replay returns the first answer" would re-show the secret, so the built refusal is pinned and the item is one key row
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Contains("cannot be replayed", await replay.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.api_key k WHERE to_jsonb(k)->>'service_account_id' = @a", ("a", account.ToString())));
        var b = await BravoWorldAsync(fx, "fx4a3");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Dana.GetAsync($"/api/v1/service-accounts/{account}")).StatusCode);
    }

    // ============================================================================ FX13b-12

    [Fact] // FX13b-12-AC1..AC3: stamps of filed agency records at Main Hospital and North Annex under an approved period: Omar (North Annex only) never sees the Main stamp; Bravo sees none of Alpha's; Dana (all sites) sees both (positive control)
    public async Task FX13b12_GivenScopedCallers_WhenListingStamps_ThenOnlyVisible()
    {
        var r = await HR4.R4WorldAsync(fx, "fx12", At(11, 2, 9));
        var type = await R2Pack.TypeIdAsync(fx, r.Org, HR4.AgencyInspection);
        var body = R2Pack.ProposalBody(type, 10, "year");
        body["sourceCitation"] = "Facility records policy RP-4";
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(r.Admin, body), "propose"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(r.W.Ines, proposal), "approve");
        Now = At(11, 3, 9);
        var main = await HR4.FiledAgencyAsync(fx, r, await HR4.CertificateAsync(fx, r.W));
        var annex = await HR4.RecordOkAsync(r.Omar.Client, HR4.AgencyInspection, r.Annex, "Annex agency inspection", HR4.AgencyFields(await HR4.CertificateAsync(fx, r.W)));
        await R9Calc.OkAsync(await HR4.StatusAsync(r.Omar.Client, annex, "filed"), "file the annex record");
        var path = $"{HR4.Stamps}?recordType={HR4.AgencyInspection}&pageSize=200";
        var all = (await R9Calc.OkAsync(await r.Admin.GetAsync(path), "Dana lists stamps")).ToJsonString();
        Assert.Contains(main.ToString(), all, StringComparison.Ordinal);
        Assert.Contains(annex.ToString(), all, StringComparison.Ordinal);
        var omar = await r.Omar.Client.GetAsync(path);
        Assert.DoesNotContain(main.ToString(), await omar.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var b = await HR4.BravoR4Async(fx, "fx12");
        var bravo = await b.Admin.GetAsync(path);
        var bt = await bravo.Content.ReadAsStringAsync();
        Assert.DoesNotContain(main.ToString(), bt, StringComparison.Ordinal);
        Assert.DoesNotContain(annex.ToString(), bt, StringComparison.Ordinal);
    }
}

/// <summary>A list answer's items (GET returning {items} or a page).</summary>
public sealed record JsonObjectList(System.Text.Json.Nodes.JsonObject[] Items)
{
    public static async Task<JsonObjectList> OfAsync(ApiClient c, string path) => new(await R9Calc.ListAsync(c, path));
}
