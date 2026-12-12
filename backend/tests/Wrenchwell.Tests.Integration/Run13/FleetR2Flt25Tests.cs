using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-25 (red first): the no-defect report and the per-site setting (contract 3, D6; FL10, FL33, F1217). app.pack_site_setting
/// resolution site row, then organization row, then pack default (fleet.dvir.no_defect_check default true); a draft needs a reason and a SECOND
/// administrator (409 approver_must_differ, contract 3 and FLT-56-AC4; the entry's "403" is superseded); fleet.administer at the site; a
/// non-person is 403 regulated_action_person_only; concurrent approvals: one wins, the other 409 setting_not_draft.
/// </summary>
public sealed class FleetR2Flt25Tests(TestDatabase fx)
{
    private const string HarrietReason = "Drivers report only defects; customer decision 2027-03-10";

    [Fact] // FLT-25-AC1: with the setting in force true (the pack default) Jamal's no-defect post at 17:42 is signed and stamped with Jamal and the server time; no work order, no hold, no defect entry; records.dvir.reported carries check_kind no_defect
    public async Task FLT25_AC1_GivenSettingOn_WhenNoDefectPosted_ThenOneConfirmNoOrderNoHold()
    {
        var d = await DvirWorldAsync(fx, "25a1");
        await MoveAsync(fx, d.W, At(3, 9, 17, 42));
        var (value, source) = await InForceAsync(d.Dana, d.North, NoDefectCheck);
        Assert.Equal("true", value);
        Assert.Equal("pack_default", source);
        var answer = await NoDefectReportAsync(d.Jamal, d.T114);
        var id = IdOf(answer);
        var row = (await RecordRowAsync(fx, d.Org, id)).Split('|');
        Assert.Equal(("signed", d.Jamal.Id.ToString()), (row[0], row[3]));
        Assert.Equal(Iso(Now), Iso(R5.At(answer["recordedAt"])));
        Assert.Empty(await WorkOrdersOfAsync(fx, d.Org, id));
        Assert.Equal(0L, await WorkOrdersOnAssetAsync(fx, d.Org, d.T114));
        Assert.Empty(await HoldRowsAsync(fx, d.Org, d.T114));
        Assert.Equal(0L, await EntriesAsync(fx, d.Org, id, "defect"));
        Assert.Contains("no_defect", await PayloadAsync(fx, d.Org, Reported, id), StringComparison.Ordinal);
    }

    [Fact] // FLT-25-AC2 (negative): an approved Depot North value false effective 15 March; on 16 March the no-defect post is 409 fleet_dvir_no_defect_check_off and writes nothing; a post with one defect is still accepted
    public async Task FLT25_AC2_GivenSettingOffFromMarch15_WhenNoDefectOnMarch16_Then409AndDefectPostAccepted()
    {
        var d = await DvirWorldAsync(fx, "25a2");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        await SettingAsync(d.W, NoDefectCheck, false, d.North, D(3, 15));
        await MoveAsync(fx, d.W, At(3, 16, 7));
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, null, d.Jamal.Pin)), 409, NoDefectOff, null, "no-defect with the setting off");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        await DefectReportAsync(d.Jamal, d.T114, HornDead);
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org));
    }

    [Fact] // FLT-25-AC3: Harriet drafts false for Depot North with her reason and approves it herself (409 approver_must_differ, contract 3); Colin approves; the old value applies until effective_from, then the new one; drafted and approved audit rows hold the reason, the site and both actors
    public async Task FLT25_AC3_GivenDraft_WhenSelfApprovedThenSecondAdministrator_ThenRefusedThenEffectiveFromDate()
    {
        var d = await DvirWorldAsync(fx, "25a3");
        var colin = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.Administrator, "Colin");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        var draft = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 15));
        await R9Calc.RefusedAsync(await ApproveSettingAsync(d.Dana, draft), 409, ApproverMustDiffer, null, "Harriet approves her own draft");
        Assert.Equal("draft", (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Single().Split('|')[0]);
        await R9Calc.OkAsync(await ApproveSettingAsync(colin.Client, draft), "Colin approves");
        Assert.Equal("approved", (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Single().Split('|')[0]);

        await MoveAsync(fx, d.W, At(3, 14, 9));
        Assert.Equal("true", (await InForceAsync(d.Dana, d.North, NoDefectCheck)).Value); // the old value until effective_from
        await MoveAsync(fx, d.W, At(3, 15, 9));
        Assert.Equal("false", (await InForceAsync(d.Dana, d.North, NoDefectCheck)).Value);

        var drafted = await PayloadAsync(fx, d.Org, SettingDrafted, draft);
        var approved = await PayloadAsync(fx, d.Org, SettingApproved, draft);
        foreach (var t in new[] { HarrietReason, d.North.ToString() }) Assert.Contains(t, drafted, StringComparison.Ordinal);
        Assert.Contains(d.North.ToString(), approved, StringComparison.Ordinal);
        Assert.Contains(colin.Id.ToString(), approved, StringComparison.Ordinal);
        Assert.Contains(d.W.X.AdminAId.ToString(), drafted + approved, StringComparison.Ordinal);
    }

    [Fact] // FLT-25-AC3 (second approval of a superseding draft): a later approved value supersedes the earlier one (status superseded)
    public async Task FLT25_AC3_GivenTwoApprovedValues_WhenSecondInForce_ThenFirstSuperseded()
    {
        var d = await DvirWorldAsync(fx, "25a3b");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        await SettingAsync(d.W, NoDefectCheck, false, d.North, D(3, 11));
        await MoveAsync(fx, d.W, At(3, 12, 9));
        await SettingAsync(d.W, NoDefectCheck, true, d.North, D(3, 12));
        var statuses = (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Select(r => r.Split('|')[0]).ToList();
        Assert.Equal(["superseded", "approved"], statuses);
    }

    [Fact] // FLT-25-AC4: an API key, an AI actor and a rule actor cannot draft or approve the setting: the key 403 at the route (no machine scope reaches fleet.administer), the AI and rule actors 403 regulated_action_person_only with one refusal row of their actor kind, no pack_site_setting row written or approved
    public async Task FLT25_AC4_GivenNonPersons_WhenDraftingOrApproving_ThenPersonOnlyAndNoRow()
    {
        var d = await DvirWorldAsync(fx, "25a4");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        // a machine can never hold fleet.administer (ServiceAccountService.MachineActions): the key with its widest fleet scopes is refused 403 at the route
        var key = await KeyClientAsync(fx, d.W, "fleet.view", "fleet.edit");
        var res = await KeySendAsync(key, HttpMethod.Put, SettingPath(NoDefectCheck),
            new Dictionary<string, object?> { ["siteId"] = d.North, ["value"] = false, ["reason"] = "Gateway sync of depot settings", ["effectiveFrom"] = D(3, 15) });
        await R9Calc.RefusedAsync(res, 403, null, null, "an API key drafts");
        Assert.Equal(0L, await SettingCountAsync(fx, d.Org));

        var draft = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 15));
        foreach (var (kind, source, db) in new[] { (ActorKind.Ai, "ai", "ai"), (ActorKind.Rule, "rule", "rule") })
        {
            var seq = await R12Rec.SeqAsync(fx, d.Org);
            var ex = await R12Rec.InvokeAsync(d.Org, kind, Guid.CreateVersion7(), source, "PackSiteSettingService", "ApproveAsync", new { }, [draft]);
            Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, $"{kind} approving: {R12Rec.Show(ex)}");
            await R12Rec.OneRefusalAsync(fx, d.Org, seq, db, $"{kind} approves");
        }

        Assert.Equal(["draft"], (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Select(r => r.Split('|')[0]).ToList());
    }

    [Fact] // FLT-25-AC5: organization true (pack default), Depot South approved false: a Depot South driver's no-defect post is 409; Bravo's administrator lists only Bravo rows and drafting for Alpha's Depot North answers the unknown-site 404
    public async Task FLT25_AC5_GivenSiteValues_WhenSouthPostsAndBravoActs_Then409AndOwnRowsAnd404()
    {
        var d = await DvirWorldAsync(fx, "25a5", alsoSouth: true);
        var t301 = await TruckAsync(fx, d.W, "T-301", site: d.South, company: "AF-301");
        var southDriver = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        await SettingAsync(d.W, NoDefectCheck, false, d.South);
        await R9Calc.RefusedAsync(await PostAsync(southDriver.Client, DvirBody(t301, Now, null, southDriver.Pin)), 409, NoDefectOff, null, "Depot South no-defect");

        var bravo = await BravoFleetAsync(fx, d.W, "25a5");
        var bravoList = await (await bravo.AdminA.GetAsync(SettingsPath(null))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(d.South.ToString(), bravoList, StringComparison.OrdinalIgnoreCase);
        await SameNotFoundAsync(() => DraftAsync(bravo.AdminA, NoDefectCheck, Guid.CreateVersion7(), false, HarrietReason, D(3, 15)),
            () => DraftAsync(bravo.AdminA, NoDefectCheck, d.North, false, HarrietReason, D(3, 15)), "Bravo drafts for Alpha's Depot North");
        Assert.Equal(0L, await SettingCountAsync(fx, bravo.Org));
        Assert.Single(await SettingRowsAsync(fx, d.Org, NoDefectCheck));
    }

    [Fact] // FLT-25-AC5 NC1/NC2: the Alpha administrator lists the settings (own rows) and drafts (2xx)
    public async Task NC2_FLT25_AC5_GivenAlphaAdministrator_WhenListingAndDrafting_ThenServed()
    {
        var d = await DvirWorldAsync(fx, "25a5n");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        var id = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 15)); // NC2
        var list = await (await d.Dana.GetAsync(SettingsPath(d.North))).Content.ReadAsStringAsync(); // NC1
        Assert.Contains(id.ToString(), list, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-25-AC6: two other administrators approve one draft at the same moment: exactly one wins, the other is 409 setting_not_draft, one config.packsetting.approved row
    public async Task FLT25_AC6_GivenOneDraft_WhenTwoApproveAtOnce_ThenOneWinsOther409()
    {
        var d = await DvirWorldAsync(fx, "25a6");
        var colin = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.Administrator, "Colin");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        var draft = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 15));
        var both = await Task.WhenAll(ApproveSettingAsync(d.W.X.AdminB.Clone(Host(fx)), draft), ApproveSettingAsync(colin.Client.Clone(Host(fx)), draft));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, SettingNotDraft, null, "the second approval");
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, SettingApproved, draft));
        Assert.Equal(["approved"], (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Select(r => r.Split('|')[0]).ToList());
    }

    [Fact] // FLT-25 design (withdraw): the drafter withdraws a draft with a reason: status withdrawn, config.packsetting.rejected; a withdrawn draft cannot be approved (409 setting_not_draft)
    public async Task FLT25_GivenDraft_WhenWithdrawn_ThenRejectedAndNotApprovable()
    {
        var d = await DvirWorldAsync(fx, "25wd");
        await MoveAsync(fx, d.W, At(3, 10, 9));
        var draft = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 15));
        await R9Calc.OkAsync(await WithdrawSettingAsync(d.Dana, draft, "Customer changed its mind"), "withdraw");
        Assert.Equal("withdrawn", (await SettingRowsAsync(fx, d.Org, NoDefectCheck)).Single().Split('|')[0]);
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, SettingRejected, draft));
        await R9Calc.RefusedAsync(await ApproveSettingAsync(d.W.X.AdminB, draft), 409, SettingNotDraft, null, "approve a withdrawn draft");
    }

    [Theory] // FLT-25 design / checklist floor: a draft without a reason, with a reason of 2 or 501 characters, an effective date in the past or an unknown key is refused (422, or 404 for the key) and writes nothing
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("past")]
    [InlineData("unknown_key")]
    public async Task FLT25_GivenInvalidDraft_WhenPut_ThenRefusedAndNothing(string kind)
    {
        var d = await DvirWorldAsync(fx, "25bad" + kind[..2]);
        await MoveAsync(fx, d.W, At(3, 10, 9));
        var res = kind switch
        {
            "missing" => await DraftAsync(d.Dana, NoDefectCheck, d.North, false, null, D(3, 15)),
            "short" => await DraftAsync(d.Dana, NoDefectCheck, d.North, false, "ab", D(3, 15)),
            "long" => await DraftAsync(d.Dana, NoDefectCheck, d.North, false, new string('r', 501), D(3, 15)),
            "past" => await DraftAsync(d.Dana, NoDefectCheck, d.North, false, HarrietReason, D(3, 9)),
            _ => await DraftAsync(d.Dana, "fleet.dvir.no_such_setting", d.North, false, HarrietReason, D(3, 15)),
        };
        Assert.True((int)res.StatusCode is 422 or 404 && (kind == "unknown_key" || (int)res.StatusCode == 422), $"{kind}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await SettingCountAsync(fx, d.Org));
    }
}
