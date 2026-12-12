using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R6;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6 (builder H29): the Orchestrator's final R5 delta review finding 5 (FXR5-1, F1446): a release window check (sign precondition
/// calc_clear_window) without its open_chain rule is refused when the pack file is LOADED, naming the path, besides the fail-closed 422 at sign
/// time (RefrigerantReviewFixR5Tests.FIX_FXR5_1). Negative control: the same copy with open_chain kept loads.
/// </summary>
public sealed class RefrigerantR6FixTests(TestDatabase fx)
{
    /// <summary>The copy (Q2) keeps no record types or layouts (platform-unique codes), so the change adds the shipped release type and layout under a
    /// fresh code of the copy, with or without open_chain in its calc_clear_window precondition.</summary>
    private static Action<System.Text.Json.Nodes.JsonObject> WithRelease(string code, bool openChain) => root =>
    {
        var shipped = HvacRoot();
        var type = (Content(shipped)["record_types"] as JsonArray ?? []).OfType<JsonObject>().First(t => (string?)t["code"] == "inspection_schedule_release").DeepClone().AsObject();
        var layout = (Content(shipped)["record_layouts"] as JsonArray ?? []).OfType<JsonObject>().First(l => (string?)l["record_type_code"] == "inspection_schedule_release").DeepClone().AsObject();
        var rt = code + "_release";
        type["code"] = rt;
        type["pack_code"] = code;
        layout["record_type_code"] = rt;
        if (!openChain)
            foreach (var p in (layout["sign_preconditions"] as JsonArray ?? []).OfType<JsonObject>())
                if ((string?)p["kind"] == "calc_clear_window") p.Remove("open_chain");
        Content(root)["record_types"] = new JsonArray(type);
        Content(root)["record_layouts"] = new JsonArray(layout);
    };

    [Fact] // R5 delta finding 5: a calc_clear_window item without open_chain is refused at load (the path names open_chain); NC: with open_chain the copy is not refused for it
    public async Task FIX_R6_5_GivenCalcClearWindowWithoutOpenChain_WhenLoaded_ThenRefusedNamingThePath()
    {
        _ = fx;
        var code = NewCode();
        var bad = await CopyAsync(code, ContentVersionR6, change: WithRelease(code, openChain: false));
        Assert.True(bad.Outcome != PackFileOutcome.Loaded, $"a release window check without open_chain is refused at load: {R12Pack.Show(bad)}");
        Assert.Contains("sign_preconditions[0].open_chain", R12Pack.Show(bad), StringComparison.Ordinal);
        // NC: the same copy WITH open_chain is not refused for it (whatever else the copy meets, open_chain is never named)
        var code2 = NewCode();
        var good = await CopyAsync(code2, ContentVersionR6, change: WithRelease(code2, openChain: true));
        Assert.DoesNotContain("open_chain", R12Pack.Show(good), StringComparison.Ordinal);
    }
}
