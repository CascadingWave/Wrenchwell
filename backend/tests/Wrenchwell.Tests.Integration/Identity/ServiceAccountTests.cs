using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Service accounts and API keys (PLT-20 AC1-AC8) and the machine-client part of meter readings (PLT-34 AC1, AC5):
/// keys are created once and shown once, stored as a hash with a public prefix, scoped, expire with no grace, are revoked
/// on the next call, stop when the owner is deactivated, travel only in the X-Api-Key header, and every creation, use
/// and revocation is an audit event with actor kind service account.
/// </summary>
public sealed class ServiceAccountTests(TestDatabase fx)
{
    private static DateOnly InDays(int d) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(d);

    private static object Batch(Guid meter, decimal value, DateTimeOffset at, string key) =>
        new { readings = new[] { new { meterId = meter, value, observedAt = at, sourceRef = key } } };

    private async Task<(Ctx C, Guid Account, string Key, Guid KeyId, Guid Meter)> ReadingKeyAsync(string orgKey, params string[] scopes)
    {
        var c = await fx.NewAssetAsync(orgKey);
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours, source: "api"));
        var account = await R6.ServiceAccountAsync(c.Admin, c.Org.Org.AdminId, "Meter gateway " + Guid.NewGuid().ToString("N")[..6], "meters.create", "meters.view", "assets.view");
        var key = await R6.KeyAsync(c.Admin, account, InDays(30), scopes);
        return (c, account, (string)key["key"]!, Guid.Parse((string)key["id"]!), meter);
    }

    [Fact] // PLT-20 AC4 + AC8: the key is returned once; neither the detail nor the database holds it (hash and prefix only); creation is audited
    public async Task PLT20_AC4_GivenNewKey_WhenReloadedOrFetched_ThenSecretNotRetrievableAndOnlyHashStored()
    {
        var (c, account, key, keyId, _) = await ReadingKeyAsync("r6-sa", "meters.create");
        Assert.StartsWith("wwk_", key);
        var detail = await c.Admin.GetAsync($"/api/v1/service-accounts/{account}");
        var body = await detail.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.DoesNotContain(key, body, StringComparison.Ordinal);
        Assert.DoesNotContain(key.Split('.')[2], body, StringComparison.Ordinal);
        var keyRow = (await R2.OkJsonAsync(detail))["keys"]!.AsArray().Single(k => (string)k!["id"]! == keyId.ToString())!;
        Assert.Equal(key.Split('.')[0], (string)keyRow["keyPrefix"]!);
        Assert.Equal("active", (string)keyRow["status"]!);

        var row = await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(k)::text FROM app.api_key k WHERE id = @id", ("id", keyId)));
        Assert.DoesNotContain(key.Split('.')[2], row, StringComparison.Ordinal);
        Assert.Equal(32, await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ScalarAsync<int>(cn, "SELECT octet_length(key_hash) FROM app.api_key WHERE id = @id", ("id", keyId))));
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org.Org.OrgId, "api_key.created", keyId));
        var audit = await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ScalarAsync<string>(cn, "SELECT new_value::text FROM audit.audit_event WHERE action = 'api_key.created' AND entity_id = @id", ("id", keyId)));
        Assert.DoesNotContain(key.Split('.')[2], audit, StringComparison.Ordinal);
    }

    [Fact] // PLT-20 AC1: a key scoped to read assets calls a write endpoint: 403 and a permission-denied event (actor kind service account); the read works
    public async Task PLT20_AC1_GivenReadAssetsKey_WhenWriteEndpointCalled_Then403AndDeniedEvent()
    {
        var (c, account, key, _, meter) = await ReadingKeyAsync("r6-sa", "assets.view");
        using var http = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
        var denied = await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @a AND actor_kind = 'service_account'", ("a", account));
        var write = await R6.PostJsonAsync(http, "/api/v1/meter-readings", Batch(meter, 5m, DateTimeOffset.UtcNow.AddMinutes(-5), "sa-ac1"));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(denied + 1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @a AND actor_kind = 'service_account'", ("a", account)));
        Assert.Equal(0L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
        // a service account is not a person: "signed in" routes (own account, sign-out) are refused
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/account/sessions")).StatusCode);
    }

    [Fact] // PLT-20 AC2: a key past its expiry is refused with 401 and no grace; the refusal is audited
    public async Task PLT20_AC2_GivenExpiredKey_WhenUsed_Then401WithoutGrace()
    {
        var (c, _, key, keyId, _) = await ReadingKeyAsync("r6-sa", "assets.view");
        using var http = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
        // one second past expiry (setup through the application role in the organization's context)
        await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ExecAsync(cn, "UPDATE app.api_key SET issued_at = now() - interval '2 days', expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE id = @id", ("id", keyId)), commit: true);
        var res = await http.GetAsync($"/api/v1/assets/{c.Asset}");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.DoesNotContain("expired", await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase); // generic answer
        Assert.Equal(1L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.api_key_refused' AND entity_id = @id AND new_value->>'reason' = 'expired'", ("id", keyId)));
    }

    [Fact] // PLT-20 AC3 + AC8: revoked while in use, the next call fails; the delay is within the documented api_key.cache_seconds (the check runs on every call: 0); revocation audited
    public async Task PLT20_AC3_GivenKeyRevokedWhileInUse_WhenNextCallArrives_ThenFailsWithinDocumentedTtl()
    {
        var (c, account, key, keyId, _) = await ReadingKeyAsync("r6-sa", "assets.view");
        using var http = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
        var ttlSeconds = (int)(decimal)(await R2.OkJsonAsync(await c.Admin.GetAsync("/api/v1/rules/lookup?set=platform.security_defaults&key=api_key.cache_seconds")))["number"]!;
        Assert.True(ttlSeconds > 0);

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys/{keyId}/revoke", new { reason = "Rotated after a leak drill" }));
        var revokedAt = Stopwatch.StartNew();
        var next = await http.GetAsync($"/api/v1/assets/{c.Asset}");
        revokedAt.Stop();
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        Assert.True(revokedAt.Elapsed < TimeSpan.FromSeconds(ttlSeconds), $"propagation took {revokedAt.Elapsed}, documented maximum {ttlSeconds} s");
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org.Org.OrgId, "api_key.revoked", keyId));
        Assert.True(await fx.AuditCountAsync(c.Org.Org.OrgId, "security.api_key_used", keyId) >= 1);
        Assert.Equal(1L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.api_key_refused' AND entity_id = @id AND new_value->>'reason' = 'revoked'", ("id", keyId)));
        // revoking again is a conflict, without a reason a validation error
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys/{keyId}/revoke", new { reason = "again" }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys/{keyId}/revoke", new { reason = " " }));
    }

    [Fact] // PLT-20 AC5 + PLT-21 AC4: a key in a query string is rejected (400) and its value is not written to the logs
    public async Task PLT20_AC5_GivenKeyInQueryString_WhenSent_ThenRejectedAndNotLogged()
    {
        var (c, _, key, _, _) = await ReadingKeyAsync("r6-sa", "assets.view");
        var host = R6.Host(fx);
        using var http = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var viaParam = await http.GetAsync($"/api/v1/assets/{c.Asset}?api_key={Uri.EscapeDataString(key)}");
        Assert.Equal((HttpStatusCode)422, viaParam.StatusCode);
        Assert.Contains("X-Api-Key", await viaParam.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var viaOtherName = await http.GetAsync($"/api/v1/assets?search={Uri.EscapeDataString(key)}");
        Assert.Equal((HttpStatusCode)422, viaOtherName.StatusCode);
        // even with a valid header the query-string copy is refused
        using var both = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/assets/{c.Asset}?token={Uri.EscapeDataString(key)}");
        both.Headers.Add("X-Api-Key", key);
        Assert.Equal((HttpStatusCode)422, (await http.SendAsync(both)).StatusCode);
        var secret = key.Split('.')[2];
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal));
        // negative control: the capture sees this host's log lines (a refused request is logged by route, never by raw path)
        await http.GetAsync($"/api/v1/assets/{Ids.New()}");
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request refused: 401", StringComparison.Ordinal) && l.Contains("/api/v1/assets/{id:guid}", StringComparison.Ordinal));
    }

    [Fact] // PLT-20 AC6: when the key's owner is deactivated, the key stops working (and the account shows its owner deactivated)
    public async Task PLT20_AC6_GivenOwnerDeactivated_WhenKeyUsed_ThenStops()
    {
        var c = await fx.NewAssetAsync("r6-sa");
        var ownerEmail = $"owner.{Guid.NewGuid():N}"[..20] + "@qa-r6-sa.test";
        var owner = await fx.CreateUserAsync(c.Org.Org.OrgId, "Olive Owner", ownerEmail, BaselineRoles.Planner);
        var account = await R6.ServiceAccountAsync(c.Admin, owner, "Owned feed " + Guid.NewGuid().ToString("N")[..6], "assets.view");
        var key = (string)(await R6.KeyAsync(c.Admin, account, InDays(10)))["key"]!;
        using var http = R6.Machine(fx, key);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
        var rv = (int)(await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/users/{owner}")))["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await c.Admin.PostAsync($"/api/v1/users/{owner}/deactivate", new { reason = "Left the company", rowVersion = rv }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
        var detail = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/service-accounts/{account}"));
        Assert.False((bool)detail["ownerActive"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { expiresOn = InDays(5) }));
    }

    [Fact] // PLT-20 AC7 + PLT-34 AC5: a key of organization A given ids of organization B gets 404 (identical to a never-existing id); per batch item "not_found" exactly as for an unknown meter
    public async Task PLT20_AC7_GivenKeyOfOrgA_WhenGivenIdsOfOrgB_Then404()
    {
        var (c, _, key, _, meter) = await ReadingKeyAsync("r6-sa", "meters.create", "meters.view", "assets.view");
        var other = await fx.NewAssetAsync("r6-sa-other");
        var foreignMeter = await CreateMeterAsync(other.Admin, other.Asset, Meter("Run hours", other.Hours, source: "api"));
        using var http = R6.Machine(fx, key);
        foreach (var path in new[] { $"/api/v1/assets/{other.Asset}", $"/api/v1/meters/{foreignMeter}" })
        {
            var cross = await http.GetAsync(path);
            var never = await http.GetAsync(path.Replace(path.Split('/')[^1], Ids.New().ToString(), StringComparison.Ordinal));
            Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            var a = (JsonNode.Parse(await cross.Content.ReadAsStringAsync()) as JsonObject)!;
            var b = (JsonNode.Parse(await never.Content.ReadAsStringAsync()) as JsonObject)!;
            a.Remove("traceId");
            b.Remove("traceId");
            Assert.Equal(b.ToJsonString(), a.ToJsonString());
        }

        var t = DateTimeOffset.UtcNow.AddMinutes(-30);
        var res = await R2.OkJsonAsync(await R6.PostJsonAsync(http, "/api/v1/meter-readings", new
        {
            readings = new[]
            {
                new { meterId = foreignMeter, value = 5m, observedAt = t, sourceRef = "x-org" },
                new { meterId = Ids.New(), value = 5m, observedAt = t, sourceRef = "x-none" },
            },
        }));
        var results = res["results"]!.AsArray();
        Assert.All(results, r => Assert.Equal("not_found", (string?)r!["code"]));
        Assert.Equal(results[0]!["message"]!.ToJsonString(), results[1]!["message"]!.ToJsonString());
        Assert.Equal(0L, await fx.CountAsync(other.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", foreignMeter)));
        Assert.Equal(0L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
    }

    [Fact] // PLT-20 AC8: key events are audited (created, used, revoked) and api_key is a retention-governed record type
    public async Task PLT20_AC8_GivenKeyLifecycle_WhenEventsOccur_ThenEachAuditedAndRetentionGoverned()
    {
        var (c, account, key, keyId, _) = await ReadingKeyAsync("r6-sa", "assets.view");
        using var http = R6.Machine(fx, key);
        await http.GetAsync($"/api/v1/assets/{c.Asset}");
        await http.GetAsync($"/api/v1/assets/{c.Asset}");
        await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys/{keyId}/revoke", new { reason = "End of pilot" });
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org.Org.OrgId, "api_key.created", keyId));
        Assert.Equal(2L, await fx.AuditCountAsync(c.Org.Org.OrgId, "security.api_key_used", keyId));
        Assert.Equal(1L, await fx.AuditCountAsync(c.Org.Org.OrgId, "api_key.revoked", keyId));
        Assert.Equal(2L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.api_key_used' AND entity_id = @id AND actor_kind = 'service_account' AND actor_id = @a AND source = 'api'", ("id", keyId), ("a", account)));
        Assert.NotNull(await fx.AsAppAsync(c.Org.Org.OrgId, cn => Sql.ScalarAsync<DateTime?>(cn, "SELECT last_used_at FROM app.api_key WHERE id = @id", ("id", keyId))));
        await using var su = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM rules.record_type WHERE code IN ('api_key') AND table_name = 'app.api_key'"));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM rules.record_type WHERE code = 'service_account'"));
    }

    [Fact] // PLT-20 validation: name, purpose, owner and at least one scope; approve/sign/administer are refused for a machine; key expiry capped by rule data; keys within the account scope
    public async Task PLT20_GivenInvalidInput_WhenSaved_ThenFieldErrors()
    {
        var c = await fx.NewAssetAsync("r6-sa");
        var res = await c.Admin.PostAsync("/api/v1/service-accounts", new { name = "", purpose = "", ownerUserId = (Guid?)null, scopes = Array.Empty<string>() });
        var p = await R4Assets.ProblemAsync(res, (HttpStatusCode)422);
        foreach (var f in new[] { "name", "purpose", "ownerUserId", "scopes" }) Assert.NotNull(p["errors"]![f]);
        await R4Assets.ProblemAsync(await c.Admin.PostAsync("/api/v1/service-accounts", new { name = "Approver bot", purpose = "x", ownerUserId = c.Org.Org.AdminId, scopes = new[] { "transfers.approve" } }), (HttpStatusCode)422);
        await R4Assets.ProblemAsync(await c.Admin.PostAsync("/api/v1/service-accounts", new { name = new string('n', 121), purpose = "x", ownerUserId = c.Org.Org.AdminId, scopes = new[] { "assets.view" } }), (HttpStatusCode)422);
        var account = await R6.ServiceAccountAsync(c.Admin, c.Org.Org.AdminId, "Valid bot " + Guid.NewGuid().ToString("N")[..6], "assets.view");
        var tooLong = await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { expiresOn = InDays(366 + 2) });
        Assert.NotNull((await R4Assets.ProblemAsync(tooLong, (HttpStatusCode)422))["errors"]!["expiresOn"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { expiresOn = (DateOnly?)null }), (HttpStatusCode)422))["errors"]!["expiresOn"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { expiresOn = InDays(-1) }), (HttpStatusCode)422))["errors"]!["expiresOn"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { expiresOn = InDays(5), scopes = new[] { "meters.create" } }), (HttpStatusCode)422))["errors"]!["scopes"]);
        // a technician (no service_accounts permission) cannot list or create
        var tech = await fx.TechAsync(c.Org);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync("/api/v1/service-accounts"));
        // unauthenticated (no key, no session)
        using var anon = R6.Machine(fx, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/service-accounts")).StatusCode);
        using var bad = R6.Machine(fx, "wwk_ABCDEFGH." + Guid.NewGuid().ToString("N") + ".not-a-real-secret-value-xx");
        Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync($"/api/v1/assets/{c.Asset}")).StatusCode);
    }

    [Fact] // PLT-34 AC1 with a key: a service account with the reading scope posts readings; the repeat returns the existing reading; actor recorded as the service account
    public async Task PLT34_AC1_GivenServiceAccountWithReadingScope_WhenPostingTwice_ThenStoredOnceAndAttributed()
    {
        // the reading scope: meters.create to record, meters.view to address the meter (same rule as for a person)
        var (c, account, key, _, meter) = await ReadingKeyAsync("r6-sa", "meters.create", "meters.view");
        using var http = R6.Machine(fx, key);
        var t = DateTimeOffset.UtcNow.AddMinutes(-20);
        var body = new
        {
            readings = new[]
            {
                new { meterId = meter, value = 100m, observedAt = t, sourceRef = "gw-1" },
                new { meterId = meter, value = 104m, observedAt = t.AddMinutes(5), sourceRef = "gw-2" },
                new { meterId = meter, value = 100m, observedAt = t, sourceRef = "gw-1" },
                new { meterId = meter, value = 1m, observedAt = DateTimeOffset.UtcNow.AddDays(2), sourceRef = "gw-3" },
            },
        };
        var first = await R2.OkJsonAsync(await R6.PostJsonAsync(http, "/api/v1/meter-readings", body));
        Assert.Equal([("accepted", (string?)null), ("accepted", null), ("duplicate", null), ("rejected", "future_time")],
            first["results"]!.AsArray().Select(r => ((string)r!["outcome"]!, (string?)r["code"])).ToList());
        var again = await R2.OkJsonAsync(await R6.PostJsonAsync(http, "/api/v1/meter-readings", body));
        Assert.Equal(0, (int)again["accepted"]!);
        Assert.Equal(3, (int)again["duplicates"]!);
        Assert.Equal(first["results"]![0]!["readingId"]!.ToJsonString(), again["results"]![0]!["readingId"]!.ToJsonString());
        Assert.Equal(2L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source = 'api' AND created_by = @a", ("m", meter), ("a", account)));
        Assert.True(await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_type = 'meter_reading' AND actor_kind = 'service_account' AND actor_id = @a", ("a", account)) >= 2);
    }

    [Fact] // PLT-34 AC5: a key without the reading scope gets 403 (nothing stored); the meter id of another organization is 404-equivalent (see PLT20_AC7)
    public async Task PLT34_AC5_GivenKeyWithoutReadingScope_WhenPosting_Then403()
    {
        var (c, _, key, _, meter) = await ReadingKeyAsync("r6-sa", "meters.view");
        using var http = R6.Machine(fx, key);
        var res = await R6.PostJsonAsync(http, "/api/v1/meter-readings", Batch(meter, 7m, DateTimeOffset.UtcNow.AddMinutes(-3), "no-scope"));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
        // malformed batch with the right scope: a validation problem, not a crash
        var (_, _, key2, _, _) = await ReadingKeyAsync("r6-sa", "meters.create", "meters.view");
        using var http2 = R6.Machine(fx, key2);
        Assert.Equal((HttpStatusCode)422, (await R6.PostJsonAsync(http2, "/api/v1/meter-readings", new { readings = Array.Empty<object>() })).StatusCode);
    }

    [Fact] // PLT-20 organization isolation through the API: B's service account and key ids from A are 404 identical to never-existing; nothing changes in B
    public async Task PLT20_GivenOrgBServiceAccount_WhenOrgAReadsOrWrites_Then404AndNothingWritten()
    {
        var a = await fx.NewAssetAsync("r6-sa");
        var b = await fx.NewAssetAsync("r6-sa-other");
        var accountB = await R6.ServiceAccountAsync(b.Admin, b.Org.Org.AdminId, "B feed " + Guid.NewGuid().ToString("N")[..6], "assets.view");
        var keyB = Guid.Parse((string)(await R6.KeyAsync(b.Admin, accountB, InDays(5)))["id"]!);
        var rvB = (int)(await R2.OkJsonAsync(await b.Admin.GetAsync($"/api/v1/service-accounts/{accountB}")))["rowVersion"]!;
        var requests = new (HttpMethod M, string P, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/service-accounts/{a}", null),
            (HttpMethod.Put, "/api/v1/service-accounts/{a}", new { name = "Hijack", purpose = "x", ownerUserId = a.Org.Org.AdminId, scopes = new[] { "assets.view" }, rowVersion = rvB }),
            (HttpMethod.Post, "/api/v1/service-accounts/{a}/disable", new { reason = "x" }),
            (HttpMethod.Post, "/api/v1/service-accounts/{a}/keys", new { expiresOn = InDays(3) }),
            (HttpMethod.Post, "/api/v1/service-accounts/{a}/keys/{k}/revoke", new { reason = "x" }),
        };
        foreach (var (m, p, body) in requests)
        {
            var cross = await a.Admin.SendAsync(m, p.Replace("{a}", accountB.ToString()).Replace("{k}", keyB.ToString()), body);
            var never = await a.Admin.SendAsync(m, p.Replace("{a}", Ids.New().ToString()).Replace("{k}", Ids.New().ToString()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{m} {p}: {(int)cross.StatusCode}");
            var x = (JsonNode.Parse(await cross.Content.ReadAsStringAsync()) as JsonObject)!;
            var y = (JsonNode.Parse(await never.Content.ReadAsStringAsync()) as JsonObject)!;
            x.Remove("traceId");
            y.Remove("traceId");
            Assert.Equal(y.ToJsonString(), x.ToJsonString());
        }

        var after = await R2.OkJsonAsync(await b.Admin.GetAsync($"/api/v1/service-accounts/{accountB}"));
        Assert.Equal(rvB, (int)after["rowVersion"]!);
        Assert.Equal("active", (string)after["status"]!);
        Assert.Single(after["keys"]!.AsArray());
        Assert.DoesNotContain((await R2.OkJsonAsync(await a.Admin.GetAsync("/api/v1/service-accounts?pageSize=100")))["items"]!.AsArray(), i => (string)i!["id"]! == accountB.ToString());
    }
}
