using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-01 (red first, REUSE of the Run 12 pack switch): the refrigerant_applicability notice with its statements, turns_on list and
/// not-read statements, confirmation required, the switch audited, pack-off behaviour of the new routes (409 post, 404 reads), site rule,
/// isolation and concurrency. REF-01-AC4 (switch-off refused while a provisional clock is open) needs the provisional port and lives in
/// RefrigerantR1ProvisionalPortTests.
/// </summary>
public sealed class RefrigerantR1Ref01Tests(TestDatabase fx)
{
    private const string Reason = "Walk-in coolers start Monday";

    [Fact] // REF-01-AC1: pack off at Plant 1: Tomas's post is 409 pack_not_active, the advisory and the provisional list are 404 with the unknown-id body, no clock or task exists, the digest writes nothing, the pack is not listed active
    public async Task REF01_AC1_GivenPackOff_WhenPostingAndReading_Then409And404AndNothingRuns()
    {
        var w = await WorldAsync(fx, "01a1", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "WC-2");
        var appliance = await ApplianceAsync(fx, w, "WC-2 circuit 1", rtu);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "off", w.Plant1, "Coolers moved to the other plant"), "the pack off at Plant 1");
        var tomas = await TomasAsync(fx, w);

        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, TxBody(appliance, TypeChoice("404A"), pounds: "2")), 409, PackNotActive, null, "post with the pack off");
        await SameNotFoundAsync(() => AdvisoryAsync(tomas.Client, Guid.CreateVersion7()), () => AdvisoryAsync(tomas.Client, appliance), "advisory with the pack off");
        Assert.Equal(HttpStatusCode.NotFound, (await tomas.Client.GetAsync(Provisional)).StatusCode);
        Assert.Equal(0L, await TxCountAsync(fx, w.Org));
        Assert.Empty(await ProvisionalClocksAsync(fx, w.Org));
        Assert.Equal(0L, await ProvisionalTasksAsync(fx, w.Org));

        await JobAsync("RefrigerantProvisionalDigestJobs", /* QA fix after run 2: the job class is RefrigerantProvisionalDigestJobs */ w.Org, At(3, 1, 23));
        Assert.Equal(0L, await NoticesToAsync(fx, w.Org, DigestType, w.DanaId));
        Assert.DoesNotContain(Pack, await R12Pack.ActiveTextAsync(w.Dana, w.Plant1), StringComparison.Ordinal);
    }

    [Fact] // REF-01-AC2: the notice lists five counsel-to-confirm statements, a turns_on list and not-read statements; no confirmation is 422 with nothing written; the confirmation turns the pack on with one pack_switch.changed naming the pinned content and notice version
    public async Task REF01_AC2_GivenPackOff_WhenNoticeReadAndConfirmed_ThenOnWithOneAuditRow()
    {
        var w = await WorldAsync(fx, "01a2", At(3, 1, 9), packOn: false);
        // QA fix after run 1 (spec-accuracy, REUSE): GET /packs/notices lists the notices of the packs ON at the site (PackNotices.NoticesAsync,
        // Run 12 L6), so with the pack off the notice is named by the 422 confirmation answer and read on the route after the switch-on
        var refused = await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason), 422, R12Pack.ConfirmationRequired, null, "switch-on without a confirmation");
        Assert.Contains(NoticeCode, refused, StringComparison.Ordinal);
        Assert.Empty(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Empty(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason, Confirmations(HvacRoot())), "switch-on with the confirmation"); // R2 ruling: every notice of the file (applicability and refrigerant_disposition_notice) is confirmed
        var notice = await R12Pack.NoticeAsync(w.Ines, w.Plant1, NoticeCode);
        Assert.Equal("1", R9Calc.S(notice, "version"));
        var statements = (notice["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var main = statements.Where(s => (R9Calc.S(s, "group") ?? "statement") == "statement").ToList();
        Assert.True(main.Count == 5, "five statements: " + notice.ToJsonString());
        Assert.All(main, s => Assert.True((bool?)s["counselToConfirm"] == true || (bool?)s["counsel_to_confirm"] == true, "each statement is counsel to confirm: " + s.ToJsonString()));
        Assert.Contains(statements, s => R9Calc.S(s, "group") == "not_read");
        var turnsOn = (notice["turnsOn"] ?? notice["turns_on"]) as JsonArray;
        Assert.True(turnsOn is { Count: > 0 }, "the notice carries the turns_on list: " + notice.ToJsonString());
        NoClaim(notice.ToJsonString(), "the notice", advisory: false);

        var open = Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        var pinned = await R12Pack.ContentVersionIdAsync(fx, Pack, ContentVersion);
        Assert.EndsWith("|on|" + pinned, open, StringComparison.Ordinal);
        var row = Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
        Assert.Contains(NoticeCode, row, StringComparison.Ordinal);
        Assert.Contains(pinned.ToString(), row, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-01-AC3: an empty reason is 422 reason with nothing written; the accepted off-then-on writes one audit row each naming Ines, the reason, the site and the pinned version; the closed switch row keeps effective_to
    public async Task REF01_AC3_GivenSwitch_WhenEmptyReasonThenReason_Then422ThenAuditedWithHistory()
    {
        var w = await WorldAsync(fx, "01a3", At(3, 1, 9));
        var before = (await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId)).Count;
        await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, string.Empty), 422, "reason", null, "an empty reason");
        Assert.Equal(before, (await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId)).Count);

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, Reason), "off with a reason");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason, Confirmations(HvacRoot())), "on again");
        var rows = await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId);
        Assert.Equal(before + 2, rows.Count);
        Assert.All(rows.Skip(before), r => Assert.StartsWith($"{w.Plant1}|{w.X.O.Admin2Id}|", r, StringComparison.Ordinal));
        Assert.All(rows.Skip(before), r => Assert.EndsWith("|" + Reason, r, StringComparison.Ordinal));
        var closed = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_switch WHERE pack_id = @p AND site_id = @s AND effective_to IS NOT NULL", ("p", w.PackId), ("s", w.Plant1));
        Assert.True(closed >= 2, $"the switch history keeps the closed rows with effective_to ({closed})");
    }

    [Fact] // REF-01-AC5: Lena (administrator of Plant 2 only) switching Plant 1 is 403 with nothing written and one security.access_denied row; Bravo reading an Alpha appliance summary and an Alpha transaction gets the unknown-id 404
    public async Task REF01_AC5_GivenOutOfSiteAndOtherOrg_WhenSwitchingAndReading_Then403And404()
    {
        var w = await WorldAsync(fx, "01a5", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var appliance = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        var tx = TxId(await PostedAsync(w.Dana, TxBody(appliance, TypeChoice("404A"), pounds: "3", occurredAt: At(3, 1, 8)), "Dana posts an addition"));
        var bravo = await BravoAsync(fx, "01a5");

        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var rows = (await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1)).Count;
        Assert.Equal(HttpStatusCode.Forbidden, (await R12Pack.SwitchAsync(w.Lena, w.PackId, "off", w.Plant1, Reason)).StatusCode);
        Assert.Equal(rows, (await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1)).Count);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'security.access_denied'", ("s", seq)));

        await SameNotFoundAsync(() => SummaryAsync(bravo.AdminA, Guid.CreateVersion7()), () => SummaryAsync(bravo.AdminA, appliance), "Bravo reads the Alpha summary");
        await SameNotFoundAsync(() => TxGetAsync(bravo.AdminA, Guid.CreateVersion7()), () => TxGetAsync(bravo.AdminA, tx), "Bravo reads the Alpha transaction");
    }

    [Fact] // REF-01-AC5 NC1/NC2: Ines switches at Plant 1 (200) and a Bravo administrator reads a Bravo appliance summary (200)
    public async Task NC1_REF01_AC5_GivenOwnSiteAndOwnOrg_WhenSwitchingAndReading_ThenServed()
    {
        var w = await WorldAsync(fx, "01a5n", At(3, 1, 9), packOn: false);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "on", w.Plant1, Reason, Confirmations(HvacRoot())), "NC1: Ines switches at Plant 1");
        var b = await BravoWorldAsync(fx, "01a5n");
        var (rtu, _) = await EquipmentAsync(fx, b, "RTU-1");
        await SummaryOkAsync(b.Dana, await ApplianceAsync(fx, b, "RTU-1 circuit A", rtu)); // NC2
    }

    [Fact] // REF-01-AC6: two administrators switching on at once (different operation ids) leave ONE open row and ONE pack_switch.changed; five resends of one request are 200 with no new row
    public async Task REF01_AC6_GivenTwoAdmins_WhenSwitchingAtOnceAndResending_ThenOneRowOneAudit()
    {
        var w = await WorldAsync(fx, "01a6", At(3, 1, 9), packOn: false);
        var body = new Dictionary<string, object?>
        {
            ["scope"] = "site", ["siteId"] = w.Plant1, ["state"] = "on", ["reason"] = Reason, ["noticeConfirmations"] = Confirmations(HvacRoot()),
        };
        var path = $"{PacksApi}/{w.PackId}/switch";
        var both = await Task.WhenAll(R9Calc.OpPostAsync(w.Dana, path, body), R9Calc.OpPostAsync(w.Ines.Clone(R9Clk.Host(fx)), path, body));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"each concurrent switch answers 2xx (the second sees it on): {(int)r.StatusCode}"));
        Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));

        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await R9Calc.OpPostAsync(w.Dana, path, body, op)).StatusCode);
        Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
    }
}
