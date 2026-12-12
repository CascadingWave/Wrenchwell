using System.Text;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;

namespace Wrenchwell.Tests.Unit;

/// <summary>The import framework's pure parts (AST-08, round R5a): CSV reading and writing, header check, duplicate keys, parent cycles and order, cells.</summary>
public sealed class ImportFrameworkTests
{
    private static readonly ImportColumn[] Columns =
    [
        new("external_key", true, "key"), new("name", true, "name"), new("parent_external_key", false, "parent"), new("note", false, "note"),
    ];

    private static CsvDocument Doc(string text) => Csv.Parse(Encoding.UTF8.GetBytes(text));

    [Fact] // RFC 4180: quoted commas, doubled quotes and line breaks inside quotes; CRLF and LF; row numbers count records with the header as row 1
    public void AST08_GivenQuotedValues_WhenParsed_ThenCellsAndRowNumbersAreRight()
    {
        var doc = Doc("external_key,name\r\nK1,\"Pump, feed\"\r\nK2,\"Say \"\"hi\"\"\"\nK3,\"two\nlines\"\nK4,last");
        Assert.Equal(["external_key", "name"], doc.Header);
        Assert.Equal([2, 3, 4, 5], doc.Rows.Select(r => r.RowNumber));
        Assert.Equal("Pump, feed", doc.Rows[0].Cells[1]);
        Assert.Equal("Say \"hi\"", doc.Rows[1].Cells[1]);
        Assert.Equal("two\nlines", doc.Rows[2].Cells[1]);
        Assert.Equal("last", doc.Rows[3].Cells[1]);
    }

    [Fact] // blank lines and lines of empty cells are not rows, but the numbering still counts them; a byte-order mark is dropped
    public void AST08_GivenBlankLinesAndBom_WhenParsed_ThenSkippedButCounted()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("a,b\n1,2\n\n,,\n3,4\n\n")).ToArray();
        var doc = Csv.Parse(bytes);
        Assert.Equal("a", doc.Header[0]);
        Assert.Equal([2, 5], doc.Rows.Select(r => r.RowNumber));
    }

    [Theory] // file-level refusals: not UTF-8, semicolons, tabs, an unclosed quote, a stray quote, empty, no header
    [InlineData(new byte[] { 0x61, 0x2C, 0x62, 0x0A, 0xE9, 0x2C, 0x31 }, "not UTF-8")]
    [InlineData(new byte[] { 0x61, 0x3B, 0x62, 0x0A, 0x31, 0x3B, 0x32 }, "semicolons")]
    [InlineData(new byte[] { 0x61, 0x09, 0x62, 0x0A, 0x31, 0x09, 0x32 }, "tabs")]
    [InlineData(new byte[] { 0x61, 0x0A, 0x22, 0x31 }, "not closed")]
    [InlineData(new byte[] { 0x61, 0x0A, 0x31, 0x22, 0x32 }, "quote appears")]
    [InlineData(new byte[] { }, "empty")]
    [InlineData(new byte[] { 0x0A, 0x61 }, "header")]
    public void AST08_GivenBadFile_WhenParsed_ThenRefusedWithReason(byte[] content, string reason)
    {
        var ex = Assert.Throws<CsvFormatException>(() => Csv.Parse(content));
        Assert.Contains(reason, ex.Message, StringComparison.Ordinal);
    }

    [Fact] // writing quotes only what needs quoting, and what it writes reads back identically
    public void AST08_GivenCells_WhenWrittenAndReadBack_ThenIdentical()
    {
        string[] header = ["a", "b", "c"];
        string[] row = ["plain", "with, comma", "quote \" and\nbreak"];
        var bytes = Csv.Write(header, [row]);
        Assert.StartsWith("a,b,c\r\nplain,\"with, comma\",\"quote \"\" and\nbreak\"\r\n", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var back = Csv.Parse(bytes);
        Assert.Equal(row, back.Rows.Single().Cells);
        Assert.Equal("\" lead\"", Csv.Quote(" lead"));
    }

    [Fact] // header check: missing required and duplicate columns are errors; unknown columns are warnings; case and spacing ignored; error-file columns ignored silently
    public void AST08_GivenHeaders_WhenChecked_ThenErrorsAndWarnings()
    {
        var ok = ImportPlan.CheckHeader([" External_Key ", "NAME", "colour", "row_number", "error"], Columns);
        Assert.Empty(ok.Errors);
        Assert.Equal(["Unknown column \"colour\" is ignored."], ok.Warnings);
        Assert.Equal(0, ok.ColumnIndex["external_key"]);
        var bad = ImportPlan.CheckHeader(["name", "name", ""], Columns);
        Assert.Contains(bad.Errors, e => e.Contains("more than once", StringComparison.Ordinal));
        Assert.Contains(bad.Errors, e => e.Contains("Column 3 has no name", StringComparison.Ordinal));
        Assert.Contains(bad.Errors, e => e.Contains("\"external_key\" is missing", StringComparison.Ordinal));
    }

    [Fact] // duplicate external keys in one file: every occurrence is an error; a row with the wrong number of values is an error; blanks are null
    public void AST08_GivenDuplicateKeysAndShortRow_WhenPlanned_ThenPreErrors()
    {
        var doc = Doc("external_key,name,note\nK1,A,\nK2,B,x\nK1,C,\nK3,D\n");
        var plan = ImportPlan.Plan(doc, ImportPlan.CheckHeader(doc.Header, Columns), Columns, null);
        Assert.Equal([2, 3, 4, 5], plan.Select(p => p.RowNumber));
        Assert.Single(plan[0].PreErrors);
        Assert.Contains("rows 2, 4", plan[0].PreErrors[0].Text, StringComparison.Ordinal);
        Assert.Empty(plan[1].PreErrors);
        Assert.Single(plan[2].PreErrors);
        Assert.Contains("header has 3", Assert.Single(plan[3].PreErrors).Text, StringComparison.Ordinal);
        Assert.Null(plan[0].Values["note"]);
        Assert.Null(plan[0].Values["parent_external_key"]);
        Assert.Equal("x", plan[1].Values["note"]);
    }

    [Fact] // AST-08 S5: parent cycles in the file are errors on every member; parents are applied before children; other rows keep file order
    public void AST08_S5_GivenParentLinks_WhenPlanned_ThenCyclesFlaggedAndParentsFirst()
    {
        var doc = Doc("external_key,name,parent_external_key\nA,a,B\nB,b,A\nC,c,D\nD,d,E\nE,e,\nF,f,ELSEWHERE\nG,g,G\n");
        var plan = ImportPlan.Plan(doc, ImportPlan.CheckHeader(doc.Header, Columns), Columns, "parent_external_key");
        var errors = plan.Where(p => p.PreErrors.Count > 0).Select(p => p.ExternalKey).Order().ToList();
        Assert.Equal(["A", "B", "G"], errors);
        Assert.Contains("rows 2, 3", plan.Single(p => p.ExternalKey == "A").PreErrors[0].Text, StringComparison.Ordinal);
        var order = plan.Select(p => p.ExternalKey).ToList();
        Assert.True(order.IndexOf("E") < order.IndexOf("D") && order.IndexOf("D") < order.IndexOf("C"), string.Join(",", order));
        Assert.True(order.IndexOf("A") < order.IndexOf("F"), "rows without an in-file parent keep the file order");
    }

    [Fact] // error file: the same columns in the same order with the original cells, plus row_number and error (errors only, warnings left out)
    public void AST08_GivenBadRows_WhenErrorFileBuilt_ThenSameCsvPlusRowNumberAndError()
    {
        var doc = Doc("external_key,name\nK1,ok\nK2,\"bad, row\"\n");
        var results = new List<ImportRowResult>
        {
            new() { RowNumber = 2, Outcome = "created", RawValues = "{}", Messages = "[{\"column\":\"name\",\"text\":\"similar\",\"isWarning\":true}]" },
            new() { RowNumber = 3, Outcome = "skipped", RawValues = "{}", Messages = "[{\"column\":\"name\",\"text\":\"Too long\",\"isWarning\":false},{\"column\":null,\"text\":\"note\",\"isWarning\":true}]" },
        };
        var text = Encoding.UTF8.GetString(ImportService.ErrorFile(doc, results));
        Assert.Equal("external_key,name,row_number,error\r\nK2,\"bad, row\",3,name: Too long\r\n", text);
    }

    [Theory] // cells: yes/no, ISO dates only, plain decimals; blank is the default
    [InlineData("Yes", true, true)]
    [InlineData("n", true, false)]
    [InlineData("", true, false)]
    [InlineData("maybe", false, false)]
    public void AST08_GivenBoolCell_WhenParsed_ThenYesNo(string cell, bool ok, bool value)
    {
        Assert.Equal(ok, ImportCells.TryBool(cell, false, out var v));
        if (ok) Assert.Equal(value, v);
        Assert.True(ImportCells.TryDate("2024-02-29", out var d) && d == new DateOnly(2024, 2, 29));
        Assert.False(ImportCells.TryDate("29/02/2024", out _));
        Assert.False(ImportCells.TryDate("2023-02-29", out _));
        Assert.True(ImportCells.TryDecimal("-12.50", out var m) && m == -12.50m);
        Assert.False(ImportCells.TryDecimal("$12", out _));
        Assert.False(ImportCells.TryDecimal("1,200.00", out _));
    }
}
