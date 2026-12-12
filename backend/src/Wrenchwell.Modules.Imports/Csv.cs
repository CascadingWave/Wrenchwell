using System.Text;

namespace Wrenchwell.Modules.Imports;

/// <summary>One data record of a CSV file: its row number as the user counts it (the header is row 1) and its cells.</summary>
public sealed record CsvRow(int RowNumber, IReadOnlyList<string> Cells);

public sealed record CsvDocument(IReadOnlyList<string> Header, IReadOnlyList<CsvRow> Rows);

/// <summary>A file-level problem (encoding, delimiter, quoting): the file is refused before anything is staged.</summary>
public sealed class CsvFormatException(string message) : Exception(message);

/// <summary>
/// RFC 4180 CSV reading and writing (AST-08 step 2 checks: encoding, delimiter, headers). UTF-8 only (a byte-order
/// mark is accepted and dropped); comma delimiter; double quotes escape commas, quotes and line breaks; CRLF or LF.
/// Blank lines are skipped but still counted. Row numbers count records, the header being row 1, so a quoted value
/// with a line break does not shift the numbers the user sees in the error file.
/// </summary>
public static class Csv
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static CsvDocument Parse(byte[] content)
    {
        string text;
        try
        {
            var offset = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? 3 : 0;
            text = StrictUtf8.GetString(content, offset, content.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            throw new CsvFormatException("The file is not UTF-8 text. Save it as \"CSV UTF-8\" and upload it again.");
        }

        if (text.Contains('\0', StringComparison.Ordinal)) throw new CsvFormatException("The file contains binary data. Upload a CSV text file.");
        var records = Records(text);
        if (records.Count == 0) throw new CsvFormatException("The file is empty. It needs a header row and at least one data row.");
        if (records[0].Count == 0) throw new CsvFormatException("The first line must be the header row with the column names.");
        var header = records[0].Select(h => h.Trim()).ToList();
        if (header.Count == 1 && header[0].Contains(';', StringComparison.Ordinal))
        {
            throw new CsvFormatException("The file uses semicolons between values. Use commas as the delimiter (save as \"CSV UTF-8 (comma delimited)\").");
        }

        if (header.Count == 1 && header[0].Contains('\t', StringComparison.Ordinal))
        {
            throw new CsvFormatException("The file uses tabs between values. Use commas as the delimiter.");
        }

        var rows = new List<CsvRow>(records.Count - 1);
        for (var i = 1; i < records.Count; i++)
        {
            if (records[i].All(string.IsNullOrWhiteSpace)) continue; // blank lines (also ",,,," left by spreadsheets) are not rows, but keep the numbering
            rows.Add(new CsvRow(i + 1, records[i]));
        }
        return new CsvDocument(header, rows);
    }

    private static List<List<string>> Records(string text)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStarted = false; // the current record has at least one character or delimiter
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    fieldStarted = true;
                    break;
                case '"':
                    throw new CsvFormatException($"A quote appears inside an unquoted value on row {records.Count + 1}. Put the whole value in quotes and double the inner quote.");
                case ',':
                    record.Add(field.ToString());
                    field.Clear();
                    fieldStarted = true;
                    break;
                case '\r' or '\n':
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    if (fieldStarted || field.Length > 0) record.Add(field.ToString());
                    records.Add(record); // an empty line stays an (empty) record so row numbers match the line numbers
                    record = [];
                    field.Clear();
                    fieldStarted = false;
                    break;
                default:
                    field.Append(c);
                    fieldStarted = true;
                    break;
            }
        }

        if (inQuotes) throw new CsvFormatException($"A quoted value on row {records.Count + 1} is not closed. Check for a missing closing quote.");
        if (fieldStarted || field.Length > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }

        while (records.Count > 0 && records[^1].Count == 0) records.RemoveAt(records.Count - 1);
        return records;
    }

    /// <summary>CSV text (CRLF line ends, UTF-8 without byte-order mark). Values with a comma, quote, line break or edge space are quoted.</summary>
    public static byte[] Write(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder();
        Line(sb, header);
        foreach (var r in rows) Line(sb, r);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void Line(StringBuilder sb, IReadOnlyList<string> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Quote(cells[i]));
        }

        sb.Append("\r\n");
    }

    /// <summary>
    /// Spreadsheet formula injection guard for files we hand back to people (R6f finding 8, D84): a cell starting with
    /// = + - @ tab or carriage return gets a leading single quote, so a spreadsheet shows it as text instead of running it.
    /// Used only when writing the import error file; the importer always reads the original values. A legitimate value
    /// such as -5 therefore shows as '-5 in the error file, and <see cref="ParseForImport"/> removes the quote again when
    /// the fixed error file is uploaded. A value that already starts with one or more quotes followed by such a character
    /// ('=A1, ''-5) gets one more quote too, so <see cref="Restore"/> can always remove exactly one (R6h CR4, D88).
    /// </summary>
    public static string Neutralise(string value) => Wrenchwell.SharedKernel.CsvText.Neutralise(value); // R7a F124: one implementation (SharedKernel)

    /// <summary>
    /// The exact reverse of <see cref="Neutralise"/> (R6g item 5, D87; R6h CR4, D88): when the value is one or more single
    /// quotes followed by = + - @ tab or carriage return, the one quote the error file added is removed; any other value is
    /// returned unchanged. Neutralise then Restore gives every value back as it was.
    /// </summary>
    public static string Restore(string value) => Wrenchwell.SharedKernel.CsvText.Restore(value); // R7a F124: one implementation (SharedKernel)

    /// <summary>
    /// Parses a file for import. An error file uploaded again after fixing it (its header carries the row_number or error
    /// column the error file adds) has the neutralising quote removed from every cell, so -5 stays -5 and a fixed row
    /// round-trips with its original values (R6g item 5). Any other file is read exactly as written.
    /// </summary>
    public static CsvDocument ParseForImport(byte[] content)
    {
        var doc = Parse(content);
        var errorFile = doc.Header.Any(h => h.Trim().ToLowerInvariant() is ImportPlan.RowNumberColumn or ImportPlan.ErrorColumn);
        if (!errorFile) return doc;
        return new CsvDocument(doc.Header.Select(Restore).ToList(), doc.Rows.Select(r => new CsvRow(r.RowNumber, r.Cells.Select(Restore).ToList())).ToList());
    }

    public static string Quote(string value) => Wrenchwell.SharedKernel.CsvText.Quote(value); // R7a F124: the shared RFC 4180 quoting
}
