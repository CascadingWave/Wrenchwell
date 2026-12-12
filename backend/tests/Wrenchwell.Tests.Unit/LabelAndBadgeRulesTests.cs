using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Labels;
using Wrenchwell.Modules.Labels.Contracts;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Pure rules of round R5b: code generation (AST-24 test note "backend: code generation"), label geometry and output
/// encoding, the scan payload parser, the badge code and the PIN policy (PLT-53 "backend: PIN and token tests").
/// </summary>
public sealed class LabelAndBadgeRulesTests
{
    // ---------- Code 128 ----------

    [Fact] // the symbol table: 107 patterns; 0-105 are 3 bars and 3 spaces over 11 modules, the stop is 13 modules; bars always sum to an even width
    public void AST24_Code128_GivenPatternTable_ThenEveryPatternIsWellFormed()
    {
        Assert.Equal(107, Code128.Patterns.Length);
        Assert.Equal(107, Code128.Patterns.Distinct().Count());
        for (var v = 0; v < 106; v++)
        {
            var w = Code128.Patterns[v].Select(c => c - '0').ToArray();
            Assert.Equal(6, w.Length);
            Assert.Equal(11, w.Sum());
            Assert.Equal(0, (w[0] + w[2] + w[4]) % 2);
        }

        Assert.Equal(13, Code128.Patterns[Code128.Stop].Select(c => c - '0').Sum());
    }

    [Fact] // start B, data as (char - 32), modulo-103 weighted check, stop
    public void AST24_Code128_GivenText_ThenStartDataCheckStop()
    {
        var v = Code128.Values("A1");
        // A = 33, 1 = 17; check = (104 + 33*1 + 17*2) % 103 = 171 % 103 = 68
        Assert.Equal([Code128.StartB, 33, 17, 68, Code128.Stop], v);
        Assert.Equal(11 * 4 + 13, Code128.Encode("A1").Sum());
    }

    [Theory] // negative: only printable ASCII is encodable; empty text is refused
    [InlineData("")]
    [InlineData("café")]
    [InlineData("line\nbreak")]
    public void AST24_Code128_GivenUnencodableText_ThenRefused(string text) => Assert.Throws<ArgumentException>(() => Code128.Values(text));

    [Fact]
    public void AST24_Code128Svg_GivenCode_ThenSvgWithBarsOnly()
    {
        var svg = new CodeRenderer().Code128Svg("A00042");
        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- QR ----------

    [Theory] // a QR symbol is 21 + 4k modules square with the finder pattern in three corners; the quiet zone is the format's
    [InlineData("A00042", "Q")]
    [InlineData("https://cmms.example.test/a/A00042", "M")]
    public void AST24_Qr_GivenPayload_ThenSymbolSizeAndFinders(string payload, string ecc)
    {
        var m = CodeRenderer.QrModules(payload, ecc);
        var n = m.GetLength(0);
        Assert.True(n >= 21 && (n - 21) % 4 == 0, $"size {n}");
        foreach (var (ox, oy) in new[] { (0, 0), (n - 7, 0), (0, n - 7) })
        {
            for (var i = 0; i < 7; i++)
            {
                Assert.True(m[oy, ox + i] && m[oy + 6, ox + i] && m[oy + i, ox] && m[oy + i, ox + 6], "finder border");
            }

            Assert.True(m[oy + 3, ox + 3], "finder centre");
        }

        var svg = new CodeRenderer().QrSvg(payload, ecc, 2);
        Assert.Contains($"viewBox=\"0 0 {n + 4} {n + 4}\"", svg, StringComparison.Ordinal);
    }

    [Fact] // higher error correction never makes a smaller symbol
    public void AST24_Qr_GivenHigherErrorCorrection_ThenSymbolNotSmaller() =>
        Assert.True(CodeRenderer.QrModules("https://cmms.example.test/a/A00042", "Q").GetLength(0) >= CodeRenderer.QrModules("https://cmms.example.test/a/A00042", "L").GetLength(0));

    // ---------- geometry and documents ----------

    private static LabelFormatView Sheet() => LabelService.View(new Wrenchwell.Data.Entities.LabelFormat
    {
        Name = "Sheet A4 2 x 7", Kind = LabelKinds.Sheet, PageWidthMm = 210m, PageHeightMm = 297m, GridColumns = 2, GridRows = 7, MarginTopMm = 15.15m, MarginLeftMm = 4.65m,
        GapXMm = 2.5m, GapYMm = 0m, CodeKind = LabelKinds.Qr, QrErrorCorrection = "Q", QuietZoneModules = 4, FieldsPrinted = ["code", "tag", "name", "location", "licensee_name"], Active = true,
    });

    private static LabelFormatView Printer(string code) => LabelService.View(new Wrenchwell.Data.Entities.LabelFormat
    {
        Name = "Label printer 50 x 25", Kind = LabelKinds.LabelPrinter, PageWidthMm = 50m, PageHeightMm = 25m, CodeKind = code, QrErrorCorrection = "M",
        QuietZoneModules = 4, FieldsPrinted = ["code", "tag", "name"], Active = true,
    });

    [Fact] // AST-24 S1/S2: an A4 2 x 7 stock gives 99.1 x 38.1 mm labels at the stock's positions; a label printer gives one label of its exact size
    public void AST24_S2_GivenFormats_ThenLabelSizeAndPositionMatchTheStock()
    {
        var s = Sheet();
        Assert.Equal(99.1m, s.LabelWidthMm);
        Assert.Equal(38.1m, s.LabelHeightMm);
        Assert.Equal((4.65m, 15.15m), LabelDocuments.Position(s, 0));
        Assert.Equal((4.65m + 99.1m + 2.5m, 15.15m), LabelDocuments.Position(s, 1));
        Assert.Equal((4.65m, 15.15m + 6 * 38.1m), LabelDocuments.Position(s, 12));
        var p = Printer(LabelKinds.Qr);
        Assert.Equal((50m, 25m), (p.LabelWidthMm, p.LabelHeightMm));
        var html = LabelDocuments.Html(p, new PrintBranding("Acme", null), [Label()], 2);
        Assert.Contains("@page{size:50mm 25mm;margin:0}", html, StringComparison.Ordinal);
        Assert.Equal(2, html.Split("class=\"page\"").Length - 1);
    }

    private static RenderedLabel Label(string name = "Pump <b>1</b>", string tag = "P-101") =>
        new(Guid.NewGuid(), "A00042", tag, name, "Main / Pump room", "A00042", new CodeRenderer().QrSvg("A00042"), false);

    [Fact] // PLT-38 AC1/AC2 and output encoding: name always, logo only when given; every text value HTML-encoded; no script
    public void PLT38_GivenBranding_ThenNameAlwaysLogoWhenPresentAndTextEncoded()
    {
        var withLogo = LabelDocuments.Html(Sheet(), new PrintBranding("Acme & Co", "data:image/png;base64,AAAA"), [Label()], 1);
        Assert.Contains("Acme &amp; Co", withLogo, StringComparison.Ordinal);
        Assert.Contains("src=\"data:image/png;base64,AAAA\"", withLogo, StringComparison.Ordinal);
        Assert.Contains("Pump &lt;b&gt;1&lt;/b&gt;", withLogo, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", withLogo, StringComparison.OrdinalIgnoreCase);
        var noLogo = LabelDocuments.Html(Sheet(), new PrintBranding("Acme & Co", null), [Label()], 1);
        Assert.Contains("Acme &amp; Co", noLogo, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", noLogo, StringComparison.Ordinal);
    }

    [Fact] // AST-24 S2 label-printer output as ZPL: one label per asset, ^PQ copies, QR or Code 128, command characters neutralised
    public void AST24_S2_GivenLabelPrinter_ThenZplWithCopiesAndNoInjectedCommands()
    {
        var zpl = LabelDocuments.Zpl(Printer(LabelKinds.Qr), new PrintBranding("Acme", null), [Label("Pump ^XZ~JA")], 3);
        Assert.StartsWith("^XA", zpl, StringComparison.Ordinal);
        Assert.Contains("^BQN,2,", zpl, StringComparison.Ordinal);
        Assert.Contains("^PQ3^XZ", zpl, StringComparison.Ordinal);
        Assert.Equal(1, zpl.Split("^XZ").Length - 1);
        Assert.DoesNotContain("~JA", zpl, StringComparison.Ordinal);
        Assert.Contains("^BCN,", LabelDocuments.Zpl(Printer(LabelKinds.Code128), new PrintBranding("Acme", null), [Label()], 1), StringComparison.Ordinal);
    }

    // ---------- scan payload ----------

    [Theory] // AST-24 S3/S4: a label URL, a bare code and a typed code all give the code; foreign or malformed input gives nothing usable
    [InlineData("https://cmms.example.test/a/A00042", "A00042")]
    [InlineData("http://10.0.0.5:4400/a/a00042?x=1", "a00042")]
    [InlineData("  A00042 ", "A00042")]
    [InlineData("P-101", "P-101")]
    [InlineData("https://elsewhere.example/path", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void AST24_GivenScannedText_ThenCodeExtracted(string? raw, string? expected) => Assert.Equal(expected, LabelService.ExtractCode(raw));

    [Fact] // AST-05 S2 normalization reused for scanned tags: trimmed, inner spaces collapsed, case ignored
    public void AST05_GivenTagWithSpacesAndCase_ThenNormalizedLikeTheAssetRule() => Assert.Equal("p-101 a", LabelService.NormalizeTag("  P-101   A "));

    // ---------- badge code and PIN ----------

    [Fact] // PLT-53 AC5: the badge code is random, 20 characters, carries no identifier, and typing is forgiving
    public void PLT53_AC5_GivenNewBadgeCode_ThenOpaqueAndNormalizable()
    {
        var a = BadgeCodes.New();
        var b = BadgeCodes.New();
        Assert.NotEqual(a, b);
        Assert.Equal(BadgeCodes.Length, a.Length);
        Assert.Equal(a, BadgeCodes.Normalize(BadgeCodes.Grouped(a).ToLowerInvariant()));
        Assert.Equal(a, BadgeCodes.Normalize(BadgeCodes.Prefix + a));
        Assert.Equal("0000011111" + a[10..], BadgeCodes.Normalize("OOOOOIIlll" + a[10..]));
    }

    [Theory] // PLT-53 AC5 negative: a bare user id, a short code or foreign characters are never a badge code
    [InlineData("0192f5a4-7b3c-7d1e-8f00-1234567890ab")]
    [InlineData("0192f5a47b3c7d1e8f001234567890ab")]
    [InlineData("ABCDE")]
    [InlineData("ABCDE-FGHJK-MNPQR-STVW!")]
    [InlineData("")]
    public void PLT53_AC5_GivenNonBadgeText_ThenNotACode(string text) => Assert.Null(BadgeCodes.Normalize(text));

    [Theory] // PLT-53 AC7: digits only, 4 to 6 (rule data), no repeated digit, no straight run
    [InlineData("1234", false)]
    [InlineData("4321", false)]
    [InlineData("0123", false)]
    [InlineData("987654", false)]
    [InlineData("1111", false)]
    [InlineData("000000", false)]
    [InlineData("123", false)]
    [InlineData("1234567", false)]
    [InlineData("12a4", false)]
    [InlineData("", false)]
    [InlineData("1357", true)]
    [InlineData("2580", true)]
    [InlineData("112233", true)]
    [InlineData("1243", true)]
    public void PLT53_AC7_GivenPin_ThenPolicyApplied(string pin, bool ok) => Assert.Equal(ok, PinPolicy.Problem(pin, 4, 6) is null);
}
