using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4b, shared-device sessions for signing (Checklists spec 10 D9 "shared device"; WOM-25-AC2, AC4; contract F62). A session is
/// shared when opened by badge sign-in or when the person ticked "This is a shared device" at sign-in (NET-NEW "sharedDevice" on
/// the sign-in body, <see cref="R4bQa"/> D5). The signing window of a shared session closes after signature.shared_idle_minutes
/// (rule data, default 10) of inactivity. The idle-gap tests follow Run2/IdleGapTests: the session rows are moved back in time and
/// the browser's parallel calls are fired together; every answer is consistent (no 5xx, no partial signing).
/// WOM-25-AC4 "unsigned work on screen is kept as a draft" is the frontend's data-ww-restore (E2E), not an API behaviour.
/// </summary>
public sealed class SharedDeviceSessionTests(TestDatabase fx)
{
    private const string SigStep = "Technician sign-off";

    private async Task<(WoQa.Ctx X, Person Tec, Guid Wo, Guid Step)> SignableAsync(string key, bool shared)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await SignatureRulesAsync(fx, x, sharedIdleMinutes: 10);
        var tec = await PersonAsync(fx, x, "TEC", "sia", shared, x.O.Org.SiteId);
        var (t, _) = await TemplateAsync(x, "Shared " + key, [R4aQa.Step("signature", SigStep, meaning: "Completed"), R4aQa.Step("signature", "Second sign-off", meaning: "Completed")]);
        var wo = await AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await StartAsync(tec.Client, wo), "start");
        return (x, tec, wo, await R4aQa.StepIdAsync(x.Admin, wo, SigStep));
    }

    // ============================================================================ the flag (F62)

    [Fact] // F62: ticking "This is a shared device" at sign-in makes the session shared (the policy says so); a sign-in without the flag stays personal and answers exactly as before
    public async Task WOM25_GivenSharedDeviceFlagAtSignIn_WhenPolicyRead_ThenSharedElsePersonal()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-shared-flag");
        await SignatureRulesAsync(fx, x);
        var shared = await PersonAsync(fx, x, "TEC", "sol", shared: true, x.O.Org.SiteId);
        var personal = await PersonAsync(fx, x, "TEC", "pia", shared: false, x.O.Org.SiteId);

        Assert.Equal("shared", (string?)(await PolicyAsync(shared.Client))["deviceClass"]);
        Assert.Equal("personal", (string?)(await PolicyAsync(personal.Client))["deviceClass"]);

        // the same person signing in again without the flag gets a personal session; with it, a shared one
        Assert.Equal("personal", (string?)(await PolicyAsync(await SignInAgainAsync(fx, x, shared, shared: false)))["deviceClass"]);
        Assert.Equal("shared", (string?)(await PolicyAsync(await SignInAgainAsync(fx, x, personal, shared: true)))["deviceClass"]);
    }

    [Fact] // F62 / spec 10: a badge sign-in session is a shared-device session for signing purposes
    public async Task WOM25_GivenBadgeSession_WhenPolicyRead_ThenSharedOrNotASigner()
    {
        var o = await R2.OrgAsync(fx, "r4b-shared-badge");
        var admin = await fx.AdminAsync(o);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Dana Driver", $"dana.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(admin, op, "2580");
        var (badge, res) = await R5Labels.BadgeSignInAsync(fx, o.Org.Code, code, "2580", "qa-r4b-tablet");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var policy = await badge.GetAsync(Policy);
        // the Operator and Driver role holds no sign action: the policy may refuse the caller outright; if it answers, the device is shared
        Assert.True(policy.StatusCode is HttpStatusCode.OK or HttpStatusCode.Forbidden, $"badge session policy: {(int)policy.StatusCode}");
        if (policy.StatusCode == HttpStatusCode.OK) Assert.Equal("shared", (string?)(await WoQa.OkAsync(policy, "badge policy"))["deviceClass"]);
    }

    // ============================================================================ idle gap inside and past the signing window (WOM-25-AC4)

    [Fact] // idle gap (Run2 C16 pattern): a shared session idle past the slide interval but inside the 10-minute window: four parallel GETs, a policy read and a keep-alive all answer 200; signing then works with the password
    public async Task WOM25_AC4_GivenSharedSessionIdleInsideWindow_WhenParallelCalls_ThenAll200AndSigningWorks()
    {
        var (x, tec, _, step) = await SignableAsync("r4b-shared-idle-in", shared: true);
        await IdleAsync(fx, x.Org, tec.Id, 3);

        var calls = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/api/v1/auth/me"), (HttpMethod.Get, "/api/v1/me/preferences"), (HttpMethod.Get, "/api/v1/notifications/unread-count"),
            (HttpMethod.Get, Policy), (HttpMethod.Post, "/api/v1/auth/keep-alive"),
        };
        var results = await ParallelAsync(tec.Client, calls);
        Assert.True(results.All(r => r.EndsWith(" 200", StringComparison.Ordinal)), "every parallel call answers 200: " + string.Join(", ", results));

        Assert.Equal("credential", (string?)(await SignedAsync(await SignStepAsync(tec.Client.Clone(fx.Api), step, credential: fx.Password), "sign inside the window"))["authMethod"]);
    }

    [Fact] // WOM-25-AC4 / F62: a shared session idle past signature.shared_idle_minutes: the signing (even with the right password) answers 401 - sign in again - while parallel calls fired with it never answer 5xx; nothing is stored
    public async Task WOM25_AC4_GivenSharedSessionIdlePastWindow_WhenSigningWithParallelCalls_Then401AndNothingStored()
    {
        var (x, tec, _, step) = await SignableAsync("r4b-shared-idle-out", shared: true);
        await IdleAsync(fx, x.Org, tec.Id, 11);

        var sign = tec.Client.Clone(fx.Api);
        var signTask = Task.Run(() => SignStepAsync(sign, step, credential: fx.Password));
        var others = ParallelAsync(tec.Client, [(HttpMethod.Get, "/api/v1/auth/me"), (HttpMethod.Get, Policy), (HttpMethod.Post, "/api/v1/auth/keep-alive")]);
        var signed = await signTask;
        var results = await others;

        Assert.Equal(HttpStatusCode.Unauthorized, signed.StatusCode);
        Assert.True(results.All(r => !r.Contains(" 5", StringComparison.Ordinal)), "no parallel call answers 5xx: " + string.Join(", ", results));
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step));
    }

    [Fact] // control for the window: a PERSONAL session idle the same 11 minutes (inside its 30-minute idle timeout) still signs by confirming
    public async Task WOM25_AC4_GivenPersonalSessionIdleElevenMinutes_WhenSigning_ThenStillSigns()
    {
        var (x, tec, _, step) = await SignableAsync("r4b-personal-idle", shared: false);
        await IdleAsync(fx, x.Org, tec.Id, 11);

        Assert.Equal("session", (string?)(await SignedAsync(await SignStepAsync(tec.Client.Clone(fx.Api), step), "personal sign after 11 idle minutes"))["authMethod"]);
        Assert.Equal(1L, await SignatureRowsAsync(fx, x.Org, step));
    }

    private async Task<string[]> ParallelAsync(ApiClient client, (HttpMethod Method, string Path)[] calls)
    {
        var copies = calls.Select(_ => client.Clone(fx.Api)).ToArray();
        using var start = new ManualResetEventSlim(false);
        var tasks = calls.Select((c, i) => Task.Run(async () =>
        {
            start.Wait();
            using var res = await copies[i].SendAsync(c.Method, c.Path, c.Method == HttpMethod.Post ? new { } : null);
            return $"{c.Method} {c.Path} {(int)res.StatusCode}";
        })).ToArray();
        start.Set();
        return await Task.WhenAll(tasks);
    }
}
