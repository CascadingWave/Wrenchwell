using System.Net;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round B, C-04 server side of "restore unsaved values after an idle timeout": the draft lives in the browser only,
/// but the restore path depends on the server answering cleanly after the timeout. After the idle interval has passed and the
/// session is timed out (the old cookie answers 401), the same user signs in again (password + TOTP) and the page's first
/// burst of 4 parallel GETs all answer 200. Same idle simulation as Run2/IdleGapTests (the session row moved back, row_version
/// advanced as the trigger requires), here moved past the idle expiry.
/// </summary>
public sealed class DraftRestoreIdleGapTests(TestDatabase fx)
{
    private const string TimedOutSql =
        "UPDATE app.session SET started_at = started_at - interval '40 minutes', last_activity_at = last_activity_at - interval '40 minutes', idle_expires_at = now() - interval '1 minute', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL";

    private static long StepNow() => Totp.StepAt(DateTimeOffset.UtcNow);

    [Fact] // C-04 idle gap: past the idle expiry the old session answers 401; a fresh sign-in by the same user, then 4 parallel GETs: all 200
    public async Task C04_IdleGap_GivenSessionTimedOut_WhenSameUserSignsInAgainAndFourGetsRace_ThenAll200()
    {
        var o = await R2.OrgAsync(fx, "r2b-c04-idle");
        var email = $"draft.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Dora Draft", email, BaselineRoles.Administrator);

        // first sign-in with enrolment, keeping the authenticator secret for the second sign-in
        var first = new ApiClient(fx.Api);
        var pw = await ApiClient.JsonAsync(await first.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password }));
        Assert.Equal("mfa_enrolment_required", (string?)pw["status"]);
        var ticket = (string)pw["ticket"]!;
        var start = await R2.OkJsonAsync(await first.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var usedStep = StepNow();
        Assert.True((bool)(await R2.OkJsonAsync(await first.PostAsync("/api/v1/auth/mfa/enrol/confirm",
            new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, usedStep) })))["signedIn"]!);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/auth/me")).StatusCode);

        // the idle interval passes: the session is timed out
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, TimedOutSql, ("u", user)), commit: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/v1/auth/me")).StatusCode); // control: timed out

        // the same user signs in again (a later TOTP step: a step already accepted is refused, no replay)
        var again = new ApiClient(fx.Api);
        var pw2 = await ApiClient.JsonAsync(await again.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password }));
        Assert.Equal("mfa_required", (string?)pw2["status"]);
        var step = Math.Max(StepNow(), usedStep + 1);
        var verified = await R2.OkJsonAsync(await again.PostAsync("/api/v1/auth/mfa/verify",
            new { ticket = (string)pw2["ticket"]!, code = Totp.Code(secret, step), recoveryCode = (string?)null }));
        Assert.Equal("signed_in", (string?)verified["status"]);

        // the returned page's first burst: 4 parallel authenticated GETs
        var paths = new[] { "/api/v1/auth/me", "/api/v1/me/preferences", $"/api/v1/users/{user}/qualifications", "/api/v1/notifications/unread-count" };
        var copies = paths.Select(_ => again.Clone(fx.Api)).ToArray();
        using var gate = new ManualResetEventSlim(false);
        var tasks = paths.Select((p, i) => Task.Run(async () =>
        {
            gate.Wait();
            using var res = await copies[i].GetAsync(p);
            return $"GET {p} {(int)res.StatusCode}";
        })).ToArray();
        gate.Set();
        var results = await Task.WhenAll(tasks);
        Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), "every parallel call answers 200: " + string.Join(", ", results));
        Assert.Equal(HttpStatusCode.OK, (await again.Clone(fx.Api).GetAsync("/api/v1/auth/me")).StatusCode);
    }
}
