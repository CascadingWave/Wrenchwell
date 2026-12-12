using System.Text;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// A planned CSV export ready to stream (CO-R6-6): the access check, the count-then-cap and the audit event are done (and the audit committed)
/// before this exists; <see cref="Rows"/> is lazy (the query runs while the response streams). <see cref="Notice"/> is an optional
/// X-Export-Notice text (the planning CSV's truncate-with-header behaviour).
/// </summary>
public sealed record CsvStream(string FileName, IReadOnlyList<string> Header, IAsyncEnumerable<IReadOnlyList<object?>> Rows, string? Notice = null)
{
    /// <summary>Run 14 R7 (REF-67, additive): lines written before the header (the "Formula: ..." line of a report that states its formula); null when none.</summary>
    public IReadOnlyList<string>? Preamble { get; init; }

    /// <summary>Rows from an in-memory list that is already bounded (a single document, a small error report).</summary>
    public static async IAsyncEnumerable<IReadOnlyList<object?>> FromList(IEnumerable<IReadOnlyList<object?>> rows)
    {
        foreach (var r in rows)
        {
            yield return r;
        }

        await Task.CompletedTask;
    }
}

/// <summary>
/// The streaming CSV writer (Run 6 R3a, CO-R6-6 required behaviour 1, RPT-23; K244). Writes the byte-order mark once, the header, then
/// CRLF lines in batches, flushing per batch, through the SAME line and cell code as <see cref="CsvText.Write"/> (neutralise, quote and
/// cell typing stay single-sourced), so the bytes equal the buffered writer for the same rows. Rows are pulled from an async enumerable
/// (the query's AsAsyncEnumerable in its deterministic order): the whole set is never held in memory. A source error or a cancellation
/// propagates (the endpoint aborts the connection; never a complete-looking short file).
/// </summary>
public static class CsvStreamWriter
{
    /// <summary>Rows per batch: a technical buffer size, not a business threshold (rule-free constant, r3_contract section 1).</summary>
    public const int BatchRows = 500;

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Writes the file to <paramref name="stream"/>: BOM once, the header line, then the rows in flushed batches.</summary>
    public static Task WriteAsync(Stream stream, IReadOnlyList<string> header, IAsyncEnumerable<IReadOnlyList<object?>> rows, CancellationToken ct) =>
        WriteAsync(stream, header, rows, ct, null);

    /// <summary>
    /// Run 14 R7 (REF-67-AC6): as above with preamble lines (the report's "Formula:" and "Rules:") written after the BOM and before the header.
    /// A separate overload, so the four-parameter contract (CO-R6-6) is unchanged.
    /// </summary>
    public static async Task WriteAsync(Stream stream, IReadOnlyList<string> header, IAsyncEnumerable<IReadOnlyList<object?>> rows, CancellationToken ct,
        IReadOnlyList<string>? preamble)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(rows);

        await stream.WriteAsync(CsvText.ByteOrderMark.ToArray(), ct);
        var sb = new StringBuilder();
        // Run 14 R7 (REF-67): preamble lines as written (pack text; line breaks replaced by a space), each ended with CRLF like a CSV line
        foreach (var line in preamble ?? []) sb.Append(line.Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n");
        CsvText.HeaderLine(sb, header);
        var inBatch = 0;
        await foreach (var row in rows.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            CsvText.Line(sb, row);
            if (++inBatch < BatchRows) continue;
            await FlushAsync(stream, sb, ct);
            inBatch = 0;
        }

        await FlushAsync(stream, sb, ct);
    }

    private static async Task FlushAsync(Stream stream, StringBuilder sb, CancellationToken ct)
    {
        if (sb.Length > 0)
        {
            await stream.WriteAsync(Utf8.GetBytes(sb.ToString()), ct);
            sb.Clear();
        }

        await stream.FlushAsync(ct);
    }
}
