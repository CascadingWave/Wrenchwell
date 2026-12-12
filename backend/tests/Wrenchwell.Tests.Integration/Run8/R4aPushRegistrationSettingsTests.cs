// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (registrations/{id}/unregister).
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, push registration and provider settings (MR8-20 AC1..AC4; rulings R8-47, D36, D41; DE8c hosted exception;
/// PH-2/PH-3). RED FIRST.
/// Routes and bodies (contract P1..P3, P12 in <see cref="R8Push"/>):
///   POST   /api/v1/mobile/push/registrations      {deviceId, provider, token, platform} -> 200 {id}   (bearer, own device)
///   POST   /api/v1/mobile/push/registrations/{id}/unregister                          -> 2xx      (bearer, own registration; K8-124, was DELETE .../{id})
///   GET    /api/v1/devices/push-settings                                              -> settings (devices.administer)
///   PUT    /api/v1/devices/push-settings          {provider, payloadMode, enabled, credential?, hostedExceptionAcknowledged?}
///                                                                                     -> 200 {status, proposalId}
///   POST   /api/v1/devices/push-settings/{proposalId}/approve {}                      -> 2xx by a DIFFERENT administrator
///   SELECT app.purge_push_registrations(90)  as ww_app, caller's tenant context (M203 SECURITY DEFINER)
/// Export (D36): ExportExclusions.SecretTables gains app.push_registration and app.push_provider_setting (the DB Engineer
/// amends it); the expectation is asserted here only.
/// K8-109 B1 / K8-110 (W6-F, disclosed QA edits): a provider with no configured sender (expo, fcm_apns, cw_relay - only "fake" has
/// one) can no longer be enabled (422 on provider). AC3 stores its expo credential through a disabled configuration; the hosted-relay
/// test asserts the new refusal and records the acknowledgement through a disabled cw_relay configuration.
/// </summary>
public sealed class R4aPushRegistrationSettingsTests(TestDatabase fx)
{
    [Fact] // MR8-20-AC1: A registers for D1 (stored encrypted, audited) and D2 of user B answers 404; a cookie session is 401; malformed bodies 422
    public async Task MR820_AC1_GivenOwnAndOtherDevice_WhenRegistering_ThenOwnStoredEncryptedOtherIs404()
    {
        var o = await R2.OrgAsync(fx, "r8-push-reg");
        var a = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ra1");
        var b = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rb1");
        var sa = await R8.MobileSignInAsync(fx, o.Org.Code, a);
        var sb = await R8.MobileSignInAsync(fx, o.Org.Code, b);

        var token = R8Push.Token();
        var id = await R8Push.RegisterAsync(fx, sa, token);
        var row = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, $"SELECT to_jsonb(r)::text FROM {R8Push.Db.Registration} r WHERE id = @i", ("i", id)));
        Assert.False(string.IsNullOrEmpty(row), "the registration row exists");
        Assert.DoesNotContain(token, row, StringComparison.Ordinal); // encrypted at rest (Data Protection), never plaintext
        Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes(token)), row, StringComparison.OrdinalIgnoreCase); // not merely hex-encoded either
        Assert.Contains(a.Id.ToString(), row, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.push.registered"));
        Assert.DoesNotContain(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.push.registered"), e => e.Contains(token, StringComparison.Ordinal));

        var other = await R8.BearerAsync(fx, sa.AccessToken, HttpMethod.Post, R8Push.Registrations,
            new { deviceId = sb.DeviceId, provider = "fake", token = R8Push.Token(), platform = R8.Platform }, operationId: Guid.CreateVersion7().ToString());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        // negatives: cookie session (bearer only), missing token, unknown provider
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Web.PostAsync(R8Push.Registrations, new { deviceId = sa.DeviceId, provider = "fake", token = R8Push.Token(), platform = R8.Platform })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R8.BearerAsync(fx, sa.AccessToken, HttpMethod.Post, R8Push.Registrations,
            new { deviceId = sa.DeviceId, provider = "fake", token = (string?)null, platform = R8.Platform }, operationId: Guid.CreateVersion7().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R8.BearerAsync(fx, sa.AccessToken, HttpMethod.Post, R8Push.Registrations,
            new { deviceId = sa.DeviceId, provider = "carrier_pigeon", token = R8Push.Token(), platform = R8.Platform }, operationId: Guid.CreateVersion7().ToString())).StatusCode);
    }

    [Fact] // PH-3 / edge 1: a re-register for the same device + provider replaces the live one (one live row, the old one invalidated, history kept); unregister audits and invalidates
    public async Task MR820_GivenReRegisterAndUnregister_WhenCalled_ThenOneLiveRowAndAudited()
    {
        var o = await R2.OrgAsync(fx, "r8-push-reg");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ra2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var first = await R8Push.RegisterAsync(fx, s, R8Push.Token());
        var second = await R8Push.RegisterAsync(fx, s, R8Push.Token());
        Assert.NotEqual(first, second);
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            $"SELECT id::text, ({R8Push.Db.InvalidColumn} IS NULL)::text FROM {R8Push.Db.Registration} WHERE device_id = @d ORDER BY registered_at", ("d", s.DeviceId)));
        Assert.Equal(2, rows.Count);
        Assert.Equal($"{first}|false", rows[0]);
        Assert.Equal($"{second}|true", rows[1]);

        // Was: var del = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Delete, $"{R8Push.Registrations}/{second}");
        var del = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"{R8Push.Registrations}/{second}/unregister");
        Assert.True((int)del.StatusCode < 300, $"unregister succeeds ({(int)del.StatusCode})");
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE device_id = @d AND {R8Push.Db.InvalidColumn} IS NULL", ("d", s.DeviceId))));
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.push.unregistered"));
        // another user's registration id answers like a never-existing one
        var v = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rb2");
        var sv = await R8.MobileSignInAsync(fx, o.Org.Code, v);
        var theirs = await R8Push.RegisterAsync(fx, sv, R8Push.Token());
        // Was: Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Delete, $"{R8Push.Registrations}/{theirs}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"{R8Push.Registrations}/{theirs}/unregister")).StatusCode);
        // Was: Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Delete, $"{R8Push.Registrations}/{Guid.CreateVersion7()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"{R8Push.Registrations}/{Guid.CreateVersion7()}/unregister")).StatusCode);
    }

    [Fact] // PH-3: revoking a device unregisters its push token (no push to a revoked phone)
    public async Task MR820_GivenRevokedDevice_WhenRevoked_ThenRegistrationInvalidated()
    {
        var o = await R2.OrgAsync(fx, "r8-push-reg");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ra3");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8Push.RegisterAsync(fx, s, R8Push.Token());
        await R8.DeviceRevokeAsync(fx, await fx.AdminAsync(o), s.DeviceId, "QA lost phone");
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE device_id = @d AND {R8Push.Db.InvalidColumn} IS NULL", ("d", s.DeviceId))));
    }

    [Fact] // MR8-20-AC2 + D41: Ada's enabling proposal cannot be approved by Ada; Bea approves it; mobile.push.settings_changed names both; nothing applies before
    public async Task MR820_AC2_GivenEnablingProposal_WhenProposerApproves_ThenRefusedAndSecondAdminEnables()
    {
        var o = await R2.OrgAsync(fx, "r8-push-2nd");
        var ada = await fx.AdminAsync(o);
        var before = await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings));
        Assert.False((bool?)before["enabled"] == true, "push is disabled by default (PH-2)");
        Assert.True((bool?)before["badgeCountEnabled"] == false, "app icon badge count off by default (R8-45)");
        Assert.True((bool?)before["quietHoursRespected"] == true, "quiet hours always respected");

        var put = await R2.OkJsonAsync(await ada.PutAsync(R8Push.PushSettings, new { provider = "fake", payloadMode = "minimal", enabled = true, hostedExceptionAcknowledged = false }));
        var proposal = R8Push.ProposalId(put);
        Assert.False(string.IsNullOrEmpty(proposal), "enabling is a proposal");
        Assert.False((bool?)(await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings)))["enabled"] == true, "not enabled before approval");

        var self = await ada.PostAsync(R8Push.ApproveUrl(proposal!), new { });
        Assert.True(self.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            $"the proposer cannot approve ({(int)self.StatusCode})");
        Assert.False((bool?)(await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings)))["enabled"] == true);

        var bea = await fx.Admin2Async(o);
        var ok = await bea.PostAsync(R8Push.ApproveUrl(proposal!), new { });
        Assert.True((int)ok.StatusCode < 300, $"a second administrator approves ({(int)ok.StatusCode})");
        Assert.True((bool?)(await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings)))["enabled"] == true);
        var audits = await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.push.settings_changed");
        Assert.Contains(audits, e => e.Contains(o.Org.AdminId.ToString(), StringComparison.OrdinalIgnoreCase) && e.Contains(o.Admin2Id.ToString(), StringComparison.OrdinalIgnoreCase));

        // access: a technician 403, anonymous 401
        var tech = await fx.TechAsync(o);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(R8Push.PushSettings)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PutAsync(R8Push.PushSettings, new { provider = "fake", payloadMode = "minimal", enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(R8Push.PushSettings)).StatusCode);
    }

    [Fact] // MR8-20-AC3 + D36: a stored credential reads only "Set"; neither the credential nor any token appears in the organization export; both tables are excluded
    public async Task MR820_AC3_GivenStoredCredentialAndToken_WhenReadAndExported_ThenMaskedAndAbsent()
    {
        Assert.True(ExportExclusions.Excludes(R8Push.Db.Registration), "push_registration is excluded from the tenant export");
        Assert.True(ExportExclusions.Excludes(R8Push.Db.Setting), "push_provider_setting is excluded from the tenant export");

        var o = await R2.OrgAsync(fx, "r8-push-cred");
        var ada = await fx.AdminAsync(o);
        const string credential = "QA-PUSH-CREDENTIAL-7f3c9a1e-do-not-leak";
        // K8-109 B1 / K8-110 (W6-F, disclosed edit): expo has no sender, so it can no longer be ENABLED; the credential is stored through
        // a DISABLED expo configuration, which applies at once and goes through the same Data Protection path (was: enabled = true,
        // then approved by a second administrator). The fake cannot carry it (the fake stores no credential).
        var put = await R2.OkJsonAsync(await ada.PutAsync(R8Push.PushSettings, new { provider = "expo", payloadMode = "minimal", enabled = false, credential, hostedExceptionAcknowledged = false }));
        Assert.DoesNotContain(credential, put.ToJsonString(), StringComparison.Ordinal);

        var read = await ada.GetAsync(R8Push.PushSettings);
        var text = await read.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.DoesNotContain(credential, text, StringComparison.Ordinal);
        Assert.Equal("Set", (string?)JsonNode.Parse(text)!["credential"]);
        var stored = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, $"SELECT string_agg(to_jsonb(s)::text, ',') FROM {R8Push.Db.Setting} s"));
        Assert.DoesNotContain(credential, stored ?? string.Empty, StringComparison.Ordinal);

        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rc1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var token = R8Push.Token();
        await R8Push.RegisterAsync(fx, s, token, provider: "expo");
        var blobs = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            $"SELECT encode({R8Push.Db.TokenColumn}, 'hex') FROM {R8Push.Db.Registration} UNION ALL SELECT encode({R8Push.Db.CredentialColumn}, 'hex') FROM {R8Push.Db.Setting} WHERE {R8Push.Db.CredentialColumn} IS NOT NULL"));
        Assert.NotEmpty(blobs);

        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(ada, exportId);
        Assert.False(files.Keys.Any(k => k.Contains("push_registration", StringComparison.Ordinal) || k.Contains("push_provider_setting", StringComparison.Ordinal)),
            "neither push table is in the export");
        foreach (var (name, bytes) in files)
        {
            var body = Encoding.UTF8.GetString(bytes);
            Assert.False(body.Contains(credential, StringComparison.Ordinal), $"{name} leaks the credential");
            Assert.False(body.Contains(token, StringComparison.Ordinal), $"{name} leaks the token");
            foreach (var b in blobs) Assert.False(body.Contains(b, StringComparison.OrdinalIgnoreCase), $"{name} leaks ciphertext");
        }
    }

    [Fact] // DE8c / PLT-04: the CascadingWave-held relay needs the hosted-exception acknowledgement (422 without); with it the acknowledgement is recorded with who and when
    public async Task MR820_GivenHostedRelay_WhenNotAcknowledged_Then422ElseRecorded()
    {
        var o = await R2.OrgAsync(fx, "r8-push-hosted");
        var ada = await fx.AdminAsync(o);
        var refused = await ada.PutAsync(R8Push.PushSettings, new { provider = "cw_relay", payloadMode = "minimal", enabled = true, credential = "QA-RELAY-CRED-1", hostedExceptionAcknowledged = false });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);

        // K8-109 B1 / K8-110 (W6-F, disclosed edit): cw_relay has no sender in this process, so enabling it is refused 422 on provider
        // EVEN WITH the acknowledgement, and nothing is proposed (was: proposed, approved by Bea, then read back as in force)
        var withAck = await ada.PutAsync(R8Push.PushSettings, new { provider = "cw_relay", payloadMode = "minimal", enabled = true, credential = "QA-RELAY-CRED-1", hostedExceptionAcknowledged = true });
        var withAckText = await withAck.Content.ReadAsStringAsync();
        Assert.True(withAck.StatusCode == HttpStatusCode.UnprocessableEntity, $"enabling cw_relay with no sender is refused 422 ({(int)withAck.StatusCode}: {withAckText})");
        Assert.False(string.IsNullOrWhiteSpace((string?)JsonNode.Parse(withAckText)!["errors"]?["provider"]?[0]), $"the refusal is on provider: {withAckText}");
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, $"SELECT count(*) FROM {R8Push.Db.Setting} WHERE provider = 'cw_relay'"));

        // the acknowledgement is still recorded with who and when, through the reachable path: a DISABLED cw_relay configuration
        // applies at once (never blocked); without the acknowledgement none is recorded, with it Ada and a time are
        Assert.True((int)(await ada.PutAsync(R8Push.PushSettings, new { provider = "cw_relay", payloadMode = "minimal", enabled = false, hostedExceptionAcknowledged = false })).StatusCode < 300);
        var none = await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings));
        Assert.Equal("cw_relay", (string?)none["provider"]);
        Assert.Null(none["hostedExceptionAcknowledgedAt"]);
        Assert.True((int)(await ada.PutAsync(R8Push.PushSettings, new { provider = "cw_relay", payloadMode = "minimal", enabled = false, hostedExceptionAcknowledged = true })).StatusCode < 300);
        var read = await R2.OkJsonAsync(await ada.GetAsync(R8Push.PushSettings));
        Assert.Equal("cw_relay", (string?)read["provider"]);
        Assert.NotNull(read["hostedExceptionAcknowledgedAt"]);
        Assert.Equal(o.Org.AdminId.ToString(), (string?)read["hostedExceptionAcknowledgedBy"], ignoreCase: true);

        // malformed: unknown payload mode
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ada.PutAsync(R8Push.PushSettings, new { provider = "fake", payloadMode = "everything", enabled = true })).StatusCode);
    }

    [Fact] // R8-47 / D35: the purge removes only registrations invalidated more than 90 days ago, only in the CALLING organization
    public async Task MR820_GivenOldAndRecentInvalidations_WhenPurged_ThenOnlyOldOfCallingOrgGone()
    {
        var a = await R2.OrgAsync(fx, "r8-push-purge-a");
        var b = await R2.OrgAsync(fx, "r8-push-purge-b");
        async Task<(Guid Old, Guid Recent, Guid Live)> SeedAsync(ApprovalOrg o, string key)
        {
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, key);
            var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
            var old = await R8Push.RegisterAsync(fx, s, R8Push.Token());
            var recent = await R8Push.RegisterAsync(fx, s, R8Push.Token()); // invalidates "old"
            var live = await R8Push.RegisterAsync(fx, s, R8Push.Token(), provider: "expo");
            // Was: Assert.True((int)(await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Delete, $"{R8Push.Registrations}/{recent}")).StatusCode < 300);
            Assert.True((int)(await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, $"{R8Push.Registrations}/{recent}/unregister")).StatusCode < 300);
            await fx.SuperExecWithoutTriggersAsync(
                $"UPDATE {R8Push.Db.Registration} SET registered_at = now() - interval '200 days', {R8Push.Db.InvalidColumn} = now() - interval '91 days' WHERE id = @i", ("i", old));
            await fx.SuperExecWithoutTriggersAsync(
                $"UPDATE {R8Push.Db.Registration} SET registered_at = now() - interval '200 days', {R8Push.Db.InvalidColumn} = now() - interval '10 days' WHERE id = @i", ("i", recent));
            return (old, recent, live);
        }

        var ra = await SeedAsync(a, "pg1");
        var rb = await SeedAsync(b, "pg2");
        var purged = await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<int>(c, $"SELECT {R8Push.Db.Purge}(90)"), commit: true);
        Assert.Equal(1, purged);
        async Task<bool> ExistsAsync(Guid org, Guid id) =>
            await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE id = @i", ("i", id))) == 1;
        Assert.False(await ExistsAsync(a.Org.OrgId, ra.Old));
        Assert.True(await ExistsAsync(a.Org.OrgId, ra.Recent));
        Assert.True(await ExistsAsync(a.Org.OrgId, ra.Live));
        Assert.True(await ExistsAsync(b.Org.OrgId, rb.Old)); // B's old row is untouched by A's purge
        Assert.Equal(0, await fx.AsAppAsync(null, c => Sql.ScalarAsync<int>(c, $"SELECT {R8Push.Db.Purge}(90)"), commit: true)); // no tenant context: nothing
    }
}
