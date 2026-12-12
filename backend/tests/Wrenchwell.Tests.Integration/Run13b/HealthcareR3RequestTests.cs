using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-46 (life-safety concern request category: provisioned at switch-on by the new manifest key request_categories, idempotent by
/// pack_item_code; the category ORs its safety flag into SafetyFlag and raises the urgency to at least its floor, never lowers it; the alert
/// follows the built path plus the holders of the roles named in hcf.life_safety_request.notify_roles; approval and planning unchanged, no
/// auto-assignment; on the anonymous link the request stays awaiting confirmation and the alert fires at confirmation, F1514 / RS-16).
/// Red first: the manifest key, the category columns (M262) and the setting do not exist before R3.
/// CONTRACT: K7 of HR3. The category API (POST /admin/requests/categories) accepts setsSafetyFlag and urgencyFloor (audited before and after
/// on edit). An Alpha request naming a Bravo category id answers exactly what an unknown category id answers (status and body; the entry's 404
/// is the expected status; QA pins the no-leak equality and that nothing is stored).
/// </summary>
public sealed class HealthcareR3RequestTests(TestDatabase fx)
{
    private sealed record Rq(W W, Guid Room, Guid Category, R2Pack.Person Lena, R2Pack.Person Ravi);

    private async Task<Rq> WorldAsync(string key, bool namedRole = true)
    {
        var w = await HR1.WorldAsync(fx, key, At(5, 10, 9));
        var room = await RoomAsync(fx, w, "Ward 4 corridor");
        var category = await PackCategoryAsync(fx, w.Org);
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "requests.create", "requests.view");
        var role = await HR2.NamedRoleAsync(w.Dana, HR2.LifeSafetyOfficer, "requests.view", "assets.view");
        var ravi = await R2Pack.PersonAsync(fx, w.X, role, "Ravi", w.Plant1);
        if (namedRole) await SettingOkAsync(w, NotifyRolesKey, new[] { HR2.LifeSafetyOfficer }, reason: "Our escalation list (synthetic)");
        return new Rq(w, room, category, lena, ravi);
    }

    [Fact] // HCF-46-AC1: Lena submits at Plant 1 with "Life-safety concern" and the safety box unticked: safety flag set, urgency urgent, status new with no assignee, requests.request.safety_flagged once, the alert reaches the triage holders and Ravi (named role)
    public async Task HCF46_AC1_GivenLifeSafetyCategory_WhenSignedInSubmit_ThenFlagUrgencyAndAlerts()
    {
        var r = await WorldAsync("46a1");
        var id = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, r.Category));
        var (status, safety, urgency) = await RequestRowAsync(fx, r.W.Org, id);
        Assert.True(safety, "the category sets the safety flag");
        Assert.Equal("urgent", urgency);
        Assert.Equal("new", status);
        Assert.Equal(0L, await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.work_request q WHERE q.id = @i AND (to_jsonb(q)->>'assigned_team_id' IS NOT NULL OR to_jsonb(q)->>'assignee_user_id' IS NOT NULL)", ("i", id)));
        Assert.Equal(1L, await AuditAsync(fx, r.W, SafetyFlaggedEvent, id));
        Assert.Equal(1L, await NoticesAsync(fx, r.W.Org, SafetyAlert, r.Ravi.Id));
        Assert.True(await NoticesAsync(fx, r.W.Org, SafetyAlert, r.W.DanaId) >= 1, "the built path (triage holders) is kept");
        Assert.Equal(0L, await NoticesAsync(fx, r.W.Org, SafetyAlert, r.Lena.Id)); // never the requester
    }

    [Fact] // HCF-46-AC1 (no named role set): without the setting the alert follows the built path only; Ravi gets nothing
    public async Task HCF46_AC1_GivenNoNamedRoles_WhenSubmitted_ThenBuiltPathOnly()
    {
        var r = await WorldAsync("46a1n", namedRole: false);
        var id = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, r.Category));
        Assert.True((await RequestRowAsync(fx, r.W.Org, id)).Safety);
        Assert.Equal(0L, await NoticesAsync(fx, r.W.Org, SafetyAlert, r.Ravi.Id));
    }

    [Fact] // HCF-46-AC3: "Plumbing or leak" (flag false) behaves as before; a life-safety request where the requester chose urgent stays urgent; a licensee category with floor normal raises low to normal and keeps urgent
    public async Task HCF46_AC3_GivenOtherCategoriesAndFloors_WhenSubmitted_ThenRaisedNeverLowered()
    {
        var r = await WorldAsync("46a3");
        var plumbing = await fx.AsAppAsync(r.W.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.request_category WHERE name = 'Plumbing or leak'"));
        var tap = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, plumbing, description: "Leaking tap in the staff room " + Hex(4)));
        var t = await RequestRowAsync(fx, r.W.Org, tap);
        Assert.False(t.Safety);
        Assert.Equal("normal", t.Urgency);
        Assert.Equal(0L, await AuditAsync(fx, r.W, SafetyFlaggedEvent, tap));

        var urgent = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, r.Category, urgency: "urgent"));
        Assert.Equal("urgent", (await RequestRowAsync(fx, r.W.Org, urgent)).Urgency);

        var created = await R9Calc.OkAsync(await R9Calc.OpPostAsync(r.W.Dana, Categories, new Dictionary<string, object?>
        {
            ["name"] = "Fire door wedged open " + Hex(3), ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(),
            ["note"] = "Licensee category (synthetic)", ["rowVersion"] = null, ["setsSafetyFlag"] = true, ["urgencyFloor"] = "normal",
        }), "Dana creates a licensee category with a floor");
        var mine = R9Calc.Id(created["category"] as JsonObject ?? created);
        var low = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, mine, urgency: "low"));
        var l = await RequestRowAsync(fx, r.W.Org, low);
        Assert.Equal("normal", l.Urgency);
        Assert.True(l.Safety);
        var kept = await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, mine, urgency: "urgent"));
        Assert.Equal("urgent", (await RequestRowAsync(fx, r.W.Org, kept)).Urgency);
    }

    [Fact] // HCF-46 design: an urgency floor outside low, normal, urgent is refused 422 naming urgencyFloor; nothing stored
    public async Task HCF46_GivenUnknownFloor_WhenCategorySaved_Then422()
    {
        var r = await WorldAsync("46fl", namedRole: false);
        var before = await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.request_category");
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(r.W.Dana, Categories, new Dictionary<string, object?>
        {
            ["name"] = "QA bad floor " + Hex(3), ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(), ["note"] = null,
            ["rowVersion"] = null, ["setsSafetyFlag"] = true, ["urgencyFloor"] = "critical",
        }), 422, null, "urgencyFloor", "an unknown urgency floor");
        Assert.Equal(before, await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.request_category"));
    }

    [Fact] // HCF-46-AC4 (idempotent provisioning): after the licensee renames the category and the pack is switched off and on again, no second category exists and the rename is kept; a deactivated category is not reactivated
    public async Task HCF46_AC4_GivenRenamedCategory_WhenSwitchedOffAndOn_ThenNoDuplicate()
    {
        var r = await WorldAsync("46a4p", namedRole: false);
        var view = await R9Calc.OkAsync(await r.W.Dana.GetAsync($"{Categories}/{r.Category}"), "GET the category");
        await R9Calc.OkAsync(await r.W.Dana.PutAsync($"{Categories}/{r.Category}", new Dictionary<string, object?>
        {
            ["name"] = "Life-safety concern (our wording)", ["defaultTeamId"] = null, ["sortOrder"] = null, ["active"] = true, ["fields"] = Array.Empty<object>(),
            ["note"] = "Renamed by the licensee (synthetic)", ["rowVersion"] = (int?)view["rowVersion"] ?? (int?)view["category"]?["rowVersion"],
        }), "rename the category");
        await R9Calc.OkAsync(await SwitchOffAsync(r.W.Dana, r.W.PackId, r.W.Plant1), "switch off");
        await SwitchOnAsync(r.W, r.W.Plant1, Root());
        Assert.Equal(r.Category, await PackCategoryAsync(fx, r.W.Org));
        Assert.Equal("Life-safety concern (our wording)", await fx.AsAppAsync(r.W.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.request_category WHERE id = @i", ("i", r.Category))));
        Assert.True(await fx.AsAppAsync(r.W.Org, c => Sql.ScalarAsync<bool>(c, "SELECT (to_jsonb(q)->>'sets_safety_flag')::boolean FROM app.request_category q WHERE id = @i", ("i", r.Category))),
            "the category keeps sets_safety_flag");
    }

    [Fact] // HCF-46-AC4 (cross-org): Lena submitting with Bravo's category id gets exactly the answer of an unknown category id and nothing is stored; NC1 Alpha's own category works; NC2 Bravo submits with its own
    public async Task HCF46_AC4_GivenBravoCategory_WhenAlphaSubmits_ThenSameAsUnknown()
    {
        var r = await WorldAsync("46a4x", namedRole: false);
        var b = await BravoWorldAsync(fx, "46a4x");
        var bravoCategory = await PackCategoryAsync(fx, b.Org);
        var before = await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.work_request");
        var unknown = await SubmitAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, Guid.CreateVersion7()));
        var foreign = await SubmitAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, bravoCategory));
        // QA alignment (the F1533 precedent, disclosed): the built answer to an unknown category on submit is 422 "Choose a category from the list."
        // (RequestCategoryService.cs:145), not the entry's 404; what is pinned is that a foreign id is indistinguishable from an unknown one
        Assert.False(foreign.IsSuccessStatusCode, "a foreign category is refused");
        Assert.Equal(unknown.StatusCode, foreign.StatusCode);
        static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s, "\"traceId\":\"[^\"]*\"", string.Empty);
        Assert.Equal(Clean(await unknown.Content.ReadAsStringAsync()), Clean(await foreign.Content.ReadAsStringAsync()));
        Assert.Equal(before, await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.work_request"));
        await SubmitOkAsync(r.Lena.Client, RequestBody(r.W.Plant1, r.Room, r.Category)); // NC1
        var bRoom = await RoomAsync(fx, b, "Bravo ward");
        await SubmitOkAsync(b.Dana, RequestBody(b.Plant1, bRoom, bravoCategory)); // NC2
    }

    [Fact] // HCF-46-AC2 (negative, RS-16): on the public link with the life-safety category the request stays awaiting confirmation with the flag recorded and no reviewer alert; after the visitor confirms the alert fires once
    public async Task HCF46_AC2_GivenPublicLink_WhenSubmittedWithCategory_ThenAwaitsConfirmationAlertAtConfirm()
    {
        var x = await RqQa.SetupAsync(fx, "r13b-46a2-" + Hex(4));
        var packId = await LoadShippedAsync(fx);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.Admin, packId, "on", x.Site, "Hospital wing live", Confirmations(Root())), "the healthcare pack on at the main site");
        var category = await PackCategoryAsync(fx, x.Org);
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx);
        var form = await RqQa.FormAsync(c, link.Token);
        var email = RqQa.Email("vic");
        var body = RqQa.Submission(form, x.S.Room1, email, description: "Fire door held open with a wedge " + Hex(4));
        body["categoryId"] = category;
        var code = await RqQa.SubmittedAsync(await RqQa.SubmitAsync(c, link.Token, form, body));
        var id = await fx.RequestIdAsync(x.Org, code);
        var (status, safety, _) = await RequestRowAsync(fx, x.Org, id);
        Assert.Equal("awaiting_confirmation", status);
        Assert.True(safety, "the category flag is recorded at submit");
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, SafetyAlert, x.Designated));

        var token = await fx.ConfirmTokenAsync(x.Org, sink, email);
        var confirmed = await RqQa.ConfirmAsync(c, token);
        Assert.True(confirmed.IsSuccessStatusCode, $"the visitor confirms: {(int)confirmed.StatusCode} {await confirmed.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, SafetyAlert, x.Designated));
        Assert.NotEqual("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, id));
    }
}
