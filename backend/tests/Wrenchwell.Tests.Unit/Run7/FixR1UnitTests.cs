using System.Globalization;
using System.Text;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 review fix round 1 (QA qa9, red first), unit layer.
/// Item 14 (CO-R7-12): CsvText checks the Unicode category per UTF-16 char, so a format character OUTSIDE the BMP (the tag characters U+E0001
/// and U+E0020 to U+E007F, category Cf, two UTF-16 chars each) is not skipped and hides a trigger. The fix iterates by Rune; the rule is
/// otherwise unchanged (Neutralise adds one apostrophe, Restore removes exactly one, D88). Non-BMP characters are written as escapes.
/// Item 21 (CO-R7-17 L-A2): KpiComputeRegistry.PmCountsOf drops a version whose counted and excluded are both zero, so it vanishes from the
/// displayed text; the fix keeps it (stored zero counts are rendered).
/// </summary>
public sealed class FixR1UnitTests
{
    // ================================================================================================ item 14

    public static TheoryData<string> HiddenBehindTagCharacters() => new()
    {
        "\U000E0001=cmd",                 // LANGUAGE TAG then =
        "\U000E0041\U000E0042=1+1",       // two TAG LATIN CAPITAL letters then =
        "\U000E0020+SUM(A1)",             // TAG SPACE then +
        "\U000E007F@x",                   // CANCEL TAG then @
        " \U000E0001-2",                  // inside the whitespace run
        "'\U000E0001=cmd",                // right after a leading apostrophe (gets one more)
        "\U000E0001\t1",                  // before a tab (the tab/CR/LF test after the skipped format characters)
    };

    [Theory] // fix item 14 (CO-R7-12): a trigger hidden behind a non-BMP format character is neutralised (one apostrophe) and Restore gives the value back (RED today: returned unchanged)
    [MemberData(nameof(HiddenBehindTagCharacters))]
    public void FIX1_14_GivenTriggerBehindNonBmpFormatCharacter_WhenNeutralised_ThenOneApostropheAndRestoreRoundTrips(string value)
    {
        var at = 0;
        while (at < value.Length && value[at] is '\'' or ' ') at++;
        var hidden = Rune.GetRuneAt(value, at);
        Assert.True(hidden.Value > 0xFFFF && Rune.GetUnicodeCategory(hidden) == UnicodeCategory.Format, "fixture: a non-BMP format character stands before the trigger");

        var neutralised = CsvText.Neutralise(value);

        Assert.Equal("'" + value, neutralised);
        Assert.Equal(value, CsvText.Restore(neutralised));
    }

    public static TheoryData<string> NonBmpNonFormat() => new()
    {
        "\U0001F600=x",                   // an emoji (category So) before = is not skipped: the value does not start with a trigger
        "\U0001D400+1",                   // MATHEMATICAL BOLD CAPITAL A (Lu)
        "\U000E0100=1",                   // VARIATION SELECTOR-17 (Mn, not Cf)
    };

    [Theory] // fix item 14 sibling: a non-BMP character that is not a format character before = + - @ is NOT skipped (unchanged, as today), and Restore leaves it unchanged
    [MemberData(nameof(NonBmpNonFormat))]
    public void FIX1_14_GivenNonBmpNonFormatCharacterBeforeTrigger_WhenNeutralised_ThenUnchanged(string value)
    {
        Assert.NotEqual(UnicodeCategory.Format, Rune.GetUnicodeCategory(Rune.GetRuneAt(value, 0)));

        Assert.Equal(value, CsvText.Neutralise(value));
        Assert.Equal(value, CsvText.Restore(value));
    }

    [Fact] // fix item 14 sibling: the BMP format characters (CO-R7-12 R2a) are still skipped, and a lone tag character with no trigger stays unchanged
    public void FIX1_14_GivenBmpFormatOrTagWithoutTrigger_WhenNeutralised_ThenAsBefore()
    {
        Assert.Equal("'​=1", CsvText.Neutralise("​=1"));
        Assert.Equal("\U000E0001abc", CsvText.Neutralise("\U000E0001abc"));
        Assert.Equal("\U000E0001", CsvText.Neutralise("\U000E0001"));
        Assert.Equal("a\U000E0001=1", CsvText.Neutralise("a\U000E0001=1"));
    }

    // ================================================================================================ item 21

    [Fact] // fix item 21 (CO-R7-17 L-A2): a stored breakdown with a version of zero counted and zero excluded keeps that version (RED today: dropped) and the rendered text names it
    public void FIX1_21_GivenVersionWithZeroCounts_WhenCountsReadAndTextBuilt_ThenVersionKeptAndNamed()
    {
        var breakdown = KpiResult.PmBreakdown([1, 2], new Dictionary<int, int> { [1] = 3 }, null);

        var counts = KpiComputeRegistry.PmCountsOf(breakdown);

        Assert.True(counts is not null, "the breakdown carries the counts key: " + breakdown.ToJsonString());
        var (counted, excluded) = counts!.Value;
        Assert.True(counted.ContainsKey(2) || excluded.ContainsKey(2),
            $"version 2 (zero counted, zero excluded) is kept in the counts; counted [{string.Join(",", counted.Keys)}], excluded [{string.Join(",", excluded.Keys)}]");
        Assert.Equal(3, counted.GetValueOrDefault(1));
        Assert.Equal(0, counted.GetValueOrDefault(2));
        Assert.Equal(0, excluded.GetValueOrDefault(2));

        var text = KpiComputeRegistry.PmAppliedText(counted, excluded, KpiComputeRegistry.PmVersionsOf(breakdown));

        Assert.NotNull(text);
        Assert.Contains("v1 3 cycles", text, StringComparison.Ordinal);
        Assert.Matches(@"\bv2\b", text);
    }

    [Fact] // fix item 21 sibling: a breakdown with non-zero counts for every version renders as before (v1 3 cycles; v2 2 cycles, 1 excluded)
    public void FIX1_21_GivenNonZeroCounts_WhenTextBuilt_ThenUnchanged()
    {
        var breakdown = KpiResult.PmBreakdown([1, 2], new Dictionary<int, int> { [1] = 3, [2] = 2 }, new Dictionary<int, int> { [2] = 1 });
        var (counted, excluded) = KpiComputeRegistry.PmCountsOf(breakdown)!.Value;

        var text = KpiComputeRegistry.PmAppliedText(counted, excluded, KpiComputeRegistry.PmVersionsOf(breakdown));

        Assert.NotNull(text);
        Assert.EndsWith("v1 3 cycles; v2 2 cycles, 1 excluded.", text, StringComparison.Ordinal);
    }
}
