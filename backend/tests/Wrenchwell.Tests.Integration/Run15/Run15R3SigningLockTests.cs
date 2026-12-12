using System.Net;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-33 (transaction safeguards: signing disabled after N failed attempts, immediate report), QA red first. Contract E2 and E4 of
/// R15c. The failed attempts are wrong passwords at slot 1 of a test_pack_vehicle_hold record (simple level, password only), counted by the
/// existing per-person advisory lock and audit rows (SignatureService.cs:462-540); signature.failure_disable_count 5 with the 3-attempt throttle
/// and the 5-failure notice raised to 10 unless a test says otherwise. Hana Ito holds the security contact role. Not tested here (reason): the
/// work-order signing path under a lock (same SignatureService entry points; the lock guard is one call, pinned by the structural BreakGlass and
/// guard scans), the API restart (the lock is a database row; a new session is the observable equivalent).
/// </summary>
public sealed class Run15R3SigningLockTests(TestDatabase fx)
{
    private async Task<Guid> ContactAsync(R9Calc.Ctx x)
    {
        var role = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "Security contact " + Hex(4), "users.view");
        var hana = await fx.CreateUserWithRoleAsync(x.Org, "Hana Ito", $"hana.{Hex(8)}@{x.O.Org.Code}.test", role);
        await R9Calc.OkAsync(await x.AdminA.PutAsync(SecurityContact, new { roleId = role }), "name the security contact role");
        return hana;
    }

    private async Task FailAsync(R2Pack.Person p, Guid rec, int times, ApiClient? client = null)
    {
        for (var i = 0; i < times; i++)
        {
            var res = await WrongAsync(fx, p, rec, client);
            Assert.True((int)res.StatusCode is 401 or 403 or 422, $"wrong password {i + 1}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            Now = Now.AddSeconds(20);
        }
    }

    [Fact] // REC-33-AC1 (red first): the fifth wrong password within 10 minutes on "Cooler 2 sanitation check" inserts one signing_lock, audits identity.signinglock.set, sends signature.disabled to the administrators and the security contact naming Rosalie, 5 and the record; a sixth attempt with the right password is 403 signature_disabled_pending_reset with a refusal row; her signing status says disabled
    public async Task REC33_AC1_GivenFifthFailure_WhenCounted_ThenLockedAlertedAndRefused()
    {
        var w = await WorldAsync(fx, "r15-33a1");
        await DisableCountAsync(fx, w.X, 5);
        var hana = await ContactAsync(w.X);
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        Now = Day16(9); // the entries' 06:58 UTC; the grants of the world start at 07:00 local
        await FailAsync(w.Rosalie, rec, 5);
        Assert.Equal(1L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, LockSet));
        foreach (var who in new[] { w.X.AdminAId, w.X.O.Admin2Id, hana }) Assert.True(await NoticesAsync(fx, w.X.Org, NoticeDisabled, who) >= 1, $"signature.disabled reaches {who}");
        var text = await NoticeTextAsync(fx, w.X.Org, NoticeDisabled);
        Assert.Contains(w.Rosalie.Name, text, StringComparison.Ordinal);
        Assert.Contains("Cooler 2 sanitation check", text, StringComparison.Ordinal);
        Assert.Contains("5", text, StringComparison.Ordinal);

        var refused = await RowsWithAsync(fx, w.X.Org, Refused, Disabled);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Rosalie, rec, 1, F.Both), 403, Disabled, null, "the sixth attempt with the right password");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(refused + 1, await RowsWithAsync(fx, w.X.Org, Refused, Disabled));
        var status = await R9Calc.OkAsync(await w.Rosalie.Client.GetAsync(SigningStatus), "GET /account/signing-status");
        Assert.Equal("true", R9Calc.S(status, "disabled"));
    }

    [Fact] // REC-33-AC2 (negative control): four failures then a correct signature: no lock, no signature.disabled notice, the signature stored; with the setting unset (0) twelve failures create no lock
    public async Task REC33_AC2_GivenBelowCountOrUnset_WhenFailing_ThenNoLock()
    {
        var w = await WorldAsync(fx, "r15-33a2");
        await DisableCountAsync(fx, w.X, 5);
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        Now = Day16(9);
        await FailAsync(w.Rosalie, rec, 4);
        await SignOkAsync(fx, w.Rosalie, rec, 1, F.Both);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.signing_lock"));
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, w.X.Org, NoticeDisabled));

        var off = await WorldAsync(fx, "r15-33a2o");
        await DisableCountAsync(fx, off.X, 0);
        var rec2 = await HoldAsync(off.Rosalie.Client, off.X, "Cooler 3 sanitation check");
        Now = Day16(9);
        for (var i = 0; i < 12; i++)
        {
            await WrongAsync(fx, off.Rosalie, rec2);
            Now = Now.AddSeconds(20);
        }

        Assert.Equal(0L, await fx.CountAsync(off.X.Org, "SELECT count(*) FROM app.signing_lock"));
    }

    [Fact] // REC-33-AC3 (red first): Rosalie's open lock refuses a new session too; break-glass-unlock never clears it; a signing_unlock request (Priya requests, Walter approves) clears it with cleared_by_request_id and identity.signinglock.cleared; her next four failures do not re-lock (failures before the clear are not counted)
    public async Task REC33_AC3_GivenOpenLock_WhenBreakGlassThenUnlockRequest_ThenOnlyRequestClears()
    {
        var w = await WorldAsync(fx, "r15-33a3");
        await DisableCountAsync(fx, w.X, 5);
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        Now = Day16(9);
        await FailAsync(w.Rosalie, rec, 5);
        var lockId = await OpenLockIdAsync(fx, w.X.Org, w.Rosalie.Id);
        var fresh = await SignInAgainAsync(fx, w.X, w.Rosalie);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Rosalie, rec, 1, F.Both, client: fresh), 403, Disabled, null, "a new session");

        _ = await Record.ExceptionAsync(() => BreakGlass.RunAsync(fx.Services, ["break-glass-unlock", "--org", w.X.O.Org.Code, "--email", w.Rosalie.Email, "--reason", "Operator unlock attempt (QA R3)"]));
        Assert.Equal(1L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));

        Now = Day16(9, 30);
        var req = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, SigningUnlock));
        await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, req), "Walter approves the unlock");
        Assert.Equal(0L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));
        var row = await R15.RowAsync(fx, w.X.Org, "signing_lock", lockId);
        Assert.Equal(req.ToString(), R9Calc.S(row, "cleared_by_request_id"));
        Assert.Equal(w.X.O.Admin2Id.ToString(), R9Calc.S(row, "cleared_by"));
        Assert.True(await R9Calc.AuditAsync(fx, w.X.Org, LockCleared) >= 1);

        Now = Day16(9, 35);
        await FailAsync(w.Rosalie, rec, 4, fresh);
        Assert.Equal(0L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));
    }

    [Fact] // REC-33-AC4 (isolation): Bravo's user fails five times: Bravo's lock concerns Bravo's user only, Alpha has none; Nadia (Bravo) reading Alpha's lock id gets the unknown-id 404 and Bravo's list never shows Alpha's lock
    public async Task REC33_AC4_GivenTwoOrganizations_WhenLocking_ThenCountsAndLocksPerOrganization()
    {
        var a = await WorldAsync(fx, "r15-33a4a");
        var b = await WorldAsync(fx, "r15-33a4b");
        await DisableCountAsync(fx, a.X, 5);
        await DisableCountAsync(fx, b.X, 5);
        var recA = await HoldAsync(a.Rosalie.Client, a.X, "Cooler 2 sanitation check");
        var recB = await HoldAsync(b.Dana.Client, b.X, "Bravo cooler check");
        Now = Day16(9);
        await FailAsync(a.Rosalie, recA, 3);
        await FailAsync(b.Dana, recB, 5);
        Assert.Equal(1L, await OpenLocksAsync(fx, b.X.Org, b.Dana.Id));
        Assert.Equal(0L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.signing_lock"));
        await FailAsync(a.Rosalie, recA, 2);
        var aLock = await OpenLockIdAsync(fx, a.X.Org, a.Rosalie.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await b.X.AdminA.GetAsync($"{SigningLocks}/{aLock}")).StatusCode);
        var bList = await GetRowsAsync(b.X.AdminA, SigningLocks);
        Assert.DoesNotContain(bList, r => R9Calc.G(r, "id") == aLock);
        Assert.Contains(await GetRowsAsync(a.X.AdminA, SigningLocks), r => R9Calc.G(r, "id") == aLock);
    }

    [Fact] // REC-33-AC5 (red first, concurrency): threshold 5 and the default throttle (3): 20 wrong passwords in parallel over two sessions lock exactly once and send one signature.disabled per administrator; the throttled attempts (429 signature_throttled) each wrote a refusal row
    public async Task REC33_AC5_GivenParallelFailures_WhenComplete_ThenOneLockOneNoticeThrottledAudited()
    {
        var w = await WorldAsync(fx, "r15-33a5");
        await DisableCountAsync(fx, w.X, 5, throttleCount: 3);
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        var second = await SignInAgainAsync(fx, w.X, w.Rosalie);
        Now = Day16(9);
        var version = await VersionAsync(w.Rosalie.Client, rec);
        var throttledRows = await RowsWithAsync(fx, w.X.Org, Refused, Throttled);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            PostSigAsync(i % 2 == 0 ? w.Rosalie.Client : second, rec, SigBody(1, version, WrongPassword, null))));
        Assert.Equal(1L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(1L, await NoticesAsync(fx, w.X.Org, NoticeDisabled, w.X.AdminAId));
        var throttled = results.Count(r => (int)r.StatusCode == 429);
        Assert.True(throttled + results.Count(r => (int)r.StatusCode == 403) > 0, "some attempts were refused for waiting or for the lock");
        Assert.True(await RowsWithAsync(fx, w.X.Org, Refused, Throttled) >= throttledRows + throttled, $"each of the {throttled} throttled attempts wrote a refusal row");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
    }

    [Fact] // REC-33-AC5 (PD10 fail closed): with Rosalie locked and the refusal audit row unwritable, a signing attempt answers 500 (never a clean 403) and signs nothing
    public async Task REC33_AC5_GivenRefusalAuditFails_WhenLockedSigns_Then500AndNothingSigned()
    {
        var w = await WorldAsync(fx, "r15-33a5f");
        await DisableCountAsync(fx, w.X, 5);
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        Now = Day16(9);
        await FailAsync(w.Rosalie, rec, 5);
        Assert.Equal(1L, await OpenLocksAsync(fx, w.X.Org, w.Rosalie.Id));
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, Refused, () => SignAsync(fx, w.Rosalie, rec, 1, F.Both));
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
    }
}
