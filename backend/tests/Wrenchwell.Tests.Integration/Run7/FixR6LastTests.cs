using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3, last fix commit (Orchestrator items B, C, D; item A is unit-level in Unit/Run7/FixR6LastUnitTests), QA qa29, red first.
/// The Developer's fix contract (as relayed):
/// - B (pre-read upload bound): PublicIntakeService.UploadBodyLimitAsync reads intake.max_photo_mb as a NUMBER, Math.Ceiling, falls back to
///   the platform default (10 MB) when the rule's number is missing or not positive, never a 500 before the body is read; the bound is that
///   value capped at 50 MB plus 1 MB. AttachAsync (the photo size check) and FormAsync (the maxPhotoMb the form advertises) cap the
///   organization value at the same 50 MB ceiling. Organization rules are planted by superuser SQL as FixR5ReviewTests REV_3 does.
///   Setup NOT done (disclosed): removing or expiring the PLATFORM intake.max_photo_mb would change shared rule data read by test classes
///   running in parallel (AnonymousAttachmentTests, FixR4Tests, FixR5ReviewTests); the "missing number" case is planted per organization
///   instead: the organization's own requests.intake version holds intake.max_photo_mb as a TEXT value (allowed by ck_rule_value_kind_matches),
///   so the lookup answers the organization's row with no number (today RuleLookup.IntAsync throws "is not a number": 500).
/// - C (content removal): FileService.RemoveClearedContentAsync catches every exception except OperationCanceledException per row (log,
///   continue) and stamps content_removed_at for the deleted ids with ONE set-based UPDATE at the end; OrganizationJobs runs the removal phase
///   in passes until a pass removes fewer than 200, at most 20 passes. Seam: FileService built with ActivatorUtilities inside the fixture's
///   unit of work with a decorated IFileStore (copied from REV_4, not shared).
/// - D (held count): ReportExportRequestService.ClearExpiredContentAsync shares one legal-hold SQL fragment between the due query and the
///   held_skipped count, and held_skipped counts only rows that would be due (retention stamp passed) but are held.
/// Bulk and state rows are planted by superuser SQL with triggers off (setup only, commented at each use). Each test owns its organization;
/// synthetic data only.
/// </summary>
public sealed class FixR6LastTests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    private const long MiB = 1024 * 1024;

    // ================================================================================================ item B: the pre-read upload bound

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The Development host with the holding scanner (photos accepted), as FixR5ReviewTests.HoldHost; client addresses per client.</summary>
    private WebApplicationFactory<Program> HoldHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(cfg => cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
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

    /// <summary>A body of <paramref name="length"/> zero bytes written lazily (nothing large held in memory), with a declared Content-Length.</summary>
    private sealed class ZeroContent : HttpContent
    {
        private readonly long _length;

        public ZeroContent(long length, string contentType)
        {
            _length = length;
            Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[81920];
            for (var left = _length; left > 0;)
            {
                var n = (int)Math.Min(buffer.Length, left);
                await stream.WriteAsync(buffer.AsMemory(0, n));
                left -= n;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }

    private Task<HttpResponseMessage> ZeroBodyAsync(ApiClient c, string token, long length) =>
        c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", new ZeroContent(length, "multipart/form-data; boundary=qa29lastboundary"));

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", "p.jpg");
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    /// <summary>
    /// A valid synthetic JPEG of exactly <paramref name="totalBytes"/> bytes: the small Images.Jpeg with scan padding inserted before EOI,
    /// built in ONE array (Images.Jpeg's own padding makes several copies; this keeps the memory of a 50 MB photo to one buffer).
    /// </summary>
    private static byte[] BigJpeg(long totalBytes)
    {
        var small = Images.Jpeg(withExif: false);
        var head = small.AsSpan(0, small.Length - 2); // all but EOI
        var result = new byte[totalBytes];
        head.CopyTo(result);
        for (var i = head.Length; i < result.Length - 2; i++) result[i] = (byte)(i % 0xFE); // never 0xFF: no marker inside the scan
        result[^2] = 0xFF;
        result[^1] = 0xD9;
        return result;
    }

    /// <summary>
    /// A request context whose organization has its own approved requests.intake version holding intake.max_photo_mb as a NUMBER
    /// (<paramref name="number"/>) or, when null, as the TEXT <paramref name="text"/> (superuser setup, as FixR5ReviewTests.OwnPhotoLimitAsync;
    /// other keys fall back to the platform per key), and an enabled link.
    /// </summary>
    private async Task<(Tq.Ctx X, RqQa.Link Link, SmtpSink Sink)> OwnPhotoRuleAsync(string key, decimal? number, string? text = null)
    {
        var r = await RqQa.SetupAsync(fx, key);
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 'requests.intake', 1, 'QA organization photo size (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", r.Org), ("id", setId), ("a", r.O.Admin2Id), ("c", r.O.Org.AdminId));
        if (number is { } n)
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, 'intake.max_photo_mb', 'number', @v, 'MB', 'QA organization photo size (synthetic)', current_date - 1, @c, @c)
                """, ("o", r.Org), ("s", setId), ("v", n), ("c", r.O.Org.AdminId));
        }
        else
        {
            // setup: a value row with no number (value_kind text); the lookup answers the organization's row first, so the number is missing
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_text, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, 'intake.max_photo_mb', 'text', @v, 'MB', 'QA organization photo size, not a number (synthetic)', current_date - 1, @c, @c)
                """, ("o", r.Org), ("s", setId), ("v", text ?? "ten"), ("c", r.O.Org.AdminId));
        }

        var x = await Tq.SetupAsync(fx, key);
        var sink = new SmtpSink();
        return (x, await Tq.OpenLinkAsync(x, sink), sink);
    }

    private Task<long> FilesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    [Fact] // item B (RED today: IntAsync truncates 0.5 to 0, the fallback gives 10 MB, so a 2.5 MiB body is NOT 413): an organization value of 0.5 MB is rounded UP to 1 MB, the bound is 1 MB + 1 MB: a 1.5 MiB body gets past the bound (not 413, not 500), a 2.5 MiB body is 413 and nothing is stored
    public async Task LAST_B_GivenOrgMaxPhotoHalfMegabyte_WhenBodiesAroundTwoMegabytesSent_ThenBoundIsCeilingOneMegabytePlusOne()
    {
        var (x, link, sink) = await OwnPhotoRuleAsync("r7last-b-half-" + G6(), 0.5m);
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        var files = await FilesAsync(x.Org);

        var within = await ZeroBodyAsync(c, link.Token, (long)(1.5 * MiB));
        var withinBody = await within.Content.ReadAsStringAsync();
        Assert.True(within.StatusCode is not HttpStatusCode.RequestEntityTooLarge and not HttpStatusCode.InternalServerError,
            $"a 1.5 MiB body (organization 0.5 MB, rounded up to 1 MB, bound 2 MiB): past the bound (not 413, not 500), got {(int)within.StatusCode}: {Trim(withinBody)}");

        var over = await ZeroBodyAsync(c, link.Token, (long)(2.5 * MiB));
        var overBody = await over.Content.ReadAsStringAsync();
        Assert.True(over.StatusCode == HttpStatusCode.RequestEntityTooLarge,
            $"a 2.5 MiB body (organization 0.5 MB, rounded up to 1 MB, bound 2 MiB): 413, got {(int)over.StatusCode}: {Trim(overBody)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Fact] // item B (RED today: IntAsync throws "is not a number" before the body is read: 500): an organization intake.max_photo_mb with no number falls back to the platform default 10 MB: a 10.5 MiB body gets past the bound (not 413, not 500), an 11.5 MiB body is 413
    public async Task LAST_B_GivenOrgMaxPhotoWithoutNumber_WhenBodiesAroundElevenMegabytesSent_ThenDefaultTenMegabyteBoundNever500()
    {
        var (x, link, sink) = await OwnPhotoRuleAsync("r7last-b-none-" + G6(), number: null, text: "ten");
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        var files = await FilesAsync(x.Org);

        var within = await ZeroBodyAsync(c, link.Token, (long)(10.5 * MiB));
        var withinBody = await within.Content.ReadAsStringAsync();
        Assert.True(within.StatusCode is not HttpStatusCode.RequestEntityTooLarge and not HttpStatusCode.InternalServerError,
            $"a 10.5 MiB body (no number: the default 10 MB, bound 11 MiB): past the bound (not 413, not 500), got {(int)within.StatusCode}: {Trim(withinBody)}");

        var over = await ZeroBodyAsync(c, link.Token, (long)(11.5 * MiB));
        var overBody = await over.Content.ReadAsStringAsync();
        Assert.True(over.StatusCode == HttpStatusCode.RequestEntityTooLarge,
            $"an 11.5 MiB body (no number: the default 10 MB, bound 11 MiB): 413, never a 500, got {(int)over.StatusCode}: {Trim(overBody)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Fact] // item B (RED today: FormAsync advertises the raw organization value 80): an organization value of 80 MB makes the form advertise maxPhotoMb 50 (the ceiling)
    public async Task LAST_B_GivenOrgMaxPhotoEightyMegabytes_WhenFormRead_ThenMaxPhotoMbIsFifty()
    {
        var (_, link, sink) = await OwnPhotoRuleAsync("r7last-b-form-" + G6(), 80m);
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());

        var f = await RqQa.FormAsync(c, link.Token);

        Assert.True((int?)f.Json["maxPhotoMb"] == 50, "organization 80 MB: the form advertises maxPhotoMb 50 (the ceiling), got " + f.Json["maxPhotoMb"]?.ToJsonString());
    }

    [Fact] // item B (RED today: AttachAsync reads up to the raw 80 MB, so a 50.5 MiB JPEG within the 51 MiB pre-read bound passes the size check): the photo size check is capped at 50 MB: a 50.5 MiB JPEG is refused 422 attachment_too_large and nothing is stored; a 45 MiB JPEG is not refused by the size check (green today and after)
    public async Task LAST_B_GivenOrgMaxPhotoEightyMegabytes_WhenPhotoAboveFiftyWithinBoundAttached_ThenAttachmentTooLarge()
    {
        var (x, link, sink) = await OwnPhotoRuleAsync("r7last-b-att-" + G6(), 80m);
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);
        var files = await FilesAsync(x.Org);

        var big = await UploadAsync(c, link.Token, f.FormToken, BigJpeg((long)(50.5 * MiB)));
        var bigBody = await big.Content.ReadAsStringAsync();
        // Developer amendment (disclosed): the per-report total (intake.max_request_mb, 25 MB) also answers 422 attachment_too_large, so the
        // refusal must be the PER-PHOTO check at the 50 MB ceiling (its message names 50 MB), not the total; the 45 MiB half is dropped (a
        // 45 MiB photo is above the 25 MB per-report total, so it can never pass without changing a second rule)
        Assert.True((int)big.StatusCode == 422 && R3Fix.HasCode(bigBody, "attachment_too_large") && bigBody.Contains("at most 50 MB", StringComparison.Ordinal),
            $"a 50.5 MiB JPEG (organization 80 MB, capped at 50 MB): 422 attachment_too_large by the per-photo check (at most 50 MB), got {(int)big.StatusCode}: {Trim(bigBody)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    // ================================================================================================ item C: content removal

    /// <summary>The store with one failing key (throws <paramref name="failWith"/>) and a record of every DeleteAsync key, in order.</summary>
    private sealed class FailingStore(IFileStore inner, string? failKey, Func<Exception> failWith) : IFileStore
    {
        public List<string> Deletes { get; } = [];

        public Task PutAsync(string key, byte[] content, CancellationToken ct = default) => inner.PutAsync(key, content, ct);

        public Task<byte[]?> GetAsync(string key, CancellationToken ct = default) => inner.GetAsync(key, ct);

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);

        public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        {
            Deletes.Add(key);
            if (key == failKey) throw failWith();
            return inner.DeleteAsync(key, ct);
        }
    }

    private async Task<bool> StoredKeyAsync(string key)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileStore>().ExistsAsync(key);
    }

    /// <summary>
    /// <paramref name="count"/> stored report-export files (synthetic bytes) of a fresh organization, stamped content_cleared_at one second
    /// apart (oldest first in creation order) by superuser SQL with triggers off (setup: phase 1 already stamped them): (org, keys oldest first).
    /// </summary>
    private async Task<(Guid Org, List<string> Keys)> StampedFilesAsync(string key, int count)
    {
        var (o, _) = await Onb.OrgAsync(fx, key);
        var org = o.Org.OrgId;
        var ids = await fx.RunAsync(org, async sp =>
        {
            var files = sp.GetRequiredService<IFileService>();
            var list = new List<Guid>();
            for (var i = 0; i < count; i++)
                list.Add((await files.StoreAsync($"qa-last-{i}.csv", "text/csv", Encoding.UTF8.GetBytes($"part,on_hand\r\nQA-{i},1\r\n"), ReportExportValues.AttachedType, Guid.CreateVersion7())).Id);
            return list;
        });
        // setup (superuser, triggers off): stamped as cleared, oldest first in creation order
        var stamped = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.file_object f SET content_cleared_at = now() - interval '1 day' + u.n * interval '1 second'
            FROM unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n) WHERE f.org_id = @o AND f.id = u.id
            """, ("ids", ids.ToArray()), ("o", org));
        Assert.Equal(count, stamped);
        var keys = await fx.AsAppAsync(org, cn => Sql.RowsAsync(cn,
            "SELECT storage_key FROM app.file_object WHERE attached_to_type = @t ORDER BY content_cleared_at", ("t", ReportExportValues.AttachedType)));
        Assert.Equal(count, keys.Count);
        return (org, keys);
    }

    [Fact] // item C (RED today: only IOException and UnauthorizedAccessException are caught, so the InvalidOperationException escapes, the unit of work rolls back every content_removed_at already set while the bytes before it are already gone): 5 stamped files, the third one's delete throws InvalidOperationException: the call answers 4, the other four have content_removed_at set and no bytes; the poison row keeps content_removed_at null and its bytes
    public async Task LAST_C_GivenNonIoFailureOnOneDelete_WhenRemoveClearedContent_ThenOthersRemovedAndStampedPoisonLeftNull()
    {
        var (org, keys) = await StampedFilesAsync("r7last-c-poison-" + G6(), 5);
        var poison = keys[2];
        List<string> deletes = [];

        var ex = await Record.ExceptionAsync(async () =>
        {
            var removed = await fx.RunAsync(org, sp =>
            {
                var store = new FailingStore(sp.GetRequiredService<IFileStore>(), poison, () => new InvalidOperationException("QA simulated non-IO store failure (synthetic)"));
                deletes = store.Deletes;
                return ActivatorUtilities.CreateInstance<FileService>(sp, (IFileStore)store).RemoveClearedContentAsync(ReportExportValues.AttachedType);
            });
            Assert.True(removed == 4, $"the call answers the 4 other removals, got {removed}");
        });

        Assert.True(ex is null, $"a non-IO failure of one delete is logged and skipped, never thrown: got {ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal(5, deletes.Count); // every row was tried; the failure did not stop the batch
        Assert.Equal(4L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE content_removed_at IS NOT NULL"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE storage_key = @k AND content_cleared_at IS NOT NULL AND content_removed_at IS NULL", ("k", poison)));
        Assert.True(await StoredKeyAsync(poison), "the poison row keeps its bytes");
        foreach (var k in keys.Where(k => k != poison)) Assert.False(await StoredKeyAsync(k), "removed: the bytes of " + k + " are gone");
    }

    [Fact] // item C (RED today: the job runs ONE removal pass of 200, so 250 stamped files stay with bytes after one sweep): with 450 stamped files, ONE sweep of OrganizationJobs.ClearExpiredReportExportContentAsync removes all 450 (passes of 200, 200, 50)
    public async Task LAST_C_GivenFourHundredFiftyStampedFiles_WhenJobSweptOnce_ThenAllRemovedInPasses()
    {
        var (org, keys) = await StampedFilesAsync("r7last-c-pass-" + G6(), 450);

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().ClearExpiredReportExportContentAsync(org, CancellationToken.None);
        }

        Assert.Equal(450L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE content_removed_at IS NOT NULL"));
        var left = 0;
        foreach (var k in keys) if (await StoredKeyAsync(k)) left++;
        Assert.True(left == 0, $"{left} of the 450 stamped files still have bytes after one sweep");
    }

    // ================================================================================================ item D: the held_skipped count

    /// <summary>A queued report export run to ready (copied from FixR5ReviewTests.ReadyExportAsync): (request id, stored file id).</summary>
    private async Task<(Guid Id, Guid File)> ReadyExportAsync(Rpt.Ctx c)
    {
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock last " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var q = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
        var qText = await q.Content.ReadAsStringAsync();
        Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"setup: queued export request: 202, got {(int)q.StatusCode}: {qText}");
        var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
        await R4Fix.RunQueuedAsync(fx, c.Org);
        var row = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT status || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));
        Assert.True(row.StartsWith("ready|", StringComparison.Ordinal), "setup: the export is ready: " + row);
        return (id, Guid.Parse(row.Split('|')[1]));
    }

    private Task<bool> ClearedAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<bool>(cn, "SELECT content_cleared_at IS NOT NULL FROM app.file_object WHERE id = @f", ("f", file)));

    [Fact] // item D (RED today: the held count lacks the retention-stamp predicate, so the held export whose stamp is still in the future is counted: held_skipped 2): of three expired exports, one unheld with a passed stamp is cleared, one held with a passed stamp is counted, one held with a FUTURE stamp is not: cleared_count 1, held_skipped 1
    public async Task LAST_D_GivenHeldExportWithFutureStamp_WhenSwept_ThenNotCountedInHeldSkipped()
    {
        var c = await Rpt.CtxAsync(fx, "r7last-d-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30), ("content_clear_days", 0));
        var cleared = await ReadyExportAsync(c);
        var heldPassed = await ReadyExportAsync(c);
        var heldFuture = await ReadyExportAsync(c);

        // setup (superuser, triggers off): all three expired a day ago; the stamps of the first two passed, the third's is 30 days ahead
        foreach (var (id, _) in new[] { cleared, heldPassed, heldFuture })
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.report_export_request SET status = 'expired', expires_at = now() - interval '1 day' WHERE org_id = @o AND id = @i",
                ("o", c.Org), ("i", id));
        foreach (var (id, _) in new[] { cleared, heldPassed })
            Assert.True(await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = current_date - 2, status = 'running' WHERE org_id = @o AND record_id = @i",
                ("o", c.Org), ("i", id)) >= 1, "setup: an export has a retention stamp");
        Assert.True(await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = current_date + 30, status = 'running' WHERE org_id = @o AND record_id = @i",
            ("o", c.Org), ("i", heldFuture.Id)) >= 1, "setup: the future-stamped export has a retention stamp");
        // setup (superuser, triggers off): an active per-record legal hold on the stored FILE of the two held exports
        foreach (var (_, file) in new[] { heldPassed, heldFuture })
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO rules.legal_hold (org_id, id, scope_kind, scope_record_id, reason, placed_by, created_by, updated_by)
                VALUES (@o, uuidv7(), 'record', @f, 'QA hold on a stored export file (synthetic)', @u, @u, @u)
                """, ("o", c.Org), ("f", file), ("u", c.AdminId));
        var seq = await Onb.SeqAsync(fx, c.Org);

        var n = await fx.RunAsync(c.Org, sp => sp.GetRequiredService<ReportExportRequestService>().ClearExpiredContentAsync(CancellationToken.None));

        Assert.Equal(1, n);
        Assert.True(await ClearedAsync(c.Org, cleared.File), "the unheld export with a passed stamp is cleared");
        Assert.False(await ClearedAsync(c.Org, heldPassed.File), "the held export keeps its content");
        Assert.False(await ClearedAsync(c.Org, heldFuture.File), "the future-stamped export keeps its content");
        var payload = JsonNode.Parse(Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, "reporting.export.content_cleared", seq)));
        Assert.Equal((decimal?)1m, R3Fix.FindNumber(payload, "cleared_count"));
        Assert.True(R3Fix.FindNumber(payload, "held_skipped") == 1m,
            "held_skipped counts only the held export that would be due (stamp passed), not the one whose stamp is in the future: got " + R3Fix.FindNumber(payload, "held_skipped"));
    }
}
