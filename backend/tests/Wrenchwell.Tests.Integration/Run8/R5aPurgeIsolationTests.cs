using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 register row K8-74 (DEFECT, TENANT ISOLATION + RETENTION, Tier-1 class), written RED FIRST by the QA Engineer.
/// M201's owner policies ww_owner_run_purge (app.mobile_sync_run: finished_at IS NOT NULL), ww_owner_state_purge
/// (app.mobile_sync_state) and ww_owner_retired_device_read (app.mobile_device) carry no calling-organization scope, and
/// the SECURITY DEFINER functions app.purge_mobile_sync_runs / app.purge_mobile_sync_state name no org_id, so a purge
/// called in organization A's tenant context removes organization B's finished runs and retired-device sync state at A's
/// retention (retention is per-org rule data). The K8-16 rule the R1 token purge follows (R1aPurgeIsolationTests) says
/// one organization's purge never touches another's rows. Also pins the M077 hijack-class rule: the three Run 8 SECURITY
/// DEFINER purge functions carry a search_path ending with pg_temp. Fix lands in M206 (Database Engineer).
/// Call context = the purge job's: ww_app in one transaction with app.org_id set to the calling organization
/// (TestDatabase.AsAppAsync, the same role and context IUnitOfWork.RunAsync gives MobileTokenPurgeJob), committed.
/// </summary>
public sealed class R5aPurgeIsolationTests(TestDatabase fx)
{
    private const int Window = 1; // days; every seeded row is 10+ days past it

    private sealed record SyncOrg(ApprovalOrg O, Guid DeviceId);

    /// <summary>
    /// An org whose one device is REVOKED 10 days ago, with two FINISHED sync runs started 12 days ago and two sync
    /// state rows on that device. Synthetic rows inserted as the superuser (test setup only).
    /// </summary>
    private async Task<SyncOrg> SeedAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "purge");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var org = o.Org.OrgId;

        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_device SET status = 'revoked', revoked_at = now() - interval '10 days', revoked_by = @u,
              revoked_reason = 'QA K8-74 retired device', row_version = row_version + 1
            WHERE org_id = @o AND id = @d
            """, ("o", org), ("d", s.DeviceId), ("u", u.Id));

        foreach (var _ in new[] { 1, 2 })
        {
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.mobile_sync_run (org_id, id, device_id, user_id, started_at, finished_at, result, created_by, updated_by)
                VALUES (@o, @id, @d, @u, now() - interval '12 days', now() - interval '12 days' + interval '1 minute', 'completed', @u, @u)
                """, ("o", org), ("id", Guid.CreateVersion7()), ("d", s.DeviceId), ("u", u.Id));
        }

        foreach (var collection in new[] { "qa_k874_work_orders", "qa_k874_assets" })
        {
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.mobile_sync_state (org_id, id, device_id, collection, cursor, created_by, updated_by)
                VALUES (@o, @id, @d, @c, 'qa-cursor', @u, @u)
                """, ("o", org), ("id", Guid.CreateVersion7()), ("d", s.DeviceId), ("c", collection), ("u", u.Id));
        }

        return new SyncOrg(o, s.DeviceId);
    }

    private async Task<long> SuperCountAsync(string sql, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, sql, ("o", org));
    }

    private Task<long> RunsOfAsync(Guid org) => SuperCountAsync("SELECT count(*) FROM app.mobile_sync_run WHERE org_id = @o", org);

    private Task<long> StateOfAsync(Guid org) => SuperCountAsync("SELECT count(*) FROM app.mobile_sync_state WHERE org_id = @o", org);

    private Task<int> PurgeRunsAsync(Guid? org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_mobile_sync_runs(@d)", ("d", Window)), commit: true);

    private Task<int> PurgeStateAsync(Guid? org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_mobile_sync_state(@d)", ("d", Window)), commit: true);

    // ------------------------------------------------------------------------------------------------ cross-tenant purge

    [Fact] // K8-74 RED today: ww_owner_run_purge has no org scope, so A's run purge deletes B's finished runs too
    public async Task K874_GivenTwoOrgsFinishedRuns_WhenOrgAPurgesRuns_ThenAOnlyRemovedAndEveryBRowSurvives()
    {
        var a = await SeedAsync("r8-k874-runs-a");
        var b = await SeedAsync("r8-k874-runs-b");
        Assert.Equal(2L, await RunsOfAsync(a.O.Org.OrgId)); // detector
        Assert.Equal(2L, await RunsOfAsync(b.O.Org.OrgId)); // detector

        var purged = await PurgeRunsAsync(a.O.Org.OrgId);

        Assert.Equal(0L, await RunsOfAsync(a.O.Org.OrgId)); // A's own eligible rows go
        Assert.Equal(2L, await RunsOfAsync(b.O.Org.OrgId)); // org A's purge must never touch org B's rows
        Assert.Equal(2, purged); // and the count reported is A's alone
    }

    [Fact] // K8-74 RED today: ww_owner_state_purge + ww_owner_retired_device_read have no org scope, so A's purge deletes B's state
    public async Task K874_GivenTwoOrgsRetiredDeviceState_WhenOrgAPurgesState_ThenAOnlyRemovedAndEveryBRowSurvives()
    {
        var a = await SeedAsync("r8-k874-state-a");
        var b = await SeedAsync("r8-k874-state-b");
        Assert.Equal(2L, await StateOfAsync(a.O.Org.OrgId)); // detector
        Assert.Equal(2L, await StateOfAsync(b.O.Org.OrgId)); // detector

        var purged = await PurgeStateAsync(a.O.Org.OrgId);

        Assert.Equal(0L, await StateOfAsync(a.O.Org.OrgId));
        Assert.Equal(2L, await StateOfAsync(b.O.Org.OrgId));
        Assert.Equal(2, purged);
    }

    [Fact] // K8-74 sibling, RED today: with no app.org_id the definer still deletes every org's eligible rows; it must delete nothing
    public async Task K874_GivenNoTenantContext_WhenPurgesCalled_ThenZeroAndNothingDeleted()
    {
        var e = await SeedAsync("r8-k874-none");

        Assert.Equal(0, await PurgeRunsAsync(null));
        Assert.Equal(0, await PurgeStateAsync(null));
        Assert.Equal(2L, await RunsOfAsync(e.O.Org.OrgId));
        Assert.Equal(2L, await StateOfAsync(e.O.Org.OrgId));
    }

    // ------------------------------------------------------------------------------------------------ negative controls

    [Fact] // NC1 control: after A's purge leaves B intact, B's OWN purge removes B's finished runs and retired-device state
    public async Task NC1_Purge_GivenOrgBRowsSurvivedOrgA_WhenOrgBPurges_ThenBRowsRemoved()
    {
        var a = await SeedAsync("r8-k874-nc1-a");
        var b = await SeedAsync("r8-k874-nc1-b");
        await PurgeRunsAsync(a.O.Org.OrgId);
        await PurgeStateAsync(a.O.Org.OrgId);

        await PurgeRunsAsync(b.O.Org.OrgId);
        await PurgeStateAsync(b.O.Org.OrgId);

        Assert.Equal(0L, await RunsOfAsync(b.O.Org.OrgId));
        Assert.Equal(0L, await StateOfAsync(b.O.Org.OrgId));
    }

    [Fact] // NC2 control: the purge still respects its own eligibility - an UNFINISHED run and a LIVE device's state stay
    public async Task NC2_Purge_GivenUnfinishedRunAndActiveDeviceState_WhenOwnOrgPurges_ThenTheyStay()
    {
        var o = await R2.OrgAsync(fx, "r8-k874-nc2");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "live");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // device stays 'active'
        var org = o.Org.OrgId;
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.mobile_sync_run (org_id, id, device_id, user_id, started_at, finished_at, result, created_by, updated_by)
            VALUES (@o, @id, @d, @u, now() - interval '12 days', NULL, 'partial', @u, @u)
            """, ("o", org), ("id", Guid.CreateVersion7()), ("d", s.DeviceId), ("u", u.Id));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.mobile_sync_state (org_id, id, device_id, collection, cursor, created_by, updated_by)
            VALUES (@o, @id, @d, 'qa_k874_live', 'qa-cursor', @u, @u)
            """, ("o", org), ("id", Guid.CreateVersion7()), ("d", s.DeviceId), ("u", u.Id));
        var runsBefore = await RunsOfAsync(org);
        var stateBefore = await StateOfAsync(org);
        Assert.True(runsBefore >= 1 && stateBefore >= 1); // detector

        await PurgeRunsAsync(org); // return value not asserted: under the defect it also counts other orgs' rows
        await PurgeStateAsync(org);
        Assert.Equal(runsBefore, await RunsOfAsync(org));
        Assert.Equal(stateBefore, await StateOfAsync(org));
    }

    // ------------------------------------------------------------------------------------------------ search_path (M077 class)

    [Theory] // K8-74 RED today: M200/M201 pin search_path = pg_catalog, app (no trailing pg_temp)
    [InlineData("app.purge_mobile_refresh_tokens(integer)")]
    [InlineData("app.purge_mobile_sync_runs(integer)")]
    [InlineData("app.purge_mobile_sync_state(integer)")]
    public async Task K874_GivenRun8DefinerPurge_ThenSearchPathEndsWithPgTemp(string signature)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var definer = await Sql.ScalarAsync<bool>(super, "SELECT prosecdef FROM pg_proc WHERE oid = @s::regprocedure", ("s", signature));
        Assert.True(definer, signature + " is SECURITY DEFINER"); // detector
        var searchPath = await Sql.ScalarAsync<string?>(super, """
            SELECT substr(c, length('search_path=') + 1)
            FROM pg_proc p, unnest(p.proconfig) c
            WHERE p.oid = @s::regprocedure AND c LIKE 'search_path=%'
            """, ("s", signature));
        Assert.NotNull(searchPath);
        var last = searchPath!.Split(',').Select(x => x.Trim().Trim('"')).Last();
        Assert.Equal("pg_temp", last);
    }
}
