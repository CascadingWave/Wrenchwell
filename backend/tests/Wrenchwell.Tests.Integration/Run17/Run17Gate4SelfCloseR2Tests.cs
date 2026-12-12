using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 Gate 4 self-close review round 2 (QA red first; tests only, grounded at db1888f8): CR2-1, BadgeService's device-less requests.
/// Today a request WITHOUT a device id is keyed by its address (BadgeAttemptLimiter.Key == AddressKey), checked at factor 1, and - since CR1-3 -
/// never cleared by a success; so wrong PINs of several people at one address with no device id add up to a lock of the whole address at the
/// DEVICE threshold. The fix: a device-less request has its own device bucket (AddressKey + "|dev:-"), checked at factor 1 and cleared on that
/// request's success; the address bucket (5 x) is never cleared by a success. The key itself is a structural test
/// (Wrenchwell.Tests.Structural.Run17Gate4Tests.CR2_1_...). Own API host per test (its own singleton limiter); client addresses from a test header
/// (the S17-10 / R1 pattern). Synthetic data only.
/// </summary>
public sealed class Run17Gate4SelfCloseR2BadgeTests(TestDatabase fx)
{
    private const string ClientAddressHeader = "X-Test-Client-Address";
    private const string Pin = "2580";
    private const string WrongPin = "9753";

    private sealed class ClientAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(ClientAddressHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private WebApplicationFactory<Program> Host()
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ClientAddressStartupFilter>()));
    }

    private static async Task<(int Status, string? State, int? Attempts)> SignInAsync(WebApplicationFactory<Program> host, string org, string address, string code, string pin)
    {
        var c = new ApiClient(host);
        c.Headers[ClientAddressHeader] = address;
        var res = await c.PostAsync("/api/v1/auth/badge/sign-in", new { organization = org, code, pin, deviceId = (string?)null });
        var text = await res.Content.ReadAsStringAsync();
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        return ((int)res.StatusCode, (string?)json?["status"], (int?)json?["attemptsUsed"]);
    }

    // Expected red (db1888f8): the device-less key IS the address key, checked at factor 1: A's T-1 wrong PINs and B's 1 wrong PIN make T failures
    // in it, A's success did not clear it (CR1-3: a device-less success clears nothing), so the further correct sign-in is 429 rate_limited.
    [Fact] // CR2-1: from one address, no device id: user A gets T-1 wrong PINs then signs in; user B gets 1 wrong PIN; a further correct badge sign-in from that address with no device id succeeds (the device-less bucket was cleared by A's success; the address bucket holds T < 5T)
    public async Task CR2_1_GivenDevicelessWrongPinsOfTwoPeopleAroundASuccess_WhenFurtherCorrectSignIn_ThenSignedInNotRateLimited()
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var o = await fx.SeedOrgAsync($"qa-r17sc2-{key}", $"QA R17 SC2 {key}");
        var threshold = (int)await fx.CountAsync(o.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        Assert.True(threshold is >= 2 and <= 20, $"setup: a usable lockout threshold ({threshold})");
        var admin = await fx.SessionAsync(o.Code, o.AdminEmail);
        var codeA = await R5Labels.IssueBadgeAsync(admin, await fx.OperatorAsync(o.OrgId, "Ada Operator", $"ada.{key}@{o.Code}.test"), Pin);
        var codeB = await R5Labels.IssueBadgeAsync(admin, await fx.OperatorAsync(o.OrgId, "Ben Operator", $"ben.{key}@{o.Code}.test"), Pin);
        await using var host = Host();
        var nat = "203.0.113." + Random.Shared.Next(10, 250);

        // A: T-1 wrong PINs (below A's own lockout), no device id
        var problems = new List<string>();
        for (var i = 0; i < threshold - 1; i++)
        {
            var w = await SignInAsync(host, o.Code, nat, codeA, WrongPin);
            if (w.Status != 401 || w.Attempts != i + 1) problems.Add($"A wrong PIN {i + 1}: {w.Status} {w.State} {w.Attempts}");
        }

        Assert.True(problems.Count == 0, "setup: each of A's wrong PINs is answered 401 with A's own count: " + string.Join("; ", problems));

        var ok = await SignInAsync(host, o.Code, nat, codeA, Pin);
        Assert.True(ok.Status == 200 && ok.State == "signed_in", $"setup: A's device-less sign-in succeeds: {ok.Status} {ok.State}");

        var b = await SignInAsync(host, o.Code, nat, codeB, WrongPin);
        Assert.True(b.Status == 401 && b.Attempts == 1, $"setup: B's wrong PIN is answered 401 with B's own count 1: {b.Status} {b.State} {b.Attempts}");

        var again = await SignInAsync(host, o.Code, nat, codeA, Pin);
        Assert.True(again.Status == 200 && again.State == "signed_in",
            $"after A's success cleared the device-less bucket ({threshold} failures at the address in all, below 5 x {threshold}) a correct device-less sign-in succeeds: {again.Status} {again.State}");
    }
}

/// <summary>
/// Run 17 Gate 4 self-close review round 2 (QA red first; tests only, grounded at db1888f8): CR2-5, AuditDefaultRepartition record failures.
/// After the commit each recordMove call is wrapped: a failure for one organization does not stop the others, the failed organizations are reported
/// on the result (a new init property IReadOnlyList&lt;Guid&gt; RecordFailures, read by reflection so this file compiles today) and RunAsync returns
/// normally with ChainIntactAfter computed. (The Tools command's print and exit code 4 are a structural test: Run17Gate4Tests.CR2_5_....)
/// Isolation: the park/restore of the default partition of Run17Gate4TestsAuditRepartition (same collection, never parallel), own park name.
/// Months 2098-2099 are used by no other test's audit row (2091-2093 collided with Run17RoundR2AuditRepartitionTests, F1948).
/// </summary>
[Collection(Run17AuditRepartitionCollection.Name)]
public sealed class Run17Gate4SelfCloseR2AuditRepartitionTests(TestDatabase fx) : IAsyncLifetime
{
    private const string Park = "audit_event_default_r17sc2park";

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    private static DateTimeOffset Mid(int y, int m, int day = 15) => new(y, m, day, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", Park)) == 0,
            "a parked default from an earlier test is still there (a previous clean-up failed)");
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
        await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default");
        await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event_default RENAME TO {Park}");
        await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT");
        await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_default')");
        await tx.CommitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            var current = await DefaultPartitionAsync(super);
            if (current is not null)
            {
                await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event DETACH PARTITION audit.\"{current}\"");
                await Sql.ExecAsync(super, $"INSERT INTO audit.{Park} SELECT * FROM audit.\"{current}\"");
                await Sql.ExecAsync(super, $"DROP TABLE audit.\"{current}\"");
            }

            await Sql.ExecAsync(super, $"ALTER TABLE audit.{Park} RENAME TO audit_event_default");
            await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event ATTACH PARTITION audit.audit_event_default DEFAULT");
            await tx.CommitAsync();
        }

        await using var check = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("audit_event_default", await DefaultPartitionAsync(check));
    }

    private static async Task<string?> DefaultPartitionAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, """
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) = 'DEFAULT'
            """);
        return rows.SingleOrDefault();
    }

    private Task<Guid> OrgAsync(string key) => fx.CreateOrganizationAsync("r17sc2" + key + Hex(6), "QA repartition SC2 " + key);

    private async Task PlantAsync(Guid org, DateTimeOffset at) =>
        await fx.RunAsync(org, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.repartition_probe", "qa_probe", Ids.New())));

    private async Task<bool> IntactAsync(Guid org) => (await fx.RunAsync(org, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync())).Result == "intact";

    // Expected red (db1888f8): recordMove is awaited bare in a foreach after the commit: the first organization's exception escapes RunAsync, the
    // second organization is never recorded and no result is returned.
    [Fact] // CR2-5: two organizations' rows moved; recordMove throws for the first one called: the second is still called, RunAsync returns the applied result with ChainIntactAfter computed, and RecordFailures names exactly the first
    public async Task CR2_5_GivenRecordMoveThrowsForFirstOrganization_WhenApplied_ThenOthersRecordedAndFailureReported()
    {
        var a = await OrgAsync("fa");
        var b = await OrgAsync("fb");
        await PlantAsync(a, Mid(2098, 1, 5));
        await PlantAsync(b, Mid(2098, 1, 20));
        var called = new List<Guid>();
        Guid? failed = null;

        AuditRepartitionResult? r = null;
        Exception? thrown = null;
        try
        {
            r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: true, default, (o, _) => IntactAsync(o), (o, _, _) =>
            {
                lock (called) called.Add(o);
                if (failed is null)
                {
                    failed = o;
                    throw new InvalidOperationException("qa: the move record could not be written");
                }

                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        Assert.True(thrown is null, $"RunAsync returns normally when one organization's move record fails (threw {thrown?.GetType().Name}: {thrown?.Message})");
        Assert.True(called.Contains(a) && called.Contains(b), $"recordMove is called for both organizations (called: {string.Join(", ", called)}; a {a}, b {b})");
        Assert.True(r!.Applied, $"the move is applied (refusal {r.RefusalCode})");
        Assert.True(r.ChainIntactAfter == true, $"ChainIntactAfter is computed and true ({r.ChainIntactAfter})");

        var prop = typeof(AuditRepartitionResult).GetProperty("RecordFailures");
        Assert.True(prop is not null && typeof(IReadOnlyList<Guid>).IsAssignableFrom(prop.PropertyType),
            "AuditRepartitionResult has a property IReadOnlyList<Guid> RecordFailures (CR2-5)");
        var failures = (IReadOnlyList<Guid>?)prop!.GetValue(r);
        Assert.Equal(new[] { failed!.Value }, failures?.ToArray());
    }

    [Fact] // CR2-5 (control, green today and after where the property exists): recordMove succeeding for every organization reports no failures and calls each once
    public async Task CR2_5_Control_GivenRecordMoveSucceeds_WhenApplied_ThenEachCalledOnce()
    {
        var a = await OrgAsync("ga");
        var b = await OrgAsync("gb");
        await PlantAsync(a, Mid(2099, 2, 5));
        await PlantAsync(b, Mid(2099, 2, 20));
        var called = new List<Guid>();

        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: true, default, (o, _) => IntactAsync(o), (o, _, _) =>
        {
            lock (called) called.Add(o);
            return Task.CompletedTask;
        });

        Assert.True(r.Applied, $"the move is applied (refusal {r.RefusalCode})");
        Assert.Equal(new[] { a, b }.Order().ToArray(), called.Order().ToArray());
        var prop = typeof(AuditRepartitionResult).GetProperty("RecordFailures");
        if (prop is not null) Assert.Empty((IReadOnlyList<Guid>)prop.GetValue(r)!);
    }
}
