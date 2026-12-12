using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// MR8-08 tenant export exclusions for secret-bearing mobile data (G14, D36, R8-11). RED until M200 and the amended
/// exclusion list land. NOTE: ExportCompletenessTests is PROTECTED and asserts the exact exclusion list - the Developer
/// amends it as the reviewed change (register row); this file adds the sentinel searches only and edits nothing existing.
/// </summary>
public sealed class R1aExportSentinelTests(TestDatabase fx)
{
    private async Task<Dictionary<string, byte[]>> ExportAsync(ApprovalOrg o)
    {
        var admin = await fx.AdminAsync(o);
        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        return await R2.DownloadExportAsync(admin, exportId);
    }

    [Fact] // MR8-08-AC1: no device secret hash and no refresh token hash in any export file
    public async Task MR808_AC1_GivenDeviceAndToken_WhenExported_ThenNoSecretMaterialAnywhere()
    {
        var o = await R2.OrgAsync(fx, "r8-export");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "exp1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        // the stored hashes, hex both cases, straight from the database (detector: they exist)
        var hashes = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT encode(secret_hash, 'hex') FROM app.mobile_device WHERE install_id = @i
            UNION ALL SELECT encode(token_hash, 'hex') FROM app.mobile_refresh_token
            """, ("i", s.InstallId)));
        Assert.NotEmpty(hashes);

        var files = await ExportAsync(o);
        Assert.False(files.ContainsKey("data/app.mobile_refresh_token.jsonl"), "the refresh token table is excluded whole");
        foreach (var (name, bytes) in files)
        {
            var text = Encoding.UTF8.GetString(bytes);
            foreach (var h in hashes.Where(x => !string.IsNullOrEmpty(x)))
            {
                Assert.False(text.Contains(h, StringComparison.OrdinalIgnoreCase), $"{name} leaks a secret hash");
            }

            Assert.DoesNotContain("secret_hash", name.EndsWith(".jsonl", StringComparison.Ordinal) && name.Contains("mobile_device", StringComparison.Ordinal)
                ? text : string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact] // MR8-08-AC2: the exclusion is not a blanket skip - mobile_device rows still export with their non-secret columns
    public async Task MR808_AC2_GivenDeviceRow_WhenExported_ThenNonSecretColumnsPresent()
    {
        var o = await R2.OrgAsync(fx, "r8-export");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "exp1"); // same org/device as AC1
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var files = await ExportAsync(o);
        Assert.True(files.ContainsKey("data/app.mobile_device.jsonl"), "mobile_device is exported (without its secret column)");
        var text = Encoding.UTF8.GetString(files["data/app.mobile_device.jsonl"]);
        Assert.Contains("install_id", text, StringComparison.Ordinal);
        Assert.Contains("QA Pixel", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_hash", text, StringComparison.Ordinal);
    }
}
