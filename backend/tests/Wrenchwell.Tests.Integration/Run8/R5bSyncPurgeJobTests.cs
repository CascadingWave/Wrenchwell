using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 register row K8-75 (RETENTION, Tier-2 lean), written RED FIRST by the QA Engineer. app.purge_mobile_sync_runs and
/// app.purge_mobile_sync_state (M201, org-scoped and pg_temp-hardened by M206 under K8-74) are called by nothing: the rule data
/// exists (system seed rule set mobile.sync: sync_run_retention_days 400, sync_state_retirement_days 30) but no job applies it,
/// so finished sync runs and retired-device sync state outlive their window.
/// Contract (Developer, the MobileTokenPurgeJob / PushRegistrationPurgeJob form): <c>Wrenchwell.Hosting.MobileSyncPurgeJob</c>,
/// registered scoped in the Worker composition, with the instance method <c>Task&lt;int&gt; RunForOrganizationAsync(Guid,
/// CancellationToken)</c> (uow.RunAsync(org) then both functions with the org's own rule values, RuleSets.MobileSync keys
/// sync_run_retention_days / sync_state_retirement_days) and the static <c>RunInScopeAsync(IServiceScopeFactory, Guid,
/// CancellationToken)</c> called from OrganizationJobs.RunCycleAsync. The type is found by name through reflection
/// (SamlReplayPurgeTests idiom), so this file compiles today and fails at run time until the job exists.
/// Clamp note for the Developer: K875_4 sets org overrides of 60 (runs) and 7 (state); the job's clamp floors must not exceed them.
/// Data: synthetic rows inserted as the superuser (K8-74 R5aPurgeIsolationTests idiom); ages relative to the database now().
/// Per org: devices OLD (revoked 45 days ago), YOUNG (revoked 15 days ago), LIVE (active), one state row each; runs on LIVE:
/// finished 500 days ago, finished 100 days ago, unfinished started 500 days ago.
/// </summary>
public sealed class R5bSyncPurgeJobTests(TestDatabase fx)
{
    private const string JobName = "Wrenchwell.Hosting.MobileSyncPurgeJob";

    private sealed record SyncOrg(ApprovalOrg O, Guid Old, Guid Young, Guid Live, Guid Run500, Guid Run100, Guid RunOpen,
        Guid StateOld, Guid StateYoung, Guid StateLive)
    {
        public Guid Org => O.Org.OrgId;
    }

    // ------------------------------------------------------------------------------------------------ seed

    private async Task<SyncOrg> SeedAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var org = o.Org.OrgId;
        var u = await R8.EnrolledUserAsync(fx, org, o.Org.Code, "syncpurge");
        var old = (await R8.MobileSignInAsync(fx, o.Org.Code, u)).DeviceId;
        var young = (await R8.MobileSignInAsync(fx, o.Org.Code, u)).DeviceId;
        var live = (await R8.MobileSignInAsync(fx, o.Org.Code, u)).DeviceId;

        foreach (var (device, days) in new[] { (old, 45), (young, 15) })
        {
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.mobile_device SET status = 'revoked', revoked_at = now() - make_interval(days => @days), revoked_by = @u,
                  revoked_reason = 'QA K8-75 retired device', row_version = row_version + 1
                WHERE org_id = @o AND id = @d
                """, ("o", org), ("d", device), ("u", u.Id), ("days", days));
        }

        async Task<Guid> RunAsync(int startedDaysAgo, bool finished)
        {
            var id = Guid.CreateVersion7();
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.mobile_sync_run (org_id, id, device_id, user_id, started_at, finished_at, result, created_by, updated_by)
                VALUES (@o, @id, @d, @u, now() - make_interval(days => @days),
                        CASE WHEN @fin THEN now() - make_interval(days => @days) + interval '1 minute' END,
                        CASE WHEN @fin THEN 'completed' ELSE 'partial' END, @u, @u)
                """, ("o", org), ("id", id), ("d", live), ("u", u.Id), ("days", startedDaysAgo), ("fin", finished));
            return id;
        }

        async Task<Guid> StateAsync(Guid device, string collection)
        {
            var id = Guid.CreateVersion7();
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.mobile_sync_state (org_id, id, device_id, collection, cursor, created_by, updated_by)
                VALUES (@o, @id, @d, @c, 'qa-cursor', @u, @u)
                """, ("o", org), ("id", id), ("d", device), ("c", collection), ("u", u.Id));
            return id;
        }

        var s = new SyncOrg(o, old, young, live,
            await RunAsync(500, true), await RunAsync(100, true), await RunAsync(500, false),
            await StateAsync(old, "qa_k875_old"), await StateAsync(young, "qa_k875_young"), await StateAsync(live, "qa_k875_live"));
        Assert.Equal(3L, await RunsOfAsync(org)); // detector
        Assert.Equal(3L, await StateOfAsync(org)); // detector
        return s;
    }

    /// <summary>An organization's own approved version of mobile.sync with lower retention values (rule data, R6dClosureTests idiom).</summary>
    private async Task OrgSyncRulesAsync(ApprovalOrg o, int runRetentionDays, int stateRetirementDays)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'mobile.sync', 1, 'QA K8-75 organization retention', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", o.Org.OrgId), ("a", o.Admin2Id), ("c", o.Org.AdminId));
        foreach (var (key, value) in new[] { ("sync_run_retention_days", runRetentionDays), ("sync_state_retirement_days", stateRetirementDays) })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'days', 'QA K8-75 organization retention', current_date - 1, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = 'mobile.sync'
                """, ("o", o.Org.OrgId), ("k", key), ("v", (decimal)value), ("c", o.Org.AdminId));
        }
    }

    // ------------------------------------------------------------------------------------------------ probes

    private async Task<long> SuperCountAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, sql, p);
    }

    private Task<long> RunsOfAsync(Guid org) => SuperCountAsync("SELECT count(*) FROM app.mobile_sync_run WHERE org_id = @o", ("o", org));

    private Task<long> StateOfAsync(Guid org) => SuperCountAsync("SELECT count(*) FROM app.mobile_sync_state WHERE org_id = @o", ("o", org));

    private async Task<bool> RunExistsAsync(Guid org, Guid id) =>
        await SuperCountAsync("SELECT count(*) FROM app.mobile_sync_run WHERE org_id = @o AND id = @i", ("o", org), ("i", id)) == 1L;

    private async Task<bool> StateExistsAsync(Guid org, Guid id) =>
        await SuperCountAsync("SELECT count(*) FROM app.mobile_sync_state WHERE org_id = @o AND id = @i", ("o", org), ("i", id)) == 1L;

    private static Type JobType()
    {
        var type = typeof(OrganizationJobs).Assembly.GetType(JobName);
        Assert.True(type is not null, JobName + " does not exist yet (K8-75: nothing applies mobile.sync sync_run_retention_days / sync_state_retirement_days)");
        return type!;
    }

    private static MethodInfo RunMethod(Type type)
    {
        var method = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
        Assert.True(method is not null, "MobileSyncPurgeJob.RunForOrganizationAsync(Guid, CancellationToken) exists");
        return method!;
    }

    /// <summary>Runs the job for one organization from the Worker composition (fx.Services), the R4aSupport / SamlReplayPurgeTests idiom.</summary>
    private async Task RunJobAsync(Guid org)
    {
        var type = JobType();
        var method = RunMethod(type);
        await using var scope = fx.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
        await (Task)method.Invoke(job, [org, CancellationToken.None])!;
    }

    // ------------------------------------------------------------------------------------------------ 1. exists, registered, scheduled

    [Fact] // K8-75 RED today: the job type exists in the sibling shape, resolves from the Worker composition and is called by OrganizationJobs.RunCycleAsync
    public async Task K875_1_GivenWorkerComposition_WhenResolved_ThenSyncPurgeJobRegisteredAndScheduled()
    {
        var type = JobType();
        Assert.Equal(typeof(Task<int>), RunMethod(type).ReturnType);
        Assert.NotNull(type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static,
            [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]));

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            Assert.True(scope.ServiceProvider.GetService(type) is not null, "MobileSyncPurgeJob is registered (scoped) like MobileTokenPurgeJob");
        }

        var jobs = File.ReadAllText(Path.Combine(BackendDir(), "src", "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        var cycle = jobs[jobs.IndexOf("public async Task RunCycleAsync", StringComparison.Ordinal)..];
        cycle = cycle[..cycle.IndexOf("public async Task RunQueuedAsync", StringComparison.Ordinal)];
        Assert.Matches(new Regex(@"^\s*await\s+MobileSyncPurgeJob\.RunInScopeAsync\(scopes,\s*org,\s*ct\)", RegexOptions.Multiline), cycle);
        Assert.Matches(new Regex(@"^\s*await\s+MobileTokenPurgeJob\.RunInScopeAsync\(scopes,\s*org,\s*ct\)", RegexOptions.Multiline), cycle); // detector: the sibling form the regex expects
    }

    // ------------------------------------------------------------------------------------------------ 2. own org at default retention

    [Fact] // K8-75 RED today: at the seed defaults (400 / 30) the job removes the 500-day finished run and the 45-day retired-device state only
    public async Task K875_2_GivenDefaultRetention_WhenJobRunsForOrg_ThenOnlyEligibleRunsAndRetiredStateRemoved()
    {
        var a = await SeedAsync("r8-k875-own");

        await RunJobAsync(a.Org);

        Assert.False(await RunExistsAsync(a.Org, a.Run500)); // finished, older than 400 days: goes
        Assert.True(await RunExistsAsync(a.Org, a.Run100)); // finished, younger than 400 days: stays
        Assert.True(await RunExistsAsync(a.Org, a.RunOpen)); // unfinished: never purged however old
        Assert.False(await StateExistsAsync(a.Org, a.StateOld)); // device retired 45 days ago (> 30): goes
        Assert.True(await StateExistsAsync(a.Org, a.StateYoung)); // device retired 15 days ago (< 30): stays
        Assert.True(await StateExistsAsync(a.Org, a.StateLive)); // active device: stays
    }

    // ------------------------------------------------------------------------------------------------ 3. cross-tenant negative

    [Fact] // K8-75: the job run for org A leaves every one of org B's rows, eligible ones included (RED today: no job)
    public async Task K875_3_GivenTwoOrgs_WhenJobRunsForOrgA_ThenOrgBUntouched()
    {
        var a = await SeedAsync("r8-k875-x-a");
        var b = await SeedAsync("r8-k875-x-b");

        await RunJobAsync(a.Org);

        Assert.False(await RunExistsAsync(a.Org, a.Run500)); // A's own eligible run went (the job did run)
        Assert.False(await StateExistsAsync(a.Org, a.StateOld));
        Assert.Equal(3L, await RunsOfAsync(b.Org)); // org A's job never touches org B's rows
        Assert.Equal(3L, await StateOfAsync(b.Org));
        Assert.True(await RunExistsAsync(b.Org, b.Run500));
        Assert.True(await StateExistsAsync(b.Org, b.StateOld));
    }

    // ------------------------------------------------------------------------------------------------ 4. the org's own rule value

    [Fact] // K8-75: retention is org A's rule data - with A at 60 / 7 the 100-day run and the 15-day retired state go for A; B at the defaults keeps both
    public async Task K875_4_GivenOrgARetentionBelowDefault_WhenJobRuns_ThenRowsBetweenTheTwoAgesGoForAOnly()
    {
        var a = await SeedAsync("r8-k875-rule-a");
        var b = await SeedAsync("r8-k875-rule-b");
        await OrgSyncRulesAsync(a.O, runRetentionDays: 60, stateRetirementDays: 7);

        await RunJobAsync(a.Org);
        await RunJobAsync(b.Org);

        Assert.False(await RunExistsAsync(a.Org, a.Run100)); // 100 days > A's 60
        Assert.False(await StateExistsAsync(a.Org, a.StateYoung)); // 15 days > A's 7
        Assert.True(await RunExistsAsync(a.Org, a.RunOpen));
        Assert.True(await StateExistsAsync(a.Org, a.StateLive));
        Assert.True(await RunExistsAsync(b.Org, b.Run100)); // 100 days < default 400
        Assert.True(await StateExistsAsync(b.Org, b.StateYoung)); // 15 days < default 30
        Assert.False(await RunExistsAsync(b.Org, b.Run500)); // B's own job did run at the defaults
    }

    // ------------------------------------------------------------------------------------------------ negative controls

    [Fact] // NC1 control: the seeded B rows K875_3 keeps are purgeable - B's own job run removes B's eligible rows and only those
    public async Task NC1_SyncPurgeJob_GivenOrgBRowsSurvivedOrgA_WhenJobRunsForOrgB_ThenBEligibleRowsRemoved()
    {
        var a = await SeedAsync("r8-k875-nc1-a");
        var b = await SeedAsync("r8-k875-nc1-b");
        await RunJobAsync(a.Org);
        Assert.Equal(3L, await RunsOfAsync(b.Org));

        await RunJobAsync(b.Org);

        Assert.False(await RunExistsAsync(b.Org, b.Run500));
        Assert.False(await StateExistsAsync(b.Org, b.StateOld));
        Assert.Equal(2L, await RunsOfAsync(b.Org));
        Assert.Equal(2L, await StateOfAsync(b.Org));
    }

    [Fact] // NC2 control: the rule read is the CALLING org's - org B's lower override does not shorten org A's retention
    public async Task NC2_SyncPurgeJob_GivenOtherOrgLowerOverride_WhenJobRunsForOrgA_ThenAKeepsDefaultWindow()
    {
        var a = await SeedAsync("r8-k875-nc2-a");
        var b = await SeedAsync("r8-k875-nc2-b");
        await OrgSyncRulesAsync(b.O, runRetentionDays: 60, stateRetirementDays: 7);

        await RunJobAsync(a.Org);

        Assert.False(await RunExistsAsync(a.Org, a.Run500)); // the job ran for A
        Assert.True(await RunExistsAsync(a.Org, a.Run100)); // A is at the default 400, not B's 60
        Assert.True(await StateExistsAsync(a.Org, a.StateYoung)); // A is at the default 30, not B's 7
        Assert.Equal(3L, await RunsOfAsync(b.Org)); // and B is untouched by A's run
    }

    private static string BackendDir()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
                if (File.Exists(Path.Combine(dir.FullName, "backend", "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "backend");
            }
        }

        throw new InvalidOperationException("backend/Wrenchwell.sln not found above the test output or working directory");
    }
}
