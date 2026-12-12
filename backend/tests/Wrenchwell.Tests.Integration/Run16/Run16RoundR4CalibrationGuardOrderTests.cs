using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using R15d = Wrenchwell.Tests.Integration.Run15.R15d;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-17 (Run 15 final review C10; ruling RS-R16-17, reverses the Run 15 R8 RC2/RC6 "guard first" ordering): on the three calibration
/// writes (SetInstrumentAsync, RecordAsync, EditAsync) the order is (1) the asset or record resolved under RLS and visible at its site, else the
/// unknown-id 404 with NO refusal row; (2) the verb at the site, else 403 (existing text); (3) the person-only guard (403
/// regulated_action_person_only for record and edit, protected_attribute_person_only for the instrument flag as built in R8, one required refusal
/// row food.action.refused); (4) the rest. World: R15e (Plant 1 = x.South, food pack on, so the Food guard applies; Plant 2 = x.Main).
/// Ambiguity resolved: an API key (service account) acts on EVERY site (D84, AccessEvaluator: the key's scopes with SiteSet.All), so "a key with
/// rights at North Plant only" cannot be built with a real key. The site-limited non-person caller of AC1 is therefore a person's id acting with
/// the refused source import_batch (RegulatedActorGuard.RefusedSources; R12Rec.NonPersons lists it): Ravi (x.OutOfSite, administrator of Plant 2
/// only) through the service. The HTTP key cases are AC2 (a key with the scopes, all sites) and AC4 (Bravo's key). Red first: AC1 (403 and a
/// refusal row today) and the non-person view-only case of AC3. AC2, AC3 (person) and AC4 are pins.
/// </summary>
public sealed class Run16RoundR4CalibrationGuardOrderTests(TestDatabase fx)
{
    private const string Import = "import_batch";
    private const string EditText = "needs the asset edit permission";

    private static bool Is(Exception? ex, int status) => ex is DomainException d && d.Status == status;

    private static bool IsPersonOnly(Exception? ex) =>
        ex is CodedException { Status: 403 } c && (c.Code == E.RegulatedPersonOnly || c.Code == E.ProtectedPersonOnly);

    private Task<Guid> UserIdAsync(Guid org, string fullName) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.app_user WHERE full_name = @n", ("n", fullName)));

    private Task<string> FlagAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT measuring_instrument::text FROM app.asset WHERE id = @a", ("a", asset)));

    /// <summary>The three writes run as <paramref name="actor"/> (a person's id) with the refused source import_batch: the exceptions in order flag, record, edit.</summary>
    private static async Task<Exception?[]> ThreeWritesAsync(E.W w, Guid actor, Guid instrument, Guid draft, Guid ref01) =>
    [
        await R15d.ActAsync(w.Org, ActorKind.User, actor, Import, "CalibrationService", "SetInstrumentAsync", new { measuringInstrument = false }, [instrument]),
        await R15d.ActAsync(w.Org, ActorKind.User, actor, Import, "CalibrationService", "RecordAsync", F6.PassBody(instrument, w.PriyaId, ref01)),
        await R15d.ActAsync(w.Org, ActorKind.User, actor, Import, "CalibrationService", "EditAsync", F6.PassBody(instrument, w.PriyaId, ref01), [draft]),
    ];

    [Fact] // FX16-17-AC1 (negative, red first: 403 and a refusal row today): Ravi (Plant 2 only) acting with source import_batch posts SetInstrument, Record and Edit for TQ-5 at Plant 1: each answers the unknown-id 404 (NotFoundException); no refusal row; nothing changes
    public async Task FX16_17_AC1_GivenUnseenInstrument_WhenNonPersonWrites_Then404AndNoRefusalRow()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r16-r4-go1");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(tq5.Id, w.PriyaId, ref01.Id), "Priya's draft on TQ-5");
        var ravi = await UserIdAsync(w.Org, "Olga Main");
        var records = await F6.RecordsAsync(fx, w.Org, tq5.Id);
        var before = await RefusalRowsAsync(fx, w.Org);

        var r = await ThreeWritesAsync(w, ravi, tq5.Id, draft, ref01.Id);
        Assert.True(Is(r[0], 404) && r[0] is NotFoundException, $"SetInstrument on an unseen instrument: {R12Rec.Show(r[0])}");
        Assert.True(Is(r[1], 404) && r[1] is NotFoundException, $"Record on an unseen instrument: {R12Rec.Show(r[1])}");
        Assert.True(Is(r[2], 404) && r[2] is NotFoundException, $"Edit of a record of an unseen instrument: {R12Rec.Show(r[2])}");
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal(records, await F6.RecordsAsync(fx, w.Org, tq5.Id));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
        Assert.Equal("draft", R9Calc.S(await F6.RecordRowAsync(fx, w.Org, draft), "state"));
    }

    [Fact] // FX16-17-AC1 (body): the HTTP 404 an unseen instrument answers is the unknown-id body: Ravi (a person, Plant 2 only) PUTs the flag of TQ-5 and of a random id: identical 404 bodies, no refusal row (pin of the person path; the non-person path is the service test above)
    public async Task FX16_17_AC1_GivenUnseenInstrument_WhenPersonOfOtherSiteWrites_ThenUnknownIdBody()
    {
        var (w, _) = await F6.CalWorldAsync(fx, "r16-r4-go1b");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var before = await RefusalRowsAsync(fx, w.Org);
        await E.SameNotFoundAsync(() => Run5.Inv.SetInstrumentAsync(w.Ravi, Guid.CreateVersion7(), false), () => Run5.Inv.SetInstrumentAsync(w.Ravi, tq5.Id, false), "Ravi clears TQ-5's flag");
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
    }

    [Fact] // FX16-17-AC2 (control, pin): an API key with the inventory and asset scopes (all sites) posts SetInstrument (flag clear), Record and Edit for TQ-5: each 403 with the person-only code, one refusal row each, nothing written
    public async Task FX16_17_AC2_GivenVisibleInstrumentAndVerb_WhenApiKeyWrites_Then403OneRowEach()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r16-r4-go2");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(tq5.Id, w.PriyaId, ref01.Id), "Priya's draft on TQ-5");
        var key = await R4P.MachineKeyAsync(w.X, "inventory.view", "inventory.create", "inventory.edit", "assets.view", "assets.edit");
        Assert.True(key is not null, "the inventory and asset scopes are machine scopes");
        var before = await RefusalRowsAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await MachinePutAsync(fx, key!, $"{V1}/assets/{tq5.Id}/measuring-instrument", new { measuringInstrument = false }), 403, E.ProtectedPersonOnly, null,
            "an API key clears the instrument flag");
        Assert.Equal(before + 1, await RefusalRowsAsync(fx, w.Org));
        await R9Calc.RefusedAsync(await MachinePostAsync(fx, key!, Calibration, F6.PassBody(tq5.Id, null, ref01.Id)), 403, E.RegulatedPersonOnly, null, "an API key records");
        Assert.Equal(before + 2, await RefusalRowsAsync(fx, w.Org));
        await R9Calc.RefusedAsync(await MachinePutAsync(fx, key!, $"{Calibration}/{draft}", F6.PassBody(tq5.Id, null, ref01.Id)), 403, E.RegulatedPersonOnly, null, "an API key edits the draft");
        Assert.Equal(before + 3, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal(1L, await F6.RecordsAsync(fx, w.Org, tq5.Id));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
        Assert.Equal("draft", R9Calc.S(await F6.RecordRowAsync(fx, w.Org, draft), "state"));
    }

    [Fact] // FX16-17-AC2 (control, pin, service path): Priya's id acting with source import_batch (all sites, every verb) on the three writes: each the person-only 403, one refusal row each
    public async Task FX16_17_AC2_GivenVisibleInstrumentAndVerb_WhenImportWrites_Then403OneRowEach()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r16-r4-go2s");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(tq5.Id, w.PriyaId, ref01.Id), "Priya's draft on TQ-5");
        var before = await RefusalRowsAsync(fx, w.Org);
        var r = await ThreeWritesAsync(w, w.PriyaId, tq5.Id, draft, ref01.Id);
        for (var i = 0; i < r.Length; i++) Assert.True(IsPersonOnly(r[i]), $"write {i}: {R12Rec.Show(r[i])}");
        Assert.Equal(before + 3, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal(1L, await F6.RecordsAsync(fx, w.Org, tq5.Id));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
    }

    [Fact] // FX16-17-AC3 (pin): Ned Park (a person) with assets.view at Plant 1 only PUTs the flag of TQ-5: 403 "needs the asset edit permission", no person-only refusal row, the flag unchanged
    public async Task FX16_17_AC3_GivenPersonWithViewOnly_WhenSetInstrument_Then403VerbTextNoRefusalRow()
    {
        var (w, _) = await F6.CalWorldAsync(fx, "r16-r4-go3");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var ned = await R4P.PersonAsync(fx, w.X, "Ned", [w.Plant1], "assets.view");
        var before = await RefusalRowsAsync(fx, w.Org);
        // F1860 (disclosed same-round adaptation): over HTTP the route's own permission filter answers the generic 403 before the service runs (no
        // person-only code, no refusal row); the service's verb text is pinned by the seam case below
        await R9Calc.RefusedAsync(await Run5.Inv.SetInstrumentAsync(ned.Client, tq5.Id, false), 403, null, null, "Ned clears the flag");
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
    }

    [Fact] // FX16-17-AC3 (verb before the guard, red first: the person-only 403 and a row today): Ned's id acting with source import_batch (assets.view and inventory.view at Plant 1, no edit or create): SetInstrument answers the 403 verb refusal (ForbiddenException, "needs the asset edit permission") and Record the 403 inventory create refusal, neither the person-only code; no refusal row
    public async Task FX16_17_AC3_GivenNonPersonWithViewOnly_WhenWriting_ThenVerb403BeforeGuard()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r16-r4-go3n");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var ned = await R4P.PersonAsync(fx, w.X, "Ned", [w.Plant1], "assets.view", "inventory.view");
        var before = await RefusalRowsAsync(fx, w.Org);
        var flag = await R15d.ActAsync(w.Org, ActorKind.User, ned.Id, Import, "CalibrationService", "SetInstrumentAsync", new { measuringInstrument = false }, [tq5.Id]);
        Assert.True(flag is ForbiddenException && !IsPersonOnly(flag) && flag.Message.Contains(EditText, StringComparison.Ordinal),
            $"the verb refusal comes before the person-only guard: {R12Rec.Show(flag)}");
        var rec = await R15d.ActAsync(w.Org, ActorKind.User, ned.Id, Import, "CalibrationService", "RecordAsync", F6.PassBody(tq5.Id, w.PriyaId, ref01.Id));
        Assert.True(rec is ForbiddenException && !IsPersonOnly(rec), $"the create refusal comes before the person-only guard: {R12Rec.Show(rec)}");
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
        Assert.Equal(0L, await F6.RecordsAsync(fx, w.Org, tq5.Id));
    }

    [Fact] // FX16-17-AC4 (isolation, pin): Bravo's API key (inventory and asset scopes) posts the three writes with Alpha's TQ-5 and draft ids: each the same 404 body as a random id; nothing written and no refusal row in either organization; control: Alpha's key gets the person-only 403
    public async Task FX16_17_AC4_GivenBravoApiKey_WhenWritingAlphaInstrument_Then404NothingWritten()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r16-r4-go4");
        var tq5 = await FoodInstrumentAsync(fx, w, "TQ-5");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(tq5.Id, w.PriyaId, ref01.Id), "Priya's draft on TQ-5");
        var b = await E.BravoAsync(fx, "r16-r4-go4");
        var key = await R4P.MachineKeyAsync(b.X, "inventory.view", "inventory.create", "inventory.edit", "assets.view", "assets.edit");
        Assert.True(key is not null, "Bravo's key");
        var alphaBefore = await RefusalRowsAsync(fx, w.Org);
        var bravoBefore = await RefusalRowsAsync(fx, b.Org);
        var random = Guid.CreateVersion7();

        await E.SameNotFoundAsync(() => MachinePutAsync(fx, key!, $"{V1}/assets/{random}/measuring-instrument", new { measuringInstrument = false }),
            () => MachinePutAsync(fx, key!, $"{V1}/assets/{tq5.Id}/measuring-instrument", new { measuringInstrument = false }), "Bravo's key clears Alpha's flag");
        await E.SameNotFoundAsync(() => MachinePostAsync(fx, key!, Calibration, F6.PassBody(random, null, ref01.Id)),
            () => MachinePostAsync(fx, key!, Calibration, F6.PassBody(tq5.Id, null, ref01.Id)), "Bravo's key records on Alpha's instrument");
        await E.SameNotFoundAsync(() => MachinePutAsync(fx, key!, $"{Calibration}/{random}", F6.PassBody(tq5.Id, null, ref01.Id)),
            () => MachinePutAsync(fx, key!, $"{Calibration}/{draft}", F6.PassBody(tq5.Id, null, ref01.Id)), "Bravo's key edits Alpha's draft");
        Assert.Equal(alphaBefore, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal(bravoBefore, await RefusalRowsAsync(fx, b.Org));
        Assert.Equal(1L, await F6.RecordsAsync(fx, w.Org, tq5.Id));
        Assert.Equal("true", await FlagAsync(w.Org, tq5.Id));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.calibration_record"));
    }
}
