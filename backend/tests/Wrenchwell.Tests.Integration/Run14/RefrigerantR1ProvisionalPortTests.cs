using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1 (red first): every acceptance that needs a provisional clock, started through the Work port IProvisionalClockPort.StartAsync (no
/// HTTP start route exists in R1; R4 is the production caller). Kept in its own file so a red worktree without the port types fails to compile
/// only here. The port is person-only: it runs in a unit of work whose actor is Dana (ActorKind.User, source ui, Q7). Covers REF-01-AC4,
/// REF-02-AC2, REF-03-AC2 (port refusal), REF-03-AC4 to AC6, and the provisional route group of the isolation plan (cross-organization and
/// out-of-site 404 of the list and the decision, with NC1_/NC2_ controls).
/// </summary>
public sealed class RefrigerantR1ProvisionalPortTests(TestDatabase fx)
{
    private const string Source = "exceedance:test-1";

    private static async Task<(ProvisionalClockStart? Start, Exception? Error)> StartAsync(W w, Guid appliance, DateOnly on, string source = Source, string likely = "84_106")
    {
        ProvisionalClockStart? start = null;
        var ex = await AsActorAsync(w.Org, ActorKind.User, w.DanaId, "ui", async sp =>
            start = await sp.GetRequiredService<IProvisionalClockPort>().StartAsync(new ProvisionalClockStartRequest(appliance, on, likely, source), CancellationToken.None));
        return (start, ex);
    }

    private static async Task<ProvisionalClockStart> StartedAsync(W w, Guid appliance, DateOnly on, string source = Source)
    {
        var (start, ex) = await StartAsync(w, appliance, on, source);
        Assert.True(ex is null && start is not null, "the port starts the provisional clock: " + R12Rec.Show(ex));
        return start!;
    }

    /// <summary>A world with a likely-covered appliance (charge 20, GWP 2088, substitute, rule set undetermined) at Plant 1.</summary>
    private async Task<(W W, Guid A)> LikelyAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await LikelyCoveredAsync(w, a, Dy(1, 1));
        return (w, a);
    }

    private Task<string> ClockJsonAsync(W w, Guid clock) =>
        fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(k)::text FROM app.work_order_clock k WHERE id = @c", ("c", clock)));

    // ================================================================================================ REF-01-AC4

    [Fact] // REF-01-AC4: an open provisional clock blocks the switch-off (409 pack_switch_blocked listing it, config.pack_switch.blocked, nothing changed); voided, the switch-off goes through; the two stored transactions stay readable with packActive false; nothing is deleted
    public async Task REF01_AC4_GivenOpenProvisionalClock_WhenSwitchedOff_ThenBlockedUntilVoided()
    {
        var (w, a) = await LikelyAsync("p01a4");
        foreach (var lb in new[] { "2", "3" }) await PostedAsync(w.Dana, TxBody(a, TypeChoice("404A"), pounds: lb, occurredAt: At(3, 1, 8)), "a stored transaction");
        var clock = (await StartedAsync(w, a, Date(3, 1))).ClockId;

        var blocked = await R9Calc.RefusedAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, "Coolers moved to the other plant"), 409, SwitchBlocked, null, "switch-off with a provisional clock");
        Assert.Contains(clock.ToString(), blocked, StringComparison.OrdinalIgnoreCase);
        Assert.True(await AuditAsync(fx, w.Org, R12Pack.SwitchBlocked) >= 1, "config.pack_switch.blocked is written");
        Assert.EndsWith("|on|" + await R12Pack.ContentVersionIdAsync(fx, Pack, ContentVersion), Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1)), StringComparison.Ordinal);

        await R9Calc.OkAsync(await DecideAsync(w.Dana, clock, "void", "Counsel says rule set none"), "void the provisional clock");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, "Coolers moved to the other plant"), "the switch-off after the void");
        var list = await R9Calc.OkAsync(await w.Dana.GetAsync($"{Transactions}?applianceId={a}"), "the stored transactions with the pack off");
        Assert.Equal(2, R9Calc.Items(list).Length);
        Assert.Contains("\"packActive\":false", list.ToJsonString().Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(2L, await TxCountAsync(fx, w.Org, a));
        Assert.Single(await ProvisionalClocksAsync(fx, w.Org));
    }

    // ================================================================================================ REF-02-AC2

    [Fact] // REF-02-AC2: an open provisional clock started 1 June keeps its template version and due date through an adopt to 1.0.2 (effective 20 June, one more protected field and list value): the preview lists it with due D; the adopt writes one config.pack_content.adopted naming the clock; the clock row is unchanged
    public async Task REF02_AC2_GivenRunningClock_WhenAdopted_ThenClockUnchangedAndListed()
    {
        var (w, code) = await CopyWorldAsync(fx, "p02a2", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await LikelyCoveredAsync(w, a, Dy(1, 1));
        Now = At(6, 1, 9);
        var clock = (await StartedAsync(w, a, Date(6, 1))).ClockId;
        var before = await ClockJsonAsync(w, clock);
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20), root =>
        {
            (ClassConfig(root)["protected_fields"] as System.Text.Json.Nodes.JsonArray)!.Add("safety_critical");
            var parts = Items(root, "config_lists").First(l => (string?)l["code"] == PartsList);
            (parts["values"] as System.Text.Json.Nodes.JsonArray)!.Add(new System.Text.Json.Nodes.JsonObject { ["code"] = "accumulator", ["label"] = "Accumulator" });
        });
        Now = At(6, 21, 9);
        var preview = await R9Calc.OkAsync(await PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "the preview");
        var listed = (preview["openRegulatedClocks"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(k => R9Calc.G(k, "clockId") == clock);
        Assert.True(listed is not null, "the preview lists the open clock: " + preview.ToJsonString());
        var due = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT due_local_date::text FROM app.work_order_clock WHERE id = @c", ("c", clock)));
        Assert.Contains(due, listed!.ToJsonString(), StringComparison.Ordinal);

        await R9Calc.OkAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, R9Calc.S(preview, "previewHash"), "Adopt June content")), "the adopt");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, Adopted, clock));
        Assert.True(await AuditAsync(fx, w.Org, ClassConfigUpdated) >= 1, "assets.assetclass.pack_config_updated");
        await Wrenchwell.Tests.Integration.Run13.F13.PackListValueAsync(fx, w.Org, PartsList, "accumulator");
        Assert.Equal(before, await ClockJsonAsync(w, clock));
    }

    // ================================================================================================ REF-03

    [Fact] // Developer (F1385): re-enabled against the refrigerant caller RefrigerantProvisionalService.StartAsync (the port is pack-neutral, F1359); REF-03-AC2 (port half): a provisional start for an appliance whose advisory is not likely covered is refused 422 advisory_not_likely_covered and opens nothing
    public async Task REF03_AC2_GivenBlend_WhenPortStarts_Then422NothingOpened()
    {
        var w = await WorldAsync(fx, "p03a2", At(3, 1, 9));
        var (wc, _) = await EquipmentAsync(fx, w, "WC-2");
        var a = await ApplianceAsync(fx, w, "WC-2 circuit 1", wc);
        await R9Calc.OkAsync(await BatchAsync(w.Dana, a, BatchBody(Dy(1, 1), "changed", "Nameplate read on site", (FullCharge, "40"), (SubstanceClass, "blend_or_mixed"))), "the blend");
        var ex = await AsActorAsync(w.Org, ActorKind.User, w.DanaId, "ui", async sp =>
            await sp.GetRequiredService<Wrenchwell.Modules.Refrigerant.RefrigerantProvisionalService>().StartAsync(a, Date(3, 1), Source, CancellationToken.None));
        Assert.True(ex is CodedException { Status: 422 } c && c.Code == NotLikelyCovered, "refused: " + R12Rec.Show(ex));
        Assert.Empty(await ProvisionalClocksAsync(fx, w.Org));
        Assert.Equal(0L, await ProvisionalTasksAsync(fx, w.Org));
    }

    [Fact] // REF-03-AC4: the port on 1 March opens one ref.provisional_review task and one running ref.provisional clock (provisional, provisional_started); the list shows its due date and age; the digest gives Dana one in-app notice; the void closes clock and task with the reason, writes provisional_decided and removes it from the list; nothing is deleted
    public async Task REF03_AC4_GivenLikelyCovered_WhenStartedListedDigestedAndVoided_ThenLifecycle()
    {
        var (w, a) = await LikelyAsync("p03a4");
        var start = await StartedAsync(w, a, Date(3, 1));
        Assert.True(start.Created, "the first start creates");
        var row = Assert.Single(await ProvisionalClocksAsync(fx, w.Org)).Split('|');
        Assert.Equal("provisional", row[1]);
        Assert.Equal(1L, await ProvisionalTasksAsync(fx, w.Org));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ProvisionalStarted, start.ClockId));

        var list = await R9Calc.ListAsync(w.Dana, Provisional);
        var item = list.FirstOrDefault(i => R9Calc.G(i, "clockId") == start.ClockId || R9Calc.G(i, "id") == start.ClockId);
        Assert.True(item is not null, "the clock is on the daily list");
        Assert.Contains(row[3], item!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("age", item.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        await JobAsync("RefrigerantProvisionalDigestJobs", /* QA fix after run 2: the job class name */ w.Org, At(3, 1, 23));
        Assert.Equal(1L, await NoticesToAsync(fx, w.Org, DigestType, w.DanaId));

        Now = At(3, 2, 9);
        await R9Calc.OkAsync(await DecideAsync(w.Dana, start.ClockId, "void", "Counsel says rule set none"), "the void");
        row = Assert.Single(await ProvisionalClocksAsync(fx, w.Org)).Split('|');
        Assert.Equal("voided", row[1]);
        Assert.Equal("closed", row[2]);
        Assert.Equal("Counsel says rule set none", row[4]);
        Assert.DoesNotContain("open", row[5].Split(','));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ProvisionalDecided, start.ClockId));
        Assert.DoesNotContain(await R9Calc.ListAsync(w.Dana, Provisional), i => R9Calc.G(i, "clockId") == start.ClockId || R9Calc.G(i, "id") == start.ClockId);
        Assert.Equal(1L, await ProvisionalTasksAsync(fx, w.Org));
    }

    [Fact] // REF-03-AC5: convert keeps the clock running with the same due date (converted); a later void is 409 provisional_already_decided; a SQL DELETE as ww_app is refused; a Technician's decision is 403; a 5-character reason is 422
    public async Task REF03_AC5_GivenConverted_WhenDecidedAgainDeletedOrBadCaller_ThenRefused()
    {
        var (w, a) = await LikelyAsync("p03a5");
        var clock = (await StartedAsync(w, a, Date(3, 1))).ClockId;
        var dueBefore = Assert.Single(await ProvisionalClocksAsync(fx, w.Org)).Split('|')[3];
        var tomas = await TomasAsync(fx, w);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(tomas.Client, clock, "convert", "Rule set 84 chosen on 2027-03-02")).StatusCode);
        await R9Calc.RefusedAsync(await DecideAsync(w.Dana, clock, "convert", "Short"), 422, null, null, "a 5-character reason");

        await R9Calc.OkAsync(await DecideAsync(w.Dana, clock, "convert", "Rule set 84 chosen on 2027-03-02"), "the convert");
        var row = Assert.Single(await ProvisionalClocksAsync(fx, w.Org)).Split('|');
        Assert.Equal("converted", row[1]);
        Assert.NotEqual("closed", row[2]);
        Assert.Equal(dueBefore, row[3]);
        await R9Calc.RefusedAsync(await DecideAsync(w.Dana, clock, "void", "Counsel says rule set none"), 409, AlreadyDecided, null, "a second decision");
        Assert.NotNull(await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.work_order_clock WHERE id = @c", ("c", clock))));
        Assert.Single(await ProvisionalClocksAsync(fx, w.Org));
    }

    [Fact] // REF-03-AC6: the port five times with one source ref gives one task and one clock; two coordinators deciding at once (convert, void): one wins, the other 409; with the started or the decided audit refused the start and the decision roll back
    public async Task REF03_AC6_GivenReplayRaceAndFailingAudit_WhenStartedAndDecided_ThenOneAndRollback()
    {
        var (w, a) = await LikelyAsync("p03a6");
        var starts = new List<ProvisionalClockStart>();
        for (var i = 0; i < 5; i++) starts.Add(await StartedAsync(w, a, Date(3, 1)));
        Assert.Single(starts.Select(s => s.ClockId).Distinct());
        Assert.Single(await ProvisionalClocksAsync(fx, w.Org));
        Assert.Equal(1L, await ProvisionalTasksAsync(fx, w.Org));

        var c1 = await CoordinatorAsync(fx, w, "CoordA");
        var c2 = await CoordinatorAsync(fx, w, "CoordB");
        var both = await Task.WhenAll(DecideAsync(c1.Client, starts[0].ClockId, "convert", "Rule set 84 chosen on 2027-03-02"), DecideAsync(c2.Client, starts[0].ClockId, "void", "Counsel says rule set none"));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadyDecided, null, "the losing decision");

        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-5");
        var b = await ApplianceAsync(fx, w, "RTU-5 circuit A", rtu);
        await LikelyCoveredAsync(w, b, Dy(1, 1));
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, ProvisionalStarted, () => StartAsync(w, b, Date(3, 1), "exceedance:test-2"));
        Assert.NotNull(failed.Error);
        Assert.Single(await ProvisionalClocksAsync(fx, w.Org));
        var clock = (await StartedAsync(w, b, Date(3, 1), "exceedance:test-2")).ClockId;
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, ProvisionalDecided, () => DecideAsync(w.Dana, clock, "void", "Counsel says rule set none"));
        Assert.False(res.IsSuccessStatusCode, $"the decision fails with its audit row: {(int)res.StatusCode}");
        Assert.Contains(await ProvisionalClocksAsync(fx, w.Org), r => r.StartsWith(clock + "|provisional|", StringComparison.OrdinalIgnoreCase));
    }

    // ================================================================================================ provisional route group (isolation plan)

    [Fact] // REF-03-AC6 / spec 8: Bravo sees none of Alpha's clocks and its decision on an Alpha clock id is the unknown-id 404; the Plant 2 administrator's decision is the same 404; nothing is decided
    public async Task ISO_ProvisionalRoutes_GivenOtherOrgOrOutOfSite_WhenListedOrDecided_ThenNoneAndSame404()
    {
        var (w, a) = await LikelyAsync("p03i");
        var clock = (await StartedAsync(w, a, Date(3, 1))).ClockId;
        var bravo = await BravoWorldAsync(fx, "p03i");
        var bravoList = await TextAsync(await bravo.Dana.GetAsync(Provisional));
        Assert.DoesNotContain(clock.ToString(), bravoList, StringComparison.OrdinalIgnoreCase);
        foreach (var (c, who) in new[] { (bravo.Dana, "Bravo"), (w.Lena, "Plant 2 administrator") })
            await SameNotFoundAsync(() => DecideAsync(c, Guid.CreateVersion7(), "void", "Counsel says rule set none"), () => DecideAsync(c, clock, "void", "Counsel says rule set none"), who + " decides");
        Assert.Equal("provisional", Assert.Single(await ProvisionalClocksAsync(fx, w.Org)).Split('|')[1]);
    }

    [Fact] // NC1/NC2 for the provisional routes: Dana reads her list (200, the clock listed); a Bravo coordinator decides a Bravo clock (200)
    public async Task NC2_ProvisionalRoutes_GivenOwnOrg_WhenListedAndDecided_ThenServed()
    {
        var (w, a) = await LikelyAsync("p03in");
        var clock = (await StartedAsync(w, a, Date(3, 1))).ClockId;
        Assert.Contains(clock.ToString(), (await R9Calc.OkAsync(await w.Dana.GetAsync(Provisional), "NC1")).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var (b, ba) = await LikelyAsync("p03inb");
        var bclock = (await StartedAsync(b, ba, Date(3, 1))).ClockId;
        var coord = await CoordinatorAsync(fx, b);
        await R9Calc.OkAsync(await DecideAsync(coord.Client, bclock, "convert", "Rule set 84 chosen on 2027-03-02"), "NC2");
    }
}
