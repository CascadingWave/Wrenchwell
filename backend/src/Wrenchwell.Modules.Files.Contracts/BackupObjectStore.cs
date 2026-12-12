namespace Wrenchwell.Modules.Files.Contracts;

/// <summary>
/// Run 18 R2 (E1b C4, F1966): the backup container or bucket of a cloud storage provider (separate from the files container). A backup
/// is a folder written by scripts/ops/backup; each of its files is one object under "{folder}/{file}". Put never overwrites.
/// Local installations keep backups in the backup folder (no object store).
/// </summary>
public interface IBackupObjectStore
{
    /// <summary>Writes one object; throws <see cref="InvalidOperationException"/> when the key already exists (write-once).</summary>
    Task PutBackupAsync(string key, Stream content, CancellationToken ct = default);

    /// <summary>Opens one object for reading; null when it does not exist.</summary>
    Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default);

    /// <summary>Every key that starts with the prefix ("{folder}/"), in ordinal order.</summary>
    Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default);
}
