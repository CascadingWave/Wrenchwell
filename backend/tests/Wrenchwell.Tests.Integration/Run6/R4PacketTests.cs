using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, RPT-17 (record audit packet; r4_contract.md section 0 RPT-17, digest R4.3): needs records.export on ALL sites (403
/// packet_needs_all_sites, nothing queued) AND reports.export (403 otherwise); a request is a queued background job (one per
/// X-Client-Operation-Id); the ZIP holds an HTML readable view, CSV and JSON and the attachment files (hashes equal the uploads, a manifest
/// lists them); the stated record (one work order, 20 history events = comments, 5 attachments of 1 MB) is ready within 60 s; no cost content
/// without work_orders.view_costs; the file goes to the requester only (404 for another administrator); reporting.packet.created once; another
/// organization's record is 404. R4Q1 routes, R4Q7 job. Red until R4.
/// </summary>
public sealed class R4PacketTests(TestDatabase fx)
{
    private sealed record Fx(Ctx C, Guid Wo, byte[][] Files);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Fx? _f;

    private async Task<Fx> FAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_f is not null) return _f;
            var c = await CtxAsync(fx, "r6r4-packet");
            var wo = await OrderAtAsync(fx, c, siteB: false, status: "in_progress");
            for (var i = 1; i <= 20; i++) await R5aQa.CreatedOrOkAsync(await R5bQa.PostWoAsync(c.Admin, wo, $"QA packet note {i:00} (synthetic)", R5bQa.InternalVis), $"comment {i}");
            var files = new byte[5][];
            for (var i = 0; i < 5; i++)
            {
                files[i] = PaddedPdf($"QA packet attachment {i} {Hex(6)}", 1024 * 1024);
                await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(c.Admin, wo, files[i], $"packet-doc-{i}.pdf", "application/pdf"), $"attachment {i}");
            }

            _f = new Fx(c, wo, files);
            return _f;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Dictionary<string, object?> PacketBody(Guid wo, string entityType = "work_order") => new()
    {
        ["kind"] = "record_packet", ["entityType"] = entityType, ["entityId"] = wo, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null,
    };

    private static Task<HttpResponseMessage> RequestAsync(ApiClient c, Guid wo, string? op = null) => Inv.OpPostAsync(c, Exports, PacketBody(wo), op);

    private Task<long> PacketJobsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind IN ('record_packet', 'audit_packet')");

    /// <summary>Requests a packet as <paramref name="c"/>, runs the queue until it is ready (bounded), returns (id, elapsed, zip entries).</summary>
    private async Task<(Guid Id, TimeSpan Elapsed, Dictionary<string, byte[]> Zip)> ReadyPacketAsync(Fx f, ApiClient c)
    {
        var watch = Stopwatch.StartNew();
        var id = Inv.Id(await Ok2xxAsync(await RequestAsync(c, f.Wo), "request packet"));
        JsonObject? job = null;
        for (var i = 0; i < 10 && (job is null || !IsReady(job)); i++)
        {
            await RunQueuedAsync(fx, f.C.Org);
            job = await Inv.StatusAsync(await c.GetAsync($"{Exports}/{id}"), HttpStatusCode.OK, "GET packet");
            Assert.False(IsFailed(job), "the packet did not fail: " + job.ToJsonString());
        }

        watch.Stop();
        Assert.True(job is not null && IsReady(job), "the packet is ready: " + job?.ToJsonString());
        return (id, watch.Elapsed, await UnzipAsync(await DownloadPacketAsync(c, id)));
    }

    [Fact] // RPT-17-AC1 / AC2: one work order with 20 comments and 5 attachments of 1 MB is Ready within 60 s; the ZIP holds an HTML view, CSV, JSON and the 5 files whose SHA-256 equal the uploads; all 20 history notes are present; reporting.packet.created once
    public async Task RPT17_AC1_AC2_GivenStatedRecord_WhenPacketRequested_ThenReadyWithinAMinuteAndComplete()
    {
        var f = await FAsync();
        var seq = await SeqAsync(fx, f.C.Org);
        var (id, elapsed, zip) = await ReadyPacketAsync(f, f.C.Admin);

        Assert.True(elapsed < TimeSpan.FromSeconds(60), $"ready in {elapsed.TotalSeconds:0.0} s (limit 60 s)");
        Assert.Contains(zip.Keys, k => k.EndsWith(".html", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(zip.Keys, k => k.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(zip.Keys, k => k.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        var hashes = zip.Values.Select(Sha256Hex).ToHashSet();
        Assert.All(f.Files, b => Assert.Contains(Sha256Hex(b), hashes));
        var text = string.Join("\n", zip.Where(e => !e.Key.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Select(e => Encoding.UTF8.GetString(e.Value)));
        for (var i = 1; i <= 20; i++) Assert.Contains($"QA packet note {i:00}", text, StringComparison.Ordinal);
        var manifest = zip.FirstOrDefault(e => e.Key.Contains("manifest", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.True(manifest is not null, "a manifest lists the files: " + string.Join(", ", zip.Keys));
        var manifestText = Encoding.UTF8.GetString(manifest!);
        Assert.All(f.Files, b => Assert.Contains(Sha256Hex(b), manifestText, StringComparison.OrdinalIgnoreCase));
        // Run 7 R1a (disclosed test edit): counted for THIS packet's job. The class shares one organization and RPT17_AC7 leaves a queued packet
        // that the queue run here also assembles, so an organization-wide count read 2 whenever AC7 ran first (order dependent, not a product defect)
        Assert.Equal(1L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @j AND seq > @s",
            ("a", PacketCreated), ("j", id), ("s", seq)));
        Assert.DoesNotContain("QA packet note", await AuditTextAsync(fx, f.C.Org, PacketCreated, seq), StringComparison.Ordinal); // no content in the event
        _ = id;
    }

    [Fact] // RPT-17-AC4: records.export on Site A only is 403 packet_needs_all_sites; all sites without reports.export is 403; nothing is queued
    public async Task RPT17_AC4_GivenMissingAllSitesOrReportsExport_WhenRequesting_Then403NothingQueued()
    {
        var f = await FAsync();
        var u1 = await f.C.PermsAsync(fx, "r6r4-pk-u1", [f.C.SiteA], "records.export", "reports.view", "reports.export", "work_orders.view");
        var u2 = await f.C.PermsAsync(fx, "r6r4-pk-u2", [], "records.export", "reports.view", "work_orders.view");
        var jobs = await PacketJobsAsync(f.C.Org);
        await RefusedAnyAsync(await RequestAsync(u1.Client, f.Wo), 403, "named-site records.export", "packet_needs_all_sites");
        Assert.Equal(HttpStatusCode.Forbidden, (await RequestAsync(u2.Client, f.Wo)).StatusCode);
        Assert.Equal(jobs, await PacketJobsAsync(f.C.Org));
    }

    [Fact] // RPT-17-AC7: the same X-Client-Operation-Id twice gives one job and the same packet id
    public async Task RPT17_AC7_GivenSameOperationId_WhenRequestedTwice_ThenOneJob()
    {
        var f = await FAsync();
        var jobs = await PacketJobsAsync(f.C.Org);
        var op = Guid.CreateVersion7().ToString();
        var first = Inv.Id(await Ok2xxAsync(await RequestAsync(f.C.Admin, f.Wo, op), "first request"));
        var second = Inv.Id(await Ok2xxAsync(await RequestAsync(f.C.Admin, f.Wo, op), "replayed request"));
        Assert.Equal(first, second);
        Assert.Equal(jobs + 1, await PacketJobsAsync(f.C.Org));
    }

    [Fact] // RPT-17-AC5 / AC6: a requester without work_orders.view_costs gets no cost file or cost field; another administrator asking for the file gets 404
    public async Task RPT17_AC5_AC6_GivenNoCostVerbAndOtherAdmin_WhenPacketRead_ThenNoCostAndRequesterOnly()
    {
        var f = await FAsync();
        var plain = await f.C.PermsAsync(fx, "r6r4-pk-plain", [], "records.export", "reports.view", "reports.export", "work_orders.view");
        var (id, _, zip) = await ReadyPacketAsync(f, plain.Client);
        Assert.DoesNotContain(zip.Keys, k => k.Contains("cost", StringComparison.OrdinalIgnoreCase));
        var json = string.Join("\n", zip.Where(e => e.Key.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Select(e => Encoding.UTF8.GetString(e.Value)));
        Assert.DoesNotMatch(@"(?i)""[a-z_]*(cost|labor_usd|total_usd)[a-z_]*""\s*:", json);

        var other = await f.C.Admin2.GetAsync($"{Exports}/{id}/file");
        var otherDl = other.StatusCode == HttpStatusCode.NotFound ? other : await f.C.Admin2.GetAsync($"{Exports}/{id}/download");
        Assert.Equal(HttpStatusCode.NotFound, otherDl.StatusCode);
    }

    [Fact] // RPT-17-AC8: a work order of another organization is 404 and nothing is queued
    public async Task RPT17_AC8_GivenOtherOrganizationsRecord_WhenRequested_Then404()
    {
        var f = await FAsync();
        var b = await CtxAsync(fx, "r6r4-packet-b");
        var jobs = await PacketJobsAsync(b.Org);
        Assert.Equal(HttpStatusCode.NotFound, (await RequestAsync(b.Admin, f.Wo)).StatusCode);
        Assert.Equal(jobs, await PacketJobsAsync(b.Org));
    }
}
