using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R16R4Packet;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-22 (Run 15 below-the-bar note 2a; spec R4 4): the instrument packet's corrective_actions section (FoodInstrumentPacket,
/// FoodR8Packet.cs:117-126) drops the record types hidden from the packet's REQUESTER (IRecordVisibility.HiddenTypesForAsync(request.RequesterId),
/// not the host actor: a job may build the packet for a person); the review_tasks subjects then come from the filtered list, so a hidden record
/// seeds no review row and its id is in no section and no trail. The world: Alpha with Food on at Plant 1 (R15e/R15f), instrument TQ-6 (a Food
/// monitoring instrument), a corrective action and a correction both naming it; a visible_only rule on the correction type names Zed's role only,
/// so the correction type is hidden from Pia (the entry's "QA reader", her own role). Requesters hold the packet rights (R16R4Packet.PacketVerbs)
/// at Plant 1. Red first: AC1 (both listed today; seam and route). AC2, AC3, AC4 are pins. Fixed dates (2027-03-02, R15e).
/// </summary>
public sealed class Run16RoundR4InstrumentPacketVisibilityTests(TestDatabase fx)
{
    private sealed record W(E.W World, R6Q.AssetRef Tq6, Guid Ca, string CaTitle, Guid Correction, string CorrectionTitle, R2Pack.Person Pia, R2Pack.Person Zed);

    private async Task<W> WorldAsync(string key)
    {
        var (w, _) = await R15f.CalWorldAsync(fx, key);
        var tq6 = await R15h.FoodInstrumentAsync(fx, w, "TQ-6");
        var caTitle = "CA probe drift TQ-6 " + Hex(6);
        var corrTitle = "Correction relabel TQ-6 " + Hex(6);
        var ca = await RecordOnAsync(fx, w, G.CaType, w.Plant1, tq6.Id, caTitle);
        var corr = await RecordOnAsync(fx, w, G.CorrectionType, w.Plant1, tq6.Id, corrTitle);
        var (pia, _) = await PersonAsync(fx, w, "Pia", [w.Plant1], PacketVerbs);
        var (zed, zedRole) = await PersonAsync(fx, w, "Zed", [w.Plant1], PacketVerbs);
        await R4P.RuleOkAsync(w.Priya, "record_type", E.C(w, G.CorrectionType), null, zedRole, "visible_only");
        return new W(w, tq6, ca, caTitle, corr, corrTitle, pia, zed);
    }

    [Fact] // FX16-22-AC1 (red first: both listed today; the service seam): Pia (correction type hidden from her role) gathers TQ-6's packet: corrective_actions lists the corrective action only; the correction's id is in no section, no trail and no review row
    public async Task FX16_22_AC1_GivenHiddenCorrectionType_WhenPiaGathers_ThenCorrectiveActionOnly()
    {
        var s = await WorldAsync("r16-r4-ip1");
        var sections = await GatherAsync(fx, s.World.Org, s.Tq6.Id, s.Pia.Id, s.World.Plant1);
        Assert.Equal(new[] { s.CaTitle }, Texts(sections, CorrectiveActions, "title"));
        Assert.DoesNotContain(s.Correction.ToString(), All(sections), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(s.CorrectionTitle, All(sections), StringComparison.Ordinal);
        Assert.DoesNotContain(Rows(sections, R16R4Packet.ReviewTasks), r => (string?)r["subject_id"] == s.Correction.ToString());
    }

    [Fact] // FX16-22-AC1 (red first; the packet route, the requester's own job): Pia's instrument packet of TQ-6 carries the corrective action and not the correction
    public async Task FX16_22_AC1_GivenHiddenCorrectionType_WhenPiaRequestsPacket_ThenCorrectionAbsent()
    {
        var s = await WorldAsync("r16-r4-ip1r");
        var text = await PacketTextAsync(s.World.Org, s.Pia.Client, s.Tq6.Id);
        Assert.Contains(s.CaTitle, text, StringComparison.Ordinal);
        Assert.DoesNotContain(s.CorrectionTitle, text, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Correction.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX16-22-AC1 (the requester decides, not the host actor): the same gather for Zed (the role the rule names) lists both, so the filter is per requester
    public async Task FX16_22_AC1_GivenTwoRequesters_WhenGathered_ThenEachByOwnRoles()
    {
        var s = await WorldAsync("r16-r4-ip1q");
        var pia = await GatherAsync(fx, s.World.Org, s.Tq6.Id, s.Pia.Id, s.World.Plant1);
        var zed = await GatherAsync(fx, s.World.Org, s.Tq6.Id, s.Zed.Id, s.World.Plant1);
        Assert.Single(Rows(pia, CorrectiveActions));
        Assert.Equal(2, Rows(zed, CorrectiveActions).Count);
    }

    [Fact] // FX16-22-AC2 (control, pin): Zed (no hidden type) gathers the packet: both records appear
    public async Task FX16_22_AC2_GivenNoHiddenTypes_WhenZedGathers_ThenBothRecords()
    {
        var s = await WorldAsync("r16-r4-ip2");
        var sections = await GatherAsync(fx, s.World.Org, s.Tq6.Id, s.Zed.Id, s.World.Plant1);
        var titles = Texts(sections, CorrectiveActions, "title");
        Assert.Contains(s.CaTitle, titles);
        Assert.Contains(s.CorrectionTitle, titles);
    }

    [Fact] // FX16-22-AC3 (pin): Ivy holds inventory.view (and the packet rights) but not pack_records.view at Plant 1: the corrective_actions section is empty
    public async Task FX16_22_AC3_GivenNoPackRecordsView_WhenGathered_ThenSectionEmpty()
    {
        var s = await WorldAsync("r16-r4-ip3");
        var (ivy, _) = await PersonAsync(fx, s.World, "Ivy", [s.World.Plant1], "assets.view", "inventory.view", "records.export", "reports.export");
        var sections = await GatherAsync(fx, s.World.Org, s.Tq6.Id, ivy.Id, s.World.Plant1);
        Assert.Empty(Rows(sections, CorrectiveActions));
        Assert.DoesNotContain(s.CaTitle, All(sections), StringComparison.Ordinal);
    }

    [Fact] // FX16-22-AC4 (isolation with a control, pin): Bravo has its own TQ-6 with a correction and a corrective action: Alpha's packet (Zed) never carries Bravo's rows; Bravo's administrator reads Bravo's two
    public async Task FX16_22_AC4_GivenBravoSameNamedInstrument_WhenAlphaGathers_ThenNoBravoRows()
    {
        var s = await WorldAsync("r16-r4-ip4");
        var b = await E.BravoAsync(fx, "r16-r4-ip4");
        var btq6 = await R15h.FoodInstrumentAsync(fx, b, "TQ-6");
        var bCa = "Bravo CA TQ-6 " + Hex(6);
        var bCorr = "Bravo correction TQ-6 " + Hex(6);
        await RecordOnAsync(fx, b, G.CaType, b.Plant1, btq6.Id, bCa);
        await RecordOnAsync(fx, b, G.CorrectionType, b.Plant1, btq6.Id, bCorr);
        var alpha = All(await GatherAsync(fx, s.World.Org, s.Tq6.Id, s.Zed.Id, s.World.Plant1));
        Assert.DoesNotContain(bCa, alpha, StringComparison.Ordinal);
        Assert.DoesNotContain(bCorr, alpha, StringComparison.Ordinal);
        var bravo = Texts(await GatherAsync(fx, b.Org, btq6.Id, b.PriyaId, b.Plant1), CorrectiveActions, "title");
        Assert.Contains(bCa, bravo);
        Assert.Contains(bCorr, bravo);
        Assert.DoesNotContain(s.CaTitle, bravo);
    }
}
