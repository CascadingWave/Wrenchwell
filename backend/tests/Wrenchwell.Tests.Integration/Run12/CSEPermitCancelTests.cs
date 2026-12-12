using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop, permit cancels (QA30 writer C, red first; head 3b26a0b9): Compliance/Security report CSE-6, CSE-15,
/// CSE-20 and the permit cancel half of ruling F1064 ("status moves load under visibility first, then the guard", the F880 order; CSE-33
/// "non-person refusal before visibility"). QA contract (each lives here once; the Developer honours it or raises it):
/// C6 (CSE-6). Cancelling an EXPIRED hot work permit whose fire-watch condition holds applies the anchored minimum wait: without a recorded
///     anchor the cancel is refused 409 (permit_anchor_missing, or permit_minimum_wait_not_reached when the fix falls back to expired_at -
///     either passes, C6a); on a closed order (entries impossible) the wait runs from expired_at, so a cancel right after the sweep is 409
///     permit_minimum_wait_not_reached (C6b); an anchor given in the cancel body 10 minutes ago is 409 permit_minimum_wait_not_reached (C6c).
///     C6d (guard): an expired permit without the condition cancels at once. C6e (cross-org, guard): Bravo's cancel is the unknown-id 404.
/// C15 (CSE-15). A work order cancelled while one of its permits is current either is refused (the order not cancelled, the permit current)
///     or leaves a permit the expiry sweep still reaches: past its end it is marked expired and can then be cancelled with its retention stamp
///     (either fix passes; today the cancel succeeds and the sweep skips the order for ever). C15a from draft, C15b from in progress; C15c
///     (cross-org, guard): Bravo's cancel of Alpha's order is 404 and changes nothing. The decline path is not driven (assumption A-C6).
/// C20 (CSE-20). A cascaded child cancel verifies the CHILD version's cancel_requires_signature: Dana cancelling parent P-0040 (no signature
///     needed) with "cancel" for child P-0041 (its version requires a signature) and no credential is refused and nothing is cancelled (C20a).
///     C20b (guard): the child cancelled directly without a credential is refused. C20c (guard): "keep" for the child cancels the parent only.
///     C20d (cross-org, guard): Bravo's cancel is the unknown-id 404.
/// C64 (F1064 cancel order). A person replay (import_batch) of a user who cannot see the permit's site cancelling it gets exactly the
///     unknown-id answer and NO audit row (C64a; today 403 and a refusal row: a cross-site existence oracle). C64b (guard): a replay of a user
///     of the site is refused 403 regulated_action_person_only with one refusal row. C64c (cross-org, guard): a Bravo replay naming Alpha's
///     permit gets the unknown-id answer, no row in Alpha.
/// World: R12Prc.NowWorldAsync (IClock = the database clock + 30 minutes); the sweep and the wait run on the database clock. Synthetic data only.
/// </summary>
public sealed class CSEPermitCancelTests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------- set-up

    private sealed record Hot(World W, Guid Covered, Guid Pump);

    private async Task<Hot> HotAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-" + key);
        var covered = await PublishedAsync(fx, w, HotCovered);
        await PublishedAsync(fx, w, HotInternal);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA30)"), "flag P-101 covered");
        return new Hot(w, covered, pump);
    }

    /// <summary>A covered hot work permit on P-101 issued 241 minutes ago, ended a minute ago, marked expired by the sweep.</summary>
    private async Task<Guid> ExpiredHotAsync(Hot h, string number, string? basis = Combustibles)
    {
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, number, basis);
        await DbTimesAsync(fx, h.W.X.Org, p, -241, -1);
        await R5.PermitExpiryAsync(h.W.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
        return p;
    }

    private static async Task WaitRefusedAsync(HttpResponseMessage res, string what, params string[] codes)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && codes.Any(c => body.Contains(c, StringComparison.Ordinal)), $"{what}: 409 {string.Join(" or ", codes)}, got {(int)res.StatusCode}: {body}");
    }

    // ================================================================================= C6 expired permit: anchor and wait (CSE-6)

    [Fact] // C6a (red): P-6001 (fire watch condition true) expired without an anchor; Ivan cancels -> 409 permit_anchor_missing (or the expired_at fallback's minimum wait); the permit stays expired (today 200 cancelled, no anchor, no wait)
    public async Task C6_GivenExpiredHotPermitWithoutAnchor_WhenCancelled_Then409()
    {
        var h = await HotAsync("c6a");
        var p = await ExpiredHotAsync(h, "P-6001");
        await WaitRefusedAsync(await CancelAsync(h.W.Ivan.Client, p, "Forgot to close"), "cancel an expired hot work permit with no anchor", AnchorMissing, MinWait);
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C6b (red, sibling - closed order, entries impossible): a work-order hot permit of a closed order expired by the sweep; Ivan cancels at once -> 409 permit_minimum_wait_not_reached (the wait from expired_at); stays expired (today 200)
    public async Task C6_GivenExpiredHotPermitOfClosedOrder_WhenCancelledAtOnce_ThenMinimumWait()
    {
        var h = await HotAsync("c6b");
        var wo = await OrderAsync(fx, h.W, h.Pump, "Weld the pump bracket");
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(h.W.Luis.Client, wo, null, "P-6002", HotValues(h.W), group: HotGroup), "the order's covered permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, h.W.Ivan, p, 1), "Ivan signs");
        await DbTimesAsync(fx, h.W.X.Org, p, -241, -1);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed' WHERE id = @w", ("w", wo)); // test set-up: the order closed (sealed)
        await R5.PermitExpiryAsync(h.W.X.Org, Now);
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
        await WaitRefusedAsync(await CancelAsync(h.W.Ivan.Client, p, "Forgot to close before the order closed"), "cancel at once after the sweep", MinWait);
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C6c (red): expired P-6003, Ivan cancels with work_ended_at 10 minutes ago in the body -> 409 permit_minimum_wait_not_reached; stays expired (today 200: the wait is skipped for an expired permit)
    public async Task C6_GivenExpiredHotPermitAnchorTenMinutesAgo_WhenCancelled_ThenMinimumWait()
    {
        var h = await HotAsync("c6c");
        var p = await ExpiredHotAsync(h, "P-6003");
        var res = await CancelAsync(h.W.Ivan.Client, p, "Forgot to close", entries: [EntryBody("work_ended_at", Iso((await DbNowAsync(fx)).AddMinutes(-10)))]);
        await WaitRefusedAsync(res, "cancel with work ended 10 minutes ago", MinWait);
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C6d (guard): an expired hot work permit without a fire watch basis (no condition) cancels at once -> 200 cancelled
    public async Task C6_Sibling_GivenExpiredPermitWithoutCondition_WhenCancelled_ThenOk()
    {
        var h = await HotAsync("c6d");
        var p = await ExpiredHotAsync(h, "P-6004", basis: null);
        await R9Calc.OkAsync(await CancelAsync(h.W.Ivan.Client, p, "Forgot to close"), "cancel the expired permit");
        Assert.Equal("cancelled", await StatusAsync(fx, h.W.X.Org, p));
    }

    [Fact] // C6e cross-org (guard): Bravo's administrator cancels Alpha's expired P-6005 -> the unknown-id 404 body; stays expired
    public async Task C6_CrossOrg_GivenBravo_WhenCancellingExpired_ThenUnknownId()
    {
        var h = await HotAsync("c6x");
        var p = await ExpiredHotAsync(h, "P-6005");
        var b = await BravoAsync(fx, "cse-cc-c6x");
        Assert.Equal(await UnknownPermitBodyAsync(b.AdminA), await R5.NotFoundAsync(await CancelAsync(b.AdminA, p, "Forgot to close"), "Bravo cancels"));
        Assert.Equal("expired", await StatusAsync(fx, h.W.X.Org, p));
    }

    // ================================================================================= C15 work order cancelled with a current permit (CSE-15)

    private async Task<(World W, Guid Wo, Guid Permit)> OrderWithPermitAsync(string key, string number)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-" + key);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, number, CseValues(w), 240), $"work-order permit {number}"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), $"Dana signs {number}");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        return (w, wo, p);
    }

    private async Task<HttpResponseMessage> CancelOrderAsync(ApiClient c, Guid org, Guid wo) =>
        await WoQa.MoveAsync(c, wo, WoQa.Transition("cancel", await R3bQa.RvAsync(c, wo), await R7aQa.CancelReasonAsync(fx, org), "Duplicate of another order (QA30)"));

    /// <summary>Either fix: the cancel refused (order not cancelled, permit current), or the sweep still reaches the permit and its cancel stamps retention.</summary>
    private async Task EitherRefusedOrSweptAsync(World w, Guid wo, Guid p, HttpResponseMessage cancel, string what)
    {
        if (!cancel.IsSuccessStatusCode)
        {
            Assert.NotEqual("cancelled", await fx.DbStatusAsync(w.X.Org, wo));
            Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
            return;
        }

        Assert.Equal("cancelled", await fx.DbStatusAsync(w.X.Org, wo));
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        await R5.PermitExpiryAsync(w.X.Org, Now);
        Assert.True(await StatusAsync(fx, w.X.Org, p) == "expired", $"{what}: the permit of the cancelled order past its end is marked expired by the sweep (CSE-15: skipped for ever today)");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Order cancelled, permit closed"), $"{what}: Dana cancels the expired permit");
        Assert.Equal("cancelled", await StatusAsync(fx, w.X.Org, p));
        Assert.NotEmpty(await StampsAsync(fx, w.X.Org, p));
    }

    [Fact] // C15a (red): a draft order with current permit P-1501 is cancelled -> refused, or the permit is later swept to expired and cancellable with its stamp (today the order cancels and the permit stays current for ever)
    public async Task C15_GivenDraftOrderWithCurrentPermit_WhenOrderCancelled_ThenRefusedOrPermitStillClosable()
    {
        var (w, wo, p) = await OrderWithPermitAsync("15a", "P-1501");
        await EitherRefusedOrSweptAsync(w, wo, p, await CancelOrderAsync(w.X.AdminA, w.X.Org, wo), "draft order cancel");
    }

    [Fact] // C15b (red, sibling - in progress): the order approved and started by Pat on current P-1502, then cancelled by administrator A -> the same either-fix contract
    public async Task C15_GivenInProgressOrderWithCurrentPermit_WhenOrderCancelled_ThenRefusedOrPermitStillClosable()
    {
        var (w, wo, p) = await OrderWithPermitAsync("15b", "P-1502");
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.Pat.Client, wo, "start"), "Pat starts the order");
        Assert.Equal("in_progress", await fx.DbStatusAsync(w.X.Org, wo));
        await EitherRefusedOrSweptAsync(w, wo, p, await CancelOrderAsync(w.X.AdminA, w.X.Org, wo), "in-progress order cancel");
    }

    [Fact] // C15c cross-org (guard): Bravo's administrator cancels Alpha's order -> 404; the order and its permit unchanged
    public async Task C15_CrossOrg_GivenBravo_WhenOrderCancelled_Then404()
    {
        var (w, wo, p) = await OrderWithPermitAsync("15x", "P-1503");
        var b = await BravoAsync(fx, "cse-cc-15x");
        var res = await WoQa.MoveAsync(b.AdminA, wo, WoQa.Transition("cancel", 1, await R7aQa.CancelReasonAsync(fx, b.Org), "Duplicate"));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(w.X.Org, wo));
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }

    // ================================================================================= C20 cascaded child cancel and its signature (CSE-20)

    private sealed record Pair(World W, Guid Parent, Guid Child);

    /// <summary>cse_entry v2 = v1 with cancel_requires_signature true (published); parent P-0040 under v1, child P-0041 under v2, linked depends_on by Luis.</summary>
    private async Task<Pair> PairAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-" + key);
        var v1 = await PublishedAsync(fx, w, Cse);
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var body = DraftBodyFrom(await VersionViewAsync(w.X.AdminA, v1), b => b["cancelRequiresSignature"] = true);
        var v2 = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, body), "draft cse_entry v2 (cancel needs a signature)"));
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, v2, Day(Now)), "publish v2");
        Assert.Equal("true", R9Calc.S(await VersionViewAsync(w.X.AdminA, v2), "cancelRequiresSignature"));
        var parent = await CurrentCseAsync(fx, w, v1, "P-0040");
        var child = await CurrentCseAsync(fx, w, v2, "P-0041");
        await R9Calc.OkAsync(await DependsOnAsync(w.Luis.Client, parent, child), "P-0041 depends on P-0040");
        return new Pair(w, parent, child);
    }

    [Fact] // C20a (red): Dana cancels P-0040 with "cancel" for P-0041 and no credential -> refused; both stay current (today 200: the child cancelled without its required signature)
    public async Task C20_GivenChildNeedsSignature_WhenCascadeCancelWithoutCredential_ThenRefused()
    {
        var k = await PairAsync("20a");
        var res = await CancelAsync(k.W.Dana.Client, k.Parent, "Entry complete", decisions: [Decision(k.Child, "cancel", "Weld complete")]);
        Assert.False(res.IsSuccessStatusCode, $"the cascade without the child's signature: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Child));
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Parent));
    }

    [Fact] // C20b (guard): Dana cancels P-0041 directly without a credential -> refused (the version's signature requirement holds on the direct path); stays current
    public async Task C20_Sibling_GivenChildNeedsSignature_WhenCancelledDirectlyWithoutCredential_ThenRefused()
    {
        var k = await PairAsync("20b");
        var res = await CancelAsync(k.W.Dana.Client, k.Child, "Weld complete");
        Assert.False(res.IsSuccessStatusCode, $"the direct cancel without a signature: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Child));
    }

    [Fact] // C20c (guard, sibling): Dana cancels P-0040 with "keep" for P-0041 -> 200; the parent cancelled, the child current
    public async Task C20_Sibling_GivenKeepDecision_WhenParentCancelled_ThenChildCurrent()
    {
        var k = await PairAsync("20c");
        await R9Calc.OkAsync(await CancelAsync(k.W.Dana.Client, k.Parent, "Entry complete", decisions: [Decision(k.Child, "keep")]), "cancel the parent, keep the child");
        Assert.Equal("cancelled", await StatusAsync(fx, k.W.X.Org, k.Parent));
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Child));
    }

    [Fact] // C20d cross-org (guard): Bravo's administrator cancels Alpha's P-0040 with a cancel decision for P-0041 -> the unknown-id 404 body; both current
    public async Task C20_CrossOrg_GivenBravo_WhenCascadeCancel_ThenUnknownId()
    {
        var k = await PairAsync("20x");
        var b = await BravoAsync(fx, "cse-cc-20x");
        Assert.Equal(await UnknownPermitBodyAsync(b.AdminA),
            await R5.NotFoundAsync(await CancelAsync(b.AdminA, k.Parent, "Entry complete", decisions: [Decision(k.Child, "cancel", "x")]), "Bravo cancels"));
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Parent));
        Assert.Equal("current", await StatusAsync(fx, k.W.X.Org, k.Child));
    }

    // ================================================================================= C64 cancel: visibility before the person-only guard (F1064)

    private static Task<Exception?> ReplayCancelAsync(Guid org, Guid actor, Guid permit) =>
        R12Rec.InvokeAsync(org, ActorKind.User, actor, "import_batch", "PermitService", "CancelAsync", new { reason = "Closed by the import (QA30)" }, [permit]);

    [Fact] // C64a (red): Olga (work_orders view and execute at Main Plant only) behind an import replay cancels Plant 1 permit P-6401 -> exactly the unknown-id answer and NO audit row (today 403 regulated_action_person_only and a refusal row: an existence oracle)
    public async Task C64_GivenPermitAtHiddenSite_WhenReplayCancels_ThenUnknownIdNoRow()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-64a");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-6401");
        var olga = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view", "work_orders.execute");
        _ = ServiceTypes;
        var unknown = await ReplayCancelAsync(w.X.Org, olga.Id, Guid.CreateVersion7());
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var hidden = await ReplayCancelAsync(w.X.Org, olga.Id, p);
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(hidden));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.X.Org, seq));
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }

    [Fact] // C64b (guard, sibling): Dana (Plant 1) behind an import replay cancels P-6402 -> 403 regulated_action_person_only with exactly one refusal row; stays current
    public async Task C64_Sibling_GivenVisiblePermit_WhenReplayCancels_ThenPersonOnlyOneRow()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-64b");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-6402");
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var ex = await ReplayCancelAsync(w.X.Org, w.Dana.Id, p);
        Assert.True(R12Rec.IsPersonOnly(ex), "an import replay of a Plant 1 user cancels: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "user", "import replay cancels a visible permit", "permit");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }

    [Fact] // C64c cross-org (guard): a Bravo import replay (its administrator) naming Alpha's P-6403 -> the same answer as an unknown id; no audit row in Alpha; stays current
    public async Task C64_CrossOrg_GivenBravoReplay_WhenCancellingAlphaPermit_ThenUnknownIdNoRow()
    {
        var w = await R12Prc.NowWorldAsync(fx, "cse-cc-64x");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-6403");
        var b = await BravoAsync(fx, "cse-cc-64x");
        _ = ServiceTypes;
        var unknown = await ReplayCancelAsync(b.Org, b.AdminAId, Guid.CreateVersion7());
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var alpha = await ReplayCancelAsync(b.Org, b.AdminAId, p);
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(alpha));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.X.Org, seq));
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }
}
