using System.Reflection;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2b structural tests, CO-R7-16 and CO-R7-17 part (helpers prefixed Co16 / Co17). Red first.
/// Seams assumed (QA):
/// S1. A10 overlay: a member of Wrenchwell.Modules.Scheduling whose name contains "Overlay" (method, dictionary or switch) names every
///     attribute key that PmScheduleSupport.Flat (the AllChanges source) can emit, so a new attribute cannot drop out of the delta.
/// S2. Four new audit names in SchedulingEvents (constants and All) and in docs/audit/event-catalog.md.
/// S3. GET /scheduling/lookups is mapped with .Requires(Areas.Scheduling, Actions.View).
/// S4. LinkTokenDeprecation no longer writes the literal "true" and builds the value from one DateTimeOffset member.
/// </summary>
public sealed partial class Run7RoundR2bTests
{
    private static readonly string Co16Src = Path.Combine(RepoPaths.Backend, "src");
    private static readonly string Co16Repo = Directory.GetParent(RepoPaths.Backend)!.FullName;

    private static readonly string[] Co16NewNames =
    [
        "scheduling.pminstance.retire_converted", "scheduling.pminstance.skip_requested", "scheduling.pminstance.skip_rejected", "scheduling.schedulefreeze.elapsed",
    ];

    private static string Co16Read(params string[] parts) => File.ReadAllText(Path.Combine([Co16Src, .. parts]));

    /// <summary>The body of the first member declaration matching <paramref name="header"/> (brace-matched), or null.</summary>
    private static string? Co16Body(string text, Regex header)
    {
        var m = header.Match(text);
        if (!m.Success) return null;
        var open = text.IndexOfAny(['{', '['], m.Index + m.Length - 1);
        if (open < 0) return null;
        var (o, c) = text[open] == '{' ? ('{', '}') : ('[', ']');
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == o) depth++;
            else if (text[i] == c && --depth == 0) return text[open..(i + 1)];
        }

        return null;
    }

    [Fact] // CO-R7-16-AC2 (A10, structural): every attribute name AllChanges can emit (the keys of PmScheduleSupport.Flat) has an overlay mapping in a Scheduling member named *Overlay* (RED today: no overlay exists)
    public void CO_R7_16_AC2_GivenAllChangesKeys_WhenOverlayRead_ThenEveryKeyMapped()
    {
        var support = Co16Read("Wrenchwell.Modules.Scheduling", "PmScheduleSupport.cs");
        var flat = Co16Body(support, new Regex(@"Dictionary<string,\s*string\?>\s+Flat\s*\(PmScheduleInput\s+\w+\)\s*=>\s*new\(StringComparer\.Ordinal\)\s*\{"));
        Assert.True(flat is not null, "PmScheduleSupport.Flat found");
        var keys = Regex.Matches(flat!, @"\[""([A-Za-z]+)""\]\s*=").Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
        Assert.True(keys.Length >= 30, "Flat keys read: " + string.Join(", ", keys));

        var files = Directory.EnumerateFiles(Path.Combine(Co16Src, "Wrenchwell.Modules.Scheduling"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var overlays = new List<string>();
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"(?m)^\s*(private|internal|public)[^\n;=]*\b\w*Overlay\w*\b[^\n;]*(\(|=)"))
            {
                if (Co16Body(text[m.Index..], new Regex(@"\b\w*Overlay\w*\b")) is { } body) overlays.Add(body);
            }
        }

        Assert.True(overlays.Count > 0, "a Scheduling member named *Overlay* (the A10 delta of ChangedAttributes over the current input)");
        var all = string.Join("\n", overlays);
        var missing = keys.Where(k => !all.Contains($"\"{k}\"", StringComparison.Ordinal)).ToArray();
        Assert.True(missing.Length == 0, "AllChanges keys without an overlay mapping: " + string.Join(", ", missing));
    }

    [Fact] // CO-R7-16-AC5 + AC4 (registry): SchedulingEvents holds the four new names as constants and in All, each three-segment, and docs/audit/event-catalog.md lists each (RED today)
    public void CO_R7_16_AC5_GivenSchedulingEvents_WhenRead_ThenFourNewNamesRegisteredAndCatalogued()
    {
        var values = typeof(SchedulingEvents).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
        var catalog = File.ReadAllText(Path.Combine(Co16Repo, "docs", "audit", "event-catalog.md"));
        foreach (var name in Co16NewNames)
        {
            Assert.True(values.Contains(name), $"SchedulingEvents has {name}");
            Assert.Contains(name, SchedulingEvents.All);
            Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", name);
            Assert.Contains(name, catalog, StringComparison.Ordinal);
        }

        Assert.Contains("scheduling.pminstance.skipped", SchedulingEvents.All); // the applied skip keeps its name
        Assert.Contains("scheduling.pminstance.rebased", SchedulingEvents.All);
    }

    [Fact] // CO-R7-16-AC10 (D3, endpoint .Requires): GET /scheduling/lookups is mapped and requires scheduling.view (RED today: no route)
    public void CO_R7_16_AC10_GivenEndpoints_WhenScanned_ThenLookupsRequiresSchedulingView()
    {
        var hits = Directory.EnumerateFiles(Path.Combine(Co16Src, "Wrenchwell.Api", "Endpoints"), "*.cs")
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, i, l)))
            .Where(x => x.l.Contains("\"/scheduling/lookups\"", StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count == 1, "one mapping of /scheduling/lookups: " + hits.Count);
        var (file, line, _) = hits[0];
        var window = string.Join(" ", File.ReadAllLines(file).Skip(line).Take(4));
        Assert.Matches(@"MapGet\(""/scheduling/lookups""", window);
        Assert.Matches(@"\.Requires\(Areas\.Scheduling,\s*Actions\.View\)", window);
    }

    [Fact] // CO-R7-17-AC8 (structural): LinkTokenDeprecation writes the RFC 9745 form from one named DateTimeOffset constant, never the literal "true" (RED today)
    public void CO_R7_17_AC8_GivenLinkTokenDeprecation_WhenRead_ThenNamedInstantNotLiteralTrue()
    {
        var text = Co16Read("Wrenchwell.Api", "Endpoints", "LinkTokenBodies.cs");
        Assert.DoesNotMatch(@"Headers\[""Deprecation""\]\s*=\s*""true""", text);
        Assert.Matches(@"DateTimeOffset\s+\w+", text);
        Assert.Matches(@"""@""|\$""@\{|'@'", text);
    }
}
