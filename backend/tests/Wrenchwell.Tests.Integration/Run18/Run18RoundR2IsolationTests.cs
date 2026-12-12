using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R2 FX18-17 (C5, F1963): tenant isolation of object keys and the hash checks, per provider, through the APP: a second API host
/// whose IFileStore is the real AzureBlob or S3 provider over its FAKE endpoint (R18R2.ProviderHost). Files are produced by the product
/// itself (a single-record export of a user), so every object key is the one FileService chose. QA, red first: the providers throw
/// NotImplementedException, so the export answers 500.
/// Cross-org: Bravo's administrator gets 404 for Alpha's export download and verify; every object key written starts with the uploading
/// organization's id; a put of an existing key is refused (no organization can overwrite another's object). Hash: an object changed in the
/// store is reported by POST /exports/{id}/verify, and passes again once restored.
/// </summary>
public sealed class Run18RoundR2IsolationTests(TestDatabase fx)
{
    public static TheoryData<string> Providers => new() { "AzureBlob", "S3" };

    private async Task<(ApiClient Alpha, ApiClient Bravo, FakeObjectEndpoint Fake, IFileStore Store)> HostAsync(string provider)
    {
        var (host, store) = R18R2.ProviderHost(fx, provider);
        var alpha = (await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail)).Clone(host);
        var bravo = (await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail)).Clone(host);
        Assert.Same(store.Files, host.Services.GetRequiredService<IFileStore>());
        // the provider answers at all (a stub's NotImplementedException surfaces here, not as an opaque 500 from the export)
        Assert.False(await store.Files.ExistsAsync($"{fx.Alpha.OrgId}/r18r2/probe-{Guid.NewGuid():N}"));
        return (alpha, bravo, store.Fake!, store.Files);
    }

    private Task<string> OutputKeyAsync(Guid org, Guid exportId) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT f.storage_key FROM app.file_object f JOIN audit.export_manifest m ON m.output_file_id = f.id WHERE m.id = @id", ("id", exportId)));

    [Theory] // FX18-17 AC1: Alpha's export lands in the provider under an Alpha-prefixed key; Bravo gets 404 for it; Bravo's own keys are Bravo-prefixed; every put key carries its org
    [MemberData(nameof(Providers))]
    public async Task FX18_17_AC1_GivenAlphaFileInProvider_WhenBravoReadsAndKeysInspected_Then404AndEveryKeyOrgPrefixed(string provider)
    {
        var (alpha, bravo, fake, _) = await HostAsync(provider);
        var putsBefore = fake.ObjectPuts.Count;

        var alphaExport = await R2.ExportUserAsync(alpha, fx.Alpha.TechId);
        var alphaKey = await OutputKeyAsync(fx.Alpha.OrgId, alphaExport);
        Assert.StartsWith(fx.Alpha.OrgId + "/", alphaKey, StringComparison.Ordinal);
        Assert.NotNull(fake.Read(fake.FilesBucket, alphaKey));
        var download = await alpha.GetAsync($"/api/v1/exports/{alphaExport}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(fake.Read(fake.FilesBucket, alphaKey), await download.Content.ReadAsByteArrayAsync());

        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.GetAsync($"/api/v1/exports/{alphaExport}/download"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await bravo.PostAsync($"/api/v1/exports/{alphaExport}/verify", null));

        var bravoExport = await R2.ExportUserAsync(bravo, fx.Bravo.TechId);
        Assert.StartsWith(fx.Bravo.OrgId + "/", await OutputKeyAsync(fx.Bravo.OrgId, bravoExport), StringComparison.Ordinal);

        var puts = fake.ObjectPuts.Skip(putsBefore).ToList();
        Assert.NotEmpty(puts);
        Assert.All(puts, p => Assert.True(p.Bucket == fake.FilesBucket && (p.Key.StartsWith(fx.Alpha.OrgId + "/", StringComparison.Ordinal) || p.Key.StartsWith(fx.Bravo.OrgId + "/", StringComparison.Ordinal)),
            $"put {p.PathAndQuery} is in the files container under an organization id"));
        Assert.Contains(puts, p => p.Key == alphaKey);
        Assert.All(puts, p => Assert.Equal("*", p.Header("If-None-Match")));
    }

    [Theory] // FX18-17 AC2: a put of an existing (Alpha) key through the provider is refused and Alpha's bytes stay
    [MemberData(nameof(Providers))]
    public async Task FX18_17_AC2_GivenAlphaKey_WhenPutAgain_ThenRefusedAndBytesUnchanged(string provider)
    {
        var (alpha, _, fake, store) = await HostAsync(provider);
        var export = await R2.ExportUserAsync(alpha, fx.Alpha.TechId);
        var key = await OutputKeyAsync(fx.Alpha.OrgId, export);
        var before = fake.Read(fake.FilesBucket, key);
        Assert.NotNull(before);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => store.PutAsync(key, Encoding.UTF8.GetBytes("a forged export written over Alpha's key")));
        Assert.IsNotType<NotImplementedException>(ex);
        Assert.Equal(before, fake.Read(fake.FilesBucket, key));
    }

    [Theory] // FX18-17 AC3: the export hash check detects an object changed in the provider's store, and passes once restored
    [MemberData(nameof(Providers))]
    public async Task FX18_17_AC3_GivenObjectChangedInProvider_WhenVerified_ThenMismatchReportedThenPassesRestored(string provider)
    {
        var (alpha, _, fake, _) = await HostAsync(provider);
        var export = await R2.ExportUserAsync(alpha, fx.Alpha.TechId);
        Assert.True((bool)(await R2.OkJsonAsync(await alpha.PostAsync($"/api/v1/exports/{export}/verify", null)))["passed"]!);
        var key = await OutputKeyAsync(fx.Alpha.OrgId, export);
        var original = fake.Read(fake.FilesBucket, key)!;

        fake.Plant(fake.FilesBucket, key, await RewriteRecordAsync(original));
        try
        {
            var bad = await R2.OkJsonAsync(await alpha.PostAsync($"/api/v1/exports/{export}/verify", null));
            Assert.False((bool)bad["passed"]!);
            var mismatches = bad["mismatches"]!.AsArray().Select(m => (string)m!).ToList();
            Assert.Contains("record.json: hash differs", mismatches);
            Assert.Contains("The export file changed after it was produced.", mismatches);
        }
        finally
        {
            fake.Plant(fake.FilesBucket, key, original);
        }

        Assert.True((bool)(await R2.OkJsonAsync(await alpha.PostAsync($"/api/v1/exports/{export}/verify", null)))["passed"]!);
    }

    private static async Task<byte[]> RewriteRecordAsync(byte[] zip)
    {
        var entries = await R2.UnzipAsync(zip);
        var before = Encoding.UTF8.GetString(entries["record.json"]);
        var after = before.Replace("Theo Tech", "Theo Forged", StringComparison.Ordinal);
        Assert.NotEqual(before, after);
        entries["record.json"] = Encoding.UTF8.GetBytes(after);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                await using var s = archive.CreateEntry(name).Open();
                await s.WriteAsync(bytes);
            }
        }

        return ms.ToArray();
    }
}
