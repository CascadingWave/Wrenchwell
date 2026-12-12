using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-38 (F1725 second half; CR2-5: malformed pack content reads as not set, never an exception; grounding correction SA-R16-24:
/// the sites are CalibrationProfileReads.cs:122 (the flag code), EquipmentR12.cs:536 (the class item's return_confirmation_template), :539 (the
/// flag fallback's return_confirmation_template), :541 (the checklist template item's name), CloseoutService.cs:130 and :164 (release_verification
/// indexed as an object, then self_certify_notice / setting_key); PackSourceReports.TextsOf is proven in the unit test Run16R5JsonTextTests. The
/// exception today is InvalidOperationException (JsonNode's string conversion of a non-string node), surfacing as a 500.
/// World: a food-shaped COPY (R15e.CopyWorldAsync: Alpha at 2027-03-02 09:00, the copy on at Plant 1, a private pack code), FILL-04 flagged with the
/// copy's food-contact flag. The malformed value is written into the copy's installed content after set-up (R5Cal.SetItemAsync; never the shipped
/// pack). Red first: every malformed case answers 500 today; the controls (valid copy) are pins proving the copy world exercises the same paths.
/// </summary>
public sealed class Run16RoundR5JsonCastTests(TestDatabase fx)
{
    private const string Flags = "flag_definitions";
    private const string Fallback = "class_config_fallback";

    private static void NotFailed(HttpResponseMessage r, string body, string what) =>
        Assert.True(r.StatusCode != HttpStatusCode.InternalServerError && !body.Contains("InvalidOperationException", StringComparison.Ordinal)
            && !body.Contains("InvalidCastException", StringComparison.Ordinal), $"{what}: malformed content never throws: {(int)r.StatusCode} {body}");

    /// <summary>FILL-04 (copy flag) out of service on its open order, release steps pending; (world, asset, order).</summary>
    private async Task<(E.W W, R6Q.AssetRef Fill, Guid Wo)> HeldAsync(string key)
    {
        var w = await E.CopyWorldAsync(fx, key);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(w.Dana, wo, fill.Id, await fx.ListValueAsync(w.Org, "Out-of-service reason", "breakdown")), "FILL-04 out of service on the order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.Org, fill.Id));
        return (w, fill, wo);
    }

    /// <summary>FILL-04 (copy flag) on an open order with the lubricant and release steps answered, ready to complete; (world, order).</summary>
    private async Task<(E.W W, Guid Wo)> ReadyAsync(string key)
    {
        var w = await E.CopyWorldAsync(fx, key);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await AnswerLubeAsync(w, wo);
        await PassReleaseAsync(w, wo);
        return (w, wo);
    }

    // ============================================================================ the asset return gate (EquipmentR12, CalibrationProfileReads)

    [Fact] // FX16-38-AC2 (control, pin): on the valid copy the return with the release steps pending is 409 return_confirmation_incomplete, then with them passed it returns (the copy world reaches the fallback)
    public async Task FX16_38_AC2_GivenValidCopy_WhenReturned_ThenFallbackApplies()
    {
        var (w, fill, wo) = await HeldAsync("r16-r5-jc0");
        await R9Calc.RefusedAsync(await WorkOrderReturnAsync(w.Dana, wo, fill.Id), 409, ConfirmationIncomplete, null, "return with the release steps pending (valid copy)");
        await PassReleaseAsync(w, wo);
        await R9Calc.OkAsync(await WorkOrderReturnAsync(w.Dana, wo, fill.Id), "return with the release steps passed");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id));
    }

    [Fact] // FX16-38-AC1 (EquipmentR12.cs:539, red first: 500): the flag fallback's return_confirmation_template is an object: no exception, the fallback is skipped (no block) and the asset returns as with no fallback
    public async Task FX16_38_AC1_GivenConfirmationTemplateObject_WhenReturned_ThenSkippedAndReturns()
    {
        var (w, fill, wo) = await HeldAsync("r16-r5-jc1");
        await R5Cal.SetItemAsync(fx, w.PackId, Flags, E.C(w, E.FlagContact), [Fallback, "return_confirmation_template"], """{"code":"x"}""");
        var res = await WorkOrderReturnAsync(w.Dana, wo, fill.Id);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "return with an object as the confirmation template");
        await R9Calc.OkAsync(res, "the asset returns as with no fallback");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id));
    }

    [Fact] // FX16-38-AC1 (CalibrationProfileReads.cs:122, red first: 500): a sibling flag definition whose code is the number 7 is read first: no exception; the asset's own flag fallback still applies (409 confirmation incomplete, then returns)
    public async Task FX16_38_AC1_GivenNumericFlagCodeSibling_WhenReturned_ThenSiblingIgnored()
    {
        var (w, fill, wo) = await HeldAsync("r16-r5-jc2");
        await R5Cal.PrependAsync(fx, w.PackId, Flags, """{"code":7,"label":"Malformed (QA)","class_config_fallback":{"return_confirmation_template":"x"}}""");
        var res = await WorkOrderReturnAsync(w.Dana, wo, fill.Id);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "return with a numeric flag code in the content");
        await R9Calc.RefusedAsync(res, 409, ConfirmationIncomplete, null, "the real flag's fallback still asks for the release steps");
        await PassReleaseAsync(w, wo);
        await R9Calc.OkAsync(await WorkOrderReturnAsync(w.Dana, wo, fill.Id), "return with the release steps passed");
    }

    [Fact] // FX16-38-AC1 (EquipmentR12.cs:541, red first: 500): the checklist template item the fallback names has a number as its name: no exception, no confirmation list (returns)
    public async Task FX16_38_AC1_GivenNumericTemplateName_WhenReturned_ThenNoConfirmations()
    {
        var (w, fill, wo) = await HeldAsync("r16-r5-jc3");
        await R5Cal.SetItemAsync(fx, w.PackId, "checklist_templates", E.C(w, ReleaseTemplate), ["name"], "5");
        var res = await WorkOrderReturnAsync(w.Dana, wo, fill.Id);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "return with a numeric template name");
        await R9Calc.OkAsync(res, "the asset returns (the template cannot be named)");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id));
    }

    [Fact] // FX16-38-AC1 (EquipmentR12.cs:536, red first: 500): the asset's pack class item names return_confirmation_template as the number 7: no exception; the class names none, so the return proceeds (no flag on this asset)
    public async Task FX16_38_AC1_GivenNumericClassConfirmation_WhenReturned_ThenNoException()
    {
        var w = await E.CopyWorldAsync(fx, "r16-r5-jc4");
        var cls = await H.InstrumentClassAsync(fx, w);
        var probe = await E.AssetAsync(fx, w, "Probe stand", "PRB-04", null, cls); // the class only (not flagged a measuring instrument)
        var wo = await E.OpenOrderAsync(fx, w, probe);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(w.Dana, wo, probe.Id, await fx.ListValueAsync(w.Org, "Out-of-service reason", "breakdown")), "PRB-04 out of service");
        await R5Cal.SetItemAsync(fx, w.PackId, "asset_classes", E.C(w, H.InstrumentClassItem), ["return_confirmation_template"], "7");
        var res = await WorkOrderReturnAsync(w.Dana, wo, probe.Id);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "return of an asset whose class names a numeric confirmation template");
        await R9Calc.OkAsync(res, "the asset returns as with no confirmation template");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, probe.Id));
    }

    // ============================================================================ closeout (CloseoutService)

    [Fact] // FX16-38-AC2 (control, pin): on the valid copy Dana completes the order (setting default off): 200, not separate_verifier
    public async Task FX16_38_AC2_GivenValidCopy_WhenCompleted_ThenNoSecondPerson()
    {
        var (w, wo) = await ReadyAsync("r16-r5-jc5");
        await R9Calc.OkAsync(await E.CompleteAsync(w.Dana, wo), "Dana completes (valid copy)");
        Assert.NotEqual("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo))["verification_mode"]);
    }

    [Fact] // FX16-38-AC1 (CloseoutService.cs:164 non-object indexing, red first: 500): release_verification is the string "on": no exception, the fallback is skipped, the order completes with no second person
    public async Task FX16_38_AC1_GivenReleaseVerificationString_WhenCompleted_ThenSkipped()
    {
        var (w, wo) = await ReadyAsync("r16-r5-jc6");
        await R5Cal.SetItemAsync(fx, w.PackId, Flags, E.C(w, E.FlagContact), [Fallback, "release_verification"], "\"on\"");
        var res = await E.CompleteAsync(w.Dana, wo);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "completion with release_verification as a string");
        await R9Calc.OkAsync(res, "Dana completes");
        Assert.NotEqual("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo))["verification_mode"]);
        Assert.Equal(0L, await E.AuditAsync(fx, w.Org, Wrenchwell.Modules.Work.Contracts.WorkR15Events.ReleaseSelfCertifiedNoticed));
    }

    [Fact] // FX16-38-AC1 (CloseoutService.cs:164, red first: 500): setting_key is the number 5: no exception, no setting read, no second person
    public async Task FX16_38_AC1_GivenNumericSettingKey_WhenCompleted_ThenSkipped()
    {
        var (w, wo) = await ReadyAsync("r16-r5-jc7");
        await R5Cal.SetItemAsync(fx, w.PackId, Flags, E.C(w, E.FlagContact), [Fallback, "release_verification", "setting_key"], "5");
        var res = await E.CompleteAsync(w.Dana, wo);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "completion with a numeric setting key");
        await R9Calc.OkAsync(res, "Dana completes");
        Assert.NotEqual("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo))["verification_mode"]);
    }

    [Fact] // FX16-38-AC1 (CloseoutService.cs:130, red first: 500): the self-certify notice type is the number 5: no exception, no notice sent and no release_self_certified_noticed row; the order completes
    public async Task FX16_38_AC1_GivenNumericSelfCertifyNotice_WhenCompleted_ThenNoNotice()
    {
        var (w, wo) = await ReadyAsync("r16-r5-jc8");
        await R5Cal.SetItemAsync(fx, w.PackId, Flags, E.C(w, E.FlagContact), [Fallback, "release_verification", "self_certify_notice"], "5");
        Assert.Contains("\"self_certify_notice\": 5", await R5Cal.ItemJsonAsync(fx, w.Org, w.PackId, Flags, E.C(w, E.FlagContact)), StringComparison.Ordinal); // set-up control
        var res = await E.CompleteAsync(w.Dana, wo);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "completion with a numeric notice type");
        await R9Calc.OkAsync(res, "Dana completes");
        Assert.Equal(0L, await E.AuditAsync(fx, w.Org, Wrenchwell.Modules.Work.Contracts.WorkR15Events.ReleaseSelfCertifiedNoticed));
    }
}
