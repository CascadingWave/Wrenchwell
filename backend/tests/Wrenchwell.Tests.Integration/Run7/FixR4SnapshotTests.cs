using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3 FR-R7-2 (export count and read in ONE snapshot), QA qa25, red first. The Developer's chosen behaviour:
/// ExportPlan.BeginSnapshotAsync commits what the request did so far and re-opens the tenant scope at REPEATABLE READ before the count;
/// ExportPlan.StreamAsync then does not commit-and-reopen: the count, the export audit event and the one ordered read are in the same
/// REPEATABLE READ transaction, committed when the rows have been read, or when the stream is abandoned (the event still commits). Used by
/// the interactive streamed exports (assets, locations, asset classes, stock, automation run log, the report builder catalog and saved
/// exports at or under queue_rows).
/// Seam (deterministic, as qa20's G4CseTests.G4_CSE_02 and qa22's CrR2Tests.CR2_3): the host's IAuditWriter is decorated; right after the
/// export's created event (i.e. after the count, before the read) rows are changed from a SEPARATE superuser connection with triggers off and
/// COMMITTED: (a) a row inserted or made exportable after the count is NOT in the file, (b) a row deleted or made non-exportable after the
/// count IS still in the file; the file is the snapshot at the count: the same rows and the event's rowCount. Rows sort so that today's
/// LIMIT-to-the-count read shows the difference (a late row sorts first). (c) a client that stops reading after the first bytes still leaves
/// the one export event committed (raw request with ResponseHeadersRead; the session cookie of the signed-in ApiClient is read by reflection,
/// test seam only). Each test owns its organization; setup rows are planted by SQL (setup only); synthetic data only.
/// </summary>
public sealed class FixR4SnapshotTests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private const string SystemActor = "01900000-0000-7000-8000-000000000001";

    // ------------------------------------------------------------------------------------------------ seam

    /// <summary>Runs <see cref="OnExport"/> once, right after the first audit row of <see cref="Action"/> is written.</summary>
    private sealed class ExportHook(string action)
    {
        private int _fired;

        public string Action { get; } = action;

        public Func<Task>? OnExport { get; set; }

        public bool Fired => Volatile.Read(ref _fired) == 1;

        public async Task AfterAsync(AuditEntry entry)
        {
            if (entry.Action != Action || OnExport is null) return;
            if (Interlocked.Exchange(ref _fired, 1) == 1) return;
            await OnExport();
        }
    }

    private sealed class HookedAuditWriter(IAuditWriter inner, ExportHook hook) : IAuditWriter
    {
        public async Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default)
        {
            var r = await inner.WriteAsync(entry, ct);
            await hook.AfterAsync(entry);
            return r;
        }
    }

    private WebApplicationFactory<Program> HookHost(ExportHook hook)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IAuditWriter>(sp => new HookedAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp), hook))));
    }

    private static long Counted(string payload)
    {
        var node = JsonNode.Parse(payload);
        return (long)(R3Fix.FindNumber(node, "rowCount") ?? R3Fix.FindNumber(node, "row_count") ?? -1);
    }

    /// <summary>The number of data lines of <paramref name="text"/> that contain <paramref name="token"/>.</summary>
    private static int RowsWith(string text, string token) => Onb.Lines(text).Skip(1).Count(l => l.Contains(token, StringComparison.Ordinal));

    /// <summary>
    /// Asserts the file is the snapshot at the count: every stable row exactly once, the late row absent, the data rows equal to the export
    /// event's rowCount and to the exportable total measured before the export.
    /// </summary>
    private static void AssertSnapshot(string what, string text, int dataRows, IReadOnlyList<string> stable, string late, long counted, long before)
    {
        var missing = stable.Where(t => RowsWith(text, t) != 1).ToList();
        var lateRows = RowsWith(text, late);
        Assert.True(counted == before, $"{what}: setup: the export event counts the exportable rows before the change ({before}), got rowCount {counted}");
        Assert.True(missing.Count == 0 && lateRows == 0 && dataRows == counted,
            $"{what}: the file is the snapshot at the count: each of [{string.Join(", ", stable)}] once (wrong: [{string.Join(", ", missing)}]), "
            + $"{late} absent ({lateRows} rows), {dataRows} data rows = rowCount {counted}. File:\n{text}");
    }

    // ================================================================================================ (a) and (b): assets and locations

    [Theory] // FR-R7-2 (a)/(b): three exportable rows counted; between the count and the read a separate committed change inserts a row or makes one exportable (it sorts first), or deletes or makes non-exportable a counted row: the file is the snapshot at the count (RED today: the read is a fresh transaction, so the late row is in the file and pushes a counted row out, or the removed row is missing)
    [InlineData("assets", "insert")]
    [InlineData("assets", "made-exportable")]
    [InlineData("assets", "made-non-exportable")]
    [InlineData("assets", "delete")]
    [InlineData("locations", "made-exportable")]
    [InlineData("locations", "made-non-exportable")]
    [InlineData("locations", "delete")]
    public async Task FR_R7_2_GivenRowsChangeAfterTheCount_WhenModuleExported_ThenFileIsTheSnapshotAtTheCount(string module, string change)
    {
        var (o, admin) = await Onb.OrgAsync(fx, $"r7fr4-2-{module[..3]}-{change[..4]}-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var hex = Onb.Hex(6).ToUpperInvariant();
        var stable = new List<(string Token, Guid Id)>();
        var late = $"A{hex}-L"; // sorts before every stable row (tag / name order)
        Guid lateId = Guid.Empty;
        string action, route, exportable;
        Func<Task> onExport;
        if (module == "assets")
        {
            var cls = await fx.ClassAsync(org, "Pump fr4 " + Onb.Hex(4));
            var room = await fx.LocationAsync(org, o.Org.SiteId, "Room fr4 " + Onb.Hex(4));
            for (var i = 1; i <= 3; i++)
            {
                var tag = $"M{hex}-{i}";
                stable.Add((tag, await fx.AssetAsync(org, cls, room, tag)));
            }

            if (change == "made-exportable")
            {
                lateId = await fx.AssetAsync(org, cls, room, late);
                // setup: the late asset retired before the count (outside the export without includeRetired)
                await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE org_id = @o AND id = @i", ("o", org), ("i", lateId));
            }

            (action, route) = ("assets.export.created", Onb.ApiV1 + "/assets/export.csv");
            exportable = "SELECT count(*) FROM app.asset WHERE status NOT IN ('retired', 'disposed')";
            var victim = stable[1].Id;
            onExport = change switch
            {
                "insert" => () => fx.SuperExecWithoutTriggersAsync($"""
                    WITH a AS (
                      INSERT INTO app.asset (org_id, id, short_code, tag, name, asset_class_id, location_id, created_by, updated_by)
                      VALUES (@o, uuidv7(), @code, @tag, 'Test asset ' || @tag, @cls, @loc, '{SystemActor}', '{SystemActor}')
                      RETURNING org_id, id)
                    INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth) SELECT org_id, id, id, 0 FROM a
                    """, ("o", org), ("code", "F4" + Onb.Hex(8)), ("tag", late), ("cls", cls), ("loc", room)),
                "made-exportable" => () => fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'in_service', retired_at = NULL WHERE org_id = @o AND id = @i", ("o", org), ("i", lateId)),
                "made-non-exportable" => () => fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE org_id = @o AND id = @i", ("o", org), ("i", victim)),
                _ => () => fx.SuperExecWithoutTriggersAsync("""
                    WITH c AS (DELETE FROM app.asset_closure WHERE org_id = @o AND (descendant_id = @i OR ancestor_id = @i))
                    DELETE FROM app.asset WHERE org_id = @o AND id = @i
                    """, ("o", org), ("i", victim)),
            };
        }
        else
        {
            for (var i = 1; i <= 3; i++)
            {
                var name = $"M{hex} {i}";
                stable.Add((name, await fx.LocationAsync(org, o.Org.SiteId, name)));
            }

            late = $"A{hex} L";
            if (change == "made-exportable") lateId = await fx.LocationAsync(org, o.Org.SiteId, late, status: "closed");
            (action, route) = ("locations.export.created", Onb.ApiV1 + "/locations/export.csv");
            exportable = "SELECT count(*) FROM app.location_node WHERE NOT is_root AND status <> 'closed'";
            var victim = stable[1].Id;
            onExport = change switch
            {
                "made-exportable" => () => fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET status = 'active' WHERE org_id = @o AND id = @i", ("o", org), ("i", lateId)),
                "made-non-exportable" => () => fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET status = 'closed' WHERE org_id = @o AND id = @i", ("o", org), ("i", victim)),
                _ => () => fx.SuperExecWithoutTriggersAsync("""
                    WITH c AS (DELETE FROM app.location_closure WHERE org_id = @o AND descendant_id = @i)
                    DELETE FROM app.location_node WHERE org_id = @o AND id = @i
                    """, ("o", org), ("i", victim)),
            };
        }

        var before = await fx.CountAsync(org, exportable);
        var hook = new ExportHook(action);
        await using var host = HookHost(hook);
        var client = admin.Clone(host);
        var seq = await Onb.SeqAsync(fx, org);
        hook.OnExport = onExport;

        var sheet = await R3Fix.StreamedCsvAsync(client, route);

        Assert.True(hook.Fired, $"setup: the hook ran after {action} (between the count and the read)");
        Assert.True(await fx.CountAsync(org, exportable) != before, "setup: the change after the count was committed (the exportable total moved)");
        var created = Assert.Single(await Onb.PayloadsSinceAsync(fx, org, action, seq));
        AssertSnapshot($"{module} export, {change} after the count", sheet.Text, sheet.DataRows, [.. stable.Select(s => s.Token)], late, Counted(created), before);
    }

    // ================================================================================================ (a) and (b): the report builder catalog export

    [Theory] // FR-R7-2 (a)/(b) report builder: the catalog export RW-PT-01 (stock on hand, at or under queue_rows) counts three stock rows; between the count and the read a separate committed change gives a fourth part stock (it sorts first) or empties a counted row: the file is the snapshot at the count (RED today: the stream reads in a fresh transaction LIMITed to the count)
    [InlineData("made-exportable")]
    [InlineData("made-non-exportable")]
    public async Task FR_R7_2_GivenStockChangesAfterTheCount_WhenCatalogReportExported_ThenFileIsTheSnapshotAtTheCount(string change)
    {
        var c = await Rpt.CtxAsync(fx, $"r7fr4-2r-{change[..4]}-" + G6());
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 1000), ("export_retention_days", 30));
        var hex = Onb.Hex(6).ToUpperInvariant();
        var stable = new List<(string Token, Guid Part)>();
        for (var i = 1; i <= 3; i++)
        {
            var (part, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
            stable.Add(($"M{hex}-{i}", part));
        }

        var late = $"A{hex}-L";
        var latePart = Guid.Empty;
        var numbered = new List<(string Token, Guid Part)>(stable);
        if (change == "made-exportable")
        {
            (latePart, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 4m);
            numbered.Add((late, latePart));
        }

        // setup: part numbers that sort the late part first
        foreach (var (token, part) in numbered)
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.part SET part_number = @n WHERE org_id = @o AND id = @p", ("n", token), ("o", c.Org), ("p", part));
        // setup: the late part's stock emptied before the count (on_hand 0 is outside ds_stock); made-non-exportable has no late part
        if (change == "made-exportable")
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 0 WHERE org_id = @o AND part_id = @p", ("o", c.Org), ("p", latePart));

        const string exportable = "SELECT count(*) FROM app.stock_balance WHERE on_hand <> 0";
        var before = await fx.CountAsync(c.Org, exportable);
        var hook = new ExportHook(R3Fix.ExportCreatedRpt);
        await using var host = HookHost(hook);
        var client = c.Admin.Clone(host);
        var seq = await Onb.SeqAsync(fx, c.Org);
        hook.OnExport = change == "made-exportable"
            ? () => fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 4 WHERE org_id = @o AND part_id = @p", ("o", c.Org), ("p", latePart))
            : () => fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 0 WHERE org_id = @o AND part_id = @p", ("o", c.Org), ("p", stable[1].Part));

        var sheet = await R3Fix.StreamedCsvAsync(client, R3Fix.ExportPath("RW-PT-01"));

        Assert.True(hook.Fired, $"setup: the hook ran after {R3Fix.ExportCreatedRpt} (between the count and the read)");
        Assert.True(await fx.CountAsync(c.Org, exportable) != before, "setup: the change after the count was committed (the exportable total moved)");
        var created = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, R3Fix.ExportCreatedRpt, seq));
        AssertSnapshot($"RW-PT-01 export, {change} after the count", sheet.Text, sheet.DataRows, [.. stable.Select(s => s.Token)], late, Counted(created), before);
    }

    // ================================================================================================ (c) the client walks away

    /// <summary>
    /// GET <paramref name="path"/> as <paramref name="as"/> with ResponseHeadersRead, read about <paramref name="bytes"/> bytes and dispose the
    /// response (the client stops reading). Returns the status and the bytes read.
    /// </summary>
    private static async Task<(HttpStatusCode Status, int Read)> ReadThenAbandonAsync(WebApplicationFactory<Program> host, ApiClient @as, string path, int bytes)
    {
        // test seam: the signed-in client's cookie jar (ApiClient keeps it private; it offers no streamed read)
        var jar = (Dictionary<string, string>)typeof(ApiClient).GetField("_cookies", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(@as)!;
        using var http = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Add("Cookie", string.Join("; ", jar.Select(kv => $"{kv.Key}={kv.Value}")));
        foreach (var h in @as.Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var read = 0;
        try
        {
            if (res.StatusCode != HttpStatusCode.OK) return (res.StatusCode, 0);
            await using var body = await res.Content.ReadAsStreamAsync();
            var buffer = new byte[bytes];
            while (read < bytes)
            {
                var n = await body.ReadAsync(buffer.AsMemory(read, bytes - read));
                if (n == 0) break;
                read += n;
            }

            return (res.StatusCode, read);
        }
        finally
        {
            res.Dispose(); // the client walks away mid-stream
        }
    }

    [Fact] // FR-R7-2 (c): 3,000 assets (a file far larger than the in-memory response buffer); the client reads the first 512 bytes and disposes the response: the one assets.export.created event with rowCount 3000 is committed all the same (sibling, green today: the event commits before the first byte; it must stay so when the event shares the read's REPEATABLE READ transaction)
    public async Task FR_R7_2_GivenClientStopsAfterFirstBytes_WhenAssetsExported_ThenExportEventCommitted()
    {
        const int planted = 3000;
        var (o, admin) = await Onb.OrgAsync(fx, "r7fr4-2c-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var cls = await fx.ClassAsync(org, "Pump fr4c " + Onb.Hex(4));
        var room = await fx.LocationAsync(org, o.Org.SiteId, "Room fr4c " + Onb.Hex(4));
        var p = "W" + Onb.Hex(6).ToUpperInvariant();
        // setup: the assets planted in one statement as the application role (the same columns as fx.AssetAsync), committed
        await fx.AsAppAsync(org, async conn =>
        {
            await Sql.ExecAsync(conn, $"""
                INSERT INTO app.asset (org_id, id, short_code, tag, name, asset_class_id, location_id, created_by, updated_by)
                SELECT @o, uuidv7(), @p || lpad(g::text, 5, '0'), @p || '-' || lpad(g::text, 5, '0'),
                       'QA walk-away asset with a long enough name to fill the stream ' || g, @cls, @loc, '{SystemActor}', '{SystemActor}'
                FROM generate_series(1, {planted}) g
                """, ("o", org), ("p", p), ("cls", cls), ("loc", room));
            await Sql.ExecAsync(conn, "INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth) SELECT org_id, id, id, 0 FROM app.asset WHERE org_id = @o AND tag LIKE @p || '-%'",
                ("o", org), ("p", p));
            return true;
        }, commit: true);
        var seq = await Onb.SeqAsync(fx, org);

        var (status, read) = await ReadThenAbandonAsync(fx.Api, admin, Onb.ApiV1 + "/assets/export.csv", 512);

        Assert.True(status == HttpStatusCode.OK && read > 0, $"setup: the export started streaming (status {(int)status}, {read} bytes read)");
        // the server finishes the abandoned request on its own time: wait for the event (bounded)
        List<string> events = [];
        for (var i = 0; i < 60; i++)
        {
            events = await Onb.PayloadsSinceAsync(fx, org, "assets.export.created", seq);
            if (events.Count > 0) break;
            await Task.Delay(500);
        }

        Assert.True(events.Count == 1, $"one assets.export.created committed after the client walked away after {read} bytes; found {events.Count}");
        Assert.Equal((long)planted, Counted(events[0]));
    }
}
