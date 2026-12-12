using System.Text.Json.Nodes;
using Wrenchwell.Modules.Exports;

namespace Wrenchwell.Tests.Unit;

/// <summary>PLT-41 / PLT-21: secret material never leaves in an export; integrity hashes stay (R6 finding, D80).</summary>
public sealed class ExportRedactionTests
{
    [Fact] // the OIDC client secret (client_secret_enc) was exported before this rule; any *_enc or verifier column is redacted
    public void PLT41_GivenRowWithSecretColumns_WhenRedacted_ThenSecretsHiddenAndIntegrityHashesKept()
    {
        var row = new JsonObject
        {
            ["client_secret_enc"] = "\xdeadbeef", ["mail_secret_enc"] = "\x00", ["password_verifier"] = "v", ["previous_verifiers"] = new JsonArray("a"),
            ["token_hash"] = "t", ["key_hash"] = "k", ["some_future_enc"] = "\x01",
            ["file_hash"] = "abc", ["event_hash"] = "def", ["prev_hash"] = "ghi", ["sha256"] = "jkl", ["name"] = "Acme SSO",
        };
        ExportService.RedactSecrets(row);
        foreach (var k in new[] { "client_secret_enc", "mail_secret_enc", "password_verifier", "previous_verifiers", "token_hash", "key_hash", "some_future_enc" })
        {
            Assert.Equal("[redacted]", (string?)row[k]);
        }

        Assert.Equal("abc", (string?)row["file_hash"]);
        Assert.Equal("def", (string?)row["event_hash"]);
        Assert.Equal("ghi", (string?)row["prev_hash"]);
        Assert.Equal("jkl", (string?)row["sha256"]);
        Assert.Equal("Acme SSO", (string?)row["name"]);
    }
}
