using System.Globalization;
using System.Net;
using System.Text;
using Wrenchwell.Modules.Labels.Contracts;

namespace Wrenchwell.Modules.Labels;

/// <summary>
/// Print-ready output (AST-24 S1/S2, decision D58: no PDF library): a self-contained HTML document with print CSS at the
/// format's exact page size, and ZPL text for a label printer. Every text value is HTML-encoded; the document carries no
/// script and loads nothing from anywhere (the logo is inlined as a data URI).
/// </summary>
public static class LabelDocuments
{
    /// <summary>Printer resolution assumed for ZPL output: 8 dots per mm (203 dpi), the common thermal label printer.</summary>
    public const int ZplDotsPerMm = 8;

    private static string Mm(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "mm";

    private static string Pt(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + "pt";

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    /// <summary>Sheet labels positioned on each page; label-printer formats print one label per page of the label's size.</summary>
    public static string Html(LabelFormatView f, PrintBranding brand, IReadOnlyList<RenderedLabel> labels, int copies, bool alignmentOnly = false)
    {
        var all = alignmentOnly ? [] : labels.SelectMany(l => Enumerable.Repeat(l, Math.Max(1, copies))).ToList();
        var perPage = f.Kind == LabelKinds.Sheet ? Math.Max(1, (f.GridColumns ?? 1) * (f.GridRows ?? 1)) : 1;
        var pages = alignmentOnly ? 1 : Math.Max(1, (all.Count + perPage - 1) / perPage);
        var codeSize = CodeBox(f);
        var fontCode = Math.Clamp((double)f.LabelHeightMm * 0.30, 6, 14);
        var fontText = Math.Clamp((double)f.LabelHeightMm * 0.20, 5, 10);
        var fields = f.FieldsPrinted.ToHashSet(StringComparer.Ordinal);

        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>")
          .Append(H(alignmentOnly ? "Alignment test - " + f.Name : "Labels - " + f.Name)).Append("</title><style>")
          .Append(CultureInfo.InvariantCulture, $"@page{{size:{Mm(f.PageWidthMm)} {Mm(f.PageHeightMm)};margin:0}}")
          .Append("*{box-sizing:border-box}html,body{margin:0;padding:0;background:#fff;color:#000;font-family:Arial,Helvetica,sans-serif}")
          .Append(CultureInfo.InvariantCulture, $".page{{position:relative;width:{Mm(f.PageWidthMm)};height:{Mm(f.PageHeightMm)};overflow:hidden;page-break-after:always;break-after:page}}")
          .Append(".page:last-child{page-break-after:auto;break-after:auto}")
          .Append(CultureInfo.InvariantCulture, $".lbl{{position:absolute;width:{Mm(f.LabelWidthMm)};height:{Mm(f.LabelHeightMm)};padding:1.5mm;overflow:hidden;display:flex;gap:1.5mm;align-items:center}}")
          .Append(".lbl.bar{flex-direction:column;align-items:stretch;justify-content:center;gap:.5mm}")
          .Append(CultureInfo.InvariantCulture, $".code{{flex:0 0 auto;width:{Mm(codeSize)};height:{Mm(codeSize)}}}.code svg{{width:100%;height:100%;display:block}}")
          .Append(".bar .code{width:100%;height:45%}")
          .Append(".txt{min-width:0;flex:1 1 auto;line-height:1.15}.txt div{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}")
          .Append(CultureInfo.InvariantCulture, $".c{{font-family:Consolas,monospace;font-weight:700;font-size:{Pt(fontCode)};letter-spacing:.04em}}")
          .Append(CultureInfo.InvariantCulture, $".t{{font-size:{Pt(fontText)}}}")
          .Append(".brand{display:flex;align-items:center;gap:1mm}.brand img{height:3mm;width:auto;max-width:12mm;object-fit:contain}")
          .Append(".outline{border:0.3mm dashed #000}")
          .Append("@media screen{body{background:#eee}.page{background:#fff;margin:4mm auto;box-shadow:0 0 2mm #999}}")
          .Append("</style></head><body>");

        for (var p = 0; p < pages; p++)
        {
            sb.Append("<div class=\"page\">");
            for (var i = 0; i < perPage; i++)
            {
                var index = p * perPage + i;
                if (!alignmentOnly && index >= all.Count) break;
                var (left, top) = Position(f, i);
                var cls = f.CodeKind == LabelKinds.Code128 ? "lbl bar" : "lbl";
                sb.Append(CultureInfo.InvariantCulture, $"<div class=\"{cls}{(alignmentOnly ? " outline" : string.Empty)}\" style=\"left:{Mm(left)};top:{Mm(top)}\">");
                if (alignmentOnly)
                {
                    sb.Append("<div class=\"txt\"><div class=\"t\">").Append(H($"Label {i + 1}")).Append("</div></div></div>");
                    continue;
                }

                var l = all[index];
                if (l.CodeSvg.Length > 0) sb.Append("<div class=\"code\">").Append(l.CodeSvg).Append("</div>"); // Run 7 R3 ONB-R7-3: a location label without a QR (no public base URL) prints text only
                sb.Append("<div class=\"txt\">");
                if (fields.Contains("code")) sb.Append("<div class=\"c\">").Append(H(l.ShortCode)).Append("</div>");
                var tagName = TagAndName(fields, l);
                if (tagName.Length > 0) sb.Append("<div class=\"t\">").Append(H(tagName)).Append("</div>");
                if (fields.Contains("location")) sb.Append("<div class=\"t\">").Append(H(l.LocationPath)).Append("</div>");
                if (fields.Contains("licensee_name"))
                {
                    sb.Append("<div class=\"t brand\">");
                    if (brand.LogoDataUri is { } logo) sb.Append("<img alt=\"\" src=\"").Append(H(logo)).Append("\">");
                    sb.Append("<span>").Append(H(brand.LicenseeName)).Append("</span></div>");
                }

                sb.Append("</div></div>");
            }

            sb.Append("</div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    private static string TagAndName(HashSet<string> fields, RenderedLabel l) =>
        string.Join(" - ", new[] { fields.Contains("tag") ? l.Tag : null, fields.Contains("name") ? l.Name : null }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>Top-left corner of grid cell i (row-major) on a sheet; a label-printer label sits at the page origin.</summary>
    public static (decimal Left, decimal Top) Position(LabelFormatView f, int i)
    {
        if (f.Kind != LabelKinds.Sheet) return (0m, 0m);
        var cols = Math.Max(1, f.GridColumns ?? 1);
        var col = i % cols;
        var row = i / cols;
        return (f.MarginLeftMm + col * (f.LabelWidthMm + f.GapXMm), f.MarginTopMm + row * (f.LabelHeightMm + f.GapYMm));
    }

    /// <summary>The side of the square QR box: the label height less padding, at most 45% of the label width.</summary>
    public static decimal CodeBox(LabelFormatView f) => Math.Max(5m, Math.Min(f.LabelHeightMm - 3m, f.LabelWidthMm * 0.45m));

    /// <summary>ZPL II for a label printer: one label per asset and copy (^PQ), QR (^BQ) or Code 128 (^BC) plus the text lines.</summary>
    public static string Zpl(LabelFormatView f, PrintBranding brand, IReadOnlyList<RenderedLabel> labels, int copies)
    {
        var w = (int)Math.Round(f.LabelWidthMm * ZplDotsPerMm);
        var h = (int)Math.Round(f.LabelHeightMm * ZplDotsPerMm);
        var pad = 2 * ZplDotsPerMm;
        var fields = f.FieldsPrinted.ToHashSet(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var l in labels)
        {
            sb.Append("^XA^CI28").Append(CultureInfo.InvariantCulture, $"^PW{w}^LL{h}");
            int textX, textY;
            var lineH = Math.Max(16, (h - 2 * pad) / 5);
            if (l.Payload.Length == 0)
            {
                // Run 7 R3 ONB-R7-3: a location label without a code (no public base URL for its QR) prints its text lines only
                textX = pad;
                textY = pad;
            }
            else if (f.CodeKind == LabelKinds.Code128)
            {
                var barH = Math.Max(24, h / 2 - pad);
                sb.Append(CultureInfo.InvariantCulture, $"^FO{pad},{pad}^BY2^BCN,{barH},N,N,N^FD{Zfd(l.Payload)}^FS");
                textX = pad;
                textY = pad + barH + pad / 2;
            }
            else
            {
                // magnification: module size in dots so the symbol fills the label height
                var modules = CodeRenderer.QrModules(l.Payload, f.QrErrorCorrection).GetLength(0);
                var mag = Math.Clamp((h - 2 * pad) / Math.Max(21, modules), 1, 10);
                sb.Append(CultureInfo.InvariantCulture, $"^FO{pad},{pad}^BQN,2,{mag}^FD{f.QrErrorCorrection}A,{Zfd(l.Payload)}^FS");
                textX = pad + modules * mag + pad;
                textY = pad;
            }

            void Line(string text, bool bold)
            {
                var size = bold ? lineH : lineH * 4 / 5;
                sb.Append(CultureInfo.InvariantCulture, $"^FO{textX},{textY}^A0N,{size},{size}^FB{Math.Max(8, w - textX - pad)},1,0,L^FD{Zfd(text)}^FS");
                textY += lineH;
            }

            if (fields.Contains("code")) Line(l.ShortCode, true);
            var tagName = TagAndName(fields, l);
            if (tagName.Length > 0) Line(tagName, false);
            if (fields.Contains("location")) Line(l.LocationPath, false);
            if (fields.Contains("licensee_name")) Line(brand.LicenseeName, false);
            sb.Append(CultureInfo.InvariantCulture, $"^PQ{Math.Max(1, copies)}^XZ\n");
        }

        return sb.ToString();
    }

    /// <summary>ZPL field data cannot carry the command prefixes ^ and ~; they are replaced, never interpreted.</summary>
    public static string Zfd(string text) => text.Replace('^', ' ').Replace('~', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
