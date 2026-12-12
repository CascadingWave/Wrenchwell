using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first; RS isolation, Functional Spec Safety R5 section 8): the tenant and site isolation scenarios of the eight R5
/// entries (SAF-37-AC5, SAF-38-AC5, SAF-39-AC5, SAF-40-AC4, SAF-41-AC4, SAF-42-AC5, SAF-43-AC5, SAF-44-AC5) over the new route groups
/// (records, devices, removal by another, steps and the skipped list, participants, responsible and handover, procedure exchanges, the open
/// list) and the two sweeps. R5 adds no table (the entries ride R1's pack_record_entry and pack_record_link, whose RLS is
/// Run12SafetyR1IsolationTests), so this class is route level: Bruno, a Bravo administrator (another organization, energy control not on),
/// and x.OutOfSite (an Alpha administrator limited to Main Plant) each get 404 with the SAME body as an unknown id and nothing is written or
/// leaked; every route group carries a negative control NC1_ (the in-site reader is served) and NC2_ (the in-site writer reaches the write).
/// Contract: R12LockoutSupport.cs L1 to L7.
/// </summary>
public sealed class R5LockoutIsolationTests(TestDatabase fx)
{
    private sealed record Iso(W W, Guid Wo, Guid Rec, Guid L118, R9Calc.Ctx Bravo);

    private async Task<Iso> IsoAsync(string key, bool exceptionDefined = false)
    {
        var w = await WorldAsync(fx, key, exceptionDefined: exceptionDefined);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118");
        return new Iso(w, wo, rec, l118, await BravoAsync(fx, key));
    }

    private static IEnumerable<(ApiClient C, string Who)> Outsiders(Iso i) => [(i.Bravo.AdminA, "Bravo administrator"), (i.W.X.OutOfSite, "Alpha user at Main Plant only")];

    /// <summary>The refusal is the unknown-id 404 of that caller (same body).</summary>
    private static async Task SameAsUnknownAsync(Func<Guid, Task<HttpResponseMessage>> call, Guid real, string what)
    {
        var unknown = await NotFoundAsync(await call(Guid.CreateVersion7()), what + " (unknown id)");
        Assert.Equal(unknown, await NotFoundAsync(await call(real), what));
    }

    // ============================================================================ SAF-37-AC5 records and devices

    [Fact] // SAF-37-AC5: GET and POST devices on LR-0007 by Bruno and the Main Plant user answer the unknown-id 404; neither sees it on the open list; no entry is written
    public async Task SAF37_AC5_GivenOtherOrgOrSite_WhenReadingOrApplying_ThenNotFound()
    {
        var i = await IsoAsync("i37");
        foreach (var (c, who) in Outsiders(i))
        {
            await SameAsUnknownAsync(id => GetAsync(c, id), i.Rec, who + " reads");
            await SameAsUnknownAsync(id => ApplyAsync(c, id, DeviceBody("X-001")), i.Rec, who + " applies");
            var list = await OpenListAsync(c);
            if (list.StatusCode == HttpStatusCode.OK) Assert.DoesNotContain(i.Rec, await ItemIdsAsync(list, who + " open list"));
            else Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        }

        Assert.Single(await DevicesAsync(fx, i.W.Org, i.Rec));
    }

    [Fact] // SAF-37-AC5 NC1: Carla (Plant 1) reads the record (200) and sees it on the open list
    public async Task NC1_SAF37_GivenPlantSupervisor_WhenReading_ThenServed()
    {
        var i = await IsoAsync("i37n1");
        Assert.Contains("L-118", await ViewTextAsync(i.W.Carla.Client, i.Rec), StringComparison.Ordinal);
        Assert.Contains(i.Rec, await ItemIdsAsync(await OpenListAsync(i.W.Carla.Client, i.W.Site), "Carla's open list"));
    }

    [Fact] // SAF-37-AC5 NC2: Ana applies her next device (201)
    public async Task NC2_SAF37_GivenPlantApplier_WhenApplying_ThenCreated()
    {
        var i = await IsoAsync("i37n2");
        Now = Mar8(7, 30);
        Assert.Equal(HttpStatusCode.Created, (await ApplyAsync(i.W.Ana.Client, i.Rec, DeviceBody("L-119"))).StatusCode);
    }

    // ============================================================================ SAF-38-AC5 steps and the skipped list

    [Fact] // SAF-38-AC5: the steps route answers the unknown-id 404; the skipped list shows no Plant 1 step (a Plant 1 siteId is 404); nothing written
    public async Task SAF38_AC5_GivenOtherOrgOrSite_WhenStepsOrSkippedList_ThenNotFoundOrEmpty()
    {
        var i = await IsoAsync("i38");
        await R12Rec.CreatedAsync(await StepAsync(i.W.Ana.Client, i.Rec, "stored_energy_relieved", "skipped", reason: "Vented at source (QA isolation)"), "a skipped step");
        foreach (var (c, who) in Outsiders(i))
        {
            await SameAsUnknownAsync(id => StepAsync(c, id, "shutdown"), i.Rec, who + " records a step");
            var list = await SkippedAsync(c);
            if (list.StatusCode == HttpStatusCode.OK) Assert.DoesNotContain(i.Rec.ToString(), await BodyAsync(list), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.NotFound, (await SkippedAsync(c, i.W.Site)).StatusCode);
        }

        Assert.Single(await StepsAsync(fx, i.W.Org, i.Rec));
    }

    [Fact] // SAF-38-AC5 NC1: Carla (Plant 1) sees the skipped step (200)
    public async Task NC1_SAF38_GivenPlantSupervisor_WhenSkippedListRead_ThenListed()
    {
        var i = await IsoAsync("i38n1");
        await R12Rec.CreatedAsync(await StepAsync(i.W.Ana.Client, i.Rec, "stored_energy_relieved", "skipped", reason: "Vented at source (QA isolation)"), "a skipped step");
        Assert.Contains(i.Rec.ToString(), await BodyAsync(await SkippedAsync(i.W.Carla.Client, i.W.Site)), StringComparison.Ordinal);
    }

    [Fact] // SAF-38-AC5 NC2: Ana records a step (201)
    public async Task NC2_SAF38_GivenPlantApplier_WhenStepRecorded_ThenCreated()
    {
        var i = await IsoAsync("i38n2");
        Assert.Equal(HttpStatusCode.Created, (await StepAsync(i.W.Ana.Client, i.Rec, "shutdown")).StatusCode);
    }

    // ============================================================================ SAF-39-AC5 removal

    [Fact] // SAF-39-AC5: the remove route with Ana's device id answers the unknown-id 404 for both; the device stays applied
    public async Task SAF39_AC5_GivenOtherOrgOrSite_WhenRemoving_ThenNotFoundNoChange()
    {
        var i = await IsoAsync("i39");
        foreach (var (c, who) in Outsiders(i))
            await SameAsUnknownAsync(id => RemoveAsync(c, id, i.L118), i.Rec, who + " removes");
        Assert.Equal("applied", (await RowAsync(fx, i.W.Org, i.Rec, i.L118)).Status);
    }

    [Fact] // SAF-39-AC5 NC1: Carla reads the device list (200)
    public async Task NC1_SAF39_GivenPlantSupervisor_WhenReadingDevices_ThenServed()
    {
        var i = await IsoAsync("i39n1");
        Assert.Contains("L-118", await ViewTextAsync(i.W.Carla.Client, i.Rec), StringComparison.Ordinal);
    }

    [Fact] // SAF-39-AC5 NC2: Ana removes her own device (200)
    public async Task NC2_SAF39_GivenApplier_WhenRemoving_ThenOk()
    {
        var i = await IsoAsync("i39n2");
        Now = Mar8(11, 50);
        Assert.Equal(HttpStatusCode.OK, (await RemoveAsync(i.W.Ana.Client, i.Rec, i.L118)).StatusCode);
    }

    // ============================================================================ SAF-40-AC4 removal by another

    [Fact] // SAF-40-AC4: Bruno and Pia (pack_records.approve at Main Plant) get the unknown-id 404 on the remove-by-other route for L-118; nothing moves
    public async Task SAF40_AC4_GivenOtherOrgOrApproverElsewhere_WhenRemovingByOther_ThenNotFound()
    {
        var i = await IsoAsync("i40", exceptionDefined: true);
        var pia = await TemplatedAsync(fx, i.W.X, BaselineRoles.Technician, "Pia", SafetyCoordinator, i.W.X.Main);
        Now = Mar8(16, 40);
        foreach (var (c, who) in new[] { (i.Bravo.AdminA, "Bravo administrator"), (pia.Client, "Pia, approve at Main Plant") })
            await SameAsUnknownAsync(id => RemoveByOtherAsync(c, id, i.L118, FactsBody(Mar8(16, 20))), i.Rec, who + " removes by another");
        Assert.Equal("applied", (await RowAsync(fx, i.W.Org, i.Rec, i.L118)).Status);
        Assert.Empty(await RowsAsync(fx, i.W.Org, i.Rec, "removal_exception"));
    }

    [Fact] // SAF-40-AC4 NC1: Dev (Plant 1) reads the record (200)
    public async Task NC1_SAF40_GivenPlantCoordinator_WhenReading_ThenServed()
    {
        var i = await IsoAsync("i40n1", exceptionDefined: true);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(i.W.Dev.Client, i.Rec)).StatusCode);
    }

    [Fact] // SAF-40-AC4 NC2: Dev completes the removal by another (200)
    public async Task NC2_SAF40_GivenPlantCoordinator_WhenRemovingByOther_ThenOk()
    {
        var i = await IsoAsync("i40n2", exceptionDefined: true);
        Now = Mar8(16, 40);
        Assert.Equal(HttpStatusCode.OK, (await RemoveByOtherAsync(i.W.Dev.Client, i.Rec, i.L118, FactsBody(Mar8(16, 20)))).StatusCode);
    }

    // ============================================================================ SAF-41-AC4 participants

    [Fact] // SAF-41-AC4: GET and the participants route answer the unknown-id 404 and no participant name leaks; no participant is written
    public async Task SAF41_AC4_GivenOtherOrgOrSite_WhenReadingOrJoining_ThenNotFoundNoNames()
    {
        var i = await IsoAsync("i41");
        await R12Rec.CreatedAsync(await JoinAsync(i.W.Ana.Client, i.Rec), "Ana joins");
        foreach (var (c, who) in Outsiders(i))
        {
            await SameAsUnknownAsync(id => JoinAsync(c, id), i.Rec, who + " joins");
            var read = await GetAsync(c, i.Rec);
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
            Assert.DoesNotContain(i.W.Ana.Name, await BodyAsync(read), StringComparison.Ordinal);
        }

        Assert.Single(await RowsAsync(fx, i.W.Org, i.Rec, "participant"));
    }

    [Fact] // SAF-41-AC4 NC1: Carla reads the record with its participants (200)
    public async Task NC1_SAF41_GivenPlantSupervisor_WhenReading_ThenServed()
    {
        var i = await IsoAsync("i41n1");
        await R12Rec.CreatedAsync(await JoinAsync(i.W.Ana.Client, i.Rec), "Ana joins");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(i.W.Carla.Client, i.Rec)).StatusCode);
    }

    [Fact] // SAF-41-AC4 NC2: Cole joins as himself (201)
    public async Task NC2_SAF41_GivenPlantEmployee_WhenJoining_ThenCreated()
    {
        var i = await IsoAsync("i41n2");
        var cole = await AuthorizedAsync(fx, i.W, "Cole");
        Assert.Equal(HttpStatusCode.Created, (await JoinAsync(cole.Client, i.Rec)).StatusCode);
    }

    // ============================================================================ SAF-42-AC5 responsible, handover, shift sweep

    [Fact] // SAF-42-AC5: the responsible and handover routes answer the unknown-id 404; the Bravo shift sweep sends no notice about Alpha's record
    public async Task SAF42_AC5_GivenOtherOrgOrSite_WhenNamingOrHandingOver_ThenNotFoundAndNoCrossOrgSweep()
    {
        var i = await IsoAsync("i42");
        await CalendarAsync(i.W.X.AdminA, i.W.Site);
        foreach (var (c, who) in Outsiders(i))
        {
            await SameAsUnknownAsync(id => NameAsync(c, id, i.W.Ana.Id), i.Rec, who + " names a responsible");
            await SameAsUnknownAsync(id => HandoverAsync(c, id, "offgoing", i.W.Ben.Id), i.Rec, who + " hands over");
        }

        Assert.Empty(await RowsAsync(fx, i.W.Org, i.Rec, "responsible"));
        await ShiftSweepAsync(i.Bravo.Org, Utc(2027, 3, 8, 20, 35));
        Assert.Empty(await NoticeRowsAsync(fx, i.W.Org, NoResponsibleType));
        Assert.Empty(await NoticeRowsAsync(fx, i.Bravo.Org, NoResponsibleType));
    }

    [Fact] // SAF-42-AC5 NC1: Carla reads the record (200)
    public async Task NC1_SAF42_GivenPlantSupervisor_WhenReading_ThenServed()
    {
        var i = await IsoAsync("i42n1");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(i.W.Carla.Client, i.Rec)).StatusCode);
    }

    [Fact] // SAF-42-AC5 NC2: Ana names a responsible (201)
    public async Task NC2_SAF42_GivenPlantApplier_WhenNamingResponsible_ThenCreated()
    {
        var i = await IsoAsync("i42n2");
        Assert.Equal(HttpStatusCode.Created, (await NameAsync(i.W.Ana.Client, i.Rec, i.W.Ana.Id)).StatusCode);
    }

    // ============================================================================ SAF-43-AC5 procedure exchanges

    [Fact] // SAF-43-AC5: GET of the exchange and a POST naming WO-1060 answer the unknown-id 404 (same body as an unknown exchange or order); no exchange is written
    public async Task SAF43_AC5_GivenOtherOrgOrSite_WhenReadingOrCreatingExchange_ThenNotFound()
    {
        var i = await IsoAsync("i43");
        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await CreateExchangeAsync(i.W.Dev.Client, ExchangeBody(i.Wo)), "Dev records the exchange"));
        foreach (var (c, who) in Outsiders(i))
        {
            await SameAsUnknownAsync(id => GetExchangeAsync(c, id), ex, who + " reads the exchange");
            await SameAsUnknownAsync(id => CreateExchangeAsync(c, ExchangeBody(id)), i.Wo, who + " creates an exchange on WO-1060");
        }

        Assert.Equal(1L, await RecordCountAsync(fx, i.W.Org, ExchangeType));
        Assert.Equal(0L, await RecordCountAsync(fx, i.Bravo.Org, ExchangeType));
    }

    [Fact] // SAF-43-AC5 NC1: Dev reads the exchange (200)
    public async Task NC1_SAF43_GivenPlantCoordinator_WhenReading_ThenServed()
    {
        var i = await IsoAsync("i43n1");
        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await CreateExchangeAsync(i.W.Dev.Client, ExchangeBody(i.Wo)), "Dev records the exchange"));
        Assert.Equal(HttpStatusCode.OK, (await GetExchangeAsync(i.W.Dev.Client, ex)).StatusCode);
    }

    [Fact] // SAF-43-AC5 NC2: Dev creates an exchange on WO-1061 (201)
    public async Task NC2_SAF43_GivenPlantCoordinator_WhenCreating_ThenCreated()
    {
        var i = await IsoAsync("i43n2");
        var wo = await OrderAsync(fx, i.W, i.W.Press4, "WO-1061 Delta Electric second visit");
        Assert.Equal(HttpStatusCode.Created, (await CreateExchangeAsync(i.W.Dev.Client, ExchangeBody(wo))).StatusCode);
    }

    // ============================================================================ SAF-44-AC5 open list and the open sweep

    [Fact] // SAF-44-AC5: with WO-1042 completed, Bruno and an Alpha supervisor at Main Plant see no LR-0007 on the open list (a Plant 1 siteId is 404, the id 404); the Bravo sweep sends nothing
    public async Task SAF44_AC5_GivenOtherOrgOrSite_WhenOpenListOrSweep_ThenNothing()
    {
        var i = await IsoAsync("i44");
        await CompletedBySqlAsync(fx, i.Wo);
        var supMain = await R2Pack.BaselinePersonAsync(fx, i.W.X, BaselineRoles.Supervisor, "Paz", i.W.X.Main);
        foreach (var (c, who) in new[] { (i.Bravo.AdminA, "Bravo administrator"), (supMain.Client, "Alpha supervisor at Main Plant") })
        {
            var list = await OpenListAsync(c);
            if (list.StatusCode == HttpStatusCode.OK) Assert.DoesNotContain(i.Rec, await ItemIdsAsync(list, who + " open list"));
            Assert.Equal(HttpStatusCode.NotFound, (await OpenListAsync(c, i.W.Site)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(c, i.Rec)).StatusCode);
        }

        await OpenSweepAsync(i.Bravo.Org, Utc(2027, 3, 8, 21, 15));
        Assert.Empty(await NoticeRowsAsync(fx, i.W.Org, OpenAtCompletionType));
        Assert.Empty(await NoticeRowsAsync(fx, i.Bravo.Org, OpenAtCompletionType));
    }

    [Fact] // SAF-44-AC5 NC1: Carla (Plant 1) sees LR-0007 on the open list (200)
    public async Task NC1_SAF44_GivenPlantSupervisor_WhenOpenListRead_ThenListed()
    {
        var i = await IsoAsync("i44n1");
        await CompletedBySqlAsync(fx, i.Wo);
        Assert.Contains(i.Rec, await ItemIdsAsync(await OpenListAsync(i.W.Carla.Client, i.W.Site), "Carla's open list"));
    }

    [Fact] // SAF-44-AC5 NC2: Alpha's sweep notifies Carla (Plant 1 supervisor), not the Main Plant supervisor
    public async Task NC2_SAF44_GivenAlphaSweep_WhenRun_ThenPlantSupervisorOnly()
    {
        var i = await IsoAsync("i44n2");
        var supMain = await R2Pack.BaselinePersonAsync(fx, i.W.X, BaselineRoles.Supervisor, "Paz", i.W.X.Main);
        await CompletedBySqlAsync(fx, i.Wo);
        await OpenSweepAsync(i.W.Org, Utc(2027, 3, 8, 21, 15));
        Assert.Single(await KeysAsync(fx, i.W.Org, OpenAtCompletionType, i.W.Carla.Id));
        Assert.Empty(await KeysAsync(fx, i.W.Org, OpenAtCompletionType, supMain.Id));
    }
}
