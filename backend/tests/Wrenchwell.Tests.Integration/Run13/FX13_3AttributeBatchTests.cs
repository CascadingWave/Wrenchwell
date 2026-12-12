using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// FX13-3 (complete security read, red first; STAGED, not in the repo): POST /assets/{id}/attributes/batch (VehicleAttributeBatch.cs) against the
/// single-value route POST /assets/{id}/attributes/{code} (AttributeValueService.SetAsync). Verdict file docs/security/FX13-3_security_read.md,
/// defects FX13-3-A1 and FX13-3-A2. Synthetic data only.
/// A1 (red): the batch refuses a non-person only for the fields the asset class's pack_config protects (VehicleAttributeBatch.cs:26-27); it never
///     reads the definition's own Protected flag, which the single route checks for every class (AttributeValues.cs:80). An API key with
///     assets.edit writes fleet_ownership / fleet_owner_name (protected: true in fleet.pack.json) on an asset of a class with no pack_config.
/// A2 (red): the batch takes any effectiveFrom for a "changed" value (VehicleAttributeBatch.cs:32), so a back-dated change between existing rows
///     rewrites the value in force on past dates with no reason; the single route refuses it with 422 on effectiveFrom (R-FIX2 R2-5,
///     AttributeValues.cs:103-126).
/// NC1 / NC2 controls: the single route refuses the same key (so the attribute is protected and the key is a non-person); a batch change dated
///     today (no later row) is still accepted.
/// </summary>
public sealed class FX13_3AttributeBatchTests(TestDatabase fx)
{
    /// <summary>A plain asset (class without pack_config) at Depot North of a fleet world.</summary>
    private async Task<(W W, Guid Plain)> PlainAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(2, 20, 9));
        var cls = await fx.ClassAsync(w.Org, "Compressor " + Hex(4));
        var plain = await fx.AssetAsync(w.Org, cls, await YardAsync(fx, w), "CMP-" + Hex(4).ToUpperInvariant());
        Now = At(3, 1, 9);
        return (w, plain);
    }

    [Fact] // FX13-3-A1 (red): an API key with assets.edit posts fleet_ownership on a non-pack-class asset through the batch: 403 attribute_protected_actor (or the person-only code) and nothing written (today 200 and a row with actor kind system)
    public async Task FX13_3_A1_GivenKeyOnPlainClassAsset_WhenBatchWritesProtectedAttribute_Then403AndNothingWritten()
    {
        var (w, plain) = await PlainAsync("fx3a1");
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var before = await AttrCountAsync(fx, w.Org, plain);
        var res = await KeySendAsync(key, HttpMethod.Post, BatchPath(plain), BatchBody(D(3, 1), "changed", null, (Ownership, "leased"), (OwnerName, "Shadow Lease Co")));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"a non-person writing a protected attribute through the batch is refused like the single route (403): {(int)res.StatusCode} {text}");
        Assert.Equal(before, await AttrCountAsync(fx, w.Org, plain));
    }

    [Fact] // FX13-3-A1 NC1 (control): the single route refuses the same key on the same asset and attribute (403 attribute_protected_actor): the attribute is protected and the key is a non-person
    public async Task FX13_3_A1_NC1_GivenSameKey_WhenSingleRouteWritesProtectedAttribute_Then403()
    {
        var (w, plain) = await PlainAsync("fx3a1n");
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var res = await KeySendAsync(key, HttpMethod.Post, $"{F13.Assets}/{plain}/attributes/{Ownership}",
            new Dictionary<string, object?> { ["value"] = "leased", ["effectiveFrom"] = D(3, 1), ["editKind"] = "changed" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(0L, await AttrCountAsync(fx, w.Org, plain));
    }

    [Fact] // FX13-3-A2 (red): owner Delta Lease Co from 1 March; on 1 May Hannah posts a batch "changed" owner "Shadow Lease Co" dated 15 March with no reason: 422 on effectiveFrom and the value as of 20 March is still Delta Lease Co (today 200 and the history is rewritten)
    public async Task FX13_3_A2_GivenLaterRowExists_WhenBatchChangedValueBackdated_Then422AndHistoryKept()
    {
        var w = await WorldAsync(fx, "fx3a2", At(2, 20, 9));
        var hannah = await HannahAsync(fx, w);
        var t102 = await VehicleAsync(fx, w, "T-102");
        Now = At(3, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(3, 1), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"))), "leased from 1 March");
        // Run 13 R5 set-up fix (H20, disclosed; Developer ruling A2 "when a later row exists", the single route's rule AttributeValues.cs): the
        // owner changes again from 1 April, so the 15 March change lands BEFORE a recorded later row (without it the single route accepts it too)
        Now = At(4, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(4, 1), "changed", null, (OwnerName, "Echo Lease Co"))), "Echo Lease Co from 1 April");
        Now = At(5, 1, 9);
        var rowsBefore = await AttrRowsAsync(fx, w.Org, t102, OwnerName);

        var res = await BatchAsync(hannah.Client, t102, BatchBody(D(3, 15), "changed", null, (OwnerName, "Shadow Lease Co")));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity || res.StatusCode == HttpStatusCode.BadRequest,
            $"a back-dated changed value with a later row is refused (use a correction with a reason), as on the single route: {(int)res.StatusCode} {text}");
        Assert.Contains("effectiveFrom", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rowsBefore, await AttrRowsAsync(fx, w.Org, t102, OwnerName));
        Assert.Equal("Delta Lease Co", await AttrValueAsync(hannah.Client, t102, OwnerName, D(3, 20)));
    }

    [Fact] // FX13-3-A2 NC2 (control): a batch "changed" owner dated today with no later row is still accepted (the fix refuses back-dating only)
    public async Task FX13_3_A2_NC2_GivenNoLaterRow_WhenBatchChangedValueToday_ThenAccepted()
    {
        var w = await WorldAsync(fx, "fx3a2n", At(2, 20, 9));
        var hannah = await HannahAsync(fx, w);
        var t102 = await VehicleAsync(fx, w, "T-102");
        Now = At(3, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(3, 1), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"))), "leased today");
        Assert.Equal("Delta Lease Co", await AttrValueAsync(hannah.Client, t102, OwnerName, D(3, 1)));
    }
}
