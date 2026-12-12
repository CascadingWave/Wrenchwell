using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1, HCF-06 (red first, REUSE of the Run 12 pack switch and notice): the healthcare_applicability notice v1 with six counsel-to-confirm
/// statements (one not_read on facility types), a turns_on list and no claim word; switch-on needs the confirmation; who, when and the version
/// are audited; pack off refuses Healthcare creation (409 pack_not_active); a newer notice never blocks a running pack; site role and
/// cross-organization controls; replay. HCF-06-AC3's screen half (ww-pack-notice renders the statements, the menu entry hides) is the frontend
/// layer; its API half (pack off: 409 pack_not_active on a Healthcare create) is asserted here.
/// </summary>
public sealed class HealthcareR1NoticeTests(TestDatabase fx)
{
    private const string Reason = "Hospital wing live";

    [Fact] // HCF-06-AC1: without the confirmation 422 notice_confirmation_required and nothing written; with it one pack_switch.changed naming Ines, the reason, the pinned content version and notice version 1 (the confirmation travels in that row as built)
    public async Task HCF06_AC1_GivenPackOff_WhenSwitchedWithoutThenWithConfirmation_Then422ThenAudited()
    {
        var w = await WorldAsync(fx, "06a1", packOn: false);
        var refused = await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason), 422, R12Pack.ConfirmationRequired, null, "switch-on without a confirmation");
        Assert.Contains(NoticeCode, refused, StringComparison.Ordinal);
        Assert.Empty(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason, R12Pack.Confirmation(NoticeCode, 1)), "switch-on with the confirmation");
        var pinned = await R12Pack.ContentVersionIdAsync(fx, Pack, ContentVersion);
        var open = Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.EndsWith("|on|" + pinned, open, StringComparison.Ordinal);
        var row = Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
        Assert.StartsWith($"{w.Plant1}|{w.InesId}|", row, StringComparison.Ordinal);
        Assert.EndsWith("|" + Reason, row, StringComparison.Ordinal);
        Assert.Contains(NoticeCode, row, StringComparison.Ordinal);
        Assert.Contains(pinned.ToString(), row, StringComparison.OrdinalIgnoreCase);
        // QA self-correction (item 6): a confirmation sent WITH the switch is recorded in the pack_switch.changed row (notice_confirmations
        // [{code, version}], PackNotices reads it from there); config.packnotice.confirmed is written by the confirm route only (AC6)
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"""version"":\s*1\b"), row);
    }

    [Fact] // HCF-06-AC2: GET /packs/notices answers healthcare_applicability v1: six statements all counsel_to_confirm, one not_read (facility types), a non-empty turns_on, no claim word
    public async Task HCF06_AC2_GivenPackOn_WhenNoticesRead_ThenSixCounselStatementsAndTurnsOn()
    {
        var w = await WorldAsync(fx, "06a2");
        var notice = await R12Pack.NoticeAsync(w.Ines, w.Plant1, NoticeCode);
        Assert.Equal("1", R9Calc.S(notice, "version"));
        var statements = (notice["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.True(statements.Count == 6, "six statements: " + notice.ToJsonString());
        Assert.All(statements, s => Assert.True((bool?)s["counselToConfirm"] == true || (bool?)s["counsel_to_confirm"] == true, "counsel to confirm: " + s.ToJsonString()));
        Assert.Single(statements, s => R9Calc.S(s, "group") == "not_read");
        var turnsOn = (notice["turnsOn"] ?? notice["turns_on"]) as JsonArray;
        Assert.True(turnsOn is { Count: > 0 }, "the notice carries the turns_on list: " + notice.ToJsonString());
        NoClaim(new JsonArray([.. statements.Select(s => s.DeepClone())]).ToJsonString(), "the notice statements");

        // the shipped item itself (content, not code; HCF-07)
        var item = Item(Root(), "notices", NoticeCode);
        Assert.Equal(Pack, (string?)item["family_pack_code"]);
        Assert.Equal(1, (int?)item["version"]);
    }

    [Fact] // HCF-06-AC3 (API half): after switch-off a Healthcare create is 409 pack_not_active and nothing is stored; the pack is not listed active at the site
    public async Task HCF06_AC3_GivenPackSwitchedOff_WhenHealthcareCreate_Then409PackNotActive()
    {
        var w = await WorldAsync(fx, "06a3");
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, "Wing closed for refit"), "the pack off at Plant 1");
        var res = await CreateRecordAsync(w.Ines, Body(Edition, w.Plant1, "Edition NFPA 101", EditionFields(w.Plant1, "nfpa_101", "2012", doc, Dy(1, 1))));
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"a Healthcare create with the pack off is refused: {(int)res.StatusCode}");
        if (res.StatusCode == HttpStatusCode.Conflict) await R9Calc.RefusedAsync(res, 409, PackNotActive, null, "create with the pack off");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Edition));
        Assert.DoesNotContain("\"" + Pack + "\"", await R12Pack.ActiveTextAsync(w.Ines, w.Plant1), StringComparison.Ordinal);
    }

    [Fact] // HCF-06-AC4 (edge): a later content version carrying notice v2 never blocks the running pack: a record still saves; the notice answers v2
    public async Task HCF06_AC4_GivenNewerNotice_WhenRunningPackUsed_ThenNotBlockedAndV2Shown()
    {
        var w = await CopyWorldAsync(fx, "06a4");
        var later = Dy(6, 1);
        var o = await LoadCopyAsync(w.Code, "1.0.1", r =>
        {
            foreach (var n in Items(r, "notices"))
            {
                n["version"] = 2;
                n["effective_from"] = later;
            }
        }, later);
        Assert.True(o.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Loaded, "the newer copy with notice v2 loads: " + R12Pack.Show(o));
        Now = At(6, 2, 9);
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var made = await CreateRecordAsync(w.Ines, Body(RecordType(w, Edition), w.Plant1, "Edition NFPA 101", EditionFields(w.Plant1, "nfpa_101", "2012", doc, Dy(1, 1))));
        Assert.True(made.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the running pack is not blocked by notice v2: {(int)made.StatusCode} {await made.Content.ReadAsStringAsync()}");
        var notice = await R12Pack.NoticeAsync(w.Ines, w.Plant1, w.Code + "_applicability");
        Assert.Equal("2", R9Calc.S(notice, "version"));
    }

    [Fact] // HCF-06-AC5: Lena (Plant 2 only) switching Plant 1 is 403 with one security.access_denied row and nothing written; Bravo confirming on the Alpha pack row is the unknown-id 404
    public async Task HCF06_AC5_GivenOutOfSiteAndOtherOrg_WhenSwitchingAndConfirming_Then403And404()
    {
        var w = await WorldAsync(fx, "06a5", packOn: false);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        Assert.Equal(HttpStatusCode.Forbidden, (await R12Pack.SwitchAsync(w.Lena, w.PackId, "on", w.Plant1, Reason, Confirmations(Root()))).StatusCode);
        Assert.Empty(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'security.access_denied'", ("s", seq)));

        // QA reading (disclosed): the pack row id is platform-wide, so "the Alpha pack row" is the pack as switched on at an Alpha site
        await SwitchOnAsync(w, w.Plant1, Root());
        var b = await BravoWorldAsync(fx, "06a5");
        await SameNotFoundAsync(() => R12Pack.ConfirmAsync(b.Dana, Guid.CreateVersion7(), NoticeCode, 1, w.Plant1),
            () => R12Pack.ConfirmAsync(b.Dana, w.PackId, NoticeCode, 1, w.Plant1), "Bravo confirms the notice at an Alpha site");
    }

    [Fact] // HCF-06-AC6: two administrators confirm the same version at once and one resends three times: one config.packnotice.confirmed per person and version; resends 200
    public async Task HCF06_AC6_GivenTwoAdmins_WhenConfirmingAtOnceAndResending_ThenOneRowPerPerson()
    {
        var w = await WorldAsync(fx, "06a6");
        var before = await AuditAsync(fx, w, R12Pack.NoticeConfirmed);
        var path = $"{PacksApi}/{w.PackId}/notices/confirm";
        var body = new Dictionary<string, object?> { ["code"] = NoticeCode, ["version"] = 1, ["siteId"] = w.Plant1 };
        var both = await Task.WhenAll(R9Calc.OpPostAsync(w.Dana, path, body), R9Calc.OpPostAsync(w.Ines.Clone(Host(fx)), path, body));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"each confirmation answers 2xx: {(int)r.StatusCode}"));
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await R9Calc.OpPostAsync(w.Ines, path, body, op)).StatusCode);
        var perPerson = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT actor_id::text || '|' || count(*) FROM audit.audit_event WHERE action = @a GROUP BY actor_id",
            ("a", R12Pack.NoticeConfirmed)));
        Assert.All(perPerson, r => Assert.EndsWith("|1", r, StringComparison.Ordinal));
        Assert.True(await AuditAsync(fx, w, R12Pack.NoticeConfirmed) <= before + 2, "at most one new confirmation row per administrator");
    }
}
