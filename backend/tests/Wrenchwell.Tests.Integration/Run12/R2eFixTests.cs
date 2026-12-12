using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2e (QA, red first): the R2 fix slice for the runtime-validation defects (runtime_validation_r2.md).
/// D-R2-1 (blocker): the permit detail signs a slot through the one signature dialog, which reads GET /signature-policy to know what to ask. Today
///   the endpoint answers a subject only for checklist steps (any other subjectType with a subjectId is 400 "The policy of a subject is given
///   for checklist steps.") and the generic answer follows the organization's work-order Part 11 switch, while a permit slot is ALWAYS signed
///   Part 11 style (PermitSignaturePort, fork K667: the password and the second factor at each slot; 403 signature_factor_required otherwise).
///   Contract assumed (QA seam, the Developer honours it or raises it at Gate 4): GET /signature-policy?subjectType=work_order_permit
///   &amp;subjectId={permit}&amp;slotNo={n} answers 200 {level "part11", requires ["credential", "second_factor"] (never "pin"), credentialOrPin
///   false} to a person who may sign at the permit's site, whatever the organization's work-order switch; a permit of another organization or a
///   site the caller cannot see is 404 (no existence leak); a person without work_orders.sign is 403 before anything is read.
/// D-R2-2 (minor): the 422 permit_mode_selected_by_asset detail is shown to the person as is; it must be a person-facing sentence with no API
///   field name (no camelCase identifier such as templateGroup). The data members (templateGroup, flagSet) stay in the problem body.
/// Synthetic data only.
/// </summary>
public sealed class R2eFixTests(TestDatabase fx)
{
    private const string Policy = V1 + "/signature-policy";
    private static readonly Regex Camel = new(@"\b[a-z]+[A-Z][A-Za-z0-9]*\b", RegexOptions.CultureInvariant);

    private static string PermitPolicy(Guid permit, int slot) => $"{Policy}?subjectType=work_order_permit&subjectId={permit}&slotNo={slot}";

    private static string[] Requires(JsonObject policy) =>
        [.. (policy["requires"] as JsonArray ?? throw new InvalidOperationException("requires: " + policy.ToJsonString())).Select(n => n!.GetValue<string>())];

    // ============================================================================ D-R2-1 the permit slot policy

    [Fact] // D-R2-1: Dana (entry supervisor, work_orders.sign at Plant 1) asks the policy of slot 1 of a pending cse_entry permit: 200 Part 11 style, password and second factor, never a PIN; the same for the hot work slot signed by Ivan
    public async Task D_R2_1_GivenAPermitSlot_WhenPolicyAsked_ThenPart11PasswordAndSecondFactor()
    {
        var w = await WorldAsync(fx, "e-d1");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, cse, "P-0101");
        var generic = await R9Calc.OkAsync(await w.Dana.Client.GetAsync(Policy), "the generic policy (no subject)");

        var res = await w.Dana.Client.GetAsync(PermitPolicy(p, 1));
        var body = await R9Calc.OkAsync(res, $"policy of slot 1 of a permit (the generic answer was {generic.ToJsonString()})");
        Assert.Equal("part11", (string?)body["level"]);
        Assert.Equal(["credential", "second_factor"], Requires(body));
        Assert.False((bool?)body["credentialOrPin"] ?? true, "a permit slot never takes a PIN alone: " + body.ToJsonString());

        var hotV = await PublishedAsync(fx, w, HotCovered);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        // R2e Developer (disclosed set-up fix): the covered version applies only to a flagged asset (S17j), as in D_R2_2 and R2HotWorkTests
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA)"), "flag P-101 covered");
        var hot = await CreateOkAsync(w.Luis.Client, PermitBody(hotV, "asset", pump, "P-0102", HotValues(w)), "prepare P-0102");
        var hotBody = await R9Calc.OkAsync(await w.Ivan.Client.GetAsync(PermitPolicy(hot, 1)), "policy of slot 1 of a hot work permit");
        Assert.Equal("part11", (string?)hotBody["level"]);
        Assert.Equal(["credential", "second_factor"], Requires(hotBody));
    }

    [Fact] // D-R2-1 isolation: a Bravo administrator and an Alpha user outside Plant 1 ask the policy of slot 1 of an Alpha Plant 1 permit: 404 each (no existence leak); NC1 Dana at Plant 1 gets 200
    public async Task D_R2_1_GivenOutsiders_WhenPermitPolicyAsked_Then404()
    {
        var w = await WorldAsync(fx, "e-d1i");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, cse, "P-0103");
        var b = await BravoAsync(fx, "e-d1i");
        var outsider = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view", "work_orders.execute", "work_orders.sign");
        foreach (var (c, who) in new[] { (b.AdminA, "Bravo administrator"), (outsider.Client, "Alpha user outside Plant 1") })
        {
            await R5.NotFoundAsync(await c.GetAsync(PermitPolicy(p, 1)), $"{who} asks the policy of the permit slot");
        }

        await R9Calc.OkAsync(await w.Dana.Client.GetAsync(PermitPolicy(p, 1)), "NC1: Dana at Plant 1");
    }

    [Fact] // D-R2-1 authorization: Pat (work_orders.view and execute, no sign) asks the policy of a permit slot: 403 before anything is read; an unknown permit id asked by Dana is 404
    public async Task D_R2_1_GivenNoSignRightOrUnknownPermit_WhenPermitPolicyAsked_Then403Or404()
    {
        var w = await WorldAsync(fx, "e-d1a");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, cse, "P-0104");
        var denied = await w.Pat.Client.GetAsync(PermitPolicy(p, 1));
        Assert.True((int)denied.StatusCode == 403, $"Pat without work_orders.sign: expected 403, got {(int)denied.StatusCode}: {await denied.Content.ReadAsStringAsync()}");
        await R5.NotFoundAsync(await w.Dana.Client.GetAsync(PermitPolicy(Guid.CreateVersion7(), 1)), "an unknown permit id");
    }

    // ============================================================================ D-R2-3 (suspected) a cancel that needs a signature

    /// <summary>A published version with one issuer slot that cancels with a signature (cancel_requires_signature), the asset PUMP-12 and Iris (a permit signer at South).</summary>
    private async Task<(R9Calc.Ctx X, Guid Version, Guid Pump, R2Pack.Person Iris)> CancelSignedSetupAsync(string key)
    {
        var x = await R9Clk.CtxAsync(fx, key, R5.ChiY(12, 10, 8));
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Confined space");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")], cancelSignature: true));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        R9Clk.Now = R5.ChiY(12, 10, 9);
        return (x, v, pump, iris);
    }

    private static Task<HttpResponseMessage> SignedCancelAsync(R2Pack.Person p, Guid permit, string? password, string? code) =>
        R9Calc.OpPostAsync(p.Client, $"{Permits}/{permit}/cancel", new Dictionary<string, object?>
        {
            ["reason"] = "Entry finished (QA)", ["entries"] = null, ["childDecisions"] = null, ["overrideReason"] = null, ["password"] = password, ["secondFactorCode"] = code,
        });

    [Fact] // D-R2-3: a pending permit whose version cancels with a signature, cancelled in a fresh session with the password only: 403 signature_factor_required, still pending; with the password and the 6-digit code it cancels
    public async Task D_R2_3_GivenCancelSignature_WhenPasswordOnlyInFreshSession_Then403ThenBothFactorsCancel()
    {
        var (x, v, pump, iris) = await CancelSignedSetupAsync("e-d3a");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(iris.Client, v, "asset", pump, "CS-E3A"), "permit"));
        await R9Calc.RefusedAsync(await SignedCancelAsync(iris, p, fx.Password, null), 403, R3Sig.FactorRequired, null, "cancel with the password only");
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        await R9Calc.OkAsync(await SignedCancelAsync(iris, p, fx.Password, R3Sig.CodeOf(iris)), "cancel with the password and the code");
        Assert.Equal("cancelled", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    [Fact] // D-R2-3 (the UI journey): Iris signs slot 1 with both factors (current), then cancels in the same session with the password only: 403 signature_factor_required (Part 11 style at each signing, K667), still current; with both factors it cancels
    public async Task D_R2_3_GivenCancelSignatureAfterTwoFactorSlot_WhenPasswordOnly_Then403ThenBothFactorsCancel()
    {
        var (x, v, pump, iris) = await CancelSignedSetupAsync("e-d3b");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(iris.Client, v, "asset", pump, "CS-E3B"), "permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, iris, p, 1), "Iris signs slot 1 with both factors");
        Assert.Equal("current", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        R9Clk.Now = R5.ChiY(12, 10, 10);
        await R9Calc.RefusedAsync(await SignedCancelAsync(iris, p, fx.Password, null), 403, R3Sig.FactorRequired, null, "cancel with the password only after a two-factor slot signing");
        Assert.Equal("current", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        await R9Calc.OkAsync(await SignedCancelAsync(iris, p, fx.Password, R3Sig.CodeOf(iris)), "cancel with the password and the code");
        Assert.Equal("cancelled", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    // ============================================================================ D-R2-2 the mode refusal sentence

    [Fact] // D-R2-2 (SAF-50-AC1 negative): the internal hot work version on the flagged P-101 is 422 permit_mode_selected_by_asset; the detail is a sentence for a person with no camelCase identifier (no "templateGroup"); the group stays in the body as data; no permit row
    public async Task D_R2_2_GivenWrongModeVersion_WhenRefused_ThenDetailHasNoApiFieldName()
    {
        var w = await WorldAsync(fx, "e-d2", R5.ChiY(4, 6, 6, yearOffset: 1));
        await PublishedAsync(fx, w, HotCovered);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA)"), "flag P-101 covered");

        var raw = await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, PermitBody(internalV, "asset", pump, "P-0105", HotValues(w))), 422, ModeByAsset, null,
            "internal id on P-101");
        var problem = JsonNode.Parse(raw) as JsonObject ?? throw new InvalidOperationException(raw);
        var detail = (string?)problem["detail"] ?? "";
        Assert.False(string.IsNullOrWhiteSpace(detail), "the refusal carries a sentence: " + raw);
        Assert.DoesNotContain("templateGroup", detail, StringComparison.Ordinal);
        Assert.False(Camel.IsMatch(detail), $"no API field name in the person-facing detail: \"{detail}\" (matched \"{Camel.Match(detail).Value}\")");
        Assert.Equal(HotGroup, (string?)problem["templateGroup"]);
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-0105"));
    }
}
