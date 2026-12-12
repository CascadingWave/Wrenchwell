using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 docs-pass defect (C-01, M027 header and Identity addendum 2.4): app.saml_assertion_seen rows past expires_at must be
/// purged by the organization job cycle. SamlSignInService.PurgeExpiredAsync had no caller, so they never were.
/// Contract (Developer): <c>Wrenchwell.Hosting.SamlReplayPurgeJobs</c> with the instance method <c>Task&lt;int&gt;
/// RunForOrganizationAsync(Guid orgId, CancellationToken)</c> and the static <c>RunInScopeAsync(IServiceScopeFactory, Guid,
/// CancellationToken)</c>, called from OrganizationJobs.RunCycleAsync (structural test Run2RoundETests). It deletes the
/// organization's rows whose expires_at is before IClock.UtcNow and returns how many it deleted. Rows not yet expired and other
/// organizations' rows stay.
/// Time: the job is resolved from a service provider of the suite whose IClock is pinned one day ahead (the CustodyJobTests /
/// AuditSealingTests pattern). Rows are seeded relative to the database's now(): "expired" rows expire in 1 hour (before the
/// pinned clock), "live" rows in 2 days (after it). Data setup follows SamlAssertionSeenIsolationTests: a disabled saml2 provider and
/// its rows inserted as ww_app in the organization's own context (committed). Synthetic data only.
/// Red until SamlReplayPurgeJobs exists (the reflection lookup fails).
/// </summary>
public sealed class SamlReplayPurgeTests(TestDatabase fx)
{
    private sealed class PinnedClock : IClock
    {
        public DateTimeOffset? Pinned { get; set; }

        public DateTimeOffset UtcNow => Pinned ?? DateTimeOffset.UtcNow;
    }

    private static readonly object Gate = new();
    private static readonly PinnedClock Clock = new();
    private static ServiceProvider? _services;

    private static ServiceProvider Services
    {
        get
        {
            lock (Gate)
            {
                if (_services is not null) return _services;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-saml-purge");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _services = services.BuildServiceProvider();
                return _services;
            }
        }
    }

    private const string InsertProvider = """
        INSERT INTO app.identity_provider (org_id, id, name, protocol, issuer, authorization_endpoint, client_id, client_secret_enc,
                                           saml_idp_certificates, saml_name_id_format, created_by, updated_by)
        VALUES (@o, uuidv7(), 'Purge probe IdP', 'saml2', @issuer, 'https://idp.example.test/sso', 'https://sp.example.test/saml/purge',
                '\x00'::bytea, '-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----',
                'urn:oasis:names:tc:SAML:2.0:nameid-format:persistent', @a, @a)
        RETURNING id
        """;

    private const string InsertSeen = """
        INSERT INTO app.saml_assertion_seen (org_id, id, identity_provider_id, kind, value, expires_at, seen_at, created_by, updated_by)
        VALUES (@o, uuidv7(), @p, @k, @v, now() + make_interval(mins => @m), now(), @a, @a)
        RETURNING id
        """;

    private static string NewValue() => "_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>A disabled saml2 provider in the organization with one row per (kind, minutes until expiry); returns the row ids.</summary>
    private Task<Guid[]> SeedAsync(Guid org, params (string Kind, int Minutes)[] rows) =>
        fx.AsAppAsync(org, async c =>
        {
            var p = await Sql.ScalarAsync<Guid>(c, InsertProvider, ("o", org), ("issuer", "https://idp.example.test/" + NewValue()), ("a", SystemActor.Id));
            var ids = new List<Guid>();
            foreach (var (kind, minutes) in rows)
            {
                ids.Add(await Sql.ScalarAsync<Guid>(c, InsertSeen, ("o", org), ("p", p), ("k", kind), ("v", NewValue()), ("m", minutes), ("a", SystemActor.Id)));
            }

            return ids.ToArray();
        }, commit: true);

    /// <summary>Rows that still exist, counted as the superuser (no RLS), so another organization's rows are seen too.</summary>
    private async Task<long> ExistingAsync(params Guid[] ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.saml_assertion_seen WHERE id = ANY(@ids)", ("ids", ids));
    }

    /// <summary>Runs SamlReplayPurgeJobs.RunForOrganizationAsync for one organization with the clock pinned; returns its count.</summary>
    private static async Task<int> RunPurgeAsync(Guid org, DateTimeOffset at)
    {
        var type = typeof(OrganizationJobs).Assembly.GetType("Wrenchwell.Hosting.SamlReplayPurgeJobs");
        Assert.True(type is not null, "Wrenchwell.Hosting.SamlReplayPurgeJobs does not exist yet");
        var method = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
        Assert.True(method is not null, "SamlReplayPurgeJobs.RunForOrganizationAsync(Guid, CancellationToken) does not exist");
        Assert.Equal(typeof(Task<int>), method!.ReturnType);
        Assert.NotNull(type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]));
        Clock.Pinned = at;
        try
        {
            await using var scope = Services.CreateAsyncScope();
            var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            return await (Task<int>)method.Invoke(job, [org, CancellationToken.None])!;
        }
        finally
        {
            Clock.Pinned = null;
        }
    }

    [Fact] // M027 / addendum 2.4: the job deletes only organization A's expired rows (both kinds), returns the count, keeps A's live rows and B's expired row; a second run deletes 0
    public async Task SamlPurge_GivenExpiredAndLiveRowsInTwoOrgs_WhenJobRunsForA_ThenOnlyAsExpiredRowsDeletedAndCountReturned()
    {
        var a = (await R2.OrgAsync(fx, "r2e-samlpurge-a")).Org.OrgId;
        var b = (await R2.OrgAsync(fx, "r2e-samlpurge-b")).Org.OrgId;
        var aRows = await SeedAsync(a, ("assertion", 60), ("request", 60), ("assertion", 2 * 24 * 60), ("request", 2 * 24 * 60));
        var aExpired = aRows[..2];
        var aLive = aRows[2..];
        var bExpired = await SeedAsync(b, ("assertion", 60));
        Assert.Equal(5L, await ExistingAsync([.. aRows, .. bExpired])); // control: all seeded
        var at = DateTimeOffset.UtcNow.AddDays(1); // after the expired rows, before the live ones

        // these organization keys are used by this class only, so A holds exactly the two expired rows seeded here
        var deleted = await RunPurgeAsync(a, at);

        Assert.Equal(0L, await ExistingAsync(aExpired));
        Assert.Equal(2L, await ExistingAsync(aLive));
        Assert.Equal(1L, await ExistingAsync(bExpired)); // another organization's expired row stays
        Assert.Equal(2, deleted);

        Assert.Equal(0, await RunPurgeAsync(a, at)); // nothing left to purge
        Assert.Equal(2L, await ExistingAsync(aLive));
        Assert.Equal(1L, await ExistingAsync(bExpired));

        // control: the same job for B purges B's row (the probe reaches it from B's own run)
        Assert.Equal(1, await RunPurgeAsync(b, at));
        Assert.Equal(0L, await ExistingAsync(bExpired));
    }

    [Fact] // the boundary: a row whose expires_at is after the job's clock stays; nothing expired -> 0
    public async Task SamlPurge_GivenOnlyLiveRows_WhenJobRuns_ThenZeroAndRowsKept()
    {
        var c = (await R2.OrgAsync(fx, "r2e-samlpurge-c")).Org.OrgId;
        var live = await SeedAsync(c, ("assertion", 3 * 24 * 60));
        Assert.Equal(0, await RunPurgeAsync(c, DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Equal(1L, await ExistingAsync(live));
        Assert.Equal(1, await RunPurgeAsync(c, DateTimeOffset.UtcNow.AddDays(4))); // once the clock passes expires_at it goes
        Assert.Equal(0L, await ExistingAsync(live));
    }
}
