using System.Formats.Tar;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 18 R2 (E1b C4, F1966, RS retention): operator commands behind Wrenchwell.Tools files-archive, files-restore, backup-put and
/// backup-get. Every stored file goes through IFileStore (whatever the provider), with its SHA-256 checked against app.file_object on the
/// way out and on the way in; nothing is ever overwritten. Backups go to the provider's separate write-once backup container or bucket.
/// Messages name keys and files only, never a setting value or secret.
/// </summary>
public static class StorageMaintenance
{
    /// <summary>
    /// Writes every stored file of every organization into one tar (entry name = storage key); returns the count. A row whose object is
    /// missing is reported in "{tarPath}.missing.txt" (never hidden, never fatal, like backup.sh missing-files.txt); an object whose bytes
    /// differ from its row's SHA-256 stops the archive with the key named. Content cleared by retention is not archived.
    /// </summary>
    public static async Task<int> ArchiveFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
    {
        var store = sp.GetRequiredService<IFileStore>();
        var rows = new List<(string Key, string Sha256)>();
        foreach (var org in await OrganizationsAsync(sp, ct))
        {
            rows.AddRange(await sp.GetRequiredService<IUnitOfWork>().RunAsync(org, async s =>
                (await s.GetRequiredService<AppDbContext>().Set<FileObject>().AsNoTracking().Where(f => f.ContentClearedAt == null)
                    .OrderBy(f => f.StorageKey).Select(f => new { f.StorageKey, f.Sha256 }).ToListAsync(ct))
                .Select(f => (f.StorageKey, f.Sha256)).ToList(), ct));
        }

        var missing = new List<string>();
        var count = 0;
        // code review (CR1-10): the tar is written beside the target and moved into place only when complete, so a failed archive leaves
        // no partial tar at the --out path (and an existing file there is never overwritten)
        if (File.Exists(tarPath)) throw new IOException($"{tarPath} already exists; choose a new --out path.");
        // review fix round 2 (E): the missing-object list goes beside the tar, so its path must be free too before anything is written
        if (File.Exists(tarPath + ".missing.txt")) throw new IOException($"{tarPath}.missing.txt already exists; choose a new --out path.");
        var partial = $"{tarPath}.{Guid.NewGuid():N}.partial"; // one per run (CR2-9): two runs never share it
        try
        {
            await WriteArchiveAsync(partial);
            File.Move(partial, tarPath, overwrite: false);
        }
        catch
        {
            // the archive's own error is what the operator sees (CR2-9): a failed delete of the partial file never replaces it
            try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        // review fix O9b: the missing list is written beside it and moved into place, never left half written, never overwriting a file
        var missingPath = tarPath + ".missing.txt";
        var missingPartial = $"{missingPath}.{Guid.NewGuid():N}.partial";
        try
        {
            await File.WriteAllLinesAsync(missingPartial, missing, ct);
            File.Move(missingPartial, missingPath, overwrite: false);
        }
        catch
        {
            try { File.Delete(missingPartial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        return count;

        async Task WriteArchiveAsync(string path)
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            await using (var tar = new TarWriter(file, TarEntryFormat.Pax, leaveOpen: false))
            {
                foreach (var (key, sha) in rows)
                {
                    var bytes = await store.GetAsync(key, ct);
                    if (bytes is null)
                    {
                        missing.Add(key);
                        continue;
                    }

                    if (!string.Equals(Hex(bytes), sha, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Stored file {key} does not match its SHA-256; the archive was stopped.");
                    }

                    await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, key) { DataStream = new MemoryStream(bytes, writable: false) }, ct);
                    count++;
                }
            }
        }
    }

    /// <summary>
    /// Puts every entry of a files-archive tar back through IFileStore. An entry with an invalid key, a key no file row names, or bytes
    /// that differ from the row's SHA-256 is refused (nothing of it is written); an existing identical object is skipped; an existing
    /// different object is refused (never overwritten). Every other entry is written; then refused entries stop the command with their keys.
    /// </summary>
    public static async Task<(int Written, int Skipped)> RestoreFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
    {
        var store = sp.GetRequiredService<IFileStore>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var (written, skipped) = (0, 0);
        var refused = new List<string>();
        await using (var file = File.OpenRead(tarPath))
        await using (var tar = new TarReader(file))
        {
            while (await tar.GetNextEntryAsync(copyData: true, ct) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                // Gate 4 (CSE-C-2): a Local backup's files.tar names its entries "./{org}/..." (tar -C dir -cf - .)
                var key = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
                if (key.Length == 0 || key == ".") continue;
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    if (entry.DataStream is not null) await entry.DataStream.CopyToAsync(ms, ct);
                    bytes = ms.ToArray();
                }

                if (!StorageKey.IsValid(key))
                {
                    refused.Add($"{key} (not a file key)");
                    continue;
                }

                var org = Guid.ParseExact(key.Split('/')[0], "D");
                string? sha;
                bool cleared;
                try
                {
                    var row = await uow.RunAsync(org, s => s.GetRequiredService<AppDbContext>().Set<FileObject>().AsNoTracking()
                        .Where(f => f.StorageKey == key).Select(f => new { f.Sha256, f.ContentClearedAt }).SingleOrDefaultAsync(ct), ct);
                    (sha, cleared) = (row?.Sha256, row?.ContentClearedAt is not null);
                }
                catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or Npgsql.NpgsqlException)
                {
                    // review fix round 2 (F): a database error is its own refusal, never reported as a missing file row
                    refused.Add($"{key} (could not be checked against the database: {ex.GetType().Name})");
                    continue;
                }

                if (sha is null)
                {
                    refused.Add($"{key} (no file row)");
                    continue;
                }

                // Gate 4 (CSE-C-1, retention): content cleared by retention is never written back, whatever an older backup holds
                if (cleared)
                {
                    refused.Add($"{key} (content cleared by retention; never restored)");
                    continue;
                }

                if (!string.Equals(Hex(bytes), sha, StringComparison.OrdinalIgnoreCase))
                {
                    refused.Add($"{key} (SHA-256 differs from its row)");
                    continue;
                }

                if (await store.ExistsAsync(key, ct))
                {
                    var existing = await store.GetAsync(key, ct);
                    if (existing is not null && string.Equals(Hex(existing), sha, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                    }
                    else
                    {
                        refused.Add($"{key} (a different object exists; never overwritten)");
                    }

                    continue;
                }

                await store.PutAsync(key, bytes, ct);
                written++;
            }
        }

        if (refused.Count > 0)
        {
            throw new InvalidDataException($"files-restore wrote {written}, skipped {skipped} and refused {refused.Count}: {string.Join("; ", refused.Take(50))}");
        }

        return (written, skipped);
    }

    /// <summary>Copies a finished backup folder (it must hold SHA256SUMS and no INCOMPLETE marker) to the backup container as "{folder name}/{file}"; returns the object count.</summary>
    public static async Task<int> PutBackupAsync(IServiceProvider sp, string folder, CancellationToken ct = default)
    {
        var store = BackupStore(sp);
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(full)) throw new InvalidOperationException("The backup folder does not exist.");
        if (!File.Exists(Path.Combine(full, "SHA256SUMS"))) throw new InvalidOperationException("The backup folder has no SHA256SUMS; only a finished backup is copied.");
        if (File.Exists(Path.Combine(full, "INCOMPLETE"))) throw new InvalidOperationException("The backup folder is marked INCOMPLETE.");
        var name = Path.GetFileName(full);
        var count = 0;
        // review fix O4: SHA256SUMS goes LAST (its presence marks a complete copy); a rerun after a partial failure skips an object that is
        // already there with the same SHA-256 and still refuses a different one (write-once)
        // a backup whose SHA256SUMS is already stored is complete: write-once, refused as before (FX18-16 AC4)
        await using (var done = await store.OpenBackupAsync($"{name}/SHA256SUMS", ct))
        {
            if (done is not null) throw new InvalidOperationException($"The backup {name} is already in the backup container (complete); it is never overwritten.");
        }

        var files = Directory.GetFiles(full).OrderBy(p => Path.GetFileName(p) == "SHA256SUMS" ? 1 : 0).ThenBy(p => p, StringComparer.Ordinal).ToList();
        foreach (var path in files)
        {
            var key = $"{name}/{Path.GetFileName(path)}";
            StorageKey.ValidateBackup(key);
            await using (var existing = await store.OpenBackupAsync(key, ct))
            {
                if (existing is not null)
                {
                    var stored = Convert.ToHexStringLower(await SHA256.HashDataAsync(existing, ct));
                    if (!string.Equals(stored, await HexOfFileAsync(path, ct), StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException($"Backup object {key} already exists with different content; it is never overwritten.");
                    }

                    count++;
                    continue;
                }
            }

            await using var content = File.OpenRead(path);
            await store.PutBackupAsync(key, content, ct);
            count++;
        }

        return count;
    }

    /// <summary>Copies a backup back from the backup container into a new folder "{toParent}/{name}" and checks it against its SHA256SUMS; returns the file count.</summary>
    public static async Task<int> GetBackupAsync(IServiceProvider sp, string name, string toParent, CancellationToken ct = default)
    {
        var store = BackupStore(sp);
        StorageKey.ValidateBackup($"{name}/SHA256SUMS");
        var keys = await store.ListBackupKeysAsync(name + "/", ct);
        if (keys.Count == 0) throw new InvalidOperationException($"No backup named {name} in the backup container.");
        var final = Path.Combine(Path.GetFullPath(toParent), name);
        if (Directory.Exists(final) || File.Exists(final)) throw new InvalidOperationException($"{final} already exists.");
        // review fix O5: copied into a .partial sibling and renamed only after the SHA256SUMS check, so a failure leaves no backup folder
        var target = $"{final}.{Guid.NewGuid():N}.partial";
        Directory.CreateDirectory(target);
        try
        {
            foreach (var key in keys)
            {
                var fileName = key[(name.Length + 1)..];
                if (fileName.Contains('/', StringComparison.Ordinal)) continue; // a backup folder is flat
                await using var source = await store.OpenBackupAsync(key, ct) ?? throw new InvalidOperationException($"Backup object {key} disappeared.");
                await using var dest = new FileStream(Path.Combine(target, fileName), FileMode.CreateNew, FileAccess.Write);
                await source.CopyToAsync(dest, ct);
            }

            var sums = Path.Combine(target, "SHA256SUMS");
            if (!File.Exists(sums)) throw new InvalidDataException("The copied backup has no SHA256SUMS.");
            // Gate 4 (CSE-C-6): every line parses, every name is a plain file name of this folder, and every copied file is listed
            var listed = new HashSet<string>(StringComparer.Ordinal) { "SHA256SUMS" };
            foreach (var line in await File.ReadAllLinesAsync(sums, ct))
            {
                if (line.Length == 0) continue;
                var parts = line.Split("  ", 2, StringSplitOptions.None);
                var listedName = parts.Length == 2 ? parts[1].Trim().TrimStart('*') : string.Empty;
                if (parts.Length != 2 || !System.Text.RegularExpressions.Regex.IsMatch(parts[0].Trim(), "^[0-9A-Fa-f]{64}$")
                    || listedName.Length == 0 || listedName is "." or ".." || !System.Text.RegularExpressions.Regex.IsMatch(listedName, "^[A-Za-z0-9._-]+$"))
                {
                    var shown = listedName.Length > 100 ? listedName[..100] : listedName;
                    throw new InvalidDataException($"SHA256SUMS has a line that is not '<sha256>  <file name in this folder>' (name '{shown}').");
                }

                var path = Path.Combine(target, listedName);
                if (!File.Exists(path) || !string.Equals(await HexOfFileAsync(path, ct), parts[0].Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Backup file {listedName} does not match SHA256SUMS.");
                }

                listed.Add(listedName);
            }

            var unlisted = Directory.GetFiles(target).Select(Path.GetFileName).Where(n => !listed.Contains(n!)).ToList();
            if (unlisted.Count > 0) throw new InvalidDataException($"Backup files not listed in SHA256SUMS: {string.Join(", ", unlisted)}.");

            var copied = Directory.GetFiles(target).Length;
            Directory.Move(target, final);
            return copied;
        }
        catch
        {
            try { Directory.Delete(target, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static IBackupObjectStore BackupStore(IServiceProvider sp) =>
        sp.GetService<IBackupObjectStore>() ?? throw new InvalidOperationException("Storage:Provider Local keeps backups in the backup folder (no backup container); set AzureBlob or S3.");

    private static async Task<List<Guid>> OrganizationsAsync(IServiceProvider sp, CancellationToken ct)
    {
        using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using (db.UnscopedRegistryRead())
        {
            return await db.Set<Organization>().AsNoTracking().OrderBy(o => o.Id).Select(o => o.Id).ToListAsync(ct);
        }
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Gate 4 (CSE-C-4): a file's SHA-256 read as a stream (a database dump can be larger than memory).</summary>
    private static async Task<string> HexOfFileAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
    }
}
