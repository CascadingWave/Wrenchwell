using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2 tenant isolation (spec 8; HCF-19-AC5, HCF-21-AC5 board half, HCF-22-AC5, HCF-23-AC5, HCF-24-AC5, HCF-25-AC5, HCF-26-AC5,
/// HCF-28-AC5, HCF-29-AC5): on EVERY new route a Bravo caller (Nadia Cole, Bravo administrator) using an Alpha id answers the 404 of a random
/// id (same body, traceId removed) and writes nothing in Alpha; a caller scoped to another site (Ravi at South Campus) answers the same; the
/// create answers the unknown-site 404 for a foreign site, a site outside the caller's sites and a site with the pack off; the board, history and
/// dismissal lists never carry another organization's row. Every negative has its positive control (NC1_ the Alpha owner served, NC2_ Bravo
/// served on its own data) so a route that answers 404 to everyone cannot pass.
/// </summary>
public sealed class HealthcareR2IsolationTests(TestDatabase fx)
{
    private sealed record Alpha(IW I, Guid Open, Guid Restored, Guid Plan, Guid Order);

    private async Task<(Alpha A, IW B)> WorldsAsync(string key)
    {
        var i = await ImpWorldAsync(fx, key, At(6, 15, 5));
        await SettingOkAsync(i, FireWatchKey, 60);
        var restored = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7), open: OpenBody(i, At(6, 15, 6), asset: await SystemAsync(fx, i.W, i.Level3, "SP-E3R")));
        Now = At(6, 15, 8, 2);
        var open = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 8, 30);
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, open, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 25))), "fire watch established");
        var plan = Guid.Parse(Assert.Single(await PlansAsync(fx, i.Org, open)).Split('|')[0]);
        var order = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        var keep = Now;
        var b = await ImpWorldAsync(fx, key + "b", keep);
        Now = keep;
        return (new Alpha(i, open, restored, plan, order), b);
    }

    private Task<long> AlphaWritesAsync(Alpha a, long seq) => fx.CountAsync(a.I.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s", ("s", seq));

    /// <summary>Every new record-scoped route as (name, call(client, record id)).</summary>
    private static IEnumerable<(string Name, Func<ApiClient, Guid, Task<HttpResponseMessage>> Call)> RecordRoutes(TestDatabase fx, IW i) =>
    [
        ("GET impairment", (c, id) => GetImpAsync(c, id)),
        ("GET elapsed", (c, id) => ElapsedAsync(c, id)),
        ("POST responses", (c, id) => RespondAsync(c, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 40)))),
        ("POST restoration", (c, id) => RestoreAsync(c, id, RestoreBody(At(6, 15, 8, 40)))),
        ("POST sign-remote", (c, id) => SignRemoteAsync(c, id, RemoteBody(fx, "video", "Only technician on site", At(6, 15, 8, 40)))),
        ("POST fire-watch", (c, id) => FwStartAsync(c, id)),
        ("POST fire-watch/entries", (c, id) => FwEntryAsync(c, id, FwEntryBody(1, At(6, 15, 8, 40)))),
        ("POST fire-watch/addendum", (c, id) => FwAddendumAsync(c, id, 1, At(6, 15, 8, 40), "Area should read level 4", "Wrong level written")),
        ("POST fire-watch/end", (c, id) => FwEndAsync(c, id)),
        ("POST fire-watch/renew", (c, id) => FwRenewAsync(c, id)),
    ];

    [Fact] // HCF-19-AC5 / HCF-22-AC5 / HCF-23-AC5 / HCF-25-AC5 / HCF-29-AC5: Nadia (Bravo) on every record route with Alpha's open record id: the unknown-id 404 body, nothing written in Alpha
    public async Task HCF19_AC5_GivenBravo_WhenEveryRecordRouteWithAlphaId_Then404AsUnknownNothingWritten()
    {
        var (a, b) = await WorldsAsync("iso1");
        Now = At(6, 15, 8, 45);
        var seq = await R12Rec.SeqAsync(fx, a.I.Org);
        foreach (var (name, call) in RecordRoutes(fx, b))
            await SameNotFoundAsync(() => call(b.Admin, Guid.CreateVersion7()), () => call(b.Admin, a.Open), "Nadia " + name);
        Assert.Equal(0L, await AlphaWritesAsync(a, seq));
        Assert.Single(await EntryRowsAsync(fx, a.I.Org, a.Open, "response"));
        Assert.Empty(await EntryRowsAsync(fx, a.I.Org, a.Open, "restoration"));
        Assert.Equal("running", await R6Q.PlanStateAsync(fx, a.I.Org, a.Plan));
    }

    [Fact] // HCF-19-AC5 (wrong site): Ravi Menon scoped to South Campus only, reading and responding on the Alpha North Campus record: the same 404 as an unknown id; nothing changes
    public async Task HCF19_AC5_GivenOtherSiteCaller_WhenReadingAndResponding_Then404AsUnknown()
    {
        var (a, _) = await WorldsAsync("iso2");
        // QA alignment (F1546, F1444 route-gate order, disclosed): sign-remote is gated by healthcare.verify_remote at some site before any id is read;
        // Ravi holds it at South so the unknown-id 404 (not the leak-free route 403) is what this test checks
        var southRavi = await VerbPersonAsync(fx, a.I, "RaviSouth", a.I.W.Plant2, [.. OfficerVerbs, "healthcare.create", "healthcare.verify_remote"]);
        Now = At(6, 15, 8, 45);
        var seq = await R12Rec.SeqAsync(fx, a.I.Org);
        var randoms = new List<Guid>();
        foreach (var (name, call) in RecordRoutes(fx, a.I))
        {
            var random = Guid.CreateVersion7();
            randoms.Add(random);
            await SameNotFoundAsync(() => call(southRavi.Client, random), () => call(southRavi.Client, a.Open), "Ravi at South " + name);
        }

        // QA alignment (coordinator ruling r2g5, disclosed): Ravi is in Alpha's organization, so the platform's own security.access_denied row of each
        // 404 (path and status) lands in Alpha. That is existing, leak-free behaviour: it is excluded from "nothing written", and the real id must get
        // exactly the same treatment as the random ids (one row per refused call, the same count).
        Assert.Equal(0L, await fx.CountAsync(a.I.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action <> 'security.access_denied'", ("s", seq)));
        const string Denied = "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'security.access_denied' AND to_jsonb(audit_event)::text LIKE '%' || @t || '%'";
        var real = await fx.CountAsync(a.I.Org, Denied, ("s", seq), ("t", a.Open.ToString()));
        long randomCount = 0;
        foreach (var r in randoms) randomCount += await fx.CountAsync(a.I.Org, Denied, ("s", seq), ("t", r.ToString()));
        Assert.True(real > 0, "each refused call with the real id writes its access_denied row (naming the path)");
        Assert.Equal(randomCount, real);
    }

    [Fact] // NC1_ HCF-19-AC5 control: Dana at North Campus reads the record (200), its elapsed (200), sees it on the board; Ravi (North) reads the restored record
    public async Task NC1_HCF19_AC5_GivenOwner_WhenReading_ThenServed()
    {
        var (a, _) = await WorldsAsync("iso1n");
        Now = At(6, 15, 8, 45);
        await ViewAsync(a.I.Dana.Client, a.Open);
        await ElapsedOkAsync(a.I.Dana.Client, a.Open);
        Assert.NotNull(RowOf(await RowsAsync(a.I.Ravi.Client, Query(Board, a.I.Site)), a.Open));
        await ViewAsync(a.I.Ravi.Client, a.Restored);
        Assert.Equal(HttpStatusCode.Created, (await FwEntryAsync(a.I.Dana.Client, a.Open, FwEntryBody(1, At(6, 15, 8, 44)))).StatusCode); // HCF-23-AC5 control: Dana posts 201
    }

    [Fact] // NC2_ control: Bravo opens, reads, responds and restores on its own record (201 / 200)
    public async Task NC2_HCF19_AC5_GivenBravoOwnRecord_WhenWorked_ThenServed()
    {
        var (_, b) = await WorldsAsync("iso2n");
        Now = At(6, 15, 9, 2);
        var own = await OpenOkAsync(b.Dana.Client, OpenBody(b, At(6, 15, 9)));
        await ViewAsync(b.Admin, own);
        Assert.Equal(HttpStatusCode.Created, (await RespondAsync(b.Dana.Client, own, ResponseBody(Evacuated, b.Ravi.Id, b.Dana.Id, At(6, 15, 9, 1)))).StatusCode);
        await R9Calc.OkAsync(await RestoreAsync(b.Dana.Client, own, RestoreBody(At(6, 15, 9, 1))), "NC2: Bravo restores its record");
    }

    [Fact] // spec 8 (create): a foreign organization's site, a site outside the caller's sites and a site with the pack off answer the same 404 as an unknown site; nothing is stored
    public async Task Spec8_GivenForeignOutOfScopeOrPackOffSite_WhenCreating_Then404AsUnknownSite()
    {
        var (a, b) = await WorldsAsync("iso3");
        Now = At(6, 15, 9, 2);
        var before = await ImpairmentsAsync(fx, a.I.Org);
        Dictionary<string, object?> At9(Guid site, Guid location, Guid? asset) => OpenBody(a.I, At(6, 15, 9), site: site, location: location, asset: asset, noAsset: asset is null,
            systemLabel: asset is null ? "Riser in the plant room" : null);
        var unknown = await NotFoundAsync(await OpenAsync(b.Admin, At9(Guid.CreateVersion7(), Guid.CreateVersion7(), null)), "an unknown site");
        Assert.Equal(unknown, await NotFoundAsync(await OpenAsync(b.Admin, At9(a.I.Site, a.I.Level3, a.I.Sprinkler)), "Nadia opens at Alpha's North Campus"));
        Assert.Equal(await NotFoundAsync(await OpenAsync(a.I.W.Lena, At9(Guid.CreateVersion7(), Guid.CreateVersion7(), null)), "unknown site (Lena)"),
            await NotFoundAsync(await OpenAsync(a.I.W.Lena, At9(a.I.Site, a.I.Level3, a.I.Sprinkler)), "Lena (Plant 2 only) opens at Plant 1"));
        var mainRoom = await fx.LocationAsync(a.I.Org, a.I.W.Plant2, "Main riser room " + Hex(4));
        Assert.Equal(await NotFoundAsync(await OpenAsync(a.I.Admin, At9(Guid.CreateVersion7(), Guid.CreateVersion7(), null)), "unknown site (administrator)"),
            await NotFoundAsync(await OpenAsync(a.I.Admin, At9(a.I.W.Plant2, mainRoom, null)), "a site with the pack off"));
        Assert.Equal(before, await ImpairmentsAsync(fx, a.I.Org));
        _ = await OpenOkAsync(b.Dana.Client, OpenBody(b, At(6, 15, 9)), "NC2: Bravo opens at its own site");
    }

    [Fact] // HCF-24-AC5: Nadia reading and signing (slot and remote) the Alpha restored record: 404 with the same body for each; control Ravi reads it 200
    public async Task HCF24_AC5_GivenBravo_WhenSigningAlphaRecord_Then404()
    {
        var (a, b) = await WorldsAsync("iso4");
        var nadia = await AdminPersonAsync(fx, b.W, "Nadia");
        Now = At(6, 15, 8, 45);
        var unknown = await R2Pack.UnknownRecordBodyAsync(nadia.Client);
        Assert.Equal(unknown, await NotFoundAsync(await nadia.Client.GetAsync($"{PackRecords}/{a.Restored}"), "Nadia reads the Alpha record (generic)"));
        await SameNotFoundAsync(() => R3Sig.SignAsync(fx, nadia, Guid.CreateVersion7(), 1), () => R3Sig.SignAsync(fx, nadia, a.Restored, 1), "Nadia signs slot 1");
        await SameNotFoundAsync(() => SignRemoteAsync(nadia.Client, Guid.CreateVersion7(), RemoteBody(fx, "video", "On call", At(6, 15, 8, 40))),
            () => SignRemoteAsync(nadia.Client, a.Restored, RemoteBody(fx, "video", "On call", At(6, 15, 8, 40))), "Nadia signs remotely");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, a.I.Org, a.Restored));
        await ViewAsync(a.I.Ravi.Client, a.Restored); // NC1
    }

    [Fact] // HCF-23-AC5: Nadia posting an entry through the generic /records/pack_record/{id}/timed-plans/{planId}/entries with Alpha's ids answers the unknown-id 404 and writes nothing
    public async Task HCF23_AC5_GivenBravo_WhenGenericTimedEntryRoute_Then404()
    {
        var (a, b) = await WorldsAsync("iso5");
        Now = At(6, 15, 8, 45);
        await SameNotFoundAsync(() => R6Q.EntryAsync(b.Admin, "pack_record", Guid.CreateVersion7(), Guid.CreateVersion7(), 1),
            () => R6Q.EntryAsync(b.Admin, "pack_record", a.Open, a.Plan, 1), "Nadia posts through the generic timed entry route");
        Assert.Empty(await R6Q.EntryRowsAsync(fx, a.I.Org, a.Plan));
    }

    [Fact] // HCF-26-AC5: Nadia accepting a prompt for Alpha's work order and dismissing for Alpha's asset: 404 as an unknown id, no record; control Dana (Alpha) accepts 201
    public async Task HCF26_AC5_GivenBravo_WhenAcceptingOrDismissingAlphaPrompt_Then404()
    {
        var (a, b) = await WorldsAsync("iso6");
        Now = At(6, 15, 9, 2);
        await R9Calc.OkAsync(await StartOrderAsync(a.I.Admin, a.Order), "start the Alpha order");
        var before = await ImpairmentsAsync(fx, a.I.Org);
        await SameNotFoundAsync(() => AcceptAsync(b.Admin, AcceptBody(b, Guid.CreateVersion7(), At(6, 15, 9), workOrder: Guid.CreateVersion7())),
            () => AcceptAsync(b.Admin, AcceptBody(b, a.I.Sprinkler, At(6, 15, 9), workOrder: a.Order)), "Nadia accepts for Alpha's order");
        await SameNotFoundAsync(() => DismissAsync(b.Admin, DismissBody(Guid.CreateVersion7(), "Not needed for this test", workOrder: Guid.CreateVersion7())),
            () => DismissAsync(b.Admin, DismissBody(a.I.Sprinkler, "Not needed for this test", workOrder: a.Order)), "Nadia dismisses for Alpha's asset");
        Assert.Equal(before, await ImpairmentsAsync(fx, a.I.Org));
        Assert.Equal(0L, await DismissalRecordsAsync(fx, a.I.Org));
        Assert.Equal(HttpStatusCode.Created, (await AcceptAsync(a.I.Dana.Client, AcceptBody(a.I, a.I.Sprinkler, At(6, 15, 9), workOrder: a.Order))).StatusCode); // control
    }

    [Fact] // HCF-28-AC5 / HCF-21-AC5: Nadia's board, history and dismissal lists carry no Alpha row (only her own); the Alpha report run with her caller: no Alpha row; control Ravi sees Alpha rows only
    public async Task HCF28_AC5_GivenBravo_WhenListing_ThenOwnRowsOnly()
    {
        var (a, b) = await WorldsAsync("iso7");
        Now = At(6, 15, 9, 2);
        var own = await OpenOkAsync(b.Dana.Client, OpenBody(b, At(6, 15, 9)));
        Now = At(6, 15, 9, 30);
        foreach (var path in new[] { Query(Board), Query(History), Dismissals, ReportPath(BoardReport, null), ReportPath(HistoryReport, null) })
        {
            var res = await b.Admin.GetAsync(path);
            var text = await res.Content.ReadAsStringAsync();
            Assert.DoesNotContain(a.Open.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(a.Restored.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }

        await SameNotFoundAsync(() => b.Admin.GetAsync(Query(Board, Guid.CreateVersion7())), () => b.Admin.GetAsync(Query(Board, a.I.Site)), "Nadia reads Alpha's board by site", allowEmpty: true);
        Assert.NotNull(RowOf(await RowsAsync(b.Admin, Query(Board, b.Site)), own)); // NC2
        var alphaRows = await RowsAsync(a.I.Ravi.Client, Query(Board, a.I.Site));
        Assert.NotNull(RowOf(alphaRows, a.Open)); // NC1
        Assert.Null(RowOf(alphaRows, own));
    }

    [Fact] // HCF-29-AC5: Nadia posts a restoration with Dana's offline record id: 404 as unknown, the record unchanged; control: Dana's replay of the create returns the record 200
    public async Task HCF29_AC5_GivenBravo_WhenRestoringOfflineRecord_Then404AndOwnerReplayServed()
    {
        var i = await ImpWorldAsync(fx, "iso8");
        Now = At(6, 15, 9, 40);
        var op = Guid.NewGuid().ToString();
        var body = OpenBody(i, At(6, 15, 8), lateReason: "No signal in basement", key: "dana-0615-c", captured: At(6, 15, 8));
        var id = await OpenOkAsync(i.Dana.Client, body, op: op);
        var keep = Now;
        var b = await ImpWorldAsync(fx, "iso8b", keep);
        Now = keep;
        await SameNotFoundAsync(() => RestoreAsync(b.Admin, Guid.CreateVersion7(), RestoreBody(At(6, 15, 9, 30))), () => RestoreAsync(b.Admin, id, RestoreBody(At(6, 15, 9, 30))),
            "Nadia restores Dana's record");
        Assert.Equal("open", (await RowAsync(fx, i.Org, id)).Status);
        var replay = await OpenAsync(i.Dana.Client, body, op);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(id, R9Calc.Id(await R12Rec.CreatedAsync(replay, "Dana's replay")));
    }

    private static async Task SameNotFoundAsync(Func<Task<HttpResponseMessage>> unknown, Func<Task<HttpResponseMessage>> other, string what, bool allowEmpty = false)
    {
        var u = await unknown();
        var o = await other();
        if (allowEmpty && u.IsSuccessStatusCode)
        {
            Assert.Equal(u.StatusCode, o.StatusCode);
            Assert.Empty(R9Calc.Items(JsonNode.Parse(await o.Content.ReadAsStringAsync())!["items"]));
            return;
        }

        Assert.Equal(await NotFoundAsync(u, what + " (unknown id)"), await NotFoundAsync(o, what));
    }
}
