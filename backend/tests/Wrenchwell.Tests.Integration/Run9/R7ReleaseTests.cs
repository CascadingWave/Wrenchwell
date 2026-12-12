using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-50 (release evidence: a tenant-visible release record and a stored install self-check; D23, SAF-50a to d), red first. Contract:
/// R7Support.cs T5 (the release-record source is the Release:RecordFile seam of the R7 Worker services; the ops upgrade log is a
/// platform.upgrade_record row written as ww_owner). AC6's migration-list check is in the structural Run9RoundR7Tests. key_ring_protected depends
/// on the environment (warn when the key ring is not encrypted); the other checks are asserted exactly. Synthetic data only.
/// </summary>
public sealed class R7ReleaseTests(TestDatabase fx)
{
    private static JsonObject Release(JsonObject[] releases, string version) =>
        releases.SingleOrDefault(r => S(r, "version") == version) ?? throw new InvalidOperationException($"release {version} in {string.Join(", ", releases.Select(r => S(r, "version")))}");

    private Task<long> ReleaseRowsAsync(Guid org, string version) => RowsAsync(fx, org, "release_record", "version = @v", ("v", version));

    private Task<long> UpgradeChecksAsync(Guid org) => fx.CountAsync(org, """
        SELECT count(*) FROM app.install_check_result c JOIN app.release_record r ON r.org_id = c.org_id AND r.id = c.release_record_id WHERE r.version = '1.1.0' AND c.trigger = 'upgrade'
        """);

    private static async Task<R9Calc.Ctx> InstalledAsync(TestDatabase fx, string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        await ClockJobAsync(fx, x.Org, 0);
        await WriteReleaseAsync("1.0.0", "2027-01-04", 1, RealMigrationIds(3), "QA " + key);
        Now = Utc(2027, 1, 5, 6);
        await ReleaseJobAsync(x.Org);
        return x;
    }

    [Fact] // PEN-50-AC1: after the 1.0.0 to 1.1.0 upgrade of 2027-01-18 (succeeded) and a Worker cycle, a signed-in user's GET /about/releases lists 1.1.0 released 2027-01-18 with the 3 change items, the 5 migration ids, previous 1.0.0, outcome succeeded and the last check; 1.0.0 is still listed
    public async Task PEN50_AC1_GivenUpgrade_WhenWorkerRuns_ThenReleaseRecordListed()
    {
        var marker = "R7AC1-" + Hex(6);
        var x = await UpgradedOrgAsync(fx, "r7r-ac1", marker);
        var releases = await ReleasesAsync(x.SouthTech);
        Assert.Equal("1.1.0", S(releases[0], "version")); // newest first
        var r = Release(releases, "1.1.0");
        Assert.Equal("2027-01-18", S(r, "released_on"));
        Assert.Equal(3, Arr(r, "change_list").Length);
        Assert.All(Arr(r, "change_list"), c => Assert.StartsWith(marker, S(c, "summary"), StringComparison.Ordinal));
        Assert.Equal(RealMigrationIds(5), (P(r, "migration_list") as JsonArray)!.Select(n => (string)n!).ToArray());
        Assert.Equal("1.0.0", S(r, "previous_version"));
        Assert.Equal("succeeded", S(r, "upgrade_outcome"));
        var last = P(r, "last_check");
        Assert.True(last is JsonObject && S(last, "outcome") is not null && P(last, "run_at") is not null, "the last check outcome and time: " + r.ToJsonString());
        Assert.Null(P(last, "checks")); // an ordinary user sees only outcome and time
        Assert.Null(S(Release(releases, "1.0.0"), "upgrade_outcome"));
        Assert.Equal(1L, await ReleaseRowsAsync(x.Org, "1.0.0"));
    }

    [Fact] // PEN-50-AC2: the self-check of the upgrade is stored (trigger upgrade) with audit_chain, migrations_applied, rls_forced, key_ring_protected, clock_health and pack_content_signature (not_available); the roll-up follows the rule; configuration.view sees the details, an ordinary user gets 403
    public async Task PEN50_AC2_GivenUpgrade_WhenSelfCheckRuns_ThenStoredWithNamedChecks()
    {
        var x = await UpgradedOrgAsync(fx, "r7r-ac2", "R7AC2");
        var results = await ChecksAsync(x.AdminA);
        var release = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.release_record WHERE version = '1.1.0'"));
        var check = results.Single(r => S(r, "release_record_id") == release.ToString() && S(r, "trigger") == "upgrade");
        foreach (var code in new[] { "audit_chain", "migrations_applied", "rls_forced", "clock_health" })
            Assert.True(S(Check(check, code), "outcome") == "pass", $"{code} pass: {Check(check, code)?.ToJsonString()}");
        Assert.Equal("not_available", S(Check(check, "pack_content_signature"), "outcome"));
        var keyRing = S(Check(check, "key_ring_protected"), "outcome");
        Assert.True(keyRing is "pass" or "warn", "key_ring_protected is pass or warn (environment): " + keyRing);
        Assert.Equal(keyRing == "warn" ? "warn" : "pass", S(check, "outcome")); // warn and not_available never fail
        Assert.Equal(1L, await UpgradeChecksAsync(x.Org));

        var viewer = await R4P.PersonAsync(fx, x, "Uma", [x.South], "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(InstallChecks)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync(Releases)).StatusCode);
    }

    [Fact] // PEN-50-AC3 (negative): one audit row's hash altered by the owner: the self-check stores fail with audit_chain naming the first broken sequence and writes platform.install_check.completed with outcome fail (the row is restored afterwards)
    public async Task PEN50_AC3_GivenAlteredAuditRow_WhenSelfCheckRuns_ThenFailNamingSequence()
    {
        var x = await InstalledAsync(fx, "r7r-ac3f");
        var seq = await fx.CountAsync(x.Org, "SELECT min(seq) + 1 FROM audit.audit_event");
        byte[] original;
        await using (var super = await fx.OpenAsync(DbRole.Super))
            original = await Sql.ScalarAsync<byte[]>(super, "SELECT row_hash FROM audit.audit_event WHERE org_id = @o AND seq = @s", ("o", x.Org), ("s", seq));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE audit.audit_event SET row_hash = sha256(row_hash || '\\x01'::bytea) WHERE org_id = @o AND seq = @s", ("o", x.Org), ("s", seq)));
        JsonObject result;
        try
        {
            result = await R9Calc.OkAsync(await x.AdminA.PostAsync(InstallCheckRun, new { }), "manual self-check");
        }
        finally
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE audit.audit_event SET row_hash = @h WHERE org_id = @o AND seq = @s", ("h", original), ("o", x.Org), ("s", seq));
        }

        Assert.Equal("fail", S(result, "outcome"));
        Assert.Equal("manual", S(result, "trigger"));
        var chain = Check(result, "audit_chain");
        Assert.Equal("fail", S(chain, "outcome"));
        Assert.Matches($@"\b{seq}\b", S(chain, "detail") ?? string.Empty);
        Assert.Contains("fail", await AuditTextAsync(fx, x.Org, CheckCompleted), StringComparison.Ordinal);
    }

    [Fact] // PEN-50-AC3 (negative): platform.migration_ids() unavailable: the self-check stores error (never pass), writes platform.install_check.failed, and the release's last check reads error (the function is renamed back afterwards)
    public async Task PEN50_AC3_GivenMigrationFunctionGone_WhenSelfCheckRuns_ThenErrorNeverPass()
    {
        var x = await InstalledAsync(fx, "r7r-ac3e");
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
            Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'platform' AND p.proname = 'migration_ids'"));
        await fx.SuperExecAsync("ALTER FUNCTION platform.migration_ids() RENAME TO migration_ids_qa_r7");
        HttpResponseMessage res;
        try
        {
            res = await x.AdminA.PostAsync(InstallCheckRun, new { });
        }
        finally
        {
            await fx.SuperExecAsync("ALTER FUNCTION platform.migration_ids_qa_r7() RENAME TO migration_ids");
        }

        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"pass\"", Regex.Match(text, "\"outcome\"\\s*:\\s*\"\\w+\"").Value, StringComparison.Ordinal);
        Assert.Equal(1L, await RowsAsync(fx, x.Org, "install_check_result", "outcome = 'error' AND trigger = 'manual'"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CheckFailed));
        Assert.Equal("error", S(P(Release(await ReleasesAsync(x.AdminA), "1.0.0"), "last_check"), "outcome"));
    }

    [Fact] // PEN-50-AC4: B's administrator sees only B's releases and checks; A's check id answers the unknown-id 404; a B user without configuration.view gets 403; negative control: A's administrator reads the same id (200)
    public async Task PEN50_AC4_GivenTwoOrganizations_WhenReading_ThenOwnRowsOnly()
    {
        var a = await UpgradedOrgAsync(fx, "r7r-ac4a", "R7AC4-A");
        var b = await UpgradedOrgAsync(fx, "r7r-ac4b", "R7AC4-B");
        var aCheck = R9Calc.Id((await ChecksAsync(a.AdminA))[0]);
        var bChecks = await ChecksAsync(b.AdminA);
        Assert.DoesNotContain(bChecks, r => R9Calc.Id(r) == aCheck);
        var bReleases = (await ReleasesAsync(b.AdminA)).Select(r => r.ToJsonString()).ToArray();
        Assert.DoesNotContain(bReleases, t => t.Contains("R7AC4-A", StringComparison.Ordinal));
        Assert.Contains(bReleases, t => t.Contains("R7AC4-B", StringComparison.Ordinal));
        await SameAsUnknownAsync(b.AdminA, $"{InstallChecks}/{aCheck}", $"{InstallChecks}/{Guid.CreateVersion7()}", "install check");
        var viewer = await R4P.PersonAsync(fx, b, "Vic", [b.South], "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(InstallChecks)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{InstallChecks}/{aCheck}")).StatusCode); // negative control
    }

    [Fact] // PEN-50-AC5: two Worker processes run the cycle for the same version change at once and then again: one release_record (org, 1.1.0), one upgrade check, platform.release_record.recorded once for it; with that audit write refused no record is written (same transaction)
    public async Task PEN50_AC5_GivenTwoWorkers_WhenCycleRunsTwice_ThenOneRecordOneCheckOneEvent()
    {
        var x = await UpgradedOrgAsync(fx, "r7r-ac5", "R7AC5", workers: 2);
        await ReleaseJobAsync(x.Org, 2);
        Assert.Equal(1L, await ReleaseRowsAsync(x.Org, "1.1.0"));
        Assert.Equal(1L, await UpgradeChecksAsync(x.Org));
        var id = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.release_record WHERE version = '1.1.0'"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ReleaseRecorded, id));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, ReleaseRecorded)); // 1.0.0 and 1.1.0

        await WriteReleaseAsync("1.2.0", "2027-02-01", 1, RealMigrationIds(5), "R7AC5");
        Now = Utc(2027, 2, 1, 6);
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, ReleaseRecorded, async () =>
        {
            try
            {
                await ReleaseJobAsync(x.Org);
            }
            catch (Exception)
            {
                // a job that surfaces the refused audit write is acceptable; the assertion is on the stored rows
            }

            return true;
        });
        Assert.Equal(0L, await ReleaseRowsAsync(x.Org, "1.2.0"));
    }

    [Fact] // PEN-50-AC6 (PLT-05 AC1 stays true): neither GET /about nor GET /about/releases carries a licence key, expiry or activation field
    public async Task PEN50_AC6_GivenAboutAndReleases_WhenRead_ThenNoLicenceFields()
    {
        var x = await UpgradedOrgAsync(fx, "r7r-ac6", "R7AC6");
        var about = await TextAsync(await x.AdminA.GetAsync(ApiV1 + "/about"));
        var releases = await TextAsync(await x.AdminA.GetAsync(Releases));
        Assert.Contains("1.1.0", releases, StringComparison.Ordinal); // control: the list is read
        foreach (var body in new[] { about, releases })
            Assert.DoesNotMatch(@"(?i)""[a-z_]*(licen[cs]e_?key|expir|activation)[a-z_]*""\s*:", body);
    }

    [Fact] // PEN-50 design: POST /about/install-check needs configuration.administer (403 otherwise) and runs at most once a minute per organization (429)
    public async Task PEN50_GivenManualRun_WhenRepeatedOrUnauthorized_Then429Or403()
    {
        var x = await InstalledAsync(fx, "r7r-man");
        var viewer = await R4P.PersonAsync(fx, x, "Wes", [x.South], "configuration.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync(InstallCheckRun, new { })).StatusCode);
        await R9Calc.OkAsync(await x.AdminA.PostAsync(InstallCheckRun, new { }), "first manual run");
        Assert.Equal(429, (int)(await x.AdminA.PostAsync(InstallCheckRun, new { })).StatusCode);
        Assert.Equal(1L, await RowsAsync(fx, x.Org, "install_check_result", "trigger = 'manual'"));
    }
}
