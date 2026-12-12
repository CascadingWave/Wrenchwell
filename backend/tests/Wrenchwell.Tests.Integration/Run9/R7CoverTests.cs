using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-48 (packet cover sheet from a pack-defined list of required items; D1, D23, SAF-48a: the RPT-17 record_packet only) and AM-23-AC1
/// (the amendment is true in the product), red first. Contract: R7Support.cs T1, T3. "Depot North" is x.South (America/Chicago); "Truck 12" an asset
/// there. The Fleet fixture pack is test_pack_cover (switched on 2027-01-04); its list for assets names the certificate, the registration and the
/// brake inspection (item kind "record", each satisfied by a pack record of a fixture type with a valid_through field). The packet is requested on
/// 2027-03-15 09:00 local (CDT, 14:00Z). AC3's claim-word scan of the cover strings is in the structural Run9RoundR7Tests. Synthetic data only.
/// </summary>
public sealed class R7CoverTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, R6Q.AssetRef Truck);

    private async Task<W> FleetAsync(string key, bool allPresent = false)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        await CoverPackOnAsync(fx, x);
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
        await CoverRecordAsync(x, CertType, truck.Id, "issued_on", "2026-09-10", "2027-09-10", "Annual inspection certificate TRK-12");
        await CoverRecordAsync(x, RegType, truck.Id, "issued_on", "2026-03-01", allPresent ? "2028-02-29" : "2027-02-28", "Registration TRK-12");
        if (allPresent) await CoverRecordAsync(x, BrakeType, truck.Id, "performed_on", "2027-03-01", "2028-03-01", "Brake inspection TRK-12");
        Now = R5.Chi(2027, 3, 15, 9);
        return new W(x, truck);
    }

    private static string CoverSection(Dictionary<string, byte[]> zip)
    {
        var html = Encoding.UTF8.GetString(zip["index.html"]);
        var m = Regex.Match(html, @"(?is)<h2[^>]*>\s*Cover sheet.*?(?=<h2|</body>|$)");
        return m.Success ? m.Value : string.Empty;
    }

    private Task<long> PacketJobsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet'");

    [Fact] // PEN-48-AC1 / AM-23-AC1: Truck 12 on 2027-03-15 09:00 local: cover.json and the FIRST section of index.html list the certificate present (found 2026-09-10, valid through 2027-09-10), the registration expired (2027-02-28), the brake inspection missing; counts 1, 1, 1; the as-of time and the fixed footer; manifest.json carries the same cover
    public async Task PEN48_AC1_GivenFleetListAndRecords_WhenPacketRequested_ThenCoverPresentExpiredMissingWithDates()
    {
        var w = await FleetAsync("r7c-ac1");
        var (_, _, job, zip) = await PacketAsync(w.X, w.X.AdminA, "asset", w.Truck.Id);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        var cover = Json(zip!, "cover.json");
        Assert.True(cover is not null, "the ZIP has cover.json: " + string.Join(", ", zip!.Keys));

        var cert = CoverItem(cover, "annual_inspection_certificate");
        Assert.Equal("present", S(cert, "status"));
        Assert.Equal("2026-09-10", S(cert, "found_on"));
        Assert.Equal("2027-09-10", S(cert, "valid_through"));
        Assert.Equal("Annual inspection certificate", S(cert, "label"));
        var reg = CoverItem(cover, "registration_document");
        Assert.Equal("expired", S(reg, "status"));
        Assert.Equal("2027-02-28", S(reg, "valid_through"));
        var brake = CoverItem(cover, "brake_inspection");
        Assert.Equal("missing", S(brake, "status"));
        Assert.Null(S(brake, "found_on"));
        var counts = P(cover, "counts");
        Assert.Equal((1L, 1L, 1L), (N(counts, "present"), N(counts, "missing"), N(counts, "expired")));
        Assert.Equal("2027-03-15", S(cover, "as_of_local_date"));
        Assert.Equal("America/Chicago", S(cover, "time_zone"));
        Assert.Equal(Utc(2027, 3, 15, 14), At(P(cover, "as_of_utc")));
        Assert.Equal(Footer, S(cover, "footer"));

        Assert.Contains("Cover sheet", FirstSection(zip!), StringComparison.Ordinal);
        var section = CoverSection(zip!);
        foreach (var text in new[] { "Annual inspection certificate", "2026-09-10", "2027-09-10", "Registration document", "2027-02-28", "Brake inspection record", "present", "expired", "missing", Footer })
            Assert.Contains(text, section, StringComparison.Ordinal);

        var manifest = Json(zip!, "manifest.json");
        Assert.True(P(manifest, "cover") is JsonObject, "manifest.json carries the cover object");
        Assert.Equal(P(cover, "counts")!.ToJsonString(), P(P(manifest, "cover"), "counts")!.ToJsonString());
        Assert.Equal(Arr(cover, "items").Length, Arr(P(manifest, "cover"), "items").Length);
    }

    [Fact] // PEN-48-AC2: the Fleet pack switched off at Depot North (site override): the packet is built as before, cover null and no cover section
    public async Task PEN48_AC2_GivenPackOffAtSite_WhenPacketRequested_ThenNoCover()
    {
        var w = await FleetAsync("r7c-ac2");
        Now = R5.Chi(2027, 3, 14, 8);
        var packId = Guid.Parse((string)(await PackViewAsync(w.X.AdminA, CoverPack))["packId"]!);
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, packId, "off", w.X.South, "Fleet pack paused at Depot North (QA)"), "switch the cover pack off at the site");
        Now = R5.Chi(2027, 3, 15, 9);
        var (_, _, job, zip) = await PacketAsync(w.X, w.X.AdminA, "asset", w.Truck.Id);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        Assert.False(zip!.ContainsKey("cover.json"), "no cover.json with the pack off at the site");
        var manifest = Json(zip, "manifest.json")!;
        Assert.True(manifest.ContainsKey("cover") && manifest["cover"] is null, "manifest.json cover is null: " + manifest.ToJsonString()[..Math.Min(400, manifest.ToJsonString().Length)]);
        Assert.DoesNotContain("Cover sheet", Encoding.UTF8.GetString(zip["index.html"]), StringComparison.Ordinal);
        Assert.Contains(zip.Keys, k => k == "index.html"); // control: the packet itself is built
    }

    [Fact] // PEN-48-AC2 (negative): seed content naming item_kind "photo_roll" is refused (registration, or switch-on 422 packet_item_kind_unknown) and no list row is written
    public async Task PEN48_AC2_GivenUnknownItemKind_WhenSeedApplied_ThenRefusedNoRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7c-ac2k");
        bool accepted;
        try
        {
            accepted = await R3Sig.ExtraPackAsync(fx, "test_pack_cover_bad", BadKindManifest);
        }
        catch (Exception e) when (e.ToString().Contains(KindUnknown, StringComparison.Ordinal))
        {
            accepted = false;
        }

        if (accepted)
        {
            await R9Calc.RefusedAsync(await R3Sig.SwitchPackAsync(x.AdminA, "test_pack_cover_bad", "on"), 422, KindUnknown, null, "switch on a pack whose list names photo_roll");
        }

        Assert.Equal(0L, await RowsAsync(fx, x.Org, "packet_required_item"));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, ItemRegistered));
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM app.packet_required_item WHERE item_kind = 'photo_roll'"));
    }

    [Fact] // PEN-48-AC3: a cover of 3 present items and none missing or expired still carries the fixed footer and none of the claim words (compliant, passed, approved, certified as meeting)
    public async Task PEN48_AC3_GivenAllPresent_WhenRendered_ThenFooterAndNoClaimWords()
    {
        var w = await FleetAsync("r7c-ac3", allPresent: true);
        var (_, _, job, zip) = await PacketAsync(w.X, w.X.AdminA, "asset", w.Truck.Id);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        var cover = Json(zip!, "cover.json")!;
        var counts = P(cover, "counts");
        Assert.Equal((3L, 0L, 0L), (N(counts, "present"), N(counts, "missing"), N(counts, "expired")));
        Assert.Equal(Footer, S(cover, "footer"));
        var section = CoverSection(zip!);
        Assert.Contains(Footer, section, StringComparison.Ordinal);
        foreach (var word in ClaimWords)
        {
            Assert.DoesNotContain(word, cover.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(word, section, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // PEN-48-AC4: B's administrator asking for a packet of A's Truck 12 gets 404 not_found and no job row; B's own asset packet has cover null; B never sees A's list rows; A's out-of-site user is refused with no job (negative control: A's administrator gets the cover)
    public async Task PEN48_AC4_GivenOtherOrganizationAndOutOfSite_WhenPacketRequested_Then404NoJobAndNoCover()
    {
        var a = await FleetAsync("r7c-ac4a");
        var b = await R2Pack.OrgAsync(fx, "r7c-ac4b");
        Now = R5.Chi(2027, 3, 15, 9);
        var bTruck = await R6Q.AssetAsync(fx, b, b.South, "Truck 12", "TRK-12");
        var (aJobs, bJobs) = (await PacketJobsAsync(a.X.Org), await PacketJobsAsync(b.Org));

        var unknown = await NotFoundAsync(await RequestPacketAsync(b.AdminA, "asset", Guid.CreateVersion7()), "packet of an unknown asset");
        Assert.Equal(unknown, await NotFoundAsync(await RequestPacketAsync(b.AdminA, "asset", a.Truck.Id), "B asks for A's Truck 12"));
        Assert.Contains(Problem404, unknown, StringComparison.Ordinal);
        Assert.Equal((aJobs, bJobs), (await PacketJobsAsync(a.X.Org), await PacketJobsAsync(b.Org)));

        var (_, _, bJob, bZip) = await PacketAsync(b, b.AdminA, "asset", bTruck.Id);
        Assert.True(bZip is not null, "B's own packet is ready: " + bJob.ToJsonString());
        Assert.False(bZip!.ContainsKey("cover.json"), "B has no list: no cover");
        Assert.True(Json(bZip, "manifest.json")!["cover"] is null, "B's manifest cover is null");

        var bList = await TextAsync(await b.AdminA.GetAsync($"{RequiredItems}?record_type=asset&recordType=asset"));
        foreach (var marker in new[] { "annual_inspection_certificate", "registration_document", "brake_inspection", "Annual inspection certificate" })
            Assert.DoesNotContain(marker, bList, StringComparison.Ordinal);

        // A's administrator limited to Main Plant (no grant at Depot North): refused (RPT-17 needs records.export on all sites; see the spec-accuracy note), no job
        var outOfSite = await RequestPacketAsync(a.X.OutOfSite, "asset", a.Truck.Id);
        Assert.True(outOfSite.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"out-of-site packet: 404 (entry) or 403 packet_needs_all_sites (RPT-17), got {(int)outOfSite.StatusCode}");
        Assert.Equal(aJobs, await PacketJobsAsync(a.X.Org));

        // negative control: A's administrator gets the packet with the cover and sees the list
        var (_, _, aJob, aZip) = await PacketAsync(a.X, a.X.AdminA, "asset", a.Truck.Id);
        Assert.True(aZip is not null && aZip.ContainsKey("cover.json"), "A's packet carries the cover: " + aJob.ToJsonString());
        Assert.Contains("annual_inspection_certificate", await TextAsync(await a.X.AdminA.GetAsync($"{RequiredItems}?record_type=asset&recordType=asset")), StringComparison.Ordinal);
    }

    [Fact] // PEN-48-AC5: reporting.packet.cover_built carries the counts and is written with the job's completion; with that audit write refused the job is failed and no file is stored; switch-on wrote one reporting.packet_item.registered per list row
    public async Task PEN48_AC5_GivenCover_WhenJobCompletesOrAuditFails_ThenEventInSameTransaction()
    {
        var w = await FleetAsync("r7c-ac5");
        var listRows = await RowsAsync(fx, w.X.Org, "packet_required_item");
        Assert.Equal(15L, listRows); // 3 asset items and 12 work order items of the fixture
        Assert.Equal(listRows, await AuditAsync(fx, w.X.Org, ItemRegistered));

        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, CoverBuilt, () => PacketAsync(w.X, w.X.AdminA, "asset", w.Truck.Id));
        Assert.Null(failed.Zip);
        Assert.True(Run6.R4Fix.IsFailed(failed.Job), "the job is failed when the cover audit row cannot be written: " + failed.Job.ToJsonString());
        Assert.NotEqual(HttpStatusCode.OK, (await w.X.AdminA.GetAsync($"{Exports}/{failed.Id}/file")).StatusCode);
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, CoverBuilt));

        var (ok, _, job, zip) = await PacketAsync(w.X, w.X.AdminA, "asset", w.Truck.Id);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, CoverBuilt, ok));
        var payload = await AuditTextAsync(fx, w.X.Org, CoverBuilt);
        foreach (var token in new[] { "present", "missing", "expired", w.Truck.Id.ToString() })
            Assert.Contains(token, payload, StringComparison.Ordinal);
    }

    [Fact] // PEN-48-AC6 / AM-23-AC2 (time limit still stands): a core-size work order packet with a 12-item cover completes in under one minute, stays under max_total_mb 200, and the cover adds no file but cover.json (compared with the same packet requested with cover false)
    public async Task PEN48_AC6_GivenWorkOrderAnd12ItemList_WhenPacketRequested_ThenUnderAMinuteAndOnlyCoverJsonAdded()
    {
        var x = await R2Pack.OrgAsync(fx, "r7c-ac6");
        await CoverPackOnAsync(fx, x);
        Now = R5.Chi(2027, 3, 15, 9);
        var wo = await OrderAsync(fx, x, x.South, "Brake line replacement TRK-12 (QA R7)");
        for (var i = 0; i < 3; i++)
            await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(x.AdminA, wo, Run6.R4Fix.PaddedPdf($"QA R7 packet attachment {i} {Hex(6)}", 256 * 1024), $"r7-doc-{i}.pdf", "application/pdf"), $"attachment {i}");

        var (_, elapsed, job, zip) = await PacketAsync(x, x.AdminA, "work_order", wo);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        Assert.True(elapsed < TimeSpan.FromSeconds(60), $"ready in {elapsed.TotalSeconds:0.0} s (RPT-17: under one minute)");
        Assert.True(zip!.Values.Sum(v => (long)v.Length) < 200L * 1024 * 1024, "under max_total_mb 200");
        var cover = Json(zip, "cover.json");
        Assert.Equal(12, Arr(cover, "items").Length);
        Assert.Equal(12L, N(P(cover, "counts"), "missing"));

        var (_, _, plainJob, plain) = await PacketAsync(x, x.AdminA, "work_order", wo, cover: false);
        Assert.True(plain is not null, "the packet without a cover is ready: " + plainJob.ToJsonString());
        Assert.Equal(["cover.json"], zip.Keys.Except(plain!.Keys).ToArray());
        Assert.Empty(plain.Keys.Except(zip.Keys));
    }

    [Fact] // PEN-48 design (read-only list): GET /packet-required-items?record_type=asset (reports.view) lists the three asset items with label, kind, needs_valid_through and the pack code; a user without reports.view gets 403
    public async Task PEN48_GivenList_WhenRead_ThenItemsAndPermission()
    {
        var w = await FleetAsync("r7c-list");
        var body = await R9Calc.OkAsync(await w.X.AdminA.GetAsync($"{RequiredItems}?record_type=asset&recordType=asset"), "GET /packet-required-items");
        var items = Arr(body, "items");
        Assert.Equal(["annual_inspection_certificate", "registration_document", "brake_inspection"], items.Select(i => S(i, "item_code")).ToArray());
        Assert.All(items, i => Assert.Equal("record", S(i, "item_kind")));
        Assert.All(items, i => Assert.Equal(CoverPack, S(i, "pack_code")));
        var viewer = await R4P.PersonAsync(fx, w.X, "Nora", [w.X.South], "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"{RequiredItems}?record_type=asset&recordType=asset")).StatusCode);
    }
}
