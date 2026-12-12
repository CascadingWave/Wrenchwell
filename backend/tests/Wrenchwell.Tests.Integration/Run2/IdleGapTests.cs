using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round A, idle gap (sessions; named C16 because Round A touches the sign-in and token paths). After an idle pause
/// longer than the session slide interval (one minute), a page fires several authenticated GETs and a keep-alive at the
/// same time: every one answers 200 and the session is still valid afterwards. Same idle simulation as
/// Identity/SessionSlideRaceTests (the session row moved back two minutes, row_version advanced as the trigger requires).
/// </summary>
public sealed class IdleGapTests(TestDatabase fx)
{
    private const string StaffIdleSql =
        "UPDATE app.session SET started_at = started_at - interval '2 minutes', last_activity_at = last_activity_at - interval '2 minutes', idle_expires_at = idle_expires_at - interval '2 minutes', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL";

    [Fact] // idle gap: past the slide interval, 4 parallel authenticated GETs and 1 parallel keep-alive all answer 200; the session stays valid (3 rounds)
    public async Task C16_IdleGap_GivenSessionIdlePastSlideInterval_WhenFourGetsAndKeepAliveRace_ThenAll200AndSessionStillValid()
    {
        var o = await R2.OrgAsync(fx, "r2-idle-gap");
        var email = $"idle.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Ida Idle", email, BaselineRoles.Technician);
        var client = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, email, fx.Password);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        for (var round = 1; round <= 3; round++)
        {
            await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, StaffIdleSql, ("u", user)), commit: true);
            var calls = new (HttpMethod Method, string Path)[]
            {
                (HttpMethod.Get, "/api/v1/auth/me"), (HttpMethod.Get, "/api/v1/me/preferences"), (HttpMethod.Get, "/api/v1/me/recents"),
                (HttpMethod.Get, "/api/v1/notifications/unread-count"), (HttpMethod.Post, "/api/v1/auth/keep-alive"),
            };
            var copies = calls.Select(_ => client.Clone(fx.Api)).ToArray();
            using var start = new ManualResetEventSlim(false);
            var tasks = calls.Select((c, i) => Task.Run(async () =>
            {
                start.Wait();
                using var res = await copies[i].SendAsync(c.Method, c.Path, c.Method == HttpMethod.Post ? new { } : null);
                return $"{c.Method} {c.Path} {(int)res.StatusCode}";
            })).ToArray();
            start.Set();
            var results = await Task.WhenAll(tasks);
            Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), $"round {round}: every parallel call answers 200: " + string.Join(", ", results));

            // the session is still valid afterwards
            Assert.Equal(HttpStatusCode.OK, (await client.Clone(fx.Api).GetAsync("/api/v1/auth/me")).StatusCode);
        }
    }
}
