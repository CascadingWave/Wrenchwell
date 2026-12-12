using System.Globalization;
using System.Text;
using Wrenchwell.SharedKernel;
using ImportCsv = Wrenchwell.Modules.Imports.Csv;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R2a (QA qa4, red first): CO-R7-12 CSE-R6-46 / CSE-R5-48, the CSV neutraliser treats Unicode Format characters (category Cf: U+200B to
/// U+200D, U+2060, U+FEFF, U+00AD ...) like whitespace in BOTH places of CsvText.StartsWithQuotesThenTrigger: skipped right after the leading
/// apostrophes before the tab/CR/LF test, and skipped inside the whitespace run before = + - @ (and full-width forms). Neutralise adds one
/// apostrophe, Restore removes exactly one (D88). The oracle below is the entry's amended rule (Run 6 CsvNeutraliseWideningTests.IsTrigger plus
/// format characters). Format characters are written as escapes so the file stays ASCII.
/// </summary>
public sealed class R2aCsvFormatCharTests
{
    private static readonly char[] Triggers = ['=', '+', '-', '@', '＝', '＋', '－', '＠'];

    private static bool IsFormat(char c) => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;

    /// <summary>The entry's amended predicate (CO-R7-12 fix paragraph): format characters skipped like whitespace in both places.</summary>
    private static bool IsTrigger(string value)
    {
        var i = 0;
        while (i < value.Length && value[i] == '\'') i++;
        if (i >= value.Length) return false;
        while (i < value.Length && IsFormat(value[i])) i++;
        if (i >= value.Length) return false;
        if (value[i] is '\t' or '\r' or '\n') return true;
        while (i < value.Length && (char.IsWhiteSpace(value[i]) || IsFormat(value[i]))) i++;
        return i < value.Length && Triggers.Contains(value[i]);
    }

    private static string Esc(string s) => string.Concat(s.Select(ch => ch < 0x20 || ch > 0x7E ? $"\\u{(int)ch:X4}" : ch.ToString()));

    public static TheoryData<string, string> FormatLed() => new()
    {
        { "​=cmd", "'​=cmd" },
        { "​ =cmd", "'​ =cmd" },
        { "‌+1", "'‌+1" },
        { "‍@SUM(A1)", "'‍@SUM(A1)" },
        { "⁠-1", "'⁠-1" },
        { "﻿=1+1", "'﻿=1+1" },
        { " ​ =x", "' ​ =x" }, // space, format, space
        { "'﻿=x", "''﻿=x" }, // one leading apostrophe gets one more
    };

    [Theory] // CO-R7-12-AC1: a format character before a trigger is neutralised by CsvText.Neutralise / Cell with exactly one added apostrophe (red on main: written unchanged)
    [MemberData(nameof(FormatLed))]
    public void CO_R7_12_AC1_GivenFormatCharBeforeTrigger_WhenCellWritten_ThenOneApostrophe(string value, string expected)
    {
        Assert.True(expected == CsvText.Neutralise(value), $"Neutralise({Esc(value)}): expected {Esc(expected)}, got {Esc(CsvText.Neutralise(value))}");
        Assert.True(CsvText.Quote(expected) == CsvText.Cell(value), $"Cell({Esc(value)}): expected {Esc(CsvText.Quote(expected))}, got {Esc(CsvText.Cell(value))}");
        Assert.Equal(value, CsvText.Restore(CsvText.Neutralise(value)));
    }

    [Theory] // CO-R7-12-AC1: the same cells through the buffered CsvText.Write and the streaming CsvStreamWriter carry the one added apostrophe (red on main)
    [MemberData(nameof(FormatLed))]
    public async Task CO_R7_12_AC1_GivenFormatCharBeforeTrigger_WhenWrittenBufferedAndStreamed_ThenOneApostrophe(string value, string expected)
    {
        var line = "v\r\n" + CsvText.Quote(expected) + "\r\n";
        var buffered = CsvText.Write(["v"], [new object?[] { value }]);
        await using var ms = new MemoryStream();
        await CsvStreamWriter.WriteAsync(ms, ["v"], CsvStream.FromList([new object?[] { value }]), CancellationToken.None);
        var streamed = ms.ToArray();

        foreach (var (name, bytes) in new[] { ("buffered", buffered), ("streamed", streamed) })
        {
            Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, $"{name}: BOM");
            var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
            Assert.True(line == text, $"{name} {Esc(value)}: expected {Esc(line)}, got {Esc(text)}");
        }
    }

    [Theory] // CO-R7-12-AC2: no false positive: a value of only format characters, format then ordinary text, a trigger not at the start, empty, only apostrophes
    [InlineData("​")]
    [InlineData("​﻿⁠")]
    [InlineData("​ hello")]
    [InlineData("hello ​ =")]
    [InlineData("")]
    [InlineData("'")]
    [InlineData("'''")]
    [InlineData("­text")]
    public void CO_R7_12_AC2_GivenFormatCharsWithoutTrigger_WhenNeutralised_ThenUnchanged(string value)
    {
        Assert.True(value == CsvText.Neutralise(value), $"{Esc(value)} must not be neutralised, got {Esc(CsvText.Neutralise(value))}");
        Assert.Equal(value, CsvText.Restore(value));
        Assert.Equal(value, CsvText.Restore(CsvText.Neutralise(value)));
    }

    private static List<string> Generated()
    {
        // fixed seed: letters, digits, quotes, whitespace (space, NBSP, U+3000), tab, CR, LF, the format characters, = + - @ and full-width forms
        string[] alphabet =
        [
            "a", "Z", "0", "7", "'", "\"", " ", " ", "　", "\t", "\r", "\n",
            "​", "‌", "‍", "⁠", "﻿", "­",
            "=", "+", "-", "@", "＝", "＋", "－", "＠",
        ];
        var rng = new Random(20261111);
        var list = new List<string>(4000);
        for (var n = 0; n < 4000; n++)
        {
            var len = rng.Next(0, 7);
            var sb = new StringBuilder();
            for (var k = 0; k < len; k++) sb.Append(alphabet[rng.Next(alphabet.Length)]);
            list.Add(sb.ToString());
        }

        return list;
    }

    [Fact] // CO-R7-12-AC2 / AC3: over a fixed-seed generated set Restore(Neutralise(v)) == v, and Neutralise adds one apostrophe iff the amended oracle says trigger (red on main for format-led triggers)
    public void CO_R7_12_AC2_GivenGeneratedValues_WhenNeutralisedAndRestored_ThenExactAndAgreesWithAmendedOracle()
    {
        var generated = Generated();
        Assert.Contains(generated, v => IsTrigger(v) && v.TrimStart('\'').Length > 0 && IsFormat(v.TrimStart('\'')[0])); // the set exercises the new rule
        var failures = new List<string>();
        foreach (var v in generated)
        {
            var n = CsvText.Neutralise(v);
            if (CsvText.Restore(n) != v) failures.Add($"restore {Esc(v)} -> {Esc(n)} -> {Esc(CsvText.Restore(n))}");
            var expected = IsTrigger(v) ? "'" + v : v;
            if (n != expected) failures.Add($"neutralise {Esc(v)}: expected {Esc(expected)}, got {Esc(n)}");
        }

        Assert.True(failures.Count == 0, $"{failures.Count} cases differ from the amended rule, first: {string.Join(" | ", failures.Take(8))}");
    }

    [Fact] // CO-R7-12-AC2: the import reader reading an error-style file written by the export writer returns the original cells, a format-led trigger included (Csv.ParseForImport restores)
    public void CO_R7_12_AC2_GivenExportedFile_WhenReadByImportReader_ThenOriginalCells()
    {
        string[] values = ["​=HYPERLINK(\"x\")", "﻿=1+1", " ​ =x", "'﻿=x", "​ hello", "plain", "-5", "=A1", "a, \"b\"", "line1\nline2"];
        var bytes = CsvText.Write([Wrenchwell.Modules.Imports.ImportPlan.RowNumberColumn, "value"], values.Select((v, i) => (IReadOnlyList<object?>)new object?[] { i + 2, v }));
        var doc = ImportCsv.ParseForImport(bytes);
        Assert.Equal(values.Length, doc.Rows.Count);
        for (var i = 0; i < values.Length; i++)
        {
            Assert.True(values[i] == doc.Rows[i].Cells[1], $"row {i}: expected {Esc(values[i])}, got {Esc(doc.Rows[i].Cells[1])}");
        }

        // the written cell of the format-led trigger carries the apostrophe (red on main: written unchanged)
        var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("'​=HYPERLINK", text, StringComparison.Ordinal);
        Assert.Equal(CsvText.Neutralise("﻿=1+1"), ImportCsv.Neutralise("﻿=1+1"));
        Assert.Equal("﻿=1+1", ImportCsv.Restore(ImportCsv.Neutralise("﻿=1+1")));
    }

    [Theory] // CO-R7-12-AC3: the Run 3 / Run 6 pinned cases keep their output and the amended oracle agrees with the implementation on them
    [InlineData("=1+1", "'=1+1")]
    [InlineData("\n=1+1", "'\n=1+1")]
    [InlineData(" =cmd", "' =cmd")]
    [InlineData("\t =x", "'\t =x")]
    [InlineData("＝1", "'＝1")]
    [InlineData("＠SUM", "'＠SUM")]
    [InlineData("'=A1", "''=A1")]
    [InlineData(" =1", "' =1")]
    [InlineData("　+1", "'　+1")]
    [InlineData(" hello", " hello")]
    [InlineData("a=b", "a=b")]
    [InlineData("WO-000123", "WO-000123")]
    [InlineData("   ", "   ")]
    public void CO_R7_12_AC3_GivenPinnedCases_WhenNeutralised_ThenUnchangedAndOracleAgrees(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Neutralise(value));
        Assert.Equal(IsTrigger(value) ? "'" + value : value, CsvText.Neutralise(value));
        Assert.Equal(value, CsvText.Restore(CsvText.Neutralise(value)));
    }
}
