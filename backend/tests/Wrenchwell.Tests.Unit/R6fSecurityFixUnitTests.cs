using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Imports;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Gate 4 Compliance/Security fix loop, round R6f (decision D84): findings 7 (export of stored replay bodies), 8 (CSV
/// formula injection in the error file) and 9 (audit redaction over-redacted by substring). Red before, green after.
/// </summary>
public sealed class R6fSecurityFixUnitTests
{
    [Fact] // R6f finding 7: the stored response body of a client operation is never exported (it may have carried a shown-once secret before the fix)
    public void R6f_F7_GivenIdempotencyRow_WhenRedactedForExport_ThenResponseBodyRedacted()
    {
        var row = new JsonObject { ["idempotency_key"] = "op-1", ["response_status"] = 200, ["response_body"] = "{\"key\":\"wwk_ABC.org.secret\"}" };
        ExportService.RedactSecrets(row);
        Assert.Equal("[redacted]", (string?)row["response_body"]);
        Assert.Equal("op-1", (string?)row["idempotency_key"]);
        Assert.Equal(200, (int?)row["response_status"]);
    }

    [Fact] // R6f finding 8: cells starting with = + - @ tab or CR are neutralised with a leading single quote in the error file only
    public void R6f_F8_GivenFormulaCells_WhenErrorFileBuilt_ThenNeutralisedWithQuote()
    {
        var source = "external_key,name\nK1,ok\n\"=HYPERLINK(\"\"http://x.invalid\"\")\",+SUM(A1)\n@cmd,-2+3\n\"\tTabbed\",plain\n";
        var doc = Csv.Parse(Encoding.UTF8.GetBytes(source));
        var results = new List<ImportRowResult>
        {
            new() { RowNumber = 3, Outcome = "error", RawValues = "{}", Messages = "[{\"column\":\"name\",\"text\":\"Bad\",\"isWarning\":false}]" },
            new() { RowNumber = 4, Outcome = "error", RawValues = "{}", Messages = "[{\"column\":null,\"text\":\"=1+1\",\"isWarning\":false}]" },
            new() { RowNumber = 5, Outcome = "error", RawValues = "{}", Messages = "[]" },
        };
        var back = Csv.Parse(ImportService.ErrorFile(doc, results));
        var cells = back.Rows.Select(r => r.Cells).ToList();
        Assert.Equal("'=HYPERLINK(\"http://x.invalid\")", cells[0][0]);
        Assert.Equal("'+SUM(A1)", cells[0][1]);
        Assert.Equal("'@cmd", cells[1][0]);
        Assert.Equal("'-2+3", cells[1][1]);
        Assert.Equal("'=1+1", cells[1][3]);
        Assert.Equal("'\tTabbed", cells[2][0]);
        Assert.Equal("plain", cells[2][1]);

        // the importer still reads the original values: parsing the source is unchanged
        Assert.Equal("=HYPERLINK(\"http://x.invalid\")", doc.Rows[1].Cells[0]);
        // and a plain CSV write (templates) is not altered
        Assert.Equal("=A1\r\n", Encoding.UTF8.GetString(Csv.Write(["=A1"], [])));
    }

    [Fact] // R6f finding 9: redaction matches whole name segments, so business values that merely contain a marker are kept
    public void R6f_F9_GivenNamesContainingMarkersInsideWords_WhenSerializedForAudit_ThenKept()
    {
        var json = AuditWriter.ToJson(new
        {
            AssetsKeepingClass = "Pumps",
            PasswordSetAt = "2026-10-31T00:00:00Z",
            Spinner = "kept",
            TokenExpiresAt = "2026-11-01",
            Password = "hunter2-hunter2",
            ApiToken = "tok",
            Pin = "1234",
            PinVerifier = "AQAA",
            KeyHash = "abc",
            ClientSecretEnc = "enc",
            RecoveryCodes = new[] { "AAAA-BBBB" },
            Nested = new { ClientSecret = "deep" },
        })!;
        var o = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("Pumps", (string?)o["assets_keeping_class"]);
        Assert.Equal("2026-10-31T00:00:00Z", (string?)o["password_set_at"]);
        Assert.Equal("kept", (string?)o["spinner"]);
        Assert.Equal("2026-11-01", (string?)o["token_expires_at"]);
        foreach (var key in new[] { "password", "api_token", "pin", "pin_verifier", "key_hash", "client_secret_enc", "recovery_codes" })
        {
            Assert.Equal("[redacted]", (string?)o[key]);
        }

        Assert.Equal("[redacted]", (string?)o["nested"]!["client_secret"]);
    }
}
