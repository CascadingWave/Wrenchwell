using System.Text;
using Microsoft.Extensions.Options;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Files;

namespace Wrenchwell.Tests.Unit;

/// <summary>Round R5c rules at the cheapest layer: upload checks and the file key (AST-19, A17), warranty status (AST-21), cost of ownership (AST-23) and class field values (AST-09 S2).</summary>
public sealed class AssetRecordRulesTests
{
    // ---------------------------------------------------------------- uploads (AST-19 S3)

    [Theory]
    [InlineData("application/pdf", "%PDF-1.7 body", null)]
    [InlineData("application/pdf", "MZ\u0090\u0000", "Executable files are not accepted.")]
    [InlineData("application/pdf", "\u007fELF....", "Executable files are not accepted.")]
    [InlineData("text/plain", "#!/bin/sh\nrm -rf /", "Executable files are not accepted.")]
    [InlineData("application/pdf", "<html>", "The file is not a PDF document.")]
    [InlineData("text/plain", "Torque 45 Nm < limit", null)]
    [InlineData("text/plain", "  <!DOCTYPE html><html></html>", "Web pages and markup files are not accepted.")]
    [InlineData("text/csv", "<svg onload=alert(1)>", "Web pages and markup files are not accepted.")]
    [InlineData("image/jpeg", "%PDF-", "The file is not a JPEG image.")]
    [InlineData("image/svg+xml", "<svg/>", "This file type is not accepted.")]
    public void AST19_S3_GivenUploadBytes_WhenChecked_ThenOnlyWhatTheTypeSaysIsAccepted(string type, string content, string? expected)
    {
        Assert.Equal(expected, FileService.ContentProblem(type, Encoding.Latin1.GetBytes(content)));
    }

    [Fact] // a text file with a NUL byte, or invalid UTF-8, is not text
    public void AST19_S3_GivenBinaryUnderTextType_WhenChecked_ThenRefused()
    {
        Assert.Equal("The file is not a text file.", FileService.ContentProblem("text/plain", [0x41, 0x00, 0x42]));
        Assert.Equal("The file is not UTF-8 text.", FileService.ContentProblem("text/csv", [0xC3, 0x28]));
        Assert.Null(FileService.ContentProblem("image/png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0x00]));
    }

    [Theory] // file names are sanitised: no path, no control or reserved characters, extension kept
    [InlineData("manual.pdf", "manual.pdf")]
    [InlineData("C:\\Users\\x\\..\\secret.pdf", "secret.pdf")]
    [InlineData("../../etc/passwd.txt", "passwd.txt")]
    [InlineData("a<b>c:d\"e|f?g*.pdf", "abcdefg.pdf")]
    [InlineData("  spaced   name .pdf ", "spaced name .pdf")]
    [InlineData("tab\there\u0001.pdf", "tab here.pdf")]
    [InlineData("...", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AST19_GivenClientFileName_WhenSanitised_ThenSafe(string? raw, string? expected)
    {
        Assert.Equal(expected, FileService.SanitizeName(raw));
    }

    [Fact] // a very long name is cut to 255 characters with its extension kept
    public void AST19_GivenLongFileName_WhenSanitised_ThenCutTo255KeepingExtension()
    {
        var name = FileService.SanitizeName(new string('a', 400) + ".pdf")!;
        Assert.Equal(255, name.Length);
        Assert.EndsWith(".pdf", name, StringComparison.Ordinal);
    }

    [Theory] // A17: a key starts with an organization id and cannot leave the file volume
    [InlineData("0190a1b2-0000-7000-8000-000000000001/2026/10/0190a1b2-0000-7000-8000-000000000002", true)]
    [InlineData("0190a1b2-0000-7000-8000-000000000001/../other/file", false)]
    [InlineData("not-an-org/2026/file", false)]
    [InlineData("0190a1b2-0000-7000-8000-000000000001", false)]
    [InlineData("0190a1b2-0000-7000-8000-000000000001//x", false)]
    [InlineData("0190a1b2-0000-7000-8000-000000000001/a\\..\\..\\b", false)]
    public void A17_GivenFileKey_WhenResolved_ThenOnlyOrganizationKeysInsideTheVolume(string key, bool ok)
    {
        var store = new LocalFileStore(Options.Create(new FileStoreOptions { Root = Path.Combine(Path.GetTempPath(), "ww-unit-store") }));
        if (ok) Assert.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ww-unit-store")), store.PathOf(key));
        else Assert.Throws<ArgumentException>(() => store.PathOf(key));
    }

    // ---------------------------------------------------------------- warranty status (AST-21 S2, S4)

    [Theory]
    [InlineData("2026-05-01", "active")]
    [InlineData("2026-01-15", "not_started")]
    [InlineData("2026-12-01", "expiring")] // the alert day itself: end 2026-12-31 minus 30 days
    [InlineData("2026-11-30", "active")]
    [InlineData("2026-12-31", "expiring")]
    [InlineData("2027-01-01", "expired")]
    public void AST21_GivenDates_WhenStatusComputed_ThenFromTheDates(string today, string expected)
    {
        Assert.Equal(expected, WarrantyService.StatusOf(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture), new DateOnly(2026, 2, 1), new DateOnly(2026, 12, 31), 30));
    }

    [Fact] // the dedupe key changes with the end date or the lead time (a new threshold), not with the day the job runs
    public void AST21_S2_GivenWarranty_WhenDedupeKeyBuilt_ThenPerWarrantyEndAndLeadTime()
    {
        var id = Guid.Parse("0190a1b2-0000-7000-8000-0000000000aa");
        var key = WarrantyAlerts.DedupeKey(id, new DateOnly(2026, 12, 31), 30);
        Assert.Equal($"warranty:{id:N}:20261231:30", key);
        Assert.NotEqual(key, WarrantyAlerts.DedupeKey(id, new DateOnly(2027, 1, 31), 30));
        Assert.NotEqual(key, WarrantyAlerts.DedupeKey(id, new DateOnly(2026, 12, 31), 60));
    }

    // ---------------------------------------------------------------- cost of ownership (AST-23)

    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    [Fact] // S1/S3: hours times the rate in force at the start, rounded to the cent per interval; open and unpriced intervals listed but not counted
    public void AST23_GivenIntervals_WhenDowntimeCostComputed_ThenExactlyAsDefined()
    {
        var (rows, total) = CostOfOwnershipCalculator.Downtime(
        [
            (new DowntimeInterval(T0, T0.AddHours(2.25), 2.25m, null), 33.33m, "asset"),
            (new DowntimeInterval(T0.AddDays(1), T0.AddDays(1).AddHours(1), 1m, null), null, null),
            (new DowntimeInterval(T0.AddDays(2), null, null, null), 50m, "class"),
        ]);
        Assert.Equal(74.99m, rows[0].Cost); // 2.25 x 33.33 = 74.9925 -> 74.99
        Assert.Null(rows[1].Cost);
        Assert.Equal("No downtime cost rate was in force on the day it started.", rows[1].NotCountedReason);
        Assert.Null(rows[2].Cost);
        Assert.StartsWith("Still out of service", rows[2].NotCountedReason, StringComparison.Ordinal);
        Assert.Equal(74.99m, total);
    }

    [Fact] // S2: work-order lines are never zero and never in the total; the total is the sum of the included lines with an amount
    public void AST23_S2_S3_GivenAssetValues_WhenLinesBuilt_ThenWorkOrderLinesMarkedAndTotalFromIncludedLines()
    {
        var (lines, total) = CostOfOwnershipCalculator.Lines(4200m, 5100m, 420m);
        Assert.Equal(4620m, total);
        Assert.All(lines.Where(l => l.Code.StartsWith("work_order_", StringComparison.Ordinal)), l =>
        {
            Assert.Null(l.Amount);
            Assert.Equal(CostLineStates.ProvidedWithWorkOrders, l.State);
            Assert.False(l.InTotal);
        });
        Assert.False(lines.Single(l => l.Code == "replacement_value").InTotal);

        var (noPurchase, partial) = CostOfOwnershipCalculator.Lines(null, null, 0m);
        Assert.Equal(0m, partial);
        Assert.Equal(CostLineStates.NotRecorded, noPurchase.Single(l => l.Code == "purchase_cost").State);
    }

    [Fact] // Tier 1 guard: the displayed definitions state the rules the code applies (rate on the start day, cent rounding, open and unpriced intervals excluded, included lines only)
    public void AST23_GivenDefinitions_WhenRead_ThenTheyStateTheComputedRules()
    {
        Assert.Contains("in force on the day the interval started", CostOfOwnershipCalculator.DowntimeDefinition, StringComparison.Ordinal);
        Assert.Contains("rounded to the cent", CostOfOwnershipCalculator.DowntimeDefinition, StringComparison.Ordinal);
        Assert.Contains("still open", CostOfOwnershipCalculator.DowntimeDefinition, StringComparison.Ordinal);
        Assert.Contains("no rate in force", CostOfOwnershipCalculator.DowntimeDefinition, StringComparison.Ordinal);
        Assert.Contains("the sum of the lines marked as included", CostOfOwnershipCalculator.TotalDefinition, StringComparison.Ordinal);
        Assert.Contains("not in the total", CostOfOwnershipCalculator.ReplacementDefinition, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- class field values (AST-09 S2)

    [Theory]
    [InlineData("number", "12.5", "12.5", null)]
    [InlineData("number", "12,5", null, "Size: enter a number, for example 12.5.")]
    [InlineData("number", "0.0000001", null, "Size: enter a number, for example 12.5.")]
    [InlineData("date", "2026-02-30", null, "Size: enter a date as YYYY-MM-DD.")]
    [InlineData("date", "2026-02-28", "2026-02-28", null)]
    [InlineData("boolean", "yes", "true", null)]
    [InlineData("boolean", "maybe", null, "Size: choose yes or no.")]
    [InlineData("choice", "packing", "packing", null)]
    [InlineData("choice", "Packing", null, "Size: choose one of the listed values.")]
    [InlineData("text", "  free text  ", "free text", null)]
    public void AST09_S2_GivenRawValue_WhenParsedByKind_ThenTypedOrFieldError(string kind, string raw, string? display, string? error)
    {
        var (value, problem) = ClassFieldValues.Parse("Size", kind, ["mechanical", "packing"], raw);
        Assert.Equal(error, problem);
        Assert.Equal(display, value?.Display);
    }

    [Fact] // class defaults are JSON; the form shows them as text
    public void AST09_S2_GivenDefaultJson_WhenShown_ThenPlainText()
    {
        Assert.Equal("mechanical", ClassFieldValues.FromJson("\"mechanical\""));
        Assert.Equal("250", ClassFieldValues.FromJson("250"));
        Assert.Equal("true", ClassFieldValues.FromJson("true"));
        Assert.Null(ClassFieldValues.FromJson(null));
        Assert.Null(ClassFieldValues.FromJson("null"));
        Assert.Equal("275.5", new ParsedFieldValue(null, 275.500000m, null, null).Display);
    }
}
