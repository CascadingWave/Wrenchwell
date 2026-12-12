using System.Text;
using Wrenchwell.Modules.Files.Contracts;

namespace Wrenchwell.Modules.Files;

/// <summary><see cref="IImageCleaner"/> over <see cref="ImageSanitizer"/>.</summary>
public sealed class ImageCleaner : IImageCleaner
{
    public CleanedImage? Clean(byte[] content)
    {
        var kind = ImageSanitizer.Sniff(content);
        if (kind is not (ImageKind.Jpeg or ImageKind.Png)) return null;
        try
        {
            return new CleanedImage(kind == ImageKind.Jpeg ? "image/jpeg" : "image/png", ImageSanitizer.StripMetadata(content));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}

/// <summary>What the bytes of an upload are, by magic bytes only (never by file name).</summary>
public enum ImageKind
{
    Unknown,
    Jpeg,
    Png,
    Heic,
    WebP,
}

/// <summary>
/// Byte-level image handling for anonymous photos (Functional Spec Requests v1 section 7.8, contract F26; no image library):
/// <see cref="Sniff"/> recognises JPEG and PNG (accepted) and HEIC and WebP (recognised so they can be refused with
/// guidance) by their signatures; <see cref="StripMetadata"/> removes EXIF, XMP, IPTC and other application segments of a
/// JPEG (APP1 to APP15, keeping an APP2 ICC profile; APP0 JFIF is kept), its COM comment segments, and everything after its
/// first EOI marker (CO-R7-14, CSE-23: the scans are walked, so a progressive image keeps every scan), and the text and EXIF
/// chunks of a PNG (tEXt, zTXt, iTXt, eXIf) and anything after IEND, leaving every other byte as it was. It is not a
/// converter: anything other than JPEG or PNG, a structure that runs past its end, or a JPEG with no EOI throws.
/// </summary>
public static class ImageSanitizer
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly string[] HeifBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis", "hevm", "hevs", "mif1", "msf1"];
    private static readonly string[] PngMetadataChunks = ["tEXt", "zTXt", "iTXt", "eXIf"];
    private static readonly byte[] IccTag = "ICC_PROFILE\0"u8.ToArray();

    public static ImageKind Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ImageKind.Jpeg;
        if (data.Length >= PngSignature.Length && data[..PngSignature.Length].SequenceEqual(PngSignature)) return ImageKind.Png;
        if (data.Length >= 12 && data[4..8].SequenceEqual("ftyp"u8) && HeifBrands.Contains(Encoding.ASCII.GetString(data[8..12]))) return ImageKind.Heic;
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return ImageKind.WebP;
        return ImageKind.Unknown;
    }

    public static byte[] StripMetadata(byte[] data) => Sniff(data) switch
    {
        ImageKind.Jpeg => StripJpeg(data),
        ImageKind.Png => StripPng(data),
        var k => throw new InvalidDataException($"Only JPEG and PNG images can be cleaned (got {k})."),
    };

    private static byte[] StripJpeg(byte[] d)
    {
        using var output = new MemoryStream(d.Length);
        output.Write(d, 0, 2); // SOI
        var i = 2;
        while (true)
        {
            if (i + 2 > d.Length || d[i] != 0xFF) throw new InvalidDataException("The JPEG structure is damaged.");
            var m = d[i + 1];
            if (m == 0xFF)
            {
                i++; // fill byte
                continue;
            }

            if (m == 0xD9)
            {
                output.Write(d, i, 2); // EOI: the image ends here; any byte after it is dropped (CO-R7-14, CSE-23)
                return output.ToArray();
            }

            if (m is >= 0xD0 and <= 0xD7 or 0x01)
            {
                output.Write(d, i, 2); // standalone marker
                i += 2;
                continue;
            }

            if (i + 4 > d.Length) throw new InvalidDataException("The JPEG structure is damaged.");
            var len = (d[i + 2] << 8) | d[i + 3];
            if (len < 2 || i + 2 + len > d.Length) throw new InvalidDataException("A JPEG segment runs past the end of the file.");
            if (m == 0xDA)
            {
                // start of scan: the header, then the entropy-coded data unchanged up to the next marker that is not part of the scan
                // (stuffed FF 00, restart markers FF D0 to FF D7 and fill bytes belong to it); the walk then resumes at that marker
                // (DHT, SOS of a progressive image, DNL, COM, EOI ...). No marker before the end of the file: no EOI, damaged.
                var j = i + 2 + len;
                while (true)
                {
                    if (j + 1 >= d.Length) throw new InvalidDataException("The JPEG has no end marker.");
                    if (d[j] == 0xFF && d[j + 1] is not (0x00 or 0xFF or (>= 0xD0 and <= 0xD7))) break;
                    j += d[j] == 0xFF && d[j + 1] != 0xFF ? 2 : 1;
                }

                output.Write(d, i, j - i);
                i = j;
                continue;
            }

            var app = m is >= 0xE1 and <= 0xEF;
            var comment = m == 0xFE; // CO-R7-14 (CSE-23): COM segments are removed like APPn
            var icc = m == 0xE2 && len - 2 >= IccTag.Length && d.AsSpan(i + 4, IccTag.Length).SequenceEqual(IccTag);
            if ((!app || icc) && !comment) output.Write(d, i, 2 + len);
            i += 2 + len;
        }
    }

    private static byte[] StripPng(byte[] d)
    {
        using var output = new MemoryStream(d.Length);
        output.Write(d, 0, PngSignature.Length);
        var i = PngSignature.Length;
        while (i < d.Length)
        {
            if (i + 12 > d.Length) throw new InvalidDataException("The PNG structure is damaged.");
            var len = (long)((uint)(d[i] << 24) | (uint)(d[i + 1] << 16) | (uint)(d[i + 2] << 8) | d[i + 3]);
            var total = 12 + len;
            if (i + total > d.Length) throw new InvalidDataException("A PNG chunk runs past the end of the file.");
            var type = Encoding.ASCII.GetString(d, i + 4, 4);
            if (!PngMetadataChunks.Contains(type, StringComparer.Ordinal)) output.Write(d, i, (int)total);
            i += (int)total;
            if (type == "IEND") return output.ToArray();
        }

        throw new InvalidDataException("The PNG has no end chunk.");
    }
}
