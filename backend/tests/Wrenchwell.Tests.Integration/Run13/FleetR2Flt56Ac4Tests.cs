using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-56-AC4 (moved from R1, F1217; red first): the protected pack setting needs two people. The entry's "rule set" is
/// app.pack_site_setting (contract 3, FL33): Dana and Luis both hold fleet.administer (the entry's rules.administer is superseded by F1217); a
/// drafter cannot approve (409 approver_must_differ); the platform (pack) default stays on until the approved value's date.
/// </summary>
public sealed class FleetR2Flt56Ac4Tests(TestDatabase fx)
{
    [Fact] // FLT-56-AC4: on 1 March Dana drafts "off" (effective 5 March) and approves it herself: 409 approver_must_differ; Luis approves: in force from 5 March, both actions audited, the pack default (on) applies until then
    public async Task FLT56_AC4_GivenDanaDraftsOff_WhenSelfApprovedThenLuisApproves_Then409ThenEffectiveFromDate()
    {
        var w = await WorldAsync(fx, "r256a4", At(3, 1, 8));
        var luis = await R4P.PersonAsync(fx, w.X, "Luis", [w.North], "fleet.view", "fleet.administer", "assets.view");
        await MoveAsync(fx, w, At(3, 1, 10));
        var draft = await DraftedAsync(w.Dana, NoDefectCheck, w.North, false, "Drivers report defects only; decided with the customer", D(3, 5));
        await R9Calc.RefusedAsync(await ApproveSettingAsync(w.Dana, draft), 409, ApproverMustDiffer, null, "Dana approves her own draft");
        await R9Calc.OkAsync(await ApproveSettingAsync(luis.Client, draft), "Luis approves");

        await MoveAsync(fx, w, At(3, 2, 9));
        var before = await InForceAsync(w.Dana, w.North, NoDefectCheck);
        Assert.Equal("true", before.Value);
        Assert.Equal("pack_default", before.Source);
        await MoveAsync(fx, w, At(3, 5, 0, 5));
        var after = await InForceAsync(w.Dana, w.North, NoDefectCheck);
        Assert.Equal("false", after.Value);
        Assert.Equal("site", after.Source);

        Assert.Equal(1L, await AuditAboutAsync(fx, w.Org, SettingDrafted, draft));
        Assert.Equal(1L, await AuditAboutAsync(fx, w.Org, SettingApproved, draft));
        Assert.Contains(luis.Id.ToString(), await PayloadAsync(fx, w.Org, SettingApproved, draft), StringComparison.Ordinal);
        Assert.Equal(["approved|" + w.North + "|false|" + luis.Id + "|" + w.X.AdminAId], await SettingRowsAsync(fx, w.Org, NoDefectCheck));
    }

    [Fact] // FLT-56-AC4 (negative): a person without fleet.administer at the site cannot draft (403) and nothing is written
    public async Task FLT56_AC4_GivenNoAdministerVerb_WhenDrafting_Then403AndNothing()
    {
        var w = await WorldAsync(fx, "r256a4b", At(3, 1, 8));
        var clerk = await R4P.PersonAsync(fx, w.X, "Clerk", [w.North], "fleet.view", "fleet.edit", "assets.view");
        await MoveAsync(fx, w, At(3, 1, 10));
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await DraftAsync(clerk.Client, NoDefectCheck, w.North, false, "Drivers report defects only", D(3, 5))).StatusCode);
        Assert.Equal(0L, await SettingCountAsync(fx, w.Org));
    }
}
