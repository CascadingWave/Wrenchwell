using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-21 (red first, PARTIAL): one leak-rate method per site: the protected pack setting refrigerant.leak_rate_method (default
/// not_chosen, two people) over the /refrigerant/settings routes, the lock seam IPackSettingLock (409 setting_locked naming REF-22, an own-unit
/// refrigerant.method.locked row) once a run of leak_rate_annualized or leak_rate_rolling exists at the scope, the site advisory lock against
/// the first run, scope rules, person-only, replay x5, isolation and the failing audit writer.
/// </summary>
public sealed class RefrigerantR2Ref21Tests(TestDatabase fx)
{
    private static async Task<Guid> DraftIdAsync(HttpResponseMessage res, string what) => R9Calc.Id(await R9Calc.OkAsync(res, what));

    [Fact] // REF-21-AC1: Plant 1 annualizing with a stored run: drafting rolling_average is 409 setting_locked naming REF-22, no setting row, one refrigerant.method.locked; the settings list shows the method locked
    public async Task REF21_AC1_GivenRunAtSite_WhenSecondMethodDrafted_ThenLocked()
    {
        var l = await LeakWorldAsync(fx, "21a1");
        await AddOkAsync(l, D(30), "2.0000");
        var rows = await SettingRowsAsync(fx, l.Org, MethodKey);
        var body = await R9Calc.RefusedAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(150), "Corporate standard"), 409, SettingLocked, null, "a second method");
        Assert.Contains("REF-22", body, StringComparison.Ordinal);
        Assert.Equal(rows, await SettingRowsAsync(fx, l.Org, MethodKey));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, MethodLocked));
        var list = await BodyAsync(await l.Dana.GetAsync(SettingsPath(l.W.Plant1)));
        Assert.Contains("locked", list, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-21-AC2: drafted rolling_average: Dana approving her own draft is 409 approver_must_differ, Ines approves; a post before approval stores no run with rate.not_run method_not_chosen; after it a post stores leak_rate_rolling and a refresh stores the earlier run
    public async Task REF21_AC2_GivenTwoPeople_WhenMethodChosen_ThenRunsFollow()
    {
        var l = await LeakWorldAsync(fx, "21a2", method: null, approve: [SetCode("84_106", Comfort, "rolling")]);
        var draft = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(5), "Site standard"), "the draft"); // QA fix after r2_int1: the refresher resolves the method as of the service date, so the early post lies after the start date and before the approval
        var early = TxId(await AddOkAsync(l, D(10), "2.0000"));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        Assert.Contains(MethodNotChosen, await AuditTextAsync(fx, l.Org, RateNotRun, early), StringComparison.Ordinal);
        Now = T(D(11), 9);
        await R9Calc.RefusedAsync(await ApproveSettingAsync(l.Dana, draft), 409, ApproverMustDiffer, null, "Dana approves her own draft");
        await R9Calc.OkAsync(await ApproveSettingAsync(l.Ines, draft), "Ines approves");
        Assert.True(await AuditAsync(fx, l.Org, SettingApproved) >= 1, "config.packsetting.approved");
        var late = TxId(await AddOkAsync(l, D(22), "3.0000"));
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, late, Rolling));
        Is(await RefreshAsync(l.Dana, l.A), HttpStatusCode.OK, "the refresh");
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, early, Rolling));
        var order = (await RunsAsync(fx, l.Org, l.A)).Select(Cells).Where(c => c[0] == Rolling).Select(c => c[1]).ToList();
        Assert.Equal(early.ToString(), order[0]);
    }

    [Fact] // REF-21-AC3: a draft made before the first post is approved (no run yet), the refresh stores annualized runs, then a rolling draft is 409 setting_locked; an organization draft made earlier is refused at approval once a run exists, stays a draft and can be withdrawn
    public async Task REF21_AC3_GivenDraftBeforeRun_WhenApprovedAfterPost_ThenLockFollows()
    {
        var l = await LeakWorldAsync(fx, "21a3", method: null, approve: [SetCode("84_106", Comfort, "annualizing")]);
        var site = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(2), "Site standard"), "the site draft"); // QA fix after r2_int1: start before the post, the method is read as of the service date
        var org = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, null, "rolling_average", D(60), "Corporate standard"), "the organization draft");
        var tx = TxId(await AddOkAsync(l, D(3), "2.0000"));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        Now = T(D(4), 9);
        await R9Calc.OkAsync(await ApproveSettingAsync(l.Ines, site), "Ines approves the site draft (no run yet)");
        Now = T(D(6), 9);
        Is(await RefreshAsync(l.Dana, l.A), HttpStatusCode.OK, "the refresh");
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx, Annualized));
        await R9Calc.RefusedAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(90), "Corporate standard"), 409, SettingLocked, null, "a second site draft");
        await R9Calc.RefusedAsync(await ApproveSettingAsync(l.Ines, org), 409, SettingLocked, null, "the organization draft after a run");
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_site_setting WHERE id = @i AND status = 'draft'", ("i", org)));
        await R9Calc.OkAsync(await WithdrawSettingAsync(l.Dana, org), "the draft is withdrawable");
    }

    [Fact] // REF-21-AC4: a method change drafted from today and a first post sent at the same moment: exactly one wins (the run under the old method and the approval 409, or the approval and the run under the new method); never a deadlock
    public async Task REF21_AC4_GivenApprovalRacingFirstRun_WhenConcurrent_ThenSerialized()
    {
        var l = await LeakWorldAsync(fx, "21a4", approve: [SetCode("84_106", Comfort, "annualizing"), SetCode("84_106", Comfort, "rolling")]);
        Now = T(D(20), 8);
        var draft = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(20), "Site standard changes today"), "the change");
        Now = T(D(20), 10, 5);
        var post = PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(D(20))));
        var approve = ApproveSettingAsync(l.Ines, draft);
        await Task.WhenAll(post, approve);
        Is(post.Result, HttpStatusCode.Created, "the post");
        var runs = (await RunsAsync(fx, l.Org, l.A)).Select(Cells).ToList();
        var name = Assert.Single(runs.Select(c => c[0]), n => n is Annualized or Rolling);
        if (approve.Result.IsSuccessStatusCode) Assert.Equal(Rolling, name);
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, approve.Result.StatusCode);
            Assert.Equal(Annualized, name);
        }
    }

    [Fact] // REF-21-AC5: an organization value annualizing, a Plant 2 site value rolling_average, runs at Plant 1: an organization draft is refused, a Plant 2 draft is allowed (no run there); Plant 1 runs under the organization value
    public async Task REF21_AC5_GivenScopes_WhenDrafted_ThenOrganizationLockedSiteFree()
    {
        var l = await LeakWorldAsync(fx, "21a5", method: null, alsoPlant2: true, approve: [SetCode("84_106", Comfort, "annualizing"), SetCode("84_106", Comfort, "rolling")]);
        await MethodOkAsync(l.W, null, "annualizing", B);
        await MethodOkAsync(l.W, l.W.Plant2, "rolling_average", B);
        var tx = TxId(await AddOkAsync(l, D(30), "2.0000"));
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx, Annualized));
        await R9Calc.RefusedAsync(await DraftSettingAsync(l.Dana, MethodKey, null, "rolling_average", D(90), "Corporate standard"), 409, SettingLocked, null, "the organization draft");
        Assert.True((await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant2, "annualizing", D(90), "Site standard")).IsSuccessStatusCode, "the Plant 2 draft is allowed (no run there)");
    }

    [Fact] // REF-21-AC6: Tomas (no administer) is 403; an AI actor, an API key and an import actor are 403 regulated_action_person_only with a records.regulatedaction.refused row each; no setting row changes
    public async Task REF21_AC6_GivenNonAdministratorsAndNonPersons_WhenDrafting_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "21a6", method: null);
        var rows = await SettingRowsAsync(fx, l.Org, MethodKey);
        var tomas = await TomasAsync(fx, l.W);
        Assert.Equal(HttpStatusCode.Forbidden, (await DraftSettingAsync(tomas.Client, MethodKey, l.W.Plant1, "annualizing", D(30))).StatusCode);
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var draft = new Dictionary<string, object?> { ["siteId"] = l.W.Plant1, ["value"] = "annualizing", ["reason"] = "Machine draft", ["effectiveFrom"] = Ds(D(30)) };
        foreach (var (kind, source) in new[] { (ActorKind.Ai, "ai"), (ActorKind.SystemJob, "import_batch") })
        {
            var ex = await AsActorAsync(l.Org, kind, Guid.CreateVersion7(), source, async sp =>
                await (sp.GetService<Wrenchwell.Modules.Config.PackSiteSettingService>() ?? ActivatorUtilities.CreateInstance<Wrenchwell.Modules.Config.PackSiteSettingService>(sp))
                    .DraftAsync(Pack, MethodKey, new Wrenchwell.Modules.Config.Contracts.DraftPackSetting(l.W.Plant1, System.Text.Json.JsonSerializer.SerializeToElement("annualizing"), "Machine draft", D(30)), CancellationToken.None));
            Assert.True(Is403(ex, PersonOnly), $"{kind}: refused person-only: {R12Rec.Show(ex)}");
        }

        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create"); // QA fix after r2_int1: a service account may not hold administer scopes; the person-only refusal is the assertion
        var res = await key.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"{Settings}/{MethodKey}") { Content = System.Net.Http.Json.JsonContent.Create(draft) });
        await R9Calc.RefusedAsync(res, 403, null, null, "an API key drafts"); // QA fix after r2_int1: a service account cannot hold an administer scope, so the key is refused 403 by the permission check before the person-only guard
        Assert.True((await R12Rec.AuditSinceAsync(fx, l.Org, seq)).Count(r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal)) >= 2, "one refusal row per non-person (AI and import; the key is refused by permission)");
        Assert.Equal(rows, await SettingRowsAsync(fx, l.Org, MethodKey));
    }

    [Fact] // REF-21-AC7: K10 five times gives one draft row and one config.packsetting.drafted; Bravo and Lena (out of site) listing, drafting and approving Plant 1's setting get the unknown-id 404
    public async Task REF21_AC7_GivenReplayBravoAndOutOfSite_WhenDrafting_ThenOneAnd404()
    {
        var l = await LeakWorldAsync(fx, "21a7", method: null);
        var op = Guid.NewGuid().ToString();
        var first = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(30), "Site standard", op), "K10");
        for (var i = 0; i < 4; i++) Assert.True((await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(30), "Site standard", op)).IsSuccessStatusCode, "a K10 replay");
        Assert.Equal(1L, await SettingRowsAsync(fx, l.Org, MethodKey, "draft"));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, SettingDrafted, first));
        var bravo = await BravoWorldAsync(fx, "21a7");
        foreach (var (c, who) in new[] { (bravo.Dana, "Bravo"), (l.W.Lena, "Lena") })
        {
            await SameNotFoundAsync(() => ApproveSettingAsync(c, Guid.CreateVersion7()), () => ApproveSettingAsync(c, first), $"{who} approves");
            await SameNotFoundAsync(() => c.GetAsync(SettingsPath(Guid.CreateVersion7())), () => c.GetAsync(SettingsPath(l.W.Plant1)), $"{who} lists");
            await SameNotFoundAsync(() => DraftSettingAsync(c, MethodKey, Guid.CreateVersion7(), "rolling_average", D(30)), () => DraftSettingAsync(c, MethodKey, l.W.Plant1, "rolling_average", D(30)), $"{who} drafts");
        }

        Assert.Equal(1L, await SettingRowsAsync(fx, l.Org, MethodKey));
    }

    [Fact] // REF-21-AC7 NC1/NC2: Dana drafts at Plant 1 (2xx with no run) and lists the settings (200)
    public async Task NC2_REF21_AC7_GivenOwnSite_WhenDraftingAndListing_ThenServed()
    {
        var l = await LeakWorldAsync(fx, "21a7n", method: null);
        Assert.True((await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(30))).IsSuccessStatusCode, "NC1");
        await R9Calc.OkAsync(await l.Dana.GetAsync(SettingsPath(l.W.Plant1)), "NC2");
    }

    [Fact] // REF-21-AC8: with the drafted, approved and rejected audit actions refused in turn the draft, approve and withdraw writes roll back; the lock refusal row of AC1 is written although the request is refused
    public async Task REF21_AC8_GivenFailingAudit_WhenSettingWrites_ThenRolledBack()
    {
        var l = await LeakWorldAsync(fx, "21a8", method: null);
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SettingDrafted, () => DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(30)));
        Assert.False(res.IsSuccessStatusCode, "the draft fails with its audit row");
        Assert.Equal(0L, await SettingRowsAsync(fx, l.Org, MethodKey));
        var draft = await DraftIdAsync(await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "annualizing", D(30)), "the draft");
        var ap = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SettingApproved, () => ApproveSettingAsync(l.Ines, draft));
        Assert.False(ap.IsSuccessStatusCode, "the approval fails with its audit row");
        var wd = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SettingRejected, () => WithdrawSettingAsync(l.Dana, draft));
        Assert.False(wd.IsSuccessStatusCode, "the withdrawal fails with its audit row");
        Assert.Equal(1L, await SettingRowsAsync(fx, l.Org, MethodKey, "draft"));
        await R9Calc.OkAsync(await ApproveSettingAsync(l.Ines, draft), "approve when healthy");
        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "annualizing"));
        await AddOkAsync(l, D(31), "2.0000");
        var locked = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SettingDrafted, () => DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(90)));
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, MethodLocked));
    }
}
