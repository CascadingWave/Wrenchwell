using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R1a, CO-R7-3 (F114, Run 3 ruling 11; D84 fixed separation of duties; RS ruling: one-administrator organization cannot change the
/// closeout settings): a closeout settings change becomes a DRAFT of rule set workorders.closeout that a DIFFERENT administrator approves.
/// Driven over HTTP and raw SQL only, so the file compiles against main and fails at run time. Contract assumed (Developer notes in the report):
/// PUT /work-orders/settings/closeout answers 200 with the in-force view plus "pendingDraft" {id, ...}; a second PUT while a draft is open is
/// 409 closeout_settings_draft_open carrying the draft; POST .../closeout/{draftId}/approve (body {}) and POST .../closeout/{draftId}/reject
/// (body {reason}; the drafter withdraws, another administrator rejects; both end the draft "withdrawn", migration M075/M077 status value);
/// events workorders.closeout.settings_drafted / settings_rejected; settings_updated is written at approval. Each test owns its organization.
/// Synthetic data only.
/// </summary>
public sealed class CloseoutSettingsApprovalTests(TestDatabase fx)
{
    private const string Settings = "/api/v1/work-orders/settings/closeout";
    private const string Drafted = "workorders.closeout.settings_drafted";
    private const string Rejected = "workorders.closeout.settings_rejected";
    private const string Updated = "workorders.closeout.settings_updated";
    private const string DraftOpen = "closeout_settings_draft_open";

    private static string Approve(Guid draft) => $"{Settings}/{draft}/approve";

    private static string Reject(Guid draft) => $"{Settings}/{draft}/reject";

    private static object Body(JsonObject current, int? reopen = null, bool? creator = null, int? fields = null, int? rank = null, DateOnly? from = null, int? rowVersion = null) => new
    {
        reopenWindowDays = reopen ?? (int)current["reopenWindowDays"]!,
        verifierMayBeCreator = creator ?? (bool)current["verifierMayBeCreator"]!,
        failureFieldsMax = fields ?? (int)current["failureFieldsMax"]!,
        lowRiskExcludedRankMax = rank ?? (int)current["lowRiskExcludedRankMax"]!,
        effectiveFrom = from,
        rowVersion = rowVersion ?? (int?)current["rowVersion"] ?? 0,
    };

    private sealed record Two(WoQa.Ctx X, ApiClient A, Guid AId, ApiClient B, Guid BId);

    /// <summary>A fresh organization with administrators A (the fixture's first) and B (the second); optionally the organization's own approved baseline.</summary>
    private async Task<Two> TwoAdminsAsync(string key, bool baseline = true)
    {
        var x = await WoQa.SetupAsync(fx, key + "-" + Guid.NewGuid().ToString("N")[..6]);
        if (baseline) await CloseoutRulesAsync(fx, x, creatorMayVerify: false);
        var b = await fx.SessionAsync(x.O.Org.Code, x.O.Admin2Email);
        return new Two(x, x.Admin, x.O.Org.AdminId, b, x.O.Admin2Id);
    }

    private static async Task<JsonObject> GetAsync(ApiClient c) => await WoQa.OkAsync(await c.GetAsync(Settings), "GET closeout settings");

    private Task<string?> DraftIdTextAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, """
            SELECT id::text FROM rules.rule_set WHERE org_id = @o AND name = 'workorders.closeout' AND status = 'draft' ORDER BY version DESC LIMIT 1
            """, ("o", org)));

    private async Task<Guid> DraftIdAsync(Guid org, string what)
    {
        var id = await DraftIdTextAsync(org);
        Assert.True(id is not null, $"{what}: a draft version of workorders.closeout is stored");
        return Guid.Parse(id!);
    }

    private Task<string> StatusAsync(Guid org, Guid set) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @s", ("s", set)));

    private Task<long> AuditAsync(Guid org, string action) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    private Task<bool> LookupCreatorMayVerifyAsync(Guid org) =>
        fx.RunAsync(org, sp => sp.GetRequiredService<RuleLookup>().BoolAsync("workorders.closeout", KeyCreatorMayVerify));

    private static async Task Ok2xxAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"{what}: expected 2xx, got {(int)res.StatusCode}: {text}");
    }

    private static async Task StatusIsAsync(HttpResponseMessage res, int status, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
    }

    // ================================================================================================ AC1 (F114 red test)

    [Fact] // CO-R7-3-AC1 (F114, red on main: the value is true at once): administrator A saves verifier_may_be_creator = true over an in-force false: 200 with a pending draft; GET, the approved version and the rule lookup still say false; a creator still cannot verify their own order; settings_drafted is written
    public async Task CO_R7_3_AC1_GivenOneAdministrator_WhenSettingSaved_ThenOnlyADraftAndNothingTakesEffect()
    {
        var t = await TwoAdminsAsync("r7-co3-ac1");
        var x = t.X;
        var tec = await SignerAsync(fx, x, "TEC", "c3t", x.O.Org.SiteId);
        var creator = await SignerAsync(fx, x, "ADM", "c3creator");
        var wo = WoQa.Id(await WoQa.CreateOkAsync(creator.Client, WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [x.SafetyAsset])));
        await WoQa.StepAsync(x.Admin, wo, "approve");
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));
        var approvedBefore = await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'approved'");
        var current = await GetAsync(t.A);
        Assert.False((bool)current["verifierMayBeCreator"]!);

        var saved = await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(current, creator: true)), "PUT verifier_may_be_creator = true");

        Assert.False((bool)(await GetAsync(t.A))["verifierMayBeCreator"]!, "GET still reports the in-force false (main aa4bbb2: true at once)");
        Assert.False(await LookupCreatorMayVerifyAsync(x.Org), "the rule lookup still returns false");
        Assert.True(saved["pendingDraft"] is JsonObject, "the PUT answers the view with a pending draft: " + saved.ToJsonString());
        Assert.Equal(approvedBefore, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'approved'"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'superseded'"));
        await DraftIdAsync(x.Org, "AC1");
        Assert.Equal(1L, await AuditAsync(x.Org, Drafted));
        await WoQa.RefusedAsync(await VerifyAsync(creator.Client, wo), HttpStatusCode.Forbidden, SeparationCode, "the creator still cannot verify their own order");
    }

    // ================================================================================================ AC2 (drafter cannot approve)

    [Fact] // CO-R7-3-AC2: the drafter A is refused 403 (also a planner acting on A's behalf through a delegation); B approves: true from the draft's effective_from, the previous version superseded with effective_to set, approved_by B, exactly one settings_updated with old and new values and B as actor
    public async Task CO_R7_3_AC2_GivenDraft_WhenDrafterThenSecondAdministratorApproves_ThenOnlyTheSecondSucceeds()
    {
        var t = await TwoAdminsAsync("r7-co3-ac2");
        var x = t.X;
        var today = await fx.TodayAsync(x.Org);
        await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(await GetAsync(t.A), creator: true, from: today)), "A drafts");
        var draft = await DraftIdAsync(x.Org, "AC2");
        var delegate_ = await R3bQa.UserAsync(fx, x, "PLN", "c3deleg");
        await R3bQa.DelegateAsync(t.A, delegate_.Id, today, today.AddDays(5));

        await StatusIsAsync(await t.A.PostAsync(Approve(draft), new { }), 403, "the drafter approves their own draft");
        await StatusIsAsync(await delegate_.Client.PostAsync(Approve(draft), new { }), 403, "a delegate approves on the drafter's behalf");
        Assert.Equal("draft", await StatusAsync(x.Org, draft));
        Assert.Equal(0L, await AuditAsync(x.Org, Updated));

        await Ok2xxAsync(await t.B.PostAsync(Approve(draft), new { }), "B approves");

        Assert.True((bool)(await GetAsync(t.A))["verifierMayBeCreator"]!, "in force from the draft's effective_from (today)");
        Assert.True(await LookupCreatorMayVerifyAsync(x.Org));
        Assert.Equal("approved", await StatusAsync(x.Org, draft));
        Assert.Equal(t.BId.ToString(), await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT approved_by::text FROM rules.rule_set WHERE id = @s", ("s", draft))));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'superseded' AND version = 1 AND effective_to IS NOT NULL
            """));
        Assert.Equal(1L, await AuditAsync(x.Org, Updated));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @b
              AND (old_value ->> 'creator_may_verify')::boolean = false AND (new_value ->> 'creator_may_verify')::boolean = true
            """, ("a", Updated), ("b", t.BId)));
    }

    // ================================================================================================ AC3 (one open draft, withdraw, reject)

    [Fact] // CO-R7-3-AC3: a second PUT while a draft is open is 409 closeout_settings_draft_open carrying the draft; the drafter withdraws, another administrator rejects a new draft with a reason: in-force values unchanged, each writes settings_rejected, and a new draft can then be saved
    public async Task CO_R7_3_AC3_GivenOpenDraft_WhenSecondPutWithdrawAndReject_Then409ThenWithdrawnAndRejected()
    {
        var t = await TwoAdminsAsync("r7-co3-ac3");
        var x = t.X;
        var current = await GetAsync(t.A);
        await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(current, reopen: 14)), "first draft");
        var first = await DraftIdAsync(x.Org, "AC3 first");

        var second = await t.B.PutAsync(Settings, Body(current, reopen: 21));
        var secondText = await second.Content.ReadAsStringAsync();
        await WoQa.RefusedAsync(second, HttpStatusCode.Conflict, DraftOpen, "a second PUT while a draft is open");
        Assert.Contains(first.ToString(), secondText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(first, await DraftIdAsync(x.Org, "AC3 unchanged")); // the second PUT replaced nothing

        await Ok2xxAsync(await t.A.PostAsync(Reject(first), new { reason = "Drafted the wrong window (QA withdraw)" }), "the drafter withdraws");
        Assert.Equal("withdrawn", await StatusAsync(x.Org, first));
        Assert.Equal(7, (int)(await GetAsync(t.A))["reopenWindowDays"]!);

        await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(await GetAsync(t.A), reopen: 30)), "a new draft after the withdrawal");
        var next = await DraftIdAsync(x.Org, "AC3 next");
        await Ok2xxAsync(await t.B.PostAsync(Reject(next), new { reason = "Thirty days is too long for safety work (QA reject)" }), "B rejects");
        Assert.Equal("withdrawn", await StatusAsync(x.Org, next));
        Assert.Equal(7, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
        Assert.Equal(2L, await AuditAsync(x.Org, Rejected));

        var again = await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(await GetAsync(t.A), reopen: 10)), "a new draft can then be saved");
        Assert.True(again["pendingDraft"] is JsonObject, again.ToJsonString());
    }

    // ================================================================================================ AC4 (validation, date rule)

    [Fact] // CO-R7-3-AC4: a draft with a bad value is 422 and nothing is stored; a draft whose effective_from has passed by approval is 422 and stays open for re-drafting
    public async Task CO_R7_3_AC4_GivenBadValueOrPassedStartDate_WhenDraftedOrApproved_Then422()
    {
        var t = await TwoAdminsAsync("r7-co3-ac4");
        var x = t.X;
        var current = await GetAsync(t.A);

        await WoQa.FieldErrorAsync(await t.A.PutAsync(Settings, Body(current, reopen: 0)), "reopenWindowDays", "reopen 0");
        await WoQa.FieldErrorAsync(await t.A.PutAsync(Settings, Body(current, fields: 7)), "failureFieldsMax", "fields 7");
        Assert.Null(await DraftIdTextAsync(x.Org));

        var today = await fx.TodayAsync(x.Org);
        await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(current, reopen: 12, from: today)), "a draft starting today");
        var draft = await DraftIdAsync(x.Org, "AC4");
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.rule_set SET effective_from = effective_from - 2 WHERE id = @s", ("s", draft)); // setup: the day has passed
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.rule_value SET effective_from = effective_from - 2 WHERE rule_set_id = @s", ("s", draft));

        await StatusIsAsync(await t.B.PostAsync(Approve(draft), new { }), 422, "approval after the start date has passed");
        Assert.Equal("draft", await StatusAsync(x.Org, draft));
        Assert.Equal(7, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
    }

    // ================================================================================================ AC5 (generic route, concurrency, permission)

    [Fact] // CO-R7-3-AC5 (amended by QA qa9, review fix round 1 item 4, ruling RS): a draft of workorders.closeout made through the generic rules route is approved through the closeout route; a closeout-route draft is REFUSED by the generic route (409 or 422, stays draft) and approved through the closeout route, each by the second administrator; a stale rowVersion is the existing 412; a planner's GET is 403
    public async Task CO_R7_3_AC5_GivenGenericAndCloseoutDrafts_WhenApprovedAcrossRoutes_ThenSameInForceResult()
    {
        var t = await TwoAdminsAsync("r7-co3-ac5");
        var x = t.X;
        var today = await fx.TodayAsync(x.Org);
        var generic = await t.A.PostAsync("/api/v1/rules/drafts", new
        {
            name = "workorders.closeout", effectiveFrom = today, sourceCitation = "QA R7 generic closeout draft",
            values = new object[]
            {
                new { key = KeyReopenWindow, number = 20m, unit = "days" }, new { key = KeyFailureFieldsMax, number = 6m, unit = "fields" },
                new { key = KeyLowRiskRank, number = 1m, unit = "rank" }, new { key = KeyCreatorMayVerify, @bool = false },
            },
        });
        // Developer, review fix round 2 item 28 (disclosed edit): the generic drafts route now refuses workorders.closeout (422 naming the
        // closeout screen) and stores no draft, so the generic-draft half of this test asserts the refusal instead of an approval
        await StatusIsAsync(generic, 422, "the generic drafts route refuses workorders.closeout");
        Assert.Contains("closeout", await generic.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'draft'"));
        var afterGeneric = await GetAsync(t.A);

        await WoQa.OkAsync(await t.A.PutAsync(Settings, Body(afterGeneric, reopen: 25, from: today)), "a closeout-route draft");
        var closeoutDraft = await DraftIdAsync(x.Org, "AC5");
        // QA qa9 review fix round 1 item 4 (ruling RS, disclosed edit): the generic route no longer approves a workorders.closeout draft
        // (no advisory lock, no range check, no settings_updated row there); it refuses with 409 or 422 and the closeout route approves it
        var viaGeneric = await t.B.PostAsync($"/api/v1/rules/versions/{closeoutDraft}/approve", new { });
        Assert.True((int)viaGeneric.StatusCode is 409 or 422, $"the generic route refuses the closeout draft, got {(int)viaGeneric.StatusCode}: {await viaGeneric.Content.ReadAsStringAsync()}");
        Assert.Equal("draft", await StatusAsync(x.Org, closeoutDraft));
        await Ok2xxAsync(await t.B.PostAsync(Approve(closeoutDraft), new { }), "the closeout route approves the closeout-route draft");
        var afterCloseout = await GetAsync(t.A);
        Assert.Equal(25, (int)afterCloseout["reopenWindowDays"]!);
        Assert.Equal("approved", await StatusAsync(x.Org, closeoutDraft));

        var stale = await t.A.PutAsync(Settings, Body(afterCloseout, reopen: 26, rowVersion: (int)afterCloseout["rowVersion"]! + 99));
        // Developer R1a (disclosed): the existing concurrency answer of this route is 412 ConcurrencyException with the current view (the entry's "409" is a spec-accuracy slip)
        await StatusIsAsync(stale, 412, "a stale rowVersion");
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "c3pln");
        await StatusIsAsync(await planner.Client.GetAsync(Settings), 403, "GET without work_orders.administer");
    }

    // ================================================================================================ AC6 (tenant isolation, audit)

    [Fact] // CO-R7-3-AC6: an administrator of B approving or rejecting A's draft id gets 404; B's settings are untouched and show no pending draft; the drafted audit row carries ids and values, never the drafter's name
    public async Task CO_R7_3_AC6_GivenOtherOrganizationsDraft_WhenApprovedOrRejected_Then404AndUntouched()
    {
        var a = await TwoAdminsAsync("r7-co3-ac6a");
        var b = await TwoAdminsAsync("r7-co3-ac6b");
        await WoQa.OkAsync(await a.A.PutAsync(Settings, Body(await GetAsync(a.A), reopen: 15)), "A drafts");
        var draft = await DraftIdAsync(a.X.Org, "AC6");

        await StatusIsAsync(await b.B.PostAsync(Approve(draft), new { }), 404, "B approves A's draft");
        await StatusIsAsync(await b.B.PostAsync(Reject(draft), new { reason = "Not ours (QA)" }), 404, "B rejects A's draft");

        Assert.Equal("draft", await StatusAsync(a.X.Org, draft));
        var bView = await GetAsync(b.A);
        Assert.Equal(7, (int)bView["reopenWindowDays"]!);
        Assert.True(bView["pendingDraft"] is null, "B shows no pending draft: " + bView.ToJsonString());
        Assert.Null(await DraftIdTextAsync(b.X.Org));
        var text = await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<string?>(c, """
            SELECT string_agg(coalesce(old_value::text, '') || coalesce(new_value::text, ''), ' ') FROM audit.audit_event WHERE action = @a
            """, ("a", Drafted)));
        Assert.False(string.IsNullOrEmpty(text), "a settings_drafted audit row exists");
        Assert.DoesNotContain("Ada Admin", text!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("15", text!, StringComparison.Ordinal);
    }

    // ================================================================================================ AC7 (single administrator, ruling)

    [Fact] // CO-R7-3-AC7 (RS ruling): in an organization with one holder of work_orders.administer, that person's change is stored as a draft, nothing takes effect, and their own approval is refused
    public async Task CO_R7_3_AC7_GivenSingleAdministrator_WhenDrafting_ThenDraftStoredNothingEffectiveSelfApprovalRefused()
    {
        var code = "qa-r7solo-" + Guid.NewGuid().ToString("N")[..6];
        var org = await fx.SeedOrgAsync(code, "QA R7 solo admin " + code);
        Assert.Equal(1L, await fx.CountAsync(org.OrgId, """
            SELECT count(DISTINCT ra.user_id) FROM app.role_assignment ra JOIN app.role_permission rp ON rp.role_id = ra.role_id
            JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area = 'work_orders' AND p.action = 'administer' AND ra.effective_to IS NULL
            """));
        var admin = await fx.SessionAsync(code, org.AdminEmail);
        var current = await GetAsync(admin);

        var saved = await WoQa.OkAsync(await admin.PutAsync(Settings, Body(current, creator: true)), "the only administrator drafts");

        Assert.True(saved["pendingDraft"] is JsonObject, "the draft is stored and shown: " + saved.ToJsonString());
        Assert.False((bool)(await GetAsync(admin))["verifierMayBeCreator"]!, "nothing takes effect");
        var draft = await DraftIdAsync(org.OrgId, "AC7");
        await StatusIsAsync(await admin.PostAsync(Approve(draft), new { }), 403, "self-approval in a one-administrator organization");
        Assert.Equal("draft", await StatusAsync(org.OrgId, draft));
    }
}
