using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b, the orchestrator's review of the FX3 fix (FX4; QA, red first), integration part.
/// CONTRACT FX4-1 (content in force): for an asset at a site with NO pack switch row of its own, the retire and return fallbacks
///   (ClassConfigFallback.BlockAsync / RetireConfigAsync / ReturnBlockAsync) read the content version PINNED by the organization's switch-on
///   (pack_switch scope organization, content_version_id), never a newer version that was loaded but not adopted; the order is the site's pin
///   row, then the organization's pin row, and the newest version only when neither exists. Today InForceContentAsync takes
///   PackContentPins.SwitchedOn(db, pack, site) first, which returns EVERY version newest first when the site has no pin, so the "??" never
///   reaches the organization pin. Run on a healthcare-shaped COPY (HR1 H2) so the shared healthcare pack never gets a second version; the
///   helper is called directly in a unit of work of the organization (the observable rule, without an impairment scenario).
///   PackSettingReads.ContentAsync (PackSettingReads.cs:36-37) does NOT show the defect for this scenario: it reads the site query only when a
///   live site switch row exists, else the organization query, whose pin is honoured; so no setting test is added (reported).
/// CONTRACT FX4-2 (staff request replay): a signed-in request in a licensee category with floor urgent and the safety flag, replayed with the
///   same operation id and the same body (the same client id) AFTER an administrator removed the floor and the flag from the category,
///   answers the existing request (200 or 201 with its id), never 422 client_id_conflict; one request row; the stored urgency and flag stay as
///   first stored.
/// CONTRACT FX4-3 (bulk pack flag): one asset whose single flag path answers a 409 that is NOT the coded unchanged state (here the asset is
///   retired: "This asset is retired ...") is reported as outcome refused WITH a code (non-empty), counted in counts.refused, and the bulk
///   call still answers 200 and sets the flag on the other asset.
/// </summary>
public sealed class HealthcareFixR4Tests(TestDatabase fx)
{
    // ============================================================================ FX4-1

    private static JsonObject? LifeSafetyFallback(JsonObject root, string code) =>
        Items(root, "flag_definitions").FirstOrDefault(f => (string?)f["code"] == code + ".life_safety")?["class_config_fallback"] as JsonObject;

    [Fact] // FX4-1: the organization pins v1 (switch-on at organization scope), v2 is loaded later with different retire guards and no return block, the site has no pin: both fallbacks read v1
    public async Task Fix4_1_GivenOrgPinAndNewerStagedVersion_WhenFallbackRead_ThenPinnedVersion()
    {
        var code = NewCode();
        var v1 = await LoadCopyAsync(code, "1.0.0");
        Assert.True(v1.Outcome == PackFileOutcome.Loaded, "the v1 copy loads: " + R12Pack.Show(v1));
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r13bfx41-" + Hex(4), At(3, 2, 9));
        var w = new W(x, packId, code);
        var root1 = CopyRoot(code, "1.0.0");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", null, "Organization-wide (QA FX4-1)", Confirmations(root1)), "the copy on for the organization");
        var expected = LifeSafetyFallback(root1, code);
        Assert.True(expected?["retire_guards"] is not null && expected["return_with_overdue"] is not null, "v1's life-safety flag carries both fallback blocks");

        var asset = await R2Pack.AssetAsync(fx, x, w.Plant1, "Generator G-41 " + Hex(3), "G41" + Hex(3).ToUpperInvariant());
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, $"{HR1.Assets}/{asset}/flags", new { code = code + ".life_safety", note = "Confirmed life-safety equipment" }), "flag the generator");

        var v2 = await LoadCopyAsync(code, "1.0.1", r =>
        {
            foreach (var f in Items(r, "flag_definitions"))
                if (f["class_config_fallback"] is JsonObject fb)
                {
                    fb["retire_guards"] = new JsonArray("open_out_of_service");
                    fb.Remove("return_with_overdue");
                }
        });
        Assert.True(v2.Outcome == PackFileOutcome.Loaded, "the v2 copy loads (staged, not adopted): " + R12Pack.Show(v2));
        // set-up truths, never the rule under test: the organization row pins a version, the site has no switch row
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_switch WHERE pack_id = @p AND site_id IS NULL AND state = 'on' AND content_version_id IS NOT NULL", ("p", packId)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_switch WHERE pack_id = @p AND site_id IS NOT NULL", ("p", packId)));

        var (retire, back) = await fx.RunAsync(w.Org, async sp =>
        {
            var db = sp.GetRequiredService<Wrenchwell.Data.AppDbContext>();
            var r = await Wrenchwell.Modules.Assets.ClassConfigFallback.BlockAsync(db, asset, "retire_guards", CancellationToken.None);
            var b = await Wrenchwell.Modules.Assets.ClassConfigFallback.ReturnBlockAsync(db, asset, CancellationToken.None);
            return (r, b);
        });
        Assert.True(retire is not null, "the retire fallback is read from the pinned v1");
        // QA alignment (FX4-1 review, disclosed): the stored content is jsonb with its own key order, so the blocks are compared by value
        // (JsonNode.DeepEquals), never by JSON text
        Assert.True(JsonNode.DeepEquals(expected!["retire_guards"], retire!["retire_guards"]), $"v1 retire guards: expected {expected["retire_guards"]?.ToJsonString()}, got {retire["retire_guards"]?.ToJsonString()}");
        Assert.True(back is not null, "the return block is read from the pinned v1 (v2 has none)");
        Assert.True(JsonNode.DeepEquals(expected["return_with_overdue"], back), $"v1 return block: expected {expected["return_with_overdue"]?.ToJsonString()}, got {back!.ToJsonString()}");
    }

    // ============================================================================ FX4-2

    [Fact] // FX4-2: the category loses its floor and flag after the first send; the same body replayed with the same operation id answers the existing request, not 422
    public async Task Fix4_2_GivenCategoryEditedAfterSend_WhenReplayed_ThenExistingRequest()
    {
        var w = await WorldAsync(fx, "fx42", At(5, 10, 9));
        var room = await RoomAsync(fx, w, "Ward 5 corridor");
        var name = "Exit blocked " + Hex(3);
        var created = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, Categories, new Dictionary<string, object?>
        {
            ["name"] = name, ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(), ["note"] = "Licensee category (synthetic)",
            ["rowVersion"] = null, ["setsSafetyFlag"] = true, ["urgencyFloor"] = "urgent",
        }), "a licensee category with floor urgent and the safety flag");
        var category = R9Calc.Id(created["category"] as JsonObject ?? created);
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "requests.create", "requests.view");
        var body = RequestBody(w.Plant1, room, category, urgency: "low", description: "Exit corridor blocked by beds " + Hex(4));
        var clientId = Guid.CreateVersion7();
        body["id"] = clientId;
        var op = Guid.NewGuid().ToString();
        await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(lena.Client, Requests, body, op), "the first send");
        var first = await RequestRowAsync(fx, w.Org, clientId);
        Assert.Equal("urgent", first.Urgency);
        Assert.True(first.Safety);

        var view = await R9Calc.OkAsync(await w.Dana.GetAsync($"{Categories}/{category}"), "GET the category");
        await R9Calc.OkAsync(await w.Dana.PutAsync($"{Categories}/{category}", new Dictionary<string, object?>
        {
            ["name"] = name, ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(), ["note"] = "Floor and flag removed (synthetic)",
            ["rowVersion"] = (int?)view["rowVersion"] ?? (int?)view["category"]?["rowVersion"], ["setsSafetyFlag"] = false, ["urgencyFloor"] = string.Empty,
        }), "the administrator removes the floor and the flag");

        var again = await R9Calc.OpPostAsync(lena.Client, Requests, body, op);
        var text = await again.Content.ReadAsStringAsync();
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"the replay answers the existing request, never 422: {(int)again.StatusCode} {text}");
        Assert.Equal(clientId.ToString(), R9Calc.S(JsonNode.Parse(text), "id"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", clientId)));
        var kept = await RequestRowAsync(fx, w.Org, clientId);
        Assert.Equal(("urgent", true), (kept.Urgency, kept.Safety));
    }

    // ============================================================================ FX4-3

    [Fact] // FX4-3: a retired door (set-up SQL) and a live door in one bulk call: 200; the retired one refused with a code (counted), the live one set
    public async Task Fix4_3_GivenOtherConflictOnOneAsset_WhenBulk_ThenRefusedWithCodeOthersSet()
    {
        var w = await WorldAsync(fx, "fx43", At(5, 3, 8));
        var retired = await DoorIdAsync(fx, w, "D-431");
        var live = await DoorIdAsync(fx, w, "D-432");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE id = @a", ("a", retired)); // set-up only: a 409 that is not "unchanged"
        var res = await BulkAsync(w.Dana, BulkBody(Corridor, true, [retired, live]));
        var answer = await R9Calc.OkAsync(res, "the bulk call answers 200");
        var item = R9Calc.Items(answer["items"]).FirstOrDefault(i => R9Calc.S(i, "assetId") == retired.ToString());
        Assert.Equal("refused", R9Calc.S(item, "outcome"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "code")), "the refused item names a code: " + answer.ToJsonString());
        Assert.Equal("set", Outcome(answer, live));
        Assert.Equal(1, CountOf(answer, "refused"));
        Assert.Equal(1, CountOf(answer, "set"));
        Assert.Equal(1L, await LiveFlagAsync(fx, w, live, Corridor));
        Assert.Equal(0L, await LiveFlagAsync(fx, w, retired, Corridor));
    }
}
