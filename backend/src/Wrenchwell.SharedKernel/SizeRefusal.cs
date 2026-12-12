using System.Globalization;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// Run 7 ONB-R7-7 (RB-17, BR-29): the ONE shape of every import or export size refusal, so an integrator and the browser read them alike.
/// HTTP 422 with <c>code</c> (<see cref="FileTooLargeCode"/>, <see cref="ImportTooLargeCode"/> or <see cref="ExportTooLargeCode"/>), a plain
/// <c>detail</c> naming the numbers, the extensions <c>bytes</c>/<c>maxBytes</c> or <c>rowCount</c>/<c>maxRows</c>, and (additive, for the
/// readers that predate it) an <c>errors.file</c> entry carrying the same text as a ValidationException on "file" did. The existing code
/// names are kept; <see cref="FileTooLargeCode"/> is new.
/// </summary>
public static class SizeRefusal
{
    public const string FileTooLargeCode = "import_file_too_large";
    public const string ImportTooLargeCode = "import_too_large";
    public const string ExportTooLargeCode = "export_too_large";

    /// <summary>The field the browser readers know (the import wizard and the PM import page read errors.file).</summary>
    public const string Field = "file";

    /// <summary>A file larger than <paramref name="maxBytes"/> (rule data file.max_bytes).</summary>
    public static CodedException FileTooLarge(long bytes, long maxBytes) =>
        Make(FileTooLargeCode,
            $"The file is {Kb(bytes)} KB; the limit is {Kb(maxBytes)} KB. Split it into smaller files.",
            new Dictionary<string, object?> { ["bytes"] = bytes, ["maxBytes"] = maxBytes });

    /// <summary>A file (or a day's imports) with more rows than <paramref name="maxRows"/>; <paramref name="detail"/> names both numbers.</summary>
    public static CodedException ImportTooLarge(long rowCount, long maxRows, string detail) =>
        Make(ImportTooLargeCode, detail, new Dictionary<string, object?> { ["rowCount"] = rowCount, ["maxRows"] = maxRows });

    /// <summary>The standard row-limit text of an import file.</summary>
    public static CodedException ImportRows(long rowCount, long maxRows, string what) =>
        ImportTooLarge(rowCount, maxRows, $"The file has {N(rowCount)} rows; one {what} takes at most {N(maxRows)} rows. Split it into smaller files.");

    /// <summary>An export with more rows than <paramref name="maxRows"/>; <paramref name="detail"/> names both numbers.</summary>
    public static CodedException ExportTooLarge(long rowCount, long maxRows, string detail) =>
        Make(ExportTooLargeCode, detail, new Dictionary<string, object?> { ["rowCount"] = rowCount, ["maxRows"] = maxRows });

    /// <summary>The standard export cap text.</summary>
    public static CodedException ExportRows(long rowCount, long maxRows, string narrow = "Narrow the filter and export again.") =>
        ExportTooLarge(rowCount, maxRows, $"This export has {N(rowCount)} rows; one export takes at most {N(maxRows)}. {narrow}");

    private static CodedException Make(string code, string detail, Dictionary<string, object?> extensions)
    {
        extensions["errors"] = new Dictionary<string, string[]> { [Field] = [detail] };
        return new CodedException(422, code, detail, extensions);
    }

    private static string Kb(long bytes) => (bytes / 1024).ToString(CultureInfo.InvariantCulture);

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
}
