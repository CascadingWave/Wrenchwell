using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R1 FX18-3, FX18-4, FX18-5 (F1956, per-copy statics): state that must hold across two copies of the API or the Worker. QA, red first
/// where the defect is observable in process. Host 1 = fx.Api, host 2 = <see cref="R18.Host2"/>.
/// FX18-3 LIMITATION (disclosed): MobileQuarantineService.Window is a STATIC field today, and a static is one value per test process, so two
/// in-process hosts share it and the cross-host window test below passes today for the wrong reason. The red proof of FX18-3 is the
/// structural check Run18RoundR1Tests.FX18_3_*; this test is the behavioural guard that must stay green once the window is counted in the
/// database. Nothing is cleared between the two hosts' sends.
/// FX18-4: two Worker copies (two OrganizationJobs instances from two scopes) start the nightly records job together on a day with no nightly
/// row; exactly one may create the job row (F1956: pg_advisory_xact_lock per organization around the check and the insert).
/// FX18-5: the same TOTP code at the same moment on two hosts is accepted once; the other answer is the normal wrong-code answer (401,
/// status "failed"), never a 500 and never a concurrency 409.
/// </summary>
public sealed class Run18RoundR1PerCopyStateTests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------- FX18-3

    [Fact] // FX18-3 AC1: one device sends 11 envelopes to host 1 and 11 to host 2 within one minute; each alone is under the 20/minute cap, together they cross it: the crossing request is 429 rate_limited and its envelopes are not held
    public async Task FX18_3_AC1_GivenOneDeviceOnTwoHosts_WhenTotalCrossesPerMinuteCap_Then429RateLimited()
    {
        var x = await WoQa.SetupAsync(fx, "r18r1-mq");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "r18mq");
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret), "the mobile sign-in issued a device secret");

        // keep both sends inside one wall-clock minute (today's window is a fixed minute; the database window is the last 60 seconds)
        if (DateTimeOffset.UtcNow.Second >= 45) await Task.Delay(TimeSpan.FromSeconds(61 - DateTimeOffset.UtcNow.Second));

        object[] Batch(string tag) => [.. Enumerable.Range(0, 11).Select(i =>
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = $"{tag} {i}" }))];

        var first = await R18.QuarantineAsync(fx.Api, s.DeviceId, s.DeviceSecret!, Batch("host one"));
        Assert.True(first.IsSuccessStatusCode, $"11 envelopes on host 1 are under the cap: {(int)first.StatusCode} {await first.Content.ReadAsStringAsync()}");
        // nothing is cleared here: host 2 must see host 1's 11 envelopes of this minute
        var second = await R18.QuarantineAsync(R18.Host2(fx), s.DeviceId, s.DeviceSecret!, Batch("host two"));
        await WoQa.RefusedAsync(second, HttpStatusCode.TooManyRequests, "rate_limited", "11 more on host 2 cross the per-device cap");
        Assert.Equal(11L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.sync_quarantine_item WHERE device_id = @d", ("d", s.DeviceId)));
    }

    // ------------------------------------------------------------------------------------------- FX18-4

    [Fact] // FX18-4 AC1: two Worker copies start the nightly records job together on a business day with no nightly row: exactly one returns a job id and one nightly row exists (5 fresh organizations, every one must hold)
    public async Task FX18_4_AC1_GivenTwoWorkerCopies_WhenNightlyStartedTogether_ThenOneJobRow()
    {
        var failures = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var org = await fx.CreateOrganizationAsync($"qa-r18r1-ngt{i}-{Guid.NewGuid():N}"[..24], $"QA R18 nightly {i}");
            await fx.ProvisionAsync(org, $"QA R18 nightly {i}");
            await using var s1 = fx.Services.CreateAsyncScope();
            await using var s2 = fx.Services.CreateAsyncScope();
            var j1 = s1.ServiceProvider.GetRequiredService<OrganizationJobs>();
            var j2 = s2.ServiceProvider.GetRequiredService<OrganizationJobs>();

            var (a, b) = await R18.TogetherAsync(() => j1.RunNightlyIfDueAsync(org, force: false, CancellationToken.None),
                () => j2.RunNightlyIfDueAsync(org, force: false, CancellationToken.None));

            var ids = new[] { a, b }.Count(v => v is not null);
            var rows = await fx.SuperScalarAsync<long>("SELECT count(*) FROM app.background_job_record WHERE org_id = @o AND job_kind = @k",
                ("o", org), ("k", OrganizationJobs.NightlyKind));
            if (ids != 1 || rows != 1) failures.Add($"iteration {i}: {ids} job ids returned, {rows} nightly rows");
        }

        Assert.True(failures.Count == 0, "two concurrent starts must give one nightly job row: " + string.Join("; ", failures));
    }

    // ------------------------------------------------------------------------------------------- FX18-5

    [Fact] // FX18-5 AC1: the same valid TOTP code posted at the same moment to host 1 and host 2 (two password-step tickets) signs in exactly once; the other is the normal wrong-code answer (401 status failed), not a 500 or a 409
    public async Task FX18_5_AC1_GivenSameCodeOnTwoHosts_WhenPostedTogether_ThenAcceptedOnceOtherNormalRefusal()
    {
        var o = await R2.OrgAsync(fx, "r18r1-totp");
        var (email, _, secret, used) = await R18.EnrolledAsync(fx, o, "replay");
        var step = await R18.NextStepAsync(used);
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() % Totp.StepSeconds >= 22) step = await R18.NextStepAsync(step); // room for both password steps inside the step
        var t1 = await R18.PasswordStepAsync(fx.Api, o.Org.Code, email, fx.Password);
        var t2 = await R18.PasswordStepAsync(R18.Host2(fx), o.Org.Code, email, fx.Password);
        var code = Totp.Code(secret, step);

        var (a, b) = await R18.TogetherAsync(() => R18.MfaStepAsync(fx.Api, t1, code), () => R18.MfaStepAsync(R18.Host2(fx), t2, code));

        var answers = $"host 1 {(int)a.Status} {a.Body} | host 2 {(int)b.Status} {b.Body}";
        Assert.True(new[] { a, b }.Count(r => r.Status == HttpStatusCode.OK && r.Client.HasSession) == 1, "exactly one sign-in: " + answers);
        var refused = a.Status == HttpStatusCode.OK ? b : a;
        Assert.True(refused.Status == HttpStatusCode.Unauthorized && refused.Body.Contains("\"status\":\"failed\"", StringComparison.Ordinal),
            "the other is the normal wrong-code answer (401 status failed): " + answers);
        Assert.False(refused.Client.HasSession, "the refused one holds no session");
    }
}
