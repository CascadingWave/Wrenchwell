using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-25 (Run 15 below-the-bar note 4; spec R4 4): POST /pack-records/draft-from with sourceKind pack_record answers the unknown-id
/// 404 (the same body as an unknown id, nothing written) unless the source record is visible to the caller: its record type is not hidden from
/// the caller's roles (IRecordVisibility.HiddenTypesForAsync(actor)) AND the caller holds pack_records.view at its site. Today only
/// pack_records.create is checked (FoodActions.cs:143) and the pack_record branch (:244-255) has no visibility call, so a hidden source is drafted
/// (201) or answers 422 draft_not_offered (an existence oracle). The source here is a Food broken-part record BP-14 (type food_broken_part, which
/// offers the corrective action, R7-7) recorded by Dana at Plant 1 before a visible_only rule names the role of Nia only. People: Lee (the
/// entry's "Line lead": recorder verbs, his own role), Nia (a distinct role named by the rule), Cy (pack_records.create without view). The
/// draft-created event as built is food.action.draft_created (the entry says food.draft.created; the built name governs, R15g). Red first: AC1 and
/// AC3 (201 today); AC2 and AC4 are pins. Fixed dates (the R15e world, 2027-03-02).
/// </summary>
public sealed class Run16RoundR4DraftFromRecordVisibilityTests(TestDatabase fx)
{
    private sealed record W(E.W World, Guid Bp, R2Pack.Person Lee, R2Pack.Person Nia, Guid NiaRole);

    /// <summary>The broken-part record BP-14 at Plant 1, then a visible_only rule on its type naming Nia's role only.</summary>
    private async Task<W> WorldAsync(string key, bool rule = true)
    {
        var w = await E.WorldAsync(fx, key);
        var fp = await E.AssetAsync(fx, w, "Filler pump", "FP-14");
        await E.FlagOkAsync(w.Priya, fp.Id, E.FlagContact);
        var bp = R9Calc.Id(await R9Calc.OkAsync(await E.BrokenAsync(w.Dana, E.BrokenBody(w.Plant1, fp.Id, key: "dana-bp-14-" + Hex(4))), "BP-14: the missing bolt"));
        var lee = await R4P.PersonAsync(fx, w.X, "Lee", [w.Plant1], Recorder);
        var niaRole = await CustodyQa.CustomRoleAsync(w.Priya, "Line quality FX16-25 " + Hex(4), Recorder);
        var nia = await R2Pack.PersonAsync(fx, w.X, niaRole, "Nia", w.Plant1);
        if (rule) await R4P.RuleOkAsync(w.Priya, "record_type", E.C(w, E.BrokenType), null, niaRole, "visible_only");
        return new W(w, bp, lee, nia, niaRole);
    }

    private static Dictionary<string, object?> Body(W s, Guid source, string? key = null) => DraftBody("pack_record", source, E.C(s.World, CaType), key);

    private async Task NothingWrittenAsync(W s, string what)
    {
        Assert.True(await RecordsOfAsync(fx, s.World, CaType) == 0, $"{what}: no corrective action exists");
        Assert.Empty(await BySourceRefAsync(fx, s.World.Org, DraftRef("pack_record", s.Bp, E.C(s.World, CaType))));
        Assert.Equal(0L, await AuditAsync(fx, s.World.Org, DraftCreated));
    }

    [Fact] // FX16-25-AC1 (negative, red first: 201 today): BP-14's type is hidden from Lee's role; Lee (pack_records.create at Plant 1) posts a draft from kind pack_record id BP-14: the unknown-id 404 body (identical to a random id), nothing written
    public async Task FX16_25_AC1_GivenHiddenTypeSource_WhenDraftPosted_ThenUnknownId404()
    {
        var s = await WorldAsync("r16-r4-df1");
        var unknown = await Inv.NotFoundBodyAsync(await DraftFromAsync(s.Lee.Client, Body(s, Guid.CreateVersion7())), "a random source id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await DraftFromAsync(s.Lee.Client, Body(s, s.Bp, "lee-bp-14")), "Lee drafts from the hidden BP-14"));
        await NothingWrittenAsync(s, "Lee's refused draft");
    }

    [Fact] // FX16-25-AC1 (no oracle, red first): for the hidden source a type it does NOT offer answers the same 404, never 422 draft_not_offered
    public async Task FX16_25_AC1_GivenHiddenTypeSource_WhenUnofferedTypePosted_ThenSame404Not422()
    {
        var s = await WorldAsync("r16-r4-df1o");
        var unknown = await Inv.NotFoundBodyAsync(await DraftFromAsync(s.Lee.Client, DraftBody("pack_record", Guid.CreateVersion7(), E.C(s.World, ReviewType))), "a random source id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await DraftFromAsync(s.Lee.Client, DraftBody("pack_record", s.Bp, E.C(s.World, ReviewType))), "an unoffered type from the hidden BP-14"));
        await NothingWrittenAsync(s, "Lee's probe");
    }

    [Fact] // FX16-25-AC2 (control and replay, pin): Nia (the role the rule names) posts the same body twice at once: both succeed and answer the same record; one record, one food.action.draft_created row, linked to BP-14
    public async Task FX16_25_AC2_GivenVisibleSource_WhenPostedTwiceAtOnce_ThenOneRecord()
    {
        var s = await WorldAsync("r16-r4-df2");
        var results = await Task.WhenAll(DraftFromAsync(s.Nia.Client, Body(s, s.Bp, "nia-bp-14")), DraftFromAsync(s.Nia.Client, Body(s, s.Bp, "nia-bp-14")));
        var ids = new List<Guid>();
        foreach (var r in results) ids.Add(R9Calc.Id(await R9Calc.OkAsync(r, "Nia's draft")));
        Assert.Single(ids.Distinct());
        var id = Assert.Single(await BySourceRefAsync(fx, s.World.Org, DraftRef("pack_record", s.Bp, E.C(s.World, CaType))));
        Assert.Equal(ids[0], id);
        Assert.Equal(1L, await AuditAsync(fx, s.World.Org, DraftCreated));
        Assert.Equal(1L, await LinksAsync(fx, s.World.Org, id, "pack_record", s.Bp));
    }

    [Fact] // FX16-25-AC2 (control, pin): without the rule Lee drafts from BP-14 (201), so the AC1 refusal is the rule's doing, not Lee's verbs
    public async Task FX16_25_AC2_GivenNoRule_WhenLeeDrafts_ThenCreated()
    {
        var s = await WorldAsync("r16-r4-df2c", rule: false);
        await R12Rec.CreatedAsync(await DraftFromAsync(s.Lee.Client, Body(s, s.Bp, "lee-bp-14c")), "Lee drafts without the rule");
        Assert.Single(await BySourceRefAsync(fx, s.World.Org, DraftRef("pack_record", s.Bp, E.C(s.World, CaType))));
    }

    [Fact] // FX16-25-AC3 (red first: 201 today): Cy holds pack_records.create but not pack_records.view at Plant 1 (no rule): the draft from BP-14 is the unknown-id 404, nothing written
    public async Task FX16_25_AC3_GivenCreateWithoutView_WhenDraftPosted_Then404()
    {
        var s = await WorldAsync("r16-r4-df3", rule: false);
        var cy = await R4P.PersonAsync(fx, s.World.X, "Cy", [s.World.Plant1], "pack_records.create", "assets.view");
        var unknown = await Inv.NotFoundBodyAsync(await DraftFromAsync(cy.Client, Body(s, Guid.CreateVersion7())), "a random source id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await DraftFromAsync(cy.Client, Body(s, s.Bp, "cy-bp-14")), "Cy drafts from BP-14 without view"));
        await NothingWrittenAsync(s, "Cy's refused draft");
    }

    [Fact] // FX16-25-AC4 (isolation with a control, pin): Nadia (Bravo administrator) posts a draft from Alpha's BP-14 id: the unknown-id 404 body, nothing written in Alpha or Bravo; control: Nia drafts it (2xx)
    public async Task FX16_25_AC4_GivenBravo_WhenDraftingFromAlphaRecord_Then404()
    {
        var s = await WorldAsync("r16-r4-df4");
        var b = await E.BravoAsync(fx, "r16-r4-df4");
        var unknown = await Inv.NotFoundBodyAsync(await DraftFromAsync(b.Priya, DraftBody("pack_record", Guid.CreateVersion7(), E.C(b, CaType))), "a random source id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await DraftFromAsync(b.Priya, DraftBody("pack_record", s.Bp, E.C(b, CaType), "nadia-bp-14")), "Nadia drafts from Alpha's BP-14"));
        await NothingWrittenAsync(s, "Nadia's draft");
        Assert.Equal(0L, await RecordsOfAsync(fx, b, CaType));
        await R9Calc.OkAsync(await DraftFromAsync(s.Nia.Client, Body(s, s.Bp, "nia-bp-14c")), "control: Nia drafts");
    }
}
