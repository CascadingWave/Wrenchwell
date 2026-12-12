using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 review fix round 1 (orchestrator, 2026-11-04), red first (Developer). Contract:
/// Runs/Run3/work/dev_scratch/briefs/G4_review_round1_contract.md (F163-F165; F166 is the frontend spec review-round1.spec.ts).
/// Synthetic data only; every test uses its own organization key.
/// Assumptions: F163's "RecordAsync fails" is produced at the service level by an IAuditWriter decorator that throws on the
/// requests.contactmail.sent event (the record unit's audit write, so the unit rolls back), the same way CSE_9 used a fake sender.
/// F164's second badge is inserted by a superuser statement (test set-up only; the service keeps one live badge per person).
/// </summary>
public sealed class ReviewRound1Tests(TestDatabase fx)
{
    private const string PinOk = "2580";
    private const string PinWrong = "1357";
    private const string CredentialInvalid = "signature_credential_invalid";
    private const string SentEvent = "requests.contactmail.sent";

    // ============================================================================ F163 (1) contact mail: no second email after a record failure

    [Fact] // F163: the record unit fails twice, then succeeds (bounded retry): one email, the row is sent
    public async Task RR1_1_GivenRecordFailsTwice_WhenSenderRuns_ThenOneSendAndRowSent()
    {
        var (x, row) = await OneConfirmRowAsync("rr1-1a");
        var mailer = new CountingMailer();
        var audit = new FlakyAudit(failSent: 2);

        await RunContactMailAsync(mailer, audit, x.Org);

        Assert.Single(mailer.Sent);
        Assert.Equal(2, audit.Thrown);
        Assert.True(await SentAsync(x.Org, row), "the row is recorded sent once the record unit succeeds on a retry");
    }

    [Fact] // F163: the record unit fails on every attempt of cycle 1: cycle 2 sends nothing new, issues no new token, and records the row sent
    public async Task RR1_1_GivenRecordFailsThroughoutCycle1_WhenCycle2Runs_ThenNoSecondSendNoNewTokenRowSent()
    {
        var (x, row) = await OneConfirmRowAsync("rr1-1b");
        var mailer = new CountingMailer();
        var audit = new FlakyAudit(failSent: 1000);

        await RunContactMailAsync(mailer, audit, x.Org);
        Assert.Single(mailer.Sent);
        Assert.False(await SentAsync(x.Org, row), "set-up: the record unit failed on every attempt of cycle 1");
        var tokenAfterCycle1 = await ConfirmHashAsync(x.Org, row);

        audit.FailSent = 0;
        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await RunContactMailAsync(mailer, audit, x.Org);

        Assert.Single(mailer.Sent); // no second email
        Assert.True(await SentAsync(x.Org, row), "cycle 2 records the earlier hand-off as sent");
        Assert.Equal(tokenAfterCycle1, await ConfirmHashAsync(x.Org, row)); // no second token
        var token = RqQa.ConfirmTokenIn(mailer.Sent[0].Body);
        Assert.NotNull(token);
        await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx), token!), "the one mailed confirmation link works");
    }

    [Fact] // F163: a genuine SMTP failure is still retried (at least once): the next cycle sends again and the row is sent
    public async Task RR1_1_GivenSmtpFailure_WhenNextCycleRuns_ThenSentAgain()
    {
        var (x, row) = await OneConfirmRowAsync("rr1-1c");
        var mailer = new CountingMailer { FailFirst = 1 };
        var audit = new FlakyAudit(failSent: 0);

        await RunContactMailAsync(mailer, audit, x.Org);
        Assert.False(await SentAsync(x.Org, row), "an SMTP failure leaves the row due");
        await Tq.MakeContactMailDueAsync(fx, x.Org);
        await RunContactMailAsync(mailer, audit, x.Org);

        Assert.Equal(2, mailer.Calls);
        Assert.Single(mailer.Sent);
        Assert.True(await SentAsync(x.Org, row));
    }

    // ============================================================================ F164 (2) the badge that was not presented is never counted

    [Fact] // F164: a person with two live badges: wrong signature PINs, a correct one, then wrong ones again: neither badge is counted or locked and no AccountLocked notice
    public async Task RR1_2_GivenTwoBadges_WhenSignaturePinsFailAndSucceed_ThenNoBadgeLockedAndNoNotice()
    {
        var s = await PinSignerAsync("rr1-2");
        var threshold = (int)await fx.CountAsync(s.X.Org, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.badge_token (org_id, id, user_id, token_hash, pin_verifier, issued_at, created_by, updated_by)
            SELECT org_id, uuidv7(), user_id, sha256(convert_to(gen_random_uuid()::text, 'UTF8')), pin_verifier, now(), created_by, updated_by
            FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL
            """, ("u", s.User));
        Assert.Equal(2L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", s.User)));

        await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[1], pin: PinWrong), (HttpStatusCode)422, CredentialInvalid, "wrong PIN");
        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[0], pin: PinOk), "correct PIN");
        for (var i = 1; i <= threshold; i++)
        {
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Steps[1], pin: PinWrong), (HttpStatusCode)422, CredentialInvalid, $"wrong PIN {i} after the success");
        }

        Assert.Equal(0L, await fx.CountAsync(s.X.Org,
            "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL AND locked_until IS NOT NULL AND locked_until > now()", ("u", s.User)));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org,
            "SELECT coalesce(max(failed_pin_attempts), 0)::bigint FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", s.User)));
        Assert.Equal(0L, await R4bQa.NoticesToAsync(fx, s.X.Org, NotificationTypes.AccountLocked, s.X.O.Org.AdminId));
        Assert.Equal(threshold + 1L, await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, s.Wo, s.User)); // the person-level count still records every failure
    }

    // ============================================================================ F165 (3) readable-only exports carry no file ids

    [Fact] // F165: a readable-only export of an asset with a held document file has no files-withheld.json; readable.html names the withheld file without its id
    public async Task RR1_3_GivenHeldDocumentFile_WhenReadableOnlyExport_ThenNoWithheldJsonAndReadableNamesIt()
    {
        var (x, asset, file) = await AssetWithHeldDocumentAsync("rr1-3a");

        var files = await ExportAsync(x, asset, "readable");

        Assert.False(files.ContainsKey("files-withheld.json"), "a readable-only export ships no files-withheld.json: " + string.Join(", ", files.Keys));
        Assert.True(files.ContainsKey("readable.html"));
        var html = Encoding.UTF8.GetString(files["readable.html"]);
        var at = html.IndexOf("Files withheld", StringComparison.Ordinal);
        Assert.True(at >= 0, "readable.html has a Files withheld section");
        var end = html.IndexOf("<h2>", at + 1, StringComparison.Ordinal);
        var section = end > at ? html[at..end] : html[at..];
        Assert.Contains("manual.pdf", section, StringComparison.Ordinal);
        Assert.Contains("Waiting for the safety check", section, StringComparison.Ordinal);
        Assert.DoesNotContain(file.ToString(), section, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F165: an electronic export still has files-withheld.json with the held file
    public async Task RR1_3_GivenHeldDocumentFile_WhenElectronicExport_ThenWithheldJsonListed()
    {
        var (x, asset, file) = await AssetWithHeldDocumentAsync("rr1-3b");

        var files = await ExportAsync(x, asset, "electronic");

        Assert.True(files.ContainsKey("files-withheld.json"), "an electronic export lists the withheld files: " + string.Join(", ", files.Keys));
        var withheld = JsonNode.Parse(Encoding.UTF8.GetString(files["files-withheld.json"]))!.AsArray();
        Assert.Contains(withheld, e => (string?)e!["file_id"] == file.ToString());
        Assert.DoesNotContain(files.Keys, k => k.StartsWith($"files/{file}_", StringComparison.Ordinal));
    }

    // ============================================================================ helpers: F163

    private async Task<(Tq.Ctx X, Guid Row)> OneConfirmRowAsync(string key)
    {
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var request = (await Tq.PublicRequestAsync(fx, x, sink, link, description: "Dripping tap in the second floor kitchen", confirm: false)).Id;
        var row = Guid.Parse(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT id::text FROM app.contact_mail_outbox WHERE request_id = @r AND kind = 'confirm'", ("r", request))));
        await Tq.MakeContactMailDueAsync(fx, x.Org);
        return (x, row);
    }

    private async Task<bool> SentAsync(Guid org, Guid row) =>
        await fx.CountAsync(org, "SELECT count(*) FROM app.contact_mail_outbox WHERE id = @r AND sent_at IS NOT NULL", ("r", row)) == 1;

    private Task<string> ConfirmHashAsync(Guid org, Guid row) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
        SELECT coalesce(encode(c.confirm_token_hash, 'hex'), '') FROM app.contact_mail_outbox m JOIN app.request_contact c ON c.id = m.contact_id WHERE m.id = @r
        """, ("r", row)));

    /// <summary>The R3a job (ContactMailJobs.RunForOrganizationAsync) from a provider whose mailer and audit writer are the test's.</summary>
    private static async Task RunContactMailAsync(IContactMailer mailer, FlakyAudit audit, Guid org)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-rr1-mail");
        Assert.True(problems.Count == 0, "Missing settings: " + string.Join(", ", problems));
        services.AddSingleton(mailer);
        services.AddSingleton(audit);
        services.AddScoped<IAuditWriter>(sp => new FlakyAuditWriter(
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), sp.GetRequiredService<IClock>()), sp.GetRequiredService<FlakyAudit>()));
        await using var sp = services.BuildServiceProvider();
        var type = typeof(ContactMailJobs);
        var run = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)])!;
        await using var scope = sp.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
        await (Task)run.Invoke(job, [org, CancellationToken.None])!;
    }

    /// <summary>Counts every send; the first <see cref="FailFirst"/> calls answer an SMTP failure.</summary>
    private sealed class CountingMailer : IContactMailer
    {
        private int _calls;

        public int FailFirst { get; init; }

        public int Calls => _calls;

        public List<ContactMail> Sent { get; } = [];

        public Task<string> SendAsync(ContactMail mail, CancellationToken ct = default)
        {
            var n = Interlocked.Increment(ref _calls);
            if (n <= FailFirst) return Task.FromResult("failed");
            lock (Sent) Sent.Add(mail);
            return Task.FromResult("sent");
        }
    }

    /// <summary>How many requests.contactmail.sent audit writes still fail, and how many did.</summary>
    private sealed class FlakyAudit(int failSent)
    {
        private int _thrown;

        public int FailSent { get; set; } = failSent;

        public int Thrown => _thrown;

        public bool ShouldThrow()
        {
            lock (this)
            {
                if (FailSent <= 0) return false;
                FailSent--;
                _thrown++;
                return true;
            }
        }
    }

    private sealed class FlakyAuditWriter(IAuditWriter inner, FlakyAudit state) : IAuditWriter
    {
        public Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default) =>
            entry.Action == SentEvent && state.ShouldThrow() ? throw new InvalidOperationException("QA: the record unit failed") : inner.WriteAsync(entry, ct);
    }

    // ============================================================================ helpers: F165

    private async Task<(WoQa.Ctx X, Guid Asset, Guid File)> AssetWithHeldDocumentAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var asset = x.SafetyAsset;
        await R5Records.AddDocumentAsync(x.Admin, asset, await fx.CategoryAsync(x.Org), "Pump manual");
        var file = Guid.Parse(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT r.file_object_id::text FROM app.document_revision r JOIN app.document d ON d.id = r.document_id WHERE d.asset_id = @a ORDER BY r.created_at DESC LIMIT 1
            """, ("a", asset))));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", file));
        return (x, asset, file);
    }

    private static async Task<Dictionary<string, byte[]>> ExportAsync(WoQa.Ctx x, Guid asset, string format)
    {
        var export = await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { format } }));
        return await R2.DownloadExportAsync(x.Admin, Guid.Parse((string)export["id"]!));
    }

    // ============================================================================ helpers: F164 (the Gate 4 PIN signer)

    private sealed record PinSigner(WoQa.Ctx X, Guid User, ApiClient Client, Guid Wo, Guid[] Steps);

    private async Task<PinSigner> PinSignerAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 50, throttleSeconds: 60, noticeCount: 50);
        var email = $"rr1.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        var user = await fx.OperatorAsync(x.Org, "Ola Operator " + Guid.NewGuid().ToString("N")[..4], email);
        await fx.PasswordAsync(x.Org, user);
        await R5Labels.IssueBadgeAsync(x.Admin, user, PinOk);
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA RR1 signer {Guid.NewGuid():N}"[..28], description = "Review round 1 QA signer", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.execute", "work_orders.sign", "checklists.view" }, rowVersion = (int?)null,
        }), "create signer role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Review round 1 QA signer" }));
        var client = await SharedSessionAsync(x, email);

        string[] labels = ["Operator sign-off 1", "Operator sign-off 2"];
        var (t, _) = await R4bQa.TemplateAsync(x, "RR1 PIN sign-off", [R4aQa.Step("check", "Guard refitted"), .. labels.Select(l => R4aQa.Step("signature", l, meaning: "Completed"))]);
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
