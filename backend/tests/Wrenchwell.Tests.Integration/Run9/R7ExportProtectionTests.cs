using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-49 (export protection: requester-keyed encryption and a signed manifest at DOWNLOAD time, D24; Could, built red first here as the
/// design if the Developer builds it; a written deferral K500+ makes these tests the owed set), red first. Contract: R7Support.cs T4 (the .wwenc
/// layout is the documented offline procedure; this test decrypts it with built-in crypto only). The entries' 2027-02-10 runs on the mutable
/// clock. AC4's captured application log is a logger provider added to a second API host (the administrator's session cloned onto it). AC2's
/// three-frame file is a work order record packet holding three incompressible 1,000,000-byte attachments. Synthetic data only.
/// </summary>
public sealed class R7ExportProtectionTests(TestDatabase fx)
{
    private static string HeaderSig(HttpResponseMessage res) =>
        res.Headers.TryGetValues("X-Manifest-Signature", out var v) || res.Content.Headers.TryGetValues("X-Manifest-Signature", out v) ? v.First() : string.Empty;

    private static async Task<(HttpResponseMessage Res, byte[] Bytes)> ProtectOkAsync(ApiClient c, Guid export, string? keyB64 = null, string? passphrase = null)
    {
        var res = await ProtectAsync(c, export, keyB64, passphrase);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"protected download: 200, got {(int)res.StatusCode}: {Encoding.UTF8.GetString(bytes.Take(400).ToArray())}");
        return (res, bytes);
    }

    private static byte[] RandomPdf(int bytes)
    {
        var head = R5Records.Pdf("QA R7 incompressible attachment " + Hex(6));
        return [.. head.Take(head.Length - 6), .. "% "u8.ToArray(), .. RandomNumberGenerator.GetBytes(bytes), .. "\n%%EOF\n"u8.ToArray()];
    }

    private async Task<(R9Calc.Ctx X, Guid Packet)> ThreeFramePacketAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = Utc(2027, 2, 10, 15);
        var wo = await OrderAsync(fx, x, x.South, "Compressor overhaul (QA R7 protected packet)");
        for (var i = 0; i < 3; i++)
            await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(x.AdminA, wo, RandomPdf(1_000_000), $"r7-random-{i}.pdf", "application/pdf"), $"attachment {i}");
        var (packet, _, job, zip) = await PacketAsync(x, x.AdminA, "work_order", wo);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        return (x, packet);
    }

    [Fact] // PEN-49-AC1: a tenant export protected with the 32-byte key 00..1f on 2027-02-10: the .wwenc decrypts (built-in crypto) to the stored ZIP (same SHA-256), manifest.sig verifies over manifest.json and equals X-Manifest-Signature; one export_protection row (key_source key, frame_count) and one export.protection.applied
    public async Task PEN49_AC1_GivenTenantExportAndKey_WhenProtectedDownload_ThenRoundTripAndRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7e-ac1");
        Now = Utc(2027, 2, 10, 15);
        var export = await TenantExportAsync(x);
        var stored = await StoredZipAsync(x.AdminA, export);
        var (res, file) = await ProtectOkAsync(x.AdminA, export, Key0To31B64);

        var env = Envelope.Parse(file);
        Assert.Equal(0, env.Kdf);
        Assert.Equal(1048576, env.FrameSize);
        var material = Material(env, Key0To31, null);
        var (plain, failed) = Decrypt(env, EncKey(env, material));
        Assert.Null(failed);
        var (zip, sig) = await OuterAsync(plain);
        Assert.Equal(Hex(SHA256.HashData(stored)), Hex(SHA256.HashData(zip)));
        var manifest = await ManifestOfAsync(zip);
        var expected = Hex(HMACSHA256.HashData(MacKey(env, material), manifest));
        Assert.Equal(expected, sig);
        Assert.Equal(expected, HeaderSig(res));

        var row = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT export_ref_id::text || '|' || algorithm || '|' || kdf || '|' || mac || '|' || key_source || '|' || frame_count::text || '|' || manifest_sha256 FROM app.export_protection
            """));
        Assert.Equal([$"{export}|AES-256-GCM|none|HMAC-SHA-256|key|{env.Frames.Count}|{Hex(SHA256.HashData(manifest))}"], row);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ProtectionApplied));
    }

    [Fact] // PEN-49-AC2: a three-frame protected file: a different key fails at frame 1 (no plaintext), one flipped byte in frame 2 fails at frame 2 (only frame 1's plaintext), the last frame removed fails at the new last frame (the final-frame flag is in the associated data); control: the right key decrypts all
    public async Task PEN49_AC2_GivenThreeFrameFile_WhenWrongKeyTamperedOrTruncated_ThenFailsAtFirstBadFrame()
    {
        var (x, packet) = await ThreeFramePacketAsync("r7e-ac2");
        var (_, file) = await ProtectOkAsync(x.AdminA, packet, Key0To31B64);
        var env = Envelope.Parse(file);
        Assert.True(env.Frames.Count >= 3, $"a file of at least three frames (got {env.Frames.Count})");
        var key = EncKey(env, Material(env, Key0To31, null));
        Assert.Null(Decrypt(env, key).FailedAt); // control

        var other = Key0To31.ToArray();
        other[0] ^= 0xff;
        var wrong = Decrypt(env, EncKey(env, Material(env, other, null)));
        Assert.Equal((0, 0), (wrong.FailedAt ?? -1, wrong.Plain.Length));

        var frames = env.Frames.Select(f => f.ToArray()).ToList();
        frames[1][10] ^= 0x01;
        var tampered = Decrypt(env.WithFrames(frames), key);
        Assert.Equal((1, env.FrameSize), (tampered.FailedAt ?? -1, tampered.Plain.Length));

        var cut = Decrypt(env.WithFrames(env.Frames.Take(env.Frames.Count - 1).ToList()), key);
        Assert.Equal((env.Frames.Count - 2, (env.Frames.Count - 2) * env.FrameSize), (cut.FailedAt ?? -1, cut.Plain.Length));
    }

    [Fact] // PEN-49-AC3: a 31-byte key, a 12-character passphrase, both fields, and a queued report export answer 422 protection_key_invalid, passphrase_too_short, protection_key_ambiguous and export_not_protectable; no export_protection row, nothing audited as applied
    public async Task PEN49_AC3_GivenInvalidRequests_WhenPosted_Then422AndNothingStored()
    {
        var x = await R2Pack.OrgAsync(fx, "r7e-ac3");
        Now = Utc(2027, 2, 10, 15);
        var export = await R2.ExportUserAsync(x.AdminA, x.O.Org.TechId);
        await R9Calc.RefusedAsync(await ProtectAsync(x.AdminA, export, Convert.ToBase64String(new byte[31])), 422, KeyInvalid, null, "a 31-byte key");
        await R9Calc.RefusedAsync(await ProtectAsync(x.AdminA, export, passphrase: "short pass 1"), 422, PassphraseShort, null, "a 12-character passphrase");
        await R9Calc.RefusedAsync(await ProtectAsync(x.AdminA, export, Key0To31B64, "correct horse battery staple 1943"), 422, KeyAmbiguous, null, "both fields");
        var report = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ApiV1 + "/reports/exports",
            new { savedReportId = (Guid?)null, reportCode = "RW-PT-01", siteId = (Guid?)null, filter = (object?)null }), "a queued report export"));
        await R9Calc.RefusedAsync(await ProtectAsync(x.AdminA, report, Key0To31B64), 422, NotProtectable, null, "a queued report export");
        Assert.Equal(0L, await RowsAsync(fx, x.Org, "export_protection"));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, ProtectionApplied));
        await ProtectOkAsync(x.AdminA, export, Key0To31B64); // control: the single-record export is protectable
    }

    private sealed class CaptureLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CaptureLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Lines.Enqueue($"{category} {formatter(state, exception)} {state} {exception}");
        }
    }

    private async Task<long> TablesHoldingAsync(Guid org, string[] texts, byte[][] bytes)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var cols = await Sql.RowsAsync(super, """
            SELECT c.table_schema || '.' || c.table_name || '|' || c.column_name || '|' || c.data_type
            FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
            WHERE c.table_schema IN ('app', 'audit') AND c.data_type IN ('text', 'character varying', 'jsonb', 'json', 'bytea')
              AND EXISTS (SELECT 1 FROM information_schema.columns o WHERE o.table_schema = c.table_schema AND o.table_name = c.table_name AND o.column_name = 'org_id')
            ORDER BY 1
            """);
        Assert.True(cols.Count > 100, $"the scan reads the app and audit columns (found {cols.Count})"); // detector control
        long hits = 0;
        foreach (var group in cols.Select(l => l.Split('|')).GroupBy(p => p[0]))
        {
            var tests = new List<string>();
            var args = new List<(string, object?)> { ("o", org) };
            var i = 0;
            foreach (var p in group)
            {
                if (p[2] == "bytea")
                {
                    foreach (var b in bytes) { args.Add(($"b{i}", b)); tests.Add($"position(@b{i++} in \"{p[1]}\") > 0"); }
                }
                else
                {
                    foreach (var t in texts) { args.Add(($"t{i}", t)); tests.Add($"strpos(\"{p[1]}\"::text, @t{i++}) > 0"); }
                }
            }

            hits += await Sql.ScalarAsync<long>(super, $"SELECT count(*) FROM {group.Key} WHERE org_id = @o AND ({string.Join(" OR ", tests)})", [.. args]);
        }

        return hits;
    }

    [Fact] // PEN-49-AC4: a download protected with the passphrase "correct horse battery staple 1943": the passphrase, the derived key material and keys (text, base64, hex) and the signature appear in no text, jsonb or bytea column of any app or audit table, in no captured log line and not in GET /exports/{id}; the audit row carries algorithm, key_source and the manifest hash only
    public async Task PEN49_AC4_GivenPassphrase_WhenProtectedDownload_ThenNeverStoredOrLogged()
    {
        const string Passphrase = "correct horse battery staple 1943";
        var x = await R2Pack.OrgAsync(fx, "r7e-ac4");
        Now = Utc(2027, 2, 10, 15);
        var export = await R2.ExportUserAsync(x.AdminA, x.O.Org.TechId);
        var logs = new CaptureLogs();
        await using var host = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var admin = x.AdminA.Clone(host);
        var (res, file) = await ProtectOkAsync(admin, export, passphrase: Passphrase);

        var env = Envelope.Parse(file);
        Assert.Equal((1, 600000), ((int)env.Kdf, env.Iterations));
        var material = Material(env, null, Passphrase);
        var enc = EncKey(env, material);
        var mac = MacKey(env, material);
        var (plain, failed) = Decrypt(env, enc);
        Assert.Null(failed); // control: the passphrase opens it
        var sig = HeaderSig(res);
        Assert.False(string.IsNullOrEmpty(sig));
        var texts = new[] { Passphrase, Convert.ToBase64String(material), Hex(material), Convert.ToBase64String(enc), Hex(enc), Convert.ToBase64String(mac), Hex(mac), sig };
        Assert.Equal(0L, await TablesHoldingAsync(x.Org, texts, [material, enc, mac]));
        Assert.Equal(1L, await RowsAsync(fx, x.Org, "export_protection", "key_source = 'passphrase' AND kdf = 'PBKDF2-SHA256-600000'"));

        var logged = string.Join("\n", logs.Lines);
        Assert.True(logs.Lines.Count > 0, "the capture host logged the request"); // detector control
        foreach (var t in texts) Assert.DoesNotContain(t, logged, StringComparison.Ordinal);

        var audit = await AuditTextAsync(fx, x.Org, ProtectionApplied);
        Assert.Contains("AES-256-GCM", audit, StringComparison.Ordinal);
        Assert.Contains(Hex(SHA256.HashData(await ManifestOfAsync((await OuterAsync(plain)).Zip))), audit, StringComparison.Ordinal);
        foreach (var t in texts) Assert.DoesNotContain(t, audit, StringComparison.Ordinal);
        var view = await TextAsync(await x.AdminA.GetAsync($"{Exports}/{export}"));
        foreach (var t in texts) Assert.DoesNotContain(t, view, StringComparison.Ordinal);
    }

    [Fact] // PEN-49-AC5: B's administrator posting to A's export gets the unknown-id 404 and nothing is written; A's administrator limited to Main Plant gets the same refusal the existing download route gives; negative control: A's administrator succeeds
    public async Task PEN49_AC5_GivenOtherOrganizationOrNamedSiteUser_WhenProtected_Then404OrSameRefusal()
    {
        var a = await R2Pack.OrgAsync(fx, "r7e-ac5a");
        var b = await R2Pack.OrgAsync(fx, "r7e-ac5b");
        Now = Utc(2027, 2, 10, 15);
        var export = await R2.ExportUserAsync(a.AdminA, a.O.Org.TechId);
        Assert.Equal(await NotFoundAsync(await ProtectAsync(b.AdminA, Guid.CreateVersion7(), Key0To31B64), "unknown export"),
            await NotFoundAsync(await ProtectAsync(b.AdminA, export, Key0To31B64), "B posts to A's export"));
        Assert.Equal(0L, await RowsAsync(fx, a.Org, "export_protection"));
        Assert.Equal(0L, await RowsAsync(fx, b.Org, "export_protection"));

        var existing = (await a.OutOfSite.GetAsync($"{Exports}/{export}/download")).StatusCode;
        var protectedStatus = (await ProtectAsync(a.OutOfSite, export, Key0To31B64)).StatusCode;
        Assert.True((int)existing >= 400, $"the existing download refuses the named-site user (got {(int)existing})"); // the refusal measured against
        Assert.Equal(existing, protectedStatus);
        Assert.Equal(0L, await RowsAsync(fx, a.Org, "export_protection"));

        await ProtectOkAsync(a.AdminA, export, Key0To31B64); // negative control
        Assert.Equal(1L, await RowsAsync(fx, a.Org, "export_protection"));
    }

    [Fact] // PEN-49-AC6: two simultaneous protected downloads of one export with one key: two export_protection rows and two export.protection.applied rows, different salts and nonce prefixes, both decrypt
    public async Task PEN49_AC6_GivenTwoSimultaneousDownloads_WhenBothComplete_ThenTwoRowsDistinctSaltsBothDecrypt()
    {
        var x = await R2Pack.OrgAsync(fx, "r7e-ac6");
        Now = Utc(2027, 2, 10, 15);
        var export = await R2.ExportUserAsync(x.AdminA, x.O.Org.TechId);
        var both = await Task.WhenAll(ProtectOkAsync(x.AdminA, export, Key0To31B64), ProtectOkAsync(x.AdminA, export, Key0To31B64));
        var envs = both.Select(r => Envelope.Parse(r.Bytes)).ToArray();
        Assert.NotEqual(Hex(envs[0].Salt), Hex(envs[1].Salt));
        Assert.NotEqual(Hex(envs[0].NoncePrefix), Hex(envs[1].NoncePrefix));
        foreach (var e in envs) Assert.Null(Decrypt(e, EncKey(e, Material(e, Key0To31, null))).FailedAt);
        Assert.Equal(2L, await RowsAsync(fx, x.Org, "export_protection"));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, ProtectionApplied));
    }
}
