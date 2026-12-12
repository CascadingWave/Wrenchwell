using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-36 (inspection copy: the single-record export and the new packet kind inspection_set carry the signatures and their verify
/// result) and REC-37 (completeness counts, partial with reason codes, verify-copy of a stored packet, the offline recipe), QA red first.
/// Contracts E7 and E8 of R15c. Site x.South plays "North Plant" (Hana Ito holds records.export and pack_records.view there only); a second
/// site "South Plant" holds Lena's records. The entries' 100 records are 6 here (the comparison is per row; volume is not the behaviour under
/// test). Not tested here (reason): the over-cap refusal 422 packet_too_large (the spec names no cap value for inspection_set; QA adds the case
/// once the Developer names the rule value), the hidden-type case of REC-36-AC3 (no visibility-rule fixture for a test_pack type; REC-39-AC3
/// and REC-46 cover the hidden-type 404 path).
/// </summary>
public sealed class Run15R3CopyTests(TestDatabase fx)
{
    private sealed record Copies(W W, R2Pack.Person Hana, R2Pack.Person Lena, Guid Second, List<Guid> North, List<Guid> South);

    private static object Filter(params string[] types) => new { recordTypeCodes = types.Length == 0 ? new[] { Hold } : types, from = "2027-01-01", to = "2027-01-31" };

    private async Task<Copies> CopiesAsync(string key, int north = 4, int south = 2)
    {
        var w = await WorldAsync(fx, key);
        var second = await R7.SiteAsync(fx, w.X, "South Plant", "SP");
        var hana = await R4P.PersonAsync(fx, w.X, "Hana", [w.X.South], "records.export", "pack_records.view", "reports.export");
        var lena = await R2Pack.PersonAsync(fx, w.X, await RoleAsync(w.X), "Lena", second);
        await R15b.AttestAsync(w.X.AdminB, lena.Id);
        Now = Day16(9);
        var n = new List<Guid>();
        for (var i = 0; i < north; i++)
        {
            var rec = await HoldAsync(w.Dana.Client, w.X, $"Cooler {i + 1} sanitation check");
            await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
            n.Add(rec);
        }

        var s = new List<Guid>();
        for (var i = 0; i < south; i++)
        {
            var rec = await HoldAsync(lena.Client, w.X, $"Freezer {i + 1} south check", second);
            await SignOkAsync(fx, lena, rec, 1, F.Both);
            s.Add(rec);
        }

        return new Copies(w, hana, lena, second, n, s);
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    // ============================================================================ REC-36

    [Fact] // REC-36-AC1 (red first): Hana's inspection_set for the record type and January: verify.json, signatures.csv and the readable copy agree row by row (signature id, printed-name snapshot, meaning, UTC time, level, hash_alg, record version, result verified); reporting.packet.created at request and one records.inspectioncopy.built with the counts
    public async Task REC36_AC1_GivenSignedRecords_WhenInspectionSetBuilt_ThenElectronicAndReadableAgree()
    {
        var c = await CopiesAsync("r15-36a1", north: 6, south: 0);
        var (id, job, zip) = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.True(zip is not null, "the set is built: " + job.ToJsonString());
        var json = VerifyRows(zip!);
        var csv = CsvRows(zip!);
        Assert.Equal(6, json.Length);
        Assert.Equal(6, csv.Count);
        foreach (var row in json)
        {
            var sid = Str(row, "signature_id");
            var line = csv.SingleOrDefault(r => r.GetValueOrDefault("signature_id") == sid);
            Assert.True(line is not null, $"signatures.csv has {sid}");
            foreach (var col in new[] { "signer_name_printed", "meaning", "signed_at", "level", "hash_alg", "record_version", "live_result" })
                Assert.Equal(Str(row, col), line!.GetValueOrDefault(col));
            Assert.Equal(c.W.Dana.Name, Str(row, "signer_name_printed"));
            Assert.Equal("verified", Str(row, "live_result"));
        }

        var html = string.Join("\n", zip!.Where(z => z.Key.EndsWith(".html", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)));
        Assert.Contains(c.W.Dana.Name, html, StringComparison.Ordinal);
        Assert.True(html.Split("verified").Length - 1 >= 6, "the readable copy shows a verify result per signature");
        Assert.Equal(6L, ManifestCount(Manifest(zip!), "signatures_included"));
        Assert.True(await R9Calc.AuditAsync(fx, c.W.X.Org, PacketCreated) >= 1);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, c.W.X.Org, CopyBuilt));
        Assert.Contains("6", await R7.AuditTextAsync(fx, c.W.X.Org, CopyBuilt), StringComparison.Ordinal);
        _ = id;
    }

    [Fact] // REC-36-AC2 (red first): single-record exports: a stored content altered by the owner reports stored_content_altered, a record edited after signing reports changed_after_signing, an untouched one verified, in verify.json and the readable file; the manifest lists verify.json and signatures.csv with their SHA-256 and schema_version 1.1
    public async Task REC36_AC2_GivenAlteredChangedAndClean_WhenSingleExported_ThenResultsInEveryForm()
    {
        var c = await CopiesAsync("r15-36a2", north: 3, south: 0);
        var x = c.W.X;
        var altered = await SigIdAsync(fx, x.Org, c.North[0], 1);
        var stored = R15.StoredText(await R15.RowAsync(fx, x.Org, "record_signature", altered));
        await R15.SetStoredAsync(fx, altered, stored.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), JcsHash(stored));
        await MovedOnAsync(fx, c.North[1]);

        foreach (var (rec, expected) in new[] { (c.North[0], "stored_content_altered"), (c.North[1], "changed_after_signing"), (c.North[2], "verified") })
        {
            var zip = await SingleExportAsync(x.AdminA, rec);
            var rows = VerifyRows(zip);
            Assert.Equal(expected, Str(rows.Single(), "live_result"));
            Assert.Contains(expected, Encoding.UTF8.GetString(zip["readable.html"]), StringComparison.Ordinal);
            var manifest = Manifest(zip);
            var files = manifest["files"]!.AsObject();
            foreach (var name in new[] { "verify.json", "signatures.csv" }) Assert.Equal(Sha(zip[name]), (string?)files[name]);
            Assert.Equal("1.1", Str(manifest, "schema_version"));
        }
    }

    [Fact] // REC-36-AC3 (negative control): Hana's set over both sites omits South Plant's records and counts them excluded (never listed); Nadia (Bravo) asking for a set by Alpha's record type gets an empty counted set and Alpha's record id as a single export is 404; control: every own-site record is included
    public async Task REC36_AC3_GivenUnreadableSiteAndForeignCaller_WhenCopied_ThenOmittedCountedAnd404()
    {
        var c = await CopiesAsync("r15-36a3");
        var (_, _, zip) = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.True(zip is not null, "Hana's set is built");
        var text = Text(zip!);
        foreach (var rec in c.South) Assert.DoesNotContain(rec.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Freezer 1 south check", text, StringComparison.Ordinal);
        foreach (var rec in c.North) Assert.Contains(rec.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((long)c.South.Count, ManifestCount(Manifest(zip!), "records_excluded"));

        var bravo = await WorldAsync(fx, "r15-36a3b");
        var (_, _, bz) = await SetAsync(bravo.X, bravo.X.AdminA, Filter());
        Assert.True(bz is not null, "Bravo's set is built (empty)");
        Assert.Equal(0L, ManifestCount(Manifest(bz!), "records_included"));
        Assert.DoesNotContain(c.North[0].ToString(), Text(bz!), StringComparison.OrdinalIgnoreCase);
        var single = await bravo.X.AdminA.PostAsync(R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = c.North[0], formats = new[] { "electronic" } });
        Assert.Equal(HttpStatusCode.NotFound, single.StatusCode);
    }

    [Fact] // REC-36-AC4 (replay and audit before bytes): the same set sent twice gives two jobs with identical counts and two reporting.packet.created rows; with reporting.packet.created unwritable the request fails and nothing is queued
    public async Task REC36_AC4_GivenRepeatAndAuditFailure_WhenRequested_ThenTwoJobsAndNoFileWithoutAudit()
    {
        var c = await CopiesAsync("r15-36a4", north: 2, south: 0);
        var created = await R9Calc.AuditAsync(fx, c.W.X.Org, PacketCreated);
        var one = await SetAsync(c.W.X, c.Hana.Client, Filter());
        var two = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.NotEqual(one.Id, two.Id);
        Assert.True(one.Zip is not null && two.Zip is not null, "both sets are built");
        Assert.Equal(ManifestCount(Manifest(one.Zip!), "records_included"), ManifestCount(Manifest(two.Zip!), "records_included"));
        Assert.Equal(2L, ManifestCount(Manifest(one.Zip!), "records_included"));
        Assert.Equal(created + 2, await R9Calc.AuditAsync(fx, c.W.X.Org, PacketCreated));

        var jobs = await fx.CountAsync(c.W.X.Org, "SELECT count(*) FROM app.background_job_record");
        var res = await R9Calc.WithAuditRefusedAsync(fx, c.W.X.Org, PacketCreated, () => RequestSetAsync(c.Hana.Client, Filter()));
        Assert.False(res.IsSuccessStatusCode, $"no audit row, no request: {(int)res.StatusCode}");
        Assert.Equal(jobs, await fx.CountAsync(c.W.X.Org, "SELECT count(*) FROM app.background_job_record"));
    }

    // ============================================================================ REC-37

    [Fact] // REC-37-AC1 (red first): Hana with records.export at North Plant only: records_included 4, records_excluded 2, partial true, excluded_reasons exactly [no_export_permission_at_site], no South Plant id or title anywhere; administrator A (all sites): partial false, records_excluded 0
    public async Task REC37_AC1_GivenOneSiteRight_WhenSetRequested_ThenPartialWithCountsAndCodesOnly()
    {
        var c = await CopiesAsync("r15-37a1");
        var (_, _, zip) = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.True(zip is not null, "Hana's set is built");
        var m = Manifest(zip!);
        Assert.Equal((4L, 2L), (ManifestCount(m, "records_included"), ManifestCount(m, "records_excluded")));
        Assert.Equal("true", Str(m, "partial"));
        Assert.Equal(["no_export_permission_at_site"], (R7.P(m, "excluded_reasons") as JsonArray)!.Select(n => (string)n!).ToArray());
        Assert.DoesNotContain(c.Lena.Name, Text(zip!), StringComparison.Ordinal);

        var (_, _, all) = await SetAsync(c.W.X, c.W.X.AdminA, Filter());
        Assert.True(all is not null, "the administrator's set is built");
        var ma = Manifest(all!);
        Assert.Equal(("false", 0L, 6L), (Str(ma, "partial"), ManifestCount(ma, "records_excluded"), ManifestCount(ma, "records_included")));
    }

    [Fact] // REC-37-AC2 (red first, negative control): POST /packets/{id}/verify passes on the untouched stored packet, fails naming the entry after one entry of the stored file is changed on disk, and each run writes one reporting.packet.hashes_verified row; restored it passes again
    public async Task REC37_AC2_GivenStoredPacket_WhenEntryChanged_ThenVerifyFailsNamingEntry()
    {
        var c = await CopiesAsync("r15-37a2", north: 2, south: 0);
        var (id, _, zip) = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.True(zip is not null, "the set is built");
        var ok = await R9Calc.OkAsync(await VerifyPacketAsync(c.Hana.Client, id), "verify the untouched packet");
        Assert.Equal("true", Str(ok, "passed"));

        var path = await PacketPathAsync(fx, c.W.X.Org, id);
        var original = await File.ReadAllBytesAsync(path);
        var entries = await R2.UnzipAsync(original);
        var name = entries.Keys.First(k => k.EndsWith("verify.json", StringComparison.Ordinal));
        entries[name] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(entries[name]).Replace("verified", "verifiee", StringComparison.Ordinal));
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (n, bytes) in entries)
                {
                    await using var s = archive.CreateEntry(n).Open();
                    await s.WriteAsync(bytes);
                }
            }

            await File.WriteAllBytesAsync(path, ms.ToArray());
        }

        try
        {
            var bad = await R9Calc.OkAsync(await VerifyPacketAsync(c.Hana.Client, id), "verify the changed packet");
            Assert.Equal("false", Str(bad, "passed"));
            Assert.Contains(name, bad.ToJsonString(), StringComparison.Ordinal);
        }
        finally
        {
            await File.WriteAllBytesAsync(path, original);
        }

        Assert.Equal("true", Str(await R9Calc.OkAsync(await VerifyPacketAsync(c.Hana.Client, id), "verify restored"), "passed"));
        Assert.Equal(3L, await R9Calc.AuditAsync(fx, c.W.X.Org, PacketVerified));
    }

    [Fact] // REC-37-AC3 (isolation and repeat): Nadia (Bravo) verifying Alpha's packet id gets 404 and no hashes_verified row in either organization; Hana's two runs give the same result and two rows; past its 30 days the packet answers 410
    public async Task REC37_AC3_GivenForeignCallerAndRepeat_WhenVerified_Then404TwoRowsAnd410()
    {
        var c = await CopiesAsync("r15-37a3", north: 1, south: 0);
        var bravo = await WorldAsync(fx, "r15-37a3b");
        var (id, _, zip) = await SetAsync(c.W.X, c.Hana.Client, Filter());
        Assert.True(zip is not null, "the set is built");
        Assert.Equal(HttpStatusCode.NotFound, (await VerifyPacketAsync(bravo.X.AdminA, id)).StatusCode);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, c.W.X.Org, PacketVerified));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, bravo.X.Org, PacketVerified));
        var first = await R9Calc.OkAsync(await VerifyPacketAsync(c.Hana.Client, id), "first verify");
        var second = await R9Calc.OkAsync(await VerifyPacketAsync(c.Hana.Client, id), "second verify");
        Assert.Equal(Str(first, "passed"), Str(second, "passed"));
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, c.W.X.Org, PacketVerified));
        Now = Now.AddDays(31);
        await KeepSessionsAsync(fx, c.W.X.Org);
        Assert.Equal(HttpStatusCode.Gone, (await VerifyPacketAsync(c.Hana.Client, id)).StatusCode);
    }

    [Fact] // REC-37-AC4 (the offline recipe): every manifest entry of an unprotected single export hashes (SHA-256) to the manifest value, now including verify.json and signatures.csv; one changed byte makes exactly that entry differ
    public async Task REC37_AC4_GivenUnprotectedExport_WhenRecipeFollowed_ThenHashesMatchAndOneByteDiffers()
    {
        var c = await CopiesAsync("r15-37a4", north: 1, south: 0);
        var zip = await SingleExportAsync(c.W.X.AdminA, c.North[0]);
        var files = Manifest(zip)["files"]!.AsObject();
        Assert.Contains("verify.json", files.Select(f => f.Key));
        Assert.Contains("signatures.csv", files.Select(f => f.Key));
        foreach (var (name, hash) in files) Assert.Equal((string?)hash, Sha(zip[name]));
        var flipped = (byte[])zip["signatures.csv"].Clone();
        flipped[^1] ^= 0x01;
        var differing = files.Where(f => Sha(f.Key == "signatures.csv" ? flipped : zip[f.Key]) != (string?)f.Value).Select(f => f.Key).ToArray();
        Assert.Equal(["signatures.csv"], differing);
    }
}
