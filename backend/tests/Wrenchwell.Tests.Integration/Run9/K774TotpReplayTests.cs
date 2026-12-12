using System.Net;
using System.Net.Http.Json;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run8;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 K774 (QA, disclosed): the TOTP replay guard of SignInService.VerifyTotpAsync ("a code works within one time step only")
/// had no test that submits the same code twice; Run 8's R8.FreshTotpAsync (K771) rewinds the factor's last-used stamp so its repeat
/// sign-ins never meet the guard. This test is the guard's coverage: one authenticator code accepted once, then the SAME code refused on the
/// web MFA verify (401 {status: "failed"} with the generic detail, no session cookie) and on the mobile MFA verify (200 {status: "failed"},
/// no tokens; the mobile route reuses the web verify), with no session row issued and each refusal audited as security.mfa_failed.
/// Deterministic set-up, no sleeping: the enrolment consumes its own step, so the factor's last_used_at is cleared once (superuser, this
/// test's own throwaway organization and factor) before the first use; the code is computed once from the enrolment secret.
/// </summary>
public sealed class K774TotpReplayTests(TestDatabase fx)
{
    private const string GenericFailure = "We could not sign you in with those details. Check them and try again.";
    private const string LastUsed = "SELECT count(*) FROM app.mfa_factor WHERE id = @f AND last_used_at = @t";

    [Fact] // K774: a TOTP code works once per 30-second step; the same code again (web and mobile verify) is refused and issues no session
    public async Task K774_GivenCodeUsedOnce_WhenSameCodeSubmittedAgainInItsStep_ThenRefusedOnWebAndMobileAndNoSessionIssued()
    {
        var o = await R2.OrgAsync(fx, "k774-totp");
        var email = $"k774-{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Ray Replay", email, BaselineRoles.Technician);

        // enrol the authenticator through the public web flow, keeping the secret and the factor id (enrolmentId)
        var enrolClient = new ApiClient(fx.Api);
        var signIn = await R2.OkJsonAsync(await enrolClient.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password }));
        Assert.Equal("mfa_enrolment_required", (string?)signIn["status"]);
        var enrolTicket = (string)signIn["ticket"]!;
        var start = await R2.OkJsonAsync(await enrolClient.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket = enrolTicket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var factorId = Guid.Parse((string)start["enrolmentId"]!);
        await R2.OkJsonAsync(await enrolClient.PostAsync("/api/v1/auth/mfa/enrol/confirm",
            new { ticket = enrolTicket, enrolmentId = factorId.ToString(), code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) }));

        // fixed start: the factor has never verified a sign-in code (the enrolment stamped its own step)
        Assert.Equal(1, await fx.SuperExecAsync("UPDATE app.mfa_factor SET last_used_at = NULL, row_version = row_version + 1 WHERE id = @f AND user_id = @u",
            ("f", factorId), ("u", user)));

        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        var stepStart = DateTimeOffset.FromUnixTimeSeconds(step * Totp.StepSeconds);
        var code = Totp.Code(secret, step);
        var sessionsBefore = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session WHERE user_id = @u", ("u", user));
        var failedBefore = await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.MfaFailed, user);

        // first use: accepted, one session, the step is recorded on THIS factor
        var first = new ApiClient(fx.Api);
        var firstTicket = (string)(await R2.OkJsonAsync(await first.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password })))["ticket"]!;
        var used = await R2.OkJsonAsync(await first.PostAsync("/api/v1/auth/mfa/verify", new { ticket = firstTicket, code, recoveryCode = (string?)null }));
        Assert.Equal("signed_in", (string?)used["status"]);
        Assert.True(first.HasSession);
        Assert.Equal(sessionsBefore + 1, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session WHERE user_id = @u", ("u", user)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, LastUsed, ("f", factorId), ("t", stepStart)));

        // replay on the web verify (a fresh browser, its own valid password step): refused like a wrong code, no session cookie
        var web = new ApiClient(fx.Api);
        var webStep = await R2.OkJsonAsync(await web.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password }));
        Assert.Equal("mfa_required", (string?)webStep["status"]);
        var webReplay = await web.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)webStep["ticket"]!, code, recoveryCode = (string?)null });
        Assert.Equal(HttpStatusCode.Unauthorized, webReplay.StatusCode);
        var webBody = await ApiClient.JsonAsync(webReplay);
        Assert.Equal("failed", (string?)webBody["status"]);
        Assert.Equal(GenericFailure, (string?)webBody["detail"]);
        Assert.False(web.HasSession);

        // replay on the mobile verify (the route Run 8's FreshTotpAsync serves): refused, no tokens
        var http = R8.Raw(fx);
        var install = Guid.CreateVersion7();
        var mobileStep = await R8.JsonAsync(await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password, device = R8.Install(install) }));
        Assert.Equal("mfa_required", (string?)mobileStep["status"]);
        var mobileReplay = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)mobileStep["ticket"]!, code, device = R8.Install(install) });
        Assert.Equal(HttpStatusCode.OK, mobileReplay.StatusCode);
        var mobileBody = await R8.JsonAsync(mobileReplay);
        Assert.Equal("failed", (string?)mobileBody["status"]);
        Assert.Null(mobileBody["tokens"]);

        // nothing was issued by either replay; each was audited as a failed second factor; the factor's stamp is unchanged
        Assert.Equal(sessionsBefore + 1, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session WHERE user_id = @u", ("u", user)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM app.mobile_refresh_token t JOIN app.session s ON s.id = t.session_id WHERE s.user_id = @u", ("u", user)));
        Assert.Equal(failedBefore + 2, await R6.AuditCountAsync(fx, o.Org.OrgId, SecurityActions.MfaFailed, user));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, LastUsed, ("f", factorId), ("t", stepStart)));
    }
}
