using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-27 (signing permission per meaning; RC4: layout key slot_templates REQUIRED in R2, SlotStateView gains callerMaySign and
/// requiredTemplates), QA red first. Fixture R15b.SlotsFixture __PACK___meaning: slot 1 reviewed (template __PACK___reviewer), slot 2 decided
/// (template __PACK___approver, earlier_signer). Templates are held by ASSIGNMENT at the record's site now (role template instances,
/// POST /role-templates/{code}/instances); a delegation never counts. Contract C5 of R15b. Today the loader ignores slot_templates, so the slot 2
/// signing by a reviewer succeeds (red). Not tested here (reason): REC-27-AC4's qualification warning half (D6, a qualification fixture of
/// Run 9 R4 needs a qualified-signer world; the acknowledgement path is unchanged by R2) and its block variant (no block switch in R2).
/// </summary>
public sealed class Run15R2MeaningTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, Slots S, R2Pack.Person Dana, R2Pack.Person Marcus, R2Pack.Person Lena);

    /// <summary>Dana holds the reviewer template at South; Marcus the reviewer template at South and Main; Lena the approver template at South (signer roles at South and Main).</summary>
    private async Task<W> WorldAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var s = await SlotsPackAsync(fx, x);
        var role = await RoleAsync(x);
        var dana = await R2Pack.PersonAsync(fx, x, role, "Dana", x.South, x.Main);
        var marcus = await R2Pack.PersonAsync(fx, x, role, "Marcus", x.South, x.Main);
        var lena = await R2Pack.PersonAsync(fx, x, role, "Lena", x.South, x.Main);
        await TemplateAsync(x, s.Reviewer, dana.Id, x.South);
        await TemplateAsync(x, s.Reviewer, marcus.Id, x.South);
        await TemplateAsync(x, s.Reviewer, marcus.Id, x.Main);
        await TemplateAsync(x, s.Approver, lena.Id, x.South);
        return new W(x, s, dana, marcus, lena);
    }

    [Fact] // REC-27-AC1 (red first): Dana (reviewer only) reads the slots of an unsigned record: callerMaySign true at slot 1, false at slot 2 naming the approver template; on R-600 (slot 1 signed by Marcus) her direct slot 2 post is 403 template_required naming the approver template, nothing stored, one refusal row with the codes
    public async Task REC27_AC1_GivenReviewerOnly_WhenReadingAndBypassing_ThenMaySignFlagsAndTemplateRequired()
    {
        var w = await WorldAsync("r15-27a1");
        var fresh = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Meaning, "R-601");
        var rec = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Meaning, "R-600");
        var slots = await SlotsAsync(w.Dana.Client, fresh);
        Assert.True(MaySign(SlotOf(slots, 1)) == true, "slot 1: callerMaySign true: " + SlotOf(slots, 1).ToJsonString());
        Assert.True(MaySign(SlotOf(slots, 2)) == false, "slot 2: callerMaySign false: " + SlotOf(slots, 2).ToJsonString());
        Assert.Contains(w.S.Approver, SlotOf(slots, 2)["requiredTemplates"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);

        Now = Day16(9);
        await SignOkAsync(fx, w.Marcus, rec, 1);
        var before = await RowsWithAsync(fx, w.X.Org, Refused, w.S.Approver);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 2), 403, TemplateRequired, null, "a reviewer posts the approval slot");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 2));
        Assert.Equal(before + 1, await RowsWithAsync(fx, w.X.Org, Refused, w.S.Approver));
    }

    [Fact] // REC-27-AC2 (negative): Lena holds the approver template at South only: her slot 2 at Main is 403 template_required; after her South template assignment is revoked, her slot 2 at South is refused the same way (the check runs per request at the record's site)
    public async Task REC27_AC2_GivenTemplateAtOtherSiteOrRevoked_WhenSigning_ThenTemplateRequired()
    {
        var w = await WorldAsync("r15-27a2");
        var atMain = await SlotRecordAsync(w.Marcus.Client, w.X, w.S.Meaning, "R-610", w.X.Main);
        var atSouth = await SlotRecordAsync(w.Marcus.Client, w.X, w.S.Meaning, "R-611");
        Now = Day16(9);
        await SignOkAsync(fx, w.Marcus, atMain, 1);
        await SignOkAsync(fx, w.Marcus, atSouth, 1);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Lena, atMain, 2), 403, TemplateRequired, null, "approver template held at South only");

        var assignment = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT ra.id FROM app.role_assignment ra JOIN app.role r ON r.id = ra.role_id WHERE ra.user_id = @u AND r.template_code = @t ORDER BY ra.created_at DESC LIMIT 1
            """, ("u", w.Lena.Id), ("t", w.S.Approver)));
        Assert.True((await w.X.AdminA.PostAsync($"/api/v1/users/role-assignments/{assignment}/revoke", new { reason = "Moved to another plant (QA)" })).IsSuccessStatusCode, "revoke the template");
        Now = Day16(9, 10);
        // Run 15 R2 (disclosed amendment, F1644): revoking a role assignment ends the person's sessions (401 by design), so Lena signs in again
        // before the refusal is asserted; the refusal itself (403 template_required at South after the revoke) is unchanged
        var again = await SignInAgainAsync(fx, w.X, w.Lena);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Lena, atSouth, 2, client: again), 403, TemplateRequired, null, "after the revoke");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, atMain, 2) + await SigCountAsync(fx, w.X.Org, atSouth, 2));
    }

    [Fact] // REC-27-AC3: Lena (approver, also holding pack_records.approve) delegates approval to Dana: Dana's slot 2 post is 403 (delegate or template refusal), nothing stored; the delegation never satisfies the template
    public async Task REC27_AC3_GivenDelegatedApprover_WhenDelegateSigns_Then403()
    {
        var x = await OrgAsync(fx, "r15-27a3");
        Now = Day16(8);
        var s = await SlotsPackAsync(fx, x);
        var lena = await SignerAsync(fx, x, "Lena", "view", "create", "edit", "sign", "approve");
        var dana = await SignerAsync(fx, x, "Dana");
        var marcus = await SignerAsync(fx, x, "Marcus");
        await TemplateAsync(x, s.Approver, lena.Id, x.South);
        await TemplateAsync(x, s.Reviewer, marcus.Id, x.South);
        await TemplateAsync(x, s.Reviewer, dana.Id, x.South);
        await DelegateAsync(lena.Client, dana.Id, x.South);
        var rec = await SlotRecordAsync(marcus.Client, x, s.Meaning, "R-620");
        Now = Day16(9);
        await SignOkAsync(fx, marcus, rec, 1);
        var res = await SignAsync(fx, dana, rec, 2);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden && (body.Contains(DelegateNotAllowed, StringComparison.Ordinal) || body.Contains(TemplateRequired, StringComparison.Ordinal)),
            $"a delegate at the approval slot: {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec, 2));
    }

    [Fact] // REC-27-AC4 (replay): Lena (approver template at South) signs slot 2 of R-630 and replays it with the same operation id: one signature row only (the replay answers the first signature or already signed)
    public async Task REC27_AC4_GivenTemplateHolder_WhenSigningAndReplaying_ThenOneRow()
    {
        var w = await WorldAsync("r15-27a4");
        var rec = await SlotRecordAsync(w.Marcus.Client, w.X, w.S.Meaning, "R-630");
        Now = Day16(9);
        await SignOkAsync(fx, w.Marcus, rec, 1);
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await SignAsync(fx, w.Lena, rec, 2, op: op), "Lena signs the approval");
        var again = await SignAsync(fx, w.Lena, rec, 2, op: op);
        Assert.True(again.IsSuccessStatusCode ? R9Calc.Id(await R9Calc.OkAsync(again, "replay")) == R9Calc.Id(first) : again.StatusCode == HttpStatusCode.Conflict,
            $"the replay: {(int)again.StatusCode}");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 2));
        Assert.True(MaySign(SlotOf(await SlotsAsync(w.Lena.Client, await SlotRecordAsync(w.Marcus.Client, w.X, w.S.Meaning, "R-631")), 2)) == true, "Lena may sign slot 2 (approver template at South)");
    }

    [Fact] // REC-27-AC5: Nadia (Bravo, holding a template of the same code in Bravo) posts a signing and reads the slot list of an Alpha record: both the random-id 404, nothing changes; control: Alpha's Lena signs, 200
    public async Task REC27_AC5_GivenBravoTemplateHolder_WhenActingOnAlphaRecord_Then404AndControl()
    {
        var w = await WorldAsync("r15-27a5");
        var b = await OrgAsync(fx, "r15-27a5b");
        Now = Day16(8);
        await R9Calc.OkAsync(await Wrenchwell.Tests.Integration.Run12.R12Pack.SwitchAsync(b.AdminA, w.S.PackId, "on", null, "QA signing authority programme starts"), "Bravo switches the fixture on");
        var nadia = await SignerAsync(fx, b, "Nadia");
        await TemplateAsync(b, w.S.Approver, nadia.Id, b.South);
        var rec = await SlotRecordAsync(w.Marcus.Client, w.X, w.S.Meaning, "R-640");
        Now = Day16(9);
        await SignOkAsync(fx, w.Marcus, rec, 1);
        Assert.Equal(await R15.NotFoundAsync(await SignAsync(fx, nadia, Guid.CreateVersion7(), 2, version: 1), "random"), await R15.NotFoundAsync(await SignAsync(fx, nadia, rec, 2, version: 1), "Nadia signs"));
        Assert.Equal(await R15.NotFoundAsync(await nadia.Client.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/signature-slots"), "random slots"),
            await R15.NotFoundAsync(await nadia.Client.GetAsync($"{PackRecords}/{rec}/signature-slots"), "Nadia reads"));
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
        await SignOkAsync(fx, w.Lena, rec, 2);
    }
}
