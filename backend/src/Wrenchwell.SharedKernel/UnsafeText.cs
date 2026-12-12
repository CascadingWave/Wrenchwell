using System.Globalization;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// UX1 (CSE-UX1-09): text a person names something with (a saved filter, their own name) must not carry control
/// characters (C0, DEL, C1) or invisible formatting characters (category Cf: zero-width and bidirectional overrides such
/// as U+202E), which can make a name display as something else.
/// </summary>
public static class UnsafeText
{
    public static bool HasInvisible(string text) =>
        text.Any(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format);
}
