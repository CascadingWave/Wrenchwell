using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 Gate 4 fix loop, review items 39 to 41 (QA qa19, red first; Runs/Run7/work/fixitems_r1a.txt, "FIX ITEMS from the review of fix round 2
/// at 4232f8e"). Each test owns its organization; rows are planted by SQL as the superuser (setup only); synthetic data only. Developer's chosen
/// behaviour asserted:
/// - item 39: a saved report whose spec is about 15 KB (and one near SavedReportService.SpecMaxBytes 20480) is queued (202, one request row)
///   and its job compiles that snapshot: the spec moves out of the capped filter into the NEW column app.report_export_request.spec_snapshot
///   (migration M081); the stored filter stays under 16384 bytes. A catalog report queues with spec_snapshot NULL. The column is read by SQL
///   (it is not in the entity yet), so these tests compile today and are red until M081 and the service change land. The spec's bulk is three
///   "part in [...]" filters (each holding the real part ids plus synthetic ids): the filter summary keeps one entry per column, so the
///   summary inside the filter holds only the last of them (disclosed: the size of the stored filter depends on that summary shape).
/// - item 40: PublicIntakeService.AttachAsync refuses an upload to a form already at intake.max_photos (422 attachment_limit), or to a link
///   already at intake.max_unsubmitted_photos_per_link (429 intake_upload_limit), WITHOUT calling IMalwareScanner.ScanAsync (a counting test
///   scanner, as FixR2Tests FIX2_27). The FIX2_27 serialisation (two simultaneous uploads at max - 1: one 201, one 422) is the sibling and is
///   run by the same filter (FixR2Tests.FIX2_27).
/// - item 41: two CONCURRENT identical GET exports above queue_rows by one user create ONE request row (both 202 carry the same id), in each
///   of several rounds (a race test: deterministic in its assertion, but the red is probabilistic today); the budget versus actual export
///   over-cap 422 with a siteId does not say "Choose one site" and still names the row count and the queue_rows figure.
/// </summary>
public sealed class FixR3Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static async Task StatusIsAsync(HttpResponseMessage res, int status, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
    }

    // ================================================================================================ items 39, 41 (queued report exports)

    private async Task<(Rpt.Ctx C, Guid Report)> ExportFixtureAsync(string key, int queueRows = 2, int maxRows = 50)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock R7 fix3 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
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

    private Task<long> SnapshotColumnAsync() =>
        fx.AsAppAsync(null, cn => Sql.ScalarAsync<long>(cn,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'report_export_request' AND column_name = 'spec_snapshot'"));

    /// <summary>"filter bytes|snapshot bytes or null" of a request row (the column read by SQL: not in the entity yet).</summary>
    private Task<string> StoredSizesAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT octet_length(filter::text)::text || '|' || coalesce(octet_length(spec_snapshot::text)::text, 'null') FROM app.report_export_request WHERE id = @i", ("i", id)));

    /// <summary>
    /// A ds_stock spec (columns part, site, on_hand) whose compact JSON is at least <paramref name="targetBytes"/>: three "part in [...]" filters,
    /// each holding every real part id of the organization's stock (so the three stock rows still pass) plus synthetic ids, filled round-robin.
    /// </summary>
    private async Task<(Dictionary<string, object?> Spec, int Bytes)> BigSpecAsync(Guid org, int targetBytes, int? jsonbMax = null)
    {
        var real = await fx.AsAppAsync(org, cn => Sql.RowsAsync(cn, "SELECT DISTINCT part_id::text FROM app.stock_balance ORDER BY 1"));
        Assert.True(real.Count >= 1, "setup: the organization holds stock");
        var lists = new[] { new List<string>(real), new List<string>(real), new List<string>(real) };
        Dictionary<string, object?> Build() => R3Fix.Spec("ds_stock", ["part", "site", "on_hand"], [.. lists.Select(l => R3Fix.F("part", "in", l.ToArray()))]);
        int Size(Dictionary<string, object?> s) => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(s));
        // the jsonb text form adds one space after every separator (no id holds a comma or a colon): the measure of ck_saved_report_spec_size
        int JsonbSize(Dictionary<string, object?> s)
        {
            var t = JsonSerializer.Serialize(s);
            return Encoding.UTF8.GetByteCount(t) + t.Count(ch => ch is ',' or ':');
        }

        var spec = Build();
        for (var i = 0; Size(spec) < targetBytes; i++)
        {
            var l = lists[i % 3];
            Assert.True(l.Count < 200, $"setup: the target {targetBytes} fits three in-lists of at most 200 values");
            l.Add(Guid.NewGuid().ToString());
            var next = Build();
            if (jsonbMax is { } cap && JsonbSize(next) > cap)
            {
                l.RemoveAt(l.Count - 1);
                break;
            }

            spec = next;
        }

        return (spec, Size(spec));
    }

    private async Task<string[]> DownloadLinesAsync(ApiClient c, Guid id)
    {
        var file = await c.GetAsync($"{Onb.ReportExports}/{id}/file");
        var text = new UTF8Encoding(false).GetString(await file.Content.ReadAsByteArrayAsync());
        Assert.True(file.StatusCode == HttpStatusCode.OK, $"download: {(int)file.StatusCode} {text}");
        return Onb.Lines(text);
    }

    [Fact] // fix item 39 (MEDIUM): a saved report whose spec is about 15 KB is queued by POST /reports/exports (202, one row), the stored filter stays under 16384 bytes, the spec is in spec_snapshot, and the job compiles it: ready with the three stock rows (RED today: 422 "The filter is too long to queue", the spec is inside the capped filter; and no column spec_snapshot until M081)
    public async Task FIX3_39_GivenSavedSpecAbout15KB_WhenQueued_ThenAcceptedFilterUnderCapAndJobCompilesTheSnapshot()
    {
        var (c, _) = await ExportFixtureAsync("r7f3-39");
        var (spec, bytes) = await BigSpecAsync(c.Org, 15000);
        Assert.InRange(bytes, 15000, 15600);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock big fix3 " + Onb.Hex(6), spec);

        var id = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }), $"queue the saved report with a {bytes}-byte spec");

        Assert.Equal(1L, await RequestRowsAsync(c.Org));
        Assert.True(await SnapshotColumnAsync() == 1, "app.report_export_request.spec_snapshot exists (M081)");
        var sizes = (await StoredSizesAsync(c.Org, id)).Split('|');
        Assert.True(int.Parse(sizes[0], System.Globalization.CultureInfo.InvariantCulture) < 16384, $"the stored filter stays under 16384 bytes: {sizes[0]}");
        Assert.True(sizes[1] != "null" && int.Parse(sizes[1], System.Globalization.CultureInfo.InvariantCulture) >= 14000, $"the saved spec is in spec_snapshot: {sizes[1]}");

        await R4Fix.RunQueuedAsync(fx, c.Org);

        Assert.Equal("ready|-", await RequestRowAsync(c.Org, id));
        var lines = await DownloadLinesAsync(c.Admin, id);
        Assert.Equal(3, Onb.Cells(lines[0]).Length);
        Assert.True(lines.Length >= 4, "the header and the three stock rows the snapshot's filters keep: " + string.Join(" / ", lines));
    }

    [Fact] // fix item 39 (boundary): the largest saved spec that saves (about 19.9 KB compact: ck_saved_report_spec_size measures the jsonb text, 20480) saves and is queued by POST /reports/exports above queue_rows (202; fix round 3: the GET no longer queues), the filter under 16384, and the job ends ready (RED today: 422 at queue time)
    public async Task FIX3_39_GivenSavedSpecNearSpecMaxBytes_WhenExportedAboveQueueRows_ThenQueuedAndReady()
    {
        var (c, _) = await ExportFixtureAsync("r7f3-39m");
        var (spec, bytes) = await BigSpecAsync(c.Org, 20480, jsonbMax: 20480); // the largest spec the saved_report CHECK accepts (jsonb text <= 20480)
        Assert.InRange(bytes, 19500, 20480);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock max fix3 " + Onb.Hex(6), spec);

        // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): queued through POST /reports/exports (savedReportId) instead of the GET export, which no longer queues
        var id = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }), $"queue the saved report with a {bytes}-byte spec");

        Assert.True(await SnapshotColumnAsync() == 1, "app.report_export_request.spec_snapshot exists (M081)");
        var sizes = (await StoredSizesAsync(c.Org, id)).Split('|');
        Assert.True(int.Parse(sizes[0], System.Globalization.CultureInfo.InvariantCulture) < 16384, $"the stored filter stays under 16384 bytes: {sizes[0]}");
        Assert.True(sizes[1] != "null" && int.Parse(sizes[1], System.Globalization.CultureInfo.InvariantCulture) >= 19000, $"the saved spec is in spec_snapshot: {sizes[1]}");
        await R4Fix.RunQueuedAsync(fx, c.Org);
        Assert.Equal("ready|-", await RequestRowAsync(c.Org, id));
    }

    private static int JsonbTextBytes(Dictionary<string, object?> spec)
    {
        var t = JsonSerializer.Serialize(spec);
        return Encoding.UTF8.GetByteCount(t) + t.Count(ch => ch is ',' or ':'); // jsonb text: one space after every separator (no value holds one)
    }

    private Task<long> SavedNamedAsync(Guid org, string name) => fx.CountAsync(org, "SELECT count(*) FROM app.saved_report WHERE name = @n", ("n", name));

    [Fact] // fix item 39b (discovered defect, qa19): a spec of about 20.1 KB compact passes SavedReportService's compact-JSON check (20480) but its jsonb text breaks ck_saved_report_spec_size: the save answers 422 spec_invalid and stores no row, never the generic 409 of the constraint (RED today: 409 "The change conflicts with related records")
    public async Task FIX3_39b_GivenSavedSpecBetweenCompactAndJsonbLimit_WhenSaved_Then422SpecInvalidNot409()
    {
        var (c, _) = await ExportFixtureAsync("r7f3-39b");
        var (spec, bytes) = await BigSpecAsync(c.Org, 20100);
        var jsonb = JsonbTextBytes(spec);
        Assert.True(bytes <= 20480 && jsonb > 20480, $"setup: compact {bytes} <= 20480 < jsonb text {jsonb}");
        var name = "Stock gap fix3 " + Onb.Hex(6);

        var res = await R3Fix.SaveAsync(c.Admin, name, spec);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"a {bytes}-byte compact spec ({jsonb} bytes as jsonb text): 422, got {(int)res.StatusCode}: {text}");
        Assert.Equal("spec_invalid", (string?)(JsonNode.Parse(text) as JsonObject)?["code"]);
        Assert.Equal(0L, await SavedNamedAsync(c.Org, name));
    }

    [Fact] // fix item 39b sibling: the largest spec whose jsonb text fits 20480 (about 19.9 KB compact) saves (201/200) and its row is stored
    public async Task FIX3_39b_GivenSavedSpecUnderJsonbLimit_WhenSaved_ThenSaved()
    {
        var (c, _) = await ExportFixtureAsync("r7f3-39bs");
        var (spec, bytes) = await BigSpecAsync(c.Org, 20480, jsonbMax: 20480);
        Assert.InRange(bytes, 19500, 20480);
        var name = "Stock fit fix3 " + Onb.Hex(6);
        await R3Fix.SaveOkAsync(c.Admin, name, spec);
        Assert.Equal(1L, await SavedNamedAsync(c.Org, name));
    }

    [Fact] // fix item 39 sibling: a catalog report is queued (202) with spec_snapshot NULL (RED until M081: no column)
    public async Task FIX3_39_GivenCatalogReport_WhenQueued_ThenSpecSnapshotNull()
    {
        var (c, _) = await ExportFixtureAsync("r7f3-39c");
        var id = await QueuedIdAsync(await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { reportCode = "RW-PT-01" }), "queue the catalog report");
        Assert.True(await SnapshotColumnAsync() == 1, "app.report_export_request.spec_snapshot exists (M081)");
        Assert.Equal("null", (await StoredSizesAsync(c.Org, id)).Split('|')[1]);
    }

    // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): the two concurrent requests are POST /reports/exports with DIFFERENT operation ids, the same report and the
    // same filter (sort r{round}, kept in the stored query), since a GET export no longer queues; what it proves (the locked duplicate check) is unchanged.
    [Fact] // fix item 41 (LOW): two CONCURRENT identical queue requests above queue_rows by one user (cloned clients, two operation ids) give one request row and the same id, in each of 8 rounds
    public async Task FIX3_41_GivenTwoConcurrentIdenticalExports_WhenRequestedTogether_ThenOneRequestRowAndSameId()
    {
        const int rounds = 8;
        var (c, _) = await ExportFixtureAsync("r7f3-41");
        var outcomes = new List<string>();
        for (var round = 1; round <= rounds; round++)
        {
            var body = new { reportCode = "RW-PT-01", filter = new Dictionary<string, object?> { ["sort"] = $"r{round}" } }; // the sort value is ignored by the compile and kept in the stored query: one key per round
            var a = c.Admin.Clone(fx.Api);
            var b = c.Admin.Clone(fx.Api);
            using var barrier = new Barrier(2);
            Task<HttpResponseMessage> Go(ApiClient x) => Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(30));
                return await Onb.OpPostAsync(x, Onb.ReportExports, body, Guid.NewGuid().ToString());
            });

            var res = await Task.WhenAll(Go(a), Go(b));
            var ids = new List<Guid>();
            for (var i = 0; i < res.Length; i++) ids.Add(await QueuedIdAsync(res[i], $"round {round} request {i + 1}"));
            var rows = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_export_request WHERE filter->'query'->>'sort' = @s", ("s", $"r{round}"));
            outcomes.Add($"round {round}: {(ids[0] == ids[1] ? "same id" : "two ids")}, {rows} row(s)");
        }

        var wrong = outcomes.Where(o => !o.EndsWith("same id, 1 row(s)", StringComparison.Ordinal)).ToList();
        Assert.True(wrong.Count == 0, $"each round: one request row, both answers the same id; wrong: {string.Join("; ", wrong)}");
        Assert.Equal((long)rounds, await RequestRowsAsync(c.Org));
    }

    // ------------------------------------------------------------------------------------------------ item 41 (budget export over-cap text)

    private async Task<Rpt.Ctx> BudgetFixtureAsync(string key)
    {
        var (c, _) = await ExportFixtureAsync(key, queueRows: 2);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById("America/Chicago", out var z) ? z : TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
        var chicago = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var month = new DateOnly(chicago.Year, chicago.Month, 1);
        foreach (var (cat, amount) in new[] { ("labor", 1000.00m), ("parts", 400.00m), ("other", 100.00m) })
        {
            await Inv.OkAsync(await Rpt.WriteAsync(c.Admin, R2Fix.Budgets, new Dictionary<string, object?>
            {
                ["siteId"] = c.SiteA, ["periodStart"] = Rpt.Day(month), ["category"] = cat, ["amountUsd"] = amount, ["note"] = "QA R7 fix3 plan (synthetic)", ["reason"] = null,
            }), $"set the {cat} budget");
        }

        return c;
    }

    private static async Task<(string Detail, int Rows, int Queue)> OverCapAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"{what}: 422, got {(int)res.StatusCode}: {text}");
        var o = JsonNode.Parse(text) as JsonObject;
        var detail = (string?)o?["detail"] ?? string.Empty;
        var rows = (int?)o?["rowCount"] ?? -1;
        var queue = (int?)o?["queueRows"] ?? -1;
        Assert.True(rows > queue && queue == 2, $"{what}: the refusal carries rowCount over queueRows 2: {text}");
        return (detail, rows, queue);
    }

    [Fact] // fix item 41 (LOW): the budget versus actual export over queue_rows WITH a siteId answers 422 whose text does not tell the user to choose one site, and still names the row count and the queue_rows figure (RED today: "Choose one site to narrow it.")
    public async Task FIX3_41_GivenBudgetExportOverCapWithSite_WhenExported_ThenTextDoesNotSayChooseOneSite()
    {
        var c = await BudgetFixtureAsync("r7f3-41b");
        var (detail, rows, queue) = await OverCapAsync(await c.Admin.GetAsync(R3Fix.ExportPath("RW-CO-03", $"siteId={c.SiteA}")), "budget export at Site A over queue_rows");
        Assert.DoesNotContain("Choose one site", detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(rows.ToString(System.Globalization.CultureInfo.InvariantCulture), detail, StringComparison.Ordinal);
        Assert.Contains(queue.ToString(System.Globalization.CultureInfo.InvariantCulture), detail, StringComparison.Ordinal);
        Assert.Equal(0L, await RequestRowsAsync(c.Org)); // the budget export never queues
    }

    [Fact] // fix item 41 sibling: without a siteId the budget export over queue_rows is still 422 naming the counts, and nothing is queued
    public async Task FIX3_41_GivenBudgetExportOverCapAllSites_WhenExported_Then422NamingTheCounts()
    {
        var c = await BudgetFixtureAsync("r7f3-41ba");
        var (detail, rows, _) = await OverCapAsync(await c.Admin.GetAsync(R3Fix.ExportPath("RW-CO-03")), "budget export at all sites over queue_rows");
        Assert.Contains(rows.ToString(System.Globalization.CultureInfo.InvariantCulture), detail, StringComparison.Ordinal);
        Assert.Equal(0L, await RequestRowsAsync(c.Org));
    }

    // ================================================================================================ item 40 (cheap limit pre-check before the scan)

    /// <summary>A scanner that counts its calls and answers pending at once.</summary>
    private sealed class CountingScanner : IMalwareScanner
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public bool IsConfigured => true;

        public Task<ScanVerdict> ScanAsync(byte[] content, string contentType, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(ScanVerdict.Pending);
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

    private WebApplicationFactory<Program> ScannerHost(CountingScanner scanner)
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
                    'QA R7 fix3 intake (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", r.Org), ("id", setId), ("a", r.O.Admin2Id), ("c", r.O.Org.AdminId));
        foreach (var (k, v, u) in values)
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, 'number', @v, @u, 'QA R7 fix3 intake (synthetic)', current_date - 1, @c, @c)
                """, ("o", r.Org), ("s", setId), ("k", k), ("v", v), ("u", u), ("c", r.O.Org.AdminId));
        }
    }

    private static async Task RefusedAsync(HttpResponseMessage res, int status, string code, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status} {code}, got {(int)res.StatusCode}: {text}");
        Assert.Equal(code, (string?)(JsonNode.Parse(text) as JsonObject)?["code"]);
    }

    [Fact] // fix item 40 (MEDIUM): intake.max_photos 1 and the form already holds one photo: a further upload to that form is 422 attachment_limit and the scanner is NOT called for it (RED today: the scan runs before the per-form count, the scanner is called twice)
    public async Task FIX3_40_GivenFormAtMaxPhotos_WhenAnotherUpload_Then422AndScannerNotCalled()
    {
        var key = "r7-fix3-i40a-" + G6();
        var r = await RqQa.SetupAsync(fx, key);
        await IntakeRuleAsync(r, ("intake.max_photos", 1m, "photos"), ("intake.max_unsubmitted_photos_per_link", 100m, "photos"), ("intake.max_unsubmitted_mb_per_link", 500m, "MB"));
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var scanner = new CountingScanner();
        await using var host = ScannerHost(scanner);
        var photo = Images.Jpeg(withExif: false);
        var c = RqQa.PublicClient(fx, host);
        var f = await RqQa.FormAsync(c, link.Token);

        await StatusIsAsync(await UploadAsync(c, link.Token, f.FormToken, photo, "first.jpg"), 201, "the first photo (at max_photos 1)");
        Assert.Equal(1, scanner.Calls); // control: an accepted upload is scanned

        await RefusedAsync(await UploadAsync(c, link.Token, f.FormToken, photo, "second.jpg"), 422, "attachment_limit", "a photo past max_photos");
        Assert.True(scanner.Calls == 1, $"the refused upload is not scanned: the scanner was called {scanner.Calls - 1} time(s) for it");
    }

    [Fact] // fix item 40 (MEDIUM): intake.max_unsubmitted_photos_per_link 1 and the link already holds one unsubmitted photo: an upload to a FRESH form of that link is 429 intake_upload_limit and the scanner is NOT called for it (RED today: the scan runs before the per-link ceiling)
    public async Task FIX3_40_GivenLinkAtCeiling_WhenUploadToFreshForm_Then429AndScannerNotCalled()
    {
        var key = "r7-fix3-i40b-" + G6();
        var r = await RqQa.SetupAsync(fx, key);
        await IntakeRuleAsync(r, ("intake.max_photos", 5m, "photos"), ("intake.max_unsubmitted_photos_per_link", 1m, "photos"), ("intake.max_unsubmitted_mb_per_link", 500m, "MB"));
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var scanner = new CountingScanner();
        await using var host = ScannerHost(scanner);
        var photo = Images.Jpeg(withExif: false);
        var c1 = RqQa.PublicClient(fx, host);
        var f1 = await RqQa.FormAsync(c1, link.Token);
        await StatusIsAsync(await UploadAsync(c1, link.Token, f1.FormToken, photo, "first.jpg"), 201, "the first photo of the link (ceiling 1)");
        Assert.Equal(1, scanner.Calls); // control: an accepted upload is scanned

        var c2 = RqQa.PublicClient(fx, host);
        var f2 = await RqQa.FormAsync(c2, link.Token);
        await RefusedAsync(await UploadAsync(c2, link.Token, f2.FormToken, photo, "second.jpg"), 429, "intake_upload_limit", "a photo past the per-link ceiling");
        Assert.True(scanner.Calls == 1, $"the refused upload is not scanned: the scanner was called {scanner.Calls - 1} time(s) for it");
    }
}
