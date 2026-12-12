using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Session slide race (fix 2026-10-31, walkthrough defect: the first page load after more than a minute idle answered
/// 412 "This record was changed by someone else"). A browser fires several API calls in parallel after an idle pause;
/// each validates the same session and the session slides at most once a minute. The slide must never fail a request:
/// exactly one request moves last activity and the idle expiry, the others do nothing, and all of them answer normally.
/// Idle and absolute expiry behaviour is unchanged (an expired session is still unauthenticated, for every parallel
/// caller, and recorded as timed out once). The idle pause is simulated by moving the session row back two minutes
/// (row_version advanced as the trigger requires); the requests go through the real pipeline.
/// </summary>
public sealed class SessionSlideRaceTests(TestDatabase fx)
{
    private const int Rounds = 3;

    /// <summary>The calls a staff list page makes on load (shell + list), as seen in the walkthrough log.</summary>
    private static readonly string[] StaffPaths =
    [
        "/api/v1/auth/me", "/api/v1/branding", "/api/v1/notifications/unread-count", "/api/v1/roles", "/api/v1/asset-classes",
        "/api/v1/assets", "/api/v1/labels/formats", "/api/v1/imports", "/api/v1/audit/events", "/api/v1/records/holds",
    ];

    private static readonly string[] OperatorPaths =
    [
        "/api/v1/operator/auth/me", "/api/v1/operator/tenants", "/api/v1/operator/accounts", "/api/v1/operator/templates",
        "/api/v1/operator/operations", "/api/v1/operator/time-zones", "/api/v1/operator/auth/me", "/api/v1/operator/tenants",
    ];

    private async Task<(Guid UserId, Guid OrgId, ApiClient Client)> FreshStaffSessionAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var email = $"slide.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserAsync(o.Org.OrgId, "Sid Slide", email, BaselineRoles.Administrator);
        var client = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, email, fx.Password);
        return (id, o.Org.OrgId, client);
    }

    private Task<SessionRow> StaffRowAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, async c => SessionRow.Parse((await Sql.RowsAsync(c,
            "SELECT row_version, extract(epoch FROM idle_expires_at - last_activity_at)::float8, extract(epoch FROM clock_timestamp() - last_activity_at)::float8, coalesce(ended_reason, '') FROM app.session WHERE user_id = @u ORDER BY started_at DESC LIMIT 1",
            ("u", user))).Single()));

    private async Task<SessionRow> OperatorRowAsync(Guid operatorId)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return SessionRow.Parse((await Sql.RowsAsync(c,
            "SELECT row_version, extract(epoch FROM idle_expires_at - last_activity_at)::float8, extract(epoch FROM clock_timestamp() - last_activity_at)::float8, coalesce(ended_reason, '') FROM platform.operator_session WHERE operator_id = @o ORDER BY started_at DESC LIMIT 1",
            ("o", operatorId))).Single());
    }

    /// <summary>Moves the open session back two minutes (start, last activity and idle expiry together, so the idle window is unchanged).</summary>
    private const string StaffIdleSql =
        "UPDATE app.session SET started_at = started_at - interval '2 minutes', last_activity_at = last_activity_at - interval '2 minutes', idle_expires_at = idle_expires_at - interval '2 minutes', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL";

    private const string OperatorIdleSql =
        "UPDATE platform.operator_session SET started_at = started_at - interval '2 minutes', last_activity_at = last_activity_at - interval '2 minutes', idle_expires_at = idle_expires_at - interval '2 minutes', row_version = row_version + 1 WHERE operator_id = @o AND ended_at IS NULL";

    private async Task<List<string>> BurstAsync(ApiClient client, string[] paths)
    {
        // one client copy per request, all released together (the browser's parallel calls after an idle pause)
        var copies = paths.Select(_ => client.Clone(fx.Api)).ToArray();
        using var start = new ManualResetEventSlim(false);
        var tasks = paths.Select((p, i) => Task.Run(async () =>
        {
            start.Wait();
            using var res = await copies[i].GetAsync(p);
            return $"{p} {(int)res.StatusCode}";
        })).ToArray();
        start.Set();
        return [.. await Task.WhenAll(tasks)];
    }

    [Fact] // session slide fix: after an idle pause, 10 parallel GETs of a staff page all answer 200 (none 412) and the session slides exactly once
    public async Task SessionSlide_GivenStaffSessionIdleOverAMinute_WhenPageFiresParallelGets_ThenAllOkAndOneSlide()
    {
        var (user, org, client) = await FreshStaffSessionAsync("slide-race");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        var window = (await StaffRowAsync(org, user)).IdleWindowSeconds;

        for (var round = 1; round <= Rounds; round++)
        {
            await fx.AsAppAsync(org, c => Sql.ExecAsync(c, StaffIdleSql, ("u", user)), commit: true);
            var before = await StaffRowAsync(org, user);
            Assert.True(before.SecondsSinceActivity >= 119, $"round {round}: the session must look idle for two minutes");

            var results = await BurstAsync(client, StaffPaths);
            Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), $"round {round}: every parallel GET must answer 200: " + string.Join(", ", results));

            var after = await StaffRowAsync(org, user);
            Assert.Equal(before.RowVersion + 1, after.RowVersion); // exactly one request slid the session
            Assert.True(after.SecondsSinceActivity < 30, $"round {round}: last activity must move to now (was {after.SecondsSinceActivity}s ago)");
            Assert.Equal(window, after.IdleWindowSeconds, 0.01); // the sliding rule keeps the idle window
        }

        // the session list still shows the last activity (the slide is recorded on the row the list reads)
        var sessions = await R2.OkArrayAsync(await client.GetAsync("/api/v1/account/sessions"));
        var current = sessions.Single(s => (bool)s!["current"]!)!;
        Assert.True(DateTimeOffset.UtcNow - DateTimeOffset.Parse((string)current["lastActivityAt"]!, System.Globalization.CultureInfo.InvariantCulture) < TimeSpan.FromSeconds(30));

        // within the minute there is no further slide (at most once a minute)
        var settled = await StaffRowAsync(org, user);
        await BurstAsync(client, StaffPaths);
        Assert.Equal(settled.RowVersion, (await StaffRowAsync(org, user)).RowVersion);
    }

    [Fact] // session slide fix: an idle-expired session answered by parallel GETs is unauthenticated for every caller (401, none 412) and ended once as timed out
    public async Task SessionSlide_GivenStaffSessionIdleExpired_WhenParallelGets_ThenAll401AndEndedOnce()
    {
        var (user, org, client) = await FreshStaffSessionAsync("slide-race-exp");
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c,
            "UPDATE app.session SET started_at = now() - interval '30 minutes', last_activity_at = now() - interval '20 minutes', idle_expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL",
            ("u", user)), commit: true);
        var before = await StaffRowAsync(org, user);

        var results = await BurstAsync(client, StaffPaths);
        Assert.True(results.All(r => r.EndsWith(" 401", StringComparison.Ordinal)), "every parallel GET on an expired session must answer 401: " + string.Join(", ", results));
        var after = await StaffRowAsync(org, user);
        Assert.Equal("timed_out", after.EndedReason);
        Assert.Equal(before.RowVersion + 1, after.RowVersion); // ended exactly once
    }

    [Fact] // session slide fix: after an idle pause, 8 parallel GETs of an operator console page all answer 200 (none 412) and the session slides exactly once
    public async Task SessionSlide_GivenOperatorSessionIdleOverAMinute_WhenPageFiresParallelGets_ThenAllOkAndOneSlide()
    {
        var op = await fx.OperatorAsync("sam.slide@ops.test", "Sam Slide");
        Assert.Equal(HttpStatusCode.OK, (await op.Client.GetAsync("/api/v1/operator/auth/me")).StatusCode);
        var window = (await OperatorRowAsync(op.OperatorId)).IdleWindowSeconds;

        for (var round = 1; round <= Rounds; round++)
        {
            await fx.SuperExecAsync(OperatorIdleSql, ("o", op.OperatorId));
            var before = await OperatorRowAsync(op.OperatorId);
            Assert.True(before.SecondsSinceActivity >= 119, $"round {round}: the operator session must look idle for two minutes");

            var results = await BurstAsync(op.Client, OperatorPaths);
            Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), $"round {round}: every parallel operator GET must answer 200: " + string.Join(", ", results));

            var after = await OperatorRowAsync(op.OperatorId);
            Assert.Equal(before.RowVersion + 1, after.RowVersion);
            Assert.True(after.SecondsSinceActivity < 30, $"round {round}: operator last activity must move to now (was {after.SecondsSinceActivity}s ago)");
            Assert.Equal(window, after.IdleWindowSeconds, 0.01);
        }

        // sign-out in a later request still works after a slide (the validation must not leave a stale tracked session behind)
        await fx.SuperExecAsync(OperatorIdleSql, ("o", op.OperatorId));
        var signOutClient = op.Client.Clone(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await signOutClient.PostAsync("/api/v1/operator/auth/sign-out", null));
        Assert.Equal("signed_out", (await OperatorRowAsync(op.OperatorId)).EndedReason);
    }

    [Fact] // session slide fix sweep: 8 parallel GETs with one API key all answer 200 (none 412: the last-used stamp is a conditional update) and last used moves to now
    public async Task SessionSlide_GivenApiKey_WhenParallelGets_ThenAllOkAndLastUsedStamped()
    {
        var c = await fx.NewAssetAsync("slide-race-key");
        var account = await R6.ServiceAccountAsync(c.Admin, c.Org.Org.AdminId, "Reader bot " + Guid.NewGuid().ToString("N")[..6], "assets.view");
        var issued = await R6.KeyAsync(c.Admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "assets.view");
        var keyId = Guid.Parse((string)issued["id"]!);
        using var http = R6.Machine(fx, (string)issued["key"]!);
        for (var round = 1; round <= Rounds; round++)
        {
            using var start = new ManualResetEventSlim(false);
            var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                start.Wait();
                using var res = await http.GetAsync($"/api/v1/assets/{c.Asset}");
                return (int)res.StatusCode;
            })).ToArray();
            start.Set();
            var codes = await Task.WhenAll(tasks);
            Assert.True(codes.All(s => s == 200), $"round {round}: every parallel keyed GET must answer 200: " + string.Join(", ", codes));
        }

        var sinceUse = await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ScalarAsync<double>(cn, "SELECT extract(epoch FROM clock_timestamp() - last_used_at)::float8 FROM app.api_key WHERE id = @id", ("id", keyId)));
        Assert.True(sinceUse < 30, $"last used must be stamped (was {sinceUse}s ago)");
    }

    private sealed record SessionRow(int RowVersion, double IdleWindowSeconds, double SecondsSinceActivity, string EndedReason)
    {
        public static SessionRow Parse(string row)
        {
            var p = row.Split('|');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return new SessionRow(int.Parse(p[0], inv), double.Parse(p[1], inv), double.Parse(p[2], inv), p[3] == "null" ? string.Empty : p[3]);
        }
    }
}
