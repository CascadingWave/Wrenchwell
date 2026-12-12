using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1c, SAF-23 the person-only guard on regulated safety records (S27; forks F502, F522, F548; Developer addendum A9), red first. Paths
/// an API cannot reach with a non-person actor are driven directly through the services in a unit of work that rolls back (R12Rec.InvokeAsync):
/// DocumentService.AddRevisionAsync (create), SetApprovalAsync (edit of a regulated document's setting), ApproveAsync (approve);
/// PackRecordService.EditAsync and ChangeStatusAsync on the shipped regulated energy_exception; AssetService.SetPackFlagAsync for the import
/// of a protected flag. The regulated document is a core document whose document_kind_code is the shipped kind energy_control_procedure
/// (regulated true, F517), set as the superuser once (write-once column; the procedure routes that set it at create are SAF-16, not this
/// round). The service account is driven through the API with a machine key. Contract: R12RecordSupport.cs E5. The entries' 2027-03-05.
/// Document Q&amp;A is not built (F548): NoAiPathToRegulatedWritesTests records the limit.
/// </summary>
public sealed class R1GuardTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Mar5 = Utc(2027, 3, 5, 15);

    private sealed record Docs(R9Calc.Ctx X, Guid Asset, Guid Regulated, Guid Plain);

    /// <summary>LOTO-PRESS-3 (approval required, draft revision 2, kind energy_control_procedure) and a plain manual, both on Press 3 at South.</summary>
    private async Task<Docs> SetupAsync(string key)
    {
        var x = await R12Pack.OrgAsync(fx, "rg-" + key, Mar5);
        await ShippedOnAsync(fx, x);
        var press = await R2Pack.AssetAsync(fx, x, x.South, "Press 3", "PR");
        var regulated = await R5.DocumentAsync(fx, x, press, "LOTO-PRESS-3");
        await R9Calc.OkAsync(await R5.SetApprovalAsync(fx, x, regulated, true), "approval required");
        await R5.ReviseOkAsync(fx, x, x.AdminA, regulated, "LOTO-PRESS-3 rev 2 " + Hex(6));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.document SET document_kind_code = 'energy_control_procedure' WHERE id = @d", ("d", regulated));
        var plain = await R5.DocumentAsync(fx, x, press, "Press 3 operator manual");
        return new Docs(x, press, regulated, plain);
    }

    private Task<int> DocRowVersionAsync(Docs d, Guid doc) => R5.DocRowVersionAsync(fx, d.X.Org, doc);

    private Task<long> RevisionsAsync(Docs d, Guid doc) => fx.CountAsync(d.X.Org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d", ("d", doc));

    // ============================================================================ AC1

    [Fact] // SAF-23-AC1 (source acceptance) / F502: an AI service account creating a revision of LOTO-PRESS-3, changing its approval setting and approving draft 2 is refused three times 403 regulated_action_person_only with the text; no revision, setting or signature is written; three records.regulatedaction.refused rows (actor_kind ai, document, human_only) survive the rolled-back units, one per attempt
    public async Task SAF23_AC1_GivenAiAccount_WhenCreateEditApproveRevision_ThenRefusedLoggedNothingWritten()
    {
        var d = await SetupAsync("ac1");
        var ai = Guid.CreateVersion7();
        var revisionsBefore = await RevisionsAsync(d, d.Regulated);

        var seq = await SeqAsync(fx, d.X.Org);
        var create = await InvokeAsync(d.X.Org, ActorKind.Ai, ai, "ai", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "AI draft of LOTO-PRESS-3", rowVersion = await DocRowVersionAsync(d, d.Regulated) }, [d.Regulated]);
        Assert.True(IsPersonOnly(create), "create: " + Show(create));
        await OneRefusalAsync(fx, d.X.Org, seq, "ai", "AI creates a revision", "document");

        seq = await SeqAsync(fx, d.X.Org);
        var edit = await InvokeAsync(d.X.Org, ActorKind.Ai, ai, "ai", "DocumentService", "SetApprovalAsync",
            new { approvalRequired = false, reason = "AI relaxes the approval", rowVersion = await DocRowVersionAsync(d, d.Regulated) }, [d.Regulated]);
        Assert.True(IsPersonOnly(edit), "edit: " + Show(edit));
        await OneRefusalAsync(fx, d.X.Org, seq, "ai", "AI edits the approval setting", "document");

        seq = await SeqAsync(fx, d.X.Org);
        var approve = await InvokeAsync(d.X.Org, ActorKind.Ai, ai, "ai", "DocumentService", "ApproveAsync", null, [d.Regulated], 2);
        Assert.True(IsPersonOnly(approve), "approve: " + Show(approve));
        await OneRefusalAsync(fx, d.X.Org, seq, "ai", "AI approves draft 2", "document_revision");

        Assert.Equal(revisionsBefore, await RevisionsAsync(d, d.Regulated));
        Assert.Equal(1L, await fx.CountAsync(d.X.Org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d AND revision_no = 2 AND state = 'draft'", ("d", d.Regulated)));
        Assert.Equal(1L, await fx.CountAsync(d.X.Org, "SELECT count(*) FROM app.document WHERE id = @d AND approval_required", ("d", d.Regulated)));
        Assert.Equal(0L, await fx.CountAsync(d.X.Org, """
            SELECT count(*) FROM app.record_signature s JOIN app.document_revision r ON r.id = s.document_revision_id WHERE r.document_id = @d
            """, ("d", d.Regulated)));
        Assert.Equal(3L, await R9Calc.AuditAsync(fx, d.X.Org, RegulatedRefused));
    }

    [Fact] // SAF-23-AC1 control: the same service calls as a person (the administrator, source ui) are not refused by the guard
    public async Task SAF23_AC1_Control_GivenPerson_WhenServiceCalled_ThenNotPersonOnly()
    {
        var d = await SetupAsync("ac1c");
        var ex = await InvokeAsync(d.X.Org, ActorKind.User, d.X.AdminAId, "ui", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "Rev 3 by the administrator", rowVersion = await DocRowVersionAsync(d, d.Regulated) }, [d.Regulated]);
        Assert.False(IsPersonOnly(ex), "a person is never refused regulated_action_person_only: " + Show(ex));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, d.X.Org, RegulatedRefused));
    }

    // ============================================================================ AC2

    [Fact] // SAF-23-AC2 / A-20 / F522: a nightly import row (the committing user, source import_batch) setting the protected flag safety.lockout_required is refused 403 protected_attribute_person_only, audited with source import_batch; no flag row; control: the same person through the web sets it
    public async Task SAF23_AC2_GivenImportSource_WhenSettingLockoutFlag_Then403ProtectedAndAudited()
    {
        var d = await SetupAsync("ac2i");
        var seq = await SeqAsync(fx, d.X.Org);
        var ex = await InvokeAsync(d.X.Org, ActorKind.User, d.X.AdminAId, "import_batch", "AssetService", "SetPackFlagAsync",
            new { code = "safety.lockout_required", note = "Nightly import row 14" }, [d.Asset]);
        Assert.True(ex is CodedException { Status: 403 } c && c.Code == "protected_attribute_person_only", "import sets the flag: " + Show(ex));
        var rows = await AuditSinceAsync(fx, d.X.Org, seq);
        Assert.True(rows.Count == 1 && rows[0].Split('|')[2] == "import_batch", "one refusal row with source import_batch: " + string.Join(" || ", rows));
        Assert.Equal(0L, await fx.CountAsync(d.X.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", d.Asset)));
        var ok = await InvokeAsync(d.X.Org, ActorKind.User, d.X.AdminAId, "ui", "AssetService", "SetPackFlagAsync", new { code = "safety.lockout_required", note = "Set by a person" }, [d.Asset]);
        Assert.True(ok is null, "control: a person sets the flag: " + Show(ok));
    }

    [Fact] // SAF-23-AC2 / SAF-24-AC2: a rule action editing a field of a regulated claim (set_field) is refused regulated_action_person_only with one refusal row (actor_kind rule); the record is unchanged
    public async Task SAF23_AC2_GivenRule_WhenEditingRegulatedRecord_ThenRefusedAndUnchanged()
    {
        var d = await SetupAsync("ac2r");
        var rec = await RegulatedClaimAsync(d);
        var view = await R2Pack.GetAsync(d.X.AdminA, rec);
        var seq = await SeqAsync(fx, d.X.Org);
        var ex = await InvokeAsync(d.X.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PackRecordService", "EditAsync",
            new { fields = new Dictionary<string, object?> { ["summary"] = "Changed by a rule" }, rowVersion = R2Pack.RowVersion(view) }, [rec]);
        Assert.True(IsPersonOnly(ex), "rule set_field: " + Show(ex));
        await OneRefusalAsync(fx, d.X.Org, seq, "rule", "rule edits the claim", "rule", "pack_record");
        Assert.Equal(R2Pack.RowVersion(view), R2Pack.RowVersion(await R2Pack.GetAsync(d.X.AdminA, rec)));
    }

    [Fact] // SAF-23-AC2 / RS automation: the rule action allow-list refuses approve, sign, certify and create_revision at the database (app.automation_actions_valid false); notify passes (control)
    public async Task SAF23_AC2_GivenRuleActionKinds_WhenChecked_ThenOnlyAllowListPasses()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        foreach (var kind in new[] { "approve", "sign", "certify", "create_revision", "set_flag" })
            Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT app.automation_actions_valid(jsonb_build_array(jsonb_build_object('kind', @k)))", ("k", kind)), kind);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT app.automation_actions_valid(jsonb_build_array(jsonb_build_object('kind', 'notify')))"), "control: notify");
    }

    [Fact] // SAF-23-AC2 / F502: an API key (service account, pack_records view and edit) closing a regulated claim and adding an entry is refused 403 regulated_action_person_only, one refusal row each (actor_kind service_account); nothing changes
    public async Task SAF23_AC2_GivenServiceAccountKey_WhenClosingOrAddingEntry_Then403PersonOnly()
    {
        var d = await SetupAsync("ac2k");
        var rec = await RegulatedClaimAsync(d);
        string[] scopes = ["pack_records.view", "pack_records.edit"];
        var account = await R6.ServiceAccountAsync(d.X.AdminA, d.X.AdminAId, "QA records gateway " + Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(d.X.AdminA, account, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30), scopes))["key"]!;
        using var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);

        async Task<HttpResponseMessage> PostAsync(string path, object body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            req.Headers.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
            return await http.SendAsync(req);
        }

        var seq = await SeqAsync(fx, d.X.Org);
        await R9Calc.RefusedAsync(await PostAsync($"{PackRecords}/{rec}/status", new { toStatus = "closed", reason = "Closed by the gateway" }), 403, PersonOnly, PersonOnlyText, "key closes the claim");
        await OneRefusalAsync(fx, d.X.Org, seq, "service_account", "key closes", "pack_record");
        seq = await SeqAsync(fx, d.X.Org);
        await R9Calc.RefusedAsync(await PostAsync(EntriesPath(rec), EntryBody("isolation_point", new() { ["code"] = "IP-1" })), 403, PersonOnly, null, "key adds an entry");
        await OneRefusalAsync(fx, d.X.Org, seq, "service_account", "key adds an entry");
        Assert.NotEqual("closed", R9Calc.S(await R2Pack.GetAsync(d.X.AdminA, rec), "status"));
        Assert.Equal(0L, await fx.CountAsync(d.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r", ("r", rec)));
    }

    // ============================================================================ AC3

    [Fact] // SAF-23-AC3: the guard follows the document kind: an integration service account on the plain manual (no regulated kind) is not refused by the guard; on LOTO-PRESS-3 it is
    public async Task SAF23_AC3_GivenServiceAccount_WhenPlainVersusRegulatedDocument_ThenGuardOnlyOnRegulated()
    {
        var d = await SetupAsync("ac3");
        var sa = Guid.CreateVersion7();
        var plain = await InvokeAsync(d.X.Org, ActorKind.ServiceAccount, sa, "api", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "Manual update from the integration", rowVersion = await DocRowVersionAsync(d, d.Plain) }, [d.Plain]);
        Assert.False(IsPersonOnly(plain), "a document without a regulated kind keeps today's behaviour: " + Show(plain));
        var regulated = await InvokeAsync(d.X.Org, ActorKind.ServiceAccount, sa, "api", "DocumentService", "AddRevisionAsync",
            new { revisionNote = "Procedure update from the integration", rowVersion = await DocRowVersionAsync(d, d.Regulated) }, [d.Regulated]);
        Assert.True(IsPersonOnly(regulated), "the regulated kind is guarded: " + Show(regulated));
    }

    // ============================================================================ AC4

    [Fact] // SAF-23-AC4: after AI, rule, import and service-account attempts, every refusal row exists although each unit rolled back, and no other audit row about a regulated revision, document, pack record, signature, entry or link carries actor_kind ai, rule or service_account
    public async Task SAF23_AC4_GivenMachineAttempts_WhenAuditScanned_ThenOnlyRefusalRowsCarryMachineKinds()
    {
        var d = await SetupAsync("ac4");
        var rec = await RegulatedClaimAsync(d);
        foreach (var (kind, source, _) in NonPersons())
        {
            var actor = kind == ActorKind.User ? d.X.AdminAId : kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
            Assert.True(IsPersonOnly(await InvokeAsync(d.X.Org, kind, actor, source, "DocumentService", "ApproveAsync", null, [d.Regulated], 2)), $"{kind}/{source} approve");
            // Run 12 Gate 4 (disclosed amendment, F1064): a status move loads the record under visibility first (the F880 order); the random
            // service account sees no site, so its close is the unknown-id 404 with no refusal row (as F905, F1076); every other kind keeps the 403
            var close = await InvokeAsync(d.X.Org, kind, actor, source, "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed", reason = "Machine close" }, [rec]);
            Assert.True(kind == ActorKind.ServiceAccount ? close is NotFoundException : IsPersonOnly(close), $"{kind}/{source} close: {Show(close)}");
        }

        Assert.Equal(2L * NonPersons().Count() - 1, await R9Calc.AuditAsync(fx, d.X.Org, RegulatedRefused));
        Assert.Equal(0L, await fx.CountAsync(d.X.Org, """
            SELECT count(*) FROM audit.audit_event WHERE actor_kind IN ('ai', 'rule', 'service_account') AND action <> @r
              AND entity_type IN ('document', 'document_revision', 'pack_record', 'record_signature', 'pack_record_entry', 'pack_record_link')
            """, ("r", RegulatedRefused)));
    }

    // ============================================================================ AC5

    [Fact] // SAF-23-AC5 / A10: Bravo's auditor searching the audit log for records.regulatedaction.refused finds none of Alpha's rows; NC1 Alpha's auditor sees the three; NC2 a person at Alpha adds a revision (2xx)
    public async Task SAF23_AC5_GivenAlphaRefusals_WhenBravoAuditorSearches_ThenNoneAndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rg-ac5-b", Mar5);
        var (_, bravoAuditor) = await UserAsync(fx, b, BaselineRoles.Auditor, "Bea");
        var d = await SetupAsync("ac5");
        var ai = Guid.CreateVersion7();
        for (var i = 0; i < 3; i++)
            Assert.True(IsPersonOnly(await InvokeAsync(d.X.Org, ActorKind.Ai, ai, "ai", "DocumentService", "ApproveAsync", null, [d.Regulated], 2)), $"AI attempt {i}");
        var (_, alphaAuditor) = await UserAsync(fx, d.X, BaselineRoles.Auditor, "Ada");
        var path = $"/api/v1/audit/events?action={RegulatedRefused}&pageSize=100";
        Assert.Empty(await R9Calc.ListAsync(bravoAuditor, path));
        Assert.Equal(3, (await R9Calc.ListAsync(alphaAuditor, path)).Length); // NC1
        // Run 12 R1 review item 1 (disclosed amendment, F660): the generic revision route now refuses a document of a kind with 409
        // procedure_use_procedure_routes AFTER the person-only guard, so NC2 proves the person passes the guard (that later 409, never the 403
        // regulated_action_person_only) and that no further refused row is written; was "a person adds a revision (2xx)" on the generic route.
        await R9Calc.RefusedAsync(await R5.ReviseAsync(fx, d.X, d.X.AdminA, d.Regulated, "LOTO-PRESS-3 rev 3 by a person " + Hex(6)), 409, "procedure_use_procedure_routes", null,
            "NC2: a person passes the person-only guard on the generic revision route");
        Assert.Equal(3, (await R9Calc.ListAsync(alphaAuditor, path)).Length);
    }

    // ------------------------------------------------------------------------------------------- helpers

    /// <summary>An energy_exception claim on Press 3 recorded by the administrator (a person).</summary>
    private static async Task<Guid> RegulatedClaimAsync(Docs d)
    {
        var f = new Dictionary<string, object?> { ["summary"] = "Press 3 exception claim (QA)", ["equipment"] = d.Asset.ToString(), ["decider"] = d.X.AdminAId.ToString(), ["decided_on"] = "2027-03-05" };
        for (var i = 1; i <= 8; i++) f["c" + i] = "true";
        return R9Calc.Id(await R9Calc.OkAsync(await R2Pack.CreateAsync(d.X.AdminA, R2Pack.RecordBody(EnergyException, d.X.South, "EXC-PRESS-3", f, d.Asset)), "a person records the claim"));
    }
}
