using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 Gate 4 self-close code review round 1 (review of 6cf9645), QA qa21, red first. CR1_n is the n-th finding of the review list. Each
/// test owns its organization; rows are planted by SQL as the superuser (setup only); synthetic data only. The Developer's chosen behaviour:
/// - 2: a cancel racing the queued export job. Seam (deterministic): the host's IClock is replaced by <see cref="HoldClock"/>, which blocks
///   ONE armed call (matched on the call stack, and for the job on an AsyncLocal flag) until the test releases it. (a) the cancel is held
///   at its clock read (after it read the request and the job as queued, before it writes) while the job runs to the end: the cancel then
///   answers 409 export_not_cancellable (never 412/500) and the request stays ready with no reporting.export.cancelled; a fix that makes the
///   cancel win instead (the job blocked behind it) is accepted when the final state is a clean cancel. (b) the job is held at its claim
///   (OrganizationJobs.SetStatusAsync "running", after it read the job row as queued) while the cancel completes: the job then does
///   nothing and records no failure: the runner does not throw, the request stays cancelled, the job row stays cancelled, no
///   reporting.export.failed, no reporting.export.created, no file.
/// - 4: a closed location (LocationNode.Status closed; the statuses are active and closed) previewed or printed answers 404 like a
///   missing id and nothing is audited; sibling: an active one prints.
/// - 6: a redacted import column (vendors tax_id) MAPPED to another template column (notes) is still masked in the staged raw values and
///   the error file; sibling: the unmapped tax_id masked as today.
/// - 8: ExportPlan.StreamAsync with commit:false and rules: after the rows are enumerated, current_setting('statement_timeout') and the
///   DbContext command timeout are back to their values before; sibling: commit:true applies the rule's timeout during the read.
/// - 9: POST /asset-classes/library/add with an unknown code longer than 100 characters answers 422 and writes no audit row; sibling: an
///   unknown code of 100 characters or a short one is skipped unknown_code as today.
/// - 10: a Production host with Notifications:PublicBaseUrl " " or "wrenchwell" behaves like an unset one: anonymous confirm and submit
///   answer 503 public_base_url_not_configured before a token is consumed or a request stored; sibling: an absolute https URL confirms.
/// </summary>
public sealed class CrR1Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    // ================================================================================================ 2 cancel racing the queued job

    /// <summary>A clock that blocks ONE armed call (stack predicate, optionally only on the flagged async flow) until released.</summary>
    private sealed class HoldClock : IClock
    {
        public static readonly AsyncLocal<bool> Flag = new();

        private readonly SystemClock _inner = new();
        private readonly ManualResetEventSlim _reached = new(false);
        private readonly ManualResetEventSlim _release = new(false);
        private Func<string, bool>? _when;
        private bool _flagged;
        private int _fired;

        public void Arm(Func<string, bool> when, bool flagged)
        {
            _flagged = flagged;
            Volatile.Write(ref _when, when);
        }

        public bool WaitReached(TimeSpan t) => _reached.Wait(t);

        public void Release() => _release.Set();

        public DateTimeOffset UtcNow
        {
            get
            {
                var when = Volatile.Read(ref _when);
                if (when is not null && Volatile.Read(ref _fired) == 0 && (!_flagged || Flag.Value) && when(Environment.StackTrace)
                    && Interlocked.Exchange(ref _fired, 1) == 0)
                {
                    _reached.Set();
                    _release.Wait(TimeSpan.FromSeconds(60));
                }

                return _inner.UtcNow;
            }
        }
    }

    private WebApplicationFactory<Program> ClockHost(HoldClock clock)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(clock)));
    }

    private sealed record Queued(Rpt.Ctx C, ApiClient Admin, Guid Request, Guid Job);

    private async Task<Queued> QueuedAsync(WebApplicationFactory<Program> host, string key)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30));
        var admin = c.Admin.Clone(host);
        var report = await R3Fix.SaveOkAsync(admin, "Stock cr1 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var res = await Onb.OpPostAsync(admin, Onb.ReportExports, new { savedReportId = report });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, $"queued export request: 202, got {(int)res.StatusCode}: {text}");
        var id = Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["id"]!);
        var job = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT background_job_id FROM app.report_export_request WHERE id = @i", ("i", id)));
        return new Queued(c, admin, id, job);
    }

    private static Task RunJobsAsync(WebApplicationFactory<Program> host, Guid org, bool flagged) => Task.Run(async () =>
    {
        HoldClock.Flag.Value = flagged;
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().RunQueuedAsync(org, CancellationToken.None);
    });

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    private Task<string> JobRowAsync(Guid org, Guid job) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT status || '|' || coalesce(failure_detail, '-') FROM app.background_job_record WHERE id = @j", ("j", job)));

    [Fact] // CR1 2a: the cancel read the request and job as queued and is held before it writes; the job runs to the end meanwhile; the cancel then answers 409 export_not_cancellable (never 412 or 500) and the request stays ready; or, when a fix makes the cancel win, a clean cancel (200, cancelled, no file, no failure) (RED today: 412 concurrency, the row version moved)
    public async Task CR1_2_GivenCancelHeldAfterItsReads_WhenJobFinishesFirst_Then409NotCancellableNever500()
    {
        var clock = new HoldClock();
        await using var host = ClockHost(clock);
        var q = await QueuedAsync(host, "r7cr1-2a");
        var seq = await Onb.SeqAsync(fx, q.C.Org);
        clock.Arm(st => st.Contains("ReportExportRequestService", StringComparison.Ordinal) && st.Contains("CancelAsync", StringComparison.Ordinal), flagged: false);

        var cancel = Task.Run(() => Onb.OpPostAsync(q.Admin, $"{Onb.ReportExports}/{q.Request}/cancel", new { }));
        Assert.True(clock.WaitReached(TimeSpan.FromSeconds(30)), "setup: the cancel reached its clock read (after its reads, before its writes)");
        var job = RunJobsAsync(host, q.C.Org, flagged: false);
        await Task.WhenAny(job, Task.Delay(TimeSpan.FromSeconds(10))); // the job runs to the end, or (a fix) waits behind the cancel
        clock.Release();
        var res = await cancel;
        await job;

        var body = await res.Content.ReadAsStringAsync();
        var row = await RequestRowAsync(q.C.Org, q.Request);
        var failed = await Onb.AuditSinceAsync(fx, q.C.Org, "reporting.export.failed", seq);
        var cancelled = await Onb.AuditSinceAsync(fx, q.C.Org, "reporting.export.cancelled", seq);
        var state = $"cancel {(int)res.StatusCode} {Trim(body)}; request {row}; job {await JobRowAsync(q.C.Org, q.Job)}; failed events {failed}; cancelled events {cancelled}";
        Assert.True((int)res.StatusCode is 409 or 200, "the cancel racing the job answers 409 export_not_cancellable (or 200 when it won), never 412 or 500: " + state);
        if ((int)res.StatusCode == 409)
        {
            Assert.True(R3Fix.HasCode(body, "export_not_cancellable"), "409 export_not_cancellable: " + state);
            Assert.True(row.StartsWith("ready|-|", StringComparison.Ordinal), "the job's result stands: the request is ready with its file: " + state);
            Assert.Equal(0L, cancelled);
        }
        else
        {
            Assert.True(row == "cancelled|-|-", "the cancel won: the request is cancelled with no file: " + state);
            Assert.Equal(0L, failed);
        }
    }

    [Fact] // CR1 2b: the job read its job row as queued and is held at its claim (SetStatusAsync running); the cancel completes meanwhile (200); the job then does nothing and records no failure: the runner does not throw, the request and the job stay cancelled, no reporting.export.failed or .created, no file (RED today: the claim's UPDATE hits the moved row version, DbUpdateConcurrencyException escapes RunQueuedAsync)
    public async Task CR1_2_GivenJobHeldAtItsClaim_WhenCancelWins_ThenJobDoesNothingAndRecordsNoFailure()
    {
        var clock = new HoldClock();
        await using var host = ClockHost(clock);
        var q = await QueuedAsync(host, "r7cr1-2b");
        var seq = await Onb.SeqAsync(fx, q.C.Org);
        // Developer (disclosed seam edit): the fix moved the claim into OrganizationJobs.ClaimAsync (the clock read after the queued check)
        clock.Arm(st => st.Contains("OrganizationJobs", StringComparison.Ordinal) && (st.Contains("ClaimAsync", StringComparison.Ordinal) || st.Contains("SetStatusAsync", StringComparison.Ordinal)), flagged: true);

        var job = RunJobsAsync(host, q.C.Org, flagged: true);
        Assert.True(clock.WaitReached(TimeSpan.FromSeconds(30)), "setup: the job reached its claim (job row read as queued, not yet written)");
        var res = await Onb.OpPostAsync(q.Admin, $"{Onb.ReportExports}/{q.Request}/cancel", new { });
        var body = await res.Content.ReadAsStringAsync();
        clock.Release();
        Exception? thrown = null;
        try
        {
            await job;
        }
        catch (Exception e)
        {
            thrown = e;
        }

        var row = await RequestRowAsync(q.C.Org, q.Request);
        var jobRow = await JobRowAsync(q.C.Org, q.Job);
        var failed = await Onb.AuditSinceAsync(fx, q.C.Org, "reporting.export.failed", seq);
        var created = await Onb.AuditSinceAsync(fx, q.C.Org, "reporting.export.created", seq);
        var state = $"cancel {(int)res.StatusCode} {Trim(body)}; request {row}; job {Trim(jobRow)}; failed events {failed}; created events {created}; runner threw {thrown?.GetType().Name ?? "nothing"}";
        Assert.True(res.IsSuccessStatusCode, "setup: the cancel completes while the job is held before its claim: " + state);
        Assert.True(thrown is null, "the job runner does not throw when the cancel won: " + state);
        Assert.True(row == "cancelled|-|-", "the request stays cancelled with no file: " + state);
        Assert.True(jobRow.StartsWith("cancelled|", StringComparison.Ordinal), "the job does nothing: its row stays cancelled (no failed, no succeeded): " + state);
        Assert.Equal(0L, failed);
        Assert.Equal(0L, created);
    }

    // ================================================================================================ 4 location labels of a closed location

    private sealed record LabelFx(Guid Org, ApiClient Admin, Guid Active, Guid Closed, Guid Qr);

    private async Task<LabelFx> LabelSetupAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key + "-" + G6());
        var admin = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, o.Org.AdminEmail, fx.Password);
        var org = o.Org.OrgId;
        var active = await fx.LocationAsync(org, o.Org.SiteId, "Room open " + Onb.Hex(4));
        var closed = await fx.LocationAsync(org, o.Org.SiteId, "Room closed " + Onb.Hex(4), status: "closed"); // setup: a closed location
        var qr = await R5Labels.FormatIdAsync(admin, "label_printer", "qr");
        return new LabelFx(org, admin, active, closed, qr);
    }

    private static Task<HttpResponseMessage> PreviewAsync(ApiClient c, IEnumerable<Guid> ids, Guid format) =>
        c.PostAsync($"{Onb.LocationLabels}/preview", new { locationIds = ids.ToArray(), formatId = format });

    private static Task<HttpResponseMessage> PrintAsync(ApiClient c, IEnumerable<Guid> ids, Guid format) =>
        c.PostAsync($"{Onb.LocationLabels}/print", new { locationIds = ids.ToArray(), formatId = format, copies = 1, output = "html" });

    [Fact] // CR1 4: a closed location, alone or with an active one, previewed or printed answers 404 like a missing id; nothing audited (RED today: 200, a label rendered and labels.location.printed written)
    public async Task CR1_4_GivenClosedLocation_WhenPreviewedOrPrinted_Then404LikeMissing()
    {
        var f = await LabelSetupAsync("r7cr1-4");
        var seq = await Onb.SeqAsync(fx, f.Org);

        await Onb.StatusAsync(await PreviewAsync(f.Admin, [f.Closed], f.Qr), HttpStatusCode.NotFound, "preview of a closed location");
        await Onb.StatusAsync(await PreviewAsync(f.Admin, [f.Active, f.Closed], f.Qr), HttpStatusCode.NotFound, "preview of an active and a closed location");
        await Onb.StatusAsync(await PrintAsync(f.Admin, [f.Closed], f.Qr), HttpStatusCode.NotFound, "print of a closed location");
        await Onb.StatusAsync(await PrintAsync(f.Admin, [f.Active, f.Closed], f.Qr), HttpStatusCode.NotFound, "print of an active and a closed location");

        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, f.Org, "labels.location.printed", seq));
    }

    [Fact] // CR1 4 sibling: the active location of the same organization previews and prints (200, one labels.location.printed)
    public async Task CR1_4_GivenActiveLocation_WhenPreviewedAndPrinted_Then200()
    {
        var f = await LabelSetupAsync("r7cr1-4s");
        var seq = await Onb.SeqAsync(fx, f.Org);

        await Onb.OkAsync(await PreviewAsync(f.Admin, [f.Active], f.Qr), "preview of an active location");
        await Onb.OkAsync(await PrintAsync(f.Admin, [f.Active], f.Qr), "print of an active location");

        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, f.Org, "labels.location.printed", seq));
    }

    // ================================================================================================ 6 a redacted column mapped elsewhere

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string kind, string csv, Dictionary<string, string>? map) =>
        c.PostAsync(Onb.ImportsPath, map is null
            ? (object)new { kind, fileName = "vendors-cr1.csv", contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(csv)) }
            : new { kind, fileName = "vendors-cr1.csv", contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(csv)), columnMap = map });

    private static async Task AssertMaskedAsync(ApiClient admin, Guid batch, string good, string bad, string what)
    {
        var staged = string.Join("\n", (await R5Imports.RowsAsync(admin, batch)).Select(r => Onb.Text(r["rawValues"])));
        Assert.DoesNotContain(good, staged, StringComparison.Ordinal);
        Assert.DoesNotContain(bad, staged, StringComparison.Ordinal);
        Assert.True(staged.Contains("(hidden)", StringComparison.Ordinal), $"{what}: the staged tax ids show (hidden): {Trim(staged)}");

        await R5Imports.CommitAsync(admin, batch, skip: true);
        var error = await admin.GetAsync($"{Onb.ImportsPath}/{batch}/error-file");
        var text = await Onb.BodyAsync(error);
        Assert.True(error.StatusCode == HttpStatusCode.OK, $"{what}: error file: {(int)error.StatusCode} {Trim(text)}");
        Assert.DoesNotContain(bad, text, StringComparison.Ordinal);
        Assert.True(text.Contains("(hidden)", StringComparison.Ordinal), $"{what}: the error file shows (hidden): {Trim(text)}");
    }

    [Fact] // CR1 6: a vendors file with a tax_id header MAPPED to notes: the tax ids are masked in the staged raw values and the error file (RED today: redaction is found on the mapped header, notes, so the values are staged and written unmasked)
    public async Task CR1_6_GivenRedactedColumnMappedToAnother_WhenStagedAndErrorFileRead_ThenStillMasked()
    {
        var (_, admin) = await Onb.OrgAsync(fx, "r7cr1-6-" + G6());
        var tag = Onb.Hex(6);
        var (good, bad) = ($"12-34{tag[..4]}", $"98-76{tag[..4]}");
        var csv = Onb.Csv("vendor_name,tax_id,payment_terms", $"Valley Supply {tag},{good},Net 30", $"X,{bad},Net 30");
        var map = new Dictionary<string, string> { ["vendor_name"] = "vendor_name", ["tax_id"] = "notes", ["payment_terms"] = "payment_terms" };

        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "vendors", csv, map)));

        await AssertMaskedAsync(admin, batch, good, bad, "tax_id mapped to notes");
    }

    [Fact] // CR1 6 sibling: the same file without a map (tax_id read as tax_id): masked as today
    public async Task CR1_6_GivenRedactedColumnUnmapped_WhenStagedAndErrorFileRead_ThenMasked()
    {
        var (_, admin) = await Onb.OrgAsync(fx, "r7cr1-6s-" + G6());
        var tag = Onb.Hex(6);
        var (good, bad) = ($"12-34{tag[..4]}", $"98-76{tag[..4]}");
        var csv = Onb.Csv("vendor_name,tax_id,payment_terms", $"Valley Supply {tag},{good},Net 30", $"X,{bad},Net 30");

        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "vendors", csv, null)));

        await AssertMaskedAsync(admin, batch, good, bad, "tax_id unmapped");
    }

    // ================================================================================================ 8 the export timeout ends with the read

    private sealed record Timeouts(string Before, int? BeforeCommand, string? During, int? DuringCommand, string After, int? AfterCommand);

    private async Task<Timeouts> StreamTimeoutsAsync(string key, bool commit)
    {
        var (o, _) = await Onb.OrgAsync(fx, key + "-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "reporting.query", ("timeout_seconds", 17)); // setup: a known export timeout
        return await fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var rules = sp.GetRequiredService<RuleLookup>();
            async Task<string> SettingAsync() => await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync();
            var before = await SettingAsync();
            var beforeCmd = db.Database.GetCommandTimeout();
            string? during = null;
            int? duringCmd = null;

            async IAsyncEnumerable<IReadOnlyList<object?>> Rows()
            {
                during = await SettingAsync();
                duringCmd = db.Database.GetCommandTimeout();
                yield return new object?[] { "one" };
                yield return new object?[] { "two" };
            }

            var stream = await ExportPlan.StreamAsync(db, "cr1-8.csv", ["c"], Rows(), CancellationToken.None, rules: rules, commit: commit);
            var n = 0;
            await foreach (var _ in stream.Rows) n++;
            Assert.Equal(2, n);
            return new Timeouts(before, beforeCmd, during, duringCmd, await SettingAsync(), db.Database.GetCommandTimeout());
        });
    }

    [Fact] // CR1 8: commit:false with rules (a scheduled delivery, the queued job): the rule's 17 s applies while the rows are read; afterwards the transaction's statement_timeout and the command timeout are back to their values before (RED today: both stay on the caller's unit of work)
    public async Task CR1_8_GivenCommitFalseWithRules_WhenRowsEnumerated_ThenTimeoutsRestored()
    {
        var t = await StreamTimeoutsAsync("r7cr1-8", commit: false);
        var state = t.ToString();

        Assert.True(t.During == "17s", "setup: the rule's statement timeout applies while the rows are read: " + state);
        Assert.True(t.Before != "17s", "setup: the timeout before differs from the rule's: " + state);
        Assert.True(t.After == t.Before, "after the rows, statement_timeout is back to its value before: " + state);
        Assert.True(t.AfterCommand == t.BeforeCommand, "after the rows, the command timeout is back to its value before: " + state);
    }

    [Fact] // CR1 8 sibling: commit:true with rules: the rule's 17 s applies while the rows are read (unchanged)
    public async Task CR1_8_GivenCommitTrueWithRules_WhenRowsEnumerated_ThenRuleTimeoutDuringTheRead()
    {
        var t = await StreamTimeoutsAsync("r7cr1-8s", commit: true);

        Assert.True(t.During == "17s" && t.DuringCommand == 17 + 5, "the rule's statement timeout (and the command timeout with its grace) apply during the read: " + t);
    }

    // ================================================================================================ 9 class library codes are bounded

    private static Task<HttpResponseMessage> LibraryAddAsync(ApiClient c, string[] codes) => Onb.OpPostAsync(c, $"{Onb.Library}/add", new { codes });

    [Fact] // CR1 9: an unknown code of 101 characters answers 422 and writes no audit row (RED today: 200, skipped unknown_code, the code copied into catalog.assetclass.library_added)
    public async Task CR1_9_GivenUnknownCodeOver100Characters_WhenAdded_Then422AndNoAuditRow()
    {
        var (o, admin) = await Onb.OrgAsync(fx, "r7cr1-9-" + G6());
        var org = o.Org.OrgId;
        var code = "QA" + new string('X', 99);
        var seq = await Onb.SeqAsync(fx, org);

        var res = await LibraryAddAsync(admin, [code]);

        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"a code longer than 100 characters: 422, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s", ("s", seq)));
    }

    [Theory] // CR1 9 sibling: an unknown code of 100 characters, or a short one, is skipped unknown_code as today with one library_added event
    [InlineData(100)]
    [InlineData(12)]
    public async Task CR1_9_GivenUnknownCodeWithinBound_WhenAdded_ThenSkippedUnknownCode(int length)
    {
        var (o, admin) = await Onb.OrgAsync(fx, $"r7cr1-9s{length}-" + G6());
        var org = o.Org.OrgId;
        var code = "QA" + new string('Y', length - 2);
        var seq = await Onb.SeqAsync(fx, org);

        var result = await Onb.OkAsync(await LibraryAddAsync(admin, [code]), $"unknown code of {length} characters");

        var skipped = Onb.Objects(result["skipped"]).ToDictionary(x => Onb.S(x, "code")!, x => Onb.S(x, "reason"));
        Assert.Equal("unknown_code", skipped[code]);
        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, org, "catalog.assetclass.library_added", seq));
    }

    // ================================================================================================ 10 a public base that is no absolute URL

    private const string NotConfiguredCode = "public_base_url_not_configured";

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

    private WebApplicationFactory<Program> ProdHost(string publicBase)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Notifications:PublicBaseUrl", publicBase);
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Notifications:PublicBaseUrl"] = publicBase }));
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
        });
    }

    [Theory] // CR1 10: a Production host whose Notifications:PublicBaseUrl is whitespace or relative: confirming an awaiting request answers 503 public_base_url_not_configured; the request stays awaiting confirmation (the token is not consumed) (RED today: 200, the request confirmed and a broken status link mailed)
    [InlineData(" ")]
    [InlineData("wrenchwell")]
    public async Task CR1_10_GivenPublicBaseNotAbsolute_WhenAnonymousConfirm_Then503AndTokenNotConsumed(string publicBase)
    {
        var x = await Tq.SetupAsync(fx, "r7cr1-10c-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false); // submitted on the Development host
        var token = await fx.ConfirmTokenAsync(x.Org, sink, k.Email);
        await using var host = ProdHost(publicBase);
        Assert.Equal(publicBase, host.Services.GetRequiredService<IConfiguration>()["Notifications:PublicBaseUrl"]); // setup: the host carries the value

        var res = await RqQa.ConfirmAsync(RqQa.PublicClient(fx, host), token);

        await WoQa.RefusedAsync(res, HttpStatusCode.ServiceUnavailable, NotConfiguredCode, $"anonymous confirm with PublicBaseUrl \"{publicBase}\" (Production)");
        Assert.Equal("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, k.Id));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.confirmed' AND entity_id = @e", ("e", k.Id)));
    }

    [Theory] // CR1 10: the same hosts: the anonymous submit answers 503 public_base_url_not_configured and stores no request (RED today: 201, a confirm link mailed relative to the bad base)
    [InlineData(" ")]
    [InlineData("wrenchwell")]
    public async Task CR1_10_GivenPublicBaseNotAbsolute_WhenAnonymousSubmit_Then503AndNothingStored(string publicBase)
    {
        var x = await Tq.SetupAsync(fx, "r7cr1-10s-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        await using var host = ProdHost(publicBase);
        var c = RqQa.PublicClient(fx, host);
        var f = await RqQa.FormAsync(c, link.Token);
        var requests = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request");

        var res = await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, RqQa.Email("cr110")));

        await WoQa.RefusedAsync(res, HttpStatusCode.ServiceUnavailable, NotConfiguredCode, $"anonymous submit with PublicBaseUrl \"{publicBase}\" (Production)");
        Assert.Equal(requests, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request"));
    }

    [Fact] // CR1 10 sibling: a Production host with an absolute https PublicBaseUrl confirms (200, the request leaves awaiting confirmation)
    public async Task CR1_10_GivenAbsoluteHttpsPublicBase_WhenAnonymousConfirm_ThenConfirmed()
    {
        var x = await Tq.SetupAsync(fx, "r7cr1-10ok-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, confirm: false);
        var token = await fx.ConfirmTokenAsync(x.Org, sink, k.Email);
        await using var host = ProdHost("https://intake-cr1.example.test/");

        await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx, host), token), "confirm with an absolute https public base");

        Assert.NotEqual("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, k.Id));
    }
}
