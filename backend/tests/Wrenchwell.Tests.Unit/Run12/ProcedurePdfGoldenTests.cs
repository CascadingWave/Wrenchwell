using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Wrenchwell.Modules.Assets;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1 review fix slice (QA), item 8 (LOW, efficiency): ProcedurePdf.Render is refactored to a running byte count; the output must not change.
/// Golden bytes (SHA-256 and length) captured from the writer at head 6cc8bc98 for three samples: the structured placeholder (Procedures.CreateAsync),
/// a two-page export with wrapping, escaping and non-ASCII replacement, and no lines at all. A structural check (every xref offset points at its
/// "n 0 obj" and startxref at "xref") guards the offsets independently of the golden values. Item 7 (PackNotices.VersionsAsync selecting
/// content->notices in SQL) changes no behaviour and is covered by the existing notice tests (R1NoticeSwitchTests, R1LoaderTests).
/// Expected GREEN at 6cc8bc98 and after the refactor (a regression guard, not a red test).
/// </summary>
public sealed class ProcedurePdfGoldenTests
{
    private static readonly string[] Placeholder = ["LOTO-PRESS-3 LOTO-PRESS-3 press lockout", "Structured procedure: the content is the header record of each revision in Wrenchwell."];

    private static string[] Export()
    {
        var lines = new List<string>
        {
            "LOTO-PRESS-3  LOTO-PRESS-3 press lockout", "Revision 3  approved  Effective 2027-04-12",
            "Revision 4 of this procedure is approved; use the newer revision.",
            "Energy source: energy_type hydraulic, magnitude 2000 psi",
            "Isolation point: IP-1 (east wall), energy_type electrical, location_text Press 3 disconnect, device Electrical disconnect \\ lockable",
            "Isolation point: code IP-2, energy_type hydraulic, location_text Press 3 pump skid – bay 3, device Hydraulic isolation valve",
        };
        for (var i = 1; i <= 50; i++) lines.Add(string.Create(CultureInfo.InvariantCulture, $"shutdown_steps: step {i} written by the licensee's safety person (QA synthetic) {new string('x', i % 7)}"));
        lines.Add(new string('y', 200));
        return [.. lines];
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    public static TheoryData<string, string, int> Golden() => new()
    {
        { "placeholder", "3c0aaccf5de77c5384a7dddebf828696906449ff06fc6ff7ac2547c165304872", 719 },
        { "export", "15e73288b6a18cb7c3455aaa72ec4c5dc7afe09e61d2ff16c7f9858d23b0c5f7", 6233 },
        { "empty", "e15fccad9a43cd28ffa1c3459ff2ea283c50b95a033d0037e5213d0f55bc3714", 584 },
    };

    private static byte[] Render(string sample) => sample switch
    {
        "placeholder" => ProcedurePdf.Render(Placeholder),
        "export" => ProcedurePdf.Render(Export()),
        "empty" => ProcedurePdf.Render([]),
        _ => throw new ArgumentOutOfRangeException(nameof(sample)),
    };

    [Theory] // item 8: the bytes of each sample equal the golden captured at 6cc8bc98 (SHA-256 and length)
    [MemberData(nameof(Golden))]
    public void Item8_GivenSample_WhenRendered_ThenGoldenBytes(string sample, string sha256, int length)
    {
        var bytes = Render(sample);
        var actual = $"{Sha(bytes)}/{bytes.Length.ToString(CultureInfo.InvariantCulture)}";
        Assert.True(actual == $"{sha256}/{length.ToString(CultureInfo.InvariantCulture)}", $"{sample}: the rendered bytes changed (golden {sha256}/{length}, now {actual})");
    }

    [Theory] // item 8: every xref entry points at "k 0 obj" and startxref at "xref" (the offsets the running byte count computes)
    [InlineData("placeholder")]
    [InlineData("export")]
    [InlineData("empty")]
    public void Item8_GivenSample_WhenRendered_ThenXrefOffsetsPointAtObjects(string sample)
    {
        var text = Encoding.ASCII.GetString(Render(sample));
        var xrefAt = text.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1;
        var tail = text[xrefAt..].Split('\n');
        var count = int.Parse(tail[1].Split(' ')[1], CultureInfo.InvariantCulture);
        for (var k = 1; k < count; k++)
        {
            var offset = int.Parse(tail[2 + k][..10], CultureInfo.InvariantCulture);
            Assert.StartsWith(string.Create(CultureInfo.InvariantCulture, $"{k} 0 obj\n"), text[offset..], StringComparison.Ordinal);
        }

        var start = text.LastIndexOf("startxref\n", StringComparison.Ordinal);
        Assert.Equal(xrefAt, int.Parse(text[(start + "startxref\n".Length)..].Split('\n')[0], CultureInfo.InvariantCulture));
        Assert.EndsWith("%%EOF\n", text, StringComparison.Ordinal);
    }

    [Fact] // item 8: the export sample is two pages (51 + wrapped lines over 48 per page) and its text is escaped and ASCII only
    public void Item8_GivenExportSample_WhenRendered_ThenTwoPagesEscapedAscii()
    {
        var text = Encoding.ASCII.GetString(Render("export"));
        Assert.Contains("/Count 2", text, StringComparison.Ordinal);
        Assert.Contains("\\(east wall\\)", text, StringComparison.Ordinal);
        Assert.Contains("lockable", text, StringComparison.Ordinal);
        Assert.Contains("pump skid ? bay 3", text, StringComparison.Ordinal);
    }
}
