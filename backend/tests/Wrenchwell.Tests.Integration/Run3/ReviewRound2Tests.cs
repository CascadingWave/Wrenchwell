using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 review fix round 2 of 2 (orchestrator, 2026-11-04), red first (Developer). Contract:
/// Runs/Run3/work/dev_scratch/briefs/G4_review_round2_contract.md (F167, F168; F169 is a rename in Gate4SecurityFixTests).
/// Synthetic data only; every test uses its own organization key.
/// Assumptions: F167's defaults are rule data signature.pin_failures_suspend_count = 10 within signature.pin_failures_suspend_hours = 24
/// (the platform values; the test organization's own workorders.signature version does not carry these keys, so they fall back);
/// the refusal is 403 signature_pin_suspended. Failures older than the window are made by moving this person's own attempt_failed
/// events back 25 hours with a superuser statement (test set-up only; the fixtures have no test clock).
/// </summary>
public sealed class ReviewRound2Tests(TestDatabase fx)
{
    private const string PinOk = "2580";
    private const string PinWrong = "1357";
    private const string CredentialInvalid = "signature_credential_invalid";
    private const string PinSuspended = "signature_pin_suspended";
    private const string PinSuspendedEvent = "workorders.signature.pin_suspended";
    private const int SuspendCount = 10;

    // ============================================================================ F167 (1) person-level PIN suspension

    [Fact] // F167: ten wrong signature PINs pause the PIN method: the 11th attempt, even with the right PIN, is refused; the password still signs; one pin_suspended event and one notice; no badge locked
    public async Task RR2_1_GivenTenWrongPins_WhenEleventhPinAttempt_ThenPinSuspendedPasswordSignsOneEventOneNotice()
    {
        var s = await PinSignerAsync("rr2-1a");
        await WrongPinsAsync(s, SuspendCount);

        var res = await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinOk);
        await WoQa.RefusedAsync(res, HttpStatusCode.Forbidden, PinSuspended, "the right PIN after ten wrong PINs");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, s.X.Org, s.Steps[0]));

        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], credential: fx.Password), "the password path still signs");

        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", PinSuspendedEvent), ("u", s.User)));
        Assert.Equal(1L, await R4bQa.NoticesToAsync(fx, s.X.Org, R4bQa.NoticeSignatureFailures, s.X.O.Org.AdminId));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org,
            "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND locked_until IS NOT NULL AND locked_until > now()", ("u", s.User)));
    }

    [Fact] // F167: nine wrong signature PINs (below the count), then the right PIN: it signs
    public async Task RR2_1_GivenNineWrongPins_WhenRightPin_ThenSigns()
    {
        var s = await PinSignerAsync("rr2-1b");
        await WrongPinsAsync(s, SuspendCount - 1);

        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinOk), "the right PIN below the suspension count");
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", PinSuspendedEvent), ("u", s.User)));
    }

    [Fact] // F167: wrong PINs older than the window do not count: after ten failures moved 25 hours back, the right PIN signs
    public async Task RR2_1_GivenTenWrongPinsOlderThanWindow_WhenRightPin_ThenSigns()
    {
        var s = await PinSignerAsync("rr2-1c");
        await WrongPinsAsync(s, SuspendCount);
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE audit.audit_event SET occurred_at = occurred_at - interval '25 hours' WHERE org_id = @o AND actor_id = @u AND action IN (@f, @s)",
            ("o", s.X.Org), ("u", s.User), ("f", R4bQa.AttemptFailed), ("s", PinSuspendedEvent));

        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinOk), "the right PIN once the failures are outside the window");
    }

    // ============================================================================ F168 (2) readable-only organization export

    [Fact] // F168: a whole-organization export with the readable format only (no readable.html is made for it) still lists the held file in files-withheld.json
    public async Task RR2_2_GivenHeldFile_WhenTenantFullReadableOnly_ThenWithheldJsonListsIt()
    {
        var x = await WoQa.SetupAsync(fx, "rr2-2");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", WoQa.NewWo(x, type: x.TypeRoutinePm));
        var held = Guid.Parse((string)(await R5bQa.CreatedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "held.jpg", "image/jpeg"), "attach"))["fileId"]!);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", held));

        var exportId = await fx.RunAsync(x.Org, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["readable"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(x.Admin, exportId);

        Assert.False(files.ContainsKey("readable.html"), "set-up: the organization export makes no readable.html");
        Assert.True(files.ContainsKey("files-withheld.json"), "the withheld files are listed somewhere: " + string.Join(", ", files.Keys.Where(k => !k.StartsWith("data/", StringComparison.Ordinal))));
        var withheld = JsonNode.Parse(Encoding.UTF8.GetString(files["files-withheld.json"]))!.AsArray();
        Assert.Contains(withheld, e => (string?)e!["file_id"] == held.ToString());
    }

    // ============================================================================ helpers

    private async Task WrongPinsAsync(PinSigner s, int n)
    {
        for (var i = 1; i <= n; i++)
        {
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[1], pin: PinWrong), (HttpStatusCode)422, CredentialInvalid, $"wrong PIN {i} of {n}");
        }
    }

    private sealed record PinSigner(WoQa.Ctx X, Guid User, ApiClient Client, Guid Wo, Guid[] Steps);

    /// <summary>The Gate 4 PIN signer: Operator and Driver with a badge (PIN 2580), a custom role (view, execute, sign), signed in on a shared device; throttle and notice counts high.</summary>
    private async Task<PinSigner> PinSignerAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 50, throttleSeconds: 60, noticeCount: 50);
        var email = $"rr2.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        var user = await fx.OperatorAsync(x.Org, "Oren Operator " + Guid.NewGuid().ToString("N")[..4], email);
        await fx.PasswordAsync(x.Org, user);
        await R5Labels.IssueBadgeAsync(x.Admin, user, PinOk);
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA RR2 signer {Guid.NewGuid():N}"[..28], description = "Review round 2 QA signer", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.execute", "work_orders.sign", "checklists.view" }, rowVersion = (int?)null,
        }), "create signer role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Review round 2 QA signer" }));
        var client = await SharedSessionAsync(x, email);

        string[] labels = ["Operator sign-off 1", "Operator sign-off 2"];
        var (t, _) = await R4bQa.TemplateAsync(x, "RR2 PIN sign-off", [R4aQa.Step("check", "Guard refitted"), .. labels.Select(l => R4aQa.Step("signature", l, meaning: "Completed"))]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, user);
        await WoQa.OkAsync(await R4bQa.StartAsync(x.Admin, wo), "start");
        var steps = new List<Guid>();
        foreach (var l in labels) steps.Add(await R4aQa.StepIdAsync(x.Admin, wo, l));
        return new PinSigner(x, user, client, wo, [.. steps]);
    }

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
