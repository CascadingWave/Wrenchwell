using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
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
/// Run 7 fix round 3, the independent review of a783ab9 (fixitems_fixround.txt items 1 to 4), QA qa28, red first. The Developer's fix
/// contract (as relayed, with the two later changes for items 3 and 4):
/// - REV_1 (FR-R7-2, HIGH): the snapshot holder (ExportPlan.BeginSnapshotAsync: an UNPOOLED connection, application_name
///   'wrenchwell-export-snapshot', an open REPEATABLE READ transaction) never outlives the HTTP request, on success or on any refusal:
///   over max_rows (422 export_too_large), a site filter not in view (404), a GET report export over queue_rows (422
///   export_queue_required). Measured in pg_stat_activity by a superuser connection, filtered by application_name AND by the test
///   database (datname = current_database()), so a parallel run is never counted; a short poll (2 s) lets the server drop closed
///   connections. A test that sees a leak terminates exactly those backends (same two filters) in its finally, so a red run does not
///   exhaust the server's connections for later tests (cleanup, never an assertion).
/// - REV_2 (FR-R7-2): public static TimeSpan ExportPlan.SnapshotHolderIdleTimeout (default 10 minutes, unit file); with it set to 1 s and the
///   export event delayed 2.5 s (a decorated IAuditWriter, the FixR4SnapshotTests seam) the holder is gone before the read adopts it: 503
///   export_snapshot_expired and NO assets.export.created committed. The member is reached by reflection so this file compiles before it.
/// - REV_3 (FR-R7-8, contract change): the anonymous upload body bound is the LINK's organization's own intake.max_photo_mb in force (its
///   override, else the platform value), capped at 50 MB, plus 1 MB; no cache. A malformed multipart body within the bound answers 400
///   upload_malformed (not 413). Organization rules are planted as R2aPublicIntakeTests.IntakeRulesAsync does (superuser setup).
/// - REV_4 (FR-R7-1, contract change: M083 app.file_object.content_removed_at): RemoveClearedContentAsync takes stamped rows whose bytes are
///   not yet removed, OLDEST stamp first, 200 per call, and sets content_removed_at once the bytes are gone; a failed delete is retried
///   first next call. ClearExpiredContentAsync leaves held rows out of its SELECT, so 1,500 held exports ordered first never starve 3 due
///   ones. Seam: FileService is built with ActivatorUtilities inside the fixture's unit of work with a decorated IFileStore (one key throws;
///   every DeleteAsync key recorded). Bulk rows are planted by superuser SQL with triggers off (setup only, commented at each use).
/// Each test owns its organization; synthetic data only.
/// </summary>
public sealed class FixR5ReviewTests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    // ================================================================================================ item 1: holder connections

    private const string HolderApp = "wrenchwell-export-snapshot";

    private const string HolderFilter = "application_name = @a AND datname = current_database()";

    /// <summary>The snapshot holder connections of THIS test database (superuser read of pg_stat_activity).</summary>
    private async Task<long> HoldersAsync()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM pg_stat_activity WHERE {HolderFilter}", ("a", HolderApp));
    }

    /// <summary>Polls (up to <paramref name="ms"/>) until at most <paramref name="atMost"/> holders remain; returns the last count.</summary>
    private async Task<long> SettledHoldersAsync(long atMost, int ms = 2000)
    {
        var n = await HoldersAsync();
        for (var waited = 0; n > atMost && waited < ms; waited += 100)
        {
            await Task.Delay(100);
            n = await HoldersAsync();
        }

        return n;
    }

    /// <summary>
    /// Cleanup after a red result only: ends the leaked holder backends of THIS test database (application_name and datname filters, never a
    /// bare match), so later tests keep their connections. Never part of an assertion.
    /// </summary>
    private async Task TerminateLeakedHoldersAsync()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE {HolderFilter}", ("a", HolderApp));
    }

    /// <summary>An organization with three exportable assets and three open locations at its site; exports max_rows <paramref name="maxRows"/>.</summary>
    private async Task<(Guid Org, ApiClient Admin)> EntityOrgAsync(string key, int maxRows)
    {
        var (o, admin) = await Onb.OrgAsync(fx, key + "-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", maxRows));
        var cls = await fx.ClassAsync(org, "Pump rev " + Onb.Hex(4));
        var room = await fx.LocationAsync(org, o.Org.SiteId, "Room rev " + Onb.Hex(4));
        var hex = Onb.Hex(6).ToUpperInvariant();
        for (var i = 1; i <= 3; i++) await fx.AssetAsync(org, cls, room, $"R{hex}-{i}");
        for (var i = 1; i <= 2; i++) await fx.LocationAsync(org, o.Org.SiteId, $"Rev loc {hex} {i}"); // with the room: three open locations
        return (org, admin);
    }

    /// <summary>A report context with three stock rows, a saved stock report, and reporting.export max_rows / queue_rows.</summary>
    private async Task<(Rpt.Ctx C, Guid Report)> ReportOrgAsync(string key, int maxRows, int queueRows)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock rev " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", maxRows), ("queue_rows", queueRows), ("export_retention_days", 30));
        return (c, report);
    }

    /// <summary>
    /// The refused request of <paramref name="path"/>: (client, route, expected status, expected code). Setup per path; the refusal itself is
    /// asserted by the caller so a red result is about the holder, never about the setup.
    /// </summary>
    private async Task<(ApiClient Client, string Route, int Status, string Code)> RefusalAsync(string path)
    {
        const string assets = Onb.ApiV1 + "/assets/export.csv";
        const string locations = Onb.ApiV1 + "/locations/export.csv";
        switch (path)
        {
            case "assets-over-max-rows":
            {
                var (_, admin) = await EntityOrgAsync("r7rev1-ac", maxRows: 2);
                return (admin, assets, 422, "export_too_large");
            }
            case "locations-over-max-rows":
            {
                var (_, admin) = await EntityOrgAsync("r7rev1-lc", maxRows: 2);
                return (admin, locations, 422, "export_too_large");
            }
            case "assets-site-not-in-view":
            {
                // another organization's site is invisible under RLS: the K314 404, after BeginSnapshotAsync
                var (_, admin) = await EntityOrgAsync("r7rev1-as", maxRows: 50000);
                return (admin, $"{assets}?siteId={fx.Bravo.SiteId}", 404, string.Empty);
            }
            case "locations-site-not-in-view":
            {
                var (_, admin) = await EntityOrgAsync("r7rev1-ls", maxRows: 50000);
                return (admin, $"{locations}?siteId={fx.Bravo.SiteId}", 404, string.Empty);
            }
            case "catalog-over-max-rows":
            {
                var (c, _) = await ReportOrgAsync("r7rev1-cm", maxRows: 2, queueRows: 1);
                return (c.Admin, R3Fix.ExportPath("RW-PT-01"), 422, "export_too_large");
            }
            case "catalog-over-queue-rows":
            {
                var (c, _) = await ReportOrgAsync("r7rev1-cq", maxRows: 50, queueRows: 2);
                return (c.Admin, R3Fix.ExportPath("RW-PT-01"), 422, "export_queue_required");
            }
            case "saved-over-queue-rows":
            {
                var (c, report) = await ReportOrgAsync("r7rev1-sq", maxRows: 50, queueRows: 2);
                return (c.Admin, $"{R3Fix.Saved}/{report}/export", 422, "export_queue_required");
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(path), path, "unknown refusal path");
        }
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage res, int status, string code, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status && (code.Length == 0 || R3Fix.HasCode(body, code)),
            $"setup: {what} is refused {status} {code}, got {(int)res.StatusCode}: {Trim(body)}");
    }

    [Theory] // REV-1 (RED today on every path but the two queue_rows ones: EnsureCapAsync's 422 and EnsureSiteInViewAsync's 404 throw after BeginSnapshotAsync opened the holder, which nothing releases, so an idle-in-transaction 'wrenchwell-export-snapshot' connection stays for up to 120 s; the queue_rows paths are siblings, green today: ExportOrQueueAsync releases before its 422): after the refused HTTP export ends, no holder connection of this test database remains
    [InlineData("assets-over-max-rows")]
    [InlineData("locations-over-max-rows")]
    [InlineData("assets-site-not-in-view")]
    [InlineData("locations-site-not-in-view")]
    [InlineData("catalog-over-max-rows")]
    [InlineData("catalog-over-queue-rows")]
    [InlineData("saved-over-queue-rows")]
    public async Task REV_1_GivenRefusedExport_WhenRequestEnds_ThenNoSnapshotHolderConnectionRemains(string path)
    {
        var (client, route, status, code) = await RefusalAsync(path);
        var before = await SettledHoldersAsync(0);
        var after = before;
        try
        {
            var res = await client.GetAsync(route);
            await AssertRefusedAsync(res, status, code, path);

            after = await SettledHoldersAsync(before);

            Assert.True(after <= before,
                $"{path}: {after} '{HolderApp}' connection(s) of this test database after the refused request ended (before: {before}); the holder must be released on every refusal");
        }
        finally
        {
            if (after > before) await TerminateLeakedHoldersAsync();
        }
    }

    [Fact] // REV-1 (RED today: each refusal leaks one holder connection): 50 refused exports (alternating assets over max_rows 422 and locations site not in view 404) leave the holder count unchanged; the loop stops early (fails) once more than 5 holders have leaked, so a red run cannot exhaust the server's connections
    public async Task REV_1_GivenFiftyRefusedExports_WhenAllEnded_ThenHolderCountUnchanged()
    {
        var (_, admin) = await EntityOrgAsync("r7rev1-50", maxRows: 2);
        var before = await SettledHoldersAsync(0);
        var after = before;
        var sent = 0;
        try
        {
            for (var i = 0; i < 50; i++)
            {
                var overCap = i % 2 == 0;
                var res = await admin.GetAsync(overCap ? Onb.ApiV1 + "/assets/export.csv" : $"{Onb.ApiV1}/locations/export.csv?siteId={fx.Bravo.SiteId}");
                await AssertRefusedAsync(res, overCap ? 422 : 404, overCap ? "export_too_large" : string.Empty, $"refused export {i + 1}");
                sent++;
                if (sent % 10 == 0 && await HoldersAsync() > before + 5) break; // fail fast (asserted below)
            }

            after = await SettledHoldersAsync(before);

            Assert.True(after == before,
                $"after {sent} refused exports: {after} '{HolderApp}' connection(s) of this test database (before: {before}); a refused request must not leave one behind");
            Assert.Equal(50, sent);
        }
        finally
        {
            if (after > before) await TerminateLeakedHoldersAsync();
        }
    }

    [Fact] // REV-1 sibling (green today): a successful assets export read to the end leaves no holder connection
    public async Task REV_1_GivenSuccessfulAssetsExport_WhenReadToEnd_ThenNoSnapshotHolderConnectionRemains()
    {
        var (_, admin) = await EntityOrgAsync("r7rev1-ok", maxRows: 50000);
        var before = await SettledHoldersAsync(0);

        var sheet = await R3Fix.StreamedCsvAsync(admin, Onb.ApiV1 + "/assets/export.csv");

        Assert.Equal(3, sheet.DataRows);
        Assert.True(await SettledHoldersAsync(before) <= before, "no holder connection after a finished export");
    }

    // ================================================================================================ item 2: holder expiry

    /// <summary>ExportPlan.SnapshotHolderIdleTimeout (public static TimeSpan, property or field), by reflection: (get, set), or null when absent.</summary>
    internal static (Func<TimeSpan> Get, Action<TimeSpan> Set)? HolderTimeoutMember()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        if (typeof(ExportPlan).GetProperty("SnapshotHolderIdleTimeout", flags) is { PropertyType: var pt } p && pt == typeof(TimeSpan) && p.CanWrite)
            return (() => (TimeSpan)p.GetValue(null)!, v => p.SetValue(null, v));
        if (typeof(ExportPlan).GetField("SnapshotHolderIdleTimeout", flags) is { FieldType: var ft, IsInitOnly: false, IsLiteral: false } f && ft == typeof(TimeSpan))
            return (() => (TimeSpan)f.GetValue(null)!, v => f.SetValue(null, v));
        return null;
    }

    /// <summary>Waits <paramref name="delay"/> BEFORE the first audit row of <paramref name="action"/> is written (the holder sits idle meanwhile).</summary>
    private sealed class DelayingAuditWriter(IAuditWriter inner, string action, TimeSpan delay) : IAuditWriter
    {
        public async Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default)
        {
            if (entry.Action == action) await Task.Delay(delay, ct);
            return await inner.WriteAsync(entry, ct);
        }
    }

    [Fact] // REV-2 (RED today: ExportPlan.SnapshotHolderIdleTimeout does not exist; and the holder's idle timeout is a fixed 120 s, so the export streams 200): with the holder timeout at 1 s and the export event delayed 2.5 s, the assets export answers 503 export_snapshot_expired, NO assets.export.created is committed, and no holder connection remains
    public async Task REV_2_GivenHolderExpiredBeforeRead_WhenAssetsExported_Then503SnapshotExpiredAndNoExportEvent()
    {
        var member = HolderTimeoutMember();
        Assert.True(member is not null, "public static TimeSpan ExportPlan.SnapshotHolderIdleTimeout (settable) exists (review item 2): not found");
        var (org, admin) = await EntityOrgAsync("r7rev2", maxRows: 50000);
        _ = fx.Api;
        await using var host = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IAuditWriter>(sp => new DelayingAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp), "assets.export.created", TimeSpan.FromMilliseconds(2500)))));
        var client = admin.Clone(host);
        var seq = await Onb.SeqAsync(fx, org);
        var before = await SettledHoldersAsync(0);
        var timeout = member!.Value;
        var original = timeout.Get();
        var after = before;
        try
        {
            timeout.Set(TimeSpan.FromSeconds(1));

            var res = await client.GetAsync(Onb.ApiV1 + "/assets/export.csv");

            var body = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.ServiceUnavailable && R3Fix.HasCode(body, "export_snapshot_expired"),
                $"the holder ended before the read adopted it: 503 export_snapshot_expired, got {(int)res.StatusCode}: {Trim(body)}");
            Assert.Equal(0L, await Onb.AuditSinceAsync(fx, org, "assets.export.created", seq));
            after = await SettledHoldersAsync(before);
            Assert.True(after <= before, $"no holder connection after the 503 ({after}, before {before})");
        }
        finally
        {
            timeout.Set(original);
            if (after > before) await TerminateLeakedHoldersAsync();
        }
    }

    // ================================================================================================ item 3: anonymous upload bound

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The Development host with the holding scanner (photos accepted), as FixR4Tests.HoldHost; client addresses per client.</summary>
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

    private const long MiB = 1024 * 1024;

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", "p.jpg");
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    /// <summary>The platform intake.max_photo_mb in force (rule data, the platform rule set).</summary>
    private Task<long> PlatformMaxPhotoMbAsync(Guid org) =>
        fx.CountAsync(org, """
            SELECT v.value_number::bigint FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.status = 'approved' AND v.rule_key = 'intake.max_photo_mb' ORDER BY s.version DESC LIMIT 1
            """);

    private Task<long> FilesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    /// <summary>
    /// A request context whose organization has its own approved requests.intake version holding intake.max_photo_mb =
    /// <paramref name="ownMb"/> (superuser setup, as R2aPublicIntakeTests.IntakeRulesAsync; other keys fall back to the platform per key),
    /// an enabled link and the platform value.
    /// </summary>
    private async Task<(Tq.Ctx X, RqQa.Link Link, SmtpSink Sink, long PlatformMb)> OwnPhotoLimitAsync(string key, Func<long, long> ownMb)
    {
        var r = await RqQa.SetupAsync(fx, key);
        var platform = await PlatformMaxPhotoMbAsync(r.Org);
        Assert.True(platform > 0, "setup: the platform intake.max_photo_mb is read from rule data");
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 'requests.intake', 1, 'QA organization photo size (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", r.Org), ("id", setId), ("a", r.O.Admin2Id), ("c", r.O.Org.AdminId));
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @s, 'intake.max_photo_mb', 'number', @v, 'MB', 'QA organization photo size (synthetic)', current_date - 1, @c, @c)
            """, ("o", r.Org), ("s", setId), ("v", (decimal)ownMb(platform)), ("c", r.O.Org.AdminId));
        var x = await Tq.SetupAsync(fx, key);
        var sink = new SmtpSink();
        return (x, await Tq.OpenLinkAsync(x, sink), sink, platform);
    }

    [Fact] // REV-3 (RED today: the pre-token bound is the PLATFORM value + 1 MB, so 413): an organization whose own intake.max_photo_mb is the platform value + 10 accepts a photo of the platform value + 5 MiB (201; above the platform bound, within its own)
    public async Task REV_3_GivenOrgOwnMaxPhotoAbovePlatform_WhenPhotoAbovePlatformButWithinOwnUploaded_ThenAccepted()
    {
        var (_, link, sink, platform) = await OwnPhotoLimitAsync("r7rev3-own-" + G6(), p => p + 10);
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);
        var photo = Images.Jpeg(withExif: false, padding: (int)((platform + 5) * MiB));

        var res = await UploadAsync(c, link.Token, f.FormToken, photo);

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created,
            $"a {photo.Length}-byte photo (platform {platform} MB, organization {platform + 10} MB): 201, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.True(Guid.TryParse((string?)(JsonNode.Parse(body) as JsonObject)?["attachmentId"], out _), body);
    }

    [Fact] // REV-3 (sibling, green today because today's bound is lower; it pins the 50 MB ceiling after the fix): an organization whose own value is 80 MB still gets 413 for a body of 52 MiB (above 50 MB + 1 MB), nothing stored
    public async Task REV_3_GivenOrgOwnMaxPhotoAboveCeiling_WhenBodyAboveFiftyOneMegabytes_Then413AndNothingStored()
    {
        var (x, link, sink, _) = await OwnPhotoLimitAsync("r7rev3-cap-" + G6(), _ => 80);
        await using var sinkInUse = sink;
        var c = RqQa.PublicClient(fx, HoldHost());
        await RqQa.FormAsync(c, link.Token);
        var files = await FilesAsync(x.Org);

        var res = await c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{link.Token}/attachments",
            new ZeroContent(52 * MiB, "multipart/form-data; boundary=qa28rev3boundary"));

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"a 52 MiB body (organization 80 MB, ceiling 50 MB + 1 MB): 413, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Theory] // REV-3 (RED today: every InvalidDataException of the form reader becomes 413, and a stream error is not a 400): a malformed multipart body far within the bound (no boundary; a boundary whose body is not multipart) answers 400 upload_malformed, not 413; nothing stored
    [InlineData("no-boundary")]
    [InlineData("garbage-body")]
    public async Task REV_3_GivenMalformedMultipartWithinBound_WhenUploaded_Then400UploadMalformed(string kind)
    {
        var x = await Tq.SetupAsync(fx, "r7rev3-bad-" + kind + "-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx, HoldHost());
        await RqQa.FormAsync(c, link.Token);
        var files = await FilesAsync(x.Org);
        var content = new ByteArrayContent(Encoding.ASCII.GetBytes("this is not a multipart body, synthetic QA bytes\r\n"));
        content.Headers.TryAddWithoutValidation("Content-Type", kind == "no-boundary" ? "multipart/form-data" : "multipart/form-data; boundary=qa28rev3boundary");

        var res = await c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{link.Token}/attachments", content);

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.BadRequest && R3Fix.HasCode(body, "upload_malformed"),
            $"{kind}: a malformed multipart body within the bound: 400 upload_malformed, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    // ================================================================================================ item 4: content removal and the sweep

    /// <summary>The store with one failing key (throws) and a record of every DeleteAsync key, in order.</summary>
    private sealed class RecordingStore(IFileStore inner, string? failKey) : IFileStore
    {
        public List<string> Deletes { get; } = [];

        public Task PutAsync(string key, byte[] content, CancellationToken ct = default) => inner.PutAsync(key, content, ct);

        public Task<byte[]?> GetAsync(string key, CancellationToken ct = default) => inner.GetAsync(key, ct);

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);

        public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        {
            Deletes.Add(key);
            if (key == failKey) throw new IOException("QA simulated file store failure (synthetic)");
            return inner.DeleteAsync(key, ct);
        }
    }

    /// <summary>
    /// One call of FileService.RemoveClearedContentAsync in the organization's unit of work, its store decorated (<paramref name="failKey"/>
    /// throws; every DeleteAsync key recorded in order): (the call's answer, the keys tried).
    /// </summary>
    private async Task<(int Removed, List<string> Deletes)> RemoveWithAsync(Guid org, string? failKey)
    {
        List<string> deletes = [];
        var removed = await fx.RunAsync(org, sp =>
        {
            var store = new RecordingStore(sp.GetRequiredService<IFileStore>(), failKey);
            deletes = store.Deletes;
            return ActivatorUtilities.CreateInstance<FileService>(sp, (IFileStore)store).RemoveClearedContentAsync(ReportExportValues.AttachedType);
        });
        return (removed, deletes);
    }

    private async Task<bool> StoredKeyAsync(string key)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileStore>().ExistsAsync(key);
    }

    [Fact] // REV-4 (RED today: the 200 MOST RECENT stamps are taken each call and nothing is marked: the first call removes the newest 200, the second removes 0, the 49 oldest are never reached, and content_removed_at stays null): 250 stamped report-export files, the OLDEST one's delete throws: two calls remove the other 249 (content_removed_at set, bytes gone), the failing one keeps content_removed_at null and its bytes and is the first key tried in each call; a third call (store healthy) tries only that key and removes it
    public async Task REV_4_GivenTwoHundredFiftyStampedFilesAndOneFailingDelete_WhenRemovedTwiceThenAgain_ThenOldestFirstAndRetried()
    {
        var (o, _) = await Onb.OrgAsync(fx, "r7rev4-rm-" + G6());
        var org = o.Org.OrgId;
        // setup: 250 stored files of the report export kind (synthetic bytes), in creation order (uuid v7 ids)
        var ids = await fx.RunAsync(org, async sp =>
        {
            var files = sp.GetRequiredService<IFileService>();
            var list = new List<Guid>();
            for (var i = 0; i < 250; i++)
                list.Add((await files.StoreAsync($"qa-rev4-{i}.csv", "text/csv", Encoding.UTF8.GetBytes($"part,on_hand\r\nQA-{i},1\r\n"), ReportExportValues.AttachedType, Guid.CreateVersion7())).Id);
            return list;
        });
        // setup (superuser, triggers off): phase 1 already stamped them, the first created the OLDEST stamp, one second apart
        var stamped = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.file_object f SET content_cleared_at = now() - interval '1 day' + u.n * interval '1 second'
            FROM unnest(@ids::uuid[]) WITH ORDINALITY AS u(id, n) WHERE f.org_id = @o AND f.id = u.id
            """, ("ids", ids.ToArray()), ("o", org));
        Assert.Equal(250, stamped);
        var keys = await fx.AsAppAsync(org, cn => Sql.RowsAsync(cn,
            "SELECT storage_key FROM app.file_object WHERE attached_to_type = @t ORDER BY content_cleared_at", ("t", ReportExportValues.AttachedType)));
        Assert.Equal(250, keys.Count);
        var failKey = keys[0];

        var (removed1, first) = await RemoveWithAsync(org, failKey);
        var (removed2, second) = await RemoveWithAsync(org, failKey);

        Assert.True(removed1 + removed2 == 249, $"two calls remove the 249 deletable files: {removed1} + {removed2}");
        Assert.True(first.FirstOrDefault() == failKey && second.FirstOrDefault() == failKey,
            "each call tries the OLDEST pending stamp first (the failing key)");
        Assert.Equal(249L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE content_removed_at IS NOT NULL"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE content_cleared_at IS NOT NULL AND content_removed_at IS NULL"));
        Assert.True(await StoredKeyAsync(failKey), "the file whose delete failed keeps its bytes");
        var left = 0;
        foreach (var k in keys.Skip(1)) if (await StoredKeyAsync(k)) left++;
        Assert.True(left == 0, $"{left} of the 249 other files still have bytes in the store");

        var (removed3, third) = await RemoveWithAsync(org, failKey: null);

        Assert.Equal(1, removed3);
        Assert.Equal(new[] { failKey }, third); // rows removed once are never selected again
        Assert.False(await StoredKeyAsync(failKey), "retried: the bytes are gone");
        Assert.Equal(250L, await fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE content_removed_at IS NOT NULL"));
    }

    private async Task<(Guid Id, Guid File)> ReadyExportAsync(Rpt.Ctx c)
    {
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock rev4 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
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

    /// <summary>A superuser scalar with triggers off (setup reads of rows planted that way).</summary>
    private async Task<long> SuperCountAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(c, sql, p);
    }

    [Fact] // REV-4 (RED today: the sweep pages 5 x 200 due rows in expiry order and checks holds per row, so 1,500 held exports ordered first fill every page and the 3 due ones are never reached: 0 cleared): one sweep clears the 3 unheld due exports and counts held_skipped 1500; no held file is stamped
    public async Task REV_4_GivenFifteenHundredHeldExportsAheadOfThreeDue_WhenSweptOnce_ThenThreeClearedAndHeldCounted()
    {
        var c = await Rpt.CtxAsync(fx, "r7rev4-sw-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30), ("content_clear_days", 0));
        var (template, templateFile) = await ReadyExportAsync(c);
        var due = new List<(Guid Id, Guid File)>();
        for (var i = 0; i < 3; i++) due.Add(await ReadyExportAsync(c));

        // setup (superuser, triggers off): the 3 due exports expired a day ago, their retention stamps passed (ready -> expired is the
        // sweep's own first entry, ExpireReportExportsAsync)
        foreach (var (id, _) in due)
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.report_export_request SET expires_at = now() - interval '1 day' WHERE org_id = @o AND id = @i", ("o", c.Org), ("i", id));
            Assert.True(await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = current_date - 2, status = 'running' WHERE org_id = @o AND record_id = @i",
                ("o", c.Org), ("i", id)) >= 1, "setup: a due export has a retention stamp");
        }

        // setup (superuser, triggers off): the template export expired 20 days ago with a passed stamp, then 1,499 copies of it (request,
        // stored file row, retention stamp; new ids, new job ids, the stamp 'running'), expired 10 days ago (+n s): all ordered BEFORE the due
        // ones. The copies' storage keys hold no bytes (phase 1 only stamps rows; it never touches the store).
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.report_export_request SET status = 'expired', expires_at = now() - interval '20 days' WHERE org_id = @o AND id = @i", ("o", c.Org), ("i", template));
        Assert.True(await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = current_date - 2, status = 'running' WHERE org_id = @o AND record_id = @i",
            ("o", c.Org), ("i", template)) >= 1, "setup: the template export has a retention stamp");
        await fx.SuperExecWithoutTriggersAsync("""
            WITH g AS MATERIALIZED (SELECT n, uuidv7() AS rid, uuidv7() AS fid, uuidv7() AS jid FROM generate_series(1, 1499) n),
            f AS (INSERT INTO app.file_object
                  SELECT (jsonb_populate_record(fo, jsonb_build_object('id', g.fid, 'storage_key', fo.storage_key || '-qa28-' || g.n, 'attached_to_id', g.rid))).*
                  FROM app.file_object fo CROSS JOIN g WHERE fo.org_id = @o AND fo.id = @sf RETURNING 1),
            r AS (INSERT INTO app.report_export_request
                  SELECT (jsonb_populate_record(q, jsonb_build_object('id', g.rid, 'file_id', g.fid, 'background_job_id', g.jid, 'status', 'expired',
                          'expires_at', now() - interval '10 days' + g.n * interval '1 second'))).*
                  FROM app.report_export_request q CROSS JOIN g WHERE q.org_id = @o AND q.id = @s RETURNING 1),
            st AS (INSERT INTO rules.retention_stamp
                   SELECT (jsonb_populate_record(t, jsonb_build_object('id', uuidv7(), 'record_id', g.rid, 'status', 'running'))).*
                   FROM rules.retention_stamp t CROSS JOIN g WHERE t.org_id = @o AND t.record_id = @s RETURNING 1)
            SELECT (SELECT count(*) FROM f) + (SELECT count(*) FROM r) + (SELECT count(*) FROM st)
            """, ("o", c.Org), ("s", template), ("sf", templateFile));
        // setup (superuser, triggers off): an active per-record legal hold on the stored FILE of the template and of every copy (record type
        // file: the second hold check of the sweep); the due exports are not held
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO rules.legal_hold (org_id, id, scope_kind, scope_record_id, reason, placed_by, created_by, updated_by)
            SELECT r.org_id, uuidv7(), 'record', r.file_id, 'QA hold on a stored export file (synthetic)', @u, @u, @u
            FROM app.report_export_request r WHERE r.org_id = @o AND r.status = 'expired' AND r.expires_at < now() - interval '5 days'
            """, ("o", c.Org), ("u", c.AdminId));
        Assert.Equal(1500L, await SuperCountAsync("""
            SELECT count(*) FROM app.report_export_request r JOIN app.file_object f ON f.org_id = r.org_id AND f.id = r.file_id
            JOIN rules.retention_stamp s ON s.org_id = r.org_id AND s.record_id = r.id AND s.retain_until < current_date AND s.status = 'running'
            JOIN rules.legal_hold h ON h.org_id = r.org_id AND h.scope_record_id = r.file_id AND h.released_at IS NULL
            WHERE r.org_id = @o AND r.status = 'expired' AND r.expires_at < now() - interval '5 days' AND f.content_cleared_at IS NULL
            """, ("o", c.Org)));
        var seq = await Onb.SeqAsync(fx, c.Org);

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            // the Worker's expiry entry first (the 3 due exports: ready -> expired)
            await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().ExpireReportExportsAsync(c.Org, CancellationToken.None);
        }

        var cleared = await fx.RunAsync(c.Org, sp => sp.GetRequiredService<ReportExportRequestService>().ClearExpiredContentAsync(CancellationToken.None));

        var dueCleared = 0;
        foreach (var (_, file) in due)
            if (await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<bool>(cn, "SELECT content_cleared_at IS NOT NULL FROM app.file_object WHERE id = @f", ("f", file)))) dueCleared++;
        Assert.True(cleared == 3 && dueCleared == 3, $"one sweep clears the 3 unheld due exports behind 1,500 held ones: returned {cleared}, {dueCleared} stamped");
        Assert.Equal(0L, await SuperCountAsync("""
            SELECT count(*) FROM app.file_object f JOIN rules.legal_hold h ON h.org_id = f.org_id AND h.scope_record_id = f.id AND h.released_at IS NULL
            WHERE f.org_id = @o AND f.content_cleared_at IS NOT NULL
            """, ("o", c.Org)));
        var payload = JsonNode.Parse(Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, "reporting.export.content_cleared", seq)));
        Assert.Equal((decimal?)3m, R3Fix.FindNumber(payload, "cleared_count"));
        Assert.Equal((decimal?)1500m, R3Fix.FindNumber(payload, "held_skipped"));
    }
}
