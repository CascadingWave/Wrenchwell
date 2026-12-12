using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-19 (signatures used only by their owner; a delegation never covers a signature, RC5) and REC-21 (only people sign; every
/// ActorKind; a refusal whose audit row cannot be written is a 500, PD10 and F1620), QA red first. Contract C6 of R15b: the route keeps its
/// pack_records.sign gate; a refused caller who is an active delegate for pack_records answers 403 signature_delegate_not_allowed with a
/// records.signature.refused row and the pipeline's security.access_denied row. Non-person actors are driven through the services
/// (R3Sig.InvokeAsActorAsync, the Run 9 PEN-24 technique); the structural halves (every ActorKind decided, no /operator route or
/// Modules.Platform type reaching the signing services) are in Run15RoundR2Tests. A body field naming another signer (signerUserId, signer,
/// onBehalfOf) is a 422 naming the field (spec 4.3 item 1).
/// </summary>
public sealed class Run15R2OwnerOnlyTests(TestDatabase fx)
{
    private static string DbKind(ActorKind k) => Regex.Replace(k.ToString(), "(?<=[a-z])([A-Z])", "_$1").ToLowerInvariant();

    public static TheoryData<ActorKind> NonPersons() => [.. Enum.GetValues<ActorKind>().Where(k => k != ActorKind.User)];

    private sealed record D(R9Calc.Ctx X, R2Pack.Person Marcus, R2Pack.Person Dana, Guid Rec);

    /// <summary>Marcus holds the pack_records and work_orders approve verbs and signs; Dana holds pack_records.view only; record R-200 at South.</summary>
    private async Task<D> DelegationWorldAsync(string key, bool delegate_ = true)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var marcus = await SignerAsync(fx, x, "Marcus", "view", "create", "edit", "sign", "approve", "work_orders.approve", "work_orders.view");
        var dana = await SignerAsync(fx, x, "Dana", "view");
        var rec = await SlottedAsync(marcus.Client, x, "R-200");
        if (delegate_) await DelegateAsync(marcus.Client, dana.Id, x.South, "pack_records", "work_orders");
        Now = Day16(9);
        return new D(x, marcus, dana, rec);
    }

    // ============================================================================ REC-19

    [Fact] // REC-19-AC1 (red first): Dana, delegate of Marcus for pack_records and holding no sign verb, posts a signing to R-200: 403 signature_delegate_not_allowed, nothing stored, a records.signature.refused row and a security.access_denied row; the work order sign route answers the same way
    public async Task REC19_AC1_GivenDelegate_WhenSigning_Then403DelegateNotAllowedOnBothRoutes()
    {
        var d = await DelegationWorldAsync("r15-19a1");
        var denied = await RowsAsync(fx, d.X.Org, AccessDenied);
        await R9Calc.RefusedAsync(await SignAsync(fx, d.Dana, d.Rec, 1, F.Password, version: 1), 403, DelegateNotAllowed, null, "a delegate signs a pack record");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        Assert.True(await RowsWithAsync(fx, d.X.Org, Refused, DelegateNotAllowed) >= 1, "a records.signature.refused row with the code");
        Assert.True(await RowsAsync(fx, d.X.Org, AccessDenied) > denied, "the pipeline's access_denied row");
        var wo = await R9Calc.OpPostAsync(d.Dana.Client, "/api/v1/signatures", new { subjectType = "work_order_step", subjectId = Guid.CreateVersion7(), meaning = "Completed", credential = fx.Password });
        await R9Calc.RefusedAsync(wo, 403, DelegateNotAllowed, null, "a delegate signs a work order step");
    }

    [Fact] // REC-19-AC1 replay: the delegate's signing sent three times with one operation id is refused with the same code each time, never stored
    public async Task REC19_AC1_Replay_GivenDelegate_WhenReplayed_ThenRefusedEachTime()
    {
        var d = await DelegationWorldAsync("r15-19a1r");
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) await R9Calc.RefusedAsync(await SignAsync(fx, d.Dana, d.Rec, 1, F.Password, version: 1, op: op), 403, DelegateNotAllowed, null, $"replay {i}");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
    }

    [Fact] // REC-19-AC2 (red first): Imani (administrator) signs with a body naming Marcus as signerUserId: 422 for the field; without the field the stored signature names Imani, never Marcus
    public async Task REC19_AC2_GivenAdministratorNamingAnotherSigner_WhenSigning_Then422AndOwnIdOnly()
    {
        var d = await DelegationWorldAsync("r15-19a2", delegate_: false);
        foreach (var field in new[] { "signerUserId", "onBehalfOf" })
        {
            var body = SigBody(1, 1, fx.Password, null);
            body[field] = d.Marcus.Id;
            await R9Calc.RefusedAsync(await PostSigAsync(d.X.AdminA, d.Rec, body), 422, null, field, $"body names {field}");
        }

        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        await R9Calc.OkAsync(await PostSigAsync(d.X.AdminA, d.Rec, SigBody(1, 1, fx.Password, null)), "Imani signs as herself");
        Assert.Equal(d.X.AdminAId.ToString(), (await SigRowsAsync(fx, d.X.Org, d.Rec)).Single().Split('|')[1]);
    }

    [Fact] // REC-19-AC3: break-glass runs as SystemJob (source break_glass) and is refused 403 signature_human_only at the record signing service; no signature row; the failed-attempt counters are unchanged
    public async Task REC19_AC3_GivenBreakGlassSystemJob_WhenSigning_ThenHumanOnlyAndCountersKept()
    {
        var d = await DelegationWorldAsync("r15-19a3", delegate_: false);
        var attempts = await AttemptsAsync(fx, d.X.Org, d.Marcus.Id);
        var ex = await InvokeAsActorAsync(d.X.Org, ActorKind.SystemJob, SystemActor.Id, "break_glass", "RecordSignatureService", "SignAsync", d.Rec,
            new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(ex), $"break-glass is refused human_only: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        Assert.Equal(attempts, await AttemptsAsync(fx, d.X.Org, d.Marcus.Id));
    }

    [Fact] // REC-19-AC4: the delegation revoked, the delegate's request sent five times with one operation id: every call refused alike (403), no signature
    public async Task REC19_AC4_GivenRevokedDelegation_WhenReplayedFiveTimes_ThenRefusedAlike()
    {
        var x = await OrgAsync(fx, "r15-19a4");
        Now = Day16(8);
        var marcus = await SignerAsync(fx, x, "Marcus", "view", "create", "edit", "sign", "approve");
        var dana = await SignerAsync(fx, x, "Dana", "view");
        var rec = await SlottedAsync(marcus.Client, x, "R-200");
        var del = await DelegateAsync(marcus.Client, dana.Id, x.South);
        Now = Day16(9);
        Assert.True((await marcus.Client.PostAsync($"{Delegations}/{del}/revoke", new { reason = "Back from leave (QA)" })).IsSuccessStatusCode, "the delegation is revoked");
        Now = Day16(9, 5);
        var op = Guid.NewGuid().ToString();
        var bodies = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var res = await SignAsync(fx, dana, rec, 1, F.Password, version: 1, op: op);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            bodies.Add(Regex.Replace(await res.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", string.Empty));
        }

        Assert.Single(bodies.Distinct(StringComparer.Ordinal));
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
    }

    [Fact] // REC-19-AC5: Bravo's delegate (a Bravo delegation) posts to Alpha's record: never stored, the answer is the same as for a random id, nothing in Alpha; control: Alpha's Marcus signs, 200
    public async Task REC19_AC5_GivenBravoDelegation_WhenPostingAlphaRecord_ThenNoLeakAndControl()
    {
        var a = await DelegationWorldAsync("r15-19a5", delegate_: false);
        var b = await DelegationWorldAsync("r15-19a5b");
        var random = await SignAsync(fx, b.Dana, Guid.CreateVersion7(), 1, F.Password, version: 1);
        var alpha = await SignAsync(fx, b.Dana, a.Rec, 1, F.Password, version: 1);
        Assert.False(alpha.IsSuccessStatusCode);
        Assert.Equal(random.StatusCode, alpha.StatusCode);
        Assert.Equal(Regex.Replace(await random.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", string.Empty), Regex.Replace(await alpha.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", string.Empty));
        Assert.Equal(0L, await SigCountAsync(fx, a.X.Org, a.Rec));
        Assert.Equal(0L, await RowsWithAsync(fx, a.X.Org, Refused, b.Dana.Id.ToString()));
        await SignOkAsync(fx, a.Marcus, a.Rec, 1);
    }

    // ============================================================================ REC-21

    [Theory] // REC-21-AC1: every non-person ActorKind (the enum read at run time) is refused 403 signature_human_only at the record signing service; no signature row; exactly one records.signature.refused row carrying the actor kind
    [MemberData(nameof(NonPersons))]
    public async Task REC21_AC1_GivenNonPersonKind_WhenSigning_ThenHumanOnlyAndOneRowWithKind(ActorKind kind)
    {
        var d = await DelegationWorldAsync("r15-21a1-" + DbKind(kind)[..Math.Min(6, DbKind(kind).Length)], delegate_: false);
        var actor = kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
        var before = await RowsByActorKindAsync(fx, d.X.Org, Refused, DbKind(kind));
        var ex = await InvokeAsActorAsync(d.X.Org, kind, actor, kind.ToString().ToLowerInvariant(), "RecordSignatureService", "SignAsync", d.Rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(ex), $"{kind}: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        Assert.Equal(before + 1, await RowsByActorKindAsync(fx, d.X.Org, Refused, DbKind(kind)));
    }

    [Theory] // REC-21-AC2: a person's id acting through an import batch, a sync replay, a rule or an AI hook is refused signature_human_only with one refusal row
    [InlineData("import_batch")]
    [InlineData("sync")]
    [InlineData("rule")]
    [InlineData("ai")]
    public async Task REC21_AC2_GivenRefusedSourceUnderPerson_WhenSigning_ThenHumanOnlyWithRow(string source)
    {
        var d = await DelegationWorldAsync("r15-21a2-" + source[..Math.Min(4, source.Length)], delegate_: false);
        var before = await AuditAboutAsync(fx, d.X.Org, Refused, d.Rec);
        var ex = await InvokeAsActorAsync(d.X.Org, ActorKind.User, d.Marcus.Id, source, "RecordSignatureService", "SignAsync", d.Rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(ex), $"{source}: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        Assert.Equal(before + 1, await AuditAboutAsync(fx, d.X.Org, Refused, d.Rec));
    }

    [Fact] // REC-21-AC2: a service account asking for the pack_records.sign scope is refused at creation (a sign verb is never a machine scope)
    public async Task REC21_AC2_GivenServiceAccount_WhenSignScopeRequested_ThenRefused()
    {
        var x = await OrgAsync(fx, "r15-21a2s");
        Now = Day16(8);
        var res = await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts", new { name = "Records feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes = new[] { "pack_records.sign" } });
        Assert.True((int)res.StatusCode is 400 or 403 or 422, $"a sign scope for a machine: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // REC-21-AC3 (PD10, F1620): with the refusal audit unit forced to fail, a service-account signing is not a clean 403 (the refusal cannot be recorded, a server error); with the audit working the same call is the 403 human_only refusal with its row
    public async Task REC21_AC3_GivenRefusalAuditFails_WhenServiceAccountSigns_ThenServerErrorNotCleanRefusal()
    {
        var d = await DelegationWorldAsync("r15-21a3", delegate_: false);
        var actor = Guid.CreateVersion7();
        var failed = await R9Calc.WithAuditRefusedAsync(fx, d.X.Org, Refused, () => InvokeAsActorAsync(d.X.Org, ActorKind.ServiceAccount, actor, "api", "RecordSignatureService", "SignAsync", d.Rec,
            new { slotNo = 1, recordVersion = 1, password = fx.Password }));
        Assert.True(failed is not null && failed is not CodedException { Status: 403 }, $"the refusal fails closed: {failed?.GetType().Name} {failed?.Message}");
        Assert.Equal(0L, await SigCountAsync(fx, d.X.Org, d.Rec));
        var ok = await InvokeAsActorAsync(d.X.Org, ActorKind.ServiceAccount, actor, "api", "RecordSignatureService", "SignAsync", d.Rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(IsHumanOnly(ok), $"with the audit working: {ok?.GetType().Name} {ok?.Message}");
    }

    [Fact] // REC-21-AC3 (API, F1620): the record signing route with the refusal audit forced to fail answers 500 for an out-of-order slot refusal (every signing refusal fails closed); with the audit working it is the 409 with its row
    public async Task REC21_AC3_GivenRefusalAuditFails_WhenRouteRefuses_Then500()
    {
        var d = await DelegationWorldAsync("r15-21a3r", delegate_: false);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, d.X.Org, Refused, () => SignAsync(fx, d.Marcus, d.Rec, 3));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        await R9Calc.RefusedAsync(await SignAsync(fx, d.Marcus, d.Rec, 3), 409, OutOfOrder, null, "control: audit working");
    }

    [Fact] // REC-21-AC4: an Alpha API key posting to a Bravo record id writes no row in Bravo and is refused; the same refused service call five times writes five refusal rows (one per attempt) and no signature; control: Dana signs her own slot, 200
    public async Task REC21_AC4_GivenApiKeyAndRepeats_WhenSigning_ThenRefusedEachTimeAndControl()
    {
        var a = await DelegationWorldAsync("r15-21a4", delegate_: false);
        var b = await DelegationWorldAsync("r15-21a4b", delegate_: false);
        var key = await ServiceKeyAsync(a.X);
        using (var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }))
        {
            http.DefaultRequestHeaders.Add("X-Api-Key", key);
            http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
            var res = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, SignaturesPath(b.Rec), SigBody(1, 1, null, null));
            Assert.True((int)res.StatusCode is 401 or 403 or 404, $"Alpha key on a Bravo record: {(int)res.StatusCode}");
        }

        Assert.Equal(0L, await SigCountAsync(fx, b.X.Org, b.Rec));
        var before = await RowsByActorKindAsync(fx, a.X.Org, Refused, "service_account");
        var actor = Guid.CreateVersion7();
        for (var i = 0; i < 5; i++)
            Assert.True(IsHumanOnly(await InvokeAsActorAsync(a.X.Org, ActorKind.ServiceAccount, actor, "api", "RecordSignatureService", "SignAsync", a.Rec, new { slotNo = 1, recordVersion = 1, password = fx.Password })));
        Assert.Equal(before + 5, await RowsByActorKindAsync(fx, a.X.Org, Refused, "service_account"));
        Assert.Equal(0L, await SigCountAsync(fx, a.X.Org, a.Rec));
        await SignOkAsync(fx, a.Marcus, a.Rec, 1);
    }

    private static async Task<string> ServiceKeyAsync(R9Calc.Ctx x)
    {
        string[] scopes = ["pack_records.view"];
        var account = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts", new { name = "Records feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes }), "service account"));
        return (string)(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/service-accounts/{account}/keys", new { label = "qa key", scopes, expiresOn = new DateOnly(2027, 6, 1) }), "key"))["key"]!;
    }
}
