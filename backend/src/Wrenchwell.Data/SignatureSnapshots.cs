using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R1 (REC-02, REC-05; spec Pack D R1 4.4; M264): the two snapshots every signature insert writes. The content version is never input:
/// for a pack-owned record type it is the in-force content version of the owning pack at the record's site (<see cref="PackContentPins"/>);
/// for a core subject (work orders, certifications, permits) it is the in-force version of the regulated records pack at the site while that
/// pack is on there, else null (RC13). The meaning label is the label of the "Signature meaning" list value read in the signing request
/// (the code itself when the list has no such value), bounded to the column's 1 to 200 characters.
/// </summary>
public static class SignatureSnapshots
{
    public const string RegulatedRecordsPack = "regulated_records";
    public const string SignatureMeaningList = "signature meaning";

    /// <summary>The content version of <paramref name="packCode"/> in force at the site (null when the pack has no content in force).</summary>
    public static async Task<Guid?> PackVersionAsync(AppDbContext db, string? packCode, Guid? siteId, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrEmpty(packCode)) return null;
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is not { } id) return null;
        return (await PackContentPins.InForceVersionAsync(db, id, siteId, ct, now))?.Id;
    }

    /// <summary>The content version of a core subject: the regulated records pack's version in force at the site while the pack is on there (<paramref name="packOn"/>), else null.</summary>
    public static Task<Guid?> CoreVersionAsync(AppDbContext db, Guid? siteId, bool packOn, DateTimeOffset now, CancellationToken ct) =>
        packOn ? PackVersionAsync(db, RegulatedRecordsPack, siteId, now, ct) : Task.FromResult<Guid?>(null);

    /// <summary>
    /// Run 15 R1 (REC-09, PD6): the signing_statements array of the regulated records content in force at the site while the pack is on there
    /// (null when off or absent); <c>SigningStatementResolver</c> picks the statement (a placeholder is never shown).
    /// </summary>
    public static async Task<System.Text.Json.JsonElement?> SigningStatementsAsync(AppDbContext db, Guid? siteId, bool packOn, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!packOn) return null;
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == RegulatedRecordsPack).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is not { } id || await PackContentPins.InForceContentAsync(db, id, siteId, ct, now) is not { } text) return null;
        return SigningStatementsOf(text);
    }

    /// <summary>
    /// The signing_statements array of a content text, else null. Run 15 G4 (CR2-5): a malformed content text carries no statement (null, as
    /// CalibrationProfileReads and FlagConfigFallback read it), never an exception. A null statement is only what the signing screen shows (the
    /// policy views of RecordSigning and SignatureService, the same as a placeholder statement); no signing path requires a statement, so this
    /// changes no refusal and lets no signature through that was refused before.
    /// </summary>
    public static System.Text.Json.JsonElement? SigningStatementsOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        System.Text.Json.JsonDocument doc;
        try
        {
            doc = System.Text.Json.JsonDocument.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        using (doc)
        {
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("signing_statements", out var a)
                && a.ValueKind == System.Text.Json.JsonValueKind.Array ? a.Clone() : null;
        }
    }

    /// <summary>The label of the Signature meaning value <paramref name="code"/> (case-insensitive, active or not), else the code; null for no code.</summary>
    public static async Task<string?> MeaningLabelAsync(AppDbContext db, string? code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var c = code?.Trim();
        if (string.IsNullOrEmpty(c)) return null;
        var lower = c.ToLowerInvariant();
        var label = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                           join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                           where l.NameNormalized == SignatureMeaningList && v.Code.ToLower() == lower
                           orderby v.Active descending
                           select v.Label).FirstOrDefaultAsync(ct);
        return Bound(label ?? c);
    }

    /// <summary>The label bounded to the column (trimmed, at most 200 characters); null when empty.</summary>
    public static string? Bound(string? label)
    {
        var t = label?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        return t.Length > Run15RecordsR1Values.MeaningLabelMax ? t[..Run15RecordsR1Values.MeaningLabelMax].TrimEnd() : t;
    }
}
