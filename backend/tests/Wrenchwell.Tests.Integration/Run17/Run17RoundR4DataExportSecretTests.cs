using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-14 (security review, Low, Confirmed; QA red first, tests only, grounded at 89d6c1fd). ExportService.IsSecretColumn
/// (ExportService.cs:43-55) redacts the explicit list (token_hash, access_token_hash, ...) plus *_enc, *_verifier and *_verifiers: the complete
/// organization export therefore carries app.work_request.submission_token_hash, app.request_contact.confirm_token_hash and status_token_hash
/// (M033) and app.webhook_subscription.secret_protected (M072, the Data Protection ciphertext of the webhook secret).
/// CONTRACT: any column named *_token_hash (or token_hash) or *_protected is a secret column: never exported in clear (redacted, like the other
/// secret columns). Integrity hashes stay exported (file_hash, content_hash, sha256 columns: unchanged). New class beside the protected
/// Records/ExportCompletenessTests (not edited); the redaction pattern is ExportService.RedactSecrets ("[redacted]"). Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataExportSecretTests(TestDatabase fx)
{
    private static readonly string[] Named = ["submission_token_hash", "confirm_token_hash", "status_token_hash", "secret_protected"];

    // Expected red (89d6c1fd): none of the four ends in _enc/_verifier(s) or is in the explicit list.
    [Fact] // S17-14 (red first): IsSecretColumn is true for submission_token_hash, confirm_token_hash, status_token_hash and secret_protected; the integrity hashes stay exported (control)
    public void S17_14_GivenTokenHashAndProtectedColumns_WhenClassified_ThenSecret()
    {
        foreach (var column in Named) Assert.True(ExportService.IsSecretColumn(column), $"{column} must be a secret column");
        Assert.True(ExportService.IsSecretColumn("token_hash")); // control: already listed
        Assert.True(ExportService.IsSecretColumn("client_secret_enc")); // control: *_enc
        Assert.False(ExportService.IsSecretColumn("file_hash")); // control: integrity hashes are quoted by the export
        Assert.False(ExportService.IsSecretColumn("content_hash"));
        Assert.False(ExportService.IsSecretColumn("payload_sha256"));
    }

    // Expected red (89d6c1fd): the four M033/M072 columns (at least) are not secret columns.
    [Fact] // S17-14 (red first): every column of an exported organization table whose name is token_hash, ends in _token_hash or ends in _protected is a secret column (the four named ones are among them)
    public async Task S17_14_GivenExportedTables_WhenTokenHashOrProtectedColumnsListed_ThenEveryOneIsSecret()
    {
        var o = await R2.OrgAsync(fx, "r17r4-exp-cols");
        var columns = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT n.nspname || '.' || c.relname || ':' || a.attname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            WHERE n.nspname IN ('platform', 'app', 'audit', 'rules') AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute o WHERE o.attrelid = c.oid AND o.attname = 'org_id' AND NOT o.attisdropped)
              AND has_table_privilege(current_user, c.oid, 'SELECT')
              AND (a.attname = 'token_hash' OR a.attname LIKE '%\_token\_hash' OR a.attname LIKE '%\_protected')
            ORDER BY 1
            """));
        foreach (var named in new[] { "app.work_request:submission_token_hash", "app.request_contact:confirm_token_hash", "app.request_contact:status_token_hash",
                     "app.webhook_subscription:secret_protected" })
        {
            Assert.Contains(named, columns);
        }

        var exported = columns.Where(c => !ExportExclusions.Excludes(c.Split(':')[0])).ToList();
        var clear = exported.Where(c => !ExportService.IsSecretColumn(c.Split(':')[1])).ToList();
        Assert.True(clear.Count == 0, "exported in clear: " + string.Join(", ", clear));
    }

    // Expected red (89d6c1fd): the export's app.webhook_subscription row carries secret_protected (the ciphertext).
    [Fact] // S17-14 (red first): an active webhook subscription (secret stored protected) is in the complete organization export, but its secret_protected is redacted ("[redacted]" or absent) and the ciphertext appears in no exported file
    public async Task S17_14_GivenWebhookSubscription_WhenCompleteExportRun_ThenSecretProtectedNotExported()
    {
        var c = await Rpt.CtxAsync(fx, "r17r4-exp-wh");
        var (account, _, _) = await KeyAsync(c.Admin, c.AdminId, "BI feed", "reports.view", "work_orders.view");
        var type = await EventTypeAsync(c.Admin, "workorderclosed");
        var created = await Ok2xxAsync(await SubscribeAsync(c.Admin, SubscriptionBody("QA hook R17R4 " + Hex(6), account, [type], null, "https://bi.example.test/hook")), "subscribe");
        var sub = Guid.Parse((string)created["id"]!);
        var cipher = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT encode(secret_protected, 'base64') || '|' || encode(secret_protected, 'hex') FROM app.webhook_subscription WHERE id = @s", ("s", sub)));
        var (b64, hex) = (cipher.Split('|')[0].Replace("\n", string.Empty, StringComparison.Ordinal), cipher.Split('|')[1]);
        Assert.True(b64.Length >= 16, "setup: the subscription stores its protected secret");

        var exportId = await fx.RunAsync(c.Org, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(c.Admin, exportId);

        Assert.True(files.ContainsKey("data/app.webhook_subscription.jsonl"), "the subscriptions table is exported");
        var row = Encoding.UTF8.GetString(files["data/app.webhook_subscription.jsonl"]).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => (JsonNode.Parse(l) as JsonObject)!).Single(r => (string?)r["id"] == sub.ToString());
        var value = row["secret_protected"];
        Assert.True(value is null || (value is JsonValue v && v.TryGetValue<string>(out var s) && s == "[redacted]"), "secret_protected exported: " + value?.ToJsonString());
        foreach (var (name, bytes) in files)
        {
            var text = Encoding.UTF8.GetString(bytes);
            Assert.False(text.Contains(b64, StringComparison.Ordinal) || text.Contains(hex, StringComparison.OrdinalIgnoreCase), $"the webhook secret ciphertext is in {name}");
        }
    }
}
