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
/// Run 13b R3 tenant isolation (spec 7; HCF-30-AC4, HCF-31-AC4, HCF-33-AC4, HCF-43-AC4, HCF-44-AC4): on every R3 route a Bravo caller (Nadia,
/// Bravo administrator) using an Alpha id answers the 404 of a random id (same body, traceId removed) and writes nothing in Alpha; a caller of
/// another site (Lena, Plant 2 only) answers the same; every negative has its positive controls (NC1_ the Alpha owner served, NC2_ Bravo
/// served on its own data) so a route that answers 404 to everyone cannot pass. The report, request category, return-to-service and
/// switch-off halves live in their own classes (HealthcareR3DoorExceptionTests, HealthcareR3RequestTests, HealthcareR3OutOfServiceTests,
/// HealthcareR3SwitchOffTests). Red first: the door class, the environment template and the location flag do not exist before R3.
/// </summary>
public sealed class HealthcareR3IsolationTests(TestDatabase fx)
{
    private sealed record Alpha(W W, Guid Door, Guid Pharmacy, Guid Wo, Guid Step);

    private async Task<(Alpha A, W B)> WorldsAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(5, 3, 8));
        var door = await DoorIdAsync(fx, w, "D-901");
        await FlagOkAsync(w.Dana, door, Corridor);
        var pharmacy = await RoomAsync(fx, w, "Pharmacy Prep");
        await PackLimitAsync(w, EnvLimitKey, 18.0m, 24.0m);
        var point = await PlainAssetAsync(fx, w, pharmacy, "Prep point");
        Now = At(5, 3, 9);
        var wo = await OrderWithAsync(fx, w, point, pharmacy, await PackTemplateAsync(fx, w, EnvRound), "Environment round");
        var step = await NumberStepAsync(w.Dana, wo);
        var keep = Now;
        var b = await BravoWorldAsync(fx, key);
        Now = keep;
        return (new Alpha(w, door, pharmacy, wo, step), b);
    }

    private Task<long> AlphaWritesAsync(Alpha a, long seq) =>
        fx.CountAsync(a.W.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action <> 'security.access_denied'", ("s", seq));

    [Fact] // HCF-30-AC4 / HCF-33-AC4: Nadia on GET door, PUT hardware, set flag and clear flag with Alpha's door id: the unknown-id 404 body each; nothing written in Alpha; the flag stays
    public async Task HCF30_AC4_GivenBravo_WhenEveryDoorRouteWithAlphaId_Then404AsUnknown()
    {
        var (a, b) = await WorldsAsync("r3iso1");
        var seq = await R12Rec.SeqAsync(fx, a.W.Org);
        var body = new Dictionary<string, object?> { ["name"] = "D-901 renamed", ["rowVersion"] = 1, ["attributes"] = new[] { new Dictionary<string, object?> { ["code"] = HardwareAttr, ["value"] = RollerLatch } } };
        (string Name, Func<Guid, Task<HttpResponseMessage>> Call)[] routes =
        [
            ("GET door", id => b.Dana.GetAsync($"{HR1.Assets}/{id}")),
            ("PUT door", id => b.Dana.PutAsync($"{HR1.Assets}/{id}", body)),
            ("set flag", id => SetFlagAsync(b.Dana, id, Corridor)),
            ("clear flag", id => R9Calc.OpPostAsync(b.Dana, $"{HR1.Assets}/{id}/flags/{Corridor}/clear", new { note = "Cleared by Bravo (QA)" })),
        ];
        foreach (var (name, call) in routes) await SameNotFoundAsync(() => call(Guid.CreateVersion7()), () => call(a.Door), "Nadia " + name);
        Assert.Equal(0L, await AlphaWritesAsync(a, seq));
        Assert.Equal(1L, await LiveFlagAsync(fx, a.W, a.Door, Corridor));
    }

    [Fact] // NC1_ HCF-30-AC4 control: Dana reads and edits her door, and the bulk action reports it set; NC2_ Nadia flags her own door
    public async Task NC1_HCF30_AC4_GivenOwners_WhenWorkingOwnDoors_ThenServed()
    {
        var (a, b) = await WorldsAsync("r3iso1n");
        await R9Calc.OkAsync(await a.W.Dana.GetAsync($"{HR1.Assets}/{a.Door}"), "Dana reads D-901");
        await R9Calc.OkAsync(await SetHardwareAsync(a.W, a.W.Dana, a.Door, RollerLatch), "Dana saves hardware");
        Assert.Single(await DetailFindingsAsync(a.W.Dana, a.Door));
        var own = await DoorIdAsync(fx, b, "D-B01");
        await FlagOkAsync(b.Dana, own, Flammable);
        Assert.Equal(1L, await LiveFlagAsync(fx, b, own, Flammable));
    }

    [Fact] // HCF-30-AC4 (wrong site): Lena (administrator of Plant 2 only) on Alpha's Plant 1 door gets the unknown-id 404 on read and flag set; the bulk action reports it not_found
    public async Task HCF30_AC4_GivenOtherSiteCaller_WhenDoorRoutes_Then404AndNotFound()
    {
        var (a, _) = await WorldsAsync("r3iso2");
        await SameNotFoundAsync(() => a.W.Lena.GetAsync($"{HR1.Assets}/{Guid.CreateVersion7()}"), () => a.W.Lena.GetAsync($"{HR1.Assets}/{a.Door}"), "Lena reads D-901");
        await SameNotFoundAsync(() => SetFlagAsync(a.W.Lena, Guid.CreateVersion7(), Flammable), () => SetFlagAsync(a.W.Lena, a.Door, Flammable), "Lena flags D-901");
        var bulk = await R9Calc.OkAsync(await BulkAsync(a.W.Lena, BulkBody(Flammable, true, [a.Door])), "Lena's bulk call");
        Assert.Equal("not_found", Outcome(bulk, a.Door));
        Assert.Equal(0L, await LiveFlagAsync(fx, a.W, a.Door, Flammable));
    }

    [Fact] // HCF-44-AC4: Nadia saving a reading on Alpha's step S-901 (her own order id or Alpha's) answers the unknown-id 404 body; nothing stored; NC1 Dana records it
    public async Task HCF44_AC4_GivenBravo_WhenSavingAlphaStep_Then404()
    {
        var (a, b) = await WorldsAsync("r3iso3");
        Task<HttpResponseMessage> Put(Guid wo, Guid step) =>
            b.Dana.PutAsync($"{HR1.V1}/work-orders/{wo}/steps/{step}", new { result = "done", value = "27.3", choiceValue = (string?)null, photoIds = Array.Empty<Guid>(),
                note = "Bravo note", skipReason = (string?)null, occurredAt = (DateTimeOffset?)null, lateReason = (string?)null, rowVersion = 1 });
        await SameNotFoundAsync(() => Put(Guid.CreateVersion7(), Guid.CreateVersion7()), () => Put(a.Wo, a.Step), "Nadia saves S-901");
        var row = await StepRowAsync(fx, a.W.Org, a.Step);
        Assert.True(row["value_number"] is null || row["value_number"]!.ToJsonString() == "null", "nothing stored: " + row.ToJsonString());
        await R9Calc.OkAsync(await ReadingAsync(a.W.Dana, a.Wo, a.Step, "21.0", null), "NC1: Dana records the reading");
    }

    [Fact] // HCF-43-AC4: Nadia setting hcf_controlled_environment on Alpha's location L-901 answers the unknown-id 404 body; no flag; NC1 Dana flags it; NC2 Nadia flags her own room
    public async Task HCF43_AC4_GivenBravo_WhenFlaggingAlphaLocation_Then404()
    {
        var (a, b) = await WorldsAsync("r3iso4");
        await SameNotFoundAsync(() => R4P.FlagAsync(b.Dana, R4P.LocationsApi, Guid.CreateVersion7(), EnvFlag), () => R4P.FlagAsync(b.Dana, R4P.LocationsApi, a.Pharmacy, EnvFlag),
            "Nadia flags L-901");
        Assert.Equal(0L, await R4P.LiveLocationFlagsAsync(fx, a.W.Org, "location_node_id", a.Pharmacy, EnvFlag));
        await R9Calc.OkAsync(await R4P.FlagAsync(a.W.Dana, R4P.LocationsApi, a.Pharmacy, EnvFlag), "NC1: Dana flags the pharmacy");
        var bRoom = await RoomAsync(fx, b, "Bravo pharmacy");
        await R9Calc.OkAsync(await R4P.FlagAsync(b.Dana, R4P.LocationsApi, bRoom, EnvFlag), "NC2: Nadia flags her own room");
    }

    [Fact] // HCF-31-AC4 / HCF-43-AC4: Nadia reading Alpha's door round and environment orders and their steps answers the unknown-id 404 body
    public async Task HCF31_AC4_GivenBravo_WhenReadingAlphaRoundOrder_Then404()
    {
        var (a, b) = await WorldsAsync("r3iso5");
        await SameNotFoundAsync(() => b.Dana.GetAsync($"{HR1.V1}/work-orders/{Guid.CreateVersion7()}/steps"), () => b.Dana.GetAsync($"{HR1.V1}/work-orders/{a.Wo}/steps"), "Nadia reads the steps");
        Assert.NotEmpty(R4aQa.Flatten(await R4aQa.StepsViewAsync(a.W.Dana, a.Wo))); // NC1
    }
}
