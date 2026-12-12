using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 3 R7a: lists, bulk, planning seams, QR links (WOM-37, WOM-38, WOM-39, WOM-07, WOM-45; spec 7.4, 7.9, 7.10, 10.2, 10.4; F121-F128) ----------

/// <summary>A parsed sort of the work order list: one of <see cref="WorkOrderListQueries.SortKeys"/> and its direction.</summary>
public sealed record WorkOrderListSort(string Key, bool Descending);

/// <summary>One custom field filter (WOM-40 leftovers, one field at a time): a text/choice/boolean value, a number range or a date range.</summary>
public sealed record CustomFieldFilter(Guid FieldId, string? Value, decimal? Min, decimal? Max, DateOnly? From, DateOnly? To);

/// <summary>
/// The work order list query as pure parsing (F122, F124): sort keys and direction, paging, the status list, date ranges, the one
/// custom field filter and the export audit's filter summary. Unknown sort keys or directions are field errors, never a silent default
/// and never a column name passed to SQL.
/// </summary>
public static class WorkOrderListQueries
{
    public const int MaxPageSize = 200;

    public static readonly string[] SortKeys = ["number", "priority", "due", "created", "updated"];

    private static readonly string[] PagingKeys = ["page", "pageSize"];

    public static WorkOrderListSort ParseSort(string? sort, string? dir)
    {
        if (string.IsNullOrWhiteSpace(sort)) return new WorkOrderListSort("created", true);
        var key = sort.Trim();
        if (!SortKeys.Contains(key, StringComparer.Ordinal)) throw new ValidationException("sort", "Sort by number, priority, due date, created or updated.");
        if (dir is null) return new WorkOrderListSort(key, false);
        return dir.Trim().ToLowerInvariant() switch
        {
            "asc" => new WorkOrderListSort(key, false),
            "desc" => new WorkOrderListSort(key, true),
            _ => throw new ValidationException("dir", "Sort ascending (asc) or descending (desc)."),
        };
    }

    public static int PageSize(int? requested) => Math.Clamp(requested ?? Paging.DefaultPageSize, 1, MaxPageSize);

    public static string[] Statuses(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? [] : [.. csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    public static (DateOnly? From, DateOnly? To) ParseRange(string name, string? from, string? to)
    {
        var f = Date(name + "From", from);
        var t = Date(name + "To", to);
        if (f is { } a && t is { } b && a > b) throw new ValidationException(name + "From", "The start of the range is after its end.");
        return (f, t);
    }

    public static CustomFieldFilter? ParseCustom(Guid? fieldId, string? value, string? min, string? max, string? from, string? to)
    {
        var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var anyCondition = v is not null || !string.IsNullOrWhiteSpace(min) || !string.IsNullOrWhiteSpace(max) || !string.IsNullOrWhiteSpace(from) || !string.IsNullOrWhiteSpace(to);
        if (fieldId is not { } id)
        {
            if (anyCondition) throw new ValidationException("customFieldId", "Choose the custom field to filter on.");
            return null;
        }

        if (!anyCondition) throw new ValidationException("customValue", "Enter the value to filter the custom field on.");
        var lo = Number("customMin", min);
        var hi = Number("customMax", max);
        if (lo is { } l && hi is { } h && l > h) throw new ValidationException("customMin", "The minimum is above the maximum.");
        var (f, t) = ParseRange("custom", from, to);
        return new CustomFieldFilter(id, v, lo, hi, f, t);
    }

    public static string FilterKind(string dataKind) => dataKind switch
    {
        "text" => "contains",
        "choice" or "boolean" => "equals",
        "number" or "date" => "range",
        _ => throw new ArgumentException($"Unknown custom field data kind '{dataKind}'.", nameof(dataKind)),
    };

    /// <summary>The export audit's filter summary: sorted "key=value" pairs joined by "; ", blanks and paging dropped (never the rows).</summary>
    public static string Summary(IReadOnlyDictionary<string, string?> query) =>
        string.Join("; ", query.Where(kv => !string.IsNullOrWhiteSpace(kv.Value) && !PagingKeys.Contains(kv.Key, StringComparer.Ordinal))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value!.Trim()}"));

    private static DateOnly? Date(string field, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new ValidationException(field, "Enter a date as yyyy-mm-dd.");
    }

    private static decimal? Number(string field, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : throw new ValidationException(field, "Enter a number.");
    }
}

/// <summary>
/// The bulk request guard (spec 7.9, 10.2; F123): which operations may run in bulk, the selection cap (rule data
/// workorders.bulk_max_selection, passed in) and the reason shown for an operation that is never bulk.
/// </summary>
public static class BulkRules
{
    public const string NotAllowedCode = "bulk_not_allowed";
    public const string TooManyCode = "bulk_too_many";
    public const string EmptyCode = "bulk_empty";
    public const string NotFoundCode = "not_found";

    public const string Assign = "assign";
    public const string Reprioritize = "reprioritize";
    public const string Submit = "submit";
    public const string Plan = "plan";
    public const string Hold = "hold";
    public const string Release = "release";
    public const string Cancel = "cancel";
    public const string ChangeDueDate = "change_due_date"; // Run 4 R1b CO-5 (WOM-07 carry-over): params dueDate (yyyy-MM-dd) and reason

    /// <summary>Spec 7.9: assign, reprioritize, and the status changes submit, plan, hold, release and cancel.</summary>
    public static readonly string[] Operations = [Assign, Reprioritize, Submit, Plan, Hold, Release, Cancel, ChangeDueDate];

    /// <summary>The operation is checked first, then the count (none, or more than the cap); null when the request may run.</summary>
    public static string? Check(string? operation, int count, int maxSelection)
    {
        if (operation is null || !Operations.Contains(operation, StringComparer.Ordinal)) return NotAllowedCode;
        if (count < 1) return EmptyCode;
        return count > maxSelection ? TooManyCode : null;
    }

    public static string NotAllowedReason(string? operation) => string.IsNullOrWhiteSpace(operation)
        ? "Choose a bulk action: assign, reprioritize, submit, plan, hold, release, cancel or change due date."
        : $"\"{operation.Trim()}\" cannot be done in bulk. Approve, start, complete, verify, sign, close and reopen are done one order at a time.";
}

/// <summary>
/// The planning seams as pure rules (WOM-07, WOM-45; spec 4.1, 7.4, 10.4; F128). A generated or PM-linked order is planned work
/// whatever was chosen; the broke-into-schedule value is "Not evaluated" while it is unknown (null), and only an explicit true counts.
/// </summary>
public static class PlanningSeams
{
    public const string NotEvaluated = "Not evaluated";
    public const string PlannedLockedCode = "planned_locked";

    public static bool PlannedLocked(bool generated, Guid? pmScheduleId) => generated || pmScheduleId is not null;

    public static bool EffectivePlanned(bool? chosen, bool typeDefault, bool generated, Guid? pmScheduleId) =>
        PlannedLocked(generated, pmScheduleId) || (chosen ?? typeDefault);

    public static string? PlannedChange(bool newValue, bool generated, Guid? pmScheduleId) =>
        !newValue && PlannedLocked(generated, pmScheduleId) ? PlannedLockedCode : null;

    public static string BrokeInLabel(bool? value) => value switch
    {
        null => NotEvaluated,
        true => "Yes",
        false => "No",
    };

    public static bool CountsAsBrokeIn(bool? value) => value == true;
}

/// <summary>
/// The schedule freeze point seam (spec 7.4, 10.4): the instant after which work added to a site's scheduled week "broke into" it.
/// Module B (PM and scheduling) supplies it; until then the implementation answers null and broke_into_schedule stays unknown.
/// </summary>
public interface IScheduleFreezePoint
{
    Task<DateTimeOffset?> FreezePointAsync(Guid siteId, DateOnly week, CancellationToken ct = default);
}

/// <summary>The Run 3 freeze point: none (Module B absent), so the derivation is never evaluated.</summary>
public sealed class NoScheduleFreezePoint : IScheduleFreezePoint
{
    public Task<DateTimeOffset?> FreezePointAsync(Guid siteId, DateOnly week, CancellationToken ct = default) => Task.FromResult<DateTimeOffset?>(null);
}

/// <summary>
/// The QR deep link (WOM-39; spec 4.1, 7.10; F127): the opaque, unguessable 12-character code (cryptographic randomness, never
/// derived from the number, title, asset or tenant), its shape check and the link text {PublicBaseUrl}/w/{qr_code}.
/// </summary>
public static partial class WorkOrderLinks
{
    public const string NotFoundCode = "qr_not_found";
    public const int CodeLength = 12;

    public static string NewQrCode() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(9)).Replace('+', '-').Replace('/', '_');

    public static bool IsQrCode(string? code) => code is not null && Shape().IsMatch(code);

    public static string DeepLink(string publicBaseUrl, string qrCode)
    {
        if (!IsQrCode(qrCode)) throw new ArgumentException("Not a work order QR code.", nameof(qrCode));
        if (string.IsNullOrWhiteSpace(publicBaseUrl)) throw new ArgumentException("The public base URL is required.", nameof(publicBaseUrl));
        return publicBaseUrl.Trim().TrimEnd('/') + "/w/" + qrCode;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{12}$")]
    private static partial Regex Shape();
}
