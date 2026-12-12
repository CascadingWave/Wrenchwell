// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract types (QA proposal; F124 "one server-side CSV writer in SharedKernel; Imports delegates to it"; namespace
// Wrenchwell.SharedKernel, pure; Developer rules at Gate 3).
//   public static class CsvText
//   {
//       // the rule moved from Modules.Imports Csv.Neutralise (R6f/R6h): a value starting (after any leading single quotes) with
//       // = + - @ tab or carriage return gets one leading single quote; any other value is returned unchanged
//       public static string Neutralise(string value);
//       public static string Restore(string value);      // the exact reverse (moved from Csv.Restore)
//       public static string Quote(string value);        // RFC 4180: wrapped in double quotes (inner quotes doubled) when it has a comma, quote, CR, LF or edge space
//       // one cell: string -> Quote(Neutralise(s)); null -> ""; decimal/int/long/double -> invariant number text, NEVER neutralised (a
//       // number cannot carry a formula: -5 stays -5); bool -> "true"/"false"; DateOnly -> yyyy-MM-dd
//       public static string Cell(object? value);
//       // UTF-8 WITH byte-order mark, CRLF line ends, header cells written like text cells (neutralised and quoted)
//       public static byte[] Write(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<object?>> rows);
//   }
//   Modules.Imports Csv.Neutralise / Csv.Restore delegate to CsvText (same answers); Csv.Write (templates, error file) is unchanged:
//   no BOM and no neutralising of its own (the R6f test pins "=A1\r\n").
using System.Text;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: the shared CSV writer and its formula neutralisation (WOM-38-AC2, WRQ-12-AC4, WOM-44-AC5; spec 7.10; F124). ExportTests
/// (integration) proves the endpoints use it.
/// </summary>
public sealed class CsvNeutraliseTests
{
    [Theory] // WOM-38-AC2 / spec 7.10: every leading trigger character is neutralised with one single quote
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+SUM(A1)", "'+SUM(A1)")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("\tTabbed", "'\tTabbed")]
    [InlineData("\rReturn", "'\rReturn")]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")] // WRQ-12-AC4 sample
    public void WOM38_AC2_GivenLeadingTrigger_WhenNeutralised_ThenPrefixedWithQuote(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Neutralise(value));
    }

    [Theory] // WOM-38-AC2 "other cells are unchanged": plain text, empty, a trigger not at the start
    [InlineData("Replace seal on transfer pump 2")]
    [InlineData("")]
    [InlineData("a=b")]
    [InlineData("WO-000123")]
    public void WOM38_AC2_GivenPlainValue_WhenNeutralised_ThenUnchanged(string value)
    {
        Assert.Equal(value, CsvText.Neutralise(value));
    }

    // Run 6 K311: CSE-R5-48 widening (amended on purpose). Was [InlineData(" =x")] in the "unchanged" theory above ("a leading space is not
    // a trigger"); whitespace followed by a trigger is now neutralised with one apostrophe (CO-R6-6-AC6, r3_contract.md section 0).
    [Fact]
    public void WOM38_AC2_GivenLeadingSpaceThenTrigger_WhenNeutralised_ThenOneApostrophe()
    {
        Assert.Equal("' =x", CsvText.Neutralise(" =x"));
        Assert.Equal(" =x", CsvText.Restore(CsvText.Neutralise(" =x")));
    }

    [Theory] // R6h CR4 carried over: a value already starting with quotes then a trigger gets one more, so Restore always removes exactly one
    [InlineData("'=A1", "''=A1")]
    [InlineData("''-5", "'''-5")]
    [InlineData("'plain", "'plain")]
    public void WOM38_GivenLeadingQuotes_WhenNeutralised_ThenOneMoreQuoteOnlyBeforeATrigger(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Neutralise(value));
        Assert.Equal(value, CsvText.Restore(CsvText.Neutralise(value)));
    }

    [Fact] // F124 "one implementation": the import module answers exactly as the shared writer (it delegates)
    public void WOM38_GivenImportCsvHelpers_WhenCompared_ThenSameAnswersAsSharedWriter()
    {
        foreach (var v in new[] { "=1+1", "+a", "-5", "@x", "\tt", "\rr", "plain", "", "'=A1", "''-5", "a=b" })
        {
            Assert.Equal(CsvText.Neutralise(v), Wrenchwell.Modules.Imports.Csv.Neutralise(v));
            Assert.Equal(CsvText.Restore(v), Wrenchwell.Modules.Imports.Csv.Restore(v));
        }
    }

    [Theory] // RFC 4180 quoting: comma, double quote, line breaks and edge spaces are wrapped; inner quotes doubled
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData(" edge ", "\" edge \"")]
    public void WOM38_GivenSpecialCharacters_WhenQuoted_ThenRfc4180(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Quote(value));
    }

    [Fact] // spec 7.10: "numeric columns are written from numeric types and cannot carry formulas" - a negative number is not neutralised; text "-5" is
    public void WOM38_GivenTypedCells_WhenWritten_ThenNumbersPlainAndTextNeutralised()
    {
        Assert.Equal("-5", CsvText.Cell(-5m));
        Assert.Equal("1234.5", CsvText.Cell(1234.5m));
        Assert.Equal("42", CsvText.Cell(42));
        Assert.Equal("'-5", CsvText.Cell("-5"));
        Assert.Equal("\"'=1+1,2\"", CsvText.Cell("=1+1,2")); // neutralised, then quoted for the comma
        Assert.Equal(string.Empty, CsvText.Cell(null));
        Assert.Equal("true", CsvText.Cell(true));
        Assert.Equal("2026-11-04", CsvText.Cell(new DateOnly(2026, 11, 4)));
    }

    [Fact] // F124: UTF-8 with a byte-order mark once, CRLF line ends, the header neutralised too (a custom field label is user text)
    public void WOM38_GivenRows_WhenWritten_ThenBomCrlfAndNeutralisedHeader()
    {
        var bytes = CsvText.Write(["Number", "=Danger", "Cost"], [["WO-000001", "=1+1", 12.5m], ["WO-000002", "plain, with comma", null]]);
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 byte-order mark");
        Assert.False(bytes.Length > 6 && bytes[3] == 0xEF && bytes[4] == 0xBB && bytes[5] == 0xBF, "only one byte-order mark");
        var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal("Number,'=Danger,Cost\r\nWO-000001,'=1+1,12.5\r\nWO-000002,\"plain, with comma\",\r\n", text);
    }

    [Fact] // the round trip: what the writer writes, the import parser reads back (BOM skipped; the quote is visible text)
    public void WOM38_GivenWrittenFile_WhenParsed_ThenCellsAsWritten()
    {
        var bytes = CsvText.Write(["Title"], [["=1+1"], ["say \"hi\", then go"]]);
        var doc = Wrenchwell.Modules.Imports.Csv.Parse(bytes);
        Assert.Equal("Title", doc.Header[0]);
        Assert.Equal("'=1+1", doc.Rows[0].Cells[0]);
        Assert.Equal("say \"hi\", then go", doc.Rows[1].Cells[0]);
    }

    [Fact] // regression (R6f finding 8 test): the import module's plain template writer is unchanged - no BOM, no neutralising
    public void WOM38_GivenImportTemplateWriter_WhenWritten_ThenUnchanged()
    {
        Assert.Equal("=A1\r\n", Encoding.UTF8.GetString(Wrenchwell.Modules.Imports.Csv.Write(["=A1"], [])));
    }
}
