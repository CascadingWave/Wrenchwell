using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 Gate 4 self-close review fixes, red first (Developer). Contract: Runs/Run3/work/dev_scratch/briefs/G4_review_fix_contract.md
/// (F156-F161; F162 CR-9 is covered by the CSE-4 test). Review: Runs/Run3/work/code_review_821e2f2.json. Synthetic data only; every
/// test uses its own organization key.
/// Assumptions: CR-2 reads the limiter's DB resolutions through a public "Resolutions" count on IntakeLimitCache (reflection, so this
/// file compiles before the Developer adds it); a link's per-address and per-link overrides are set by a superuser statement on
/// app.intake_link (test set-up only). CR-4 reads files-withheld.json and the manifest's files_withheld count.
/// </summary>
public sealed class Gate4ReviewFixTests(TestDatabase fx)
{
    private const string PinOk = "2580";
    private const string PinWrong = "1357";
    private const string WrongPassword = "Not-the-password-9!";
    private const string CredentialInvalid = "signature_credential_invalid";
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(10);

    // ============================================================================ CR-1 no wait on the audit chain (F156)

    [Fact] // CR-1 / F156: a wrong password and a wrong PIN at closeout complete (which writes audit before signing) answer 422 promptly and are recorded; the right password then signs
    public async Task CR_1_GivenWrongCredentialAtCloseoutComplete_WhenSubmitted_Then422PromptlyAndRecorded()
    {
        var s = await PinSignerAsync("g4cr-cr1", throttleCount: 50);
        var (wo, _) = await WoQa.OrderInAsync(fx, s.X, "in_progress", WoQa.NewWo(s.X, type: s.X.TypeRoutinePm));
        await R3bQa.AssignOkAsync(s.X.Admin, wo, [s.User], ack: true, reason: "Gate 4 review QA assignment");

        var wrongPassword = await R6aQa.CloseoutBodyForAsync(s.Client, wo);
        wrongPassword["signature"] = new { meaning = "Completed", credential = WrongPassword, pin = (string?)null, secondFactor = (string?)null };
        var watch = Stopwatch.StartNew();
        var res = await R6aQa.CompleteAsync(s.Client, wo, wrongPassword);
        watch.Stop();
        Assert.True(watch.Elapsed < Prompt, $"a wrong password at closeout complete answers promptly: took {watch.Elapsed.TotalSeconds:0.0} s, status {(int)res.StatusCode}");
        await WoQa.RefusedAsync(res, (HttpStatusCode)422, CredentialInvalid, "wrong password at closeout complete");
        Assert.Equal(1L, await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, wo, s.User));

        var wrongPin = await R6aQa.CloseoutBodyForAsync(s.Client, wo);
        wrongPin["signature"] = new { meaning = "Completed", credential = (string?)null, pin = PinWrong, secondFactor = (string?)null };
        watch.Restart();
        res = await R6aQa.CompleteAsync(s.Client, wo, wrongPin);
        watch.Stop();
        Assert.True(watch.Elapsed < Prompt, $"a wrong PIN at closeout complete answers promptly: took {watch.Elapsed.TotalSeconds:0.0} s, status {(int)res.StatusCode}");
        await WoQa.RefusedAsync(res, (HttpStatusCode)422, CredentialInvalid, "wrong PIN at closeout complete");
        Assert.Equal(2L, await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, wo, s.User));
        Assert.Equal(0L, await BadgeFailuresAsync(s)); // review round 1 F164 (disclosed edit; was 1L): the signature path presents no badge, so none is counted
        Assert.Equal(0L, await R6aQa.CloseoutRowsAsync(fx, s.X.Org, wo)); // nothing of the refused completions is stored

        var right = await R6aQa.CloseoutBodyForAsync(s.Client, wo);
        right["signature"] = new { meaning = "Completed", credential = fx.Password, pin = (string?)null, secondFactor = (string?)null };
        await R6aQa.CompleteOkAsync(s.Client, wo, right);
        Assert.Equal(1L, await R6aQa.CloseoutSignaturesAsync(fx, s.X.Org, wo, "completer"));
    }

    // ============================================================================ CR-2 one pre-resolution address window (F157)

    [Fact] // CR-2 / F157: a caller refused on the platform-only per-address window is not refused on a link that allows more, up to that link's own value
    public async Task CR_2_GivenAddressRefusedOnPlatformWindow_WhenLinkAllowsMore_ThenLinkCallsServedUpToItsValue()
    {
        var x = await RqQa.SetupAsync(fx, "g4cr-cr2a");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x, sink);
        await LinkRatesAsync(link.Id, perIp: 15, perLink: 1000);
        var c = new ApiClient(LimiterHost());
        c.Headers[R6.RemoteIpHeader] = RqQa.NextAddress();

        for (var i = 1; i <= 10; i++) Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{RqQa.Public}/intake/{RandomToken()}/form")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.GetAsync($"{RqQa.Public}/intake/{RandomToken()}/form")).StatusCode); // the platform window (10)

        for (var i = 1; i <= 15; i++)
        {
            var res = await c.GetAsync($"{RqQa.Public}/intake/{link.Token}/form");
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"link call {i} of the link's 15 per address: expected 200, got {(int)res.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.GetAsync($"{RqQa.Public}/intake/{link.Token}/form")).StatusCode); // the link's own value
    }

    [Fact] // CR-2 / F157: once the address has used up the pre-resolution window (every intake call counts in it), the next call does no link resolution
    public async Task CR_2_GivenPreResolutionWindowUsedUp_WhenAnotherTokenSent_ThenRefusedWithoutResolution()
    {
        var x = await RqQa.SetupAsync(fx, "g4cr-cr2b");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x, sink);
        await LinkRatesAsync(link.Id, perIp: 100, perLink: 1000); // the product maximum per address (Functional Spec Requests v1 section 6: 1 to 100)
        var host = LimiterHost();
        var cache = host.Services.GetRequiredService<IntakeLimitCache>();
        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = RqQa.NextAddress();

        for (var i = 1; i <= 100; i++)
        {
            var res = await c.GetAsync($"{RqQa.Public}/intake/{link.Token}/form");
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"link call {i} of 100: expected 200, got {(int)res.StatusCode}");
        }

        var before = Resolutions(cache);
        var refused = await c.GetAsync($"{RqQa.Public}/intake/{RandomToken()}/form");
        Assert.True(refused.StatusCode == HttpStatusCode.TooManyRequests, $"after the address used up its pre-resolution window: expected 429, got {(int)refused.StatusCode}");
        Assert.True(Resolutions(cache) == before, $"a refused call resolves no link: {before} resolutions before, {Resolutions(cache)} after");
    }

    // ============================================================================ CR-3 pruning keeps the shared windows (F158)

    [Fact] // CR-3 / F158: filling the window table past the cap with per-address windows never resets a used-up per-link or unresolved window
    public async Task CR_3_GivenTableFilledWithAddressWindows_WhenPruned_ThenSharedLinkWindowsKeepTheirCount()
    {
        const int Cap = 10;
        var hour = TimeSpan.FromHours(1);
        var w = new IntakeWindows();
        var link = IntakeWindows.Key("link", "ABCDEF", 2, hour);
        var unresolved = IntakeWindows.Key("link", "unresolved", 2, hour);
        foreach (var key in new[] { link, unresolved })
        {
            Assert.True(w.TryTake([key], Cap, out _));
            Assert.True(w.TryTake([key], Cap, out _));
            Assert.False(w.TryTake([key], Cap, out _), $"{key} is used up");
        }

        await Task.Delay(20); // the address windows start later than the shared windows (oldest-first pruning would pick the shared ones)
        for (var i = 0; i < Cap * 4; i++) Assert.True(w.TryTake([IntakeWindows.Key("ip", $"10.9.0.{i}", 5, hour)], Cap, out _));

        Assert.False(w.TryTake([link], Cap, out _), "the used-up link window keeps its count after pruning");
        Assert.False(w.TryTake([unresolved], Cap, out _), "the used-up unresolved window keeps its count after pruning");
        Assert.True(w.Count <= Cap + 2, $"the address windows are pruned to the cap: {w.Count} windows held");
    }

    // ============================================================================ CR-4 exports say which files were withheld (F159)

    [Fact] // CR-4 / F159: a whole-organization export lists a held file in files-withheld.json and counts it in the manifest and the audit; the bytes are not shipped; a clean file is shipped
    public async Task CR_4_GivenHeldFile_WhenOrganizationExported_ThenWithheldListedAndCounted()
    {
        var x = await WoQa.SetupAsync(fx, "g4cr-cr4");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", WoQa.NewWo(x, type: x.TypeRoutinePm));
        var held = FileIdOf(await R5bQa.CreatedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "held.jpg", "image/jpeg"), "attach the file to hold"));
        var clean = FileIdOf(await R5bQa.CreatedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "clean.jpg", "image/jpeg"), "attach a clean file"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", held));

        var exportId = await fx.RunAsync(x.Org, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(x.Admin, exportId);

        Assert.Contains(files.Keys, k => k.StartsWith($"files/{clean}_", StringComparison.Ordinal));
        Assert.DoesNotContain(files.Keys, k => k.StartsWith($"files/{held}_", StringComparison.Ordinal));
        Assert.True(files.ContainsKey("files-withheld.json"), "the export lists the withheld files: " + string.Join(", ", files.Keys.Where(k => !k.StartsWith("data/", StringComparison.Ordinal))));
        var withheld = JsonNode.Parse(Encoding.UTF8.GetString(files["files-withheld.json"]))!.AsArray();
        var entry = withheld.Single(e => (string?)e!["file_id"] == held.ToString())!;
        Assert.Equal("pending_scan", (string?)entry["scan_status"]);
        Assert.Equal("Waiting for the safety check", (string?)entry["reason"]);
        Assert.False(string.IsNullOrEmpty((string?)entry["name"]));
        Assert.DoesNotContain(withheld, e => (string?)e!["file_id"] == clean.ToString());

        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(files["manifest.json"]))!;
        Assert.Equal(1, (int?)manifest["files_withheld"]);
        var audited = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value->>'files_withheld', '') FROM audit.audit_event WHERE action = 'export.completed' AND entity_id = @e", ("e", exportId)));
        Assert.Equal("1", audited);
    }

    // ============================================================================ CR-5 a correct PIN resets the counter (F160)

    [Fact] // CR-5 / F160: wrong PIN, correct PIN, then wrong PIN threshold-1 times leaves the badge unlocked (the correct signature PIN reset the counter)
    public async Task CR_5_GivenWrongThenCorrectPin_WhenWrongAgainBelowThreshold_ThenBadgeNotLocked()
    {
        var s = await PinSignerAsync("g4cr-cr5", throttleCount: 50, signatureSteps: 3);
        var threshold = (int)await fx.CountAsync(s.X.Org, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");

        await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinWrong), (HttpStatusCode)422, CredentialInvalid, "first wrong PIN");
        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinOk), "correct PIN");
        Assert.Equal(0L, await BadgeFailuresAsync(s));

        for (var i = 1; i <= threshold - 1; i++)
        {
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[1], pin: PinWrong), (HttpStatusCode)422, CredentialInvalid, $"wrong PIN {i} after the reset");
        }

        Assert.Equal(0L, await BadgeFailuresAsync(s)); // review round 1 F164 (disclosed edit; was threshold - 1): the signature path presents no badge, so none is counted
        Assert.Equal("false", await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT (locked_until IS NOT NULL AND locked_until > now())::text FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", s.User))));
    }

    // ============================================================================ CR-6 one notice per window (F161)

    [Fact] // CR-6 / F161: threshold + 2 failed signing attempts in one window send the administrators one signature.failures notice, not one per failure
    public async Task CR_6_GivenFailuresPastNoticeCount_WhenInOneWindow_ThenOneNotice()
    {
        const int NoticeCount = 2;
        var s = await PinSignerAsync("g4cr-cr6", throttleCount: 50, noticeCount: NoticeCount);
        for (var i = 1; i <= NoticeCount + 2; i++)
        {
            if (i > 1) await Task.Delay(1100); // each failure in its own second (a key on the current second would dedupe them by accident)
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], credential: WrongPassword), (HttpStatusCode)422, CredentialInvalid, $"wrong password {i}");
        }

        Assert.Equal(NoticeCount + 2L, await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, s.Wo, s.User));
        Assert.Equal(1L, await R4bQa.NoticesToAsync(fx, s.X.Org, R4bQa.NoticeSignatureFailures, s.X.O.Org.AdminId));
    }

    // ============================================================================ helpers

    private static Guid FileIdOf(JsonObject a) => Guid.Parse((string)a["fileId"]!);

    private Task<long> BadgeFailuresAsync(PinSigner s) =>
        fx.CountAsync(s.X.Org, "SELECT failed_pin_attempts::bigint FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", s.User));

    /// <summary>Test set-up only: the link's own per-address and per-link hourly limits (superuser, triggers off).</summary>
    private Task<int> LinkRatesAsync(Guid link, int perIp, int perLink) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.intake_link SET rate_per_ip_hour = @i, rate_per_link_hour = @l WHERE id = @id", ("i", perIp), ("l", perLink), ("id", link));

    private static string RandomToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The cache's DB resolutions through its public "Resolutions" count (reflection, so this file compiles before it exists).</summary>
    private static long Resolutions(IntakeLimitCache cache)
    {
        var p = typeof(IntakeLimitCache).GetProperty("Resolutions", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(p is not null, "IntakeLimitCache exposes no resolution count (public long Resolutions)");
        return Convert.ToInt64(p!.GetValue(cache));
    }

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _limiterHost;

    /// <summary>An API host of its own (its own limiter singletons) that takes the client address from the R6 header.</summary>
    private WebApplicationFactory<Program> LimiterHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _limiterHost ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>()));
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private sealed record PinSigner(WoQa.Ctx X, Guid User, ApiClient Client, Guid Wo, Guid[] Steps);

    /// <summary>An Operator and Driver user with a badge (PIN 2580) and a custom role (view, execute, sign on all sites), signed in on a shared device.</summary>
    private async Task<PinSigner> PinSignerAsync(string key, int throttleCount, int noticeCount = 50, int signatureSteps = 1)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: throttleCount, throttleSeconds: 60, noticeCount: noticeCount);
        var email = $"g4cr.{Guid.NewGuid():N}"[..21] + $"@{x.O.Org.Code}.test";
        var user = await fx.OperatorAsync(x.Org, "Otto Operator " + Guid.NewGuid().ToString("N")[..4], email);
        await fx.PasswordAsync(x.Org, user);
        await R5Labels.IssueBadgeAsync(x.Admin, user, PinOk);
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA G4R signer {Guid.NewGuid():N}"[..28], description = "Gate 4 review QA signer", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.execute", "work_orders.sign", "checklists.view" }, rowVersion = (int?)null,
        }), "create signer role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Gate 4 review QA signer" }));
        var client = await SharedSessionAsync(x, email);

        var labels = Enumerable.Range(1, signatureSteps).Select(i => $"Operator sign-off {i}").ToArray();
        var (t, _) = await R4bQa.TemplateAsync(x, "G4R PIN sign-off", [R4aQa.Step("check", "Guard refitted"), .. labels.Select(l => R4aQa.Step("signature", l, meaning: "Completed"))]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, user);
        await WoQa.OkAsync(await R4bQa.StartAsync(x.Admin, wo), "start");
        var steps = new List<Guid>();
        foreach (var l in labels) steps.Add(await R4aQa.StepIdAsync(x.Admin, wo, l));
        return new PinSigner(x, user, client, wo, [.. steps]);
    }

    /// <summary>A password sign-in declared on a shared device (D5), through the first MFA enrolment.</summary>
    private async Task<ApiClient> SharedSessionAsync(WoQa.Ctx x, string email)
    {
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", R4bQa.SignInBody(x, email, fx.Password, shared: true)));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var stepMs = Totp.StepSeconds * 1000L;
        var into = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % stepMs;
        if (into > stepMs - 4000) await Task.Delay(TimeSpan.FromMilliseconds(stepMs - into + 500));
        var confirm = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm",
            new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) }));
        Assert.True((bool)confirm["signedIn"]!);
        return c;
    }
}
