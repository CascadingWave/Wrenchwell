using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Exports;

/// <summary>The protected file of one download: the .wwenc bytes, the manifest signature (lowercase hex) and the file name.</summary>
public sealed record ProtectedExport(byte[] Bytes, string Signature, string FileName);

/// <summary>
/// Run 9 R7 (PEN-49, D24; contract R7Support T4): requester-keyed encryption and a signed manifest at DOWNLOAD time, built-in .NET crypto only
/// (AesGcm, Rfc2898DeriveBytes.Pbkdf2, HKDF, HMACSHA256; no new library). The key or passphrase arrives with the request and is never stored,
/// logged, audited or put in an exception text, and nothing derived from it is stored (no fingerprint, salt, nonce or signature column). The
/// .wwenc layout (the documented offline procedure, docs/security/export-protection.md): header "WWENC1", kdf id (0 raw key, 1 PBKDF2-SHA256),
/// iterations (uint32 BE), salt (16 random bytes), nonce prefix (8 random bytes), frame size (uint32 BE) = 39 bytes; then frames of AES-256-GCM
/// ciphertext plus a 16-byte tag, every frame but the last exactly the frame size (an exact multiple ends with an empty final frame); nonce =
/// prefix + uint32 BE frame index; associated data = SHA-256(header) + uint32 BE index + final flag. Keys: material = the 32 raw bytes or
/// PBKDF2-SHA256(passphrase, salt, 600000, 32); encryption key = HKDF-SHA256(material, 32, salt, "wrenchwell-export-v1"); signing key =
/// HKDF-SHA256(material, 32, salt, "wrenchwell-manifest-v1"). The plaintext is a ZIP of the stored export ZIP and manifest.sig (hex HMAC-SHA-256
/// with the signing key over that ZIP's manifest.json). HMAC is a message authentication code, not a legal signature. Each valid download
/// writes one app.export_protection row and export.protection.applied in the request's transaction; a refused one writes neither.
/// </summary>
public sealed class ExportProtectionService(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock)
{
    public const string Magic = "WWENC1";
    public const int HeaderLength = 39;
    public const int FrameSize = 1048576;
    public const int Iterations = 600000;
    public const int KeyBytes = 32;
    public const int PassphraseMin = 16;
    public const int TagBytes = 16;
    private static readonly byte[] EncInfo = Encoding.ASCII.GetBytes("wrenchwell-export-v1");
    private static readonly byte[] MacInfo = Encoding.ASCII.GetBytes("wrenchwell-manifest-v1");

    /// <summary>T4 refusals (422): protection_key_invalid, passphrase_too_short, protection_key_ambiguous. Never echoes the value.</summary>
    public static void Validate(ProtectExportRequest? req)
    {
        var key = req?.KeyB64;
        var pass = req?.Passphrase;
        var hasKey = !string.IsNullOrEmpty(key);
        var hasPass = !string.IsNullOrEmpty(pass);
        if (hasKey && hasPass) throw new CodedException(422, ExportProtectionCodes.KeyAmbiguous, "Give a key or a passphrase, not both.");
        if (hasPass)
        {
            if (pass!.Length < PassphraseMin) throw new CodedException(422, ExportProtectionCodes.PassphraseTooShort, $"A passphrase has at least {PassphraseMin} characters.");
            return;
        }

        if (!hasKey || DecodeKey(key!) is not { } bytes) throw new CodedException(422, ExportProtectionCodes.KeyInvalid, $"The key is {KeyBytes} bytes in base64.");
        CryptographicOperations.ZeroMemory(bytes);
    }

    private static byte[]? DecodeKey(string b64)
    {
        var buffer = new byte[(b64.Length * 3 / 4) + 3];
        if (!Convert.TryFromBase64String(b64.Trim(), buffer, out var n) || n != KeyBytes)
        {
            CryptographicOperations.ZeroMemory(buffer);
            return null;
        }

        var key = buffer[..KeyBytes];
        CryptographicOperations.ZeroMemory(buffer);
        return key;
    }

    /// <summary>PEN-49-AC3: a queued report export (POST /reports/exports) of the caller is not protectable (422 export_not_protectable).</summary>
    public async Task EnsureNotReportExportAsync(Guid id, CancellationToken ct = default)
    {
        if (await db.Set<ReportExportRequest>().AsNoTracking().AnyAsync(r => r.Id == id && r.RequestedBy == actor.ActorId, ct))
            throw new CodedException(422, ExportProtectionCodes.NotProtectable, "A report export is a single CSV file: download it as it is.");
    }

    /// <summary>Encrypts and signs the stored ZIP of export <paramref name="refId"/> (kind export_manifest or background_job) for this request.</summary>
    public async Task<ProtectedExport> ProtectAsync(string refKind, Guid refId, string zipName, byte[] zip, ProtectExportRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        Validate(req);
        var manifest = ManifestOf(zip) ?? throw new CodedException(422, ExportProtectionCodes.NotProtectable, "This export has no manifest to sign.");
        var passphrase = string.IsNullOrEmpty(req.Passphrase) ? null : req.Passphrase;
        var salt = RandomNumberGenerator.GetBytes(16);
        var prefix = RandomNumberGenerator.GetBytes(8);
        var header = new byte[HeaderLength];
        Encoding.ASCII.GetBytes(Magic).CopyTo(header, 0);
        header[6] = (byte)(passphrase is null ? 0 : 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(7), passphrase is null ? 0u : Iterations);
        salt.CopyTo(header, 11);
        prefix.CopyTo(header, 27);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(35), FrameSize);

        var material = passphrase is null ? DecodeKey(req.KeyB64!)! : Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
        var encKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, material, KeyBytes, salt, EncInfo);
        var macKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, material, KeyBytes, salt, MacInfo);
        CryptographicOperations.ZeroMemory(material);
        string signature;
        byte[] file;
        int frames;
        try
        {
            signature = Convert.ToHexStringLower(HMACSHA256.HashData(macKey, manifest));
            var plain = Outer(zipName, zip, signature);
            (file, frames) = Encrypt(header, prefix, encKey, plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encKey);
            CryptographicOperations.ZeroMemory(macKey);
        }

        var now = clock.UtcNow;
        var row = new ExportProtection
        {
            Id = Ids.New(), ExportRefKind = refKind, ExportRefId = refId, Algorithm = R7Values.Algorithm, Kdf = passphrase is null ? R7Values.KdfNone : R7Values.KdfPbkdf2,
            Mac = R7Values.Mac, ManifestSha256 = Convert.ToHexStringLower(SHA256.HashData(manifest)), KeySource = passphrase is null ? R7Values.SourceKey : R7Values.SourcePassphrase,
            FrameCount = frames, AppliedBy = actor.ActorId, AppliedAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ExportR7Events.ProtectionApplied, "export_protection", row.Id, null, new
        {
            export_ref_kind = row.ExportRefKind, export_ref_id = row.ExportRefId, algorithm = row.Algorithm, kdf = row.Kdf, mac = row.Mac, key_source = row.KeySource,
            frame_count = row.FrameCount, manifest_sha256 = row.ManifestSha256,
        }), ct);
        var baseName = zipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? zipName[..^4] : zipName;
        return new ProtectedExport(file, signature, baseName + ".wwenc");
    }

    /// <summary>The bytes of the root manifest.json of a ZIP, or null.</summary>
    private static byte[]? ManifestOf(byte[] zip)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var entry = archive.GetEntry("manifest.json");
            if (entry is null) return null;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The outer container: the stored export ZIP (as stored, no recompression) and manifest.sig.</summary>
    private static byte[] Outer(string zipName, byte[] zip, string signature)
    {
        using var ms = new MemoryStream();
        using (var outer = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var name = zipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? zipName : zipName + ".zip";
            using (var s = outer.CreateEntry(name, CompressionLevel.NoCompression).Open()) s.Write(zip);
            using (var s = outer.CreateEntry("manifest.sig", CompressionLevel.NoCompression).Open()) s.Write(Encoding.ASCII.GetBytes(signature));
        }

        return ms.ToArray();
    }

    /// <summary>Frames the plaintext (T4); answers the file and the number of frames.</summary>
    public static (byte[] File, int Frames) Encrypt(byte[] header, byte[] prefix, byte[] encKey, byte[] plain)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(plain);
        var frames = plain.Length / FrameSize + 1; // an exact multiple ends with an empty final frame
        var headerHash = SHA256.HashData(header);
        var output = new byte[header.Length + plain.Length + frames * TagBytes];
        header.CopyTo(output, 0);
        using var aes = new AesGcm(encKey, TagBytes);
        var nonce = new byte[12];
        var aad = new byte[32 + 4 + 1];
        headerHash.CopyTo(aad, 0);
        prefix.CopyTo(nonce, 0);
        var pos = header.Length;
        for (var i = 0; i < frames; i++)
        {
            var start = i * FrameSize;
            var length = Math.Min(FrameSize, plain.Length - start);
            BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)i);
            BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(32), (uint)i);
            aad[36] = (byte)(i == frames - 1 ? 1 : 0);
            aes.Encrypt(nonce, plain.AsSpan(start, length), output.AsSpan(pos, length), output.AsSpan(pos + length, TagBytes), aad);
            pos += length + TagBytes;
        }

        return (output, frames);
    }
}
