using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run6;

/// <summary>
/// Run 6 R3a (QA, red first): the CSV neutralisation widening (CSE-R5-48; CO-R6-6-AC6, RPT-23-AC5; r3_contract.md section 0). Rule after the
/// entry, over the text after any leading apostrophes: a trigger when (a) its first character is tab, CR or LF, or (b) after skipping any run of
/// whitespace (char.IsWhiteSpace) the next character is = + - @ or a full-width form U+FF1D U+FF0B U+FF0D U+FF20. Neutralise adds one leading
/// apostrophe to a trigger; Restore removes exactly one (D88). Numbers written from typed values are never neutralised. The Run 3 pinned case
/// " =x" is amended in Run3/CsvNeutraliseTests.cs. Full-width characters are written as escapes (the file stays ASCII).
/// </summary>
public sealed class CsvNeutraliseWideningTests
{
    private static readonly char[] Triggers = ['=', '+', '-', '@', '＝', '＋', '－', '＠'];

    /// <summary>The test-side oracle of the entry's predicate (CO-R6-6, "Rule after this entry").</summary>
    private static bool IsTrigger(string value)
    {
        var i = 0;
        while (i < value.Length && value[i] == '\'') i++;
        if (i >= value.Length) return false;
        if (value[i] is '\t' or '\r' or '\n') return true;
        while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
        return i < value.Length && Triggers.Contains(value[i]);
    }

    [Theory] // CO-R6-6-AC6 named cases: the first seven are prefixed with exactly one apostrophe; "'=A1" becomes "''=A1"
    [InlineData("\n=1+1", "'\n=1+1")]
    [InlineData(" =cmd", "' =cmd")]
    [InlineData("\t =x", "'\t =x")]
    [InlineData("＝1", "'＝1")]
    [InlineData("＋1", "'＋1")]
    [InlineData("－1", "'－1")]
    [InlineData("＠SUM", "'＠SUM")]
    [InlineData("'=A1", "''=A1")]
    [InlineData(" @SUM(A1)", "' @SUM(A1)")] // RPT-23-AC5
    [InlineData(" =1", "' =1")] // NBSP then a trigger
    [InlineData("　+1", "'　+1")] // ideographic space then a trigger
    [InlineData("\r\n-2", "'\r\n-2")]
    public void CO_R6_6_AC6_GivenWidenedTrigger_WhenNeutralised_ThenOneApostrophe(string value, string expected)
    {
        Assert.Equal(expected, CsvText.Neutralise(value));
        Assert.Equal(value, CsvText.Restore(CsvText.Neutralise(value)));
    }

    [Theory] // CO-R6-6-AC6: plain values stay unchanged (a leading space before text, a trigger not at the start, whitespace only)
    [InlineData(" hello")]
    [InlineData("a=b")]
    [InlineData("WO-000123")]
    [InlineData("   ")]
    [InlineData("")]
    [InlineData("x ＝ y")]
    public void CO_R6_6_AC6_GivenPlainValue_WhenNeutralised_ThenUnchanged(string value)
    {
        Assert.Equal(value, CsvText.Neutralise(value));
        Assert.Equal(value, CsvText.Restore(value));
    }

    private static List<string> Product()
    {
        var data = new List<string>();
        string[] leaders = ["", " ", "\t", "\n", "\r\n", " ", "　", " \t"];
        string[] chars = ["=", "+", "-", "@", "＝", "＋", "－", "＠", "a", "Z", "0", "7", "'", ""];
        string[] tails = ["", "x", "1+1", "|cmd"];
        for (var q = 0; q <= 3; q++)
        foreach (var l in leaders)
        foreach (var c in chars)
        foreach (var t in tails)
            data.Add(new string('\'', q) + l + c + t);
        return data;
    }

    [Fact] // CO-R6-6-AC6 property: over the whole product Restore(Neutralise(v)) == v, and Neutralise adds exactly one apostrophe iff the predicate holds
    public void CO_R6_6_AC6_GivenTriggerProduct_WhenNeutralisedAndRestored_ThenExactAndOneApostropheIffTrigger()
    {
        var failures = new List<string>();
        foreach (var v in Product())
        {
            var n = CsvText.Neutralise(v);
            if (CsvText.Restore(n) != v) failures.Add($"restore {Esc(v)} -> {Esc(n)} -> {Esc(CsvText.Restore(n))}");
            var expected = IsTrigger(v) ? "'" + v : v;
            if (n != expected) failures.Add($"neutralise {Esc(v)}: expected {Esc(expected)}, got {Esc(n)}");
        }

        Assert.True(failures.Count == 0, $"{failures.Count} cases differ from the rule, first: {string.Join(" | ", failures.Take(8))}");

        static string Esc(string s) => string.Concat(s.Select(ch => ch < 0x20 || ch > 0x7E ? $"\\u{(int)ch:X4}" : ch.ToString()));
    }

    [Fact] // CO-R6-6-AC6 / RPT-23-AC5: numbers written from typed values stay numbers; text that looks like a number is neutralised
    public void CO_R6_6_AC6_GivenTypedNumbers_WhenWritten_ThenUntouched()
    {
        Assert.Equal("-5", CsvText.Cell(-5m));
        Assert.Equal("1234.5", CsvText.Cell(1234.5m));
        Assert.Equal("-3", CsvText.Cell(-3));
        Assert.Equal("'-5", CsvText.Cell("-5"));
        Assert.Equal("' -5", CsvText.Cell(" -5"));
    }

    [Fact] // RPT-23-AC5: header labels are neutralised with the same rule (a header "=x" and a widened " =x")
    public void RPT23_AC5_GivenTriggerHeaders_WhenWritten_ThenHeaderNeutralised()
    {
        var bytes = CsvText.Write(["=x", " =y", "＝z"], []);
        var text = new System.Text.UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal("'=x,' =y,'＝z\r\n", text);
    }

    [Fact] // CO-R6-6-AC7 (unit half): the import module restores the widened cases exactly (Csv.Restore delegates to CsvText)
    public void CO_R6_6_AC7_GivenWidenedCases_WhenImportHelpersCompared_ThenSameAnswersAndExactRestore()
    {
        foreach (var v in new[] { "\n=1+1", " =cmd", "\t =x", "＝1", "＋1", "－1", "＠SUM", " hello", "a=b" })
        {
            Assert.Equal(CsvText.Neutralise(v), Wrenchwell.Modules.Imports.Csv.Neutralise(v));
            Assert.Equal(v, Wrenchwell.Modules.Imports.Csv.Restore(CsvText.Neutralise(v)));
        }
    }
}
