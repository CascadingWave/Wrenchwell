using System.Text.Json.Nodes;
using Wrenchwell.Modules.Audit;

namespace Wrenchwell.Tests.Unit;

/// <summary>PLT-22 / A7: audit old/new values never carry secrets; secret-looking members are redacted at any depth.</summary>
public sealed class AuditRedactionTests
{
    [Fact]
    public void PLT22_GivenSecretLookingMembers_WhenSerializedForAudit_ThenValuesRedacted_OthersKept()
    {
        var json = AuditWriter.ToJson(new
        {
            FullName = "Ada Admin",
            Password = "hunter2-hunter2",
            NewPassword = "x",
            ClientSecret = "s3cr3t",
            ApiToken = "tok",
            Pin = "1234",
            PasswordVerifier = "AQAAAA",
            KeyHash = "abc",
            RecoveryCodes = new[] { "AAAA-BBBB" },
            Nested = new { Email = "ada@example.test", SessionToken = "deep", Items = new[] { new { Secret = "in-array", Label = "ok" } } },
        });

        Assert.NotNull(json);
        var o = JsonNode.Parse(json!)!.AsObject();
        Assert.Equal("Ada Admin", (string?)o["full_name"]);
        foreach (var key in new[] { "password", "new_password", "client_secret", "api_token", "pin", "password_verifier", "key_hash", "recovery_codes" })
        {
            Assert.Equal("[redacted]", (string?)o[key]);
        }

        Assert.Equal("ada@example.test", (string?)o["nested"]!["email"]);
        Assert.Equal("[redacted]", (string?)o["nested"]!["session_token"]);
        Assert.Equal("[redacted]", (string?)o["nested"]!["items"]![0]!["secret"]);
        Assert.Equal("ok", (string?)o["nested"]!["items"]![0]!["label"]);
        foreach (var leaked in new[] { "hunter2", "s3cr3t", "tok\"", "1234", "AQAAAA", "AAAA-BBBB", "deep", "in-array" })
        {
            Assert.DoesNotContain(leaked, json, StringComparison.Ordinal);
        }
    }

    [Fact] // members are snake_case (the audit column convention); null stays null
    public void PLT22_GivenPlainValue_WhenSerializedForAudit_ThenSnakeCaseAndNullPassThrough()
    {
        Assert.Null(AuditWriter.ToJson(null));
        Assert.Equal("{\"employee_number\":\"A-1\",\"all_sites\":true}", AuditWriter.ToJson(new { EmployeeNumber = "A-1", AllSites = true }));
    }
}
