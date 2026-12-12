namespace Wrenchwell.Modules.Files.Contracts;

public sealed record StoredFile(Guid Id, string OriginalName, string ContentType, long SizeBytes, string Sha256);

/// <summary>
/// The byte store behind every file (A17): put, get and exists by key. A key always starts with the organization id
/// ("{org_id}/..."), so paths and cache keys include the organization (LDM L33). A put never overwrites an existing key
/// (a correction is a new object). Nothing deletes except <see cref="DeleteAsync"/>, which only the expired report export sweep calls
/// (Run 7 fix round 3 FR-R7-1, through IFileService.ClearContentAsync). S1 ships the local data-volume implementation;
/// another store (object storage) can replace it without touching any module.
/// </summary>
public interface IFileStore
{
    Task PutAsync(string key, byte[] content, CancellationToken ct = default);

    /// <summary>The bytes under <paramref name="key"/>, or null when nothing is stored there.</summary>
    Task<byte[]?> GetAsync(string key, CancellationToken ct = default);

    Task<bool> ExistsAsync(string key, CancellationToken ct = default);

    /// <summary>Run 7 fix round 3 FR-R7-1: removes the bytes under <paramref name="key"/> (true when something was removed). Only for content clearing.</summary>
    Task<bool> DeleteAsync(string key, CancellationToken ct = default);
}

/// <summary>A user upload as received: the client's file name and declared content type, and the bytes as a stream.</summary>
public sealed record FileUpload(string? FileName, string? ContentType, Stream Content);

/// <summary>What the upload rules allow (rule data platform.operational_defaults, the organization's own version first).</summary>
public sealed record UploadRules(IReadOnlyList<string> ContentTypes, IReadOnlyList<string> Extensions, long MaxBytes, string Citation);

/// <summary>
/// File storage behind IFileStore (A17): bytes under a key that starts with the organization id; the row
/// (app.file_object) carries name, type, size and SHA-256. System-produced files (exports) use StoreAsync directly;
/// user uploads go through StoreUploadAsync, which applies the upload rules first and stores nothing when refused.
/// </summary>
public interface IFileService
{
    Task<StoredFile> StoreAsync(string originalName, string contentType, byte[] content, string? attachedToType, Guid? attachedToId, CancellationToken ct = default);

    Task<(StoredFile File, byte[] Content)?> ReadAsync(Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// A user upload (AST-19 S1/S3, fn-ast-documents): content type on the allow-list, extension matching the type,
    /// content matching the type (no executable or web page under a document type), size within the limit and the
    /// organization's storage limit, file name sanitised, SHA-256 recorded. A refusal is a validation error on
    /// <paramref name="field"/> naming the reason; nothing is written.
    /// </summary>
    Task<StoredFile> StoreUploadAsync(FileUpload upload, string attachedToType, Guid attachedToId, string field = "file", CancellationToken ct = default);

    Task<UploadRules> UploadRulesAsync(CancellationToken ct = default);

    /// <summary>
    /// Run 7 fix round 3 FR-R7-1 (two phases after CSE-FR3-6): STAMPS app.file_object.content_cleared_at (set once, M082) of a file attached
    /// to <paramref name="attachedToType"/> (CSE-FR3-8: only that kind) in the caller's unit of work; the bytes go later, after that unit of
    /// work committed (<see cref="RemoveClearedContentAsync"/>). The row, its metadata and its audit stay. False when the file is unknown,
    /// of another kind or already stamped. Called only by the expired report export sweep, which checks retention and holds first.
    /// </summary>
    Task<bool> ClearContentAsync(Guid fileId, string attachedToType, CancellationToken ct = default);

    /// <summary>
    /// Review item 4: the same stamp for many files in ONE statement (the sweep's batch); answers how many were stamped. The default runs
    /// the single form per file (test doubles); the file service overrides it with one set-based UPDATE.
    /// </summary>
    async Task<int> ClearContentAsync(IReadOnlyCollection<Guid> fileIds, string attachedToType, CancellationToken ct = default)
    {
        var stamped = 0;
        foreach (var id in fileIds)
        {
            if (await ClearContentAsync(id, attachedToType, ct)) stamped++;
        }

        return stamped;
    }

    /// <summary>
    /// Run 7 fix round 3 FR-R7-1 (review item 4): removes from the store the bytes of files of <paramref name="attachedToType"/> whose
    /// content_cleared_at is set (stamped and committed) and whose content_removed_at is not (M083), OLDEST stamp first, at most 200 per call,
    /// and stamps content_removed_at once the bytes are gone (or were already absent). A failed delete is logged, left unstamped and tried
    /// again first by the next call. Answers how many were stamped removed.
    /// </summary>
    Task<int> RemoveClearedContentAsync(string attachedToType, CancellationToken ct = default);
}
