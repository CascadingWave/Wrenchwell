using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-13 (Run 15 final review C6 remainder: the throttle-0-off half was fixed in fb5b5696 and is pinned by
/// Run15FinalReviewTests.C6; fix-diff N1): the authenticator check records the factor whose code matched, and the rule editor floors
/// signature.failure_throttle_count at 1. Contract: SignInService gains <c>internal Task&lt;Guid?&gt; VerifyTotpFactorAsync(Guid userId, string code,
/// CancellationToken ct)</c> (the matching factor id, null for no match or a replay in the same step); VerifyTotpAsync = VerifyTotpFactorAsync is
/// not null (one implementation). CredentialCheckService.CompleteAsync writes that id to app.credential_check.factor_id and to the
/// identity.credentialcheck.passed payload (factor_id). POST /rules/drafts with workorders.signature value signature.failure_throttle_count below 1
/// answers 422 with the field error key "values.signature.failure_throttle_count" and the text "Use 1 or more; to switch the lock off use the
/// disable-count rule" (1 drafts). World: R15c E1; Ira Chen of the entry is Rosalie. F1 is her enrolled authenticator (07:00); F2 a second
/// authenticator app inserted by the harness (enrolled 13:30Z, after F1 at 13:00Z = 07:00 local; verified, its secret protected with the host's data protection, purpose
/// MfaService.SecretPurpose). The open check is an owner-inserted pending row (R15c.InsertCheckAsync). Red first: AC1 (F1 recorded today), AC3 (0
/// drafts today). AC2 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR4CredentialCheckFactorTests(TestDatabase fx)
{
    public const string FloorText = "Use 1 or more; to switch the lock off use the disable-count rule";

    /// <summary>A second, verified authenticator factor for the person (enrolled 2027-01-18 13:30Z = 07:30 local, after F1 at 13:00Z); its id and secret.</summary>
    private async Task<(Guid Id, byte[] Secret)> SecondFactorAsync(Guid org, Guid user)
    {
        var secret = RandomNumberGenerator.GetBytes(20);
        var sealedSecret = Host(fx).Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(MfaService.SecretPurpose).Protect(secret);
        var id = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.mfa_factor (org_id, id, user_id, kind, label, enrolled_at, verified_at, active, secret_enc, created_by, updated_by)
            VALUES (@o, @i, @u, 'authenticator_app', 'QA second phone', '2027-01-18T13:30:00Z', '2027-01-18T13:30:00Z', true, @s, @u, @u)
            """, ("o", org), ("i", id), ("u", user), ("s", sealedSecret));
        return (id, secret);
    }

    /// <summary>The code of <paramref name="secret"/> at a step the person has not used yet (the mutable clock moves on by 30 s when needed).</summary>
    private static string CodeFrom(R2Pack.Person p, byte[] secret)
    {
        while (Totp.StepAt(Now) <= p.LastStep) Now = Now.AddSeconds(30);
        var step = Totp.StepAt(Now);
        p.LastStep = step;
        return Totp.Code(secret, step);
    }

    private Task<HttpResponseMessage> CompleteAsync(ApiClient c, string code, Guid? checkId = null) =>
        R9Calc.OpPostAsync(c, R15c.MyCheck, checkId is { } id ? new { checkId = id, code } : new { code });

    private Task<string> FactorOfAsync(Guid org, Guid check) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(factor_id::text, '') FROM app.credential_check WHERE id = @i", ("i", check)));

    private Task<string> PassedTextAsync(Guid org, Guid check) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(new_value::text, ' | '), '') FROM audit.audit_event WHERE action = @a AND entity_id = @i",
            ("a", R15c.CheckPassed), ("i", check)));

    [Fact] // FX16-13-AC1 (red first: F1 recorded today): Ira has F1 (enrolled first) and F2; she completes the open check with a code from F2: passed, factor_id = F2, identity.credentialcheck.passed names F2
    public async Task FX16_13_AC1_GivenTwoFactors_WhenCodeOfSecond_ThenSecondRecorded()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-cf13a1");
        var f1 = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.mfa_factor WHERE user_id = @u AND kind = 'authenticator_app' ORDER BY enrolled_at LIMIT 1", ("u", w.Rosalie.Id)));
        var (f2, secret2) = await SecondFactorAsync(w.X.Org, w.Rosalie.Id);
        var check = await R15c.InsertCheckAsync(fx, w.X.Org, w.Rosalie.Id);
        Now = Day16(10);

        await R9Calc.OkAsync(await CompleteAsync(w.Rosalie.Client, CodeFrom(w.Rosalie, secret2)), "Ira completes the check with her second phone");
        Assert.StartsWith("passed", (await R15c.CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id))[0], StringComparison.Ordinal);
        Assert.Equal(f2.ToString(), await FactorOfAsync(w.X.Org, check));
        var passed = await PassedTextAsync(w.X.Org, check);
        Assert.Contains(f2.ToString(), passed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(f1.ToString(), passed, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX16-13-AC1 (control): a code of F1 records F1
    public async Task FX16_13_AC1_GivenTwoFactors_WhenCodeOfFirst_ThenFirstRecorded()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-cf13a1c");
        var f1 = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.mfa_factor WHERE user_id = @u AND kind = 'authenticator_app' ORDER BY enrolled_at LIMIT 1", ("u", w.Rosalie.Id)));
        await SecondFactorAsync(w.X.Org, w.Rosalie.Id);
        var check = await R15c.InsertCheckAsync(fx, w.X.Org, w.Rosalie.Id);
        Now = Day16(10);
        await R9Calc.OkAsync(await CompleteAsync(w.Rosalie.Client, CodeOf(w.Rosalie)), "Ira completes the check with her first phone");
        Assert.Equal(f1.ToString(), await FactorOfAsync(w.X.Org, check));
    }

    [Fact] // FX16-13-AC2 (negative, pin): a wrong code, then the F2 code already used in this time step (spent by a sign-in): each 422 on code, one attempt_failed row each, the check stays pending with no factor
    public async Task FX16_13_AC2_GivenWrongAndReplayedCode_WhenCompleted_Then422AndNoFactor()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-cf13a2");
        var (_, secret2) = await SecondFactorAsync(w.X.Org, w.Rosalie.Id);
        var check = await R15c.InsertCheckAsync(fx, w.X.Org, w.Rosalie.Id);
        Now = Day16(10);
        var failed = await R9Calc.AuditAsync(fx, w.X.Org, R15c.CheckAttemptFailed);

        var wrong = await R9Calc.RefusedAsync(await CompleteAsync(w.Rosalie.Client, "000000"), 422, null, null, "a wrong code");
        Assert.Contains("code", wrong, StringComparison.Ordinal);

        // the F2 code of this step is spent by a sign-in on another device first (VerifyTotpAsync stores last_used_at for the step)
        var code2 = CodeFrom(w.Rosalie, secret2);
        var device = new ApiClient(Host(fx));
        var signIn = await ApiClient.JsonAsync(await device.PostAsync("/api/v1/auth/sign-in", new { organization = w.X.O.Org.Code, email = w.Rosalie.Email, password = fx.Password }));
        Assert.Equal("mfa_required", (string?)signIn["status"]);
        var verified = await ApiClient.JsonAsync(await device.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)signIn["ticket"]!, code = code2, recoveryCode = (string?)null }));
        Assert.Equal("signed_in", (string?)verified["status"]);

        var replay = await R9Calc.RefusedAsync(await CompleteAsync(w.Rosalie.Client, code2), 422, null, null, "the F2 code a second time in the same step");
        Assert.Contains("code", replay, StringComparison.Ordinal);
        Assert.Equal(failed + 2, await R9Calc.AuditAsync(fx, w.X.Org, R15c.CheckAttemptFailed));
        Assert.StartsWith("pending", (await R15c.CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id))[0], StringComparison.Ordinal);
        Assert.Equal(string.Empty, await FactorOfAsync(w.X.Org, check));
    }

    [Fact] // FX16-13-AC3 (red first: 0 drafts today): an administrator drafting workorders.signature with signature.failure_throttle_count 0 gets 422 on the value with the floor text; 1 drafts (control)
    public async Task FX16_13_AC3_GivenThrottleZero_WhenRuleDrafted_Then422AndOneDrafts()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-cf13a3");
        object Body(int n) => new
        {
            name = "workorders.signature", effectiveFrom = "2027-01-18", sourceCitation = "QA plant policy (Run 16 R4)",
            values = new[] { new { key = "signature.failure_throttle_count", number = (decimal?)n, unit = "failed attempts" } },
        };

        var zero = await R9Calc.RefusedAsync(await w.X.AdminA.PostAsync("/api/v1/rules/drafts", Body(0)), 422, null, FloorText, "throttle count 0");
        Assert.Contains("signature.failure_throttle_count", zero, StringComparison.Ordinal);
        var negative = await w.X.AdminA.PostAsync("/api/v1/rules/drafts", Body(-1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, negative.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.signature' AND status = 'draft'"));

        var one = await R9Calc.OkAsync(await w.X.AdminA.PostAsync("/api/v1/rules/drafts", Body(1)), "throttle count 1");
        Assert.True(R9Calc.G(one, "id") is not null, "the draft answers its id: " + one.ToJsonString());
    }

    [Fact] // FX16-13-AC4 (concurrency, pin): two completions of the same check at once (F1 on one device, F2 on another, same step): one passed row, the other 409 credential_check_not_open; one passed audit row
    public async Task FX16_13_AC4_GivenTwoCompletionsAtOnce_WhenRun_ThenOnePassed()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-cf13a4");
        var (_, secret2) = await SecondFactorAsync(w.X.Org, w.Rosalie.Id);
        var second = await SignInAgainAsync(fx, w.X, w.Rosalie);
        var check = await R15c.InsertCheckAsync(fx, w.X.Org, w.Rosalie.Id);
        Now = Day16(10);
        while (Totp.StepAt(Now) <= w.Rosalie.LastStep) Now = Now.AddSeconds(30);
        var step = Totp.StepAt(Now);
        w.Rosalie.LastStep = step;
        var c1 = Totp.Code(w.Rosalie.Secret, step);
        var c2 = Totp.Code(secret2, step);

        var results = await Task.WhenAll(CompleteAsync(w.Rosalie.Client, c1, check), CompleteAsync(second, c2, check));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(results.Single(r => !r.IsSuccessStatusCode), 409, "credential_check_not_open", null, "the second completion at once");
        Assert.Single(await R15c.CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id), r => r.StartsWith("passed", StringComparison.Ordinal));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @i", ("a", R15c.CheckPassed), ("i", check)));
    }

    [Fact] // FX16-13-AC4 (isolation with a control): Bravo's Rosalie naming Alpha's check id gets the unknown-id 404 (same body as a random id); Alpha's check stays pending
    public async Task FX16_13_AC4_GivenBravoUser_WhenCompletingAlphaCheck_Then404()
    {
        var a = await R15c.WorldAsync(fx, "r16-r4-cf13a4i");
        var b = await R15c.WorldAsync(fx, "r16-r4-cf13a4ib");
        var check = await R15c.InsertCheckAsync(fx, a.X.Org, a.Rosalie.Id);
        await R15c.InsertCheckAsync(fx, b.X.Org, b.Rosalie.Id);
        Now = Day16(10);
        var random = await R15.NotFoundAsync(await CompleteAsync(b.Rosalie.Client, CodeOf(b.Rosalie), Guid.CreateVersion7()), "random check id");
        Assert.Equal(random, await R15.NotFoundAsync(await CompleteAsync(b.Rosalie.Client, CodeOf(b.Rosalie), check), "Bravo names Alpha's check"));
        Assert.StartsWith("pending", (await R15c.CheckRowsAsync(fx, a.X.Org, a.Rosalie.Id))[0], StringComparison.Ordinal);
        Assert.Equal(string.Empty, await FactorOfAsync(a.X.Org, check));
    }
}
