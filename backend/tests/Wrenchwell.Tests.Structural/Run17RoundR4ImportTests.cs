namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 R4 (F1937, the S17-14 follow-on; Developer, a source-level check because the tenant import has no round-trip integration test): the
/// tenant export now leaves out token hashes and protected secrets (S17-14), so the import must make the affected rows consistent with their
/// check constraints instead of failing: a webhook subscription without its secret arrives revoked (ck_webhook_subscription_secret and
/// ck_webhook_subscription_revoked) and a request contact's confirm or status link without its hash loses its expiry
/// (ck_request_contact_confirm_token, ck_request_contact_status_token). Red before F1937 (neither rule was in TenantImport.cs).
/// </summary>
public sealed class Run17RoundR4ImportTests
{
    private static string Source => File.ReadAllText(Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "backend", "src", "Wrenchwell.Tools", "TenantImport.cs"));

    [Fact]
    public void F1937_GivenSubscriptionWithoutSecret_WhenImported_ThenRevokedWithEveryRevokeColumn()
    {
        var s = Source;
        var at = s.IndexOf("table == \"app.webhook_subscription\" && o[\"secret_protected\"] is null", StringComparison.Ordinal);
        Assert.True(at >= 0, "TenantImport revokes a webhook subscription that arrives without its secret");
        var block = s.Substring(at, Math.Min(900, s.Length - at));
        foreach (var col in new[] { "o[\"state\"] = \"revoked\"", "o[\"paused_reason\"] = null", "o[\"revoked_at\"]", "o[\"revoked_by\"]", "o[\"revoke_reason\"]" })
            Assert.Contains(col, block, StringComparison.Ordinal);
    }

    [Fact]
    public void F1937_GivenContactLinkWithoutHash_WhenImported_ThenExpiryCleared()
    {
        var s = Source;
        Assert.Contains("if (o[\"confirm_token_hash\"] is null) o[\"confirm_token_expires_at\"] = null;", s, StringComparison.Ordinal);
        Assert.Contains("if (o[\"status_token_hash\"] is null) o[\"status_token_expires_at\"] = null;", s, StringComparison.Ordinal);
    }
}
