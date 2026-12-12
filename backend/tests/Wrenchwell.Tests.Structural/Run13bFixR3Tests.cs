using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R3 review fix item 2 (QA, red first; the orchestrator's review of 6d6522d2..2f1d63e7, FX3), structural part (the integration items 1,
/// 3, 4, 5 and 8 are Tests.Integration/Run13b/HealthcareFixR3Tests).
/// CONTRACT FX3-2: the retire fallback (ClassConfigFallback.BlockAsync) and the return fallback (EquipmentR12.ReturnSpecAsync) read the pack
///   content version IN FORCE for the asset's site through ONE shared helper in ClassConfigFallback whose body uses PackContentPins.SwitchedOn
///   (the pinned or switched-on version), never "the newest content version of the pack" (OrderByDescending(EffectiveFrom) over
///   PackContentVersion), so a newer staged, unadopted version without the guards cannot change the rule; JsonNode.Parse of the content is
///   guarded (a malformed staged text reads as no fallback, never an exception). Asserted on source text because an integration test would
///   need a second content version of the SHARED healthcare pack, which concurrent classes read (disclosed).
/// </summary>
public sealed class Run13bFixR3Tests
{
    private static string Assets => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Assets");

    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return Regex.Replace(File.ReadAllText(path), @"//[^\n]*", string.Empty);
    }

    private static string Body(string text, string signature)
    {
        var start = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the source carries \"{signature}\"");
        var open = text.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
        }

        Assert.Fail($"\"{signature}\": unbalanced braces");
        return string.Empty;
    }

    private static readonly Regex NewestVersion = new(@"Set<PackContentVersion>\(\)[\s\S]{0,300}?OrderByDescending\(\s*v\s*=>\s*v\.EffectiveFrom", RegexOptions.CultureInvariant);

    [Fact] // FX3-2: ClassConfigFallback reads the content through PackContentPins.SwitchedOn and never orders PackContentVersion by EffectiveFrom itself
    public void Fix2_GivenClassConfigFallback_ThenInForceVersion()
    {
        var text = Read(Path.Combine(Assets, "ClassConfigFallback.cs"));
        // QA alignment (FX4-1, disclosed): the FX4-1 fix replaced SwitchedOn (which lists every version for a site with no pin) with the shared
        // in-force resolver PackContentPins.InForceContentAsync (site pin, then organization pin, then newest); either call satisfies the rule
        Assert.True(text.Contains("PackContentPins.InForceContentAsync", StringComparison.Ordinal) || text.Contains("PackContentPins.SwitchedOn", StringComparison.Ordinal),
            "ClassConfigFallback reads the content in force through PackContentPins (InForceContentAsync or SwitchedOn)");
        Assert.DoesNotMatch(NewestVersion, text);
    }

    [Fact] // FX3-2: EquipmentR12.ReturnSpecAsync has no content read of its own: it calls the shared ClassConfigFallback helper
    public void Fix2_GivenReturnSpec_ThenSharedHelper()
    {
        var body = Body(Read(Path.Combine(Assets, "EquipmentR12.cs")), "private async Task<JsonObject?> ReturnSpecAsync(");
        Assert.DoesNotContain("Set<PackContentVersion>()", body, StringComparison.Ordinal);
        Assert.Contains("ClassConfigFallback.", body, StringComparison.Ordinal);
    }

    [Fact] // FX3-2 (Parse guarded): the shared helper parses the content inside a try (or with a JsonException catch), so a malformed staged text is no fallback
    public void Fix2_GivenSharedHelper_ThenParseGuarded()
    {
        var text = Read(Path.Combine(Assets, "ClassConfigFallback.cs"));
        Assert.Matches(new Regex(@"catch\s*\(\s*(System\.Text\.Json\.)?JsonException", RegexOptions.CultureInvariant), text);
    }

    [Fact] // FX3-2 negative control: the pattern catches the R3 shape (newest version by EffectiveFrom)
    public void Fix2_GivenR3Shape_ThenPatternBites() =>
        Assert.Matches(NewestVersion, "db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == f.PackId && v.Content != null)\n .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt)");
}
