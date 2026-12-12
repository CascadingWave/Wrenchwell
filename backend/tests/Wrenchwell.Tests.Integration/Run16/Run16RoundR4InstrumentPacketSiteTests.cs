using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R16R4Packet;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-23 (Run 15 below-the-bar note 2b; spec R4 4): the instrument packet's readings_by_instrument section (FoodR8Packet.cs:101-109)
/// lists only work-order readings of the REQUEST site: the readings SQL gains AND w.site_id = request.SiteId. Grounding correction SA-R16-16:
/// the core passes the instrument's own site as the packet site (PacketSafetyKinds.VisibleSiteAsync, RecordPacketService), so "an instrument of
/// another site" cannot be named through the route (that is the existing unknown-id 404, pinned in AC2); the real leak is readings taken with the
/// instrument on OTHER sites' work orders (an instrument moved, or carried to another plant). The 404 is kept in the gather as defence in depth
/// (the Developer's note): GatherAsync for an instrument not located in request.SiteId throws NotFoundException (seam case in AC2). The world:
/// Alpha with Food on at Plant 1 and Plant 2 (the entry's North = Plant 1 = x.South, South = Plant 2 = x.Main), instrument TQ-2 at Plant 1, a
/// work order at Plant 1 and one at Plant 2, each with a step whose reading names TQ-2 (set-up SQL). Red first: AC1 (both readings today, seam and
/// route), AC2 seam defence, AC3 (each site's packet lists both today). The AC2 route case and the Bravo half of AC3 are pins. Fixed dates
/// (2027-03-02, R15e).
/// </summary>
public sealed class Run16RoundR4InstrumentPacketSiteTests(TestDatabase fx)
{
    private sealed record W(E.W World, R6Q.AssetRef Tq2, R6Q.AssetRef Line1, R6Q.AssetRef Line2, string Plant1Step, string Plant2Step);

    private async Task<W> WorldAsync(string key)
    {
        var w = await E.WorldAsync(fx, key, alsoPlant2: true);
        var tq2 = await R15h.FoodInstrumentAsync(fx, w, "TQ-2");
        var line1 = await E.AssetAsync(fx, w, "Cooker line 1", "CK-1-" + Hex(4));
        var line2 = await E.AssetAsync(fx, w, "Cooker line 2", "CK-2-" + Hex(4), w.Plant2);
        var p1 = "Core temp Plant 1 " + Hex(6);
        var p2 = "Core temp Plant 2 " + Hex(6);
        await ReadingAsync(fx, w, line1, tq2.Id, p1);
        await ReadingAsync(fx, w, line2, tq2.Id, p2);
        return new W(w, tq2, line1, line2, p1, p2);
    }

    [Fact] // FX16-23-AC1 (red first: both readings today; the service seam): Rhea (work_orders.view at Plant 1 only) gathers TQ-2's packet for Plant 1: only the Plant 1 reading is listed
    public async Task FX16_23_AC1_GivenReadingAtOtherSite_WhenGatheredForPlant1_ThenOnlyPlant1Reading()
    {
        var s = await WorldAsync("r16-r4-is1");
        var (rhea, _) = await PersonAsync(fx, s.World, "Rhea", [s.World.Plant1], PacketVerbs);
        var sections = await GatherAsync(fx, s.World.Org, s.Tq2.Id, rhea.Id, s.World.Plant1);
        Assert.Equal(new[] { s.Plant1Step }, Texts(sections, Readings, "step"));
    }

    [Fact] // FX16-23-AC1 (red first; the packet route): Rhea's instrument packet of TQ-2 carries the Plant 1 reading and not the Plant 2 reading
    public async Task FX16_23_AC1_GivenReadingAtOtherSite_WhenPacketRequested_ThenPlant2ReadingAbsent()
    {
        var s = await WorldAsync("r16-r4-is1r");
        var (rhea, _) = await PersonAsync(fx, s.World, "Rhea", [s.World.Plant1], PacketVerbs);
        var text = await PacketTextAsync(s.World.Org, rhea.Client, s.Tq2.Id);
        Assert.Contains(s.Plant1Step, text, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Plant2Step, text, StringComparison.Ordinal);
    }

    [Fact] // FX16-23-AC2 (negative, pin; the reachable form, SA-R16-16): Rhea (rights at Plant 1 only) names instrument TQ-9 located at Plant 2: the same 404 body as an unknown id, nothing queued
    public async Task FX16_23_AC2_GivenInstrumentOfOtherSite_WhenPacketRequested_ThenUnknownId404()
    {
        var s = await WorldAsync("r16-r4-is2");
        var tq9 = await R15h.FoodInstrumentAsync(fx, s.World, "TQ-9", s.World.Plant2);
        var (rhea, _) = await PersonAsync(fx, s.World, "Rhea", [s.World.Plant1], PacketVerbs);
        var unknown = await Inv.NotFoundBodyAsync(await R15h.PacketAsync(rhea.Client, R15h.InstrumentKind, Guid.CreateVersion7()), "an unknown instrument");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await R15h.PacketAsync(rhea.Client, R15h.InstrumentKind, tq9.Id), "Rhea names TQ-9 of Plant 2"));
        Assert.Equal(0L, await fx.CountAsync(s.World.Org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet' AND related_id = @e", ("e", tq9.Id)));
    }

    [Fact] // FX16-23-AC2 (defence in depth, red first: today the gather answers with sections): the gather asked for Plant 1 with an instrument located at Plant 2 throws the unknown-id NotFoundException and lists nothing
    public async Task FX16_23_AC2_GivenInstrumentNotInRequestSite_WhenGathered_ThenNotFound()
    {
        var s = await WorldAsync("r16-r4-is2d");
        var tq9 = await R15h.FoodInstrumentAsync(fx, s.World, "TQ-9", s.World.Plant2);
        var (both, _) = await PersonAsync(fx, s.World, "Quinn", [s.World.Plant1, s.World.Plant2], PacketVerbs);
        await Assert.ThrowsAsync<NotFoundException>(() => GatherAsync(fx, s.World.Org, tq9.Id, both.Id, s.World.Plant1));
    }

    [Fact] // FX16-23-AC3 (red first: each site's packet lists both today): Quinn holds the rights at both plants: TQ-2's packet (at Plant 1) lists only the Plant 1 reading; after TQ-2 moves to Plant 2 its packet (now at Plant 2) lists only the Plant 2 reading
    public async Task FX16_23_AC3_GivenRightsAtBothSites_WhenEachSitePacketGathered_ThenOwnSiteReadingsOnly()
    {
        var s = await WorldAsync("r16-r4-is3");
        var (quinn, _) = await PersonAsync(fx, s.World, "Quinn", [s.World.Plant1, s.World.Plant2], PacketVerbs);
        Assert.Equal(new[] { s.Plant1Step }, Texts(await GatherAsync(fx, s.World.Org, s.Tq2.Id, quinn.Id, s.World.Plant1), Readings, "step"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET location_id = @l WHERE id = @a", ("l", s.Line2.Location), ("a", s.Tq2.Id));
        Assert.Equal(new[] { s.Plant2Step }, Texts(await GatherAsync(fx, s.World.Org, s.Tq2.Id, quinn.Id, s.World.Plant2), Readings, "step"));
    }

    [Fact] // FX16-23-AC3 (isolation with a control, pin): Bravo's TQ-2 has a reading of its own: Alpha's packet never lists it; Bravo's administrator reads Bravo's reading only
    public async Task FX16_23_AC3_GivenBravoReading_WhenAlphaGathers_ThenNoBravoReading()
    {
        var s = await WorldAsync("r16-r4-is3b");
        var b = await E.BravoAsync(fx, "r16-r4-is3b");
        var btq2 = await R15h.FoodInstrumentAsync(fx, b, "TQ-2");
        var bLine = await E.AssetAsync(fx, b, "Cooker line 1", "CK-1-" + Hex(4));
        var bStep = "Core temp Bravo " + Hex(6);
        await ReadingAsync(fx, b, bLine, btq2.Id, bStep);
        var (quinn, _) = await PersonAsync(fx, s.World, "Quinn", [s.World.Plant1, s.World.Plant2], PacketVerbs);
        Assert.DoesNotContain(bStep, All(await GatherAsync(fx, s.World.Org, s.Tq2.Id, quinn.Id, s.World.Plant1)), StringComparison.Ordinal);
        var bravo = Texts(await GatherAsync(fx, b.Org, btq2.Id, b.PriyaId, b.Plant1), Readings, "step");
        Assert.Equal(new[] { bStep }, bravo);
    }
}
