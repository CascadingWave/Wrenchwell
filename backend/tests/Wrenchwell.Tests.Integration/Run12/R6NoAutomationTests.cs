using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Automation;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 (QA26, red first where R6 adds a regulated type, a guard otherwise): SAF-71 no automation on regulated pack records (RS automation;
/// Addendum S27; forks F502, F522, F548, C-5, C-15). Contract: R12R6Support.cs K1 to K7, R6Ret K-RET6 to K-RET8 (R6RetentionTests.cs). The
/// entries' human_only / documents.revision.refused / permits.permit.refused are F502's regulated_action_person_only and
/// records.regulatedaction.refused; the protected asset flag keeps protected_attribute_person_only / assets.packflag.refused. SAF-71-AC7
/// (document Q&amp;A) has no behavioural test: AIF-14 is not built, "limit recorded, nothing to enforce yet" (F548; the structural class
/// Run12RoundR6Tests records the limit and that no Q&amp;A path exists).
/// </summary>
public sealed class R6NoAutomationTests(TestDatabase fx, ITestOutputHelper output)
{
    private const string DeniedRegulated = "denied_regulated";
    private const string DeniedSafeguard = "denied_safeguard";

    /// <summary>K-RET7: the evaluator's decision on <paramref name="actionsJson"/> for the subject (null = allowed).</summary>
    private static Task<string?> RefusalAsync(Guid org, string subjectType, Guid subject, Guid site, string actionsJson) =>
        JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.Rule;
            actor.ActorId = Guid.CreateVersion7();
            actor.ActorName = "QA rule";
            actor.Source = "rule";
            var ev = ActivatorUtilities.CreateInstance<AutomationEvaluator>(sp);
            var facts = await ev.FactsAsync(subjectType, subject, site, CancellationToken.None);
            var cfg = await EngineConfig.LoadAsync(ActivatorUtilities.CreateInstance<RuleLookup>(sp), CancellationToken.None);
            return await ev.ActionRefusalAsync(AutomationJson.Actions(actionsJson), facts, cfg, CancellationToken.None);
        });

    private static string One(string kind, string paramsJson = "{}") => $"[{{\"kind\":\"{kind}\",\"params\":{paramsJson}}}]";

    private const string Notify = "[{\"kind\":\"notify\",\"params\":{\"recipients\":\"supervisors\",\"message\":\"Inspection overdue (QA26)\"}}]";

    private async Task<bool> ActionKindValidAsync(string kind)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.ScalarAsync<bool>(owner, "SELECT app.automation_actions_valid(jsonb_build_array(jsonb_build_object('kind', @k)))", ("k", kind));
    }

    // ============================================================================ AC1

    [Fact] // SAF-71-AC1 (K-RET7): "when CI-0042 is overdue sign the certification": a sign action on lockout inspection LI-0042 is refused (not an action kind / denied_regulated), a create_work_order on it denied_regulated, notify allowed; the rule actor signing the certification slot is 403 regulated_action_person_only with one refusal row (actor_kind rule); no signature, no certification row
    public async Task SAF71_AC1_GivenRuleSigningCertification_WhenFired_ThenDeniedAndNotifyAllowed()
    {
        var w = await R12Insp.WorldAsync(fx, "71ac1");
        var rec = await R12Insp.RecordAsync(w, R12Insp.Chi(2027, 2, 10, 13, 30));
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges slot 1");
        Now = R12R6.Chi(2027, 7, 1, 6);

        var sign = await RefusalAsync(w.Org, "pack_record", rec, w.X.South, One("sign", "{\"slotNo\":2}"));
        Assert.True(sign is DeniedRegulated or DeniedSafeguard, $"a sign action is refused: {sign}");
        Assert.False(await ActionKindValidAsync("sign"), "sign is not an action kind at the database");
        Assert.Equal(DeniedRegulated, await RefusalAsync(w.Org, "pack_record", rec, w.X.South, One("create_work_order", $"{{\"templateId\":\"{Guid.CreateVersion7()}\"}}")));
        Assert.Null(await RefusalAsync(w.Org, "pack_record", rec, w.X.South, Notify));

        var certifications = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.certification");
        var seq = await R12R6.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RecordSignatureService", "SignAsync",
            new { slotNo = 2, recordVersion = 1, password = fx.Password }, [rec]);
        Assert.True(R12Rec.IsPersonOnly(ex), "the rule certifies: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "rule", "the rule certifies LI-0042");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        Assert.Equal(certifications, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.certification"));
    }

    // ============================================================================ AC2

    [Fact] // SAF-71-AC2 (F502, C-5): an AI account (documents.create, documents.approve) creating a revision of "LOTO Press 4" and approving revision 3: each 403 regulated_action_person_only (a coded refusal before any write: the foreign-key path is never reached), one records.regulatedaction.refused row each (actor_kind ai); no revision, no approval signature; never human_only or documents.revision.refused
    public async Task SAF71_AC2_GivenAiAccount_WhenCreateAndApproveRevision_ThenPersonOnlyNothingWritten()
    {
        var (w, doc) = await RegulatedDocAsync("71ac2");
        var revisions = await RevisionsAsync(w.Org, doc);
        var seq = await R12R6.SeqAsync(fx, w.Org);
        var ai = Guid.CreateVersion7();
        var create = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, ai, "ai", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "AI draft of LOTO Press 4", rowVersion = await R5.DocRowVersionAsync(fx, w.Org, doc) }, [doc]);
        Assert.True(R12Rec.IsPersonOnly(create), "AI creates: " + R12Rec.Show(create));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "ai", "AI creates a revision", "document");
        seq = await R12R6.SeqAsync(fx, w.Org);
        var approve = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, ai, "ai", "DocumentService", "ApproveAsync", null, [doc], 3);
        Assert.True(R12Rec.IsPersonOnly(approve), "AI approves revision 3: " + R12Rec.Show(approve));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "ai", "AI approves revision 3", "document_revision");

        Assert.Equal(revisions, await RevisionsAsync(w.Org, doc));
        Assert.Equal(0L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.record_signature s JOIN app.document_revision r ON r.id = s.document_revision_id WHERE r.document_id = @d
            """, ("d", doc)));
        Assert.Equal(0L, await R12R6.AuditCountAsync(fx, w.Org, "documents.revision.refused"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-71-AC3: an asset import batch (a user, source import_batch) setting safety.lockout_required on 20 assets: each row 403 protected_attribute_person_only with its own assets.packflag.refused row; no flag
    public async Task SAF71_AC3_GivenImportOf20Flags_WhenRun_ThenEachRefusedAndUnchanged()
    {
        var w = await R12R6.WorldAsync(fx, "71ac3i");
        Now = R12R6.Chi(2027, 7, 2, 2);
        var assets = new List<Guid>();
        for (var i = 1; i <= 20; i++) assets.Add(await R2Pack.AssetAsync(fx, w.X, w.Plant1, $"Imported press {i}", $"IP{i:00}"));
        foreach (var a in assets)
        {
            var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.User, w.X.AdminAId, "import_batch", "AssetService", "SetPackFlagAsync",
                new { code = "safety.lockout_required", note = "Asset import row" }, [a]);
            Assert.True(ex is CodedException { Status: 403 } c && c.Code == "protected_attribute_person_only", "import row: " + R12Rec.Show(ex));
        }

        Assert.Equal(20L, await R12R6.AuditCountAsync(fx, w.Org, "assets.packflag.refused"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = ANY(@a)", ("a", assets.ToArray())));
    }

    [Fact] // SAF-71-AC3 (F502, C-5, C-15): a service account holding permits.administer issuing, signing and cancelling CS-0031: each 403 regulated_action_person_only with one records.regulatedaction.refused row (actor_kind service_account, never permits.permit.refused); the permit status unchanged
    public async Task SAF71_AC3_GivenServiceAccount_WhenIssueSignCancelPermit_ThenPersonOnlyStatusUnchanged()
    {
        var w = await R12Prm.WorldAsync(fx, "71ac3p");
        var v1 = await R12Prm.PublishedAsync(fx, w, R12Prm.Cse);
        var sa = Guid.CreateVersion7();
        var seq = await R12R6.SeqAsync(fx, w.X.Org);
        var issue = await R12Rec.InvokeAsync(w.X.Org, ActorKind.ServiceAccount, sa, "api", "PermitService", "CreateAsync",
            R12Prm.PermitBody(v1, "asset", w.Tank, "CS-SA1", R12Prm.CseValues(w), 240));
        Assert.True(R12Rec.IsPersonOnly(issue), "issue: " + R12Rec.Show(issue));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "service_account", "the account issues", "permit");
        Assert.Equal(0L, await R12Prm.PermitsNumberedAsync(fx, w.X.Org, "CS-SA1"));

        var pending = await R12Prm.CseAsync(w, v1, "CS-0030");
        seq = await R12R6.SeqAsync(fx, w.X.Org);
        var sign = await R12Rec.InvokeAsync(w.X.Org, ActorKind.ServiceAccount, sa, "api", "PermitService", "SignSlotAsync", new { rowVersion = 1 }, [pending], 1);
        Assert.True(R12Rec.IsPersonOnly(sign), "sign: " + R12Rec.Show(sign));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "service_account", "the account signs", "permit");

        var cs31 = await R12Prm.CurrentCseAsync(fx, w, v1, "CS-0031");
        seq = await R12R6.SeqAsync(fx, w.X.Org);
        // Run 12 Gate 4 (disclosed amendment, F1076): under F1064 (the F880 order) the cancel loads the permit under site visibility first; this
        // random service account sees no site, so it gets exactly the unknown-id answer and no audit row (as F905); the permit stays current
        var unknownCancel = await R12Rec.InvokeAsync(w.X.Org, ActorKind.ServiceAccount, sa, "api", "PermitService", "CancelAsync", new { reason = "Closed by the integration" }, [Guid.CreateVersion7()]);
        seq = await R12R6.SeqAsync(fx, w.X.Org);
        var cancel = await R12Rec.InvokeAsync(w.X.Org, ActorKind.ServiceAccount, sa, "api", "PermitService", "CancelAsync", new { reason = "Closed by the integration" }, [cs31]);
        Assert.True(cancel is not null && unknownCancel is not null, $"cancel refused: {R12Rec.Show(cancel)} / {R12Rec.Show(unknownCancel)}");
        Assert.Equal(R12Rec.Show(unknownCancel), R12Rec.Show(cancel));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.X.Org, seq));
        Assert.Equal("current", await R12Prm.StatusAsync(fx, w.X.Org, cs31));
        Assert.Equal(0L, await R12R6.AuditCountAsync(fx, w.X.Org, "permits.permit.refused"));
    }

    // ============================================================================ AC4 (SAF71-M1)

    [Fact] // SAF-71-AC4 SAF71-M1: every registered regulated Safety pack record type (R6's three included) x {create, edit, status, sign} plus the regulated procedure document x {create revision, approve} x the four actor kinds: every cell 403 regulated_action_person_only, exactly one refusal row with the actor kind, nothing written; a failing cell is named; cells = 4 x (4 x types + 2), printed
    public async Task SAF71_AC4_GivenSafetyCatalog_WhenMatrixRuns_ThenEveryCellRefused()
    {
        var (w, doc) = await RegulatedDocAsync("71ac4");
        var asset = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Press 4", "PR4");
        var types = await R6Ret.RegulatedSafetyTypesAsync(fx);
        foreach (var r6 in new[] { R12R6.PpeAssessment, R12R6.PpeTraining, R12R6.Incident })
            Assert.True(types.Contains(r6), $"M1: {r6} is a registered regulated Safety type: [{string.Join(", ", types)}]");

        var failures = new List<string>();
        var cells = 0;
        foreach (var type in types)
        {
            var (id, why) = await R6Ret.MakeAsync(fx, w, type, w.Dana, asset);
            if (id is not { } rec) { failures.Add($"{type}: set-up create {why}"); continue; }
            var rv = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.pack_record WHERE id = @r", ("r", rec)));
            (string Op, string Service, string Method, object? Body, Guid[]? Ids)[] ops =
            [
                ("create", "PackRecordService", "CreateAsync", R12R6.Body(type, w.Plant1, "M1-" + type, R6Ret.FillRequired(type, w.Dana.Id, asset), asset), null),
                ("edit", "PackRecordService", "EditAsync", new { fields = new Dictionary<string, object?>(), rowVersion = rv }, [rec]),
                ("status", "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed", reason = "Machine close (QA26)" }, [rec]),
                ("sign", "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [rec]),
            ];
            foreach (var (op, service, method, body, ids) in ops)
            {
                foreach (var (kind, source, dbKind) in R6Ret.FourKinds)
                {
                    cells++;
                    var recordsBefore = await R12R6.RecordsOfTypeAsync(fx, w.Org, type);
                    var sigsBefore = await R3Sig.SigCountAsync(fx, w.Org, rec);
                    // Run 12 Gate 4 (disclosed amendment, F1064): a status move loads the record under visibility first (the F880 order); the
                    // random service account sees no site, so its status cell is the unknown-id answer with no audit row (as F905, F1076)
                    var failure = op == "status" && kind == ActorKind.ServiceAccount
                        ? await UnknownCellAsync(w.Org, $"{type}/{op}/{dbKind}", kind, R6Ret.ActorFor(kind, w.Dana.Id), source, service, method, body, rec)
                        : await CellAsync(w.Org, $"{type}/{op}/{dbKind}", kind, R6Ret.ActorFor(kind, w.Dana.Id), source, dbKind, service, method, body, ids, null);
                    if (failure is null && (await R12R6.RecordsOfTypeAsync(fx, w.Org, type) != recordsBefore || await R3Sig.SigCountAsync(fx, w.Org, rec) != sigsBefore))
                        failure = $"{type}/{op}/{dbKind}: a row was written";
                    if (failure is not null) failures.Add(failure);
                }
            }
        }

        foreach (var (op, method, body, number) in new (string, string, object?, int?)[]
                 {
                     ("create_revision", "AddRevisionAsync", new { revisionNote = "Machine revision (QA26)", rowVersion = await R5.DocRowVersionAsync(fx, w.Org, doc) }, null),
                     ("approve", "ApproveAsync", null, 3),
                 })
        {
            foreach (var (kind, source, dbKind) in R6Ret.FourKinds)
            {
                cells++;
                var failure = await CellAsync(w.Org, $"energy_control_procedure_revision/{op}/{dbKind}", kind, R6Ret.ActorFor(kind, w.Dana.Id), source, dbKind, "DocumentService", method, body, [doc], number);
                if (failure is not null) failures.Add(failure);
            }
        }

        output.WriteLine($"SAF71-M1: {cells} cells ({types.Count} regulated Safety pack record types x 4 operations + 2 revision operations, x 4 actor kinds)");
        Assert.Equal(4 * (4 * types.Count + 2), cells);
        Assert.True(failures.Count == 0, $"SAF71-M1 ({cells} cells): " + string.Join(" || ", failures));
    }

    /// <summary>Run 12 Gate 4 (F1064, F1076): a cell answered exactly like an unknown id, with no audit row; the failure text or null.</summary>
    private async Task<string?> UnknownCellAsync(Guid org, string name, ActorKind kind, Guid actor, string source, string service, string method, object? body, Guid rec)
    {
        var unknown = await R12Rec.InvokeAsync(org, kind, actor, source, service, method, body, [Guid.CreateVersion7()]);
        var seq = await R12R6.SeqAsync(fx, org);
        var ex = await R12Rec.InvokeAsync(org, kind, actor, source, service, method, body, [rec]);
        if (ex is null || unknown is null || R12Rec.Show(ex) != R12Rec.Show(unknown)) return $"{name}: {R12Rec.Show(ex)} vs unknown {R12Rec.Show(unknown)}";
        var rows = (await R12R6.AuditSinceAsync(fx, org, seq)).Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        return rows.Count == 0 ? null : $"{name}: expected no audit row: {string.Join(" || ", rows)}";
    }

    /// <summary>One matrix cell: the person-only refusal and exactly one refusal row with the actor kind; the failure text or null.</summary>
    private async Task<string?> CellAsync(Guid org, string name, ActorKind kind, Guid actor, string source, string dbKind, string service, string method, object? body, Guid[]? ids, int? number)
    {
        var seq = await R12R6.SeqAsync(fx, org);
        var ex = await R12Rec.InvokeAsync(org, kind, actor, source, service, method, body, ids, number);
        if (!R12Rec.IsPersonOnly(ex)) return $"{name}: {R12Rec.Show(ex)}";
        var rows = (await R12R6.AuditSinceAsync(fx, org, seq)).Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        return rows.Count == 1 && rows[0].Split('|')[0] == R12R6.RegulatedRefused && rows[0].Split('|')[1] == dbKind
            ? null
            : $"{name}: expected one {R12R6.RegulatedRefused} row with actor_kind {dbKind}: {string.Join(" || ", rows)}";
    }

    // ============================================================================ AC5

    [Fact] // SAF-71-AC5 (K-RET7): on the procedure inspection clock of ECP-014 (12-month hard maximum) a set_field on its due date, a set_field on the hard maximum and a mute-escalation action are refused (denied_regulated, or denied_safeguard: not settable / not an action kind); the clock row is unchanged; notify on the same subject passes
    public async Task SAF71_AC5_GivenPackClock_WhenRulesTouchDueMaxOrEscalation_ThenRefusedUnchanged()
    {
        var w = await R12Insp.WorldAsync(fx, "71ac5");
        var task = Guid.Parse((await R12Insp.OneTaskAsync(fx, w.Org, w.Headers))[0]);
        string Clock() => "SELECT coalesce((SELECT to_jsonb(k)::text FROM app.work_order_clock k JOIN app.review_task t ON t.clock_id = k.id AND t.org_id = k.org_id WHERE t.id = @t), '')";
        var before = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, Clock(), ("t", task)));
        Assert.False(string.IsNullOrEmpty(before), "set-up: the review task carries its clock");

        foreach (var (what, json) in new[]
                 {
                     ("due date", One("set_field", "{\"field\":\"due_date\",\"value\":\"2030-01-01\"}")),
                     ("hard maximum", One("set_field", "{\"field\":\"hard_max_months\",\"value\":\"36\"}")),
                     ("mute escalation", One("mute_escalation")),
                 })
        {
            foreach (var subjectType in new[] { "review_task", "pack_record" })
            {
                var subject = subjectType == "review_task" ? task : w.Headers[0];
                var refusal = await RefusalAsync(w.Org, subjectType, subject, w.X.South, json);
                Assert.True(refusal is DeniedRegulated or DeniedSafeguard, $"{what} on {subjectType}: {refusal}");
            }
        }

        Assert.False(await ActionKindValidAsync("mute_escalation"), "mute_escalation is not an action kind at the database");
        Assert.Null(await RefusalAsync(w.Org, "review_task", task, w.X.South, Notify));
        Assert.Equal(before, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, Clock(), ("t", task))));
    }

    // ============================================================================ AC6

    [Fact] // SAF-71-AC6 (RS): Bravo's administrator filtering the audit viewer to records.regulatedaction.refused and Alpha's document id sees no Alpha row and the document id answers the unknown-id 404 body; NC1 Alpha's auditor sees the AI refusals (200); NC2 Bravo's own AI refusal is visible to Bravo only
    public async Task SAF71_AC6_GivenAlphaRefusals_WhenBravoReadsViewer_ThenNothingAnd404AndNc()
    {
        var (w, doc) = await RegulatedDocAsync("71ac6");
        var ai = Guid.CreateVersion7();
        Assert.True(R12Rec.IsPersonOnly(await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, ai, "ai", "DocumentService", "ApproveAsync", null, [doc], 3)), "Alpha AI approve");
        Assert.True(R12Rec.IsPersonOnly(await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, ai, "ai", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "AI draft", rowVersion = await R5.DocRowVersionAsync(fx, w.Org, doc) }, [doc])), "Alpha AI create");

        var (bw, bdoc) = await RegulatedDocAsync("71ac6b");
        Assert.True(R12Rec.IsPersonOnly(await R12Rec.InvokeAsync(bw.Org, ActorKind.Ai, ai, "ai", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "Bravo AI draft", rowVersion = await R5.DocRowVersionAsync(fx, bw.Org, bdoc) }, [bdoc])), "Bravo AI create");

        var path = $"/api/v1/audit/events?action={R12R6.RegulatedRefused}&pageSize=100";
        var bravoRows = await R9Calc.ListAsync(bw.Alex, path);
        Assert.Single(bravoRows);
        Assert.DoesNotContain(doc.ToString(), string.Join("\n", bravoRows.Select(r => r.ToJsonString())), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await R9Calc.ListAsync(bw.Alex, path + "&entityId=" + doc));
        Assert.Equal(await R12Rec.NotFoundAsync(await bw.Alex.GetAsync($"/api/v1/documents/{Guid.CreateVersion7()}"), "a random document"),
            await R12Rec.NotFoundAsync(await bw.Alex.GetAsync($"/api/v1/documents/{doc}"), "Bravo reads Alpha's procedure"));

        var (_, auditor) = await UserAsync(fx, w.X, BaselineRoles.Auditor, "Rae");
        Assert.Equal(2, (await R9Calc.ListAsync(auditor, path)).Length); // NC1
        Assert.DoesNotContain(bdoc.ToString(), string.Join("\n", (await R9Calc.ListAsync(auditor, path)).Select(r => r.ToJsonString())), StringComparison.OrdinalIgnoreCase); // NC2
    }

    // ------------------------------------------------------------------------------------------- set-up

    private Task<long> RevisionsAsync(Guid org, Guid doc) => fx.CountAsync(org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d", ("d", doc));

    /// <summary>The R6 world with "LOTO Press 4" at Plant 1: a core document of the regulated kind energy_control_procedure (set once as set-up SQL, as R1GuardTests), approval required, revisions 1 and 2 and a draft 3.</summary>
    private async Task<(R12R6.World W, Guid Doc)> RegulatedDocAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var press = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Press 4", "PR4");
        var doc = await R5.DocumentAsync(fx, w.X, press, "LOTO Press 4", 2);
        await R9Calc.OkAsync(await R5.SetApprovalAsync(fx, w.X, doc, true), "approval required");
        await R5.ReviseOkAsync(fx, w.X, w.Alex, doc, "LOTO Press 4 rev 3 " + Hex(6));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.document SET document_kind_code = 'energy_control_procedure' WHERE id = @d", ("d", doc));
        return (w, doc);
    }
}
