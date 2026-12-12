using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, FND-R7-6 (CO-R7-18 follow-on): CloseoutService.VerifiedAuditAsync wrote its payload keys as verifier_user_id and
/// verifier_signature_id; AuditWriter.IsSecretName redacts any name with a "verifier" segment, so workorders.closeout.verified
/// (and verified_remote) and workorders.workorder.verified stored "[redacted]" for WHO verified and WHICH signature. The fix renames
/// the keys to verified_by_user_id and verified_by_signature_id. Each test verifies through the API (Run 3 helpers, R6aQa) and reads
/// the audit rows of that order and round.
/// </summary>
public sealed class R2bVerifierAuditTests(TestDatabase fx)
{
    private const string Redacted = "[redacted]";

    private async Task<JsonObject> NewValueAsync(Guid org, string action, Guid entity)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c,
            "SELECT new_value::text FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq DESC LIMIT 1", ("a", action), ("e", entity)));
        Assert.True(text is not null, $"{action} is audited on {entity}");
        return (JsonNode.Parse(text!) as JsonObject)!;
    }

    private static IEnumerable<string> Leaves(JsonNode? node, string path = "")
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    foreach (var l in Leaves(v, $"{path}.{k}")) yield return l;
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    foreach (var l in Leaves(a[i], $"{path}[{i}]")) yield return l;
                }

                break;
            case JsonValue v when v.TryGetValue<string>(out var s) && s == Redacted:
                yield return path;
                break;
        }
    }

    /// <summary>The verifier's user id and a uuid signature id (equal to the round's verifier signature) are in the payload; nothing is redacted.</summary>
    private static void AssertVerifierPayload(JsonObject payload, string action, Guid verifier, string? roundSignature)
    {
        var redacted = Leaves(payload).ToList();
        Assert.True(redacted.Count == 0, $"{action} stores \"{Redacted}\" at {string.Join(", ", redacted)}: {payload.ToJsonString()}");
        Assert.Equal(verifier.ToString(), (string?)payload["verified_by_user_id"]);
        var sig = (string?)payload["verified_by_signature_id"];
        Assert.True(Guid.TryParse(sig, out var sigId) && sigId != Guid.Empty, $"{action} verified_by_signature_id is a uuid (was '{sig ?? "<absent>"}')");
        Assert.Equal(roundSignature, sig);
    }

    [Fact] // FND-R7-6 (red): a safety order completed by A and verified on site by supervisor B: workorders.closeout.verified (on the round) and workorders.workorder.verified (on the order) carry verified_by_user_id = B and verified_by_signature_id = the round's verifier signature; no member is "[redacted]" (RED today: verifier_user_id and verifier_signature_id are redacted, the new keys absent)
    public async Task FND_R7_6_GivenSeparateVerifier_WhenVerified_ThenAuditNamesVerifierAndSignature()
    {
        var x = await WoQa.SetupAsync(fx, "r7-2b-verifier-audit");
        var a = await SignerAsync(fx, x, "TEC", "tavi", x.O.Org.SiteId);
        var b = await SignerAsync(fx, x, "SUP", "suvi", x.O.Org.SiteId);
        var wo = await SafetyCompletedAsync(fx, x, a);

        await VerifyOkAsync(b.Client, wo);

        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("verified", (string?)round["state"]);
        var roundId = Guid.Parse((string)round["id"]!);
        var roundSig = (string?)round["verifier_signature_id"];
        Assert.False(string.IsNullOrEmpty(roundSig), "the round holds the verifier signature");

        AssertVerifierPayload(await NewValueAsync(x.Org, CloseoutVerified, roundId), CloseoutVerified, b.Id, roundSig);
        AssertVerifierPayload(await NewValueAsync(x.Org, WoVerified, wo), WoVerified, b.Id, roundSig);
    }

    [Fact] // FND-R7-6 (red): remote verification by the on-call supervisor (no other eligible verifier): workorders.closeout.verified_remote and workorders.workorder.verified carry verified_by_user_id = the on-call supervisor and the signature id; no member is "[redacted]"
    public async Task FND_R7_6_GivenRemoteVerifier_WhenVerifiedRemotely_ThenAuditNamesVerifierAndSignature()
    {
        var x = await WoQa.SetupAsync(fx, "r7-2b-verifier-remote");
        var tec = await SignerAsync(fx, x, "TEC", "rnite", x.O.Org.SiteId);
        var onCall = await SignerAsync(fx, x, "SUP", "roncall");
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(await fx.Admin2Async(x.O), wo, 0.5m); // the second administrator helped: in the doer set
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        await WoQa.OkAsync(await VerifyRemoteAsync(onCall.Client, wo, "phone"), "remote verification");

        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("remote_verified", (string?)round["state"]);
        var roundId = Guid.Parse((string)round["id"]!);
        var roundSig = (string?)round["verifier_signature_id"];
        Assert.False(string.IsNullOrEmpty(roundSig), "the round holds the verifier signature");

        AssertVerifierPayload(await NewValueAsync(x.Org, CloseoutVerifiedRemote, roundId), CloseoutVerifiedRemote, onCall.Id, roundSig);
        AssertVerifierPayload(await NewValueAsync(x.Org, WoVerified, wo), WoVerified, onCall.Id, roundSig);
    }
}
