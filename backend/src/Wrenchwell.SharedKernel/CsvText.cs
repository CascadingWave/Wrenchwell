using System.Globalization;
using System.Text;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// The one server-side CSV writer for files handed to people (Run 3 R7a, F124; WOM-38-AC2, WRQ-12-AC4, WOM-44-AC5; Functional Spec
/// Work Orders v1 section 7.10). Formula neutralisation lives here once: the import module's Csv.Neutralise and Csv.Restore delegate
/// to it (its plain template writer keeps its own behaviour: no byte-order mark, no neutralising). Exports are UTF-8 with a byte-order
/// mark, CRLF line ends and RFC 4180 quoting; every text cell (the header included, a custom field label is user text) is neutralised;
/// numbers are written from numeric types and are never neutralised (a number cannot carry a formula).
/// </summary>
public static class CsvText
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Spreadsheet formula injection guard (R6f finding 8, D84; widened by CSE-R5-48, CO-R6-6): a value starting with tab, carriage
    /// return or line feed, or with = + - @ or their full-width forms after any leading whitespace, gets one
    /// leading single quote, so a spreadsheet shows it as text. A value that already starts with one or more quotes followed by
    /// such a character gets one more (R6h CR4, D88), so <see cref="Restore"/> always removes exactly one. Any other value is
    /// returned unchanged.
    /// </summary>
    public static string Neutralise(string value) => StartsWithQuotesThenTrigger(value, minQuotes: 0) ? "'" + value : value;

    /// <summary>The exact reverse of <see cref="Neutralise"/>: one quote removed when quotes are followed by a trigger character.</summary>
    public static string Restore(string value) => StartsWithQuotesThenTrigger(value, minQuotes: 1) ? value[1..] : value;

    /// <summary>RFC 4180: wrapped in double quotes (inner quotes doubled) when the value has a comma, quote, line break or an edge space.</summary>
    public static string Quote(string value)
    {
        var needs = value.Length > 0 && (value.IndexOfAny([',', '"', '\r', '\n']) >= 0 || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]));
        return needs ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>
    /// One cell: text is neutralised then quoted; null is empty; numbers are invariant text and never neutralised; booleans are
    /// true/false; a date is yyyy-MM-dd; an instant is ISO 8601 in UTC.
    /// </summary>
    public static string Cell(object? value) => value switch
    {
        null => string.Empty,
        string s => Quote(Neutralise(s)),
        bool b => b ? "true" : "false",
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        Guid g => g.ToString(),
        _ => Quote(Neutralise(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)),
    };

    /// <summary>The file: UTF-8 with one byte-order mark, CRLF line ends, the header written like text cells.</summary>
    public static byte[] Write(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<object?>> rows)
    {
        var sb = new StringBuilder();
        HeaderLine(sb, header);
        foreach (var r in rows) Line(sb, r);
        var body = new UTF8Encoding(false).GetBytes(sb.ToString());
        var bytes = new byte[Bom.Length + body.Length];
        Bom.CopyTo(bytes, 0);
        body.CopyTo(bytes, Bom.Length);
        return bytes;
    }

    /// <summary>The UTF-8 byte-order mark written once at the start of every export (shared with <see cref="CsvStreamWriter"/>).</summary>
    internal static ReadOnlySpan<byte> ByteOrderMark => Bom;

    /// <summary>The header line: labels written like text cells (shared with <see cref="CsvStreamWriter"/>).</summary>
    internal static void HeaderLine(StringBuilder sb, IReadOnlyList<string> header) => Line(sb, header.Select(h => (object?)h).ToList());

    /// <summary>One CRLF-terminated line of cells (shared with <see cref="CsvStreamWriter"/>: single-sourced cell code).</summary>
    internal static void Line(StringBuilder sb, IReadOnlyList<object?> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Cell(cells[i]));
        }

        sb.Append("\r\n");
    }

    /// <summary>
    /// Review fix round 1 (14): the length of the format character (category Cf) at <paramref name="i"/>, 0 when there is none; decoded as a
    /// rune so the tag characters outside the BMP (U+E0001, U+E0020 to U+E007F, two UTF-16 units) are skipped like U+200B.
    /// </summary>
    private static int FormatLength(string value, int i) =>
        Rune.DecodeFromUtf16(value.AsSpan(i), out var r, out var n) == System.Buffers.OperationStatus.Done && Rune.GetUnicodeCategory(r) == UnicodeCategory.Format ? n : 0;

    private static bool StartsWithQuotesThenTrigger(string value, int minQuotes)
    {
        var i = 0;
        while (i < value.Length && value[i] == '\'') i++;
        if (i < minQuotes || i >= value.Length) return false;

        // CO-R7-12 (CSE-R6-46, CSE-R5-48): invisible Unicode format characters (category Cf: U+200B to U+200D, U+2060, U+FEFF, U+00AD)
        // are skipped like whitespace, right after the quotes and inside the whitespace run, so they cannot hide a trigger.
        for (int n; i < value.Length && (n = FormatLength(value, i)) > 0;) i += n;
        if (i >= value.Length) return false;

        // CSE-R5-48 widening (CO-R6-6): tab, CR or LF first; or, after any run of whitespace, = + - @ or a full-width form.
        if (value[i] is '\t' or '\r' or '\n') return true;
        for (int n; i < value.Length && (char.IsWhiteSpace(value[i]) ? (n = 1) > 0 : (n = FormatLength(value, i)) > 0);) i += n;
        return i < value.Length && value[i] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠';
    }
}
