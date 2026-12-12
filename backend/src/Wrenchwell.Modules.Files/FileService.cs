using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Files;

public sealed class FileStoreOptions
{
    public const string Section = "Files";

    /// <summary>Root folder of the file volume (required; no default path).</summary>
    public string? Root { get; set; }
}

/// <summary>
/// Local data-volume store (A17): one file per key at Root/{key}. A key must start with an organization id and may
/// only hold letters, digits, dot, dash and underscore segments; the resolved path must stay under Root. A put never
/// overwrites (CreateNew); DeleteAsync removes one key's bytes and is called only by FileService.RemoveClearedContentAsync (FR-R7-1).
/// </summary>
public sealed class LocalFileStore(Microsoft.Extensions.Options.IOptions<FileStoreOptions> options) : IFileStore
{
    private string Root => options.Value.Root ?? throw new InvalidOperationException("Setting Files:Root (WW_Files__Root) is required.");

    public async Task PutAsync(string key, byte[] content, CancellationToken ct = default)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await fs.WriteAsync(content, ct);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct = default)
    {
        var path = PathOf(key);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(File.Exists(PathOf(key)));

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        var path = PathOf(key); // the same key checks: an organization id first, never outside Root
        if (!File.Exists(path)) return Task.FromResult(false);
        File.Delete(path);
        return Task.FromResult(true);
    }

    /// <summary>The file path of a key; throws for a key that does not start with an organization id or would leave Root.
    /// Run 18 R2 (F1963): the key rule is the shared <see cref="StorageKey"/> (the same for every provider); the path check stays here.</summary>
    public string PathOf(string key)
    {
        StorageKey.Validate(key);
        var parts = key.Split('/');
        var root = Path.GetFullPath(Root);
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A file key must stay inside the file volume.", nameof(key));
        }

        return full;
    }
}

/// <summary>
/// Files over <see cref="IFileStore"/>: key {org_id}/{yyyy}/{mm}/{file_id}; the app.file_object row carries the name,
/// type, size and SHA-256. Never deletes a row; the only byte removal is RemoveClearedContentAsync (FR-R7-1: expired queued report
/// exports, stamped content_cleared_at first). User uploads are checked against the upload rules before anything is written.
/// </summary>
public sealed class FileService(AppDbContext db, IFileStore store, RuleLookup rules, ITenantLimits limits, IClock clock,
    Microsoft.Extensions.Logging.ILogger<FileService> log) : IFileService
{
    /// <summary>The file name extensions each content type may carry (fn-ast-documents). Which types are allowed at all is rule data.</summary>
    private static readonly Dictionary<string, string[]> ExtensionsByType = new(StringComparer.Ordinal)
    {
        ["application/pdf"] = [".pdf"],
        ["image/png"] = [".png"],
        ["image/jpeg"] = [".jpg", ".jpeg"],
        ["text/csv"] = [".csv"],
        ["text/plain"] = [".txt"],
    };

    private static readonly string[] Markup = ["<html", "<script", "<!doctype", "<svg", "<body", "<iframe", "<head", "<?xml", "<meta", "<object", "<embed"];

    public async Task<StoredFile> StoreAsync(string originalName, string contentType, byte[] content, string? attachedToType, Guid? attachedToId, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var id = Ids.New();
        var now = clock.UtcNow;
        var key = $"{orgId}/{now:yyyy}/{now:MM}/{id}";
        await store.PutAsync(key, content, ct);
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        db.Add(new FileObject
        {
            OrgId = orgId, Id = id, OriginalName = originalName, ContentType = contentType, SizeBytes = content.LongLength, Sha256 = sha,
            StorageKey = key, AttachedToType = attachedToType, AttachedToId = attachedToId,
        });
        await db.SaveChangesAsync(ct);
        return new StoredFile(id, originalName, contentType, content.LongLength, sha);
    }

    public async Task<(StoredFile File, byte[] Content)?> ReadAsync(Guid fileId, CancellationToken ct = default)
    {
        var f = await db.Set<FileObject>().SingleOrDefaultAsync(x => x.Id == fileId && x.Status == "stored", ct);
        if (f is null || FileScan.IsHeld(f.ScanStatus)) return null; // CSE-1 (F143): held bytes are never served, by any route
        var bytes = await store.GetAsync(f.StorageKey, ct);
        if (bytes is null) return null;
        return (new StoredFile(f.Id, f.OriginalName, f.ContentType, f.SizeBytes, f.Sha256), bytes);
    }

    public async Task<bool> ClearContentAsync(Guid fileId, string attachedToType, CancellationToken ct = default)
    {
        // the caller's tenant scope (RLS): another organization's file is unknown here; only files of the named kind (CSE-FR3-8)
        var stamped = await db.Database.ExecuteSqlAsync(
            $"UPDATE app.file_object SET content_cleared_at = {clock.UtcNow}, row_version = row_version + 1 WHERE id = {fileId} AND attached_to_type = {attachedToType} AND content_cleared_at IS NULL", ct);
        return stamped > 0;
    }

    public async Task<int> ClearContentAsync(IReadOnlyCollection<Guid> fileIds, string attachedToType, CancellationToken ct = default)
    {
        if (fileIds.Count == 0) return 0;
        var ids = fileIds.ToArray();
        // review item 4: one set-based UPDATE for the sweep's batch (the caller's tenant scope, RLS; only files of the named kind)
        return await db.Database.ExecuteSqlAsync(
            $"UPDATE app.file_object SET content_cleared_at = {clock.UtcNow}, row_version = row_version + 1 WHERE id = ANY({ids}) AND attached_to_type = {attachedToType} AND content_cleared_at IS NULL", ct);
    }

    public async Task<int> RemoveClearedContentAsync(string attachedToType, CancellationToken ct = default)
    {
        // review item 4: stamped (committed by the sweep's own unit of work) and not yet removed, OLDEST stamp first, so a failed delete is
        // tried again first and a row whose bytes are gone is never selected again (content_removed_at, M083)
        var due = await db.Database.SqlQuery<RemovalRow>($"""
            SELECT id AS "Id", storage_key AS "StorageKey" FROM app.file_object
            WHERE attached_to_type = {attachedToType} AND content_cleared_at IS NOT NULL AND content_removed_at IS NULL
            ORDER BY content_cleared_at, id
            LIMIT 200
            """).ToListAsync(ct);
        var gone = new List<Guid>();
        foreach (var row in due)
        {
            try
            {
                await store.DeleteAsync(row.StorageKey, ct); // false = already absent: gone all the same
                gone.Add(row.Id);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // item C: one poison row never stops or rolls back the batch; it stays unstamped and is tried again first next time
                log.LogWarning("Removing the cleared content of file {FileId} failed ({ErrorType}); it is tried again by the next sweep", row.Id, e.GetType().Name);
            }
        }

        if (gone.Count == 0) return 0;
        var ids = gone.ToArray();
        // item C: ONE set-based stamp for the ids whose bytes are gone
        return await db.Database.ExecuteSqlAsync(
            $"UPDATE app.file_object SET content_removed_at = {clock.UtcNow}, row_version = row_version + 1 WHERE id = ANY({ids}) AND content_removed_at IS NULL", ct);
    }

    private sealed class RemovalRow
    {
        public Guid Id { get; set; }

        public string StorageKey { get; set; } = string.Empty;
    }

    public async Task<UploadRules> UploadRulesAsync(CancellationToken ct = default)
    {
        var types = await rules.GetAsync(RuleSets.Operational, "file.allowed_content_types", null, ct);
        var max = await rules.GetAsync(RuleSets.Operational, "file.max_bytes", null, ct);
        var allowed = JsonSerializer.Deserialize<List<string>>(types.Json ?? "[]")!.Select(t => t.Trim().ToLowerInvariant()).Where(ExtensionsByType.ContainsKey).ToList();
        return new UploadRules(allowed, allowed.SelectMany(t => ExtensionsByType[t]).ToList(), (long)(max.Number ?? 0m), max.Citation ?? types.Citation ?? string.Empty);
    }

    public async Task<StoredFile> StoreUploadAsync(FileUpload upload, string attachedToType, Guid attachedToId, string field = "file", CancellationToken ct = default)
    {
        var r = await UploadRulesAsync(ct);
        var name = SanitizeName(upload.FileName);
        var type = (upload.ContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (name is null) throw new ValidationException(field, "Choose a file to upload.");
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!r.ContentTypes.Contains(type) || !ExtensionsByType[type].Contains(ext))
        {
            throw new ValidationException(field, $"This file type is not accepted. Allowed: {string.Join(", ", r.Extensions.Select(e => e.TrimStart('.').ToUpperInvariant()))}.");
        }

        // read at most one chunk past the limit: an oversized upload is refused without holding all of it
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await upload.Content.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > r.MaxBytes) throw new ValidationException(field, $"The file is too large. The limit is {Megabytes(r.MaxBytes)}.");
        }

        var bytes = buffer.ToArray();
        if (bytes.Length == 0) throw new ValidationException(field, "The file is empty.");
        if (ContentProblem(type, bytes) is { } problem) throw new ValidationException(field, problem);
        await limits.EnsureWithinAsync(LimitKinds.FileStorageBytes, bytes.LongLength, ct);
        return await StoreAsync(name, type, bytes, attachedToType, attachedToId, ct);
    }

    /// <summary>The file name without any path, control or reserved characters, at most 255 characters with its extension kept.</summary>
    public static string? SanitizeName(string? raw)
    {
        var name = (raw ?? string.Empty).Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsWhiteSpace(ch)) sb.Append(' ');
            else if (!char.IsControl(ch) && !"<>:\"|?*".Contains(ch)) sb.Append(ch);
        }

        var clean = Regex.Replace(sb.ToString(), " {2,}", " ").Trim().Trim('.').Trim();
        if (clean.Length == 0) return null;
        if (clean.Length > 255)
        {
            var ext = Path.GetExtension(clean);
            clean = clean[..(255 - ext.Length)] + ext;
        }

        return clean;
    }

    /// <summary>Null when the bytes are what the type says; otherwise the reason (executables and web pages are never accepted).</summary>
    public static string? ContentProblem(string type, byte[] b)
    {
        bool Starts(params byte[] sig) => b.Length >= sig.Length && b.AsSpan(0, sig.Length).SequenceEqual(sig);
        if (Starts((byte)'M', (byte)'Z') || Starts(0x7F, (byte)'E', (byte)'L', (byte)'F') || Starts((byte)'#', (byte)'!')) return "Executable files are not accepted.";
        switch (type)
        {
            case "application/pdf":
                return Starts((byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-') ? null : "The file is not a PDF document.";
            case "image/png":
                return Starts(0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A) ? null : "The file is not a PNG image.";
            case "image/jpeg":
                return Starts(0xFF, 0xD8, 0xFF) ? null : "The file is not a JPEG image.";
            case "text/plain":
            case "text/csv":
                if (b.Contains((byte)0)) return "The file is not a text file.";
                string text;
                try
                {
                    text = new UTF8Encoding(false, true).GetString(b);
                }
                catch (DecoderFallbackException)
                {
                    return "The file is not UTF-8 text.";
                }

                var head = text.TrimStart('﻿', ' ', '\r', '\n', '\t');
                head = head[..Math.Min(head.Length, 2048)];
                return head.StartsWith('<') && Markup.Any(m => head.Contains(m, StringComparison.OrdinalIgnoreCase)) ? "Web pages and markup files are not accepted." : null;
            default:
                return "This file type is not accepted.";
        }
    }

    private static string Megabytes(long bytes) =>
        bytes % (1024 * 1024) == 0 ? $"{bytes / (1024 * 1024)} MB" : $"{Math.Round(bytes / 1048576m, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} MB";
}
