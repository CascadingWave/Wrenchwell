// Run 3 R2a (QA, red first). Guarded until the round's types exist; the builder removes the guard.
// Expected contract types (contract F26; namespace Wrenchwell.Modules.Files; byte-level, no new library):
//   public enum ImageKind { Unknown, Jpeg, Png, Heic, WebP }
//   public static class ImageSanitizer
//   {
//       public static ImageKind Sniff(ReadOnlySpan<byte> data);  // by magic bytes only; never by file name
//       public static byte[] StripMetadata(byte[] data);         // JPEG: drops APP1-APP15 except an APP2 ICC_PROFILE (APP0 JFIF kept);
//                                                                 // PNG: drops tEXt, zTXt, iTXt, eXIf chunks; everything else byte-identical;
//                                                                 // throws (any exception) for a kind other than Jpeg or Png
//   }
using System.Text;
using Wrenchwell.Modules.Files;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R2a image sniffing and metadata stripping (spec 7.8, WRQ-03 AC2/AC3, contract F26).</summary>
public sealed class ImageSanitizerTests
{
    private const string Gps = "GPS-LAT-41.8781-LON-87.6298";

    // ------------------------------------------------------------------ builders

    private static void Segment(MemoryStream ms, byte marker, byte[] payload)
    {
        ms.WriteByte(0xFF);
        ms.WriteByte(marker);
        var len = payload.Length + 2;
        ms.WriteByte((byte)(len >> 8));
        ms.WriteByte((byte)(len & 0xFF));
        ms.Write(payload);
    }

    private static readonly byte[] Scan = [0x12, 0x34, 0xFF, 0x00, 0x56, 0x78, 0x9A, 0xFF, 0xD0, 0xBC]; // entropy data with a stuffed byte and a restart marker

    private static byte[] Jpeg(bool metadata)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        Segment(ms, 0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (metadata)
        {
            Segment(ms, 0xE1, [.. "Exif\0\0"u8, .. "MM\0*"u8, .. Encoding.ASCII.GetBytes(Gps)]); // EXIF incl. location
            Segment(ms, 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Encoding.ASCII.GetBytes("<x:xmpmeta>" + Gps)]); // XMP
            Segment(ms, 0xED, [.. "Photoshop 3.0\0"u8, .. Encoding.ASCII.GetBytes("IPTC " + Gps)]); // APP13
            Segment(ms, 0xEF, [.. Encoding.ASCII.GetBytes("APP15 " + Gps)]);
        }

        Segment(ms, 0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. Encoding.ASCII.GetBytes("colour-profile")]); // kept
        Segment(ms, 0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(ms, 0xC0, [8, 0, 8, 0, 8, 1, 1, 0x11, 0]);
        Segment(ms, 0xDA, [1, 1, 0, 0, 0x3F, 0]);
        ms.Write(Scan);
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    private static uint Crc(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        return c ^ 0xFFFFFFFFu;
    }

    private static void Chunk(MemoryStream ms, string type, byte[] data)
    {
        var t = Encoding.ASCII.GetBytes(type);
        ms.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
        ms.Write(t);
        ms.Write(data);
        var crc = Crc([.. t, .. data]);
        ms.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    private static byte[] Png(bool metadata)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(ms, "IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
        if (metadata)
        {
            Chunk(ms, "tEXt", [.. "Comment\0"u8, .. Encoding.ASCII.GetBytes(Gps)]);
            Chunk(ms, "zTXt", [.. "Raw\0\0"u8, 0x78, 0x9C, 0x03, 0x00]);
            Chunk(ms, "iTXt", [.. "XML:com.adobe.xmp\0\0\0\0\0"u8, .. Encoding.ASCII.GetBytes(Gps)]);
            Chunk(ms, "eXIf", [.. "MM\0*"u8, .. Encoding.ASCII.GetBytes(Gps)]);
        }

        Chunk(ms, "gAMA", [0, 0, 0xB1, 0x8F]); // ancillary, not metadata: kept
        Chunk(ms, "IDAT", [0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01]);
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static List<(string Type, byte[] Data, bool CrcOk)> PngChunks(byte[] png)
    {
        var list = new List<(string, byte[], bool)>();
        var i = 8;
        while (i + 12 <= png.Length)
        {
            var len = (png[i] << 24) | (png[i + 1] << 16) | (png[i + 2] << 8) | png[i + 3];
            var type = Encoding.ASCII.GetString(png, i + 4, 4);
            var data = png[(i + 8)..(i + 8 + len)];
            var crc = (uint)((png[i + 8 + len] << 24) | (png[i + 9 + len] << 16) | (png[i + 10 + len] << 8) | png[i + 11 + len]);
            list.Add((type, data, crc == Crc([.. Encoding.ASCII.GetBytes(type), .. data])));
            i += 12 + len;
        }

        return list;
    }

    private static List<byte> JpegMarkers(byte[] jpg)
    {
        var markers = new List<byte>();
        var i = 2;
        while (i + 4 <= jpg.Length && jpg[i] == 0xFF)
        {
            var m = jpg[i + 1];
            markers.Add(m);
            if (m == 0xDA) break;
            i += 2 + ((jpg[i + 2] << 8) | jpg[i + 3]);
        }

        return markers;
    }

    private static string Latin(byte[] b) => Encoding.Latin1.GetString(b);

    // ------------------------------------------------------------------ sniffing

    [Fact] // 7.8 "by content sniffing not filename": JPEG and PNG by magic bytes
    public void F26_GivenJpegAndPng_WhenSniffed_ThenRecognised()
    {
        Assert.Equal(ImageKind.Jpeg, ImageSanitizer.Sniff(Jpeg(false)));
        Assert.Equal(ImageKind.Png, ImageSanitizer.Sniff(Png(false)));
    }

    [Fact] // 7.8: HEIC (ftyp heic/heix/mif1) and WebP (RIFF....WEBP) are recognised so they can be refused with guidance
    public void F26_GivenHeicAndWebp_WhenSniffed_ThenRecognised()
    {
        Assert.Equal(ImageKind.Heic, ImageSanitizer.Sniff([0, 0, 0, 0x18, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8]));
        Assert.Equal(ImageKind.Heic, ImageSanitizer.Sniff([0, 0, 0, 0x18, .. "ftypheix"u8, 0, 0, 0, 0, .. "mif1heix"u8]));
        Assert.Equal(ImageKind.WebP, ImageSanitizer.Sniff([.. "RIFF"u8, 0x1A, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0]));
    }

    [Theory] // WRQ-03-AC2: an executable, HTML, PDF, SVG, a ZIP, a GIF, a truncated JPEG header and empty input are Unknown whatever they would be named
    [InlineData("MZ\u0090\u0000This program cannot be run")]
    [InlineData("<!doctype html><script>alert(1)</script>")]
    [InlineData("%PDF-1.7")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("PK\u0003\u0004zip")]
    [InlineData("GIF89a")]
    [InlineData("ÿØ")]
    [InlineData("")]
    public void F26_GivenNonImageContent_WhenSniffed_ThenUnknown(string latin)
    {
        Assert.Equal(ImageKind.Unknown, ImageSanitizer.Sniff(Encoding.Latin1.GetBytes(latin)));
    }

    [Fact] // magic bytes win over a JPEG-looking start inside text: an HTML file that contains JPEG bytes later is Unknown
    public void F26_GivenHtmlWithEmbeddedJpegBytes_WhenSniffed_ThenUnknown()
    {
        Assert.Equal(ImageKind.Unknown, ImageSanitizer.Sniff([.. "<html>"u8, .. Jpeg(false)]));
    }

    // ------------------------------------------------------------------ stripping

    [Fact] // WRQ-03 / 7.8 "EXIF (including location) stripped on store": APP1 (EXIF, XMP), APP13, APP15 gone; APP0, ICC, DQT, SOF, SOS and the scan data byte-identical
    public void F26_GivenJpegWithMetadata_WhenStripped_ThenMetadataGoneImageIntact()
    {
        var input = Jpeg(true);
        var output = ImageSanitizer.StripMetadata(input);

        Assert.DoesNotContain(Gps, Latin(output), StringComparison.Ordinal);
        Assert.DoesNotContain("Exif\0\0", Latin(output), StringComparison.Ordinal);
        Assert.Equal([0xE0, 0xE2, 0xDB, 0xC0, 0xDA], JpegMarkers(output)); // APP0, ICC APP2, DQT, SOF0, SOS in order
        Assert.Contains("ICC_PROFILE", Latin(output), StringComparison.Ordinal);
        Assert.Equal([0xFF, 0xD8], output[..2]);
        Assert.Equal([0xFF, 0xD9], output[^2..]);
        Assert.EndsWith(Latin([.. Scan, 0xFF, 0xD9]), Latin(output), StringComparison.Ordinal); // scan data untouched
        Assert.True(output.Length < input.Length);
        Assert.Equal(Jpeg(false), output); // exactly the same image without the metadata segments
    }

    [Fact] // a JPEG with no metadata comes back byte-identical
    public void F26_GivenCleanJpeg_WhenStripped_ThenUnchanged()
    {
        var clean = Jpeg(false);
        Assert.Equal(clean, ImageSanitizer.StripMetadata(clean));
    }

    [Fact] // 7.8 / contract F26: PNG tEXt, zTXt, iTXt and eXIf chunks are dropped; IHDR, gAMA, IDAT, IEND kept with valid CRCs
    public void F26_GivenPngWithTextChunks_WhenStripped_ThenTextChunksGoneOthersIntact()
    {
        var output = ImageSanitizer.StripMetadata(Png(true));

        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], output[..8]);
        var chunks = PngChunks(output);
        Assert.Equal(["IHDR", "gAMA", "IDAT", "IEND"], chunks.Select(c => c.Type).ToArray());
        Assert.All(chunks, c => Assert.True(c.CrcOk, $"{c.Type} CRC"));
        Assert.DoesNotContain(Gps, Latin(output), StringComparison.Ordinal);
        Assert.Equal(Png(false), output);
    }

    [Fact] // the stripper is not a converter: HEIC, WebP or unknown input is refused (throws), never passed through
    public void F26_GivenNonJpegPng_WhenStripped_ThenThrows()
    {
        Assert.ThrowsAny<Exception>(() => ImageSanitizer.StripMetadata([.. "RIFF"u8, 0x1A, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0]));
        Assert.ThrowsAny<Exception>(() => ImageSanitizer.StripMetadata("<html></html>"u8.ToArray()));
    }

    [Fact] // boundary: a JPEG whose segment length runs past the end is refused (throws), not read out of bounds
    public void F26_GivenTruncatedJpegSegment_WhenStripped_ThenThrows()
    {
        var bad = Jpeg(true)[..30];
        Assert.ThrowsAny<Exception>(() => ImageSanitizer.StripMetadata(bad));
    }
}
