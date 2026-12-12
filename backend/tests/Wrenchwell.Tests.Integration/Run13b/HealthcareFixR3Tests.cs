using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using Wrenchwell.Tests.Integration.Run12;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3 review fix items (QA, red first; the orchestrator's review of 6d6522d2..2f1d63e7, FX3), integration part. The structural half
/// (item 2: the retire and return fallbacks read the content version IN FORCE through one shared helper over PackContentPins.SwitchedOn) is
/// in Tests.Structural/Run13bFixR3Tests.
/// CONTRACT FX3-1: a PUBLIC intake request in a category with urgency_floor urgent and a visitor urgency of low stores urgent (the floor raises,
///   never lowers; PublicIntakeService applies RequestUrgencyFloor.Apply as the staff path does).
/// CONTRACT FX3-3: InternalLimitNotices tells nobody and writes no internal_limit_passed row when the pack is switched OFF at the record's site
///   by a site-level override, even while the organization-level switch is on (the effective switch: site override wins, PackSwitchService.Effective).
/// CONTRACT FX3-4: a staff request replay (same operation id, same body) in a category with a floor and a safety flag answers the first result
///   (200 or 201, the same request id), never 422; one request row.
/// CONTRACT FX3-5: POST /assets/pack-flags/bulk with BOTH assetIds and filter is 422 naming assetIds or filter; nothing changes.
/// CONTRACT FX3-8: a pack request category whose name AND "name (pack)" are both held by active licensee categories still provisions at
///   switch-on, once, under a free name (no 23505, the switch-on succeeds, no active name is duplicated).
/// </summary>
public sealed class HealthcareFixR3Tests(TestDatabase fx)
{
    [Fact] // FX3-1: the public link, the life-safety category (floor urgent), the visitor picks low: the stored urgency is urgent
    public async Task Fix1_GivenPublicRequestBelowFloor_WhenSubmitted_ThenStoredAtFloor()
    {
        var x = await RqQa.SetupAsync(fx, "r13b-fx31-" + Hex(4));
        var packId = await LoadShippedAsync(fx);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.Admin, packId, "on", x.Site, "Hospital wing live", Confirmations(Root())), "the healthcare pack on at the main site");
        var category = await PackCategoryAsync(fx, x.Org);
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx);
        var form = await RqQa.FormAsync(c, link.Token);
        var body = RqQa.Submission(form, x.S.Room1, RqQa.Email("una"), description: "Smoke smell near the stairwell " + Hex(4), urgency: "low");
        body["categoryId"] = category;
        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, form, body));
        var id = await fx.RequestIdAsync(x.Org, code);
        Assert.Equal("urgent", (await RequestRowAsync(fx, x.Org, id)).Urgency);
    }

    [Fact] // FX3-3: the pack on for the organization, switched off at North Campus by a site-level override (set-up SQL): the internal limit sweep sends nothing and writes no row
    public async Task Fix3_GivenSiteOffOverrideUnderOrgOn_WhenSwept_ThenNoNotice()
    {
        var i = await HR2.ImpWorldAsync(fx, "fx33");
        await HR2.SettingOkAsync(i, HR2.EscalationRolesKey, new[] { HR2.EngineeringManager });
        await HR2.SettingOkAsync(i, HR2.InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        var id = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        // set-up only, never asserted: an organization-level ON row, and the site row turned into an OFF override (the switch-off route refuses while the impairment is open)
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_switch (org_id, id, pack_id, scope, site_id, state, content_version_id, change_reason, effective_from, created_by, updated_by)
            SELECT org_id, @nid, pack_id, 'organization', NULL, 'on', content_version_id, 'Organization-wide (QA FX3-3)', effective_from, created_by, updated_by
            FROM app.pack_switch WHERE org_id = @o AND pack_id = @p AND site_id = @s ORDER BY id DESC LIMIT 1
            """, ("nid", Guid.CreateVersion7()), ("o", i.Org), ("p", i.W.PackId), ("s", i.Site));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET state = 'off' WHERE org_id = @o AND pack_id = @p AND site_id = @s",
            ("o", i.Org), ("p", i.W.PackId), ("s", i.Site));
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 1));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(0L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
    }

    [Fact] // FX3-3 control: with the organization row on and NO site override, the same sweep tells Tom once (the effective switch is on)
    public async Task Fix3_Control_GivenOrgOnNoOverride_WhenSwept_ThenTold()
    {
        var i = await HR2.ImpWorldAsync(fx, "fx33c");
        await HR2.SettingOkAsync(i, HR2.EscalationRolesKey, new[] { HR2.EngineeringManager });
        await HR2.SettingOkAsync(i, HR2.InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        var id = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 1));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(1L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
    }

    [Fact] // FX3-4: a staff request in the life-safety category (floor urgent, safety flag) with urgency low and no safety tick, sent twice with the same operation id: the second answer is the first request (no 422); one row
    public async Task Fix4_GivenFloorAndFlagCategory_WhenReplayed_ThenFirstAnswer()
    {
        var w = await WorldAsync(fx, "fx34", At(5, 10, 9));
        var room = await RoomAsync(fx, w, "Ward 2 corridor");
        var category = await PackCategoryAsync(fx, w.Org);
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "requests.create", "requests.view");
        var body = RequestBody(w.Plant1, room, category, urgency: "low", description: "Sprinkler head painted over " + Hex(4));
        var op = Guid.NewGuid().ToString();
        var first = await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(lena.Client, Requests, body, op), "the first send");
        var again = await R9Calc.OpPostAsync(lena.Client, Requests, body, op);
        var text = await again.Content.ReadAsStringAsync();
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"the replay answers the first result: {(int)again.StatusCode} {text}");
        Assert.Equal(R9Calc.S(first, "id"), R9Calc.S(JsonNode.Parse(text), "id"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_request WHERE description = @d", ("d", (string)body["description"]!)));
    }

    [Fact] // FX3-4 (red half): in a licensee category with no floor and no flag, the same operation id replayed with a DIFFERENT urgency (low, then urgent) is 422 (the would-be stored urgency differs); today the compare is skipped whenever a category is named
    public async Task Fix4_GivenCategoryReplayWithOtherUrgency_ThenRefused()
    {
        var w = await WorldAsync(fx, "fx34r", At(5, 10, 9));
        var room = await RoomAsync(fx, w, "Ward 3 corridor");
        var created = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, Categories, new Dictionary<string, object?>
        {
            ["name"] = "Door closer noisy " + Hex(3), ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(),
            ["note"] = "Licensee category (synthetic)", ["rowVersion"] = null,
        }), "a licensee category with no floor");
        var mine = R9Calc.Id(created["category"] as JsonObject ?? created);
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "requests.create", "requests.view");
        var description = "Door closer squeals " + Hex(4);
        var op = Guid.NewGuid().ToString();
        await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(lena.Client, Requests, RequestBody(w.Plant1, room, mine, urgency: "low", description: description), op), "the first send");
        var changed = await R9Calc.OpPostAsync(lena.Client, Requests, RequestBody(w.Plant1, room, mine, urgency: "urgent", description: description), op);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_request WHERE description = @d", ("d", description)));
    }

    [Fact] // FX3-5: the bulk pack flag with both assetIds and a filter is 422 naming assetIds or filter; the door keeps no flag; a body with only assetIds works (control)
    public async Task Fix5_GivenAssetIdsAndFilter_WhenBulk_Then422()
    {
        var w = await WorldAsync(fx, "fx35", At(5, 3, 8));
        var door = await DoorIdAsync(fx, w, "D-351");
        var res = await BulkAsync(w.Dana, BulkBody(Corridor, true, [door], filter: new Dictionary<string, object?> { ["siteId"] = w.Plant1, ["classId"] = null, ["locationId"] = null }));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && (text.Contains("assetIds", StringComparison.Ordinal) || text.Contains("filter", StringComparison.Ordinal)),
            $"422 naming assetIds or filter: {(int)res.StatusCode} {text}");
        Assert.Equal(0L, await LiveFlagAsync(fx, w, door, Corridor));
        await R9Calc.OkAsync(await BulkAsync(w.Dana, BulkBody(Corridor, true, [door])), "assetIds alone (control)");
        Assert.Equal(1L, await LiveFlagAsync(fx, w, door, Corridor));
    }

    [Fact] // FX3-8: active licensee categories named "Life-safety concern" AND "Life-safety concern (pack)" exist before switch-on: the switch-on succeeds and provisions the pack category once under a free name
    public async Task Fix8_GivenBothNamesTaken_WhenSwitchedOn_ThenFreeNameOnce()
    {
        var w = await WorldAsync(fx, "fx38", At(5, 10, 9), packOn: false);
        foreach (var name in new[] { "Life-safety concern", "Life-safety concern (pack)" })
            await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, Categories, new Dictionary<string, object?>
            {
                ["name"] = name, ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(), ["note"] = "Licensee category (synthetic)",
                ["rowVersion"] = null,
            }), "the licensee category " + name);
        await SwitchOnAsync(w, w.Plant1, Root());
        var id = await PackCategoryAsync(fx, w.Org);
        var name8 = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.request_category WHERE id = @i", ("i", id)));
        Assert.NotEqual("Life-safety concern", name8);
        Assert.NotEqual("Life-safety concern (pack)", name8);
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM (SELECT lower(name) FROM app.request_category WHERE active GROUP BY lower(name) HAVING count(*) > 1) d"));
    }
}
