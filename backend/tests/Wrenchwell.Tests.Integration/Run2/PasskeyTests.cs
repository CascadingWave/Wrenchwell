using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round C, C-02: passkeys (WebAuthn) as a SECOND factor only (decision D3, Identity addendum section 3; Gate 3
/// ruling Q1: adding a passkey needs a signed-in session, no recent-auth step-up). The browser is replaced by
/// <see cref="SoftAuthenticator"/>. The host's relying party is set for these tests: Fido2:ServerDomain=localhost,
/// Fido2:Origins=https://localhost (host settings, in-memory configuration AND the WW_ environment variables while the host
/// is built, as Run2/CredentialRateLimitTests does). Error codes are read from the answer's top-level "code" property.
/// Isolation of app.passkey is the Database Engineer's PasskeyIsolationTests (not duplicated here).
/// </summary>
public sealed class PasskeyTests(TestDatabase fx)
{
    private const string Origin = "https://localhost";
    private const string RpId = "localhost";
    private const string GenericFailure = "We could not sign you in with those details. Check them and try again.";

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _host;
    private static WebApplicationFactory<Program>? _lateHost;

    // ------------------------------------------------------------------------------------------------ hosts and helpers

    private WebApplicationFactory<Program> Host => _host ??= Build(null);

    /// <summary>The same installation six minutes in the future (IClock moved): a challenge token older than 5 minutes.</summary>
    private WebApplicationFactory<Program> LateHost => _lateHost ??= Build(TimeSpan.FromMinutes(6));

    private sealed class ShiftedClock(TimeSpan shift) : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + shift;
    }

    private WebApplicationFactory<Program> Build(TimeSpan? shift)
    {
        lock (HostGate)
        {
            _ = fx.Api;
            var values = new Dictionary<string, string?> { ["Fido2:ServerDomain"] = RpId, ["Fido2:Origins"] = Origin };
            var host = fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Fido2:ServerDomain", RpId);
                b.UseSetting("Fido2:Origins", Origin);
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
                if (shift is { } s) b.ConfigureTestServices(sv => sv.AddSingleton<IClock>(new ShiftedClock(s)));
            });
            var before = (Environment.GetEnvironmentVariable("WW_Fido2__ServerDomain"), Environment.GetEnvironmentVariable("WW_Fido2__Origins"));
            try
            {
                Environment.SetEnvironmentVariable("WW_Fido2__ServerDomain", RpId);
                Environment.SetEnvironmentVariable("WW_Fido2__Origins", Origin);
                _ = host.Server;
            }
            finally
            {
                Environment.SetEnvironmentVariable("WW_Fido2__ServerDomain", before.Item1);
                Environment.SetEnvironmentVariable("WW_Fido2__Origins", before.Item2);
            }

            return host;
        }
    }

    private static async Task<JsonObject> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : (JsonNode.Parse(text) as JsonObject) ?? new JsonObject();
    }

    private static async Task<JsonObject> Ok(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    private static async Task Refused(HttpResponseMessage res, HttpStatusCode status, string? code, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == status, $"{what}: expected {(int)status}, got {(int)res.StatusCode}: {text}");
        if (code is not null) Assert.True((string?)(await Json(res))["code"] == code, $"{what}: expected code {code}: {text}");
    }

    private async Task<(Guid Org, string Code)> OrgAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        return (o.Org.OrgId, o.Org.Code);
    }

    private async Task<(string Email, Guid Id)> NewUserAsync(Guid org, string code, string name)
    {
        var email = $"pk.{Guid.NewGuid():N}"[..18] + $"@{code}.test";
        var id = await fx.CreateUserAsync(org, name, email, BaselineRoles.Technician);
        return (email, id);
    }

    /// <summary>A person with a TOTP factor and a session on the passkey host.</summary>
    private async Task<(ApiClient Client, string Email, Guid Id)> TotpUserAsync(Guid org, string code, string name)
    {
        var (email, id) = await NewUserAsync(org, code, name);
        return (await ApiClient.SignInWithEnrolmentAsync(Host, code, email, fx.Password), email, id);
    }

    private static async Task<(JsonObject Options, string Token)> RegisterOptionsAsync(ApiClient c)
    {
        var body = await Ok(await c.PostAsync("/api/v1/account/mfa/passkey/register/options", new { }), "register/options");
        return (body["options"]!.AsObject(), (string)body["challengeToken"]!);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(ApiClient c, string token, JsonObject attestation, string label) =>
        c.PostAsync("/api/v1/account/mfa/passkey/register/confirm", new { challengeToken = token, attestation, label });

    /// <summary>Adds a passkey from My account; returns the confirm answer (factorId, recoveryCodes).</summary>
    private static async Task<JsonObject> AddPasskeyAsync(ApiClient c, SoftAuthenticator a, string label)
    {
        var (options, token) = await RegisterOptionsAsync(c);
        return await Ok(await ConfirmAsync(c, token, a.Register(options, Origin), label), "register/confirm");
    }

    /// <summary>The password step for a person with factors: mfa_required with the ticket and the methods.</summary>
    private async Task<(ApiClient Client, string Ticket, JsonObject Body)> PasswordStepAsync(string code, string email)
    {
        var c = new ApiClient(Host);
        var body = await Ok(await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password }), "sign-in");
        Assert.Equal("mfa_required", (string?)body["status"]);
        return (c, (string)body["ticket"]!, body);
    }

    private static string[] Methods(JsonObject signIn) => signIn["methods"] is JsonArray a ? [.. a.Select(x => (string)x!)] : [];

    private static async Task<(JsonObject Options, string Token)> AssertOptionsAsync(ApiClient c, string ticket)
    {
        var body = await Ok(await c.PostAsync("/api/v1/auth/mfa/passkey/options", new { ticket }), "passkey/options");
        return (body["options"]!.AsObject(), (string)body["challengeToken"]!);
    }

    private static Task<HttpResponseMessage> VerifyAsync(ApiClient c, string ticket, string token, JsonObject assertion) =>
        c.PostAsync("/api/v1/auth/mfa/passkey/verify", new { ticket, challengeToken = token, assertion });

    /// <summary>Password, then the passkey (counter as set on the authenticator): the verify answer.</summary>
    private async Task<(ApiClient Client, HttpResponseMessage Res)> PasskeySignInAsync(string code, string email, SoftAuthenticator a)
    {
        var (c, ticket, _) = await PasswordStepAsync(code, email);
        var (options, token) = await AssertOptionsAsync(c, ticket);
        return (c, await VerifyAsync(c, ticket, token, a.GetAssertion(options, Origin, RpId)));
    }

    private Task<long> AuditAsync(Guid org, string action, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (actor_id = @u OR entity_id = @u OR to_jsonb(audit_event)::text LIKE '%' || @t || '%')",
            ("a", action), ("u", user), ("t", user.ToString()));

    private Task<long> PasskeyRowsAsync(byte[] credentialId) =>
        SuperScalarAsync("SELECT count(*) FROM app.passkey WHERE credential_id = @c", ("c", credentialId));

    private async Task<long> SuperScalarAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(conn, sql, p);
    }

    private static async Task<JsonArray> FactorsAsync(ApiClient c) =>
        (JsonNode.Parse(await (await c.GetAsync("/api/v1/account/mfa")).Content.ReadAsStringAsync()) as JsonArray)!;

    private Task<long> RecoveryCodeCountRuleAsync(Guid org) =>
        fx.CountAsync(org, "SELECT v.value_number::bigint FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id WHERE s.org_id IS NULL AND s.name = 'platform.security_defaults' AND s.status = 'approved' AND v.rule_key = 'mfa.recovery_code_count' ORDER BY s.version DESC LIMIT 1");

    // ------------------------------------------------------------------------------------------------ AC1 enrolment

    [Fact] // C-02 AC1: forced first-time setup with a passkey: recovery codes (rule mfa.recovery_code_count) once, signed in, factor listed
    public async Task C02_AC1_GivenFirstSignInSetup_WhenPasskeyEnrolled_ThenSignedInWithRecoveryCodesAndFactorListed()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (email, user) = await NewUserAsync(org, code, "Pia Passkey");
        using var a = new SoftAuthenticator();
        var c = new ApiClient(Host);
        var signIn = await Ok(await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password }), "sign-in");
        Assert.Equal("mfa_enrolment_required", (string?)signIn["status"]);
        var ticket = (string)signIn["ticket"]!;

        var opts = await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/options", new { ticket }), "enrol/passkey/options");
        var options = opts["options"]!.AsObject();
        Assert.Equal(RpId, (string?)options["rp"]?["id"]);
        Assert.Equal("required", (string?)options["authenticatorSelection"]?["userVerification"]);
        var confirm = await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/confirm",
            new { ticket, challengeToken = (string)opts["challengeToken"]!, attestation = a.Register(options, Origin), label = "Work laptop" }), "enrol/passkey/confirm");
        Assert.True((bool)confirm["signedIn"]!);
        Assert.True(c.HasSession, "the forced enrolment confirm sets the session cookie");
        var codes = confirm["recoveryCodes"]!.AsArray();
        Assert.Equal(await RecoveryCodeCountRuleAsync(org), codes.Count);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/auth/me")).StatusCode);

        var factors = await FactorsAsync(c);
        var f = Assert.Single(factors);
        Assert.Equal("passkey", (string?)f!["kind"]);
        Assert.Equal("Work laptop", (string?)f["label"]);
        Assert.Equal(1L, await AuditAsync(org, "identity.passkey.registered", user));
    }

    [Fact] // C-02 AC1: from My account, the person's FIRST factor: active with the label; credential row stored; recovery codes; audit without key material; a second passkey gets no codes
    public async Task C02_AC1_GivenSignedInWithoutFactor_WhenPasskeyAddedFromAccount_ThenStoredWithCodesAuditedAndSecondGetsNone()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, user) = await TotpUserAsync(org, code, "Fern First");
        // test setup: the person's authenticator was reset while this session stays (no active factor, no unused recovery codes)
        await fx.AsAppAsync(org, x => Sql.ExecAsync(x, "UPDATE app.mfa_factor SET active = false, row_version = row_version + 1 WHERE user_id = @u", ("u", user)), commit: true);
        await fx.AsAppAsync(org, x => Sql.ExecAsync(x, "UPDATE app.recovery_code SET voided_at = now(), row_version = row_version + 1 WHERE user_id = @u AND voided_at IS NULL AND used_at IS NULL", ("u", user)), commit: true);
        Assert.Empty(await FactorsAsync(c));

        using var a = new SoftAuthenticator { Counter = 0 };
        var first = await AddPasskeyAsync(c, a, "Office key");
        Assert.False(string.IsNullOrEmpty((string?)first["factorId"]));
        Assert.Equal(await RecoveryCodeCountRuleAsync(org), first["recoveryCodes"]!.AsArray().Count);

        var listed = Assert.Single(await FactorsAsync(c));
        Assert.Equal("passkey", (string?)listed!["kind"]);
        Assert.Equal("Office key", (string?)listed["label"]);
        Assert.False(string.IsNullOrEmpty((string?)listed["enrolledAt"]));

        var row = Assert.Single(await fx.AsAppAsync(org, x => Sql.RowsAsync(x, """
            SELECT length(p.public_key) > 0, p.sign_count, array_to_string(ARRAY(SELECT unnest(p.transports) ORDER BY 1), ','), coalesce(p.aaguid::text, 'null'),
                   p.uv_initialized, p.backup_eligible, p.backed_up, f.kind, f.label, f.active
            FROM app.passkey p JOIN app.mfa_factor f ON f.org_id = p.org_id AND f.id = p.mfa_factor_id WHERE p.credential_id = @c
            """, ("c", a.CredentialId))));
        Assert.Equal($"True|0|hybrid,internal|{a.Aaguid}|True|False|False|passkey|Office key|True", row);

        var audit = Assert.Single(await fx.AsAppAsync(org, x => Sql.RowsAsync(x,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE action = 'identity.passkey.registered' AND to_jsonb(e)::text LIKE '%Office key%'")));
        Assert.Contains(a.Aaguid.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("internal", audit, StringComparison.Ordinal);
        foreach (var secret in new[] { Convert.ToBase64String(a.CosePublicKey()), SoftAuthenticator.B64Url(a.CosePublicKey()), Convert.ToBase64String(a.PublicX), SoftAuthenticator.B64Url(a.PublicX), Convert.ToHexString(a.PublicX) })
        {
            Assert.DoesNotContain(secret, audit, StringComparison.OrdinalIgnoreCase);
        }

        using var b = new SoftAuthenticator();
        var second = await AddPasskeyAsync(c, b, "Phone");
        Assert.True(second["recoveryCodes"] is null, "a second passkey returns recoveryCodes null");
        Assert.Equal(2, (await FactorsAsync(c)).Count);
    }

    [Fact] // C-02 AC1: a person who already has an authenticator app adds a passkey: no new recovery codes
    public async Task C02_AC1_GivenTotpUser_WhenPasskeyAdded_ThenRecoveryCodesNull()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, _) = await TotpUserAsync(org, code, "Tom Totp");
        using var a = new SoftAuthenticator();
        var r = await AddPasskeyAsync(c, a, "Key");
        Assert.True(r["recoveryCodes"] is null, "recoveryCodes is null when another verified factor exists");
        Assert.Contains(await FactorsAsync(c), f => (string?)f!["kind"] == "passkey" && (string?)f["label"] == "Key");
    }

    [Fact] // C-02 (Orchestrator's point): no session -> 401 on register options, register confirm and remove
    public async Task C02_GivenNoSession_WhenRegisterOrRemove_Then401()
    {
        var anon = new ApiClient(Host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/api/v1/account/mfa/passkey/register/options", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/api/v1/account/mfa/passkey/register/confirm",
            new { challengeToken = "x", attestation = new { id = "x" }, label = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync($"/api/v1/account/mfa/{Guid.NewGuid()}/remove", new { })).StatusCode);
    }

    // ------------------------------------------------------------------------------------------------ challenge and attestation checks

    [Fact] // C-02: a tampered challenge token -> 400 passkey_challenge_invalid; nothing stored
    public async Task C02_GivenTamperedChallengeToken_WhenConfirming_Then400ChallengeInvalid()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, _) = await TotpUserAsync(org, code, "Tara Tamper");
        using var a = new SoftAuthenticator();
        var (options, token) = await RegisterOptionsAsync(c);
        var tampered = token[..^4] + (token[^4] == 'A' ? 'B' : 'A') + token[^3..];
        await Refused(await ConfirmAsync(c, tampered, a.Register(options, Origin), "K"), HttpStatusCode.BadRequest, "passkey_challenge_invalid", "tampered token");
        Assert.Equal(0L, await PasskeyRowsAsync(a.CredentialId));
    }

    [Fact] // C-02: another person's challenge token -> 400 passkey_challenge_invalid
    public async Task C02_GivenOtherUsersChallengeToken_WhenConfirming_Then400ChallengeInvalid()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (alice, _, _) = await TotpUserAsync(org, code, "Ann Owner");
        var (bob, _, _) = await TotpUserAsync(org, code, "Ben Other");
        using var a = new SoftAuthenticator();
        var (bobOptions, bobToken) = await RegisterOptionsAsync(bob);
        await Refused(await ConfirmAsync(alice, bobToken, a.Register(bobOptions, Origin), "K"), HttpStatusCode.BadRequest, "passkey_challenge_invalid", "token of another user");
        Assert.Equal(0L, await PasskeyRowsAsync(a.CredentialId));
    }

    [Fact] // C-02: a challenge token older than 5 minutes (the installation's clock 6 minutes later) -> 400; control: the same token in time succeeds
    public async Task C02_GivenChallengeTokenOlderThanFiveMinutes_WhenConfirming_Then400ChallengeInvalid()
    {
        // Contract: the token's 5-minute limit is measured on IClock (the host's clock), so the test moves that clock.
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, _) = await TotpUserAsync(org, code, "Eve Expired");
        using var a = new SoftAuthenticator();
        var (options, token) = await RegisterOptionsAsync(c);
        var attestation = a.Register(options, Origin);
        var late = c.Clone(LateHost);
        await Refused(await ConfirmAsync(late, token, attestation, "K"), HttpStatusCode.BadRequest, "passkey_challenge_invalid", "expired token");
        Assert.Equal(0L, await PasskeyRowsAsync(a.CredentialId));
        // negative control: in time, the very same token and attestation are accepted
        await Ok(await ConfirmAsync(c, token, attestation, "K"), "same token in time");
    }

    [Fact] // C-02: an authenticator without user verification (UV flag clear) -> 400 passkey_uv_required
    public async Task C02_GivenAttestationWithoutUv_WhenConfirming_Then400UvRequired()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, _) = await TotpUserAsync(org, code, "Una NoUv");
        using var a = new SoftAuthenticator { UserVerified = false };
        var (options, token) = await RegisterOptionsAsync(c);
        await Refused(await ConfirmAsync(c, token, a.Register(options, Origin), "K"), HttpStatusCode.BadRequest, "passkey_uv_required", "no UV");
        Assert.Equal(0L, await PasskeyRowsAsync(a.CredentialId));
    }

    [Fact] // C-02: wrong origin, and wrong rpIdHash -> 400, nothing stored
    public async Task C02_GivenWrongOriginOrRpIdHash_WhenConfirming_Then400AndNothingStored()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, _) = await TotpUserAsync(org, code, "Ora Origin");
        using var a = new SoftAuthenticator();
        var (o1, t1) = await RegisterOptionsAsync(c);
        await Refused(await ConfirmAsync(c, t1, a.Register(o1, "https://evil.example"), "K"), HttpStatusCode.BadRequest, null, "wrong origin");
        var (o2, t2) = await RegisterOptionsAsync(c);
        await Refused(await ConfirmAsync(c, t2, a.Register(o2, Origin, rpIdOverride: "evil.example"), "K"), HttpStatusCode.BadRequest, null, "wrong rpIdHash");
        Assert.Equal(0L, await PasskeyRowsAsync(a.CredentialId));
    }

    // ------------------------------------------------------------------------------------------------ AC2 sign-in

    [Fact] // C-02 AC2: password -> mfa_required with methods incl. passkey -> options (own credentials only) -> verify -> signed in; audit used; last_used_at; counter stored
    public async Task C02_AC2_GivenPasskeyUser_WhenPasswordThenPasskey_ThenSignedInAuditedAndLastUsedSet()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, email, user) = await TotpUserAsync(org, code, "Sam Signin");
        using var a1 = new SoftAuthenticator();
        using var a2 = new SoftAuthenticator();
        await AddPasskeyAsync(c, a1, "Key one");
        await AddPasskeyAsync(c, a2, "Key two");
        var (other, _, _) = await TotpUserAsync(org, code, "Oli Other");
        using var o = new SoftAuthenticator();
        await AddPasskeyAsync(other, o, "Not yours");

        var (s, ticket, body) = await PasswordStepAsync(code, email);
        var methods = Methods(body);
        Assert.Contains("passkey", methods);
        Assert.Contains("totp", methods);
        Assert.All(methods, m => Assert.Contains(m, new[] { "totp", "passkey", "recovery" }));

        var (options, token) = await AssertOptionsAsync(s, ticket);
        var allowed = options["allowCredentials"]!.AsArray().Select(x => (string)x!["id"]!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { a1.CredentialIdB64, a2.CredentialIdB64 }.OrderBy(x => x, StringComparer.Ordinal).ToArray(), allowed);
        Assert.Equal("required", (string?)options["userVerification"]);

        a1.Counter = 7;
        var verified = await Ok(await VerifyAsync(s, ticket, token, a1.GetAssertion(options, Origin, RpId)), "passkey/verify");
        Assert.Equal("signed_in", (string?)verified["status"]);
        Assert.True(s.HasSession);
        Assert.Equal(HttpStatusCode.OK, (await s.GetAsync("/api/v1/auth/me")).StatusCode);

        Assert.Equal(1L, await AuditAsync(org, "identity.passkey.used", user));
        Assert.Equal("7|True", Assert.Single(await fx.AsAppAsync(org, x => Sql.RowsAsync(x,
            "SELECT sign_count, last_used_at IS NOT NULL FROM app.passkey WHERE credential_id = @c", ("c", a1.CredentialId)))));
        Assert.Contains(await FactorsAsync(s), f => (string?)f!["label"] == "Key one" && f["lastUsedAt"] is not null);
    }

    [Fact] // C-02 AC2: the same assertion sent again (same counter) -> 401
    public async Task C02_AC2_GivenUsedAssertion_WhenReplayed_Then401()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, email, _) = await TotpUserAsync(org, code, "Rex Replay");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Key");
        var (s, ticket, _) = await PasswordStepAsync(code, email);
        var (options, token) = await AssertOptionsAsync(s, ticket);
        a.Counter = 1;
        var assertion = a.GetAssertion(options, Origin, RpId);
        await Ok(await VerifyAsync(s, ticket, token, assertion), "first use");

        var (s2, ticket2, _) = await PasswordStepAsync(code, email);
        var replay = await VerifyAsync(s2, ticket2, token, assertion);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.False(s2.HasSession);
    }

    [Fact] // C-02 AC2: counter regression -> 401 passkey_clone_suspected; the factor becomes inactive (not listed, not offered); audit clone_suspected
    public async Task C02_AC2_GivenCounterRegression_WhenVerifying_Then401CloneSuspectedAndFactorInactive()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, email, user) = await TotpUserAsync(org, code, "Cleo Clone");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Cloned key");
        a.Counter = 5;
        var (_, first) = await PasskeySignInAsync(code, email, a);
        await Ok(first, "counter 5");

        a.Counter = 3;
        var (s, regressed) = await PasskeySignInAsync(code, email, a);
        await Refused(regressed, HttpStatusCode.Unauthorized, "passkey_clone_suspected", "counter 3 after 5");
        Assert.False(s.HasSession);

        Assert.DoesNotContain(await FactorsAsync(c), f => (string?)f!["label"] == "Cloned key");
        var (_, _, body) = await PasswordStepAsync(code, email);
        Assert.DoesNotContain("passkey", Methods(body));
        Assert.Equal(1L, await AuditAsync(org, "identity.passkey.clone_suspected", user));
    }

    [Fact] // C-02 AC2: wrong passkey answers count toward lockout like wrong codes (neutral 401, then 423); a correct passkey during lockout is refused
    public async Task C02_AC2_GivenWrongAssertions_WhenThresholdReached_ThenLockedAndCorrectPasskeyRefused()
    {
        var (org, code) = await OrgAsync("r2c-pk-lock");
        await fx.SuperExecAsync("UPDATE app.tenant_configuration SET lockout_threshold = 3, row_version = row_version + 1 WHERE org_id = @o", ("o", org));
        var (c, email, _) = await TotpUserAsync(org, code, "Lou Lockout");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Key");
        var (s, ticket, _) = await PasswordStepAsync(code, email);

        for (var i = 1; i <= 3; i++)
        {
            var (options, token) = await AssertOptionsAsync(s, ticket);
            a.Counter = (uint)(10 + i);
            var res = await VerifyAsync(s, ticket, token, SoftAuthenticator.WithBadSignature(a.GetAssertion(options, Origin, RpId)));
            if (i < 3)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
                Assert.Equal(GenericFailure, (string?)(await Json(res))["detail"]);
            }
            else
            {
                Assert.Equal((HttpStatusCode)423, res.StatusCode);
                Assert.Equal("locked", (string?)(await Json(res))["status"]);
            }
        }

        var (o2, t2) = await AssertOptionsAsync(s, ticket);
        a.Counter = 50;
        var correct = await VerifyAsync(s, ticket, t2, a.GetAssertion(o2, Origin, RpId));
        Assert.Equal((HttpStatusCode)423, correct.StatusCode);
        Assert.False(s.HasSession);
    }

    [Fact] // C-02: a wrong password answers the same generic failure whether or not the person has a passkey (byte-equal, no methods)
    public async Task C02_GivenWrongPassword_WhenPasskeyUserOrNot_ThenByteEqualGenericFailure()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, pkEmail, _) = await TotpUserAsync(org, code, "Pat Haskey");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Key");
        var (_, plainEmail, _) = await TotpUserAsync(org, code, "Pip Nokey");

        var r1 = await new ApiClient(Host).PostAsync("/api/v1/auth/sign-in", new { organization = code, email = pkEmail, password = fx.Password + "-wrong" });
        var r2 = await new ApiClient(Host).PostAsync("/api/v1/auth/sign-in", new { organization = code, email = plainEmail, password = fx.Password + "-wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, r1.StatusCode);
        Assert.Equal(r2.StatusCode, r1.StatusCode);
        var b1 = await r1.Content.ReadAsStringAsync();
        Assert.Equal(await r2.Content.ReadAsStringAsync(), b1);
        Assert.DoesNotContain("methods", b1, StringComparison.Ordinal);
        Assert.DoesNotContain("passkey", b1, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // C-02: passkey options for a person without an active passkey -> 409 passkey_not_available; methods have no passkey
    public async Task C02_GivenNoPasskey_WhenPasskeyOptions_Then409NotAvailable()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (_, email, _) = await TotpUserAsync(org, code, "Nia Nokey");
        var (s, ticket, body) = await PasswordStepAsync(code, email);
        Assert.Contains("totp", Methods(body));
        Assert.DoesNotContain("passkey", Methods(body));
        await Refused(await s.PostAsync("/api/v1/auth/mfa/passkey/options", new { ticket }), HttpStatusCode.Conflict, "passkey_not_available", "no passkey");
    }

    // ------------------------------------------------------------------------------------------------ AC3 never the only way in

    [Fact] // C-02 AC3: no passwordless route: options and verify without a valid mfa ticket -> 401 (no ticket, garbage, an enrolment ticket)
    public async Task C02_AC3_GivenNoValidMfaTicket_WhenPasskeyOptionsOrVerify_Then401()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (email, _) = await NewUserAsync(org, code, "Ned Enrol");
        var c = new ApiClient(Host);
        var enrolTicket = (string)(await Ok(await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password }), "sign-in"))["ticket"]!;
        foreach (var ticket in new string?[] { null, "not-a-ticket", enrolTicket })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/mfa/passkey/options", new { ticket })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/mfa/passkey/verify", new { ticket, challengeToken = "x", assertion = new { id = "x" } })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/mfa/passkey/options", new { })).StatusCode);
        Assert.False(c.HasSession);
    }

    [Fact] // C-02 AC3: removing the only second factor (a passkey) while MFA is required for staff -> 409
    public async Task C02_AC3_GivenPasskeyIsOnlyFactor_WhenRemoved_Then409()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (email, _) = await NewUserAsync(org, code, "Oda Only");
        using var a = new SoftAuthenticator();
        var c = new ApiClient(Host);
        var ticket = (string)(await Ok(await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password }), "sign-in"))["ticket"]!;
        var opts = await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/options", new { ticket }), "enrol options");
        await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/confirm",
            new { ticket, challengeToken = (string)opts["challengeToken"]!, attestation = a.Register(opts["options"]!.AsObject(), Origin), label = "Only key" }), "enrol confirm");

        var id = (string)Assert.Single(await FactorsAsync(c))!["id"]!;
        var res = await c.PostAsync($"/api/v1/account/mfa/{id}/remove", new { });
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.True(text.Contains("You cannot remove your only second factor", StringComparison.Ordinal) || (string?)(await Json(res))["code"] == "mfa_last_factor", text);
        Assert.Single(await FactorsAsync(c));
    }

    [Fact] // C-02 AC3 / AC5: a passkey removed while another factor remains -> 204/200, audit identity.passkey.removed, the passkey row kept as history
    public async Task C02_AC3_GivenAnotherFactor_WhenPasskeyRemoved_ThenRemovedAuditedRowKept()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, _, user) = await TotpUserAsync(org, code, "Ray Remove");
        using var a = new SoftAuthenticator();
        var id = (string)(await AddPasskeyAsync(c, a, "Spare key"))["factorId"]!;
        var res = await c.PostAsync($"/api/v1/account/mfa/{id}/remove", new { });
        Assert.True(res.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK, $"remove: {(int)res.StatusCode}");
        Assert.DoesNotContain(await FactorsAsync(c), f => (string?)f!["id"] == id);
        Assert.Equal(1L, await AuditAsync(org, "identity.passkey.removed", user));
        Assert.Equal(1L, await PasskeyRowsAsync(a.CredentialId));
    }

    // ------------------------------------------------------------------------------------------------ AC4 duplicates and other organizations

    [Fact] // C-02 AC4: the same credential id again (same person, same organization, another organization) -> 400 passkey_registration_failed, neutral; one row
    public async Task C02_AC4_GivenRegisteredCredentialId_WhenRegisteredAgain_Then400NeutralAndOneRow()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (orgB, codeB) = await OrgAsync("r2c-pk-b");
        var (owner, _, _) = await TotpUserAsync(org, code, "Dee Dup");
        var (sameOrg, _, _) = await TotpUserAsync(org, code, "Dan Dup");
        var (otherOrg, _, _) = await TotpUserAsync(orgB, codeB, "Bo Bravo");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(owner, a, "Original");

        var details = new List<string?>();
        foreach (var (client, what) in new[] { (owner, "same person"), (sameOrg, "same organization"), (otherOrg, "other organization") })
        {
            using var copy = a.CloneIdWithNewKey();
            var (options, token) = await RegisterOptionsAsync(client);
            var res = await ConfirmAsync(client, token, copy.Register(options, Origin), "Copy");
            await Refused(res, HttpStatusCode.BadRequest, "passkey_registration_failed", what);
            details.Add((string?)(await Json(res))["detail"]);
        }

        Assert.Single(details.Distinct()); // the other organization's answer equals the same organization's (no tenant revealed)
        Assert.Equal(1L, await PasskeyRowsAsync(a.CredentialId));
    }

    [Fact] // C-02 AC4: organization B cannot see or remove organization A's factor (404)
    public async Task C02_AC4_GivenOtherOrganizationsFactor_WhenListedOrRemoved_ThenNotSeenAnd404()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (orgB, codeB) = await OrgAsync("r2c-pk-b");
        var (alpha, _, _) = await TotpUserAsync(org, code, "Ava Alpha");
        var (bravo, _, _) = await TotpUserAsync(orgB, codeB, "Bea Bravo");
        using var a = new SoftAuthenticator();
        var id = (string)(await AddPasskeyAsync(alpha, a, "Alpha key"))["factorId"]!;

        Assert.DoesNotContain(await FactorsAsync(bravo), f => (string?)f!["id"] == id);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.PostAsync($"/api/v1/account/mfa/{id}/remove", new { })).StatusCode);
        Assert.Contains(await FactorsAsync(alpha), f => (string?)f!["id"] == id);
    }

    [Fact] // C-02 AC4: two concurrent registrations of the same credential id (two organizations) -> exactly one row; one 200, one 400 (never 500)
    public async Task C02_AC4_GivenConcurrentRegistrationsOfSameCredentialId_WhenRaced_ThenExactlyOneRow()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (orgB, codeB) = await OrgAsync("r2c-pk-b");
        var (u1, _, _) = await TotpUserAsync(org, code, "Cal Concurrent");
        var (u2, _, _) = await TotpUserAsync(orgB, codeB, "Cy Concurrent");
        using var a = new SoftAuthenticator();
        using var b = a.CloneIdWithNewKey();
        var (o1, t1) = await RegisterOptionsAsync(u1);
        var (o2, t2) = await RegisterOptionsAsync(u2);
        var att1 = a.Register(o1, Origin);
        var att2 = b.Register(o2, Origin);

        using var start = new ManualResetEventSlim(false);
        var tasks = new[] { (u1, t1, att1), (u2, t2, att2) }.Select(x => Task.Run(async () =>
        {
            start.Wait();
            using var res = await ConfirmAsync(x.Item1, x.Item2, x.Item3, "Race");
            return (int)res.StatusCode;
        })).ToArray();
        start.Set();
        var statuses = (await Task.WhenAll(tasks)).OrderBy(s => s).ToArray();
        Assert.Equal(new[] { 200, 400 }, statuses);
        Assert.Equal(1L, await PasskeyRowsAsync(a.CredentialId));
    }

    // ------------------------------------------------------------------------------------------------ AC5 list and remove

    [Fact] // C-02 AC5: two passkeys, one removed: it no longer signs in (not offered, verify 401); the other still does
    public async Task C02_AC5_GivenTwoPasskeys_WhenOneRemoved_ThenRemovedOneFailsOtherSignsIn()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, email, _) = await TotpUserAsync(org, code, "Tia Two");
        using var keep = new SoftAuthenticator();
        using var gone = new SoftAuthenticator();
        await AddPasskeyAsync(c, keep, "Keep");
        var goneId = (string)(await AddPasskeyAsync(c, gone, "Gone"))["factorId"]!;
        var removed = await c.PostAsync($"/api/v1/account/mfa/{goneId}/remove", new { });
        Assert.True(removed.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK, $"remove: {(int)removed.StatusCode}");
        var listed = await FactorsAsync(c);
        Assert.Contains(listed, f => (string?)f!["label"] == "Keep");
        Assert.DoesNotContain(listed, f => (string?)f!["label"] == "Gone");

        var (s, ticket, _) = await PasswordStepAsync(code, email);
        var (options, token) = await AssertOptionsAsync(s, ticket);
        Assert.DoesNotContain(options["allowCredentials"]!.AsArray(), x => (string?)x!["id"] == gone.CredentialIdB64);
        gone.Counter = 9;
        Assert.Equal(HttpStatusCode.Unauthorized, (await VerifyAsync(s, ticket, token, gone.GetAssertion(options, Origin, RpId))).StatusCode);
        Assert.False(s.HasSession);

        keep.Counter = 9;
        var (s2, ok) = await PasskeySignInAsync(code, email, keep);
        await Ok(ok, "the remaining passkey");
        Assert.True(s2.HasSession);
    }

    // ------------------------------------------------------------------------------------------------ idle gap on the passkey sign-in path

    private const string StaffIdleSql =
        "UPDATE app.session SET started_at = started_at - interval '2 minutes', last_activity_at = last_activity_at - interval '2 minutes', idle_expires_at = idle_expires_at - interval '2 minutes', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL";

    [Fact] // idle gap: after a passkey sign-in, idle past the slide interval, 4 parallel GETs and a keep-alive all 200; the session stays valid
    public async Task C02_IdleGap_GivenPasskeySessionIdlePastSlideInterval_WhenFourGetsAndKeepAliveRace_ThenAll200()
    {
        var (org, code) = await OrgAsync("r2c-passkey");
        var (c, email, user) = await TotpUserAsync(org, code, "Ivy Idle");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Key");
        // only the passkey session remains: end the setup session first
        await fx.AsAppAsync(org, x => Sql.ExecAsync(x, "UPDATE app.session SET ended_at = now(), row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL", ("u", user)), commit: true);
        a.Counter = 3;
        var (s, res) = await PasskeySignInAsync(code, email, a);
        await Ok(res, "passkey sign-in");

        await fx.AsAppAsync(org, x => Sql.ExecAsync(x, StaffIdleSql, ("u", user)), commit: true);
        var calls = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/api/v1/auth/me"), (HttpMethod.Get, "/api/v1/me/preferences"), (HttpMethod.Get, "/api/v1/me/recents"),
            (HttpMethod.Get, "/api/v1/notifications/unread-count"), (HttpMethod.Post, "/api/v1/auth/keep-alive"),
        };
        var copies = calls.Select(_ => s.Clone(Host)).ToArray();
        using var start = new ManualResetEventSlim(false);
        var tasks = calls.Select((call, i) => Task.Run(async () =>
        {
            start.Wait();
            using var r = await copies[i].SendAsync(call.Method, call.Path, call.Method == HttpMethod.Post ? new { } : null);
            return $"{call.Method} {call.Path} {(int)r.StatusCode}";
        })).ToArray();
        start.Set();
        var results = await Task.WhenAll(tasks);
        Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), string.Join(", ", results));
        Assert.Equal(HttpStatusCode.OK, (await s.Clone(Host).GetAsync("/api/v1/auth/me")).StatusCode);
    }

    // ------------------------------------------------------------------------------------------------ Gate 4 /code-review (CR-01, CR-05)

    /// <summary>A person whose ONLY second factor is a passkey (forced first-time setup with a passkey, as C02_AC1).</summary>
    private async Task<(string Email, Guid Id)> PasskeyOnlyUserAsync(Guid org, string code, string name, SoftAuthenticator a)
    {
        var (email, id) = await NewUserAsync(org, code, name);
        var c = new ApiClient(Host);
        var signIn = await Ok(await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password }), "sign-in");
        Assert.Equal("mfa_enrolment_required", (string?)signIn["status"]);
        var ticket = (string)signIn["ticket"]!;
        var opts = await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/options", new { ticket }), "enrol/passkey/options");
        await Ok(await c.PostAsync("/api/v1/auth/mfa/enrol/passkey/confirm",
            new { ticket, challengeToken = (string)opts["challengeToken"]!, attestation = a.Register(opts["options"]!.AsObject(), Origin), label = "Only key" }), "enrol/passkey/confirm");
        return (email, id);
    }

    /// <summary>The person's credential lock as text ("none", or the ISO instant) and whether it reaches past now + <paramref name="days"/>.</summary>
    private Task<string> LockedUntilAsync(Guid org, Guid user, int days = 30) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(to_char(max(locked_until) AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS'), 'none') || '|' || coalesce(max(locked_until) > now() + make_interval(days => @d), false)::text || '|' || coalesce(max(locked_until) > now(), false)::text FROM app.credential WHERE user_id = @u",
            ("u", user), ("d", days)));

    [Fact] // CR-01: a clone-suspected passkey that was the ONLY second factor locks the credential far ahead; the next password sign-in is refused like a locked account (no session, no forced enrolment); audit account_locked true
    public async Task CR_01_GivenPasskeyIsOnlyFactor_WhenCloneSuspected_ThenCredentialLockedAndPasswordSignInRefused()
    {
        var (org, code) = await OrgAsync("cr01-pk-only");
        using var a = new SoftAuthenticator();
        var (email, user) = await PasskeyOnlyUserAsync(org, code, "Ona Only", a);
        a.Counter = 5;
        var (_, first) = await PasskeySignInAsync(code, email, a);
        await Ok(first, "counter 5");

        a.Counter = 3;
        var (s, regressed) = await PasskeySignInAsync(code, email, a);
        await Refused(regressed, HttpStatusCode.Unauthorized, "passkey_clone_suspected", "counter 3 after 5");
        Assert.False(s.HasSession);

        var locked = (await LockedUntilAsync(org, user)).Split('|');
        Assert.True(locked[1] == "true", $"the credential is locked far ahead (locked_until {locked[0]})");
        Assert.Equal(1L, await fx.CountAsync(org,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'identity.passkey.clone_suspected' AND to_jsonb(audit_event)::text LIKE '%' || @u || '%' AND new_value->>'account_locked' = 'true'",
            ("u", user.ToString())));

        var c = new ApiClient(Host);
        var res = await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password });
        var body = await Json(res);
        Assert.False(c.HasSession, "no session for the password alone");
        Assert.NotEqual("mfa_enrolment_required", (string?)body["status"]); // no forced enrolment open to whoever has the password
        Assert.NotEqual("signed_in", (string?)body["status"]);
        Assert.True(res.StatusCode == (HttpStatusCode)423 || (string?)body["status"] == "locked", $"refused like a locked account: {(int)res.StatusCode} {body.ToJsonString()}");
    }

    [Fact] // CR-01 control: with a TOTP factor left, a clone-suspected passkey is switched off and nothing is locked (behaviour unchanged)
    public async Task CR_01_GivenTotpRemains_WhenPasskeyCloneSuspected_ThenFactorOffAndNoLock()
    {
        var (org, code) = await OrgAsync("cr01-pk-totp");
        var (c, email, user) = await TotpUserAsync(org, code, "Tia Twofactor");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Second key");
        a.Counter = 5;
        await Ok((await PasskeySignInAsync(code, email, a)).Res, "counter 5");
        a.Counter = 3;
        await Refused((await PasskeySignInAsync(code, email, a)).Res, HttpStatusCode.Unauthorized, "passkey_clone_suspected", "regressed");

        var locked = (await LockedUntilAsync(org, user)).Split('|');
        Assert.True(locked[2] == "false", $"no lock while TOTP remains (locked_until {locked[0]})");
        var (_, _, body) = await PasswordStepAsync(code, email);
        Assert.Contains("totp", Methods(body));
        Assert.DoesNotContain("passkey", Methods(body));
    }

    [Fact] // CR-05: a successful passkey verify; the SAME body (ticket, challenge token, assertion) posted again within 5 minutes is refused with no new session, for an authenticator whose counter stays 0
    public async Task CR_05_GivenCounterZeroPasskeyVerified_WhenSameBodyReplayedWithinFiveMinutes_ThenRefusedNoSession()
    {
        var (org, code) = await OrgAsync("cr05-pk-replay");
        var (c, email, _) = await TotpUserAsync(org, code, "Zed Zero");
        using var a = new SoftAuthenticator();
        await AddPasskeyAsync(c, a, "Synced key");
        a.Counter = 0; // many platform / synced passkeys always report 0
        var (s, ticket, _) = await PasswordStepAsync(code, email);
        var (options, token) = await AssertOptionsAsync(s, ticket);
        var assertion = a.GetAssertion(options, Origin, RpId);
        var verified = await Ok(await VerifyAsync(s, ticket, token, assertion), "first verify");
        Assert.Equal("signed_in", (string?)verified["status"]);
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT sign_count FROM app.passkey WHERE credential_id = @c", ("c", a.CredentialId))); // control: the counter stays 0

        var attacker = new ApiClient(Host);
        var replay = await VerifyAsync(attacker, ticket, token, assertion);
        var text = await replay.Content.ReadAsStringAsync();
        Assert.True(replay.StatusCode != HttpStatusCode.OK, $"the replayed verify is refused, got {(int)replay.StatusCode}: {text}");
        Assert.False(attacker.HasSession, "no new session from the replay");
        Assert.DoesNotContain("signed_in", text, StringComparison.Ordinal);
    }

    [Fact] // RF1-01: failures at threshold - 1 when the clone is suspected: the answer is clone_suspected (not locked); locked_until keeps the long lock (not the short progressive lockout); audit account_locked true
    public async Task RF1_01_GivenFailuresAtThresholdMinusOne_WhenPasskeyCloneSuspected_ThenLongLockSurvivesAndAnswerCloneSuspected()
    {
        var (org, code) = await OrgAsync("rf101-pk-thr");
        using var a = new SoftAuthenticator();
        var (email, user) = await PasskeyOnlyUserAsync(org, code, "Rhea Threshold", a);
        a.Counter = 5;
        await Ok((await PasskeySignInAsync(code, email, a)).Res, "counter 5");

        var (s, ticket, _) = await PasswordStepAsync(code, email); // the password step itself succeeds and resets the count; set it after
        Assert.Equal(1, await fx.SuperExecAsync(
            "UPDATE app.credential c SET failed_attempts = t.lockout_threshold - 1, row_version = c.row_version + 1 FROM app.tenant_configuration t WHERE t.org_id = c.org_id AND c.org_id = @o AND c.user_id = @u",
            ("o", org), ("u", user)));
        Assert.True(await fx.CountAsync(org,
            "SELECT count(*) FROM app.credential c JOIN app.tenant_configuration t ON t.org_id = c.org_id WHERE c.user_id = @u AND c.failed_attempts = t.lockout_threshold - 1 AND t.lockout_threshold >= 2", ("u", user)) == 1,
            "control: failures stand at threshold - 1");

        var (options, token) = await AssertOptionsAsync(s, ticket);
        a.Counter = 3;
        var res = await VerifyAsync(s, ticket, token, a.GetAssertion(options, Origin, RpId));
        var body = await Json(res);
        Assert.NotEqual("locked", (string?)body["status"]);
        await Refused(res, HttpStatusCode.Unauthorized, "passkey_clone_suspected", "clone at threshold - 1");
        Assert.False(s.HasSession);

        var locked = (await LockedUntilAsync(org, user)).Split('|');
        Assert.True(locked[1] == "true", $"the long lock survives (locked_until {locked[0]}), not the short progressive lockout");
        Assert.Equal(1L, await fx.CountAsync(org,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'identity.passkey.clone_suspected' AND to_jsonb(audit_event)::text LIKE '%' || @u || '%' AND new_value->>'account_locked' = 'true'",
            ("u", user.ToString())));
    }
}
