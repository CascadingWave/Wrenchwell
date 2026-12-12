using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): SAF-51 linked permits (depends_on links with a cycle check; GET /permits/{id}/cancel-preview; cancelling a parent
/// needs a decision for every open child; per-child cancel under the child's own rules or keep with child_kept; one transaction, any failure
/// rolls everything back), on both cancel paths (F525). Contract: R12PermitSupport.cs M1 to M7. Convention (SAF-51 design): a depends_on link
/// from P to C means P is the parent and C the child. Dana Reyes is the entry supervisor of P-0040 and holds issuer too (cancel authority on the
/// hot work children). 2027-05-11 Chicago. Synthetic data only.
/// </summary>
public sealed class R2LinkedPermitTests(TestDatabase fx)
{
    private sealed record Family(World W, Guid Parent, Guid Child1, Guid Child2, Guid Covered, Guid Pump);

    /// <summary>P-0040 (cse_entry, current) depends on P-0041 and P-0042 (hot work internal on the bench, current, no fire watch: no wait).</summary>
    private async Task<Family> SetupAsync(string key, string? child1Basis = null)
    {
        var w = await WorldAsync(fx, key, R5.Chi(2027, 5, 11, 7));
        await HoldRoleAsync(w.X, w.Dana, RoleIssuer, w.X.South);
        var cse = await PublishedAsync(fx, w, Cse);
        var covered = await PublishedAsync(fx, w, HotCovered);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA)"), "flag P-101");
        var parent = await CurrentCseAsync(fx, w, cse, "P-0040");
        var child1 = child1Basis is null ? await CurrentHotAsync(fx, w, internalV, bench, "P-0041", basis: null) : await CurrentHotAsync(fx, w, covered, pump, "P-0041", child1Basis);
        var child2 = await CurrentHotAsync(fx, w, internalV, bench, "P-0042", basis: null);
        await R12Rec.CreatedAsync(await DependsOnAsync(w.Dana.Client, parent, child1), "P-0040 depends on P-0041");
        await R12Rec.CreatedAsync(await DependsOnAsync(w.Dana.Client, parent, child2), "P-0040 depends on P-0042");
        return new Family(w, parent, child1, child2, covered, pump);
    }

    private Task<long> CancelledRowsAsync(Family f) => fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Cancelled));

    // ============================================================================ AC1

    [Fact] // SAF-51-AC1: Dana cancels P-0040 without decisions: 409 permit_children_open listing P-0041 and P-0042 with status and expiry; P-0040 stays current, nothing is cancelled
    public async Task SAF51_AC1_GivenOpenChildren_WhenCancelledWithoutDecisions_Then409Listing()
    {
        var f = await SetupAsync("k-ac1");
        var body = await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete"), 409, ChildrenOpen, null, "cancel the parent without decisions");
        foreach (var t in new[] { "P-0041", "P-0042", f.Child1.ToString(), f.Child2.ToString(), "current" })
            Assert.True(body.Contains(t, StringComparison.OrdinalIgnoreCase), $"the refusal lists {t}: {body}");
        Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, f.Parent));
        Assert.Equal(0L, await CancelledRowsAsync(f));
    }

    [Fact] // SAF-51 design / spec 3.3: GET /permits/{id}/cancel-preview lists the open depends_on children (number, status, expiry), the at-cancel fields of the parent (problems_noted) and the minimum-wait state
    public async Task SAF51_AC1_GivenOpenChildren_WhenPreviewed_ThenChildrenFieldsWait()
    {
        var f = await SetupAsync("k-ac1p");
        var preview = await R9Calc.OkAsync(await PreviewAsync(f.W.Dana.Client, f.Parent), "cancel preview");
        var children = R9Calc.Items(preview["children"]);
        Assert.Equal(new[] { f.Child1, f.Child2 }.OrderBy(g => g), children.Select(c => R9Calc.G(c, "permitId") ?? Guid.Empty).OrderBy(g => g));
        Assert.All(children, c => Assert.True(R9Calc.S(c, "status") == "current" && c["expiresAt"] is not null, "child with status and expiry: " + c.ToJsonString()));
        Assert.Contains("problems_noted", preview.ToJsonString(), StringComparison.Ordinal);
        Assert.True(preview["minimumWait"] is not null, "the preview carries the minimum-wait state: " + preview.ToJsonString());
    }

    // ============================================================================ AC2

    [Fact] // SAF-51-AC2: decisions P-0041 cancel ("Weld complete") and P-0042 keep: P-0040 and P-0041 cancelled, P-0042 current with its link open; workorders.permit.cancelled twice and workorders.permit.child_kept once
    public async Task SAF51_AC2_GivenDecisions_WhenCancelled_ThenCancelAndKeep()
    {
        var f = await SetupAsync("k-ac2");
        await R9Calc.OkAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]), "cancel with decisions");
        Assert.Equal("cancelled", await StatusAsync(fx, f.W.X.Org, f.Parent));
        Assert.Equal("cancelled", await StatusAsync(fx, f.W.X.Org, f.Child1));
        Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, f.Child2));
        Assert.Equal(1L, await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM app.permit_link WHERE permit_id = @p AND target_permit_id = @c AND ended_at IS NULL", ("p", f.Parent), ("c", f.Child2)));
        Assert.Equal(2L, await CancelledRowsAsync(f));
        Assert.Equal(1L, await AuditNamingAsync(fx, f.W.X.Org, ChildKept, f.Child2));
        Assert.Equal("Weld complete", (string?)(await RowAsync(fx, f.W.X.Org, f.Child1))["cancel_reason"]);
    }

    [Fact] // SAF-51 design: a decision naming a permit that is not an open child is 422 child_decision_invalid; a decision missing for one child is 409 permit_children_open; nothing changes
    public async Task SAF51_AC2_GivenBadDecisions_WhenCancelled_ThenRefusedNothingChanged()
    {
        var f = await SetupAsync("k-ac2n");
        await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete",
            decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep"), Decision(Guid.CreateVersion7(), "cancel", "x")]), 422, ChildDecisionInvalid, null, "unknown child");
        await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "close")]), 422, ChildDecisionInvalid, null, "unknown action");
        await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete")]), 409, ChildrenOpen, "P-0042", "one child undecided");
        foreach (var p in new[] { f.Parent, f.Child1, f.Child2 }) Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, p));
        Assert.Equal(0L, await CancelledRowsAsync(f));
    }

    [Fact] // SAF-51 / F525: the work-order cancel route of a parent with open children is refused the same way (409 permit_children_open); with decisions it cancels the parent and the named child
    public async Task SAF51_AC2_F525_GivenWorkOrderParent_WhenCancelled_ThenSameRules()
    {
        var w = await WorldAsync(fx, "k-ac2w", R5.Chi(2027, 5, 11, 7));
        await HoldRoleAsync(w.X, w.Dana, RoleIssuer, w.X.South);
        var cse = await PublishedAsync(fx, w, Cse);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        var wo = await OrderAsync(fx, w, w.Tank);
        var parent = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, cse, "P-0043", CseValues(w), 240), "work-order parent"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, parent, 1), "Dana signs the parent");
        var child = await CurrentHotAsync(fx, w, internalV, bench, "P-0044", basis: null);
        await R12Rec.CreatedAsync(await DependsOnAsync(w.Dana.Client, parent, child), "parent depends on child");
        await R9Calc.RefusedAsync(await WoCancelAsync(fx, w.X.Org, w.Dana.Client, wo, parent, "Entry complete"), 409, ChildrenOpen, "P-0044", "work-order route without decisions");
        await R9Calc.OkAsync(await WoCancelAsync(fx, w.X.Org, w.Dana.Client, wo, parent, "Entry complete", decisions: [Decision(child, "cancel", "Weld complete")]), "with a decision");
        Assert.Equal("cancelled", await StatusAsync(fx, w.X.Org, parent));
        Assert.Equal("cancelled", await StatusAsync(fx, w.X.Org, child));
    }

    // ============================================================================ AC3

    [Fact] // SAF-51-AC3: P-0041 (covered, fire watch, work ended 20 minutes ago: wait until +10 min) marked cancel: 409 permit_minimum_wait_not_reached naming P-0041; P-0040 and P-0041 unchanged and no cancelled audit row
    public async Task SAF51_AC3_GivenChildInWait_WhenCancelled_ThenWholeRequestRefused()
    {
        var f = await SetupAsync("k-ac3", child1Basis: Combustibles);
        await DbTimesAsync(fx, f.W.X.Org, f.Child1, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R12Rec.CreatedAsync(await WorkEndedAsync(f.W.Ivan.Client, f.Child1, (await DbNowAsync(fx)).AddMinutes(-20)), "P-0041 work ended 20 minutes ago");
        await R9Calc.RefusedAsync(await CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]),
            409, MinWait, "P-0041", "the child cannot cancel yet");
        Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, f.Parent));
        Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, f.Child1));
        Assert.Equal(0L, await CancelledRowsAsync(f));
        Assert.Equal(0L, await AuditNamingAsync(fx, f.W.X.Org, ChildKept, f.Child2));
    }

    [Fact] // SAF-51 design: the caller needs cancel authority on each child: Ewa (entry supervisor at Plant 1, authority on the parent; no issuer role and no permits.administer) marking P-0041 cancel is 403 permit_cancel_not_authorized naming P-0041; nothing changes
    public async Task SAF51_AC3_GivenNoAuthorityOnChild_WhenCancelled_Then403NamingChild()
    {
        var f = await SetupAsync("k-ac3a");
        var ewa = await R4P.PersonAsync(fx, f.W.X, "Ewa", [f.W.X.South], "work_orders.view", "work_orders.execute", "work_orders.sign");
        await HoldRoleAsync(f.W.X, ewa, RoleEntrySupervisor, f.W.X.South);
        await R9Calc.RefusedAsync(await CancelAsync(ewa.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]),
            403, CancelNotAuthorized, "P-0041", "Ewa has no authority on the child");
        foreach (var p in new[] { f.Parent, f.Child1, f.Child2 }) Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, p));
        Assert.Equal(0L, await CancelledRowsAsync(f));
    }

    // ============================================================================ AC4 isolation

    [Fact] // SAF-51-AC4: a Bravo user and an Alpha user outside Plant 1 read the cancel preview of P-0040: 404 with the unknown-id body, no child listed; NC1 Dana reads it (200); NC2 Dana links a Plant 1 permit (201); a link to a Bravo permit id is 404 with the unknown-id body
    public async Task SAF51_AC4_GivenOutsiders_WhenPreviewOrForeignLink_Then404()
    {
        var f = await SetupAsync("k-ac4");
        var b = await BravoAsync(fx, "k-ac4");
        var outsider = await R4P.PersonAsync(fx, f.W.X, "Olga", [f.W.X.Main], "work_orders.view", "work_orders.execute");
        foreach (var (c, who) in new[] { (b.AdminA, "Bravo"), (outsider.Client, "outsider") })
        {
            var unknown = await R5.NotFoundAsync(await PreviewAsync(c, Guid.CreateVersion7()), $"{who} previews an unknown id");
            var body = await R5.NotFoundAsync(await PreviewAsync(c, f.Parent), $"{who} previews P-0040");
            Assert.Equal(unknown, body);
            Assert.DoesNotContain("P-0041", body, StringComparison.Ordinal);
        }

        await R9Calc.OkAsync(await PreviewAsync(f.W.Dana.Client, f.Parent), "NC1: Dana previews");
        var bravoPermit = await BravoPermitAsync(b);
        var unknownLink = await R5.NotFoundAsync(await DependsOnAsync(f.W.Dana.Client, f.Parent, Guid.CreateVersion7()), "link to an unknown id");
        Assert.Equal(unknownLink, await R5.NotFoundAsync(await DependsOnAsync(f.W.Dana.Client, f.Parent, bravoPermit), "link to a Bravo permit"));
        var other = await CurrentHotAsync(fx, f.W, await VersionIdAsync(fx, f.W.X.Org, await TemplateIdAsync(fx, f.W.X.Org, HotInternal), 1),
            await R2Pack.AssetAsync(fx, f.W.X, f.W.X.South, "Press 3", "PR"), "P-0045", basis: null);
        await R12Rec.CreatedAsync(await DependsOnAsync(f.W.Dana.Client, f.Parent, other), "NC2: Dana links a Plant 1 permit");
    }

    /// <summary>A Run 9 subject permit of Bravo (no pack needed); its id.</summary>
    private async Task<Guid> BravoPermitAsync(R9Calc.Ctx b)
    {
        var (template, _) = await R5.TemplateAsync(b.AdminA, "Bravo hot work");
        var version = await R5.PublishedVersionAsync(b.AdminA, template, R5.VersionBody(480));
        var asset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo pump", "BP");
        return R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(b.AdminA, version, "asset", asset, "B-0001"), "Bravo permit"));
    }

    // ============================================================================ cycles

    [Fact] // SAF-51 design: a link making a permit its own ancestor is 422 permit_link_cycle: P-0041 depends_on P-0040 (direct) and, with P-0042 depends_on P-0045 and P-0045 depends_on P-0040, the closing link P-0040 -> ... (indirect); no link row is added
    public async Task SAF51_Cycle_GivenAncestor_WhenLinked_Then422()
    {
        var f = await SetupAsync("k-cyc");
        var links = await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM app.permit_link");
        await R9Calc.RefusedAsync(await DependsOnAsync(f.W.Dana.Client, f.Child1, f.Parent), 422, LinkCycle, null, "direct cycle");
        var p45 = await CurrentHotAsync(fx, f.W, await VersionIdAsync(fx, f.W.X.Org, await TemplateIdAsync(fx, f.W.X.Org, HotInternal), 1),
            await R2Pack.AssetAsync(fx, f.W.X, f.W.X.South, "Press 3", "PR"), "P-0045", basis: null);
        await R12Rec.CreatedAsync(await DependsOnAsync(f.W.Dana.Client, f.Child2, p45), "P-0042 depends on P-0045");
        await R9Calc.RefusedAsync(await DependsOnAsync(f.W.Dana.Client, p45, f.Parent), 422, LinkCycle, null, "indirect cycle through P-0042");
        Assert.Equal(links + 1, await fx.CountAsync(f.W.X.Org, "SELECT count(*) FROM app.permit_link"));
    }

    // ============================================================================ AC5 audit in one transaction

    [Fact] // SAF-51-AC5: with workorders.permit.cancelled refused for the SECOND child (P-0042), Dana's decisions cancel/cancel fail as a whole: no permit changed state and no cancelled row exists
    public async Task SAF51_AC5_GivenAuditFailsOnSecondChild_WhenCancelled_ThenNothingChanged()
    {
        var f = await SetupAsync("k-ac5");
        var res = await WithAuditRefusedForAsync(fx, f.W.X.Org, Cancelled, f.Child2, () =>
            CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "cancel", "Weld complete")]));
        Assert.False(res.IsSuccessStatusCode, "the request fails with the second child's audit row");
        foreach (var p in new[] { f.Parent, f.Child1, f.Child2 }) Assert.Equal("current", await StatusAsync(fx, f.W.X.Org, p));
        Assert.Equal(0L, await CancelledRowsAsync(f));
    }

    // ============================================================================ AC6 concurrency

    [Fact] // SAF-51-AC6: Dana cancels P-0040 (deciding P-0041 cancel, P-0042 keep) while Ivan cancels P-0041 directly at the same moment: each permit is cancelled once; the loser is 409 permit_already_closed (or the parent request fails as a whole); exactly one cancelled row per cancelled permit
    public async Task SAF51_AC6_GivenParentAndChildCancelledTogether_WhenRun_ThenOncePerPermit()
    {
        var f = await SetupAsync("k-ac6");
        var results = await Task.WhenAll(
            CancelAsync(f.W.Dana.Client, f.Parent, "Entry complete", decisions: [Decision(f.Child1, "cancel", "Weld complete"), Decision(f.Child2, "keep")]),
            CancelAsync(f.W.Ivan.Client, f.Child1, "Weld complete"));
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var r in results.Where(r => r.StatusCode != HttpStatusCode.OK)) await R9Calc.RefusedAsync(r, 409, AlreadyClosed, null, "the losing request");
        Assert.Equal("cancelled", await StatusAsync(fx, f.W.X.Org, f.Child1));
        Assert.Equal(1L, await AuditAsync(fx, f.W.X.Org, Cancelled, f.Child1));
        Assert.True(await AuditAsync(fx, f.W.X.Org, Cancelled, f.Parent) <= 1, "at most one cancelled row for the parent");
        var parentStatus = await StatusAsync(fx, f.W.X.Org, f.Parent);
        Assert.Equal(parentStatus == "cancelled" ? 1L : 0L, await AuditAsync(fx, f.W.X.Org, Cancelled, f.Parent));
    }
}
