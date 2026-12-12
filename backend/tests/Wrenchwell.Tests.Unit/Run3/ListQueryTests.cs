// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record WorkOrderListSort(string Key, bool Descending);
//   public sealed record CustomFieldFilter(Guid FieldId, string? Value, decimal? Min, decimal? Max, DateOnly? From, DateOnly? To);
//   public static class WorkOrderListQueries
//   {
//       public static readonly string[] SortKeys;   // ["number", "priority", "due", "created", "updated"] (F122)
//       // sort null/blank -> ("created", desc) - today's order; a known key with dir null -> ascending; dir "asc"/"desc" (case-insensitive);
//       // an unknown key -> ValidationException field "sort"; an unknown dir -> ValidationException field "dir"
//       public static WorkOrderListSort ParseSort(string? sort, string? dir);
//       // null -> Paging.DefaultPageSize; clamped to 1..200 (the existing list behaviour, unchanged)
//       public static int PageSize(int? requested);
//       // comma list -> trimmed, distinct, blanks dropped, original order; null/blank -> empty
//       public static string[] Statuses(string? csv);
//       // inclusive range of yyyy-MM-dd texts; a text that is not a date -> ValidationException field name + "From" / name + "To";
//       // from after to -> ValidationException field name + "From"
//       public static (DateOnly? From, DateOnly? To) ParseRange(string name, string? from, string? to);
//       // one custom field at a time (WOM-40 leftovers): null when nothing is given; a value/min/max/from/to without fieldId ->
//       // ValidationException "customFieldId"; a fieldId with nothing to match -> ValidationException "customValue"; min > max ->
//       // ValidationException "customMin"; a non-number min/max -> ValidationException "customMin"/"customMax"; from > to -> "customFrom"
//       public static CustomFieldFilter? ParseCustom(Guid? fieldId, string? value, string? min, string? max, string? from, string? to);
//       // the filter kind per data kind: text -> "contains"; choice, boolean -> "equals"; number, date -> "range"; else ArgumentException
//       public static string FilterKind(string dataKind);
//       // the export audit's filter summary (F124: "the filter and row count, never the rows"): "key=value" pairs joined by "; ",
//       // keys sorted ordinally, blank values and paging keys (page, pageSize) dropped
//       public static string Summary(IReadOnlyDictionary<string, string?> query);
//   }
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: the work order list query as pure parsing (WOM-37 AC1, AC4; WOM-40 list filter; F122, F124; spec 7.9). WorkOrderListTests
/// (integration) proves the same rules on the server.
/// </summary>
public sealed class ListQueryTests
{
    // ============================================================================ sort (WOM-37-AC1)

    [Fact] // F122: the sort keys of the contract
    public void WOM37_AC1_GivenSortKeys_WhenRead_ThenTheFiveOfTheContract()
    {
        Assert.Equal(new[] { "number", "priority", "due", "created", "updated" }, WorkOrderListQueries.SortKeys);
    }

    [Fact] // regression: no sort keeps today's order (created, newest first)
    public void WOM37_GivenNoSort_WhenParsed_ThenCreatedDescending()
    {
        var s = WorkOrderListQueries.ParseSort(null, null);
        Assert.Equal("created", s.Key);
        Assert.True(s.Descending);
        Assert.Equal(s, WorkOrderListQueries.ParseSort("  ", null));
    }

    [Theory] // WOM-37-AC1: "sort by due date descending" and the other keys, both directions, case-insensitive direction
    [InlineData("due", "desc", "due", true)]
    [InlineData("due", "DESC", "due", true)]
    [InlineData("due", null, "due", false)]
    [InlineData("priority", "asc", "priority", false)]
    [InlineData("number", "asc", "number", false)]
    [InlineData("updated", "desc", "updated", true)]
    [InlineData(" created ", "asc", "created", false)]
    public void WOM37_AC1_GivenSortAndDir_WhenParsed_ThenKeyAndDirection(string sort, string? dir, string key, bool desc)
    {
        var s = WorkOrderListQueries.ParseSort(sort, dir);
        Assert.Equal(key, s.Key);
        Assert.Equal(desc, s.Descending);
    }

    [Theory] // negative: an unknown sort key or direction is a field error, never a silent default (and never a column name passed to SQL)
    [InlineData("title; DROP TABLE x", null, "sort")]
    [InlineData("cost", null, "sort")]
    [InlineData("due", "down", "dir")]
    [InlineData("due", "", "dir")]
    public void WOM37_GivenUnknownSortOrDir_WhenParsed_ThenFieldError(string sort, string? dir, string field)
    {
        var ex = Assert.Throws<ValidationException>(() => WorkOrderListQueries.ParseSort(sort, dir));
        Assert.True(ex.Errors.ContainsKey(field), $"field error on {field}: {string.Join(", ", ex.Errors.Keys)}");
    }

    // ============================================================================ paging and statuses (regression)

    [Theory] // regression of the existing list: default page size, clamped to 1..200
    [InlineData(null, -1)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(25, 25)]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    public void WOM37_GivenPageSize_WhenClamped_ThenWithinBounds(int? requested, int expected)
    {
        Assert.Equal(expected == -1 ? Paging.DefaultPageSize : expected, WorkOrderListQueries.PageSize(requested));
    }

    [Fact] // regression: the status filter stays a comma list (the R6a awaiting-verification view rides next to it)
    public void WOM37_GivenStatusList_WhenParsed_ThenTrimmedDistinctInOrder()
    {
        Assert.Equal(new[] { "in_progress", "on_hold" }, WorkOrderListQueries.Statuses(" in_progress, on_hold ,,in_progress"));
        Assert.Empty(WorkOrderListQueries.Statuses(null));
        Assert.Empty(WorkOrderListQueries.Statuses("  "));
    }

    // ============================================================================ date ranges (F122)

    [Fact] // F122: due and created ranges are inclusive dates
    public void WOM37_GivenDateRange_WhenParsed_ThenInclusiveDates()
    {
        var (from, to) = WorkOrderListQueries.ParseRange("due", "2026-11-01", "2026-11-30");
        Assert.Equal(new DateOnly(2026, 11, 1), from);
        Assert.Equal(new DateOnly(2026, 11, 30), to);
        Assert.Equal(((DateOnly?)new DateOnly(2026, 11, 1), (DateOnly?)new DateOnly(2026, 11, 1)), WorkOrderListQueries.ParseRange("due", "2026-11-01", "2026-11-01"));
        Assert.Equal(((DateOnly?)null, (DateOnly?)null), WorkOrderListQueries.ParseRange("due", null, " "));
    }

    [Theory] // boundary: a date that does not exist, a wrong format, and from after to are field errors
    [InlineData("2026-02-30", null, "dueFrom")]
    [InlineData(null, "11/30/2026", "dueTo")]
    [InlineData("2026-12-01", "2026-11-30", "dueFrom")]
    public void WOM37_GivenBadRange_WhenParsed_ThenFieldError(string? from, string? to, string field)
    {
        var ex = Assert.Throws<ValidationException>(() => WorkOrderListQueries.ParseRange("due", from, to));
        Assert.True(ex.Errors.ContainsKey(field), $"field error on {field}: {string.Join(", ", ex.Errors.Keys)}");
    }

    // ============================================================================ custom field filter (WOM-40 leftovers)

    [Theory] // F122: the filter kind follows the field's data kind (text contains, choice equals, number/date range)
    [InlineData("text", "contains")]
    [InlineData("choice", "equals")]
    [InlineData("boolean", "equals")]
    [InlineData("number", "range")]
    [InlineData("date", "range")]
    public void WOM40_GivenDataKind_WhenFilterKindAsked_ThenTheContractKind(string dataKind, string kind)
    {
        Assert.Equal(kind, WorkOrderListQueries.FilterKind(dataKind));
    }

    [Fact] // negative: an unknown data kind is a programming error, not a silent "contains"
    public void WOM40_GivenUnknownDataKind_WhenFilterKindAsked_ThenArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => WorkOrderListQueries.FilterKind("blob"));
    }

    [Fact] // F122: one field at a time - a text value, a number range and a date range parse into the filter
    public void WOM40_GivenCustomFilter_WhenParsed_ThenOneFieldWithItsCondition()
    {
        var f = Guid.CreateVersion7();
        Assert.Null(WorkOrderListQueries.ParseCustom(null, null, null, null, null, null));

        var text = WorkOrderListQueries.ParseCustom(f, " CC-210 ", null, null, null, null)!;
        Assert.Equal(f, text.FieldId);
        Assert.Equal("CC-210", text.Value);

        var num = WorkOrderListQueries.ParseCustom(f, null, "1.5", "10", null, null)!;
        Assert.Equal(1.5m, num.Min);
        Assert.Equal(10m, num.Max);

        var open = WorkOrderListQueries.ParseCustom(f, null, "-3", null, null, null)!; // open-ended, negative allowed
        Assert.Equal(-3m, open.Min);
        Assert.Null(open.Max);

        var date = WorkOrderListQueries.ParseCustom(f, null, null, null, "2026-11-01", "2026-11-30")!;
        Assert.Equal(new DateOnly(2026, 11, 1), date.From);
        Assert.Equal(new DateOnly(2026, 11, 30), date.To);
    }

    [Theory] // negative: a condition without a field, a field without a condition, min above max, a non-number, from after to
    [InlineData(false, "x", null, null, null, null, "customFieldId")]
    [InlineData(false, null, "1", null, null, null, "customFieldId")]
    [InlineData(true, null, null, null, null, null, "customValue")]
    [InlineData(true, "  ", null, null, null, null, "customValue")]
    [InlineData(true, null, "10", "1", null, null, "customMin")]
    [InlineData(true, null, "ten", null, null, null, "customMin")]
    [InlineData(true, null, null, "1e999", null, null, "customMax")]
    [InlineData(true, null, null, null, "2026-12-01", "2026-11-01", "customFrom")]
    public void WOM40_GivenBadCustomFilter_WhenParsed_ThenFieldError(bool withField, string? value, string? min, string? max, string? from, string? to, string field)
    {
        var ex = Assert.Throws<ValidationException>(() => WorkOrderListQueries.ParseCustom(withField ? Guid.CreateVersion7() : null, value, min, max, from, to));
        Assert.True(ex.Errors.ContainsKey(field), $"field error on {field}: {string.Join(", ", ex.Errors.Keys)}");
    }

    // ============================================================================ export filter summary (WOM-38-AC2, F124)

    [Fact] // WOM-38-AC2: the export audit records the filter - sorted key=value pairs, blanks and paging dropped
    public void WOM38_AC2_GivenQuery_WhenSummarised_ThenSortedPairsWithoutPagingOrBlanks()
    {
        var summary = WorkOrderListQueries.Summary(new Dictionary<string, string?>
        {
            ["status"] = "in_progress", ["q"] = "pump", ["page"] = "3", ["pageSize"] = "50", ["siteId"] = "", ["sort"] = "due", ["dir"] = "desc", ["typeId"] = null,
        });
        Assert.Equal("dir=desc; q=pump; sort=due; status=in_progress", summary);
        Assert.Equal(string.Empty, WorkOrderListQueries.Summary(new Dictionary<string, string?>()));
    }
}
