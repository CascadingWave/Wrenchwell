using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 15 R3 (REC-36, REC-37; fork F1624): the signatures of pack records for an inspection copy. Each row's live result is R1's one classifier
/// (SignatureVerifier.Classify over the RecordSignatureLive input that RecordSignatureService.VerifyAsync builds: the stored schema's builder,
/// the subject key, the locked-status rule); stored_hash_ok says whether the stored content still hashes to record_hash. Read set-based (one
/// query per table per 500 records), under the caller's tenant scope (RLS); no audit row (a copy is not a verify request). The caller decides
/// which records the requester may read.
/// </summary>
public sealed class SignatureCopyService(AppDbContext db) : ISignatureCopy
{
    private const int Chunk = 500;

    public async Task<IReadOnlyList<SignatureCopyRow>> ForRecordsAsync(IReadOnlyCollection<Guid> packRecordIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packRecordIds);
        var result = new List<SignatureCopyRow>();
        foreach (var chunk in packRecordIds.Distinct().Chunk(Chunk))
        {
            var ids = chunk.ToList();
            var sigs = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId != null && ids.Contains(s.PackRecordId.Value)).ToListAsync(ct);
            if (sigs.Count == 0) continue;
            var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
            var typeIds = rows.Values.Select(r => r.RecordTypeId).Distinct().ToList();
            var types = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var entries = (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => ids.Contains(e.PackRecordId) && !e.PostLock).ToListAsync(ct))
                .GroupBy(e => e.PackRecordId).ToDictionary(g => g.Key, g => (IReadOnlyList<PackRecordEntry>)[.. g.OrderBy(e => e.Seq)]);
            var entryIds = sigs.Where(s => s.EntryId != null).Select(s => s.EntryId!.Value).Distinct().ToList();
            var signedEntries = entryIds.Count == 0
                ? new Dictionary<Guid, PackRecordEntry>()
                : await db.Set<PackRecordEntry>().AsNoTracking().Where(e => entryIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
            foreach (var s in sigs)
            {
                var recordId = s.PackRecordId!.Value;
                string live;
                if (rows.TryGetValue(recordId, out var row) && types.TryGetValue(row.RecordTypeId, out var type))
                {
                    var input = s.EntryId is { } eid
                        ? RecordSignatureLive.ForEntryOf(row, type, signedEntries.GetValueOrDefault(eid)) // R1+R2 review fix (item 5): stored-only when unreadable
                        : RecordSignatureLive.ForPackRecord(row, type, entries.GetValueOrDefault(recordId) ?? []);
                    live = SignatureVerifier.Classify(input.Input(s));
                }
                else
                {
                    live = SignatureVerifier.Classify(new SignatureVerifyInput(s.SignedContent, s.RecordHash, Guid.Empty, null, null, null, SignaturePolicy.RecordHash));
                }

                result.Add(new SignatureCopyRow(s.Id, recordId, s.SignerUserId, s.SignerNamePrinted, s.Meaning, s.SignedAt, s.Level, s.HashAlg, s.RecordVersion,
                    StoredHashOk(s), live, s.SignedContent));
            }
        }

        return [.. result.OrderBy(r => r.SignedAt).ThenBy(r => r.SignatureId)];
    }

    /// <summary>The stored content parses and hashes (the signing hash) to the stored record_hash.</summary>
    private static bool StoredHashOk(RecordSignature s)
    {
        if (s.SignedContent is null) return false;
        try
        {
            using var doc = JsonDocument.Parse(s.SignedContent);
            return SignaturePolicy.RecordHash(doc.RootElement).AsSpan().SequenceEqual(s.RecordHash);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
