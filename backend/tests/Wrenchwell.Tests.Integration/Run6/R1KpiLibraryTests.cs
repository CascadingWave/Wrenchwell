using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Machine = Wrenchwell.Tests.Integration.Infrastructure.R6;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, RPT-08 (KPI definition library): the 50 seeded definitions copied per organization (version 1, approved, the contract citation),
/// computed:false for every KPI without a calculator (never a zero), the version state table (draft, approve, reject, withdraw) with every
/// contract error code, a DIFFERENT approver (self-approval 409 kpi_self_approval, contract 5, over the AC's 403) and the server-computed
/// actions / disabledReason, effective date rules (never in the past at draft, 409 at approval when passed), one draft per KPI, immutable
/// parameters through a raw ww_app UPDATE (the guard trigger), the formula preview equal to the stored formula text of the version drafted
/// with the same parameters (O7: the displayed formula is the computed formula, for every seeded KPI too), the version in force by effective
/// date (K282: the replaced version is superseded at approval and bounded by effective_to) and the audit events with their payload.
/// Each test owns its organization (one draft per KPI is organization state). Red until R1 exists.
/// </summary>
public sealed class R1KpiLibraryTests(TestDatabase fx)
{
    private static readonly Regex CodeShape = new(@"^[a-z][a-z0-9_.]{2,59}$");

    private static JsonObject Kpi(JsonObject[] list, string code) =>
        list.SingleOrDefault(k => S(k, "code") == code) ?? throw new Xunit.Sdk.XunitException($"{code} is in the library");

    // ================================================================================================ AC1 seeded library

    [Fact] // RPT-08-AC1: the library lists the 50 seeded definitions once each (code shape), at version 1 with formula text, inclusion rules and time basis; computed true only for wo.backlog_open and wo.overdue_count; no pending draft, no target, and no value field anywhere
    public async Task RPT08_AC1_GivenUpgradedTenant_WhenLibraryRead_ThenFiftyDefinitionsAtVersionOne()
    {
        var c = await CtxAsync(fx, "lib-seed");
        var list = await KpiListAsync(c.Admin);

        Assert.Equal(SeededKpis, list.Length);
        var codes = list.Select(k => S(k, "code")!).ToList();
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.Matches(CodeShape, code));
        Assert.All(new[] { Backlog, Overdue, Compliance, Downtime, SlowMovers, PmCompliance }, code => Assert.Contains(code, codes));
        foreach (var k in list)
        {
            var code = S(k, "code");
            var current = k["current"] as JsonObject;
            Assert.True(current is not null && I(current, "versionNo") == 1, $"{code}: version 1 in force: {k.ToJsonString()}");
            Assert.False(string.IsNullOrWhiteSpace(S(current, "formulaText")), $"{code}: formula text");
            Assert.False(string.IsNullOrWhiteSpace(S(current, "inclusionRules")), $"{code}: inclusion rules");
            Assert.False(string.IsNullOrWhiteSpace(S(current, "timeBasis")), $"{code}: time basis");
            Assert.Equal(Citation, S(current, "citation"));
            Assert.Equal(!Deferred.Contains(code ?? string.Empty), B(k, "computed")); // K308: every non-deferred KPI computes since R2
            Assert.Null(k["pendingDraft"]);
            Assert.Null(k["target"]);
        }

        Assert.DoesNotContain("value", list.SelectMany(k => Inv.AllKeys(k)));
    }

    [Fact] // RPT-08-AC1 (database): each organization holds its own 50 kpi_definition rows (UUIDv7, platform_default) each with exactly one approved version 1 carrying the citation; two organizations share codes, never ids
    public async Task RPT08_AC1_GivenTwoOrganizations_WhenLibraryRowsRead_ThenCopiedPerOrganization()
    {
        var a = await CtxAsync(fx, "lib-copy-a");
        var b = await CtxAsync(fx, "lib-copy-b");
        foreach (var org in new[] { a.Org, b.Org })
        {
            Assert.Equal((long)SeededKpis, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition WHERE platform_default AND uuid_extract_version(id) = 7"));
            Assert.Equal(0L, await fx.CountAsync(org, """
                SELECT count(*) FROM app.kpi_definition d
                WHERE (SELECT count(*) FROM app.kpi_definition_version v WHERE v.org_id = d.org_id AND v.kpi_definition_id = d.id AND v.version_no = 1 AND v.status = 'approved' AND v.citation = @c) <> 1
                """, ("c", Citation)));
        }

        var aIds = await fx.AsAppAsync(a.Org, cn => Sql.RowsAsync(cn, "SELECT id::text FROM app.kpi_definition"));
        var bIds = await fx.AsAppAsync(b.Org, cn => Sql.RowsAsync(cn, "SELECT id::text FROM app.kpi_definition"));
        Assert.Empty(aIds.Intersect(bIds));
        Assert.Equal(await fx.AsAppAsync(a.Org, cn => Sql.RowsAsync(cn, "SELECT code FROM app.kpi_definition ORDER BY code")),
            await fx.AsAppAsync(b.Org, cn => Sql.RowsAsync(cn, "SELECT code FROM app.kpi_definition ORDER BY code")));
    }

    [Fact] // RPT-08 (contract 5): ?family=work lists only work KPIs (backlog among them); a definition answers its versions; an unknown code is 404 with the missing-record body
    public async Task RPT08_GivenLibrary_WhenFilteredAndDefinitionRead_ThenFamilyOnlyAndUnknown404()
    {
        var c = await CtxAsync(fx, "lib-seed");
        var work = await KpiListAsync(c.Admin, "?family=work");
        Assert.Contains(work, k => S(k, "code") == Backlog);
        Assert.All(work, k => Assert.Equal("work", S(k, "family")));
        Assert.True(work.Length < SeededKpis, "the filter narrows the list");

        var def = await KpiOkAsync(c.Admin, Backlog);
        Assert.Equal(Backlog, S(def, "code"));
        var v1 = VersionOf(def, 1);
        Assert.True(Is(S(v1, "status"), "approved"), v1.ToJsonString());
        Assert.Empty(Inv.Items(v1["actions"])); // nothing to approve, reject or withdraw on an approved version

        var unknown = await Inv.NotFoundBodyAsync(await KpiAsync(c.Admin, "wo.no_such_kpi"), "unknown code");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await KpiAsync(c.Admin, "zz.no_such_kpi"), "another unknown code"));
        Assert.Equal(HttpStatusCode.NotFound, (await DraftAsync(c.Admin, "wo.no_such_kpi", new JsonObject(), (await TodayAsync(fx, c.Org)).AddDays(3))).StatusCode);
    }

    // ================================================================================================ O7 displayed formula = computed formula

    [Fact] // RPT-08 / O7 (PmKpi.FormulaText pattern): for EVERY seeded KPI the preview of its version-1 parameters equals the stored formula text of version 1 (the client never builds formula text)
    public async Task RPT08_O7_GivenEverySeededKpi_WhenVersionOneParametersPreviewed_ThenEqualsStoredFormulaText()
    {
        var c = await CtxAsync(fx, "lib-seed");
        var stored = (await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, """
            SELECT d.code, v.formula_text FROM app.kpi_definition d JOIN app.kpi_definition_version v ON v.org_id = d.org_id AND v.kpi_definition_id = d.id AND v.version_no = 1
            ORDER BY d.code
            """))).Select(r => r.Split('|', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        Assert.Equal(SeededKpis, stored.Count);

        var mismatches = new List<string>();
        foreach (var (code, text) in stored)
        {
            var preview = await Inv.OkAsync(await PreviewAsync(c.Admin, code, await ParamsAsync(c.Admin, code)), $"preview {code}");
            if (S(preview, "formulaText") != text) mismatches.Add($"{code}: stored '{text}' preview '{S(preview, "formulaText")}'");
        }

        Assert.True(mismatches.Count == 0, "displayed formula differs from the computed formula: " + string.Join(" | ", mismatches));
    }

    [Fact] // RPT-08-AC2 / O7: the preview of grace 2 names the 2 days; the draft with the same parameters stores exactly the previewed text (API and database); an invalid parameter set previews as 422 kpi_parameter_invalid with a field error
    public async Task RPT08_AC2_O7_GivenGraceTwo_WhenPreviewedThenDrafted_ThenStoredTextEqualsPreview()
    {
        var c = await CtxAsync(fx, "lib-preview");
        var today = await TodayAsync(fx, c.Org);
        var p = await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2);

        var preview = await Inv.OkAsync(await PreviewAsync(c.Admin, Overdue, p), "preview grace 2");
        var text = S(preview, "formulaText")!;
        Assert.Contains("2", text, StringComparison.Ordinal);
        Assert.NotEqual(S(VersionOf(await KpiOkAsync(c.Admin, Overdue), 1), "formulaText"), text);
        Assert.False(string.IsNullOrWhiteSpace(S(preview, "inclusionRules")));
        Assert.False(string.IsNullOrWhiteSpace(S(preview, "timeBasis")));

        var draft = await DraftOkAsync(c.Admin, Overdue, p, today.AddDays(14));
        Assert.Equal(text, S(draft, "formulaText"));
        Assert.Equal(text, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, """
            SELECT v.formula_text FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.version_no = 2
            """, ("c", Overdue))));

        var bad = await Inv.RefusedAsync(await PreviewAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", -1)), 422, ParameterInvalid, "negative grace previewed");
        Assert.True(bad["errors"] is JsonObject e && e.Any(kv => kv.Key.StartsWith("parameters.", StringComparison.Ordinal)), $"errors keyed parameters.<name>: {bad.ToJsonString()}");
    }

    // ================================================================================================ AC2 draft (KV1) and its refusals

    [Fact] // RPT-08-AC2: an administrator drafts v2 (grace 2, effective in 14 days): 201 Draft; v1 stays in force; the library row shows the pending draft by its drafter; reporting.kpi.version_drafted carries code, version, parameters, effective date and kind created; the drafted-pending notice reaches the other approver
    public async Task RPT08_AC2_GivenAdministrator_WhenDraftingVersionTwo_ThenDraftAuditedAndVersionOneInForce()
    {
        var c = await CtxAsync(fx, "lib-draft");
        var today = await TodayAsync(fx, c.Org);
        var eff = today.AddDays(14);
        var seq = await SeqAsync(fx, c.Org);

        var draft = await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), eff);

        Assert.Equal(2, I(draft, "versionNo"));
        Assert.True(Is(S(draft, "status"), "draft"), draft.ToJsonString());
        Assert.Equal(Day(eff), S(draft, "effectiveFrom"));
        Assert.Equal(["1|approved", "2|draft"], (await VersionRowsAsync(fx, c.Org, Overdue)).Select(r => string.Join('|', r.Split('|').Take(2))).ToList());

        var row = Kpi(await KpiListAsync(c.Admin), Overdue);
        Assert.Equal(1, I(row["current"], "versionNo"));
        Assert.Equal(2, I(row["pendingDraft"], "versionNo"));
        Assert.Equal(c.AdminId.ToString(), S(row["pendingDraft"], "createdBy"));
        Assert.Contains(await KpiListAsync(c.Admin, "?pending=true"), k => S(k, "code") == Overdue);
        Assert.DoesNotContain(await KpiListAsync(c.Admin, "?pending=true"), k => S(k, "code") == Backlog);

        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, VersionDrafted, seq));
        var payload = await AuditTextAsync(fx, c.Org, VersionDrafted, seq);
        foreach (var part in new[] { Overdue, "grace_days", Day(eff), "created" }) Assert.Contains(part, payload, StringComparison.Ordinal);
        Assert.True(await Inv.NoticesAsync(fx, c.Org, "kpi_draft_pending") >= 1, "the other approve holders are told a draft is pending (contract 4)");
    }

    [Fact] // RPT-08-AC2 / contract 5 refusals: a past effective date 422 kpi_effective_date_past; no change reason 422 kpi_change_reason_required; the in-force parameters 422 kpi_no_change; grace 61 422 kpi_parameter_invalid (parameters.grace_days); a second draft 409 kpi_draft_exists; nothing stored by any refusal
    public async Task RPT08_AC2_GivenInvalidDrafts_WhenSaved_ThenEachRefusedWithItsCodeAndNothingStored()
    {
        var c = await CtxAsync(fx, "lib-refuse");
        var today = await TodayAsync(fx, c.Org);
        var two = await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2);

        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, two, today.AddDays(-1)), 422, EffectivePast, "effective yesterday");
        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, two, today.AddDays(5), changeReason: null), 422, ChangeReasonRequired, "no change reason");
        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsAsync(c.Admin, Overdue), today.AddDays(5)), 422, NoChange, "the in-force parameters");
        var bound = await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 61), today.AddDays(5)), 422, ParameterInvalid, "grace 61");
        Assert.True(bound["errors"]?["parameters.grace_days"] is not null, $"the bound names parameters.grace_days: {bound.ToJsonString()}");
        Assert.Equal(1L, await VersionCountAsync(fx, c.Org, Overdue));

        await DraftOkAsync(c.Admin, Overdue, two, today); // today is not in the past
        await Inv.RefusedAsync(await DraftAsync(c.Admin2, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 3), today.AddDays(5)), 409, DraftExists, "a second draft");
        Assert.Equal(2L, await VersionCountAsync(fx, c.Org, Overdue));
    }

    // ================================================================================================ AC3 different approver (KV3, KV4)

    [Fact] // RPT-08-AC3 / AC10 / contract 5: the drafter's view of the draft offers withdraw only, disabledReason "You drafted this version", and its approve is 409 kpi_self_approval; the second administrator is offered approve and reject, approves; v2 approved by them, v1 superseded (replaced) at approval with effective_to the day before (K282); approved and superseded are audited (old and new parameters); a stale rowVersion is 412 and approving again 409 kpi_version_not_draft
    public async Task RPT08_AC3_GivenDraft_WhenSameThenDifferentAdministratorApproves_ThenSelfRefusedOtherApproved()
    {
        var c = await CtxAsync(fx, "lib-approve");
        var today = await TodayAsync(fx, c.Org);
        var eff = today.AddDays(14);
        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), eff);

        var mine = VersionOf(await KpiOkAsync(c.Admin, Overdue), 2);
        var mineActionText = mine["actions"]?.ToJsonString() ?? "[]";
        Assert.DoesNotContain("\"approve\"", mineActionText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reject\"", mineActionText, StringComparison.Ordinal);
        Assert.Contains("\"withdraw\"", mineActionText, StringComparison.Ordinal);
        Assert.Equal("You drafted this version", S(mine, "disabledReason"));

        var theirs = VersionOf(await KpiOkAsync(c.Admin2, Overdue), 2);
        var theirText = theirs["actions"]?.ToJsonString() ?? "[]";
        Assert.Contains("\"approve\"", theirText, StringComparison.Ordinal);
        Assert.Contains("\"reject\"", theirText, StringComparison.Ordinal);
        Assert.Null(S(theirs, "disabledReason"));

        await Inv.RefusedAsync(await ApproveAsync(c.Admin, Overdue, 2), 409, SelfApproval, "the drafter approves");
        Assert.True(Is(S(VersionOf(await KpiOkAsync(c.Admin, Overdue), 2), "status"), "draft"));

        var rv = await RowVersionAsync(c.Admin2, Overdue, 2);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await ApproveAsync(c.Admin2, Overdue, 2, rv + 7)).StatusCode);

        var seq = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await ApproveAsync(c.Admin2, Overdue, 2, rv), "a different administrator approves");

        var rows = await VersionRowsAsync(fx, c.Org, Overdue);
        Assert.Equal($"1|superseded|{(await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT effective_from::text FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id WHERE d.code = @c AND v.version_no = 1", ("c", Overdue))))}|{Day(eff.AddDays(-1))}|replaced", rows[0]);
        Assert.Equal($"2|approved|{Day(eff)}|null|null", rows[1]);
        Assert.Equal(c.Admin2Id.ToString(), await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, """
            SELECT v.approved_by::text FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id WHERE d.code = @c AND v.version_no = 2
            """, ("c", Overdue))));

        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, VersionApproved, seq));
        var approved = await AuditTextAsync(fx, c.Org, VersionApproved, seq);
        Assert.Contains("grace_days", approved, StringComparison.Ordinal);
        Assert.Matches(@"grace_days""?\s*:\s*0", approved);
        Assert.Matches(@"grace_days""?\s*:\s*2", approved);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, VersionSuperseded, seq));
        Assert.Contains("replaced", await AuditTextAsync(fx, c.Org, VersionSuperseded, seq), StringComparison.Ordinal);

        await Inv.RefusedAsync(await ApproveAsync(c.Admin2, Overdue, 2), 409, NotDraft, "approving an approved version");
    }

    [Fact] // RPT-08 version in force (contract 5, K282): after v2 (effective in 14 days) is approved the library still shows v1 in force today; in force on a date = effective_from <= D <= effective_to, so v1 rules the day before the effective date and v2 rules from it
    public async Task RPT08_GivenFutureVersionApproved_WhenInForceRead_ThenByEffectiveDatesNotStatus()
    {
        var c = await CtxAsync(fx, "lib-inforce");
        var eff = (await TodayAsync(fx, c.Org)).AddDays(14);
        await DraftAndApproveAsync(c, Overdue, "grace_days", 2, eff);

        Assert.Equal(1, I(Kpi(await KpiListAsync(c.Admin), Overdue)["current"], "versionNo"));
        const string inForce = """
            SELECT v.version_no FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.status IN ('approved', 'superseded') AND coalesce(v.superseded_reason, 'replaced') = 'replaced'
              AND v.effective_from <= @d AND (v.effective_to IS NULL OR v.effective_to >= @d)
            """;
        Assert.Equal(1, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<int>(cn, inForce, ("c", Overdue), ("d", eff.AddDays(-1)))));
        Assert.Equal(2, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<int>(cn, inForce, ("c", Overdue), ("d", eff))));
    }

    [Fact] // RPT-08 KV3 guard: a draft whose effective date has passed by approval time is refused 409 kpi_effective_date_passed (redate by a new draft); nothing changes
    public async Task RPT08_KV3_GivenDraftWhoseDatePassed_WhenApproved_Then409EffectiveDatePassed()
    {
        var c = await CtxAsync(fx, "lib-passed");
        var today = await TodayAsync(fx, c.Org);
        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 1), today);
        var v2 = await VersionIdAsync(fx, c.Org, Overdue, 2);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @d WHERE id = @id", ("d", today.AddDays(-1)), ("id", v2)); // RQ7 setup: time passes

        await Inv.RefusedAsync(await ApproveAsync(c.Admin2, Overdue, 2), 409, EffectivePassed, "approve a past-dated draft");
        Assert.Equal("draft", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT status FROM app.kpi_definition_version WHERE id = @id", ("id", v2))));
    }

    // ================================================================================================ reject and withdraw (KV5)

    [Fact] // RPT-08 KV5 / contract 5: the drafter cannot reject their own draft (409 kpi_self_approval); the second administrator rejects with a reason: superseded (rejected) with the note, audited with kind rejected and the reason; a new draft may follow; the drafter withdraws it: superseded (discarded), audited; a reason under 3 characters is 422
    public async Task RPT08_KV5_GivenDrafts_WhenRejectedAndWithdrawn_ThenSupersededWithReasonAndRedraftAllowed()
    {
        var c = await CtxAsync(fx, "lib-reject");
        var today = await TodayAsync(fx, c.Org);
        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), today.AddDays(7));

        await Inv.RefusedAsync(await RejectAsync(c.Admin, Overdue, 2), 409, SelfApproval, "the drafter rejects");
        Assert.Equal((HttpStatusCode)422, (await RejectAsync(c.Admin2, Overdue, 2, "no")).StatusCode);
        var seq = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await RejectAsync(c.Admin2, Overdue, 2, "Grace window not agreed (QA)"), "reject");

        Assert.Equal("superseded|rejected|Grace window not agreed (QA)", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, """
            SELECT v.status || '|' || v.superseded_reason || '|' || v.superseded_note FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.version_no = 2
            """, ("c", Overdue))));
        var rejected = await AuditTextAsync(fx, c.Org, VersionSuperseded, seq);
        Assert.Contains("rejected", rejected, StringComparison.Ordinal);
        Assert.Contains("Grace window not agreed (QA)", rejected, StringComparison.Ordinal);
        Assert.True(Is(S(VersionOf(await KpiOkAsync(c.Admin, Overdue), 2), "status"), "superseded"), "v2 reads superseded");

        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 3), today.AddDays(7));
        Assert.Equal((HttpStatusCode)422, (await WithdrawAsync(c.Admin, Overdue, 3, "no")).StatusCode);
        var seq2 = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await WithdrawAsync(c.Admin, Overdue, 3), "the drafter withdraws");
        Assert.EndsWith("|superseded|" + Day(today.AddDays(7)) + "|null|discarded", (await VersionRowsAsync(fx, c.Org, Overdue))[2], StringComparison.Ordinal);
        Assert.Contains("discarded", await AuditTextAsync(fx, c.Org, VersionSuperseded, seq2), StringComparison.Ordinal);
        Assert.Equal(1, I(Kpi(await KpiListAsync(c.Admin), Overdue)["current"], "versionNo"));
        Assert.Null(Kpi(await KpiListAsync(c.Admin), Overdue)["pendingDraft"]);
        await Inv.RefusedAsync(await ApproveAsync(c.Admin2, Overdue, 3), 409, NotDraft, "approving a withdrawn draft");
    }

    // ================================================================================================ AC5 immutability at the database floor

    [Fact] // RPT-08-AC5 / A4: as ww_app, an UPDATE of an approved version's parameters, formula text, effective date or version number raises the guard (WW...), approved -> draft is refused (WW...), a kpi_definition code change is refused, DELETE of either table is 42501; the row is unchanged
    public async Task RPT08_AC5_GivenApprovedVersion_WhenRawUpdateOrDeleteAsApp_ThenRefused()
    {
        var c = await CtxAsync(fx, "lib-immutable");
        var v1 = await VersionIdAsync(fx, c.Org, Overdue, 1);
        var before = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(v)::text FROM app.kpi_definition_version v WHERE id = @id", ("id", v1)));

        foreach (var set in new[] { "parameters = '{\"grace_days\": 9}'::jsonb", "formula_text = formula_text || ' (edited)'", "effective_from = effective_from + 1", "version_no = 99", "status = 'draft'" })
        {
            var ex = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, $"UPDATE app.kpi_definition_version SET {set}, row_version = row_version + 1 WHERE id = @id", ("id", v1)));
            Assert.True(ex.SqlState is ['W', 'W', ..], $"SET {set}: expected the guard (WW002/WW003), got {ex.SqlState} {ex.MessageText}");
        }

        var codeEx = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, "UPDATE app.kpi_definition SET code = 'wo.renamed', row_version = row_version + 1 WHERE code = @c", ("c", Overdue)));
        Assert.StartsWith("WW", codeEx.SqlState, StringComparison.Ordinal);
        foreach (var t in new[] { "kpi_definition_version", "kpi_definition" })
        {
            var del = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, $"DELETE FROM app.{t}"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, del.SqlState);
        }

        Assert.Equal(before, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(v)::text FROM app.kpi_definition_version v WHERE id = @id", ("id", v1))));
    }

    // ================================================================================================ AC7 permissions and API keys

    [Fact] // RPT-08-AC7 / A4: reports.view only (Technician), reports.create (Planner) and reports.view+export (Auditor) cannot draft (403); Planner and Auditor cannot approve another's draft (403); a key with reports.view reads the definition and cannot draft (403); nothing stored
    public async Task RPT08_AC7_GivenNonAdministratorsAndKey_WhenDraftingOrApproving_Then403AndNothingStored()
    {
        var c = await CtxAsync(fx, "lib-perm");
        var today = await TodayAsync(fx, c.Org);
        var two = await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2);
        var tech = await c.BaselineAsync(fx, "libtec", BaselineRoles.Technician);
        var planner = await c.BaselineAsync(fx, "libpln", BaselineRoles.Planner);
        var auditor = await c.BaselineAsync(fx, "libaud", BaselineRoles.Auditor);

        foreach (var u in new[] { tech, planner, auditor })
            Assert.Equal(HttpStatusCode.Forbidden, (await DraftAsync(u.Client, Overdue, two, today.AddDays(5))).StatusCode);
        Assert.Equal(1L, await VersionCountAsync(fx, c.Org, Overdue));

        await DraftOkAsync(c.Admin, Overdue, two, today.AddDays(5));
        foreach (var u in new[] { planner, auditor })
            Assert.Equal(HttpStatusCode.Forbidden, (await WriteAsync(u.Client, $"{Kpis}/{Overdue}/versions/2/approve", new { rowVersion = 1 })).StatusCode);
        Assert.Equal(["1|approved", "2|draft"], (await VersionRowsAsync(fx, c.Org, Overdue)).Select(r => string.Join('|', r.Split('|').Take(2))).ToList());

        var account = await Machine.ServiceAccountAsync(c.Admin, c.AdminId, "Library reader " + Guid.NewGuid().ToString("N")[..6], "reports.view");
        var key = (string)(await Machine.KeyAsync(c.Admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "reports.view"))["key"]!;
        using var http = Machine.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{Kpis}/{Backlog}")).StatusCode);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Kpis}/{Backlog}/versions")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { parameters = await ParamsAsync(c.Admin, Backlog), effectiveFrom = Day(today.AddDays(5)), changeReason = "Key tries to draft (QA)" }),
        };
        req.Headers.Add(OpHeader, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(req)).StatusCode);
        Assert.Equal(1L, await VersionCountAsync(fx, c.Org, Backlog));
    }

    // ================================================================================================ AC9 PM compliance one truth

    [Fact] // RPT-08-AC9 / C-12: the library row for pm.compliance shows the same formula text as the PM KPI definition in force (Scheduling's saved FormulaText); no second parameter set is stored (the parameters hold the pointer only)
    public async Task RPT08_AC9_GivenPmKpiDefinition_WhenLibraryRowRead_ThenSameFormulaText()
    {
        var c = await CtxAsync(fx, "lib-pm");
        var today = await TodayAsync(fx, c.Org);
        var pm = Inv.Items((await Inv.OkAsync(await c.Admin.GetAsync("/api/v1/scheduling/pm/kpi-definitions"), "PM KPI definitions"))["items"]);
        Assert.NotEmpty(pm);
        var inForce = pm.Where(v => DateOnly.Parse(S(v, "effectiveFrom")!, System.Globalization.CultureInfo.InvariantCulture) <= today).MaxBy(v => I(v, "version")) ?? pm.MinBy(v => I(v, "version"))!;

        var row = Kpi(await KpiListAsync(c.Admin), PmCompliance);
        Assert.Equal(S(inForce, "formulaText"), S(row["current"], "formulaText"));
        var parameters = await ParamsAsync(c.Admin, PmCompliance);
        Assert.DoesNotContain(parameters, kv => kv.Key.Contains("grace", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith("count_", StringComparison.Ordinal));
    }
}
