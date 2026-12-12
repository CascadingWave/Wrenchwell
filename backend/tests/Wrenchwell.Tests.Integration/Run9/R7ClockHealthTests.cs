using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-51 (server clock health: the host clock against the database clock, an optional provider seam with a fake, no egress; D23, DE4,
/// SAF-51a to d), red first. Contract: R7Support.cs T1, T6. The database clock cannot be set, so each entry offset is produced by putting the host
/// clock (IClock) at clock_timestamp() plus the offset just before a forced job run; offsets are asserted within the read's round trip. The
/// entries' 14:00, 15:00, 16:00 and 17:00 runs are consecutive forced runs. The no-socket scan is in the structural Run9RoundR7Tests and the
/// existing NoEgressTests stay unchanged. Synthetic data only.
/// </summary>
public sealed class R7ClockHealthTests(TestDatabase fx)
{
    private static (string Outcome, string Basis, long HostMs, long? ProviderMs, long ToleranceMs, string Episode, bool Notified) Row(string line)
    {
        var p = line.Split('|');
        return (p[0], p[1], long.Parse(p[2]), p[3].Length == 0 ? null : long.Parse(p[3]), long.Parse(p[4]), p[5], bool.Parse(p[6]));
    }

    private async Task<long> NoticeAsync(R9Calc.Ctx x, Guid user) => await R3Sig.NoticesAsync(fx, x.Org, DriftNotice, user);

    [Fact] // PEN-51-AC1: tolerance 5 s, host 2 s ahead of the database, no provider: one row, host_offset_ms about 2000, tolerance_ms 5000, outcome ok, basis database; no notice, no audit event
    public async Task PEN51_AC1_GivenWithinTolerance_WhenJobRuns_ThenOkRowNoAlert()
    {
        var x = await R2Pack.OrgAsync(fx, "r7k-ac1");
        await ClockJobAsync(fx, x.Org, 2000);
        var rows = (await ClockRowsAsync(fx, x.Org)).Select(Row).ToList();
        var r = Assert.Single(rows);
        Assert.Equal(("ok", "database", 5000L), (r.Outcome, r.Basis, r.ToleranceMs));
        Assert.InRange(r.HostMs, 1500, 2100);
        Assert.Null(r.ProviderMs);
        Assert.Equal(0L, await NoticeAsync(x, x.AdminAId));
        Assert.Equal((0L, 0L), (await AuditAsync(fx, x.Org, DriftDetected), await AuditAsync(fx, x.Org, Recovered)));
    }

    [Fact] // PEN-51-AC2: host 9 s ahead at the first and second run, 1 s at the third: drift (one clock_drift notice to each administrator, drift_detected), drift with the same episode and nothing new, then ok and recovered
    public async Task PEN51_AC2_GivenDriftThenRecovery_WhenJobRunsThreeTimes_ThenOneAlertPerEpisode()
    {
        var x = await R2Pack.OrgAsync(fx, "r7k-ac2");
        await ClockJobAsync(fx, x.Org, 9000);
        Assert.Equal((1L, 1L), (await NoticeAsync(x, x.AdminAId), await NoticeAsync(x, x.O.Admin2Id)));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, DriftDetected));
        await ClockJobAsync(fx, x.Org, 9000);
        await ClockJobAsync(fx, x.Org, 1000);

        var rows = (await ClockRowsAsync(fx, x.Org)).Select(Row).ToList();
        Assert.Equal(["drift", "drift", "ok"], rows.Select(r => r.Outcome).ToArray());
        Assert.InRange(rows[0].HostMs, 8500, 9100);
        Assert.False(string.IsNullOrEmpty(rows[0].Episode));
        Assert.Equal(rows[0].Episode, rows[1].Episode);
        Assert.Equal((true, false), (rows[0].Notified, rows[1].Notified));
        Assert.Equal((1L, 1L), (await NoticeAsync(x, x.AdminAId), await NoticeAsync(x, x.O.Admin2Id)));
        Assert.Equal((1L, 1L), (await AuditAsync(fx, x.Org, DriftDetected), await AuditAsync(fx, x.Org, Recovered)));
        Assert.True(P(await ClockViewAsync(x.AdminA), "open_episode") is null, "no open episode after the recovery");
    }

    [Fact] // PEN-51-AC2 (audit in the same transaction): with platform.clock_check.drift_detected refused, the drift check stores no row and sends no notice
    public async Task PEN51_AC2_GivenDriftAuditRefused_WhenJobRuns_ThenNoRowNoNotice()
    {
        var x = await R2Pack.OrgAsync(fx, "r7k-ac2tx");
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, DriftDetected, async () =>
        {
            try
            {
                await ClockJobAsync(fx, x.Org, 9000);
            }
            catch (Exception)
            {
                // a job that surfaces the refused audit write is acceptable; the assertion is on the stored rows
            }

            return true;
        });
        Assert.Equal(0L, await RowsAsync(fx, x.Org, "clock_check", "outcome = 'drift'"));
        Assert.Equal(0L, await NoticeAsync(x, x.AdminAId));
    }

    [Fact] // PEN-51-AC3: the fake provider at +12000 ms with host and database agreeing gives drift on basis database_and_provider with provider_offset_ms 12000; the fake throwing gives provider_unavailable, no new alert, and the latest result says so
    public async Task PEN51_AC3_GivenFakeProvider_WhenAheadThenFailing_ThenDriftThenUnavailableNoAlert()
    {
        var x = await R2Pack.OrgAsync(fx, "r7k-ac3");
        // Run 9 R6-FIX (disclosed amendment, register K745): R7-2 gates the fake provider behind Clock:Fake:Enabled (G3); the Worker overlay sets it
        // here (and in R7Support.Config), the API host reads it from the Test configuration
        R7.Config["Clock:Fake:Enabled"] = "true";
        await R9Calc.OkAsync(await PutClockSettingsAsync(x.AdminA, 5, 60, "fake"), "provider fake");
        try
        {
            SetFake(12000);
            await ClockJobAsync(fx, x.Org, 0);
            SetFake(0, fail: true);
            await ClockJobAsync(fx, x.Org, 0);
        }
        finally
        {
            SetFake(0);
        }

        var rows = (await ClockRowsAsync(fx, x.Org)).Select(Row).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("drift", "database_and_provider", 12000L), (rows[0].Outcome, rows[0].Basis, rows[0].ProviderMs ?? -1));
        Assert.Equal("provider_unavailable", rows[1].Outcome);
        Assert.Equal(1L, await NoticeAsync(x, x.AdminAId)); // the drift alert only
        Assert.Equal(1L, await AuditAsync(fx, x.Org, DriftDetected));
        Assert.Equal("provider_unavailable", S(P(await ClockViewAsync(x.AdminA), "latest"), "outcome"));
    }

    [Fact] // PEN-51-AC4 (negative): tolerance 0, interval 5 and provider pool.ntp.example answer 422 clock_tolerance_invalid, clock_interval_invalid, clock_provider_unknown; nothing changes; a configuration.view user gets 403 on the PUT
    public async Task PEN51_AC4_GivenInvalidSettings_WhenPut_Then422NothingChanged()
    {
        var x = await R2Pack.OrgAsync(fx, "r7k-ac4");
        await R9Calc.RefusedAsync(await PutClockSettingsAsync(x.AdminA, 0, 60, "none"), 422, ToleranceInvalid, null, "tolerance 0");
        await R9Calc.RefusedAsync(await PutClockSettingsAsync(x.AdminA, 5, 5, "none"), 422, IntervalInvalid, null, "interval 5");
        await R9Calc.RefusedAsync(await PutClockSettingsAsync(x.AdminA, 5, 60, "pool.ntp.example"), 422, ProviderUnknown, null, "an unknown provider");
        var settings = P(await ClockViewAsync(x.AdminA), "settings");
        Assert.Equal((5L, 60L, "none"), (N(settings, "tolerance_seconds"), N(settings, "check_interval_minutes"), S(settings, "provider")));
        var viewer = await R4P.PersonAsync(fx, x, "Vera", [x.South], "configuration.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await PutClockSettingsAsync(viewer.Client, 10, 60, "none")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync(ClockHealth)).StatusCode); // control: the view right reads
        await R9Calc.OkAsync(await PutClockSettingsAsync(x.AdminA, 10, 15, "none"), "valid settings (boundaries 10 s, 15 min)");
        Assert.Equal(10L, N(P(await ClockViewAsync(x.AdminA), "settings"), "tolerance_seconds"));
    }

    [Fact] // PEN-51-AC5: A has an open drift episode, B none: B's GET /platform/clock-health shows only B's checks and no episode; A's check id answers the unknown-id 404; A's administrators see A's episode (negative control)
    public async Task PEN51_AC5_GivenTwoOrganizations_WhenReading_ThenOwnChecksOnly()
    {
        var a = await R2Pack.OrgAsync(fx, "r7k-ac5a");
        var b = await R2Pack.OrgAsync(fx, "r7k-ac5b");
        await ClockJobAsync(fx, a.Org, 9000);
        await ClockJobAsync(fx, b.Org, 0);
        var aCheck = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.clock_check LIMIT 1"));
        var bView = await ClockViewAsync(b.AdminA);
        Assert.DoesNotContain(aCheck.ToString(), bView.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(Arr(bView, "checks"));
        Assert.True(P(bView, "open_episode") is null, "B has no open episode: " + bView.ToJsonString());
        await SameAsUnknownAsync(b.AdminA, $"{ClockHealth}/checks/{aCheck}", $"{ClockHealth}/checks/{Guid.CreateVersion7()}", "clock check");
        var aView = await ClockViewAsync(a.AdminA);
        Assert.True(P(aView, "open_episode") is not null, "A sees its open episode: " + aView.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{ClockHealth}/checks/{aCheck}")).StatusCode);
    }

    [Fact] // PEN-51-AC6 (DE4): with a drift episode open (host ahead; 120 s here, see the set-up note) a record signed now carries signed_at from the database clock (between two database reads), not the host clock; the check altered no stored time
    public async Task PEN51_AC6_GivenOpenEpisode_WhenRecordSigned_ThenTimeOfRecordIsDatabaseClock()
    {
        // the database clock cannot move: the organization is set up one minute ahead of it (the SQL-created grants are dated by now(), the
        // API-created role by the host clock), and the episode is opened with the host 120 s ahead (still drift beyond the 5 s limit; the
        // entry's 9 s would put the host clock before the role's start), so every grant is in force when the record is signed
        var x = await R2Pack.OrgAsync(fx, "r7k-ac6", at: (await DbNowAsync(fx)).AddMinutes(1));
        var clerk = await R2Pack.ClerkAsync(fx, x, "Cleo", [x.South]);
        var record = R9Calc.Id(await R2Pack.CorrectiveActionAsync(clerk.Client, x, "CA-R7-DE4"));
        await ClockJobAsync(fx, x.Org, 120_000); // the episode opens; Now stays at the database clock + 120 s
        Assert.Equal(1L, await RowsAsync(fx, x.Org, "clock_check", "outcome = 'drift'"));
        var before = await DbNowAsync(fx);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, $"{R2Pack.PackRecords}/{record}/sign", R2Pack.SignBody("reviewed", fx.Password, null)), "sign during the episode");
        var after = await DbNowAsync(fx);
        var signedAt = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at AT TIME ZONE 'UTC' FROM app.record_signature WHERE pack_record_id = @r", ("r", record)));
        var at = new DateTimeOffset(DateTime.SpecifyKind(signedAt, DateTimeKind.Utc));
        Assert.InRange(at, before.AddMilliseconds(-5), after.AddMilliseconds(5));
        Assert.True(after - before < TimeSpan.FromSeconds(100), "the sign request took under the 120 s offset, so the host clock would fall outside the window");
    }
}
