using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 K8-132 (Developer, disclosed harness self-test): the fixture's clients revive IN PLACE after an idle lapse, so a test
/// context that cached the ApiClient object (WoQa.Ctx here, as the Run 4 PM contexts do) keeps working in a long full run, and
/// ONLY under the guarded rule. The idle lapse is forced by ageing the user's live staff session with the superuser (the
/// window kept at 30 minutes), instead of waiting 30 real minutes.
///  1. a session that lapsed by idle time -> the SAME client object answers 200 again (revived);
///  2. a session a test ended on purpose (revoked) -> stays 401, never revived; and (K8-133) a session aged in SQL by a test
///     whose client was used moments ago (PLT19_AC5 shape) -> stays 401: only real client idle time >= the window revives;
///  3. a session ended as timed_out BEFORE its own recorded expiry (an early timeout) -> fails loudly (product defect).
/// </summary>
public sealed class K8132HarnessReviveTests(TestDatabase fx)
{
    private static async Task AgeAsync(TestDatabase fx, SeededOrg org, string email, TimeSpan window)
    {
        await using var su = await fx.OpenAsync(DbRole.Super);
        var n = await Sql.ExecAsync(su, """
            UPDATE app.session s SET started_at = now() - @w - interval '2 minutes', last_activity_at = now() - @w - interval '1 minute', idle_expires_at = now() - interval '1 minute', row_version = s.row_version + 1
            FROM app.app_user u
            WHERE u.org_id = s.org_id AND u.id = s.user_id AND u.email_normalized = lower(btrim(@e)) AND s.org_id = @o
              AND s.kind = 'staff' AND s.ended_at IS NULL
            """, ("w", window), ("e", email), ("o", org.OrgId));
        Assert.True(n > 0, $"precondition: a live staff session of {email} to age");
    }

    [Fact]
    public async Task K8132_GivenCachedContextClient_WhenSessionLapsedByIdle_ThenSameObjectRevived()
    {
        var x = await WoQa.SetupAsync(fx, "k8132-revive");
        var admin = x.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/auth/me")).StatusCode);

        await AgeAsync(fx, x.O.Org, x.O.Org.AdminEmail, TimeSpan.FromMinutes(30));
        admin.BackdateLastSentForSelfTest(TimeSpan.FromMinutes(31)); // K8-133: the client really sat idle for the window
        var res = await admin.GetAsync("/api/v1/auth/me");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the cached context's client is revived in place after an idle lapse: {(int)res.StatusCode}");
        Assert.Same(admin, x.Admin);
    }

    [Fact]
    public async Task K8132_GivenSessionRevokedOnPurpose_WhenCalled_ThenStays401()
    {
        var x = await WoQa.SetupAsync(fx, "k8132-revoked");
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync("/api/v1/auth/me")).StatusCode);
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(su, """
                UPDATE app.session s SET ended_at = now(), ended_reason = 'revoked', row_version = s.row_version + 1
                FROM app.app_user u WHERE u.org_id = s.org_id AND u.id = s.user_id AND u.email_normalized = lower(btrim(@e)) AND s.org_id = @o AND s.ended_at IS NULL
                """, ("e", x.O.Org.AdminEmail), ("o", x.O.Org.OrgId));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await x.Admin.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task K8132_GivenEarlyTimeout_WhenCalled_ThenFailsLoudly()
    {
        var x = await WoQa.SetupAsync(fx, "k8132-early");
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync("/api/v1/auth/me")).StatusCode);
        // an EARLY timeout: ended "timed_out" while its own idle expiry is still 20 minutes away (K8-133: the guard's rule)
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(su, """
                UPDATE app.session s SET ended_at = now(), ended_reason = 'timed_out', idle_expires_at = now() + interval '20 minutes', row_version = s.row_version + 1
                FROM app.app_user u WHERE u.org_id = s.org_id AND u.id = s.user_id AND u.email_normalized = lower(btrim(@e)) AND s.org_id = @o
                  AND s.kind = 'staff' AND s.ended_at IS NULL
                """, ("e", x.O.Org.AdminEmail), ("o", x.O.Org.OrgId));
        }

        var e = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(() => x.Admin.GetAsync("/api/v1/auth/me"));
        Assert.Contains("EARLY", e.Message, StringComparison.Ordinal);
    }

    [Fact] // K8-133: the PLT19_AC5 shape - a test ages the session in SQL and expects 401; its client was used moments ago, so no revival
    public async Task K8133_GivenSessionAgedByATestWhileClientInUse_WhenCalled_ThenStays401()
    {
        var x = await WoQa.SetupAsync(fx, "k8133-aged");
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync("/api/v1/auth/me")).StatusCode);
        await AgeAsync(fx, x.O.Org, x.O.Org.AdminEmail, TimeSpan.FromMinutes(30));

        Assert.Equal(HttpStatusCode.Unauthorized, (await x.Admin.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}
