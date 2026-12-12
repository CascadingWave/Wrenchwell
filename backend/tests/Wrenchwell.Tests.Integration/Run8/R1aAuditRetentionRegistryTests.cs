using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;


/// <summary>
/// MR8-07 audit/retention registration (D34, D35, R8-10) and MR8-09 idempotency retention for mobile organizations
/// (D10, R8-12). RED until M200 and the Mobile module land. Purge function name is assumption A7 in <see cref="R8"/>.
/// </summary>
public sealed class R1aAuditRetentionRegistryTests(TestDatabase fx)
{
    [Fact] // MR8-07-AC3: the purge removes only out-of-retention token rows; device rows stay; a direct DELETE as ww_app is 42501
    public async Task MR807_AC3_GivenAgedRows_WhenPurgeRuns_ThenOnlyTokensGoAndDirectDeleteRefused()
    {
        var o = await R2.OrgAsync(fx, "r8-retn");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ret1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        // age the token past 400 days and the device row the same way (devices are retained regardless of age)
        // Developer adjustment (R1a): ck_mobile_refresh_token_expiry requires expires_at > issued_at, so the aged seed moves issued_at too
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.mobile_refresh_token SET issued_at = now() - interval '402 days', expires_at = now() - interval '401 days', revoked_at = now() - interval '401 days'");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.mobile_device SET created_at = now() - interval '401 days' WHERE install_id = @i", ("i", s.InstallId));

        var purged = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT app.purge_mobile_refresh_tokens(400)"), commit: true);
        Assert.True(purged >= 1, "the aged token rows are purged");
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_refresh_token WHERE expires_at < now() - interval '400 days'")));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_device WHERE install_id = @i", ("i", s.InstallId))));

        var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.mobile_device WHERE install_id = @i", ("i", s.InstallId)));
        Assert.Equal("42501", ex.SqlState);
    }

    [Fact] // MR8-07-AC4: a mobile audit payload carries counts and ids only - no entry text, name, token or secret
    public async Task MR807_AC4_GivenDeviceRegistration_WhenAudited_ThenNoContentInPayload()
    {
        var o = await R2.OrgAsync(fx, "r8-retn");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ret2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE action LIKE 'mobile.%'"));
        Assert.NotEmpty(rows); // detector control: mobile events are written at all
        foreach (var row in rows)
        {
            Assert.DoesNotContain(s.AccessToken, row, StringComparison.Ordinal);
            Assert.DoesNotContain(s.RefreshToken, row, StringComparison.Ordinal);
            if (s.DeviceSecret is { } secret) Assert.DoesNotContain(secret, row, StringComparison.Ordinal);
            Assert.DoesNotContain(fx.Password, row, StringComparison.Ordinal);
        }
    }

    [Fact] // MR8-09-AC1: the first mobile device raises the org's idempotency retention to 720 h, audited; another org stays on 72
    public async Task MR809_AC1_GivenFirstDevice_WhenRegistered_ThenRetention720AndOtherOrg72()
    {
        var o = await R2.OrgAsync(fx, "r8-idem");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "idm1");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var mobileOrg = await EffectiveRetentionAsync(o.Org.OrgId);
        Assert.Equal(720, mobileOrg);
        var plain = await R2.OrgAsync(fx, "r8-idem-plain");
        Assert.Equal(72, await EffectiveRetentionAsync(plain.Org.OrgId));

        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE to_jsonb(audit_event)::text LIKE '%key_retention_hours%'")) >= 1,
            "the rule raise is audited");
    }

    [Fact] // MR8-09-AC2: a replay 20 days after the original still answers the stored response for a mobile organization
    public async Task MR809_AC2_GivenLostResponse_WhenReplayedOnDay20_ThenIdempotentReplayed()
    {
        // Developer adjustment (R1a): ONE org end to end - the mobile device (retention raise) and the probe write
        // must live in the same organization, or the 720 h window proves nothing
        var x = await WoQa.SetupAsync(fx, "r8-idem-wo");
        var mu = await R8.EnrolledUserAsync(fx, x.O.Org.OrgId, x.O.Org.Code, "idm1");
        await R8.MobileSignInAsync(fx, x.O.Org.Code, mu);
        var op = Guid.CreateVersion7().ToString();
        // Developer adjustment (R1a): the bare /requests body was invalid (422); the probe is the known-good time add
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "idm", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Replay probe order");
        HttpResponseMessage first;
        using (ApiClient.FlowScope(ApiClient.Op(op))) // FX13b-7: never the shared Headers
        {
            first = await tec.Client.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "Replay probe day 0" });
        }

        Assert.True((int)first.StatusCode < 300);
        // Developer adjustment (R1a): the column is idempotency_key, and the window lives in expires_at (created_at + retention), so both shift; row_version bumps for the trigger
        await fx.SuperExecAsync("UPDATE app.idempotency_key SET created_at = created_at - interval '20 days', expires_at = expires_at - interval '20 days', row_version = row_version + 1 WHERE idempotency_key = @k", ("k", op));

        HttpResponseMessage replay;
        using (ApiClient.FlowScope(ApiClient.Op(op))) // FX13b-7: never the shared Headers
        {
            replay = await tec.Client.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "Replay probe day 0" });
        }

        Assert.True(replay.Headers.TryGetValues("Idempotent-Replayed", out var v) && v.First() == "true", "the stored response is replayed on day 20");
        Assert.Equal(1L, await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.time_entry WHERE note = 'Replay probe day 0'")));
    }

    /// <summary>The effective per-org retention through the product's own RuleLookup (the exact read the middleware makes).</summary>
    private Task<int> EffectiveRetentionAsync(Guid org) =>
        fx.RunAsync(org, sp => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Wrenchwell.Data.RuleLookup>(sp).IntAsync("platform.request_limits", "idempotency.key_retention_hours"));
}
