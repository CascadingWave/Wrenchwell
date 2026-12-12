using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-14 unit half, red first:
/// CSE-19 (AC3) <see cref="IntakeFormTokens.Hash"/> is SHA-256 of the DECODED token bytes, so every textual form the decoder accepts (padded,
///   whitespace inside or around) gives one hash and one <see cref="IntakeFormTokens.FormId"/>; an undecodable text still hashes (total).
/// CSE-23 (AC8, AC9) <see cref="ImageSanitizer.StripMetadata"/> drops JPEG COM (0xFE) segments and everything after the first EOI, walks the
///   scan (stuffed bytes, restart markers, a second scan of a progressive image) and refuses a JPEG with no EOI (InvalidDataException,
///   ImageCleaner null). Clean, progressive and restart-marker JPEGs come back byte-identical; PNG (cut at IEND) is unchanged.
/// Fixtures are hand-built bytes (no image library); the builders follow Run3 ImageSanitizerTests. Synthetic data only.
/// </summary>
public sealed class R2aPublicIntakeUnitTests
{
    // ================================================================================================ CSE-19 (AC3)

    private static readonly IDataProtectionProvider Provider = new EphemeralDataProtectionProvider();

    private static string IssueToken() => new IntakeFormTokens(Provider, new SystemClock()).Issue(Guid.CreateVersion7(), TimeSpan.FromMinutes(30));

    /// <summary>The alternate texts of a token the runtime decoder accepts as the same bytes (recorded per form: which ones apply).</summary>
    private static List<(string Name, string Text)> AcceptedForms(string token)
    {
        var bytes = Base64Url.DecodeFromChars(token);
        var pad = (4 - (token.Length % 4)) % 4;
        var candidates = new List<(string, string)>
        {
            ("surrounding whitespace", "  " + token + "\n"),
            ("inner space", token[..8] + " " + token[8..]),
            ("inner CRLF", token[..8] + "\r\n" + token[8..]),
            ("inner tab", token[..8] + "\t" + token[8..]),
        };
        if (pad > 0) candidates.Add(("padded", token + new string('=', pad)));
        var accepted = new List<(string, string)>();
        foreach (var (name, text) in candidates)
        {
            try
            {
                if (Base64Url.DecodeFromChars(text.Trim()).AsSpan().SequenceEqual(bytes)) accepted.Add((name, text));
            }
            catch (FormatException)
            {
            }
        }

        return accepted;
    }

    [Fact] // CO-R7-14-AC3: the hash of a form token is SHA-256 of its decoded bytes (not of its text)
    public void CO_R7_14_AC3_GivenFormToken_WhenHashed_ThenHashOfDecodedBytes()
    {
        var token = IssueToken();
        Assert.Equal(SHA256.HashData(Base64Url.DecodeFromChars(token)), IntakeFormTokens.Hash(token));
    }

    [Fact] // CO-R7-14-AC3: every textual form of one token that the decoder accepts gives the same hash and the same FormId (the accepted forms are recorded in the failure message)
    public void CO_R7_14_AC3_GivenEveryAcceptedTextualForm_WhenHashed_ThenOneHashAndOneFormId()
    {
        var token = IssueToken();
        var forms = AcceptedForms(token);
        Assert.Contains(forms, f => f.Name == "surrounding whitespace"); // Trim is always in front of the decoder
        var hash = IntakeFormTokens.Hash(token);
        var formId = IntakeFormTokens.FormId(token);
        var differing = forms.Where(f => !IntakeFormTokens.Hash(f.Text).AsSpan().SequenceEqual(hash) || IntakeFormTokens.FormId(f.Text) != formId).Select(f => f.Name).ToList();
        Assert.True(differing.Count == 0,
            $"forms accepted by Base64Url.DecodeFromChars: [{string.Join(", ", forms.Select(f => f.Name))}]; forms with a different hash or FormId: [{string.Join(", ", differing)}]");
    }

    [Fact] // CO-R7-14-AC3 sibling: Hash stays total: a text the decoder refuses hashes as before (SHA-256 of the trimmed UTF-8 text), and Validate refuses it
    public void CO_R7_14_AC3_GivenUndecodableText_WhenHashed_ThenTextHashAndNoThrow()
    {
        const string bad = "  not*a*token!  ";
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(bad.Trim())), IntakeFormTokens.Hash(bad));
        Assert.Equal(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(bad.Trim())).AsSpan(0, 16)), IntakeFormTokens.FormId(bad));
        Assert.Equal(FormTokenResult.Invalid, new IntakeFormTokens(Provider, new SystemClock()).Validate(bad, Guid.CreateVersion7(), TimeSpan.Zero));
    }

    // ================================================================================================ CSE-23 (AC8, AC9) builders

    private static void Segment(MemoryStream ms, byte marker, byte[] payload)
    {
        ms.WriteByte(0xFF);
        ms.WriteByte(marker);
        var len = payload.Length + 2;
        ms.WriteByte((byte)(len >> 8));
        ms.WriteByte((byte)(len & 0xFF));
        ms.Write(payload);
    }

    // entropy data with a stuffed byte (FF 00) and restart markers (FF D0, FF D7)
    private static readonly byte[] Scan1 = [0x12, 0x34, 0xFF, 0x00, 0x56, 0x78, 0x9A, 0xFF, 0xD0, 0xBC, 0xDE, 0xFF, 0xD7, 0x01];
    private static readonly byte[] Scan2 = [0x21, 0x43, 0xFF, 0x00, 0x65, 0x87];

    private static byte[] Trailing(int n) => [.. Enumerable.Range(0, n).Select(i => (byte)(i % 251)), .. "<?php system($_GET['c']); ?>"u8, 0xFF, 0xD8, 0xFF, 0xE0];

    /// <summary>
    /// A baseline JPEG: SOI, APP0 JFIF, (optional COM), ICC APP2, DQT, SOF0, DHT, SOS, scan with restart markers, EOI (+ optional trailing bytes).
    /// </summary>
    private static byte[] Baseline(bool comment = false, byte[]? trailing = null, bool eoi = true)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        Segment(ms, 0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (comment) Segment(ms, 0xFE, [.. "Created by Camera 3000; owner: Pat Field; lot 7 north fence"u8]);
        Segment(ms, 0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. Encoding.ASCII.GetBytes("colour-profile")]);
        Segment(ms, 0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(ms, 0xC0, [8, 0, 8, 0, 8, 1, 1, 0x11, 0]);
        Segment(ms, 0xDD, [0, 2]); // DRI: restart interval
        Segment(ms, 0xC4, [0x00, .. Enumerable.Repeat((byte)0, 16)]);
        Segment(ms, 0xDA, [1, 1, 0, 0, 0x3F, 0]);
        ms.Write(Scan1);
        if (eoi) ms.Write([0xFF, 0xD9]);
        if (trailing is not null) ms.Write(trailing);
        return ms.ToArray();
    }

    /// <summary>A progressive JPEG: SOF2, DHT, SOS scan 1, DHT, SOS scan 2, (optional COM between scans), EOI (+ optional trailing bytes).</summary>
    private static byte[] Progressive(bool comment = false, byte[]? trailing = null)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        Segment(ms, 0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Segment(ms, 0xDB, [0, .. Enumerable.Repeat((byte)2, 64)]);
        Segment(ms, 0xC2, [8, 0, 8, 0, 8, 1, 1, 0x11, 0]);
        Segment(ms, 0xC4, [0x00, .. Enumerable.Repeat((byte)0, 16)]);
        Segment(ms, 0xDA, [1, 1, 0, 0, 0, 0]); // DC first scan
        ms.Write(Scan1);
        if (comment) Segment(ms, 0xFE, [.. "between scans"u8]);
        Segment(ms, 0xC4, [0x10, .. Enumerable.Repeat((byte)0, 16)]);
        Segment(ms, 0xDA, [1, 1, 0, 1, 0x3F, 0]); // AC scan
        ms.Write(Scan2);
        ms.Write([0xFF, 0xD9]);
        if (trailing is not null) ms.Write(trailing);
        return ms.ToArray();
    }

    /// <summary>The markers of a JPEG in order, walking the scans (skips entropy data, stuffed bytes and restart markers).</summary>
    private static List<byte> Markers(byte[] jpg)
    {
        var markers = new List<byte>();
        var i = 2;
        while (i + 1 < jpg.Length)
        {
            if (jpg[i] != 0xFF) { i++; continue; }
            var m = jpg[i + 1];
            if (m == 0x00 || m is >= 0xD0 and <= 0xD7 || m == 0xFF) { i += m == 0xFF ? 1 : 2; continue; }
            markers.Add(m);
            if (m == 0xD9) break;
            var len = (jpg[i + 2] << 8) | jpg[i + 3];
            i += 2 + len;
            if (m != 0xDA) continue;
            while (i + 1 < jpg.Length && !(jpg[i] == 0xFF && jpg[i + 1] != 0x00 && jpg[i + 1] is not (>= 0xD0 and <= 0xD7))) i++;
        }

        return markers;
    }

    private static string Latin(byte[] b) => Encoding.Latin1.GetString(b);

    // ================================================================================================ CSE-23 (AC8)

    [Fact] // CO-R7-14-AC8: a JPEG with a COM segment and 2 KB appended after EOI comes back without the COM and ending exactly at EOI: equal to the same image without both
    public void CO_R7_14_AC8_GivenJpegWithCommentAndTrailingData_WhenStripped_ThenCommentAndTrailingGone()
    {
        var dirty = Baseline(comment: true, trailing: Trailing(2048));
        var output = ImageSanitizer.StripMetadata(dirty);

        Assert.DoesNotContain((byte)0xFE, Markers(output));
        Assert.DoesNotContain("Pat Field", Latin(output), StringComparison.Ordinal);
        Assert.DoesNotContain("<?php", Latin(output), StringComparison.Ordinal);
        Assert.Equal([0xFF, 0xD9], output[^2..]);
        Assert.Equal(Baseline(), output); // APP0, ICC, DQT, SOF, DRI, DHT, SOS, scan and EOI intact, nothing after EOI
    }

    [Fact] // CO-R7-14-AC8: trailing data alone (no COM) after EOI is dropped
    public void CO_R7_14_AC8_GivenJpegWithTrailingDataOnly_WhenStripped_ThenEndsAtEoi()
    {
        Assert.Equal(Baseline(), ImageSanitizer.StripMetadata(Baseline(trailing: Trailing(2048))));
    }

    [Fact] // CO-R7-14-AC8 sibling: a clean JPEG (APP0, ICC, DQT, SOF, DHT, SOS, scan with restart markers, EOI, nothing after) is byte-identical
    public void CO_R7_14_AC8_GivenCleanJpeg_WhenStripped_ThenByteIdentical()
    {
        var clean = Baseline();
        Assert.Equal(clean, ImageSanitizer.StripMetadata(clean));
        Assert.Equal([0xE0, 0xE2, 0xDB, 0xC0, 0xDD, 0xC4, 0xDA, 0xD9], Markers(clean));
    }

    // ================================================================================================ CSE-23 (AC9)

    [Fact] // CO-R7-14-AC9 sibling: a progressive JPEG (two scans with DHT between) comes back byte-identical (every scan kept, nothing dropped before EOI)
    public void CO_R7_14_AC9_GivenProgressiveJpeg_WhenStripped_ThenByteIdentical()
    {
        var p = Progressive();
        Assert.Equal(p, ImageSanitizer.StripMetadata(p));
        Assert.Equal([0xE0, 0xDB, 0xC2, 0xC4, 0xDA, 0xC4, 0xDA, 0xD9], Markers(p));
    }

    [Fact] // CO-R7-14-AC9: a progressive JPEG with a COM between its scans and data after EOI comes back as the clean progressive image (the walk continues past the first scan)
    public void CO_R7_14_AC9_GivenProgressiveJpegWithCommentAndTrailing_WhenStripped_ThenCleanProgressive()
    {
        Assert.Equal(Progressive(), ImageSanitizer.StripMetadata(Progressive(comment: true, trailing: Trailing(512))));
    }

    [Fact] // CO-R7-14-AC9: a JPEG with no EOI is damaged: StripMetadata throws InvalidDataException and ImageCleaner.Clean refuses it (null)
    public void CO_R7_14_AC9_GivenJpegWithoutEoi_WhenStripped_ThenInvalidDataAndCleanerNull()
    {
        var damaged = Baseline(eoi: false);
        Assert.Throws<InvalidDataException>(() => ImageSanitizer.StripMetadata(damaged));
        Assert.Null(new ImageCleaner().Clean(damaged));
    }

    [Fact] // CO-R7-14-AC9 sibling: a PNG with bytes after IEND is still cut at IEND (unchanged behaviour)
    public void CO_R7_14_AC9_GivenPngWithTrailingData_WhenStripped_ThenCutAtIend()
    {
        static void Chunk(MemoryStream ms, string type, byte[] data)
        {
            var t = Encoding.ASCII.GetBytes(type);
            ms.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            ms.Write(t);
            ms.Write(data);
            var c = 0xFFFFFFFFu;
            byte[] all = [.. t, .. data];
            foreach (var b in all)
            {
                c ^= b;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            c ^= 0xFFFFFFFFu;
            ms.Write([(byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c]);
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(ms, "IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
        Chunk(ms, "IDAT", [0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01]);
        Chunk(ms, "IEND", []);
        var clean = ms.ToArray();
        ms.Write(Trailing(256));

        Assert.Equal(clean, ImageSanitizer.StripMetadata(ms.ToArray()));
    }
}
