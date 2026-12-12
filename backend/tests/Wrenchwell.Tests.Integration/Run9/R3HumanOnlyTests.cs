using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-24 only people sign (AC1 to AC5) with the D9 refusal set (service account, rule, import, sync job, AI), red first. Paths the API
/// cannot reach with a non-person actor are driven directly through the services (R3Sig Q9): RecordSignatureService.SignAsync (record and group
/// slots), CertificationService.CreateAsync and the existing work-order SignatureService.SignAsync. K519/K520: app.signature gains
/// signer_actor_kind (default person, CHECK person) and an INSERT backstop (signer = created_by, not the system actor, an active person user)
/// on app.signature and app.record_signature; app.certification carries the same actor CHECK. The direct-insert tests copy an existing row and
/// set the actor column that exists (signer_actor_kind, or the R2 record_signature column actor_kind) to a machine kind. The import actor is
/// SystemJob with source "import_batch", the sync job SystemJob with source "sync". The structural half of AC3 (no reference path from
/// Automation, AI and Imports to signing) is in Run9RoundR3Tests.
/// </summary>
public sealed class R3HumanOnlyTests(TestDatabase fx)
{
    public static TheoryData<ActorKind, string> Machines() => new()
    {
        { ActorKind.ServiceAccount, "api" },
        { ActorKind.SystemJob, "job" },
        { ActorKind.SystemJob, "import_batch" },
        { ActorKind.SystemJob, "sync" },
        { ActorKind.Operator, "operator" },
        { ActorKind.Ai, "ai" },
        { ActorKind.Contact, "public" },
        { ActorKind.Rule, "rule" },
    };

    /// <summary>The first <paramref name="n"/> characters of a key part (a short name such as "ai" is kept whole).</summary>
    private static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, Guid Rec, Guid Meeting, Guid Asset)> SetupAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        var meeting = await RecordAsync(dana.Client, x, Meeting, "SM-1", new() { ["topic"] = "Ladder safety" });
        await AssignAsync(x.AdminA, meeting, 1, dana.Id);
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        return (x, dana, rec, meeting, asset);
    }

    // ============================================================================ AC1 (table-driven, services)

    [Theory] // PEN-24-AC1 / D9: every non-person actor kind (and the import-source and sync-job actors) is refused 403 signature_human_only on record signing, group acknowledgment and certification; nothing is stored in any signature table
    [MemberData(nameof(Machines))]
    public async Task PEN24_AC1_GivenNonPersonActor_WhenSigningEveryPath_Then403HumanOnlyAndNothingStored(ActorKind kind, string source)
    {
        var (x, dana, rec, meeting, asset) = await SetupAsync("p24-" + Head(kind.ToString().ToLowerInvariant(), 4) + "-" + Head(source, 3));
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature");
        var actor = kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
        var record = await InvokeAsActorAsync(x.Org, kind, actor, source, "RecordSignatureService", "SignAsync", rec,
            new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(record), $"{kind}/{source} record signing: {record?.GetType().Name} {record?.Message}");
        var group = await InvokeAsActorAsync(x.Org, kind, actor, source, "RecordSignatureService", "SignAsync", meeting,
            new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(group), $"{kind}/{source} group acknowledgment: {group?.GetType().Name} {group?.Message}");
        var cert = await InvokeAsActorAsync(x.Org, kind, actor, source, "CertificationService", "CreateAsync", null,
            CertBody("certified", "asset", asset, "Brake line replaced (QA)", fx.Password, null));
        Assert.True(IsHumanOnly(cert), $"{kind}/{source} certification: {cert?.GetType().Name} {cert?.Message}");
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification"));
        _ = dana;
    }

    [Fact] // PEN-24-AC1 control: the same service call as a person (Dana, with her own id and session-free service scope) is not refused human_only (it may be refused for another reason, never signature_human_only)
    public async Task PEN24_AC1_Control_GivenPersonActor_WhenServiceCalled_ThenNotHumanOnly()
    {
        var (x, dana, rec, _, _) = await SetupAsync("p24-person");
        var ex = await InvokeAsActorAsync(x.Org, ActorKind.User, dana.Id, "web", "RecordSignatureService", "SignAsync", rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.False(IsHumanOnly(ex), $"a person is never refused human_only: {ex?.Message}");
    }

    [Fact] // PEN-24-AC1 (API, service account): a service account key posting a record signature is refused (403, human only or the scope), and nothing is stored
    public async Task PEN24_AC1_GivenServiceAccountKey_WhenPostingSignature_Then403AndNothingStored()
    {
        var (x, _, rec, _, _) = await SetupAsync("p24-sakey");
        var key = await ServiceKeyAsync(x);
        using var http = Host(fx).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        var res = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, SignaturesPath(rec), SigBody(1, 1, null, null));
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"service account signing: {(int)res.StatusCode}");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
    }

    private static async Task<string> ServiceKeyAsync(R9Calc.Ctx x)
    {
        string[] scopes = ["pack_records.view", "pack_records.sign"];
        var made = await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts", new { name = "Records feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes });
        if (!made.IsSuccessStatusCode)
        {
            scopes = ["pack_records.view"]; // sign may not be a machine scope (D9): the key then holds view only
            made = await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts", new { name = "Records feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes });
        }

        var account = R9Calc.Id(await R9Calc.OkAsync(made, "service account"));
        return (string)(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/service-accounts/{account}/keys",
            new { label = "qa key", scopes, expiresOn = new DateOnly(2027, 6, 1) }), "key"))["key"]!;
    }

    // ============================================================================ AC2 (database backstop)

    private async Task<string> CopyWithActorAsync(Guid org, string table, string kind, Action<JsonObject>? more = null) =>
        await R9Calc.RowCopyAsync(fx, org, table, o =>
        {
            if (o.ContainsKey("signer_actor_kind")) o["signer_actor_kind"] = kind;
            if (o.ContainsKey("actor_kind")) o["actor_kind"] = kind;
            if (o.ContainsKey("slot_no")) o["slot_no"] = 9;
            more?.Invoke(o);
        });

    [Theory] // PEN-24-AC2: a ww_app insert into app.record_signature (a copy of a real row) with the actor kind ai, rule or service_account is refused 23514 by the actor-kind CHECK
    [InlineData("ai")]
    [InlineData("rule")]
    [InlineData("service_account")]
    public async Task PEN24_AC2_GivenDirectRecordSignatureInsert_WhenMachineActorKind_Then23514(string kind)
    {
        var (x, dana, rec, _, _) = await SetupAsync("p24-ac2-" + kind[..2]);
        await SignOkAsync(fx, dana, rec, 1);
        var sql = await R9Calc.InsertCopySqlAsync(fx, "record_signature");
        var json = await CopyWithActorAsync(x.Org, "record_signature", kind);
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.CheckViolation && (ex.ConstraintName ?? string.Empty).Contains("actor_kind", StringComparison.Ordinal),
            $"record_signature {kind}: expected 23514 on the actor-kind CHECK, got {ex?.SqlState} {ex?.ConstraintName} {ex?.MessageText}");
    }

    [Fact] // PEN-24-AC2 / K519 (D34): app.signature (sealed) refuses signer_actor_kind 'ai' with 23514; existing rows read 'person' by the constant default
    public async Task PEN24_AC2_GivenDirectSignatureInsert_WhenAiActorKind_Then23514()
    {
        var x = await Wrenchwell.Tests.Integration.Run3.WoQa.SetupAsync(fx, "p24-ac2-wo");
        await Wrenchwell.Tests.Integration.Run3.R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
        var tec = await Wrenchwell.Tests.Integration.Run3.R4bQa.PersonAsync(fx, x, "TEC", "tess", false, x.O.Org.SiteId);
        var (t, _) = await Wrenchwell.Tests.Integration.Run3.R4bQa.TemplateAsync(x, "R3 actor", [Wrenchwell.Tests.Integration.Run3.R4aQa.Step("signature", "Sign-off", meaning: "Completed")]);
        var wo = await Wrenchwell.Tests.Integration.Run3.R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await Wrenchwell.Tests.Integration.Run3.WoQa.OkAsync(await Wrenchwell.Tests.Integration.Run3.R4bQa.StartAsync(tec.Client, wo), "start");
        await Wrenchwell.Tests.Integration.Run3.R4bQa.SignedAsync(await Wrenchwell.Tests.Integration.Run3.R4bQa.SignStepAsync(tec.Client,
            await Wrenchwell.Tests.Integration.Run3.R4aQa.StepIdAsync(x.Admin, wo, "Sign-off")), "sign");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.signature WHERE signer_actor_kind <> 'person'"));
        var sql = await R9Calc.InsertCopySqlAsync(fx, "signature");
        var json = await R9Calc.RowCopyAsync(fx, x.Org, "signature", o => { o["signer_actor_kind"] = "ai"; o["subject_id"] = Guid.CreateVersion7().ToString(); });
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.CheckViolation, $"signature ai: expected 23514, got {ex?.SqlState} {ex?.ConstraintName} {ex?.MessageText}");
    }

    [Fact] // PEN-24-AC2 / K520: a record_signature insert whose signer differs from created_by, or is the system actor, is refused by the insert backstop; a service account id as signer is refused by the composite FK (23503)
    public async Task PEN24_AC2_K520_GivenSignerNotTheCreatingPerson_WhenInserted_ThenRefused()
    {
        var (x, dana, rec, _, _) = await SetupAsync("p24-k520");
        await SignOkAsync(fx, dana, rec, 1);
        var sql = await R9Calc.InsertCopySqlAsync(fx, "record_signature");
        var other = await R9Calc.RowCopyAsync(fx, x.Org, "record_signature", o => { o["slot_no"] = 8; o["created_by"] = x.AdminAId.ToString(); });
        Assert.NotNull(await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", other))));
        var system = await R9Calc.RowCopyAsync(fx, x.Org, "record_signature", o => { o["slot_no"] = 7; o["signer_user_id"] = SystemActor.Id.ToString(); o["created_by"] = SystemActor.Id.ToString(); });
        Assert.NotNull(await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", system))));
        var account = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts",
            new { name = "Feed " + Hex(4), purpose = "QA", ownerUserId = x.AdminAId, scopes = new[] { "pack_records.view" } }), "service account"));
        var sa = await R9Calc.RowCopyAsync(fx, x.Org, "record_signature", o => { o["slot_no"] = 6; o["signer_user_id"] = account.ToString(); o["created_by"] = account.ToString(); });
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", sa)));
        Assert.True(ex is not null, "a service account id as signer is refused");
        // control: a copy keeping the real signer and creator is not refused by these backstops (the unique slot key moved; rolled back)
        var ok = await R9Calc.RowCopyAsync(fx, x.Org, "record_signature", o => o["slot_no"] = 5);
        var control = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", ok)));
        Assert.True(control is null || control.SqlState is not (PostgresErrorCodes.CheckViolation or PostgresErrorCodes.ForeignKeyViolation), $"control: {control?.SqlState} {control?.MessageText}");
    }

    // ============================================================================ AC3

    [Theory] // PEN-24-AC3: an automation rule action of kind sign, approve, certify or close is refused by the M055 action CHECK (app.automation_actions_valid is false; the run-action kind CHECK has no such value)
    [InlineData("sign")]
    [InlineData("approve")]
    [InlineData("certify")]
    [InlineData("close")]
    public async Task PEN24_AC3_GivenRuleActionKind_WhenChecked_ThenRefused(string kind)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT app.automation_actions_valid(jsonb_build_array(jsonb_build_object('kind', @k)))", ("k", kind)));
        var def = await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.automation_run_action'::regclass AND pg_get_constraintdef(oid) LIKE '%notify%'");
        Assert.DoesNotContain($"'{kind}'", def, StringComparison.Ordinal);
    }

    // ============================================================================ AC4

    [Fact] // PEN-24-AC4: a B user holding pack_records.sign signs A's record: 404 like a random id, nothing stored; NC: A's user signs normally
    public async Task PEN24_AC4_GivenOtherOrganizationSigner_WhenSigningRecord_Then404AndOwnSigns()
    {
        // B (and Bert) first: an organization is built at the pack-on instant, so building B after A would move the shared clock back before
        // Dana's role grant; this order keeps the clock monotonic
        var b = await OrgAsync(fx, "p24-ac4b");
        var bert = await SignerAsync(fx, b, "Bert");
        var (a, dana, rec, _, _) = await SetupAsync("p24-ac4a");
        var unknown = await Inv404Async(bert.Client, Guid.CreateVersion7());
        Assert.Equal(unknown, await Inv404Async(bert.Client, rec));
        Assert.Equal(0L, await SigCountAsync(fx, a.Org, rec));
        await SignOkAsync(fx, dana, rec, 1, what: "NC: A's user signs");
    }

    private async Task<string> Inv404Async(ApiClient c, Guid record) =>
        await Wrenchwell.Tests.Integration.Run5.Inv.NotFoundBodyAsync(await PostSigAsync(c, record, SigBody(1, 1, fx.Password, null)), "sign " + record);

    // ============================================================================ AC5

    [Fact] // PEN-24-AC5: an AI actor attempting a record signature writes records.signature.refused (reason human_only, actorKind ai) in the refusal's own transaction; ids only, no person text
    public async Task PEN24_AC5_GivenAiActor_WhenRefused_ThenRefusedAuditWithReasonAndKind()
    {
        var (x, dana, rec, _, _) = await SetupAsync("p24-ac5");
        var ex = await InvokeAsActorAsync(x.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RecordSignatureService", "SignAsync", rec, new { slotNo = 1, recordVersion = 1 });
        Assert.True(IsHumanOnly(ex), ex?.Message);
        var text = await AuditTextAboutAsync(fx, x.Org, Refused, rec);
        Assert.Contains("human_only", text, StringComparison.Ordinal);
        Assert.Matches("\"actor(Kind|_kind)\"\\s*:\\s*\"ai\"", text);
        Assert.DoesNotContain(dana.Name, text, StringComparison.Ordinal);
    }
}
