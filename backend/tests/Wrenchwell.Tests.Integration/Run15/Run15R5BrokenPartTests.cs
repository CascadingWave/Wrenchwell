using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15e;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R5, FDA-11 (foreign-material accounting: the broken or missing part record food_broken_part, regulated, person only, a notice to the food
/// safety role, a confirm-only corrective action draft OFFER and no draft), red first. Contract: R15e E1, E4, E7. The step half (the accounted-for
/// step) is in Run15R5ChecklistTests. Synthetic data only; fixed dates.
/// </summary>
public sealed class Run15R5BrokenPartTests(TestDatabase fx)
{
    private const string Bolt = "Impeller bolt M8";

    private static JsonObject? Offer(JsonObject answer) =>
        (answer["offers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => R9Calc.S(o, "kind") == "corrective_action_draft");

    [Fact] // FDA-11-AC1: Dana records "Impeller bolt M8" missing on FP-12 with WO-512: one record with the part, the asset, the occurred-at, the user and a link to the order; food.brokenpart.recorded; ONE notice to Amara; the answer offers a corrective action draft with requires_confirm true; no corrective action record exists
    public async Task FDA11_AC1_GivenFlaggedAssetWithOpenOrder_WhenBrokenPartRecorded_ThenStoredLinkedNoticedOfferedNoDraft()
    {
        var w = await WorldAsync(fx, "11a1");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var wo512 = await OpenOrderAsync(fx, w, fp12);
        Now = At(6, 15, 10);
        var answer = await R9Calc.OkAsync(await BrokenAsync(w.Dana, BrokenBody(w.Plant1, fp12.Id, Bolt, "missing", wo512, "dana-0615-a")), "record the missing bolt");
        var id = R9Calc.Id(answer);
        Assert.Equal(1L, await BrokenRecordsAsync(fx, w));
        var record = await R2Pack.GetAsync(w.Dana, id);
        Assert.Equal(Bolt, R2Pack.Field(record, "part"));
        Assert.Equal("missing", R2Pack.Field(record, "kind"));
        Assert.Equal(fp12.Id, R9Calc.G(record, "assetId"));
        var row = (await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT created_by::text || '|' || (occurred_at IS NOT NULL)::text || '|' || coalesce(source_ref, '') FROM app.pack_record WHERE id = @i", ("i", id)))).Single();
        Assert.Equal($"{w.DanaId}|true|dana-0615-a", row, ignoreCase: true);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind LIKE '%work_order%' AND ended_at IS NULL", ("r", id)));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, BrokenRecorded));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, BrokenNotice, amara.Id));
        var offer = Offer(answer);
        Assert.True(offer is not null, "the answer offers a corrective action draft: " + answer.ToJsonString());
        Assert.True((bool?)offer!["requires_confirm"] == true || (bool?)offer["requiresConfirm"] == true, "the offer needs a person's confirmation");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code LIKE '%corrective_action%'"));
    }

    [Fact] // FDA-11-AC2 (negative, HTTP): a service account key holding pack_records.create is 403 person-only with ONE food.brokenpart.refused row naming the actor kind; Dana's call for an asset with no Food flag is 422; nothing stored, nothing noticed
    public async Task FDA11_AC2_GivenApiKeyOrUnflaggedAsset_WhenRecording_ThenRefusedNothingStored()
    {
        var w = await WorldAsync(fx, "11a2");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var plain = await AssetAsync(fx, w, "Forklift", "FL-2");
        var key = await R4P.MachineKeyAsync(w.X, "pack_records.view", "pack_records.create");
        Assert.True(key is not null, "pack_records.create is a machine scope");
        using var http = R4P.Machine(fx, key!);
        await PersonOnlyAsync(await http.PostAsJsonAsync(BrokenParts, BrokenBody(w.Plant1, fp12.Id, key: "feed-1")), "API key records a broken part");
        var refusal = Assert.Single(await AuditRowsAsync(fx, w.Org, BrokenRefused));
        Assert.StartsWith("service_account|", refusal, StringComparison.Ordinal);
        await R9Calc.RefusedAsync(await BrokenAsync(w.Dana, BrokenBody(w.Plant1, plain.Id, key: "dana-plain")), 422, null, null, "an asset with no Food flag");
        Assert.Equal(0L, await BrokenRecordsAsync(fx, w));
        Assert.Equal(0L, await NoticesAsync(fx, w.Org, BrokenNotice, amara.Id));
    }

    [Theory] // FDA-11-AC2 (negative): every non-person actor (rule, import, sync, AI, job ...) is refused by RegulatedActorGuard with one food.brokenpart.refused row in its own transaction; nothing stored
    [MemberData(nameof(R4PackFlagTests.NonPersonKinds), MemberType = typeof(R4PackFlagTests))]
    public async Task FDA11_AC2_GivenNonPersonActor_WhenRecording_ThenRefusedWithOneRow(ActorKind kind)
    {
        var w = await WorldAsync(fx, "11n" + (int)kind);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var ex = await R3Sig.InvokeAsActorAsync(w.Org, kind, Guid.CreateVersion7(), "qa_" + kind.ToString().ToLowerInvariant(), "FoodBrokenPartService", "RecordAsync", null,
            BrokenBody(w.Plant1, fp12.Id, key: "machine-" + (int)kind));
        Assert.True(ex is CodedException { Status: 403 }, $"{kind}: refused 403: {ex?.GetType().Name} {ex?.Message}");
        Assert.Single(await AuditRowsAsync(fx, w.Org, BrokenRefused));
        Assert.Equal(0L, await BrokenRecordsAsync(fx, w));
    }

    [Fact] // FDA-11-AC3 (replay and isolation): five sends with one clientRecordKey (two at the same instant) give one record and one notice; Nadia and Ravi reading or posting against FP-12 get the unknown-id 404 body; no notice reaches Bravo; control: Dana reads 200
    public async Task FDA11_AC3_GivenOneClientKey_WhenSentFiveTimes_ThenOneRecordOneNoticeAndIsolated()
    {
        var w = await WorldAsync(fx, "11a3");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var body = BrokenBody(w.Plant1, fp12.Id, Bolt, "broken", key: "dana-0615-a");
        var raced = await Task.WhenAll(BrokenAsync(w.Dana, body), BrokenAsync(w.Dana.Clone(Host(fx)), body));
        Assert.All(raced, r => Assert.True(Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced send answers the record or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(Is2xx(await BrokenAsync(w.Dana, body)), "a replay answers the created record");
        Assert.Equal(1L, await BrokenRecordsAsync(fx, w));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, BrokenNotice, amara.Id));
        var id = R9Calc.Id(await R9Calc.OkAsync(await BrokenAsync(w.Dana, body), "the replay answers the record"));

        var b = await BravoAsync(fx, "11a3");
        await SameNotFoundAsync(() => b.Priya.GetAsync($"{BrokenParts}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{BrokenParts}/{id}"), "Nadia reads the Alpha record");
        await SameNotFoundAsync(() => BrokenAsync(b.Priya, BrokenBody(w.Plant1, Guid.CreateVersion7(), key: "nadia-1")), () => BrokenAsync(b.Priya, BrokenBody(w.Plant1, fp12.Id, key: "nadia-2")), "Nadia posts on FP-12");
        await SameNotFoundAsync(() => w.Ravi.GetAsync($"{BrokenParts}/{Guid.CreateVersion7()}"), () => w.Ravi.GetAsync($"{BrokenParts}/{id}"), "Ravi reads the Plant 1 record");
        await SameNotFoundAsync(() => BrokenAsync(w.Ravi, BrokenBody(w.Plant1, Guid.CreateVersion7(), key: "ravi-1")), () => BrokenAsync(w.Ravi, BrokenBody(w.Plant1, fp12.Id, key: "ravi-2")), "Ravi posts on FP-12");
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, b.Org, BrokenNotice));
        Assert.Equal(1L, await BrokenRecordsAsync(fx, w));
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{BrokenParts}/{id}"), "control: Dana reads the record");
        var list = (await R9Calc.OkAsync(await w.Dana.GetAsync(BrokenParts), "control: Dana lists")).ToJsonString();
        Assert.Contains(id.ToString(), list, StringComparison.OrdinalIgnoreCase);
    }
}
