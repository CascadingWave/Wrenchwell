using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R1 FX18-2 (F1955 as amended at Gate 3: the sealed QR token lives in app.intake_link_qr_once (org_id, id, link_id, qr_token_sealed,
/// expires_at, taken_at, row_version), never on app.intake_link, so the link's rowVersion does not change when the QR is taken) and FX18-7 (two
/// API hosts on one database). QA, red first. Host 1 = fx.Api, host 2 = <see cref="R18.Host2"/> (own DI container, same database and key path).
/// Red reason today: the plain token is held in host 1's memory (IntakeQrOnce), so host 2 answers 409 token_not_retrievable for a QR that was
/// never taken, and the table app.intake_link_qr_once does not exist (42P01).
/// </summary>
public sealed class Run18RoundR1IntakeQrTests(TestDatabase fx)
{
    private async Task<(ApprovalOrg O, ApiClient H1, ApiClient H2)> AdminOnBothHostsAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var h1 = await fx.AdminAsync(o);
        return (o, h1, h1.Clone(R18.Host2(fx)));
    }

    private static async Task SvgAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200 image/svg+xml, got {(int)res.StatusCode}: {text}");
        Assert.Equal("image/svg+xml", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<svg", text, StringComparison.Ordinal);
    }

    private Task<string> QrRowAsync(Guid link) =>
        fx.SuperScalarAsync<string>("SELECT coalesce(string_agg((qr_token_sealed IS NULL)::text || '|' || (taken_at IS NOT NULL)::text, ','), 'none') FROM app.intake_link_qr_once WHERE link_id = @l", ("l", link));

    [Fact] // FX18-2 AC1: a link created on host 1 gives its QR once on host 2; a second take on either host is 409 token_not_retrievable
    public async Task FX18_2_AC1_GivenLinkCreatedOnHost1_WhenQrTakenOnHost2_ThenSvgOnceThen409OnEitherHost()
    {
        var (o, h1, h2) = await AdminOnBothHostsAsync("r18r1-qr-ac1");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));

        await SvgAsync(await h2.GetAsync(R18.Qr(link.Id)), "first QR, on host 2");
        await WoQa.RefusedAsync(await h2.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "second QR on host 2");
        await WoQa.RefusedAsync(await h1.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "second QR on host 1");
        Assert.True(await RqQa.AuditCountAsync(fx, o.Org.OrgId, "requests.intakelink.qr_printed", link.Id) == 1, "the one print is audited once");
    }

    [Fact] // FX18-2 AC2 (F1955 amended): the link's rowVersion read before and after the QR take is equal; the take is recorded on the intake_link_qr_once row (sealed token cleared, taken_at set)
    public async Task FX18_2_AC2_GivenNewLink_WhenQrTaken_ThenLinkRowVersionUnchangedAndQrRowTaken()
    {
        var (o, h1, _) = await AdminOnBothHostsAsync("r18r1-qr-ac2");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));
        Assert.Equal("false|false", await QrRowAsync(link.Id)); // one row, sealed token held, not taken
        var before = await RqQa.LinkRvAsync(h1, link.Id);

        await SvgAsync(await h1.GetAsync(R18.Qr(link.Id)), "QR on host 1");

        Assert.Equal(before, await RqQa.LinkRvAsync(h1, link.Id));
        Assert.Equal("true|true", await QrRowAsync(link.Id));
    }

    [Fact] // FX18-2 AC3: rotate on host 1, the NEW link's QR is served once on host 2; the old link's QR is 409 on both hosts
    public async Task FX18_2_AC3_GivenRotationOnHost1_WhenQrOnHost2_ThenNewLinkServedOldLink409()
    {
        var (o, h1, h2) = await AdminOnBothHostsAsync("r18r1-qr-ac3");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));
        var rot = await RqQa.ActAsync(h1, link.Id, "rotate", new() { ["reason"] = "New poster" });
        var rotText = await rot.Content.ReadAsStringAsync();
        Assert.True(rot.StatusCode == HttpStatusCode.OK, $"rotate: 200, got {(int)rot.StatusCode}: {rotText}");
        var fresh = RqQa.IdOf((JsonNode.Parse(rotText) as JsonObject)!);
        Assert.NotEqual(link.Id, fresh);

        await SvgAsync(await h2.GetAsync(R18.Qr(fresh)), "new link's QR on host 2");
        await WoQa.RefusedAsync(await h2.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "old link's QR on host 2");
        await WoQa.RefusedAsync(await h1.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "old link's QR on host 1");
    }

    [Fact] // FX18-2 AC4: another organization's administrator asking for the QR gets 404 (on either host) and does not consume it; the owner then takes it once on host 2
    public async Task FX18_2_AC4_GivenOtherOrgAdmin_WhenQrRequested_Then404AndOwnerStillTakesItOnce()
    {
        var (o, h1, h2) = await AdminOnBothHostsAsync("r18r1-qr-ac4a");
        var (_, b1, b2) = await AdminOnBothHostsAsync("r18r1-qr-ac4b");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));

        Assert.Equal(HttpStatusCode.NotFound, (await b1.GetAsync(R18.Qr(link.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b2.GetAsync(R18.Qr(link.Id))).StatusCode);
        await SvgAsync(await h2.GetAsync(R18.Qr(link.Id)), "owner's QR on host 2 after the cross-org probes");
    }

    [Fact] // FX18-2 AC5: a QR token whose expires_at has passed is 409 token_not_retrievable (the sealed token lives 10 minutes)
    public async Task FX18_2_AC5_GivenExpiredQrToken_WhenQrRequested_Then409()
    {
        var (o, h1, h2) = await AdminOnBothHostsAsync("r18r1-qr-ac5");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));
        Assert.Equal(1L, await fx.SuperExecAsync("UPDATE app.intake_link_qr_once SET expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE link_id = @l", ("l", link.Id)));

        await WoQa.RefusedAsync(await h2.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "expired QR on host 2");
        await WoQa.RefusedAsync(await h1.GetAsync(R18.Qr(link.Id)), HttpStatusCode.Conflict, "token_not_retrievable", "expired QR on host 1");
    }

    [Fact] // FX18-2 AC6: two GET /qr released together on host 1 and host 2: exactly one 200 and one 409, and the row is taken (sealed token cleared)
    public async Task FX18_2_AC6_GivenTwoHosts_WhenQrRequestedTogether_ThenExactlyOne200AndOne409()
    {
        var (o, h1, h2) = await AdminOnBothHostsAsync("r18r1-qr-ac6");
        var link = await RqQa.CreateLinkAsync(h1, R18.LinkBody(o));
        var c1 = h1.Clone(fx.Api);
        var c2 = h2.Clone(R18.Host2(fx));

        var (a, b) = await R18.TogetherAsync(() => c1.GetAsync(R18.Qr(link.Id)), () => c2.GetAsync(R18.Qr(link.Id)));

        var statuses = new[] { (int)a.StatusCode, (int)b.StatusCode }.Order().ToArray();
        Assert.Equal([200, 409], statuses);
        Assert.Equal("true|true", await QrRowAsync(link.Id));
    }

    // ------------------------------------------------------------------------------------------- FX18-7 two hosts on one database

    [Fact] // FX18-7 AC1: signed in on host 1, the same session cookie is accepted on host 2 (sessions are in the database; the key ring is shared)
    public async Task FX18_7_AC1_GivenSessionOnHost1_WhenAuthenticatedGetOnHost2_Then200()
    {
        var (_, h1, h2) = await AdminOnBothHostsAsync("r18r1-two-ac1");
        Assert.Equal(HttpStatusCode.OK, (await h1.GetAsync("/api/v1/auth/me")).StatusCode);
        var res = await h2.GetAsync("/api/v1/auth/me");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"host 2 accepts host 1's session: got {(int)res.StatusCode}");
    }

    [Fact] // FX18-7 AC2: the password step on host 1 and the second-factor step on host 2 sign the person in (the MFA ticket is protected by the shared key ring)
    public async Task FX18_7_AC2_GivenPasswordStepOnHost1_WhenSecondFactorOnHost2_ThenSignedIn()
    {
        var o = await R2.OrgAsync(fx, "r18r1-two-ac2");
        var (email, _, secret, used) = await R18.EnrolledAsync(fx, o, "split");
        var step = await R18.NextStepAsync(used);
        var ticket = await R18.PasswordStepAsync(fx.Api, o.Org.Code, email, fx.Password);

        var (status, body, client) = await R18.MfaStepAsync(R18.Host2(fx), ticket, Wrenchwell.Modules.Identity.Totp.Code(secret, step));

        Assert.True(status == HttpStatusCode.OK, $"second factor on host 2: 200, got {(int)status}: {body}");
        Assert.True(client.HasSession, "host 2 set the session cookie");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}

/// <summary>Run 18 R1: superuser reads and writes of test state (the disposable fixture database only).</summary>
public static class R18Sql
{
    public static async Task<T> SuperScalarAsync<T>(this TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<T>(c, sql, p);
    }

    public static async Task<long> SuperExecAsync(this TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ExecAsync(c, sql, p);
    }
}
