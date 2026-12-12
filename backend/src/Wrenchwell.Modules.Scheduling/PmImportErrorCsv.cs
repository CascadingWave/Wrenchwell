using System.Globalization;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 7 ONB-R7-7: the error CSV of a PM schedule import. It is a stored import artifact bounded by the import limits (the failed rows of
/// the caller's own upload), written once with the one CSV writer; it is not a streamed export, so it sits outside the export sources
/// that must stream (CO-R6-6 scan).
/// </summary>
internal static class PmImportErrorCsv
{
    /// <summary>
    /// The failed rows with the file's own header in its own order plus row_number (the file line) and error (the reasons of that line),
    /// written by the one CSV writer (UTF-8 with BOM, CRLF, every text cell neutralised). Cells are restored first so a cell the export
    /// already neutralised carries exactly one quote.
    /// </summary>
    internal static byte[] Build(List<string> header, List<(int Line, List<string> Cells)> records, List<PmImportError> errors, string rowNumberColumn, string errorColumn)
    {
        var byLine = errors.GroupBy(e => e.Line).ToDictionary(g => g.Key, g => string.Join("; ", g.Select(e => e.Field is null ? e.Reason : $"{e.Field}: {e.Reason}")));
        var rows = records.Where(r => byLine.ContainsKey(r.Line)).Select(r =>
        {
            var cells = Enumerable.Range(0, header.Count).Select(k => (object?)(k < r.Cells.Count ? CsvText.Restore(r.Cells[k]) : string.Empty)).ToList();
            cells.Add(r.Line.ToString(CultureInfo.InvariantCulture));
            cells.Add(byLine[r.Line]);
            return (IReadOnlyList<object?>)cells;
        });
        return CsvText.Write([.. header, rowNumberColumn, errorColumn], rows);
    }
}
