using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 W5c (K8-105, Developer, RED FIRST): the "badge flake" of K8-104 was a 412 - the app's device report saved the
/// install's mobile_device row while the badge sign-in was in flight (MobileAuthService.UpsertDeviceAsync read the row,
/// the report saved it, the sign-in's save lost the row_version check). RULING (conservative): on every sign-in path
/// (password, MFA, badge) the device upsert RE-READS the row and RE-APPLIES its changes on a concurrency conflict, a
/// bounded number of times; the concurrency check itself stays.
/// DETERMINISTIC: a second connection updates the device row (row_version + 1, exactly what a device report save does)
/// and holds the row lock uncommitted; the sign-in is started, the test waits until the sign-in's UPDATE of that row is
/// observed WAITING on the lock (pg_locks), then commits - so the sign-in read the row before the competing save and
/// saves after it, every time.
/// </summary>
public sealed class W5cDeviceUpsertRaceTests(TestDatabase fx)
{
    private const string Pin = "2580";

    [Fact] // K8-105: a device-row save committed between the BADGE sign-in's read and save -> the sign-in still signs in
    public async Task K8105_GivenDeviceRowSavedDuringBadgeSignIn_WhenSaved_ThenSignedInNot412()
    {
        var o = await R2.OrgAsync(fx, "r8-w5c-race");
        var op = await fx.OperatorAsync(o.Org.OrgId, "Olive Operator w5c", $"op-w5c@{o.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(await fx.AdminAsync(o), op, Pin);
        var install = Guid.CreateVersion7();
        var first = await R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin, install);
        Assert.True(first.StatusCode == HttpStatusCode.OK, $"precondition: the first badge sign-in registers the install (got {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()})");

        var (res, before, after) = await RaceAsync(o.Org.OrgId, install, () => R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin, install));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the badge sign-in signs in although the device row was saved meanwhile (got {(int)res.StatusCode}: {text})");
        Assert.Equal("signed_in", (string?)(JsonNode.Parse(text) as JsonObject)?["status"]);
        Assert.True(after >= before + 2, $"both saves landed: the competing save and the sign-in's re-applied save (row_version {before} -> {after})");
    }

    [Fact] // K8-105: the same race on the PASSWORD + MFA path (MfaVerify -> ConvertAsync -> UpsertDeviceAsync)
    public async Task K8105_GivenDeviceRowSavedDuringMfaSignIn_WhenSaved_ThenSignedInNot412()
    {
        var o = await R2.OrgAsync(fx, "r8-w5c-race");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w5c-mfa");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // registers the install

        HttpResponseMessage? refused = null;
        JsonObject? tokens = null;
        var (res, before, after) = await RaceAsync(o.Org.OrgId, s.InstallId, async () =>
        {
            var (r, t) = await R8Push.MobileSignInOnAsync(fx, R8.Raw(fx), o.Org.Code, u, s.InstallId);
            refused = r;
            tokens = t;
            return r;
        });
        Assert.True(tokens is not null, $"the MFA sign-in signs in although the device row was saved meanwhile (got {(int)res.StatusCode}: {await refused!.Content.ReadAsStringAsync()})");
        Assert.True(after >= before + 2, $"both saves landed (row_version {before} -> {after})");
    }

    /// <summary>
    /// Holds an uncommitted competing save of the install's device row, runs <paramref name="signIn"/>, waits until a
    /// statement is observed WAITING on that save's lock (the sign-in's device UPDATE), then commits. Answers the sign-in's
    /// response and the row_version before the race and after both.
    /// </summary>
    private async Task<(HttpResponseMessage Res, int Before, int After)> RaceAsync(Guid org, Guid install, Func<Task<HttpResponseMessage>> signIn)
    {
        var before = await RowVersionAsync(org, install);
        await using var conn = await fx.OpenAsync(DbRole.App);
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", org.ToString()));
        // what a device report save does to the row (MobileDeviceService report: last_seen_at + the version check)
        var touched = await Sql.ExecAsync(conn,
            "UPDATE app.mobile_device SET row_version = row_version + 1, last_seen_at = now() WHERE install_id = @i", ("i", install));
        Assert.Equal(1, touched);
        var task = Task.Run(signIn);
        var waiting = false;
        var deadline = DateTime.UtcNow.AddSeconds(60); // the MFA path may wait for a fresh TOTP step (~31 s)
        while (!waiting && DateTime.UtcNow < deadline && !task.IsCompleted)
        {
            waiting = await Sql.ScalarAsync<long>(conn,
                """
                SELECT count(*) FROM pg_locks w
                WHERE NOT w.granted AND w.locktype = 'transactionid'
                  AND w.transactionid = (SELECT m.transactionid FROM pg_locks m
                                         WHERE m.pid = pg_backend_pid() AND m.locktype = 'transactionid' AND m.granted LIMIT 1)
                """) > 0;
            if (!waiting) await Task.Delay(25);
        }

        Assert.True(waiting, "precondition: the sign-in's device save was observed waiting on the competing save (it read the row before it)");
        await tx.CommitAsync();
        var res = await task;
        var after = await RowVersionAsync(org, install);
        return (res, before, after);
    }

    private Task<int> RowVersionAsync(Guid org, Guid install) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.mobile_device WHERE install_id = @i", ("i", install)));
}
