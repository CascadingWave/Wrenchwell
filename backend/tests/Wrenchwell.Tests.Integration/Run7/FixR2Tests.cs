using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 review fix round 2 (QA qa13, red first; fix items 26 to 34 of Runs/Run7/work/fixitems_r1a.txt). Each test owns its organization; rows
/// are planted by SQL as the superuser (setup only); synthetic data only. Seams assumed (Developer confirms or rules):
/// - item 26 (RS): POST /records/proposals, /proposals/{id}/approve and /proposals/{id}/withdraw answer 403 to records.administer /
///   records.approve held at one site only (AllSitesFilter, .OnAllSites()); the all-sites holders keep using them.
/// - item 27: the per-link advisory lock of PublicIntakeService.AttachAsync covers only a short check-and-reserve step: while a first upload
///   to a link is inside IMalwareScanner.ScanAsync (a test scanner that blocks, registered with ConfigureTestServices), a second upload to
///   the same link on another form completes (201) within 8 s. The per-form intake.max_photos check is serialised under the same short lock:
///   two simultaneous uploads to one form holding max_photos - 1 photos give exactly one 201 and one 422 attachment_limit. The
///   intake.max_request_mb half is the same lock and is not driven separately (disclosed).
/// - item 28: POST /rules/drafts refuses name workorders.closeout with 422 whose text names the closeout screen ("closeout"), no draft row;
///   the RetentionService short-purge 409 says "N of M could not be purged" and "nothing was purged" and no longer says to run the preview
///   again. FixR1Tests FIX1_22 is amended (its "preview" expectation is replaced by "nothing was purged": disclosed there).
/// - item 29 (HIGH): an API-key (service account) caller of GET /reports/catalog/{code}/export above queue_rows, and of POST /reports/exports,
///   is refused with 403 or 422 and a stable code (any code; today the FK violation surfaces as the generic 409 conflict, not the 500 the review named); no app.report_export_request row is stored. Below queue_rows the
///   key's export still streams (200).
/// - item 30: assets export then update-mode re-import of the exported file (bad rows skipped): a child asset whose parent has no external
///   key keeps its parent (the export writes a stable key for the parent, or a blank parent cell in update mode keeps the stored parent);
///   the child row is not failed.
/// - item 32: the imports.users daily_max counts the invitations of UNDONE users batches of the last 24 hours too: commit 2 (daily_max 2),
///   undo, then a further file is refused (422 import_too_large at upload, or the commit refused) and no further invitation is pending.
/// - item 33: a queued saved-report export compiles the SNAPSHOT of the saved spec taken at request time: editing the saved report's
///   columns after queuing, the job still ends ready with the original three columns. A right removed still ends failed access_changed.
/// - item 34: a queue request whose filter passes the C# byte check but whose jsonb text breaks ck_report_export_request_filter_size answers
///   422, never the generic 409 the constraint violation maps to today (the review said 500) (found by a binary search on the length of a "sort" value, which the compile ignores but the stored filter keeps); a
///   second GET export above queue_rows by the same user with the same query returns the existing queued request (same id, one row).
/// Item 31 (OwnGrants in FirstStepsService and LocationExport) is not reachable through HTTP: a delegation only ever grants {area}.approve
/// (AccessEvaluator.DelegatedAsync), so imports.administer and locations.export cannot be delegated; it is covered in Unit/Run7/FixR2UnitTests
/// (fake evaluator) and Structural/Run7FixR2Tests.
/// </summary>
public sealed class FixR2Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static async Task StatusIsAsync(HttpResponseMessage res, int status, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
    }

    // ================================================================================================ item 26 (RS, retention proposals)

    private const string Proposals = "/api/v1/records/proposals";

    private static object ProposalBody(Guid typeId) =>
        new { recordTypeId = typeId, periodValue = 9, periodUnit = "year", basis = "company_policy", sourceCitation = "QA R7 fix2 proposal (synthetic)", effectiveFrom = (DateOnly?)null };

    private static async Task<Guid> ProposeOkAsync(ApiClient c, Guid typeId) => Guid.Parse((string)(await R2.OkJsonAsync(await c.PostAsync(Proposals, ProposalBody(typeId))))["id"]!);

    private static async Task<List<JsonObject>> ProposalListAsync(ApiClient c)
    {
        var res = await c.GetAsync(Proposals);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"GET proposals: {(int)res.StatusCode} {text}");
        var node = JsonNode.Parse(text);
        var arr = node as JsonArray ?? node?["proposals"] as JsonArray ?? node?["items"] as JsonArray ?? [];
        return [.. arr.OfType<JsonObject>()];
    }

    private static async Task<string?> ProposalStatusAsync(ApiClient c, Guid id) =>
        (string?)(await ProposalListAsync(c)).SingleOrDefault(p => (string?)p["id"] == id.ToString())?["status"];

    private sealed record RecordsOrg(ApprovalOrg O, ApiClient Admin, ApiClient Admin2, ApiClient? Scoped, Guid TypeId);

    /// <summary>An organization with two sites, its all-sites administrators Ada and Bea, and (optionally) Sid: Administrator limited to the first site.</summary>
    private async Task<RecordsOrg> RecordsOrgAsync(string key, bool scoped)
    {
        var o = await R2.OrgAsync(fx, key + G6());
        await fx.CreateSiteAsync(o.Org.OrgId, "Second Depot", "SD2");
        ApiClient? sid = null;
        if (scoped)
        {
            var email = $"scoped.proposer@{o.Org.Code}.test";
            await fx.CreateUserAsync(o.Org.OrgId, "Sid Scoped", email, BaselineRoles.Administrator, [o.Org.SiteId]);
            sid = await fx.SessionAsync(o.Org.Code, email);
        }

        var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, Wrenchwell.Modules.Retention.Contracts.RecordTypes.ExportManifest);
        return new RecordsOrg(o, await fx.AdminAsync(o), await fx.Admin2Async(o), sid, typeId);
    }

    [Fact] // fix item 26 (MEDIUM, RS): an Administrator limited to ONE site gets 403 on propose, approve and withdraw of retention proposals; Ada's two proposals stay pending and Sid proposes nothing (RED today: the three routes run org-wide)
    public async Task FIX2_26_GivenRecordsHolderAtOneSite_WhenProposingApprovingWithdrawing_ThenForbiddenOnEach()
    {
        var x = await RecordsOrgAsync("r7f2rp", scoped: true);
        var s = x.Scoped!;
        var toApprove = await ProposeOkAsync(x.Admin, x.TypeId);
        var toWithdraw = await ProposeOkAsync(x.Admin, x.TypeId);
        var before = (await ProposalListAsync(x.Admin)).Count;

        var answered = new List<string>
        {
            $"POST /records/proposals -> {(int)(await s.PostAsync(Proposals, ProposalBody(x.TypeId))).StatusCode}",
            $"POST /records/proposals/{{id}}/approve -> {(int)(await s.PostAsync($"{Proposals}/{toApprove}/approve", null)).StatusCode}",
            $"POST /records/proposals/{{id}}/withdraw -> {(int)(await s.PostAsync($"{Proposals}/{toWithdraw}/withdraw", new { reason = "QA scoped withdraw (synthetic)" })).StatusCode}",
        };

        Assert.True(answered.All(a => a.EndsWith("-> 403", StringComparison.Ordinal)), "each proposal write route refuses the one-site holder with 403: " + string.Join("; ", answered));
        Assert.Equal(before, (await ProposalListAsync(x.Admin)).Count);
        Assert.Equal("pending", await ProposalStatusAsync(x.Admin, toApprove));
        Assert.Equal("pending", await ProposalStatusAsync(x.Admin, toWithdraw));
    }

    [Fact] // fix item 26 sibling: the all-sites administrators propose (Ada), approve (Bea) and withdraw (Ada) as before
    public async Task FIX2_26_GivenAllSitesHolders_WhenProposingApprovingWithdrawing_ThenEachWorks()
    {
        var x = await RecordsOrgAsync("r7f2ra", scoped: false);
        var p1 = await ProposeOkAsync(x.Admin, x.TypeId);
        var approved = await R2.OkJsonAsync(await x.Admin2.PostAsync($"{Proposals}/{p1}/approve", null));
        Assert.NotNull((string?)approved["policyId"]);
        var p2 = await ProposeOkAsync(x.Admin, x.TypeId);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Admin.PostAsync($"{Proposals}/{p2}/withdraw", new { reason = "QA all-sites withdraw (synthetic)" }));
        Assert.Equal("approved", await ProposalStatusAsync(x.Admin, p1));
        Assert.Equal("withdrawn", await ProposalStatusAsync(x.Admin, p2));
    }

    // ================================================================================================ item 27 (per-link lock not across the scan; per-form checks serialised)

    /// <summary>A scanner that holds the FIRST scan until released (when <see cref="Block"/>); every other scan answers pending at once.</summary>
    private sealed class GateScanner : IMalwareScanner
    {
        private int _calls;

        public bool Block { get; init; }

        public SemaphoreSlim Entered { get; } = new(0);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsConfigured => true;

        public async Task<ScanVerdict> ScanAsync(byte[] content, string contentType, CancellationToken ct = default)
        {
            if (Block && Interlocked.Increment(ref _calls) == 1)
            {
                Entered.Release();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);
            }

            return ScanVerdict.Pending;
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

    /// <summary>The Development host with <paramref name="scanner"/> as the malware scanner and simulated client addresses (FixR1Tests.HoldHost).</summary>
    private WebApplicationFactory<Program> ScannerHost(GateScanner scanner)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IMalwareScanner>(scanner);
            s.AddSingleton<IStartupFilter, AddressFilter>();
        }));
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes, string fileName)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", fileName);
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    private async Task IntakeRuleAsync(RqQa.Ctx r, params (string Key, decimal Value, string Unit)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 'requests.intake', (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = 'requests.intake'),
                    'QA R7 fix2 intake (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", r.Org), ("id", setId), ("a", r.O.Admin2Id), ("c", r.O.Org.AdminId));
        foreach (var (k, v, u) in values)
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, 'number', @v, @u, 'QA R7 fix2 intake (synthetic)', current_date - 1, @c, @c)
                """, ("o", r.Org), ("s", setId), ("k", k), ("v", v), ("u", u), ("c", r.O.Org.AdminId));
        }
    }

    [Fact] // fix item 27 (LOW to MEDIUM): while the first upload to a link is held inside the scanner, a second upload to the same link (another form) completes within 8 s (RED today: it waits on the per-link advisory lock the first holds across the scan)
    public async Task FIX2_27_GivenFirstUploadHeldInScan_WhenSecondUploadToSameLink_ThenSecondDoesNotWaitForTheScan()
    {
        var key = "r7-fix2-i27a-" + G6();
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var scanner = new GateScanner { Block = true };
        await using var host = ScannerHost(scanner);
        var photo = Images.Jpeg(withExif: false);
        var c1 = RqQa.PublicClient(fx, host);
        var c2 = RqQa.PublicClient(fx, host);
        var f1 = await RqQa.FormAsync(c1, link.Token);
        var f2 = await RqQa.FormAsync(c2, link.Token);

        var first = Task.Run(() => UploadAsync(c1, link.Token, f1.FormToken, photo, "first.jpg"));
        var entered = await scanner.Entered.WaitAsync(TimeSpan.FromSeconds(30));
        bool secondDone;
        Task<HttpResponseMessage> second;
        var sw = Stopwatch.StartNew();
        try
        {
            Assert.True(entered, "setup: the first upload reaches the scanner");
            second = Task.Run(() => UploadAsync(c2, link.Token, f2.FormToken, photo, "second.jpg"));
            secondDone = await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(8))) == second;
            sw.Stop();
        }
        finally
        {
            scanner.Release.TrySetResult();
        }

        var r1 = await first;
        var r2 = await second;
        await StatusIsAsync(r1, 201, "the first upload once its scan is released");
        await StatusIsAsync(r2, 201, "the second upload");
        Assert.True(secondDone, $"the second upload to the link finished while the first was still being scanned (it waited {sw.ElapsedMilliseconds} ms: the per-link lock is held across the scan)");
    }

    [Fact] // fix item 27 (Low finding 1): intake.max_photos 2; one photo already on the form; two uploads to that SAME form started together: exactly one 201 and one 422 attachment_limit, in each of 10 rounds (RED today: the per-form count is read before the lock, both accepted)
    public async Task FIX2_27_GivenFormOnePhotoBelowMax_WhenTwoUploadsToSameFormStartTogether_ThenExactlyOneAccepted()
    {
        const int rounds = 10;
        var key = "r7-fix2-i27b-" + G6();
        var r = await RqQa.SetupAsync(fx, key);
        await IntakeRuleAsync(r, ("intake.max_photos", 2m, "photos"), ("intake.max_unsubmitted_photos_per_link", 100m, "photos"), ("intake.max_unsubmitted_mb_per_link", 500m, "MB"));
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        await using var host = ScannerHost(new GateScanner { Block = false });
        var photo = Images.Jpeg(withExif: false);
        var outcomes = new List<string>();

        for (var round = 1; round <= rounds; round++)
        {
            var c0 = RqQa.PublicClient(fx, host);
            var f = await RqQa.FormAsync(c0, link.Token);
            await StatusIsAsync(await UploadAsync(c0, link.Token, f.FormToken, photo, "first.jpg"), 201, $"round {round}: the photo below max_photos");
            var c1 = RqQa.PublicClient(fx, host);
            var c2 = RqQa.PublicClient(fx, host);

            using var barrier = new Barrier(2);
            Task<HttpResponseMessage> Go(ApiClient c) => Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(30));
                return await UploadAsync(c, link.Token, f.FormToken, photo, "race.jpg");
            });

            var results = await Task.WhenAll(Go(c1), Go(c2));
            var codes = new List<string>();
            foreach (var res in results)
            {
                var text = await res.Content.ReadAsStringAsync();
                var code = (int)res.StatusCode >= 400 ? (string?)(JsonNode.Parse(text) as JsonObject)?["code"] : null;
                codes.Add($"{(int)res.StatusCode}{(code is null ? string.Empty : " " + code)}");
            }

            outcomes.Add($"round {round}: {string.Join(" + ", codes.Order(StringComparer.Ordinal))}");
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET created_at = now() - interval '3 days' WHERE org_id = @o", ("o", x.Org)); // setup: the link window starts again
        }

        var wrong = outcomes.Where(o => !o.EndsWith(": 201 + 422 attachment_limit", StringComparison.Ordinal)).ToList();
        Assert.True(wrong.Count == 0, $"each round must accept exactly one of the two simultaneous uploads to the form (201 + 422 attachment_limit); wrong rounds: {string.Join("; ", wrong)}");
    }

    // ================================================================================================ item 28 (closeout draft entry point; short-purge wording)

    [Fact] // fix item 28 (LOW): POST /rules/drafts with name workorders.closeout is refused with 422 pointing to the closeout screen and no draft is created (RED today: 200, an unvalidated draft)
    public async Task FIX2_28_GivenCloseoutRuleSet_WhenDraftedThroughGenericRoute_Then422AndNoDraft()
    {
        var x = await WoQa.SetupAsync(fx, "r7-fix2-i28-" + G6());
        await R6aQa.CloseoutRulesAsync(fx, x, creatorMayVerify: false);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout'");

        var res = await x.Admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "workorders.closeout", effectiveFrom = await fx.TodayAsync(x.Org), sourceCitation = "QA R7 fix2 generic closeout draft (synthetic)",
            values = new object[]
            {
                new { key = R6aQa.KeyReopenWindow, number = 400m, unit = "days" }, new { key = R6aQa.KeyFailureFieldsMax, number = 6m, unit = "fields" },
                new { key = R6aQa.KeyLowRiskRank, number = 1m, unit = "rank" }, new { key = R6aQa.KeyCreatorMayVerify, @bool = false },
            },
        });
        var text = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"the generic drafts route refuses workorders.closeout with 422, got {(int)res.StatusCode}: {text}");
        Assert.Contains("closeout", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE name = 'workorders.closeout'"));
    }

    [Fact] // fix item 28 sibling: the generic drafts route still drafts another overridable rule set (requests.intake)
    public async Task FIX2_28_GivenOtherRuleSet_WhenDraftedThroughGenericRoute_ThenDraftCreated()
    {
        var x = await WoQa.SetupAsync(fx, "r7-fix2-i28ok-" + G6());
        var res = await x.Admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "requests.intake", effectiveFrom = await fx.TodayAsync(x.Org), sourceCitation = "QA R7 fix2 generic intake draft (synthetic)",
            values = new object[] { new { key = "intake.max_photos", number = 4m, unit = "photos" } },
        });
        var id = Guid.Parse((string)(await WoQa.OkAsync(res, "generic draft of requests.intake"))["id"]!);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.rule_set WHERE id = @i AND status = 'draft'", ("i", id)));
    }

    private static readonly string[] RequestFamily =
        ["app.comment", "app.contact_mail_outbox", "app.request_attachment", "app.request_contact", "app.request_status_history", "app.work_request"];

    private static string KeyColumn(string table) => table switch
    {
        "app.work_request" => "id",
        "app.comment" => "subject_id",
        _ => "request_id",
    };

    [Fact] // fix item 28 (LOW): the short-purge 409 (one of two previewed spam requests gone before execute) says "N of M could not be purged" and "nothing was purged" and no longer tells the admin to run the preview again (RED today: "(1 of 2 could be purged) ... Run the preview again.")
    public async Task FIX2_28_GivenCandidateGoneBeforeExecute_WhenRequestPurgeExecuted_Then409CouldNotBePurgedWithoutPreviewAdvice()
    {
        var t = await Tq.SetupAsync(fx, "r7-fix2-i28p-" + G6());
        var keep = await Tq.StaffRequestAsync(t);
        var gone = await Tq.StaffRequestAsync(t);
        foreach (var id in new[] { keep, gone })
        {
            await Tq.ActOkAsync(t.Admin, id, "spam", new { reason = "Junk (QA fix2)" });
            await fx.BackdateStampAsync(t.Org, id, new DateOnly(2020, 1, 1));
        }

        await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        var typeId = await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT record_type_id FROM rules.retention_stamp WHERE record_id = @r", ("r", keep)));
        var policy = (string)(await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        var preview = await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        Assert.Equal(2, (int)preview["wouldPurge"]!);
        var draft = await R2.OkJsonAsync(await t.Admin2.GetAsync($"/api/v1/records/purge-policies/{policy}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await t.Admin2.PostAsync($"/api/v1/records/purge-policies/{policy}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        foreach (var table in RequestFamily)
        {
            await fx.SuperExecWithoutTriggersAsync($"DELETE FROM {table} WHERE {KeyColumn(table)} = @r", ("r", gone));
        }

        var res = await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null);
        var text = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"a short delete count is 409; got {(int)res.StatusCode}: {text}");
        Assert.Matches(@"\d+ of \d+ could not be purged", text);
        Assert.Contains("nothing was purged", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("preview", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.work_request WHERE id = @r", ("r", keep)));
    }

    // ================================================================================================ items 29, 33, 34 (queued report exports)

    private async Task<(Rpt.Ctx C, Guid Report)> ExportFixtureAsync(string key, int queueRows = 2, int maxRows = 50)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock R7 fix2 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", maxRows), ("queue_rows", queueRows), ("export_retention_days", 30));
        return (c, report);
    }

    private Task<long> RequestRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.report_export_request");

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    private static async Task<Guid> QueuedIdAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, $"{what}: 202, got {(int)res.StatusCode}: {text}");
        return Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["id"]!);
    }

    private static async Task<string> KeyRefusalAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 403 or 422, $"{what}: a clear refusal (403 or 422), got {(int)res.StatusCode}: {text}");
        var code = (string?)(JsonNode.Parse(text) as JsonObject)?["code"];
        Assert.False(string.IsNullOrWhiteSpace(code), $"{what}: the refusal carries a stable code: {text}");
        return code!;
    }

    private static readonly string[] KeyScopes = ["reports.view", "reports.export", "inventory.view", "inventory.export"];

    [Fact] // fix item 29 (HIGH): an API key above queue_rows: GET /reports/catalog/RW-PT-01/export and POST /reports/exports are refused (403 or 422 with a code), never a server error, and no export request row is stored (RED today: 409 "The change conflicts with related records": the FK of requested_by to app.app_user, mapped to the generic conflict)
    public async Task FIX2_29_GivenApiKeyAboveQueueRows_WhenExportingOrQueuing_ThenClearRefusalAndNothingStored()
    {
        var (c, _) = await ExportFixtureAsync("r7f2-29");
        var (_, key, _) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "QA R7 fix2 export feed", KeyScopes);
        using var http = R6.Machine(fx, key);

        // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): the GET no longer reaches the person check: above queue_rows it answers 422 export_queue_required for
        // any caller (the queue route refuses first); the POST keeps 403 export_queue_person_only. The same-code assertion is dropped (two codes now).
        var get = await http.GetAsync(R3Fix.ExportPath("RW-PT-01"));
        var getCode = await KeyRefusalAsync(get, "key GET catalog export above queue_rows");
        Assert.Equal(422, (int)get.StatusCode);
        Assert.Equal("export_queue_required", getCode);
        Assert.Equal(0L, await RequestRowsAsync(c.Org));

        using var post = new HttpRequestMessage(HttpMethod.Post, Onb.ReportExports) { Content = System.Net.Http.Json.JsonContent.Create(new { reportCode = "RW-PT-01" }) };
        post.Headers.Add(Onb.OpHeader, Guid.NewGuid().ToString());
        var postRes = await http.SendAsync(post);
        var postCode = await KeyRefusalAsync(postRes, "key POST /reports/exports");
        Assert.Equal(403, (int)postRes.StatusCode);
        Assert.Equal("export_queue_person_only", postCode);

        Assert.Equal(0L, await RequestRowsAsync(c.Org));
    }

    [Fact] // fix item 29 sibling: the same key at or under queue_rows still streams the catalog export (200, CSV)
    public async Task FIX2_29_GivenApiKeyAtOrUnderQueueRows_WhenExporting_ThenStreams()
    {
        var (c, _) = await ExportFixtureAsync("r7f2-29ok", queueRows: 10000, maxRows: 50000);
        var (_, key, _) = await R4Fix.KeyAsync(c.Admin, c.AdminId, "QA R7 fix2 export feed", KeyScopes);
        using var http = R6.Machine(fx, key);
        var res = await http.GetAsync(R3Fix.ExportPath("RW-PT-01"));
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"key catalog export under queue_rows: 200, got {(int)res.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.True(Onb.HasBom(bytes), "the CSV stream (UTF-8 with BOM)");
        Assert.Equal(0L, await RequestRowsAsync(c.Org));
    }

    [Fact] // fix item 33 (MEDIUM): a saved report queued with columns part, site, on_hand and then edited to part, on_hand: the job uses the request's snapshot and ends ready with the ORIGINAL three columns (RED today: failed access_changed, the current spec is compiled)
    public async Task FIX2_33_GivenSavedReportEditedAfterQueuing_WhenJobRuns_ThenFileHasOriginalSpec()
    {
        var (c, report) = await ExportFixtureAsync("r7f2-33");
        var id = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }), "queued saved export");
        var view = await Inv.StatusAsync(await c.Admin.GetAsync($"{R3Fix.Saved}/{report}"), HttpStatusCode.OK, "GET saved report");
        await Inv.OkAsync(await R3Fix.PutOpAsync(c.Admin, $"{R3Fix.Saved}/{report}", new Dictionary<string, object?>
        {
            ["name"] = (string?)view["name"] + " v2", ["description"] = "Edited after queuing (QA fix2)", ["dataset"] = "ds_stock",
            ["spec"] = R3Fix.Spec("ds_stock", ["part", "on_hand"]), ["rowVersion"] = (int?)view["rowVersion"] ?? 1,
        }), "edit the saved report after queuing");

        await R4Fix.RunQueuedAsync(fx, c.Org);

        Assert.Equal("ready|-", await RequestRowAsync(c.Org, id));
        var file = await c.Admin.GetAsync($"{Onb.ReportExports}/{id}/file");
        var text = new UTF8Encoding(false).GetString(await file.Content.ReadAsByteArrayAsync());
        Assert.True(file.StatusCode == HttpStatusCode.OK, $"download: {(int)file.StatusCode} {text}");
        var lines = Onb.Lines(text);
        Assert.Equal(3, Onb.Cells(lines[0]).Length);
        Assert.True(lines.Length >= 4, "the three stock rows of the original spec plus the header: " + text);
    }

    [Fact] // fix item 33 sibling: the requester's right removed before the job starts still ends failed access_changed with no file
    public async Task FIX2_33_GivenRightRemovedBeforeRun_WhenJobRuns_ThenFailedAccessChanged()
    {
        var (c, _) = await ExportFixtureAsync("r7f2-33ac");
        var user = await c.PermsAsync(fx, "r7f2-33-req", [], "reports.view", "reports.create", "reports.export", "inventory.view", "inventory.export");
        var mine = await R3Fix.SaveOkAsync(user.Client, "Stock mine fix2 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var id = await QueuedIdAsync(await Onb.OpPostAsync(user.Client, Onb.ReportExports, new { savedReportId = mine }), "queued saved export");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.role_assignment SET effective_from = now() - interval '2 minutes', effective_to = now() - interval '1 minute' WHERE org_id = @o AND user_id = @u",
            ("o", c.Org), ("u", user.Id)); // setup: the right is gone (as R3QueuedExportTests AC3)

        await R4Fix.RunQueuedAsync(fx, c.Org);

        Assert.Equal("failed|access_changed", await RequestRowAsync(c.Org, id));
    }

    [Fact] // fix item 34 (LOW): a queue request whose stored filter passes the C# compact-JSON byte check but not the jsonb text check (ck_report_export_request_filter_size) answers 422, never the generic 409 "conflicts with related records" (or a 500) of the constraint (RED today: 409 at the boundary the binary search finds)
    public async Task FIX2_34_GivenFilterAtTheByteBoundary_WhenQueued_Then422Not500()
    {
        var (c, report) = await ExportFixtureAsync("r7f2-34");
        var seen = new List<string>();

        async Task<int> ProbeAsync(int length)
        {
            var res = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report, filter = new Dictionary<string, object?> { ["sort"] = new string('x', length) } });
            seen.Add($"{length}:{(int)res.StatusCode}");
            return (int)res.StatusCode;
        }

        Assert.Equal(202, await ProbeAsync(0)); // control: a short filter queues
        Assert.Equal(422, await ProbeAsync(20000)); // control: a filter far over the limit is the 422 of the byte check
        int lo = 0, hi = 20000; // invariant: lo answers 202, hi does not
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (await ProbeAsync(mid) == 202) lo = mid;
            else hi = mid;
        }

        var boundary = await ProbeAsync(hi);
        Assert.True(boundary == 422, $"the first length that does not queue ({hi}) answers 422, got {boundary}; probes {string.Join(" ", seen)}");
        Assert.DoesNotContain(seen, s => s.EndsWith(":500", StringComparison.Ordinal) || s.EndsWith(":409", StringComparison.Ordinal));
    }

    // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): a GET export no longer queues, so the double request goes through POST /reports/exports with two
    // DIFFERENT operation ids (no idempotent replay can answer it): the waiting request is still returned.
    [Fact] // fix item 34 (LOW): the same user queueing the same saved report with the same filter twice (two operation ids, a double click) gets the existing queued request back: the same id and one request row
    public async Task FIX2_34_GivenQueuedExport_WhenSameExportRequestedAgain_ThenSameRequestReturned()
    {
        var (c, report) = await ExportFixtureAsync("r7f2-34d");
        var first = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }, Guid.NewGuid().ToString()), "first POST /reports/exports");
        var second = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }, Guid.NewGuid().ToString()), "second POST /reports/exports (another operation id)");
        Assert.Equal(first, second);
        Assert.Equal(1L, await RequestRowsAsync(c.Org));
    }

    // ================================================================================================ item 30 (assets export then update re-import keeps the parent)

    [Fact] // fix item 30 (MEDIUM): a child asset whose parent has no external key: the assets export re-imported in update mode (bad rows skipped) leaves the child's parent unchanged and the child row not failed (RED today: blank parent_external_key cell, the update clears the parent)
    public async Task FIX2_30_GivenParentWithoutExternalKey_WhenExportReimportedInUpdateMode_ThenChildParentKept()
    {
        var (o, admin) = await Onb.OrgAsync(fx, "r7f2-30-" + G6());
        var org = o.Org.OrgId;
        var cls = "Pumps F2 " + Onb.Hex(4);
        var suffix = "F2" + Onb.Hex(3).ToUpperInvariant();
        await fx.LocationsAsync(o, admin, suffix);
        await fx.ClassAsync(org, cls);
        var prefix = "F2" + Onb.Hex(4).ToUpperInvariant();
        await R5Imports.CommitAsync(admin, R5Imports.Id(await R5Imports.StageAsync(admin, "assets", R5Imports.AssetsCsv(prefix, cls, $"LOC-{suffix}-1", 2))));
        var parent = await fx.AssetIdAsync(org, $"{prefix}-00001");
        var child = await fx.AssetIdAsync(org, $"{prefix}-00002");
        // setup: the parent has no external key (made on the asset screen) and is the child's parent
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = NULL WHERE org_id = @o AND id = @p", ("o", org), ("p", parent));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET parent_asset_id = @p WHERE org_id = @o AND id = @c", ("o", org), ("p", parent), ("c", child));

        var sheet = await R3Fix.StreamedCsvAsync(admin, Onb.ApiV1 + "/assets/export.csv");
        var back = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadBytesAsync(admin, "assets", sheet.Bytes, "assets-export.csv")));
        await R5Imports.DryRunAsync(admin, back, mode: "update", skip: true);
        var rows = await R5Imports.RowsAsync(admin, back);
        var childRow = rows.SingleOrDefault(r => Onb.S(r, "externalKey") == $"{prefix}-00002");
        Assert.True(childRow is not null, "the child row is in the re-imported file: " + string.Join(" | ", rows.Select(r => r.ToJsonString())));
        Assert.True(Onb.S(childRow, "outcome") != "failed", "the child row is not failed: " + childRow!.ToJsonString());
        await R5Imports.CommitAsync(admin, back, mode: "update", skip: true);

        var after = await fx.AsAppAsync(org, cn => Sql.ScalarAsync<Guid?>(cn, "SELECT parent_asset_id FROM app.asset WHERE id = @c", ("c", child)));
        Assert.True(after == parent, $"the child keeps its parent {parent} after export then update re-import; now {after?.ToString() ?? "none"}. Exported:\n{sheet.Text}");
    }

    // ================================================================================================ item 32 (users import daily quota counts undone batches)

    private static string UserRow(string key, string name, string email) => $"{key},{name},{email},,,,,";

    [Fact] // fix item 32 (MEDIUM): imports.users daily_max 2: two invitations committed, the batch undone, then a further file is refused (at upload 422 import_too_large, or at commit) and no invitation of it is pending (RED today: undone batches are not counted)
    public async Task FIX2_32_GivenCommittedThenUndoneBatch_WhenFurtherUsersFile_ThenDailyBoundRefuses()
    {
        var (o, admin) = await Onb.OrgAsync(fx, "r7f2-32-" + G6());
        var org = o.Org.OrgId;
        await Onb.MailOnAsync(admin);
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "imports.users", ("max_rows", 200), ("daily_max", 2));
        var tag = Onb.Hex(8);
        var first = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadAsync(admin, "users",
            Onb.Csv(Onb.UsersHeader, UserRow("Q1-" + tag, "Quo One", $"q1.{tag}@people.r3.test"), UserRow("Q2-" + tag, "Quo Two", $"q2.{tag}@people.r3.test")), "people.csv")));
        Assert.Equal("committed", (string?)(await R5Imports.CommitAsync(admin, first))["status"]);
        var detail = await R5Imports.DetailAsync(admin, first);
        await R2.OkJsonAsync(await admin.PostAsync($"{Onb.ImportsPath}/{first}/undo", new { reason = "Wrong file (QA fix2)", rowVersion = (int)detail["rowVersion"]! }));

        var later = new[] { $"q3.{tag}@people.r3.test", $"q4.{tag}@people.r3.test" };
        var upload = await R5Imports.UploadAsync(admin, "users", Onb.Csv(Onb.UsersHeader, UserRow("Q3-" + tag, "Quo Three", later[0]), UserRow("Q4-" + tag, "Quo Four", later[1])), "people.csv");
        var uploadText = await upload.Content.ReadAsStringAsync();
        if (upload.StatusCode == HttpStatusCode.Created)
        {
            var second = R5Imports.Id((JsonNode.Parse(uploadText) as JsonObject)!);
            var commit = await R5Imports.RunAsync(admin, second, "commit");
            var commitText = await commit.Content.ReadAsStringAsync();
            var committed = commit.IsSuccessStatusCode && (string?)(JsonNode.Parse(commitText) as JsonObject)?["status"] == "committed";
            Assert.False(committed, $"the daily bound counts the undone batch: after 2 invitations in 24 h (undone) the further file is refused; upload 201, commit {(int)commit.StatusCode}: {commitText}");
        }
        else
        {
            Assert.True((int)upload.StatusCode == 422 && R3Fix.HasCode(uploadText, "import_too_large"), $"upload refused with 422 import_too_large, got {(int)upload.StatusCode}: {uploadText}");
        }

        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.invitation WHERE email = ANY(@e) AND status = 'pending'", ("e", later)));
    }
}
