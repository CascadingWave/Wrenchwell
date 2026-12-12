using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1, INV-14 (costing method as an organization setting; spec 4.1, 4.2, 5, 6; RS1, RS3, RS4, SA4, RC7): draft by one administrator,
/// approval by a DIFFERENT one writes exactly one app.costing_cutover row and the inventory.costing.cutover audit row in the approval transaction;
/// an unknown method is 422 costing_method_invalid with nothing stored; an unchanged method writes no cut-over; a replaced draft is 409
/// draft_not_pending; the method in force is read from the cut-over (effective_at is the approval time, not the draft date); the history route;
/// the settings view; the rule value mirrors the cut-over. Red until the round exists. Every test owns its organization (key).
/// </summary>
public sealed class Run16RoundR1CostingSettingTests(TestDatabase fx)
{
    private const string Reason = "Move to FIFO for the new fiscal year (QA)";

    [Fact] // INV-14-AC1: Ana (Admin) drafts FIFO, Ana's approval is refused (403, existing message), Ben (Admin2) approves: one cut-over (average -> fifo, Ben, the draft, the reason), settings.approved and costing.cutover audited, GET shows FIFO since then
    public async Task INV14_AC1_GivenAverage_WhenDraftedAndApprovedBySecondAdmin_ThenOneCutoverAndAudit()
    {
        var x = await CtxAsync(fx, "r16-set-ac1");
        var before = await SettingsAsync(x.Admin);
        Assert.Equal("average", (string?)before["costingMethod"]);
        Assert.Null(before["costingSince"]);

        var draft = await DraftOkAsync(x.Admin, "fifo", Reason);
        var pending = (await SettingsAsync(x.Admin))["pendingDraft"]!.AsObject();
        Assert.Equal(draft.ToString(), (string?)pending["draftId"]);
        Assert.Equal("fifo", (string?)pending["costingMethod"]);
        Assert.Equal("average", (string?)(await SettingsAsync(x.Admin))["costingMethod"]); // a draft changes nothing

        var refused = await StatusAsync(await ApproveAsync(x.Admin, draft), HttpStatusCode.Forbidden, "the drafter approves own draft");
        Assert.Contains("another administrator must approve", refused.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await CutoverRowsAsync(fx, x.Org));

        var seq = await MaxSeqAsync(fx, x.Org);
        await OkAsync(await ApproveAsync(x.Admin2, draft), "Ben approves");

        Assert.Equal([$"average|fifo|{x.O.Admin2Id}|{draft}|{Reason}"], await CutoverRowsAsync(fx, x.Org));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, SettingsApproved, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CutoverEvent, seq));
        var payload = await AuditTextSinceAsync(fx, x.Org, CutoverEvent, seq);
        Assert.Contains("\"average\"", payload, StringComparison.Ordinal);
        Assert.Contains("\"fifo\"", payload, StringComparison.Ordinal);
        Assert.Contains(draft.ToString(), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Reason, payload, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_type = 'costing_cutover' AND seq > @s", ("a", CutoverEvent), ("s", seq)));
        // the cut-over event names the cut-over row (entity id), so the row and its audit are one write (the rollback case is the race test)
        Assert.Equal(1L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM audit.audit_event a JOIN app.costing_cutover c ON c.id = a.entity_id WHERE a.action = @a AND a.seq > @s", ("a", CutoverEvent), ("s", seq)));

        var after = await SettingsAsync(x.Admin);
        Assert.Equal("fifo", (string?)after["costingMethod"]);
        Assert.NotNull(after["costingSince"]);
        Assert.Null(after["pendingDraft"]);
        var effectiveAt = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT effective_at FROM app.costing_cutover"));
        Assert.Equal(effectiveAt.ToUniversalTime(), DateTimeOffset.Parse((string)after["costingSince"]!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime, TimeSpan.FromMilliseconds(1));
    }

    [Fact] // RC7 / SA4 consistency: after approval the rule value inventory.stock/costing_method in force equals the latest cut-over's method
    public async Task INV14_RC7_GivenApprovedSwitch_WhenRuleRead_ThenRuleValueMirrorsCutover()
    {
        var x = await CtxAsync(fx, "r16-set-rc7");
        await SwitchAsync(x, "fifo");
        var rule = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT v.value_text FROM rules.rule_set s JOIN rules.rule_value v ON v.org_id = s.org_id AND v.rule_set_id = s.id
            WHERE s.name = 'inventory.stock' AND s.org_id IS NOT NULL AND s.status = 'approved' AND v.rule_key = 'costing_method'
            ORDER BY s.version DESC LIMIT 1
            """));
        var latest = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT method FROM app.costing_cutover ORDER BY effective_at DESC, id DESC LIMIT 1"));
        Assert.Equal("fifo", latest);
        Assert.Equal(latest, rule);
    }

    [Theory] // INV-14-AC2: "lifo", "" (empty is not null: null keeps the method) and "standard" are 422 costing_method_invalid and nothing is stored (no draft version, no audit row)
    [InlineData("lifo")]
    [InlineData("")]
    [InlineData("standard")]
    public async Task INV14_AC2_GivenUnknownMethod_WhenDrafted_Then422AndNothingStored(string method)
    {
        var x = await CtxAsync(fx, "r16-set-bad");
        var versions = await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'inventory.stock' AND org_id IS NOT NULL");
        var seq = await MaxSeqAsync(fx, x.Org);

        await RefusedAsync(await DraftAsync(x.Admin, false, method), 422, "costing_method_invalid", $"draft method '{method}'");

        Assert.Equal(versions, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'inventory.stock' AND org_id IS NOT NULL"));
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, SettingsDrafted, seq));
    }

    [Fact] // negative floor: the PUT without a reason is 422 (existing rule) and a caller without inventory.administer is 403; nothing stored
    public async Task INV14_GivenMissingReasonOrNoAdminister_WhenDrafted_ThenRefused()
    {
        var x = await CtxAsync(fx, "r16-set-neg");
        await StatusAsync(await DraftAsync(x.Admin, false, "fifo", null), (HttpStatusCode)422, "draft without a reason");
        await StatusAsync(await DraftAsync(x.Admin, false, "fifo", "   "), (HttpStatusCode)422, "draft with a whitespace reason");
        var viewer = await x.RoleUserAsync(fx, "r16viewer", "inventory.view");
        await StatusAsync(await DraftAsync(viewer.Client, false, "fifo"), HttpStatusCode.Forbidden, "draft without inventory.administer");
        Assert.Null((await SettingsAsync(x.Admin))["pendingDraft"]);
        await StatusAsync(await viewer.Client.GetAsync(Cutovers), HttpStatusCode.OK, "inventory.view reads the history");
    }

    [Fact] // INV-14-AC2: on FIFO, a draft that keeps fifo (and changes the negative-stock setting) approved: no cut-over row, only the settings audit; costingMethod null keeps the method
    public async Task INV14_AC2_GivenFifo_WhenUnchangedMethodApproved_ThenNoCutover()
    {
        var x = await CtxAsync(fx, "r16-set-same");
        await SwitchAsync(x, "fifo");
        var rows = (await CutoverRowsAsync(fx, x.Org)).Count;

        var seq = await MaxSeqAsync(fx, x.Org);
        var same = await DraftOkAsync(x.Admin, "fifo", "Allow negative stock for shutdown week (QA)", allowNegativeStock: true);
        await OkAsync(await ApproveAsync(x.Admin2, same), "approve the unchanged method");
        var keep = await DraftOkAsync(x.Admin, null, "Back to no negative stock (QA)", allowNegativeStock: false);
        await OkAsync(await ApproveAsync(x.Admin2, keep), "approve with costingMethod null (keep)");

        Assert.Equal(rows, (await CutoverRowsAsync(fx, x.Org)).Count);
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, CutoverEvent, seq));
        Assert.Equal(2L, await AuditSinceAsync(fx, x.Org, SettingsApproved, seq));
        var st = await SettingsAsync(x.Admin);
        Assert.Equal("fifo", (string?)st["costingMethod"]);
        Assert.False((bool?)st["allowNegativeStock"]);
    }

    [Fact] // INV-14-AC2: Ana's first draft replaced by a newer one is 409 draft_not_pending on approval (no cut-over); the newer one is approved and writes one
    public async Task INV14_AC2_GivenReplacedDraft_WhenApproved_Then409DraftNotPending()
    {
        var x = await CtxAsync(fx, "r16-set-stale");
        var first = await DraftOkAsync(x.Admin, "fifo");
        var second = await DraftOkAsync(x.Admin, "fifo", "Second thoughts, same method (QA)");

        await RefusedAsync(await ApproveAsync(x.Admin2, first), 409, "draft_not_pending", "approve the replaced draft");
        Assert.Empty(await CutoverRowsAsync(fx, x.Org));
        await OkAsync(await ApproveAsync(x.Admin2, second), "approve the pending draft");
        Assert.Single(await CutoverRowsAsync(fx, x.Org));
    }

    [Fact] // INV-14-AC3 (not retroactive, SA4): a draft whose rule version is dated three days back (2026-12-01, fixed) approved now: effective_at is the approval time (DB clock), never the draft date; ledger rows posted before stay byte-identical
    public async Task INV14_AC3_GivenBackdatedDraft_WhenApproved_ThenEffectiveAtIsApprovalAndLedgerUntouched()
    {
        var x = await CtxAsync(fx, "r16-set-late");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 10m, x.Each, 4m);
        await ScrapOkAsync(fx, x, part, main, 2m);
        const string Ledger = "SELECT to_jsonb(t)::text FROM app.stock_transaction t";
        var hash = await HashAsync(fx, x.Org, Ledger);
        var count = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction");

        var draft = await DraftOkAsync(x.Admin, "fifo");
        // test setup (superuser): the draft's rule version is dated as if written three days before the approval
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.rule_set SET effective_from = DATE '2026-12-01', created_at = TIMESTAMPTZ '2026-12-01 09:00:00+00' WHERE id = @d", ("d", draft));
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.rule_value SET effective_from = DATE '2026-12-01' WHERE rule_set_id = @d", ("d", draft));
        var dbNow = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT now()"));
        await OkAsync(await ApproveAsync(x.Admin2, draft), "approve three days later");

        var effective = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT effective_at FROM app.costing_cutover"));
        Assert.True(effective.ToUniversalTime() >= dbNow.ToUniversalTime().AddSeconds(-5), $"effective_at {effective:O} is the approval time, not 2026-12-01");
        Assert.True(effective.ToUniversalTime() > new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc), $"effective_at {effective:O} is not the draft date");
        Assert.Equal(count, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction"));
        Assert.Equal(hash, await HashAsync(fx, x.Org, Ledger));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE costing_method = 'fifo'"));
    }

    [Fact] // INV-14-AC3 (tenant isolation): Beta reads /costing/cutovers and /settings: no Alpha cut-over, Beta stays on average with costingSince null
    public async Task INV14_AC3_GivenAlphaCutover_WhenBetaReads_ThenNothingAndAverage()
    {
        var alpha = await CtxAsync(fx, "r16-set-iso-a");
        var beta = await CtxAsync(fx, "r16-set-iso-b");
        await SwitchAsync(alpha, "fifo");
        var alphaRow = Id((await CutoverListAsync(alpha.Admin)).First());

        var list = await CutoverListAsync(beta.Admin);
        Assert.DoesNotContain(list, r => Id(r) == alphaRow);
        Assert.Empty(list);
        var st = await SettingsAsync(beta.Admin);
        Assert.Equal("average", (string?)st["costingMethod"]);
        Assert.Null(st["costingSince"]);
        Assert.Equal(0L, await fx.CountAsync(beta.Org, "SELECT count(*) FROM app.costing_cutover"));
    }

    [Fact] // spec 4.1 / G2: the history lists every switch newest first with from, to, who (approver name), the draft and the reason
    public async Task INV14_GivenTwoSwitches_WhenHistoryRead_ThenNewestFirstWithWhoFromToAndReason()
    {
        var x = await CtxAsync(fx, "r16-set-hist");
        var toFifo = await SwitchAsync(x, "fifo", "Move to FIFO for the new fiscal year (QA)");
        var toAvg = await SwitchAsync(x, "average", "Back to average after the audit (QA)");

        var list = await CutoverListAsync(x.Admin);
        Assert.Equal(2, list.Length);
        Assert.Equal(["average|fifo|" + toAvg, "fifo|average|" + toFifo], list.Select(r => $"{S(r, "method")}|{S(r, "previousMethod")}|{S(r, "draftId")}").ToList());
        Assert.Equal("Back to average after the audit (QA)", S(list[0], "reason"));
        Assert.Equal(x.O.Admin2Id.ToString(), S(list[0], "approvedBy"));
        Assert.Equal(x.O.Admin2Name, S(list[0], "approvedByName"));
        Assert.NotNull(list[0]["effectiveAt"]);
        Assert.Equal("average", (string?)(await SettingsAsync(x.Admin))["costingMethod"]);
    }

    [Fact] // spec 5: the two new GET routes refuse a signed-out caller (401) and a caller without inventory.view (403)
    public async Task INV14_GivenNoSessionOrNoView_WhenHistoryAndLayersRead_ThenRefused()
    {
        var x = await CtxAsync(fx, "r16-set-auth");
        var part = await PartAsync(x);
        using (var anon = fx.Api.CreateClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Cutovers)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(CostLayers(part))).StatusCode);
        }

        var none = await x.RoleUserAsync(fx, "r16noinv", "work_orders.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await none.Client.GetAsync(Cutovers)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.Client.GetAsync(CostLayers(part))).StatusCode);
    }
}
