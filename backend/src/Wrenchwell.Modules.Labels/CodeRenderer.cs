using System.Globalization;
using System.Text;
using QRCoder;
using Wrenchwell.Modules.Labels.Contracts;

namespace Wrenchwell.Modules.Labels;

/// <summary>
/// Server-side SVG codes (fn-ast-label-code): QR through QRCoder (MIT, docs/licence-register.md) drawn from its module
/// matrix so the quiet zone follows the label format, and Code 128 subset B from the own encoder below. No script, no
/// external service; the SVG scales to the size the label gives it.
/// </summary>
public sealed class CodeRenderer : ICodeRenderer
{
    public string QrSvg(string payload, string errorCorrection = "M", int quietZoneModules = 4)
    {
        var modules = QrModules(payload, errorCorrection);
        var n = modules.GetLength(0);
        var size = n + 2 * quietZoneModules;
        var path = new StringBuilder();
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (!modules[y, x]) continue;
                var run = 1;
                while (x + run < n && modules[y, x + run]) run++;
                path.Append(CultureInfo.InvariantCulture, $"M{x + quietZoneModules} {y + quietZoneModules}h{run}v1h-{run}z");
                x += run - 1;
            }
        }

        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {size} {size}\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code\">"
               + $"<rect width=\"{size}\" height=\"{size}\" fill=\"#fff\"/><path fill=\"#000\" d=\"{path}\"/></svg>";
    }

    /// <summary>The QR symbol's dark modules without any quiet zone (QRCoder's matrix carries a 4-module border; it is removed here).</summary>
    public static bool[,] QrModules(string payload, string errorCorrection)
    {
        var ecc = errorCorrection switch
        {
            "L" => QRCodeGenerator.ECCLevel.L,
            "Q" => QRCodeGenerator.ECCLevel.Q,
            "H" => QRCodeGenerator.ECCLevel.H,
            _ => QRCodeGenerator.ECCLevel.M,
        };
        using var data = new QRCodeGenerator().CreateQrCode(payload, ecc);
        var m = data.ModuleMatrix;
        const int border = 4;
        var n = m.Count - 2 * border;
        var result = new bool[n, n];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++) result[y, x] = m[y + border][x + border];
        }

        return result;
    }

    public string Code128Svg(string payload, double heightModules = 40)
    {
        var widths = Code128.Encode(payload);
        const int quiet = 10;
        var total = widths.Sum() + 2 * quiet;
        var sb = new StringBuilder();
        var x = quiet;
        for (var i = 0; i < widths.Count; i++)
        {
            if (i % 2 == 0) sb.Append(CultureInfo.InvariantCulture, $"M{x} 0h{widths[i]}v{heightModules}h-{widths[i]}z");
            x += widths[i];
        }

        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {heightModules.ToString(CultureInfo.InvariantCulture)}\" preserveAspectRatio=\"none\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"Barcode\">"
               + $"<rect width=\"{total}\" height=\"{heightModules.ToString(CultureInfo.InvariantCulture)}\" fill=\"#fff\"/><path fill=\"#000\" d=\"{sb}\"/></svg>";
    }
}

/// <summary>
/// Code 128 subset B encoder (ISO/IEC 15417): start B, data, modulo-103 check symbol, stop. Returns the element widths
/// in modules, bar first. Only printable ASCII (32-126) is encodable; anything else is refused.
/// </summary>
public static class Code128
{
    public const int StartA = 103;
    public const int StartB = 104;
    public const int StartC = 105;
    public const int Stop = 106;

    /// <summary>Element widths (bar, space, ...) of each symbol value 0-106; 106 is the stop pattern with its final bar.</summary>
    public static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    /// <summary>The symbol values (start B, data, check, stop) for the text.</summary>
    public static IReadOnlyList<int> Values(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Nothing to encode.", nameof(text));
        var values = new List<int> { StartB };
        foreach (var ch in text)
        {
            if (ch < 32 || ch > 126) throw new ArgumentException("Code 128 subset B encodes printable ASCII only.", nameof(text));
            values.Add(ch - 32);
        }

        values.Add(CheckValue(values));
        values.Add(Stop);
        return values;
    }

    /// <summary>Modulo-103 check: the start value plus each data value times its position (1-based).</summary>
    public static int CheckValue(IReadOnlyList<int> startAndData)
    {
        var sum = startAndData[0];
        for (var i = 1; i < startAndData.Count; i++) sum += startAndData[i] * i;
        return sum % 103;
    }

    public static List<int> Encode(string text) =>
        Values(text).SelectMany(v => Patterns[v].Select(c => c - '0')).ToList();
}
