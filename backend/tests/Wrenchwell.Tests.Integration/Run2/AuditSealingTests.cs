using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round D, L-DD1 (Orchestrator ruling): audit sealing never seals a business day that is not closed.
/// Defect: AuditChainService.VerifyAsync sealed "today" when an organization had no seal; SealAsync later tried to seal the rest of
/// that day under the same date and uq_audit_chain_seal_day refused it (23505 -> 409 on POST /api/v1/audit/verify; the daily seal
/// job failed every day after).
/// Contract: VerifyAsync first seals the closed days through SealAsync, then anchors on the latest seal; with no closed day yet it
/// recomputes the chain and answers WITHOUT writing a verification row (Id empty). SealAsync never touches an existing seal and
/// skips any day that already has a seal.
/// Time: every service and the API host of this class read <see cref="IClock"/> from one <see cref="TravelClock"/>; the business
/// date of the organization (America/Chicago) must follow that clock (the "today" of SealAsync and VerifyAsync is the clock's
/// date in the organization's zone). Days in the past are used so that "today" is always the real today: the clock is moved back
/// to noon of an earlier Chicago date to write that day's events and is then released to real time.
/// </summary>
public sealed class AuditSealingTests(TestDatabase fx)
{
    /// <summary>IClock that is either pinned to an instant or follows real time.</summary>
    private sealed class TravelClock : IClock
    {
        public DateTimeOffset? Pinned { get; set; }

        public DateTimeOffset UtcNow => Pinned ?? DateTimeOffset.UtcNow;
    }

    private static readonly object Gate = new();
    private static readonly TravelClock Clock = new();
    private static ServiceProvider? _services;
    private static WebApplicationFactory<Program>? _host;

    /// <summary>The organization's zone; the IANA id is not resolvable in every test process (no ICU), so the Windows id is the fallback.</summary>
    private static readonly TimeZoneInfo Chicago = FindChicago();

    private static TimeZoneInfo FindChicago()
    {
        foreach (var id in new[] { "America/Chicago", "Central Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new InvalidOperationException("No time zone for America/Chicago on this machine.");
    }

    /// <summary>The services of the suite with IClock replaced (one provider for the class).</summary>
    private static ServiceProvider Services
    {
        get
        {
            lock (Gate)
            {
                if (_services is not null) return _services;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-ldd1");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _services = services.BuildServiceProvider();
                return _services;
            }
        }
    }

    /// <summary>The API host with the same clock.</summary>
    private WebApplicationFactory<Program> Host
    {
        get
        {
            lock (Gate)
            {
                _ = fx.Api;
                return _host ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(Clock)));
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ dates and setup

    private static DateOnly ChicagoToday => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Chicago).DateTime);

    /// <summary>The instant of a local Chicago time on a business date.</summary>
    private static DateTimeOffset At(DateOnly day, int hour, int minute = 0)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Chicago.GetUtcOffset(local)).ToUniversalTime();
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static Task<T> RunAsync<T>(Guid org, Func<IServiceProvider, Task<T>> work) => Services.GetRequiredService<IUnitOfWork>().RunAsync(org, work);

    /// <summary>A new organization (baseline and an administrator) whose events are all written at the current clock.</summary>
    private async Task<(Guid Org, string Code, string AdminEmail)> NewOrgAsync(string key)
    {
        var code = $"qa-ldd1-{key}-{Guid.NewGuid():N}"[..24].TrimEnd('-');
        await using (var scope = Services.CreateAsyncScope())
        {
            var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var id = Ids.New();
            platform.Add(new Organization
            {
                Id = id, Code = code, Name = $"QA LDD1 {key}", Status = "active", DeploymentMode = "installed", DefaultTimeZone = "America/Chicago",
                CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            });
            await platform.SaveChangesAsync();
            await RunAsync(id, async sp =>
            {
                await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync($"QA LDD1 {key}");
                return true;
            });
            var email = $"admin@{code}.test";
            await CreateAdminAsync(id, "Ada Admin", email);
            return (id, code, email);
        }
    }

    /// <summary>An active administrator with the suite password (written at the current clock, so its audit rows land on that day).</summary>
    private Task<Guid> CreateAdminAsync(Guid org, string name, string email) =>
        RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var roleId = await sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(BaselineRoles.Administrator);
            var invited = await sp.GetRequiredService<UserService>().InviteAsync(new InviteUserRequest(name, email, null, roleId, true, null, "Test fixture", null));
            var user = await db.Set<AppUser>().SingleAsync(x => x.Id == invited.UserId);
            user.Status = "active";
            var inv = await db.Set<Invitation>().SingleAsync(x => x.Id == invited.InvitationId);
            inv.Status = "accepted";
            db.Add(new Credential
            {
                OrgId = org, Id = Ids.New(), UserId = user.Id, PasswordSetAt = Clock.UtcNow,
                PasswordVerifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(user, fx.Password),
            });
            await db.SaveChangesAsync();
            return user.Id;
        });

    /// <summary>First sign-in with enrolment on the clocked host; the TOTP code is computed at the clock's time.</summary>
    private async Task<ApiClient> SignInAsync(string org, string email)
    {
        var client = new ApiClient(Host);
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password = fx.Password });
        var body = await R2.OkJsonAsync(res);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var code = Totp.Code(secret, Totp.StepAt(Clock.UtcNow));
        var confirm = await R2.OkJsonAsync(await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code }));
        Assert.True((bool)confirm["signedIn"]!);
        return client;
    }

    private async Task<T> SuperScalarAsync<T>(string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<T>(conn, sql, p);
    }

    private async Task<List<string>> SuperRowsAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.RowsAsync(conn, sql, p);
    }

    private Task<long> SealCountAsync(Guid org, DateOnly? day = null) => day is { } d
        ? SuperScalarAsync<long>("SELECT count(*) FROM audit.audit_chain_seal WHERE org_id = @o AND seal_date = @d::date", ("o", org), ("d", Iso(d)))
        : SuperScalarAsync<long>("SELECT count(*) FROM audit.audit_chain_seal WHERE org_id = @o", ("o", org));

    private Task<long> VerificationCountAsync(Guid org) =>
        SuperScalarAsync<long>("SELECT count(*) FROM audit.audit_chain_verification WHERE org_id = @o", ("o", org));

    private Task<long> MaxSeqAsync(Guid org) => SuperScalarAsync<long>("SELECT coalesce(max(seq), 0) FROM audit.audit_event WHERE org_id = @o", ("o", org));

    private static async Task<(HttpStatusCode Status, JsonObject Body, string Text)> VerifyAsync(ApiClient admin)
    {
        var res = await admin.PostAsync("/api/v1/audit/verify", null);
        var text = await res.Content.ReadAsStringAsync();
        var body = string.IsNullOrWhiteSpace(text) ? new JsonObject() : (JsonNode.Parse(text) as JsonObject) ?? new JsonObject();
        return (res.StatusCode, body, text);
    }

    private static Task<int> SealServiceAsync(Guid org) => RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().SealAsync());

    // ------------------------------------------------------------------------------------------------ AC1

    /// <summary>
    /// LDD1 AC1: a new organization whose events are all on business day D. On D: POST /audit/verify answers 200 intact and no seal
    /// row exists afterwards (nothing is sealed for an open day; no verification row is written either, the answer's id is empty);
    /// the daily seal on D succeeds and writes 0 seals. On D+1: SealAsync succeeds and seals D exactly once (first_seq 1, last_seq =
    /// the last event of D); POST /audit/verify answers 200 intact and records a verification row against that seal.
    /// </summary>
    [Fact]
    public async Task LDD1_AC1_GivenNewOrgWithEventsOnlyToday_WhenVerifiedThenSealedNextDay_ThenNoOpenDaySealAndYesterdaySealedOnce()
    {
        var d = ChicagoToday.AddDays(-1); // "today" for the first half of the test; D+1 is the real today
        try
        {
            Clock.Pinned = At(d, 10);
            var (org, code, email) = await NewOrgAsync("ac1");
            var admin = await SignInAsync(code, email);

            Clock.Pinned = At(d, 10, 1); // still inside the session's idle window
            var (status, body, text) = await VerifyAsync(admin);
            Assert.True(status == HttpStatusCode.OK, $"verify on the open day D answers 200, got {(int)status}: {text}");
            Assert.Equal("intact", (string?)body["result"]);
            Assert.Equal(0L, await SealCountAsync(org, d));
            Assert.Equal(0L, await SealCountAsync(org)); // nothing at all is sealed while no day is closed
            Assert.Equal(Guid.Empty.ToString(), (string?)body["id"]); // no verification row without a closed day
            Assert.Equal(0L, await VerificationCountAsync(org));

            Clock.Pinned = At(d, 23, 30); // the daily seal the same day
            Assert.Equal(0, await SealServiceAsync(org));
            Assert.Equal(0L, await SealCountAsync(org));
            var lastOfD = await MaxSeqAsync(org);

            Clock.Pinned = null; // D+1 (real today)
            Assert.Equal(1, await SealServiceAsync(org));
            var seal = Assert.Single(await SuperRowsAsync(
                "SELECT id, seal_date::text, first_seq, last_seq FROM audit.audit_chain_seal WHERE org_id = @o", ("o", org)));
            var parts = seal.Split('|');
            Assert.Equal(Iso(d), parts[1]);
            Assert.Equal("1", parts[2]);
            Assert.Equal(lastOfD.ToString(System.Globalization.CultureInfo.InvariantCulture), parts[3]);
            Assert.Equal(0, await SealServiceAsync(org)); // run again the same day: nothing more

            var admin2 = await SignInAsync(code, await NewAdminAsync(org, code, "a2"));
            (status, body, text) = await VerifyAsync(admin2);
            Assert.True(status == HttpStatusCode.OK, $"verify on D+1 answers 200, got {(int)status}: {text}");
            Assert.Equal("intact", (string?)body["result"]);
            var vid = (string?)body["id"];
            Assert.False(string.IsNullOrEmpty(vid) || vid == Guid.Empty.ToString(), "verification against a seal records a row");
            Assert.Equal(parts[0], await SuperScalarAsync<string>("SELECT seal_id::text FROM audit.audit_chain_verification WHERE org_id = @o AND id = @v::uuid", ("o", org), ("v", vid)));
            Assert.Equal(1L, await SealCountAsync(org)); // verify did not add a seal for the open day D+1
        }
        finally
        {
            Clock.Pinned = null;
        }
    }

    private async Task<string> NewAdminAsync(Guid org, string code, string tag)
    {
        var email = $"admin.{tag}@{code}.test";
        await CreateAdminAsync(org, $"Ada Admin {tag}", email);
        return email;
    }

    // ------------------------------------------------------------------------------------------------ AC2

    /// <summary>
    /// LDD1 AC2 (the stuck installation): business day D already has a seal written while D was open (the legacy row of the old
    /// VerifyAsync, reproduced by SQL as the superuser: seal_date D, first_seq 1, last_seq and head_hash of the chain head at that
    /// moment), more events follow later on D, and day D+1 has events too. On D+2 (real today): SealAsync succeeds (no 23505),
    /// writes no second row for D, leaves the legacy row byte-for-byte unchanged (every column compared), and seals D+1; the nightly
    /// organization job succeeds; POST /api/v1/audit/verify answers 200 intact.
    /// </summary>
    [Fact]
    public async Task LDD1_AC2_GivenSealWrittenWhileDayWasOpen_WhenSealingLaterDays_ThenNo23505LegacyRowUnchangedAndLaterDaysSealed()
    {
        var d = ChicagoToday.AddDays(-2);
        var d1 = ChicagoToday.AddDays(-1);
        try
        {
            Clock.Pinned = At(d, 9);
            var (org, code, _) = await NewOrgAsync("ac2");

            // the legacy row: what the old VerifyAsync wrote on the open day D
            Clock.Pinned = At(d, 10);
            var legacyId = Ids.New();
            Assert.Equal(1, await fx.SuperExecAsync(
                "INSERT INTO audit.audit_chain_seal (org_id, id, seal_date, first_seq, last_seq, head_hash, sealed_at, created_by, updated_by) " +
                "SELECT h.org_id, @id, @d::date, 1, h.last_seq, h.last_hash, @at, @sys, @sys FROM audit.audit_chain_head h WHERE h.org_id = @o",
                ("id", legacyId), ("d", Iso(d)), ("at", Clock.UtcNow), ("sys", SystemActor.Id), ("o", org)));
            const string snapshotSql = "SELECT row_to_json(s)::text FROM audit.audit_chain_seal s WHERE s.org_id = @o AND s.id = @id";
            var legacyBefore = await SuperScalarAsync<string>(snapshotSql, ("o", org), ("id", legacyId));
            var legacyLast = await SuperScalarAsync<long>("SELECT last_seq FROM audit.audit_chain_seal WHERE org_id = @o AND id = @id", ("o", org), ("id", legacyId));

            // more events later on D, then events on D+1
            Clock.Pinned = At(d, 15);
            await NewAdminAsync(org, code, "late-d");
            Assert.True(await MaxSeqAsync(org) > legacyLast, "events were written on D after the legacy seal");
            Clock.Pinned = At(d1, 12);
            await NewAdminAsync(org, code, "d1");
            var lastOfD1 = await MaxSeqAsync(org);

            Clock.Pinned = null; // D+2 (real today)
            var written = await SealServiceAsync(org); // the old code throws DbUpdateException (23505 uq_audit_chain_seal_day) here
            Assert.True(written >= 1, $"D+1 is sealed (seals written: {written})");
            Assert.Equal(1L, await SealCountAsync(org, d));
            Assert.Equal(legacyBefore, await SuperScalarAsync<string>(snapshotSql, ("o", org), ("id", legacyId)));
            Assert.Equal(1L, await SealCountAsync(org, d1));
            Assert.Equal(lastOfD1, await SuperScalarAsync<long>("SELECT last_seq FROM audit.audit_chain_seal WHERE org_id = @o AND seal_date = @d::date", ("o", org), ("d", Iso(d1))));
            Assert.Equal(0L, await SealCountAsync(org, ChicagoToday)); // nothing sealed for the open day

            // the daily job that failed every day after the early seal now succeeds
            var jobs = Services.GetRequiredService<OrganizationJobs>();
            var job = await jobs.RunNightlyIfDueAsync(org, force: true, CancellationToken.None);
            Assert.NotNull(job);
            var jobRow = await SuperScalarAsync<string>("SELECT status || ':' || coalesce(failure_detail, '') FROM app.background_job_record WHERE org_id = @o AND id = @id", ("o", org), ("id", job!.Value));
            Assert.True(jobRow.StartsWith("succeeded:", StringComparison.Ordinal), $"nightly job: {jobRow}");

            var admin = await SignInAsync(code, await NewAdminAsync(org, code, "today"));
            var (status, body, text) = await VerifyAsync(admin);
            Assert.True(status == HttpStatusCode.OK, $"POST /audit/verify answers 200 on the stuck installation, got {(int)status}: {text}");
            Assert.Equal("intact", (string?)body["result"]);
            Assert.Equal(legacyBefore, await SuperScalarAsync<string>(snapshotSql, ("o", org), ("id", legacyId)));
            Assert.Equal(0L, await SealCountAsync(org, ChicagoToday));
        }
        finally
        {
            Clock.Pinned = null;
        }
    }

    // ------------------------------------------------------------------------------------------------ AC3

    /// <summary>LDD1 AC3: verify twice the same open day (a new organization, events only today): both 200 intact, no 409, no seal for today.</summary>
    [Fact]
    public async Task LDD1_AC3_GivenOpenDay_WhenVerifiedTwice_ThenBoth200AndNoSealForToday()
    {
        Clock.Pinned = null;
        var (org, code, email) = await NewOrgAsync("ac3");
        var admin = await SignInAsync(code, email);
        for (var i = 1; i <= 2; i++)
        {
            var (status, body, text) = await VerifyAsync(admin);
            Assert.True(status == HttpStatusCode.OK, $"verify #{i} answers 200 (never 409), got {(int)status}: {text}");
            Assert.Equal("intact", (string?)body["result"]);
        }

        Assert.Equal(0L, await SealCountAsync(org, ChicagoToday));
        Assert.Equal(0L, await SealCountAsync(org));
    }

    // ------------------------------------------------------------------------------------------------ Gate 4 (Compliance/Security findings)

    /// <summary>Seal rows of the organization ordered by first_seq as "seal_date|first_seq|last_seq".</summary>
    private Task<List<string>> SealRangesAsync(Guid org) =>
        SuperRowsAsync("SELECT seal_date::text, first_seq, last_seq FROM audit.audit_chain_seal WHERE org_id = @o ORDER BY first_seq", ("o", org));

    /// <summary>
    /// CSE-R2-04: the LDD1_AC2 situation (a seal for D written while D was open, events later on D and on E = D+1) sealed on D+2:
    /// the seal ranges are contiguous (the first starts at 1, each first_seq = previous last_seq + 1) and cover every event up to the
    /// last one of E; the legacy D row is unchanged. Today SealAsync skips the late events of D (they are in no seal at all).
    /// </summary>
    [Fact]
    public async Task CSE_R2_04_GivenPartialSealForDAndLaterEventsOnDAndE_WhenSealed_ThenRangesContiguousAndCoverEverything()
    {
        var d = ChicagoToday.AddDays(-2);
        var e = ChicagoToday.AddDays(-1);
        try
        {
            Clock.Pinned = At(d, 9);
            var (org, code, _) = await NewOrgAsync("cse04");
            Clock.Pinned = At(d, 10);
            var legacyId = Ids.New();
            Assert.Equal(1, await fx.SuperExecAsync(
                "INSERT INTO audit.audit_chain_seal (org_id, id, seal_date, first_seq, last_seq, head_hash, sealed_at, created_by, updated_by) " +
                "SELECT h.org_id, @id, @d::date, 1, h.last_seq, h.last_hash, @at, @sys, @sys FROM audit.audit_chain_head h WHERE h.org_id = @o",
                ("id", legacyId), ("d", Iso(d)), ("at", Clock.UtcNow), ("sys", SystemActor.Id), ("o", org)));
            const string snapshotSql = "SELECT row_to_json(s)::text FROM audit.audit_chain_seal s WHERE s.org_id = @o AND s.id = @id";
            var legacyBefore = await SuperScalarAsync<string>(snapshotSql, ("o", org), ("id", legacyId));

            Clock.Pinned = At(d, 15);
            await NewAdminAsync(org, code, "late-d");
            Clock.Pinned = At(e, 12);
            await NewAdminAsync(org, code, "e");
            var lastOfE = await MaxSeqAsync(org);

            Clock.Pinned = null; // D+2: D and E are closed
            await SealServiceAsync(org);

            var ranges = (await SealRangesAsync(org)).Select(r => r.Split('|')).Select(p => (Day: p[0], First: long.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), Last: long.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture))).ToList();
            Assert.True(ranges.Count >= 2, "the legacy D seal and at least one later seal: " + string.Join(", ", ranges));
            Assert.Equal(1L, ranges[0].First);
            for (var i = 1; i < ranges.Count; i++)
            {
                Assert.True(ranges[i].First == ranges[i - 1].Last + 1, $"seal {i} starts at {ranges[i].First}, the previous ends at {ranges[i - 1].Last}: " + string.Join(", ", ranges));
            }

            Assert.Equal(lastOfE, ranges[^1].Last); // every event up to the last one of E is in a seal
            Assert.Equal(legacyBefore, await SuperScalarAsync<string>(snapshotSql, ("o", org), ("id", legacyId)));
            Assert.Equal(0L, await SealCountAsync(org, ChicagoToday));
        }
        finally
        {
            Clock.Pinned = null;
        }
    }

    /// <summary>
    /// CSE-R2-04: VerifyAsync reports a break when the seal ranges leave a gap. A throwaway organization with events on D and E; two
    /// seals inserted as the superuser with correct head hashes: D = 1..(lastOfD - 1) and E = (lastOfD + 1)..lastOfE, so event lastOfD
    /// is in no seal. Today the per-row checks pass and the answer is "intact".
    /// </summary>
    [Fact]
    public async Task CSE_R2_04_GivenSealRangesWithGap_WhenVerified_ThenBreakFound()
    {
        var d = ChicagoToday.AddDays(-2);
        var e = ChicagoToday.AddDays(-1);
        try
        {
            Clock.Pinned = At(d, 9);
            var (org, code, _) = await NewOrgAsync("cse04g");
            await NewAdminAsync(org, code, "d-more");
            var lastOfD = await MaxSeqAsync(org);
            Assert.True(lastOfD >= 3, $"D has enough events to leave one out ({lastOfD})");
            Clock.Pinned = At(e, 12);
            await NewAdminAsync(org, code, "e");
            var lastOfE = await MaxSeqAsync(org);
            Clock.Pinned = null;

            const string insertSeal =
                "INSERT INTO audit.audit_chain_seal (org_id, id, seal_date, first_seq, last_seq, head_hash, sealed_at, created_by, updated_by) " +
                "SELECT @o, @id, @d::date, @f, @l, ev.row_hash, now(), @sys, @sys FROM audit.audit_event ev WHERE ev.org_id = @o AND ev.seq = @l";
            Assert.Equal(1, await fx.SuperExecAsync(insertSeal, ("o", org), ("id", Ids.New()), ("d", Iso(d)), ("f", 1L), ("l", lastOfD - 1), ("sys", SystemActor.Id)));
            Assert.Equal(1, await fx.SuperExecAsync(insertSeal, ("o", org), ("id", Ids.New()), ("d", Iso(e)), ("f", lastOfD + 1), ("l", lastOfE), ("sys", SystemActor.Id)));

            var v = await RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().VerifyAsync());
            Assert.True(v.Result != "intact", $"a gap between seal ranges (event {lastOfD} sealed nowhere) is a break; answer: {v.Result} {v.Detail}");
            Assert.Equal("break_found", v.Result);
        }
        finally
        {
            Clock.Pinned = null;
        }
    }
}
