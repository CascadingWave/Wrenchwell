using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 FX13-1 (F1121): the Run 9 / Run 12 scenario tests that run on the mutable fake clock must not name a fixed calendar year. Their set-up rows
/// are effective from the real database clock, so a fixed-year instant turns red once real time passes it (PEN38 red from 2026-12-01 08:00 Chicago).
/// The scenario year comes from R5.Y (R5Support.cs: the Chicago year of the run plus one). The tests use the real database clock, so a faked-clock
/// proof is not possible; this scan is the regression guard (pattern Run9RoundR5Tests PEN38_Control).
/// </summary>
public sealed class Run13FixedYearScanTests
{
    private static string Integration => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration");

    /// <summary>The six files of F1121 (FX13-1 Grounding; F1228: exactly the files that used Chi(2026, 11|12, ...)).</summary>
    public static readonly string[] Guarded =
    [
        "Run9/R5AssetStatusTests.cs", "Run9/R5DocumentTests.cs", "Run9/R5FixTests.cs", "Run9/R5PermitTests.cs",
        "Run12/R2eFixTests.cs", "Run12/R4CraneTests.cs",
    ];

    private static readonly Regex FixedYear = new(
        @"\bChi\(\s*20\d\d|""20\d\d-\d\d-\d\d""|\(\s*20\d\d\s*,\s*\d{1,2}\s*,", RegexOptions.Compiled); // any year-first call: Chi, D, new DateOnly / DateTimeOffset

    /// <summary>Every fixed-year literal outside line comments, as file:line. R5Support.cs (the helper itself) is never reported.</summary>
    public static List<string> Findings(IEnumerable<(string File, string Text)> files)
    {
        var found = new List<string>();
        foreach (var (file, text) in files)
        {
            if (Path.GetFileName(file).Equals("R5Support.cs", StringComparison.OrdinalIgnoreCase)) continue;
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
                if (FixedYear.IsMatch(CodePart(lines[i]))) found.Add($"{file}:{i + 1}");
        }

        return found;
    }

    /// <summary>The line without a trailing // comment (a "//" inside a string literal is kept).</summary>
    private static string CodePart(string line)
    {
        var inString = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) inString = !inString;
            else if (!inString && line[i] == '/' && line[i + 1] == '/') return line[..i];
        }

        return line;
    }

    [Fact] // FX13-1-AC4: the six guarded files name no fixed calendar year
    public void FX13_1_AC4_GivenGuardedFiles_WhenScanned_ThenNoFixedYear()
    {
        var files = Guarded.Select(f => (f, File.ReadAllText(Path.Combine(Integration, f.Replace('/', Path.DirectorySeparatorChar))))).ToList();
        Assert.Equal(6, files.Count);
        var bad = Findings(files);
        Assert.True(bad.Count == 0, "fixed calendar years in fake-clock scenario tests (use R5.ChiY / R5.DY / R5.DateY): " + string.Join(", ", bad));
    }

    [Fact] // FX13-1-AC3: a planted literal is named file:line; ChiY, a comment and the helper file are not (negative control)
    public void FX13_1_AC3_GivenPlantedLiteral_WhenScanned_ThenNamed()
    {
        var sample = string.Join('\n', Enumerable.Range(1, 11).Select(i => $"// line {i}")) + "\n        var x = await CtxAsync(fx, \"k\", Chi(2031, 1, 1, 8));\n        Now = ChiY(12, 1, 8);\n        // was Chi(2026, 12, 1, 8)";
        Assert.Equal(["Sample.cs:12"], Findings([("Sample.cs", sample)]));
        Assert.Equal(["B.cs:1"], Findings([("B.cs", "Assert.Equal(\"2027-03-01\", v);")]));
        Assert.Equal(["D.cs:1"], Findings([("D.cs", "await TierInspectionAsync(fx, e, crane, \"frequent\", D(2027, 3, 10));")]));
        Assert.Empty(Findings([("C.cs", "Now = ChiY(12, 1, 8); Assert.Equal(DY(3, 1, yearOffset: 1), v); var u = \"http://x//y\";")]));
        Assert.Empty(Findings([("Run9/R5Support.cs", "public static DateTimeOffset Chi(int y) => Chi(2026, 1, 1, 1);")]));
    }
}
